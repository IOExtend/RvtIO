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
        // A queue without polling support goes straight to the blocking collection.
        bool IsPending(int ticket) => false;

        // Consume the reply before collecting another packet from this queue.
        ReadOnlyMemory<byte> CollectBuffered(int ticket) => Collect(ticket);
    }

    internal readonly record struct Job(long Owner, byte[] Data, int Start, int Length, PartitionChunks.Block? Stored)
    {
        internal (byte[] Data, int Start) OpenInput() => Data.Length == 0 && Stored is { } stored
            ? stored.Read() : (Data, Start);
    }
    // Only a queue copies the input at Add time. The block is retained for local
    // decoding and later replay, even after the partition lists are released.
    internal sealed class QueuedSource(PartitionChunks chunks)
    {
        private readonly PartitionChunks.WindowSource source = new(chunks);

        internal Job Read(PartitionFraming.ProjectItem payload, PartitionFraming.SegmentBuffer buffer)
        {
            long owner = checked((long)payload.Owner);
            int length = payload.Length;
            if (source.SingleChunkRange(payload.Offset, length) is { } range
                && PartitionChunks.Backing.IsCacheable(range.Chunk.Length))
            {
                var stored = new PartitionChunks.Block(chunks.Store!, range.Chunk, range.Start, length);
                return new(owner, buffer.Read(chunks.Store!, range.Chunk), range.Start, length, stored);
            }

            // A crossing or oversized segment can be read directly into its packet
            // slot, without joining the record in a separate array.
            return new(owner, [], 0, length, new PartitionChunks.Block(source, payload.Offset, length));
        }
    }

    internal readonly record struct Result(GRepData? Geometry, ReadOnlyMemory<byte> Encoding,
        GRepBlockStore.Rank? DeferredSceneRank = null);

    private const int HeaderBytes = BrowserPendingGeometry.FrameHeaderSize + BrowserPendingGeometry.BlockHeaderSize;
    private const byte FullGraph = 1, SourceOnly = 2, WithDetails = 4, SourceWithDetails = 5;

    private static bool Oversize(int length) => length > BrowserPendingGeometry.MaxPacketBytes - HeaderBytes;

    internal static bool WriteGeometryReply(BinaryWriter output, BrowserGRepWire codec, GRepData geometry,
        bool allowSourceReplay = false)
    {
        // Replay replaces the top-level placements after merging blocks. Keep a shared list
        // attached to its alternatives by merging the decoded graph before archiving it.
        var alternatives = GRepBlockStore.GetVisibleAlternatives(geometry);
        if (alternatives != 0 && (ReferenceEquals(geometry.Instances, geometry.Coarse?.Instances)
            || ReferenceEquals(geometry.Instances, geometry.Medium?.Instances)))
        {
            output.Write(FullGraph);
            return codec.TryWrite(geometry);
        }

        // A rank and the placements suffice to merge candidates. Local profile
        // evaluators cannot cross the worker boundary, even when only a detail
        // level needs one. Avoid writing all their tessellated faces first.
        if (allowSourceReplay && !codec.SceneMeshFactsOnly &&
            (HasLocalProfile(geometry) || HasLocalProfile(geometry.Coarse) || HasLocalProfile(geometry.Medium)))
        {
            output.Write(alternatives == 0 ? SourceOnly : SourceWithDetails);
            if (alternatives != 0) output.Write((byte)alternatives);
            codec.WriteSceneHeader(geometry);
            return true;
        }

        static bool HasLocalProfile(GRepData? level)
        {
            if (level?.MeshNodes is not { } nodes) return false;
            foreach (var node in nodes)
                foreach (var face in node.Faces)
                    if (face.Revolved?.ProfileAt != null) return true;
            return false;
        }

        // A large scene record travels alone. Share bit-identical corners on the worker
        // before the bounded write so repeated tessellation vertices use reference slots.
        if (allowSourceReplay && codec.SceneMeshFactsOnly) GRepParserV2.ShareEqualVertices(geometry);

        var stream = output.BaseStream;
        long marker = stream.Position;
        output.Write(alternatives == 0 ? (byte)0 : WithDetails);
        if (alternatives != 0) output.Write((byte)alternatives);
        codec.WriteSceneHeader(geometry);
        // In a batch the frame writer must discard just this record on overflow.
        // Keep the single-record recovery separate to avoid a WASM AOT exception filter.
        if (!allowSourceReplay) return codec.TryWrite(geometry);
        long body = stream.Position;
        try { return codec.TryWrite(geometry); }
        catch (BrowserPendingGeometry.GeometryResultTooLarge)
        {
            stream.Position = marker;
            output.Write(alternatives == 0 ? SourceOnly : SourceWithDetails);
            stream.SetLength(body);
            stream.Position = body;
            return true;
        }
    }

    internal sealed class Batch(Func<byte[], byte[]>? dispatch, ElementIdMap? ids,
        Action<Job, Result?> apply, bool archiveGeometry = false, IQueue? pipeline = null,
        Func<bool>? advanceRecords = null, bool sceneMeshFactsOnly = false) : IDisposable
    {
        private const int MaxQueuedLocalBytes = 8 * 1024 * 1024;
        private readonly MemoryStream packet = new();
        private List<Job> pending = [];
        private readonly Queue<Work> queued = new();
        private readonly record struct Work(int Ticket, List<Job>? Jobs, Job Local);
        internal int Accepted { get; private set; }
        internal int Deferred { get; private set; }
        internal int LocalWithPendingPackets { get; private set; }
        internal int MaxQueued { get; private set; }
        internal int OverlappedChunks { get; private set; }

        internal void Add(Job job)
        {
            bool single = Oversize(job.Length) && archiveGeometry && pipeline != null
                && job.Length <= BrowserPendingGeometry.MaxSinglePacketBytes - HeaderBytes;
            if (Oversize(job.Length) && !single)
            {
                SubmitPending();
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

            Span<byte> header = stackalloc byte[HeaderBytes];
            header.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(header,
                BrowserPendingGeometry.FrameIndex(pending.Count, sceneMeshFactsOnly));
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], job.Length);
            BinaryPrimitives.WriteInt64LittleEndian(header[8..], job.Owner);
            packet.Write(header);
            int inputStart = (int)packet.Length;
            if (job.Data.Length == 0 && job.Stored is { } stored)
                BrowserPendingGeometry.WriteStoredBlock(packet, stored, job.Length);
            else
                packet.Write(job.Data.AsSpan(job.Start, job.Length));
            pending.Add(pipeline == null ? job : job with { Data = [], Start = inputStart });
            if (single) SubmitPending();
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
            else
            {
                // Process one independent chunk at a time. Polling also frees finished
                // slots for waiting packets. Never change the order in which we apply replies.
                while (work.Ticket >= 0 && advanceRecords != null && pipeline!.IsPending(work.Ticket))
                {
                    if (advanceRecords()) OverlappedChunks++;
                    else advanceRecords = null;
                }
                // Apply copies each encoded body into scratch before the next collection reuses the reply.
                ReadOnlyMemory<byte> reply = work.Ticket < 0 ? default
                    : archiveGeometry ? pipeline!.CollectBuffered(work.Ticket) : pipeline!.Collect(work.Ticket);
                ApplyResults(reply, work.Jobs);
            }
        }

        private void ApplyResults(ReadOnlyMemory<byte> reply, List<Job> jobs)
        {
            bool single = archiveGeometry && jobs.Count == 1 && Oversize(jobs[0].Length);
            var ranges = BrowserPendingGeometry.ReadReply(reply.Span, jobs.Count, single, sceneMeshFactsOnly);
            var wire = ranges == null ? null : new BrowserGRepWire(reply);
            for (int i = 0; i < jobs.Count; i++)
            {
                var (offset, length) = ranges?[i] ?? (0, 0);
                var result = ReadResult(reply, wire, offset, length, single);
                if (result.HasValue) Accepted++;
                if (result?.DeferredSceneRank != null) Deferred++;
                apply(jobs[i], result);
            }
        }

        private Result? ReadResult(ReadOnlyMemory<byte> reply, BrowserGRepWire? wire, int offset, int length, bool single)
        {
            if (offset == 0 || length < sizeof(int)) return null;
            var record = reply.Span.Slice(offset, length);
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
                    byte kind = reply.Span[geometryOffset++];
                    bool headerOnly = kind is SourceOnly or SourceWithDetails;
                    if (kind is 0 or WithDetails || (headerOnly && single))
                    {
                        GRepBlockStore.DetailAlternatives alternatives = 0;
                        if (kind is WithDetails or SourceWithDetails)
                        {
                            if (geometryOffset == end) return null;
                            alternatives = (GRepBlockStore.DetailAlternatives)reply.Span[geometryOffset++];
                            const GRepBlockStore.DetailAlternatives visible =
                                GRepBlockStore.DetailAlternatives.Coarse | GRepBlockStore.DetailAlternatives.Medium;
                            if (alternatives == 0 || (alternatives & ~visible) != 0) return null;
                        }
                        var (header, rank, payloadOffset) = wire!.ReadSceneHeader(geometryOffset, end - geometryOffset, headerOnly);
                        var encoding = reply.Slice(payloadOffset, end - payloadOffset);
                        if (archiveGeometry)
                            result = new Result(header, encoding, rank with { Alternatives = alternatives });
                        else
                        {
                            var geometry = wire.ReadRecord(payloadOffset, encoding.Length);
                            if (GRepBlockStore.GetVisibleAlternatives(geometry) != alternatives
                                || geometry.HasDetailLevelAlternatives != rank.DetailConditional) return null;
                            result = new Result(geometry, default);
                        }
                    }
                    else if (kind == FullGraph)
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
            (header, size, output, codec) => WriteResult(packet, header, size, output, codec), boundOutput: true,
            singleSource: packet.Length > BrowserPendingGeometry.MaxPacketBytes, compactPatches: includeDetailLevels);

        private bool WriteResult(byte[] packet, int header, uint size, BinaryWriter output, BrowserGRepWire codec)
        {
            try
            {
                int owner = ReadId(BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(header)));
                var geometry = reader.ReadSceneGeometry(packet, header + BrowserPendingGeometry.BlockHeaderSize,
                    checked((int)size), owner, ReadId);
                output.Write(touched.Count);
                foreach (int id in touched) output.Write(id);
                return geometry == null || WriteGeometryReply(output, codec, geometry, allowSourceReplay: Oversize((int)size));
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
