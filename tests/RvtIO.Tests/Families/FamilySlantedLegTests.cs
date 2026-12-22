using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A sweep whose path has a leg along no axis of its plane, rounded by an arc tangent to it and to the leg along an axis
/// that the profile stands on. The shape is checked against a closed form that does not read the sweep: the area of the profile
/// times the lengths of the legs less their setbacks, and the arc as the facets it is cut into, each a triangle of the centre,
/// so that a facet adds half the sine of its angle times the difference of the squares of the two distances of the profile from
/// the centre.</summary>
public class FamilySlantedLegTests
{
    private const double Radius = 0.3, Reach = 1.5, Up = 1;
    private const double CentreA = 0.1, Rho = 0.05;

    // The path in the plane XZ (normal Y): a leg up from (-1, 0) to the corner (-1, 1) and a leg of the length 1.5 that turns by
    // `degrees` from it, toward +X for a positive sign and -X for a negative one. With slantedFirst the path runs the other way.
    private static double[][] Path(double degrees, int sign, bool slantedFirst)
    {
        double turn = degrees * Math.PI / 180;
        double[][] points = [[-1, 0], [-1, Up], [-1 + sign * Reach * Math.Sin(turn), Up + Reach * Math.Cos(turn)]];
        return slantedFirst ? [.. points.AsEnumerable().Reverse()] : points;
    }

    // The same path with legs a hundred thousand feet long, so that the setback of an arc at a turn near a half still leaves them a length.
    private static double[][] Long(double degrees, int sign)
    {
        double turn = degrees * Math.PI / 180;
        return [[-1, 0], [-1, 1e5], [-1 + sign * 1e5 * Math.Sin(turn), 1e5 + 1e5 * Math.Cos(turn)]];
    }

    /// <summary>The sweep of a circle of the radius <see cref="Rho"/> whose centre is <see cref="CentreA"/> to the left of the leg it
    /// stands on, along the path, and the positions of its variables.</summary>
    private static (FamilySweep Sweep, double[] Positions) Make(double[][] points, double radius, bool slantedFirst)
    {
        var (sweep, positions, _, _) = Parts(points, radius, slantedFirst);
        return (sweep, positions);
    }

    /// <summary>The sweep as <see cref="Make"/> makes it, a family of it whose arc has the radius of the parameter
    /// <paramref name="radiusParameter"/> and whose free end stands where the parameter <paramref name="endParameter"/> says (its
    /// coordinate along the held axis), and the type that gives the parameters the values the sweep has.</summary>
    internal static (FamilyModel Model, (long Id, double Value)[] Saved) Family(double degrees, int sign, bool slantedFirst,
        long radiusParameter, long endParameter)
    {
        var (sweep, positions, radius, end) = Parts(Path(degrees, sign, slantedFirst), Radius, slantedFirst);
        var model = new FamilyModel([.. positions.Select((value, index) => new FamilyVariable(value, index != radius && index != end))],
            [new([new(radius, 1)], radiusParameter, 1, 0, 70), new([new(end, 1)], endParameter, 1, 0, 71, IsOffset: true)], [])
        {
            Sweeps = [sweep],
        };
        return (model, [(radiusParameter, positions[radius]), (endParameter, positions[end])]);
    }

