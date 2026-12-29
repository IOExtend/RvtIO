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

    // The cut has a ridge or a groove round its middle and the file a straight round with a node there; the ends of both are equal.
    // Whatever radius the file gives its curve, the node is off the cut by the ridge.
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, -1)]
    [InlineData(1000, 1)]
    [InlineData(1000, -1)]
    [InlineData(1000, 0.2)]
    [InlineData(1000, -0.2)]
    public void ACurveThatItsOwnFaceDoesNotFollowExplainsNoCorner(double times, double ridgeMm)
    {
        List<GeoFace> Two(double middle, int steps, ExactSurface? surface)
        {
            var faces = new List<GeoFace>();
            for (int i = 0; i < steps; i++)
            {
                double a = 2 * Math.PI * i / steps, b = 2 * Math.PI * (i + 1) / steps;
                faces.Add(Face(surface, At(Radius, a, 0), At(middle, a, Length / 2), At(middle, b, Length / 2), At(Radius, b, 0)));
                faces.Add(Face(surface, At(middle, a, Length / 2), At(Radius, a, Length), At(Radius, b, Length), At(middle, b, Length / 2)));
            }
            return faces;
        }
        var built = Two(Radius + ridgeMm * Mm, 720, null);
        var stored = Two(Radius, 48, Round(times * Radius));

        Assert.True(FamilySavedState.Farthest(built, stored) > FamilySavedState.CornerSlack);
        Assert.False(Passes(built, stored));
    }

    [Fact]
    public void ANodeOfALineAcrossTheRoundIsNotExplainedByItsCurve()
    {
        // The ends of the line are on the round, more than a quarter turn apart, and its middle is far off it: no chord of a seam.
        const double turn = 2.4;
        var stored = Arc(Radius, 0, 2 * Math.PI, 48, Round(Radius));
        double[] middle = At(Radius * Math.Cos(turn / 2), turn / 2, 0);
        stored.Add(Face(Round(Radius), At(Radius, 0, 0), middle, At(Radius, turn, 0), At(Radius, turn, Length), At(Radius, 0, Length)));

        Assert.True(FamilySavedState.Farthest(Arc(Radius, 0, 2 * Math.PI, 720, null), stored) > FamilySavedState.CornerSlack);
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

    // A flat face with a hair of warp, and a round trough the cut has in the middle of it: the trough is a curve, but the rim is flat.
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(60)]
    public void AHairOfWarpInAFlatFaceExplainsNoRoundTrough(double depthMm)
    {
        const double half = 0.25;
        double depth = depthMm * Mm, radius = (half * half + depth * depth) / (2 * depth), turn = Math.Asin(half / radius);
        double[] P(double x, double y, double z) => [x, y, z];
        // Across the trough: its edges are on the face, its middle is the depth below.
        double[] Q(int i, double y) => P(0.5 + radius * Math.Sin(turn * (i / 90.0 - 1)), y, radius - depth - radius * Math.Cos(turn * (i / 90.0 - 1)));
        var built = new List<GeoFace>
        {
            new(P(0, 0, 0), [0, 0, 1]) { OuterVertices = [P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0)], InnerVertices = [[P(0.25, 0.25, 0), P(0.25, 0.75, 0), P(0.75, 0.75, 0), P(0.75, 0.25, 0)]] },
            Face(null, [.. Enumerable.Range(0, 181).Select(i => Q(i, 0.25))]), Face(null, [.. Enumerable.Range(0, 181).Select(i => Q(180 - i, 0.75))]),
        };
        for (int i = 0; i < 180; i++) built.Add(Face(null, Q(i, 0.25), Q(i + 1, 0.25), Q(i + 1, 0.75), Q(i, 0.75)));

        Assert.True(FamilySavedState.FarthestBeyond(built, [Face(null, P(0, 0, 0), P(1, 0, 0), P(1, 1, 1e-5), P(0, 1, 0))]) > FamilySavedState.CornerSlack);
    }

    // The rim of a trough is a flat face; a strip a hair off its plane at one edge (the start of a tangent round) must not make it a
    // facet of a curve, or the trough is let be.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFlatRimNextToAStripATenthOfADegreeOffItsPlaneIsNoCurve(bool trough)
    {
        const double half = 0.25, width = 0.05, tilt = 0.0011;
        double depth = 60 * Mm, radius = (half * half + depth * depth) / (2 * depth), turn = Math.Asin(half / radius);
        double[] P(double x, double y, double z) => [x, y, z];
        double[] Q(int i, double y) => P(0.5 + radius * Math.Sin(turn * (i / 90.0 - 1)), y, radius - depth - radius * Math.Cos(turn * (i / 90.0 - 1)));
        var rim = new GeoFace(P(0, 0, 0), [0, 0, 1]) { OuterVertices = [P(0, 0, 0), P(1 - width, 0, 0), P(1 - width, 1, 0), P(0, 1, 0)] };
        var strip = Face(null, P(1 - width, 0, 0), P(1, 0, -width * tilt), P(1, 1, -width * tilt), P(1 - width, 1, 0));
        var built = new List<GeoFace> { rim, strip };
        if (trough)
        {
            rim.InnerVertices = [[P(0.25, 0.25, 0), P(0.25, 0.75, 0), P(0.75, 0.75, 0), P(0.75, 0.25, 0)]];
            built.Add(Face(null, [.. Enumerable.Range(0, 181).Select(i => Q(i, 0.25))]));
            built.Add(Face(null, [.. Enumerable.Range(0, 181).Select(i => Q(180 - i, 0.75))]));
            for (int i = 0; i < 180; i++) built.Add(Face(null, Q(i, 0.25), Q(i + 1, 0.25), Q(i + 1, 0.75), Q(i, 0.75)));
        }
        var stored = new List<GeoFace> { Face(null, P(0, 0, 0), P(1, 0, 0), P(1, 1, 1e-5), P(0, 1, 0)) };

        Assert.Equal(!trough, FamilySavedState.FarthestBeyond(built, stored) <= FamilySavedState.CornerSlack);
    }

    // The facets of a curve the file stores no surface for are off it by their sag, far more than they are warped.
    [Fact]
    public void AWarpedFacetOfACurveTheFileStoresNoSurfaceForIsLetBe()
    {
        const int steps = 24;
        double Turn(int i) => 2 * Math.PI * i / steps;
        var stored = Enumerable.Range(0, steps).Select(i => Face(null, At(Radius, Turn(i), 0), At(Radius, Turn(i) + 1e-3, Length),
            At(Radius, Turn(i + 1) + 1e-3, Length), At(Radius, Turn(i + 1), 0))).ToList();

        Assert.True(FamilySavedState.FarthestBeyond(Arc(Radius, 0, 2 * Math.PI, 720, null), stored) <= FamilySavedState.CornerSlack);
    }

    // A corner of a chord that a second corner of the file, a tenth of a micrometre from it, ends an edge at: the two are one point to
    // the file's numbers, though the grid of keys puts them in cells apart, and the chord that holds the one holds the other.
    [Fact]
    public void ACornerIsHeldByTheChordOfACornerThatIsTheSamePointToTheFilesNumbers()
    {
        const int steps = 24, at = 3;
        double a = 2 * Math.PI * at / steps, b = 2 * Math.PI * (at + 1) / steps;
        double[] from = At(Radius, a, 0), to = At(Radius, b, 0), far = At(Radius, a, Length), farTo = At(Radius, b, Length);
        double[] along = [(to[0] - from[0]), to[1] - from[1], to[2] - from[2]];
        double size = Math.Sqrt(along[0] * along[0] + along[1] * along[1] + along[2] * along[2]);
        along = [along[0] / size, along[1] / size, along[2] / size];
        // The middle of the chord, put a hair along it so that the cell of its y is left by the other corner.
        double[] middle = [(from[0] + to[0]) / 2, (from[1] + to[1]) / 2, (from[2] + to[2]) / 2];
        double cell = 1e-6, wanted = along[1] > 0 ? 0.45 : 0.55;
        middle[1] = (Math.Floor(middle[1] / cell) + wanted) * cell;
        double[] other = [middle[0] + along[0] * 3e-7, middle[1] + along[1] * 3e-7, middle[2] + along[2] * 3e-7];
        Assert.NotEqual(Math.Round(middle[1] / cell), Math.Round(other[1] / cell));

        var stored = Arc(Radius, 0, 2 * Math.PI, steps, Round(Radius));
        stored.RemoveAt(at);
        stored.Add(Face(Round(Radius), from, other, to, farTo, far));
        stored.Add(Face(Round(Radius), from, middle, other, far));

        Assert.True(FamilySavedState.Farthest(Arc(Radius, 0, 2 * Math.PI, 720, null), stored) <= FamilySavedState.CornerSlack);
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
