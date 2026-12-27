using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A round post (a cylinder about Z) that a slot of elliptic section (a sweep of an ellipse along Y) goes through, the
/// seam a loop on the post round the slot. The file cuts the seam into chords of 15 degrees of the ellipse and puts a node of the
/// grid of both faces halfway along each: the node is on the post, in the hole the slot makes of it, off the cut by the sag of the
/// chord. The cut is made of fine facets. The node is let be only where the seam of the two forms explains how far it is off.</summary>
public class FamilyFormSeamTests
{
    private const double Mm = 1 / 304.8;
    private const int Chords = 24;
    private static readonly double Radius = 100 * Mm, Height = 60 * Mm, Middle = 30 * Mm, Wide = 20 * Mm, High = 12 * Mm, Length = 40 * Mm;
    private static readonly FamilyFaceKey PostKey = new(FamilyFaceKind.Side, 0), SlotKey = new(FamilyFaceKind.Side, 1);

    private static GeoFace Face(ExactSurface? surface, params double[][] ring) =>
        new(ring[0], [0, 0, 1]) { OuterVertices = [.. ring], Surface = surface };

    // The seam at an angle of the ellipse, where the slot goes through the wall of the post on the side y > 0.
    private static double[] Seam(double angle)
    {
        double x = Wide * Math.Cos(angle);
        return [x, Math.Sqrt(Radius * Radius - x * x), Middle + High * Math.Sin(angle)];
    }

