using System.Buffers;
using System.Security.Cryptography;
using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>
/// Which copy of an element's records is the current one when several partition streams hold the element (a file saved
/// incrementally appends a partition with the modified elements and leaves the older copies in the older partitions).
///
/// The rule, checked on real files: the element row's m_lastModificationDate selects an increment through
/// Global/DocumentIncrementTable (<see cref="DocumentIncrementTable.Route"/>), the increment ordinal is the number of the partition
/// stream, and that partition's copy is current. The table is followed where the copy it names is the latest holder's copy or has
/// its bytes (measured: 1,559 of the 1,570 ids whose copies differ, and 10 more).
/// Where neither the increment of the element's last modification nor the one the table names for it holds the element, a later save
/// moved it. The number of a partition stream is the save that wrote it, so a copy in a later partition than the increment of the last
/// modification was written after that modification and holds its result: the latest holder's copy is current when its partition is later
/// and the holder's own row is consistent and still holds elements. The table need not record the move: its version histories lead to the
/// latest holder for only part of these elements. A table with a permutation of the episodes is not followed this way.
/// Any other case keeps every copy. Copies that are byte-identical in all three channels are interchangeable: the one in the stream
/// the reader decompresses first stays.
/// Records of the keyed content blocks (loaded family documents) are never project elements and are not touched.
/// An element without an ElemTable row, or a table that does not decode, leaves every copy in place.
/// </summary>
internal static class RecordRouting
{
    /// <summary>One element record (all three channels counted) of the null-key map of one partition stream.</summary>
    internal readonly record struct Item(int Partition, ulong Owner, long Offset, int Length);

    /// <summary>One partition holding the element, with the combined length of its channel items.</summary>
    internal readonly record struct Holder(int Partition, long Length);

    /// <summary>The items of every partition stream and how to read them; build with <see cref="Collect"/>.</summary>
    internal sealed class Census
    {
        internal required FormatsSchema Schema { get; init; }
        internal required PartitionFraming.Tags Tags { get; init; }
        internal required int IdWidth { get; init; }
        internal Dictionary<ulong, List<Holder>> Holders { get; } = [];
        /// <summary>What tells the copies of one element apart: SHA-256 over all its items (the three channels in file order) in one
        /// partition stream, or their total length where no other copy of the element has that length.</summary>
        internal Dictionary<(ulong Owner, int Partition), byte[]> Digests { get; } = [];
        /// <summary>Stored length of each partition stream: the reader decompresses the longest first.</summary>
        internal Dictionary<int, long> StreamLengths { get; } = [];
        internal List<Item> Items { get; } = [];
        internal Dictionary<int, List<int>> SegmentLengths { get; } = [];
        internal int KeyedRecords { get; set; }
    }

    /// <summary>The marker classes and id width of the file, or null (with the reason) when the schema does not declare them.</summary>
    internal static Census? Begin(FormatsSchema? schema, out string? failure)
    {
        failure = null;
        if (schema == null) { failure = "no schema"; return null; }
        if (PartitionFraming.TagsOf(schema, allowUnsigned: true) is not { } tags) { failure = "schema has no framing marker classes"; return null; }
        if (ElemTableLayout.IdWidth(schema) is not int width) { failure = "schema has no element id width of the release in force"; return null; }
        return new Census { Schema = schema, Tags = tags, IdWidth = width };
    }

    /// <summary>Walks one partition stream into the census; false (with the reason) when its framing does not hold.</summary>
    internal static bool Collect(Census census, int partition, byte[] raw, out string? failure,
        Action<PartitionFraming.Record>? visit = null)
        => CollectCore(census, partition, raw, null, out failure, visit);

    internal static bool CollectStream(Census census, int partition, Stream stream, out string? failure)
        => CollectCore(census, partition, null, stream, out failure);

