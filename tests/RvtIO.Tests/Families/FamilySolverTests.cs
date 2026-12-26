using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilySolverTests
{
    private const long Width = 100;

    // 0: the centre plane, anchored; 1: the left side; 2: the right side; 3-6: anchored depth and extrusion ends.
    // v2 - 2·v0 + v1 = 0 keeps the sides equally far from the centre, v2 - v1 = the width.
    internal static FamilyModel Model(double centre = 0, int sign = 1, FamilyVariable[]? moreVariables = null,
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

    // A whole number past 2^53 becomes the double the page gives it (Number of a BigInt: the nearest, a tie to the even one),
    // whichever runtime: .NET 10 converts a BigInteger towards zero.
    [Theory]
    [InlineData("18014398509481987", 18014398509481988.0)] // 2^54 + 3
    [InlineData("-18014398509481987", -18014398509481988.0)]
    [InlineData("18014398509481986", 18014398509481984.0)] // 2^54 + 2, halfway: to 2^54
    [InlineData("18014398509481990", 18014398509481992.0)] // 2^54 + 6, halfway: to 2^54 + 8
    [InlineData("1152921504606847105", 1152921504606847232.0)] // 2^60 + 129
    [InlineData("9007199254740993", 9007199254740992.0)] // 2^53 + 1, halfway: to 2^53
    [InlineData("9007199254740991", 9007199254740991.0)] // 2^53 - 1
    public void AWholeNumberBecomesTheNearestDouble(string number, double expected) =>
        Assert.Equal(expected, FamilySolver.Nearest(System.Numerics.BigInteger.Parse(number)));

    [Fact]
    public void AWholeNumberPastTheLargestDoubleIsInfinite() =>
        Assert.Equal(double.NegativeInfinity, FamilySolver.Nearest(-(System.Numerics.BigInteger.One << 1024)));

    // Two relations whose coefficients differ in the last bits leave the pivot of the second nearly 0: with the right sides as
    // doubles their difference is rounding noise made large, and a third relation that the exact numbers satisfy is found broken.
    [Fact]
    public void RelationsThatHoldExactlyAreNotRefusedForTheRoundingOfTheirRightSides()
    {
        double nearly = 1 + Math.ScaleB(1, -40);
        FamilyVariable[] variables = [new(0.1, false), new(0.3, false), new(0.2, true)];
        FamilyEquation[] equations =
        [
            new([new(0, 1), new(1, 1), new(2, 1)], null, 1, 0.7, 10),
            new([new(0, 1), new(1, nearly), new(2, 1)], null, 1, 0.7 + Math.ScaleB(0.375, -40), 11),
            new([new(1, 1)], null, 1, 0.375, 12),
        ];

        var solution = FamilySolver.Solve(new FamilyModel(variables, equations, []), new Dictionary<long, double>());

        Assert.Null(solution.Refusal);
        Assert.Equal(0.375, solution.Positions![1], 1e-12);
        Assert.Equal(0.7 - 0.2 - 0.375, solution.Positions[0], 1e-12);
    }

    // A relation is implied when it follows whatever value the parameter has, not only at the stored one.
    [Fact]
    public void ARelationIsImpliedByOthersWhateverTheValuesOfTheirParameters()
    {
        FamilyVariable[] variables = [new(0, true), new(1, false), new(1, false), new(0, false)];
        FamilyEquation[] equations =
        [
            new([new(1, 1)], Width, 1, 0, 10), // v1 is the width
            new([new(2, 1)], Width, 1, 0, 11), // so is v2
            Constant(0, 12, (1, 1), (2, -1)), // v1 is v2: follows
            Constant(0, 13, (1, 1), (3, 1)), // v1 is minus v3: does not
            Constant(0, 14, (1, 1), (0, -1)), // v1 is the anchored v0: only at the stored width
        ];
        var model = new FamilyModel(variables, equations, []);

        Assert.Null(FamilySolver.FirstNotImplied(model, [0, 1], [2]));
        Assert.Equal(3, FamilySolver.FirstNotImplied(model, [0, 1], [2, 3, 4]));
        Assert.Equal(4, FamilySolver.FirstNotImplied(model, [0, 1], [4]));
        Assert.Equal(2, FamilySolver.FirstNotImplied(model, [0], [2]));
    }

    // A slope that a label gives has the coefficients of a type: the run v2 - v1 against v4 - v3 at the saved tangent 1 makes
    // relation 3 a sum of the others, but at another label it is not. So the slope implies nothing and is not implied.
    [Fact]
    public void ASlopeALabelGivesImpliesNothing()
    {
        const long Angle = 300;
        FamilyVariable[] variables = [new(0, false), new(1, false), new(0, false), new(1, false), new(0, false)];
        FamilyEquation[] equations =
        [
            Constant(0, 10, (1, 1)), // v1 is 0
            Constant(0, 11, (3, 1)), // v3 is 0
            new([new(2, 1), new(1, -1), new(4, -1), new(3, 1)], null, 1, 0, 12, SlopeParameterId: Angle), // v2 - v1 = t·(v4 - v3)
            Constant(0, 13, (2, 1), (4, -1)), // v2 is v4: only where t is 1
        ];
        var model = new FamilyModel(variables, equations, []);

        Assert.Equal(3, FamilySolver.FirstNotImplied(model, [0, 1, 2], [3]));
        Assert.Equal(2, FamilySolver.FirstNotImplied(model, [0, 1, 3], [2]));
        // Without the label the same coefficients are those of the family, and imply it.
        var unlabelled = model with { Equations = [.. equations.Select(e => e with { SlopeParameterId = null })] };
        Assert.Null(FamilySolver.FirstNotImplied(unlabelled, [0, 1, 2], [3]));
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

    // Two weak relations on one free variable disagree: which of them Revit lets go is not known, so the type is computed only where
    // nothing a form stands on is tied to it.
    [Fact]
    public void WeakRelationsThatDisagreeAreAllowedWhereNothingShownIsTiedToThem()
    {
        var solution = FamilySolver.Solve(Disagreeing(), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Contains(7, solution.Unsettled);
        Assert.DoesNotContain(1, solution.Unsettled);
    }

    [Fact]
    public void WeakRelationsThatDisagreeAreRefusedWhereAFormStandsOnThem()
    {
        var model = Disagreeing();
        var loop = model.Extrusions[0].Loops;
        var second = new FamilyExtrusion(21, loop, 2, 7, 6, new Dictionary<FamilyFaceKey, int>(), null, null);

        var solution = FamilySolver.Solve(model with { Extrusions = [model.Extrusions[0], second] }, Values(4));

        Assert.Equal("inconsistent", solution.Refusal?.Code);
    }

    [Fact]
    public void ThreeWeakRelationsThatDisagreeAreRefused()
    {
        var model = Model(moreVariables: [new(0, false)], more: [Unlocked(1, 13, (7, 1)), Unlocked(2, 14, (7, 1)), Unlocked(3, 15, (7, 1))]);

        Assert.Equal("inconsistent", FamilySolver.Solve(model, Values(4)).Refusal?.Code);
    }

    internal static FamilyModel Disagreeing() =>
        Model(moreVariables: [new(0, false)], more: [Unlocked(1, 13, (7, 1)), Unlocked(2, 14, (7, 1))]);

    internal static FamilyEquation Unlocked(double value, int source, params (int Variable, int Coefficient)[] terms) =>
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

    private const long Radius = 101;
    private const long Height = 102;

    // An arc about the anchored point (0, 0) of the radius the type gives (2), whose end (3, 4) is cut by a line that the
    // height the type gives holds: the end lies where the line meets the circle, (0.8, 0.6) as saved. 5 and 6 are the anchored
    // ends of the extrusion; 7 is a point that a relation places from the end, half a foot further along U.
    private static FamilyModel ArcModel(double storedU = 0.8, double? angle = null, bool height = true, double storedV = 0.6,
        params FamilyEquation[] more)
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(0, true), new(1, false), new(storedU, false), new(storedV, false), new(0, true), new(0.1, true),
            new(storedU + 0.5, false),
        ];
        FamilyEquation[] equations =
        [
            new([new(2, 1)], Radius, 1, 0, 11),
            .. height ? [new FamilyEquation([new(4, 1)], Height, 1, 0, 12)] : Array.Empty<FamilyEquation>(),
            Constant(0.5, 13, (7, 1), (3, -1)),
            .. more,
        ];
        var extrusion = new FamilyExtrusion(20, [[new(0, 1, -1), new(7, 1, -1), new(3, 4, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        return new(variables, equations, [extrusion]) { ArcEnds = [new(3, 4, 0, 1, 2, angle, 30)] };
    }

    private static Dictionary<long, double> ArcValues(double radius, double height = 0.6) =>
        new() { [Radius] = radius, [Height] = height };

    [Theory]
    [InlineData(0.8, 1, 0.8)]
    [InlineData(0.8, 1.3, 1.1532562594670797)] // √(1.3² - 0.6²)
    [InlineData(-0.8, 1.3, -1.1532562594670797)] // the end stays on the side of the centre it is saved on
    public void AnEndOfAnArcCutByALineIsWhereTheLineMeetsTheCircle(double storedU, double radius, double u)
    {
        var solution = FamilySolver.Solve(ArcModel(storedU), ArcValues(radius));

        Assert.Null(solution.Refusal);
        Assert.Equal(u, solution.Positions![3], 1e-12);
        Assert.Equal(0.6, solution.Positions[4], 1e-12);
        Assert.Equal(u + 0.5, solution.Positions[7], 1e-12); // what the end places follows it
    }

    // Two ends of arcs about (0, 0) share U. The upper one is on the slanted line u + v = 7; V of the lower one is that of a plane
    // the height holds, through a locked or an unlocked dimension. The circle through the lower end places U, whichever of the two
    // is listed first.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AKnownCoordinateOfAnotherEndComesBeforeASlantedLine(bool reversed, bool unlocked)
    {
        // The centre, the radius, the shared U, V of the upper end, the ends of the extrusion, V of the lower end and the plane.
        FamilyVariable[] variables =
        [
            new(0, true), new(0, true), new(5, false), new(3, false), new(4, false), new(0, true), new(0.1, true), new(-4, false),
            new(-4, false),
        ];
        FamilyEquation[] equations =
        [
            new([new(2, 1)], Radius, 1, 0, 11),
            new([new(8, 1)], Height, -1, 0, 12),
            Constant(7, 13, (3, 1), (4, 1)),
            Constant(0, 14, (7, 1), (8, -1)) with { IsWeak = unlocked },
        ];
        FamilyArcEnd[] ends = [new(3, 4, 0, 1, 2, null, 31), new(3, 7, 0, 1, 2, null, 32)];
        if (reversed) Array.Reverse(ends);
        var extrusion = new FamilyExtrusion(20, [[new(0, 1, -1), new(3, 7, -1), new(3, 4, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel(variables, equations, [extrusion]) { ArcEnds = ends };

        var solution = FamilySolver.Solve(model, ArcValues(Math.Sqrt(37), 1));

        Assert.Null(solution.Refusal);
        Assert.Equal(6, solution.Positions![3], 1e-12);
        Assert.Equal(1, solution.Positions[4], 1e-12);
        Assert.Equal(-1, solution.Positions[7], 1e-12);
        // With the lower V at -2 the circle and the line give the two ends different U. An unlocked dimension yields there instead.
        if (!unlocked) Assert.Equal("inconsistent", FamilySolver.Solve(model, ArcValues(Math.Sqrt(37), 2)).Refusal!.Code);
    }

    [Fact]
    public void ALineTheCircleDoesNotReachIsInconsistent() =>
        Assert.Equal(new RvtFamilyRefusal("inconsistent", "30"), FamilySolver.Solve(ArcModel(), ArcValues(0.5)).Refusal);

    [Fact]
    public void AnEndThatNothingButTheCircleHoldsIsUnderdetermined() =>
        Assert.Equal("underdetermined", FamilySolver.Solve(ArcModel(height: false), ArcValues(1.3)).Refusal!.Code);

    [Fact]
    public void AnEndSavedWhereTheLineTouchesTheCircleHasNoSideToGoTo()
    {
        Assert.Null(FamilySolver.Solve(ArcModel(0), ArcValues(0.6)).Refusal); // it stays where it touches
        Assert.Equal(new RvtFamilyRefusal("underdetermined", "30"), FamilySolver.Solve(ArcModel(0), ArcValues(1.3)).Refusal);
    }

    // Asked only what the relations determine, the solver does not stop at a line that misses the circle: the point 7 that
    // nothing places is found.
    [Fact]
    public void WhatTheRelationsLeaveFreeIsFoundWhateverTheValuesDoToTheEndsOfArcs()
    {
        var model = ArcModel();
        var loose = model with { Equations = [.. model.Equations.Where(equation => equation.SourceElementId != 13)] };

        Assert.Equal(new RvtFamilyRefusal("inconsistent", "30"), FamilySolver.Solve(loose, ArcValues(0.5)).Refusal);
        Assert.Equal("underdetermined", FamilySolver.Solve(loose, ArcValues(0.5), structureOnly: true).Refusal!.Code);
    }

    // A saved side that is no number leaves the end no number, which no relation holds: a refusal, not an exception.
    [Fact]
    public void AnEndSavedOnNoSideThatIsANumberIsInconsistent() =>
        Assert.Equal("inconsistent", FamilySolver.Solve(ArcModel(double.NaN), ArcValues(0.6)).Refusal!.Code);

    [Fact]
    public void AnEndHeldAtItsAngleIsTheCentrePlusTheRadiusThatWay()
    {
        var solution = FamilySolver.Solve(ArcModel(angle: Math.Atan2(0.6, 0.8), height: false), ArcValues(2));

        Assert.Null(solution.Refusal);
        Assert.Equal(1.6, solution.Positions![3], 1e-12);
        Assert.Equal(1.2, solution.Positions[4], 1e-12);
    }

    [Fact]
    public void AnEndThatTheRelationsPutOffTheCircleIsInconsistent()
    {
        var model = ArcModel(more: Constant(0.8, 14, (3, 1)));

        Assert.Null(FamilySolver.Solve(model, ArcValues(1)).Refusal);
        Assert.Equal(new RvtFamilyRefusal("inconsistent", "30"), FamilySolver.Solve(model, ArcValues(1.3)).Refusal);
    }

    // An end that only a slanted line holds (u + v = 1.4, which the end saved at (0.8, 0.6) is on).
    private static FamilyModel SlantedModel(double storedU, double storedV) =>
        ArcModel(storedU, height: false, storedV: storedV, more: Constant(1.4, 14, (3, 1), (4, 1)));

    [Fact]
    public void AnEndThatOnlyASlantedLineHoldsIsWhereTheLineMeetsTheCircle()
    {
        double far = (2.8 + Math.Sqrt(5.68)) / 4; // u + v = 1.4 and u² + v² = 1.3²: (far, 1.4 - far) and (1.4 - far, far)

        var saved = FamilySolver.Solve(SlantedModel(0.8, 0.6), ArcValues(1));
        var wider = FamilySolver.Solve(SlantedModel(0.8, 0.6), ArcValues(1.3));
        var other = FamilySolver.Solve(SlantedModel(0.6, 0.8), ArcValues(1.3)); // saved at the other meeting

        Assert.Null(saved.Refusal);
        Assert.Equal(0.8, saved.Positions![3], 1e-12);
        Assert.Equal(0.6, saved.Positions[4], 1e-12);
        Assert.Null(wider.Refusal);
        Assert.Equal(far, wider.Positions![3], 1e-12);
        Assert.Equal(1.4 - far, wider.Positions[4], 1e-12);
        Assert.Equal(far + 0.5, wider.Positions[7], 1e-12); // what the end places follows it
        Assert.Null(other.Refusal);
        Assert.Equal(1.4 - far, other.Positions![3], 1e-12);
        Assert.Equal(far, other.Positions[4], 1e-12);
    }

    // The side is the one the end is on from the centre, as for an end a line cuts: the centre (variable 0) moves with the type,
    // and the line (u + v - centre = 1.4) with it, so the end stays at (0.8, 0.6) from the centre.
    [Fact]
    public void AnEndOnASlantedLineKeepsTheSideItHasFromAMovedCentre()
    {
        const long shift = 103;
        var model = SlantedModel(0.8, 0.6);
        model = model with
        {
            Variables = [new(0, false), .. model.Variables.Skip(1)],
            Equations = [.. model.Equations.Where(equation => equation.SourceElementId != 14), new([new(0, 1)], shift, 1, 0, 15),
                Constant(1.4, 14, (3, 1), (4, 1), (0, -1))],
        };

        var moved = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 1, [shift] = 0.3 });

        Assert.Null(moved.Refusal);
        Assert.Equal(1.1, moved.Positions![3], 1e-12); // not (0.9, 0.8), the meeting that is nearer the end in the plane
        Assert.Equal(0.6, moved.Positions[4], 1e-12);
    }

    [Fact]
    public void AnEndOnASlantedLineThatMissesTheCircleOrIsNearerNeitherMeetingIsRefused()
    {
        Assert.Equal(new RvtFamilyRefusal("inconsistent", "30"), FamilySolver.Solve(SlantedModel(0.8, 0.6), ArcValues(0.5)).Refusal);
        // Saved midway between the two meetings, the end has no side of the line to go to.
        Assert.Equal(new RvtFamilyRefusal("underdetermined", "30"), FamilySolver.Solve(SlantedModel(0.7, 0.7), ArcValues(1.3)).Refusal);
        // Asked only what the relations determine, the line that misses the circle still places the end.
        Assert.NotEqual("underdetermined",
            FamilySolver.Solve(SlantedModel(0.8, 0.6), ArcValues(0.5), structureOnly: true).Refusal?.Code);
    }

    // An end (3, 4) that no angle holds, at the U that variable 3 stores and the V the height gives, of an arc of the given radius
    // about the centre (0, 1): the relations leave the V of the centre (variable 1) free, so the circle through the end places it.
    private static FamilyModel FreeCentreModel(double endV = 0.6, double centreV = 0)
    {
        FamilyVariable[] variables =
            [new(0, true), new(centreV, false), new(1, false), new(0.8, true), new(endV, false), new(0, true), new(0.1, true)];
        FamilyEquation[] equations = [new([new(2, 1)], Radius, 1, 0, 11), new([new(4, 1)], Height, 1, 0, 12)];
        var extrusion = new FamilyExtrusion(20, [[new(0, 1, -1), new(3, 4, -1), new(3, 1, -1)]], 2, 5, 6,
            new Dictionary<FamilyFaceKey, int>(), null, null);
        return new(variables, equations, [extrusion]) { ArcEnds = [new(3, 4, 0, 1, 2, null, 30)] };
    }

    [Theory]
    [InlineData(0.6, 0.6, 1, 0)]
    [InlineData(0.6, 0.6, 1.3, -0.424695076596)] // 0.6 - √(1.3² - 0.8²): the centre is below the end, as saved
    [InlineData(-0.6, -0.6, 1, 0)]
    [InlineData(-0.6, -0.6, 1.3, 0.424695076596)] // saved above the end, it stays above it
    public void TheCentreOfACircleThatTheRelationsLeaveOneCoordinateOfIsThatFarFromTheEnd(double endV, double height, double radius,
        double centreV)
    {
        var solution = FamilySolver.Solve(FreeCentreModel(endV), ArcValues(radius, height));

        Assert.Null(solution.Refusal);
        Assert.Equal(centreV, solution.Positions![1], 1e-8);
        Assert.Equal(height, solution.Positions[4], 1e-12);
    }

    [Fact]
    public void ACentreThatNoCircleThroughTheEndReachesOrNoSideHoldsStaysUnderdetermined()
    {
        // The circle does not reach the end.
        Assert.Equal("underdetermined", FamilySolver.Solve(FreeCentreModel(), ArcValues(0.5)).Refusal!.Code);
        // The end saved level with the centre has no side of it to put the centre on.
        Assert.Equal("underdetermined", FamilySolver.Solve(FreeCentreModel(centreV: 0.6), ArcValues(1)).Refusal!.Code);
        // Asked only what the relations determine, the centre is not looked for.
        Assert.Equal("underdetermined", FamilySolver.Solve(FreeCentreModel(), ArcValues(1), structureOnly: true).Refusal!.Code);
    }

    [Fact]
    public void ACentreThatAWeakRelationPlacesIsNotPlacedByTheCircleBecauseAnotherArcLacksOne()
    {
        // The first arc is as in FreeCentreModel, with its centre held at 1.2 by a weak relation (the end is 1 from there too); the
        // second one, along the U axis, has nothing that holds its centre, so the circle through its end does.
        FamilyVariable[] variables =
        [
            new(0, true), new(0, false), new(1, false), new(0.8, true), new(0.6, false), new(0, true), new(0.1, true),
            new(5, true), new(0, false), new(1, false), new(5.8, true), new(0.6, false), new(0, true), new(0.1, true),
        ];
        FamilyEquation[] equations =
        [
            new([new(2, 1)], Radius, 1, 0, 11), new([new(4, 1)], Height, 1, 0, 12),
            new([new(9, 1)], Radius, 1, 0, 21), new([new(11, 1)], Height, 1, 0, 22),
            new([new(1, 1)], null, 1, 1.2, 13, IsWeak: true),
        ];
        FamilyExtrusion[] extrusions =
        [
            new(20, [[new(0, 1, -1), new(3, 4, -1), new(3, 1, -1)]], 2, 5, 6, new Dictionary<FamilyFaceKey, int>(), null, null),
            new(23, [[new(7, 8, -1), new(10, 11, -1), new(10, 8, -1)]], 2, 12, 13, new Dictionary<FamilyFaceKey, int>(), null, null),
        ];
        var model = new FamilyModel(variables, equations, extrusions) { ArcEnds = [new(3, 4, 0, 1, 2, null, 30), new(10, 11, 7, 8, 9, null, 31)] };

        var solution = FamilySolver.Solve(model, ArcValues(1));

        Assert.Null(solution.Refusal);
        Assert.Equal(1.2, solution.Positions![1], 1e-12);
        Assert.Equal(0, solution.Positions[8], 1e-8);
        // The weak relation is not given up for a radius that puts the first end off the circle: the type stays refused, as the
        // model was before the circle was looked at.
        Assert.Equal("underdetermined", FamilySolver.Solve(model, ArcValues(1.3)).Refusal!.Code);
    }

    [Fact]
    public void RedundantConsistentEquationsAreAccepted()
    {
        var solution = FamilySolver.Solve(
            Model(more: [Constant(2, 12, (2, 1), (0, -1)), Constant(0, 14, (2, 3), (0, -6), (1, 3))]), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(-2, solution.Positions![1], 1e-12);
    }

    // Two segments of one unlocked dimension hang a plane (variable 7) from the left side (1) and from the right one (2). The
    // width places the sides from the one that is pinned (stored width 3), so only the other moves when a type changes it.
    internal static FamilyModel TwoSegments(bool pinRight = true, bool mustHold = false, bool third = false, bool loose = false,
        bool otherPlace = false)
    {
        FamilyEquation[] weak =
        [
            .. otherPlace ? new FamilyEquation[] { new([new(7, 1), new(0, -1)], null, 1, 0, 31, IsWeak: true) } : [],
            new([new(7, 1), new(1, -1)], null, 1, 1.5, 30, IsWeak: true),
            new([new(2, 1), new(7, -1)], null, 1, 1.5, 30, IsWeak: true, MustHold: mustHold),
            .. third ? new FamilyEquation[] { new([new(2, 1), new(1, -1)], null, 1, 3, 30, IsWeak: true) } : [],
        ];
        var model = Model(moreVariables: [new(0, false)], more: weak);
        FamilyEquation[] strong = [model.Equations[1], new([new(pinRight ? 2 : 1, 1)], null, 1, pinRight ? 1.5 : -1.5, 40)];
        // The first strong relation of the model keeps the sides symmetric: left out, only the pinned side stays.
        var equations = strong.Concat(model.Equations.Skip(2)).ToArray();
        if (loose) equations = equations.Where(e => e.SourceElementId != 40).ToArray();
        return model with { Equations = equations };
    }

    [Fact]
    public void TheSecondSegmentOfAnUnlockedDimensionYieldsWhereOnlyTheFirstReferenceMoves()
    {
        // The right side is pinned, the left one follows the width and moves; the plane goes with it, as the first segment measures.
        var solution = FamilySolver.Solve(TwoSegments(), Values(4));

        Assert.Null(solution.Refusal);
        Assert.Equal(-2.5, solution.Positions![1], 1e-12);
        Assert.Equal(-1.0, solution.Positions[7], 1e-12);
        Assert.Null(FamilySolver.Solve(TwoSegments(), Values(3)).Refusal);
    }

    [Fact]
    public void TheSecondSegmentKeepsItsContradictionWhereTheLastReferenceMovesOrBothDo()
    {
        // Only the right side moves: Revit's side that moved is the last one, which the first segment does not follow.
        Assert.Equal("inconsistent", FamilySolver.Solve(TwoSegments(pinRight: false), Values(4), asked: [7]).Refusal!.Code);
        // Both references are placed from the centre, and both move.
        Assert.Equal("inconsistent", FamilySolver.Solve(Model(moreVariables: [new(0, false)], more:
        [
            new([new(7, 1), new(1, -1)], null, 1, 1.5, 30, IsWeak: true), new([new(2, 1), new(7, -1)], null, 1, 1.5, 30, IsWeak: true),
        ]), Values(4), asked: [7]).Refusal!.Code);
    }

    [Fact]
    public void ASegmentThatMustHoldOrAThirdOneKeepsTheTypeRefused()
    {
        Assert.Equal("inconsistent", FamilySolver.Solve(TwoSegments(mustHold: true), Values(4)).Refusal!.Code);
        Assert.Equal("inconsistent", FamilySolver.Solve(TwoSegments(third: true), Values(4), asked: [7]).Refusal!.Code);
    }

    [Fact]
    public void TheSecondSegmentKeepsItsContradictionWhereTheFirstReferenceIsNotPlacedAloneOrAnotherPlacesThePlane()
    {
        // Nothing but the width places the left side: it is not known to be the one that moves.
        Assert.NotNull(FamilySolver.Solve(TwoSegments(loose: true), Values(4), asked: [7]).Refusal);
        // Another unlocked relation places the plane before the first segment can.
        Assert.Equal("inconsistent", FamilySolver.Solve(TwoSegments(otherPlace: true), Values(4), asked: [7]).Refusal!.Code);
    }
    // The wish of a free side to stay level comes after every other weak relation and is let go where those contradict it.
    [Fact]
    public void TheWishToStayLevelYieldsToTheOtherRelationsAndNothingElseDoes()
    {
        FamilyEquation[] relations =
        [
            Constant(1, 40, (7, 1), (0, -1)),
            new([new(8, 1), new(0, -1)], null, 1, 2, 41, IsWeak: true),
        ];
        FamilyEquation Level(bool level) => new([new(8, 1), new(7, -1)], null, 1, 0, 42, IsWeak: true, Level: level);
        var moreVariables = new FamilyVariable[] { new(0, false), new(0, false) };

        var solution = FamilySolver.Solve(Model(moreVariables: moreVariables, more: [.. relations, Level(true)]), Values(4), asked: [7, 8]);

        Assert.Null(solution.Refusal);
        Assert.Equal((1, 2), (solution.Positions![7], solution.Positions[8]));
        Assert.Equal("inconsistent",
            FamilySolver.Solve(Model(moreVariables: moreVariables, more: [.. relations, Level(false)]), Values(4), asked: [7, 8]).Refusal!.Code);
    }

    [Fact]
    public void TwoWishesToStayLevelThatOnlyOneAnotherContradictsKeepTheTypeRefused()
    {
        var moreVariables = new FamilyVariable[] { new(0, false) };
        FamilyEquation[] levels =
        [
            new([new(7, 1), new(0, -1)], null, 1, 0, 43, IsWeak: true, Level: true),
            new([new(7, 1), new(4, -1)], null, 1, 0, 44, IsWeak: true, Level: true),
        ];

        Assert.Equal("inconsistent", FamilySolver.Solve(Model(moreVariables: moreVariables, more: levels), Values(4), asked: [7]).Refusal!.Code);
    }
}
