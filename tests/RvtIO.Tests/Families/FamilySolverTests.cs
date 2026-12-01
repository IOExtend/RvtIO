using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilySolverTests
{
    private const long Width = 100;

    // 0: the centre plane, anchored; 1: the left side; 2: the right side; 3-6: anchored depth and extrusion ends.
    // v2 - 2·v0 + v1 = 0 keeps the sides equally far from the centre, v2 - v1 = the width.
    private static FamilyModel Model(double centre = 0, int sign = 1, FamilyVariable[]? moreVariables = null,
        params FamilyEquation[] more)
    {
        FamilyVariable[] variables =
        [
            new(centre, true), new(centre - 1.5, false), new(centre + 1.5, false),
            new(0, true), new(1, true), new(0, true), new(0.1, true),
            .. moreVariables ?? [],
        ];
        FamilyEquation[] equations =
        [
            Constant(0, 10, (2, 1), (0, -2), (1, 1)),
            new([new(sign > 0 ? 2 : 1, 1), new(sign > 0 ? 1 : 2, -1)], Width, sign, 0, 11),
            .. more,
        ];
        var extrusion = new FamilyExtrusion(20, [[new(1, 3, -1), new(2, 3, -1), new(2, 4, -1), new(1, 4, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        return new(variables, equations, [extrusion]);
    }

    private static FamilyEquation Constant(double value, int source, params (int Variable, int Coefficient)[] terms) =>
        new([.. terms.Select(term => new FamilyTerm(term.Variable, term.Coefficient))], null, 1, value, source);

    private static Dictionary<long, double> Values(double width) => new() { [Width] = width };

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 1)]
    [InlineData(10, -1)] // a dimension measured the other way: the lower side minus the higher one is minus the value
    public void SolvesAnotherWidth(double centre, int sign)
    {
        var solution = FamilySolver.Solve(Model(centre, sign), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(centre - 2, solution.Positions![1], 1e-12);
        Assert.Equal(centre + 2, solution.Positions[2], 1e-12);
        Assert.Equal(centre, solution.Positions[0]);
    }

    [Fact]
    public void WithoutTheEqualityItIsUnderdetermined()
    {
        var model = Model();
        var solution = FamilySolver.Solve(model with { Equations = [model.Equations[1]] }, Values(4));

        Assert.Equal(new RvtFamilyRefusal("underdetermined", "20"), solution.Refusal);
        Assert.Null(solution.Positions);
    }

    [Fact]
    public void ContradictionIsInconsistent()
    {
        var solution = FamilySolver.Solve(Model(more: Constant(1.5, 12, (2, 1), (0, -1))), Values(4));

        Assert.Equal("inconsistent", solution.Refusal!.Code);
        Assert.Equal("12", solution.Refusal.Detail);
        Assert.Null(solution.Positions);
    }

    [Fact]
    public void AMissingValueRefuses()
    {
        var solution = FamilySolver.Solve(Model(), new Dictionary<long, double>());

        Assert.Equal(new RvtFamilyRefusal("underdetermined", "100"), solution.Refusal);
    }

    [Fact]
    public void AValueThatIsNotANumberIsInconsistent() =>
        Assert.Equal("inconsistent", FamilySolver.Solve(Model(), Values(double.NaN)).Refusal!.Code);

    [Fact]
    public void AFreeVariableThatNothingShownUsesIsAllowed()
    {
        var solution = FamilySolver.Solve(
            Model(moreVariables: [new(5, false), new(2, false)], more: Constant(1, 13, (7, 1), (8, -1))), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(2, solution.Positions![8]); // free: kept as stored
        Assert.Equal(3, solution.Positions[7], 1e-12); // follows it
    }

    private static FamilyEquation Unlocked(double value, int source, params (int Variable, int Coefficient)[] terms) =>
        Constant(value, source, terms) with { IsWeak = true };

    // The right side is the width from the centre; the left side has no other strong relation.
    private static FamilyModel RightSideModel(params FamilyEquation[] unlocked) => Model() with
    {
        Equations = [new([new(2, 1), new(0, -1)], Width, 1, 0, 11), .. unlocked],
    };

    [Fact]
    public void AnUnlockedDimensionHoldsWhatTheOthersLeaveFree()
    {
        var solution = FamilySolver.Solve(RightSideModel(Unlocked(3, 21, (2, 1), (1, -1))), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(1, solution.Positions![1], 1e-12);
        Assert.Equal(4, solution.Positions[2], 1e-12);
    }

    [Fact]
    public void AnUnlockedDimensionYieldsToTheOthers()
    {
        var solution = FamilySolver.Solve(Model(more: Unlocked(-1.5, 21, (1, 1), (0, -1))), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(-2, solution.Positions![1], 1e-12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnlockedDimensionsThatDisagreeRefuse(bool reversed)
    {
        FamilyEquation[] unlocked = [Unlocked(3, 21, (2, 1), (1, -1)), Unlocked(-1.5, 22, (1, 1), (0, -1))];
        if (reversed) Array.Reverse(unlocked);

        Assert.Null(FamilySolver.Solve(RightSideModel(unlocked), Values(1.5)).Refusal); // they agree at the stored width
        var solution = FamilySolver.Solve(RightSideModel(unlocked), Values(4));

        Assert.Equal("inconsistent", solution.Refusal!.Code);
        Assert.Null(solution.Positions);
    }

    [Fact]
    public void RedundantConsistentEquationsAreAccepted()
    {
        var solution = FamilySolver.Solve(
            Model(more: [Constant(2, 12, (2, 1), (0, -1)), Constant(0, 14, (2, 3), (0, -6), (1, 3))]), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(-2, solution.Positions![1], 1e-12);
    }
}