    private static bool CollectCore(Census census, int partition, byte[]? raw, Stream? stream, out string? failure,
        Action<PartitionFraming.Record>? visit = null)
    {
        var lengths = new List<int>();
        var holders = new List<(ulong Owner, long Offset, int Length)>();
        var hashers = new Dictionary<ulong, IncrementalHash>();
        int keyed = 0;
        bool ok;
        try
        {
            void CollectRecord(PartitionFraming.Record r)
            {
                if (r.Owner == (census.IdWidth == 8 ? ulong.MaxValue : uint.MaxValue)) return;
                if (r.Block != 0) { if (r.Channel == 101) keyed++; return; }
                visit?.Invoke(r);
                holders.Add((r.Owner, r.Offset, r.Item.Length));
                if (!hashers.TryGetValue(r.Owner, out var hasher))
                    hashers[r.Owner] = hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hasher.AppendData(r.Item.Span);
            }
            ok = stream == null ? PartitionFraming.Walk(raw!, census.Tags, census.IdWidth, CollectRecord, out failure, out _, lengths)
                : PartitionFraming.WalkStream(stream, census.Tags, census.IdWidth, CollectRecord, out failure, out _, segmentLengths: lengths);
            if (!ok) return false;
            foreach (var (owner, hasher) in hashers) census.Digests[(owner, partition)] = hasher.GetHashAndReset();
        }
        finally
        {
            foreach (var hasher in hashers.Values) hasher.Dispose();
        }
        census.StreamLengths[partition] = raw?.LongLength ?? stream!.Length;
        census.SegmentLengths[partition] = lengths;
        census.KeyedRecords += keyed;
        foreach (var (owner, offset, length) in holders) AddProjectItem(census, partition, owner, offset, length);
        return true;
    }

    /// <summary>The census of partition streams the reader has already cut by their framing (<see cref="PartitionFraming.Framed"/>,
    /// with <see cref="PartitionFraming.Framed.KeyedRecordCount"/> counted), so no stream is read or inflated a second time. It holds
    /// what <see cref="Collect"/> gives for the same streams, except that digests are taken only of the elements <see cref="Current"/>
    /// compares: those with a row that several partitions hold. Copies are read only where their lengths leave the answer open.
    /// False, with the census untouched, when a stream has no framing, no partition number, a number another stream has too, or
    /// another id width.</summary>
    internal static bool TryCollectFramed(Census census, IReadOnlyList<ElemTableLayout.Row> rows,
        IReadOnlyList<PartitionFraming.Framed?> frames, IReadOnlyList<long> streamLengths)
    {
        if (frames.Count != streamLengths.Count) return false;
        var partitions = new HashSet<int>();
        foreach (var frame in frames)
        {
            if (frame?.Partition is not int partition || frame.IdWidth != census.IdWidth || !partitions.Add(partition))
                return false;
        }

        for (int index = 0; index < frames.Count; index++)
        {
            var frame = frames[index]!;
            int partition = frame.Partition!.Value;
            bool newPartition = !census.StreamLengths.ContainsKey(partition);
            census.StreamLengths[partition] = streamLengths[index];
            var lengths = new List<int>(frame.Segments.Count);
            for (int segment = 0; segment < frame.Segments.Count; segment++)
                lengths.Add(PartitionChunks.LengthAt(frame.Segments, segment));
            census.SegmentLengths[partition] = lengths;
            census.KeyedRecords += frame.KeyedRecordCount;
            foreach (var item in frame.Items) AddProjectItem(census, partition, item.Owner, item.Offset, item.Length, newPartition);
        }

        var repeated = new HashSet<ulong>();
        foreach (var row in rows)
            if (census.Holders.TryGetValue((ulong)row.Id, out var holders) && holders.Count > 1) repeated.Add((ulong)row.Id);
        if (repeated.Count == 0) return true;
        DigestByUniqueLength(census, repeated);
        foreach (var frame in frames)
        {
            int partition = frame!.Partition!.Value;
            var hashers = new Dictionary<ulong, IncrementalHash>();
            try
            {
                foreach (var item in frame.Items)
                {
                    if (!repeated.Contains(item.Owner) || census.Digests.ContainsKey((item.Owner, partition))) continue;
                    if (!hashers.TryGetValue(item.Owner, out var hasher))
                        hashers[item.Owner] = hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var (bytes, start) = frame.ReadItem(item);
                    hasher.AppendData(bytes.AsSpan(start, item.Length));
                }
                foreach (var (owner, hasher) in hashers) census.Digests[(owner, partition)] = hasher.GetHashAndReset();
            }
            finally
            {
                foreach (var hasher in hashers.Values) hasher.Dispose();
            }
        }
        return true;
    }

