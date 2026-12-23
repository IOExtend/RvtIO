using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class WallExtrusionHelperTests
{
    [Theory]
    [InlineData(3524)] [InlineData(361)]
    public void WallWithoutAHelperCellIsReadableAndHasNone(int root)
    {
        var input = Read(Frame((ushort)root, 2075, Bytes(w => { w.Write(-1); w.Write(int.MinValue); })))!;
        Assert.Equal((ushort)root, input.RootClassId);
        Assert.False(input.Present);
        Assert.False(input.Complete);
        Assert.Empty(input.LoopCurveCounts);
    }

    [Theory]
    [InlineData(new[] { 4 }, true)]
    [InlineData(new[] { 8 }, true)]
    [InlineData(new[] { 4, 6 }, true)]
    [InlineData(new[] { 5 }, false)]
    [InlineData(new int[0], true)]
    public void HelperLoopsAreCountedByTheirCurves(int[] curves, bool complete)
    {
        var input = Read(Frame(3524, 4041, HelperPayload(complete, curves)))!;
        Assert.True(input.Present);
        Assert.Equal(complete, input.Complete);
        Assert.Equal(curves, input.LoopCurveCounts);
    }

    // Rectangles x0, z0, x1, z1 in the elevation of a wall that runs along (0.6, 0.8).
    [Theory]
    [InlineData(1, new[] { 0.0, 0, 10, 9 })]
    [InlineData(1, new[] { 0.0, 0, 10, 9 }, new[] { 2.0, 1, 4, 5 })]                                     // a hole
    [InlineData(2, new[] { 0.0, 0, 0.2, 9 }, new[] { 5.0, 0, 10, 9 })]                                   // two pieces side by side
    [InlineData(2, new[] { 0.0, 0, 10, 3 }, new[] { 0.0, 5, 10, 9 })]                                    // one above the other
    [InlineData(2, new[] { 0.0, 0, 4, 9 }, new[] { 1.0, 1, 2, 5 }, new[] { 6.0, 0, 10, 9 })]             // a piece with a hole and another one
    [InlineData(2, new[] { 0.0, 0, 10, 9 }, new[] { 2.0, 1, 8, 8 }, new[] { 3.0, 2, 4, 5 })]             // an island in a hole
    [InlineData(3, new[] { 7.0, 0, 10, 9 }, new[] { 0.0, 0, 2, 9 }, new[] { 3.0, 0, 5, 7 })]
    public void HelperOutlinesAreTheLoopsThatAreNoHoles(int outlines, params double[][] rectangles)
    {
        // The second loop runs the other way round and stores every other line against its direction.
        var loops = rectangles.Select((r, index) =>
        {
            double[][] ring = [At(r[0], r[1]), At(r[2], r[1]), At(r[2], r[3]), At(r[0], r[3])];
            if (index == 1) Array.Reverse(ring);
            return ring.Select((point, i) => index == 1 && i % 2 == 1
                ? (A: ring[(i + 1) % 4], B: point) : (A: point, B: ring[(i + 1) % 4])).ToArray();
        }).ToArray();

        var input = Read(Frame(3524, 4041, HelperPayload(loops)))!;

        Assert.Equal(outlines, input.OutlineCount);
        Assert.Equal(rectangles.Select(_ => 4), input.LoopCurveCounts);

        static double[] At(double along, double z) => [0.6 * along, 0.8 * along, z];
    }

    [Fact]
    public void HelperOutlinesOfAnOpenLoopAreUnknown()
    {
        (double[] A, double[] B)[] open = [([0, 0, 0], [4, 0, 0]), ([4, 0, 0], [4, 0, 3]), ([4, 0, 3], [0, 0, 2])];
        Assert.Null(Read(Frame(3524, 4041, HelperPayload([open])))!.OutlineCount);
    }

    [Fact]
    public void UnreadableFrameIsNotReportedAsAWallWithoutAHelper()
    {
        byte[] payload = HelperPayload(true, [4]);
        Assert.Null(Read(Frame(3524, 4041, payload[..^1])));
        Assert.Null(Read(Frame(3524, 4041, [.. payload, 0])));
        byte[] bytes = Frame(3524, 4041, payload);
        bytes[^1] ^= 1;
        Assert.Null(Read(bytes));
    }

    [Fact]
    public void LoopPointerOfAnotherClassIsRejected()
    {
        byte[] payload = HelperPayload(true, [4]);
        // The first pointer of m_pCurveLoops follows m_sketchId (4), m_complete (1) and the count (4).
        BitConverter.GetBytes((ushort)1736).CopyTo(payload, 4 + 1 + 4 + 4);
        Assert.Null(Read(Frame(3524, 4041, payload)));
    }

    private static TfBlockDeserializer.OwnWallHelperInput? Read(byte[] bytes)
        => TfBlockDeserializer.ExtractOwnWallHelperInput(bytes, 0, BitConverter.ToUInt32(bytes, 8), BitConverter.ToUInt16(bytes, 12));

    /// <summary>ExtrusionHelper.m_sketchId, m_complete, ElementExtrusionHelper.m_pCurveLoops, then (queue order) the
    /// CurveLoop objects (m_open, m_curves) and the GLine objects of all loops.</summary>
    private static byte[] HelperPayload(bool complete, int[] curvesPerLoop) =>
        HelperPayload(complete, curvesPerLoop, w => { foreach (int count in curvesPerLoop) w.Write(new byte[80 * count]); });

    /// <summary>The same with the lines of the loops: GInfo (16 bytes), the end parameters, the origin and the direction.</summary>
    private static byte[] HelperPayload((double[] A, double[] B)[][] loops) => HelperPayload(true, loops.Select(loop => loop.Length).ToArray(), w =>
    {
        foreach (var (a, b) in loops.SelectMany(loop => loop))
        {
            double[] delta = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
            double length = Math.Sqrt(delta.Sum(value => value * value));
            w.Write(new byte[16]);
            foreach (double value in new[] { 0, length }.Concat(a).Concat(delta.Select(value => value / length))) w.Write(value);
        }
    });

    private static byte[] HelperPayload(bool complete, int[] curvesPerLoop, Action<BinaryWriter> writeCurves) => Bytes(w =>
    {
        uint handle = 100;
        w.Write(-1);
        w.Write(complete);
        w.Write((uint)curvesPerLoop.Length);
        foreach (int _ in curvesPerLoop) { w.Write(handle++); w.Write((ushort)938); }
        foreach (int count in curvesPerLoop)
        {
            w.Write(false);
            w.Write((uint)count);
            for (int i = 0; i < count; i++) { w.Write(handle++); w.Write((ushort)1736); }
        }
        writeCurves(w);
    });

    /// <summary>A wall root whose complete owned FIFO holds one object of class <paramref name="firstClass"/> with the payload.</summary>
    private static byte[] Frame(ushort root, ushort firstClass, byte[] payload)
    {
        var (original, offsets) = WallGeometryPhaseTests.Block(root,
            geometryTablePointer: Bytes(w => { w.Write(uint.MaxValue); w.Write(firstClass); }));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(original.AsSpan(0, offsets["list-end"]));
        writer.Write(payload);
        writer.Write(0u);
        byte[] bytes = stream.ToArray();
        uint size = (uint)bytes.Length - 16;
        BitConverter.GetBytes(size).CopyTo(bytes, 8);
        BitConverter.GetBytes(size).CopyTo(bytes, bytes.Length - 4);
        return bytes;
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }
}
