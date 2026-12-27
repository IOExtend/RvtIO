using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A side of a profile that no constraint keeps along its axis may turn: where an unlocked dimension holds one end of it to
/// a plane that the other end does not follow, the ends are two places and the wish to stay level yields.</summary>
public class FamilyTurningLineTests
{
    private const long Width = 100, Height = 101, Offset = 106;
    private const int Back = 43, Moved = 9;

    /// <summary>The leaf whose back side is held at its right end by an alignment to the back plane and at its left end by an
    /// unlocked dimension of no length to a plane that stands <c>Offset</c> beyond the back plane.</summary>
    internal static FamilyRecords Records(bool wholeSideMeasured = false)
    {
        var leaf = SyntheticFamily.Leaf().Without(32);
        var records = (leaf with { Planes = [.. leaf.Planes, new(Moved, "RefPlane", 12, [0, 0.5, 0], [0, 1, 0])] })
            .Add(SyntheticFamily.Linear(35, 1, 8, [(6, 0, -1), (Moved, 0, -1)], [0], [Offset], [0]))
            .Add(SyntheticFamily.Alignment(36, 1, (6, 0, -1), (Back, 0, 0)))
            .Add(SyntheticFamily.Linear(37, 1, 28, [(Back, 0, 1), (Moved, 0, -1)], [0], [-1], [0]));
        return wholeSideMeasured ? records.Add(SyntheticFamily.Linear(38, 1, 28, [(Back, 0, -1), (Moved, 0, -1)], [0], [-1], [0])) : records;
    }

    private static Dictionary<long, double> Values(double offset) =>
        new() { [Width] = 3, [Height] = 2, [Offset] = offset };

    private static (FamilySolution Solution, FamilyModel Model) Solve(FamilyRecords records, double offset)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return (FamilySolver.Solve(model!, Values(offset)), model!);
    }

    private static List<(double X, double Y)> Corners(FamilyModel model, FamilySolution solution) =>
        [.. model.Extrusions[0].Loops[0].Select(v => (Math.Round(solution.Positions![v.X], 9), Math.Round(solution.Positions[v.Y], 9)))];

    [Fact]
    public void ASideThatNothingKeepsLevelHasAPlaceForEachEnd()
    {
        var (model, _) = FamilyModelBuilder.Build(Records());

        Assert.Single(model!.Equations, equation => equation.Level && equation.IsWeak);
    }

    [Fact]
    public void WhereTheEndsAgreeTheSideStaysLevel()
    {
        var (solution, model) = Solve(Records(), 0);

        Assert.Null(solution.Refusal);
        var corners = Corners(model, solution);
        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.5)], corners);
    }

    [Fact]
    public void WhereTheDimensionMovesOneEndTheSideTurns()
    {
        var (solution, model) = Solve(Records(), 0.25);

        Assert.Null(solution.Refusal);
        var corners = Corners(model, solution);
        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.75)], corners);
    }

    // A dimension to the whole side has no one place to measure to when the side may turn: the side keeps its one place, and the
    // type that the two places contradict is refused as it was.
    [Fact]
    public void ASideMeasuredAsAWholeKeepsOnePlace()
    {
        var (solution, model) = Solve(Records(wholeSideMeasured: true), 0.25);

        Assert.DoesNotContain(model.Equations, equation => equation.Level);
        Assert.Equal("inconsistent", solution.Refusal!.Code);
    }

    // What a constraint holds of a side (a right angle to another side, its own length) holds only while the side stays level, so
    // a side that one names is not let turn: the type is built as before, or refused.
    [Theory]
    [InlineData("VarSketchLSegPerpToLSegConstrObj", 43, 42, null)]
    [InlineData("VarSketchLSegPerpToLSegConstrObj", 42, 43, null)]
    [InlineData("VarSketchDistConstrObj", 43, null, 3.0)]
    public void ASideThatAConstraintNamesDoesNotTurn(string constraint, int curve, int? other, double? distance)
    {
        var records = Records();
        records = records with
        {
            Constraints = [.. records.Constraints, new(40, "VarSketchHorVerConstrObj", 42), new(40, constraint, curve, other, Distance: distance)],
        };

        var (solution, model) = Solve(records, 0.25);

        Assert.DoesNotContain(model.Equations, equation => equation.Level);
        Assert.True(solution.Refusal != null || !Corners(model, solution).Contains((-1.5, 0.75)));
    }
}