    /// <summary>Uses the total length as the digest of each copy whose length differs from all other copies of its element.</summary>
    private static void DigestByUniqueLength(Census census, HashSet<ulong> repeated)
    {
        // The copies of one element at a time, sorted so that equal lengths are neighbours.
        var copies = new List<Holder>();
        foreach (ulong owner in repeated)
        {
            var holders = census.Holders[owner];
            if (holders.Count == 2)
            {
                var first = holders[0];
                var second = holders[1];
                if (first.Length != second.Length)
                {
                    census.Digests[(owner, first.Partition)] = BitConverter.GetBytes(first.Length);
                    census.Digests[(owner, second.Partition)] = BitConverter.GetBytes(second.Length);
                }
                continue;
            }
            copies.Clear();
            copies.AddRange(holders);
            copies.Sort(static (a, b) => a.Length.CompareTo(b.Length));
            for (int i = 0; i < copies.Count; i++)
            {
                var (partition, length) = copies[i];
                if ((i == 0 || copies[i - 1].Length != length) && (i + 1 == copies.Count || copies[i + 1].Length != length))
                    census.Digests[(owner, partition)] = BitConverter.GetBytes(length);
            }
        }
    }

    private static void AddProjectItem(Census census, int partition, ulong owner, long offset, int length, bool newPartition = false)
    {
        census.Items.Add(new Item(partition, owner, offset, length));
        if (!census.Holders.TryGetValue(owner, out var holders))
            census.Holders[owner] = holders = new List<Holder>(2);
        // All items from one framed partition arrive together, so its holder, if present, is last.
        int index = holders.Count - 1;
        if (index >= 0 && holders[index].Partition != partition)
            index = newPartition ? -1 : IndexOfPartition(holders, partition);
        if (index < 0) holders.Add(new(partition, length));
        else holders[index] = new(partition, holders[index].Length + length);
    }

    internal static int IndexOfPartition(List<Holder> holders, int partition)
    {
        for (int i = 0; i < holders.Count; i++)
            if (holders[i].Partition == partition) return i;
        return -1;
    }

