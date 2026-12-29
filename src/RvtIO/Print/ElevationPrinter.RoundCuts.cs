using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    /// <summary>Finds the chords of one element that lie on a round cut and keeps the circle of each. A cylinder whose
    /// axis stands square to the cut plane is cut in a circle of its own radius about that axis, so a chord of a curved
    /// face with both ends on that circle stands for an arc of it. The cylinders are the ones the element's own faces
    /// carry, or those of its symbol where one rigid instance places them.</summary>
    /// <param name="circles">Receives the circle of each such chord, by the chord's index.</param>
    /// <param name="facetChords">The chords carved from curved faces: a flat face can end on the same circle.</param>
    internal static void AddRoundCuts(Dictionary<int, (double X, double Y, double Radius)> circles,
        RvtDocument document, GeometryData geometry,
        IReadOnlyList<(int Index, double X1, double Y1, double X2, double Y2)> facetChords,
        double[] horizontal, double[] vertical, double[] view)
    {
        var source = geometry;
        double[]? placement = null;
        if (geometry.Instances is [{ Transform: { Length: 12 } transform } instance])
        {
            if (!ElementBuilder.IsRigidPlacement(transform)
                || document.GetElement(instance.SymbolId)?.Geometry is not { } symbol) return;
            (source, placement) = (symbol, transform.ToArray());
        }

        var cut = new HashSet<(double X, double Y, double Radius)>();
        foreach (var face in source.Faces)
        {
            if (!face.CurvedSurface || face.AnalyticCylinderRadius is not (> 0 and < double.PositiveInfinity)
                || face.AnalyticCylinderOrigin is not { Length: 3 } origin
                || face.AnalyticCylinderAxis is not { Length: 3 } axis) continue;
            double[] along = [origin[0] + axis[0], origin[1] + axis[1], origin[2] + axis[2]];
            var from = placement == null ? origin : ElementBuilder.TransformGeometryPoint(origin, placement);
            var to = placement == null ? along : ElementBuilder.TransformGeometryPoint(along, placement);
            double x = to[0] - from[0], y = to[1] - from[1], z = to[2] - from[2];
            double square = Math.Abs(x * view[0] + y * view[1] + z * view[2]) / Math.Sqrt(x * x + y * y + z * z);
            if (!(square > 1 - 1e-9)) continue;
            cut.Add((
                (from[0] * horizontal[0] + from[1] * horizontal[1] + from[2] * horizontal[2]) * FeetToMillimetres,
                (from[0] * vertical[0] + from[1] * vertical[1] + from[2] * vertical[2]) * FeetToMillimetres,
                face.AnalyticCylinderRadius * FeetToMillimetres));
        }
        if (cut.Count == 0) return;

        foreach (var (index, x1, y1, x2, y2) in facetChords)
            foreach (var circle in cut)
            {
                if (!OnCircle(x1, y1, circle) || !OnCircle(x2, y2, circle)) continue;
                circles[index] = circle;
                break;
            }
    }

    // Within a tenth of a millimetre of model size, as a placed column is matched in a plan.
    private static bool OnCircle(double x, double y, (double X, double Y, double Radius) circle) =>
        Math.Abs(Math.Sqrt((x - circle.X) * (x - circle.X) + (y - circle.Y) * (y - circle.Y)) - circle.Radius) <= 0.1;

    /// <summary>What to stroke for an edge: the edge itself, or for a chord of a round cut the arc it stands for, as
    /// pieces no wider than a forty-eighth of a turn. The chord stays one edge until it is stroked, so that the lines
    /// behind the cut are still hidden under it.</summary>
    internal static IEnumerable<CollectedEdge> AlongArc(CollectedEdge chord)
    {
        // A chord that was since shortened or joined to another line no longer ends on the circle.
        if (chord.Round is not { } circle || !OnCircle(chord.X1, chord.Y1, circle) || !OnCircle(chord.X2, chord.Y2, circle))
        {
            yield return chord;
            yield break;
        }
        double from = Math.Atan2(chord.Y1 - circle.Y, chord.X1 - circle.X);
        double sweep = Math.IEEERemainder(Math.Atan2(chord.Y2 - circle.Y, chord.X2 - circle.X) - from, 2 * Math.PI);
        int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24) - 1e-9));
        (double X, double Y) previous = (chord.X1, chord.Y1);
        for (int i = 1; i <= pieces; i++)
        {
            double angle = from + sweep * i / pieces;
            var next = i == pieces ? (X: chord.X2, Y: chord.Y2)
                : (X: circle.X + circle.Radius * Math.Cos(angle), Y: circle.Y + circle.Radius * Math.Sin(angle));
            yield return chord with
            {
                X1 = previous.X, Y1 = previous.Y, X2 = next.X, Y2 = next.Y, Round = null, OnRound = true,
            };
            previous = next;
        }
    }
}
