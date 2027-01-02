using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <param name="outlivesRead">The records lie in storage that stays when the read of the file ends (that of the scene), so a
/// block kept for later is read from there and not copied out.</param>
internal sealed class GeometryReplayArchive(PartitionChunks.Backing backing, bool largeSourceRecords = false,
    bool sceneMeshFactsOnly = false, bool outlivesRead = false)
{
    internal bool SceneMeshFactsOnly => sceneMeshFactsOnly;
    internal bool OutlivesRead => outlivesRead;

    private const int RecordLimit = 4 * 1024 * 1024;
    private const int LargeRecordLimit = 16 * 1024 * 1024;
    private const int ArchiveLimit = 1024 * 1024 * 1024;
    private readonly ArchiveBuffer buffer = new();
    private BrowserGRepWire? codec;
    private readonly BrowserGRepWire.ArchiveReader reader = new();
    private long bytes, records, reads, deferredRoots;
    private long sizeLimited, unsupported, sourceReplays, topologyPlacements;

    internal readonly record struct Record(PartitionChunks.Chunk Chunk, Dictionary<int, Func<double, double[]>>? Profiles,
        Dictionary<int, ExactSurface>? Surfaces);

    internal Record? TryWrite(GRepData geometry, bool allowDeferredRootQuantities = false)
    {
        lock (buffer)
        {
            if (bytes == ArchiveLimit) return null;
            buffer.Clear();
            buffer.Limit = (int)Math.Min(largeSourceRecords ? LargeRecordLimit : RecordLimit, ArchiveLimit - bytes);
            codec ??= new BrowserGRepWire(writer: new BinaryWriter(buffer),
                sceneMeshFactsOnly: sceneMeshFactsOnly, compactPatches: largeSourceRecords);
            try
            {
                if (!codec.TryWriteArchive(geometry, allowDeferredRootQuantities, out var profiles, out var surfaces))
                {
                    unsupported++;
                    return null;
                }
                var record = Store(buffer.WrittenSpan, profiles, surfaces);
                if (allowDeferredRootQuantities && geometry.CoarseQuantityAvailability == null) deferredRoots++;
                return record;
            }
            catch (RecordLimitExceeded)
            {
                sizeLimited++;
                return null;
            }
        }
    }

    internal Record? TryWriteEncoded(ReadOnlySpan<byte> encoded, bool deferredRoot = false)
    {
        lock (buffer)
        {
            if (encoded.Length > Math.Min(largeSourceRecords ? LargeRecordLimit : RecordLimit, ArchiveLimit - bytes))
            {
                sizeLimited++;
                return null;
            }
            var record = Store(encoded);
            if (deferredRoot) deferredRoots++;
            return record;
        }
    }

    private Record Store(ReadOnlySpan<byte> encoded, Dictionary<int, Func<double, double[]>>? profiles = null,
        Dictionary<int, ExactSurface>? surfaces = null)
    {
        var record = backing.Add(encoded);
        bytes += encoded.Length;
        records++;
        return new(record, profiles, surfaces);
    }

    internal GRepData Read(Record record)
    {
        var encoded = backing.ReadTemporaryMemory(record.Chunk);
        var geometry = record.Profiles == null && record.Surfaces == null
            ? reader.Read(encoded)
            : new BrowserGRepWire(encoded, record.Profiles, record.Surfaces).ReadRecord(0, encoded.Length);
        Interlocked.Increment(ref reads);
        return geometry;
    }

    /// <summary>The record with its bytes copied out of the scratch, for a reader that outlives the scratch: see
    /// <see cref="ReadHeld"/>.</summary>
    internal Record Hold(Record record)
    {
        var bytes = new byte[record.Chunk.Length];
        backing.ReadSlice(record.Chunk, 0, bytes);
        return record with { Chunk = new PartitionChunks.Chunk(bytes.Length, bytes, 0) };
    }

    /// <summary>The geometry of a record that <see cref="Hold"/> gave, read from its own bytes.</summary>
    internal static GRepData ReadHeld(Record record) =>
        new BrowserGRepWire(record.Chunk.Memory, record.Profiles, record.Surfaces).ReadRecord(0, record.Chunk.Length);

    internal void RecordSourceReplay() => Interlocked.Increment(ref sourceReplays);

    internal void RecordTopologyPlacement() => Interlocked.Increment(ref topologyPlacements);

    internal void Report()
    {
        Console.WriteLine($"IOExtend geometry replay archive: {records} records, {bytes} bytes, {reads} restored, {deferredRoots} deferred quantity roots");
        if (largeSourceRecords)
        {
            Console.WriteLine($"IOExtend geometry replay archive: {sizeLimited} records above storage limit, {unsupported} unsupported, {sourceReplays} reread from RVT");
            Console.WriteLine($"IOExtend geometry replay archive: {topologyPlacements} placements from stored instance links");
        }
    }

    private sealed class RecordLimitExceeded : Exception;

    private sealed class ArchiveBuffer : Stream
    {
        // Keeping a plain MemoryStream preserves its direct span write path.
        private readonly MemoryStream output = new();

        internal int Limit { get; set; }
        internal ReadOnlySpan<byte> WrittenSpan => output.GetBuffer().AsSpan(0, (int)output.Length);
        internal void Clear() => output.SetLength(0);

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => output.Length;
        public override long Position
        {
            get => output.Position;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] bytes, int offset, int count)
            => Write(bytes.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            CheckLimit(bytes.Length);
            output.Write(bytes);
        }

        public override void WriteByte(byte value)
        {
            CheckLimit(1);
            output.WriteByte(value);
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        private void CheckLimit(int count)
        {
            if (count > Limit - Position) throw new RecordLimitExceeded();
        }
    }
}
