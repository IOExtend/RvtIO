using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>
/// Element table and element records of the releases whose element ids are 64-bit (the Revit 2022 layout stays in
/// <see cref="ElementExportIds"/> and <see cref="ElementHeaderCategory"/>). Every layout fact is read from the file's own
/// class schema (<see cref="FileSchema"/>) by class and field name; where the schema does not declare the expected shape
/// the result is null and nothing is guessed.
///
/// Global/ElemTable: u16 ElemTable class id, u32 count, then count ElemRec. ElemRec is the fixed concatenation of its
/// schema fields (m_history{m_originalElementId, m_creationDate, m_lastModificationDate, m_lastUserModificationDate},
/// m_id, m_OwningElementId, m_partitionId); the rows are in strictly increasing m_id order. Revit's UniqueId of a row is
/// the episode GUID episodes[count - 1 - m_creationDate] and m_originalElementId (see <see cref="ElementExportIds"/>).
///
/// Partition stream: read by its framing (<see cref="PartitionFraming"/>) where it holds, the header records being the channel-101
/// records and the blocks the channel-102 records of the project's own block; otherwise back-to-back items found by a
/// position-by-position walk. Every item opens with the 8-byte element id and closes with a 4-byte echo of its length, which is
/// what validates a candidate:
///   record  [id:8][size:4][ElementHeader class id:2 ...][size:4]                 (item length 16 + size)
///   block   [id:8][u32:4][size:4][class id:2 ...][size:4]                        (item length 20 + size)
/// The ElementHeader record opens with m_regenHistory (u32 count + count entries of the schema-declared fixed size), then
/// m_categroryId. The root class of an element is the class of its block whose class derives from Element and that lies
/// in a partition stream holding a header record of the same id (the stream also holds unrelated look-alike items, so a
/// foreign Element-derived block can sit in another stream). A value counts only when every record (block) of the id
/// agrees on it.
/// </summary>
internal static class WideElementRecords
{
    /// <summary>Byte width of the element id of this schema (ElemRec.m_id): 4 up to Revit 2023, 8 from Revit 2024; null otherwise.</summary>
    internal static int? IdWidth(FileSchema schema)
        => schema.ByName("ElemRec") is { } rec && FileSchema.SerializedFields(rec).FirstOrDefault(f => f.Name == "m_id") is { } id
           && schema.FieldSize(id) is (4 or 8) and int width && (SchemaRelease.IdWidth(schema.Release) is not int expected || expected == width) ? width : null;

    /// <summary>Reads the schema-declared rows without applying the public model's ID range.</summary>
    internal static List<ElemTableLayout.Row>? ParseElemTable(byte[] data, FileSchema schema)
    {
        var table = schema.ByName("ElemTable");
        var rec = schema.ByName("ElemRec");
        var history = schema.ByName("ElementHistory");
        if (table == null || rec == null || history == null) return null;
        var recFields = FileSchema.SerializedFields(rec);
        var historyFields = FileSchema.SerializedFields(history);
        if (table.Fields.Count == 0 || table.Fields[0].Name != "m_elemArr"
            || table.Fields[0].Ref != rec.Id || (table.Fields[0].Mods >> 4) != 5
            || !recFields.Select(f => f.Name).Order().SequenceEqual(
                new[] { "m_history", "m_id", "m_OwningElementId", "m_partitionId" }.Order())
            || !historyFields.Select(f => f.Name).SequenceEqual(
                new[] { "m_originalElementId", "m_creationDate", "m_lastModificationDate", "m_lastUserModificationDate" })
            || recFields.First(f => f.Name == "m_history").Ref != history.Id
            || schema.FixedSize(rec.Id) is not int length
            || IdWidth(schema) is not int width
            || schema.FieldSize(recFields.First(f => f.Name == "m_OwningElementId")) != width
            || schema.FieldSize(recFields.First(f => f.Name == "m_partitionId")) != 4
            || schema.FieldSize(historyFields[0]) != width || schema.FieldSize(historyFields[1]) != 4 || schema.FieldSize(historyFields[2]) != 4
            || schema.OffsetOf(rec.Id, "m_history") is not int historyAt
            || schema.OffsetOf(history.Id, "m_creationDate") is not int creationAt
            || schema.OffsetOf(history.Id, "m_lastModificationDate") is not int modificationAt
            || schema.OffsetOf(rec.Id, "m_id") is not int idAt
            || schema.OffsetOf(rec.Id, "m_OwningElementId") is not int ownerAt
            || schema.OffsetOf(rec.Id, "m_partitionId") is not int partitionAt
            || data.Length < ElemTableLayout.HeaderLength || LittleEndianBytes.U16(data, 0) != table.Id)
            return null;
        uint count = LittleEndianBytes.U32(data, 2);
        if (ElemTableLayout.HeaderLength + (long)count * length > data.Length) return null;

        var rows = new List<ElemTableLayout.Row>((int)count);
        long previous = -1;
        for (int i = 0; i < count; i++)
        {
            int at = ElemTableLayout.HeaderLength + i * length;
            long id = width == 8 ? LittleEndianBytes.I64(data, at + idAt) : LittleEndianBytes.U32(data, at + idAt);
            if (id <= previous) return null;
            previous = id;
            long original = width == 8 ? LittleEndianBytes.I64(data, at + historyAt) : LittleEndianBytes.U32(data, at + historyAt);
            long owner = width == 8 ? LittleEndianBytes.I64(data, at + ownerAt) : LittleEndianBytes.I32(data, at + ownerAt);
            rows.Add(new ElemTableLayout.Row(id, original, LittleEndianBytes.I32(data, at + historyAt + creationAt),
                LittleEndianBytes.I32(data, at + partitionAt), owner, LittleEndianBytes.I32(data, at + historyAt + modificationAt)));
        }
        return rows;
    }

