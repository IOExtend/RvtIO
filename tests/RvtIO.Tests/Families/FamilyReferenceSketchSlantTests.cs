using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A reference line that leans, in a sketch of its own that no form uses: a tail at 45 degrees from the end of a line
/// that the width moves, whose length is locked and unlabelled, as a family template draws the corners of a guide square.
/// The tail is a place its neighbours put, so the length is read like that of the side of a profile that leans; the sketch is
/// solved with the rest, and a type that the sketch does not hold is refused.</summary>
public class FamilyReferenceSketchSlantTests
{
    private const int Sketch = 90, Base = 91, Tail = 92, Length = 93, Turn = 94, Spare = 95, Moving = 9;
    internal const long Width = 100, Height = 101, Offset = 102;
    private const double Run = 0.5;
    private static readonly double Diagonal = Math.Sqrt(0.5);

    /// <summary>The leaf with a reference sketch on the level: <see cref="Base"/> runs along x from the left plane to the right
    /// one, <see cref="Tail"/> leaves its right end at 45 degrees, <see cref="Run"/> over and up, and keeps the length the file
    /// has, held at 45 degrees to the base by an unlabelled angle.</summary>
    internal static FamilyRecords WithTail()
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Lines = [.. leaf.Lines, new(Base, Sketch, true, [-1.5, 0, 0], [1.5, 0, 0]), new(Tail, Sketch, true, [1.5, 0, 0], [1.5 + Run, Run, 0])],
            Joints = [.. leaf.Joints, new(Base, 1, Tail, 0)],
            Constraints = [.. leaf.Constraints, new(Sketch, "VarSketchPPConstrObj"), new(Sketch, "VarSketchHorVerConstrObj", Base)],
            Dimensions =
            [
                .. leaf.Dimensions,
                SyntheticFamily.Alignment(80, 0, (2, 0, -1), (Base, 0, 0)), SyntheticFamily.Alignment(81, 0, (3, 0, -1), (Base, 0, 1)),
                SyntheticFamily.Linear(Length, 0, 12, [(Tail, 0, 0), (Tail, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1],
                    [Run * Math.Sqrt(2)]) with { Axis = [Diagonal, Diagonal, 0] },
            ],
            AngularDimensions =
            [
                new(Turn, [new(Tail, 0, -1), new(Base, 0, -1)], -1, Math.PI / 4, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. leaf.Referrers,
                new(80, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Base), new(81, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Base),
                new(Length, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Tail),
                new(Turn, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Tail), new(Turn, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Base),
                new(Base, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Tail),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Base),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Tail),
            ],
        };
    }

    private static List<(double X, double Y)> Corners(FamilyRecords records, double width, double offset = 0.5)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = width, [Height] = 2, [Offset] = offset });
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        return [.. Assert.Single(model!.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 7), Math.Round(solution.Positions[v.Y], 7)))];
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    // The tail hangs from the end of the base, which the right plane places: it places nothing of the box, whatever the width.
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6.5)]
    public void ALockedLengthOfATailOfAReferenceSketchIsReadAndTheBoxFollowsTheWidth(double width) =>
        Assert.Equal([(-width / 2, -0.5), (width / 2, -0.5), (width / 2, 0.5), (-width / 2, 0.5)], Corners(WithTail(), width));

    // What the sketch holds of other places is solved with the rest: a plane that the tail's end is aligned to, and that a
    // type moves from where the tail puts it, is a type the sketch does not hold.
    [Fact]
    public void ATypeThatMovesAPlaneTheTailIsAlignedToAwayFromWhereItPutsItIsRefused()
    {
        var records = TailAlignedToAMovingPlane(WithTail());

        Assert.Equal(4, Corners(records, 4)[1].X * 2);
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var moved = FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Offset] = 0.75 });
        Assert.Equal("inconsistent", moved.Refusal?.Code);
    }

    /// <summary>The end of the tail aligned to a plane that stands <see cref="Run"/> beyond the right plane in the saved type, and
    /// is <see cref="Offset"/> beyond it in a type.</summary>
    internal static FamilyRecords TailAlignedToAMovingPlane(FamilyRecords records) => records with
    {
        Planes = [.. records.Planes, new(Moving, "RefPlane", 12, [2, 0, 0], [1, 0, 0])],
        Dimensions =
        [
            .. records.Dimensions,
            SyntheticFamily.Linear(Spare, 0, 8, [(3, 0, -1), (Moving, 0, -1)], [0], [Offset], [Run]),
            SyntheticFamily.Alignment(82, 0, (Moving, 0, -1), (Tail, 0, 1)),
        ],
        Referrers = [.. records.Referrers, new(82, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Tail)],
    };

    // A label with an angle that yields is no angle that yields: the label drives it, so a type that the tail would have to turn
    // for is refused, as with a locked one.
    [Fact]
    public void ALabelledAngleThatIsNotLockedIsHeldAsOneThatIs()
    {
        var records = TailAlignedToAMovingPlane(Labelled()) with
        {
            AngularDimensions = [.. Labelled().AngularDimensions.Select(a => a with { SegmentFlags = FamilyRules.UnlockedSegmentFlag })],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        var values = new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Offset] = 0.5, [TurnLabel] = Math.PI / 4 };
        Assert.Null(FamilySolver.Solve(model!, values).Refusal);
        values[Offset] = 0.75;
        Assert.Equal("inconsistent", FamilySolver.Solve(model!, values).Refusal?.Code);
    }

    // A horizontal or vertical constraint on a line that leans would hold it along an axis, which it is not drawn along.
    [Fact]
    public void AHorizontalOrVerticalConstraintOnATailIsRefused() =>
        AssertRefused(WithTail() with
        {
            Constraints = [.. SyntheticFamily.Leaf().Constraints, new(Sketch, "VarSketchPPConstrObj"), new(Sketch, "VarSketchHorVerConstrObj", Tail)],
        }, "unrecognized-reference", $"VarSketchHorVerConstrObj of sketch {Sketch}");

    // A sketch plane that stands across no axis does not say which two places make up a run of the tail.
    [Fact]
    public void ASketchThatStandsAcrossNoAxisIsRefused()
    {
        var records = WithTail() with
        {
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([Diagonal, Diagonal, 0], new(7, -1, -1)) },
        };

        AssertRefused(records, "unsupported-construct", $"slanted dimension {Length}");
    }

    private static FamilySolution SolveWith(FamilyRecords records, double angle)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Offset] = 0.5, [TurnLabel] = angle });
    }

    private static FamilyRecords Labelled() => WithTail() with
    {
        AngularDimensions = [.. WithTail().AngularDimensions.Select(a => a with { ParameterId = TurnLabel })],
    };

    // A label turns the tail by the value of a type, which nothing here follows: only the angle the file draws is held, and a
    // type that gives the label another one is refused, not drawn with the tail where it was.
    [Fact]
    public void ALabelOfTheAngleOfATailHoldsTheAngleTheFileDrawsInEveryType()
    {
        Assert.Null(SolveWith(Labelled(), Math.PI / 4).Refusal);
        Assert.Equal("inconsistent", SolveWith(Labelled(), Math.PI / 3).Refusal?.Code);
    }

    // The tail starts on the base, not at its end: its start has the coordinate of the base across it, whatever else is free.
    [Fact]
    public void ATailThatStartsOnTheBaseHasTheCoordinateOfTheBaseAcrossIt()
    {
        var records = WithTail() with
        {
            Lines = [.. WithTail().Lines.Where(line => line.Id != Tail), new(Tail, Sketch, true, [1, 0, 0], [1 + Run, Run, 0])],
            Joints = [.. WithTail().Joints.Where(joint => joint.OtherLineId != Tail), new(Tail, 0, Base, -1)],
            Constraints = [.. WithTail().Constraints, new(Sketch, "VarSketchPtOnLSegConstrObj")],
            Referrers = [.. WithTail().Referrers, new(Base, "CurveElem", "CDJoinInfo.EndInfo.m_elemId", Tail)],
        };

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], Corners(records, 4));
    }

    private const int Second = 96, SecondTurn = 97;
    private const long TurnLabel = 103;

    /// <summary>A second tail that goes on from the end of the first one along the same line, at the same angle to the base, with
    /// the side of the first aligned to it.</summary>
    private static FamilyRecords WithSecondTail(double rise = Run) => WithTail() with
    {
        Lines = [.. WithTail().Lines, new(Second, Sketch, true, [1.5 + Run, Run, 0], [1.5 + Run + Run, Run + rise, 0])],
        Joints = [.. WithTail().Joints, new(Tail, 1, Second, 0)],
        Dimensions =
        [
            .. WithTail().Dimensions,
            SyntheticFamily.Linear(98, 0, 12, [(Second, 0, 0), (Second, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1],
                [Math.Sqrt(Run * Run + rise * rise)]) with { Axis = [Run / Math.Sqrt(Run * Run + rise * rise), rise / Math.Sqrt(Run * Run + rise * rise), 0] },
        ],
        AngularDimensions =
        [
            .. WithTail().AngularDimensions,
            new(SecondTurn, [new(Second, 0, -1), new(Base, 0, -1)], -1, Math.Atan2(rise, Run), 12, FamilyRules.LockedSegmentFlag, false),
        ],
        Referrers =
        [
            .. WithTail().Referrers,
            new(Tail, "CurveElem", "CurveElemDriver.std::pair< ElementId, SideAlignment >.first", Second),
            new(98, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Second),
            new(SecondTurn, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Second),
            new(SecondTurn, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Base),
            new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Second),
        ],
    };

    // The sides of two lines that meet at an end and keep the one slope stay on one line: aligning them moves nothing.
    [Fact]
    public void TheSidesOfTwoTailsThatKeepOneSlopeAndMeetAtAnEndAreAlignedWithoutMovingAnything() =>
        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], Corners(WithSecondTail(), 4));

    // An unlocked angle yields wherever the places of the ends of a line are fixed, so two slopes it keeps are not one: the
    // alignment of their sides is no relation that holds nothing.
    [Fact]
    public void TheSidesOfTwoTailsAtUnlockedAnglesAreNotAlignedWithoutBeingRead()
    {
        var records = WithSecondTail();
        records = records with
        {
            AngularDimensions = [.. records.AngularDimensions.Select(a => a with { SegmentFlags = FamilyRules.UnlockedSegmentFlag })],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model is null && refusal is not null, "built with the sides of two weak slopes aligned");
    }

    // A tail that no dimension measures is a line of the solve too, so what refers to it is checked as for one that is measured:
    // an angle of flags not known holds nothing of it.
    [Fact]
    public void AnAngleOfUnknownFlagsToATailNoDimensionMeasuresIsRefused()
    {
        const int Stray = 61;
        var records = WithSecondTail();
        records = records with
        {
            Planes = [.. records.Planes, new(Stray, "RefPlane", 12, [0, 3, 0], [0, 1, 0])],
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 98)],
            AngularDimensions =
            [
                .. records.AngularDimensions.Where(a => a.Id != SecondTurn),
                new(SecondTurn, [new(Second, 0, -1), new(Stray, 0, -1)], -1, Math.PI / 4, 99, FamilyRules.LockedSegmentFlag, false),
            ],
            Referrers =
            [
                .. records.Referrers.Where(referrer => referrer.RecordId != 98 && referrer.RecordId != SecondTurn
                    && !referrer.Field.Contains("SideAlignment")),
                new(SecondTurn, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Second),
                new(SecondTurn, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Stray),
            ],
        };

        AssertRefused(records, "unrecognized-reference", $"AngularDim {SecondTurn}");
    }

    [Fact]
    public void TheSidesOfTwoTailsAtDifferentSlopesAreNotAlignedWithoutBeingRead() =>
        AssertRefused(WithSecondTail(rise: 0.25), "unrecognized-reference", $"CurveElem {Tail}");

    // Without a length along no axis the tail is still a line that an angle turns, so it is read all the same: nothing holds
    // its end, which nothing of the box needs either.
    [Fact]
    public void ASketchWithoutASlantedDimensionIsReadByTheAngleThatTurnsItsLine() =>
        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)],
            Corners(WithTail() with { Dimensions = [.. WithTail().Dimensions.Where(d => d.Id != Length)] }, 4));

    // An angle that is none of the file's stays refused where nothing else reads the sketch.
    [Fact]
    public void ASketchWhoseAngleIsNotTheOneTheFileDrawsIsRefused() =>
        AssertRefused(WithTail() with
        {
            Dimensions = [.. WithTail().Dimensions.Where(d => d.Id != Length)],
            AngularDimensions = [.. WithTail().AngularDimensions.Select(a => a with { Value = Math.PI / 3 })],
        }, "unrecognized-reference", $"AngularDim {Turn}");

    private const int Copies = 900, Pattern = 96, Run1 = 97, Run2 = 98;
    private const string Member = "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId";

    /// <summary><see cref="WithTail"/> and a second reference sketch of two joined lines, one along x and one at 45 degrees, that
    /// nothing outside it refers to but its sketch plane and a group of drawings that copies them (an array of model lines).</summary>
    private static FamilyRecords WithCopiedLines()
    {
        var records = WithTail();
        return records with
        {
            Lines = [.. records.Lines, new(Run1, Pattern, true, [0, 2, 0], [1, 2, 0]), new(Run2, Pattern, true, [1, 2, 0], [1.5, 2.5, 0])],
            Joints = [.. records.Joints, new(Run1, 1, Run2, 0)],
            Constraints = [.. records.Constraints, new(Pattern, "VarSketchPPConstrObj"), new(Pattern, "VarSketchHorVerConstrObj", Run1)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>(records.SketchPlanes!) { [Pattern] = new([0, 0, 1], new(7, -1, -1)) },
            Referrers =
            [
                .. records.Referrers,
                new(Run1, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Run2),
                new(Pattern, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Run1),
                new(Pattern, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Run2),
                new(Copies, "ElementGroup", Member, Run1), new(Copies, "ElementGroup", Member, Run2),
            ],
        };
    }

    // The lines of a sketch that nothing but a group of copies refers to are no part of the model, whatever their slopes: the
    // group that copies them is not a record the model must hold.
    [Fact]
    public void ASketchOnlyAGroupOfDrawingsCopiesPlacesNothingAndIsNotRead() =>
        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], Corners(WithCopiedLines(), 4));

    // A dimension to one of them makes the sketch part of the model, and then the group that copies it is not known.
    [Fact]
    public void AGroupOfDrawingsCopyingASketchADimensionMeasuresIsRefused()
    {
        var records = WithCopiedLines();

        AssertRefused(records with
        {
            Dimensions =
            [
                .. records.Dimensions,
                SyntheticFamily.Linear(Spare + 1, 0, 12, [(Run2, 0, 0), (Run2, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1],
                    [0.5 * Math.Sqrt(2)]) with { Axis = [Diagonal, Diagonal, 0] },
            ],
            Referrers = [.. records.Referrers, new(Spare + 1, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Run2)],
        }, "unrecognized-reference", $"ElementGroup {Copies}");
    }

    // A constraint that holds the length of the tail at the length the file draws (beside the dimension that reads the tail): the
    // end follows the start along the run the slope gives, as the dimension has it.
    private static FamilyRecords WithHeldTail(double length) => WithTail() with
    {
        Constraints = [.. WithTail().Constraints, new(Sketch, "VarSketchDistConstrObj", Tail, Distance: length)],
    };

    [Fact]
    public void ALengthHeldByAConstraintAtTheDrawnLengthIsRead()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithHeldTail(Run * Math.Sqrt(2)));

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.Contains(model!.Equations, e => e.SourceElementId == Tail && e.Terms.Count == 2 && Math.Abs(e.Constant - Run) < 1e-9);
    }

    [Fact]
    public void ALengthHeldByAConstraintAtAnotherLengthIsRefused() =>
        AssertRefused(WithHeldTail(1), "unrecognized-reference", "VarSketchDistConstrObj of sketch 90");

    // The slope is the angle's, so an angle that yields leaves the run to turn: the constraint holds no run then.
    [Fact]
    public void ALengthOfATailWhoseAngleYieldsIsRefused() =>
        AssertRefused(WithHeldTail(Run * Math.Sqrt(2)) with
        {
            AngularDimensions = [.. WithTail().AngularDimensions.Select(a => a with { SegmentFlags = FamilyRules.UnlockedSegmentFlag })],
        }, "unrecognized-reference", $"VarSketchDistConstrObj of sketch {Sketch}");
}
