using RvtIO.Geometry;
using Xunit;

namespace RvtIO.Tests;

public class PlanarBoundaryTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(0.125, false)]
    public void EqualAreaHolesMustBeInTheSamePlace(double shift, bool same)
    {
        List<(double X, double Y)> outline = [(0, 0), (3, 0), (3, 3), (0, 3)];
        List<(double X, double Y)> hole = [(1, 1), (2, 1), (2, 2), (1, 2)];
        var otherHole = hole.Select(p => (p.X + shift, p.Y)).Reverse().ToList();

        Assert.Equal(same, PlanarBoundary.Cancels([(outline, 1), (hole, -1), (outline, -1), (otherHole, 1)], 1e-6));
    }
}
