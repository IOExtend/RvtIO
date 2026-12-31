using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

internal static class BrowserNameScan
{
    internal const int InputLimit = 1024 * 1024;
    internal static Func<HashSet<uint>, bool, IQueue?>? QueueFactory { get; set; }
    internal static Func<byte[], bool, IQueue?>? IndexedQueueFactory { get; set; }

    // Bound the extra index sent to each worker. Larger catalogs use the ordinary record scan.
    internal const int MaxCaptionGuids = BrowserPendingGeometry.MaxSinglePacketBytes / 16;

    internal static byte[] PackIndex(HashSet<uint> ids, Dictionary<Guid, string>? captions)
    {
        int count = captions?.Count ?? 0;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxCaptionGuids);
        int offset = checked(8 + ids.Count * sizeof(uint));
        var bytes = new byte[checked(offset + count * 16)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, ids.Count);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), count);
        var packed = MemoryMarshal.Cast<byte, uint>(bytes.AsSpan(8, ids.Count * sizeof(uint)));
        int next = 0;
        foreach (uint id in ids) packed[next++] = id;
        if (captions != null)
            foreach (var key in captions.Keys)
            {
                key.TryWriteBytes(bytes.AsSpan(offset, 16));
                offset += 16;
            }
        return bytes;
    }

    internal static HashSet<uint> ReadIds(ReadOnlySpan<byte> index)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(index);
        var ids = new HashSet<uint>(count);
        foreach (uint id in MemoryMarshal.Cast<byte, uint>(index.Slice(8, count * 4)))
            if (!ids.Add(id)) throw new InvalidDataException("Duplicate Revit element ID.");
        return ids;
    }

    internal sealed class CaptionMatches(Dictionary<Guid, string> captions, StringScanner.ElementIdIndex knownIds,
        bool[] nonRecords)
    {
        private readonly bool[] prefixes = RvtFileReader.BuildGuidPrefixSet(captions.Keys);
        internal Dictionary<Guid, uint>?[] ByChunk { get; } = new Dictionary<Guid, uint>?[nonRecords.Length];

        internal void ScanLocally(int index, ReadOnlySpan<byte> chunk)
        {
            if (nonRecords[index]) return;
            var ids = new Dictionary<Guid, uint>();
            RvtFileReader.MapRecordChunkGuids(chunk, captions, prefixes, knownIds, ids);
            // A failed batch can replace earlier worker results with empty local results.
            ByChunk[index] = ids.Count == 0 ? null : ids;
        }

        internal bool TryRead(int index, BinaryReader reader)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > captions.Count || count * 20L != reader.BaseStream.Length - reader.BaseStream.Position)
                return false;
            Dictionary<Guid, uint>? ids = null;
            Span<byte> bytes = stackalloc byte[16];
            for (int i = 0; i < count; i++)
            {
                reader.BaseStream.ReadExactly(bytes);
                var key = new Guid(bytes);
                uint id = reader.ReadUInt32();
                if (id < 100 || !knownIds.Contains(id) || !captions.ContainsKey(key)
                    || !(ids ??= new()).TryAdd(key, id)) return false;
            }
            if (!nonRecords[index]) ByChunk[index] = ids;
            return true;
        }
    }

    internal interface IQueue : IDisposable
    {
        int Capacity { get; }
        int Submit(ReadOnlySpan<byte> chunk);
        byte[] Collect(int ticket);
    }

    // While geometry workers are busy the coordinator can consume a prefix locally.
    // Feed the suffix to the same merge in source order, including on worker failure.
    // A chunk flagged in noNames (the keyed block of a family, of a verified unsigned partition) gives no names; its captions and
    // properties are still read.
    internal sealed class OrderedScan(PartitionChunks chunks, StringScanner.ElementIdIndex index,
        Dictionary<uint, List<string>> destination, bool namesAndCaptionsOnly, bool paged,
        PartitionChunks.ChunkScan? properties, CaptionMatches? captions, bool[]? noNames = null)
    {
        private readonly Dictionary<uint, List<string>>?[] results =
            new Dictionary<uint, List<string>>?[paged ? Math.Min(16, chunks.Count) : chunks.Count];
        private readonly Dictionary<uint, HashSet<string>> seen = new();
        // One copy of each name across the chunks; let go once the scan is complete.
        private Dictionary<string, string>? sharedStrings = new(StringComparer.Ordinal);
        internal int Completed { get; private set; }

        internal bool Advance()
        {
            if (Completed == chunks.Count || chunks.Reference(Completed).Length > InputLimit) return false;
            chunks.ScanChunk(Completed, (i, chunk) => ScanLocally(i, chunk.Span));
            Merge(1);
            return true;
        }

        internal void Finish(IQueue? queue, IProgress<RvtReadProgress>? progress)
        {
            try
            {
                var pipeline = queue == null ? null : new Pipeline(chunks, Completed, queue, properties, captions, noNames);
                var clock = progress == null ? null : System.Diagnostics.Stopwatch.StartNew();
                progress?.Report(new("element-properties", 0, chunks.Count));
                if (Completed > 0) progress?.Report(new("element-properties", Completed, chunks.Count));
                while (Completed < chunks.Count)
                {
                    int count = Math.Min(results.Length, chunks.Count - Completed);
                    if (pipeline != null && !pipeline.TryScan(count, results, ScanLocally))
                    {
                        pipeline = null;
                        queue!.Dispose();
                        queue = null;
                    }
                    if (pipeline == null)
                        PartitionChunks.ScanReadOnly(chunks, Completed, Completed + count, ScanLocally);
                    Merge(count);
                    if (clock != null && (Completed == chunks.Count || clock.ElapsedMilliseconds >= 500))
                    {
                        progress!.Report(new("element-properties", Completed, chunks.Count));
                        clock.Restart();
                    }
                }
            }
            finally
            {
                queue?.Dispose();
            }
        }

        private void ScanLocally(int i, ReadOnlySpan<byte> chunk)
        {
            var local = new Dictionary<uint, List<string>>();
            if (noNames?[i] != true) StringScanner.ScanChunkWithIndex(chunk, index, local, namesAndCaptionsOnly);
            results[i - Completed] = local.Count > 0 ? local : null;
            captions?.ScanLocally(i, chunk);
            properties?.Invoke(i, chunk);
        }

        private void Merge(int count)
        {
            RvtFileReader.MergeElemScanStringsInChunkOrder(results, destination, namesAndCaptionsOnly, seen,
                sharedStrings ??= new(StringComparer.Ordinal));
            Completed += count;
            if (Completed == chunks.Count) sharedStrings = null;
        }
    }

    // Keep the next chunks in flight across merge batches. Only tickets cross a batch
    // boundary. Local chunks are scanned when their result is due in the current batch.
    internal sealed class Pipeline(PartitionChunks chunks, int first, IQueue queue,
        PartitionChunks.ChunkScan? scanAlongsideWorker = null, CaptionMatches? captions = null, bool[]? noNames = null)
    {
        // A queue that takes nothing leaves every chunk to the reader.
        private readonly int[] tickets = new int[Math.Max(queue.Capacity, 0)];
        private int submitted = first, consumed = first;

        internal bool TryScan(int count, Dictionary<uint, List<string>>?[] results, PartitionChunks.ChunkScan scanLocally)
        {
            if (tickets.Length == 0) return false;
            for (int i = 0; i < count; i++)
            {
                while (submitted < chunks.Count && submitted - consumed < tickets.Length)
                {
                    int slot = submitted % tickets.Length;
                    tickets[slot] = -1;
                    // A chunk without names is read locally, where its names are left out.
                    if (chunks.Reference(submitted).Length <= InputLimit && noNames?[submitted] != true)
                        chunks.ScanChunk(submitted, Submit);
                    submitted++;
                }

                int ticket = tickets[consumed % tickets.Length];
                if (ticket < 0)
                    chunks.ScanChunk(consumed, (index, data) => scanLocally(index, data.Span));
                else if (!TryRead(queue.Collect(ticket), out results[i], captions, consumed))
                    return false;
                consumed++;
            }
            return true;
        }

        private void Submit(int index, ReadOnlyMemory<byte> data)
        {
            int ticket = queue.Submit(data.Span);
            tickets[index % tickets.Length] = ticket;
            if (ticket >= 0) scanAlongsideWorker?.Invoke(index, data.Span);
        }
    }

    internal sealed class Worker(HashSet<uint> ids, bool namesAndCaptionsOnly, Dictionary<Guid, string>? captions = null)
    {
        private readonly StringScanner.ElementIdIndex index = new(ids);
        private readonly bool[]? prefixes = captions == null ? null : RvtFileReader.BuildGuidPrefixSet(captions.Keys);

        internal static Worker FromIndex(ReadOnlySpan<byte> bytes, bool namesAndCaptionsOnly)
        {
            if (bytes.Length < 8) throw new InvalidDataException("Truncated Revit name scan index.");
            int count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            int guids = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
            if (count < 0 || guids is < 0 or > MaxCaptionGuids || bytes.Length != 8L + 4L * count + 16L * guids)
                throw new InvalidDataException("Invalid Revit name scan index length.");
            var ids = ReadIds(bytes);
            Dictionary<Guid, string>? keys = guids == 0 ? null : new(guids);
            for (int offset = 8 + count * 4; offset < bytes.Length; offset += 16)
                if (!keys!.TryAdd(new Guid(bytes.Slice(offset, 16)), string.Empty))
                    throw new InvalidDataException("Duplicate Revit caption GUID.");
            return new Worker(ids, namesAndCaptionsOnly, keys);
        }

        internal byte[] Scan(ReadOnlySpan<byte> chunk)
        {
            var strings = new Dictionary<uint, List<string>>();
            StringScanner.ScanChunkWithIndex(chunk, index, strings, namesAndCaptionsOnly);
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(strings.Count);
            foreach (var (id, names) in strings)
            {
                writer.Write(id);
                writer.Write(names.Count);
                foreach (string name in names) writer.Write(name);
            }
            if (captions != null)
            {
                var matches = new Dictionary<Guid, uint>();
                RvtFileReader.MapRecordChunkGuids(chunk, captions, prefixes!, index, matches);
                writer.Write(matches.Count);
                Span<byte> bytes = stackalloc byte[16];
                foreach (var (guid, owner) in matches)
                {
                    guid.TryWriteBytes(bytes);
                    writer.Write(bytes);
                    writer.Write(owner);
                }
            }
            return output.ToArray();
        }
    }

    internal static bool TryRead(byte[] bytes, out Dictionary<uint, List<string>>? result,
        CaptionMatches? captions = null, int index = 0)
    {
        result = null;
        if (bytes.Length < sizeof(int)) return false;
        using var input = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(input);
        int count = reader.ReadInt32();
        if (count < 0 || count > (bytes.Length - sizeof(int)) / (sizeof(uint) + sizeof(int))) return false;
        var strings = count == 0 ? null : new Dictionary<uint, List<string>>();
        try
        {
            for (int i = 0; i < count; i++)
            {
                uint id = reader.ReadUInt32();
                int length = reader.ReadInt32();
                if (length <= 0 || length > input.Length - input.Position) return false;
                var names = new List<string>();
                for (int j = 0; j < length; j++) names.Add(reader.ReadString());
                if (!strings!.TryAdd(id, names)) return false;
            }
            if (captions != null && !captions.TryRead(index, reader)) return false;
        }
        catch (Exception error) when (error is IOException or FormatException)
        {
            return false;
        }
        if (input.Position != input.Length) return false;
        result = strings;
        return true;
    }
}
