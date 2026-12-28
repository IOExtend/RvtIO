using System.Buffers.Binary;
using System.Runtime.InteropServices;
using RvtIO.BuiltIns;

namespace RvtIO.Parsing;

/// <summary>
/// Rewrites the partition streams of a file of a later release (Revit 2023 and later, class schema read from the file) into the
/// Revit 2022 layout the geometry and element readers were written against: class tags renumbered by class NAME, ids narrowed to
/// 32 bits, fields compared by declaring class and field NAME (a field the 2022 class does not have is cut out, a 2022 field the
/// file does not have is written empty), and objects of classes the 2022 table does not know are left out. Item framing is the
/// one of <see cref="WideElementRecords"/>:
///   section = record x n, SEP, root block x n, SEP', dummy/geometry block x n, SEP'   (SEP = ff*W 00*8, SEP' = ff*W [u32 1] 00*8)
///   record  = [id:W][size:4][payload][size:4]            block = [id:W][adler32(payload):4][size:4][payload][size:4]
/// The payload walk is the field grammar of <see cref="WideBlockWalker"/> (breadth-first queue of owned objects); the edits it
/// finds (tag renumbering, id narrowing, cut and inserted fields, left-out objects with the count of their array) are applied
/// to the payload bytes, and the queued objects are written in the order of the target pointer fields (Revit 2024 and later
/// store many classes in another order). A field renamed between the releases is matched by an explicit map; an
/// <c>ESEntity</c> blob is read by the schema it names and left empty, since the target release keeps the schemas in another
/// field. <see cref="Stream"/> and <see cref="Framed"/> keep the block bytes with the root class tag <c>0xFFFE</c> when a block
/// cannot be rewritten; the downgrade writer leaves such an element out instead.
/// </summary>
internal sealed class R22Transcoder
{
    internal const ushort UnknownTag = 0xFFFE;
    internal const string ContextualAnalyticalMember = "AnalyticalMember";

    private sealed class Fail(string message) : Exception(message);

    private readonly record struct Edit(int Start, int End, byte[] Replacement, int? Slot = null);

    private readonly Dictionary<int, SchemaClass> _source;
    private readonly Dictionary<int, SchemaClass> _target;
    private readonly SchemaDocument _sourceDocument;
    private readonly SchemaDocument _targetDocument;
    private readonly Dictionary<string, int> _targetByName;
    /// <summary>Diagnostics: element-id invalidations and array-item drops across payloads.</summary>
    internal int DiagDropItem, DiagMinusOne;

    private readonly Dictionary<int, int> _tagMap = new();
    private readonly Dictionary<int, byte[]> _encodedTags = new();
    private readonly HashSet<int> _nonElementRecordClasses = [];
    private readonly HashSet<int> _legacyHostedLoads = [];
    private readonly int _sourceWidth;
    private readonly int _sourceIdentifier;
    private readonly ElementIdMap? _ids;
    private readonly bool _forReader;
    private readonly int _targetIdentifierWidth;
    private readonly bool _tagMapping;
    private readonly bool _clearAnalyticalMemberGeometry;
    private readonly bool _clearAnalyticalPanelGeometry;
    private readonly int? _uniqueElementSlots;
    private readonly int? _legacyPropagationRule;
    private readonly int _inlineContourSiteSurface;
    private readonly bool _rekeyRebarSystems;
    private HashSet<ulong> _droppedElements = [];
    private readonly SchemaField[]?[]? _entityFields;
    private readonly Dictionary<Guid, int>? _entityIndexOf;
    private readonly Dictionary<Guid, SchemaField[]?>? _entityTargetSchemas;
    private readonly Dictionary<int, Plan> _plans = new();
    private WideBlockWalker? _validationWalker;
    private readonly WideBlockWalker? _energyScheduleWalker;
    private Context? _scratch;
    private static readonly bool ReusePayloadScratch = Environment.GetEnvironmentVariable("RVTIO_REUSE_PAYLOAD_SCRATCH") != "0";

    /// <summary>Source fields in serialization order, the target class of the same name and the target field positions by (declaring class, field).</summary>
    private sealed record Plan((SchemaClass Declaring, SchemaField Field)[] Source, (SchemaClass Declaring, SchemaField Field)[] Target,
        int[] TargetIndex, bool[] TargetPresent, bool Reordered, bool[] Narrow);

    internal R22Transcoder(SchemaDocument source, SchemaDocument target, int sourceIdWidth,
        IReadOnlyDictionary<Guid, SchemaField[]?>? entitySchemas = null, bool tagMapping = false, int? downgradeRelease = null, ElementIdMap? ids = null, bool forReader = false)
    {
        _tagMapping = tagMapping;
        _forReader = forReader;
        _uniqueElementSlots = downgradeRelease switch { 2020 => 78, 2021 => 81, 2022 => 83, 2023 => 85, _ => null };
        if (downgradeRelease == 2023)
            _legacyPropagationRule = source.Classes.FirstOrDefault(c => c.Name == "OneDependencyPropagationFilterData"
                && c.Fields.LastOrDefault(f => f.Stored) is { Name: "m_atomType", Type: 3, Mods: 0 })?.Id;
        _source = source.Classes.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        _target = target.Classes.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        _sourceDocument = source;
        _targetDocument = target;
        _targetByName = new(StringComparer.Ordinal);
        foreach (var c in target.Classes.OrderBy(c => c.Id)) _targetByName.TryAdd(c.Name, c.Id);
        _clearAnalyticalMemberGeometry = downgradeRelease is not null && IsMissingTargetClass("AnalyticalMemberGStep");
        _clearAnalyticalPanelGeometry = downgradeRelease is not null && IsMissingTargetClass("AnalyticalPanelGStep");
        _rekeyRebarSystems = downgradeRelease is <= 2021
            && HasStoredUncutCurves(source) && !HasStoredUncutCurves(target);
        if (source.Classes.Any(c => c.Name == "EnergyAnalysisSchedule" && c.Fields.Any(f => f.Name == "m_oYearScheduleInfos")) &&
            target.Classes.Any(c => c.Name == "EnergyAnalysisSchedule" &&
                c.Fields.Any(f => f is { Name: "m_dayScheduleValues", Type: 7, Mods: 0x50 })))
        {
            _energyScheduleWalker = new WideBlockWalker(source, (c, f) =>
                c.Name.Contains("Schedule", StringComparison.Ordinal) || c.Name == "ATime"
                    ? WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name : null, []);
            if (entitySchemas is not null) _energyScheduleWalker.UseEntitySchemas(entitySchemas, passUnknown: true);
        }
        if (source.Classes.Any(c => c.Name == "ContourWrapper" && c.Fields.Any(f => f is { Name: "m_pData", Type: 14, Mods: 1 }))
            && target.Classes.Any(c => c.Name == "ContourWrapper" && c.Fields.Any(f => f is { Name: "m_arr", Type: 14, Mods: 0x50 })))
            _inlineContourSiteSurface = source.Classes.FirstOrDefault(c => c.Name == "SiteSurface")?.Id ?? 0;
        foreach (var c in source.Classes)
        {
            // The 2022 table declares this preview class, but released Revit 2022 rejects its instances.
            if (downgradeRelease == 2022 && c.Name == ContextualAnalyticalMember) continue;
            if (_targetByName.TryGetValue(c.Name, out int id)
                || (!_forReader && RenamedClasses.TryGetValue(c.Name, out string? renamedClass) && _targetByName.TryGetValue(renamedClass, out id))
                || (_tagMapping && TagRenamedClasses.TryGetValue(c.Name, out string? renamed) && _targetByName.TryGetValue(renamed, out id))
                || (!_forReader && ProjectedClasses.TryGetValue(c.Name, out var projection) && _targetByName.TryGetValue(projection.TargetClass, out id)))
                _tagMap[c.Id] = id;
        }
        if (downgradeRelease is <= 2022 && source.Classes.FirstOrDefault(c => c.Name == "LoadBCBase") is { } loadBase)
            foreach (var c in source.Classes)
                // Revit 2021 can retain an area load's values with an empty host pick.
                if (IsKindOf(_source, c.Id, loadBase.Id) && !(downgradeRelease == 2021 && c.Name == "AreaLoad"))
                    _legacyHostedLoads.Add(c.Id);
        if (_targetByName.TryGetValue("Element", out int targetElement))
            foreach (var (sourceClass, targetClass) in _tagMap)
                if (!IsKindOf(_target, targetClass, targetElement))
                    _nonElementRecordClasses.Add(sourceClass);
        _sourceWidth = sourceIdWidth;
        _ids = ids;
        _sourceIdentifier = source.Classes.FirstOrDefault(c => c.Name == "ElementId")?.Id ?? -1;
        // the width of an ElementId value in the target file: 8 bytes when the identifier class stores m_id64, else 4
        _targetIdentifierWidth = target.Classes.FirstOrDefault(c => c.Name == "Identifier") is { } targetIdentifier
            && targetIdentifier.Fields.Any(f => f.Stored && f.Name == "m_id64" && f.Type == 11) ? 8 : 4;
        if (entitySchemas is { Count: > 0 })
        {
            _entityFields = [.. entitySchemas.Values];
            _entityIndexOf = entitySchemas.Keys.Select((guid, index) => (guid, index)).ToDictionary(pair => pair.guid, pair => pair.index);
            // the same schemas with the class references of the target table: the check walk reads the
            // written entity values with them, exactly as the older Revit will
            _entityTargetSchemas = entitySchemas.ToDictionary(
                pair => pair.Key,
                pair => pair.Value is null ? (SchemaField[]?)null : [.. pair.Value.Select(MapToTarget)]);
        }
    }

    /// <summary>The class references of a field through the source-to-target map (template arguments too).</summary>
    private SchemaField MapToTarget(SchemaField field) => field with
    {
        Ref = field.Ref is int reference ? _tagMap.GetValueOrDefault(reference) is int target && target != 0 ? target : null : null,
        Ref2 = field.Ref2 is int reference2 ? _tagMap.GetValueOrDefault(reference2) is int target2 && target2 != 0 ? target2 : null : null,
        Args = field.Args is null ? null : [.. field.Args.Select(MapToTarget)],
    };

    /// <summary>A saved element requires a target class that still derives from Element.</summary>
    internal bool CanWriteRecord(int sourceClass, bool isElement) =>
        _tagMap.ContainsKey(sourceClass) && (!isElement || !_nonElementRecordClasses.Contains(sourceClass));

    internal int TargetId(int sourceClass) => _tagMap.GetValueOrDefault(sourceClass);

    /// <summary>True when the file's own class table declares the class.</summary>
    internal bool HasSourceClass(int sourceClass) => _source.ContainsKey(sourceClass);

    /// <summary>Pointer class tags that do not derive from the field's declared class in the target table (diagnostics).</summary>
    internal Dictionary<string, int> PointerMismatches { get; } = new(StringComparer.Ordinal);

    private string NameOfSource(int classId) => _source.GetValueOrDefault(classId)?.Name ?? classId.ToString();

    private string NameOfTarget(int classId) => _target.GetValueOrDefault(classId)?.Name ?? classId.ToString();

    private static bool IsKindOf(Dictionary<int, SchemaClass> classes, int classId, int baseClassId)
    {
        for (int guard = 0; classId != 0 && guard < 64; guard++)
        {
            if (classId == baseClassId) return true;
            if (!classes.TryGetValue(classId, out var c)) return false;
            classId = c.Base;
        }
        return false;
    }


    /// <summary>
    /// The element ids the written file holds (<paramref name="present"/>) and the highest one, plus
    /// the ids explicitly left out (<paramref name="dropped"/>): only a reference to a dropped id is
    /// dangling and is written as invalid (<c>-1</c>) or leaves its array, so the older Revit does not
    /// follow it into an element that is gone. Ids that were never held (built-in elements without
    /// owner records) and ids above the highest present one are left alone.
    /// </summary>
    internal void SetElementUniverse(IReadOnlySet<uint> present, uint maxElementId, IReadOnlySet<uint>? dropped = null)
    {
        _droppedElements = dropped is null || present.Count == 0
            ? [] : [.. dropped.Where(id => id <= maxElementId).Select(id => (ulong)id)];
    }

    internal void SetDroppedElementIds(IReadOnlySet<ulong> dropped) => _droppedElements = [.. dropped];


    /// <summary>Where <see cref="Stream"/> wrote a block of its input: <see cref="At"/> in the concatenation of the chunks it
    /// returned, for <see cref="Length"/> bytes; the block was <see cref="SourceLength"/> bytes in the input.</summary>
    internal readonly record struct Placed(long At, int Length, int SourceLength, bool Rewritten);

