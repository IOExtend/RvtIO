using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Stored regions of a painted face: they are drawn only when each point of the face lies in exactly one of them.</summary>
public class FamilyRegionCoverageTests
{
    private const int Wood = 7, Steel = 8;

    private static int Styled(GeoFace face) => FamilyTypeProgramTests.MaterialOf(face);

    private static List<double[]> Box(double x0, double y0, double x1, double y1) => [[x0, y0, 1], [x1, y0, 1], [x1, y1, 1], [x0, y1, 1]];

    // A face from 0 to 4 by 0 to 2, with a hole from 1 to 3 by 0 to 1 when asked for.
    private static GeoFace Face(bool hole, params (int Material, List<double[]> Outer)[] regions) => new([0, 0, 1], [0, 0, 1])
    {
        OuterVertices = Box(0, 0, 4, 2), InnerVertices = hole ? [Box(1, 0, 3, 1)] : null, NestedRenderStyleId = 7,
        SurfaceRegions = [.. regions.Select(region => new SurfaceMaterialRegion(region.Material, region.Outer, []))],
    };

    // Two regions that split the face in place: each point of it is in one of them.
    [Fact]
    public void APartitionOfAFaceIsDrawnAsItsRegions()
    {
        var faces = FamilyCombine.InRegions([Face(false, (Wood, Box(0, 0, 2, 2)), (Steel, Box(2, 0, 4, 2)))], Styled)!;

        Assert.Equal([Wood, Steel], faces.Select(Styled));
    }

    // Non-convex regions that partition the face exactly are drawn.
    [Fact]
    public void APartitionWithNonConvexRegionsIsDrawn()
    {
        List<double[]> ell = [[0, 0, 1], [3, 0, 1], [3, 1, 1], [2, 1, 1], [2, 2, 1], [0, 2, 1]];
        List<double[]> rest = [[3, 0, 1], [4, 0, 1], [4, 2, 1], [2, 2, 1], [2, 1, 1], [3, 1, 1]];

        var faces = FamilyCombine.InRegions([Face(false, (Steel, ell), (Wood, rest))], Styled)!;

        Assert.Equal([Steel, Wood], faces.Select(Styled));
    }

    // A partition with a hole in the face: the frame around the hole, in three regions, is drawn.
    [Fact]
    public void APartitionAroundAHoleOfTheFaceIsDrawn()
    {
        var faces = FamilyCombine.InRegions([Face(true, (Steel, Box(0, 0, 1, 2)), (Steel, Box(3, 0, 4, 2)), (Wood, Box(1, 1, 3, 2)))], Styled)!;

        Assert.Equal(3, faces.Count);
    }

    // Twelve strips in a row: a longer partition is still drawn as each strip.
    [Fact]
    public void ALongPartitionIsDrawnAsEachRegion()
    {
        var regions = Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? Steel : Wood, Box(i / 3.0, 0, (i + 1) / 3.0, 2))).ToArray();

        Assert.Equal(12, FamilyCombine.InRegions([Face(false, regions)], Styled)!.Count);
    }

    // Two regions over the left half, each covering it, and none over the right half: the overlap hides the gap in the area sum.
    [Fact]
    public void OverlappingRegionsThatHideAGapAreRefused()
    {
        Assert.Null(FamilyCombine.InRegions([Face(false, (Steel, Box(0, 0, 2, 2)), (Steel, Box(0, 0, 2, 2)))], Styled));
    }

    // Overlap of [0,2] and [1,3] across the full height, with a gap at [3,4]: the area sum is exact, the coverage is not.
    [Fact]
    public void OverlappingRegionsThatLeaveAGapAreRefused()
    {
        Assert.Null(FamilyCombine.InRegions([Face(false, (Wood, Box(0, 0, 2, 2)), (Steel, Box(1, 0, 3, 2)))], Styled));
    }

    // A region that sticks out of the face at the left, and a gap at the right: the outside part hides the gap in the area sum.
    [Fact]
    public void ARegionOutsideTheFaceThatHidesAGapIsRefused()
    {
        Assert.Null(FamilyCombine.InRegions([Face(false, (Steel, Box(-1, 0, 2, 2)), (Steel, Box(2, 0, 4, 1)))], Styled));
    }

    // Around the hole: the left region sticks out of the face, and the right strip is missing. The area sum is exact, the coverage is not.
    [Fact]
    public void ARegionOutsideTheFaceWithAHoleThatHidesAGapIsRefused()
    {
        Assert.Null(FamilyCombine.InRegions([Face(true, (Steel, Box(-1, 0, 1, 2)), (Wood, Box(1, 1, 3, 2)))], Styled));
    }

    // A region across the hole is another outline's region and is left out, so the face's own regions leave a gap and are refused.
    [Fact]
    public void ARegionOverTheHoleIsRefused()
    {
        Assert.Null(FamilyCombine.InRegions([Face(true, (Steel, Box(0, 0, 1, 2)), (Steel, Box(3, 0, 4, 2)), (Wood, Box(1, 0, 3, 2)))], Styled));
    }

    [Fact]
    public void APositiveGapIsNotTreatedAsACompletePartition()
    {
        Assert.Null(FamilyCombine.InRegions([Face(false, (Wood, Box(0, 0, 2, 2)),
            (Steel, Box(2 + Math.ScaleB(1, -22), 0, 4, 2)))], Styled));
    }

    [Fact]
    public void ASlantedPartitionCanMeetAtAPointInsideAnEdge()
    {
        List<double[]> lower = [[0, 0, 1], [4, 0, 1], [4, 2, 1]];
        List<double[]> left = [[0, 0, 1], [2, 1, 1], [0, 2, 1]];
        List<double[]> right = [[2, 1, 1], [4, 2, 1], [0, 2, 1]];
        var faces = FamilyCombine.InRegions([Face(false, (Steel, lower), (Wood, left), (Steel, right))], Styled);
        Assert.NotNull(faces);
        Assert.Equal([Steel, Wood, Steel], faces.Select(Styled));
    }

    [Fact]
    public void ARegionCannotTradeTheAreaOfTheHoleForAnUncoveredStrip()
    {
        var face = Face(false, (Wood, Box(0, 0, 3, 2)), (Steel, Box(3, 0, 4, 1)));
        face.InnerVertices = [Box(1, 0.5, 2, 1.5)];
        Assert.Null(FamilyCombine.InRegions([face], Styled));

        face.SurfaceRegions = [new(Wood, Box(0, 0, 3, 2), face.InnerVertices), new(Steel, Box(3, 0, 4, 2), [])];
        var pieces = FamilyCombine.InRegions([face], Styled);
        Assert.NotNull(pieces);
        Assert.Single(pieces[0].InnerVertices!);
        Assert.Equal([Wood, Steel], pieces.Select(Styled));
    }

    // A face that is not painted is kept whole, whatever its regions are.
    [Fact]
    public void AFaceWithoutPaintIsKeptWhole()
    {
        var face = Face(false, (Wood, Box(0, 0, 2, 2)), (Wood, Box(1, 0, 3, 2)));

        Assert.Same(face, Assert.Single(FamilyCombine.InRegions([face], Styled)!));
    }
}
