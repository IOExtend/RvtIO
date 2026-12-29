using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A sweep whose path has a leg along no axis that no arc rounds: its corners are places of their own, and it meets the
/// legs next to it at mitres. The shape is checked against a closed form that does not read the sweep: the area of the profile
/// (a circle cut into 720 facets) times the length of the path of its centre, which is the path moved aside by the distance of the
/// centre from it, each corner at the meeting of the two moved legs.</summary>
public class FamilyOwnLegTests
{
    private const double Rho = 0.05, Aside = 0.1;
    private const long Reach = 901, Top = 902;

    // The side a profile goes to, across the leg in the plane XZ: (dz, -dx) of its run.
    private static double[] Side(double[] from, double[] to)
    {
        double dx = to[0] - from[0], dz = to[1] - from[1], length = Math.Sqrt(dx * dx + dz * dz);
        return [dz / length, -dx / length];
    }

    // The length of the path moved aside by Aside, with its corners where the moved legs meet.
    private static double AsideLength(double[][] points, bool closed)
    {
        int count = points.Length, legs = closed ? count : count - 1;
        double[] Along(int leg) => [points[(leg + 1) % count][0] - points[leg][0], points[(leg + 1) % count][1] - points[leg][1]];
        double[] Moved(int leg) => [points[leg][0] + Aside * Side(points[leg], points[(leg + 1) % count])[0],
            points[leg][1] + Aside * Side(points[leg], points[(leg + 1) % count])[1]];
        // The point where the moved leg before meets the moved leg after the corner.
        double[] Meet(int before, int after)
        {
            var (p, d, q, e) = (Moved(before), Along(before), Moved(after), Along(after));
            double t = ((q[0] - p[0]) * e[1] - (q[1] - p[1]) * e[0]) / (d[0] * e[1] - d[1] * e[0]);
            return [p[0] + t * d[0], p[1] + t * d[1]];
        }
        var corners = new List<double[]>();
        for (int corner = 0; corner < count; corner++)
        {
            bool end = !closed && (corner == 0 || corner == count - 1);
            corners.Add(end ? Moved(corner == 0 ? 0 : legs - 1).Select((v, i) => corner == 0 ? v : v + Along(legs - 1)[i]).ToArray()
                : Meet((corner - 1 + legs) % legs, corner % legs));
        }
        double total = 0;
        for (int i = 0; i < legs; i++)
            total += Math.Sqrt(Math.Pow(corners[(i + 1) % count][0] - corners[i][0], 2) + Math.Pow(corners[(i + 1) % count][1] - corners[i][1], 2));
        return total;
    }

    private static double Expected(double[][] points, bool closed) =>
        360 * Rho * Rho * Math.Sin(2 * Math.PI / 720) * AsideLength(points, closed);

    // The corners in the plane XZ, as (x, z). Open: a leg up, the own leg up to the right, and a leg along +x that ends at x = top.
    // Closed: a leg up, a leg along +x, the own leg down to the left, which ends at x = reach, and a leg along -x.
    private static double[][] PointsOf(bool closed, double reach, double top) =>
        closed ? [[0, 0], [0, top], [3, top], [reach, 0]] : [[-1, 0], [-1, 1.5], [reach, 2.5], [top, 2.5]];

