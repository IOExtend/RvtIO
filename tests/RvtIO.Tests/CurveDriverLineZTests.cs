using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class CurveDriverLineZTests
{
    private static Dictionary<string, double> Line(double originZ, double directionZ, double start, double end) => new()
    {
        ["87:m_pCrv.origin@2"] = originZ,
        ["87:m_pCrv.dirVec@2"] = directionZ,
        ["87:m_pCrv.endParams@0"] = start,
        ["87:m_pCrv.endParams@1"] = end,
    };

    [Theory]
    [InlineData(10, 0.6, 0, 5, 10d, 13d)]
    // An unset end (1e30) is no position, whether or not the line is horizontal. The other end keeps its own.
    [InlineData(10, 0.6, 0, 1e30, 10d, null)]
    [InlineData(10, 0.0, 0, 1e30, 10d, null)]
    [InlineData(10, 0.6, -1e30, 5, null, 13d)]
    // Without the origin or the direction neither end has a position.
    [InlineData(1e30, 0.6, 0, 5, null, null)]
    [InlineData(10, 1e30, 0, 5, null, null)]
    public void UnsetValueGivesNoEndPosition(double originZ, double directionZ, double start, double end, double? startZ, double? endZ)
    {
        var element = new Element { CurveDriverEndZ = ElementBuilder.CurveDriverEndZ(Line(originZ, directionZ, start, end)) };

        Assert.Equal(startZ, element.CurveDriverEndZ.StartZ);
        Assert.Equal(endZ, element.CurveDriverEndZ.EndZ);
        // The whole line needs both ends.
        Assert.Equal(startZ != null && endZ != null, element.CurveDriverLineZ != null);
    }
}
