using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Shapes that differ from the stored ones by a form the cut does not have (or has too many): the gate that decides
/// whether a joined shape with curved faces is the stored one must refuse every one that is more than a facet apart.</summary>
public class FamilyGateAttackTests
{
    private const double Mm = 1 / 304.8;

    private static GeoFace Face(ExactSurface? surface, params double[][] ring) =>
        new(ring[0], [0, 0, 1]) { OuterVertices = [.. ring], Surface = surface };

    // The gate of an instance of a loaded family (ElementMeshes): the planes the file stores, then its corners, then the cut's.
    private static bool Passes(List<GeoFace> built, List<GeoFace> stored) =>
        FamilySavedState.SameCut(built, stored, refaceted: true)
        && FamilySavedState.Farthest(built, stored, seams: true) <= FamilySavedState.CornerSlack
        && FamilySavedState.FarthestBeyond(built, stored) <= FamilySavedState.CornerSlack;

    private static readonly double Radius = 30 * Mm, Length = 100 * Mm;

    private static ExactSurface Round(double radius) =>
        ExactSurface.Cylinder([0, 0, 0], [0, 1, 0], [0, 0, 1], [1, 0, 0], radius)!;

    private static double[] At(double radius, double angle, double x) => [x, radius * Math.Cos(angle), radius * Math.Sin(angle)];

    // The side of a round about the X axis from angle from to angle to, in the steps given. Open at the ends: only its side is compared.
    private static List<GeoFace> Arc(double radius, double from, double to, int steps, ExactSurface? surface)
    {
        var faces = new List<GeoFace>();
        for (int i = 0; i < steps; i++)
        {
            double a = from + (to - from) * i / steps, b = from + (to - from) * (i + 1) / steps;
            faces.Add(Face(surface, At(radius, a, 0), At(radius, a, Length), At(radius, b, Length), At(radius, b, 0)));
        }
        return faces;
    }

    // A round the file draws in facets of 7.5 degrees and a flat across the part of it from -half to half, milled to the depth
    // R (1 - cos half) below the round: its corners are all on the round.
    private static List<GeoFace> MilledFlat(double half, ExactSurface? surface)
    {
        var faces = Arc(Radius, half, 2 * Math.PI - half, (int)Math.Ceiling((2 * Math.PI - 2 * half) / (7.5 * Math.PI / 180)), surface);
        faces.Add(Face(null, At(Radius, -half, 0), At(Radius, half, 0), At(Radius, half, Length), At(Radius, -half, Length)));
        return faces;
    }

    private static double HalfFor(double depthMm) => Math.Acos(1 - depthMm * Mm / Radius);

