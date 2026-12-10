using System.Buffers.Binary;
using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>Runs source geometry jobs out of order while committing the results in document order.</summary>
internal static class BrowserSourceGeometry
{
    internal static Func<SchemaDocument, bool, Func<byte[], byte[]>?>? WorkerFactory { get; set; }
    internal static Func<SchemaDocument, bool, IQueue?>? QueueFactory { get; set; }

    internal interface IQueue : IDisposable
    {
        int Capacity { get; }
        // Copy the packet during this call, before the producer reuses its buffer.
        int Submit(Span<byte> packet);
        byte[] Collect(int ticket);

        // Consume the reply before collecting another packet from this queue.
        ReadOnlyMemory<byte> CollectBuffered(int ticket) => Collect(ticket);
    }

    internal readonly record struct Job(long Owner, byte[] Data, int Start, int Length, PartitionChunks.Block? Stored)
    {
        internal (byte[] Data, int Start) OpenInput() => Data.Length == 0 && Stored is { } stored
            ? stored.Read() : (Data, Start);
    }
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

    internal sealed class Batch(Func<byte[], byte[]>? dispatch, ElementIdMap? ids,
        Action<Job, Result?> apply, bool archiveGeometry = false, IQueue? pipeline = null) : IDisposable
    {
        private const int HeaderBytes = BrowserPendingGeometry.FrameHeaderSize + BrowserPendingGeometry.BlockHeaderSize;
        private const int MaxQueuedLocalBytes = 8 * 1024 * 1024;
        private readonly MemoryStream packet = new();
        private List<Job> pending = [];
        private readonly Queue<Work> queued = new();
        private readonly record struct Work(int Ticket, List<Job>? Jobs, Job Local);
        internal int Accepted { get; private set; }
        internal int Deferred { get; private set; }
        internal int LocalWithPendingPackets { get; private set; }
        internal int MaxQueued { get; private set; }

        internal void Add(Job job)
        {
            if (job.Length > BrowserPendingGeometry.MaxPacketBytes - HeaderBytes)
            {
                SubmitPending();
                if (pipeline != null && job.Length <= BrowserPendingGeometry.MaxSinglePacketBytes - HeaderBytes)
                {
                    // The record travels alone in a packet, so a worker decodes it while this thread goes on with the next records.
                    AddToPacket(job);
                    SubmitPending();
                    return;
                }
                if (pipeline == null || (job.Stored == null && job.Data.Length > MaxQueuedLocalBytes))
                {
                    Flush();
                    apply(job, null);
                }
                else
                {
                    MakeRoom();
                    Enqueue(new(-1, null, job.Stored != null ? job with { Data = [] } : job));
                }
                return;
            }
            if (packet.Length + HeaderBytes + job.Length > BrowserPendingGeometry.MaxPacketBytes) SubmitPending();
            AddToPacket(job);
        }

        private void AddToPacket(Job job)
        {
            Span<byte> header = stackalloc byte[HeaderBytes];
            header.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(header, pending.Count);
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], job.Length);
            BinaryPrimitives.WriteInt64LittleEndian(header[8..], job.Owner);
            packet.Write(header);
            int inputStart = (int)packet.Length;
            packet.Write(job.Data.AsSpan(job.Start, job.Length));
            pending.Add(pipeline == null ? job : job with { Data = [], Start = inputStart });
        }

        internal void Flush()
        {
            SubmitPending();
            while (queued.Count != 0) ApplyOldest();
        }

        private void SubmitPending()
        {
            if (pending.Count == 0) return;

            if (pipeline == null)
            {
                var ownedInput = packet.ToArray();
                packet.SetLength(0);
                ApplyResults(dispatch!(ownedInput), pending);
                pending.Clear();
                return;
            }

            MakeRoom();
            var input = packet.GetBuffer().AsSpan(0, (int)packet.Length);
            byte[]? replay = null;
            for (int i = 0; i < pending.Count; i++)
                if (pending[i].Stored == null)
                    pending[i] = pending[i] with { Data = replay ??= input.ToArray() };
            int ticket = pipeline.Submit(input);
            packet.SetLength(0);
            Enqueue(new(ticket, pending, default));
            pending = [];
        }

        private void MakeRoom()
        {
            if (queued.Count >= pipeline!.Capacity) ApplyOldest();
        }

        private void Enqueue(Work work)
        {
            queued.Enqueue(work);
            MaxQueued = Math.Max(MaxQueued, queued.Count);
        }

        private void ApplyOldest()
        {
            var work = queued.Dequeue();
            if (work.Jobs == null)
            {
                if (queued.Any(item => item.Ticket >= 0)) LocalWithPendingPackets++;
                apply(work.Local, null);
            }
            else ApplyResults(work.Ticket < 0 ? [] : pipeline!.Collect(work.Ticket), work.Jobs);
        }

        private void ApplyResults(byte[] reply, List<Job> jobs)
        {
            var ranges = BrowserPendingGeometry.ReadReply(reply, jobs.Count);
            var wire = ranges == null ? null : new BrowserGRepWire(reply);
            for (int i = 0; i < jobs.Count; i++)
            {
                var (offset, length) = ranges?[i] ?? (0, 0);
                var result = ReadResult(reply, wire, offset, length);
                if (result.HasValue) Accepted++;
                if (result?.DeferredSceneRank != null) Deferred++;
                apply(jobs[i], result);
            }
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