    /// <summary>Header category and root class of the elements of the partition streams.</summary>
    internal sealed class Index
    {
        /// <summary>ElementHeader.m_categroryId per element id; the value is null when the id's records disagree or the
        /// value does not fit 32 bits. Ids without a record are absent.</summary>
        internal Dictionary<long, int?> HeaderCategories { get; } = new();

        /// <summary>ElementHeader.m_designOptionId per element id, with the same agreement rule as <see cref="HeaderCategories"/>.</summary>
        internal Dictionary<long, long?> HeaderDesignOptions { get; } = new();

        /// <summary>The outline the ElementHeader stores per element id (see <see cref="ElementHeaderCategory.ReadOutline"/>): a verdict when the
        /// records of the id agree it is there or agree there is none, null when they disagree or the structure was not read. Ids of a file whose
        /// schema does not have the header layout the reader relies on are absent.</summary>
        internal Dictionary<long, ElementHeaderBox?> HeaderBoundingBoxes { get; } = new();

        /// <summary>Class id (of the file's own schema) of the Element-derived block of the id; absent when the id has no
        /// such block or its blocks disagree.</summary>
        internal Dictionary<long, int> RootClasses { get; } = new();

        internal int Records { get; set; }
        internal int Blocks { get; set; }
        internal bool MissedRequiredRoot { get; set; }
        internal int CoveredRoots { get; set; }
    }

    /// <summary>The decoded bytes the position-by-position scan of a stream without framing holds in one array. A longer stream, which
    /// can exceed the longest array, is scanned in windows of this length.</summary>
    internal const int ScanWindow = 1 << 25;
    /// <summary>More bytes than any item the scan accepts: a window that is not the last leaves its end to the next one.</summary>
    internal const int MaxScanItem = 8_000_032;

    /// <summary>Walks every partition stream (each given as its decoded chunks, which are concatenated) and collects,
    /// for the ids in <paramref name="wanted"/>, the ElementHeader category and the Element-derived block class.
    /// A stream whose entry in <paramref name="framed"/> is set is read by its framing instead: the header records are the
    /// channel-101 records and the blocks the channel-102 records of the project's own block, and the documents of loaded
    /// families are not read. Null when the schema does not declare the expected ElementHeader shape.</summary>
    internal static Index? BuildIndex(
        IReadOnlyList<IReadOnlyList<byte[]>> streams, FileSchema schema, IReadOnlySet<uint> wanted,
        Action<uint, byte[], int, int, int>? onRootBlock = null, IReadOnlyList<PartitionFraming.Framed?>? framed = null,
        ElementIdMap? ids = null)
        => ReadRoots(streams, schema, wanted, onRootBlock, framed, ids, collectMetadata: true);

