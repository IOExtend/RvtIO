using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static class WallWidthExtractor
{
    public static void Extract(ParsingState state)
    {
        var wallIds = new HashSet<uint>();
        foreach (var (id, record) in state.Records)
            if (record.CategoryId == -2000011) wallIds.Add(id);

        var blockGridWidths = ExtractFromBlocks(state, wallIds);
        ExtractFromGrid(state);
        ExtractFromBlockGrid(state, wallIds, blockGridWidths);
    }

    /// <summary>Extract wall widths from 0xFFFF block Tf data (half-width anchor pattern).</summary>
    private static Dictionary<uint, (double Width, int Coordinates)> ExtractFromBlocks(ParsingState state, HashSet<uint> wallIds)
    {
        var wallTypeWidths = state.WallTypeWidths;
        var elemBipDoubles = state.ElemBipDoubles;

        var wallInstWidths = new Dictionary<uint, (double width, uint typeId)>(); // instanceId to (width, typeId)
        var blockGridWidths = new Dictionary<uint, (double Width, int Coordinates)>();
        // A record of a file read by its own layout starts with the file's own class tag.
        bool fileView = TfBlockDeserializer.FileViewActive;
        ushort ownMagic = fileView ? TfBlockDeserializer.SignatureTag(1340) : (ushort)0x053C;
        if (wallIds.Count != 0)
        {
            PartitionChunks.ScanReadOnlyInOrder(state.NonRecordChunks, ScanChunk);
            PartitionChunks.ScanReadOnlyInOrder(state.RecordChunks, ScanChunk);
        }

        void ScanChunk(int _, ReadOnlySpan<byte> chunk)
        {
            int pos = 0;
            while (pos <= chunk.Length - 16)
            {
                uint eid = BitConverter.ToUInt32(chunk[pos..]);
                uint dsz = BitConverter.ToUInt32(chunk[(pos + 8)..]);
                ushort rm = BitConverter.IsLittleEndian ? (ushort)dsz : (ushort)(dsz >> 16);
                if ((rm == 0x053C || fileView && TfBlockDeserializer.IsRecordMagic(rm)) && ElementIdEncoding.IsSupported(eid))
                {
                    uint rbs = BitConverter.ToUInt32(chunk[(pos + 4)..]);
                    if (rbs > 0 && rbs < 500_000 && rbs <= chunk.Length - pos - 12)
                    {
                        pos += 12 + (int)rbs;
                        continue;
                    }
                }
                if (dsz > 1_000_000)
                {
                    pos = NextPossibleBlock(chunk, pos + 1, ownMagic, fileView);
                    continue;
                }
                if (eid == 0)
                {
                    if (dsz == 0 && BitConverter.ToUInt64(chunk[(pos + 4)..]) == 0)
                    {
                        int nonzero = chunk[(pos + 12)..].IndexOfAnyExcept((byte)0);
                        if (nonzero < 0) break;
                        // The zero-owner path advances in four-byte steps until a header can change it.
                        pos += (nonzero & ~3) + 4;
                    }
                    else pos += 4;
                    continue;
                }
                if (dsz == 0) { pos++; continue; }
                if (dsz > chunk.Length - pos - 16) break;
                int dataStart = pos + 16;
                pos = dataStart + (int)dsz;
                if (!wallIds.Contains(eid)) continue;
                // Keep only the best grid while the chunk is borrowed. Instance and preview widths still win.
                if (dsz >= 48 && !wallTypeWidths.ContainsKey(eid)
                    && !(elemBipDoubles.TryGetValue(eid, out var parameters) && parameters.ContainsKey(-1001105)))
                    CollectGridWidth(chunk, eid, dataStart, pos, blockGridWidths);
                if ((BitConverter.ToUInt32(chunk[(dataStart - 4)..]) >> 16) != 0xFFFF || wallInstWidths.ContainsKey(eid)) continue;
                // A file with its own schema has no block of the 2022 layout: the pattern below is read from the fields of the wall.
                if (state.ReadsOwnLayout)
                {
                    if (state.NativeParams.TryGetValue(eid, out var native) && NativeHalfWidth(native) is { } found) wallInstWidths[eid] = found;
                    continue;
                }
                if (FindInstanceWidth(chunk[dataStart..pos]) is { } width)
                    wallInstWidths[eid] = width;
            }
        }
        foreach (var (eid, (w, tid)) in wallInstWidths)
        {
            if (wallTypeWidths.TryAdd(tid, w)) state.WallTypeWidthsFromWalls.Add(tid);
            if (!elemBipDoubles.TryGetValue(eid, out var bd))
                elemBipDoubles[eid] = bd = new Dictionary<int, double>();
            bd.TryAdd(-1001000, w); // WALL_ATTR_WIDTH_PARAM
        }
        foreach (var (tid, w) in wallTypeWidths)
        {
            if (!elemBipDoubles.TryGetValue(tid, out var bd))
                elemBipDoubles[tid] = bd = new Dictionary<int, double>();
            bd.TryAdd(-1001000, w);
        }
        DiagnosticSink.WriteLine($"Wall widths extracted: {wallInstWidths.Count} instances, {wallTypeWidths.Count} types");
        return blockGridWidths;
    }

    private static (double Width, uint TypeId)? FindInstanceWidth(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> sentinel = [0xff, 0xff, 0xff, 0xff];
        int next = 0;
        while (next <= data.Length - 24)
        {
            int relative = data[(next + 20)..].IndexOf(sentinel);
            if (relative < 0) break;
            int start = next + relative;
            // Preserve the two-byte alignment of the original scan, including overlapping sentinels.
            next = (start + 2) & ~1;
            if ((start & 1) != 0) continue;

            int typeId = BitConverter.ToInt32(data[start..]);
            if (typeId <= 0 || BitConverter.ToInt32(data[(start + 4)..]) == 0) continue;
            int first = BitConverter.ToInt32(data[(start + 8)..]);
            int second = BitConverter.ToInt32(data[(start + 12)..]);
            int third = BitConverter.ToInt32(data[(start + 16)..]);
            bool layered = first == -9 && second is >= -100 and <= 0 && third is >= -100 and <= 0;
            bool plain = first == -1 && second == -1 && third == -1;
            if (!layered && !plain) continue;

            // The first matching anchor ends the search even if its half-width is unusable.
            if (start < 16) return null;
            double halfWidth = BitConverter.ToDouble(data[(start - 16)..]);
            return halfWidth is > 0.001 and < 50 ? (halfWidth * 2, (uint)typeId) : null;
        }
        return null;
    }

    private static int NextPossibleBlock(ReadOnlySpan<byte> chunk, int position, ushort ownMagic, bool fileView)
    {
        if (!BitConverter.IsLittleEndian || !Vector128.IsHardwareAccelerated) return position;
        ref byte first = ref MemoryMarshal.GetReference(chunk);
        int width = Vector128<byte>.Count;
        int limit = chunk.Length - 15;
        var middleSizeLimit = Vector128.Create((byte)16);
        var recordLow = Vector128.Create((byte)0x3C);
        var recordHigh = Vector128.Create((byte)0x05);
        var ownLow = Vector128.Create((byte)ownMagic);
        var ownHigh = Vector128.Create((byte)(ownMagic >> 8));
        // A read by the file's own layout also accepts the record tag of Revit 2020; otherwise this repeats the tag above.
        var earlierLow = Vector128.Create((byte)(fileView ? 0xF8 : 0x3C));
        var earlierHigh = Vector128.Create((byte)(fileView ? 0x04 : 0x05));
        for (; position <= limit - width; position += width)
        {
            var low = Vector128.LoadUnsafe(ref first, (nuint)(position + 8));
            var high = Vector128.LoadUnsafe(ref first, (nuint)(position + 9));
            var middleSize = Vector128.LoadUnsafe(ref first, (nuint)(position + 10));
            var highSize = Vector128.LoadUnsafe(ref first, (nuint)(position + 11));
            // Blocks of at most 1,000,000 bytes fit in 20 bits. The scalar loop checks the exact limit.
            var block = Vector128.LessThan(middleSize, middleSizeLimit)
                & Vector128.Equals(highSize, Vector128<byte>.Zero);
            var record = Vector128.Equals(low, recordLow) & Vector128.Equals(high, recordHigh)
                | Vector128.Equals(low, ownLow) & Vector128.Equals(high, ownHigh)
                | Vector128.Equals(low, earlierLow) & Vector128.Equals(high, earlierHigh);
            uint candidates = (block | record).ExtractMostSignificantBits();
            if (candidates != 0) return position + BitOperations.TrailingZeroCount(candidates);
        }
        return position;
    }

    /// <summary>The width and type a wall gives by the fields the block scan matches: twice the key reference offset, when the wall names a
    /// type and has no analytical surface or continuous footing of its own.</summary>
    private static (double width, uint typeId)? NativeHalfWidth(TfBlockDeserializer.NativeParams wall)
    {
        var fields = wall.Fields;
        if (!fields.TryGetValue("m_WallAttributesId", out int type) || type <= 0
            || !fields.TryGetValue("m_upToLevelId", out int upToLevel) || upToLevel == 0
            || !fields.TryGetValue("m_analyticalProjectionSurfaceId", out int surface)
            || !fields.TryGetValue("m_analyticalTopPlane", out int top)
            || !fields.TryGetValue("m_analyticalBottomPlane", out int bottom)
            || !fields.TryGetValue("m_contFootingId", out int footing) || footing != -1) return null;
        bool plain = surface == -9 && top is >= -100 and <= 0 && bottom is >= -100 and <= 0;
        bool none = surface == -1 && top == -1 && bottom == -1;
        if (!plain && !none) return null;
        double half = wall.CapturedDoubleFields is { } doubles && doubles.TryGetValue("m_keyRefOffset", out double offset) ? offset : double.NaN;
        return half > 0.001 && half < 50 ? (half * 2, (uint)type) : null;
    }

    /// <summary>Extract wall widths from CompoundStructure Grid patterns near PreviewElemId.</summary>
    private static void ExtractFromGrid(ParsingState state)
    {
        var elemTable = state.ElemTable;
        var records = state.Records;
        var chunks = state.Chunks;
        var wallTypeWidths = state.WallTypeWidths;
        var elemBipDoubles = state.ElemBipDoubles;

        // Map PreviewElemId to WallTypeId. Wall type defs: TypeId 521 + CategoryId OST_Walls (-2000011) + has reference to TypeId 520 (preview)
        var wallTypeDefIds = new HashSet<uint>();
        var previewToWallType = new Dictionary<uint, uint>();
        foreach (var (eid, tid) in elemTable)
        {
            if (tid != 521) continue;
            if (!records.TryGetValue(eid, out var rec2)) continue;
            if (rec2.CategoryId != -2000011) continue; // must be OST_Walls
            foreach (var refId in rec2.References)
                if (elemTable.TryGetValue(refId, out var refTid) && refTid == 520)
                { previewToWallType[refId] = eid; wallTypeDefIds.Add(eid); break; }
        }
        DiagnosticSink.WriteLine($"Wall type defs: {wallTypeDefIds.Count}, PreviewElemId mappings: {previewToWallType.Count}");
        if (previewToWallType.Count == 0)
        {
            DiagnosticSink.WriteLine($"Grid widths: 0 types added (total wallTypeWidths: {wallTypeWidths.Count})");
            DiagnosticSink.WriteLine($"Unmatched wall type defs: {-wallTypeWidths.Count}");
            return;
        }

        uint firstPreview = previewToWallType.Keys.Min(), lastPreview = previewToWallType.Keys.Max();
        var previewPositions = new List<(int Offset, uint WallType)>();
        var allGridMatches = new List<(uint wtId, double width, int nCoords, int dist, int chunkIdx)>();
        PartitionChunks.ScanReadOnlyInOrder(chunks, (ci, chunk) =>
        {
            previewPositions.Clear();
            FindPreviews(chunk, previewToWallType, firstPreview, lastPreview, previewPositions);
            if (previewPositions.Count == 0) return;

            int nextGrid = 0, closest = -1;
            while (TryScanGrid(chunk, chunk.Length, ref nextGrid, out var grid))
            {
                // Both scans advance in byte order. The last preview at least 300 bytes before the grid is the closest.
                while (closest + 1 < previewPositions.Count && previewPositions[closest + 1].Offset <= grid.Offset - 300)
                    closest++;
                if (closest < 0) continue;
                var (offset, wallType) = previewPositions[closest];
                int distance = grid.Offset - offset;
                if (distance <= 1000)
                    allGridMatches.Add((wallType, grid.Width, grid.Coordinates, distance, ci));
            }
        });

        // Filter bad chunks: more than 5 matches in a chunk sharing the same (rounded width, dist) are false positives
        var badChunks = new HashSet<int>();
        foreach (var g in allGridMatches.GroupBy(m => m.chunkIdx))
            if (g.GroupBy(m => (Math.Round(m.width, 4), m.dist)).Any(x => x.Count() > 5))
                badChunks.Add(g.Key);

        // Prefer most coords (=most layers), then closest distance
        var gridWidths = new Dictionary<uint, (double width, int nCoords, int dist, int chunkIdx)>();
        foreach (var g in allGridMatches.Where(m => !badChunks.Contains(m.chunkIdx)).GroupBy(m => m.wtId))
        {
            var best = g.OrderByDescending(m => m.nCoords).ThenBy(m => m.dist).First();
            gridWidths[g.Key] = (best.width, best.nCoords, best.dist, best.chunkIdx);
        }

        int gridAdded = 0;
        foreach (var (wtId, (w, nc, dist, ci2)) in gridWidths.OrderBy(x => x.Key))
        {
            // Skip weak Grid matches: only 2 coords (single layer) far from PreviewElemId
            if (nc <= 2 && dist > 700)
            {
                DiagnosticSink.WriteLine($"    wt {wtId}: SKIP {w:F6}ft/{w*304.8:F1}mm - weak grid({nc}c, dist={dist}, chunk[{ci2}])");
                continue;
            }
            DiagnosticSink.WriteLine($"    wt {wtId}: {w:F6}ft/{w*304.8:F1}mm - grid({nc}c, dist={dist}, chunk[{ci2}])");
            if (!wallTypeWidths.ContainsKey(wtId))
            {
                wallTypeWidths[wtId] = w;
                if (!elemBipDoubles.TryGetValue(wtId, out var bd))
                    elemBipDoubles[wtId] = bd = new Dictionary<int, double>();
                bd[-1001000] = w;
                gridAdded++;
            }
            else
            {
                DiagnosticSink.WriteLine($"      (already has instance width {wallTypeWidths[wtId]:F6}ft, keeping)");
            }
        }
        DiagnosticSink.WriteLine($"Grid widths: {gridAdded} types added (total wallTypeWidths: {wallTypeWidths.Count})");
        DiagnosticSink.WriteLine($"Unmatched wall type defs: {wallTypeDefIds.Count - wallTypeWidths.Count}");
    }

    internal static void FindPreviews(ReadOnlySpan<byte> chunk, Dictionary<uint, uint> previews,
        uint first, uint last, List<(int Offset, uint WallType)> positions)
    {
        int limit = chunk.Length - sizeof(uint) + 1;
        int offset = 0;
        if (BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated)
        {
            var minimum = Vector128.Create(first);
            var maximum = Vector128.Create(last);
            ref byte bytes = ref MemoryMarshal.GetReference(chunk);
            const int starts = 16;
            for (; offset <= limit - starts; offset += starts)
            {
                uint candidates = Match(ref bytes, offset, minimum, maximum)
                    | (Match(ref bytes, offset + 1, minimum, maximum) << 1)
                    | (Match(ref bytes, offset + 2, minimum, maximum) << 2)
                    | (Match(ref bytes, offset + 3, minimum, maximum) << 3);
                while (candidates != 0)
                {
                    int start = offset + BitOperations.TrailingZeroCount(candidates);
                    uint id = BitConverter.ToUInt32(chunk[start..]);
                    if (previews.TryGetValue(id, out uint wallType)) positions.Add((start, wallType));
                    candidates &= candidates - 1;
                }
            }
        }
        for (; offset < limit; offset++)
        {
            uint id = BitConverter.ToUInt32(chunk[offset..]);
            if (id >= first && id <= last && previews.TryGetValue(id, out uint wallType))
                positions.Add((offset, wallType));
        }

        static uint Match(ref byte bytes, int offset, Vector128<uint> minimum, Vector128<uint> maximum)
        {
            var ids = Vector128.LoadUnsafe(ref bytes, (nuint)offset).AsUInt32();
            uint lanes = (Vector128.GreaterThanOrEqual(ids, minimum) & Vector128.LessThanOrEqual(ids, maximum))
                .ExtractMostSignificantBits();
            // Each SIMD lane describes every fourth byte start at this alignment.
            lanes = (lanes | (lanes << 6)) & 0x0303;
            return (lanes | (lanes << 3)) & 0x1111;
        }
    }

    /// <summary>Extract wall widths by scanning Grid patterns inside blocks belonging to wall type elements.</summary>
    /// <remarks>
    /// This solves the cross-chunk problem: instead of relying on PreviewElemId proximity,
    /// we scan each block's data for CompoundStructure Grid patterns and use the block's
    /// own elemId for association. Works for both ElemTable types and discovered types.
    /// </remarks>
    private static void ExtractFromBlockGrid(ParsingState state, HashSet<uint> wallIds,
        Dictionary<uint, (double Width, int Coordinates)> blockGridWidths)
    {
        var records = state.Records;
        var wallTypeWidths = state.WallTypeWidths;
        var elemBipDoubles = state.ElemBipDoubles;

        // Wall type element IDs: CategoryId=OST_Walls AND no instance-level params
        // (wall types do not have WALL_USER_HEIGHT_PARAM in their BIP doubles)
        var wallTypeIds = new HashSet<uint>();
        foreach (uint eid in wallIds)
        {
            if (wallTypeWidths.ContainsKey(eid)) continue; // already have width
            if (state.ElemBipDoubles.TryGetValue(eid, out var bd) && bd.ContainsKey(-1001105)) continue; // WALL_USER_HEIGHT_PARAM means instance
            // A file read by its own schema holds the instance parameters in native fields, not in ElemBipDoubles: a wall names its type in
            // m_WallAttributesId, a wall type has no such field.
            if (state.ReadsOwnLayout && state.NativeParams.TryGetValue(eid, out var nativeWall) && nativeWall.Fields.ContainsKey("m_WallAttributesId")) continue;
            wallTypeIds.Add(eid);
        }
        if (wallTypeIds.Count == 0) return;

        // CompoundStructure may also be in a record body, after the refs
        foreach (uint eid in wallTypeIds)
        {
            if (blockGridWidths.ContainsKey(eid)) continue; // already found in block
            var body = records[eid].Body.Span;
            CollectGridWidth(body, eid, 0, body.Length, blockGridWidths);
        }

        int added = 0;
        foreach (var (eid, (w, nc)) in blockGridWidths.OrderBy(x => x.Key))
        {
            if (!wallTypeIds.Contains(eid)) continue;
            DiagnosticSink.WriteLine($"    wt {eid}: {w:F6}ft/{w * 304.8:F1}mm - block-grid({nc}c)");
            wallTypeWidths[eid] = w;
            if (!elemBipDoubles.TryGetValue(eid, out var bd))
                elemBipDoubles[eid] = bd = new Dictionary<int, double>();
            bd[-1001000] = w;
            added++;
        }
        DiagnosticSink.WriteLine($"Block-grid widths: {added} types added (total wallTypeWidths: {wallTypeWidths.Count})");
    }

    private static void CollectGridWidth(ReadOnlySpan<byte> chunk, uint owner, int start, int end,
        Dictionary<uint, (double Width, int Coordinates)> widths)
    {
        while (TryScanGrid(chunk, end, ref start, out var grid))
        {
            if (!widths.TryGetValue(owner, out var existing) || grid.Coordinates > existing.Coordinates)
                widths[owner] = (grid.Width, grid.Coordinates);
        }
    }

    internal static bool TryScanGrid(ReadOnlySpan<byte> chunk, int end, ref int next,
        out (int Offset, double Width, int Coordinates) grid)
    {
        const int rowBytes = 24;
        int limit = end - 2 * rowBytes + 1;
        int highByte = BitConverter.IsLittleEndian ? rowBytes + sizeof(double) - 1 : rowBytes;
        while (next < limit)
        {
            // The second row starts with a positive double between 0.003 and 5. Its most significant
            // byte can only be 0x3f or 0x40. The original checks still validate every candidate.
            int relative = chunk.Slice(next + highByte, limit - next).IndexOfAny((byte)0x3F, (byte)0x40);
            if (relative < 0) break;
            int candidate = next + relative;
            var (width, coordinates) = DetectGrid(chunk, candidate);
            if (coordinates >= 2)
            {
                next = candidate + coordinates * rowBytes;
                grid = (candidate, width, coordinates);
                return true;
            }
            next = candidate + 1;
        }
        grid = default;
        return false;
    }

    private static (double totalW, int nCoords) DetectGrid(ReadOnlySpan<byte> chunk, int off)
    {
        if (off + 48 > chunk.Length) return (0, 0);
        if (BitConverter.ToInt64(chunk.Slice(off)) != 0) return (0, 0);       // Coord[0]=0.0
        if (BitConverter.ToUInt32(chunk.Slice(off + 8)) != 0) return (0, 0);  // Id[0]=0
        if (BitConverter.ToUInt32(chunk.Slice(off + 12)) != 0) return (0, 0); // Orient[0]=0
        double v1 = BitConverter.ToDouble(chunk.Slice(off + 24));
        if (v1 <= 0.003 || v1 >= 5.0 || double.IsNaN(v1) || double.IsInfinity(v1)) return (0, 0);
        double last = v1;
        int count = 2;
        int nOff = off + 48;
        while (nOff + 8 <= chunk.Length && count < 30)
        {
            double vn = BitConverter.ToDouble(chunk.Slice(nOff));
            if (vn <= last + 0.0005 || vn >= 10.0 || double.IsNaN(vn) || double.IsInfinity(vn)) break;
            last = vn;
            count++;
            nOff += 24;
        }
        return last < 0.01 ? (0, 0) : (last, count);
    }
}
