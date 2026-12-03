using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private const int LegacyRailCategory = (int)BuiltInCategory.OST_StairsRailingRail;
    private const int LegacyRailAboveCategory = (int)BuiltInCategory.OST_StairsRailingAboveCut;

    private static List<LegacyStairStroke>? LegacyRailOutline(Element railing,
        TfBlockDeserializer.SavedRailingPlanLoop[] loops, double firstRise, double cut,
        Point a, Point b, Point forward, Point across, bool closedStringers)
    {
        if (loops.Length < 2 || loops.Length % 2 != 0
            || loops.Any(loop => loop.Lines.Length == 0 || loop.Heights.Length != loop.Lines.Length * 2)
            || railing.SerializedBaseRailingSymbolId is not int symbol
            || railing.Geometry?.Instances is not { Count: > 0 } instances) return null;
        const double tolerance = 1e-7;
        double low = loops.Min(loop => loop.Heights.Min());
        var placements = instances.Where(instance => instance.SymbolId == symbol
            && instance.Transform is { Length: 12 } t && ElementBuilder.IsRigidPlacement(t)
            && Math.Abs(t[8] - 1) < tolerance && Math.Abs(t[2]) < tolerance && Math.Abs(t[5]) < tolerance
            && Math.Abs(low + t[11] - firstRise) < tolerance).Take(2).ToArray();
        if (placements is not [{ Transform: { } placement }]) return null;

        var strokes = new List<LegacyStairStroke>();
        var breaks = new List<Point>();
        var seenAbove = new HashSet<(Point From, Point To)>();
        for (int i = 0; i < loops.Length; i += 2)
        {
            var first = loops[i].Lines;
            var second = loops[i + 1].Lines;
            if (!IsChain(first) || !IsChain(second)
                || !Same(Start(first[0]), Start(second[0])) || !Same(End(first[^1]), End(second[^1])))
                return null;
            if (!Draw(loops[i], i == 0) || !Draw(loops[i + 1], i == 0)) return null;
        }
        if (breaks.Count != 2) return null;
        strokes.Add(LegacyStroke(breaks[0], breaks[1], LegacyRailCategory));
        return strokes;

        bool Draw(TfBlockDeserializer.SavedRailingPlanLoop loop, bool top)
        {
            for (int i = 0; i < loop.Lines.Length; i++)
            {
                var line = loop.Lines[i];
                Point p = Place(Start(line)), q = Place(End(line));
                bool pBelow = loop.Heights[2 * i] + placement[11] < cut;
                bool qBelow = loop.Heights[2 * i + 1] + placement[11] < cut;
                if (pBelow != qBelow)
                {
                    Point onSide = (p.X + q.X - a.X - b.X) * across.X + (p.Y + q.Y - a.Y - b.Y) * across.Y <= 0 ? a : b;
                    double d0 = Distance(p, onSide), d1 = Distance(q, onSide);
                    double f = d0 / (d0 - d1);
                    if (!(f >= 0 && f <= 1)) return false;
                    Point cross = (p.X + f * (q.X - p.X), p.Y + f * (q.Y - p.Y));
                    if (top && !breaks.Any(point => Same(cross, point))) breaks.Add(cross);
                    if (top) strokes.Add(LegacyStroke(pBelow ? p : q, cross, LegacyRailCategory));
                    Above(cross, pBelow ? q : p);
                }
                else if (!pBelow)
                    Above(p, q);
                else if (top)
                    strokes.Add(LegacyStroke(p, q, LegacyRailCategory));
            }
            return true;
        }

        void Above(Point p, Point q)
        {
            // Rails at different elevations can share the same projection.
            Point from = (Math.Round(p.X, 7), Math.Round(p.Y, 7));
            Point to = (Math.Round(q.X, 7), Math.Round(q.Y, 7));
            if (from != to && seenAbove.Add(from.CompareTo(to) <= 0 ? (from, to) : (to, from)))
                strokes.Add(LegacyStroke(p, q, LegacyRailAboveCategory));
        }

        double Distance(Point p, Point onSide) => closedStringers
            ? (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)
            : (p.X - onSide.X) * forward.X + (p.Y - onSide.Y) * forward.Y;
        Point Place(Point p) => (placement[9] + p.X * placement[0] + p.Y * placement[1],
            placement[10] + p.X * placement[3] + p.Y * placement[4]);
        static Point Start(TfBlockDeserializer.StairPlanLine line) => (line.X1, line.Y1);
        static Point End(TfBlockDeserializer.StairPlanLine line) => (line.X2, line.Y2);
        static bool Same(Point p, Point q) => Math.Abs(p.X - q.X) < tolerance && Math.Abs(p.Y - q.Y) < tolerance;
        static bool IsChain(TfBlockDeserializer.StairPlanLine[] chain) =>
            chain.Length > 0 && chain.Zip(chain.Skip(1), (from, to) => Same(End(from), Start(to))).All(match => match);
    }
}
