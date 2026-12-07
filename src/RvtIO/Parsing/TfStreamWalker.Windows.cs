namespace RvtIO.Parsing;

internal static partial class TfStreamWalker
{
    private const int WindowStep = 16 * 1024 * 1024;
    private const int FullWalkWindow = WindowStep + 2 * MaxBlock + 16;
    private static readonly byte[] TargetMarkers = [0xD7, 0xD6, 0x46];

    internal delegate void LocatedTargetVisitor(uint size, ushort classId, uint owner, PartitionChunks.Block block);

    private static void WalkWindows(PartitionChunks chunks, HashSet<uint> knownIds, LocatedBlockVisitor visit,
        RecordVisitor? visitRecord, Action<long, long>? progress, long segmentTarget, bool reuseWindow = false)
    {
        var source = new PartitionChunks.WindowSource(chunks);
        byte[]? fullWindow = null;
        progress?.Invoke(0, source.Length);
        foreach (var (start, length, limit) in source.Segments(segmentTarget, MaxBlock))
        {
            bool aligned = false;
            int position = 0;
            while (position < limit && position + 12L <= length)
            {
                int stop = (int)Math.Min((long)position + WindowStep, limit);
                int end = (int)Math.Min((long)stop + 2 * MaxBlock, length);
                int from = Math.Max(0, position - 16);
                long windowStart = start + from;
                int count = end - from;
                var bytes = reuseWindow && count == FullWalkWindow
                    ? (fullWindow ??= new byte[FullWalkWindow])
                    : new byte[count];
                source.Read(windowStart, bytes);
                Action<int>? report = progress == null ? null : offset => progress(windowStart + offset, source.Length);
                position = from + WalkWindow(bytes, bytes.Length, position - from, stop - from, ref aligned, knownIds,
                    (data, offset, size, cls, eid) => visit(data, offset, size, cls, eid,
                        new(source, windowStart + offset, checked((int)size + 16))),
                    visitRecord, report);
            }
        }
        if (source.Length > 0) progress?.Invoke(source.Length, source.Length);
    }

    private static void ScanWindows(PartitionChunks chunks, HashSet<uint> targetIds, LocatedBlockVisitor visit,
        long segmentTarget, int maxBlock)
    {
        var source = new PartitionChunks.WindowSource(chunks);
        // Preserve the marker order of the concatenated segment, also when it spans several windows.
        foreach (var (start, length, limit) in source.Segments(segmentTarget, maxBlock))
            ScanTargetSegment(source, start, length, limit, maxBlock, targetIds, visit);
    }

    internal readonly record struct TargetLocation(long Start, uint Size, uint Owner, int Segment, ushort Class);

    internal sealed class TargetLocationIndex(PartitionChunks.WindowSource source, List<TargetLocation> hits)
    {
        internal int Count => hits.Count;

        internal void Visit(HashSet<uint> targetIds, LocatedTargetVisitor visit)
        {
            foreach (var hit in hits)
                if (targetIds.Contains(hit.Owner))
                    visit(hit.Size, hit.Class, hit.Owner, new(source, hit.Start, checked((int)hit.Size + 16)));
        }
    }

    internal static TargetLocationIndex? ScanTargetLocations(IReadOnlyList<byte[]> chunks, HashSet<uint> targetIds,
        LocatedTargetVisitor visit, int maxBufferedHits = 262_144, int maxCachedHits = 0, int segmentTarget = SegmentTarget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBufferedHits);
        ArgumentOutOfRangeException.ThrowIfNegative(maxCachedHits);
        if (targetIds.Count == 0) return null;
        if (chunks is not PartitionChunks { Store: not null } stored)
        {
            ScanLocated(chunks, targetIds, (_, _, size, cls, owner, block) => visit(size, cls, owner, block));
            return null;
        }

        var source = new PartitionChunks.WindowSource(stored);
        const int headerSize = 16;
        var bytes = new byte[(int)Math.Min(source.Length, WindowStep + headerSize)];
        List<TargetLocation>[] hits = [new(), new(), new()];
        List<TargetLocation>? cached = maxCachedHits == 0 ? null : new();
        int segment = 0;
        foreach (var (start, length, limit) in source.Segments(segmentTarget, MaxTargetBlock))
        {
            int count = 0;
            for (int position = 0; position < limit && count <= maxBufferedHits;)
            {
                int stop = (int)Math.Min((long)position + WindowStep, limit);
                // Positions are retained here. The selected block bodies are read separately.
                int end = (int)Math.Min((long)stop + headerSize, length);
                long windowStart = start + position;
                int windowLength = end - position;
                source.Read(windowStart, bytes.AsSpan(0, windowLength));
                bool cacheWindow = cached != null;
                ScanWindow(bytes, windowLength, length - position, 0, stop - position, null, MaxTargetBlock,
                    cacheWindow ? null : targetIds, (_, offset, size, cls, owner) =>
                {
                    var hit = new TargetLocation(windowStart + offset, size, owner, segment, cls);
                    if (cached != null)
                    {
                        if (cached.Count == maxCachedHits) cached = null;
                        else cached.Add(hit);
                    }
                    if (cacheWindow && !targetIds.Contains(owner)) return;
                    if (count++ < maxBufferedHits)
                    {
                        int group = cls == 0x07D7 ? 0 : cls == 0x07D6 ? 1 : 2;
                        hits[group].Add(hit);
                    }
                });
                position = stop;
            }

            if (count > maxBufferedHits)
            {
                // The buffered scan may have left windows unread. A partial index cannot answer later searches.
                cached = null;
                ScanTargetSegment(source, start, length, limit, MaxTargetBlock, targetIds,
                    (_, _, size, cls, owner, block) => visit(size, cls, owner, block));
            }
            else
                // Defer only offsets so the window can be released, then replay the established marker order.
                foreach (var group in hits)
                    foreach (var hit in group)
                        visit(hit.Size, hit.Class, hit.Owner, new(source, hit.Start, checked((int)hit.Size + 16)));
            foreach (var group in hits) group.Clear();
            segment++;
        }

        if (cached == null) return null;
        cached.Sort(static (a, b) =>
        {
            int bySegment = a.Segment.CompareTo(b.Segment);
            if (bySegment != 0) return bySegment;
            int byClass = b.Class.CompareTo(a.Class); // 0x07D7, 0x07D6, 0x0346
            return byClass != 0 ? byClass : a.Start.CompareTo(b.Start);
        });
        return new(source, cached);
    }

    private static void ScanTargetSegment(PartitionChunks.WindowSource source, long start, int length, int limit,
        int maxBlock, HashSet<uint> targetIds, LocatedBlockVisitor visit)
    {
        foreach (byte marker in TargetMarkers)
            for (int position = 0; position < limit;)
            {
                int stop = (int)Math.Min((long)position + WindowStep, limit);
                int end = (int)Math.Min((long)stop + maxBlock + 16, length);
                long windowStart = start + position;
                var bytes = source.Read(windowStart, end - position);
                ScanWindow(bytes, bytes.Length, bytes.Length, 0, stop - position, marker, maxBlock, targetIds,
                    (data, offset, size, cls, eid) => visit(data, offset, size, cls, eid,
                        new(source, windowStart + offset, checked((int)size + 16))));
                position = stop;
            }
    }
}