    /// <summary>Visits the selected root classes with the same per-partition element-header check as the index.
    /// When <paramref name="requiredClass"/> is supplied, verifies that every wanted owner has an indexed root
    /// and every retained framed copy can be classified. Blocks of a required class need a same-partition header.</summary>
    internal static bool VisitRoots(
        IReadOnlyList<IReadOnlyList<byte[]>> streams, FileSchema schema, IReadOnlySet<uint> wanted, Predicate<int> readClass,
        Action<uint, byte[], int, int, int> onRootBlock, IReadOnlyList<PartitionFraming.Framed?>? framed, ElementIdMap? ids,
        Predicate<int>? requiredClass = null)
        => ReadRoots(streams, schema, wanted, onRootBlock, framed, ids, collectMetadata: false, readClass, requiredClass)
            is { MissedRequiredRoot: false } index && (requiredClass == null || index.CoveredRoots == wanted.Count);

    private static Index? ReadRoots(
        IReadOnlyList<IReadOnlyList<byte[]>> streams, FileSchema schema, IReadOnlySet<uint> wanted,
        Action<uint, byte[], int, int, int>? onRootBlock, IReadOnlyList<PartitionFraming.Framed?>? framed,
        ElementIdMap? ids, bool collectMetadata, Predicate<int>? readClass = null, Predicate<int>? requiredClass = null)
        => Scan(streams, schema,
            id => ids == null ? id is >= 0 and <= uint.MaxValue && wanted.Contains((uint)id)
                : ids.TryGetKey(id, out int key) && wanted.Contains((uint)key),
            onRootBlock == null ? null : (id, buf, off, size, cls, _) => onRootBlock(ids == null ? (uint)id : (uint)ids.Key(id), buf, off, size, cls),
            framed, collectMetadata, readClass, requiredClass: requiredClass);

    /// <summary>Indexes serialized element IDs. Each root callback receives a payload offset in its supplied buffer
    /// and the framed partition number when available. For a fully framed document the preview can inspect
    /// the complete index before the first root callback. The selection must stay fixed during the scan.
    /// When borrowing the scan buffer, consume the root payload before returning from the callback.</summary>
    internal static Index? BuildIndexWithPartitions(
        IReadOnlyList<IReadOnlyList<byte[]>> streams, FileSchema schema, Func<long, bool> wanted,
        Action<long, byte[], int, int, int, int?>? onRootBlock, IReadOnlyList<PartitionFraming.Framed?>? framed = null,
        Action<Index>? beforeFramedRoots = null, bool borrowRootBuffer = false, int scanWindow = ScanWindow)
        => Scan(streams, schema, wanted, onRootBlock, framed, collectMetadata: true, readClass: null, beforeFramedRoots,
            borrowRootBuffer, scanWindow);

