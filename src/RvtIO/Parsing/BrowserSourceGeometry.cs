using System.Buffers.Binary;
using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>Runs source geometry jobs out of order while committing the results in document order.</summary>
internal static class BrowserSourceGeometry
{
    internal static Func<SchemaDocument, bool, Func<byte[], byte[]>?>? WorkerFactory { get; set; }

    internal readonly record struct Job(long Owner, byte[] Data, int Start, int Length, PartitionChunks.Block? Stored);
    internal readonly record struct Result(GRepData? Geometry, ReadOnlyMemory<byte> Encoding,
        GRepBlockStore.Rank? DeferredSceneRank = null);

    internal static bool WriteGeometryReply(BinaryWriter output, BrowserGRepWire codec, GRepData geometry)
    {
        // Merging placements can change the lists used by detail alternatives.
        bool hasDetailGeometries = geometry.Coarse != null || geometry.Medium != null;
        output.Write(hasDetailGeometries);
        if (!hasDetailGeometries) codec.WriteSceneHeader(geometry);
        return codec.TryWrite(geometry);
    }

    internal sealed class Batch(Func<byte[], byte[]> dispatch, ElementIdMap? ids,
        Action<Job, Result?> apply, bool archiveGeometry = false) : IDisposable
    {
        private const int HeaderBytes = BrowserPendingGeometry.FrameHeaderSize + BrowserPendingGeometry.BlockHeaderSize;
        private readonly MemoryStream packet = new();
        private readonly List<Job> pending = [];
        internal int Accepted { get; private set; }
        internal int Deferred { get; private set; }

        internal void Add(Job job)
        {
            if (job.Length > BrowserPendingGeometry.MaxPacketBytes - HeaderBytes)
            {
                Flush();
                apply(job, null);
                return;
            }
            if (packet.Length + HeaderBytes + job.Length > BrowserPendingGeometry.MaxPacketBytes) Flush();

            Span<byte> header = stackalloc byte[HeaderBytes];
            header.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(header, pending.Count);
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], job.Length);
            BinaryPrimitives.WriteInt64LittleEndian(header[8..], job.Owner);
            packet.Write(header);
            packet.Write(job.Data.AsSpan(job.Start, job.Length));
            pending.Add(job);
        }

        internal void Flush()
        {
            if (pending.Count == 0) return;

            byte[] reply = dispatch(packet.ToArray());
            var ranges = BrowserPendingGeometry.ReadReply(reply, pending.Count);
            var wire = ranges == null ? null : new BrowserGRepWire(reply);
            for (int i = 0; i < pending.Count; i++)
            {
                var (offset, length) = ranges?[i] ?? (0, 0);
                var result = ReadResult(reply, wire, offset, length);
                if (result.HasValue) Accepted++;
                if (result?.DeferredSceneRank != null) Deferred++;
                apply(pending[i], result);
            }
            pending.Clear();
            packet.SetLength(0);
        }

        private Result? ReadResult(byte[] reply, BrowserGRepWire? wire, int offset, int length)
        {
            if (offset == 0 || length < sizeof(int)) return null;
            var record = reply.AsSpan(offset, length);
            int count = BinaryPrimitives.ReadInt32LittleEndian(record);
            if (count <= 0 || count > (length - sizeof(int)) / sizeof(int)) return null;
            int bodyStart = sizeof(int) * (count + 1);
            if (ids != null)
            {
                for (int at = sizeof(int); at < bodyStart; at += sizeof(int))
                {
                    int id = BinaryPrimitives.ReadInt32LittleEndian(record[at..]);
                    if (!ids.TryGetKey(id, out int key) || key != id) return null;
                }
            }
            int geometryOffset = offset + bodyStart;
            int end = offset + length;
            Result result;
            try
            {
                if (geometryOffset == end) result = default;
                else
                {
                    byte hasDetailGeometries = reply[geometryOffset];
                    geometryOffset++;
                    if (hasDetailGeometries == 0)
                    {
                        var (header, rank, payloadOffset) = wire!.ReadSceneHeader(geometryOffset, end - geometryOffset);
                        var encoding = reply.AsMemory(payloadOffset, end - payloadOffset);
                        result = archiveGeometry
                            ? new Result(header, encoding, rank)
                            : new Result(wire.ReadRecord(payloadOffset, encoding.Length), default);
                    }
                    else if (hasDetailGeometries == 1)
                        result = new Result(wire!.ReadRecord(geometryOffset, end - geometryOffset), default);
                    else return null;
                }
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                DiagnosticSink.WriteLine($"Replaying source geometry: {error.Message}");
                return null;
            }

            if (ids != null)
                for (int at = sizeof(int); at < bodyStart; at += sizeof(int))
                    ids.Key(BinaryPrimitives.ReadInt32LittleEndian(record[at..]));
            return result;
        }

        public void Dispose() => packet.Dispose();
    }

    internal sealed class Worker(SchemaDocument schema, bool includeDetailLevels)
    {
        private readonly NativeGRepReader reader = new(schema, captureSceneGraph: true, includeDetailLevels);
        private readonly HashSet<int> touched = [];

        internal byte[] Decode(byte[] packet) => BrowserPendingGeometry.EncodeWorkerBatch(packet,
            (header, size, output, codec) => WriteResult(packet, header, size, output, codec), boundOutput: true);

        private bool WriteResult(byte[] packet, int header, uint size, BinaryWriter output, BrowserGRepWire codec)
        {
            try
            {
                int owner = ReadId(BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(header)));
                var geometry = reader.ReadSceneGeometry(packet, header + BrowserPendingGeometry.BlockHeaderSize,
                    checked((int)size), owner, ReadId);
                output.Write(touched.Count);
                foreach (int id in touched) output.Write(id);
                return geometry == null || WriteGeometryReply(output, codec, geometry);
            }
            catch (NonIdentityId)
            {
                return false;
            }
            finally
            {
                touched.Clear();
            }
        }

        private int ReadId(long id)
        {
            if (id is < int.MinValue or > int.MaxValue) throw new NonIdentityId();
            touched.Add((int)id);
            return (int)id;
        }
    }

    private sealed class NonIdentityId : Exception;
}
