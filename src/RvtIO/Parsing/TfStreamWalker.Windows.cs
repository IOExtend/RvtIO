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

    internal static void ScanTargetLocations(IReadOnlyList<byte[]> chunks, HashSet<uint> targetIds,
        LocatedTargetVisitor visit, int maxBufferedHits = 262_144)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBufferedHits);
        if (targetIds.Count == 0) return;
        if (chunks is not PartitionChunks { Store: not null } stored)
        {
            ScanLocated(chunks, targetIds, (_, _, size, cls, owner, block) => visit(size, cls, owner, block));
            return;
        }

        var source = new PartitionChunks.WindowSource(stored);
        var bytes = new byte[(int)Math.Min(source.Length, WindowStep + MaxTargetBlock + 16)];
        List<(long Start, uint Size, ushort Class, uint Owner)>[] hits = [new(), new(), new()];
        foreach (var (start, length, limit) in source.Segments(SegmentTarget, MaxTargetBlock))
        {
            int count = 0;
            for (int position = 0; position < limit && count <= maxBufferedHits;)
            {
                int stop = (int)Math.Min((long)position + WindowStep, limit);
                int end = (int)Math.Min((long)stop + MaxTargetBlock + 16, length);
                long windowStart = start + position;
                int windowLength = end - position;
                source.Read(windowStart, bytes.AsSpan(0, windowLength));
                ScanWindow(bytes, windowLength, 0, stop - position, null, MaxTargetBlock, targetIds, (_, offset, size, cls, owner) =>
                {
                    if (count++ < maxBufferedHits)
                    {
                        int group = cls == 0x07D7 ? 0 : cls == 0x07D6 ? 1 : 2;
                        hits[group].Add((windowStart + offset, size, cls, owner));
                    }
                });
                position = stop;
            }

            if (count > maxBufferedHits)
                ScanTargetSegment(source, start, length, limit, MaxTargetBlock, targetIds,
                    (_, _, size, cls, owner, block) => visit(size, cls, owner, block));
            else
                // Defer only offsets so the window can be released, then replay the established marker order.
                foreach (var group in hits)
                    foreach (var hit in group)
                        visit(hit.Size, hit.Class, hit.Owner, new(source, hit.Start, checked((int)hit.Size + 16)));
            foreach (var group in hits) group.Clear();
        }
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
                ScanWindow(bytes, bytes.Length, 0, stop - position, marker, maxBlock, targetIds,
                    (data, offset, size, cls, eid) => visit(data, offset, size, cls, eid,
                        new(source, windowStart + offset, checked((int)size + 16))));
                position = stop;
            }
    }
}