    private static double[] Mid(double[] a, double[] b) => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];
    private static double[] To(double[] point, double y) => [point[0], y, point[2]];
    private static double[] Along(double[] point, double[] direction, double length) =>
        [point[0] + direction[0] * length, point[1] + direction[1] * length, point[2] + direction[2] * length];
    private static double[] Unit(double[] from, double[] to)
    {
        double[] d = [to[0] - from[0], to[1] - from[1], to[2] - from[2]];
        double size = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        return [d[0] / size, d[1] / size, d[2] / size];
    }

    // The sides of the cut in fine facets: the slot from its seam to its end, the post from the seam of the hole to its foot and to
    // its top, where the hole goes from one tip of the ellipse to the other.
    private static (List<GeoFace> Post, List<GeoFace> Slot) Fine()
    {
        var slot = new List<GeoFace>();
        for (int i = 0; i < 1440; i++)
        {
            var (p, q) = (Seam(2 * Math.PI * i / 1440), Seam(2 * Math.PI * (i + 1) / 1440));
            slot.Add(Face(null, p, q, To(q, Length), To(p, Length)));
        }
        var post = new List<GeoFace>();
        double tip = Math.Acos(Wide / Radius);
        for (int i = 0; i < 460; i++)
        {
            double a = tip + (Math.PI - 2 * tip) * i / 460, b = tip + (Math.PI - 2 * tip) * (i + 1) / 460;
            double[] Wall(double angle, double z) => [Radius * Math.Cos(angle), Radius * Math.Sin(angle), z];
            double[] Edge(double angle, int side) =>
                // At a tip of the ellipse rounding may give a little less than nothing, which has no root.
                Wall(angle, Middle + side * High * Math.Sqrt(Math.Max(0, 1 - Math.Pow(Radius * Math.Cos(angle) / Wide, 2))));
            post.Add(Face(null, Wall(a, 0), Wall(b, 0), Edge(b, -1), Edge(a, -1)));
            post.Add(Face(null, Edge(a, 1), Edge(b, 1), Wall(b, Height), Wall(a, Height)));
        }
        return (post, slot);
    }

    private static readonly Lazy<(List<GeoFace> Built, FamilyFormSeam Forms)> Cut = new(() =>
    {
        var (post, slot) = Fine();
        return ([.. post, .. slot], new FamilyFormSeam(post.Select(face => (1, PostKey, face)).Concat(slot.Select(face => (2, SlotKey, face)))));
    });

    // What the file stores: the strips of the post and of the slot along the seam, each with a node halfway along the chord
    // (moved by node), and the ends of the chords (moved by end).
    private static List<GeoFace> Stored(Func<double[], double[], double[], double[]>? node = null, Func<int, double[], double[]>? end = null)
    {
        var cylinder = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], Radius);
        double[] Corner(int k) => end?.Invoke(k % Chords, Seam(2 * Math.PI * (k % Chords) / Chords)) ?? Seam(2 * Math.PI * (k % Chords) / Chords);
        var faces = new List<GeoFace>();
        for (int k = 0; k < Chords; k++)
        {
            var (p, q) = (Corner(k), Corner(k + 1));
            var middle = Mid(p, q);
            var mid = node?.Invoke(middle, p, q) ?? middle;
            faces.Add(Face(null, p, mid, q, To(q, Length), To(p, Length)));
            // Above the slot on the upper half of the seam, below it on the lower half.
            double z = Math.Sin(2 * Math.PI * (k + 0.5) / Chords) < 0 ? 0 : Height;
            faces.Add(Face(cylinder, p, mid, q, [q[0], q[1], z], [p[0], p[1], z]));
        }
        return faces;
    }

    // The cut with what another form adds, which takes the facets of the two forms under it away.
    private static double Far(List<GeoFace> stored, List<GeoFace>? extra = null, Func<double[], bool>? covered = null) =>
        FamilySavedState.Farthest([.. Cut.Value.Built.Where(face => !face.OuterVertices!.Any(corner => covered?.Invoke(corner) == true)), .. extra ?? []],
            stored, seams: true, Cut.Value.Forms);

    private static double Alone(List<GeoFace> stored) => FamilySavedState.Farthest(Cut.Value.Built, stored, seams: true);

    // The node of a chord pushed along its sag, toward the seam by a distance (away from it where negative).
    private static Func<double[], double[], double[], double[]> Pushed(double mm) =>
        (middle, _, _) => Along(middle, Unit(middle, NearestSeam(middle)), mm * Mm);

    private static double[] NearestSeam(double[] point) => Enumerable.Range(0, 14400).Select(i => Seam(2 * Math.PI * i / 14400))
        .MinBy(s => Math.Pow(s[0] - point[0], 2) + Math.Pow(s[1] - point[1], 2) + Math.Pow(s[2] - point[2], 2))!;

    // The middle of the chord whose node is off the cut by most.
    private static readonly Lazy<double[]> Tip = new(() =>
    {
        var stored = Stored();
        int worst = Enumerable.Range(0, Chords).MaxBy(k => Alone([stored[2 * k], stored[2 * k + 1]]));
        return Mid(Seam(2 * Math.PI * worst / Chords), Seam(2 * Math.PI * (worst + 1) / Chords));
    });

    [Fact]
    public void TheNodeOfAChordOfTheSeamOfTwoFormsIsLetBeThoughItIsOffTheCut()
    {
        var stored = Stored();

        Assert.True(Alone(stored) > FamilySavedState.CornerSlack);
        Assert.True(Far(stored) <= FamilySavedState.CornerSlack);
    }

    // The rule lets a node be only where it is on the straight chord: one pushed off it is a dent, which the cut has not.
    [Theory]
    [InlineData(-0.1)]
    [InlineData(-0.3)]
    public void ANodeDeeperThanItsChordIsNotLetBe(double mm)
    {
        var stored = Stored(node: (middle, p, q) => Along(middle, Unit(middle, NearestSeam(middle)), mm * Mm));

        Assert.True(Alone(stored) > FamilySavedState.CornerSlack);
        Assert.True(Far(stored) > FamilySavedState.CornerSlack);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.3)]
    public void ANodeShallowerThanItsChordIsLetBeOnlyWhereItIsOnTheCut(double mm)
    {
        var stored = Stored(node: (middle, p, q) => Along(middle, Unit(middle, NearestSeam(middle)), mm * Mm));

        // Near the cut it passes without the rule; off it, the rule does not take it for a node of the chord.
        Assert.Equal(Alone(stored) <= FamilySavedState.CornerSlack, Far(stored) <= FamilySavedState.CornerSlack);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.09)]
    public void AChordWhoseEndIsOffTheSeamIsNotLetBe(double mm)
    {
        // The shared end of the first and the last chord, off the seam (into the post) but within the 0.09 mm that a corner may be off
        // the cut.
        var stored = Stored(end: (k, point) => k == 0 ? [point[0], point[1] - mm * Mm, point[2]] : point);

        Assert.True(Alone(stored) > FamilySavedState.CornerSlack);
        Assert.True(Far(stored) > FamilySavedState.CornerSlack);
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.5)]
    public void AFlatMilledBeforeTheSeamThatTheFileLacksIsNotLetBe(double mm)
    {
        // A flat square to the sag of the chord, mm before the point of the seam that the sag reaches, takes the seam off the cut.
        var seam = NearestSeam(Tip.Value);
        var toward = Unit(Tip.Value, seam);
        var centre = Along(seam, toward, -mm * Mm);
        var across = Unit([0, 0, 0], [toward[1], -toward[0], 0]);
        double[] Corner(double u, double v) => [centre[0] + across[0] * u * 5 * Mm, centre[1] + across[1] * u * 5 * Mm, centre[2] + v * 5 * Mm];
        var flat = Face(null, Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1));
        bool Beyond(double[] corner) => Math.Sqrt(Math.Pow(corner[0] - centre[0], 2) + Math.Pow(corner[1] - centre[1], 2) + Math.Pow(corner[2] - centre[2], 2)) < 3 * Mm
            && (corner[0] - centre[0]) * toward[0] + (corner[1] - centre[1]) * toward[1] + (corner[2] - centre[2]) * toward[2] > 0;

        Assert.True(Far(Stored(), [flat], Beyond) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void ARidgeThatTheCutHasAndTheFileLacksIsNotLetBe()
    {
        // A fin of the cut across the seam, which covers the point of it that the sag of the chord reaches.
        var seam = NearestSeam(Tip.Value);
        double h = 0.4 * Mm;
        double[] P(int i, int j, int k) => [seam[0] + (i * 2 - 1) * h, seam[1] + (j * 2 - 1) * h, seam[2] + (k * 2 - 1) * h];
        var fin = new List<GeoFace>
        {
            Face(null, P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0)), Face(null, P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)),
            Face(null, P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1)), Face(null, P(0, 1, 0), P(1, 1, 0), P(1, 1, 1), P(0, 1, 1)),
            Face(null, P(0, 0, 0), P(0, 1, 0), P(0, 1, 1), P(0, 0, 1)), Face(null, P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1)),
        };
        bool Inside(double[] corner) => Math.Abs(corner[0] - seam[0]) <= h && Math.Abs(corner[1] - seam[1]) <= h && Math.Abs(corner[2] - seam[2]) <= h;

        Assert.True(Far(Stored(), fin, Inside) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void AChordThatSpansTwoSeamsIsNotLetBe()
    {
        // The slot twice, the second one 25 mm lower: a chord from the seam of the first with the post to that of the second has
        // the post alone on both its ends, and no seam of two forms to be a chord of.
        var (post, slot) = Fine();
        var lower = slot.ConvertAll(face => Face(null, [.. face.OuterVertices!.Select(c => new[] { c[0], c[1], c[2] - 25 * Mm })]));
        var forms = new FamilyFormSeam(post.Select(face => (1, PostKey, face)).Concat(slot.Select(face => (2, SlotKey, face)))
            .Concat(lower.Select(face => (3, SlotKey, face))));
        double[] from = Seam(Math.PI / 2), other = [from[0], from[1], from[2] - 25 * Mm];

        Assert.False(forms.Explains(Mid(from, other), from, other, 0, _ => 0));
        // The control of the setup: a chord of the one seam, with the sag it has, is explained.
        double[] next = Seam(Math.PI / 2 + 0.5), middle = Mid(from, next), nearest = NearestSeam(middle);
        double sag = Math.Sqrt(Math.Pow(nearest[0] - middle[0], 2) + Math.Pow(nearest[1] - middle[1], 2) + Math.Pow(nearest[2] - middle[2], 2));
        Assert.True(forms.Explains(middle, from, next, sag, _ => 0));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(0.1)]
    [InlineData(0.3)]
    public void ADistanceThatTheSeamDoesNotHaveIsNotExplained(double mm)
    {
        // The corner is as far off the cut as the seam is from the chord there, or the chord does not explain it.
        var (post, slot) = Fine();
        var forms = new FamilyFormSeam(post.Select(face => (1, PostKey, face)).Concat(slot.Select(face => (2, SlotKey, face))));
        double[] from = Seam(Math.PI / 2), next = Seam(Math.PI / 2 + 0.5), middle = Mid(from, next), nearest = NearestSeam(middle);
        double sag = Math.Sqrt(Math.Pow(nearest[0] - middle[0], 2) + Math.Pow(nearest[1] - middle[1], 2) + Math.Pow(nearest[2] - middle[2], 2));

        Assert.False(forms.Explains(middle, from, next, sag + mm * Mm, _ => 0));
    }

    [Fact]
    public void ASeamPointThatAnotherFormCoversIsNotLetBeThoughAFaceOfTheCutIsAsFarAsTheSag()
    {
        // A fin covers the point of the seam that the sag reaches, and a small flat of the cut is the same distance from the node
        // in another direction: the distance is that of the sag, and the seam is not on the cut.
        var seam = NearestSeam(Tip.Value);
        var toward = Unit(Tip.Value, seam);
        double sag = Math.Sqrt(Math.Pow(seam[0] - Tip.Value[0], 2) + Math.Pow(seam[1] - Tip.Value[1], 2) + Math.Pow(seam[2] - Tip.Value[2], 2));
        double h = 0.4 * Mm;
        double[] P(int i, int j, int k) => [seam[0] + (i * 2 - 1) * h, seam[1] + (j * 2 - 1) * h, seam[2] + (k * 2 - 1) * h];
        var fin = new List<GeoFace>
        {
            Face(null, P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0)), Face(null, P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)),
            Face(null, P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1)), Face(null, P(0, 1, 0), P(1, 1, 0), P(1, 1, 1), P(0, 1, 1)),
            Face(null, P(0, 0, 0), P(0, 1, 0), P(0, 1, 1), P(0, 0, 1)), Face(null, P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1)),
        };
        // Square to the sag, away from the post and the slot: a direction in which nothing else of the cut is near.
        var w = Unit([0, 0, 0], [toward[1] * 0 - toward[2] * 0 + 0, toward[2], -toward[1]]);
        if (Math.Abs(toward[1]) < 1e-9 && Math.Abs(toward[2]) < 1e-9) w = [0, 1, 0];
        var spot = Along(Tip.Value, w, sag);
        double[] u = Unit([0, 0, 0], [toward[1] * w[2] - toward[2] * w[1], toward[2] * w[0] - toward[0] * w[2], toward[0] * w[1] - toward[1] * w[0]]);
        double[] V(double a, double b) => [spot[0] + (toward[0] * a + u[0] * b) * 0.1 * Mm, spot[1] + (toward[1] * a + u[1] * b) * 0.1 * Mm, spot[2] + (toward[2] * a + u[2] * b) * 0.1 * Mm];
        fin.Add(Face(null, V(-1, -1), V(1, -1), V(1, 1), V(-1, 1)));
        bool Inside(double[] corner) => Math.Abs(corner[0] - seam[0]) <= h && Math.Abs(corner[1] - seam[1]) <= h && Math.Abs(corner[2] - seam[2]) <= h;

        Assert.True(Far(Stored(), fin, Inside) > FamilySavedState.CornerSlack);
    }

    [Fact]
    public void AChordOfMoreThanAQuarterTurnIsNotLetBeThoughItsEndsAreOnTheSeam()
    {
        // A line across the opening of the slot from one side of its seam to the other: the seam goes round it, a point of it is as
        // far from the middle of the line as the seam is there, but no chord of a seam is off it by more than a quarter of its length.
        var (post, slot) = Fine();
        var forms = new FamilyFormSeam(post.Select(face => (1, PostKey, face)).Concat(slot.Select(face => (2, SlotKey, face))));
        double[] from = Seam(Math.PI / 2 - 1.5), to = Seam(Math.PI / 2 + 1.46), middle = Mid(from, to);
        double length = Math.Sqrt(Math.Pow(to[0] - from[0], 2) + Math.Pow(to[1] - from[1], 2) + Math.Pow(to[2] - from[2], 2));

        // Of the distances a seam point is at, one is where it crosses the plane square to the line, which the rule would take.
        for (double off = length / 4 + 0.01 * Mm; off <= length; off += 0.02 * Mm)
            Assert.False(forms.Explains(middle, from, to, off, _ => 0));
    }

    [Fact]
    public void ADegenerateChordOrSideIsNotLetBeAndDoesNotThrow()
    {
        // A face with no area is a side with no triangle, and a chord with no length, or a number that is none, explains nothing.
        var (post, slot) = Fine();
        var line = Face(null, [0, 0, 0], [1, 0, 0], [2, 0, 0]);
        var forms = new FamilyFormSeam(post.Select(face => (1, PostKey, face)).Concat(slot.Select(face => (2, SlotKey, face)))
            .Append((3, SlotKey, line)));
        double[] from = Seam(Math.PI / 2), next = Seam(Math.PI / 2 + 0.5), middle = Mid(from, next), nearest = NearestSeam(middle);
        double sag = Math.Sqrt(Math.Pow(nearest[0] - middle[0], 2) + Math.Pow(nearest[1] - middle[1], 2) + Math.Pow(nearest[2] - middle[2], 2));

        Assert.True(forms.Explains(middle, from, next, sag, _ => 0));
        Assert.False(forms.Explains(middle, from, from, sag, _ => 0));
        Assert.False(forms.Explains(middle, from, next, double.NaN, _ => 0));
        Assert.False(forms.Explains([double.NaN, 0, 0], from, next, sag, _ => 0));
        Assert.False(forms.Explains(middle, [double.NaN, 0, 0], next, sag, _ => 0));
    }

    // A round about Y that stands away from the origin, cut square by a flat. The plane through the middle of a chord that is
    // symmetric about the top of the round goes exactly through a corner of its facets.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-7.25)]
    public void TheMiddleOfAChordOverACornerOfTheFacetsIsExplained(double centre)
    {
        const double Round = 0.25, Half = Math.PI / 12;
        const int Facets = 72;
        double[] At(double angle, double y) => [centre + Round * Math.Cos(angle), y, Round * Math.Sin(angle)];
        var round = Enumerable.Range(0, Facets).Select(i => (2 * Math.PI * i / Facets, 2 * Math.PI * (i + 1) / Facets))
            .Select(turn => (1, PostKey, Face(null, At(turn.Item1, 0), At(turn.Item1, 1), At(turn.Item2, 1), At(turn.Item2, 0))));
        var flat = Face(null, [centre - 1, 0.5, -1], [centre + 1, 0.5, -1], [centre + 1, 0.5, 1], [centre - 1, 0.5, 1]);
        var forms = new FamilyFormSeam(round.Append((2, SlotKey, flat)));
        double[] from = At(Math.PI / 2 + Half, 0.5), to = At(Math.PI / 2 - Half, 0.5), middle = [centre, 0.5, from[2]];

        Assert.True(forms.Explains(middle, from, to, Round * (1 - Math.Cos(Half)), _ => 0));
        Assert.True(forms.Explains([centre + 1e-9, 0.5, from[2]], from, to, Round * (1 - Math.Cos(Half)), _ => 0));
    }

    // The same cut and file moved by a rigid motion, then every number changed in its last bits, as another platform rounds a sine
    // or a product: the answer must not depend on where the forms are or on which way their last bit falls.
    private sealed class Rig
    {
        private readonly double[][] _m;
        private readonly double[] _shift;
        private readonly Random _noise;
        private readonly int _ulps;

        internal Rig(double[][] m, double[] shift, Random noise, int ulps) => (_m, _shift, _noise, _ulps) = (m, shift, noise, ulps);

        public override string ToString() => string.Join(" | ", _m.Select(r => string.Join(",", r))) + " + " + string.Join(",", _shift);

        internal double[] Vector(double[] v) => [.. _m.Select(row => row[0] * v[0] + row[1] * v[1] + row[2] * v[2])];

        internal double[] Point(double[] p)
        {
            var moved = Vector(p);
            return [.. moved.Select((c, i) =>
            {
                c += _shift[i];
                for (int k = _ulps == 0 ? 0 : _noise.Next(_ulps); k > 0; k--) c = _noise.Next(2) == 0 ? Math.BitIncrement(c) : Math.BitDecrement(c);
                return c;
            })];
        }

        // A corner that several faces of one side share is one number in the file, so it is moved and changed once for them all.
        internal List<GeoFace> Faces(IEnumerable<GeoFace> faces)
        {
            var moved = new Dictionary<(double, double, double), double[]>();
            double[] Corner(double[] p) => moved.TryGetValue((p[0], p[1], p[2]), out var at) ? at : moved[(p[0], p[1], p[2])] = Point(p);
            return [.. faces.Select(face =>
            {
                var ring = face.OuterVertices!.ConvertAll(Corner);
                var surface = face.Surface == null ? null : ExactSurface.Cylinder(Point([0, 0, 0]), Vector([1, 0, 0]), Vector([0, 1, 0]), Vector([0, 0, 1]), Radius);
                return new GeoFace(ring[0], Vector([0, 0, 1])) { OuterVertices = ring, Surface = surface };
            })];
        }
    }

    private static Rig Draw(Random random, int i)
    {
        // Every third draw turns by quarter turns only, which keeps the numbers as exact as they were; the shifts are whole feet
        // on every other draw, so that a plane through a vertex stays through it.
        double[][] m;
        if (i % 3 == 0)
        {
            int[] order = [.. new[] { 0, 1, 2 }.OrderBy(_ => random.Next())];
            m = [.. Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Select(col => col == order[row] ? (random.Next(2) == 0 ? 1.0 : -1.0) : 0.0).ToArray())];
        }
        else
        {
            double[] axis = [random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5];
            double size = Math.Sqrt(axis.Sum(c => c * c)), angle = random.NextDouble() * 2 * Math.PI, c = Math.Cos(angle), s = Math.Sin(angle);
            double x = axis[0] / size, y = axis[1] / size, z = axis[2] / size;
            m = [[c + x * x * (1 - c), x * y * (1 - c) - z * s, x * z * (1 - c) + y * s],
                 [y * x * (1 - c) + z * s, c + y * y * (1 - c), y * z * (1 - c) - x * s],
                 [z * x * (1 - c) - y * s, z * y * (1 - c) + x * s, c + z * z * (1 - c)]];
        }
        double[] shift = [.. Enumerable.Range(0, 3).Select(_ => i % 2 == 0 ? random.Next(-8, 9) : (random.NextDouble() - 0.5) * 20)];
        // Every fourth draw keeps the numbers exact, so that a quarter turn and a whole shift leave a vertex on its plane.
        return new Rig(m, shift, random, i % 4 == 0 ? 0 : 4);
    }

    // A floor and a wall that meet along a bent seam, the chord of it a quarter of its length off the seam at its middle. Every
    // number is exact, and the plane square to the chord through the node goes through facet vertices: the seam is where the end of
    // the section of the floor meets the end of that of the wall.
    private static (List<GeoFace> Floor, List<GeoFace> Wall, double[] Corner, double[] From, double[] To) Bend()
    {
        double[] P(double x, double y, double z) => [x, y, z];
        var (start, bend, end) = (P(0, 0, 0), P(1, 0.25, 0), P(2, 0, 0));
        double[] Up(double[] p) => P(p[0], p[1], 1);
        var floor = new List<GeoFace>
        {
            Face(null, start, bend, P(0, 1, 0)), Face(null, bend, P(1, 1, 0), P(0, 1, 0)),
            Face(null, bend, end, P(1, 1, 0)), Face(null, end, P(2, 1, 0), P(1, 1, 0)),
        };
        var wall = new List<GeoFace>
        {
            Face(null, start, bend, Up(bend)), Face(null, start, Up(bend), Up(start)),
            Face(null, bend, end, Up(end)), Face(null, bend, Up(end), Up(bend)),
        };
        return (floor, wall, P(1, 0, 0), start, end);
    }

    [Fact]
    public void ASeamThatAPlaneThroughAFacetVertexCutsIsFoundWhereverTheNumbersFall()
    {
        var (floor, wall, corner, from, to) = Bend();
        double Sag = 0.25;
        FamilyFormSeam Forms(IEnumerable<GeoFace> a, IEnumerable<GeoFace> b) =>
            new(a.Select(face => (1, PostKey, face)).Concat(b.Select(face => (2, SlotKey, face))));

        // Exact: the plane goes through the vertices of both sides.
        Assert.True(Forms(floor, wall).Explains(corner, from, to, Sag, _ => 0));

        var random = new Random(20261226);
        for (int i = 0; i < 3000; i++)
        {
            var rig = Draw(random, i);
            Assert.True(Forms(rig.Faces(floor), rig.Faces(wall)).Explains(rig.Point(corner), rig.Point(from), rig.Point(to), Sag, _ => 0),
                $"draw {i}: {rig}");
        }
    }
}
