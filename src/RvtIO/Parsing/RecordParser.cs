using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using RvtIO.Internal;
using RvtIO.Lookup;
using RvtIO.Model;

namespace RvtIO.Parsing;

internal static class RecordParser
{
    // Search only when entering a chunk or after losing alignment. Keep offsets relative to
    // the whole chunk: an isolated unknown record that ends at the boundary must start at zero.
    internal static int FindAnchoredR22Record(ReadOnlySpan<byte> chunk, IReadOnlySet<uint> knownIds, int start = 0)
    {
        if (start < 0) return -1;
        int limit = chunk.Length - 11;
        // the low byte of the class tag of the ElementHeader the file stores (0x3C and 0xF8 are those of the Revit 2022 and 2020 layouts)
        byte ownLow = (byte)TfBlockDeserializer.FileTagOf(1340);
        for (int position = start; position < limit; position++)
        {
            int nextMagic = chunk.Slice(position + 8, limit - position).IndexOfAny((byte)0x3C, (byte)0xF8, ownLow);
            if (nextMagic < 0) break;
            position += nextMagic;
            if (!TryReadR22Header(chunk, position, out uint elementId, out int recordSize))
                continue;
            int next = position + recordSize;
            if (knownIds.Contains(elementId)
                || (next == chunk.Length
                    ? position == 0
                    : TryReadR22Header(chunk, next, out _, out _)))
                return position;
        }
        return -1;
    }

