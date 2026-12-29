using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>What the solver does with the slopes of guide lines (<see cref="FamilyModel.Guides"/>): they are looked at once, on the
/// solution the relations choose, and place nothing.</summary>
public class FamilyGuideSolverTests
{
    internal const long Label = 7001;
    private const int Plane = 0, Staying = 1, Loose = 2;

    /// <summary>An end of an arc whose circle is known and on which the unlocked relation <c>u = 2</c> puts it at (2, 2), while the
    /// line <c>u = v</c> alone, where the retry that places an end along a line begins, puts it at (1, 1), as saved. A guide holds
    /// <c>u = <paramref name="guide"/></c>.</summary>
    internal static FamilyModel ArcEndOnALine(double guide) => new(
        [new(1, false), new(1, false), new(1.5, true), new(Math.Sqrt(0.5), true)],
        [new([new(0, 1), new(1, -1)], null, 1, 0, 70), new([new(0, 1)], null, 1, 2, 71, IsWeak: true)], [])
    {
        ArcEnds = [new(0, 1, 2, 2, 3, null, 80)],
        Guides = [new([new(0, 1)], null, 1, guide, 99)],
    };

    // A guide that the first choice does not meet does not send the solver to the other one: the retry places an end of an arc
    // along its line, which the type does not have without a guide.
    [Fact]
    public void AGuideThatTheChosenSolutionDoesNotMeetIsNotMetByAnotherSolution()
    {
        var refusal = FamilySolver.Solve(ArcEndOnALine(guide: 1), new Dictionary<long, double>()).Refusal;

        Assert.Equal(("inconsistent", "99"), (refusal?.Code, refusal?.Detail));
    }

    [Fact]
    public void AGuideThatTheChosenSolutionMeetsChangesNothing()
    {
        var solution = FamilySolver.Solve(ArcEndOnALine(guide: 2), new Dictionary<long, double>());

        Assert.Null(solution.Refusal);
        Assert.Equal(2, solution.Positions![0], 1e-9);
    }

    /// <summary>A plane that a label places, a group that stays where it is stored, and a loose variable. The guides tie the group
    /// to the plane: directly, or through the loose variable.</summary>
    internal static FamilyModel TiedToAPlane(bool verified, bool throughALooseOne) => new(
        [new(1, false), new(1, false), new(1, false)],
        [new([new(Plane, 1)], Label, 1, 0, 60)], [])
    {
        Stays = [new([Staying], 55, verified)],
        Guides = throughALooseOne
            ? [new([new(Staying, 1), new(Loose, -1)], null, 1, 0, 98), new([new(Loose, 1), new(Plane, -1)], null, 1, 0, 99)]
            : [new([new(Staying, 1), new(Plane, -1)], null, 1, 0, 99)],
    };

    // A guide that ties a group no checked element holds to a plane that moves in the type may not be trusted: where the group
    // goes was not established, so the type is refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGuideThatTiesAGroupThatStaysToAPlaneThatMovesRefusesTheType(bool throughALooseOne)
    {
        var model = TiedToAPlane(verified: false, throughALooseOne);

        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 1 }).Refusal);
        var refusal = FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 2 }).Refusal;
        Assert.Equal(("inconsistent", "99"), (refusal?.Code, refusal?.Detail));
    }

    // A group that a checked element holds is where it is stored in every type, so the guide is not met either.
    [Fact]
    public void AGuideThatTiesAGroupAnElementHoldsToAMovingPlaneRefusesTheType()
    {
        var model = TiedToAPlane(verified: true, throughALooseOne: false);

        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 1 }).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 2 }).Refusal?.Code);
    }

    /// <summary>One guide ties a group that stays, a loose variable and a plane a label places: staying + loose = plane. The two
    /// variables may be numbered either way.</summary>
    internal static FamilyModel SharedByALooseOne(bool looseFirst)
    {
        int loose = looseFirst ? 1 : 2, staying = 3 - loose;
        return new([new(1, false), new(0.5, false), new(0.5, false)], [new([new(Plane, 1)], Label, 1, 0, 60)], [])
        {
            Stays = [new([staying], 55)],
            Guides = [new([new(staying, 1), new(loose, 1), new(Plane, -1)], null, 1, 0, 99)],
        };
    }

    // The loose variable takes up the move whatever the numbers of the two are.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatAGuideMovesDoesNotDependOnTheNumbering(bool looseFirst) =>
        Assert.Null(FamilySolver.Solve(SharedByALooseOne(looseFirst), new Dictionary<long, double> { [Label] = 2 }).Refusal);

    // Two guides that share only loose variables must hold together.
    [Fact]
    public void GuidesThatContradictEachOtherRefuseTheType()
    {
        var model = new FamilyModel([new(3, false), new(1, false), new(2, false)], [new([new(0, 1)], Label, 1, 0, 60)], [])
        {
            Guides = [new([new(1, 1), new(2, 1)], null, 1, 3, 98), new([new(1, 1), new(2, 1), new(0, -1)], null, 1, 0, 99)],
        };

        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 3 }).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Label] = 2 }).Refusal?.Code);
    }

    // A relation between loose variables moves with them: only what is tied to an arc or to a group that stays is held.
    [Fact]
    public void AGuideMovesLooseVariablesThatARelationTies()
    {
        var model = new FamilyModel([new(1, false), new(1, false), new(2, false)],
            [new([new(Plane, 1)], Label, 1, 0, 60), new([new(2, 1), new(1, -1)], null, 1, 1, 61)], [])
        {
            Guides = [new([new(1, 1), new(Plane, -1)], null, 1, 0, 99)],
        };
        var values = new Dictionary<long, double> { [Label] = 2 };

        Assert.Null(FamilySolver.Solve(model, values).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(model with { Stays = [new([2], 55)] }, values).Refusal?.Code);
    }
}