    private static (FamilySweep Sweep, double[] Positions, int Radius, int End) Parts(double[][] points, double radius, bool slantedFirst)
    {
        var positions = new List<double>();
        int Variable(double value)
        {
            positions.Add(value);
            return positions.Count - 1;
        }
        FamilyVertex Whole(double x, double z) => new(Variable(x), Variable(0), Variable(z));
        int slant = slantedFirst ? 0 : 1, on = 1 - slant;
        // The leg along the axis has one x at both its corners; the corner of the two legs has no z of its own.
        int yVariable = Variable(0), xVariable = Variable(points[1][0]);
        int axisEnd = slantedFirst ? 2 : 0, freeEnd = slantedFirst ? 0 : 2;
        var path = new FamilyVertex[3];
        path[axisEnd] = new(xVariable, yVariable, Variable(points[axisEnd][1]));
        // The coordinate that the line gives is the variable of the one that holds the corner, as a model has it.
        path[1] = new(xVariable, yVariable, xVariable);
        int endVariable = Variable(points[freeEnd][0]);
        path[freeEnd] = new(endVariable, yVariable, endVariable);
        var line = new FamilySlant(Whole(points[1][0], points[1][1]), Whole(points[freeEnd][0], points[freeEnd][1]), 0, 0);
        FamilyStep Step(double[] from, double[] to) =>
            Math.Abs(to[0] - from[0]) >= Math.Abs(to[1] - from[1]) ? new(0, Math.Sign(to[0] - from[0])) : new(2, Math.Sign(to[1] - from[1]));
        var steps = new[] { Step(points[0], points[1]), Step(points[1], points[2]) };
        var side = FamilySweepBuilder.Side(1, steps[on]);
        int u = side.Axis, v = 1;
        double[] centre = [0, 0, 0];
        centre[side.Axis] = points[1][0] + side.Way * CentreA;
        int centreU = Variable(centre[u]), centreV = Variable(centre[v]), rho = Variable(Rho);
        double[] east = [0, 0, points[axisEnd][1]], west = [0, 0, points[axisEnd][1]];
        east[u] = centre[u] + Rho;
        west[u] = centre[u] - Rho;
        var loop = new List<FamilyVertex> { new(Variable(east[0]), Variable(east[1]), Variable(east[2])),
            new(Variable(west[0]), Variable(west[1]), Variable(west[2])) };
        FamilyArcSegment?[] halves = [new(centreU, centreV, rho, 1, 0, 2, 12), new(centreU, centreV, rho, 1, 2, 2, 12)];
        int radiusVariable = Variable(radius);
        var sweep = new FamilySweep(1, 1, path, steps, false, on, [loop], null, null, [halves])
        {
            Bends = [-1, radiusVariable, -1],
            Slants = slantedFirst ? [line, null] : [null, line],
        };
        return (sweep, [.. positions], radiusVariable, endVariable);
    }

    private static double Expected(double[][] points, double radius)
    {
        double[] first = Unit(points[0], points[1]), second = Unit(points[1], points[2]);
        double cross = first[0] * second[1] - first[1] * second[0], dot = first[0] * second[0] + first[1] * second[1];
        // A goes to the left of the travel, which in the plane XZ (seen with Y away) is the inside of the arc when the path turns
        // that way: the side of the normal of the plane crossed with the run, (dz, -dx).
        double inside = Math.Sign(second[0] * first[1] - second[1] * first[0]);
        double turn = Math.Atan2(Math.Abs(cross), dot), setback = radius * Math.Tan(turn / 2);
        int divisions = FamilySweepBuilder.Divisions(turn);
        double section = 360 * Rho * Rho * Math.Sin(2 * Math.PI / 720);
        double legs = Length(points[0], points[1]) + Length(points[1], points[2]) - 2 * setback;
        // Every facet of the arc is a wedge whose slices level with the axis are half the sine of its angle times the difference of
        // the squares of the two distances from the centre: the sine times the distance of the middle of the section, times its area.
        return section * (legs + divisions * Math.Sin(turn / divisions) * (radius - inside * CentreA));
    }

    private static double[] Unit(double[] from, double[] to) =>
        [(to[0] - from[0]) / Length(from, to), (to[1] - from[1]) / Length(from, to)];

    private static double Length(double[] from, double[] to) => Math.Sqrt(Math.Pow(to[0] - from[0], 2) + Math.Pow(to[1] - from[1], 2));