    /// <param name="byVectors">False for the scan of a runtime without vector instructions, so a test reaches it on any machine.</param>
    internal static int FindAnchoredR25Record(ReadOnlySpan<byte> chunk, IReadOnlySet<uint> knownIds, int start = 0, bool byVectors = true)
    {
        if (start < 0) return -1;
        int position = start;
        int limit = chunk.Length - 19;
        if (byVectors && BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated)
        {
            // Each vector covers nine complete [element ID:4][zero padding:4] prefixes.
            const int startsPerVector = 9;
            ref byte first = ref MemoryMarshal.GetReference(chunk);
            for (; position <= limit - startsPerVector; position += startsPerVector)
            {
                var prefix = Vector128.LoadUnsafe(ref first, (nuint)position);
                uint zeros = Vector128.Equals(prefix, Vector128<byte>.Zero).ExtractMostSignificantBits();
                uint zeroWords = zeros & (zeros >> 1) & (zeros >> 2) & (zeros >> 3);
                uint candidates = ~zeroWords & (zeroWords >> 4);
                while (candidates != 0)
                {
                    int offset = position + BitOperations.TrailingZeroCount(candidates);
                    candidates &= candidates - 1;
                    if (chunk[offset + 15] == 0 && chunk[offset + 14] <= 7
                        && IsAnchoredR25Record(chunk, offset, knownIds))
                        return offset;
                }
            }
        }
        while (position < limit)
        {
            uint padding = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(position + 4)..]);
            if (padding != 0)
            {
                // No padding of four zeros covers its last byte that is not zero.
                position += 4 - BitOperations.LeadingZeroCount(padding) / 8;
                continue;
            }
            if (chunk[position + 15] == 0 && chunk[position + 14] <= 7 && IsAnchoredR25Record(chunk, position, knownIds))
                return position;
            position++;
        }
        return -1;
    }

    private static bool IsAnchoredR25Record(ReadOnlySpan<byte> chunk, int position, IReadOnlySet<uint> knownIds)
    {
        if (!TryReadR25Header(chunk, position, out uint elementId, out int recordSize)) return false;
        int next = position + recordSize;
        return knownIds.Contains(elementId)
            || (next == chunk.Length ? position == 0 : TryReadR25Header(chunk, next, out _, out _));
    }

    public static void ParseChunk(ReadOnlyMemory<byte> data, ParsingState state, PartitionChunks? source = null, int segment = 0,
        ElementRecordFieldStore? fieldStore = null, int firstRecord = 0, List<(int Start, int End)>? acceptedRanges = null)
    {
        ReadOnlySpan<byte> chunk = data.Span;
        int pos = FindAnchoredR22Record(chunk, state.AllKnownIds, firstRecord);
        // Attach the buffer only on the first write so empty records need no archive entry.
        var buffer = fieldStore != null && pos >= 0 ? new ElementRecord.ParsedFields() : null;
        while (pos >= 0 && pos + 12 <= chunk.Length)
        {
            if (TryReadR22Header(chunk, pos, out uint elemId, out int recordSize))
            {
                int next = pos + recordSize;
                if (acceptedRanges != null) AddRecordRange(acceptedRanges, pos, next);
                uint bodySize = BitConverter.ToUInt32(chunk[(pos + 4)..]);
                if (!state.Records.ContainsKey(elemId))
                {
                    ushort subclass = BitConverter.ToUInt16(chunk[(pos + 10)..]);
                    int bodyStart = pos + 12;
                    var body = data.Slice(bodyStart, (int)bodySize);
                    var rec = new ElementRecord { ElemId = elemId, Body = body, Subclass = subclass };
                    ExtractReferences(rec, buffer);
                    ExtractBodyParams(rec, buffer);
                    BlockParser.ExtractBlockStrings(chunk, bodyStart, next, elemId, state.ElemStrings);
                    state.Records[elemId] = rec;
                    // Extract after storing record (needs references for SymbolId validation)
                    BlockParser.ExtractFamilyInstanceTransform(chunk, bodyStart, next, elemId, state.FamilyInstanceTransforms, state.Records);
                    if (source?.StoredBlock(segment, pos + 12, body.Length) is { } stored)
                        rec.RetainBodyInScratch(stored);
                    if (fieldStore != null)
                    {
                        // Transform validation has consumed the references and the archive owns a copy.
                        rec.ArchiveFields(fieldStore);
                        buffer!.Clear();
                    }
                }
                pos = next;
                continue;
            }
            pos = FindAnchoredR22Record(chunk, state.AllKnownIds, pos + 1);
        }
    }

    /// <summary>Parse R25 records: [elemId:4][zero:4][hash:4][bodySize:4][body][bodySize:4]</summary>
    public static void ParseChunkR25(ReadOnlyMemory<byte> data, ParsingState state, PartitionChunks? source = null, int segment = 0,
        ElementRecordFieldStore? fieldStore = null, int firstRecord = 0, List<(int Start, int End)>? acceptedRanges = null)
    {
        ReadOnlySpan<byte> chunk = data.Span;
        int pos = FindAnchoredR25Record(chunk, state.AllKnownIds, firstRecord);
        while (pos >= 0 && pos + 20 <= chunk.Length)
        {
            if (TryReadR25Header(chunk, pos, out uint elemId, out int recordSize))
            {
                int next = pos + recordSize;
                if (acceptedRanges != null) AddRecordRange(acceptedRanges, pos, next);
                uint bodySize = BitConverter.ToUInt32(chunk[(pos + 12)..]);
                if (!state.Records.ContainsKey(elemId))
                {
                    int bodyStart = pos + 16;
                    int bodyEnd = next - sizeof(uint);
                    var body = data.Slice(bodyStart, (int)bodySize);
                    var rec = new ElementRecord { ElemId = elemId, Body = body, Subclass = 0 };
                    int elemBasePos = ExtractR25Header(rec);
                    state.ScannedReferenceIds.Add(elemId);

                    BlockParser.ExtractBlockStrings(chunk, bodyStart, bodyEnd, elemId, state.ElemStrings);
                    var stored = source?.StoredBlock(segment, bodyStart, body.Length);
                    if (stored is { } block) rec.RetainBodyInScratch(block);
                    // Wide scene elements use the schema walk. Only occasional lookups (e.g. family
                    // captions) need the legacy references. This layout keeps its partition bodies.
                    if (stored != null && fieldStore != null && !state.KeepExportProvenance
                        && state.ReadSourceSceneGeometry && state.WideSchema != null && !state.R22View)
                        rec.DeferR25References(fieldStore, elemBasePos);
                    else if (ReadR25References(body.Span, elemId, elemBasePos) is { } references)
                    {
                        rec.EditFields().References = references;
                        if (fieldStore != null) rec.ArchiveFields(fieldStore);
                    }
                    state.Records[elemId] = rec;
                }
                pos = next;
                continue;
            }
            pos = FindAnchoredR25Record(chunk, state.AllKnownIds, pos + 1);
        }
    }

    private static void AddRecordRange(List<(int Start, int End)> ranges, int start, int end)
    {
        // Keep each start so block recovery can discard a lookalike without also
        // discarding a real record at the lookalike's declared end.
        ranges.Add((start, end));
    }

    private static bool TryReadR22Header(ReadOnlySpan<byte> chunk, int position,
        out uint elementId, out int recordSize)
    {
        elementId = 0;
        recordSize = 0;
        if (position < 0 || position + 12 > chunk.Length) return false;
        uint candidateId = BitConverter.ToUInt32(chunk[position..]);
        uint bodySize = BitConverter.ToUInt32(chunk[(position + 4)..]);
        ushort magic = BitConverter.ToUInt16(chunk[(position + 8)..]);
        if (!ElementIdEncoding.IsSupported(candidateId)
            || !TfBlockDeserializer.IsRecordMagic(magic)
            || bodySize is 0 or >= 500_000
            || position + 12L + bodySize > chunk.Length
            // A record repeats its size behind the body. In a file read by its own layout, bytes that do not are no record: an element would
            // take the references of a table for its own.
            || TfBlockDeserializer.FileViewActive && BitConverter.ToUInt32(chunk[(position + 8 + (int)bodySize)..]) != bodySize)
            return false;
        elementId = candidateId;
        recordSize = 12 + (int)bodySize;
        return true;
    }

    private static bool TryReadR25Header(ReadOnlySpan<byte> chunk, int position,
        out uint elementId, out int recordSize)
    {
        elementId = 0;
        recordSize = 0;
        if (position < 0 || position + 20 > chunk.Length) return false;
        uint candidateId = BitConverter.ToUInt32(chunk[position..]);
        uint bodySize = BitConverter.ToUInt32(chunk[(position + 12)..]);
        if (!ElementIdEncoding.IsSupported(candidateId)
            || BitConverter.ToUInt32(chunk[(position + 4)..]) != 0
            || bodySize is <= 2 or >= 500_000
            || position + 20L + bodySize > chunk.Length
            || BitConverter.ToUInt32(chunk[(position + 16 + (int)bodySize)..]) != bodySize)
            return false;
        elementId = candidateId;
        recordSize = 20 + (int)bodySize;
        return true;
    }

    /// <summary>R25 Tf classId -> BuiltInCategory mapping.
    /// These are body topClassId values, NOT Formats/Latest rawIdx - they come from a combined
    /// global registry (Formats/Latest + ContentDocuments + runtime classes).
    /// Body prefix format: [topCid:2][0:4][FFFFFFFF:4] repeating at 10-byte stride.</summary>
    private static readonly Dictionary<ushort, int> R25ClassIdToCategory = new()
    {
        [0x1043] = -2000011, // OST_Walls (VWall - "Wall", "Glazed")
        [0x09B7] = -2000240, // OST_Levels (Level - "Level 1", "Roof Line")
        [0x09B8] = -2000220, // OST_Grids (Grid)
        [0x0E35] = -2001330, // OST_StructuralColumns (Column instances - "M_L-Anglel-Column")
    };

    /// <summary>Extract data from R25 record body (hierarchical Tf class sections).
    /// Body format: series of [TfClassId:u16][version:u32][fields...] sections.
    /// 0x02EF = Element base class marker: [0x02EF][ver=1][selfId:4][0:4][FFFFFFFF FFFFFFFF FFFFFFFF]
    /// then [assocLevelId:4][0:4][famId:4][0:4] etc. (8-byte element refs)</summary>
    private static int ExtractR25Header(ElementRecord rec)
    {
        var body = rec.Body.Span;
        if (body.Length < 4) return -1;

        ushort topClassId = BitConverter.ToUInt16(body.Slice(0));
        rec.Subclass = topClassId; // Store top-level Tf classId as subclass for classification

        if (R25ClassIdToCategory.TryGetValue(topClassId, out int catFromClass))
            rec.CategoryId = catFromClass;

        // Pattern: EF 02 [version:4=01000000] [selfId:4] [zero:4]
        int elemBasePos = -1;
        for (int i = 0; i + 10 <= body.Length; i += 2)
        {
            if (BitConverter.ToUInt16(body.Slice(i)) == 0x02EF)
            {
                uint ver = BitConverter.ToUInt32(body.Slice(i + 2));
                if (ver == 1)
                {
                    uint selfId = BitConverter.ToUInt32(body.Slice(i + 6));
                    if (selfId == rec.ElemId || ElementIdEncoding.IsSupported(selfId))
                    { elemBasePos = i; break; }
                }
            }
        }

        if (topClassId == 0 && body.Length >= 6)
        {
            int catId = BitConverter.ToInt32(body.Slice(2));
            if (catId < -1 && catId > -3_000_000)
                rec.CategoryId = catId;
        }

        // Category is a negative int32 in range (-3M, -1), typically after element refs
        if (rec.CategoryId == null && elemBasePos >= 0)
        {
            int searchStart = elemBasePos + 14;
            int searchEnd = Math.Min(body.Length - 4, searchStart + 200);
            for (int i = searchStart; i <= searchEnd; i += 2)
            {
                int val = BitConverter.ToInt32(body.Slice(i));
                if (val < -1 && val > -3_000_000)
                {
                    if (val <= -2000000 && val >= -2010000)
                    {
                        rec.CategoryId = val;
                        break;
                    }
                }
            }
        }

        // A record body has no anonymous bounding-box field that can be identified by
        // scanning for six doubles. Geometry bounds are decoded from the named
        // GRep.m_bBox / GRep.m_tightbBox schema fields instead.
        return elemBasePos;
    }

    /// <summary>Position of the ElementParents class tag (0x0548 in the Revit 2022 layout, the file's own number for a file read by its
    /// layout; a file without the class has no marker) before <paramref name="end"/>, or -1.</summary>
    private static int FindParentsMarker(ElementRecord rec, int end)
    {
        ushort marker = TfBlockDeserializer.FileTagOf(1352);
        if (marker == 0) return -1;
        var body = rec.Body.Span;
        if (HeaderParents(rec) is { } parents) return parents.TagAt < end ? parents.TagAt : -1;
        for (int i = ParentsSearchStart(rec); i < end; i++)
            if (BitConverter.ToUInt16(body.Slice(i)) == marker) return i;
        return -1;
    }

    /// <summary>The parent lists by the pointers of the header, in a file read by its own layout: a number of the header or of the outline
    /// that equals the class tag is not taken for it.</summary>
    private static (int TagAt, bool Outline)? HeaderParents(ElementRecord rec) =>
        !TfBlockDeserializer.FileViewActive || rec.Body.Length < 2 ? null
            : ElementHeaderCategory.FindParents(rec.Body.Span, HeaderIdentifiers(rec, TfBlockDeserializer.FileRegenEntry()?.Length ?? 14),
                TfBlockDeserializer.FileIdBytes);

    internal static List<uint>? ReadR25References(ReadOnlySpan<byte> body, uint elemId, int elemBasePos)
    {
        List<uint>? references = null;
        // The eight leading references after the element header and three null IDs take
        // precedence over earlier matches in the full, two-byte-aligned scan.
        if (elemBasePos >= 0)
        {
            int start = elemBasePos + 14 + 12;
            for (int i = start; i < start + 8 * 8 && i + 8 <= body.Length; i += 8)
                AddReference(body[i..], elemId, ref references);
        }
        for (int i = 0; i + 8 <= body.Length; i += 2)
            AddReference(body[i..], elemId, ref references);
        return references;

        static void AddReference(ReadOnlySpan<byte> pair, uint owner, ref List<uint>? result)
        {
            uint id = BitConverter.ToUInt32(pair);
            if (!ElementIdEncoding.IsSupported(id) || id == owner || BitConverter.ToUInt32(pair[4..]) != 0) return;
            result ??= [];
            if (!result.Contains(id)) result.Add(id);
        }
    }

    public static void ExtractReferences(ElementRecord rec, ElementRecord.ParsedFields? buffer = null)
    {
        var body = rec.Body.Span;
        int markerPos = FindParentsMarker(rec, body.Length - 2);

        int refStart;
        if (markerPos >= 0)
        {
            refStart = markerPos + 2;
        }
        else
        {
            // R20: no 0x0548 marker - find geometry doubles after entry section, then refs after doubles
            refStart = FindPostEntryGeomOffset(body);
            if (refStart < 0) return;
        }

        // The body of a file read by its own layout ends with its repeated size, which is no part of the lists. The Revit 2022 walk has
        // always gone to the end of the body.
        if (TfBlockDeserializer.FileViewActive) body = body[..Math.Max(0, body.Length - sizeof(uint))];
        if (refStart + 4 > body.Length) return;
        int count = BitConverter.ToInt32(body.Slice(refStart));
        // The Revit 2022 walk reads every list as 32-bit identifiers, also the third, which holds two-byte class tags.
        int idBytes = TfBlockDeserializer.FileIdBytes;
        var parts = TfBlockDeserializer.FileParentParts();

        // Six doubles can stand ahead of the lists, and the low half of the first can read as a count (0 included). In a file read by
        // its own layout the pointers of the header say whether they do; without them the lists start where they fill the record, and the
        // Revit 2022 walk goes by the count alone. The start right at the tag goes first: a record that ends in empty lists can be
        // filled from a later place too.
        bool? outline = HeaderParents(rec)?.Outline;
        // Where the pointers give the start, neither bytes behind the lists nor an incomplete last list matter.
        int listsAt = parts == null ? -1
            : outline is bool behindOutline ? refStart + (behindOutline ? 48 : 0)
            : ParentsEnd(body, refStart, parts) == body.Length ? refStart
            : ParentsEnd(body, refStart + 48, parts) == body.Length ? refStart + 48 : -1;
        // Where the outline stands does not depend on its numbers, whatever count the first one reads as.
        rec.ReferencesBehindDoubles = listsAt > refStart;
        if (listsAt >= 0) refStart = listsAt;
        else if (count < 0 || count > 10000 || refStart + 4 + count * idBytes > body.Length) refStart += 48;
        // Where the start is not known the walk may have begun inside the doubles: it is not held to the lists of the class then, and
        // with 32-bit identifiers takes every entry for one, as the Revit 2022 walk does.
        for (int index = 0; refStart + 4 <= body.Length && (listsAt < 0 || index < parts!.Length); index++)
        {
            var part = parts != null && index < parts.Length && (listsAt >= 0 || idBytes == 8 && parts[index].List) ? parts[index]
                : new(idBytes, List: true, Ids: true);
            if (!part.List)
            {
                refStart += part.Size;
                continue;
            }
            count = BitConverter.ToInt32(body.Slice(refStart));
            if (count < 0 || count > 10000 && listsAt < 0 || refStart + 4 + (long)count * part.Size > body.Length) break;
            refStart += 4;
            for (int i = 0; i < count && part.Ids; i++)
            {
                uint refId = idBytes == 8 ? unchecked((uint)TfBlockDeserializer.FileIdKey(BitConverter.ToInt64(body.Slice(refStart + i * 8))))
                    : BitConverter.ToUInt32(body.Slice(refStart + i * 4));
                if (refId > 0 && refId < 0xFFFFFF00) rec.EditFields(buffer).References.Add(refId);
            }
            refStart += count * part.Size;
        }
    }

    /// <summary>The end of the fields of ElementParents read from <paramref name="at"/>, or -1 where they do not fit into
    /// <paramref name="body"/>, the record without the repeated size that closes it. They fill the record when they end with it.</summary>
    private static int ParentsEnd(ReadOnlySpan<byte> body, int at, TfBlockDeserializer.ParentPart[] parts)
    {
        foreach (var part in parts)
        {
            if (!part.List)
            {
                at += part.Size;
                continue;
            }
            if (at + 4 > body.Length) return -1;
            int count = BitConverter.ToInt32(body.Slice(at));
            if (count < 0 || at + 4 + (long)count * part.Size > body.Length) return -1;
            at += 4 + count * part.Size;
        }
        return at <= body.Length ? at : -1;
    }

    /// <summary>
    /// For R20 bodies without 0x0548 marker: find the offset where geometry doubles start
    /// by scanning past 14-byte entries until sentinel, then looking for valid doubles.
    /// Returns the offset of the first valid double, or -1.
    /// </summary>
    private static int FindPostEntryGeomOffset(ReadOnlySpan<byte> body)
    {
        for (int pos = 2; pos + 14 <= body.Length; pos += 14)
        {
            int classId = BitConverter.ToUInt16(body.Slice(pos + 10));
            if (classId == 0 || classId == 0xFFFF)
            {
                for (int skip = pos + 14; skip + 48 <= body.Length; skip += 2)
                {
                    double d0 = BitConverter.ToDouble(body.Slice(skip));
                    if (!double.IsNaN(d0) && !double.IsInfinity(d0) && Math.Abs(d0) > 1e-6 && Math.Abs(d0) < 1e6)
                        return skip;
                }
                return -1;
            }
        }
        return -1;
    }

    public static void ExtractBodyParams(ElementRecord rec, ElementRecord.ParsedFields? buffer = null)
    {
        var body = rec.Body.Span;
        if (body.Length < 4) return;

        int markerPos = FindParentsMarker(rec, body.Length - 1);

        int entryLimit = markerPos >= 2 ? markerPos : body.Length;
        // A file of 64-bit identifiers stores its own entry: the element id first, the value 64 bits wide.
        var shape = TfBlockDeserializer.FileRegenEntry();
        int stride = shape?.Length ?? 14;

        // Entry layout of Revit 2022: [value:4][paramKey:4][fieldType:2][classId:2][flags:2]
        for (int pos = 2; pos + stride <= entryLimit; pos += stride)
        {
            long value, storedKey;
            int fieldType, classId;
            if (shape == null)
            {
                value = BitConverter.ToInt32(body.Slice(pos));
                storedKey = BitConverter.ToInt32(body.Slice(pos + 4));
                fieldType = BitConverter.ToUInt16(body.Slice(pos + 8));
                classId = BitConverter.ToUInt16(body.Slice(pos + 10));
            }
            else
            {
                value = ReadWide(body, pos + shape.ValueAt, shape.ValueWidth);
                storedKey = ReadWide(body, pos + shape.KeyAt, shape.KeyWidth);
                fieldType = BitConverter.ToUInt16(body.Slice(pos + shape.TypeAt));
                classId = BitConverter.ToUInt16(body.Slice(pos + shape.EpisodeAt));
            }
            if (classId == 0 || classId == 0xFFFF)
            {
                // CategoryId is stored as int32 right after the last valid 14-byte entry
                // When classId=0xFFFF, the entry itself contains: [categoryId:4][FF:4][FFFF:2][FFFF:2][FFFF:2]
                if (shape == null && classId == 0xFFFF && value is < -1 and > -3_000_000)
                    rec.CategoryId = (int)value;
                break;
            }

            int paramKey = shape == null ? (int)storedKey : TfBlockDeserializer.FileIdKey(storedKey);
            int? rawValue;
            if (shape == null) rawValue = (int)value;
            else
            {
                // Only a parameter known to store an ElementId may use a local key instead of a signed value.
                bool isElementId = paramKey < -1 && ApiParameterDefinitions.TryGetStorage(paramKey, out var storage)
                    && storage == StorageType.ElementId;
                rawValue = isElementId
                    ? (TfBlockDeserializer.TryGetFileIdKey(value, out int key) ? key : null)
                    : TfBlockDeserializer.NarrowScalar(value);
                if (rawValue == null && DiagnosticSink.IsActive)
                {
                    string reason = isElementId ? "no local element key" : "outside the signed 32-bit range";
                    DiagnosticSink.WriteLine($"Dropped regeneration history value {value} for element {rec.ElemId}, parameter {paramKey}: {reason}.");
                }
            }

            var fields = rec.EditFields(buffer);
            if (rawValue is int stored) fields.EntryValues.Add(stored);

            if (paramKey == -1)
            {
                if (rawValue is not (null or -1) && (fieldType == 3 || fieldType == 4))
                {
                    fields.BipParams.Add(new BipEntry(0, null, fieldType, rawValue));
                }
                continue;
            }

            // Filter out garbage keys:
            // - Negative keys outside valid BIP range (-2M..-1)
            // - 0xFFFFxxxx keys (classIdx values masquerading as paramKey)
            // - Positive keys that cannot be represented by the public ElementId model
            if (paramKey < 0 && (paramKey < -2_000_000 || paramKey >= -1 || (paramKey & unchecked((int)0xFFFF0000)) == unchecked((int)0xFFFF0000)))
                continue;
            BipNames.Lookup.TryGetValue(paramKey, out string? bipName);
            // Keep -1 as a valid value (InvalidElementId in Revit) instead of converting to null.
            // Only treat 0xFFFFFFFF as null for non-paramKey entries (schema values).
            int? intVal = rawValue;
            // ft=205 entries mark user params as writable (non-readonly)
            if (fieldType == 205 && paramKey > 0)
                fields.WritableParamIds.Add(paramKey);
            fields.BipParams.Add(new BipEntry(paramKey, bipName, fieldType, intVal));
        }

        // The header of a file of 64-bit identifiers has the category 8 bytes wide right behind the counted entries. The Revit 2022
        // layout above takes it only where the owner view, the second identifier behind it, is unset (its high half reads as class id 0xFFFF).
        if (shape != null && body.Length >= 2)
        {
            long at = HeaderIdentifiers(rec, stride);
            if (at + 24 <= body.Length && BitConverter.ToInt64(body.Slice((int)at)) is < -1 and > -3_000_000 and var category
                && BitConverter.ToInt64(body.Slice((int)at + 16)) < 0)
                rec.CategoryId = (int)category;
        }

        // Do not infer geometry from bytes following class id 0x0548
        // (ElementParents). That data is a class payload, not a bounding box.
    }

    /// <summary>Where the search for the ElementParents class tag starts. The tag of a file's own schema can equal two bytes of the
    /// identifiers in front of it, so there it starts behind the counted entries and the category, family, owner view and design option.</summary>
    internal static int ParentsSearchStart(ElementRecord rec)
    {
        if (!TfBlockDeserializer.FileViewActive || rec.Body.Length < 2) return 0;
        long behind = HeaderIdentifiers(rec, TfBlockDeserializer.FileRegenEntry()?.Length ?? 14) + 4L * TfBlockDeserializer.FileIdBytes;
        return behind < rec.Body.Length ? (int)behind : 0;
    }

    /// <summary>Position of the identifiers behind the counted entries of the header. The count is the 32 bits at the record start,
    /// whose low half is the subclass the record parser has taken.</summary>
    private static long HeaderIdentifiers(ElementRecord rec, int entryLength) =>
        2 + ((long)BitConverter.ToUInt16(rec.Body.Span) << 16 | rec.Subclass) * entryLength;

    private static long ReadWide(ReadOnlySpan<byte> body, int at, int width) =>
        width == 8 ? BitConverter.ToInt64(body.Slice(at)) : BitConverter.ToInt32(body.Slice(at));
}