    [Fact]
    public void ARoundTheFileCutsCoarserIsTheCutRound()
    {
        // The control of the attacks below: the same round, the file in facets and the cut in fine ones, is accepted.
        var stored = Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius));

        Assert.True(Passes(Arc(Radius, 0, 2 * Math.PI, 720, null), stored));
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.3)]
    [InlineData(0.8)]
    [InlineData(3)]
    public void AFlatMilledOnTheRoundThatTheCutDoesNotHaveIsNotLetBe(double depthMm)
    {
        var stored = MilledFlat(HalfFor(depthMm), Round(Radius));

        Assert.False(Passes(Arc(Radius, 0, 2 * Math.PI, 720, null), stored));
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.3)]
    [InlineData(0.8)]
    [InlineData(3)]
    public void AFlatMilledOnTheCutRoundThatTheFileDoesNotHaveIsNotLetBe(double depthMm)
    {
        double half = HalfFor(depthMm);
        var built = Arc(Radius, half, 2 * Math.PI - half, 720, null);
        built.Add(Face(null, At(Radius, -half, 0), At(Radius, half, 0), At(Radius, half, Length), At(Radius, -half, Length)));

        Assert.False(Passes(built, Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius))));
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.3)]
    [InlineData(0.8)]
    public void ARoundOfAnotherRadiusIsNotLetBe(double offMm)
    {
        var stored = Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius));

        Assert.False(Passes(Arc(Radius + offMm * Mm, 0, 2 * Math.PI, 720, null), stored));
        Assert.False(Passes(Arc(Radius - offMm * Mm, 0, 2 * Math.PI, 720, null), stored));
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.8)]
    [InlineData(2)]
    public void ACornerOfACurvedFacePushedInFromItsCurveIsNotLetBe(double dentMm)
    {
        // A grid node of the round that the file has off its curve, a dent: the cut is the round, so the dent is a difference.
        var stored = Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius));
        double[] node = At(Radius, 0, Length), dented = At(Radius - dentMm * Mm, 0, Length);
        foreach (var face in stored)
            for (int i = 0; i < face.OuterVertices!.Count; i++)
                if (face.OuterVertices[i].SequenceEqual(node) || (face.OuterVertices[i][0] == node[0] && Math.Abs(face.OuterVertices[i][1] - node[1]) < 1e-12 && Math.Abs(face.OuterVertices[i][2] - node[2]) < 1e-12))
                    face.OuterVertices[i] = dented;

        Assert.False(Passes(Arc(Radius, 0, 2 * Math.PI, 720, null), stored));
    }

    // A wall x = 0 and a floor z = 0 meeting in an inner corner; the file rounds the corner with a fillet that the cut does not have.
    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void AFilletInTheCornerThatTheCutDoesNotHaveIsNotLetBe(double radiusMm)
    {
        double r = radiusMm * Mm, y = 20 * Mm, reach = 30 * Mm;
        var fillet = ExactSurface.Cylinder([-r, 0, r], [1, 0, 0], [0, 0, 1], [0, -1, 0], r)!;
        double[] On(double angle, double along) => [-r + r * Math.Cos(angle), along, r + r * Math.Sin(angle)];
        var stored = new List<GeoFace>
        {
            Face(null, [-reach, 0, 0], [-r, 0, 0], [-r, y, 0], [-reach, y, 0]),
            Face(null, [0, 0, r], [0, 0, reach], [0, y, reach], [0, y, r]),
        };
        for (int i = 0; i < 3; i++)
        {
            double a = -Math.PI / 2 + i * Math.PI / 6, b = a + Math.PI / 6;
            stored.Add(Face(fillet, On(a, 0), On(b, 0), On(b, y), On(a, y)));
        }
        var built = new List<GeoFace>
        {
            Face(null, [-reach, 0, 0], [0, 0, 0], [0, y, 0], [-reach, y, 0]),
            Face(null, [0, 0, 0], [0, 0, reach], [0, y, reach], [0, y, 0]),
        };

        Assert.False(Passes(built, stored));
    }

    // A boss on the round: a flat top the given height above it, on sides that stand on the round.
    private static List<GeoFace> Boss(double heightMm)
    {
        double h = heightMm * Mm, half = 2 * Mm;
        double[] Top(double x, double y) => [x, y, Radius + h];
        double[] Foot(double x, double y) => [x, y, Math.Sqrt(Radius * Radius - y * y)];
        double x0 = 40 * Mm, x1 = 50 * Mm;
        return
        [
            Face(null, Top(x0, -half), Top(x1, -half), Top(x1, half), Top(x0, half)),
            Face(null, Foot(x0, -half), Foot(x1, -half), Top(x1, -half), Top(x0, -half)),
            Face(null, Foot(x0, half), Top(x0, half), Top(x1, half), Foot(x1, half)),
            Face(null, Foot(x0, -half), Top(x0, -half), Top(x0, half), Foot(x0, half)),
            Face(null, Foot(x1, -half), Foot(x1, half), Top(x1, half), Top(x1, -half)),
        ];
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.8)]
    public void ABossThatOnlyTheFileHasIsNotLetBe(double heightMm)
    {
        var stored = Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius));
        stored.AddRange(Boss(heightMm));

        Assert.False(Passes(Arc(Radius, 0, 2 * Math.PI, 720, null), stored));
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.8)]
    public void ABossThatOnlyTheCutHasIsNotLetBe(double heightMm)
    {
        var built = Arc(Radius, 0, 2 * Math.PI, 720, null);
        built.AddRange(Boss(heightMm));

        Assert.False(Passes(built, Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius))));
    }

    [Fact]
    public void AHoleThroughAPlateThatTheCutHasClosedIsNotLetBe()
    {
        double[][] Square(double half, double z) => [[-half, -half, z], [half, -half, z], [half, half, z], [-half, half, z]];
        var plate = Square(20 * Mm, 0);
        var stored = new List<GeoFace> { Face(null, plate) };
        stored[0].InnerVertices = [[.. Square(5 * Mm, 0)]];
        stored.Add(Face(null, [.. Square(20 * Mm, -2 * Mm)]));
        stored[1].InnerVertices = [[.. Square(5 * Mm, -2 * Mm)]];
        var built = new List<GeoFace> { Face(null, plate), Face(null, [.. Square(20 * Mm, -2 * Mm)]) };

        Assert.False(Passes(built, stored));
    }

    // A box of 1 ft, its top at z = 1 with a hole in it where a form goes in or stands on it to the level given.
    private static List<GeoFace> Boxed(double raised, double? level = null)
    {
        double[] P(double x, double y, double z) => [x, y, z];
        double[][] Square(double from, double to, double z) => [P(from, from, z), P(to, from, z), P(to, to, z), P(from, to, z)];
        List<GeoFace> Walls(double from, double to, double z0, double z1, double corner = 0)
        {
            var (low, high) = (Square(from, to, z0), Square(from, to, z1));
            high[2][2] += corner;
            return [.. Enumerable.Range(0, 4).Select(i => Face(null, low[i], low[(i + 1) % 4], high[(i + 1) % 4], high[i]))];
        }
        var top = Face(null, Square(0, 1, 1));
        top.OuterVertices![2][2] += raised;
        List<GeoFace> faces = [Face(null, Square(0, 1, 0)), top, .. Walls(0, 1, 0, 1, raised)];
        if (level is not double at) return faces;
        top.InnerVertices = [[.. Square(0.3, 0.7, 1)]];
        return [.. faces, .. Walls(0.3, 0.7, 1, at), Face(null, Square(0.3, 0.7, at))];
    }

    // A flat face with a corner a hair out of its plane is no curved face: a pocket or a boss in it shows as in a flat one.
    [Theory]
    [InlineData(0)]
    [InlineData(2e-6)]
    [InlineData(2e-5)]
    [InlineData(2e-4)]
    public void APocketOrABossInAFaceWithACornerOutOfPlaneIsNotLetBe(double raised)
    {
        var stored = Boxed(raised);

        Assert.True(Passes(Boxed(0), stored));
        foreach (double level in new[] { 0.75, 1.25 })
        {
            Assert.False(FamilySavedState.SameCut(Boxed(0, level), stored));
            Assert.False(FamilySavedState.SameCut(Boxed(0, level), stored, refaceted: true));
            Assert.True(FamilySavedState.FarthestBeyond(Boxed(0, level), stored) > FamilySavedState.CornerSlack);
        }
    }

    // A round stored as a grid of facets of which the cut has one half: the farthest corner is the answer, and is found without
    // trying every run of the shape for every corner.
    [Fact]
    public void AGridOfWhichTheCutHasHalfIsRefusedByItsFarthestCorner()
    {
        const int Around = 48, Along = 24;
        double[] Node(int i, int j) => At(Radius, 2 * Math.PI * i / Around, Length * j / Along);
        var stored = new List<GeoFace>();
        for (int i = 0; i < Around; i++)
            for (int j = 0; j < Along; j++) stored.Add(Face(Round(Radius), Node(i, j), Node(i, j + 1), Node(i + 1, j + 1), Node(i + 1, j)));
        var built = Arc(Radius, 0, Math.PI, 360, null);

        double far = FamilySavedState.Farthest(built, stored, seams: true);

        Assert.Equal(FamilySavedState.Farthest(built, stored), far, 1e-12);
        Assert.True(far > FamilySavedState.CornerSlack);
    }
}
