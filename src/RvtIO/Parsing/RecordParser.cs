using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using RvtIO.Internal;
using RvtIO.Lookup;

namespace RvtIO.Parsing;

internal static class RecordParser
{
    // Search only when entering a chunk or after losing alignment. Keep offsets relative to
    // the whole chunk: an isolated unknown record that ends at the boundary must start at zero.
    internal static int FindAnchoredR22Record(ReadOnlySpan<byte> chunk, IReadOnlySet<uint> knownIds, int start = 0)
    {
        if (start < 0) return -1;
        int limit = chunk.Length - 11;
        for (int position = start; position < limit; position++)
        {
            int nextMagic = chunk.Slice(position + 8, limit - position).IndexOfAny((byte)0x3C, (byte)0xF8);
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
            || magic is not (0x053C or 0x04F8)
            || bodySize is 0 or >= 500_000
            || position + 12L + bodySize > chunk.Length)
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
        int markerPos = -1;
        for (int i = 0; i < body.Length - 2; i++)
        {
            if (BitConverter.ToUInt16(body.Slice(i)) == 0x0548)
            { markerPos = i; break; }
        }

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

        if (refStart + 4 > body.Length) return;
        int count = BitConverter.ToInt32(body.Slice(refStart));

        if (count < 0 || count > 10000 || refStart + 4 + count * 4 > body.Length)
        {
            refStart += 48; // skip geometry doubles
            if (refStart + 4 > body.Length) return;
            count = BitConverter.ToInt32(body.Slice(refStart));
            if (count < 0 || count > 10000 || refStart + 4 + count * 4 > body.Length) return;
        }

        while (refStart + 4 <= body.Length)
        {
            count = BitConverter.ToInt32(body.Slice(refStart));
            if (count < 0 || count > 10000 || refStart + 4 + count * 4 > body.Length) break;
            refStart += 4;
            for (int i = 0; i < count; i++)
            {
                uint refId = BitConverter.ToUInt32(body.Slice(refStart + i * 4));
                if (refId > 0 && refId < 0xFFFFFF00) rec.EditFields(buffer).References.Add(refId);
            }
            refStart += count * 4;
            if (refStart + 4 > body.Length) break;
            int nextCount = BitConverter.ToInt32(body.Slice(refStart));
            if (nextCount < 0 || nextCount > 10000) break;
        }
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

        int markerPos = -1;
        for (int i = 0; i < body.Length - 1; i++)
            if (BitConverter.ToUInt16(body.Slice(i)) == 0x0548) { markerPos = i; break; }

        int entryLimit = markerPos >= 2 ? markerPos : body.Length;

        // Entry layout: [value:4][paramKey:4][fieldType:2][classId:2][flags:2]
        for (int pos = 2; pos + 14 <= entryLimit; pos += 14)
        {
            int rawValue = BitConverter.ToInt32(body.Slice(pos));
            int paramKey = BitConverter.ToInt32(body.Slice(pos + 4));
            int fieldType = BitConverter.ToUInt16(body.Slice(pos + 8));
            int classId = BitConverter.ToUInt16(body.Slice(pos + 10));
            if (classId == 0 || classId == 0xFFFF)
            {
                // CategoryId is stored as int32 right after the last valid 14-byte entry
                // When classId=0xFFFF, the entry itself contains: [categoryId:4][FF:4][FFFF:2][FFFF:2][FFFF:2]
                if (classId == 0xFFFF && rawValue < -1 && rawValue > -3_000_000)
                    rec.CategoryId = rawValue;
                break;
            }

            var fields = rec.EditFields(buffer);
            fields.EntryValues.Add(rawValue);

            if (paramKey == -1)
            {
                if (rawValue != -1 && (fieldType == 3 || fieldType == 4))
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

        // Do not infer geometry from bytes following class id 0x0548
        // (ElementParents). That data is a class payload, not a bounding box.
    }
}
