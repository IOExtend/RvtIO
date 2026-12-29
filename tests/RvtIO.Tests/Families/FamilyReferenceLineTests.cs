using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A reference line in a sketch of its own, whose dimensions reach only planes that stay where they are (a level, a
/// pinned plane, a centre plane) and lines like it, shapes nothing: no form of the family and no plane that moves is held to it,
/// whatever the sketch holds of it. It is the line a work plane is drawn through, for something that is not shown.</summary>
public class FamilyReferenceLineTests
{
    private const int Line = 70, Sketch = 71, Level = 7, Centre = 1, Top = 8, AngleParameter = 102;

    // The angle between the line and `with`, held by the label `parameter` (-1 for none) at 0, the angle the line has in the file.
    private static FamilyAngularDimension Angle(int with, long parameter = AngleParameter) =>
        new(74, [new(Line, 0, -1), new(with, 0, -1)], parameter, 0, 12, 0, false);

    // The line along x, on the level and 1 from the centre plane, in a sketch with a constraint nothing here reads; a dimension
    // holds it to `to` along z; an angular dimension (not a relation this reads) measures it to the plane `angleTo`.
    private static FamilyRecords WithLine(int to, int angleTo) => SyntheticFamily.Leaf() with
    {
        Lines = [.. SyntheticFamily.Leaf().Lines, new(Line, Sketch, true, [0, 0, 0], [1, 0, 0])],
        Constraints = [.. SyntheticFamily.Leaf().Constraints, new(Sketch, "VarSketchDistConstrObj")],
        Dimensions = [.. SyntheticFamily.Leaf().Dimensions, SyntheticFamily.Alignment(72, 2, (to, 0, -1), (Line, 0, 0))],
        Referrers =
        [
            .. SyntheticFamily.Leaf().Referrers,
            new(72, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(73, "SketchPlane", "GeomOnPlaneRef.GeomRef.m_elemId", Line),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", angleTo),
            new(74, "AngularDim", "SketchMembership.GroupMembership.m_groupId", Sketch),
        ],
        AngularDimensions = [Angle(angleTo)],
    };

    private const int Circle = 80, CircleSketch = 81, Radius = 84, Diameter = 103;

    // A circle of radius 0.5 in a sketch of its own, centred by alignments on the two centre planes, with a labelled diameter.
    private static FamilyRecords WithCircle() => WithLine(Level, Centre) with
    {
        Lines =
        [
            .. WithLine(Level, Centre).Lines,
            new(Circle, CircleSketch, false, [0.5, 0, 0], [0.5, 0, 0], new([0, 0, 0], [1, 0, 0], [0, 1, 0], 0.5, 0, 2 * Math.PI)),
        ],
        Dimensions =
        [
            .. WithLine(Level, Centre).Dimensions,
            SyntheticFamily.Alignment(82, 0, (Centre, 0, -1), (Circle, 0, -1)),
            SyntheticFamily.Alignment(83, 1, (4, 0, -1), (Circle, 0, -1)),
        ],
        Referrers =
        [
            .. WithLine(Level, Centre).Referrers,
            new(85, "SketchPlane", "SketchPlane.m_userId", CircleSketch),
            new(Circle, "CurveElem", "SketchMembership.GroupMembership.m_groupId", CircleSketch),
            new(CircleSketch, "VarSketch", "VarSketchArcObj.VarSketchObj.m_objId", Circle),
            new(82, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Circle),
            new(83, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Circle),
            new(Radius, "RadialDim", "ArcRef.GeomRef.m_elemId", Circle),
            new(Radius, "RadialDim", "SketchMembership.GroupMembership.m_groupId", CircleSketch),
        ],
        RadialDimensions = [new(Radius, new(Circle, 0, -1), Diameter, 1, 12, 0, false, 9)],
    };

    [Fact]
    public void ADiameterOfACircleNothingStandsOnMovesNothing()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithCircle());

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!,
            new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0, [Diameter] = 7 });
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    // What stands on the circle or is held to it would change with its size.
    [Theory]
    [InlineData("a plane drawn through it")]
    [InlineData("a line of another sketch aligned to it")]
    [InlineData("a curve of another sketch joined to it")]
    public void ADiameterOfACircleSomethingStandsOnIsRefused(string dependent)
    {
        var records = WithCircle();
        records = dependent switch
        {
            "a plane drawn through it" => records with
            {
                Referrers = [.. records.Referrers, new(86, "SketchPlane", "GeomOnPlaneRef.GeomRef.m_elemId", Circle)],
            },
            "a line of another sketch aligned to it" => records with
            {
                Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(87, 1, (Circle, 0, -1), (Line, 0, -1))],
                Referrers = [.. records.Referrers, new(87, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Circle)],
            },
            _ => records with
            {
                Referrers = [.. records.Referrers, new(Line, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Circle)],
            },
        };

        AssertRefused(records, "unrecognized-reference", $"RadialDim {Radius}");
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    [Fact]
    public void AReferenceLineHeldOnlyToAPlaneThatStaysMovesNothing()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithLine(Level, Centre));

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0 });
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    // The line stays as the file has it, so a label of its angle can only have the angle the file has: another value in some
    // type is a line that turns, which the model does not follow.
    [Fact]
    public void AnAngleLabelledByAParameterMustHoldTheStoredAngleInEveryType()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithLine(Level, Centre));

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0.5 });
        Assert.Null(solution.Positions);
        Assert.Equal("inconsistent", solution.Refusal!.Code);
        Assert.Equal("74", solution.Refusal.Detail);
    }

    [Fact]
    public void AnAngleWithoutALabelHoldsNothing()
    {
        var records = WithLine(Level, Centre) with { AngularDimensions = [Angle(Centre, -1)] };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal);
        Assert.Null(FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5 }).Refusal);
    }

    // The records say an angle is there, and nothing says what it measures.
    [Fact]
    public void AnAngleThatIsNotReadIsRefused() =>
        AssertRefused(WithLine(Level, Centre) with { AngularDimensions = [] }, "unrecognized-reference", "AngularDim 74");

    // The top of the box moves with the height: a line held to it is held to a form.
    [Fact]
    public void AReferenceLineHeldToAPlaneThatMovesIsNotApart() =>
        AssertRefused(WithLine(Top, Centre), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // An angle to a plane that moves turns the line with it: the line is held to a form.
    [Fact]
    public void AnAngleToAPlaneThatMovesIsNotApart() =>
        AssertRefused(WithLine(Level, Top), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // A dimension with a label ties the line to the plane by a parameter: the line moves with it, so it is held to a form.
    [Fact]
    public void ALineWhoseDimensionIsLabelledIsNotApart() =>
        AssertRefused(WithLine(Level, Centre).Without(72)
            .Add(SyntheticFamily.Linear(72, 2, 12, [(Level, 0, -1), (Line, 0, 0)], [0], [100], [0.5])),
            "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // A work plane drawn through the line, and what stands on it: the line stays, so what stands on it stays where it stood
    // from the line, in every type.
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static FamilyRecords WithInstanceOnTheLine(int to) => WithLine(to, Centre) with
    {
        Instances = [new FamilyInstanceRecord(60, 61, 61, [0.5, 0, 0.25], Identity, 73, new FamilyReference(Line, 0, -1), [0, 0, 1],
            Shown: true)],
        Symbols = [new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane>())],
    };

    [Fact]
    public void AnInstanceOnAPlaneThroughALineThatStaysStandsWhereItStood()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithInstanceOnTheLine(Level));

        Assert.Null(refusal);
        var placement = Assert.Single(model!.Placements);
        foreach (double height in new[] { 2.0, 7.0 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 3, [101] = height, [AngleParameter] = 0 });
            Assert.Null(solution.Refusal);
            Assert.Equal(0.25, solution.Positions![placement.Origin[2]], 1e-9);
            Assert.Equal(0.5, solution.Positions![placement.Origin[0]], 1e-9);
        }
    }

    // What gives an instance its parameters is read from both its symbols: one that is not read is refused, not a failure.
    [Fact]
    public void AnInstanceWithoutItsMasterSymbolIsRefused()
    {
        var records = WithInstanceOnTheLine(Level);

        AssertRefused(records with { Instances = [records.Instances![0] with { MasterSymbolId = 62 }] },
            "unrecognized-reference", "symbol of instance 60");
    }

    // A line held to the top of the box moves with it, and the instance on a plane through the line would move too.
    [Fact]
    public void AnInstanceOnAPlaneThroughALineThatMovesIsRefused() =>
        AssertRefused(WithInstanceOnTheLine(Top), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // The valve draws a work plane through a reference line and holds the line's angle to a plane by a label.
    [SkippableFact]
    public void TheAngleOfTheValveIsReadFromTheFile()
    {
        var records = RvtDocument.Open(TestFiles.FindRelative("families/gate-valve.rfa"),
            new RvtReaderOptions { R22Layout = true }).RawData.Family!.Records!;

        var angle = Assert.Single(records.AngularDimensions!);
        Assert.Equal(10164402, angle.Id);
        Assert.Equal([new FamilyReference(10164399, 0, -1), new FamilyReference(10163781, 0, -1)], angle.References);
        Assert.NotEqual(-1, angle.ParameterId);
        Assert.Equal(0, angle.Value);
        Assert.False(angle.Driven);
    }

    // The angle between the front line of the box (along x) and `plane`, labelled by a parameter.
    private static FamilyRecords WithAngleOnTheBox(FamilyPlaneRecord plane) => SyntheticFamily.Leaf() with
    {
        Planes = [.. SyntheticFamily.Leaf().Planes.Where(other => other.ElementId != plane.ElementId), plane],
        Referrers =
        [
            .. SyntheticFamily.Leaf().Referrers,
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 41),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", plane.ElementId),
        ],
        AngularDimensions = [new(74, [new(41, 0, -1), new(plane.ElementId, 0, -1)], AngleParameter, 0, 12, 0, false)],
    };

    // A line that keeps its axis and a plane across an axis are only moved, never turned: their angle is the one of the
    // file in every type, whatever moves them, and a type that labels it with another value is refused.
    [Fact]
    public void AnAngleBetweenThingsThatNeverTurnOnlyHoldsItsLabel()
    {
        var (model, refusal) = FamilyModelBuilder.Build(
            WithAngleOnTheBox(new(8, "RefPlane", 8, [0, 0, 2], [0, 0, 1])));

        Assert.Null(refusal);
        var kept = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0 });
        Assert.Null(kept.Refusal);
        Assert.Equal(5, kept.Positions![model!.Extrusions.Single().End], 1e-9);
        var turned = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 3, [101] = 5, [AngleParameter] = 0.5 });
        Assert.Equal("inconsistent", turned.Refusal!.Code);
        Assert.Equal("74", turned.Refusal.Detail);
    }

    [Fact]
    public void AnAngleToASlantedPlaneIsRefused() => AssertRefused(
        WithAngleOnTheBox(new(9, "RefPlane", 12, [0, 0, 0], [0.6, 0.8, 0])), "unrecognized-reference", "AngularDim 74");

    // A plane that no relation of the model holds may be turned by another angle, here a labelled one to a slanted plane,
    // and the angle it keeps to a side of the box would turn that side with it.
    [Fact]
    public void AnAngleToAPlaneNothingElseHoldsIsRefused() => AssertRefused(
        SyntheticFamily.Leaf() with
        {
            Planes =
            [
                .. SyntheticFamily.Leaf().Planes,
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0]), new(10, "RefPlane", 12, [0, 0, 0], [0.6, 0.8, 0]),
            ],
            Referrers =
            [
                .. SyntheticFamily.Leaf().Referrers,
                new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 3),
                new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 9),
                new(75, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 9),
                new(75, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 10),
            ],
            AngularDimensions =
            [
                new(74, [new(3, 0, -1), new(9, 0, -1)], -1, Math.PI / 2, 12, 0, false),
                new(75, [new(9, 0, -1), new(10, 0, -1)], AngleParameter, 0.9, 12, 0, false),
            ],
        }, "unrecognized-reference", "AngularDim 74");

    private const long LengthParameter = 103;

    // A line along z whose upper end is held to the top and the right side of the box; its lower end is a length from it,
    // and an angle to the top turns it about the upper end. A connector stands on it.
    private static FamilyRecords WithTurnedLine() => SyntheticFamily.Leaf() with
    {
        Lines = [.. SyntheticFamily.Leaf().Lines, new(Line, Sketch, true, [1.5, 0, 1], [1.5, 0, 2])],
        Dimensions =
        [
            .. SyntheticFamily.Leaf().Dimensions,
            SyntheticFamily.Alignment(72, 2, (Top, 0, -1), (Line, 0, 1)), SyntheticFamily.Alignment(73, 0, (3, 0, -1), (Line, 0, 1)),
            SyntheticFamily.Linear(76, 2, 12, [(Line, 0, 0), (Line, 0, 1)], [0], [LengthParameter], [1]),
        ],
        Referrers =
        [
            .. SyntheticFamily.Leaf().Referrers,
            new(72, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(73, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(76, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Line),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Top),
            new(74, "AngularDim", "SketchMembership.GroupMembership.m_groupId", Sketch),
            new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Line),
            new(75, "ConnectorElem", "GeomOnPlaneRef.GeomRef.m_elemId", Line),
        ],
        AngularDimensions = [new(74, [new(Top, 0, -1), new(Line, 0, -1)], AngleParameter, Math.PI / 2, 12, 0, false)],
    };

    private static readonly Dictionary<long, double> Turned = new()
    {
        [100] = 3, [101] = 5, [AngleParameter] = 0.5, [LengthParameter] = 4,
    };

    // The length and the angle place the lower end and nothing else: whatever a type gives them, the box is solved.
    [Fact]
    public void ALineWithAFreeEndTurnsWithoutMovingAnything()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithTurnedLine());

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, Turned);
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    private static string? TypeRefusal(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        if (model == null) return refusal!.Code;
        return FamilySolver.Solve(model, Turned).Refusal?.Code;
    }

    // What stands on a work plane through the line turns with it.
    [Fact]
    public void ALineAWorkPlaneGoesThroughIsHeldAtItsAngle() => Assert.NotNull(TypeRefusal(WithTurnedLine()
        .Add(new FamilyReferrer(77, "SketchPlane", "GeomOnPlaneRef.GeomRef.m_elemId", Line))));

    // An end that something else is aligned to carries the turn to it.
    [Fact]
    public void ALineWithBothEndsHeldIsHeldAtItsAngle() => Assert.NotNull(TypeRefusal(WithTurnedLine()
        .Add(SyntheticFamily.Alignment(77, 2, (Level, 0, -1), (Line, 0, 0)))
        .Add(new FamilyReferrer(77, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line))));

    // A dimension to the line as a whole moves what it is measured to with the line.
    [Fact]
    public void ALineSomethingIsMeasuredToIsHeldAtItsAngle() => Assert.NotNull(TypeRefusal(WithTurnedLine()
        .Add(SyntheticFamily.Alignment(77, 0, (Line, 0, -1), (2, 0, -1)))
        .Add(new FamilyReferrer(77, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line))));

    // A reference to something of the line that is not one of its ends or the line itself is not read: its dimension may hold
    // what the length of a free end would drop.
    [Fact]
    public void ALineSomethingMeasuresByAnotherTagIsHeldAtItsAngle() => Assert.NotNull(TypeRefusal(WithTurnedLine()
        .Add(new FamilyDimensionRecord(77, true, [0, 0, 1], 10, [0], [new(Level, 0, -1), new(Line, 2, 0)], [-1], [0],
            new HashSet<int>()))
        .Add(new FamilyReferrer(77, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Line))));

    // An angle of a free end is dropped only when it is read as an angle is: its flags, its segment, the line as a whole.
    [Theory]
    [InlineData(2, 0, 0)]
    [InlineData(12, 2, 0)]
    [InlineData(12, 0, 3)]
    public void AnAngleOfALineThatIsNotReadIsNotDropped(long flags, long segment, int tag) => Assert.NotNull(TypeRefusal(
        WithTurnedLine() with
        {
            AngularDimensions = [new(74, [new(Top, 0, -1), new(Line, tag, -1)], AngleParameter, Math.PI / 2, flags, segment, false)],
        }));

    private const int Left = 70, Right = 76, Down = 77, Membership = 79;

    // Two slanted reference lines in a V under the box: their outer ends follow its sides, a line down from the apex keeps it
    // on the centre plane, and one dimension of two segments holds each at an eighth of a turn to that plane. Nothing stands on
    // them: whatever the sides do, the apex and the end it leaves free meet the angles.
    private static FamilyRecords WithV(double angle = Math.PI / 4) => SyntheticFamily.Leaf() with
    {
        Lines =
        [
            .. SyntheticFamily.Leaf().Lines, new(Left, Sketch, true, [-1.5, 0, 0], [0, 0, -1.5]),
            new(Right, Sketch, true, [0, 0, -1.5], [1.5, 0, 0]), new(Down, Sketch, true, [0, 0, -1.5], [0, 0, -2]),
        ],
        Joints = [.. SyntheticFamily.Leaf().Joints, new(Left, 1, Right, 0), new(Left, 1, Down, 0), new(Right, 0, Down, 0)],
        Constraints = [.. SyntheticFamily.Leaf().Constraints, new(Sketch, "VarSketchPPConstrObj")],
        Dimensions =
        [
            .. SyntheticFamily.Leaf().Dimensions,
            SyntheticFamily.Alignment(72, 2, (Level, 0, -1), (Left, 0, 0)), SyntheticFamily.Alignment(73, 0, (2, 0, -1), (Left, 0, 0)),
            SyntheticFamily.Alignment(75, 0, (3, 0, -1), (Right, 0, 1)), SyntheticFamily.Alignment(78, 0, (Centre, 0, -1), (Down, 0, -1)),
        ],
        Referrers =
        [
            .. SyntheticFamily.Leaf().Referrers,
            new(72, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Left),
            new(73, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Left),
            new(75, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
            new(78, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Down),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Right),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Centre),
            new(74, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Left),
            new(74, "AngularDim", "SketchMembership.GroupMembership.m_groupId", Sketch),
            new(Right, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Left),
        ],
        AngularDimensions =
        [
            new(74, [new(Right, 0, -1), new(Centre, 0, -1)], -1, angle, 12, 1, false),
            new(74, [new(Centre, 0, -1), new(Left, 0, -1)], -1, angle, 12, 1, false),
        ],
    };

    [Fact]
    public void AnglesThatEachLeaveACoordinateOfTheirOwnRestrictNothing()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithV());

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 4, [101] = 5 });
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    // Every line names the family that owns it, the level it is listed at, its sketch and the sketch plane it is drawn on: no
    // constraint of the angle, so the lines are as free as without them.
    [Fact]
    public void TheOrdinaryReferencesOfALineDoNotHoldIt()
    {
        const int owner = 9, workPlane = 90;
        var records = WithV();
        records = records with
        {
            Referrers =
            [
                .. records.Referrers, new(Sketch, "VarSketch", "Sketch.m_sketchPlaneId", workPlane),
                .. new[] { Left, Right, Down }.SelectMany(line => new FamilyReferrer[]
                {
                    new(line, "CurveElem", "Element.m_famId", owner), new(line, "CurveElem", "Element.m_assocLevelId", Level),
                    new(line, "CurveElem", "SketchMembership.GroupMembership.m_groupId", Sketch),
                    new(line, "CurveElem", "CurveElem.m_sketchPlaneId", workPlane),
                }),
            ],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 4, [101] = 5 });
        Assert.Null(solution.Refusal);
        Assert.Equal(5, solution.Positions![model!.Extrusions.Single().End], 1e-9);
    }

    // A length holds the depth of the apex: the angle of one of the lines is then held by the sides alone, and holds them.
    [Fact]
    public void AnAngleWithNoCoordinateLeftIsRefused() => AssertRefused(WithV()
        .Add(SyntheticFamily.Linear(Membership, 2, 12, [(Level, 0, -1), (Left, 0, 1)], [1], [-1], [1.5]))
        .Add(new FamilyReferrer(Membership, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Left)),
        "unrecognized-reference", "AngularDim 74");

    // What stands on a work plane through one of the lines turns with it.
    [Fact]
    public void AnAngleOfALineAWorkPlaneGoesThroughIsRefused() => AssertRefused(
        WithV().Add(new FamilyReferrer(Membership, "SketchPlane", "GeomOnPlaneRef.GeomRef.m_elemId", Left)),
        "unrecognized-reference", "AngularDim 74");

    // The angle read is not the one the lines stand at: what it measures is not what it is taken for.
    [Fact]
    public void AnAngleTheStoredLinesDoNotMakeIsRefused() =>
        AssertRefused(WithV(Math.PI / 6), "unrecognized-reference", "AngularDim 74");

    // A line of the profile of a form is a line of the model, whatever else it is held to.
    [Fact]
    public void ALineOfAProfileIsNotApart()
    {
        var records = SyntheticFamily.Leaf() with
        {
            Constraints = [.. SyntheticFamily.Leaf().Constraints, new(40, "VarSketchDistConstrObj")],
            Dimensions = [.. SyntheticFamily.Leaf().Dimensions, SyntheticFamily.Alignment(72, 2, (Level, 0, -1), (41, 0, 0))],
        };
        AssertRefused(records, "unrecognized-reference", "VarSketchDistConstrObj of sketch 40");
    }

    // The line is held to a plane that moves, so it is a line of the model; a constraint that holds its length at the length it is
    // drawn at (1) puts its end at that distance from its start, whatever moves the start.
    private static FamilyRecords WithHeldLength(double? distance, int? curve = Line) => WithLine(Top, Centre) with
    {
        Constraints = [.. SyntheticFamily.Leaf().Constraints, new(Sketch, "VarSketchDistConstrObj", curve, Distance: distance)],
        SketchPlanes = new Dictionary<int, FamilySketchPlane> { [Sketch] = new([0, 0, 1], null) },
    };

    [Fact]
    public void ALengthHeldAtTheDrawnLengthKeepsTheEndAtThatDistanceFromTheStart()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithHeldLength(1));

        Assert.Null(refusal);
        Assert.Contains(model!.Equations, e => e.SourceElementId == Line && e.Terms.Count == 2 && e.Constant == 1);
    }

    // A length that is not the drawn one is not what the file shows: nothing says which end the sketch moves.
    [Fact]
    public void ALengthHeldAtAnotherLengthThanTheDrawnOneIsRefused() =>
        AssertRefused(WithHeldLength(2), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // A constraint that names no line holds nothing that is known.
    [Fact]
    public void ALengthThatNamesNoLineIsRefused() =>
        AssertRefused(WithHeldLength(1, null), "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");

    // Two lengths of one line may disagree: only one is read.
    [Fact]
    public void TwoLengthsOfOneLineAreRefused()
    {
        var records = WithHeldLength(1) with
        {
            Constraints = [.. WithHeldLength(1).Constraints, new(Sketch, "VarSketchDistConstrObj", Line, Distance: 1)],
        };
        AssertRefused(records, "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");
    }

    // The turned line again, in a sketch that also holds the length the file draws it at: that constraint is no relation the free end
    // is known to ignore (it may be what the sketch moves), so the end is no free one and the family is refused.
    [Fact]
    public void ALengthTheSketchHoldsBesideAFreeEndIsRefused()
    {
        var records = WithTurnedLine();

        AssertRefused(records with
        {
            Constraints = [.. SyntheticFamily.Leaf().Constraints, new(Sketch, "VarSketchDistConstrObj", Line, Distance: 1)],
        }, "unrecognized-reference", "VarSketchDistConstrObj of sketch 71");
    }
}
