using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class CurveDriverLineZTests
{
    private static Dictionary<string, double> Line(double directionZ, double start, double end) => new()
    {
        ["87:m_pCrv.origin@2"] = 10,
        ["87:m_pCrv.dirVec@2"] = directionZ,
        ["87:m_pCrv.endParams@0"] = start,
        ["87:m_pCrv.endParams@1"] = end,
    };

    [Theory]
    [InlineData(0.6, 0, 5, true)]
    // An unset end (1e30) is no position, whether or not the line is horizontal.
    [InlineData(0.6, 0, 1e30, false)]
    [InlineData(0.0, 0, 1e30, false)]
    [InlineData(0.6, -1e30, 5, false)]
    public void UnsetParameterGivesNoDriveLine(double directionZ, double start, double end, bool valid)
    {
        bool found = ElementBuilder.TryCurveDriverLineZ(Line(directionZ, start, end), out var z);

        Assert.Equal(valid, found);
        if (valid)
        {
            Assert.Equal(10 + directionZ * start, z.StartZ, 9);
            Assert.Equal(10 + directionZ * end, z.EndZ, 9);
        }
    }
}