    [Theory]
    [InlineData(15, 1, false)]
    [InlineData(30, -1, false)]
    [InlineData(45, 1, false)]
    [InlineData(60, -1, false)]
    [InlineData(75, 1, false)]
    [InlineData(105, -1, false)]
    [InlineData(120, 1, false)]
    [InlineData(135, -1, false)]
    [InlineData(15, -1, true)]
    [InlineData(30, 1, true)]
    [InlineData(45, -1, true)]
    [InlineData(60, 1, true)]
    [InlineData(75, -1, true)]
    [InlineData(105, 1, true)]
    [InlineData(120, -1, true)]
    [InlineData(135, 1, true)]
    public void ALegAlongNoAxisIsSweptAsTheClosedFormSays(double degrees, int sign, bool slantedFirst)
    {
        var points = Path(degrees, sign, slantedFirst);
        var (sweep, positions) = Make(points, Radius, slantedFirst);

        Assert.True(FamilySweepBuilder.Holds(sweep, positions, positions));
        // ClosedSolid sees to it that the solid is closed.
        Assert.Equal(Expected(points, Radius), ClosedSolid.Volume(FamilySweepBuilder.Faces(sweep, positions, 720)), 1e-9);
    }

    [Theory]
    [InlineData(0.2, false)]
    [InlineData(0.6, false)]
    [InlineData(0.2, true)]
    [InlineData(0.6, true)]
    public void AnotherRadiusOfTheArcMovesTheLegsBackAndForth(double radius, bool slantedFirst)
    {
        var points = Path(50, 1, slantedFirst);
        var (sweep, positions) = Make(points, radius, slantedFirst);

        Assert.True(FamilySweepBuilder.Holds(sweep, positions, positions));
        Assert.Equal(Expected(points, radius), ClosedSolid.Volume(FamilySweepBuilder.Faces(sweep, positions, 720)), 1e-9);
    }

    [Fact]
    public void ALegThatRunsTheOtherWayThanSavedIsRefused()
    {
        var (sweep, saved) = Make(Path(45, 1, false), Radius, false);
        var (_, turnedAround) = Make([[-1, 0], [-1, Up], [-1 - Reach * Math.Sin(Math.PI / 4), Up - Reach * Math.Cos(Math.PI / 4)]], Radius, false);

        Assert.False(FamilySweepBuilder.Holds(sweep, turnedAround, saved));
    }

    [Fact]
    public void ACornerThatTurnsTheOtherWayThanSavedIsRefused()
    {
        var (sweep, saved) = Make(Path(45, 1, false), Radius, false);
        var (_, other) = Make(Path(45, -1, false), Radius, false);

        Assert.False(FamilySweepBuilder.Holds(sweep, other, saved));
    }

    [Theory]
    [InlineData(170, 0.01)]
    [InlineData(179.9999, 0.01)]
    [InlineData(0, 0.1)]
    public void ATurnOfHalfATurnOrOfNoneIsRefused(double degrees, double radius)
    {
        var (sweep, saved) = Make(Path(45, 1, false), radius, false);
        var (_, turned) = Make(Path(degrees, 1, false), radius, false);

        // No arc rounds a turn of half a turn, and a leg along the held axis has no corner at the place the line meets that one.
        Assert.False(FamilySweepBuilder.Holds(sweep, turned, saved));
    }

    [Fact]
    public void ALegShorterThanTheSetbackOfItsArcIsRefused()
    {
        var (sweep, saved) = Make(Path(45, 1, false), Radius, false);
        var (_, big) = Make(Path(45, 1, false), 6, false);

        Assert.False(FamilySweepBuilder.Holds(sweep, big, saved));
    }

    // Each check of the legs that run along no axis is tried alone: what the others would refuse as well is left holding, so that
    // taking one away shows in these.
    [Fact]
    public void ATurnOfAlmostAHalfTurnIsRefusedWhereTheLegsRunAsSavedAndTheArcFits()
    {
        var (sweep, saved) = Make(Long(175, 1), Radius, false);
        var (_, turned) = Make(Long(179.99, 1), Radius, false);

        Assert.True(FamilySweepBuilder.Holds(sweep, saved, saved));
        Assert.False(FamilySweepBuilder.Holds(sweep, turned, saved));
    }

    [Fact]
    public void ACornerThatTurnsTheOtherWayIsRefusedWhereTheLegRunsTheWayItDidAndTheArcFits()
    {
        var (sweep, saved) = Make(Path(10, 1, false), Radius, false);
        var (_, other) = Make(Path(10, -1, false), Radius, false);

        Assert.True(FamilySweepBuilder.Holds(sweep, saved, saved));
        Assert.False(FamilySweepBuilder.Holds(sweep, other, saved));
    }