    /// <summary>The chunks of one partition stream in the 2022 layout, cut at item boundaries; the input is the same stream
    /// concatenated. Bytes outside the section grammar are copied as they are.</summary>
    internal PartitionChunks Stream(IReadOnlyList<byte[]> chunks, out Stats stats, Dictionary<long, Placed>? placed = null,
        PartitionChunks.Backing? backing = null)
    {
        var source = new ChunkInput(chunks);
        var result = new PartitionChunks(backing);
        using var output = new MemoryStream();
        stats = new Stats();
        int w = _sourceWidth;
        long n = source.Length, p = 0;
        long flushed = 0;
        var counts = stats;
        void Flush(bool force)
        {
            if (output.Length == 0 || (!force && output.Length < 1 << 20)) return;
            flushed += output.Length;
            result.Add(output.ToArray());
            output.SetLength(0);
        }
        void Block(int length, bool root)
        {
            long at = flushed + output.Length;
            var (data, start) = source.Bytes(p, length);
            bool rewritten = WriteBlock(data, start, output, counts, root);
            placed?.Add(p, new(at, (int)(flushed + output.Length - at), length, rewritten));
        }
        void Separator(int length, bool counted)
        {
            // ff*W [u32 k]? 00*8 in the source width, ff*4 ... in the target width
            Span<byte> sep = stackalloc byte[16];
            sep.Clear();
            sep[..4].Fill(0xFF);
            if (counted) BinaryPrimitives.WriteUInt32LittleEndian(sep[4..], source.UInt32(p + w));
            output.Write(sep[..(counted ? 16 : 12)]);
            p += length;
        }
        bool IsSeparator(long at) => at + w <= n && source.Span(at, w).IndexOfAnyExcept((byte)0xFF) < 0;
        bool TryItem(long at, bool block, out int length)
        {
            length = 0;
            int head = w + (block ? 8 : 4);
            if (at + head + 4 > n) return false;
            uint size = source.UInt32(at + head - 4);
            if (size < 2 || size > (block ? 64_000_000u : 8_000_000u) || at + head + 4 + size > n
                || source.UInt32(at + head + size) != size) return false;
            length = head + (int)size + 4;
            return true;
        }
        bool HasRecordlessSectionAhead(long at)
        {
            if (at + w + 8 > n || !IsSeparator(at) || source.Span(at + w, 8).IndexOfAnyExcept((byte)0) >= 0) return false;
            long q = at + w + 8;
            while (!IsSeparator(q) && TryItem(q, true, out int len)) q += len;
            if (q + w + 12 > n || !IsSeparator(q) || source.Span(q + w + 4, 8).IndexOfAnyExcept((byte)0) >= 0) return false;
            q += w + 12;
            while (!IsSeparator(q) && TryItem(q, true, out int len)) q += len;
            return q + w + 12 <= n && IsSeparator(q) && source.Span(q + w + 4, 8).IndexOfAnyExcept((byte)0) < 0;
        }
        while (p < n)
        {
            // section: records
            long recordsAt = p;
            while (!IsSeparator(p) && TryItem(p, false, out int length))
            {
                var (data, start) = source.Bytes(p, length);
                WriteRecord(data, start, output, stats);
                p += length;
                Flush(false);
            }
            if (!IsSeparator(p) || p + w + 8 > n || (p == recordsAt && !HasRecordlessSectionAhead(p))) break;
            Separator(w + 8, false);
            // root blocks
            while (!IsSeparator(p) && TryItem(p, true, out int length))
            {
                Block(length, root: true);
                p += length;
                Flush(false);
            }
            if (!IsSeparator(p) || p + w + 12 > n) break;
            Separator(w + 12, true);
            // second blocks (one per record: placeholders and geometry)
            while (!IsSeparator(p) && TryItem(p, true, out int length))
            {
                Block(length, root: false);
                p += length;
                Flush(false);
            }
            if (!IsSeparator(p) || p + w + 12 > n) break;
            Separator(w + 12, true);
            Flush(true);
        }
        if (p < n)
        {
            if (n - p > TfStreamWalker.MaxResidentChunk - output.Length)
            {
                // The tail cannot be read as one array. Keep its original segments.
                Flush(true);
                source.AppendTail(p, result);
            }
            else
            {
                // Preserve the original unparsed tail as one chunk for the legacy scanners.
                source.CopyTail(p, output);
            }
            stats.StoppedBytes = Convert.ToHexString(source.Span(p, (int)Math.Min(48, n - p)));
        }
        Flush(true);
        stats.UnparsedBytes = n - p;
        stats.StoppedAt = p;
        return result;
    }

    private sealed class ChunkInput
    {
        private readonly IReadOnlyList<byte[]> _chunks;
        private readonly long[] _starts;
        private int _current = -1;
        private byte[] _data = [];

        internal ChunkInput(IReadOnlyList<byte[]> chunks)
        {
            _chunks = chunks;
            _starts = new long[chunks.Count + 1];
            for (int index = 0; index < chunks.Count; index++)
                _starts[index + 1] = _starts[index] + PartitionChunks.LengthAt(chunks, index);
        }

        internal long Length => _starts[^1];

        private int Locate(long at)
        {
            if (_current < 0 || at < _starts[_current] || at >= _starts[_current + 1])
            {
                int index = Array.BinarySearch(_starts, at);
                if (index < 0) index = ~index - 1;
                while (at == _starts[index + 1]) index++;
                _data = _chunks[index];
                _current = index;
            }
            return (int)(at - _starts[_current]);
        }

        internal (byte[] Data, int Offset) Bytes(long at, int count)
        {
            int offset = Locate(at);
            if (count <= _data.Length - offset) return (_data, offset);
            var buffer = new byte[count];
            for (int copied = 0; copied < count;)
            {
                offset = Locate(at + copied);
                int length = Math.Min(count - copied, _data.Length - offset);
                _data.AsSpan(offset, length).CopyTo(buffer.AsSpan(copied));
                copied += length;
            }
            return (buffer, 0);
        }

        internal ReadOnlySpan<byte> Span(long at, int count)
        {
            var (data, offset) = Bytes(at, count);
            return data.AsSpan(offset, count);
        }

        internal uint UInt32(long at) => BinaryPrimitives.ReadUInt32LittleEndian(Span(at, 4));

        internal void CopyTail(long at, Stream output)
        {
            while (at < Length)
            {
                int offset = Locate(at);
                int length = _data.Length - offset;
                output.Write(_data, offset, length);
                at += length;
            }
        }

        internal void AppendTail(long at, PartitionChunks output)
        {
            int offset = Locate(at);
            var stored = _chunks as PartitionChunks;
            bool sameStorage = stored != null && ReferenceEquals(stored.Store, output.Store);
            for (int index = _current; index < _chunks.Count; index++, offset = 0)
            {
                int length = PartitionChunks.LengthAt(_chunks, index) - offset;
                if (length == 0) continue;

                if (sameStorage)
                {
                    var chunk = stored!.Reference(index);
                    if (offset == 0)
                    {
                        output.Add(chunk);
                        continue;
                    }
                    if (chunk.Memory == null)
                    {
                        output.Add(new PartitionChunks.Chunk(length, null, checked(chunk.Offset + offset)));
                        continue;
                    }
                }

                var data = _chunks[index];
                output.Add(offset == 0 ? data : data[offset..]);
            }
        }
    }

    /// <summary>The channel-102 and 103 records of the project's own block of one framed stream in the 2022 layout, each rewritten as
    /// <see cref="Stream"/> rewrites a block and none running into the next segment; channel 101 is left out. Null when the frame's id
    /// width is not the one of the file's schema.</summary>
    internal PartitionFraming.Framed? Framed(PartitionFraming.Framed source, out Stats stats, PartitionChunks.Backing? backing = null)
    {
        var rewriteStats = new Stats();
        stats = rewriteStats;
        if (source.IdWidth != _sourceWidth) return null;
        var segments = new PartitionChunks(backing);
        var items = new List<PartitionFraming.ProjectItem>();
        using var output = new MemoryStream();
        PartitionChunks.WindowSource? windows = null;
        byte[]? transferBuffer = null;
        long flushed = 0;
        foreach (var item in source.Items)
        {
            if (item.Channel == 101 || item.Length < _sourceWidth + 14) continue;
            ulong owner = _ids == null ? item.Owner : unchecked((uint)_ids.Key(unchecked((long)item.Owner)));
            if (backing != null && !PartitionChunks.Backing.IsCacheable(item.Length))
            {
                Flush();
                var input = LargePayload(source, item);
                var buffer = transferBuffer ??= new byte[1024 * 1024];
                var chunk = backing.Append(target => WriteLargeBlock(input, target, rewriteStats, item.Channel == 102, buffer));
                items.Add(new(item.Channel, owner, flushed, chunk.Length));
                segments.Add(chunk);
                flushed += chunk.Length;
                continue;
            }

            var (data, start) = source.ReadItem(item);
            long at = flushed + output.Length;
            WriteBlock(data, start, output, stats, root: item.Channel == 102);
            items.Add(new(item.Channel, owner, at, checked((int)(flushed + output.Length - at))));
            if (output.Length >= 1 << 20) Flush();
        }
        Flush();
        return new(segments, items, 4, source.Partition);

        PayloadInput LargePayload(PartitionFraming.Framed frame, PartitionFraming.ProjectItem item)
        {
            if (frame.Segments is PartitionChunks stored)
                return new(new PagedPayload(windows ??= new(stored), item.Offset, item.Length));
            var (data, start) = frame.ReadItem(item);
            return new(data.AsMemory(start, item.Length));
        }

        void Flush()
        {
            if (output.Length == 0) return;
            int length = checked((int)output.Length);
            if (backing == null) segments.Add(output.ToArray());
            else segments.Add(backing.Add(output.GetBuffer().AsSpan(0, length)));
            flushed += length;
            output.SetLength(0);
        }
    }

    /// <summary>The frame <see cref="Framed"/> gives, read from the chunks <see cref="Stream"/> wrote for the stream of
    /// <paramref name="source"/> instead of from a second rewrite of its records: every record of a frame is a block of its
    /// stream, so the rewritten records are held once, as the records are in a file that needs no rewrite.
    /// <paramref name="placed"/> is what Stream reported for that stream, whose input chunks must be the segments of
    /// <paramref name="source"/>. Null when a record of the frame is not among the blocks Stream wrote; the caller then
    /// rewrites the frame on its own.</summary>
    internal PartitionFraming.Framed? FramedOver(PartitionFraming.Framed source, IReadOnlyList<byte[]> rewritten,
        Dictionary<long, Placed> placed, out Stats stats)
    {
        stats = new Stats();
        if (source.IdWidth != _sourceWidth) return null;
        int count = 0;
        foreach (var item in source.Items)
        {
            if (item.Channel == 101 || item.Length < _sourceWidth + 14) continue;
            if (!placed.TryGetValue(item.Offset, out var block) || block.SourceLength != item.Length) return null;
            count++;
        }
        var items = new List<PartitionFraming.ProjectItem>(count);
        foreach (var item in source.Items)
        {
            if (item.Channel == 101 || item.Length < _sourceWidth + 14) continue;
            var block = placed[item.Offset];
            if (item.Channel == 102) { stats.RootBlocks++; if (block.Rewritten) stats.RootBlocksRewritten++; }
            else { stats.OtherBlocks++; if (block.Rewritten) stats.OtherBlocksRewritten++; }
            ulong owner = _ids == null ? item.Owner : unchecked((uint)_ids.Key(unchecked((long)item.Owner)));
            items.Add(new(item.Channel, owner, block.At, block.Length));
        }
        return new(rewritten, items, 4, source.Partition);
    }

    internal sealed class Stats
    {
        public int Records, RecordsRewritten, RootBlocks, RootBlocksRewritten, OtherBlocks, OtherBlocksRewritten;
        public long UnparsedBytes;
        public long StoppedAt;
        public string? StoppedBytes;
        public readonly Dictionary<string, int> Failures = new();
    }

    private void WriteId(byte[] b, int p, Stream output)
    {
        Span<byte> id = stackalloc byte[4];
        uint key = _ids != null && _sourceWidth == 8
            ? unchecked((uint)_ids.Key(BitConverter.ToInt64(b, p))) : BitConverter.ToUInt32(b, p);
        BinaryPrimitives.WriteUInt32LittleEndian(id, key);
        output.Write(id);
    }

