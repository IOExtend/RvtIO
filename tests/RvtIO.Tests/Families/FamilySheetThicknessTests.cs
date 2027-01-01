using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The thickness of a bent sheet: a locked dimension across two parallel sides of a profile that lean, which no angle
/// holds. The sketch is the <see cref="FamilyModelBuilderTests.SlopedTrapezoid"/> without its angle, whose right side runs from
/// (1.5, -0.5) to (1, 0.5) and is placed by the width and the depth; its left side leans the same way, a foot and more away, and
/// only the depth places the ends of it along the other axis. Lengths are in feet.</summary>
public class FamilySheetThicknessTests
{
    internal const long Width = 100, Height = 101, Depth = 102;
    private static readonly double Root5 = Math.Sqrt(5);

    // From the line y = -2x to the line y = -2x + 2.5, over the root of 5.
    private static readonly double Thickness = 2.5 / Root5;

    internal static FamilyRecords Sheet(long segmentFlag = FamilyRules.LockedSegmentFlag, double? value = null, double lean = 0,
        long parameter = -1)
    {
        var records = FamilyModelBuilderTests.SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, length: true).Without(33);
        records = records with { AngularDimensions = [], Referrers = [.. records.Referrers.Where(referrer => referrer.ClassName != "AngularDim")] };
        records = records.WithLine(44, line => line with { Start = [-0.25, 0.5, 0], End = [0.25 + lean, -0.5, 0] })
            .WithLine(43, line => line with { End = [-0.25, 0.5, 0] })
            .WithLine(41, line => line with { Start = [0.25 + lean, -0.5, 0] });
        return records.Add(SyntheticFamily.Linear(39, 0, 12, [(42, 0, -1), (44, 0, -1)], [segmentFlag], [parameter],
                [value ?? Thickness]) with { Axis = [-2 / Root5, -1 / Root5, 0] })
            .Add(new FamilyReferrer(39, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42))
            .Add(new FamilyReferrer(39, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 44));
    }

    private static List<(double X, double Y)> Corners(FamilyRecords records, double width, double depth)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = width, [Height] = 2, [Depth] = depth });
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        return [.. Assert.Single(model!.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 7), Math.Round(solution.Positions[v.Y], 7)))];
    }

    // The left side stays the same distance from the right one, along the normal of both: across the sketch that is further the
    // more they lean.
    [Theory]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(3, 2)]
    public void ALockedThicknessAcrossTwoLeaningSidesPlacesTheOneNothingElseHolds(double width, double depth)
    {
        var corners = Corners(Sheet(), width, depth);
        var (front, frontLeft, back, backLeft) = (corners[1], corners[0], corners[2], corners[3]);
        double slope = (back.X - front.X) / depth, apart = Thickness * Math.Sqrt(1 + slope * slope);
        Assert.Equal(width / 2, front.X, 6);
        Assert.Equal(front.X - apart, frontLeft.X, 6);
        Assert.Equal(back.X - apart, backLeft.X, 6);
    }

    [Theory]
    [InlineData(false, 0, -1)]
    [InlineData(true, 0.25, -1)]
    [InlineData(true, 0, Depth)]
    public void OnlyALockedUnlabelledDistanceOfParallelSidesIsAThickness(bool locked, double lean, long parameter)
    {
        var records = Sheet(locked ? FamilyRules.LockedSegmentFlag : FamilyRules.UnlockedSegmentFlag, lean: lean, parameter: parameter);
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model is null || model.Parallels.Count == 0, refusal?.Detail);
    }

    // A dimension across the sides that is not square to them, or out of the plane of the sketch, is no thickness; nor is one
    // between sides whose slope an angle holds.
    [Theory]
    [InlineData(-2, -1.1, 0)]
    [InlineData(-2, -1, 0.5)]
    public void ADimensionThatIsNotAcrossTheSidesIsNoThickness(double x, double y, double z)
    {
        var records = Sheet();
        double size = Math.Sqrt(x * x + y * y + z * z);
        records = records with { Dimensions = [.. records.Dimensions.Select(d => d.Id == 39 ? d with { Axis = [x / size, y / size, z / size] } : d)] };
        var (model, _) = FamilyModelBuilder.Build(records);
        Assert.True(model is null || model.Parallels.Count == 0);
    }

    [Fact]
    public void ASideThatAnAngleHoldsHasNoThickness()
    {
        var records = Sheet() with
        {
            AngularDimensions = [new(37, [new(42, 0, -1), new(5, 0, -1)], -1, Math.Atan(2), 12, FamilyRules.LockedSegmentFlag, false)],
        };
        var (model, _) = FamilyModelBuilder.Build(records.Add(new FamilyReferrer(37, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42)));
        Assert.True(model is null || model.Parallels.Count == 0);
    }

    // The file has another distance between the two than the dimension says: nothing tells what it holds.
    [Fact]
    public void AThicknessThatIsNotTheDistanceAsDrawnIsNotRead()
    {
        var (model, _) = FamilyModelBuilder.Build(Sheet(value: 2 / Root5));
        Assert.True(model is null || model.Parallels.Count == 0);
    }

    // Both sides held where they are: neither is known to be the one that follows the other.
    [Fact]
    public void AThicknessOfTwoHeldSidesIsRefused()
    {
        var records = Sheet();
        records = records with { Planes = [.. records.Planes, new(9, "RefPlane", 12, [0.25, 0, 0], [1, 0, 0]),
            new(10, "RefPlane", 12, [-0.25, 0, 0], [1, 0, 0])] };
        records = records.Add(SyntheticFamily.Alignment(80, 0, (10, 0, -1), (44, 0, 0)))
            .Add(SyntheticFamily.Alignment(81, 0, (9, 0, -1), (44, 0, 1)));
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(model);
        Assert.Contains("slanted dimension 39", refusal!.Detail);
    }
}
