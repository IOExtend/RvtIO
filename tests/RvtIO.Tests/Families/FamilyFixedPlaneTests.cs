using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A reference plane across no axis, held by a locked, unlabelled angle to a plane that stays, is a place of its own: a
/// slanted dimension measured from it reads, and a side measured to across its direction is held parallel to it. The sketch
/// is the trapezoid whose right side runs from (1.5, -0.5) up to the back along the plane. Lengths are in feet.</summary>
public class FamilyFixedPlaneTests
{
    private const long Width = 100, Height = 101, Depth = 102, Distance = 104, Label = 105;
    private const int Slanted = 70, Angle = 71, Other = 72;

    // The plane runs through the origin; its normal turns 0.7 radians from the right plane's, so the side across it leans.
    private static readonly double[] Normal = [Math.Cos(0.7), Math.Sin(0.7), 0];

    /// <summary>The trapezoid whose right side leans along the plane, with no length to its upper end: only the plane holds it. The
    /// side is measured to from the plane, across its direction, and the angle of the plane to the centre plane 4 is
    /// <paramref name="angle"/> (locked and unlabelled as given).</summary>
    private static FamilyRecords Held(long parameter = -1, long segmentFlags = FamilyRules.LockedSegmentFlag, double? value = null,
        int to = 4, bool otherAngle = false, bool endToo = false)
    {
        var records = FamilyModelBuilderTests.Trapezoid(1.5 - Math.Tan(0.7)).Without(36).Without(23).Add(SyntheticFamily.Linear(23, 1, 8, [(5, 0, -1), (6, 0, -1)], [0], [Depth], [1]));
        var dimension = SyntheticFamily.Linear(39, 0, 12, [(Slanted, 0, -1), (42, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [Distance],
            [Normal[0] * 1.5 - Normal[1] * 0.5]) with { Axis = Normal, RefPoints = [[0, 0, 0], [1.5, -0.5, 0]] };
        // The upper end measured from the plane as well: with the side's own slope the two lengths are one relation, which only
        // the very numbers of the dimension (not a ratio of them) leave no pivot of rounding of.
        double[] end = [1.5 - Math.Tan(0.7), 0.5, 0];
        var endDimension = SyntheticFamily.Linear(38, 0, 12, [(Slanted, 0, -1), (42, 0, 1)], [FamilyRules.UnlockedSegmentFlag], [Distance],
            [Normal[0] * end[0] + Normal[1] * end[1]]) with { Axis = Normal, RefPoints = [[0, 0, 0], end] };
        List<FamilyAngularDimension> angles =
            [new(Angle, [new(Slanted, 0, -1), new(to, 0, -1)], parameter, value ?? Math.Acos(Normal[1]), 12, segmentFlags, false)];
        if (otherAngle)
            angles.Add(new(Other, [new(Slanted, 0, -1), new(1, 0, -1)], Label, Math.Acos(Normal[0]), 12, FamilyRules.UnlockedSegmentFlag, false));
        return records with
        {
            Planes = [.. records.Planes, new(Slanted, "RefPlane", 12, [0, 0, 0], Normal)],
            Dimensions = [.. records.Dimensions, dimension, .. endToo ? new[] { endDimension } : []],
            AngularDimensions = angles,
            Referrers =
            [
                .. records.Referrers, new(39, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42),
                .. endToo ? new[] { new FamilyReferrer(38, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42) } : [],
                .. angles.Select(angle => new FamilyReferrer(angle.Id, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Slanted)),
            ],
        };
    }

    private static List<(double X, double Y)> Corners(FamilyRecords records, double width, double depth)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        // The side starts at the front right corner, which the width and the depth place; the plane is where the file has it.
        double distance = Normal[0] * width / 2 - Normal[1] * depth / 2;
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double>
            { [Width] = width, [Height] = 2, [Depth] = depth, [Distance] = distance, [Label] = Math.Acos(Normal[0]) });
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        return [.. Assert.Single(model!.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 7), Math.Round(solution.Positions[v.Y], 7)))];
    }

    // The side keeps the plane's direction: up the depth it goes the tangent of the turn to the left of the front corner.
    [Theory]
    [InlineData(3, 1, false)]
    [InlineData(4, 2, false)]
    [InlineData(2.5, 1.5, false)]
    [InlineData(3, 1, true)]
    [InlineData(4, 2, true)]
    public void ASideMeasuredToFromAFixedPlaneIsHeldParallelToIt(double width, double depth, bool endToo)
    {
        double shift = depth * Math.Tan(0.7);
        Assert.Equal([(-width / 2, -depth / 2), (width / 2, -depth / 2), (Math.Round(width / 2 - shift, 7), depth / 2), (-width / 2, depth / 2)],
            Corners(Held(endToo: endToo), width, depth));
    }

    // The relation that keeps the side parallel has the very numbers the dimension measures it with: a ratio of them would be a
    // relation of its own, a rounding apart from what the dimensions to the side say, and elimination would pivot on the difference.
    [Fact]
    public void TheSlopeOfASideMeasuredToHasTheNumbersOfTheDimension()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Held(endToo: true));
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");

        var slope = Assert.Single(model!.Equations, equation => equation.SourceElementId == 39 && equation.Terms.Count == 4);
        var places = model.Equations.Where(equation => equation.SourceElementId == 39 && equation.Terms.Count == 3)
            .SelectMany(equation => equation.Terms.Where(term => Math.Abs(term.Coefficient) != 1).Select(term => Math.Abs(term.Coefficient))).ToList();
        var magnitudes = slope.Terms.Select(term => Math.Abs(term.Coefficient)).ToList();

        Assert.Equal(2, places.Distinct().Count());
        Assert.All(places, place => Assert.Equal(2, magnitudes.Count(magnitude => magnitude == place)));
    }

    // Each of these leaves the plane free to turn or to be moved by something else, so a dimension from it is no place.
    [Theory]
    [InlineData("labelled")]
    [InlineData("unlocked")]
    [InlineData("another angle")]
    [InlineData("an angle off the one drawn")]
    [InlineData("to a plane that does not stay")]
    public void APlaneNothingKeepsAtItsAngleIsNoPlace(string what)
    {
        var records = what switch
        {
            "labelled" => Held(parameter: Label),
            "unlocked" => Held(segmentFlags: FamilyRules.UnlockedSegmentFlag),
            "another angle" => Held(otherAngle: true),
            "an angle off the one drawn" => Held(value: Math.Acos(Normal[1]) + 0.1),
            _ => Held(to: 3, value: Math.Acos(Normal[0])),
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.True(refusal is { Code: "unsupported-construct" }, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.True(refusal.Detail.Contains("39"), $"{refusal.Code}: {refusal.Detail}");
    }
}
