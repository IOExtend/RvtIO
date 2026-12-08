namespace RvtIO.Parsing;

internal static class BrowserNameScan
{
    internal const int InputLimit = 1024 * 1024;
    internal static Func<HashSet<uint>, bool, IQueue?>? QueueFactory { get; set; }

    internal interface IQueue : IDisposable
    {
        int Capacity { get; }
        int Submit(ReadOnlySpan<byte> chunk);
        byte[] Collect(int ticket);
    }

    internal static bool TryScan(PartitionChunks chunks, int first, int count, IQueue queue,
        Dictionary<uint, List<string>>?[] results, PartitionChunks.ChunkScan scanLocally,
        PartitionChunks.ChunkScan? scanAlongsideWorker = null)
    {
        // The host names the capacity: a queue that takes nothing leaves the batch to the caller.
        if (queue.Capacity <= 0) return false;
        Span<int> tickets = stackalloc int[Math.Min(queue.Capacity, count)];
        for (int i = 0; i < count; i++)
        {
            int slot = i % tickets.Length;
            int previous = i - tickets.Length;
            // Refill the freed slot before waiting on any of the other workers.
            if (previous >= 0 && tickets[slot] >= 0 && !TryRead(queue.Collect(tickets[slot]), out results[previous]))
                return false;

            int ticket = -1;
            chunks.ScanChunk(first + i, (index, data) =>
            {
                if (data.Length <= InputLimit) ticket = queue.Submit(data.Span);
                if (ticket < 0) scanLocally(index, data.Span);
                else scanAlongsideWorker?.Invoke(index, data.Span);
            });
            tickets[slot] = ticket;
        }
        for (int i = Math.Max(0, count - tickets.Length); i < count; i++)
        {
            int ticket = tickets[i % tickets.Length];
            if (ticket >= 0 && !TryRead(queue.Collect(ticket), out results[i])) return false;
        }
        return true;
    }

    internal sealed class Worker(HashSet<uint> ids, bool namesAndCaptionsOnly)
    {
        private readonly StringScanner.ElementIdIndex index = new(ids);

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
            return output.ToArray();
        }
    }

    internal static bool TryRead(byte[] bytes, out Dictionary<uint, List<string>>? result)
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
