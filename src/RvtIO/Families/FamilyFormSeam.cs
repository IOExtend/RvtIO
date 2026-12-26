using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The sides of the forms of a join cut at the fine facets, each side with the facets of its own: where the seam of two of
/// them runs, which the cut of the join does not tell from a facet of one of them. Revit cuts a seam of two curved faces into
/// chords, and a node of a chord is off the seam by what the chord is off the curve there.</summary>
internal sealed class FamilyFormSeam
{
    // How far a point of a seam is from the surfaces it is on: the numbers of the file on a corner, in feet (0.03 mm).
    internal const double Reach = 1e-4;

    // How far off its seam a chord may be, as a part of its length: a chord of a quarter turn of a circle is off by 0.21 of it. One
    // that is off by more is a line across the shape, which no seam explains.
    internal const double SagOfLength = 0.25;

    // How far beyond the end of a section a crossing may fall, as a part of the section.
    private const double End = 1e-9;

    // The facets are cut into triangles when a corner asks, which most families never do.
    private readonly Lazy<List<List<(double[] A, double[] B, double[] C)>>> _sides;
    private readonly Dictionary<(double, double, double), List<int>> _on = [];

    internal FamilyFormSeam(IEnumerable<(int ElementId, FamilyFaceKey Key, GeoFace Face)> faces)
    {
        var held = faces.Where(item => item.Face.OuterVertices is { Count: >= 3 }).ToList();
        // A side that has no triangle (a face with no area) has nothing to be near.
        _sides = new(() => [.. held.GroupBy(item => (item.ElementId, item.Key))
            .Select(group => group.SelectMany(item => FamilySavedState.TrianglesOf(item.Face)).ToList()).Where(side => side.Count > 0)]);
    }

    /// <summary>Whether <paramref name="corner"/>, on the chord from <paramref name="from"/> to <paramref name="to"/>, is off the
    /// cut by <paramref name="off"/> because the chord is off the seam of two sides there: both ends are on both sides, and the
    /// point of that seam in the plane of the corner square to the chord is <paramref name="off"/> from it (to <see cref="Reach"/>)
    /// and on the cut, which no other form covers.</summary>
    internal bool Explains(double[] corner, double[] from, double[] to, double off, Func<double[], double> offCut)
    {
        var chord = Sub(to, from);
        double length = Math.Sqrt(Dot(chord, chord));
        if (!(length > 0) || !(off <= SagOfLength * length)) return false;
        double[] along = [chord[0] / length, chord[1] / length, chord[2] / length];
        var onTo = SidesAt(to);
        var both = SidesAt(from).Where(onTo.Contains).Select(side => _sides.Value[side]).ToList();
        for (int i = 0; i < both.Count; i++)
            for (int j = i + 1; j < both.Count; j++)
                if (Seam(corner, along, both[i], both[j], off + Reach) is { } at
                    && Math.Abs(Math.Sqrt(Dot(Sub(at, corner), Sub(at, corner))) - off) <= Reach && offCut(at) <= Reach)
                    return true;
        return false;
    }

    // The point nearest the corner where the plane through it square to the chord cuts the two sides in a crossing, or null.
    private static double[]? Seam(double[] corner, double[] along, List<(double[] A, double[] B, double[] C)> one,
        List<(double[] A, double[] B, double[] C)> other, double within)
    {
        var first = Section(corner, along, one, within);
        var second = Section(corner, along, other, within);
        double[] u = Math.Abs(along[0]) < 0.9 ? [1, 0, 0] : [0, 1, 0];
        var x = Cross(along, u);
        double size = Math.Sqrt(Dot(x, x));
        x = [x[0] / size, x[1] / size, x[2] / size];
        var y = Cross(along, x);
        (double X, double Y) Flat(double[] p) => (Dot(Sub(p, corner), x), Dot(Sub(p, corner), y));
        double[]? best = null;
        double nearest = double.PositiveInfinity;
        foreach (var (a, b) in first)
            foreach (var (c, d) in second)
            {
                var (p, q, r, s) = (Flat(a), Flat(b), Flat(c), Flat(d));
                double rx = q.X - p.X, ry = q.Y - p.Y, sx = s.X - r.X, sy = s.Y - r.Y, cross = rx * sy - ry * sx;
                if (Math.Abs(cross) <= 1e-12) continue;
                double t = ((r.X - p.X) * sy - (r.Y - p.Y) * sx) / cross, w = ((r.X - p.X) * ry - (r.Y - p.Y) * rx) / cross;
                // The seam is where the end of one section meets the end of the other, so rounding may put the crossing a hair beyond.
                if (t < -End || t > 1 + End || w < -End || w > 1 + End) continue;
                t = Math.Clamp(t, 0, 1);
                var at = new[] { a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]), a[2] + t * (b[2] - a[2]) };
                double apart = Math.Sqrt(Dot(Sub(at, corner), Sub(at, corner)));
                if (apart < nearest) (nearest, best) = (apart, at);
            }
        return best;
    }

    // The segments in which the plane through the corner square to the chord cuts the facets that come within a distance of it.
    private static List<(double[], double[])> Section(double[] corner, double[] along, List<(double[] A, double[] B, double[] C)> side, double within)
    {
        var segments = new List<(double[], double[])>();
        foreach (var (a, b, c) in side)
        {
            double da = Dot(Sub(a, corner), along), db = Dot(Sub(b, corner), along), dc = Dot(Sub(c, corner), along);
            if (da > 0 && db > 0 && dc > 0 || da < 0 && db < 0 && dc < 0) continue;
            var cuts = new List<double[]>();
            void Edge(double[] p, double dp, double[] q, double dq)
            {
                // A corner on the plane counts to one side of it: a facet with one there is cut too, and no gap is left at the corner.
                if (dp < 0 == dq < 0) return;
                double t = dp / (dp - dq);
                cuts.Add([p[0] + t * (q[0] - p[0]), p[1] + t * (q[1] - p[1]), p[2] + t * (q[2] - p[2])]);
            }
            Edge(a, da, b, db);
            Edge(b, db, c, dc);
            Edge(c, dc, a, da);
            if (cuts.Count == 2 && SegmentDistance(corner, cuts[0], cuts[1]) <= within) segments.Add((cuts[0], cuts[1]));
        }
        return segments;
    }

    // The sides a point is within reach of: a chord end is asked for by every node of the chord.
    private List<int> SidesAt(double[] point)
    {
        var key = (point[0], point[1], point[2]);
        if (!_on.TryGetValue(key, out var sides))
            _on[key] = sides = [.. Enumerable.Range(0, _sides.Value.Count).Where(side =>
                _sides.Value[side].Min(triangle => FamilySavedState.DistanceToTriangle(point, triangle.A, triangle.B, triangle.C)) <= Reach)];
        return sides;
    }

    private static double SegmentDistance(double[] point, double[] a, double[] b)
    {
        var edge = Sub(b, a);
        double length = Dot(edge, edge), at = length == 0 ? 0 : Math.Clamp(Dot(Sub(point, a), edge) / length, 0, 1);
        var off = Sub(point, [a[0] + at * edge[0], a[1] + at * edge[1], a[2] + at * edge[2]]);
        return Math.Sqrt(Dot(off, off));
    }

    private static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    private static double[] Cross(double[] a, double[] b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}
