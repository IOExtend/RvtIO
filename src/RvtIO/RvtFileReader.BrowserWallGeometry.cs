using System.Buffers.Binary;
using RvtIO.Internal;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    private const int WallInputBytes = 2 * sizeof(int) + 8 * sizeof(double);
    private enum WallReply : byte { NoPlanarBody, PlanarBody, TrimmedRange }

    internal static Func<BrowserSourceGeometry.IQueue?>? BrowserWallGeometryQueueFactory { get; set; }

    private static void ReadBrowserWallPlanarBodies(ParsingState state, List<OwnWallGRep> jobs,
        Dictionary<uint, int> grepCounts, BrowserSourceGeometry.IQueue queue, Action<int> decodeLocally,
        GRepData?[] nativeBodies, (double Lo, double Hi)?[] trimmed, Action<int> report)
    {
        int workerReplies = 0;
        BrowserPendingGeometry.DecodePackets(jobs.Count, InputLength, WriteInput, index =>
        {
            decodeLocally(index);
            report(index);
        }, ApplyReply, null, queue);
        Console.WriteLine($"IOExtend wall geometry workers: {workerReplies} replies for {jobs.Count} records");

        long InputLength(int index)
        {
            var job = jobs[index];
            if (job.Cls != 2007 || grepCounts[job.Owner] != 1) return 0;
            if (TrimInput(job.Owner) is { Axis: var axis }
                && (axis.OriginPoint is not { Length: 3 } || axis.DirectionVector is not { Length: 3 }))
                return long.MaxValue;
            return WallInputBytes + BrowserPendingGeometry.BlockHeaderSize + (long)job.Size;
        }

        ((int First, int Second) Tags, CurveDriverData Axis)? TrimInput(uint owner) =>
            !state.SceneOnly && state.OwnWallBaseFaces.TryGetValue(owner, out var table) &&
            state.OwnWallCutoutSteps.TryGetValue(owner, out var location) &&
            location is { BlockCount: 1, Axis: { IsArc: false, EndParams.Length: 2 } axis } &&
            TfBlockDeserializer.SelectOwnWallSideTags(table) is { } tags ? (tags, axis) : null;

        void WriteInput(BinaryWriter writer, int index)
        {
            var job = jobs[index];
            if (TrimInput(job.Owner) is { } input)
            {
                writer.Write(input.Tags.First);
                writer.Write(input.Tags.Second);
                foreach (double value in input.Axis.OriginPoint) writer.Write(value);
                foreach (double value in input.Axis.DirectionVector) writer.Write(value);
                foreach (double value in input.Axis.EndParams) writer.Write(value);
            }
            else
            {
                writer.Write(-1);
                writer.Write(-1);
                for (int i = 0; i < 8; i++) writer.Write(0.0);
            }
            BrowserPendingGeometry.WriteStoredBlock(writer, job.Block,
                checked((int)job.Size + BrowserPendingGeometry.BlockHeaderSize));
        }

        void ApplyReply(int first, int end, ReadOnlyMemory<byte> packet)
        {
            var reply = packet.Span;
            var ranges = BrowserPendingGeometry.ReadReply(reply, end - first);
            for (int index = first; index < end; index++)
            {
                var job = jobs[index];
                var (offset, length) = ranges?[index - first] ?? (0, 0);
                if (offset != 0 && length == 1 && reply[offset] == (byte)WallReply.NoPlanarBody)
                {
                    workerReplies++;
                    var (data, start) = job.Block.Read();
                    nativeBodies[index] = DecodeOwnNativeWallBody(state, data, start, job.Size, job.Cls,
                        job.Owner, grepCounts[job.Owner]);
                }
                else if (offset != 0 && length == 1 + 2 * sizeof(double) && reply[offset] == (byte)WallReply.TrimmedRange)
                {
                    double lo = BinaryPrimitives.ReadDoubleLittleEndian(reply[(offset + 1)..]);
                    double hi = BinaryPrimitives.ReadDoubleLittleEndian(reply[(offset + 1 + sizeof(double))..]);
                    if (double.IsFinite(lo) && double.IsFinite(hi) && lo <= hi + 1e-10)
                    {
                        workerReplies++;
                        trimmed[index] = (lo, hi);
                    }
                    else
                        decodeLocally(index);
                }
                else if (offset == 0 || length != 1 || reply[offset] != (byte)WallReply.PlanarBody)
                    decodeLocally(index);
                else
                    workerReplies++;
                report(index);
            }
        }
    }

    internal static byte[] DecodeBrowserWallGeometryPacket(byte[] packet) =>
        BrowserPendingGeometry.EncodeWorkerBatch(packet, (offset, size, writer, _) =>
        {
            if (size < WallInputBytes) return false;
            int start = offset + WallInputBytes;
            uint owner = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(start));
            var decoded = DecodeOwnWallPlanarBody(packet, start, size - WallInputBytes, 2007, owner, out var graph);
            if (decoded.Body is not { } body || graph == null)
            {
                writer.Write((byte)WallReply.NoPlanarBody);
                return true;
            }

            int first = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(offset));
            int second = BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(offset + sizeof(int)));
            if (first >= 0 && second >= 0)
            {
                int number = offset + 2 * sizeof(int);
                var axis = new CurveDriverData();
                ReadDoubles(axis.OriginPoint);
                ReadDoubles(axis.DirectionVector);
                ReadDoubles(axis.EndParams);
                if (TfBlockDeserializer.SelectOwnWallSideRange(graph, (first, second), body, axis) is { } range)
                {
                    writer.Write((byte)WallReply.TrimmedRange);
                    writer.Write(range.Lo);
                    writer.Write(range.Hi);
                    return true;
                }

                void ReadDoubles(double[] values)
                {
                    for (int i = 0; i < values.Length; i++, number += sizeof(double))
                        values[i] = BinaryPrimitives.ReadDoubleLittleEndian(packet.AsSpan(number));
                }
            }
            writer.Write((byte)WallReply.PlanarBody);
            return true;
        }, boundOutput: true);
}
