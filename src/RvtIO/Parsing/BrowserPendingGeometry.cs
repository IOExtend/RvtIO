using System.Buffers.Binary;
using System.Text;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static class BrowserPendingGeometry
{
    internal const int BlockHeaderSize = 16;
    internal const int FrameHeaderSize = 8;
    internal const int MaxPacketBytes = 1024 * 1024;
    private const int MaxRecordBytes = 8 * 1024 * 1024;

    internal static Func<byte[], byte[]>? WorkerDecoder { get; set; }
    internal static Func<BrowserSourceGeometry.IQueue?>? QueueFactory { get; set; }

    internal static void Decode(IReadOnlyList<BlockParser.PendingGRep> jobs, Func<byte[], byte[]>? dispatch,
        Func<BlockParser.PendingGRep, bool> skip, Func<BlockParser.PendingGRep, GRepData?> decodeLocally,
        Action<int, GRepData?> apply, BrowserSourceGeometry.IQueue? queue = null,
        Action<BlockParser.PendingGRep, GRepData>? prepareWorkerGeometry = null)
    {
        DecodePackets(jobs.Count,
            index => skip(jobs[index]) ? 0 : (long)jobs[index].Size + BlockHeaderSize,
            (writer, index) =>
            {
                var job = jobs[index];
                int length = (int)job.Size + BlockHeaderSize;
                if (job.Stored is { } stored) WriteStoredBlock(writer, stored, length);
                else writer.Write(job.Chunk.AsSpan(job.Start, length));
            },
            index => apply(index, skip(jobs[index]) ? null : decodeLocally(jobs[index])),
            ApplyReply, dispatch, queue);

        void ApplyReply(int first, int end, ReadOnlyMemory<byte> reply)
        {
            var records = ReadReply(reply.Span, end - first);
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
                apply(index, ReadGeometry(job, wire, offset, length));
            }
        }

        GRepData? ReadGeometry(BlockParser.PendingGRep job, BrowserGRepWire? wire, int offset, int length)
        {
            if (offset == 0 || length < 0) return decodeLocally(job);
            if (length == 0) return null;
            GRepData geometry;
            try { geometry = wire!.ReadRecord(offset, length); }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                DiagnosticSink.WriteLine($"Replaying geometry block {job.Eid}: {error.Message}");
                return decodeLocally(job);
            }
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
        Func<byte[], byte[]>? dispatch, BrowserSourceGeometry.IQueue? queue)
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
                if (length != 0)
                {
                    if (length > MaxPacketBytes - FrameHeaderSize - packet.Length) break;
                    writer.Write(end - first);
                    writer.Write((uint)(length - BlockHeaderSize));
                    writeInput(writer, end);
                }
                end++;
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
    internal static (int Offset, int Length)[]? ReadReply(ReadOnlySpan<byte> packet, int count)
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
                int index = BinaryPrimitives.ReadInt32LittleEndian(packet[position..]);
                int length = BinaryPrimitives.ReadInt32LittleEndian(packet[(position + sizeof(int))..]);
                position += FrameHeaderSize;
                if ((uint)index >= (uint)ranges.Length || ranges[index].Offset != 0
                    || length < -1 || length > MaxRecordBytes || length > end - position) return null;
                ranges[index] = (position, length);
                if (length > 0) position += length;
            }
        }
        return position == packet.Length ? ranges : null;
    }

    internal static byte[] DecodeWorkerBatch(byte[] packet) =>
        EncodeWorkerBatch(packet, (start, size, _, codec) =>
            GRepParserV2.Parse(packet, start, size) is not { } geometry || codec.TryWrite(geometry), boundOutput: true);

    internal static byte[] EncodeWorkerBatch(byte[] packet, Func<int, uint, BinaryWriter, BrowserGRepWire, bool> writeResult,
        bool boundOutput = false)
    {
        if (packet.Length > MaxPacketBytes) throw new InvalidDataException("The geometry packet is too large.");
        var bounded = boundOutput ? new GeometryResultStream() : null;
        using var output = bounded ?? new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var codec = new BrowserGRepWire(writer: writer);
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

            writer.Write(index);
            long resultStart = output.Position;
            writer.Write(0);
            if (bounded != null) bounded.Limit = Math.Min(output.Position + MaxRecordBytes, 2L * MaxRecordBytes);
            bool supported;
            try { supported = writeResult(start, size, writer, codec); }
            catch (GeometryResultTooLarge) { supported = false; }
            finally { if (bounded != null) bounded.Limit = long.MaxValue; }
            long resultEnd = output.Position;
            int length = checked((int)(resultEnd - resultStart - sizeof(int)));
            output.Position = resultStart;
            if (supported && length <= MaxRecordBytes)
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

    private sealed class GeometryResultTooLarge : Exception;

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
