using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// An end of an arc that a tangent join holds to a straight side kept along its axis (see FamilyModelBuilder.FindTangentHeldEnds),
// asked for the cases that could give the arc another shape instead of a refusal.
public class FamilyTangentHoldTests
{
    private const long Width = 100, Height = 101, Radius = 103;

    private static (FamilyModel Model, double[] Positions) Solve(FamilyRecords records, params (long Parameter, double Value)[] changes)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.25 };
        foreach (var (parameter, value) in changes) values[parameter] = value;
        var solution = FamilySolver.Solve(model!, values);
        Assert.Null(solution.Refusal);
        return (model!, solution.Positions!);
    }

    // The corners of the one loop of the extrusion, rounded, whichever curve each belongs to.
    private static List<(double, double)> Corners(FamilyModel model, double[] positions) =>
        [.. model.Extrusions[0].Loops[0].Select(vertex => (Math.Round(positions[vertex.X], 9), Math.Round(positions[vertex.Y], 9)))
            .OrderBy(corner => corner.Item1).ThenBy(corner => corner.Item2)];

    private static FamilyRecords Tangent(FamilyRecords leaf, FamilyTangentJoin join) => leaf with
    {
        ArcEndAngles = [.. leaf.ArcEndAngles!.Where(held => !(held.ArcLineId == 45 && held.End == 1))],
        Constraints = [.. leaf.Constraints, new(40, "VarSketchTangentJoinConstrObj", Tangent: join)],
    };

    /// <summary>The rounded leaf whose corner arc 45 is written against the normal of the sketch plane: it runs from the end at the
    /// right side 42 to the end at the bottom 41, so that the profile runs along it from its end. Its end at 41 is held by an
    /// angle (the sketch counts ends in its own sense, so that is end 0 there), its end at 42 by <paramref name="join"/>.</summary>
    private static FamilyRecords Against(FamilyTangentJoin join)
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var arc = SyntheticArcs.Arc(45, 40, [1.25, -0.25, 0], 0.25, 0, Math.PI / 2, flipped: true);
        var extrusion = leaf.Extrusions[0];
        var curves = extrusion.ProfileCurves.ToDictionary(pair => pair.Key, pair => pair.Key == 1 ? new FamilyProfileCurve(45, true) : pair.Value);
        var turned = leaf with
        {
            Lines = [.. leaf.Lines.Select(line => line.Id == 45 ? arc : line)],
            Joints = [.. leaf.Joints.Select(joint => joint switch
            {
                { LineId: 41, OtherLineId: 45 } => new FamilySketchJoint(41, 1, 45, 1),
                { LineId: 45, OtherLineId: 42 } => new FamilySketchJoint(45, 0, 42, 0),
                _ => joint,
            })],
            ArcEndAngles = [.. leaf.ArcEndAngles!.Where(held => held.ArcLineId != 45), new(40, 45, 0)],
            Extrusions = [extrusion with { ProfileCurves = curves }],
        };
        return turned with { Constraints = [.. turned.Constraints, new(40, "VarSketchTangentJoinConstrObj", Tangent: join)] };
    }

    // The arc written the other way round is the same corner: the held end is the one that meets the side.
    [Theory]
    [InlineData(4, 0.4)]
    [InlineData(3, 0.1)]
    [InlineData(5, 0.3)]
    public void AnArcWrittenAgainstTheNormalIsHeldAtTheSameEnd(double width, double radius)
    {
        var (model, positions) = Solve(Tangent(SyntheticArcs.RoundedLeaf(), new(45, 1, 42, 0)), (Width, width), (Radius, radius));
        var (flipped, flippedPositions) = Solve(Against(new(45, 0, 42, 0)), (Width, width), (Radius, radius));

        Assert.Equal(Corners(model, positions), Corners(flipped, flippedPositions));
    }

    // The join names the end of its curve the way the sketch counts them, which for an arc written against the normal is the other
    // end: the end that meets the side is then not the one the join names, and the type is not taken for a held one.
    [Fact]
    public void AnArcWrittenAgainstTheNormalWhoseJoinNamesTheOtherEndIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Against(new(45, 1, 42, 0)));

        Assert.Null(model);
        Assert.Contains("VarSketchTangentJoinConstrObj", refusal!.Detail);
    }

    // A radius that turns the side back on itself (the right side of 1 has two corners of 0.6) is refused with the join as with the angle.
    [Fact]
    public void ARadiusThatTurnsATangentSideBackIsDegenerate()
    {
        var (model, positions) = Solve(Tangent(SyntheticArcs.RoundedLeaf(), new(45, 1, 42, 0)), (Radius, 0.6));

        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(model, positions,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.6 })?.Code);
    }

    // A side the sketch does not lock to its plane may move across its axis, so a join to it holds no end of the arc.
    [Fact]
    public void ATangentJoinToASideThatIsNotLockedToItsPlaneHoldsNothing()
    {
        var leaf = Tangent(SyntheticArcs.RoundedLeaf(), new(45, 1, 42, 0));
        var loose = leaf with
        {
            Dimensions = [.. leaf.Dimensions.Select(dimension => dimension.Id == 31 ? dimension with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : dimension)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(loose);

        Assert.True(model == null && refusal != null, "a side that may move across its axis must not hold the end of the arc");
    }
}