    /// <summary>The partition whose copy of every repeated element is current (elements held by one partition are absent).</summary>
    internal static Dictionary<ulong, int> Current(Census census, IReadOnlyList<ElemTableLayout.Row> rows, DocumentIncrementTable.Table table)
    {
        var byId = new Dictionary<ulong, ElemTableLayout.Row>(rows.Count);
        foreach (var row in rows) byId[(ulong)row.Id] = row;
        var current = new Dictionary<ulong, int>();
        foreach (var (owner, partitions) in census.Holders)
        {
            if (partitions.Count < 2 || !byId.TryGetValue(owner, out var row)) continue;
            int? routed = row.LastModificationDate is int episode ? DocumentIncrementTable.Route(table, episode) : null;
            // Byte-identical copies are interchangeable. Keep the one in the stream the reader decompresses first (the longest, then
            // the lowest number): the scanners that walk the chunks in order have always reached that one.
            var digests = partitions.Select(p => census.Digests[(owner, p.Partition)]).ToList();
            int keep;
            if (digests.All(d => d.AsSpan().SequenceEqual(digests[0])))
                keep = partitions.OrderByDescending(p => census.StreamLengths[p.Partition]).ThenBy(p => p.Partition).First().Partition;
            else
            {
                if (routed is not int partition) continue;
                int at = IndexOfPartition(partitions, partition);
                int latest = partitions.Max(p => p.Partition);
                // Follow the table if its copy matches the latest one or a later save moved the element.
                bool canKeepLatest = at >= 0
                    ? digests[at].AsSpan().SequenceEqual(census.Digests[(owner, latest)])
                    : table.Permutation.Count == 0 && WrittenAfter(row.LastModificationDate!.Value, partitions, latest);
                if (!canKeepLatest)
                    continue;
                keep = latest;
            }
            current[owner] = keep;
        }
        return current;

        // The increment of the episode no longer holds the element, and a later one that still counts elements does.
        bool WrittenAfter(int episode, List<Holder> holders, int latest)
        {
            int written = DocumentIncrementTable.IncrementOf(table, episode);
            // an increment that still holds it contradicts the redirect the table named
            return written >= 0 && IndexOfPartition(holders, written) < 0 && latest > written
                && DocumentIncrementTable.KeepsElements(table, latest);
        }
    }

    /// <summary>Byte ranges (in the inflated stream of the partition) of the records that are not the current copy.</summary>
    internal static Dictionary<int, List<(long Start, int Length)>> StaleByPartition(Census census, Dictionary<ulong, int> current)
    {
        var byPartition = new Dictionary<int, List<(long Start, int Length)>>();
        if (current.Count == 0) return byPartition;
        foreach (var item in census.Items)
            if (current.TryGetValue(item.Owner, out int keep) && keep != item.Partition)
            {
                if (!byPartition.TryGetValue(item.Partition, out var ranges)) byPartition[item.Partition] = ranges = [];
                ranges.Add((item.Offset, item.Length));
            }
        foreach (var ranges in byPartition.Values) ranges.Sort();
        return byPartition;
    }

    /// <summary>The records of the framing of one partition stream without those the given ranges (<see cref="StaleByPartition"/>) mark as not
    /// current: both walks of the stream place an item at the same offset.</summary>
    internal static void Drop(List<PartitionFraming.ProjectItem> items, IReadOnlyList<(long Start, int Length)> stale)
    {
        var staleAt = stale.Select(s => s.Start).ToHashSet();
        items.RemoveAll(i => staleAt.Contains(i.Offset));
    }

    /// <summary>The framing of a partition stream on the chunks <see cref="Prune"/> left of it. The records that stay lie where
    /// they did in the stream without the removed ranges: every one moves back by the bytes removed before it. The chunks the
    /// pruning changed are then held once, by the stream and by its framing alike. <paramref name="removed"/> is in stream order
    /// and holds whole records, none of them a record of <paramref name="framed"/>.</summary>
    internal static PartitionFraming.Framed OnPruned(PartitionFraming.Framed framed, IReadOnlyList<byte[]> pruned,
        IReadOnlyList<(long Start, int Length)> removed)
    {
        var starts = new long[removed.Count];
        var before = new long[removed.Count + 1];   // the bytes the first ranges removed
        for (int index = 0; index < removed.Count; index++)
        {
            starts[index] = removed[index].Start;
            before[index + 1] = before[index] + removed[index].Length;
        }
        long Moved(long offset)
        {
            int at = IntegerSort.BinarySearch<long>(starts, offset);
            return offset - before[at < 0 ? ~at : at];
        }
        for (int index = 0; index < framed.Items.Count; index++)
            framed.Items[index] = framed.Items[index] with { Offset = Moved(framed.Items[index].Offset) };
        return new PartitionFraming.Framed(pruned, framed.Items, framed.IdWidth, framed.Partition)
        {
            FamilyEntityCandidates = [.. framed.FamilyEntityCandidates.Select(candidate =>
                candidate with { Item = candidate.Item with { Offset = Moved(candidate.Item.Offset) } })],
            FamilyKeys = framed.FamilyKeys,
            KeyedRecordCount = framed.KeyedRecordCount,
            Unsigned = framed.Unsigned,
            FamilyAnnotationItems = framed.FamilyAnnotationItems?.Select(entry =>
                (entry.Key, Item: entry.Item with { Offset = Moved(entry.Item.Offset) })).ToList(),
        };
    }