    // Builds the sweep (normal Y) with the profile, a circle, on the first leg, as far to the side of it as Aside, and the path with
    // an own leg between corners that are variables. Reach and Top are the parameters of the coordinates the corners move by.
    private static (FamilyModel Model, (long, double)[] Saved) Make(bool closed, double reach, double top)
    {
        var positions = new List<double>();
        var anchored = new List<bool>();
        int Variable(double value, bool fixedValue = true)
        {
            positions.Add(value);
            anchored.Add(fixedValue);
            return positions.Count - 1;
        }
        int y = Variable(0);
        var points = PointsOf(closed, reach, top);
        FamilyVertex[] path;
        FamilyStep[] steps;
        FamilySlant?[] slants;
        int reachVariable, topVariable;
        if (!closed)
        {
            // The legs along an axis share the coordinate across them; the own leg runs between its two corners and is held along x.
            int x0 = Variable(-1), z0 = Variable(0), z1 = Variable(1.5), z2 = Variable(2.5);
            int x2 = reachVariable = Variable(reach, false), x3 = topVariable = Variable(top, false);
            path = [new(x0, y, z0), new(x0, y, z1), new(x2, y, z2), new(x3, y, z2)];
            steps = [new(2, 1), new(0, 1), new(0, 1)];
            slants = [null, new FamilySlant(path[1], path[2], 0, 0, true), null];
        }
        else
        {
            // The own leg runs down from the third corner to the fourth and is held along z.
            int x0 = Variable(0), x2 = Variable(3), zA = Variable(0), zB = topVariable = Variable(top, false);
            int x3 = reachVariable = Variable(reach, false);
            path = [new(x0, y, zA), new(x0, y, zB), new(x2, y, zB), new(x3, y, zA)];
            steps = [new(2, 1), new(0, 1), new(2, -1), new(0, -1)];
            slants = [null, null, new FamilySlant(path[2], path[3], 2, 2, true), null];
        }
        var side = FamilySweepBuilder.Side(1, steps[0]);
        int u = side.Axis;
        double[] centre = [points[0][0], 0, points[0][1]];
        centre[u] += side.Way * Aside;
        int centreU = Variable(centre[u]), centreV = Variable(0), rho = Variable(Rho);
        double[] east = [centre[0], 0, centre[2]], west = [centre[0], 0, centre[2]];
        east[u] += Rho;
        west[u] -= Rho;
        var loop = new List<FamilyVertex>
        {
            new(Variable(east[0]), Variable(east[1]), Variable(east[2])), new(Variable(west[0]), Variable(west[1]), Variable(west[2])),
        };
        FamilyArcSegment?[] halves = [new(centreU, centreV, rho, 1, 0, 2, 12), new(centreU, centreV, rho, 1, 2, 2, 12)];
        var sweep = new FamilySweep(1, 1, path, steps, closed, 0, [loop], null, null, [halves]) { Slants = slants };
        var model = new FamilyModel([.. positions.Select((value, index) => new FamilyVariable(value, anchored[index]))],
            [new([new(reachVariable, 1)], Reach, 1, 0, 70), new([new(topVariable, 1)], Top, 1, 0, 71)], [])
        {
            Sweeps = [sweep],
        };
        return (model, [(Reach, reach), (Top, top)]);
    }

    private static double VolumeOf(FamilyModel model, params (long Id, double Value)[] type)
    {
        var solution = FamilySolver.Solve(model, type.ToDictionary(item => item.Id, item => item.Value));
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        return ClosedSolid.Volume(FamilySweepBuilder.Faces(model.Sweeps[0], solution.Positions!, 720));
    }

    [Theory]
    [InlineData(0.6, 3.2)]
    [InlineData(0.2, 3.2)]
    [InlineData(1.1, 2.7)]
    public void AnOpenPathWithALegThatNoArcRoundsIsSweptAsTheClosedFormSays(double reach, double top)
    {
        var (model, _) = Make(false, 0.6, 3.2);
        var points = PointsOf(false, reach, top);

        Assert.Equal(Expected(points, false), VolumeOf(model, (Reach, reach), (Top, top)), 1e-9);
    }

    [Theory]
    [InlineData(2.0, 1.2)]
    [InlineData(1.4, 1.2)]
    [InlineData(2.4, 0.9)]
    public void AClosedPathWithALegThatNoArcRoundsIsSweptAsTheClosedFormSays(double reach, double top)
    {
        var (model, _) = Make(true, 2.0, 1.2);
        var points = PointsOf(true, reach, top);

        Assert.Equal(Expected(points, true), VolumeOf(model, (Reach, reach), (Top, top)), 1e-9);
    }

    // Each check of the own leg is tried alone: what the others would refuse as well is left holding.
    [Fact]
    public void AnOwnLegThatRunsTheOtherWayThanSavedIsRefused()
    {
        var (model, saved) = Make(false, 0.6, 3.2);
        var positions = Solved(model, saved);
        var turned = positions.ToArray();
        // The far corner of the own leg moves to the left of its near corner.
        turned[model.Sweeps[0].Path[2].X] = -3;

        Assert.False(FamilySweepBuilder.Holds(model.Sweeps[0], turned, positions));
    }

    [Fact]
    public void ACornerAfterAnOwnLegThatTurnsTheOtherWayThanSavedIsRefused()
    {
        var (model, saved) = Make(false, 0.6, 3.2);
        var positions = Solved(model, saved);
        var down = positions.ToArray();
        // The last leg runs back from the far corner of the own leg instead of on.
        down[model.Sweeps[0].Path[3].X] = 0.3;

        Assert.True(FamilySweepBuilder.Holds(model.Sweeps[0], positions, positions));
        Assert.False(FamilySweepBuilder.Holds(model.Sweeps[0], down, positions));
    }