    [Fact]
    public void ALegThatRunsTheOtherWayIsRefusedWhereTheCornerTurnsTheWayItDidAndTheArcFits()
    {
        var (sweep, saved) = Make(Long(64, 1), Radius, false);
        var (_, back) = Make(Long(174, 1), Radius, false);

        Assert.True(FamilySweepBuilder.Holds(sweep, saved, saved));
        Assert.False(FamilySweepBuilder.Holds(sweep, back, saved));
    }

    // A leg that leaves the one before it by 1e-11 of a turn is none that an arc rounds; the angle of the arc, which has to be above
    // the tolerance too, refuses it as well, so this is the behaviour and not the one guard.
    [Fact]
    public void ATurnOfNextToNoneIsRefusedWhereTheLineRunsAcrossTheHeldPlane()
    {
        var (sweep, saved) = Make(Path(45, 1, false), Radius, false);
        var (_, straight) = Make([[-1, 0], [-1, Up], [-1 + 1e-5, Up + 1e6]], Radius, false);

        Assert.False(FamilySweepBuilder.Holds(sweep, straight, saved));
    }

    // The end is held by a plane across z while the leg runs almost along x: the line meets that plane at no place a type can name,
    // a thousand times the length of the leg away.
    [Fact]
    public void ALineThatRunsAlmostAlongTheHeldPlaneOfAnEndIsRefused()
    {
        var (sweep, positions, _, end) = Parts(Path(90, 1, false), Radius, false);
        sweep = sweep with { Slants = [null, sweep.Slants[1]! with { HeldEnd = 2 }] };
        var line = sweep.Slants[1]!;
        // The line rises by 1e-7 over its run, and the end is half of that above its start.
        positions[line.To.Z] = positions[line.From.Z] + 1e-7;
        positions[end] = positions[line.From.Z] + 0.5e-7;

        Assert.False(FamilySweepBuilder.Holds(sweep, positions, positions));
    }
    [Fact]
    public void ALineThatTheEndMeetsAtNoFiniteCoordinateIsRefused()
    {
        var (sweep, positions, _, _) = Parts(Path(45, 1, false), Radius, false);
        var saved = positions.ToArray();
        // The z of the end of the line: the place its end is at is no number (the length of the leg, which is none then, refuses it\r\n        // as well).
        positions[sweep.Slants[1]!.To.Z] = double.PositiveInfinity;

        Assert.False(FamilySweepBuilder.Holds(sweep, positions, saved));
    }

    // The saved type has no leg left for the arc: the type is not told apart from it by the leg having a length of its own.
    [Fact]
    public void ALegThatTheSavedTypeLeftNoLengthIsRefusedWhateverTheTypeGives()
    {
        var (sweep, positions) = Make(Path(45, 1, false), Radius, false);
        var (_, big) = Make(Path(45, 1, false), 6, false);

        Assert.False(FamilySweepBuilder.Holds(sweep, positions, big));
    }

    // The line of a leg is a place of the leg: a variable that nothing holds there leaves the type undetermined, not drawn as saved.
    [Fact]
    public void ALineThatNothingPlacesIsUndetermined()
    {
        var (model, saved) = Family(45, 1, false, 1000, 1001);
        var values = saved.ToDictionary(value => value.Id, value => value.Value);
        Assert.Null(FamilySolver.Solve(model, values).Refusal);

        int from = model.Sweeps[0].Slants[1]!.From.X;
        var loose = model with { Variables = [.. model.Variables.Select((variable, i) => i == from ? variable with { Anchored = false } : variable)] };

        Assert.Equal("underdetermined", FamilySolver.Solve(loose, values).Refusal?.Code);
    }

    [Fact]
    public void ALegWithoutAnArcAtItsCornerIsNoLegTheModelMakes()
    {
        var (sweep, positions) = Make(Path(45, 1, false), Radius, false);
        var mitred = sweep with { Bends = [] };

        Assert.False(FamilySweepBuilder.Holds(mitred, positions, positions));
    }
}
