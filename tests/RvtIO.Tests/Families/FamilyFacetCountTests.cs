using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The facets of a face tag are counted by their planes: a flat facet that other geometry cuts through is stored as
/// several faces in one plane and counts once, and nothing that is a facet of its own is merged.</summary>
public class FamilyFacetCountTests
{
    // A square on the plane with the unit normal, its first corner at the origin of the plane, shifted along the plane by (u, v).
    private static GeoFace Face(int tag, double[] normal, double offset, double u = 0, double v = 0)
    {
        double[] axis = Math.Abs(normal[2]) < 0.5 ? [0, 0, 1] : [1, 0, 0];
        double[] across = [normal[1] * axis[2] - normal[2] * axis[1], normal[2] * axis[0] - normal[0] * axis[2], normal[0] * axis[1] - normal[1] * axis[0]];
        double[] Corner(double a, double b) =>
            [normal[0] * offset + axis[0] * (u + a) + across[0] * (v + b), normal[1] * offset + axis[1] * (u + a) + across[1] * (v + b),
                normal[2] * offset + axis[2] * (u + a) + across[2] * (v + b)];
        return new GeoFace(Corner(0, 0), normal) { GInfoTag = tag, OuterVertices = [Corner(0, 0), Corner(1, 0), Corner(1, 1), Corner(0, 1)] };
    }

    private static int Count(int tag, params GeoFace[] faces) => FamilyRelationReader.FacetCounts(faces)[tag];

    [Fact]
    public void AFlatFacetStoredAsPiecesInOnePlaneCountsOnce() =>
        Assert.Equal(1, Count(7, Face(7, [0, 1, 0], 3), Face(7, [0, 1, 0], 3, u: 1), Face(7, [0, 1, 0], 3, u: 5)));

    [Fact]
    public void FacetsTurnedFromEachOtherAreEachOne()
    {
        double c = Math.Cos(0.01), s = Math.Sin(0.01);
        Assert.Equal(2, Count(1, Face(1, [0, 1, 0], 3), Face(1, [s, c, 0], 3)));
    }

    [Fact]
    public void ParallelFacetsAtOtherOffsetsAreEachOne() =>
        Assert.Equal(2, Count(1, Face(1, [0, 1, 0], 3), Face(1, [0, 1, 0], 3.001)));

    [Fact]
    public void FacetsNearTheToleranceBoundaryAreCountedIndependentlyOfFaceOrder()
    {
        var low = Face(1, [0, 0, 1], 0);
        var middle = Face(1, [0, 0, 1], 0.75e-6);
        var high = Face(1, [0, 0, 1], 1.5e-6);

        Assert.Equal(2, Count(1, low, high, middle));
        Assert.Equal(2, Count(1, middle, low, high));
        Assert.Equal(2, Count(1, high, middle, low));
    }

    [Fact]
    public void FacetsFacingOppositeWaysInOnePlaceAreEachOne() =>
        Assert.Equal(2, Count(1, Face(1, [0, 1, 0], 3), Face(1, [0, -1, 0], -3)));

    [Fact]
    public void TheSamePlaneUnderTwoTagsCountsOncePerTag()
    {
        var counts = FamilyRelationReader.FacetCounts([Face(1, [0, 1, 0], 3), Face(2, [0, 1, 0], 3), Face(2, [0, 1, 0], 3, u: 4)]);
        Assert.Equal(1, counts[1]);
        Assert.Equal(1, counts[2]);
    }

    [Fact]
    public void AFaceWithoutAUsableNormalCountsForItself()
    {
        var unplaced = new GeoFace([0, 0, 0], [double.NaN, 0, 1]) { GInfoTag = 1, OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]] };
        var other = new GeoFace([0, 0, 0], [double.NaN, 0, 1]) { GInfoTag = 1, OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]] };
        Assert.Equal(2, Count(1, unplaced, other));
    }

    [Theory]
    [InlineData("long normal")]
    [InlineData("no corners")]
    [InlineData("corner off the plane")]
    [InlineData("short corner")]
    [InlineData("huge offset")]
    public void AFaceThatIsNotFlatOnItsPlaneCountsForItself(string kind)
    {
        GeoFace Odd() => kind switch
        {
            "long normal" => new GeoFace([0, 0, 0], [0, 2, 0]) { GInfoTag = 1, OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 0, 1]] },
            "no corners" => new GeoFace([0, 0, 0], [0, 1, 0]) { GInfoTag = 1, OuterVertices = [] },
            "corner off the plane" => new GeoFace([0, 0, 0], [0, 1, 0]) { GInfoTag = 1, OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 0.1, 1]] },
            "short corner" => new GeoFace([0, 0, 0], [0, 1, 0]) { GInfoTag = 1, OuterVertices = [[0, 0, 0], [1, 0], [1, 0, 1]] },
            _ => new GeoFace([0, 0, 0], [0, 1, 0]) { GInfoTag = 1, OuterVertices = [[0, 1e12, 0], [1, 1e12, 0], [1, 1e12, 1]] },
        };
        Assert.Equal(2, Count(1, Odd(), Odd()));
    }

    private static ExactSurface Cylinder(double radius) =>
        ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], radius)!;

    // The facet of a round side is a flat polygon of its exact surface: the pieces of one facet lie on that one surface.
    [Fact]
    public void PiecesOfAFacetOfOneSurfaceCountOnce()
    {
        var one = Face(1, [0, 1, 0], 3);
        one.Surface = Cylinder(1);
        var two = Face(1, [0, 1, 0], 3, u: 4);
        two.Surface = Cylinder(1);
        Assert.Equal(1, Count(1, one, two));
    }

    [Fact]
    public void FacetsOfOtherSurfacesOrOfNoneAreEachOne()
    {
        var round = Face(1, [0, 1, 0], 3);
        round.Surface = Cylinder(1);
        var wider = Face(1, [0, 1, 0], 3, u: 4);
        wider.Surface = Cylinder(2);
        Assert.Equal(3, Count(1, round, wider, Face(1, [0, 1, 0], 3, u: 8)));
    }

    // Planes are told by cell, so a tag with many faces costs no more than one with few: faces on one plane (cut into pieces) and on
    // as many planes (the facets of a fine circle) are each counted in a moment.
    [Fact]
    public void ATagOfThousandsOfFacesIsCountedFast()
    {
        var pieces = Enumerable.Range(0, 40000).Select(i => Face(1, [0, 1, 0], 3, u: i)).ToArray();
        var facets = Enumerable.Range(0, 40000).Select(i => Face(2, [Math.Sin(i * 1e-4), Math.Cos(i * 1e-4), 0], 3)).ToArray();
        var surfaces = Enumerable.Range(0, 40000).Select(i =>
        {
            var face = Face(3, [0, 0, 1], 0, u: i);
            face.Surface = ExactSurface.Cylinder([i, 0, -Math.Sqrt(0.75)], [1, 0, 0], [0, 0, -1], [0, 1, 0], 1);
            return face;
        }).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var counts = FamilyRelationReader.FacetCounts([.. pieces, .. facets, .. surfaces]);
        Assert.Equal(1, counts[1]);
        Assert.Equal(40000, counts[2]);
        Assert.Equal(40000, counts[3]);
        // Wide on purpose: a shared runner collecting coverage is many times slower, and only a runaway search must fail.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"took {watch.Elapsed}");
    }
}
