using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>
/// Anchored walker over the CONTINUOUS partition stream (chunks concatenated).
/// Blocks and records cross chunk boundaries, so per-chunk walking loses most blocks.
/// When unaligned, only anchor on an element id from the known-id set AND require the following item to parse too;
/// once aligned run free (any 0&lt;eid&lt;10M); on failure resync byte-by-byte. Records are skipped; blocks are validated by
/// classId in the schema table and dataSize bounds.
/// </summary>
internal static partial class TfStreamWalker
{
    public delegate void BlockVisitor(byte[] segment, int blockStart, uint dataSize, ushort classId, uint eid);

    internal delegate void LocatedBlockVisitor(byte[] segment, int blockStart, uint dataSize, ushort classId, uint eid,
        PartitionChunks.Block block);

    /// <summary>Called for every record ([eid][bodySize][0x053C or 0x04F8][body]) the walk accepts, with the segment and the record start.</summary>
    public delegate void RecordVisitor(byte[] segment, int recordStart, uint eid);

    private const int MaxBlock = 1_100_000; // > any real block/record size we accept
    /// <summary>The walk accepts blocks of fewer data bytes than this.</summary>
    internal const uint MaxWalkedData = 1_000_000;
    private const int SegmentTarget = 1_400_000_000;
    // Freeform family symbols can exceed the anchored walk's MaxBlock.
    private const int MaxTargetBlock = 8_000_000;

    /// <summary>The longest chunk a walk in memory can take: it copies the chunk into one array behind the overlap carried
    /// from the previous segment, which is at most <see cref="MaxTargetBlock"/> bytes.</summary>
    internal static int MaxResidentChunk => Array.MaxLength - MaxTargetBlock;

    internal sealed class SegmentSources
    {
        private readonly List<(int Start, int End, byte[] Chunk)> _ranges = [];

        internal void SetSegment(IReadOnlyList<byte[]> chunks, int start, int end, int offset)
        {
            _ranges.Clear();
            int position = offset;
            for (int index = start; index < end; index++)
            {
                byte[] chunk = chunks[index];
                if (chunk.Length == 0) continue;
                _ranges.Add((position, position + chunk.Length, chunk));
                position += chunk.Length;
            }
        }

        /// <summary>Forgets the last segment: a block from elsewhere is then copied.</summary>
        internal void Clear() => _ranges.Clear();

