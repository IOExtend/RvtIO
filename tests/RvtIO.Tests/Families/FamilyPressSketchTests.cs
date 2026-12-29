using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Which lines of the sketch of a reference line the sketch places by itself: a corner two planes cross, a direction a
/// label or a lock gives from a plane or a line that has one, and a length the file holds.</summary>
public class FamilyPressSketchTests
{
    private const int Sketch = 80, Ray = 1, Marker = 2, PlaneX = 11, PlaneZ = 12, Label = 30;
    private static readonly double[] SketchNormal = [0, 1, 0];

    private static double[]? Standing(int plane) => plane switch { PlaneX => [1, 0, 0], PlaneZ => [0, 0, 1], _ => null };

    private static FamilyAngularDimension Turn(int id, int first, int second, long parameter, long flags = FamilyRules.UnlockedSegmentFlag) =>
        new(id, [new(first, 0, -1), new(second, 0, -1)], parameter, 0.6, 12, flags, false);

    // A line from the crossing of two planes, leaning by a label from one of them, with a length, and a marker from its end
    // that is square to it, with a length of its own.
    private static FamilyRecords Records(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        double sine = Math.Sin(0.6), cosine = Math.Cos(0.6);
        var records = SyntheticFamily.Leaf() with
        {
            Lines =
            [
                new(Ray, Sketch, true, [0, 0, 0], [sine, 0, cosine]),
                new(Marker, Sketch, true, [sine, 0, cosine], [sine + 0.2 * cosine, 0, cosine - 0.2 * sine]),
            ],
            Joints = [new(Ray, 1, Marker, 0)],
            Dimensions =
            [
                SyntheticFamily.Alignment(100, 0, (PlaneX, 0, -1), (Ray, 0, 0)),
                SyntheticFamily.Alignment(101, 2, (PlaneZ, 0, -1), (Ray, 0, 0)),
                SyntheticFamily.Linear(102, 0, 12, [(Ray, 0, 0), (Ray, 0, 1)], [FamilyRules.UnlockedSegmentFlag], [Label], [1]) with { Axis = [sine, 0, cosine] },
            ],
            AngularDimensions =
            [
                Turn(103, Ray, PlaneX, Label),
                Turn(104, Marker, Ray, -1, FamilyRules.LockedSegmentFlag),
            ],
            Constraints = [new(Sketch, "VarSketchDistConstrObj", Marker, null, null, 0.2)],
        };
        return change == null ? records : change(records);
    }

    private static HashSet<int> Placed(FamilyRecords records, Func<int, double[]?>? standing = null) =>
        FamilyPressSketch.PlacedLines(records.Lines, SketchNormal, records, records.AngularDimensions!, standing ?? Standing);

    [Fact]
    public void ALineFromTheCrossingOfTwoPlanesWithADirectionAndALengthIsPlacedWithTheLineSquareToItsEnd() =>
        Assert.Equal([Ray, Marker], Placed(Records()).Order());

    [Fact]
    public void WithoutALengthNoLineIsPlaced()
    {
        // The length of the ray; then the marker has no start either.
        Assert.Empty(Placed(Records(r => r with { Dimensions = [.. r.Dimensions.Where(d => d.Id != 102)] })));
        // The length of the marker: the ray stays placed.
        Assert.Equal([Ray], Placed(Records(r => r with { Constraints = [] })));
    }

    [Fact]
    public void WithoutADirectionTheLineIsNotPlaced()
    {
        // An angle that nothing holds (no label, no lock) leaves the line turning about the corner.
        Assert.Empty(Placed(Records(r => r with { AngularDimensions = [Turn(103, Ray, PlaneX, -1), .. r.AngularDimensions!.Skip(1)] })));
        // A driven angle only shows.
        Assert.Empty(Placed(Records(r => r with { AngularDimensions = [r.AngularDimensions![0] with { Driven = true }, .. r.AngularDimensions.Skip(1)] })));
    }

    [Fact]
    public void ACornerOnOnePlaneOrOnPlanesThatDoNotStandOrAreParallelIsNotPlaced()
    {
        Assert.Empty(Placed(Records(r => r with { Dimensions = [.. r.Dimensions.Where(d => d.Id != 101)] })));
        Assert.Empty(Placed(Records(), plane => plane == PlaneX ? Standing(plane) : null));
        // Two planes of one normal cross nowhere.
        Assert.Empty(Placed(Records(), plane => plane is PlaneX or PlaneZ ? [1, 0, 0] : null));
        // An alignment that is not locked, or has a gap, holds nothing.
        Assert.Empty(Placed(Records(r => r with { Dimensions = [r.Dimensions[0] with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] }, .. r.Dimensions.Skip(1)] })));
        Assert.Empty(Placed(Records(r => r with { Dimensions = [r.Dimensions[0] with { SegmentValues = [0.1] }, .. r.Dimensions.Skip(1)] })));
    }

    [Fact]
    public void ALengthThatRunsAcrossTheLineOrIsOnlyShownOrDrivenIsNotOne()
    {
        Assert.Empty(Placed(Records(r => r with { Dimensions = [.. r.Dimensions.Take(2), r.Dimensions[2] with { Axis = [1, 0, 0] }] })));
        Assert.Empty(Placed(Records(r => r with { Dimensions = [.. r.Dimensions.Take(2), r.Dimensions[2] with { ParameterIds = [-1] }] })));
        Assert.Empty(Placed(Records(r => r with { Dimensions = [.. r.Dimensions.Take(2), r.Dimensions[2] with { DrivenSegments = new HashSet<int> { 0 } }] })));
    }
}
