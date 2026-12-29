using System.Globalization;

namespace RvtIO.Families;

/// <summary>
/// Whether the profiles of solved variable values still describe the forms of the family: every segment keeps a length
/// and its direction, segments meet only where consecutive ones of a loop share a corner, every loop stays inside the
/// loops it was inside, an extrusion ends above its start, and a labelled dimension is not below zero: Revit saves labelled
/// dimensions of no length, and what one collapses is refused by these checks of the forms.
/// </summary>
internal static class FamilyContourChecks
{
    private const double Tolerance = 1e-6; // feet

    public static RvtFamilyRefusal? Check(FamilyModel model, IReadOnlyList<double> positions,
        IReadOnlyDictionary<long, double> values)
    {
        foreach (var equation in model.Equations)
            if (!equation.IsOffset && equation.ParameterId is long parameter && values.TryGetValue(parameter, out double value)
                && !(value >= -Tolerance))
                return Refused(parameter);
        var stored = model.Variables.Select(variable => variable.Stored).ToArray();
        foreach (var extrusion in model.Extrusions)
            if (!Holds(extrusion, positions, stored)) return Refused(extrusion.ElementId);
        foreach (var revolution in model.Revolutions)
            if (!FamilyRevolutionBuilder.Holds(revolution, positions, stored)) return Refused(revolution.ElementId);
        foreach (var sweep in model.Sweeps)
            if (!FamilySweepBuilder.Holds(sweep, positions, stored) || !KeepsCapOrder(sweep, positions, stored))
                return Refused(sweep.ElementId);
        return null;
    }

    /// <summary>Whether the caps of the extrusion a path of picked edges is on (<see cref="FamilySweep.CapEdgeCaps"/>) lie in the order
    /// they have as saved. The history numbers the caps of an edge by their offsets, so a type that swaps them would have the edge
    /// the file names on the other cap, where the path is not; and with no depth the cap is not told.</summary>
    private static bool KeepsCapOrder(FamilySweep sweep, IReadOnlyList<double> positions, double[] stored) =>
        sweep.CapEdgeCaps is not { } caps
        || (positions[caps.End] - positions[caps.Start]) * Math.Sign(stored[caps.End] - stored[caps.Start]) > Tolerance;

    /// <summary>The angle of the vector (<paramref name="x"/>, <paramref name="y"/>) from the x axis, in (-pi, pi]. Built of
    /// additions, products, quotients and square roots only, which every engine rounds the same: the library functions of .NET and
    /// of the page differ in the last bit, and a polygon whose points are cut along an angle then triangulates two ways.</summary>
    internal static double Atan2(double y, double x)
    {
        double ax = Math.Abs(x), ay = Math.Abs(y);
        if (ax == 0 && ay == 0) return 0;
        // The arc tangent of a ratio up to 1, halved three times (atan t = 2 atan(t / (1 + sqrt(1 + t t)))), then its series.
        double t = Math.Min(ax, ay) / Math.Max(ax, ay);
        for (int i = 0; i < 3; i++) t /= 1 + Math.Sqrt(1 + t * t);
        double t2 = t * t;
        double angle = 8 * t * (1 + t2 * (-1.0 / 3 + t2 * (1.0 / 5 + t2 * (-1.0 / 7 + t2 * (1.0 / 9 + t2 * (-1.0 / 11 + t2 * (1.0 / 13 + t2 * (-1.0 / 15))))))));
        if (ay > ax) angle = Math.PI / 2 - angle;
        if (x < 0) angle = Math.PI - angle;
        return y < 0 ? -angle : angle;
    }

    /// <summary>The cosine and sine of <paramref name="x"/> in the same way as <see cref="Atan2"/>, for angles of a few turns.
    /// The page script has the same code.</summary>
    internal static (double Cos, double Sin) CosSin(double x)
    {
        double k = Math.Floor(x * 0.6366197723675814 + 0.5);
        double r = ((x - k * 1.57079632673412561417e+00) - k * 6.07710050630396597660e-11) - k * 2.02226624871116645580e-21;
        double r2 = r * r;
        double sin = r * (1 + r2 * (-1.0 / 6 + r2 * (1.0 / 120 + r2 * (-1.0 / 5040 + r2 * (1.0 / 362880 + r2 * (-1.0 / 39916800 + r2 * (1.0 / 6227020800 + r2 * (-1.0 / 1307674368000 + r2 * (1.0 / 355687428096000)))))))));
        double cos = 1 + r2 * (-0.5 + r2 * (1.0 / 24 + r2 * (-1.0 / 720 + r2 * (1.0 / 40320 + r2 * (-1.0 / 3628800 + r2 * (1.0 / 479001600 + r2 * (-1.0 / 87178291200 + r2 * (1.0 / 20922789888000))))))));
        return ((long)k & 3) switch { 0 => (cos, sin), 1 => (-sin, cos), 2 => (-cos, -sin), _ => (sin, -cos) };
    }