    /// <summary>The chunks of one partition stream without the given byte ranges of its inflated stream. Null when the chunks are
    /// not the segments of the framing (same count, same lengths), so a range could not be placed exactly.</summary>
    internal static List<byte[]>? Prune(IReadOnlyList<byte[]> chunks, IReadOnlyList<int> segmentLengths, IReadOnlyList<(long Start, int Length)> ranges)
        => PruneCore(chunks, segmentLengths, ranges)?.ToList();

    internal static PartitionChunks? PrunePartition(PartitionChunks chunks, IReadOnlyList<int> segmentLengths, IReadOnlyList<(long Start, int Length)> ranges)
        => PruneCore(chunks, segmentLengths, ranges);

    private static PartitionChunks? PruneCore(IReadOnlyList<byte[]> chunks, IReadOnlyList<int> segmentLengths, IReadOnlyList<(long Start, int Length)> ranges)
    {
        if (chunks.Count != segmentLengths.Count) return null;
        for (int i = 0; i < chunks.Count; i++)
            if (PartitionChunks.LengthAt(chunks, i) != segmentLengths[i]) return null;
        var stored = chunks as PartitionChunks;
        var result = new PartitionChunks(stored?.Store) { StreamName = stored?.StreamName };
        long chunkStart = 0;
        int next = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            long chunkEnd = chunkStart + segmentLengths[i];
            // a chunk no range reaches is kept as it is (the framing of the stream holds on to it as well)
            if (next >= ranges.Count || ranges[next].Start >= chunkEnd)
            {
                if (stored == null) result.Add(chunks[i]);
                else result.Add(stored.Reference(i));
                chunkStart = chunkEnd;
                continue;
            }
            if (stored?.Store is { } backing && stored.Reference(i) is { Memory: null } source
                && PartitionChunks.Backing.IsCacheable(source.Length))
            {
                // Survivors only move towards the start. Compact a private copy in one pass
                // so the framing and the scratch cache still see the original bytes.
                byte[] buffer = ArrayPool<byte>.Shared.Rent(source.Length);
                try
                {
                    backing.ReadSlice(source, 0, buffer.AsSpan(0, source.Length));
                    int length = CopyKept(buffer, buffer);
                    result.AddBorrowed(buffer.AsSpan(0, length));
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            else
            {
                // Count first when the input is shared or too large to borrow a buffer.
                byte[] chunk = chunks[i];
                byte[] kept = new byte[CopyKept(chunk, null)];
                CopyKept(chunk, kept);
                result.Add(kept);
            }
            chunkStart = chunkEnd;

            int CopyKept(byte[] chunk, byte[]? kept)
            {
                int at = next;
                long position = chunkStart;
                int written = 0;
                while (at < ranges.Count && ranges[at].Start < chunkEnd)
                {
                    var (start, length) = ranges[at];
                    long from = Math.Max(start, chunkStart), to = Math.Min(start + length, chunkEnd);
                    if (from > position) Keep(position, from);
                    position = Math.Max(position, to);
                    if (start + length <= chunkEnd) at++; else break; // a range that continues into the next chunk stays current
                }
                if (position < chunkEnd) Keep(position, chunkEnd);
                if (kept != null) next = at;
                return written;

                void Keep(long from, long to)
                {
                    int count = (int)(to - from);
                    if (kept != null) Array.Copy(chunk, (int)(from - chunkStart), kept, written, count);
                    written += count;
                }
            }
        }
        return result;
    }
}
