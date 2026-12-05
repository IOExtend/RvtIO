using RvtIO.Parsing;

namespace RvtIO.Internal;

internal sealed class GeometryReplayArchive(PartitionChunks.Backing backing, bool largeSourceRecords = false)
{
    private const int RecordLimit = 4 * 1024 * 1024;
    private const int LargeRecordLimit = 16 * 1024 * 1024;
    private const int ArchiveLimit = 1024 * 1024 * 1024;
    private readonly ArchiveBuffer buffer = new();
    private BrowserGRepWire? codec;
    private long bytes, records, reads, deferredRoots;
    private long sizeLimited, unsupported, sourceReplays;

    internal readonly record struct Record(PartitionChunks.Chunk Chunk, Dictionary<int, Func<double, double[]>>? Profiles);

    internal Record? TryWrite(GRepData geometry, bool allowDeferredRootQuantities = false)
    {
        lock (buffer)
        {
            if (bytes == ArchiveLimit) return null;
            buffer.SetLength(0);
            buffer.Limit = (int)Math.Min(largeSourceRecords ? LargeRecordLimit : RecordLimit, ArchiveLimit - bytes);
            codec ??= new BrowserGRepWire(writer: new BinaryWriter(buffer));
            try
            {
                if (!codec.TryWriteArchive(geometry, allowDeferredRootQuantities, out var profiles))
                {
                    unsupported++;
                    return null;
                }
                int length = checked((int)buffer.Length);
                var record = Store(buffer.GetBuffer().AsSpan(0, length), profiles);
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

    internal Record? TryWriteEncoded(ReadOnlySpan<byte> encoded)
    {
        lock (buffer)
        {
            if (encoded.Length > Math.Min(largeSourceRecords ? LargeRecordLimit : RecordLimit, ArchiveLimit - bytes))
            {
                sizeLimited++;
                return null;
            }
            return Store(encoded);
        }
    }

    private Record Store(ReadOnlySpan<byte> encoded, Dictionary<int, Func<double, double[]>>? profiles = null)
    {
        var record = backing.Add(encoded);
        bytes += encoded.Length;
        records++;
        return new(record, profiles);
    }

    internal GRepData Read(Record record)
    {
        byte[] encoded = backing.Read(record.Chunk);
        var geometry = new BrowserGRepWire(encoded, record.Profiles).ReadRecord(0, encoded.Length);
        Interlocked.Increment(ref reads);
        return geometry;
    }

    internal void RecordSourceReplay() => Interlocked.Increment(ref sourceReplays);

    internal void Report()
    {
        Console.WriteLine($"IOExtend geometry replay archive: {records} records, {bytes} bytes, {reads} restored, {deferredRoots} deferred quantity roots");
        if (largeSourceRecords)
            Console.WriteLine($"IOExtend geometry replay archive: {sizeLimited} records above storage limit, {unsupported} unsupported, {sourceReplays} reread from RVT");
    }

    private sealed class RecordLimitExceeded : Exception;

    private sealed class ArchiveBuffer : MemoryStream
    {
        internal int Limit { get; set; }

        public override void Write(byte[] bytes, int offset, int count)
        {
            CheckLimit(count);
            base.Write(bytes, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            CheckLimit(bytes.Length);
            base.Write(bytes);
        }

        public override void WriteByte(byte value)
        {
            CheckLimit(1);
            base.WriteByte(value);
        }

        private void CheckLimit(int count)
        {
            if (count > Limit - Position) throw new RecordLimitExceeded();
        }
    }
}
