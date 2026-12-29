using RvtIO.Geometry.Meshing;

namespace RvtIO.Geometry;

internal static class PlanarBoundary
{
    /// <summary>Whether the signed coverage of these coplanar loops cancels. Loop winding is ignored: the sign
    /// adds or subtracts the enclosed area. A split edge cancels against the same edge in one piece.</summary>
    internal static bool Cancels(IEnumerable<(List<(double X, double Y)> Loop, int Sign)> loops, double tolerance)
    {
        var edges = new List<((double X, double Y) Start, (double X, double Y) End, double Length, int Sign)>();
        foreach (var (loop, sign) in loops)
        {
            double area = GeTess.SignedArea(loop);
            if (!double.IsFinite(area)) return false;
            int winding = area < 0 ? -sign : sign;
            for (int i = 0; i < loop.Count; i++)
            {
                var (start, end) = (loop[i], loop[(i + 1) % loop.Count]);
                double length = double.Hypot(end.X - start.X, end.Y - start.Y);
                if (!double.IsFinite(length)) return false;
                if (length > tolerance) edges.Add((start, end, length, winding));
            }
        }
        // Internal seams contribute opposite directions. On each supporting line, the signed boundary is zero
        // if the running sum of the projected edge starts and ends is zero between distinct endpoints.
        edges.Sort((a, b) => b.Length.CompareTo(a.Length));
        while (edges.Count > 0)
        {
            var (origin, end, length, _) = edges[0];
            double x = (end.X - origin.X) / length, y = (end.Y - origin.Y) / length;
            bool OnLine((double X, double Y) p) => Math.Abs(x * (p.Y - origin.Y) - y * (p.X - origin.X)) <= tolerance;
            double Along((double X, double Y) p) => x * (p.X - origin.X) + y * (p.Y - origin.Y);
            var changes = new List<(double At, int Delta)>();
            edges.RemoveAll(edge =>
            {
                if (!OnLine(edge.Start) || !OnLine(edge.End)) return false;
                changes.Add((Along(edge.Start), edge.Sign));
                changes.Add((Along(edge.End), -edge.Sign));
                return true;
            });
            if (changes.Count == 0 || changes.Exists(change => !double.IsFinite(change.At))) return false;
            changes.Sort((a, b) => a.At.CompareTo(b.At));
            for (int i = 0; i < changes.Count;)
            {
                double start = changes[i].At;
                int balance = 0;
                do balance += changes[i++].Delta;
                while (i < changes.Count && changes[i].At - start <= tolerance);
                if (balance != 0) return false;
            }
        }
        return true;
    }
}
