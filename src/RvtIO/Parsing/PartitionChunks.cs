using System.Buffers;
using System.Collections;
using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

/// <summary>Ordered references to inflated partition chunks. A filtered list shares the same references.</summary>
internal sealed class PartitionChunks(PartitionChunks.Backing? backing = null) : IReadOnlyList<byte[]>
{
    /// <summary>The stream these chunks were cut from, for diagnostics.</summary>
    internal string? StreamName { get; set; }

    internal sealed record Chunk(int Length, byte[]? Memory, long Offset);

    internal sealed class Backing(Stream stream)
    {
        private const int CachedChunks = 16;
        internal const int CacheLimit = 8 * 1024 * 1024;
        internal const int SmallPaddingBytes = 64 * 1024;
        private static readonly byte[] SmallPadding = new byte[SmallPaddingBytes];
        private readonly Dictionary<Chunk, byte[]> cache = new(ReferenceEqualityComparer.Instance);
        private readonly Queue<Chunk> cacheOrder = new(CachedChunks);
        private int cacheBytes;
        private long end;

        internal static bool IsCacheable(int length) => length <= CacheLimit;

        internal Chunk Add(ReadOnlySpan<byte> data) => Add(data, data.Length);

        internal Chunk Add(ReadOnlySpan<byte> data, int reservedLength) => Add(data, data.Length, reservedLength);

        internal Chunk AddPadded(ReadOnlySpan<byte> bytes, int length)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
            return Add(bytes, length, bytes.Length);
        }

