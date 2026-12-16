using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Preserves resolved value maps and their entry order while the elements are assembled.</summary>
internal sealed class ElementValueStore<TKey, TValue> where TKey : notnull
{
    private const int PageBytes = 64 * 1024;
    private const int CacheSize = 64;
    private const int CacheValueLimit = 256;
    private readonly PartitionChunks.Backing backing;
    internal readonly record struct Row(int Page, int Offset, int Length);

    private readonly Dictionary<uint, Row> offsets;
    private readonly List<PartitionChunks.Chunk> pages = [];
    private readonly Func<BinaryReader, TKey> readKey;
    private readonly Func<BinaryReader, TValue> readValue;
    // Numeric rows have a predictable memory cost. Text keeps only the most recent row.
    private readonly (uint Owner, Dictionary<TKey, TValue>? Values)[]? recent =
        typeof(TValue) == typeof(int) || typeof(TValue) == typeof(double) ? new (uint, Dictionary<TKey, TValue>?)[CacheSize] : null;
    private (Row Row, byte[]? Buffer)[]? recentRows;
    private uint lastOwner;
    private Dictionary<TKey, TValue>? lastValues;

    internal ElementValueStore(PartitionChunks.Backing storage, Dictionary<uint, Dictionary<TKey, TValue>> source,
        Action<BinaryWriter, TKey> writeKey, Action<BinaryWriter, TValue> writeValue,
        Func<BinaryReader, TKey> readKey, Func<BinaryReader, TValue> readValue)
    {
        backing = storage;
        this.readKey = readKey;
        this.readValue = readValue;
        offsets = new(source.Count);
        using var buffer = new MemoryStream(PageBytes);
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        uint[] owners = source.Keys.ToArray();
        Array.Sort(owners);
        Dictionary<TKey, TValue>? previousMap = null;
        Row previousExtent = default;
        foreach (uint owner in owners)
        {
            var values = source[owner];
            // Inherited maps are read-only at this stage. Consecutive owners of
            // the same map can point at one encoded row, including across a page flush.
            if (!ReferenceEquals(previousMap, values))
            {
                int start = checked((int)buffer.Position);
                writer.Write(values.Count);
                foreach (var (key, value) in values)
                {
                    writeKey(writer, key);
                    writeValue(writer, value);
                }
                previousMap = values;
                previousExtent = new(pages.Count, start, checked((int)buffer.Position - start));
                if (buffer.Length >= PageBytes) FlushPage();
            }
            offsets.Add(owner, previousExtent);
            source.Remove(owner);
        }
        if (buffer.Length > 0) FlushPage();

        void FlushPage()
        {
            pages.Add(backing.Add(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length))));
            buffer.SetLength(0);
            if (buffer.Capacity > 2 * PageBytes) buffer.Capacity = PageBytes;
        }
    }

    // Even an empty map has a count, so the default row denotes an absent owner.
    internal Row RowOf(uint owner) => offsets.GetValueOrDefault(owner);

    // Reference walks need only one sequential read. Cache the encoded bytes by
    // extent, leaving each owner's independently materialized dictionary alone.
    // Consume the returned span before reading the next row.
    internal ReadOnlySpan<byte> ReadTemporarily(Row row)
    {
        const int limit = 4096;
        if (row.Length > limit) return default;
        recentRows ??= new (Row, byte[]?)[CacheSize];
        ref var slot = ref recentRows[((row.Offset >> 2) ^ row.Page) & (CacheSize - 1)];
        var bytes = (slot.Buffer ??= new byte[limit]).AsSpan(0, row.Length);
        if (slot.Row != row)
        {
            slot.Row = default;
            backing.ReadSlice(pages[row.Page], row.Offset, bytes);
            slot.Row = row;
        }
        return bytes;
    }

    internal bool TryGetValue(uint owner, [NotNullWhen(true)] out Dictionary<TKey, TValue>? values)
    {
        if (lastValues != null && owner == lastOwner)
        {
            values = lastValues;
            return true;
        }
        int slot = (int)(owner & (CacheSize - 1));
        if (recent != null)
        {
            var hit = recent[slot];
            if (hit.Owner == owner && hit.Values != null)
            {
                values = hit.Values;
                return true;
            }
        }
        if (!offsets.TryGetValue(owner, out var offset))
        {
            values = null;
            return false;
        }
        byte[] bytes = ArrayPool<byte>.Shared.Rent(offset.Length);
        try
        {
            backing.ReadSlice(pages[offset.Page], offset.Offset, bytes.AsSpan(0, offset.Length));
            using var reader = new BinaryReader(new MemoryStream(bytes, 0, offset.Length, writable: false));
            int count = reader.ReadInt32();
            values = new(count);
            for (int i = 0; i < count; i++) values.Add(readKey(reader), readValue(reader));
        }
        finally { ArrayPool<byte>.Shared.Return(bytes); }
        lastOwner = owner;
        lastValues = values;
        if (recent != null && values.Count <= CacheValueLimit) recent[slot] = (owner, values);
        return true;
    }
}