        // Deferred consumers only need the block. Holding the walk's contiguous buffer
        // would retain up to 1.4 GB for a single candidate.
        internal (byte[] Data, int Start) Retain(byte[] segment, int start, int length)
        {
            int low = 0, high = _ranges.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (_ranges[middle].End <= start) low = middle + 1;
                else high = middle;
            }
            if (low < _ranges.Count)
            {
                var range = _ranges[low];
                if (start >= range.Start && length <= range.End - start)
                    return (range.Chunk, start - range.Start);
            }
            return (segment.AsSpan(start, length).ToArray(), 0);
        }
    }

    /// <summary>Walks the concatenated chunks, reporting positions on the caller thread.</summary>
    public static void Walk(IReadOnlyList<byte[]> chunks, HashSet<uint> knownIds, BlockVisitor visit,
        RecordVisitor? visitRecord = null, Action<long, long>? progress = null, long segTarget = SegmentTarget,
        SegmentSources? sources = null)
    {
        // The carried overlap and two maximum-sized items must fit in a segment.
        if (segTarget <= 3 * MaxBlock) throw new ArgumentOutOfRangeException(nameof(segTarget));
        if (chunks is PartitionChunks { Store: not null } stored)
            WalkWindows(stored, knownIds, (data, start, size, cls, eid, _) => visit(data, start, size, cls, eid),
                visitRecord, progress, segTarget);
        else
            WalkResident(chunks, knownIds, visit, visitRecord, progress, segTarget, sources);
    }

    // A scratch-backed walk reuses its byte array. Use the block location to read data again after the callback.
    internal static TargetLocationIndex? WalkLocated(IReadOnlyList<byte[]> chunks, HashSet<uint> knownIds, LocatedBlockVisitor visit,
        RecordVisitor? visitRecord = null, Action<long, long>? progress = null, long segTarget = SegmentTarget,
        int maxIndexedHits = 0)
    {
        // The carried overlap and two maximum-sized items must fit in a segment.
        if (segTarget <= 3 * MaxBlock) throw new ArgumentOutOfRangeException(nameof(segTarget));
        if (chunks is PartitionChunks { Store: not null } stored)
            return WalkWindows(stored, knownIds, visit, visitRecord, progress, segTarget, reuseWindow: true,
                maxIndexedHits: maxIndexedHits);
        WalkResident(chunks, knownIds, (data, start, size, cls, eid) =>
            visit(data, start, size, cls, eid, new(data, start, checked((int)size + 16), null)),
            visitRecord, progress, segTarget);
        return null;
    }

    private static void WalkResident(IReadOnlyList<byte[]> chunks, HashSet<uint> knownIds, BlockVisitor visit,
        RecordVisitor? visitRecord, Action<long, long>? progress, long segTarget, SegmentSources? sources = null)
    {
        long total = 0;
        if (progress != null)
        {
            foreach (var chunk in chunks) total += chunk.Length;
            progress(0, total);
        }
        long segmentOffset = 0;
        Action<int>? reportPosition = progress is null ? null : pos => progress(segmentOffset + pos, total);
        int i = 0;
        var carry = Array.Empty<byte>(); // overlap tail from the previous segment
        while (i < chunks.Count)
        {
            long size = carry.Length;
            int start = i;
            while (i < chunks.Count && size + chunks[i].Length <= segTarget)
            {
                size += chunks[i].Length;
                i++;
            }
            if (start == i && i < chunks.Count) { size += chunks[i].Length; i++; } // oversized single chunk
            var seg = GC.AllocateUninitializedArray<byte>(checked((int)size));
            int off = carry.Length;
            Buffer.BlockCopy(carry, 0, seg, 0, carry.Length);
            for (int k = start; k < i; k++)
            {
                Buffer.BlockCopy(chunks[k], 0, seg, off, chunks[k].Length);
                off += chunks[k].Length;
            }
            bool last = i >= chunks.Count;
            // Blocks starting in the final MaxBlock bytes may be cut: the next segment
            // re-walks them via the carried overlap (skip them here unless last segment).
            int visitLimit = last ? seg.Length : Math.Max(0, seg.Length - MaxBlock);
            sources?.SetSegment(chunks, start, i, carry.Length);
            WalkSegment(seg, knownIds, visit, visitLimit, visitRecord, reportPosition);
            segmentOffset += visitLimit;
            if (!last)
            {
                int tail = Math.Min(MaxBlock, seg.Length);
                carry = new byte[tail];
                Buffer.BlockCopy(seg, seg.Length - tail, carry, 0, tail);
            }
        }
        if (total > 0) progress?.Invoke(total, total);
    }

    private static void WalkSegment(byte[] buf, HashSet<uint> knownIds, BlockVisitor visit,
        int visitLimit, RecordVisitor? visitRecord = null, Action<int>? reportPosition = null)
    {
        bool aligned = false;
        WalkWindow(buf, buf.Length, 0, visitLimit, ref aligned, knownIds, visit, visitRecord, reportPosition);
    }

    private static int WalkWindow(byte[] buf, int n, int pos, int visitLimit, ref bool aligned,
        HashSet<uint> knownIds, BlockVisitor visit, RecordVisitor? visitRecord, Action<int>? reportPosition = null)
    {
        const int reportInterval = 1 << 20;
        bool zeroClass = TfBlockDeserializer.HasClass(0);
        long nextReport = reportPosition is null ? long.MaxValue : reportInterval;
        while (pos < visitLimit && pos <= n - 12)
        {
            if (pos >= nextReport)
            {
                reportPosition!(pos);
                nextReport = (long)pos + reportInterval;
            }
            var it = ParseItem(buf, pos, n, knownIds);
            if (it.HasValue && !aligned)
            {
                int nxt = pos + it.Value.Size;
                if (nxt < n && ParseItem(buf, nxt, n, knownIds) == null) it = null;
            }
            if (!it.HasValue)
            {
                aligned = false;
                pos = NextPossibleItem(buf, n, pos + 1, (int)Math.Min(visitLimit, nextReport), zeroClass);
                continue;
            }
            var (isBlock, size, eid, cls, dataSize) = it.Value;
            if (isBlock)
                visit(buf, pos, dataSize, cls, eid);
            else
                visitRecord?.Invoke(buf, pos, eid);
            pos += size;
            aligned = true;
        }
        return pos;
    }

    // Scanning stops before a progress boundary. Header lookahead uses the full
    // window so an item starting just before the boundary remains a candidate.
    private static int NextPossibleItem(byte[] data, int length, int position, int stop, bool zeroClass)
        => NextPossibleItem(data, length, position, stop, zeroClass, Vector256.IsHardwareAccelerated);

    // The wide scan takes 32 positions at a time and hands its tail to the 128-bit scan; both skip the same positions.
    internal static int NextPossibleItem(byte[] data, int length, int position, int stop, bool zeroClass, bool wide)
    {
        int candidateLimit = Math.Min(stop, length - 15);
        if (position < candidateLimit && LittleEndianBytes.U64(data, position) == 0
            && LittleEndianBytes.U64(data, position + 8) == 0)
        {
            int nonzero = data.AsSpan(position + 16, candidateLimit - position - 1).IndexOfAnyExcept((byte)0);
            if (nonzero < 0) return candidateLimit;
            position += nonzero + 1;
        }
        // the class tag of the ElementHeader in a file read by its own layout; a tag no record carries where the file has none
        ushort ownMagic = TfBlockDeserializer.SignatureTag(1340);
        int vectorLimit = Math.Min(stop, length - 11);
        ref byte first = ref MemoryMarshal.GetArrayDataReference(data);
        if (ByteSearch.ByWords) return NextPossibleItemByWords(data, position, vectorLimit, zeroClass, ownMagic);
        if (!BitConverter.IsLittleEndian || !Vector128.IsHardwareAccelerated) return position;
        int width = Vector128<byte>.Count;
        if (wide && Vector256.IsHardwareAccelerated)
        {
            int wideWidth = Vector256<byte>.Count;
            for (; position <= vectorLimit - wideWidth; position += wideWidth)
            {
                var low = Vector256.LoadUnsafe(ref first, (nuint)(position + 8));
                var high = Vector256.LoadUnsafe(ref first, (nuint)(position + 9));
                var middleSize = Vector256.LoadUnsafe(ref first, (nuint)(position + 10));
                var highSize = Vector256.LoadUnsafe(ref first, (nuint)(position + 11));
                var block = Vector256.LessThan(middleSize, Vector256.Create((byte)16)) & Vector256.Equals(highSize, Vector256<byte>.Zero);
                var r22 = Vector256.Equals(low, Vector256.Create((byte)0x3C)) & Vector256.Equals(high, Vector256.Create((byte)0x05));
                var r20 = Vector256.Equals(low, Vector256.Create((byte)0xF8)) & Vector256.Equals(high, Vector256.Create((byte)0x04));
                if (!zeroClass) block &= ~Vector256.Equals(low | high | middleSize, Vector256<byte>.Zero);
                var ownerHigh = Vector256.LoadUnsafe(ref first, (nuint)(position + 3));
                var own = Vector256.Equals(low, Vector256.Create((byte)ownMagic)) & Vector256.Equals(high, Vector256.Create((byte)(ownMagic >> 8)));
                uint candidates = ((block | r22 | r20 | own) & ~ownerHigh).ExtractMostSignificantBits();
                if (candidates != 0) return position + BitOperations.TrailingZeroCount(candidates);
            }
        }
        var blockSizeLimit = Vector128.Create((byte)16);
        var r22Low = Vector128.Create((byte)0x3C);
        var r22High = Vector128.Create((byte)0x05);
        var r20Low = Vector128.Create((byte)0xF8);
        var r20High = Vector128.Create((byte)0x04);
        var ownLow = Vector128.Create((byte)ownMagic);
        var ownHigh = Vector128.Create((byte)(ownMagic >> 8));
        for (; position <= vectorLimit - width; position += width)
        {
            var low = Vector128.LoadUnsafe(ref first, (nuint)(position + 8));
            var high = Vector128.LoadUnsafe(ref first, (nuint)(position + 9));
            var middleSize = Vector128.LoadUnsafe(ref first, (nuint)(position + 10));
            var highSize = Vector128.LoadUnsafe(ref first, (nuint)(position + 11));
            var block = Vector128.LessThan(middleSize, blockSizeLimit) & Vector128.Equals(highSize, Vector128<byte>.Zero);
            var r22 = Vector128.Equals(low, r22Low) & Vector128.Equals(high, r22High);
            var r20 = Vector128.Equals(low, r20Low) & Vector128.Equals(high, r20High);
            // For an empty block the size echo overlaps the class, so the class must be zero.
            if (!zeroClass) block &= ~Vector128.Equals(low | high | middleSize, Vector128<byte>.Zero);
            // ParseItem rejects owners above int.MaxValue. Only the sign bit of each lane is extracted.
            var ownerHigh = Vector128.LoadUnsafe(ref first, (nuint)(position + 3));
            var own = Vector128.Equals(low, ownLow) & Vector128.Equals(high, ownHigh);
            uint candidates = ((block | r22 | r20 | own) & ~ownerHigh).ExtractMostSignificantBits();
            if (candidates != 0) return position + BitOperations.TrailingZeroCount(candidates);
        }
        return position;
    }

    // The same test for a runtime without vector instructions, eight positions at a time. ownMagic is the tag of a record header in the file.
    internal static int NextPossibleItemByWords(byte[] data, int position, int vectorLimit, bool zeroClass, ushort ownMagic)
    {
        ulong ownLow = (byte)ownMagic * 0x0101010101010101UL, ownHigh = (byte)(ownMagic >> 8) * 0x0101010101010101UL;
        ref byte first = ref MemoryMarshal.GetArrayDataReference(data);
        for (; position <= vectorLimit - 8; position += 8)
        {
            ulong low = ByteSearch.Word(ref first, position + 8), high = ByteSearch.Word(ref first, position + 9);
            ulong middleSize = ByteSearch.Word(ref first, position + 10);
            ulong block = ByteSearch.ZeroBytes((middleSize & 0xF0F0F0F0F0F0F0F0) | ByteSearch.Word(ref first, position + 11));
            if (!zeroClass) block &= ~ByteSearch.ZeroBytes(low | high | middleSize);
            ulong r22 = ByteSearch.ZeroBytes((low ^ 0x3C3C3C3C3C3C3C3C) | (high ^ 0x0505050505050505));
            ulong r20 = ByteSearch.ZeroBytes((low ^ 0xF8F8F8F8F8F8F8F8) | (high ^ 0x0404040404040404));
            ulong own = ByteSearch.ZeroBytes((low ^ ownLow) | (high ^ ownHigh));
            ulong candidates = (block | r22 | r20 | own) & ~ByteSearch.Word(ref first, position + 3);
            if (candidates != 0) return position + BitOperations.TrailingZeroCount(candidates) / 8;
        }
        return position;
    }

    /// <summary>Targeted scan for GRep blocks (classIdx 0x07D7/0x07D6) of SPECIFIC element
    /// ids the anchored walk missed: family-SYMBOL regions can be unreachable when their
    /// ids never anchor. Vectorized: hunt the classIdx byte, then validate [eid in targets]
    /// [dataSize plausible] at the implied block start. The visitor's parser is the final
    /// validator (returns null on a false positive).</summary>
    internal static void ScanLocated(IReadOnlyList<byte[]> chunks, HashSet<uint> targetIds, LocatedBlockVisitor visit)
    {
        if (targetIds.Count == 0) return;
        if (chunks is PartitionChunks { Store: not null } stored)
            ScanWindows(stored, targetIds, visit, SegmentTarget, MaxTargetBlock);
        else
            ScanBlocks(chunks, targetIds, (data, start, size, cls, eid) =>
                visit(data, start, size, cls, eid, new(data, start, checked((int)size + 16), null)));
    }

    public static void ScanBlocks(IReadOnlyList<byte[]> chunks, HashSet<uint> targetIds, BlockVisitor visit,
        SegmentSources? sources = null, int segmentTarget = SegmentTarget)
    {
        if (targetIds.Count == 0) return;
        if (chunks is PartitionChunks { Store: not null } stored)
        {
            ScanWindows(stored, targetIds, (data, start, size, cls, eid, _) => visit(data, start, size, cls, eid),
                segmentTarget, MaxTargetBlock);
            return;
        }
        int i = 0;
        var carry = Array.Empty<byte>();
        var currentGeometry = new List<int>();
        var earlierGeometry = new List<int>();
        var curves = new List<int>();
        var markers = BlockMarkers.OfFile();
        while (i < chunks.Count)
        {
            long size = carry.Length;
            int start = i;
            while (i < chunks.Count && size + chunks[i].Length <= segmentTarget) { size += chunks[i].Length; i++; }
            if (start == i && i < chunks.Count) { size += chunks[i].Length; i++; }
            var seg = GC.AllocateUninitializedArray<byte>(checked((int)size));
            int off = carry.Length;
            Buffer.BlockCopy(carry, 0, seg, 0, carry.Length);
            for (int k = start; k < i; k++) { Buffer.BlockCopy(chunks[k], 0, seg, off, chunks[k].Length); off += chunks[k].Length; }
            bool last = i >= chunks.Count;
            int scanLimit = last ? seg.Length : Math.Max(0, seg.Length - MaxTargetBlock);
            sources?.SetSegment(chunks, start, i, carry.Length);
            ScanMarkers(seg, 12, Math.Min(scanLimit + 12, seg.Length - 1), Record, markers);

            // Keep class priority and stream order within each class.
            Emit(currentGeometry);
            Emit(earlierGeometry);
            Emit(curves);
            if (!last)
            {
                int tail = Math.Min(MaxTargetBlock, seg.Length);
                carry = new byte[tail];
                Buffer.BlockCopy(seg, seg.Length - tail, carry, 0, tail);
            }

            void Record(int marker)
            {
                int blockStart = marker - 12;
                uint dataSize = LittleEndianBytes.U32(seg, blockStart + 8);
                if (dataSize < 20 || dataSize >= MaxTargetBlock || blockStart + 16L + dataSize > seg.Length) return;
                ushort markerTag = (ushort)(seg[marker] | seg[marker + 1] << 8);
                var matches = markerTag == markers.Current ? currentGeometry : markerTag == markers.Earlier ? earlierGeometry : curves;
                matches.Add(blockStart);
            }

            void Emit(List<int> matches)
            {
                foreach (int blockStart in matches)
                {
                    uint eid = LittleEndianBytes.U32(seg, blockStart);
                    if (targetIds.Contains(eid))
                        visit(seg, blockStart, LittleEndianBytes.U32(seg, blockStart + 8),
                            TfBlockDeserializer.CanonicalTag(LittleEndianBytes.U16(seg, blockStart + 12)), eid);
                }
                matches.Clear();
            }
        }
    }

    /// <summary>The class tags that mark a geometry block of the current copy, one of an earlier copy and a sketch-line curve: 0x07D7,
    /// 0x07D6 and 0x0346 in the Revit 2022 layout, the file's own numbers for a file read by its layout.</summary>
    internal readonly record struct BlockMarkers(ushort Current, ushort Earlier, ushort Curve)
    {
        internal static BlockMarkers OfFile() => new(
            TfBlockDeserializer.SignatureTag(2007), TfBlockDeserializer.SignatureTag(2006), TfBlockDeserializer.SignatureTag(838));

        internal bool IsMarker(byte low, byte high)
        {
            ushort tag = (ushort)(low | high << 8);
            return tag != 0 && (tag == Current || tag == Earlier || tag == Curve);
        }
    }

    private static void ScanMarkers(byte[] data, int start, int end, Action<int> record, in BlockMarkers markers)
    {
        int position = start;
        if (BitConverter.IsLittleEndian && Vector256.IsHardwareAccelerated)
        {
            int width = Vector256<byte>.Count;
            ref byte first = ref MemoryMarshal.GetArrayDataReference(data);
            for (; position <= end - width; position += width)
            {
                var low = Vector256.LoadUnsafe(ref first, (nuint)position);
                var high = Vector256.LoadUnsafe(ref first, (nuint)(position + 1));
                var geometry = Vector256.Equals(low, Vector256.Create((byte)markers.Current)) & Vector256.Equals(high, Vector256.Create((byte)(markers.Current >> 8)))
                    | Vector256.Equals(low, Vector256.Create((byte)markers.Earlier)) & Vector256.Equals(high, Vector256.Create((byte)(markers.Earlier >> 8)));
                var curve = Vector256.Equals(low, Vector256.Create((byte)markers.Curve))
                    & Vector256.Equals(high, Vector256.Create((byte)(markers.Curve >> 8)));
                uint candidates = (geometry | curve).ExtractMostSignificantBits();
                while (candidates != 0)
                {
                    record(position + BitOperations.TrailingZeroCount(candidates));
                    candidates &= candidates - 1;
                }
            }
        }
        else if (BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated)
        {
            int width = Vector128<byte>.Count;
            var currentLow = Vector128.Create((byte)markers.Current);
            var currentHigh = Vector128.Create((byte)(markers.Current >> 8));
            var earlierLow = Vector128.Create((byte)markers.Earlier);
            var earlierHigh = Vector128.Create((byte)(markers.Earlier >> 8));
            var curveLow = Vector128.Create((byte)markers.Curve);
            var curveHigh = Vector128.Create((byte)(markers.Curve >> 8));
            ref byte first = ref MemoryMarshal.GetArrayDataReference(data);
            for (; position <= end - width; position += width)
            {
                var low = Vector128.LoadUnsafe(ref first, (nuint)position);
                var high = Vector128.LoadUnsafe(ref first, (nuint)(position + 1));
                var geometry = Vector128.Equals(low, currentLow) & Vector128.Equals(high, currentHigh)
                    | Vector128.Equals(low, earlierLow) & Vector128.Equals(high, earlierHigh);
                var curve = Vector128.Equals(low, curveLow) & Vector128.Equals(high, curveHigh);
                uint candidates = (geometry | curve).ExtractMostSignificantBits();
                while (candidates != 0)
                {
                    record(position + BitOperations.TrailingZeroCount(candidates));
                    candidates &= candidates - 1;
                }
            }
        }
        for (; position < end; position++)
            if (markers.IsMarker(data[position], data[position + 1])) record(position);
    }

    private static void ScanWindow(byte[] bytes, int loadedLength, int availableLength, int start, int stop, ushort? marker,
        int maxBlock, HashSet<uint>? targetIds, BlockVisitor visit)
    {
        int end = Math.Min(stop, loadedLength - 13) + 12;
        var markers = BlockMarkers.OfFile();
        if (marker == null && BitConverter.IsLittleEndian && Vector128.IsHardwareAccelerated)
        {
            ScanMarkers(bytes, start + 12, end, VisitMarker, markers);
            return;
        }

        var span = bytes.AsSpan(0, loadedLength);
        for (int p = start + 12; p < end; p++)
        {
            var search = span[p..end];
            int rel = marker is ushort selected ? search.IndexOf((byte)selected)
                : search.IndexOfAny((byte)markers.Current, (byte)markers.Earlier, (byte)markers.Curve);
            if (rel < 0) break;
            p += rel;
            if (marker is ushort only ? LittleEndianBytes.U16(bytes, p) == only : markers.IsMarker(bytes[p], bytes[p + 1])) VisitMarker(p);
        }

        void VisitMarker(int p)
        {
            int bs = p - 12;
            uint eid = LittleEndianBytes.U32(bytes, bs);
            if (targetIds != null && !targetIds.Contains(eid)) return;
            uint ds = LittleEndianBytes.U32(bytes, bs + 8);
            if (ds >= 20 && ds < maxBlock && bs + 16L + ds <= availableLength)
                visit(bytes, bs, ds, TfBlockDeserializer.CanonicalTag(LittleEndianBytes.U16(bytes, p)), eid);
        }
    }

    private static (bool IsBlock, int Size, uint Eid, ushort Cls, uint DataSize)? ParseItem(
        byte[] buf, int pos, int n, HashSet<uint> knownIds)
    {
        if (pos + 12 > n) return null;
        uint eid = LittleEndianBytes.U32(buf, pos);
        if (!ElementIdEncoding.IsSupported(eid) && eid != 0) return null;
        ushort magic = LittleEndianBytes.U16(buf, pos + 8);
        if (TfBlockDeserializer.IsRecordMagic(magic))
        {
            uint bodySize = LittleEndianBytes.U32(buf, pos + 4);
            if (bodySize < 500_000 && pos + 12 + bodySize <= n && eid != 0 && knownIds.Contains(eid))
                return (false, 12 + (int)bodySize, eid, 0, 0);
        }
        if (pos + 16 > n) return null;
        uint ds = LittleEndianBytes.U32(buf, pos + 8);
        // Every block needs a size echo. An owner outside ElemTable (including loaded
        // family symbols) can anchor with that echo and a payload of at least eight bytes.
        if (ds >= MaxWalkedData || pos + 16 + ds > n
            || LittleEndianBytes.U32(buf, pos + 12 + (int)ds) != ds
            || (ds < 8 && (eid == 0 || !knownIds.Contains(eid))))
            return null;
        ushort ci = TfBlockDeserializer.CanonicalTag(LittleEndianBytes.U16(buf, pos + 12));
        return TfBlockDeserializer.HasClass(ci) ? (true, 16 + (int)ds, eid, ci, ds) : null;
    }
}