    private static Index? Scan(
        IReadOnlyList<IReadOnlyList<byte[]>> streams, FileSchema schema, Func<long, bool> wanted,
        Action<long, byte[], int, int, int, int?>? onRootBlock, IReadOnlyList<PartitionFraming.Framed?>? framed,
        bool collectMetadata, Predicate<int>? readClass, Action<Index>? beforeFramedRoots = null, bool borrowRootBuffer = false,
        int scanWindow = ScanWindow, Predicate<int>? requiredClass = null)
    {
        if (framed != null && framed.Count != streams.Count) throw new ArgumentException("one framing entry per stream", nameof(framed));
        var header = schema.ByName("ElementHeader");
        var element = schema.ByName("Element");
        if (header == null || element == null || header.Fields.Count < 2
            || header.Fields[0].Name != "m_regenHistory" || header.Fields[1].Name != "m_categroryId"
            || schema.FieldSize(header.Fields[1]) is not (4 or 8)
            || IdWidth(schema) is not int width
            || schema.Get(header.Fields[0].Ref) is not { Fields.Count: 1 } regen
            || regen.Fields[0].Name != "m_historyMap" || (regen.Fields[0].Mods >> 4) != 5
            || schema.FixedSize(regen.Fields[0].Ref) is not int entry)
            return null;

        int categoryWidth = schema.FieldSize(header.Fields[1])!.Value;
        var outlineTags = collectMetadata ? OutlineTags(schema, header, categoryWidth) : null;
        int max = schema.Classes.Keys.Max();
        var isElement = new bool[max + 1];
        foreach (int id in schema.Classes.Keys) isElement[id] = schema.IsSubclassOf(id, element.Id);
        var known = new bool[max + 1];
        foreach (int id in schema.Classes.Keys) known[id] = true;

        // For a preview keep positions, never payloads. Retain every partition-local match, even
        // when duplicate roots disagree on class and the final index has no class for that owner.
        var pending = beforeFramedRoots != null && onRootBlock != null && framed != null
            && framed.All(frame => frame?.IdWidth == width)
            ? new List<(int Position, int Class)>?[streams.Count] : null;
        var scanBuffer = framed == null ? null : new PartitionFraming.SegmentBuffer();
        void ReadRoot(PartitionFraming.Framed frame, PartitionFraming.ProjectItem item, int cls)
        {
            var (data, start, _) = frame.Bytes(item, out _, boundUncachedRead: true, buffer: borrowRootBuffer ? scanBuffer : null);
            onRootBlock!((long)item.Owner, data, start + width + 8, item.Length - width - 12, cls, frame.Partition);
        }

        var index = new Index();
        var conflictCategory = new HashSet<long>();
        var conflictDesignOption = new HashSet<long>();
        var conflictClass = new HashSet<long>();
        var coveredRoots = requiredClass != null ? new HashSet<long>() : null;
        void MergeRootClass(long id, int cls)
        {
            if (cls < 0 || !index.RootClasses.TryAdd(id, cls) && index.RootClasses[id] != cls)
                conflictClass.Add(id);
        }

        byte[]? windowBuffer = null;
        for (int s = 0; s < streams.Count; s++)
        {
            var frame = framed?[s] is { } f && f.IdWidth == width ? f : null;
            var recordIds = new HashSet<long>();
            // Only unframed scans can encounter a block before its header.
            var blockClasses = collectMetadata && frame == null ? new Dictionary<long, int>() : null;
            bool Anchor(long id)
            {
                index.Records++;
                if (!wanted(id)) return false;
                recordIds.Add(id);
                return collectMetadata;
            }
            void Header(byte[] buf, int p, int size, long id)
            {
                if (Anchor(id))
                    RecordCategory(buf, p + width - 8, size, categoryWidth, entry, id, index, conflictCategory,
                        conflictDesignOption, outlineTags);
            }
            bool RecordBlockClass(long id, int cls)
            {
                index.Blocks++;
                if (!isElement[cls]) return false;
                bool selected = readClass?.Invoke(cls) != false;
                if ((!selected && coveredRoots == null) || !wanted(id)) return false;
                if (frame != null)
                {
                    if (!recordIds.Contains(id))
                    {
                        if (requiredClass?.Invoke(cls) == true) index.MissedRequiredRoot = true;
                        return false;
                    }
                    coveredRoots?.Add(id);
                    if (!selected) return false;
                    if (collectMetadata) MergeRootClass(id, cls);
                }
                else if (!selected) return false;
                else if (blockClasses != null)
                    blockClasses[id] = blockClasses.TryGetValue(id, out int prior) && prior != cls ? -1 : cls;
                return true;
            }
            if (frame == null)
            {
                var input = new ChunkedInput(streams[s]);
                var rootBlocks = onRootBlock == null ? null : new List<(long Id, long At, int Size, int Class)>();
                for (long at = 0; at < input.Length;)
                {
                    int length = (int)Math.Min(scanWindow, input.Length - at);
                    var (buf, from) = input.Window(at, length, ref windowBuffer);
                    long windowAt = at - from;
                    int end = from + length;
                    int stop = windowAt + end == input.Length ? end : end - MaxScanItem;
                    at = windowAt + Walk(buf, from, end, stop, header.Id, width, known, wanted, Header, (_, p, size, id, cls) =>
                    {
                        if (RecordBlockClass(id, cls)) rootBlocks?.Add((id, windowAt + p, size, cls));
                    });
                    if (windowAt + end == input.Length) break;
                }
                if (rootBlocks != null)
                    foreach (var (id, at, size, cls) in rootBlocks)
                        if (recordIds.Contains(id))
                        {
                            var (data, start) = input.Bytes(at, width + 12 + size);
                            onRootBlock!(id, data, start + width + 8, size, cls, null);
                        }
                        else if (requiredClass?.Invoke(cls) == true) index.MissedRequiredRoot = true;
            }
            else
            {
                foreach (var item in frame.Items)
                {
                    if (item.Channel != 101 || item.Length < width + 16 || item.Owner > long.MaxValue) continue;
                    long owner = (long)item.Owner;
                    if (owner > uint.MaxValue && !wanted(owner)) continue;
                    if (frame.ReadBodyClass(item) != header.Id || !Anchor(owner)) continue;
                    var (data, start, _) = frame.Bytes(item, out _, boundUncachedRead: true, buffer: scanBuffer);
                    RecordCategory(data, start + width - 8, item.Length - width - 8, categoryWidth, entry, owner,
                        index, conflictCategory, conflictDesignOption, outlineTags);
                }

                // Headers are indexed first. A root body is only read for the callback, in saved order.
                // Framed offsets are 64-bit even though one record must fit in an array.
                for (int i = 0; i < frame.Items.Count; i++)
                {
                    var item = frame.Items[i];
                    if (item.Channel != 102 || item.Owner > long.MaxValue) continue;
                    long owner = (long)item.Owner;
                    if (owner > uint.MaxValue && !wanted(owner)) continue;
                    int cls = item.Length >= width + 20 ? frame.ReadBodyClass(item) : -1;
                    if (cls < 0 || cls >= known.Length || !known[cls])
                    {
                        // A readable copy satisfies owner coverage, but cannot rule out a connection in this copy.
                        if (requiredClass != null && wanted(owner)) index.MissedRequiredRoot = true;
                        continue;
                    }
                    if (!RecordBlockClass(owner, cls) || onRootBlock == null) continue;
                    if (pending != null) (pending[s] ??= []).Add((i, cls));
                    else ReadRoot(frame, item, cls);
                }
            }
            if (blockClasses != null)
                foreach (var (id, cls) in blockClasses)
                    if (recordIds.Contains(id)) MergeRootClass(id, cls);
        }
        foreach (long id in conflictCategory) index.HeaderCategories[id] = null;
        foreach (long id in conflictDesignOption) index.HeaderDesignOptions[id] = null;
        foreach (long id in conflictClass) index.RootClasses.Remove(id);
        if (pending != null)
        {
            beforeFramedRoots!(index);
            for (int s = 0; s < pending.Length; s++)
            {
                if (pending[s] is not { } roots) continue;
                var frame = framed![s]!;
                foreach (var (position, cls) in roots)
                    ReadRoot(frame, frame.Items[position], cls);
            }
        }
        index.CoveredRoots = coveredRoots?.Count ?? 0;
        return index;
    }