    /// <summary>The points between the ends of an arc, in the order it is run, where it is cut into its facets. With
    /// <paramref name="facetsPerTurn"/> above 0 it is cut into as many as a circle of that many has for it, never fewer. An arc of
    /// no whole quarters (<c>Quarters</c> 0) runs from the corner <paramref name="start"/> to the corner <paramref name="end"/>;
    /// a part of an ellipse is of whole quarters, cut at equal steps of its angle.</summary>
    internal static IEnumerable<(double U, double V)> Between(FamilyArcSegment arc, IReadOnlyList<double> positions, int facetsPerTurn,
        (double U, double V) start, (double U, double V) end)
    {
        double centreU = positions[arc.CenterU], centreV = positions[arc.CenterV], radius = positions[arc.Radius];
        double radiusV = arc.RadiusV is int across ? positions[across] : radius;
        if (arc.Quarters == 0)
        {
            double first = Atan2(start.V - centreV, start.U - centreU);
            double turn = arc.Way * (Atan2(end.V - centreV, end.U - centreU) - first);
            turn -= 2 * Math.PI * Math.Floor(turn / (2 * Math.PI));
            int cut = facetsPerTurn > 0 ? Math.Max(arc.Facets, (int)Math.Ceiling(turn / (2 * Math.PI) * facetsPerTurn)) : arc.Facets;
            for (int facet = 1; facet < cut; facet++)
            {
                double angle = first + arc.Way * turn * facet / cut;
                var (cos, sin) = CosSin(angle);
                yield return (centreU + radius * cos, centreV + radius * sin);
            }
            yield break;
        }
        int facets = facetsPerTurn > 0 ? Math.Max(arc.Facets, (int)Math.Ceiling(arc.Quarters * facetsPerTurn / 4.0)) : arc.Facets;
        for (int facet = 1; facet < facets; facet++)
        {
            // The ends lie on the axes through the centre, so the direction of the start is a multiple of a quarter turn.
            double angle = Math.PI / 2 * (arc.StartQuarter + (double)arc.Way * arc.Quarters * facet / facets);
            var (cos, sin) = CosSin(angle);
            yield return (centreU + radius * cos, centreV + radiusV * sin);
        }
    }

    /// <summary>The outlines of the loops of <paramref name="extrusion"/> in the two axes that follow its own, which are
    /// right-handed with it: the corners, with the points between them where a segment is an arc, which the file stores as a
    /// row of flat faces (see <see cref="Between"/>). <c>Segments[p]</c> is the segment of the loop whose outline edge starts at
    /// point p.</summary>
    internal static List<((double U, double V)[] Points, int[] Segments)> Outlines(FamilyExtrusion extrusion,
        IReadOnlyList<double> positions, int facetsPerTurn = 0) =>
        Outlines(extrusion.Loops, extrusion.Arcs, extrusion.Axis, positions, facetsPerTurn);

    internal static List<((double U, double V)[] Points, int[] Segments)> Outlines(
        IReadOnlyList<IReadOnlyList<FamilyVertex>> loops, IReadOnlyList<IReadOnlyList<FamilyArcSegment?>>? arcs, int axis,
        IReadOnlyList<double> positions, int facetsPerTurn)
    {
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;
        return [.. loops.Select((loop, l) =>
        {
            var points = new List<(double U, double V)>();
            var segments = new List<int>();
            (double U, double V) Corner(int i) => (positions[Component(loop[i], u)], positions[Component(loop[i], v)]);
            for (int i = 0; i < loop.Count; i++)
            {
                points.Add(Corner(i));
                segments.Add(i);
                if (arcs?[l][i] is not { } arc) continue;
                foreach (var point in Between(arc, positions, facetsPerTurn, Corner(i), Corner((i + 1) % loop.Count)))
                {
                    points.Add(point);
                    segments.Add(i);
                }
            }
            return (points.ToArray(), segments.ToArray());
        })];
    }

    internal static List<(double U, double V)[]> Profiles(FamilyExtrusion extrusion, IReadOnlyList<double> positions) =>
        [.. Outlines(extrusion, positions).Select(outline => outline.Points)];

    /// <summary>The outline of the profile at the end of a blend, as <see cref="Outlines(FamilyExtrusion, IReadOnlyList{double}, int)"/>
    /// has that at the start: segment i of the one is joined to segment i of the other.</summary>
    internal static ((double U, double V)[] Points, int[] Segments) EndOutline(FamilyExtrusion extrusion, IReadOnlyList<double> positions,
        int facetsPerTurn = 0) =>
        Outlines([extrusion.Blend!.Loop], extrusion.Blend.Arcs == null ? null : [extrusion.Blend.Arcs], extrusion.Axis, positions,
            facetsPerTurn)[0];

    /// <summary>[i, j] is true when loop j lies inside loop i; the loops do not meet each other.</summary>
    internal static bool[,] Nesting(IReadOnlyList<(double U, double V)[]> loops)
    {
        var inside = new bool[loops.Count, loops.Count];
        for (int i = 0; i < loops.Count; i++)
            for (int j = 0; j < loops.Count; j++)
                inside[i, j] = i != j && Contains(loops[i], loops[j][0]);
        return inside;
    }

