using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The numbering of the vertices of a shell: the faces of a closed box share its corners only when the copies of a
/// corner, which may differ by the vertex tolerance, get one number, wherever the corner lies in the grid of tolerance cells.</summary>
public class SolidQuantitiesVertexTests
{
    private static GeoFace Face(params double[][] corners) => new() { OuterVertices = [.. corners], PlaneSurface = true };

    /// <summary>A closed solid of six faces: the box from (x, y, z) to (x + a, y + b, z + c), the corners of each face given by
    /// <paramref name="corner"/> so that a test can move every copy of a corner on its own.</summary>
    private static GeometryData Box(double x, double y, double z, double a, double b, double c, Func<double[], double[]>? corner = null)
    {
        corner ??= p => p;
        double[] Corner(double dx, double dy, double dz) => corner([x + dx * a, y + dy * b, z + dz * c]);
        var geometry = new GeometryData();
        geometry.Faces.AddRange([
            Face(Corner(0, 0, 0), Corner(0, 1, 0), Corner(1, 1, 0), Corner(1, 0, 0)),
            Face(Corner(0, 0, 1), Corner(1, 0, 1), Corner(1, 1, 1), Corner(0, 1, 1)),
            Face(Corner(0, 0, 0), Corner(1, 0, 0), Corner(1, 0, 1), Corner(0, 0, 1)),
            Face(Corner(0, 1, 0), Corner(0, 1, 1), Corner(1, 1, 1), Corner(1, 1, 0)),
            Face(Corner(0, 0, 0), Corner(0, 0, 1), Corner(0, 1, 1), Corner(0, 1, 0)),
            Face(Corner(1, 0, 0), Corner(1, 1, 0), Corner(1, 1, 1), Corner(1, 0, 1)),
        ]);
        geometry.BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        return geometry;
    }

    /// <summary>A coordinate beyond 9.2e12 gives a cell index beyond the range of a long, so the index sticks to one end of it, or
    /// wraps around when a neighbouring cell is taken; a corner found again there has to find its own cell.</summary>
    [Theory]
    [InlineData(-1e13, 0, 0)]
    [InlineData(0, -1e13, 0)]
    [InlineData(0, 0, -1e13)]
    [InlineData(-1e13, -1e13, -1e13)]
    [InlineData(1e13, 0, 0)]
    [InlineData(0, 1e13, 0)]
    [InlineData(0, 0, 1e13)]
    [InlineData(1e13, 1e13, 1e13)]
    [InlineData(-1e13, 1e13, -1e13)]
    public void ABoxAtTheEndOfTheCellIndex_IsOneClosedShell(double x, double y, double z)
    {
        // The shell is closed only when every corner is the same vertex in the three faces that meet there. The volume is not
        // checked: at these coordinates its terms cancel to a value of no use.
        Assert.NotNull(SolidQuantities.OfSingleClosedShell(Box(x, y, z, 2, 3, 6)));
    }

    /// <summary>The three copies of a corner differ by up to 8e-7 in each coordinate, so they lie in different cells and, near
    /// the cell edges the grid has, in different blocks of cells.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void ABoxWhoseCornersAreSplitWithinTheTolerance_IsOneClosedShell(int seed)
    {
        var random = new Random(seed);
        for (int round = 0; round < 200; round++)
        {
            // an origin on a cell edge, or next to one, or in the middle of a cell, on either side of zero
            double Edge() => random.Next(-5, 6) * 1e-6 + (random.Next(3) switch { 0 => 0, 1 => 1e-13, _ => -1e-13 });
            double Origin() => random.Next(4) == 0 ? (random.NextDouble() - 0.5) * 100 : Edge();
            double Shift() => (random.NextDouble() - 0.5) * 8e-7;
            var geometry = Box(Origin(), Origin(), Origin(), 2, 3, 6, p => [p[0] + Shift(), p[1] + Shift(), p[2] + Shift()]);

            var shell = SolidQuantities.OfSingleClosedShell(geometry);

            Assert.True(shell != null, $"seed {seed}, round {round}: the corners were not matched");
            Assert.Equal(36, shell.Value.Volume, 3);
        }
    }
}
