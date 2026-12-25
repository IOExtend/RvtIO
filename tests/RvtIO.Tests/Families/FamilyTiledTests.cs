using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The stored faces that stand for one flat facet of a sweep (<see cref="FamilySweepBuilder.Tiled"/>): the strips the file
/// cuts a facet into at a mitre. They stand for it only where they tile it: no gap, no overlap, nothing of another face.</summary>
public class FamilyTiledTests
{
    // The facet is the rectangle 2 by 1 in the plane z = 0.
    private static GeoFace Facet => Piece(0, 2, 0, 1);

    private static GeoFace Piece(double x0, double x1, double y0, double y1, bool turned = false, double z = 0)
    {
        List<double[]> ring = [[x0, y0, z], [x1, y0, z], [x1, y1, z], [x0, y1, z]];
        if (turned) ring.Reverse();
        return new GeoFace(ring[0], [0, 0, turned ? -1 : 1]) { OuterVertices = ring };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void StripsThatMeetAlongTheirEdgesTileTheFacet(bool secondTurned, bool swapped)
    {
        var rest = new List<GeoFace> { Piece(0, 1, 0, 1), Piece(1, 2, 0, 1, secondTurned) };
        if (swapped) rest.Reverse();

        Assert.Equal([0, 1], FamilySweepBuilder.Tiled(Facet, rest));
    }

    [Fact]
    public void ThreeStripsTileTheFacet() =>
        Assert.Equal([0, 1, 2], FamilySweepBuilder.Tiled(Facet, [Piece(0, 0.5, 0, 1), Piece(0.5, 1.5, 0, 1), Piece(1.5, 2, 0, 1)]));

    // The same strip twice has every edge in a pair and as much area as the facet, and half of the facet is bare.
    [Fact]
    public void AStripStoredTwiceDoesNotTileTheFacet() =>
        Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 1, 0, 1), Piece(0, 1, 0, 1)]));

    [Fact]
    public void StripsThatOverlapDoNotTileTheFacet() =>
        Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 1.5, 0, 1), Piece(0.5, 1, 0, 1)]));

    [Fact]
    public void StripsThatLeaveAGapDoNotTileTheFacet() =>
        Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 0.8, 0, 1), Piece(1.2, 2, 0, 1)]));

    [Fact]
    public void AStripAloneIsNoTiling() => Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 2, 0, 1)]));

    // A face on another plane, or outside the facet, is no strip of it; one in the plane and inside it that the strips need not be
    // makes the sum of the areas too large.
    [Fact]
    public void AFaceOfAnotherPlaneOrOutsideTheFacetIsNoStrip()
    {
        Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 1, 0, 1), Piece(1, 2, 0, 1, z: 0.001)]));
        Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 1, 0, 1), Piece(1, 3, 0, 1)]));
        Assert.Null(FamilySweepBuilder.Tiled(Facet, [Piece(0, 1, 0, 1), Piece(1, 2, 0, 1), Piece(0.5, 1.5, 0.2, 0.4)]));
    }
}
