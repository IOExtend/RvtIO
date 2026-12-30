namespace RvtIO.Parsing;

internal static partial class TfStreamWalker
{
    private readonly record struct BlockSlice(long Start, int Chunk, uint Size, ushort Class, uint Owner);

    // The logical segment and class order match ScanBlocks. Only a selected block spanning
    // physical chunks is copied. The visitor receives the offset in its actual backing array.
    internal static void ScanBlockSlices(IReadOnlyList<byte[]> chunks, HashSet<uint> targetIds, BlockVisitor visit,
        int segmentTarget = SegmentTarget)
    {
        if (targetIds.Count == 0 || chunks.Count == 0) return;
        var offsets = new long[chunks.Count + 1];
        for (int i = 0; i < chunks.Count; i++) offsets[i + 1] = offsets[i] + chunks[i].Length;

        var currentGeometry = new List<BlockSlice>();
        var earlierGeometry = new List<BlockSlice>();
        var curves = new List<BlockSlice>();
        var markers = BlockMarkers.OfFile();
        int next = 0;
        long carry = 0;
        while (next < chunks.Count)
        {
            long segmentStart = offsets[next] - carry;
            int first = next;
            while (next < chunks.Count && offsets[next + 1] - segmentStart <= segmentTarget) next++;
            if (next == first) next++;
            long segmentEnd = offsets[next];
            bool last = next == chunks.Count;
            long scanEnd = last ? segmentEnd : Math.Max(segmentStart, segmentEnd - MaxTargetBlock);
            long markerStart = segmentStart + 12;
            long markerEnd = Math.Min(scanEnd + 12, segmentEnd - 1);

            int chunkIndex = markerStart < markerEnd ? ChunkAt(markerStart) : next;
            Action<int> recordMarker = RecordMarker;
            for (; chunkIndex < next && offsets[chunkIndex] < markerEnd; chunkIndex++)
            {
                byte[] data = chunks[chunkIndex];
                if (data.Length == 0) continue;
                int localStart = (int)Math.Max(0, markerStart - offsets[chunkIndex]);
                int localEnd = (int)Math.Min(data.Length, markerEnd - offsets[chunkIndex]);
                ScanMarkers(data, localStart, Math.Min(localEnd, data.Length - 1), recordMarker, markers);
                if (localEnd == data.Length && markers.IsMarker(data[^1], chunks[ChunkAt(offsets[chunkIndex + 1])][0]))
                    RecordMarker(data.Length - 1);
            }

            Emit(currentGeometry);
            Emit(earlierGeometry);
            Emit(curves);
            carry = Math.Min(MaxTargetBlock, segmentEnd - segmentStart);

            void RecordMarker(int marker)
            {
                long blockStart = offsets[chunkIndex] + marker - 12;
                int source = marker >= 12 ? chunkIndex : ChunkAt(blockStart);
                scoped ReadOnlySpan<byte> header;
                Span<byte> crossChunkHeader = stackalloc byte[14];
                if (marker >= 12 && marker + 1 < chunks[chunkIndex].Length)
                    header = chunks[chunkIndex].AsSpan(marker - 12, 14);
                else
                {
                    CopyBlock(source, blockStart, crossChunkHeader);
                    header = crossChunkHeader;
                }

                uint size = BitConverter.ToUInt32(header[8..]);
                if (size < 20 || size >= MaxTargetBlock || blockStart + 16 + size > segmentEnd) return;
                uint owner = BitConverter.ToUInt32(header);
                if (!targetIds.Contains(owner)) return;
                ushort markerTag = BitConverter.ToUInt16(header[12..]);
                var matches = markerTag == markers.Current ? currentGeometry : markerTag == markers.Earlier ? earlierGeometry : curves;
                matches.Add(new(blockStart, source, size, TfBlockDeserializer.CanonicalTag(markerTag), owner));
            }
        }

        int ChunkAt(long position)
        {
            int low = 0, high = chunks.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (offsets[middle + 1] <= position) low = middle + 1;
                else high = middle;
            }
            return low;
        }

        void CopyBlock(int chunk, long start, Span<byte> destination)
        {
            int offset = (int)(start - offsets[chunk]);
            while (!destination.IsEmpty)
            {
                var source = chunks[chunk++].AsSpan(offset);
                int length = Math.Min(destination.Length, source.Length);
                source[..length].CopyTo(destination);
                destination = destination[length..];
                offset = 0;
            }
        }

        void Emit(List<BlockSlice> matches)
        {
            // Markers are in stream order. Overlapping cross-chunk matches can refer
            // to the same bytes, and the visitor may retain them for deferred decoding.
            byte[] shared = [];
            long sharedStart = 0;
            for (int index = 0; index < matches.Count; index++)
            {
                var match = matches[index];
                byte[] data = chunks[match.Chunk];
                int start = (int)(match.Start - offsets[match.Chunk]);
                int length = (int)match.Size + 16;
                if (length > data.Length - start)
                {
                    long end = match.Start + length;
                    if (end > sharedStart + shared.Length)
                    {
                        sharedStart = match.Start;
                        for (int nextIndex = index + 1; nextIndex < matches.Count; nextIndex++)
                        {
                            var nextMatch = matches[nextIndex];
                            if (nextMatch.Start >= end) break;
                            long nextEnd = nextMatch.Start + 16 + nextMatch.Size;
                            if (nextEnd <= offsets[nextMatch.Chunk + 1]) continue;
                            if (nextEnd - sharedStart > MaxTargetBlock + 16) break;
                            end = Math.Max(end, nextEnd);
                        }
                        shared = GC.AllocateUninitializedArray<byte>((int)(end - sharedStart));
                        CopyBlock(match.Chunk, sharedStart, shared);
                    }
                    data = shared;
                    start = (int)(match.Start - sharedStart);
                }
                visit(data, start, match.Size, match.Class, match.Owner);
            }
            matches.Clear();
        }
    }
}
