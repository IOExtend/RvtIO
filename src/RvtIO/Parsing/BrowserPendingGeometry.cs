using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static class BrowserPendingGeometry
{
    internal const int BlockHeaderSize = 16;
    internal const int FrameHeaderSize = 8;

    // A worker echoes the frame index unchanged. Its high bit requests the scene archive
    // representation on every shard. An older worker can still return the full graph.
    private static int FrameIndex(int index, bool sceneMeshFactsOnly) =>
        sceneMeshFactsOnly ? index ^ int.MinValue : index;

    internal const int MaxPacketBytes = 1024 * 1024;
    // A record too big to share a packet travels alone, up to this many bytes, when a worker queue can take it.
    internal const int MaxSinglePacketBytes = 8 * 1024 * 1024;
    private const int MaxRecordBytes = 8 * 1024 * 1024;

    // A single source record can use the whole existing reply slot, including its frame header.
    internal const int SingleResultBytes = 2 * MaxRecordBytes - FrameHeaderSize;

    internal static Func<byte[], byte[]>? WorkerDecoder { get; set; }
    internal static Func<BrowserSourceGeometry.IQueue?>? QueueFactory { get; set; }

    internal static void Decode(IReadOnlyList<BlockParser.PendingGRep> jobs, Func<byte[], byte[]>? dispatch,
        Func<BlockParser.PendingGRep, bool> skip, Func<BlockParser.PendingGRep, GRepData?> decodeLocally,
        Action<int, GRepData?> apply, BrowserSourceGeometry.IQueue? queue = null,
        Action<BlockParser.PendingGRep, GRepData>? prepareWorkerGeometry = null, bool sceneMeshFactsOnly = false)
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
            index => apply(index, skip(jobs[index]) ? null : DecodeLocally(jobs[index], 0)),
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
                    apply(index, null);
                    continue;
                }
                var (offset, length) = records?[index - first] ?? (0, 0);
                apply(index, ReadGeometry(job, reply.Span, wire, offset, length));
            }
        }

        GRepData? ReadGeometry(BlockParser.PendingGRep job, ReadOnlySpan<byte> reply, BrowserGRepWire? wire, int offset, int length)
        {
            if (offset == 0 || length < 0) return DecodeLocally(job, 3);
            if (length == 0) return null;
            GRepData geometry;
            try
            {
                if (length < 1 || reply[offset] > 1) throw new InvalidDataException("Invalid geometry quantity flag.");
                geometry = wire!.ReadRecord(offset + 1, length - 1);
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                DiagnosticSink.WriteLine($"Replaying geometry block {job.Eid}: {error.Message}");
                return decodeLocally(job);
            }
            // The worker cannot send the deferred decode of the quantity view; it is made here from the same block.
            if (reply[offset] == 1) geometry.SetCoarseQuantityFactory(DeferredQuantities(job));
            prepareWorkerGeometry?.Invoke(job, geometry);
            return geometry;
        }
    }

    internal static void WriteStoredBlock(BinaryWriter writer, PartitionChunks.Block block, int length)
    {
        // DecodePackets owns this reusable buffer. Read the record into it before submitting the packet.
        var packet = (MemoryStream)writer.BaseStream;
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
        var ranges = new (int Offset, int Length)[count];
        int position = 0;
        for (int shard = 0; shard < 4; shard++)
        {
            if (packet.Length - position < sizeof(int)) return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(packet[position..]);
            position += sizeof(int);
            if (size < 0 || size > packet.Length - position) return null;
            int end = position + size;
            while (position < end)
            {
                if (end - position < FrameHeaderSize) return null;
                int index = FrameIndex(BinaryPrimitives.ReadInt32LittleEndian(packet[position..]), sceneMeshFactsOnly);
                int length = BinaryPrimitives.ReadInt32LittleEndian(packet[(position + sizeof(int))..]);
                position += FrameHeaderSize;
                if ((uint)index >= (uint)ranges.Length || ranges[index].Offset != 0
                    || length < -1 || length > (singleSource ? SingleResultBytes : MaxRecordBytes) || length > end - position) return null;
                ranges[index] = (position, length);
                if (length > 0) position += length;
            }
        }
        return position == packet.Length ? ranges : null;
    }

    // A decoded record is one flag byte followed by the geometry: 1 when the block has a quantity view whose decode is
    // deferred, 0 otherwise. The reader makes that decode again from the block it holds.
    internal static byte[] DecodeWorkerBatch(byte[] packet) =>
        EncodeWorkerBatch(packet, (start, size, output, codec) =>
        {
            // The decoder can inspect bytes past the last object. Match an isolated scratch read
            // even when a different record follows this one in the worker packet.
            var block = packet.AsSpan(start, (int)size + BlockHeaderSize).ToArray();
            if (GRepParserV2.Parse(block, 0, size) is not { } geometry) return true;
            output.Write(geometry.CoarseQuantityAvailability == null);
            return codec.TryWrite(geometry, allowDeferredRootQuantities: true);
        }, boundOutput: true);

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
        bool boundOutput = false, bool singleSource = false)
    {
        if (packet.Length > MaxSinglePacketBytes) throw new InvalidDataException("The geometry packet is too large.");
        int recordLimit = singleSource ? SingleResultBytes : MaxRecordBytes;
        var bounded = boundOutput ? new GeometryResultStream() : null;
        using var output = bounded ?? new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        bool sceneMeshFactsOnly = packet.Length >= FrameHeaderSize && BinaryPrimitives.ReadInt32LittleEndian(packet) < 0;
        var codec = new BrowserGRepWire(writer: writer, sceneMeshFactsOnly: sceneMeshFactsOnly);
        for (int position = 0; position < packet.Length;)
        {
            if (boundOutput && output.Length + FrameHeaderSize >= 2L * MaxRecordBytes) break;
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
            if (bounded != null) bounded.Limit = Math.Min(output.Position + recordLimit, 2L * MaxRecordBytes);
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