    /// <summary>The position-by-position scan: every candidate whose length echo holds is a header record or a block (item start, size, id).
    /// Reads the bytes of <paramref name="b"/> from <paramref name="p"/> to <paramref name="n"/> and starts no item at or after
    /// <paramref name="stop"/>. Returns the position it reached.</summary>
    private static int Walk(byte[] b, int p, int n, int stop, int headerId, int w, bool[] known, Func<long, bool> wanted,
        Action<byte[], int, int, long> header, Action<byte[], int, int, long, int> block)
    {
        while (p < stop && p + w + 12 <= n)
        {
            long id = w == 8 ? LittleEndianBytes.I64(b, p) : LittleEndianBytes.U32(b, p);
            if (id < 0 || id > uint.MaxValue && !wanted(id)) { p++; continue; }

            uint size = LittleEndianBytes.U32(b, p + w);
            if (LittleEndianBytes.U16(b, p + w + 4) == headerId && size >= 8 && size < 4_000_000
                && p + w + 8L + size <= n && LittleEndianBytes.U32(b, p + w + 4 + (int)size) == size)
            {
                header(b, p, (int)size, id);
                p += w + 8 + (int)size;
                continue;
            }

            uint blockSize = LittleEndianBytes.U32(b, p + w + 4);
            ushort cls = LittleEndianBytes.U16(b, p + w + 8);
            if (blockSize >= 8 && blockSize < 8_000_000 && cls < known.Length && known[cls]
                && p + w + 12L + blockSize <= n && LittleEndianBytes.U32(b, p + w + 8 + (int)blockSize) == blockSize)
            {
                block(b, p, (int)blockSize, id, cls);
                p += w + 12 + (int)blockSize;
                continue;
            }
            p++;
        }
        return p;
    }

