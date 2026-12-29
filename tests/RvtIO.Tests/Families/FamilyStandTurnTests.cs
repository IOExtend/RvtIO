using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An instance of a loaded family that stands on a cap of a revolution whose angle a parameter gives turns with that
/// angle about the axis of the revolution (<see cref="FamilyStandTurn"/>).</summary>
public class FamilyStandTurnTests
{
    private const int Revolution = 50, Instance = 60, Symbol = 61, Cap = 7, OtherCap = 8, Side = 9;
    private const long Angle = 110;

    // The cylinder of SyntheticRevolution (its axis is Z, its sketch plane is Y = 0 with the profile on +X) turned from 0 to a
    // quarter turn, the end angle given by the parameter 110, the caps 7 (start) and 8 (end) named by the history of its faces,
    // and an instance on the axis standing on the cap given.
    private static FamilyRecords Stood(int cap = OtherCap, double[]? origin = null, bool driven = true, int? edge = null)
    {
        var turned = SyntheticRevolution.Cylinder();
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

        var (basis, refusal) = turn.Turned(identity, new Dictionary<long, double> { [Angle] = given }, [.. model.Variables.Select(v => v.Stored)],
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

        var (basis, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], values, [.. model.Variables.Select(v => v.Stored)], model.Variables);

        Assert.Null(basis);
        Assert.Equal(new RvtFamilyRefusal(code, detail), refusal);
    }

    [Theory]
    [InlineData(2 * Math.PI)]
    public void ATypeThatTurnsTheRevolutionWholeLeavesTheInstanceNoCapToStandOn(double given)
    {
        var (model, _) = Built(Stood());
        var turn = model!.Placements.Single().Turn!;

        var (basis, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], new Dictionary<long, double> { [Angle] = given },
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

        var (basis, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], new Dictionary<long, double> { [Angle] = 1 }, moved, model.Variables);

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

        var (basis, refusal) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], new Dictionary<long, double> { [Angle] = given },
            [.. model.Variables.Select(v => v.Stored)], model.Variables);

        Assert.Null(basis);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "sweep of 50"), refusal);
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

            var (basis, refused) = turn.Turned([[1, 0, 0], [0, 1, 0], [0, 0, 1]], values, [.. model.Variables.Select(v => v.Stored)], model.Variables);
            Assert.Null(refused);
            // The vector of the end that moved, in the frame of the family, before and after.
            int across = turn.Across, normal = turn.Normal;
            double[] Vector(double[] end) { var v = new double[3]; v[across] = end[0]; v[normal] = end[1]; return v; }
            double[] carried = [.. Enumerable.Range(0, 3).Select(c => Vector(was).Select((x, k) => x * basis![k][c]).Sum())];
            Assert.Equal(Vector(is_)[across], carried[across], 9);
            Assert.Equal(Vector(is_)[normal], carried[normal], 9);
        }
    }
}
