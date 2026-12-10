namespace RvtIO.Print;

/// <summary>The geometry behind clipping an edge to the stretches nearer faces leave visible. A point of an edge is
/// named by its parameter, 0 at the start and 1 at the end.</summary>
public static partial class ElevationPrinter
{
    private sealed record OcclusionFacet(List<(double X, double Y)> Points, FaceDepth Depth);

    /// <summary>The depth of a flat face at a point of the sheet: its plane, held within the depths of its corners, so
    /// that a face seen almost edge-on is never read nearer or farther than it stands.</summary>
    internal sealed record FaceDepth(double Dx, double Dy, double OriginDepth, double Near, double Far)
    {
        internal double At(double x, double y) => Math.Clamp(OriginDepth + Dx * x + Dy * y, Near, Far);

        /// <summary>Null for a ring that is not flat within 0.01 mm, or is seen edge-on. The three axes of the view
        /// have to be square to one another.</summary>
        internal static FaceDepth? Of(IReadOnlyList<double[]> ring, double[] horizontal, double[] vertical,
            double[] view)
        {
            // Newell's normal, taken from the first corner so that a model far from its origin keeps its precision.
            var first = ring[0];
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                x += (a[1] - b[1]) * (a[2] + b[2] - 2 * first[2]);
                y += (a[2] - b[2]) * (a[0] + b[0] - 2 * first[0]);
                z += (a[0] - b[0]) * (a[1] + b[1] - 2 * first[1]);
            }
            double length = Math.Sqrt(x * x + y * y + z * z);
            if (!(length > 1e-9)) return null;
            double[] normal = [x / length, y / length, z / length];
            double Along(double[] axis, double[] point) => axis[0] * point[0] + axis[1] * point[1] + axis[2] * point[2];
            double offset = Along(normal, first);
            double facing = Along(normal, view);
            if (Math.Abs(facing) < 1e-9 || ring.Any(point => Math.Abs(Along(normal, point) - offset) > 0.01))
                return null;
            double near = double.MaxValue, far = double.MinValue;
            foreach (var point in ring)
            {
                double depth = Along(view, point);
                near = Math.Min(near, depth);
                far = Math.Max(far, depth);
            }
            return new FaceDepth(-Along(normal, horizontal) / facing, -Along(normal, vertical) / facing,
                offset / facing, near, far);
        }

