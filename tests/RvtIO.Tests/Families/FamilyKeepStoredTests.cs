using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// Revit moves an element only when a relation is broken: a variable the relations do not place stays where it is stored when
// every relation holds with it there. A type that breaks a relation of it, or whose circle is not as stored, is refused.
public class FamilyKeepStoredTests
{
    private const long Width = 100;
    private static Dictionary<long, double> Values(double width) => new() { [Width] = width };

    // FamilySolverTests.Model: 0 the centre plane (anchored), 1 and 2 the sides, stored 3 apart; relation 0 puts the sides equally
    // far from the centre, relation 1 gives the width.
    private static FamilyModel OnlyTheEqualSpacing() => FamilySolverTests.Model() is var model
        ? model with { Equations = [model.Equations[0]] } : throw new InvalidOperationException();

    private static FamilyModel OnlyTheWidth() => FamilySolverTests.Model() is var model
        ? model with { Equations = [model.Equations[1]] } : throw new InvalidOperationException();

    [Fact]
    public void TheSidesOfAnEqualSpacingAboutAnAnchoredCentreStayWhereTheyAreStored()
    {
        var model = OnlyTheEqualSpacing();

        Assert.Equal("underdetermined", FamilySolver.Solve(model, Values(4)).Refusal?.Code);
        var kept = FamilySolver.Solve(model, Values(4), keepStored: true);

        Assert.Null(kept.Refusal);
        Assert.Equal(new[] { 0, -1.5, 1.5 }, kept.Positions!.Take(3).ToArray());
    }

    [Fact]
    public void ATypeThatBreaksARelationOfTheFreeVariablesIsRefused()
    {
        var model = OnlyTheWidth();

        var saved = FamilySolver.Solve(model, Values(3), keepStored: true);
        Assert.Null(saved.Refusal);
        Assert.Equal(new[] { 0, -1.5, 1.5 }, saved.Positions!.Take(3).ToArray());
        // Which of the two sides Revit moves for another width is not shown.
        Assert.Equal(new RvtFamilyRefusal("underdetermined", "20"), FamilySolver.Solve(model, Values(4), keepStored: true).Refusal);
    }

    [Fact]
    public void WhatTheRelationsRefuseForAnotherReasonIsStillRefused()
    {
        var model = FamilySolverTests.Model();
        var contradicting = model with { Equations = [.. model.Equations, new([new(2, 1), new(0, -1)], null, 1, 1.7, 12)] };

        Assert.Equal("inconsistent", FamilySolver.Solve(contradicting, Values(3), keepStored: true).Refusal?.Code);
        Assert.Null(FamilySolver.Solve(model, Values(4), keepStored: true).Refusal);
    }

    // The profile of FamilySolverTests.Model with its top (variable 4) placed by no relation: a door whose height nothing gives.
    private static FamilyModel WithAFreeTop() => FamilySolverTests.Model() is var model
        ? model with { Variables = [.. model.Variables.Select((variable, at) => at == 4 ? variable with { Anchored = false } : variable)] }
        : throw new InvalidOperationException();

    // Where a type moves the other places of the profile, Revit may carry the free top with them, or turn the contour inside out
    // against it: only a profile whose places all stand as stored may keep one, or one that the relations place whole.
    [Fact]
    public void AFreePlaceOfAFormWhoseOtherPlacesTheTypeMovesIsRefused()
    {
        var model = WithAFreeTop();

        var saved = FamilySolver.Solve(model, Values(3), keepStored: true);
        Assert.Null(saved.Refusal);
        Assert.Equal(1, saved.Positions![4]);
        Assert.Equal(new RvtFamilyRefusal("underdetermined", "20"), FamilySolver.Solve(model, Values(4), keepStored: true).Refusal);
        // Taller than the saved top, so that no contour check could tell the free top from a placed one.
        Assert.Equal("underdetermined", FamilySolver.Solve(model, Values(0.5), keepStored: true).Refusal?.Code);
    }

    // The free places of another form stay where they are stored while this one moves: what the Revit dump of a computed type shows.
    [Fact]
    public void AFreeFormStaysWhileAnotherFormMoves()
    {
        var model = FamilySolverTests.Model();
        var other = new FamilyExtrusion(21, [[new(7, 9, -1), new(8, 9, -1), new(8, 10, -1), new(7, 10, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var free = model with
        {
            Variables = [.. model.Variables, new(10, false), new(12, false), new(0, false), new(1, false)],
            Extrusions = [.. model.Extrusions, other],
        };

        var moved = FamilySolver.Solve(free, Values(4), keepStored: true);

        Assert.Null(moved.Refusal);
        var positions = Assert.IsType<double[]>(moved.Positions);
        Assert.Equal(new[] { -2.0, 2.0 }, positions.Skip(1).Take(2).ToArray());
        Assert.Equal(new[] { 10.0, 12.0, 0.0, 1.0 }, positions.Skip(7).ToArray());
    }

    // A relation that yielded keeps the wish of the line to stay level out of the solution; with a free place in it, nothing shows
    // where Revit puts that place when the line turns.
    [Fact]
    public void ARelationThatYieldedWithAFreePlaceInItIsMet()
    {
        var model = FamilySolverTests.Model();
        // 3 and 4 are the bottom and top of the profile at 3 and 5, both 5 and 2 below a free place 7; the level wish contradicts them.
        var tilted = model with
        {
            Variables = [.. model.Variables.Select((variable, at) => at == 3 ? new(3, false) : at == 4 ? new(5, false) : variable), new(5, false)],
            Equations =
            [
                .. model.Equations, new([new(4, 1), new(7, -1)], null, 1, 0, 30), new([new(3, 1), new(7, -1)], null, 1, -2, 31),
                new([new(4, 1), new(3, -1)], null, 1, 0, 32, IsWeak: true, Level: true),
            ],
        };

        Assert.Equal(new RvtFamilyRefusal("underdetermined", "20"), FamilySolver.Solve(tilted, Values(3), keepStored: true).Refusal);
    }

    [Fact]
    public void AnInstanceWhoseOriginNothingPlacesIsRefused()
    {
        var model = FamilySolverTests.Model();
        var placement = new FamilyPlacement(30, 31, 31, [7, 8, 9], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);
        var standing = model with
        {
            Variables = [.. model.Variables, new(0, false), new(0, false), new(0, false)],
            Placements = [placement],
        };

        Assert.Equal(new RvtFamilyRefusal("underdetermined", "30"), FamilySolver.Solve(standing, Values(3), keepStored: true).Refusal);
    }

    [Fact]
    public void ANumberThatIsNotOneIsRefusedAndNotThrown()
    {
        var model = WithAFreeTop();

        foreach (double width in new[] { double.NaN, double.PositiveInfinity })
            Assert.NotNull(FamilySolver.Solve(model, Values(width), keepStored: true).Refusal);
    }

    [Fact]
    public void ThePageRefusesWhatCSharpRefusesOfAFreePlace()
    {
        var top = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(WithAFreeTop()), [(Width, 3)], [(Width, 4)]);

        Assert.Equal(["", "underdetermined"], top);
    }

    [Fact]
    public void ThePageKeepsWhatIsFreeAsCSharpDoes()
    {
        var spacing = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(OnlyTheEqualSpacing()), [(Width, 3)], [(Width, 4)]);
        var width = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(OnlyTheWidth()), [(Width, 3)], [(Width, 4)]);

        Assert.Equal(["", ""], spacing);
        Assert.Equal(["", "underdetermined"], width);
    }
}