    private void WriteRecord(byte[] b, int p, MemoryStream output, Stats stats)
    {
        int w = _sourceWidth;
        int size = (int)BitConverter.ToUInt32(b, p + w);
        stats.Records++;
        var payload = Payload(b, p + w + 4, size, out var failure);
        if (payload != null) stats.RecordsRewritten++;
        else
        {
            string reason = "record " + (failure ?? "unknown");
            stats.Failures[reason] = stats.Failures.GetValueOrDefault(reason) + 1;
        }
        payload ??= Unknown(b, p + w + 4, size);
        WriteId(b, p, output);
        WriteFramed(output, payload, adler: false);
    }

    /// <summary>True when the payload was rewritten, false when it was copied with the tag of an unknown class.</summary>
    private bool WriteBlock(byte[] b, int p, MemoryStream output, Stats stats, bool root)
    {
        int w = _sourceWidth;
        int size = (int)BitConverter.ToUInt32(b, p + w + 4);
        var payload = Payload(b, p + w + 8, size, out var failure);
        bool rewritten = payload != null;
        CountBlock(stats, root, rewritten, failure);
        payload ??= Unknown(b, p + w + 8, size);
        WriteId(b, p, output);
        WriteFramed(output, payload, adler: true);
        return rewritten;
    }

    private void WriteLargeBlock(PayloadInput input, Stream output, Stats stats, bool root, byte[] buffer)
    {
        // Source reads can move the cursor on the same scratch stream.
        long outputStart = output.Position;
        int payloadStart = _sourceWidth + 8;
        int size = checked((int)input.UInt32(payloadStart - sizeof(uint)));
        int end = checked(payloadStart + size);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, input.Length);
        var plan = PreparePayload(input, payloadStart, size, out string? failure);
        CountBlock(stats, root, plan != null, failure);
        plan ??= PlanEdits(payloadStart, end,
            [new(payloadStart, payloadStart + sizeof(ushort), EncodedTag(UnknownTag))]);

