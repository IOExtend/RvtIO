using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class SketchCurveScanTests
{
    [Fact]
    public void UnalignedLineAfterInvalidHeaderRespectsBlockEnd()
    {
        byte[] data = new byte[160];
        BitConverter.GetBytes(9).CopyTo(data, 3); // Unsupported curve tag.
        BitConverter.GetBytes(0x01080004u).CopyTo(data, 15);
        const int line = 39;
        BitConverter.GetBytes(41).CopyTo(data, line + 8);
        BitConverter.GetBytes(0x01080004u).CopyTo(data, line + 12);
        BitConverter.GetBytes(3.0).CopyTo(data, line + 24); // End parameter.
        BitConverter.GetBytes(1.0).CopyTo(data, line + 56); // X direction.
        var curves = new Dictionary<uint, LocationCurve>();
        var styles = new Dictionary<uint, int>();
        BlockParser.ExtractSketchCurve(data, 3, line + 79, 123, curves, styles);
        Assert.Empty(curves);
        Assert.Empty(styles);
        BlockParser.ExtractSketchCurve(data, 3, line + 80, 123, curves, styles);
        Assert.Equal(3.0, curves[123].Length);
        Assert.Equal(41, styles[123]);
    }

    // A block that holds one straight curve of the given unit direction, from 0 to 3 along it.
    private static byte[] LineRunning(double x, double y, double z)
    {
        byte[] data = new byte[160];
        const int line = 39;
        BitConverter.GetBytes(41).CopyTo(data, line + 8);
        BitConverter.GetBytes(0x01080004u).CopyTo(data, line + 12);
        BitConverter.GetBytes(3.0).CopyTo(data, line + 24);
        BitConverter.GetBytes(x).CopyTo(data, line + 56);
        BitConverter.GetBytes(y).CopyTo(data, line + 64);
        BitConverter.GetBytes(z).CopyTo(data, line + 72);
        return data;
    }

    private static LocationCurve Read(byte[] data, uint id, DirectionVector.Pool? directions)
    {
        var curves = new Dictionary<uint, LocationCurve>();
        BlockParser.ExtractSketchCurve(data, 39, 39 + 80, id, curves, new Dictionary<uint, int>(), directions);
        return curves[id];
    }

    [Fact]
    public void CurvesThatRunTheSameWayShareTheirDirectionWhenThereIsAPool()
    {
        var pool = new DirectionVector.Pool();

        var first = Read(LineRunning(1, 0, 0), 1, pool);
        var same = Read(LineRunning(1, 0, 0), 2, pool);
        var other = Read(LineRunning(0, 1, 0), 3, pool);
        var alone = Read(LineRunning(1, 0, 0), 4, null);
        var aloneToo = Read(LineRunning(1, 0, 0), 5, null);

        Assert.Equal(new[] { 1.0, 0, 0 }, first.Direction);
        Assert.Same(first.Direction, same.Direction);
        Assert.NotSame(first.Direction, other.Direction);
        Assert.Equal(new[] { 0.0, 1, 0 }, other.Direction);
        Assert.Equal(first.Direction, alone.Direction);
        Assert.NotSame(alone.Direction, aloneToo.Direction);
        Assert.NotSame(first.StartPoint, same.StartPoint);
    }
}