    /// <summary>
    /// The class tags that m_pBBox and m_parents carry in the records of this file (its own class numbers), or null when the header of the schema
    /// is not the one the outline reader relies on: the ids, m_viewRules, m_abFlags4Bytes and m_classDef in front of the two pointers, in this order,
    /// and the two classes by name.
    /// </summary>
    private static (int Outline, int Parents)? OutlineTags(FileSchema schema, FileSchema.Class header, int idWidth)
    {
        string[] expected =
        [
            "m_regenHistory", "m_categroryId", "m_familyId", "m_ownerViewId", "m_designOptionId", "m_unplacedOwnerId", "m_miscId",
            "m_viewRules", "m_abFlags4Bytes", "m_classDef", "m_pBBox", "m_parents",
        ];
        if (header.Fields.Count != expected.Length || !header.Fields.Select(f => f.Name).SequenceEqual(expected)) return null;
        for (int i = 1; i <= 6; i++)
            if (schema.FieldSize(header.Fields[i]) != idWidth) return null;
        if (header.Fields[8].Type != 4 || header.Fields[10].Type != 0x0E || (header.Fields[10].Mods & 0x0F) == 0
            || header.Fields[11].Type != 0x0E || (header.Fields[11].Mods & 0x0F) == 0)
            return null;
        return schema.ByName("Outline") is { } outline && schema.ByName("ElementParents") is { } parents ? (outline.Id, parents.Id) : null;
    }

    private static void RecordCategory(byte[] b, int p, int size, int categoryWidth, int entry, long id, Index index, HashSet<long> conflict,
        HashSet<long> conflictDesignOption, (int Outline, int Parents)? outlineTags)
    {
        // payload starts at p + 12 with the class id; m_regenHistory: u32 count + count * entry; then m_categroryId (8 bytes)
        uint count = LittleEndianBytes.U32(b, p + 14);
        long categoryAt = p + 18L + count * entry;
        int? value = null;
        if (categoryAt + categoryWidth <= p + 12L + size)
        {
            long raw = categoryWidth == 8 ? LittleEndianBytes.I64(b, (int)categoryAt) : LittleEndianBytes.I32(b, (int)categoryAt);
            if (raw >= int.MinValue && raw <= int.MaxValue) value = (int)raw;
        }
        if (index.HeaderCategories.TryGetValue(id, out var prior)) { if (prior != value) conflict.Add(id); }
        else index.HeaderCategories[id] = value;
        // m_familyId, m_ownerViewId, m_designOptionId follow the category and have its width (ids)
        long optionAt = categoryAt + 3L * categoryWidth;
        long? option = null;
        if (optionAt + categoryWidth <= p + 12L + size)
            option = categoryWidth == 8 ? LittleEndianBytes.I64(b, (int)optionAt) : LittleEndianBytes.I32(b, (int)optionAt);
        if (index.HeaderDesignOptions.TryGetValue(id, out var priorOption)) { if (priorOption != option) conflictDesignOption.Add(id); }
        else index.HeaderDesignOptions[id] = option;
        if (outlineTags is var (outlineTag, parentsTag))
            ElementHeaderCategory.Merge(index.HeaderBoundingBoxes, id,
                categoryAt + categoryWidth <= p + 12L + size
                    ? ElementHeaderCategory.ReadOutline(b, categoryAt, p + 12L + size, categoryWidth, outlineTag, parentsTag,
                        withRegenOnly: value == ElementHeaderCategory.FramingCategory) : null);
    }
}