        // The source and destination may be views of the same scratch stream.
        // Preserve the append cursor while reading source ranges.
        uint checksum = 1;
        Pump(copy: false);
        uint key = _ids != null && _sourceWidth == 8
            ? unchecked((uint)_ids.Key(input.Int64(0))) : input.UInt32(0);
        output.Position = outputStart;
        Span<byte> word = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(word, key);
        output.Write(word);
        BinaryPrimitives.WriteUInt32LittleEndian(word, checksum);
        output.Write(word);
        BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)plan.Length);
        output.Write(word);
        Pump(copy: true);
        output.Write(word);

        void Pump(bool copy)
        {
            int source = payloadStart;
            foreach (var edit in plan.Edits)
            {
                PumpRange(source, edit.Start, copy);
                if (copy) output.Write(edit.Replacement);
                else checksum = Adler32(edit.Replacement, checksum);
                source = edit.End;
            }
            PumpRange(source, end, copy);
        }

        void PumpRange(int from, int to, bool copy)
        {
            while (from < to)
            {
                Span<byte> bytes = buffer.AsSpan(0, Math.Min(to - from, buffer.Length));
                long destination = output.Position;
                input.CopyTo(from, bytes);
                if (copy)
                {
                    output.Position = destination;
                    output.Write(bytes);
                }
                else checksum = Adler32(bytes, checksum);
                from += bytes.Length;
            }
        }
    }

    private static void CountBlock(Stats stats, bool root, bool rewritten, string? failure)
    {
        if (!rewritten)
        {
            string reason = failure ?? "unknown";
            stats.Failures[reason] = stats.Failures.GetValueOrDefault(reason) + 1;
        }
        if (root) { stats.RootBlocks++; if (rewritten) stats.RootBlocksRewritten++; }
        else { stats.OtherBlocks++; if (rewritten) stats.OtherBlocksRewritten++; }
    }
    private static byte[] Unknown(byte[] b, int offset, int size)
    {
        var copy = b.AsSpan(offset, size).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(copy, UnknownTag);
        return copy;
    }

    private static void WriteFramed(MemoryStream output, byte[] payload, bool adler)
    {
        Span<byte> word = stackalloc byte[4];
        if (adler)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(word, Adler32(payload));
            output.Write(word);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)payload.Length);
        output.Write(word);
        output.Write(payload);
        output.Write(word);
    }

    private static uint Adler32(ReadOnlySpan<byte> data, uint checksum = 1)
    {
        uint a = checksum & 0xffff, b = checksum >> 16;
        const uint Base = 65521;
        // 5552 consecutive bytes can be summed before reducing without overflowing uint.
        while (!data.IsEmpty)
        {
            int count = Math.Min(data.Length, 5552);
            foreach (byte value in data[..count])
            {
                a += value;
                b += a;
            }
            a %= Base;
            b %= Base;
            data = data[count..];
        }
        return (b << 16) | a;
    }


    private readonly struct PayloadInput
    {
        private readonly ReadOnlyMemory<byte> resident;
        private readonly PagedPayload? paged;

        internal PayloadInput(ReadOnlyMemory<byte> bytes) => resident = bytes;
        internal PayloadInput(PagedPayload bytes) => paged = bytes;
        internal int Length => paged?.Length ?? resident.Length;

        internal byte this[int at]
        {
            get
            {
                if (paged == null) return resident.Span[at];
                Span<byte> value = stackalloc byte[1];
                paged.ReadScalar(at, value);
                return value[0];
            }
        }

        internal ReadOnlySpan<byte> AsSpan(int at, int length)
        {
            if (paged == null) return resident.Span.Slice(at, length);
            var result = new byte[length];
            paged.CopyTo(at, result);
            return result;
        }

        internal ushort UInt16(int at)
        {
            if (paged == null) return BitConverter.ToUInt16(resident.Span[at..]);
            Span<byte> bytes = stackalloc byte[sizeof(ushort)];
            paged.ReadScalar(at, bytes);
            return BitConverter.ToUInt16(bytes);
        }

        internal uint UInt32(int at)
        {
            if (paged == null) return BitConverter.ToUInt32(resident.Span[at..]);
            Span<byte> bytes = stackalloc byte[sizeof(uint)];
            paged.ReadScalar(at, bytes);
            return BitConverter.ToUInt32(bytes);
        }

        internal long Int64(int at)
        {
            if (paged == null) return BitConverter.ToInt64(resident.Span[at..]);
            Span<byte> bytes = stackalloc byte[sizeof(long)];
            paged.ReadScalar(at, bytes);
            return BitConverter.ToInt64(bytes);
        }

        internal void CopyTo(int at, Span<byte> target)
        {
            if (paged == null) resident.Span.Slice(at, target.Length).CopyTo(target);
            else paged.CopyTo(at, target);
        }
    }

    private sealed class PagedPayload(PartitionChunks.WindowSource source, long start, int length)
    {
        private readonly byte[] page = new byte[64 * 1024];
        private int pageStart = -1, pageLength;
        internal int Length => length;

        internal void CopyTo(int at, Span<byte> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(at);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(destination.Length, length - at);
            source.Read(start + at, destination);
        }

        internal void ReadScalar(int at, Span<byte> destination)
        {
            if (pageStart < 0 || at < pageStart || at + (long)destination.Length > pageStart + pageLength)
            {
                pageStart = at;
                pageLength = Math.Min(page.Length, length - at);
                CopyTo(at, page.AsSpan(0, pageLength));
            }
            page.AsSpan(at - pageStart, destination.Length).CopyTo(destination);
        }
    }

    /// <summary>Positive IDs read by a conversion against an empty dropped set.</summary>
    internal sealed class DropReferenceLog(int limit)
    {
        internal readonly record struct Range(int Start, int Count);
        private readonly List<ulong> _ids = [];
        private int _start;
        private bool _overflow;

        internal void Begin()
        {
            _start = _ids.Count;
            _overflow = false;
        }

        internal void Add(long id)
        {
            if (id <= 0 || _overflow) return;
            ulong value = (ulong)id;
            if (_ids.Count > _start && _ids[^1] == value) return;
            if (_ids.Count == limit) _overflow = true;
            else _ids.Add(value);
        }

        internal Range? End(bool success)
        {
            int count = _ids.Count - _start;
            if (success && !_overflow) return new Range(_start, count);
            _ids.RemoveRange(_start, count);
            return null;
        }

        internal bool UnaffectedBy(Range range, IReadOnlySet<ulong> dropped)
        {
            if (dropped.Count == 0) return true;
            foreach (ulong id in CollectionsMarshal.AsSpan(_ids).Slice(range.Start, range.Count))
                if (dropped.Contains(id)) return false;
            return true;
        }

        internal ReadOnlySpan<ulong> Values(Range range) => CollectionsMarshal.AsSpan(_ids).Slice(range.Start, range.Count);

        internal Range? Append(ReadOnlySpan<ulong> values)
        {
            if (values.Length > limit - _ids.Count) return null;
            int start = _ids.Count;
            foreach (ulong id in values) _ids.Add(id);
            return new Range(start, values.Length);
        }
    }

    private sealed class Context
    {
        public PayloadInput D;
        public int Pos, End;
        public readonly List<(int Tag, bool Dropped)> Queue = [];
        public readonly List<Edit> Edits = [];
        /// <summary>The source offset at which each queued object starts, in queue (storage) order.</summary>
        public readonly List<int> ObjectStarts = [];
        /// <summary>Per object slot (root = -1, queued object i = i) the queue ranges its pointer fields created, by target field index.</summary>
        public readonly Dictionary<int, List<(int Key, int Start, int End, int Seq)>> Groups = [];
        /// <summary>The object whose fields are being read: -1 at the root.</summary>
        public int Slot;
        /// <summary>The target index of the top-level field being read, inherited by inline structures.</summary>
        public int FieldKey;
        public int GroupSeq;
        /// <summary>The payload reorders pointer fields or class fields, so its structure is checked against the target schema.</summary>
        public bool NeedsValidation;
        public bool Cutting;
        public bool LegacyHostedLoad;
        public DropReferenceLog? DropReferences;
        public IReadOnlyDictionary<int, byte[]>? DailySchedules;
        public bool InArray;
        /// <summary>Inside a counted array, also through inline structures (its items must keep their stored order).</summary>
        public bool DeepInArray;
        /// <summary>The 64-bit scalars being read take the place of 32-bit 2022 fields.</summary>
        public bool Narrow;
        /// <summary>The field being read ("Declaring.field"), for failure messages.</summary>
        public string? FieldName;
        public string? FieldDeclaring;
        public string FieldLocation => FieldName is null ? "" : " at " + (FieldDeclaring ?? "?") + "." + FieldName;
        /// <summary>The last ForgeTypeId text read (a parameter group type id).</summary>
        public string? LastForgeText;
        /// <summary>The built-in parameter group element id the current ParamDef names (its source has a type id instead).</summary>
        public int? GroupElementId;
        public byte[]? RebarSystemVolume;
        /// <summary>The m_bByRange value of the color fill entry being read (its target has a lowest-entry flag the source lacks).</summary>
        public byte LastByRange;
        /// <summary>The index of the item being read in its counted array.</summary>
        public int ArrayItemIndex;
        /// <summary>A counted-array item holds a reference to a dropped element and goes out with it.</summary>
        public bool DropItem;
        /// <summary>Diagnostics: element-id reads by outcome.</summary>
        public int Dropped;
        public int DiagMinusOne, DiagDropItem;
        /// <summary>The scalars read and the most to read (<see cref="WideBlockWalker.StepsFor"/>): items without bytes would never end a payload.</summary>
        public long Steps, StepLimit;
        /// <summary>Inside a counted array whose items can be left out (fixed-size arrays keep every item).</summary>
        public bool Droppable;
        /// <summary>Inside a fixed-size array (its items keep their places; a dangling id becomes invalid).</summary>
        public bool InFixedArray;

        internal void Begin(PayloadInput data, int pos, int end, bool legacyHostedLoad, DropReferenceLog? references)
        {
            D = data;
            Pos = pos;
            End = end;
            Steps = 0;
            StepLimit = WideBlockWalker.StepsFor(end - pos);
            LegacyHostedLoad = legacyHostedLoad;
            DropReferences = references;
            Slot = -1;
            FieldKey = int.MaxValue;
            GroupSeq = ArrayItemIndex = Dropped = DiagMinusOne = DiagDropItem = 0;
            NeedsValidation = Cutting = InArray = DeepInArray = Narrow = DropItem = Droppable = InFixedArray = false;
            FieldName = FieldDeclaring = LastForgeText = null;
            GroupElementId = null;
            RebarSystemVolume = null;
            DailySchedules = null;
            LastByRange = 0;
        }

        internal bool Release()
        {
            D = default;
            DropReferences = null;
            DailySchedules = null;
            RebarSystemVolume = null;
            // A large record should not determine the working set for the rest of the partition.
            const int retainedEntries = 8192;
            if (Queue.Capacity > retainedEntries || Edits.Capacity > retainedEntries || Groups.Count > retainedEntries)
                return false;
            Queue.Clear();
            Edits.Clear();
            ObjectStarts.Clear();
            Groups.Clear();
            return true;
        }
    }

    /// <summary>The payload (class tag first) in the 2022 layout, or null when it cannot be rewritten.</summary>
    internal byte[]? Payload(byte[] data, int offset, int size) => Payload(data, offset, size, out _);

    internal byte[]? Payload(ReadOnlyMemory<byte> data) =>
        MemoryMarshal.TryGetArray(data, out var segment)
            ? Payload(segment.Array!, segment.Offset, segment.Count)
            : Payload(data.ToArray(), 0, data.Length);

    internal bool CanRewritePayload(ReadOnlyMemory<byte> data) =>
        InspectPayload(data, null, !ReusePayloadScratch) != null;

    private byte[]? InspectPayload(ReadOnlyMemory<byte> data, DropReferenceLog? log, bool materialize) =>
        MemoryMarshal.TryGetArray(data, out var segment)
            ? Payload(segment.Array!, segment.Offset, segment.Count, out _, log, materialize, describeFailure: !ReusePayloadScratch)
            : Payload(data.ToArray(), 0, data.Length, out _, log, materialize, describeFailure: !ReusePayloadScratch);

    internal byte[]? PayloadWithDropReferences(ReadOnlyMemory<byte> data, DropReferenceLog log,
        out DropReferenceLog.Range? references, bool materialize = true)
    {
        log.Begin();
        var result = InspectPayload(data, log, materialize || !ReusePayloadScratch);
        references = log.End(result is not null);
        return result;
    }

    /// <summary>The payload in the 2022 layout with every byte after the object copied unchanged (a stream that holds one
    /// class object followed by opaque data), or null when the object cannot be rewritten.</summary>
    internal byte[]? PayloadWithTail(byte[] data, int offset, int size, out string? failure)
    {
        byte[]? prefix = PayloadObject(data, offset, size, out int objectEnd, out failure, validateTarget: true);
        if (prefix is null) return null;
        if (objectEnd == offset + size) return prefix;
        var result = new byte[prefix.Length + (offset + size - objectEnd)];
        prefix.CopyTo(result, 0);
        Buffer.BlockCopy(data, objectEnd, result, prefix.Length, offset + size - objectEnd);
        return result;
    }

    /// <param name="failure">Why the payload cannot be rewritten (the root class and the first rule that failed), null when it can.</param>
    internal byte[]? Payload(byte[] data, int offset, int size, out string? failure) =>
        Payload(data, offset, size, out failure, null);

    private byte[]? Payload(byte[] data, int offset, int size, out string? failure, DropReferenceLog? dropReferences,
        bool materialize = true, bool describeFailure = true)
    {
        byte[]? rewritten = PayloadObject(data, offset, size, out int objectEnd, out failure,
            dropReferences: dropReferences, materialize: materialize, describeFailure: describeFailure);
        if (rewritten is null) return null;
        if (objectEnd != offset + size)
        {
            if (describeFailure)
                failure = (_source.TryGetValue(BitConverter.ToUInt16(data, offset), out var root) ? root.Name : "class")
                    + ": bytes after the end of the object";
            return null;
        }
        return rewritten;
    }

    private byte[]? PayloadObject(byte[] data, int offset, int size, out int objectEnd, out string? failure,
        bool validateTarget = false, DropReferenceLog? dropReferences = null, bool materialize = true, bool describeFailure = true)
    {
        var c = ReadPayload(new PayloadInput(data), offset, size, out failure, data, dropReferences, describeFailure);
        objectEnd = c?.Pos ?? offset;
        if (c is null) return null;
        try
        {
            return Translate(c, data, offset, validateTarget, materialize, describeFailure, out failure);
        }
        finally
        {
            if (ReusePayloadScratch && c.Release()) _scratch = c;
        }
    }

    private byte[]? Translate(Context c, byte[] data, int offset, bool validateTarget, bool materialize, bool describeFailure,
        out string? failure)
    {
        failure = null;
        int rootClass = c.D.UInt16(offset);
        try
        {
            // The reader uses the shipped schema, which lacks template arguments needed for archive validation.
            if (_forReader) return ApplyEdits(c.D, offset, c.Pos, CollectionsMarshal.AsSpan(c.Edits), materialize);

            bool inlineContours = _inlineContourSiteSurface != 0 && IsKindOf(_source, rootClass, _inlineContourSiteSurface);
            bool rekey = _rekeyRebarSystems && _source[rootClass].Name == "RebarSystem";
            // Reordering and format-specific rewrites still need real bytes for the target walker.
            bool validate = validateTarget || c.NeedsValidation || inlineContours || rekey;
            byte[] assembled = Assemble(c, offset, c.Pos, materialize || validate);
            if (inlineContours)
            {
                assembled = InlineSurfaceContours(data, offset, rootClass, c.Pos, assembled);
            }
            DiagDropItem += c.DiagDropItem;
            DiagMinusOne += c.DiagMinusOne;
            if (validate)
            {
                if (_validationWalker is null)
                {
                    _validationWalker = new WideBlockWalker(_targetDocument, (_, _) => null, []) { ValidateLargeNumericArrays = true };
                    if (_entityTargetSchemas is not null) _validationWalker.UseEntitySchemas(_entityTargetSchemas, passUnknown: true);
                }
                var walk = _validationWalker.Run(assembled, 0, assembled.Length, BitConverter.ToUInt16(assembled, 0),
                    captureArchiveKeys: rekey);
                if (!walk.Exact || walk.Error != null)
                {
                    if (describeFailure)
                        failure = _source[rootClass].Name + ": the rewritten object does not read to its end"
                            + (walk.Error is null ? "" : " (" + walk.Error + ")")
                            + (walk.StopField is null ? "" : " at " + walk.StopField);
                    return null;
                }
                if (walk.ArchiveKeys is { } keys) RekeyArchive(assembled, keys);
            }
            return materialize ? assembled : [];
        }
        catch (Fail fail)
        {
            if (describeFailure) failure = _source[rootClass].Name + ": " + fail.Message + c.FieldLocation;
            return null;
        }
    }

    private PayloadPlan? PreparePayload(PayloadInput data, int offset, int size, out string? failure)
    {
        var c = ReadPayload(data, offset, size, out failure);
        if (c is null) return null;
        try
        {
            string rootName = _source[data.UInt16(offset)].Name;
            if (c.Pos != offset + size)
            {
                failure = rootName + ": bytes after the end of the object";
                return null;
            }
            try { return PlanEdits(offset, c.Pos, c.Edits); }
            catch (Fail fail)
            {
                failure = rootName + ": " + fail.Message + c.FieldLocation;
                return null;
            }
        }
        finally
        {
            if (ReusePayloadScratch && c.Release()) _scratch = c;
        }
    }

    /// <summary>Reads the object of the payload and the objects its pointers queue, leaving the edits in the context.
    /// The caller releases the context it gets back; on failure it has been released here.</summary>
    private Context? ReadPayload(PayloadInput data, int offset, int size, out string? failure, byte[]? resident = null,
        DropReferenceLog? dropReferences = null, bool describeFailure = true)
    {
        failure = null;
        if (size < 2 || offset + (long)size > data.Length) { failure = "short payload"; return null; }
        int rootClass = data.UInt16(offset);
        if (!_tagMap.TryGetValue(rootClass, out int targetTag))
        {
            if (describeFailure)
                failure = (_source.TryGetValue(rootClass, out var unknown) ? unknown.Name : "tag " + rootClass) +
                    ": root class without a 2022 counterpart";
            return null;
        }
        var c = _scratch ?? new Context();
        _scratch = null;
        c.Begin(data, offset + 2, offset + size, _legacyHostedLoads.Contains(rootClass), dropReferences);
        if (_energyScheduleWalker is not null && _source[rootClass].Name == "EnergyAnalysisDetailModel")
        {
            if (resident is not null)
                c.DailySchedules = LegacyEnergySchedules.Read(_energyScheduleWalker, resident, offset, size, rootClass);
            else
            {
                // The day schedules are read from the object as a whole, so this one class is held in memory.
                var whole = new byte[size];
                data.CopyTo(offset, whole);
                c.DailySchedules = LegacyEnergySchedules.Read(_energyScheduleWalker, whole, 0, size, rootClass);
            }
        }
        try
        {
            if ((ushort)targetTag != rootClass)
                c.Edits.Add(new(offset, offset + 2, EncodedTag(targetTag)));
            ReadObject(c, rootClass);
            for (int i = 0; i < c.Queue.Count; i++)
            {
                c.ObjectStarts.Add(c.Pos);
                c.Slot = i;
                var (tag, dropped) = c.Queue[i];
                if (dropped || (tag >= 0 && !_tagMap.ContainsKey(tag)))
                {
                    // an object of a class the 2022 table does not know: read it with the source grammar and cut it out.
                    // Only edits strictly inside the cut region are discarded: a zero-width insertion exactly at its
                    // start belongs to the previous object (for example a default field value appended to it) and stays.
                    int start = c.Pos, mark = c.Queue.Count;
                    c.Cutting = true;
                    ReadObject(c, tag);
                    c.Cutting = false;
                    c.Edits.RemoveAll(e => e.Start > start || (e.Start == start && e.End > start));
                    c.Edits.Add(new(start, c.Pos, []));
                    for (int j = mark; j < c.Queue.Count; j++) c.Queue[j] = (c.Queue[j].Tag, true);
                    c.Slot = -1;
                    continue;
                }
                ReadObject(c, tag);
                c.Slot = -1;
            }
            return c;
        }
        catch (Fail fail)
        {
            if (describeFailure) failure = _source[rootClass].Name + ": " + fail.Message + c.FieldLocation;
            if (ReusePayloadScratch && c.Release()) _scratch = c;
            return null;
        }
    }

    private static bool HasStoredUncutCurves(SchemaDocument schema) =>
        schema.Classes.Any(c => c.Name == "RebarSystemLayer" && c.Fields.Any(f => f.Stored && f.Name == "m_uncutCurves"));

    private byte[] InlineSurfaceContours(byte[] source, int start, int sourceClass, int end, byte[] target)
    {
        var sourceWalker = new WideBlockWalker(_sourceDocument, (c, f) => (c.Name, f.Name) switch
        {
            ("ContourWrapper", "m_pData") => "pointer",
            ("SurfaceContourData", "m_arr") => "polylines",
            _ => null,
        }, []);
        if (_entityFields is not null && _entityIndexOf is not null)
            sourceWalker.UseEntitySchemas(_entityIndexOf.ToDictionary(p => p.Key, p => _entityFields[p.Value]), passUnknown: true);
        var sourceWalk = sourceWalker.Run(source, start, end - start, sourceClass);
        if (!sourceWalk.Exact) throw new Fail("cannot read source surface contours");
        var pointers = sourceWalk.Captures.Where(c => c.Key == "pointer").ToArray();
        if (pointers.All(c => c.Integer == 0)) return target;

        var targetWalker = new WideBlockWalker(_targetDocument,
            (c, f) => c.Name == "ContourWrapper" && f.Name == "m_arr" ? "polylines" : null, []);
        if (_entityTargetSchemas is not null) targetWalker.UseEntitySchemas(_entityTargetSchemas, passUnknown: true);
        var targetWalk = targetWalker.Run(target, 0, target.Length, BitConverter.ToUInt16(target));
        var arrays = targetWalk.Captures.Where(c => c.Key == "polylines#").ToArray();
        if (!targetWalk.Exact || pointers.Length != arrays.Length || arrays.Any(c => c.Integer != 0))
            throw new Fail("cannot match target surface contours");
        var spans = sourceWalk.Captures.Where(c => c.Key == "polylines#").ToDictionary(c => c.QueueIndex);
        var edits = new List<Edit>();
        for (int i = 0; i < pointers.Length; i++)
        {
            if (pointers[i].Integer == 0) continue;
            if (pointers[i].TargetQueueIndex is not int slot || sourceWalker.Class(sourceWalk.Queue[slot])?.Name != "SurfaceContourData"
                || !spans.TryGetValue(slot, out var field) || field.Offset != sourceWalk.QueueStart[slot])
                throw new Fail("unknown surface contour payload");
            int next = slot + 1 < sourceWalk.QueueStart.Count ? sourceWalk.QueueStart[slot + 1] : end;
            // Both layouts store counted polylines of three doubles per point.
            edits.Add(new(arrays[i].Offset, arrays[i].Offset + sizeof(int), source.AsSpan(field.Offset, next - field.Offset).ToArray()));
        }
        return Apply(new PayloadInput(target), 0, target.Length, edits);
    }

    private static void RekeyArchive(byte[] payload, List<WideBlockWalker.ArchiveKey> keys)
    {
        // The older reader registers positive keys in order. Removing the uncut curves leaves gaps.
        var mapping = new Dictionary<uint, uint>();
        foreach (var key in keys)
            if (key.Owned && !mapping.TryAdd(key.Key, (uint)mapping.Count + 3))
                throw new Fail("duplicate archive key " + key.Key);
        foreach (var key in keys)
        {
            if (!mapping.TryGetValue(key.Key, out uint replacement))
                throw new Fail("unresolved archive key " + key.Key);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(key.Offset), replacement);
        }
    }

    /// <summary>
    /// The rewritten payload: the root fields, then the queued objects in the order of the target
    /// pointer fields (breadth-first over the recorded field groups), with the objects of dropped
    /// classes left out. Each object's bytes are its own source range with its own edits.
    /// </summary>
    private static byte[] Assemble(Context c, int offset, int objectEnd, bool materialize)
    {
        int n = c.ObjectStarts.Count;
        if (n == 0) return ApplyEdits(c.D, offset, objectEnd, CollectionsMarshal.AsSpan(c.Edits), materialize);
        int rootEnd = c.ObjectStarts[0];
        var bySlot = new List<Edit>?[n + 1];
        foreach (var edit in c.Edits)
        {
            int slot = edit.Slot is int objectSlot ? objectSlot + 1 : 0;
            if (edit.Slot is null && n > 0)
            {
                // an insertion exactly at an object start belongs to the object before it (its
                // trailing default fields), so it is looked up with a strict comparison
                bool insertion = edit.Start == edit.End;
                int lo = 0, hi = n - 1, found = -1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    bool atOrBefore = insertion ? c.ObjectStarts[mid] < edit.Start : c.ObjectStarts[mid] <= edit.Start;
                    if (atOrBefore) { found = mid; lo = mid + 1; }
                    else hi = mid - 1;
                }
                slot = found + 1;
            }
            (bySlot[slot] ??= []).Add(edit);
        }

        var order = new List<int>();
        var emitted = new bool[n];
        void Children(int slot)
        {
            if (!c.Groups.TryGetValue(slot, out var groups)) return;
            foreach (var group in groups.OrderBy(g => g.Key).ThenBy(g => g.Seq))
                for (int i = group.Start; i < group.End; i++)
                    if (!c.Queue[i].Dropped && !emitted[i])
                    {
                        emitted[i] = true;
                        order.Add(i);
                    }
        }
        Children(-1);
        for (int i = 0; i < order.Count; i++) Children(order[i]);

        int length = EditedLength(rootEnd - offset, CollectionsMarshal.AsSpan(bySlot[0]));
        foreach (int q in order)
        {
            int end = q + 1 < n ? c.ObjectStarts[q + 1] : objectEnd;
            length = checked(length + EditedLength(end - c.ObjectStarts[q], CollectionsMarshal.AsSpan(bySlot[q + 1])));
        }
        var output = PayloadBuffer(length, materialize);
        int written = ApplyTo(c.D, offset, rootEnd, CollectionsMarshal.AsSpan(bySlot[0]), output, materialize);
        foreach (int q in order)
        {
            int start = c.ObjectStarts[q];
            int end = q + 1 < n ? c.ObjectStarts[q + 1] : objectEnd;
            written += ApplyTo(c.D, start, end, CollectionsMarshal.AsSpan(bySlot[q + 1]),
                materialize ? output.AsSpan(written) : default, materialize);
        }
        return output;
    }

    private static int EditedLength(int length, ReadOnlySpan<Edit> edits)
    {
        foreach (var edit in edits)
            length = checked(length + edit.Replacement.Length - (edit.End - edit.Start));
        return length;
    }

    /// <summary>The bytes <c>[start, end)</c> with the edits applied (insertions sort before the replacement that starts at the same place).</summary>
    private static byte[] Apply(PayloadInput data, int start, int end, List<Edit> edits) =>
        ApplyEdits(data, start, end, CollectionsMarshal.AsSpan(edits));

    private static byte[] PayloadBuffer(int length, bool materialize)
    {
        if (length < 0 || length > Array.MaxLength) throw new Fail("rewritten payload size");
        return materialize ? new byte[length] : [];
    }

    private static byte[] ApplyEdits(PayloadInput data, int start, int end, Span<Edit> edits, bool materialize = true)
    {
        var output = PayloadBuffer(EditedLength(end - start, edits), materialize);
        ApplyTo(data, start, end, edits, output, materialize);
        return output;
    }

    // Each caller owns the range of edits and discards it after writing the bytes: it is sorted in place.
    private static int ApplyTo(PayloadInput data, int start, int end, Span<Edit> edits, Span<byte> output, bool materialize)
    {
        SortEdits(edits);
        int at = 0, source = start;
        foreach (var e in edits)
        {
            int gap = e.Start - source;
            if (gap < 0 || e.End < e.Start || e.End > end) throw new Fail("overlapping edits");
            if (materialize) data.CopyTo(source, output.Slice(at, gap));
            at += gap;
            if (materialize) e.Replacement.AsSpan().CopyTo(output[at..]);
            at += e.Replacement.Length;
            source = e.End;
        }
        if (materialize) data.CopyTo(source, output.Slice(at, end - source));
        return at + (end - source);
    }

    private static void SortEdits(Span<Edit> edits)
    {
        // The edits are added as the bytes are read, so they come nearly in order: an insertion sort moves few of them, and
        // it keeps the order of equal ones as the ordering by two keys did. A loop also stays in compiled code in the
        // browser, where the ordering of a list of structs by its keys runs through the interpreter.
        for (int i = 1; i < edits.Length; i++)
        {
            var edit = edits[i];
            int j = i - 1;
            for (; j >= 0 && After(edits[j], edit); j--) edits[j + 1] = edits[j];
            edits[j + 1] = edit;
        }

        // an edit that starts later, or a replacement against an insertion at the same place
        static bool After(Edit a, Edit b) => a.Start > b.Start || a.Start == b.Start && a.End > a.Start && !(b.End > b.Start);
    }

    /// <summary>The edits in the order they apply to <c>[start, end)</c> and the length of the result, without the bytes.</summary>
    private sealed record PayloadPlan(Edit[] Edits, int Length);

    private static PayloadPlan PlanEdits(int start, int end, List<Edit> edits)
    {
        var ordered = edits.ToArray();
        SortEdits(ordered);
        int source = start;
        int length = 0;
        foreach (var edit in ordered)
        {
            int gap = edit.Start - source;
            if (gap < 0 || edit.End < edit.Start || edit.End > end) throw new Fail("overlapping edits");
            length = checked(length + gap + edit.Replacement.Length);
            source = edit.End;
        }
        return new(ordered, checked(length + (end - source)));
    }

    private byte[] EncodedTag(int id)
    {
        ref byte[]? encoded = ref CollectionsMarshal.GetValueRefOrAddDefault(_encodedTags, id, out _);
        if (encoded is null)
        {
            encoded = new byte[sizeof(ushort)];
            BinaryPrimitives.WriteUInt16LittleEndian(encoded, (ushort)id);
        }
        return encoded;
    }

    private Plan PlanOf(int sourceClass)
    {
        if (_plans.TryGetValue(sourceClass, out var plan)) return plan;
        if (!_tagMap.TryGetValue(sourceClass, out int targetClass))
            throw new Fail("class " + (_source.GetValueOrDefault(sourceClass)?.Name ?? sourceClass.ToString()) + " without a 2022 counterpart");
        var source = Chain(_source, sourceClass);
        var target = Chain(_target, targetClass);
        var index = new Dictionary<(string, string), int>();
        for (int i = 0; i < target.Length; i++) index[(target[i].Declaring.Name, target[i].Field.Name)] = i;
        string TargetName(string declaring, string field) =>
            !_forReader && !index.ContainsKey((declaring, field)) && TryRenamed(declaring, field, out var rename) ? rename.Name : field;
        var sourceKeys = source.Select(s => (s.Declaring.Name, TargetName(s.Declaring.Name, s.Field.Name))).ToHashSet();
        var targetIndex = source.Select(s => index.GetValueOrDefault((s.Declaring.Name, TargetName(s.Declaring.Name, s.Field.Name)), -1)).ToArray();
        // Revit 2024 widened some 32-bit fields to 64 bits under a new name ("m_id" became "m_id64", "m_otherInt" "m_otherInt64"):
        // a 64-bit source field takes the place of the 32-bit 2022 field of the name without the "64", when the file has no field of that name
        var narrow = new bool[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            var (declaring, field) = source[i];
            int at = field.Name.LastIndexOf("64", StringComparison.Ordinal);
            if (targetIndex[i] >= 0 || field.Type != 11 || at < 0) continue;
            string legacy = field.Name.Remove(at, 2);
            if (sourceKeys.Contains((declaring.Name, legacy)) || !index.TryGetValue((declaring.Name, legacy), out int k)
                || target[k].Field.Type is not (4 or 5) || target[k].Field.Mods != field.Mods) continue;
            targetIndex[i] = k;
            narrow[i] = true;
        }
        // A renamed source field takes the place of its target name when the source has no field of that name.
        for (int i = 0; i < source.Length; i++)
        {
            var (declaring, field) = source[i];
            if (targetIndex[i] < 0 || target[targetIndex[i]].Field.Name == field.Name
                || !TryRenamed(declaring.Name, field.Name, out var rename) || !rename.Narrow) continue;
            var t = target[targetIndex[i]];
            if (field.Type != 11 || t.Field.Type is not (4 or 5) || t.Field.Mods != field.Mods)
                throw new Fail($"renamed field {declaring.Name}.{field.Name} does not fit {t.Declaring.Name}.{t.Field.Name}");
            for (int other = 0; other < i; other++)
                if (targetIndex[other] == targetIndex[i]) throw new Fail($"renamed field {declaring.Name}.{field.Name} is claimed twice");
            narrow[i] = true;
        }
        // A field the target declares in another class of the chain (a base class renamed between
        // the releases): match it by its own name when the type and modifiers agree and it is the
        // only free target field of that name.
        if (!_forReader)
        {
            var claimed = new HashSet<int>(targetIndex.Where(k => k >= 0));
            var unmatched = Enumerable.Range(0, source.Length).Where(i => targetIndex[i] < 0).ToList();
            foreach (int i in unmatched)
            {
                var field = source[i].Field;
                string targetName = TargetName(source[i].Declaring.Name, field.Name);
                if (unmatched.Count(j => TargetName(source[j].Declaring.Name, source[j].Field.Name) == targetName) != 1) continue;
                int candidate = -1;
                for (int t = 0; t < target.Length; t++)
                {
                    if (claimed.Contains(t) || target[t].Field.Name != targetName) continue;
                    if (target[t].Field.Type != field.Type || target[t].Field.Mods != field.Mods) continue;
                    if (candidate >= 0) { candidate = -2; break; }
                    candidate = t;
                }
                if (candidate < 0) continue;
                targetIndex[i] = candidate;
                claimed.Add(candidate);
            }
        }
        var present = target.Select(t => sourceKeys.Contains((t.Declaring.Name, t.Field.Name))).ToArray();
        for (int i = 0; i < source.Length; i++)
            if (targetIndex[i] >= 0) present[targetIndex[i]] = true;
        // the fields both classes have are stored in another order (Revit 2024 and later store many classes in a changed order)
        var kept = targetIndex.Where(k => k >= 0).ToArray();
        bool reordered = kept.Zip(kept.Skip(1), (a, b) => b < a).Any(x => x);
        return _plans[sourceClass] = new Plan(source, target, targetIndex, present, reordered, narrow);
    }

    private static (SchemaClass Declaring, SchemaField Field)[] Chain(Dictionary<int, SchemaClass> classes, int id)
    {
        var order = new List<SchemaClass>();
        for (int guard = 0; id != 0 && guard < 64; guard++)
        {
            if (!classes.TryGetValue(id, out var c)) throw new Fail("class " + id + " has no schema");
            order.Add(c);
            id = c.Base;
        }
        order.Reverse();
        return order.SelectMany(c => c.Fields.Where(f => f.Stored).Select(f => (c, f))).ToArray();
    }

    private void ReadObject(Context c, int sourceClass)
    {
        if (sourceClass < 0)
        {
            int layout = -1 - sourceClass;
            if (_entityFields is null || layout >= _entityFields.Length || _entityFields[layout] is not { } entityFields)
                throw new Fail("entity schema fields are not known");
            foreach (var field in entityFields) ReadField(c, "ESBlob", field, 0);
            return;
        }
        if (c.Cutting)
        {
            foreach (var (declaring, field) in Chain(_source, sourceClass)) ReadField(c, declaring.Name, field, 0);
            return;
        }
        ReadFields(c, sourceClass, 0);
    }

    /// <summary>The fields of an object or inline structure compared with the 2022 class: cut, inserted, or (when the common fields are stored
    /// in another order) rewritten in the order of the 2022 class.</summary>
    private void ReadFields(Context c, int sourceClass, int depth)
    {
        string sourceName = _source[sourceClass].Name;
        if (!_forReader && !_targetByName.ContainsKey(sourceName) && ProjectedClasses.TryGetValue(sourceName, out var projected))
        {
            ReadProjectedClass(c, sourceClass, projected.SubField, depth);
            return;
        }
        var plan = PlanOf(sourceClass);
        bool projectBrowserMap = !_forReader && sourceName == "BrowserOrganizationTracking"
            && plan.Source.Any(f => f.Field.Name == "m_currentBrOrgTypeToBrOrgMap")
            && !plan.Target.Any(f => f.Field.Name == "m_currentBrOrgTypeToBrOrgMap");
        bool projectEsUnit = !_forReader && sourceName == "ESField"
            && plan.Target.Any(f => f.Field.Name == "m_unitType")
            && !plan.Source.Any(f => f.Field.Name == "m_unitType");
        bool composeFields = plan.Reordered || projectBrowserMap || projectEsUnit;
        // The legacy analytical classes regenerate from their own curve or surface. Their geometry steps
        // and geometry table must be cleared together when the target does not have the new step class.
        bool clearAnalyticalGeometry = depth == 0 && (sourceName switch
        {
            "AnalyticalMember" => _clearAnalyticalMemberGeometry,
            "AnalyticalPanel" => _clearAnalyticalPanelGeometry,
            _ => false,
        });
        if (composeFields) c.NeedsValidation = true;
        int regionStart = c.Pos, regionEdits = c.Edits.Count;
        var spans = composeFields ? new (int Start, int End, int EditFrom, int EditTo)[plan.Source.Length] : null;
        (byte First, byte Last)? includedBarEnds = null;
        Dictionary<int, long>? browserOrganizations = null;
        string? esSpec = null;
        byte[] MissingField(int index)
        {
            var target = plan.Target[index];
            if (projectEsUnit && target.Field.Name == "m_unitType")
                return BitConverter.GetBytes((int)LegacyEsUnit(esSpec));
            if (browserOrganizations is not null && target.Declaring.Name == "BrowserOrganizationTracking"
                && target.Field is { Type: 14, Mods: 0, Ref: int reference }
                && _target.GetValueOrDefault(reference)?.Name == "ElementId")
            {
                int kind = target.Field.Name switch
                {
                    "m_currentBrOrgViews" => 0,
                    "m_currentBrOrgSheets" => 1,
                    "m_currentBrOrgSchedules" => 3,
                    _ => -1,
                };
                if (kind >= 0)
                {
                    long id = browserOrganizations.GetValueOrDefault(kind, -1);
                    c.DropReferences?.Add(id);
                    if (id > 0 && _droppedElements.Contains((ulong)id)) id = -1;
                    if (_targetIdentifierWidth == 4 && (id < int.MinValue || id > uint.MaxValue))
                        throw new Fail("id beyond 32 bits: " + id);
                    return TargetElementId(id);
                }
            }
            if (includedBarEnds is { } ends && target.Declaring.Name == "RebarInstBase"
                && target.Field is { Type: 1, Mods: 0 })
            {
                if (target.Field.Name == "m_includeFirstBar") return [ends.First];
                if (target.Field.Name == "m_includeLastBar") return [ends.Last];
            }
            return DefaultFor(c, target);
        }

        int last = -1, lastQueuing = -1;
        for (int i = 0; i < plan.Source.Length; i++)
        {
            int k = plan.TargetIndex[i];
            int start = c.Pos, editFrom = c.Edits.Count, queued = c.Queue.Count;
            var (declaring, field) = plan.Source[i];
            if (k < 0)
            {
                // a field the 2022 class does not have: read with the source grammar and cut out
                bool readEsSpec = projectEsUnit && field.Name == "m_specTypeId";
                if (readEsSpec) c.LastForgeText = null;
                c.Cutting = true;
                ReadField(c, declaring.Name, field, depth);
                c.Cutting = false;
                if (readEsSpec) esSpec = c.LastForgeText;
                if (projectBrowserMap && field.Name == "m_currentBrOrgTypeToBrOrgMap")
                    browserOrganizations = ReadBrowserOrganizations(c.D.AsSpan(start, c.Pos - start), field);
                if (declaring.Name == "RebarInstBase" && field is { Name: "m_includedBars", Type: 1, Mods: 0x50 }
                    && c.Pos > start + 4)
                    includedBarEnds = (c.D[start + 4], c.D[c.Pos - 1]);
                if (depth == 0 && c.Slot == -1 && declaring.Name == "RebarSystemBase"
                    && field is { Name: "m_totalVolume", Type: 7, Mods: 0 })
                    c.RebarSystemVolume = c.D.AsSpan(start, 8).ToArray();
                if (plan.Source[i].Declaring.Name == "ParamDef" && plan.Source[i].Field.Name == "m_groupTypeId" && c.LastForgeText is { } cutGroup)
                    c.GroupElementId = ParameterGroupElementIds.GetValueOrDefault(cutGroup, -1);
                c.Edits.RemoveRange(editFrom, c.Edits.Count - editFrom);
                c.Edits.Add(new(start, c.Pos, []));
                continue;
            }
            if (!composeFields)
            {
                for (int j = last + 1; j < k; j++)
                    if (!plan.TargetPresent[j]) c.Edits.Add(new(start, start, MissingField(j), c.Slot));
                last = Math.Max(last, k);
                editFrom = c.Edits.Count;
            }
            c.Narrow = plan.Narrow[i];
            if (depth == 0) c.FieldKey = k;
            if (clearAnalyticalGeometry && declaring.Name == "Element" && field.Type == 14 && field.Mods == 1
                && field.Name is "m_geomSteps" or "m_pGeomTable")
            {
                c.Cutting = true;
                ReadField(c, declaring.Name, field, depth);
                c.Cutting = false;
                c.Edits.Add(new(start, c.Pos, new byte[4]));
                c.NeedsValidation = true;
            }
            else if (plan.Target[k].Field.Name != plan.Source[i].Field.Name
                && TryRenamed(plan.Source[i].Declaring.Name, plan.Source[i].Field.Name, out var projection)
                && projection.SubField is { } subField && k >= 0)
                ReadProjectedField(c, plan.Source[i].Field, subField, depth);
            else
                ReadField(c, declaring.Name, field, depth, plan.Target[k].Field);
            c.Narrow = false;
            if (depth == 0 && plan.Source[i].Declaring.Name == "ParamDef" && plan.Source[i].Field.Name == "m_groupTypeId" && c.LastForgeText is { } group)
                c.GroupElementId = ParameterGroupElementIds.GetValueOrDefault(group, -1);
            if (spans != null) spans[i] = (start, c.Pos, editFrom, c.Edits.Count);
            if (c.Queue.Count != queued)
            {
                // the objects of the pointers follow in the order of the fields; at the top level
                // the queue is put into the order of the target fields when the payload is assembled
                if ((_forReader || depth > 0) && k < lastQueuing) throw new Fail("pointer fields change their order");
                if (depth == 0 && k < lastQueuing) c.NeedsValidation = true;
                if (k >= 0)
                {
                    if (!c.Groups.TryGetValue(c.Slot, out var groups)) c.Groups[c.Slot] = groups = [];
                    groups.Add((c.FieldKey, queued, c.Queue.Count, c.GroupSeq++));
                }
                lastQueuing = k;
            }
        }
        if (spans == null)
        {
            for (int j = last + 1; j < plan.Target.Length; j++)
                if (!plan.TargetPresent[j]) c.Edits.Add(new(c.Pos, c.Pos, MissingField(j), c.Slot));
            return;
        }
        var bySource = new int[plan.Target.Length];
        Array.Fill(bySource, -1);
        for (int i = 0; i < plan.Source.Length; i++)
            if (plan.TargetIndex[i] >= 0) bySource[plan.TargetIndex[i]] = i;
        var composed = new MemoryStream();
        for (int j = 0; j < plan.Target.Length; j++)
        {
            if (bySource[j] < 0) { composed.Write(MissingField(j)); continue; }
            var (start, end, from, to) = spans[bySource[j]];
            if (from == to) composed.Write(c.D.AsSpan(start, end - start));
            else composed.Write(ApplyEdits(c.D, start, end, CollectionsMarshal.AsSpan(c.Edits).Slice(from, to - from)));
        }
        c.Edits.RemoveRange(regionEdits, c.Edits.Count - regionEdits);
        c.Edits.Add(new(regionStart, c.Pos, composed.ToArray(), c.Slot));
    }

    private static UnitType LegacyEsUnit(string? spec)
    {
        // ForgeTypeId identity excludes the version suffix.
        int version = spec?.IndexOf('-') ?? -1;
        string? name = version < 0 ? spec : spec![..version];
        return name switch
        {
            "" => UnitType.UT_Undefined,
            "autodesk.spec:custom" => UnitType.UT_Custom,
            "autodesk.spec.aec:angle" => UnitType.UT_Angle,
            "autodesk.spec.aec:length" => UnitType.UT_Length,
            "autodesk.spec.aec.structural:force" => UnitType.UT_Force,
            "autodesk.spec.aec.structural:linearForce" => UnitType.UT_LinearForce,
            "autodesk.spec.aec.structural:linearMoment" => UnitType.UT_LinearMoment,
            "autodesk.spec.aec.structural:moment" => UnitType.UT_Moment,
            "autodesk.spec.aec.structural:stress" => UnitType.UT_Stress,
            // shortcut: only verified legacy equivalents are mapped. Extend when another spec has a verified equivalent.
            _ => throw new Fail($"ESField spec '{spec ?? "<missing>"}' has no known legacy unit"),
        };
    }

    private Dictionary<int, long> ReadBrowserOrganizations(ReadOnlySpan<byte> data, SchemaField field)
    {
        if (field is not { Type: 14, Mods: 0x50, Ref: int pairId } || !_source.TryGetValue(pairId, out var pair)
            || pair.Base != 0 || pair.Fields.Where(f => f.Stored).ToArray() is not
                [{ Name: "first", Type: 4, Mods: 0 }, { Name: "second", Type: 14, Mods: 0, Ref: int idRef }]
            || idRef != _sourceIdentifier || data.Length < sizeof(uint))
            throw new Fail("browser organization map layout");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count == uint.MaxValue) count = 0;
        int itemWidth = sizeof(int) + _sourceWidth;
        if (data.Length != sizeof(uint) + (long)count * itemWidth)
            throw new Fail("browser organization map length");
        var organizations = new Dictionary<int, long>();
        for (int at = sizeof(uint); at < data.Length; at += itemWidth)
        {
            int kind = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
            var value = data[(at + sizeof(int))..];
            long id = _sourceWidth == 8 ? BinaryPrimitives.ReadInt64LittleEndian(value) : BinaryPrimitives.ReadInt32LittleEndian(value);
            if (!organizations.TryAdd(kind, id)) throw new Fail("duplicate browser organization kind");
        }
        return organizations;
    }


    /// <summary>Reads one field of an inline structure as the target field: the other fields of the
    /// source structure are read only to keep the grammar and cut (the 2027 reference id key holds
    /// the 2023 tagged element as its first field, the rest has no counterpart).</summary>
    /// <summary>Reads a source class through one of its sub-objects as the target class (the 2027
    /// schema usage entry is the 2023 stored schema plus the data around it).</summary>
    private void ReadProjectedClass(Context c, int sourceClass, string subField, int depth)
    {
        foreach (var (declaring, field) in Chain(_source, sourceClass))
        {
            if (field.Name == subField)
            {
                ReadField(c, declaring.Name, field, depth);
                continue;
            }
            int start = c.Pos;
            c.Cutting = true;
            ReadField(c, declaring.Name, field, depth);
            c.Cutting = false;
            c.Edits.RemoveAll(e => e.Start >= start);
            c.Edits.Add(new(start, c.Pos, []));
        }
    }

    private void ReadProjectedField(Context c, SchemaField field, string subField, int depth)
    {
        if (field.Ref is not int inlineClass) throw new Fail("projected field without a class");
        foreach (var (declaring, nested) in Chain(_source, inlineClass))
        {
            if (nested.Name == subField)
            {
                ReadField(c, declaring.Name, nested, depth);
                continue;
            }
            int start = c.Pos;
            c.Cutting = true;
            ReadField(c, declaring.Name, nested, depth);
            c.Cutting = false;
            c.Edits.RemoveAll(e => e.Start >= start);
            c.Edits.Add(new(start, c.Pos, []));
        }
    }

    private bool IsMissingTargetClass(string name) =>
        !_targetByName.ContainsKey(name) && _source.Values.Any(c => c.Name == name);

    private static int Take(Context c, int n)
    {
        if (n < 0 || c.Pos + (long)n > c.End) throw new Fail("end of payload");
        int p = c.Pos;
        c.Pos += n;
        return p;
    }

    private static uint U32(Context c) => c.D.UInt32(Take(c, 4));

    private void ReadField(Context c, string? declaring, SchemaField f, int depth, SchemaField? targetField = null)
    {
        c.FieldDeclaring = declaring;
        c.FieldName = f.Name;
        int hi = f.Mods >> 4;
        if (hi == 6) { ReadScalar(c, declaring, f, depth); return; }
        if (hi == 1)
        {
            bool outerFixed = c.InFixedArray;
            c.InFixedArray = true;
            for (int i = 0; i < (f.Fixed ?? 0); i++) ReadScalar(c, declaring, f, depth);
            c.InFixedArray = outerFixed;
            return;
        }
        if (hi == 5)
        {
            int countAt = Take(c, 4);
            uint n = c.D.UInt32(countAt);
            if (n == 0xFFFFFFFF) n = 0;
            if (n > FixedNumericArrayLayout.IteratedItemLimit)
            {
                int width = targetField is null ? 0 : FixedNumericArrayLayout.CompatibleItemWidth(_source, f, _target, targetField);
                if (width == 0) throw new Fail("count");
                long bytes = (long)n * width;
                if (bytes > c.End - c.Pos) throw new Fail("end of payload");
                Take(c, (int)bytes);
                return;
            }
            if (f.Type is 1 or 2 && (f.Mods & 15) == 0) { Take(c, (int)n); return; }
            uint kept = n;
            if (_uniqueElementSlots is int slots && !c.Cutting && IsUniqueElementSlot(declaring, f)
                && f.Type == 14 && f.Mods == 0x50 && f.Ref == _sourceIdentifier)
                kept = Math.Min(n, (uint)slots);
            int before = c.Dropped;
            bool pruneQueuedItems = (declaring, f.Name) is ("NOBLE_SecondaryDataStorage", "m_data")
                or ("NobleDocWarnings", "m_nobleWarningsMap");
            bool prunePropagationItems = !c.Cutting && _legacyPropagationRule is int ruleClass
                && declaring == "PropagationFilterData" && f is { Name: "m_data", Type: 14, Mods: 0x50 } && f.Ref == ruleClass;
            bool outer = c.InArray, outerDeep = c.DeepInArray, outerDrop = c.DropItem;
            bool outerDroppable = c.Droppable, outerFixed = c.InFixedArray;
            int outerIndex = c.ArrayItemIndex;
            c.InArray = true;
            c.DeepInArray = true;
            c.Droppable = true;
            c.InFixedArray = false;
            int itemsDropped = 0;
            for (uint i = 0; i < kept; i++)
            {
                c.ArrayItemIndex = (int)i;
                int itemStart = c.Pos, itemQueue = c.Queue.Count, droppedBeforeItem = c.Dropped;
                c.DropItem = false;
                ReadScalar(c, declaring, f, depth);
                // Revit 2023 cannot register the later AtomAddLayerShadowCleanPair rule (1568).
                if (prunePropagationItems && c.D.UInt16(c.Pos - sizeof(ushort)) == 1568)
                    c.DropItem = true;
                if (c.DropItem && (pruneQueuedItems || c.Queue.Count == itemQueue))
                {
                    // Remove the entire invalid item, including any object it queued.
                    c.Edits.RemoveAll(e => e.Start > itemStart || (e.Start == itemStart && e.End > itemStart));
                    c.Edits.Add(new(itemStart, c.Pos, []));
                    for (int j = itemQueue; j < c.Queue.Count; j++)
                        c.Queue[j] = (c.Queue[j].Tag, true);
                    c.NeedsValidation |= c.Queue.Count != itemQueue;
                    c.Dropped = droppedBeforeItem;
                    itemsDropped++;
                }
            }
            c.DropItem = outerDrop;
            c.InArray = outer;
            c.DeepInArray = outerDeep;
            c.Droppable = outerDroppable;
            c.InFixedArray = outerFixed;
            c.ArrayItemIndex = outerIndex;
            if (kept != n)
            {
                int trailing = Take(c, checked((int)(n - kept) * _sourceWidth));
                c.Edits.Add(new(trailing, c.Pos, []));
            }
            if (c.Dropped > before || itemsDropped > 0 || kept != n)
                c.Edits.Add(new(countAt, countAt + 4, BitConverter.GetBytes(kept - (uint)(c.Dropped - before) - (uint)itemsDropped)));
            return;
        }
        ReadScalar(c, declaring, f, depth);
    }

    private void ReadScalar(Context c, string? declaring, SchemaField f, int depth)
    {
        if (++c.Steps > c.StepLimit) throw new Fail("step budget");
        switch (f.Type)
        {
            case 1: case 2:
            {
                int p = Take(c, 1);
                if (!c.Cutting && declaring == "ColorFillData" && f.Name == "m_bByRange")
                    c.LastByRange = c.D[p];
                return;
            }
            case 3: Take(c, 2); return;
            case 4: case 5: case 6: Take(c, 4); return;
            case 7: Take(c, 8); return;
            case 11:
            {
                int p = Take(c, 8);
                if (c.Narrow && !c.Cutting)
                {
                    long value = c.D.Int64(p);
                    if (value < int.MinValue || value > uint.MaxValue) throw new Fail("value beyond 32 bits");
                    c.Edits.Add(new(p, p + 8, BitConverter.GetBytes(unchecked((int)value))));
                }
                return;
            }
            case 10:
            {
                // ARuntimeClassRef: a u16 class tag
                int p = Take(c, 2);
                if (!c.Cutting)
                {
                    int tag = c.D.UInt16(p);
                    if (tag != 0) c.Edits.Add(new(p, p + 2, EncodedTag(_tagMap.GetValueOrDefault(tag, UnknownTag))));
                }
                return;
            }
            case 8:
            {
                uint len = U32(c);
                if (2L * len > c.End - c.Pos) throw new Fail("text length");
                int p = Take(c, 2 * (int)len);
                if (declaring == "ForgeTypeId" && f.Name == "m_typeId")
                    c.LastForgeText = System.Text.Encoding.Unicode.GetString(c.D.AsSpan(p, 2 * (int)len));
                return;
            }
            case 9: Take(c, 16); return;
            case 13:
            {
                if (f.Args is not { Count: 1 } args || args[0].Fixed is not int count) throw new Fail("template field");
                var item = args[0] with { Mods = (byte)(args[0].Mods & 15) };
                for (int i = 0; i < count; i++) ReadScalar(c, declaring, item, depth);
                return;
            }
            case 14: ReadReference(c, declaring, f, depth); return;
            default: throw new Fail("type " + f.Type);
        }
    }

    private void ReadReference(Context c, string? declaring, SchemaField f, int depth)
    {
        int lo = f.Mods & 15;
        if (lo == 3) { Take(c, 4); return; }
        if (lo is 1 or 2 or 4)
        {
            if (declaring == "ESEntity" && f.Name == "m_blob")
            {
                ReadEntityBlob(c);
                return;
            }
            int handleAt = Take(c, 4);
            if (c.D.UInt32(handleAt) == 0) return;
            int tagAt = c.Pos;
            Pointer(c, handleAt);
            if (!c.Cutting)
            {
                int objectTag = c.D.UInt16(tagAt);
                if (_tagMap.TryGetValue(objectTag, out int mapped) && mapped != 0
                    && f.Ref is int declared && _tagMap.TryGetValue(declared, out int declaredTarget) && declaredTarget != 0
                    && !IsKindOf(_target, mapped, declaredTarget))
                {
                    string key = (declaring ?? "?") + "." + f.Name + ": " + NameOfSource(objectTag) + " for " + NameOfTarget(declaredTarget);
                    PointerMismatches[key] = PointerMismatches.GetValueOrDefault(key) + 1;
                }
            }
            return;
        }
        if (f.Ref is int reference)
        {
            if (reference == _sourceIdentifier)
            {
                int p = Take(c, _sourceWidth);
                bool narrow = _sourceWidth == 8 && _targetIdentifierWidth == 4;
                if (!c.Cutting && (narrow || _droppedElements.Count > 0 || c.DropReferences != null))
                {
                    long id = _sourceWidth == 8 ? c.D.Int64(p) : c.D.UInt32(p);
                    if (narrow && _ids != null)
                    {
                        c.Edits.Add(new(p, p + _sourceWidth, BitConverter.GetBytes(_ids.Key(id))));
                        return;
                    }
                    c.DropReferences?.Add(id);
                    if (!narrow && _droppedElements.Count == 0) return;
                    bool dangling = id > 0 && _droppedElements.Contains((ulong)id);
                    // The index, rather than the value, identifies a unique document setting.
                    bool slot = IsUniqueElementSlot(declaring, f);
                    if (dangling && c.LegacyHostedLoad && declaring == "ElemPick" && f.Name == "m_elemId")
                        throw new Fail("the analytical load or boundary condition has no host in the target");
                    if (dangling && c.Droppable && c.DeepInArray && !c.InFixedArray && !slot)
                    {
                        c.DropItem = true;
                        c.DiagDropItem++;
                        c.Edits.Add(new(p, p + _sourceWidth, TargetElementId(-1)));
                        return;
                    }
                    if (dangling && (!c.DeepInArray || c.InFixedArray || slot))
                    {
                        id = -1;
                        c.DiagMinusOne++;
                    }
                    long maximum = _forReader ? int.MaxValue : uint.MaxValue;
                    if (narrow && (id < int.MinValue || id > maximum)) throw new Fail("id beyond 32 bits: " + id);
                    if (narrow || (dangling && id == -1))
                        c.Edits.Add(new(p, p + _sourceWidth, TargetElementId(id)));
                }
                return;
            }
            if (depth > 40) throw new Fail("depth");
            if (c.Cutting) { foreach (var (d, field) in Chain(_source, reference)) ReadField(c, d.Name, field, depth + 1); }
            else
            {
                bool outer = c.InArray;
                c.InArray = false;
                ReadInline(c, reference, depth);
                c.InArray = outer;
            }
            return;
        }
        {
            int handleAt = Take(c, 4);
            if (c.D.UInt32(handleAt) == 0xFFFFFFFF) Pointer(c, handleAt);
        }
    }

    private byte[] TargetElementId(long id) =>
        _targetIdentifierWidth == 8 ? BitConverter.GetBytes(id) : BitConverter.GetBytes(unchecked((int)id));

    private static bool IsUniqueElementSlot(string? declaring, SchemaField f) =>
        declaring == "UniqueElementsTracking" && f.Name == "m_elemIds";

    private void ReadInline(Context c, int sourceClass, int depth) => ReadFields(c, sourceClass, depth + 1);

    /// <summary>
    /// <c>ESEntity.m_blob</c> is an owned pointer whose class tag is not written: a null handle
    /// is no entity and nothing follows, behind <c>0xFFFFFFFF</c> stands the 16-byte GUID of the
    /// entity's schema and its values. The values are read by the fields of that schema (with the
    /// target widths for the classes they name) and queued like an owned object, so the value of
    /// the entity survives the downgrade; the handle and the GUID are kept as they are.
    /// </summary>
    private void ReadEntityBlob(Context c)
    {
        uint handle = U32(c);
        if (handle == 0) return;
        if (handle != uint.MaxValue || _entityFields is null || _entityIndexOf is null) throw new Fail("entity handle");
        var guid = new Guid(c.D.AsSpan(Take(c, 16), 16));
        if (!_entityIndexOf.TryGetValue(guid, out int layout) || layout < 0 || layout >= _entityFields.Length || _entityFields[layout] is null)
            throw new Fail("entity schema not stored");
        if (c.Queue.Count >= 1_000_000) throw new Fail("queue");
        c.Queue.Add((-1 - layout, false));
    }

    /// <summary>A pointer whose handle is not null: the u16 class tag follows, the object is queued.</summary>
    private void Pointer(Context c, int handleAt)
    {
        int tagAt = Take(c, 2);
        int tag = c.D.UInt16(tagAt);
        if (tag == 0) return;
        if (!_source.ContainsKey(tag)) throw new Fail("class tag " + tag);
        if (c.Queue.Count >= 1_000_000) throw new Fail("queue");
        if (c.Cutting) { c.Queue.Add((tag, true)); return; }
        if (_tagMap.TryGetValue(tag, out int target))
        {
            c.Queue.Add((tag, false));
            c.Edits.Add(new(tagAt, tagAt + 2, EncodedTag(target)));
            return;
        }
        c.Queue.Add((tag, true));
        c.Dropped++;
        // the element leaves its array, a single pointer becomes null
        c.Edits.Add(c.InArray ? new(handleAt, tagAt + 2, []) : new(handleAt, tagAt + 2, new byte[4]));
    }

    /// <summary>The shipped 2022 table keeps the legacy type reference of these fields (the class itself, or none); the class the 2022 stream
    /// names is the one given here (from the Formats/Latest stream), which is what an empty value of the field is made of.</summary>
    private static readonly Dictionary<(string, string), string> ExactReferences = new()
    {
        [("GroupAndParamsPair", "m_groupId")] = "ElementId",
        [("PlanViewRange2", "m_levelIds")] = "ElementId",
        [("IndependentTag", "m_taggedEntitiesCell")] = "TaggedEntitiesCell",
    };

    /// <summary>A target field the source release does not have takes this value instead of zero (the 2023 save writes -1).</summary>
    private static readonly Dictionary<(string Class, string Field), byte[]> DefaultValues = new()
    {
        [("GeomTable", "m_maxSafeTag")] = BitConverter.GetBytes(-1),
        [("GeomTable", "m_lastCheckedKingsUserModificationDate")] = BitConverter.GetBytes(-1),
        [("NumericRevisionSettings", "m_incrementSize")] = BitConverter.GetBytes(1),
        [("NumericRevisionSettings", "m_startNumber")] = BitConverter.GetBytes(1),
        [("AlphanumericRevisionSettings", "m_sequence")] = DefaultRevisionSequence(),
    };

    private static byte[] DefaultRevisionSequence()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(alphabet.Length);
        foreach (char letter in alphabet)
        {
            writer.Write(1);
            writer.Write((ushort)letter);
        }
        return stream.ToArray();
    }

    /// <summary>A field the target release renamed, and whether the 64-bit source scalar takes the place of a 32-bit target one.</summary>
    private readonly record struct RenamedField(string Name, bool Narrow, string? SubField = null);

    /// <summary>Fields renamed between releases; a name cannot be matched by the plain (declaring class, field name) rule.</summary>
    private static readonly Dictionary<(string Declaring, string Field), RenamedField> RenamedFields = new()
    {
        // The legacy diameter is the modeled diameter; the target has no separate nominal field.
        [("RebarBarType", "m_barModelDiameter")] = new("m_barDiameter", Narrow: false),
        // The contour label vectors are serialized as triples of doubles in both layouts.
        [("ContourLabelingElemCurveData", "m_textPosXYZ")] = new("m_textPos", Narrow: false),
        [("ContourLabelingElemCurveData", "m_textDirXYZ")] = new("m_textDir", Narrow: false),
        [("ContourLabelingElemCurveData", "m_textDirPerpXYZ")] = new("m_textDirPerp", Narrow: false),
        [("TreeItemData", "m_identifier")] = new("m_id", Narrow: true),
        [("TreeItemData", "m_parentOrOtherDataId")] = new("m_parentIdOrOtherData", Narrow: true),
        [("ESSchemaStorage", "m_schemaUsageMap")] = new("m_storedSchemas", Narrow: false),
        [("NumberingSchema", "m_formatSettings")] = new("m_minimumNumberOfDigits", Narrow: false, SubField: "m_minimumNumberOfDigits"),
    };

    /// <summary>The tag cells of 2027 became the tagged-entities cell of 2023 (only in the tag rewriter).</summary>
    private static readonly Dictionary<(string Declaring, string Field), RenamedField> TagRenamedFields = new()
    {
        [("ReferenceIdsCellBase", "m_references")] = new("m_taggedEntities", Narrow: false),
        [("ReferenceIdBase", "m_referenceIdKey")] = new("m_taggedId", Narrow: false, SubField: "m_hostOrLinkElemId"),
    };

    private static readonly Dictionary<string, string> TagRenamedClasses = new(StringComparer.Ordinal)
    {
        ["TagReferencesWithLeaderCell"] = "TaggedEntitiesCell",
        ["TagReferenceWithLeader"] = "TaggedElem",
    };

    /// <summary>Classes the target release renamed under the same shape (the ES schema pair).</summary>
    private static readonly Dictionary<string, string> RenamedClasses = new(StringComparer.Ordinal)
    {
        ["std::pair< GUIDvalue, SchemaUsageInfo >"] = "std::pair< GUIDvalue, ESSchema >",
    };

    /// <summary>A source class the target release has under another name and shape, read from one of its sub-objects.</summary>
    private sealed record ClassProjection(string TargetClass, string SubField);

    /// <summary>The 2027 schema usage entry carries the 2023 stored schema as its m_schema sub-object.</summary>
    private static readonly Dictionary<string, ClassProjection> ProjectedClasses = new(StringComparer.Ordinal)
    {
        ["SchemaUsageInfo"] = new("ESSchema", "m_schema"),
    };

    private bool TryRenamed(string declaring, string field, out RenamedField rename) =>
        RenamedFields.TryGetValue((declaring, field), out rename)
        || (_tagMapping && TagRenamedFields.TryGetValue((declaring, field), out rename));

    /// <summary>The built-in parameter group element ids of the group type ids a 2027 file stores.</summary>
    private static readonly Dictionary<string, int> ParameterGroupElementIds = new(StringComparer.Ordinal)
    {
        [""] = -1,
        ["autodesk.parameter.group:adskModelProperties-1.0.0"] = -5000165,
        ["autodesk.parameter.group:analysisResults-1.0.0"] = -5000161,
        ["autodesk.parameter.group:constraints-1.0.0"] = -5000119,
        ["autodesk.parameter.group:construction-1.0.0"] = -5000103,
        ["autodesk.parameter.group:data-1.0.0"] = -5000175,
        ["autodesk.parameter.group:dimensions-1.0.0"] = -5000101,
        ["autodesk.parameter.group:electricalEngineering-1.0.0"] = -5000110,
        ["autodesk.parameter.group:electricalLoads-1.0.0"] = -5000125,
        ["autodesk.parameter.group:general-1.0.0"] = -5000173,
        ["autodesk.parameter.group:graphics-1.0.0"] = -5000104,
        ["autodesk.parameter.group:identityData-1.0.0"] = -5000100,
        ["autodesk.parameter.group:ifc-1.0.0"] = -5000131,
        ["autodesk.parameter.group:materials-1.0.0"] = -5000105,
        ["autodesk.parameter.group:mechanical-1.0.0"] = -5000113,
        ["autodesk.parameter.group:overallLegend-1.0.0"] = -5000187,
        ["autodesk.parameter.group:primaryEnd-1.0.0"] = -5000213,
        ["autodesk.parameter.group:rebarSystemLayers-1.0.0"] = -5000143,
        ["autodesk.parameter.group:secondaryEnd-1.0.0"] = -5000214,
        ["autodesk.parameter.group:segmentsFittings-1.0.0"] = -5000205,
        ["autodesk.parameter.group:structural-1.0.0"] = -5000112,
        ["autodesk.parameter.group:structuralAnalysis-1.0.0"] = -5000128,
        ["autodesk.parameter.group:text-1.0.0"] = -5000123,
        ["autodesk.parameter.group:title-1.0.0"] = -5000149,
        ["autodesk.parameter.group:visibility-1.0.0"] = -5000186,
        ["autodesk.revit.group:structuralSectionGeometry-1.0.0"] = -5000225,
    };

    /// <summary>A default that depends on the object being read: the 2027 ParamDef names its
    /// parameter group by a group type id, the 2023 field wants the group element id; the 2027
    /// color fill entry has no lowest-range flag, the 2020 field marks the first entry of a
    /// by-range container (as the native files do).</summary>
    private byte[] DefaultFor(Context c, (SchemaClass Declaring, SchemaField Field) target)
    {
        if (target is { Declaring.Name: "EnergyAnalysisSchedule", Field.Name: "m_dayScheduleValues" } &&
            c.DailySchedules?.GetValueOrDefault(c.Slot) is { } schedule)
            return schedule;
        // The legacy inline settings need a positive increment and a nonempty sequence on upgrade.
        if (target.Declaring.Name == "AllProjectRevisions"
            && target.Field.Name is "m_numericRevisionSettings" or "m_alphanumericRevisionSettings"
            && target.Field.Ref is int revisionSettings)
            return Chain(_target, revisionSettings).SelectMany(field => Default(field)).ToArray();
        if (target.Declaring.Name == "ParamDef" && target.Field.Name == "m_groupElemId" && c.GroupElementId is int group)
            return BitConverter.GetBytes(group);
        if (target.Declaring.Name == "RebarSystemGStep" && target.Field is { Name: "m_totalVolume", Type: 7, Mods: 0 }
            && c.RebarSystemVolume is { } volume)
            return volume;
        if (target.Declaring.Name == "ColorFillData" && target.Field.Name == "m_bIsLowest")
            return [(byte)(c.LastByRange == 1 && c.ArrayItemIndex == 0 ? 1 : 0)];
        return Default(target);
    }

    /// <summary>The empty encoding of a 2022 field: zero counts, null pointers, zero scalars.</summary>
    internal byte[] DefaultOwnFields(int targetClass, IReadOnlySet<string> trueFlags)
    {
        var type = _target[targetClass];
        return type.Fields.Where(field => field.Stored).SelectMany(field =>
            trueFlags.Contains(field.Name) && field is { Type: 1, Mods: 0 }
                ? new byte[] { 1 }
                : Default((type, field))).ToArray();
    }

    private byte[] Default((SchemaClass Declaring, SchemaField Field) target, int depth = 0)
    {
        if ((target.Declaring.Name, target.Field.Name) is ("MEPAnalyticalModelCell", "m_baseElementId"))
            return TargetElementId(-1);
        if (DefaultValues.TryGetValue((target.Declaring.Name, target.Field.Name), out var value)) return value;
        var f = target.Field;
        int hi = f.Mods >> 4;
        if (hi is 5 or 6) return new byte[4];
        int one = DefaultScalarLength(target.Declaring, f, depth);
        return new byte[hi == 1 ? one * (f.Fixed ?? 0) : one];
    }

    private int DefaultScalarLength(SchemaClass declaring, SchemaField f, int depth)
    {
        if (depth > 12) throw new Fail("recursive default of " + f.Name);
        switch (f.Type)
        {
            case 1: case 2: return 1;
            case 3: return 2;
            case 4: case 5: case 6: case 8: return 4;
            case 7: case 11: return 8;
            case 10: return 2;
            case 9: return 16;
            case 13:
            {
                if (f.Args is not { Count: 1 } args || args[0].Fixed is not int count) throw new Fail("template field");
                return count * DefaultScalarLength(declaring, args[0] with { Mods = (byte)(args[0].Mods & 15) }, depth + 1);
            }
            case 14:
            {
                int lo = f.Mods & 15;
                if (lo != 0 || f.Ref is not int reference) return 4;
                if (ExactReferences.TryGetValue((declaring.Name, f.Name), out string? exact) && _targetByName.TryGetValue(exact, out int exactId))
                    reference = exactId;
                if (_target.TryGetValue(reference, out var c) && c.Name == "ElementId") return _targetIdentifierWidth;
                int length = 0;
                foreach (var entry in Chain(_target, reference)) length += Default(entry, depth + 1).Length;
                return length;
            }
            default: throw new Fail("type " + f.Type);
        }
    }
}