        private Chunk Add(ReadOnlySpan<byte> data, int length, int reservedLength)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(reservedLength, data.Length);
            lock (stream)
            {
                long offset = end;
                long next = checked(offset + reservedLength);
                WriteAt(offset, data);
                int padding = reservedLength - data.Length;
                // Keep small reserved slots contiguous so stream buffering can batch writes.
                if (padding > 0 && padding <= SmallPadding.Length)
                    WriteAt(offset + data.Length, SmallPadding.AsSpan(0, padding));
                end = next;
                return new Chunk(length, null, offset);
            }
        }

        internal Chunk Append(Action<Stream> write)
        {
            lock (stream)
            {
                long offset = end;
                try
                {
                    stream.Position = offset;
                    write(stream);
                    int length = checked((int)(stream.Position - offset));
                    end = checked(offset + length);
                    return new Chunk(length, null, offset);
                }
                catch (Exception failure) when (MalformedInput.Is(failure))
                {
                    throw new StorageFailure("Could not append to the partition scratch stream.", failure);
                }
            }
        }

        internal Chunk Overwrite(long offset, ReadOnlySpan<byte> data, int reservedLength)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(reservedLength, data.Length);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            lock (stream)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, end - reservedLength);
                WriteAt(offset, data);
                // A new chunk identity keeps reads distinct from previously cached bytes.
                return new Chunk(data.Length, null, offset);
            }
        }

        internal Chunk Extend(Chunk chunk, ReadOnlySpan<byte> suffix, int reservedLength)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(suffix.Length, reservedLength - chunk.Length);
            lock (stream)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(chunk.Offset, end - reservedLength);
                WriteAt(checked(chunk.Offset + chunk.Length), suffix);
                return new Chunk(chunk.Length + suffix.Length, null, chunk.Offset);
            }
        }

        private void WriteAt(long offset, ReadOnlySpan<byte> data)
        {
            try
            {
                if (stream.Position != offset) stream.Position = offset;
                stream.Write(data);
            }
            catch (Exception failure) when (MalformedInput.Is(failure))
            {
                throw new StorageFailure("Could not write the partition scratch stream.", failure);
            }
        }

        // The chunk read last. A chunk never changes its bytes (a write returns a new chunk), so a reader that asks
        // for the same chunk again, as an element-by-element reader does, needs neither the lock nor the lookup.
        private sealed class Recent(Chunk chunk, byte[] data)
        {
            internal readonly Chunk Chunk = chunk;
            internal readonly byte[] Data = data;
        }

        private Recent? recent;

        internal byte[] Read(Chunk chunk)
        {
            if (chunk.Length == 0) return [];
            if (Volatile.Read(ref recent) is { } last && ReferenceEquals(last.Chunk, chunk)) return last.Data;
            lock (stream)
            {
                if (cache.TryGetValue(chunk, out var data))
                {
                    Volatile.Write(ref recent, new Recent(chunk, data));
                    return data;
                }
                data = new byte[chunk.Length];
                ReadAt(chunk.Offset, data);
                if (IsCacheable(data.Length))
                {
                    while (cache.Count == CachedChunks || cacheBytes + data.Length > CacheLimit)
                    {
                        var oldest = cacheOrder.Dequeue();
                        cacheBytes -= cache[oldest].Length;
                        cache.Remove(oldest);
                    }
                    cache.Add(chunk, data);
                    cacheOrder.Enqueue(chunk);
                    cacheBytes += data.Length;
                    Volatile.Write(ref recent, new Recent(chunk, data));
                }
                return data;
            }
        }

        [ThreadStatic] private static byte[]? temporaryBuffer;
        [ThreadStatic] private static Chunk? temporaryChunk;

        /// <summary>The bytes of a chunk of up to 256 KiB in a buffer of this thread that the next call overwrites. A reader that is
        /// done with them before it reads another chunk needs no array of its own, and the chunks that are read again keep their
        /// place in the cache.</summary>
        internal ReadOnlySpan<byte> ReadTemporarily(Chunk chunk) => ReadTemporaryMemory(chunk).Span;

        private const int TemporaryLimit = 256 * 1024;

        internal ReadOnlyMemory<byte> ReadTemporaryMemory(Chunk chunk)
        {
            if (chunk.Length == 0) return default;
            // A larger chunk keeps its own array and its place in the cache, and no buffer of this thread grows to its size.
            if (chunk.Length > TemporaryLimit) return Read(chunk);
            var buffer = temporaryBuffer ??= new byte[TemporaryLimit];
            var bytes = buffer.AsMemory(0, chunk.Length);
            // A chunk never changes its bytes, so the chunk read last is still in the buffer when it is asked for again.
            if (ReferenceEquals(temporaryChunk, chunk)) return bytes;
            temporaryChunk = null;
            ReadSlice(chunk, 0, bytes.Span);
            temporaryChunk = chunk;
            return bytes;
        }

        internal void ReadSlice(Chunk chunk, int start, Span<byte> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(start);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(destination.Length, chunk.Length - start);
            if (destination.IsEmpty) return;
            lock (stream)
            {
                if (cache.TryGetValue(chunk, out var data))
                    data.AsSpan(start, destination.Length).CopyTo(destination);
                else
                    ReadAt(checked(chunk.Offset + start), destination);
            }
        }

        private void ReadAt(long offset, Span<byte> destination)
        {
            try
            {
                if (stream.Position != offset) stream.Position = offset;
                stream.ReadExactly(destination);
            }
            catch (Exception failure) when (MalformedInput.Is(failure))
            {
                throw new StorageFailure("Could not read the partition scratch stream.", failure);
            }
        }
    }

    // A storage error must never be treated as a malformed record and skipped.
    internal sealed class StorageFailure(string message, Exception cause) : Exception(message, cause);

    // An overwrite can create a new chunk with the same offset and length. Only a reference
    // to the original chunk identifies the bytes shared by a scan and a later window.
    internal readonly record struct StoredRange(Chunk Chunk, int Start, int Length)
    {
        public bool Equals(StoredRange other) =>
            ReferenceEquals(Chunk, other.Chunk) && Start == other.Start && Length == other.Length;

        public override int GetHashCode() =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Chunk), Start, Length);
    }

    internal readonly struct Block
    {
        private readonly object? source;
        private readonly Chunk? stored;
        private readonly long start;
        private readonly int length;

        internal Block(byte[] data, int start, int length, Backing? backing)
        {
            if (backing == null)
            {
                source = data;
                this.start = start;
                this.length = length;
            }
            else
            {
                source = backing;
                stored = backing.Add(data.AsSpan(start, length));
            }
        }

        private Block(ArraySegment<byte> resident)
        {
            source = resident.Array;
            start = resident.Offset;
            length = resident.Count;
        }

        /// <summary>A block of bytes that stay in memory.</summary>
        internal static Block Resident(ReadOnlyMemory<byte> data) => data.IsEmpty ? default
            : MemoryMarshal.TryGetArray(data, out var bytes) ? new(bytes) : new(new ArraySegment<byte>(data.ToArray()));

        /// <summary>The bytes of a block made with its length, or none for the default block.</summary>
        internal ReadOnlyMemory<byte> Data => source == null ? default
            : source is byte[] resident ? resident.AsMemory((int)start, length) : Read().Data;

        internal Block(Backing backing, Chunk stored, int start, int length)
        {
            source = backing;
            this.stored = stored;
            this.start = start;
            this.length = length;
        }

        internal Block(WindowSource source, long start, int length)
        {
            this.source = source;
            this.start = start;
            this.length = length;
        }

        internal (WindowSource Source, long Start, int Length)? WindowRange =>
            source is WindowSource window ? (window, start, length) : null;

        internal StoredRange? SingleChunkRange()
        {
            if (source is WindowSource window) return window.SingleChunkRange(start, length);
            if (stored == null) return null;
            int count = length == 0 ? stored.Length : length;
            if (start < 0 || count <= 0 || start > stored.Length - count) return null;
            return new(stored, (int)start, count);
        }

        internal (byte[] Data, int Start) Read()
        {
            if (source is byte[] resident) return (resident, (int)start);
            if (source is WindowSource window) return (window.Read(start, length), 0);
            var backing = (Backing)source!;
            if (length == 0) return (backing.Read(stored!), 0);
            var bytes = new byte[length];
            backing.ReadSlice(stored!, (int)start, bytes);
            return (bytes, 0);
        }

        internal void CopyPrefixTo(Span<byte> destination)
        {
            if (source is byte[] resident)
            {
                resident.AsSpan((int)start, destination.Length).CopyTo(destination);
                return;
            }

            ArgumentOutOfRangeException.ThrowIfGreaterThan(destination.Length, length == 0 ? stored!.Length : length);
            if (source is WindowSource window) window.Read(start, destination);
            else ((Backing)source!).ReadSlice(stored!, (int)start, destination);
        }
    }

    /// <summary>A bounded view over the concatenation of the original inflated chunks.</summary>
    internal sealed class WindowSource
    {
        private readonly Chunk[] chunks;
        private readonly Backing? backing;
        private readonly long[] starts;

        internal WindowSource(PartitionChunks chunks)
        {
            // Located blocks can still be read after the model releases its partition lists.
            this.chunks = chunks.entries.ToArray();
            backing = chunks.Store;
            starts = new long[this.chunks.Length + 1];
            for (int i = 0; i < this.chunks.Length; i++) starts[i + 1] = starts[i] + this.chunks[i].Length;
        }

        internal long Length => starts[^1];

        // Use the same logical segment and overlap boundaries as the in-memory scanner.
        internal IEnumerable<(long Start, int Length, int Limit)> Segments(long target, int overlap)
        {
            int index = 0;
            long start = 0;
            while (index < chunks.Length)
            {
                int first = index;
                while (index < chunks.Length && starts[index + 1] - start <= target) index++;
                if (index == first) index++;
                int length = checked((int)(starts[index] - start));
                int limit = index == chunks.Length ? length : Math.Max(0, length - overlap);
                yield return (start, length, limit);
                start += limit;
            }
        }

        internal StoredRange? SingleChunkRange(long offset, int count)
        {
            if (offset < 0 || count <= 0 || offset > Length - count) return null;
            int index = Array.BinarySearch(starts, offset);
            if (index < 0) index = ~index - 1;
            // Several empty chunks can share the start of the next nonempty one.
            while (starts[index + 1] <= offset) index++;
            if (offset + count > starts[index + 1] || chunks[index].Memory != null) return null;
            return new(chunks[index], (int)(offset - starts[index]), count);
        }

        internal byte[] Read(long offset, int count)
        {
            var result = new byte[count];
            Read(offset, result);
            return result;
        }

        internal void Read(long offset, Span<byte> result)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Length - result.Length);
            int index = Array.BinarySearch(starts, offset);
            if (index < 0) index = ~index - 1;
            int written = 0;
            while (written < result.Length)
            {
                var chunk = chunks[index];
                int from = (int)(offset - starts[index]);
                int copy = Math.Min(result.Length - written, chunk.Length - from);
                var target = result.Slice(written, copy);
                if (chunk.Memory is { } resident)
                    resident.AsSpan(from, copy).CopyTo(target);
                else
                    backing!.ReadSlice(chunk, from, target);
                offset += copy;
                written += copy;
                index++;
            }
        }
    }

    private readonly List<Chunk> entries = [];
    internal Backing? Store => backing;
    internal void Clear() => entries.Clear();
    internal Chunk Reference(int index) => entries[index];
    internal Block? StoredBlock(int index, int start, int length)
        => backing != null && entries[index].Memory == null ? new Block(backing, entries[index], start, length) : null;
    internal void Add(Chunk chunk) => entries.Add(chunk);
    internal void Add(byte[] data) => Add(backing?.Add(data) ?? new Chunk(data.Length, data, 0));
    internal void AddBorrowed(ReadOnlySpan<byte> data) => Add(backing?.Add(data) ?? new Chunk(data.Length, data.ToArray(), 0));
    internal void AddRange(PartitionChunks chunks) => entries.AddRange(chunks.entries);

    internal PartitionChunks Select(IEnumerable<int> indices)
    {
        var result = new PartitionChunks(backing);
        foreach (int index in indices) result.Add(entries[index]);
        return result;
    }

    public int Count => entries.Count;
    public byte[] this[int index]
    {
        get
        {
            var chunk = entries[index];
            return chunk.Memory ?? backing!.Read(chunk);
        }
    }

    public IEnumerator<byte[]> GetEnumerator()
    {
        for (int i = 0; i < entries.Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal delegate void ChunkScan(int index, ReadOnlySpan<byte> bytes);
    internal delegate void ChunkMemoryScan(int index, ReadOnlyMemory<byte> bytes);

    /// <summary>Visits a chunk whose memory is valid only during the callback.</summary>
    internal void ScanChunk(int index, ChunkMemoryScan scan)
    {
        var chunk = entries[index];
        if (chunk.Memory != null || chunk.Length == 0 || !Backing.IsCacheable(chunk.Length))
        {
            scan(index, this[index]);
            return;
        }

        var pool = ArrayPool<byte>.Shared;
        byte[] buffer = pool.Rent(chunk.Length);
        try
        {
            Memory<byte> bytes = buffer.AsMemory(0, chunk.Length);
            backing!.ReadSlice(chunk, 0, bytes.Span);
            scan(index, bytes);
        }
        finally
        {
            pool.Return(buffer);
        }
    }

    /// <summary>Visits chunks in parallel. Each span is valid only for the duration of its callback.</summary>
    internal static void ScanReadOnly(IReadOnlyList<byte[]> chunks, int start, int end, ChunkScan scan)
    {
        if (chunks is not PartitionChunks { Store: not null } stored)
        {
            Parallel.For(start, end, index => scan(index, chunks[index]));
            return;
        }

        ChunkMemoryScan scanMemory = (index, bytes) => scan(index, bytes.Span);
        Parallel.For(start, end, index => stored.ScanChunk(index, scanMemory));
    }

    /// <summary>Visits chunks in order, with bytes borrowed for the duration of each callback.</summary>
    internal static void ScanReadOnlyInOrder(IReadOnlyList<byte[]> chunks, ChunkScan scan)
    {
        if (chunks is PartitionChunks { Store: not null } stored)
        {
            ChunkMemoryScan scanMemory = (index, bytes) => scan(index, bytes.Span);
            for (int i = 0; i < stored.Count; i++) stored.ScanChunk(i, scanMemory);
        }
        else
        {
            for (int i = 0; i < chunks.Count; i++) scan(i, chunks[i]);
        }
    }

    internal static int LengthAt(IReadOnlyList<byte[]> chunks, int index)
        => chunks is PartitionChunks partition ? partition.entries[index].Length : chunks[index].Length;
}
