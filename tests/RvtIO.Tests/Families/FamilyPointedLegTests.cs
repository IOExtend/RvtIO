using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A path in the plane XZ of a leg up, a leg that leans and starts at the top of the first one, and a leg along X, rounded
/// by an arc tangent to the second and the third. The leaning leg has no end of its own: it runs from the corner to the tangent
/// point of the circle of the arc, the side of the tangent being the one the file draws. The volume of a circle swept along it is
/// checked against a closed form that does not read the sweep: the area of the profile times the lengths of the legs less their
/// setbacks, and the arc as the facets it is cut into.</summary>
public class FamilyPointedLegTests
{
    private const double Radius = 0.3, Rho = 0.05, Top = 1, Floor = 0.2, Reach = 1.5;

    // The path of a circle of the radius Rho: P0 = (0, 0), A = (0, Top), the arc of the radius Radius whose centre is
    // (centreX, Floor + Radius) held tangent to the leg along X at the height Floor, and the end (Reach, Floor).
    private static (FamilySweep Sweep, double[] Positions) Make(double centreX, int side, double top = Top)
    {
        var positions = new List<double>();
        int Variable(double value)
        {
            positions.Add(value);
            return positions.Count - 1;
        }
        int y = Variable(0), x = Variable(0), floor = Variable(Floor), end = Variable(Reach), radius = Variable(Radius);
        FamilyVertex Whole(double px, double pz) => new(Variable(px), Variable(0), Variable(pz));
        // The corner at the top has a dummy z, the line holds it; the corner of the two lower legs has a dummy x for the same reason.
        var path = new FamilyVertex[] { new(x, y, Variable(0)), new(x, y, x), new(floor, y, floor), new(end, y, floor) };
        var line = new FamilySlant(Whole(0, top), Whole(0, top), 0, 2) { Tangent = new FamilySlantTangent(Whole(centreX, Floor + Radius), radius, side) };
        var steps = new FamilyStep[] { new(2, 1), new(2, -1), new(0, 1) };
        var plane = FamilySweepBuilder.Side(1, steps[0]);
        int u = plane.Axis, v = 1;
        double[] centre = [0, 0, 0], east = [0, 0, 0], west = [0, 0, 0];
        east[u] = Rho;
        west[u] = -Rho;
        int centreU = Variable(centre[u]), centreV = Variable(centre[v]), rho = Variable(Rho);
        var loop = new List<FamilyVertex> { new(Variable(east[0]), Variable(east[1]), Variable(east[2])),
            new(Variable(west[0]), Variable(west[1]), Variable(west[2])) };
        FamilyArcSegment?[] halves = [new(centreU, centreV, rho, 1, 0, 2, 12), new(centreU, centreV, rho, 1, 2, 2, 12)];
        var sweep = new FamilySweep(1, 1, path, steps, false, 0, [loop], null, null, [halves])
        {
            Bends = [-1, -1, radius, -1],
            Slants = [null, line, null],
        };
        return (sweep, [.. positions]);
    }

    // The tangent point from the corner found by the angle (the point of the circle where the radius is square to the line to the
    // corner), the corner of the leaning line and the height of the leg along X, and the turn there.
    private static double Expected(double centreX)
    {
        double wx = -centreX, wz = Top - Floor - Radius, far = Math.Sqrt(wx * wx + wz * wz);
        double aim = Math.Atan2(wz, wx), touch = aim + Math.Acos(Radius / far);
        double[] tangent = [centreX + Radius * Math.Cos(touch), Floor + Radius + Radius * Math.Sin(touch)];
        double slope = (Top - tangent[1]) / tangent[0];
        double corner = (Top - Floor) / slope, turn = Math.Atan(slope), setback = Radius * Math.Tan(turn / 2);
        int divisions = FamilySweepBuilder.Divisions(turn);
        double section = 360 * Rho * Rho * Math.Sin(2 * Math.PI / 720);
        double lean = Math.Sqrt(corner * corner + (Top - Floor) * (Top - Floor)) - setback;
        return section * (Top + lean + (Reach - corner - setback) + divisions * Math.Sin(turn / divisions) * Radius);
    }

    [Theory]
    [InlineData(0.8)]
    [InlineData(0.5)]
    [InlineData(1.1)]
    public void ALegThatRunsToTheTangentPointOfItsArcIsSweptAsTheClosedFormSays(double centreX)
    {
        var (sweep, positions) = Make(centreX, -1);

        Assert.True(FamilySweepBuilder.Holds(sweep, positions, positions));
        Assert.Equal(Expected(centreX), ClosedSolid.Volume(FamilySweepBuilder.Faces(sweep, positions, 720)), 1e-9);
    }

    // A corner on or inside the circle has no tangent.
    [Theory]
    [InlineData(0.1, 0.55)]
    [InlineData(0.3, 0.5)]
    public void ACornerOnOrInsideTheCircleIsRefused(double centreX, double top)
    {
        var (sweep, saved) = Make(0.8, -1);
        var (_, inside) = Make(centreX, -1, top);

        Assert.False(FamilySweepBuilder.Holds(sweep, inside, saved));
    }

    // The other tangent of the same circle leaves the corner the other way round the circle: the turn there is not the saved one.
    [Fact]
    public void ATangentOnTheOtherSideOfTheCircleIsNotTheSavedOne()
    {
        var (sweep, saved) = Make(0.8, -1);
        var (_, other) = Make(0.8, 1);

        Assert.NotEqual(Expected(0.8), ClosedSolid.Volume(FamilySweepBuilder.Faces(sweep, other, 720)));
    }

    private const long RadiusLabel = 801, CentreLabel = 802, TopLabel = 803;

    // The radius, the place of the centre of the arc along X and the height of the corner are labels of the family.
    private static FamilyModel Labelled(out (long Id, double Value)[] saved)
    {
        var (sweep, positions) = Make(0.8, -1);
        var line = sweep.Slants[1]!;
        int radius = line.Tangent!.Radius, centre = line.Tangent.Centre.X, top = line.From.Z;
        saved = [(RadiusLabel, Radius), (CentreLabel, 0.8), (TopLabel, Top)];
        return new FamilyModel([.. positions.Select((value, index) => new FamilyVariable(value, index != radius && index != centre && index != top))],
            [new([new(radius, 1)], RadiusLabel, 1, 0, 70), new([new(centre, 1)], CentreLabel, 1, 0, 71), new([new(top, 1)], TopLabel, 1, 0, 72)], [])
        {
            Sweeps = [sweep],
        };
    }

    // The page puts the tangent point as C# does, and refuses the types where the corner is on the circle as C# does.
    [SkippableFact]
    public void ATangentLegIsComputedAsInCSharp()
    {
        var model = Labelled(out var saved);
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model), saved,
            [(RadiusLabel, 0.25), (CentreLabel, 0.8), (TopLabel, 1.1)], [(RadiusLabel, 0.3), (CentreLabel, 1.1), (TopLabel, 1)],
            [(RadiusLabel, 0.3), (CentreLabel, 0.3), (TopLabel, 0.5)], [(RadiusLabel, 0.3), (CentreLabel, 0.1), (TopLabel, 0.55)]);

        Assert.Equal(["", "", "", "degenerate-geometry", "degenerate-geometry"], codes);
    }
}