    private static bool Holds(FamilyExtrusion extrusion, IReadOnlyList<double> positions, double[] stored)
    {
        double height = positions[extrusion.End] - positions[extrusion.Start];
        // A blend may be drawn from the higher profile to the lower one; it is the same solid turned inside out.
        if (!((extrusion.Blend == null ? height : Math.Abs(height)) > Tolerance && double.IsFinite(height))) return false;
        // Which cap the file stores looking into the solid is known only for the way the saved type draws it.
        if (extrusion.Blend is { StartInward: true } or { EndInward: true } && !(height * (stored[extrusion.End] - stored[extrusion.Start]) > 0))
            return false;
        // A radius that is not above zero is no arc.
        foreach (var arc in (extrusion.Arcs ?? []).SelectMany(loop => loop).Concat(extrusion.Blend?.Arcs ?? []).OfType<FamilyArcSegment>())
            foreach (int radius in arc.RadiusV is int across ? [arc.Radius, across] : new[] { arc.Radius })
                if (!(positions[radius] > Tolerance && double.IsFinite(positions[radius]))) return false;
        // The profile at the end of a blend holds as the one at the start does, and so keeps the way it turns.
        return OutlinesHold(Profiles(extrusion, positions), Profiles(extrusion, stored))
            && (extrusion.Blend == null || OutlinesHold([EndOutline(extrusion, positions).Points], [EndOutline(extrusion, stored).Points]));
    }

    /// <summary>Whether the outlines of a profile keep what <paramref name="saved"/>, those of its stored positions, have: every
    /// edge a length and its direction, edges meeting only at the corner two that follow each other share, and every loop
    /// inside the loops it was inside.</summary>
    internal static bool OutlinesHold(IReadOnlyList<(double U, double V)[]> loops, IReadOnlyList<(double U, double V)[]> saved)
    {
        var segments = new List<(int Loop, int Index, (double U, double V) A, (double U, double V) B)>();
        for (int l = 0; l < loops.Count; l++)
        {
            int count = loops[l].Length;
            if (count < 3) return false;
            for (int i = 0; i < count; i++)
            {
                var (a, b) = (loops[l][i], loops[l][(i + 1) % count]);
                var (du, dv) = (b.U - a.U, b.V - a.V);
                var (savedA, savedB) = (saved[l][i], saved[l][(i + 1) % count]);
                // Both comparisons are false for a position that is not a number.
                if (!(Math.Sqrt(du * du + dv * dv) > Tolerance
                    && du * (savedB.U - savedA.U) + dv * (savedB.V - savedA.V) > 0)) return false;
                segments.Add((l, i, a, b));
            }
        }

        for (int first = 0; first < segments.Count; first++)
            for (int second = first + 1; second < segments.Count; second++)
            {
                var (s, t) = (segments[first], segments[second]);
                bool follows = s.Loop == t.Loop && (s.Index + 1) % loops[s.Loop].Length == t.Index;
                bool precedes = s.Loop == t.Loop && (t.Index + 1) % loops[s.Loop].Length == s.Index;
                if (follows || precedes)
                {
                    // They share a corner; neither may run back along the other.
                    var (before, after) = follows ? (s, t) : (t, s);
                    if (Distance(before.A, after.A, after.B) <= Tolerance
                        || Distance(after.B, before.A, before.B) <= Tolerance) return false;
                }
                else if (Cross(s.A, s.B, t.A) * Cross(s.A, s.B, t.B) < 0 && Cross(t.A, t.B, s.A) * Cross(t.A, t.B, s.B) < 0
                    || Distance(s.A, t.A, t.B) <= Tolerance || Distance(s.B, t.A, t.B) <= Tolerance
                    || Distance(t.A, s.A, s.B) <= Tolerance || Distance(t.B, s.A, s.B) <= Tolerance) return false;
            }

        return Nesting(loops).Cast<bool>().SequenceEqual(Nesting(saved).Cast<bool>());
    }

    private static double Cross((double U, double V) a, (double U, double V) b, (double U, double V) point) =>
        (b.U - a.U) * (point.V - a.V) - (b.V - a.V) * (point.U - a.U);

    // From a point to the segment a-b, which has a length.
    internal static double Distance((double U, double V) point, (double U, double V) a, (double U, double V) b)
    {
        var (du, dv) = (b.U - a.U, b.V - a.V);
        double along = Math.Clamp(((point.U - a.U) * du + (point.V - a.V) * dv) / (du * du + dv * dv), 0, 1);
        var (x, y) = (point.U - a.U - along * du, point.V - a.V - along * dv);
        return Math.Sqrt(x * x + y * y);
    }

    private static bool Contains((double U, double V)[] loop, (double U, double V) point)
    {
        bool inside = false;
        for (int i = 0; i < loop.Length; i++)
        {
            var (a, b) = (loop[i], loop[(i + 1) % loop.Length]);
            if ((a.V > point.V) != (b.V > point.V) && point.U < a.U + (point.V - a.V) / (b.V - a.V) * (b.U - a.U))
                inside = !inside;
        }
        return inside;
    }

    private static RvtFamilyRefusal Refused(long id) =>
        new("degenerate-geometry", id.ToString(CultureInfo.InvariantCulture));
}
