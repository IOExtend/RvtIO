using RvtIO.BuiltIns;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private readonly record struct RoofSlope(ProjectionFace Face, double Facing);

    private static IEnumerable<ProjectionFace> OutlineRoofRidges(List<RoofSlope> slopes, double[] direction,
        double near, double? far)
    {
        var candidates = slopes.SelectMany(slope => Enumerable.Range(0, slope.Face.Points.Count)
            .Where(i => slope.Face.IncomingEdges?[i] != false)
            .Select(i =>
            {
                int start = (i + slope.Face.Points.Count - 1) % slope.Face.Points.Count;
                var a = slope.Face.Points[start];
                var b = slope.Face.Points[i];
                double da = Project(slope.Face.Ring[start], direction, 1);
                double db = Project(slope.Face.Ring[i], direction, 1);
                var keyA = Position(a, da);
                var keyB = Position(b, db);
                var key = keyA.CompareTo(keyB) < 0 ? (keyA, keyB) : (keyB, keyA);
                return (slope, i, a, b, da, db, key);
            }));
        var outlines = new Dictionary<ProjectionFace, bool[]>();
        foreach (var edge in candidates.GroupBy(c => c.key))
        {
            if (edge.Take(3).ToArray() is not [var a, var b]
                || a.slope.Face.FaceIndex == b.slope.Face.FaceIndex || a.slope.Facing * b.slope.Facing >= 0
                || Math.Abs(a.da - near) <= 1e-6 && Math.Abs(a.db - near) <= 1e-6
                || far is double bound && Math.Abs(a.da - bound) <= 1e-6 && Math.Abs(a.db - bound) <= 1e-6)
                continue;
            // At a ridge both projected slopes fall below their shared 3D edge. A valley has the reverse sign.
            double dx = a.b.X - a.a.X;
            if (Math.Abs(dx) <= 0.1) continue;
            int below = -Math.Sign(dx);
            if (ProjectedSide(a.a, a.b, a.slope.Face.Points) != below
                || ProjectedSide(a.a, a.b, b.slope.Face.Points) != below) continue;
            Mark(a.slope.Face, a.i);
            Mark(b.slope.Face, b.i);
        }

        foreach (var (face, sides) in outlines)
            yield return face with { CategoryId = (int)BuiltInCategory.OST_RoofsInteriorEdges, IncomingEdges = sides };

        void Mark(ProjectionFace face, int index)
        {
            if (!outlines.TryGetValue(face, out var sides)) outlines[face] = sides = new bool[face.Points.Count];
            sides[index] = true;
        }

        static (long X, long Y, long D) Position((double X, double Y) p, double depth)
            => ((long)Math.Round(p.X * 10), (long)Math.Round(p.Y * 10), (long)Math.Round(depth * 10));
    }
}
