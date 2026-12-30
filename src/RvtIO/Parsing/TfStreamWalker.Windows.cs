using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

internal static partial class TfStreamWalker
{
    private const int WindowStep = 16 * 1024 * 1024;
    private const int FullWalkWindow = WindowStep + 2 * MaxBlock + 16;

    internal delegate void LocatedTargetVisitor(uint size, ushort classId, uint owner, PartitionChunks.Block block);

    private static TargetLocationIndex? WalkWindows(PartitionChunks chunks, HashSet<uint> knownIds, LocatedBlockVisitor visit,
        RecordVisitor? visitRecord, Action<long, long>? progress, long segmentTarget, bool reuseWindow = false,
        int maxIndexedHits = 0)
    {
        var source = new PartitionChunks.WindowSource(chunks);
        // The marker search has a larger overlap and a different class order than the anchored walk.
        // Share the bytes, but advance its own logical segments and publish only a complete index.
        using var segments = maxIndexedHits > 0 ? source.Segments(segmentTarget, MaxTargetBlock).GetEnumerator() : null;
        var index = segments?.MoveNext() == true ? new TargetLocationIndex(source, chunks.Store!, maxIndexedHits) : null;
        long indexed = 0;
        byte[]? fullWindow = null, previous = null;
        long previousStart = 0;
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
                // Located visitors borrow the window read-only. Carry its lookahead across
                // window and segment boundaries, including when a block advanced past stop.
                int carried = 0;
                long shift = windowStart - previousStart;
                if (previous != null && shift >= 0 && shift < previous.Length)
                {
                    carried = Math.Min(count, previous.Length - (int)shift);
                    previous.AsSpan((int)shift, carried).CopyTo(bytes);
                }
                source.Read(windowStart + carried, bytes.AsSpan(carried));
                if (reuseWindow)
                {
                    previous = bytes;
                    previousStart = windowStart;
                }
                if (index != null && !index.TryAppendWindow(bytes, windowStart, segments!, ref indexed))
                    index = null;
                Action<int>? report = progress == null ? null : offset => progress(windowStart + offset, source.Length);
                position = from + WalkWindow(bytes, bytes.Length, position - from, stop - from, ref aligned, knownIds,
                    (data, offset, size, cls, eid) => visit(data, offset, size, cls, eid,
                        new(source, windowStart + offset, checked((int)size + 16))),
                    visitRecord, report);
            }
        }
        if (source.Length > 0) progress?.Invoke(source.Length, source.Length);
        return indexed == source.Length ? index : null;
    }

    private static void ScanWindows(PartitionChunks chunks, HashSet<uint> targetIds, LocatedBlockVisitor visit,
        long segmentTarget, int maxBlock)
    {
        var source = new PartitionChunks.WindowSource(chunks);
        // Preserve the marker order of the concatenated segment, also when it spans several windows.
        foreach (var (start, length, limit) in source.Segments(segmentTarget, maxBlock))
            ScanTargetSegment(source, start, length, limit, maxBlock, targetIds, visit);
    }

    private readonly record struct TargetLocation(long Start, uint Size, uint Owner);
    private static readonly ushort[] TargetClasses = [0x07D7, 0x07D6, 0x0346];
    private const int TargetHeaderSize = 16;
    internal const int MaxScratchTargetLocations = 2_097_152; // 32 MiB of 16-byte entries.

    internal sealed class TargetLocationIndex(PartitionChunks.WindowSource source, PartitionChunks.Backing store, int limit)
    {
        internal const int LocationsPerPage = 8_192;
        private readonly record struct Page(ushort Class, PartitionChunks.Chunk Data);
        private readonly List<TargetLocation>[] pending = [new(), new(), new()];
        private readonly List<Page>[] segmentPages = [new(), new(), new()];
        private readonly List<Page> orderedPages = [];
        private readonly TargetLocation[] readBuffer = new TargetLocation[LocationsPerPage];

        internal int Count { get; private set; }

        internal bool TryAppendWindow(byte[] bytes, long windowStart,
            IEnumerator<(long Start, int Length, int Limit)> segments, ref long indexed)
        {
            // Leave an incomplete header to the next overlapping window. A gap requires
            // the ordinary search, even if no marker has been found so far.
            if (indexed < windowStart) return false;
            long end = windowStart + bytes.Length;
            if (end < source.Length) end -= TargetHeaderSize;
            while (indexed < end)
            {
                var (start, length, scanLimit) = segments.Current;
                long stop = Math.Min(end, start + scanLimit);
                bool complete = true;
                if (indexed < stop)
                {
                    int available = (int)Math.Min(int.MaxValue, start + length - windowStart);
                    ScanWindow(bytes, bytes.Length, available, (int)(indexed - windowStart), (int)(stop - windowStart),
                        null, MaxTargetBlock, null, (_, offset, size, cls, owner) =>
                        {
                            if (complete) complete = TryAdd(new(windowStart + offset, size, owner), TargetGroup(cls));
                        });
                    if (!complete) return false;
                    indexed = stop;
                }
                if (indexed == start + scanLimit)
                {
                    if (!TryFinishSegment()) return false;
                    if (!segments.MoveNext()) return indexed == source.Length;
                }
            }
            return true;
        }

        internal bool TryScanSegment(byte[] bytes, long start, int length, int scanEnd, HashSet<uint> targets,
            LocatedTargetVisitor visit)
        {
            bool complete = true;
            ScanLocationWindows(source, bytes, start, length, scanEnd, null, () => complete, (hit, group) =>
            {
                if (complete) complete = TryAdd(hit, group);
            });
            int firstPage = orderedPages.Count;
            if (!complete || !TryFinishSegment()) return false;
            VisitPages(firstPage, targets, visit);
            return true;
        }

        private bool TryAdd(TargetLocation hit, int group)
        {
            if (Count == limit)
            {
                DiagnosticSink.WriteLine("Geometry target index exceeded its scratch limit. Resuming ordinary searches.");
                return false;
            }
            Count++;
            pending[group].Add(hit);
            return pending[group].Count < LocationsPerPage || TryFlush(group);
        }

        private bool TryFinishSegment()
        {
            // Within each segment visit the marker classes in priority order, then by source offset.
            // No callback runs until every page of this segment is available.
            for (int group = 0; group < pending.Length; group++)
            {
                if (!TryFlush(group)) return false;
                orderedPages.AddRange(segmentPages[group]);
                segmentPages[group].Clear();
            }
            return true;
        }

        private bool TryFlush(int group)
        {
            var locations = pending[group];
            if (locations.Count == 0) return true;
            try
            {
                var data = store.Add(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(locations)));
                segmentPages[group].Add(new(TargetClasses[group], data));
                locations.Clear();
                return true;
            }
            catch (PartitionChunks.StorageFailure failure)
            {
                DiagnosticSink.WriteLine($"Could not append the geometry target index. Resuming ordinary searches. {failure.Message}");
                return false;
            }
        }

        internal void Visit(HashSet<uint> targets, LocatedTargetVisitor visit) => VisitPages(0, targets, visit);

        private void VisitPages(int firstPage, HashSet<uint> targets, LocatedTargetVisitor visit)
        {
            for (int i = firstPage; i < orderedPages.Count; i++)
            {
                var page = orderedPages[i];
                // Keep index pages out of the shared partition cache.
                var bytes = MemoryMarshal.AsBytes(readBuffer.AsSpan())[..page.Data.Length];
                store.ReadSlice(page.Data, 0, bytes);
                foreach (var location in MemoryMarshal.Cast<byte, TargetLocation>(bytes))
                    if (targets.Contains(location.Owner))
                        VisitTargetLocation(source, visit, location, page.Class);
            }
        }
    }

    internal static TargetLocationIndex? ScanTargetLocations(IReadOnlyList<byte[]> chunks, HashSet<uint> targetIds,
        LocatedTargetVisitor visit, int maxBufferedHits = 262_144, int maxIndexedHits = 0, int segmentTarget = SegmentTarget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBufferedHits);
        ArgumentOutOfRangeException.ThrowIfNegative(maxIndexedHits);
        if (targetIds.Count == 0) return null;
        if (chunks is not PartitionChunks { Store: not null } stored)
        {
            ScanLocated(chunks, targetIds, (_, _, size, cls, owner, block) => visit(size, cls, owner, block));
            return null;
        }

        var source = new PartitionChunks.WindowSource(stored);
        var bytes = new byte[(int)Math.Min(source.Length, WindowStep + TargetHeaderSize)];
        List<TargetLocation>[] hits = [new(), new(), new()];
        var index = maxIndexedHits == 0 ? null : new TargetLocationIndex(source, stored.Store, maxIndexedHits);
        foreach (var (start, length, limit) in source.Segments(segmentTarget, MaxTargetBlock))
        {
            if (index != null && index.TryScanSegment(bytes, start, length, limit, targetIds, visit))
                continue;

            // Earlier segments have already visited their targets. Discard the incomplete index
            // and use the ordinary search for this segment and the rest of the read.
            index = null;
            int count = 0;
            ScanLocationWindows(source, bytes, start, length, limit, targetIds, () => count <= maxBufferedHits,
                (hit, group) =>
            {
                if (count++ < maxBufferedHits) hits[group].Add(hit);
            });

            if (count > maxBufferedHits)
                ScanTargetSegment(source, start, length, limit, MaxTargetBlock, targetIds,
                    (_, _, size, cls, owner, block) => visit(size, cls, owner, block));
            else
                for (int group = 0; group < hits.Length; group++)
                    foreach (var hit in hits[group])
                        VisitTargetLocation(source, visit, hit, TargetClasses[group]);
            foreach (var group in hits) group.Clear();
        }
        return index;
    }

    private static int TargetGroup(ushort cls) => cls == 0x07D7 ? 0 : cls == 0x07D6 ? 1 : 2;

    private static void ScanLocationWindows(PartitionChunks.WindowSource source, byte[] bytes, long start, int length,
        int limit, HashSet<uint>? targets, Func<bool> continueScan, Action<TargetLocation, int> record)
    {
        for (int position = 0; position < limit && continueScan();)
        {
            int stop = (int)Math.Min((long)position + WindowStep, limit);
            // Positions are retained here. The selected block bodies are read separately.
            int end = (int)Math.Min((long)stop + TargetHeaderSize, length);
            long windowStart = start + position;
            int windowLength = end - position;
            source.Read(windowStart, bytes.AsSpan(0, windowLength));
            ScanWindow(bytes, windowLength, length - position, 0, stop - position, null, MaxTargetBlock,
                targets, (_, offset, size, cls, owner) => record(new(windowStart + offset, size, owner), TargetGroup(cls)));
            position = stop;
        }
    }

    private static void VisitTargetLocation(PartitionChunks.WindowSource source, LocatedTargetVisitor visit,
        TargetLocation hit, ushort classId)
        => visit(hit.Size, classId, hit.Owner, new(source, hit.Start, checked((int)hit.Size + TargetHeaderSize)));

    private static void ScanTargetSegment(PartitionChunks.WindowSource source, long start, int length, int limit,
        int maxBlock, HashSet<uint> targetIds, LocatedBlockVisitor visit)
    {
        var markers = BlockMarkers.OfFile();
        foreach (ushort marker in (ReadOnlySpan<ushort>)[markers.Current, markers.Earlier, markers.Curve])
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
