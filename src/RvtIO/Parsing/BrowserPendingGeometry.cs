using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ICSharpCode.SharpZipLib.Checksum;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static class BrowserPendingGeometry
{
    internal const int BlockHeaderSize = 16;
    internal const int FrameHeaderSize = 8;

    // A worker echoes the frame index unchanged. Its high bit requests the scene archive
    // representation on every shard. An older worker can still return the full graph.
    internal static int FrameIndex(int index, bool sceneMeshFactsOnly) =>
        sceneMeshFactsOnly ? index ^ int.MinValue : index;

    internal const int MaxPacketBytes = 1024 * 1024;
    // A record too big to share a packet travels alone, up to this many bytes, when a worker queue can take it.
    internal const int MaxSinglePacketBytes = 8 * 1024 * 1024;
    private const int MaxRecordBytes = 8 * 1024 * 1024;

    // A single source record or a scene body can use the existing reply slot,
    // less the frame header and the headers reserved for the rest of the packet.
    internal const int SingleResultBytes = 2 * MaxRecordBytes - FrameHeaderSize;

    private const byte DeferredQuantity = 1, SharedVertices = 2, SceneHeader = 4;

    internal static Func<byte[], byte[]>? WorkerDecoder { get; set; }
    internal static Func<BrowserSourceGeometry.IQueue?>? QueueFactory { get; set; }

    // All recovery passes share one cursor. Recheck the oldest ticket between chunks,
    // and keep the queue's reusable reply buffer and ordered fallback path intact.
    internal sealed class RecoveryQueue(BrowserSourceGeometry.IQueue workers, Func<bool> advance)
        : BrowserSourceGeometry.IQueue
    {
        private bool more = true;
        public int Capacity => workers.Capacity;
        public int Submit(Span<byte> packet) => workers.Submit(packet);
        public byte[] Collect(int ticket) => workers.Collect(ticket);
        public ReadOnlyMemory<byte> CollectBuffered(int ticket)
        {
            while (more && workers.IsPending(ticket)) more = advance();
            return workers.CollectBuffered(ticket);
        }
        public void Dispose() => workers.Dispose();
    }

    internal static void Decode(IReadOnlyList<BlockParser.PendingGRep> jobs, Func<byte[], byte[]>? dispatch,
        Func<BlockParser.PendingGRep, bool> skip, Func<BlockParser.PendingGRep, GRepData?> decodeLocally,
        Action<int, GRepData?, GRepBlockStore.PendingBody> apply, BrowserSourceGeometry.IQueue? queue = null,
        Action<BlockParser.PendingGRep, GRepData, bool>? prepareWorkerGeometry = null, bool sceneMeshFactsOnly = false,
        Func<GRepBlockStore.Rank, bool>? canDefer = null, bool firstDecodable = false)
    {
        long[] local = new long[6]; // [0..2] too large for a packet, [3..5] declined by a worker: count, bytes, ticks
        GRepData? DecodeLocally(BlockParser.PendingGRep job, int kind)
        {
            long begin = Stopwatch.GetTimestamp();
            var geometry = decodeLocally(job);
            local[kind]++;
            local[kind + 1] += job.Size;
            local[kind + 2] += Stopwatch.GetTimestamp() - begin;
            return geometry;
        }

        DecodePackets(jobs.Count,
            index => skip(jobs[index]) ? 0 : (long)jobs[index].Size + BlockHeaderSize,
            (writer, index) =>
            {
                var job = jobs[index];
                int length = (int)job.Size + BlockHeaderSize;
                if (job.Stored is { } stored) WriteStoredBlock(writer, stored, length);
                else writer.Write(job.Chunk.AsSpan(job.Start, length));
            },
            index => apply(index, skip(jobs[index]) ? null : DecodeLocally(jobs[index], 0), default),
            ApplyReply, dispatch, queue, sceneMeshFactsOnly);
        if (OperatingSystem.IsBrowser() && jobs.Count > 0)
            Console.WriteLine($"IOExtend pending geometry: {jobs.Count} blocks, {local[0]} too large for a packet ({local[1]} bytes, {local[2] * 1000 / Stopwatch.Frequency} ms local), {local[3]} declined by workers ({local[4]} bytes, {local[5] * 1000 / Stopwatch.Frequency} ms local)");

        void ApplyReply(int first, int end, ReadOnlyMemory<byte> reply)
        {
            var records = ReadReply(reply.Span, end - first, sceneMeshFactsOnly: sceneMeshFactsOnly);
            var wire = records == null ? null : new BrowserGRepWire(reply);
            for (int index = first; index < end; index++)
            {
                var job = jobs[index];
                if (skip(job))
                {
                    apply(index, null, default);
                    continue;
                }
                var (offset, length) = records?[index - first] ?? (0, 0);
                var geometry = ReadGeometry(job, reply, wire, offset, length, out var body);
                apply(index, geometry, body);
            }
        }

        GRepData? ReadGeometry(BlockParser.PendingGRep job, ReadOnlyMemory<byte> reply, BrowserGRepWire? wire,
            int offset, int length, out GRepBlockStore.PendingBody body)
        {
            body = default;
            if (offset == 0 || length < 0) return DecodeLocally(job, 3);
            if (length == 0) return null;
            byte flags = reply.Span[offset];
            bool shared = (flags & SharedVertices) != 0;
            int start = offset + 1, end = offset + length;
            GRepData geometry;
            try
            {
                int allowed = sceneMeshFactsOnly ? DeferredQuantity | SharedVertices | SceneHeader : DeferredQuantity;
                if ((flags & ~allowed) != 0 || ((flags & SceneHeader) != 0 && !shared))
                    throw new InvalidDataException("Invalid geometry flags.");
                if ((flags & SceneHeader) != 0)
                {
                    // A deferred body may outlive the source scratch. Check the whole frame
                    // before trusting its summary or handing the bytes to the archive.
                    end -= sizeof(uint);
                    if (end <= start || FrameChecksum(reply[offset..end]) !=
                        BinaryPrimitives.ReadUInt32LittleEndian(reply.Span[end..]))
                        throw new InvalidDataException("Invalid scene geometry checksum.");
                    var header = wire!.ReadPendingHeader(start, end - start);
                    start = header.BodyOffset;
                    if (!job.IsFamilyCut && canDefer?.Invoke(header.Rank) == true)
                    {
                        body = new(reply[start..end], header.Rank, header.References);
                        geometry = header.Geometry;
                    }
                    else geometry = wire.ReadRecord(start, end - start);
                }
                else geometry = wire!.ReadRecord(start, end - start);
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                DiagnosticSink.WriteLine($"Replaying geometry block {job.Eid}: {error.Message}");
                return decodeLocally(job);
            }
            // The worker cannot send the deferred decode of the quantity view; it is made here from the same block.
            if ((flags & DeferredQuantity) != 0) geometry.SetCoarseQuantityFactory(DeferredQuantities(job));
            if (body.DeferredRank == null)
            {
                prepareWorkerGeometry?.Invoke(job, geometry, shared);
                // Detail levels can share the placement list that collected blocks merge.
                // Recovery takes the first decodable block without changing those placements.
                if (shared && !job.IsFamilyCut && geometry.FacesOnDemand == null
                    && (firstDecodable || geometry is { Coarse: null, Medium: null }))
                    body = new(reply[start..end]);
            }
            return geometry;
        }
    }

    internal static void WriteStoredBlock(BinaryWriter writer, PartitionChunks.Block block, int length)
    {
        WriteStoredBlock((MemoryStream)writer.BaseStream, block, length);
    }

    internal static void WriteStoredBlock(MemoryStream packet, PartitionChunks.Block block, int length)
    {
        // Read the record directly into the reusable packet before submitting it.
        int start = checked((int)packet.Position);
        int end = checked(start + length);
        packet.SetLength(end);
        block.CopyPrefixTo(packet.GetBuffer().AsSpan(start, length));
        packet.Position = end;
    }

    internal static void DecodePackets(int count, Func<int, long> inputLength,
        Action<BinaryWriter, int> writeInput, Action<int> decodeLocally, Action<int, int, ReadOnlyMemory<byte>> applyReply,
        Func<byte[], byte[]>? dispatch, BrowserSourceGeometry.IQueue? queue, bool sceneMeshFactsOnly = false)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet, Encoding.UTF8, leaveOpen: true);
        var submitted = new Queue<(int First, int End, int Ticket)>();
        for (int first = 0; first < count;)
        {
            int end = first;
            packet.SetLength(0);
            while (end < count)
            {
                long length = inputLength(end);
                bool alone = false;
                if (length != 0)
                {
                    if (length > MaxPacketBytes - FrameHeaderSize - packet.Length)
                    {
                        alone = queue != null && packet.Length == 0 && length <= MaxSinglePacketBytes - FrameHeaderSize;
                        if (!alone) break;
                    }
                    writer.Write(FrameIndex(end - first, sceneMeshFactsOnly));
                    writer.Write((uint)(length - BlockHeaderSize));
                    writeInput(writer, end);
                }
                end++;
                if (alone) break;
            }
            if (end == first)
            {
                while (submitted.Count != 0) CollectFirst();
                decodeLocally(first);
                first++;
                continue;
            }

            if (queue == null)
                applyReply(first, end, packet.Length == 0 ? default : dispatch!(packet.ToArray()));
            else
            {
                if (submitted.Count == queue.Capacity) CollectFirst();
                int ticket = packet.Length == 0 ? -1 : queue.Submit(packet.GetBuffer().AsSpan(0, (int)packet.Length));
                submitted.Enqueue((first, end, ticket));
            }
            first = end;
        }
        while (submitted.Count != 0) CollectFirst();

        void CollectFirst()
        {
            var (first, end, ticket) = submitted.Dequeue();
            applyReply(first, end, ticket < 0 ? default : queue!.CollectBuffered(ticket));
        }
    }

    // A reply consists of four length-prefixed shards; their results can arrive in any order.
    internal static (int Offset, int Length)[]? ReadReply(ReadOnlySpan<byte> packet, int count,
        bool singleSource = false, bool sceneMeshFactsOnly = false)
    {
        if (packet.Length == 0) return null;
        int recordLimit = singleSource || sceneMeshFactsOnly ? SingleResultBytes : MaxRecordBytes;
        var ranges = new (int Offset, int Length)[count];
        int position = 0;
        for (int shard = 0; shard < 4; shard++)
        {
            if (packet.Length - position < sizeof(int)) return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(packet[position..]);
            position += sizeof(int);
            if (size < 0 || size > packet.Length - position || (sceneMeshFactsOnly && size > 2 * MaxRecordBytes))
                return null;
            int end = position + size;
            while (position < end)
            {
                if (end - position < FrameHeaderSize) return null;
                int index = FrameIndex(BinaryPrimitives.ReadInt32LittleEndian(packet[position..]), sceneMeshFactsOnly);
                int length = BinaryPrimitives.ReadInt32LittleEndian(packet[(position + sizeof(int))..]);
                position += FrameHeaderSize;
                if ((uint)index >= (uint)ranges.Length || ranges[index].Offset != 0
                    || length < -1 || length > recordLimit || length > end - position) return null;
                ranges[index] = (position, length);
                if (length > 0) position += length;
            }
        }
        return position == packet.Length ? ranges : null;
    }

    internal static byte[] DecodeWorkerBatch(byte[] packet)
    {
        bool scene = IsScenePacket(packet);
        return EncodeWorkerBatch(packet, (start, size, output, codec) =>
        {
            // The decoder can inspect bytes past the last object. Match an isolated scratch read
            // even when a different record follows this one in the worker packet.
            var block = packet.AsSpan(start, (int)size + BlockHeaderSize).ToArray();
            if (GRepParserV2.Parse(block, 0, size, shareEqualVertices: scene) is not { } geometry) return true;
            return WriteWorkerGeometry(output, codec, geometry);
        }, boundOutput: true);
    }

    internal static bool WriteWorkerGeometry(BinaryWriter output, BrowserGRepWire codec, GRepData geometry)
    {
        byte flags = geometry.CoarseQuantityAvailability == null ? DeferredQuantity : (byte)0;
        if (codec.SceneMeshFactsOnly) flags |= SharedVertices;
        // A scratch-backed reader can rank and merge a candidate and visit its project
        // dependencies without instantiating any faces. Older replies still carry just the body.
        if (!codec.SceneMeshFactsOnly || geometry is not { Coarse: null, Medium: null, FacesOnDemand: null, Faces.Count: > 0 }
            || output.BaseStream is not MemoryStream packet)
        {
            output.Write(flags);
            return codec.TryWrite(geometry, allowDeferredRootQuantities: true);
        }

        int start = checked((int)packet.Position);
        output.Write((byte)(flags | SceneHeader));
        codec.WritePendingHeader(geometry);
        if (!codec.TryWrite(geometry, allowDeferredRootQuantities: true) || !packet.TryGetBuffer(out var buffer))
            return false;
        output.Write(FrameChecksum(buffer.AsMemory(start, (int)packet.Position - start)));
        return true;
    }

    private static uint FrameChecksum(ReadOnlyMemory<byte> frame)
    {
        var crc = new Crc32();
        if (MemoryMarshal.TryGetArray(frame, out var bytes)) crc.Update(bytes);
        else foreach (byte value in frame.Span) crc.Update(value);
        return (uint)crc.Value;
    }

    private static bool IsScenePacket(byte[] packet) =>
        packet.Length >= FrameHeaderSize && BinaryPrimitives.ReadInt32LittleEndian(packet) < 0;

    private static Func<GRepData?> DeferredQuantities(BlockParser.PendingGRep job)
    {
        uint size = job.Size;
        int length = checked((int)size + BlockHeaderSize);
        // Keep the block and not the partition it lies in.
        if (job.Stored is { } stored)
            return () =>
            {
                var bytes = new byte[length];
                stored.CopyPrefixTo(bytes);
                return GRepParserV2.CoarseQuantityFactory(bytes, size, nativeWallBody: false)();
            };
        return GRepParserV2.CoarseQuantityFactory(job.Chunk.AsSpan(job.Start, length).ToArray(), size, nativeWallBody: false);
    }

    internal static byte[] EncodeWorkerBatch(byte[] packet, Func<int, uint, BinaryWriter, BrowserGRepWire, bool> writeResult,
        bool boundOutput = false, bool singleSource = false, bool compactPatches = false)
    {
        if (packet.Length > MaxSinglePacketBytes) throw new InvalidDataException("The geometry packet is too large.");
        bool sceneMeshFactsOnly = IsScenePacket(packet);
        int recordLimit = singleSource || sceneMeshFactsOnly ? SingleResultBytes : MaxRecordBytes;
        var bounded = boundOutput ? new GeometryResultStream() : null;
        using var output = bounded ?? new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var codec = new BrowserGRepWire(writer: writer, sceneMeshFactsOnly: sceneMeshFactsOnly, compactPatches: compactPatches);
        for (int position = 0; position < packet.Length;)
        {
            if (boundOutput && !sceneMeshFactsOnly && output.Length + FrameHeaderSize >= 2L * MaxRecordBytes) break;
            if (packet.Length - position < FrameHeaderSize + BlockHeaderSize)
                throw new InvalidDataException("Incomplete geometry header.");
            int index = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(position));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(position + sizeof(int)));
            int start = position + FrameHeaderSize;
            if (size > packet.Length - start - BlockHeaderSize)
                throw new InvalidDataException("Incomplete geometry block.");
            position = start + BlockHeaderSize + (int)size;

            if (sceneMeshFactsOnly != (index < 0))
                throw new InvalidDataException("Inconsistent geometry frame modes.");
            writer.Write(index);
            long resultStart = output.Position;
            writer.Write(0);
            if (bounded != null)
            {
                // A small input can tessellate into a large scene. Use the available slot,
                // reserving a reply header for every frame that can still fit in the input.
                int remaining = sceneMeshFactsOnly ? (packet.Length - position) / (FrameHeaderSize + BlockHeaderSize) : 0;
                bounded.Limit = Math.Min(output.Position + recordLimit, 2L * MaxRecordBytes - remaining * FrameHeaderSize);
            }
            bool supported;
            try { supported = writeResult(start, size, writer, codec); }
            catch (GeometryResultTooLarge) { supported = false; }
            finally { if (bounded != null) bounded.Limit = long.MaxValue; }
            long resultEnd = output.Position;
            int length = checked((int)(resultEnd - resultStart - sizeof(int)));
            output.Position = resultStart;
            if (supported && length <= recordLimit)
            {
                writer.Write(length);
                output.Position = resultEnd;
            }
            else
            {
                writer.Write(-1);
                output.SetLength(output.Position);
            }
        }
        return output.ToArray();
    }

    internal sealed class GeometryResultTooLarge : Exception;

    private sealed class GeometryResultStream : MemoryStream
    {
        internal long Limit { get; set; } = long.MaxValue;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckLength(buffer.Length);
            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckLength(count);
            base.Write(buffer, offset, count);
        }

        public override void WriteByte(byte value)
        {
            CheckLength(1);
            base.WriteByte(value);
        }

        private void CheckLength(int count)
        {
            if (count > Limit - Position) throw new GeometryResultTooLarge();
        }
    }
}