        /// <summary>Adds the parameters at which the depth along an edge starts or stops being held at a corner.</summary>
        internal void AddKinks(CollectedEdge edge, List<double> parameters)
        {
            double start = OriginDepth + Dx * edge.X1 + Dy * edge.Y1;
            double change = Dx * (edge.X2 - edge.X1) + Dy * (edge.Y2 - edge.Y1);
            if (Math.Abs(change) < 1e-12) return;
            foreach (double bound in (ReadOnlySpan<double>)[Near, Far])
            {
                double parameter = (bound - start) / change;
                if (parameter > 0 && parameter < 1) parameters.Add(parameter);
            }
        }
    }

    /// <summary>Adds the parameters at which an edge can pass into or out of a ring: where it crosses a side, and level
    /// with a corner within half a millimetre of its line, where a side runs along it.</summary>
    private static void AddRingBreaks(CollectedEdge edge, List<(double X, double Y)> ring, List<double> parameters)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
        double lengthSquared = dx * dx + dy * dy, tolerance = 0.5 * Math.Sqrt(lengthSquared);
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            double ex = b.X - a.X, ey = b.Y - a.Y, ax = a.X - edge.X1, ay = a.Y - edge.Y1;
            double denominator = dx * ey - dy * ex;
            if (Math.Abs(denominator) > 1e-9)
            {
                double parameter = (ax * ey - ay * ex) / denominator, side = (ax * dy - ay * dx) / denominator;
                if (parameter > 0 && parameter < 1 && side >= 0 && side <= 1) parameters.Add(parameter);
            }
            if (Math.Abs(ax * dy - ay * dx) > tolerance) continue;
            double level = (ax * dx + ay * dy) / lengthSquared;
            if (level > 0 && level < 1) parameters.Add(level);
        }
    }

    /// <summary>The part of a stretch where a margin, linear between its values at the two ends, is below zero.</summary>
    private static (double From, double To)? BelowZero(double from, double to, double atFrom, double atTo)
    {
        if (atFrom >= 0 && atTo >= 0) return null;
        if (atFrom < 0 && atTo < 0) return (from, to);
        double root = from + (to - from) * atFrom / (atFrom - atTo);
        return atFrom < 0 ? (from, root) : (root, to);
    }

    /// <summary>The cells of an occlusion grid that an edge passes within half a millimetre of, column by column.</summary>
    private static IEnumerable<int> CellsAlong(CollectedEdge edge, double minX, double minY, double cellWidth,
        double cellHeight, int cells)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
        int Cell(double offset, double size) => Math.Clamp((int)(offset / size), 0, cells - 1);
        int first = Cell(Math.Min(edge.X1, edge.X2) - 0.5 - minX, cellWidth);
        int last = Cell(Math.Max(edge.X1, edge.X2) + 0.5 - minX, cellWidth);
        for (int column = first; column <= last; column++)
        {
            double from = Math.Min(edge.Y1, edge.Y2), to = Math.Max(edge.Y1, edge.Y2);
            if (Math.Abs(dx) > 1e-9)
            {
                double a = edge.Y1 + dy * Math.Clamp((minX + column * cellWidth - 0.5 - edge.X1) / dx, 0, 1);
                double b = edge.Y1 + dy * Math.Clamp((minX + (column + 1) * cellWidth + 0.5 - edge.X1) / dx, 0, 1);
                from = Math.Min(a, b);
                to = Math.Max(a, b);
            }
            int low = Cell(from - 0.5 - minY, cellHeight), high = Cell(to + 0.5 - minY, cellHeight);
            for (int row = low; row <= high; row++) yield return row * cells + column;
        }
    }

    private static List<(double From, double To)> JoinStretches(IEnumerable<(double From, double To)> stretches)
    {
        var joined = new List<(double From, double To)>();
        foreach (var stretch in stretches.OrderBy(stretch => stretch.From))
            if (joined.Count > 0 && stretch.From <= joined[^1].To + 1e-9)
                joined[^1] = (joined[^1].From, Math.Max(joined[^1].To, stretch.To));
            else
                joined.Add(stretch);
        return joined;
    }

    /// <summary>The stretches of [from, to] between joined stretches, however short.</summary>
    private static IEnumerable<(double From, double To)> Between(List<(double From, double To)> without,
        double from, double to)
    {
        double cursor = from;
        foreach (var (start, end) in without)
        {
            if (end <= cursor || start >= to) continue;
            if (Math.Min(start, to) > cursor) yield return (cursor, Math.Min(start, to));
            cursor = Math.Max(cursor, end);
        }
        if (to > cursor) yield return (cursor, to);
    }

    /// <summary>How far an edge stays within <paramref name="gap"/> of the side of the rings that it crosses at a point
    /// of it, back and ahead from that point in the parameter of the edge: the side that passes within 0.001 mm of the
    /// point at the steepest angle counts, with its ends; null where no side crosses there or the gap is none.</summary>
    // shortcut: at a corner of a ring the steeper of its two sides counts.
    private static (double Back, double Ahead)? GapReach(CollectedEdge edge, double at, double gap,
        IEnumerable<List<(double X, double Y)>> rings)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1, length = Math.Sqrt(dx * dx + dy * dy);
        if (!(gap > 0) || !(length > 0)) return null;
        double ux = dx / length, uy = dy / length;
        double x = edge.X1 + dx * at, y = edge.Y1 + dy * at;
        double steepest = 0;
        (double X, double Y) from = default, to = default;
        foreach (var ring in rings)
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                double ex = b.X - a.X, ey = b.Y - a.Y, sideSquared = ex * ex + ey * ey;
                if (sideSquared < 1e-18) continue;
                double along = Math.Clamp(((x - a.X) * ex + (y - a.Y) * ey) / sideSquared, 0, 1);
                double offX = a.X + ex * along - x, offY = a.Y + ey * along - y;
                if (offX * offX + offY * offY > 1e-6) continue;
                double sine = Math.Abs(ux * ey - uy * ex) / Math.Sqrt(sideSquared);
                if (sine > 1e-6 && sine > steepest) (steepest, from, to) = (sine, a, b);
            }
        if (steepest == 0) return null;

        // The points of the line of the edge within the gap of the side form one stretch: the part between the two
        // lines parallel to the side, as far as the side reaches, and the parts within the circles about its ends.
        double lo = 0, hi = 0;
        Circle(from);
        Circle(to);
        double sideLength = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
        double wx = (to.X - from.X) / sideLength, wy = (to.Y - from.Y) / sideLength;
        double across = (x - from.X) * -wy + (y - from.Y) * wx, acrossRate = ux * -wy + uy * wx;
        double low = (-gap - across) / acrossRate, high = (gap - across) / acrossRate;
        if (low > high) (low, high) = (high, low);
        double alongSide = (x - from.X) * wx + (y - from.Y) * wy, alongRate = ux * wx + uy * wy;
        if (Math.Abs(alongRate) > 1e-12)
        {
            double first = -alongSide / alongRate, last = (sideLength - alongSide) / alongRate;
            low = Math.Max(low, Math.Min(first, last));
            high = Math.Min(high, Math.Max(first, last));
        }
        if (low <= high) (lo, hi) = (Math.Min(lo, low), Math.Max(hi, high));
        return (-lo / length, hi / length);

        void Circle((double X, double Y) centre)
        {
            double b = ux * (x - centre.X) + uy * (y - centre.Y);
            double c = (x - centre.X) * (x - centre.X) + (y - centre.Y) * (y - centre.Y) - gap * gap;
            if (b * b - c is var square and >= 0)
                (lo, hi) = (Math.Min(lo, -b - Math.Sqrt(square)), Math.Max(hi, -b + Math.Sqrt(square)));
        }
    }

    /// <summary>Adds the pieces of an edge between joined stretches, within [from, to]. An edge nothing is taken from
    /// stays the same object, however short; a cut piece of 0.1 mm or less is dropped. A cut view line keeps its dash
    /// origin.</summary>
    // shortcut: a piece keeps the depths of the whole edge; give it its own if a later pass picks the wrong one of two
    // lines.
    internal static void AddPieces(List<CollectedEdge> pieces, CollectedEdge edge,
        List<(double From, double To)> without, double from = 0, double to = 1)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1, length = Math.Sqrt(dx * dx + dy * dy);
        double cursor = from;
        foreach (var (start, end) in without)
        {
            if (end <= cursor || start >= to) continue;
            Add(cursor, Math.Min(start, to));
            cursor = Math.Max(cursor, end);
        }
        Add(cursor, to);

        void Add(double start, double end)
        {
            if (start <= 1e-9 && end >= 1 - 1e-9) pieces.Add(edge);
            else if ((end - start) * length > 0.1)
                pieces.Add(edge with
                {
                    X1 = edge.X1 + dx * start, Y1 = edge.Y1 + dy * start,
                    X2 = edge.X1 + dx * end, Y2 = edge.Y1 + dy * end,
                    Unsliced = edge.Unsliced ?? edge,
                    UnclippedViewLine = edge.ViewLineStyleId > 0
                        ? edge.UnclippedViewLine ?? edge : edge.UnclippedViewLine,
                });
        }
    }
}
