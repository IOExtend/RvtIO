using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    /// <summary>Finds the chords of one element that lie on a round cut and keeps the centre of each. A cylinder whose
    /// axis stands square to the cut plane is cut in a circle of its own radius about that axis, so a chord with both
    /// ends on that circle stands for an arc of it. The cylinders are the ones the element's own faces carry, or those
    /// of its symbol where one rigid instance places them.</summary>
    internal static void AddRoundCuts(Dictionary<int, (double X, double Y)> centres, RvtDocument document,
        GeometryData geometry, IReadOnlyList<(double X1, double Y1, double X2, double Y2)> chords, int firstIndex,
        double[] horizontal, double[] vertical, double[] view)
    {
        var source = geometry;
        double[]? placement = null;
        if (geometry.Instances is [{ Transform: { Length: 12 } transform } instance])
        {
            if (!ElementBuilder.IsRigidPlacement(transform)
                || document.GetElement(instance.SymbolId)?.Geometry is not { } symbol) return;
            (source, placement) = (symbol, transform);
        }

        var circles = new HashSet<(double X, double Y, double Radius)>();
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
            circles.Add((
                (from[0] * horizontal[0] + from[1] * horizontal[1] + from[2] * horizontal[2]) * FeetToMillimetres,
                (from[0] * vertical[0] + from[1] * vertical[1] + from[2] * vertical[2]) * FeetToMillimetres,
                face.AnalyticCylinderRadius * FeetToMillimetres));
        }
        if (circles.Count == 0) return;

        for (int i = 0; i < chords.Count; i++)
        {
            var (x1, y1, x2, y2) = chords[i];
            foreach (var (x, y, radius) in circles)
            {
                // Within a tenth of a millimetre of model size, as a placed column is matched in a plan.
                if (Math.Abs(Math.Sqrt((x1 - x) * (x1 - x) + (y1 - y) * (y1 - y)) - radius) > 0.1
                    || Math.Abs(Math.Sqrt((x2 - x) * (x2 - x) + (y2 - y) * (y2 - y)) - radius) > 0.1) continue;
                centres[firstIndex + i] = (x, y);
                break;
            }
        }
    }

    /// <summary>The arc a chord of a round cut stands for, as pieces no wider than a forty-eighth of a turn.</summary>
    internal static IEnumerable<CollectedEdge> AlongArc(CollectedEdge chord, (double X, double Y) centre)
    {
        double from = Math.Atan2(chord.Y1 - centre.Y, chord.X1 - centre.X);
        double sweep = Math.IEEERemainder(Math.Atan2(chord.Y2 - centre.Y, chord.X2 - centre.X) - from, 2 * Math.PI);
        double radius = Math.Sqrt((chord.X1 - centre.X) * (chord.X1 - centre.X)
            + (chord.Y1 - centre.Y) * (chord.Y1 - centre.Y));
        int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24) - 1e-9));
        (double X, double Y) previous = (chord.X1, chord.Y1);
        for (int i = 1; i <= pieces; i++)
        {
            double angle = from + sweep * i / pieces;
            var next = i == pieces ? (X: chord.X2, Y: chord.Y2)
                : (X: centre.X + radius * Math.Cos(angle), Y: centre.Y + radius * Math.Sin(angle));
            yield return chord with { X1 = previous.X, Y1 = previous.Y, X2 = next.X, Y2 = next.Y, OnRound = true };
            previous = next;
        }
    }
}