    [Fact]
    public void AnOwnLegCountsOnlyWhereTheSlantSaysSo()
    {
        var (model, saved) = Make(false, 0.6, 3.2);
        var positions = Solved(model, saved);
        var sweep = model.Sweeps[0];
        // The same leg as one that an arc has to round: with no arc it is no leg the model makes.
        var rounded = sweep with { Slants = [null, sweep.Slants[1]! with { Own = false }, null] };

        Assert.True(FamilySweepBuilder.Holds(sweep, positions, positions));
        Assert.False(FamilySweepBuilder.Holds(rounded, positions, positions));
    }

    [Fact]
    public void AnOwnLegThatNothingPlacesIsUndetermined()
    {
        var (model, saved) = Make(false, 0.6, 3.2);
        var from = model.Sweeps[0].Slants[1]!.From.X;
        var loose = model with { Variables = [.. model.Variables.Select((variable, i) => i == from ? variable with { Anchored = false } : variable)] };

        Assert.Equal("underdetermined", FamilySolver.Solve(loose, saved.ToDictionary(item => item.Item1, item => item.Item2)).Refusal?.Code);
    }

    private static double[] Solved(FamilyModel model, (long, double)[] type)
    {
        var solution = FamilySolver.Solve(model, type.ToDictionary(item => item.Item1, item => item.Item2));
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        return solution.Positions!;
    }

    private const long Width = SyntheticSweep.Width, Height = SyntheticSweep.Height, Depth = SyntheticSweep.Depth;

    /// <summary>The path of <see cref="SyntheticSweep.Round()"/>, up the left leg, along the top and down the right leg, whose right
    /// leg (63) runs along no axis: its top is where the top leg ends, and its foot is held by the level and by a plane at x = 1.5.
    /// No arc rounds it, so nothing but its two ends places it.</summary>
    internal static FamilyRecords Records() => SyntheticSweep.Round()
        .WithLine(63, line => line with { End = [1.5, 0, 0] }).Without(31)
        .Add(SyntheticFamily.Alignment(31, 0, (3, 0, -1), (63, 0, 0)))
        .Add(SyntheticFamily.Alignment(35, 0, (10, 0, -1), (63, 0, 1))) with
        {
            Planes = [.. SyntheticSweep.Round().Planes, new(10, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0], Pinned: true)],
        };

    private static double Volume(double width, double height) =>
        SyntheticSweep.Volume(SyntheticSweep.Faces(Records(), 720, (Width, width), (Height, height), (Depth, 0.2)));

    // The circle is on the left leg, so the mitres change nothing of its volume: the area times the three legs.
    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(1, 4)]
    public void ALegThatNoArcRoundsIsPlacedByTheRelationsOfItsEnds(double width, double height)
    {
        double legs = height + width + Math.Sqrt(Math.Pow(1.5 - width / 2, 2) + height * height);

        Assert.Equal(720 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 720) * legs, Volume(width, height), 1e-9);
    }

    // A relation to the whole of the leg places nothing of the corners the model has for it.
    [Fact]
    public void ARelationToTheWholeOfALegThatNoArcRoundsIsRefused() =>
        SyntheticSweep.AssertRefused(Records().Add(SyntheticFamily.Alignment(36, 0, (10, 0, -1), (63, 0, -1))), "unsupported-construct", "line 63 measured by 36");

    // A right angle between the leg that no arc rounds and its neighbour is one the corners of the leg do not keep.
    [Fact]
    public void APerpendicularConstraintNamingALegThatNoArcRoundsIsRefused()
    {
        var records = Records();

        SyntheticSweep.AssertRefused(records with { Constraints = [.. records.Constraints, new(60, "VarSketchLSegPerpToLSegConstrObj", 62, 63)] },
            "unrecognized-reference", "VarSketchLSegPerpToLSegConstrObj of sketch 60");
    }

    // The page computes the corners of a leg that no arc rounds, and refuses the types the leg does not hold in, as C# does.
    [SkippableFact]
    public void AnOwnLegIsComputedAsInCSharp()
    {
        foreach (bool closed in new[] { false, true })
        {
            var (model, saved) = Make(closed, closed ? 2.0 : 0.6, closed ? 1.2 : 3.2);
            var types = closed
                ? new[] { saved, [(Reach, 2.4), (Top, 0.9)], [(Reach, 1.4), (Top, 1.2)] }
                : new[] { saved, [(Reach, 0.2), (Top, 3.2)], [(Reach, 1.1), (Top, 2.7)], [(Reach, -3), (Top, 3.2)], [(Reach, 0.6), (Top, 0.3)] };
            var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model), types);

            Assert.Equal(closed ? ["", "", ""] : ["", "", "", "degenerate-geometry", "degenerate-geometry"], codes);
        }
    }
}
