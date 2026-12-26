using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A face of the file that is a hair out of its plane is no curved face: a shape the cut draws over it that is not flat
/// (a dish, a ridge) is a difference, however the facets of it meet one another.</summary>
public class FamilyGateOnCurveTests
{
    private const double Mm = 1 / 304.8;

    private static GeoFace Face(params double[][] ring) => new(ring[0], [0, 0, 1]) { OuterVertices = [.. ring] };

    private static double[] P(double x, double y, double z) => [x, y, z];

    private static List<GeoFace> Stored() => [Face(P(0, 0, 0), P(1, 0, 0), P(1, 1, 1e-5), P(0, 1, 0))];

    private static bool Passes(List<GeoFace> built, List<GeoFace> stored) =>
        FamilySavedState.SameCut(built, stored, refaceted: true)
        && FamilySavedState.Farthest(built, stored, seams: true) <= FamilySavedState.CornerSlack
        && FamilySavedState.FarthestBeyond(built, stored) <= FamilySavedState.CornerSlack;

    // The unit square dished across its whole width to the depth given, in 180 strips, its edges on the plane.
    private static List<GeoFace> Dish(double depthMm)
    {
        double depth = depthMm * Mm, half = 0.5, radius = (half * half + depth * depth) / (2 * depth), turn = Math.Asin(half / radius);
        double[] Q(int i, double y) => P(0.5 + radius * Math.Sin(turn * (i / 90.0 - 1)), y, radius - depth - radius * Math.Cos(turn * (i / 90.0 - 1)));
        return [.. Enumerable.Range(0, 180).Select(i => Face(Q(i, 0), Q(i + 1, 0), Q(i + 1, 1), Q(i, 1)))];
    }

    // The unit square folded along the middle line to a ridge of the given turn.
    private static List<GeoFace> Ridge(double degrees)
    {
        double top = 0.5 * Math.Tan(degrees * Math.PI / 180);
        return [Face(P(0, 0, 0), P(0.5, 0, top), P(0.5, 1, top), P(0, 1, 0)), Face(P(0.5, 0, top), P(1, 0, 0), P(1, 1, 0), P(0.5, 1, top))];
    }

    [Fact]
    public void TheControlIsTheSameFace()
    {
        Assert.True(Passes(Stored(), Stored()));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    [InlineData(20)]
    public void ADishThatTakesInAWholeWarpedFaceIsNotLetBe(double depthMm)
    {
        Assert.False(Passes(Dish(depthMm), Stored()));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void AShallowRidgeOverAWarpedFaceIsNotLetBe(double degrees)
    {
        Assert.False(Passes(Ridge(degrees), Stored()));
    }
}
