using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An instance of a loaded family that stands on a cap of a revolution whose angle a parameter gives turns with that
/// angle about the axis of the revolution (<see cref="FamilyStandTurn"/>).</summary>
public class FamilyStandTurnTests
{
    private const int Revolution = 50, Instance = 60, Symbol = 61, Cap = 7, Side = 9;
    private const int OtherCap = 8;
    private const long Angle = 110;

    // The cylinder of SyntheticRevolution (its axis is Z, its sketch plane is Y = 0 with the profile on +X) turned from 0 to a
    // quarter turn, the end angle given by the parameter 110, the caps 7 (start) and 8 (end) named by the history of its faces,
    // and an instance on the axis standing on the cap given.
    private static FamilyRecords Stood(int cap = OtherCap, double[]? origin = null, bool driven = true, int? edge = null, double radius = 1)
    {
        var turned = SyntheticRevolution.Cylinder(radius);
        return turned with
        {
            Revolutions =
            [
                SyntheticRevolution.Turn() with
                {
                    StartAngle = 0, EndAngle = Math.PI / 2, CapFaces = new Dictionary<int, int> { [Cap] = 1, [OtherCap] = 2 },
                },
            ],
            Associations = driven ? [new(Revolution, (long)BuiltInParameter.REVOLUTION_END_ANGLE, Angle)] : [],
            Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            Instances =
            [
                new FamilyInstanceRecord(Instance, Symbol, Symbol, origin ?? [0, 0, 1], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], Revolution,
                    new(Revolution, edge ?? cap, -1), [0, 1, 0], Shown: true),
            ],
        };
    }

    private static (FamilyModel? Model, RvtFamilyRefusal? Refusal) Built(FamilyRecords records) => FamilyModelBuilder.Build(records);

    private static FamilyStandTurn TurnOf(FamilyRecords records)
    {
        var (model, refusal) = Built(records);
        Assert.Null(refusal);
        return Assert.Single(model!.Placements).Turn!;
    }

    [Fact]
    public void AnInstanceOnTheEndCapOfARevolutionWhoseEndAngleAParameterGivesTurnsWithIt()
    {
        var turn = TurnOf(Stood());

        Assert.Equal(Angle, turn.EndParameterId);
        Assert.Null(turn.StartParameterId);
        Assert.True(turn.AtEnd);
        // The axis of the revolution is Z and its sketch plane has the normal Y, so the turn is in X and Y, and the profile is on
        // the side +X of the axis, which a growing angle turns towards -Y.
        Assert.Equal((0, 1, -1), (turn.Across, turn.Normal, turn.Factor));
    }

    [Theory]
    [InlineData(Math.PI / 2)]
    [InlineData(Math.PI)]
    [InlineData(1.0)]
    public void TheBasisTurnsByTheChangeOfTheAngleFromTheStoredOne(double given)
    {
        double change = given - Math.PI / 2;
        var (model, _) = Built(Stood());
        var turn = model!.Placements.Single().Turn!;
        double[][] identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

        var (basis, _, refusal) = turn.Turned(identity, [], new Dictionary<long, double> { [Angle] = given }, [.. model.Variables.Select(v => v.Stored)],
            model.Variables);

        Assert.Null(refusal);
        // The turn in the plane of X and Y is by -change (the factor is -1), and Z is left alone.
        double cos = Math.Cos(change), sin = Math.Sin(-change);
        if (Math.Abs(cos) <= 1e-9) cos = 0;
        if (Math.Abs(sin) <= 1e-9) sin = 0;
        Assert.Equal(cos, basis![0][0], 12);
        Assert.Equal(sin, basis[0][1], 12);
        Assert.Equal(-sin, basis[1][0], 12);
        Assert.Equal(cos, basis[1][1], 12);
        Assert.Equal([0, 0, 1], basis[2]);
    }

    [Theory]
    [InlineData(0.0, "unsupported-construct", "sweep of 50")]
    [InlineData(3 * Math.PI, "unsupported-construct", "sweep of 50")]
    [InlineData(null, "underdetermined", "110")]
    public void ATypeThatGivesNoAngleOrNoTurnHasNoBasis(double? given, string code, string detail)
    {
        var (model, _) = Built(Stood());
        var turn = model!.Placements.Single().Turn!;
        var values = given is double value ? new Dictionary<long, double> { [Angle] = value } : [];

        var (basis, _, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [], values, [.. model.Variables.Select(v => v.Stored)], model.Variables);

        Assert.Null(basis);
        Assert.Equal(new RvtFamilyRefusal(code, detail), refusal);
    }

    [Theory]
    [InlineData(2 * Math.PI)]
    public void ATypeThatTurnsTheRevolutionWholeLeavesTheInstanceNoCapToStandOn(double given)
    {
        var (model, _) = Built(Stood());
        var turn = model!.Placements.Single().Turn!;

        var (basis, _, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [], new Dictionary<long, double> { [Angle] = given },
            [.. model.Variables.Select(v => v.Stored)], model.Variables);

        Assert.Null(basis);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "whole turn of revolution 50 that holds an instance"), refusal);
    }

    // The instance is carried only by a revolution that no type moves: a type that moves its profile is refused.
    [Fact]
    public void ATypeThatMovesTheRevolutionThatHoldsTheInstanceHasNoBasis()
    {
        var (model, _) = Built(Stood());
        var turn = model!.Placements.Single().Turn!;
        double[] moved = [.. model.Variables.Select(v => v.Stored + 0.5)];

        var (basis, _, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [], new Dictionary<long, double> { [Angle] = 1 }, moved, model.Variables);

        Assert.Null(basis);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "turn of revolution 50 that holds an instance"), refusal);
    }

    // The cap that does not move with the angle of a parameter, a face that is no cap, and an instance off the axis stand on
    // nothing that turns, which the file does not say how to follow.
    [Theory]
    [InlineData(Cap, true, "stand of instance 60", false)]
    [InlineData(Side, true, "stand of instance 60", false)]
    [InlineData(OtherCap, true, "stand of instance 60", true)]
    public void AnInstanceThatDoesNotStandOnTheAxisOnACapOfAnAngleAParameterGivesIsRefused(int cap, bool driven, string detail, bool offAxis)
    {
        var (model, refusal) = Built(Stood(cap, offAxis ? [0.5, 0, 1] : null, driven));

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    // Where no parameter gives an angle nothing is said to move the cap, and the reference to it is refused as before.
    [Fact]
    public void AnInstanceOnARevolutionWhoseAnglesNoParameterGivesIsStillRefused()
    {
        var (model, refusal) = Built(Stood(driven: false));

        Assert.Null(model);
        Assert.Equal(new RvtFamilyRefusal("unrecognized-reference", "reference of 60 to tag 8 of element 50"), refusal);
    }

    // The two angles of a revolution given by two parameters would turn the instance by one of them only where the cap says.
    [Fact]
    public void TheCapNamesTheAngleThatTurnsTheInstance()
    {
        var records = Stood(Cap) with
        {
            Associations = [new(Revolution, (long)BuiltInParameter.REVOLUTION_START_ANGLE, Angle + 1), new(Revolution, (long)BuiltInParameter.REVOLUTION_END_ANGLE, Angle)],
        };

        var turn = TurnOf(records);

        Assert.False(turn.AtEnd);
        Assert.Equal(Angle + 1, turn.StartParameterId);
        Assert.Equal(Angle, turn.EndParameterId);
    }

    // The caps are numbered for a turn that runs up from the start angle to the end angle: a type that gives an end angle below
    // the start angle turns the revolution the other way, and what the numbers name there was not seen.
    [Theory]
    [InlineData(-0.5)]
    [InlineData(-Math.PI)]
    public void ATypeThatTurnsTheRevolutionTheOtherWayHasNoBasis(double given)
    {
        var (model, _) = Built(Stood());
        var turn = model!.Placements.Single().Turn!;

        var (basis, _, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [], new Dictionary<long, double> { [Angle] = given },
            [.. model.Variables.Select(v => v.Stored)], model.Variables);

        Assert.Null(basis);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "sweep of 50"), refusal);
    }

    // An instance in the sketch plane, off the axis, on the end cap of a turn that the file runs down from a quarter turn to none:
    // the cap, and the instance with it, turn about the axis, so its origin turns as its basis does.
    internal static FamilyRecords OffAxis(double[]? origin = null, double radius = 1)
    {
        var records = Stood(OtherCap, origin ?? [0.5, 0, 1], radius: radius);
        return records with
        {
            Revolutions = [records.Revolutions![0] with { StartAngle = Math.PI / 2, EndAngle = 0 }],
        };
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(-Math.PI / 4)]
    [InlineData(0.0)]
    public void AnInstanceOffTheAxisTurnsAboutTheAxisWithTheCap(double given)
    {
        var (model, refusal) = Built(OffAxis());
        Assert.Null(refusal);
        var placement = Assert.Single(model!.Placements);
        var turn = placement.Turn!;
        Assert.NotNull(turn.Frame);
        double[] stored = [.. model.Variables.Select(v => v.Stored)];

        var (basis, origin, why) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], placement.Origin, new Dictionary<long, double> { [Angle] = given },
            stored, model.Variables);

        Assert.Null(why);
        // The turn is by the change of the end angle from the stored one, in the plane of the two axes, about the axis of the
        // revolution (the Z axis through the origin of the frame).
        double angle = turn.Factor * given, cos = Math.Cos(angle), sin = Math.Sin(angle);
        double[] start = [0.5, 0, 1], turned = [.. start];
        turned[turn.Across] = cos * start[turn.Across] - sin * start[turn.Normal];
        turned[turn.Normal] = sin * start[turn.Across] + cos * start[turn.Normal];
        Assert.Equal(turned[0], origin![0], 12);
        Assert.Equal(turned[1], origin[1], 12);
        Assert.Equal(1, origin[2], 12);
        Assert.Equal(cos, basis![0][turn.Across], 12);
    }

    // The instance is carried as far from the axis as the file has it: a revolution a type moves from the instance is not known.
    [Fact]
    public void ATypeThatMovesTheAxisFromTheInstanceOffItHasNoPlace()
    {
        var (model, _) = Built(OffAxis());
        var placement = model!.Placements.Single();
        double[] moved = [.. model.Variables.Select(v => v.Stored)];
        foreach (int variable in placement.Turn!.Frame!.Variables.Skip(2).Take(1)) moved[variable] += 0.25;

        var (basis, origin, why) = placement.Turn!.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], placement.Origin,
            new Dictionary<long, double> { [Angle] = -0.5 }, moved, model.Variables);

        Assert.Null(basis);
        Assert.Null(origin);
        Assert.Equal("unsupported-construct", why!.Code);
    }

    // An instance off the axis stands in the plane of the sketch: one off it is turned by the cap about no known point.
    [Fact]
    public void AnInstanceOffTheAxisAndOffTheSketchPlaneIsRefused()
    {
        var (model, refusal) = Built(OffAxis([0.5, 0.25, 1]));

        Assert.Null(model);
        Assert.Contains("stand of instance 60", refusal!.Detail);
    }

    [Fact]
    public void AnInstanceOffTheAxisOfALeaningRevolutionIsRefused()
    {
        var records = OffAxis([2.5, 0, 1]);
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line.IsRevolutionAxis ? line with { End = [1, 0, 2] } : line)],
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 31)],
        };

        var (model, refusal) = Built(records);

        Assert.Null(model);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "stand of instance 60"), refusal);
    }

    // The file stores a turn that runs down from the start angle: which cap the history numbers 1 is not known there.
    [Fact]
    public void AnInstanceOnARevolutionThatTheFileTurnsDownFromItsStartAngleIsRefused()
    {
        var records = Stood();
        records = records with { Revolutions = [records.Revolutions![0] with { StartAngle = 1.5, EndAngle = 0.3 }] };

        var (model, refusal) = Built(records);

        Assert.Null(model);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "stand of instance 60"), refusal);
    }

    // x' = sign * x[perm]: the cylinder of SyntheticRevolution moved by a turn or a mirror of the axes, so that its axis, the side
    // its profile stands on and the direction of the normal of its sketch plane take every value.
    private static double[] Map(double[] vector, int[] perm, int[] sign) => [.. Enumerable.Range(0, 3).Select(i => sign[i] * vector[perm[i]])];

    private static FamilyRecords Mapped(FamilyRecords records, int[] perm, int[] sign, bool axisBackwards)
    {
        double[] Along(double[] vector) => Map(vector, perm, sign);
        return records with
        {
            Lines = [.. records.Lines.Select(line => line with { Start = Along(line.Start), End = Along(line.End) })
                .Select(line => axisBackwards && line.IsRevolutionAxis ? line with { Start = line.End, End = line.Start } : line)],
            Planes = [.. records.Planes.Select(plane => plane with { Origin = Along(plane.Origin), Normal = Along(plane.Normal) })],
            Dimensions = [.. records.Dimensions.Select(dimension => dimension with { Axis = [.. Along(dimension.Axis).Select(Math.Abs)] })],
            Revolutions = [.. records.Revolutions!.Select(form => form with { PlaneOrigin = Along(form.PlaneOrigin), PlaneNormal = Along(form.PlaneNormal) })],
            Instances = [.. records.Instances!.Select(item => item with
            {
                Origin = Along(item.Origin), Basis = [.. Enumerable.Range(0, 3).Select(k => Along(item.Basis[k]))], HostNormal = Along(item.HostNormal!),
            })],
        };
    }

    // The unit vectors, from the axis, of the two ends of the turn at the bottom of the cylinder (the ring of radius 1 at the
    // coordinate 0 along the axis), in the two axes across the axis; the profile is a single quadrant of the circle at most.
    private static (double[] Low, double[] High) Ends(FamilyModel model, FamilyRevolution turned)
    {
        var positions = model.Variables.Select(v => v.Stored).ToArray();
        int axis = turned.Axis, across = 3 - axis - turned.Normal;
        double centre = positions[turned.AxisPosition];
        var ring = FamilyRevolutionBuilder.Faces(turned, positions, _ => 0).SelectMany(face => face.OuterVertices!)
            .Where(point => Math.Abs(point[axis]) < 1e-9 && Math.Abs(Math.Sqrt(Math.Pow(point[across] - centre, 2) + Math.Pow(point[turned.Normal], 2)) - 1) < 1e-9)
            .Select(point => new[] { point[across] - centre, point[turned.Normal] }).ToList();
        double middle = Math.Atan2(ring.Sum(p => p[1] / Math.Sqrt(p[0] * p[0] + p[1] * p[1])), ring.Sum(p => p[0] / Math.Sqrt(p[0] * p[0] + p[1] * p[1])));
        double Away(double[] p) => Math.IEEERemainder(Math.Atan2(p[1], p[0]) - middle, 2 * Math.PI);
        return (ring.MinBy(Away)!, ring.MaxBy(Away)!);
    }

    public static IEnumerable<object[]> Moves()
    {
        int[][] perms = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        foreach (var perm in perms)
            for (int signs = 0; signs < 8; signs++)
                foreach (bool atEnd in new[] { false, true })
                    yield return [perm, new[] { signs & 1, signs >> 1 & 1, signs >> 2 & 1 }.Select(bit => 1 - 2 * bit).ToArray(), atEnd, ((signs + perm[0]) & 1) == 1];
    }

    // The instance stands on a cap that a parameter turns, on the axis; its basis turns about the axis as the cap does: the radial
    // of the cap as the mesh of the revolution has it, before and after the parameter moves it, is carried over by the turn
    // (the revolution along each axis and against it, the profile on either side, the plane normal either way, a mirrored
    // instance, the start cap and the end cap).
    [Theory]
    [MemberData(nameof(Moves))]
    public void TheBasisTurnsAsTheCapOfTheMeshDoes(int[] perm, int[] sign, bool atEnd, bool axisBackwards)
    {
        var plain = Stood(atEnd ? OtherCap : Cap);
        double start = 0.3, end = 1.5;
        var records = Mapped(plain with
        {
            Revolutions = [plain.Revolutions![0] with { StartAngle = start, EndAngle = end }],
            Associations = [new(Revolution, (long)(atEnd ? BuiltInParameter.REVOLUTION_END_ANGLE : BuiltInParameter.REVOLUTION_START_ANGLE), Angle)],
        }, perm, sign, axisBackwards);
        var (model, refusal) = Built(records);
        Assert.Null(refusal);
        var turn = Assert.Single(model!.Placements).Turn!;
        var form = Assert.Single(model.Revolutions);
        var stored = Ends(model, form);

        foreach (double given in atEnd ? new[] { 0.9, 2.3 } : new[] { 0.1, 0.8 })
        {
            var values = new Dictionary<long, double> { [Angle] = given };
            var (moved, why) = form.TurnedBy(values);
            Assert.Null(why);
            var now = Ends(model, moved!);
            // The end that moved is the one the other mesh does not have.
            bool Same(double[] a, double[] b) => Math.Abs(a[0] - b[0]) < 1e-9 && Math.Abs(a[1] - b[1]) < 1e-9;
            double[][] before = [stored.Low, stored.High], after = [now.Low, now.High];
            var lost = before.Where(end => !after.Any(other => Same(end, other))).ToList();
            var gained = after.Where(end => !before.Any(other => Same(end, other))).ToList();
            Assert.Single(lost);
            Assert.Single(gained);
            double[] was = lost[0], is_ = gained[0];

            var (basis, _, refused) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [], values, [.. model.Variables.Select(v => v.Stored)], model.Variables);
            Assert.Null(refused);
            // The vector of the end that moved, in the frame of the family, before and after.
            int across = turn.Across, normal = turn.Normal;
            double[] Vector(double[] end) { var v = new double[3]; v[across] = end[0]; v[normal] = end[1]; return v; }
            double[] carried = [.. Enumerable.Range(0, 3).Select(c => Vector(was).Select((x, k) => x * basis![k][c]).Sum())];
            Assert.Equal(Vector(is_)[across], carried[across], 9);
            Assert.Equal(Vector(is_)[normal], carried[normal], 9);
        }
    }

    // An instance off the axis whose image is aligned to a line that a label turns: the frame is four variables (where it stands and
    // where the axis stands, across and along the sketch plane), the line starts at the variables 4 and 5, the instance at 0, 1 and 6.
    private const long LineLabel = 120;
    private static readonly FamilyVariable[] FrameVariables = [.. new double[] { 1, 0, 0, 0, 0, 0, 5 }.Select(stored => new FamilyVariable(stored, true))];

    private static FamilyStandTurn Imaged() => new(Revolution, null, Math.PI / 2, Angle, 0, true, 0, 1, 1)
    {
        Frame = new(0, 1, 2, 3), LineParameterId = LineLabel, LineStored = 0, LineStart = (4, 5), ImageTag = 7,
    };

    private static (double[][]? Basis, double[]? Origin, RvtFamilyRefusal? Refusal) TurnedAt(FamilyStandTurn turn, double angle, double label,
        double[]? positions = null) =>
        turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [0, 1, 6], new Dictionary<long, double> { [Angle] = angle, [LineLabel] = label },
            positions ?? [.. FrameVariables.Select(variable => variable.Stored)], FrameVariables);

    // The turn of the cap is the change of the end angle; the instance off the axis is carried about the axis by it.
    [Fact]
    public void TheAngleOfAnInstanceOffTheAxisIsTheChangeOfTheEndAngleAndTheOriginMovesBy()
    {
        var turn = Imaged();

        var (angle, refusal) = turn.AngleOf(new Dictionary<long, double> { [Angle] = -0.5, [LineLabel] = 0.5 });
        Assert.Null(refusal);
        Assert.Equal(-0.5, angle, 12);
        // A quarter turn carries (1, 0) to (0, 1) about the axis at the origin, and the height stays.
        double[] moved = turn.OriginMoved([0, 1, 6], [.. FrameVariables.Select(variable => variable.Stored)], Math.PI / 2);
        Assert.Equal(-1, moved[0], 12);
        Assert.Equal(1, moved[1], 12);
        Assert.Equal(0, moved[2], 12);
    }

    [Theory]
    [InlineData(null, 0.5, "underdetermined", "110")]
    [InlineData(-0.5, null, "underdetermined", "120")]
    [InlineData(2.0, 0.5, "unsupported-construct", "sweep of 50")]
    [InlineData(Math.PI / 2 - 2 * Math.PI, 0.5, "unsupported-construct", "whole turn of revolution 50 that holds an instance")]
    [InlineData(-2 * Math.PI, 0.5, "unsupported-construct", "sweep of 50")]
    public void ATypeThatGivesTheTurnNoValueOrNoSenseHasNoAngle(double? given, double? label, string code, string detail)
    {
        var values = new Dictionary<long, double>();
        if (given is double angle) values[Angle] = angle;
        if (label is double line) values[LineLabel] = line;

        Assert.Equal(new RvtFamilyRefusal(code, detail), Imaged().AngleOf(values).Refusal);
    }

    // The line the instance is aligned to is turned by its label, against the turn of the cap: any other label would turn the
    // instance off the cap through the alignment.
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 5e-7, false)]
    [InlineData(-5e-7, 5e-7, true)]
    [InlineData(5e-7, -5e-7, false)]
    [InlineData(2e-6, -2e-6, false)]
    [InlineData(-0.5, 0.5, true)]
    [InlineData(-0.5, 0.5000000000000001, true)]
    [InlineData(-0.5, 0.5000005, false)]
    [InlineData(-0.5, 0.500002, false)]
    [InlineData(-0.5, 0.4, false)]
    [InlineData(-0.5, 0.0, false)]
    [InlineData(0.5, -0.5, false)]
    public void TheLabelOfTheLineMustTurnItAsFarAsTheCapTurns(double end, double label, bool holds)
    {
        var (basis, origin, refusal) = TurnedAt(Imaged(), end, label);

        if (holds) { Assert.Null(refusal); Assert.NotNull(basis); Assert.NotNull(origin); }
        else Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "angle 120 that turns a line of an instance"), refusal);
    }

    // The line turns about its start: it turns with the cap only where it starts at the axis, once the type turns it at all.
    [Fact]
    public void ALineThatDoesNotStartAtTheAxisIsHeldOnlyWhereTheTypeTurnsNothing()
    {
        double[] off = [1, 0, 0, 0, 0.25, 0, 5];
        var turn = Imaged();

        var (_, _, turned) = TurnedAt(turn, -0.5, 0.5, off);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "turn of revolution 50 that holds an instance"), turned);
        // The label of the saved type turns nothing, so the place of the start is of no matter.
        Assert.Null(TurnedAt(turn, 0, 0, off).Refusal);
    }

    // The instance stands where the file has it from the axis and the sketch plane: a type that moves one from the other is refused.
    [Fact]
    public void AnInstanceThatATypeMovesFromTheAxisIsRefused()
    {
        double[] apart = [1.25, 0, 0, 0, 0, 0, 5];

        var (_, _, refusal) = TurnedAt(Imaged(), 0, 0, apart);

        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "turn of revolution 50 that holds an instance"), refusal);
    }
}
