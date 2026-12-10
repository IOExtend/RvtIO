using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private const int LegacyStairCategory = (int)BuiltInCategory.OST_Stairs;
    private const int LegacyStairAboveCategory = (int)BuiltInCategory.OST_StairsOutlinesAboveCut;
    private const int LegacyStairUpCategory = (int)BuiltInCategory.OST_StairsUpArrows;
    private const int LegacySupportCategory = (int)BuiltInCategory.OST_StairsSupports;
    private const int LegacySupportAboveCategory = (int)BuiltInCategory.OST_StairsSupportsAboveCut;

    internal readonly record struct LegacyStairStroke(Point From, Point To, int CategoryId, bool BreakSymbol = false)
    {
        internal LegacyStairCover? RiserCover { get; init; }
    }
    internal readonly record struct LegacyStairLabel(Point Anchor, string Text, double CapHeight = 0,
        bool Opaque = true, bool Down = false);
    internal sealed record LegacyStairCover(double FirstRise, Point LeftFoot, Point RightFoot,
        Point LeftCut, Point RightCut, LegacyStairStroke Cut)
    {
        internal Point[] Ring(double scale)
        {
            var breakPoints = StairBreakStrokes(Cut, scale).Select(stroke => stroke.From);
            return LeftCut == Cut.From
                ? [LeftFoot, .. breakPoints, Cut.To, RightFoot]
                : [LeftFoot, LeftCut, .. breakPoints, Cut.To, RightCut, RightFoot];
        }
    }

    private static List<LegacyStairStroke>? CollectLegacyStairs(RvtDocument document, int levelId,
        double? cutHeight, Func<Element, bool> isHidden, out List<LegacyStairLabel>? labels,
        out List<LegacyStairCover>? covers)
    {
        labels = null;
        covers = null;
        if (document.RawData.LegacyStairPlans is not { } plans) return null;
        var railings = document.RawData.LegacyRailingPlans?.Keys.Select(document.GetElement)
            .OfType<Element>().Where(e => e is { CategoryId: (int)BuiltInCategory.OST_StairsRailing,
                IsDiscovered: false, SerializedRailingStairHostId: > 0 } && !isHidden(e))
            .ToLookup(e => e.SerializedRailingStairHostId!.Value);
        List<LegacyStairStroke>? lines = null;
        foreach (var (id, plan) in plans)
        {
            if (document.GetElement(id) is not { CategoryId: LegacyStairCategory, IsDiscovered: false } stair
                || isHidden(stair)) continue;

            // The upper view draws the flight arriving at the saved top level, including the portion
            // that is below the plan's view depth, and labels the way down at its last riser.
            if (plan.Root.TopLevelId == levelId)
            {
                foreach (var line in plan.Symbol.Risers.Concat(plan.Symbol.Boundaries))
                    (lines ??= []).Add(LegacyStroke((line.X1, line.Y1), (line.X2, line.Y2), LegacyStairCategory));
                if (plan.Root.Down is { } down && plan.Symbol.Risers is [.., var top])
                    (labels ??= []).Add(LegacyLabel(document, stair, top, down.Text, down.OffsetX, down.OffsetY) with
                        { Down = true });
            }
            else if (plan.Root.BaseLevelId == levelId && cutHeight is double cut
                && LegacyStairAscent(document, stair, plan, cut, railings?[id] ?? [],
                    out var label, out var cover) is { } ascent)
            {
                (lines ??= []).AddRange(ascent);
                if (label is { } up) (labels ??= []).Add(up);
                if (cover != null) (covers ??= []).Add(cover);
            }
        }
        return lines;
    }

    /// <summary>A label centred on the middle of a riser, moved by its saved offset, in its stair type's text.</summary>
    private static LegacyStairLabel LegacyLabel(RvtDocument document, Element stair,
        TfBlockDeserializer.StairPlanLine riser, string text, double offsetX, double offsetY)
    {
        var style = document.RawData.LegacyStairTextStyles?.TryGetValue(stair.TypeId, out var found) == true
            ? found : (CapHeight: 0d, Opaque: true);
        return new((((riser.X1 + riser.X2) / 2 + offsetX) * FeetToMillimetres,
            ((riser.Y1 + riser.Y2) / 2 + offsetY) * FeetToMillimetres), text, style.CapHeight, style.Opaque);
    }

    private static List<LegacyStairStroke>? LegacyStairAscent(RvtDocument document, Element stair,
        RevitFileInfo.LegacyStairPlan plan, double cut, IEnumerable<Element> railings,
        out LegacyStairLabel? label, out LegacyStairCover? cover)
    {
        label = null;
        cover = null;
        var (risers, boundaries) = (plan.Symbol.Risers, plan.Symbol.Boundaries);
        var rise = plan.Root.RiserHeight;
        if (risers.Length < 2 || plan.Symbol.FirstRiserElevation is not double firstRise
            || !(rise > 0 && double.IsFinite(rise))) return null;
        double course = Math.Floor((cut - (firstRise - rise)) / rise);
        if (!(course >= 0 && course < risers.Length)) return null;

        var first = risers[0];
        Point a0 = Start(first), b0 = End(first);
        Point advance = (risers[1].X1 - a0.X, risers[1].Y1 - a0.Y);
        double pitch = Math.Sqrt(advance.X * advance.X + advance.Y * advance.Y);
        if (!(pitch > 1e-7) || Math.Abs((b0.X - a0.X) * advance.X + (b0.Y - a0.Y) * advance.Y) > 1e-7 * pitch)
            return null;
        Point forward = (advance.X / pitch, advance.Y / pitch);
        int last = 0;
        for (int i = 1; i < risers.Length; i++)
        {
            if (!Same(Start(risers[i]), (a0.X + i * advance.X, a0.Y + i * advance.Y))
                || !Same(End(risers[i]), (b0.X + i * advance.X, b0.Y + i * advance.Y))) break;
            last = i;
        }

        // The legacy cut line runs 1.25 model feet in each direction from the selected riser.
        const double halfSkew = 1.25;
        if (course * pitch <= halfSkew || (last - course) * pitch <= halfSkew) return null;
        var sideA = Array.FindIndex(boundaries, line => Spans(line, a0, Start(risers[last])));
        var sideB = Array.FindIndex(boundaries, line => Spans(line, b0, End(risers[last])));
        if (sideA < 0 || sideB < 0 || sideA == sideB) return null;

        var stairType = document.GetElement(stair.TypeId);
        bool breakSymbol = stairType?.LookupParameter(BuiltInParameter.STAIRS_ATTR_BREAK_SYM_IN_CUTLINE)?.Value is 1;
        var leftStringer = stairType?.LookupParameter(BuiltInParameter.STAIRS_ATTR_LEFT_SIDE_STRINGER)?.Value;
        var rightStringer = stairType?.LookupParameter(BuiltInParameter.STAIRS_ATTR_RIGHT_SIDE_STRINGER)?.Value;
        double thickness = leftStringer is 1 && rightStringer is 1
            && stairType?.LookupParameter(BuiltInParameter.STAIRS_ATTR_STRINGER_OFFSET)?.Value is 0d
            && stairType.LookupParameter(BuiltInParameter.STAIRS_ATTR_STRINGER_THICKNESS)?.Value is double saved
            && double.IsFinite(saved) && saved > 0 ? saved : 0;
        double width = Math.Sqrt((b0.X - a0.X) * (b0.X - a0.X) + (b0.Y - a0.Y) * (b0.Y - a0.Y));
        if (!(width > 0 && double.IsFinite(width))) return null;
        Point across = ((b0.X - a0.X) / width, (b0.Y - a0.Y) / width);
        // The full skew spans the outside of the stringers, then the cut mark meets their inner edges.
        double skew = halfSkew * width / (width + 2 * thickness);
        var atCut = risers[(int)course];
        Point a = (atCut.X1 - forward.X * skew, atCut.Y1 - forward.Y * skew);
        Point b = (atCut.X2 + forward.X * skew, atCut.Y2 + forward.Y * skew);

        double direction = Math.Sign(Side(a0));
        var cutLine = LegacyStroke(a, b, LegacyStairCategory) with { BreakSymbol = breakSymbol };
        var flight = new LegacyStairCover(firstRise, PlanPoint(a0), PlanPoint(b0), cutLine.From, cutLine.To, cutLine);
        var strokes = new List<LegacyStairStroke> { cutLine };
        for (int i = 0; i < risers.Length; i++)
        {
            if (breakSymbol && i > 0 && i <= last)
                strokes.Add(LegacyStroke(Start(risers[i]), End(risers[i]), LegacyStairCategory) with { RiserCover = flight });
            else
                Add(risers[i], i <= last);
        }
        if (thickness > 0 && ParallelSides() is { } sides)
        {
            AddSupport(sides.Left, -thickness, a);
            AddSupport(sides.Right, thickness, b);
        }
        else
        {
            for (int i = 0; i < boundaries.Length; i++)
                Add(boundaries[i], i == sideA || i == sideB);
        }
        // The flight up to the cut hides the floor pattern under it, out to the outer faces of its stringers, also
        // where the stair turns higher up.
        if (thickness > 0)
            cover = new(firstRise, PlanPoint(ShiftAcross(a0, -thickness)), PlanPoint(ShiftAcross(b0, thickness)),
                PlanPoint(OuterCut(a, -thickness)), PlanPoint(OuterCut(b, thickness)), cutLine);
        else if (leftStringer is 0 && rightStringer is 0)
            cover = flight;
        if (thickness > 0 || leftStringer is 0 && rightStringer is 0)
        {
            foreach (var railing in railings)
                if (LegacyRailOutline(railing, document.RawData.LegacyRailingPlans![railing.Id], firstRise,
                    cut, a, b, forward, across, thickness > 0) is { } railStrokes)
                    strokes.AddRange(railStrokes);
        }
        if (plan.Root.Up is { } up)
        {
            if (up.Text is { } text)
                label = LegacyLabel(document, stair, first, text, up.TextOffsetX, up.TextOffsetY);
            if (up.Arrow && ArrowPath(up) is { } path)
            {
                var (tail, tip) = path;
                double head = up.RunPitch / (2 * Math.Sqrt(2));
                double dx = tip.X - tail.X, dy = tip.Y - tail.Y;
                double size = Math.Sqrt(dx * dx + dy * dy);
                double x = dx / size * head, y = dy / size * head;
                Point back = (tip.X - x, tip.Y - y);
                strokes.Add(LegacyStroke(tail, tip, LegacyStairUpCategory));
                strokes.Add(LegacyStroke((back.X - y, back.Y + x), tip, LegacyStairUpCategory));
                strokes.Add(LegacyStroke((back.X + y, back.Y - x), tip, LegacyStairUpCategory));
            }
        }
        return strokes;

        static Point Start(TfBlockDeserializer.StairPlanLine l) => (l.X1, l.Y1);
        static Point End(TfBlockDeserializer.StairPlanLine l) => (l.X2, l.Y2);
        static Point Mid(TfBlockDeserializer.StairPlanLine l) => ((l.X1 + l.X2) / 2, (l.Y1 + l.Y2) / 2);
        static bool Same(Point p, Point q) => Math.Abs(p.X - q.X) <= 1e-7 && Math.Abs(p.Y - q.Y) <= 1e-7;
        static bool Spans(TfBlockDeserializer.StairPlanLine l, Point start, Point end) =>
            Same(Start(l), start) && Same(End(l), end) || Same(Start(l), end) && Same(End(l), start);
        double Side(Point point) => (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);

        (TfBlockDeserializer.StairPlanLine[] Left, TfBlockDeserializer.StairPlanLine[] Right)? ParallelSides()
        {
            double Across(Point p) => (p.X - a0.X) * across.X + (p.Y - a0.Y) * across.Y;
            var left = new List<TfBlockDeserializer.StairPlanLine>();
            var right = new List<TfBlockDeserializer.StairPlanLine>();
            foreach (var line in boundaries)
            {
                if (Math.Abs(Across(Start(line))) < 1e-7 && Math.Abs(Across(End(line))) < 1e-7) left.Add(line);
                else if (Math.Abs(Across(Start(line)) - width) < 1e-7 && Math.Abs(Across(End(line)) - width) < 1e-7)
                    right.Add(line);
                else return null;
            }
            return Chain(left, a0) && Chain(right, b0)
                && Same(End(left[^1]), Start(risers[^1])) && Same(End(right[^1]), End(risers[^1]))
                ? (left.ToArray(), right.ToArray()) : null;

            bool Chain(List<TfBlockDeserializer.StairPlanLine> side, Point start)
            {
                if (side.Count == 0) return false;
                foreach (var line in side)
                {
                    if (!Same(Start(line), start)
                        || (line.X2 - line.X1) * forward.X + (line.Y2 - line.Y1) * forward.Y <= 0) return false;
                    start = End(line);
                }
                return true;
            }
        }

        Point ShiftAcross(Point p, double offset) => (p.X + across.X * offset, p.Y + across.Y * offset);

        Point OuterCut(Point innerCut, double offset) =>
            (innerCut.X + across.X * offset + forward.X * Math.CopySign(halfSkew - skew, offset),
                innerCut.Y + across.Y * offset + forward.Y * Math.CopySign(halfSkew - skew, offset));

        void AddSupport(TfBlockDeserializer.StairPlanLine[] side, double offset, Point innerCut)
        {
            Point outerCut = OuterCut(innerCut, offset);
            for (int i = 0; i < side.Length; i++)
            {
                Point start = Start(side[i]), end = End(side[i]);
                Point outerStart = ShiftAcross(start, offset), outerEnd = ShiftAcross(end, offset);
                if (i == 0)
                {
                    strokes.Add(LegacyStroke(start, innerCut, LegacySupportCategory));
                    strokes.Add(LegacyStroke(outerStart, outerCut, LegacySupportCategory));
                    strokes.Add(LegacyStroke(innerCut, end, LegacySupportAboveCategory));
                    strokes.Add(LegacyStroke(outerCut, outerEnd, LegacySupportAboveCategory));
                    strokes.Add(LegacyStroke(start, outerStart, LegacySupportCategory));
                    strokes.Add(LegacyStroke(innerCut, outerCut, LegacySupportCategory));
                }
                else
                {
                    strokes.Add(LegacyStroke(start, end, LegacySupportAboveCategory));
                    strokes.Add(LegacyStroke(outerStart, outerEnd, LegacySupportAboveCategory));
                }
                if (i == side.Length - 1)
                    strokes.Add(LegacyStroke(end, outerEnd, LegacySupportAboveCategory));
            }
        }

        (Point Tail, Point Tip)? ArrowPath(TfBlockDeserializer.LegacyStairAnnotation up)
        {
            const double tolerance = 1e-7;
            if (!(up.RunPitch > tolerance && double.IsFinite(up.RunPitch)) || up.RunRisers < 2) return null;
            int sketch = plan.Root.SketchId;
            if (sketch <= 0 || up.RunId <= 0)
            {
                // A run with the exact same length and pitch as the initial cache can still be drawn
                // from its risers when an older record does not name the axis.
                return course > 1 && up.RunRisers == last + 1
                    && Math.Abs(up.RunPitch - pitch) <= tolerance && Math.Abs(up.RunLength - pitch * last) <= tolerance
                    ? (Mid(first), Mid(risers[(int)course - 1])) : null;
            }
            if (document.GetElement(up.RunId) is not
                {
                    CategoryId: (int)BuiltInCategory.OST_StairsSketchRunLines,
                    SerializedOwningElementId: int owner,
                    Location: LocationCurve { CurveType: "Line", StartPoint: [var x0, var y0, var z0],
                        EndPoint: [var x1, var y1, var z1] },
                } || owner != sketch || !double.IsFinite(z0) || Math.Abs(z1 - z0) > tolerance || !double.IsFinite(z1))
                return null;
            Point start = (x0, y0), end = (x1, y1);
            double dx = x1 - x0, dy = y1 - y0;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > tolerance && Math.Abs(up.RunLength - length) <= tolerance)) return null;
            Point unit = (dx / length, dy / length);
            if (up.RunRisers == last + 1 && Same(unit, forward) && OnRiser(start, first) && OnRiser(end, risers[last]))
            {
                // Leave half a tread between the arrow tip and the diagonal, measured along the
                // authored axis. The arrow's pitch can differ from the distance between printed risers.
                double fromSide = Side(start), toSide = Side(end);
                if (!(fromSide * toSide < 0)) return null;
                double intersection = length * fromSide / (fromSide - toSide);
                double tip = Math.Floor(intersection / up.RunPitch - 0.5 + tolerance) * up.RunPitch;
                return tip >= up.RunPitch ? (start, Advance(tip)) : null;
            }

            // A saved returning run can extend beyond its generated risers. When the break is
            // on the initial flight, Revit draws that authored axis to its endpoint.
            int firstReturn = last + 1;
            int returnCount = risers.Length - firstReturn;
            if (!Same(unit, (-forward.X, -forward.Y)) || returnCount < up.RunRisers
                || (returnCount - 1) * up.RunPitch > length + tolerance)
                return null;
            for (int i = 0; i < returnCount; i++)
                if (!OnRiser(Advance(i * up.RunPitch), risers[firstReturn + i])) return null;
            return (start, end);

            Point Advance(double distance) => (start.X + unit.X * distance, start.Y + unit.Y * distance);

            bool OnRiser(Point point, TfBlockDeserializer.StairPlanLine line)
            {
                double rx = line.X2 - line.X1, ry = line.Y2 - line.Y1;
                double px = point.X - line.X1, py = point.Y - line.Y1;
                double span = rx * rx + ry * ry, position = px * rx + py * ry;
                return Math.Abs(rx * unit.X + ry * unit.Y) <= tolerance
                    && Math.Abs(px * unit.X + py * unit.Y) <= tolerance
                    && position >= -tolerance && position <= span + tolerance;
            }
        }

        void Add(TfBlockDeserializer.StairPlanLine line, bool onFirstFlight)
        {
            Point from = Start(line), to = End(line);
            if (!onFirstFlight)
            {
                strokes.Add(LegacyStroke(from, to, LegacyStairAboveCategory));
                return;
            }

            double f = Side(from) * direction, t = Side(to) * direction;
            if (f > 0 && t < 0 || f < 0 && t > 0)
            {
                double position = f / (f - t);
                Point crossing = (from.X + position * (to.X - from.X), from.Y + position * (to.Y - from.Y));
                strokes.Add(LegacyStroke(from, crossing, f > 0 ? LegacyStairCategory : LegacyStairAboveCategory));
                strokes.Add(LegacyStroke(crossing, to, t > 0 ? LegacyStairCategory : LegacyStairAboveCategory));
            }
            else strokes.Add(LegacyStroke(from, to, f + t >= 0 ? LegacyStairCategory : LegacyStairAboveCategory));
        }
    }

    private static Point PlanPoint(Point point) => (point.X * FeetToMillimetres, point.Y * FeetToMillimetres);

    private static LegacyStairStroke LegacyStroke(Point from, Point to, int category) =>
        new(PlanPoint(from), PlanPoint(to), category);

    private static IEnumerable<ElevationPrinter.CollectedEdge> ClipLegacyStairLines(
        List<LegacyStairStroke> lines, IEnumerable<List<Point>> walls, double scale)
    {
        return ElevationPrinter.VisibleTerrainEdges(LegacyStairEdges(lines, scale), walls, []);
    }

    internal static IEnumerable<ElevationPrinter.CollectedEdge> LegacyStairEdges(
        IEnumerable<LegacyStairStroke> lines, double scale)
    {
        var rings = new Dictionary<LegacyStairCover, List<Point>>();
        foreach (var line in lines)
        {
            if (line.RiserCover is not { } flight)
            {
                foreach (var part in StairBreakStrokes(line, scale)) yield return Edge(part);
                continue;
            }

            if (!rings.TryGetValue(flight, out var ring))
                rings.Add(flight, ring = flight.Ring(scale).ToList());
            var full = Edge(line);
            Point cursor = line.From;
            // The polygon is the visible lower flight. Its complement keeps the above-cut pen.
            foreach (var above in ElevationPrinter.VisibleTerrainEdges([full], [ring], [], coverBoundary: true))
            {
                Point from = (above.X1, above.Y1);
                if (HasLength(cursor, from)) yield return Edge(new(cursor, from, LegacyStairCategory));
                yield return above with { CategoryId = LegacyStairAboveCategory };
                cursor = (above.X2, above.Y2);
            }
            if (HasLength(cursor, line.To)) yield return Edge(new(cursor, line.To, LegacyStairCategory));
        }

        static bool HasLength(Point a, Point b) => Math.Abs(a.X - b.X) > 1e-7 || Math.Abs(a.Y - b.Y) > 1e-7;
        static ElevationPrinter.CollectedEdge Edge(LegacyStairStroke line) => new(
            line.From.X, line.From.Y, line.To.X, line.To.Y, 0, 0, -1, -1, 0, 0, 0, 0, CategoryId: line.CategoryId);
    }

    internal static IEnumerable<LegacyStairStroke> StairBreakStrokes(LegacyStairStroke line, double scale)
    {
        double dx = line.To.X - line.From.X, dy = line.To.Y - line.From.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        double pointsToModel = scale * 25.4 / 72;
        double halfSpan = 3.6 * pointsToModel, jog = 4.5 * pointsToModel;
        if (!line.BreakSymbol || !(length > 2 * halfSpan && halfSpan > 0))
        {
            yield return line;
            yield break;
        }
        double x = (line.From.X + line.To.X) / 2, y = (line.From.Y + line.To.Y) / 2;
        double ux = dx / length, uy = dy / length;
        Point[] points = [line.From, (x - halfSpan * ux, y - halfSpan * uy), (x - jog * uy, y + jog * ux),
            (x + jog * uy, y - jog * ux), (x + halfSpan * ux, y + halfSpan * uy), line.To];
        for (int i = 1; i < points.Length; i++)
            yield return new(points[i - 1], points[i], line.CategoryId);
    }

    internal static void DrawStairPaths(PdfPage page, RvtDocument document, int viewId, int levelId,
        PlanContent content, double scale, double originX, double originY)
    {
        if (document.RawData.PlanStairPaths?.GetValueOrDefault(viewId) is not { Count: > 0 } paths
            || GetPlanRange(document, levelId, viewId) is not { } range
            || !PenWidths.TryGetStyle(document, (int)BuiltInCategory.OST_StairsPaths, false, out int pen, out int rgb))
            return;
        double width = PenWidths.TryAnnotationWidth(document, pen, out double saved) ? saved : 0.1;
        var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        Point Paper(Point p) => ((p.X * FeetToMillimetres - content.MinX) / scale + originX,
            (p.Y * FeetToMillimetres - content.MinY) / scale + originY);
        static Point Mid(TfBlockDeserializer.StairPlanLine line) =>
            ((line.X1 + line.X2) / 2, (line.Y1 + line.Y2) / 2);
        static bool Same(Point a, Point b) => Math.Abs(a.X - b.X) < 1e-7 && Math.Abs(a.Y - b.Y) < 1e-7;
        foreach (var path in paths)
        {
            if (hidden?.Contains(path.Id) == true || hidden?.Contains(path.HostId) == true
                || document.GetElement(path.HostId) is not { SerializedStairCore: [{ ClassId: 3708 } component] } stair
                || stair.LookupParameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.Value is not int top || top != levelId
                || stair.LookupParameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM)?.Value is not int bottom || bottom == levelId
                || document.GetElement(component.Id)?.SerializedStairRunInput is not { Numbers: { } levels, Plan: { } plan } run
                || levels.TopElevation > range.Cut || levels.BeginWithRiser != 1 || levels.EndWithRiser != 0 || plan.Treads.Length < 3)
                continue;

            if (run.Style == TfBlockDeserializer.StairRunStyle.Sketched)
            {
                // For a descending flight that crosses the lower clip, locate the first riser at the
                // view's cut offset measured from the base level and the last physical riser at the top.
                if (levels.BottomElevation < range.Bottom && levels.TopElevation >= range.Bottom
                    && document.RawData.PlanViewRanges?.TryGetValue(viewId, out var savedRange) == true
                    && (savedRange.LevelIds[0] == levelId || savedRange.LevelIds[0] == -1)
                    && document.GetElement(bottom)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double baseHeight
                    && SketchedStairPath(plan, baseHeight + savedRange.Offsets[0]) is { Count: >= 2 } points)
                {
                    var paper = points.Select(Paper).ToList();
                    double dxToTail = paper[1].X - paper[0].X, dyToTail = paper[1].Y - paper[0].Y;
                    double headLength = Math.Sqrt(dxToTail * dxToTail + dyToTail * dyToTail);
                    if (!(headLength > 0 && double.IsFinite(headLength))) continue;
                    for (int i = 1; i < paper.Count; i++)
                        page.DrawLine(paper[i - 1].X, paper[i - 1].Y, paper[i].X, paper[i].Y, width, color);
                    DrawArrowhead(paper[0], dxToTail / headLength, dyToTail / headLength, path);
                }
                continue;
            }

            if (run.Style != TfBlockDeserializer.StairRunStyle.Straight || plan.Center is not [var axis]
                || levels.BottomElevation < range.Bottom || !Same(Mid(plan.Treads[0]), (axis.X1, axis.Y1))
                || !Same(Mid(plan.Treads[^1]), (axis.X2, axis.Y2)))
                continue;

            Point tip = Paper(Mid(plan.Treads[0])), focus = Paper((axis.X2, axis.Y2));
            double dx = focus.X - tip.X, dy = focus.Y - tip.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0 && double.IsFinite(length))) continue;

            Point previous = tip;
            // The upper envelope ends one pitch beyond the last physical nosing when End With Riser is off.
            for (int i = 1; i < plan.Treads.Length - 1; i++)
            {
                Point landing = Paper(Mid(plan.Treads[i]));
                page.DrawLine(previous.X, previous.Y, landing.X, landing.Y, width, color);
                previous = landing;
            }
            double ux = dx / length, uy = dy / length;
            DrawArrowhead(tip, ux, uy, path);
            if (path.DownText is { } text && page.Owner.Font is { CapHeight: > 0 } font
                && Math.Abs(ux) < 1e-7 && uy > 0)
            {
                Point label = Paper((axis.X2 + path.TextX, axis.Y2 + path.TextY));
                double size = SheetComposer.SymbolLabelTextSize(font, 0, path.CapHeight);
                double baseline = label.Y - path.CapHeight * FeetToMillimetres / 2;
                if (path.OpaqueText)
                {
                    double textWidth = page.MeasureText(text, size);
                    page.DrawRectangle(label.X - textWidth, baseline - 0.225 * size, textWidth, 1.125 * size, 0, 1);
                }
                page.DrawText(text, label.X, baseline, size, PdfTextAlignment.Right);
            }
        }

        void DrawArrowhead(Point tip, double ux, double uy, RevitFileInfo.PlanStairPath path)
        {
            double arrow = path.ArrowSize * FeetToMillimetres;
            double halfSpan = arrow * Math.Tan(path.ArrowAngle / 2);
            double x = tip.X + ux * arrow, y = tip.Y + uy * arrow;
            page.DrawLine(tip.X, tip.Y, x - uy * halfSpan, y + ux * halfSpan, width, color);
            page.DrawLine(tip.X, tip.Y, x + uy * halfSpan, y - ux * halfSpan, width, color);
        }
    }

    private static List<Point>? SketchedStairPath(TfBlockDeserializer.StairPlanInput plan, double cut)
    {
        const double tolerance = 1e-7;
        var treads = plan.Treads;
        if (plan.Center.Length < 2 || !(treads[0].Elevation < cut && cut <= treads[^2].Elevation)) return null;
        var first = Array.Find(treads, tread => tread.Elevation >= cut);
        if (Crossing(first) is not { } tip || Crossing(treads[^2]) is not { } tail
            || tip.Segment > tail.Segment || tip.Segment == tail.Segment && tip.Fraction >= tail.Fraction)
            return null;

        List<Point> path = [tip.Position];
        for (int i = tip.Segment; i < tail.Segment; i++)
        {
            var line = plan.Center[i];
            var next = plan.Center[i + 1];
            Point end = (line.X2, line.Y2);
            if (!SamePoint(end, (next.X1, next.Y1))) return null;
            if (!SamePoint(path[^1], end)) path.Add(end);
        }
        if (!SamePoint(path[^1], tail.Position)) path.Add(tail.Position);
        return path;

        (int Segment, double Fraction, Point Position)? Crossing(TfBlockDeserializer.StairPlanLine tread)
        {
            (int Segment, double Fraction, Point Position)? hit = null;
            double rx = tread.X2 - tread.X1, ry = tread.Y2 - tread.Y1;
            for (int i = 0; i < plan.Center.Length; i++)
            {
                var line = plan.Center[i];
                double sx = line.X2 - line.X1, sy = line.Y2 - line.Y1;
                double det = sx * ry - sy * rx;
                if (Math.Abs(det) < tolerance) continue;
                double x = tread.X1 - line.X1, y = tread.Y1 - line.Y1;
                double alongPath = (x * ry - y * rx) / det, alongTread = (x * sy - y * sx) / det;
                if (alongPath < -tolerance || alongPath > 1 + tolerance
                    || alongTread < -tolerance || alongTread > 1 + tolerance) continue;
                double fraction = Math.Clamp(alongPath, 0, 1);
                Point position = (line.X1 + fraction * sx, line.Y1 + fraction * sy);
                if (hit is { } other && !SamePoint(other.Position, position)) return null;
                hit = (i, fraction, position);
            }
            return hit;
        }

        static bool SamePoint(Point a, Point b) => Math.Abs(a.X - b.X) < tolerance && Math.Abs(a.Y - b.Y) < tolerance;
    }

    internal sealed record FloorClippedFill(List<Point> Ring, List<List<List<Point>>> Covers);

    private static bool CollectSavedStair(RvtDocument document, Element stair, int viewId, int levelId,
        (double Bottom, double Cut, double Top) range,
        IEnumerable<Element> topRails, IEnumerable<Element> railings, HashSet<int> savedTopRails,
        List<List<Point>> fills, List<ProjectedStairStroke> railingStrokes, List<ProjectedStairStroke> outlineStrokes,
        Func<List<FramingFloorCover>> getFloors,
        List<FloorClippedFill> clippedFills, ref List<(double X1, double Y1, double X2, double Y2, int StyleId)>? lines)
    {
        // shortcut: one run with linear side paths and at most one landing.
        if (stair.SerializedStairCore is not { Length: > 0 } components)
            return false;
        var component = components.FirstOrDefault(part => part.ClassId == 3708);
        if (component.Id <= 0
            || document.GetElement(component.Id)?.SerializedStairRunInput is not { Plan: { } plan } run)
            return false;
        var start = plan.Treads[0];
        var end = plan.Treads[^1];
        if (!JoinsTread(start, (plan.Left[0].X1, plan.Left[0].Y1), (plan.Right[0].X1, plan.Right[0].Y1))
            || !JoinsTread(end, (plan.Left[^1].X2, plan.Left[^1].Y2), (plan.Right[^1].X2, plan.Right[^1].Y2)))
            return false;
        if (components.Length != 1)
        {
            int landingId = components.FirstOrDefault(part => part.ClassId == 3686).Id;
            if (components.Length != 2 || landingId <= 0
                || run is not { Style: TfBlockDeserializer.StairRunStyle.Straight, Numbers: { } arrival }
                || plan.Left.Length != 1 || plan.Right.Length != 1 || !(arrival.TopElevation >= range.Bottom
                    && end.Elevation <= range.Cut)
                || stair.LookupParameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.Value is not int arrivalLevel
                || arrivalLevel != levelId)
                return false;
            int edgeStyle = Style(BuiltInCategory.OST_StairsOutlines);
            int treadStyle = Style(BuiltInCategory.OST_StairsNosingLines);
            if (edgeStyle == 0 || treadStyle == 0) return false;
            var hidden = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
            if (hidden?.Contains((int)BuiltInCategory.OST_StairsOutlines) == true) edgeStyle = 0;
            if (hidden?.Contains((int)BuiltInCategory.OST_StairsNosingLines) == true) treadStyle = 0;
            int riserStyle = hidden?.Contains((int)BuiltInCategory.OST_StairsRiserLines) == true
                ? 0 : Style(BuiltInCategory.OST_StairsRiserLines);
            var projected = new List<(double X1, double Y1, double X2, double Y2, int StyleId)>();
            if (!CollectArrivingStairWithLanding(document, landingId, plan, topRails, edgeStyle, treadStyle,
                riserStyle, Style(BuiltInCategory.OST_RailingTopRail), projected))
                return false;
            if (projected.Count > 0) (lines ??= []).AddRange(projected);
            return true;
        }
        bool straightBelowCut = run is { Style: TfBlockDeserializer.StairRunStyle.Straight, Numbers: { } straightLevels }
            && plan.Left.Length == 1 && plan.Right.Length == 1 && straightLevels.BottomElevation >= range.Bottom;
        // The upper plan's own stair path identifies a descending projection through the opening,
        // including lower treads outside the plan's ordinary bottom clip.
        bool sketchedDescending = run.Style == TfBlockDeserializer.StairRunStyle.Sketched
            && stair.LookupParameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.Value is int top && top == levelId
            && stair.LookupParameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM)?.Value is int bottom && bottom != levelId
            && document.RawData.PlanStairPaths?.GetValueOrDefault(viewId)?.Any(path => path.HostId == stair.Id) == true;
        if ((straightBelowCut || sketchedDescending) && run.Numbers is { } levels
            && levels.TopElevation >= range.Bottom && levels.TopElevation <= range.Cut && end.Elevation <= range.Cut)
        {
            var leftBoundary = ReadSidePath(plan.Left);
            var rightBoundary = ReadSidePath(plan.Right);
            int edgeStyle = Style(BuiltInCategory.OST_StairsOutlines);
            int treadStyle = Style(BuiltInCategory.OST_StairsNosingLines);
            if (leftBoundary == null || rightBoundary == null || edgeStyle == 0 || treadStyle == 0) return false;
            var projected = lines ??= [];
            // The terminal guide can be one pitch above the final tread. Only floors at or
            // above the physical flight can cover its entire plan envelope.
            double flightTop = levels.EndWithRiser == 0 && plan.Treads.Length >= 3
                ? plan.Treads[^2].Elevation : end.Elevation;
            var covers = sketchedDescending
                ? getFloors().Where(floor => floor.Height >= flightTop - 1e-8).Select(floor => floor.Rings).ToList()
                : [];
            var apertures = covers.Where(rings => rings.Count > 1)
                .ToDictionary(rings => rings[0], rings => rings.Skip(1).ToList());
            var railTops = new List<List<double[]>>();
            const int railCategory = (int)BuiltInCategory.OST_RailingTopRail;
            int projectionRailStyle = sketchedDescending ? Style(BuiltInCategory.OST_RailingTopRail) : 0;
            if (projectionRailStyle != 0)
                foreach (var rail in topRails)
                {
                    if (rail.BoundingBox is not { Length: 6 } bounds || !(bounds[5] <= range.Cut)) continue;
                    var tops = rail.Geometry!.Faces.Where(face => face.Normal is [_, _, > 1e-7]).ToList();
                    if (tops.Count == 0 || tops.Any(face => face.OuterVertices is not { Count: >= 3 }
                        || face.OuterVertices.Any(point => point.Length != 3 || point.Any(value => !double.IsFinite(value)))
                        || face.InnerVertices is { Count: > 0 } || face.InnerLoops is { Count: > 0 })) continue;
                    var rings = tops.Select(face => ProjectRailRing(face.OuterVertices!)).ToList();
                    fills.AddRange(rings);
                    railTops.AddRange(tops.Select(face => face.OuterVertices!));
                    foreach (var edge in ElevationPrinter.OutlineJoinedRings(rings, railCategory))
                        projected.Add((edge.X1, edge.Y1, edge.X2, edge.Y2, projectionRailStyle));
                    savedTopRails.Add(rail.Id);
                }
            foreach (var edge in plan.Treads)
            {
                // The attached rail can hide part of a nosing even when the run projects below the plan range.
                var masks = railTops.Select(ring => ElevationPrinter.ClipBehind(ring, [0, 0, edge.Elevation], [0, 0, 1]))
                    .Where(ring => ring.Count >= 3).Select(ProjectRailRing).ToList();
                AddProjected(edge, treadStyle, masks);
            }
            foreach (var edge in plan.Left.Concat(plan.Right))
                AddProjected(edge, edgeStyle, []);
            AddMask(leftBoundary.Concat(rightBoundary.AsEnumerable().Reverse()), covers);
            return true;

            void AddProjected(TfBlockDeserializer.StairPlanLine edge, int style,
                List<List<Point>> railCovers)
            {
                if (covers.Count == 0 && railCovers.Count == 0)
                {
                    AddStairLine(projected, (edge.X1, edge.Y1), (edge.X2, edge.Y2), style);
                    return;
                }
                var line = new ElevationPrinter.CollectedEdge(edge.X1 * FeetToMillimetres, edge.Y1 * FeetToMillimetres,
                    edge.X2 * FeetToMillimetres, edge.Y2 * FeetToMillimetres, 0, 0, -1, -1, 0, 0, 0, 0);
                var visible = covers.Count > 0
                    ? ElevationPrinter.VisibleTerrainEdges([line], covers.Select(rings => rings[0]), [], openings: apertures)
                    : [line];
                if (railCovers.Count > 0)
                    visible = ElevationPrinter.VisibleTerrainEdges(visible, railCovers, [], coverBoundary: false);
                foreach (var span in visible)
                    projected.Add((span.X1, span.Y1, span.X2, span.Y2, style));
            }
        }

        double cut = range.Cut;
        if (!(start.Elevation < cut && cut < end.Elevation)
            || document.GetElement(stair.TypeId) is not { } stairType
            || stairType.LookupParameter(BuiltInParameter.STAIRSTYPE_SHOW_CUTLINE)?.Value is 0
            || stairType.LookupParameter(BuiltInParameter.STAIRSTYPE_CUTMARK_TYPE)?.Value is not int typeId
            || document.GetElement(typeId) is not { } markType
            || markType.LookupParameter(BuiltInParameter.CUT_LINE_TYPE)?.Value is not 0
            || markType.LookupParameter(BuiltInParameter.CUT_LINE_ANGLE)?.Value is not double angle
            || markType.LookupParameter(BuiltInParameter.CUT_LINE_EXTENSION)?.Value is not 0d
            || markType.LookupParameter(BuiltInParameter.CUT_MARK_SYMBOL)?.Value is not int symbol || symbol is not (0 or 1)
            || document.GetElement(viewId)?.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value is not int scale || scale <= 0)
            return false;

        int tread = 0;
        for (int i = 1; i < plan.Treads.Length; i++)
        {
            if (plan.Treads[i].Elevation <= plan.Treads[i - 1].Elevation) return false;
            if (plan.Treads[i].Elevation <= cut) tread = i;
        }
        var atCut = plan.Treads[tread];
        Point center = ((atCut.X1 + atCut.X2) / 2, (atCut.Y1 + atCut.Y2) / 2);
        double direction = Math.Atan2(atCut.Y2 - atCut.Y1, atCut.X2 - atCut.X1) + angle;
        Point along = (Math.Cos(direction), Math.Sin(direction));
        double Side(Point point) => along.X * (point.Y - center.Y) - along.Y * (point.X - center.X);
        double lower = Side(((start.X1 + start.X2) / 2, (start.Y1 + start.Y2) / 2));
        if (!double.IsFinite(lower) || Math.Abs(lower) < 1e-7) return false;
        double sign = Math.Sign(lower);
        double Distance(Point point) => Side(point) * sign;
        Point Intersect(Point a, Point b, double da, double db)
        {
            double fraction = da / (da - db);
            return (a.X + (b.X - a.X) * fraction, a.Y + (b.Y - a.Y) * fraction);
        }

        if (!TrySplitSide(plan.Left, out var left, out var leftAbove)
            || !TrySplitSide(plan.Right, out var right, out var rightAbove)) return false;
        Point a = left[^1], b = right[^1];
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 1e-7) || !double.IsFinite(length)) return false;

        List<Point> mark = [a, b];
        if (symbol == 1)
        {
            if (markType.LookupParameter(BuiltInParameter.CUT_MARK_SYMBOL_SIZE)?.Value is not double size
                || !(size > 0) || !double.IsFinite(size)) return false;
            double span = size * scale;
            if (span >= length) return false;
            double ux = dx / length, uy = dy / length;
            Point mid = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            double halfDepth = span * 5 / 8;
            mark = [a, (mid.X - ux * span / 2, mid.Y - uy * span / 2),
                (mid.X - uy * halfDepth, mid.Y + ux * halfDepth),
                (mid.X + uy * halfDepth, mid.Y - ux * halfDepth),
                (mid.X + ux * span / 2, mid.Y + uy * span / 2), b];
        }

        int outline = Style(BuiltInCategory.OST_StairsOutlines), outlineAbove = Style(BuiltInCategory.OST_StairsOutlinesAboveCut);
        int nosing = Style(BuiltInCategory.OST_StairsNosingLines), nosingAbove = Style(BuiltInCategory.OST_StairsNosingLinesAboveCut);
        int cutMark = Style(BuiltInCategory.OST_StairsCutMarks);
        if (outline == 0 || outlineAbove == 0 || nosing == 0 || nosingAbove == 0 || cutMark == 0) return false;

        var strokes = lines ??= [];
        DrawPath(left, outline);
        DrawPath(right, outline);
        DrawAboveOutline(leftAbove, plan.Left, outlineAbove);
        DrawAboveOutline(rightAbove, plan.Right, outlineAbove);
        DrawPath(mark, cutMark);
        foreach (var edge in plan.Treads)
            DrawSplit((edge.X1, edge.Y1), (edge.X2, edge.Y2), nosing, nosingAbove);
        AddMask(left.Concat(mark.Skip(1)).Concat(right.AsEnumerable().Reverse().Skip(1)));

        const BuiltInCategory topRailAboveCategory = BuiltInCategory.OST_RailingTopRailAboveCut;
        int railStyle = Style(BuiltInCategory.OST_RailingTopRail), railAbove = Style(topRailAboveCategory);
        bool showRailAbove = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId)?.Contains((int)topRailAboveCategory) != true;
        if (railStyle != 0 && railAbove != 0)
        {
            foreach (var rail in topRails)
            {
                var faces = FurnitureFaces(rail.Geometry!.Faces.Where(face => face.Normal is [_, _, > 1e-7]));
                if (faces.Count == 0 || faces.Any(face => face.Holes.Count > 0)) continue;
                var rings = faces.Select(face => face.Outer).ToList();
                foreach (var ring in rings)
                {
                    var mask = ElevationPrinter.ClipHalfPlane(ring, point => RailDistance(point) >= 0, RailDistance);
                    if (mask.Count >= 3) fills.Add(mask);
                }
                var aboveRail = new List<ProjectedStairStroke>();
                foreach (var edge in ElevationPrinter.OutlineJoinedRings(rings, (int)BuiltInCategory.OST_RailingTopRail,
                    retainSource: true))
                {
                    Point p = ToFeet((edge.X1, edge.Y1)), q = ToFeet((edge.X2, edge.Y2));
                    double dp = Distance(p), dq = Distance(q);
                    if (dp >= 0 && dq >= 0)
                    {
                        AddStairLine(strokes, p, q, railStyle);
                        continue;
                    }
                    if (dp > 0 || dq > 0)
                    {
                        Point intersection = Intersect(p, q, dp, dq);
                        if (dp > 0)
                        {
                            AddStairLine(strokes, p, intersection, railStyle);
                            p = intersection;
                        }
                        else
                        {
                            AddStairLine(strokes, intersection, q, railStyle);
                            q = intersection;
                        }
                    }
                    if (!showRailAbove) continue;
                    var source = faces[edge.SourceRingEdge!.Value.Ring].Source;
                    double projection = 1;
                    if (source is { PlaneSurface: true, Normal: [var nx, var ny, var nz] })
                    {
                        double edgeX = q.X - p.X, edgeY = q.Y - p.Y;
                        double dz = (nx * edgeX + ny * edgeY) / nz;
                        double lengthSquared = edgeX * edgeX + edgeY * edgeY;
                        if (lengthSquared > 0 && double.IsFinite(dz))
                            projection = Math.Sqrt(lengthSquared / (lengthSquared + dz * dz));
                    }
                    aboveRail.Add(new((p.X * FeetToMillimetres, p.Y * FeetToMillimetres),
                        (q.X * FeetToMillimetres, q.Y * FeetToMillimetres), railAbove, projection));
                }
                AddTopRailStrokes(aboveRail, strokes, railingStrokes);
                savedTopRails.Add(rail.Id);
            }
        }
        int railsAbove = Style(BuiltInCategory.OST_StairsRailingAboveCut);
        if (railsAbove != 0)
            foreach (var railing in railings)
                CollectInclinedStairRailStrokes(document, railing, railsAbove, Distance, railingStrokes);
        return true;

        static Point ToFeet(Point point) => (point.X / FeetToMillimetres, point.Y / FeetToMillimetres);
        static List<Point> ProjectRailRing(List<double[]> vertices)
        {
            var ring = vertices.Select(point => (point[0] * FeetToMillimetres, point[1] * FeetToMillimetres)).ToList();
            if (SignedArea(ring) < 0) ring.Reverse();
            return ring;
        }
        double RailDistance(Point point) => Distance(ToFeet(point));

        void DrawSplit(Point p, Point q, int belowStyle, int aboveStyle)
        {
            double dp = Distance(p), dq = Distance(q);
            if (dp * dq < 0)
            {
                Point split = Intersect(p, q, dp, dq);
                AddStairLine(strokes, p, split, dp > 0 ? belowStyle : aboveStyle);
                AddStairLine(strokes, split, q, dq > 0 ? belowStyle : aboveStyle);
            }
            else AddStairLine(strokes, p, q, dp + dq >= 0 ? belowStyle : aboveStyle);
        }

        int Style(BuiltInCategory category) => document.RawData.GraphicsStylePens?
            .FirstOrDefault(entry => entry.Value.CategoryId == (int)category && entry.Value.OwnerId == -1
                && entry.Value.GStyleType == 1).Key ?? 0;

        void DrawPath(List<Point> path, int style)
        {
            for (int i = 1; i < path.Count; i++) AddStairLine(strokes, path[i - 1], path[i], style);
        }

        void DrawAboveOutline(List<Point> path, TfBlockDeserializer.StairPlanLine[] side, int style)
        {
            // The above-cut path contains the suffix of the saved edges, with its first edge clipped at the mark.
            int firstEdge = side.Length - (path.Count - 1);
            for (int i = 1; i < path.Count; i++)
            {
                double projection = side[firstEdge + i - 1].DashProjection;
                if (projection == 1)
                    AddStairLine(strokes, path[i - 1], path[i], style);
                else
                    outlineStrokes.Add(new(InPlanPoint(path[i - 1]), InPlanPoint(path[i]), style, projection));
            }

            static Point InPlanPoint(Point point) => (point.X * FeetToMillimetres, point.Y * FeetToMillimetres);
        }

        void AddMask(IEnumerable<Point> boundary, List<List<List<Point>>>? covers = null)
        {
            var mask = boundary.Select(p => (p.X * FeetToMillimetres, p.Y * FeetToMillimetres)).ToList();
            if (SignedArea(mask) < 0) mask.Reverse();
            if (covers is { Count: > 0 }) clippedFills.Add(new(mask, covers));
            else fills.Add(mask);
        }

        static List<Point>? ReadSidePath(TfBlockDeserializer.StairPlanLine[] side)
        {
            List<Point> points = [(side[0].X1, side[0].Y1)];
            foreach (var edge in side)
            {
                if (Math.Abs(points[^1].X - edge.X1) > 1e-7 || Math.Abs(points[^1].Y - edge.Y1) > 1e-7)
                    return null;
                points.Add((edge.X2, edge.Y2));
            }
            return points;
        }

        bool TrySplitSide(TfBlockDeserializer.StairPlanLine[] side, out List<Point> below, out List<Point> above)
        {
            below = [];
            above = [];
            Point previous = (side[0].X1, side[0].Y1);
            if (Distance(previous) <= 0) return false;
            below.Add(previous);
            foreach (var edge in side)
            {
                if (Math.Abs(previous.X - edge.X1) > 1e-7 || Math.Abs(previous.Y - edge.Y1) > 1e-7) return false;
                Point next = (edge.X2, edge.Y2);
                double dp = Distance(previous), dq = Distance(next);
                if (above.Count > 0 && dq >= 0) return false;
                if (dp > 0 && dq < 0)
                {
                    Point intersection = Intersect(previous, next, dp, dq);
                    below.Add(intersection);
                    above.Add(intersection);
                }
                if (dq == 0) return false;
                (dq > 0 ? below : above).Add(next);
                previous = next;
            }
            return above.Count > 1;
        }
    }

    private static bool CollectArrivingStairWithLanding(RvtDocument document, int landingId,
        TfBlockDeserializer.StairPlanInput plan, IEnumerable<Element> topRails, int edgeStyle, int treadStyle, int riserStyle, int railStyle,
        List<(double X1, double Y1, double X2, double Y2, int StyleId)> lines)
    {
        var sketch = document.Elements.FirstOrDefault(element => element.RootClassName == "VarSketch"
            && element.SerializedOwningElementId == landingId && element.SketchLoops is { Count: 1 })?.SketchLoops?[0];
        if (sketch is not { Count: >= 4 } || sketch.Any(point => point.Length != 3 || point.Any(value => !double.IsFinite(value))))
            return false;
        var start = plan.Treads[0];
        var end = plan.Treads[^1];
        var landingEdges = sketch.Zip(sketch.Skip(1)).ToArray();
        if (Math.Abs(sketch[0][0] - sketch[^1][0]) > 1e-6 || Math.Abs(sketch[0][1] - sketch[^1][1]) > 1e-6
            || !landingEdges.Any(edge => IsJoint(edge.First, edge.Second))) return false;

        var railFaces = railStyle == 0 ? [] : topRails.SelectMany(rail => rail.Geometry!.Faces)
            .Where(face => face.Normal is [_, _, > 1e-7] && face.OuterVertices is { Count: >= 3 }
                && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 }).ToList();
        Point along = (end.X1 - start.X1, end.Y1 - start.Y1);
        double length = Math.Sqrt(along.X * along.X + along.Y * along.Y);
        if (!(length > 1e-7)) return false;
        along = (along.X / length, along.Y / length);
        const double tolerance = 1e-6;
        foreach (var face in railFaces)
        {
            var ring = face.OuterVertices!;
            // The inclined top face between the nosings supplies the two visible rail edges.
            if (face.Normal[2] >= 1 - tolerance || Math.Abs(ring.Min(Along)) > tolerance
                || Math.Abs(ring.Max(Along) - length) > tolerance)
                continue;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                if (Math.Abs(Along(a) - Along(b)) > tolerance)
                    AddStairLine(lines, (a[0], a[1]), (b[0], b[1]), railStyle);
            }
        }
        for (int i = 0; i < plan.Treads.Length; i++)
        {
            var tread = plan.Treads[i];
            bool landingEdge = i == plan.Treads.Length - 1;
            AddVisible((tread.X1, tread.Y1), (tread.X2, tread.Y2), tread.Elevation,
                i == 0 || landingEdge ? edgeStyle : treadStyle, landingEdge ? 0 : riserStyle);
        }
        foreach (var (a, b) in landingEdges)
            if (!IsJoint(a, b)) AddVisible((a[0], a[1]), (b[0], b[1]), a[2], edgeStyle);
        return true;

        bool IsJoint(double[] a, double[] b) => JoinsTread(end, (a[0], a[1]), (b[0], b[1]))
            || JoinsTread(end, (b[0], b[1]), (a[0], a[1]));
        double Along(double[] point) => (point[0] - start.X1) * along.X + (point[1] - start.Y1) * along.Y;

        void AddVisible(Point a, Point b, double height, int style, int overlayStyle = 0)
        {
            if (style == 0 && overlayStyle == 0) return;
            var startPoint = PlanPoint(a);
            var endPoint = PlanPoint(b);
            var edge = new ElevationPrinter.CollectedEdge(startPoint.X, startPoint.Y, endPoint.X, endPoint.Y,
                0, 0, -1, -1, 0, 0, 0, 0);
            var masks = railFaces.Select(face => ElevationPrinter.ClipBehind(face.OuterVertices!, [0, 0, height], [0, 0, 1]))
                .Where(ring => ring.Count >= 3).Select(ring => ring.Select(point => PlanPoint((point[0], point[1]))).ToList());
            foreach (var span in ElevationPrinter.VisibleTerrainEdges([edge], masks, [], coverBoundary: true))
            {
                if (overlayStyle != 0) lines.Add((span.X1, span.Y1, span.X2, span.Y2, overlayStyle));
                if (style != 0) lines.Add((span.X1, span.Y1, span.X2, span.Y2, style));
            }
        }
    }

    internal sealed record ProjectedStairStroke(Point Start, Point End, int StyleId, double Projection);

    private static void AddTopRailStrokes(List<ProjectedStairStroke> outline,
        List<(double X1, double Y1, double X2, double Y2, int StyleId)> lines, List<ProjectedStairStroke> inclined)
    {
        // Revit fits one pattern along a straight projected rail side, including its flat end at a turn.
        var flat = outline.Where(edge => edge.Projection == 1).ToList();
        foreach (var edge in outline.Where(edge => edge.Projection < 1))
        {
            Point start = Extend(edge.End, edge.Start);
            Point end = Extend(start, edge.End);
            inclined.Add(edge with { Start = start, End = end });
        }
        foreach (var edge in flat)
            lines.Add((edge.Start.X, edge.Start.Y, edge.End.X, edge.End.Y, edge.StyleId));

        Point Extend(Point origin, Point end)
        {
            const double tolerance = 1e-5; // Model millimetres.
            while (true)
            {
                double dx = end.X - origin.X, dy = end.Y - origin.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                int continuation = -1;
                Point target = end;
                for (int i = 0; i < flat.Count; i++)
                {
                    var candidate = flat[i];
                    Point far;
                    if (Same(end, candidate.Start)) far = candidate.End;
                    else if (Same(end, candidate.End)) far = candidate.Start;
                    else continue;

                    double vx = far.X - end.X, vy = far.Y - end.Y;
                    if (dx * vx + dy * vy <= 0 || Math.Abs(dx * vy - dy * vx) > tolerance * length) continue;
                    if (continuation >= 0) return end;
                    continuation = i;
                    target = far;
                }
                if (continuation < 0) return end;
                flat.RemoveAt(continuation);
                end = target;
            }

            static bool Same(Point a, Point b) => Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;
        }
    }

    private static void CollectInclinedStairRailStrokes(RvtDocument document, Element railing, int style,
        Func<Point, double> distance, List<ProjectedStairStroke> strokes)
    {
        if (railing.SerializedBaseRailingSymbolId is not int symbolId
            || document.GetElement(symbolId) is not { NativeRecordClass: 492, Geometry.BrepSolids: { } solids } symbol
            || railing.Geometry?.Instances?.Where(instance => instance.SymbolId == symbolId).Take(2).ToArray()
                is not [{ Transform: { Length: 12 } transform }]
            || !ElementBuilder.IsRigidPlacement(transform)) return;

        const double tolerance = 1e-7;
        var geometry = symbol.Geometry!;
        foreach (var solid in solids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Any(index => (uint)index >= geometry.Faces.Count)) continue;
            var faces = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
            var sides = faces.Where(face => face.AnalyticCylinderAxis is { Length: 3 })
                .DistinctBy(face => face.SourceFace).ToArray();
            if (sides is not [var first, var second] || first.SourceFace == 0 || second.SourceFace == 0
                || first.AnalyticCylinderOrigin is not { Length: 3 } origin
                || second.AnalyticCylinderOrigin is not { Length: 3 } otherOrigin
                || !(first.AnalyticCylinderRadius > 0)
                || first.AnalyticCylinderRadius != second.AnalyticCylinderRadius
                || !origin.SequenceEqual(otherOrigin)
                || !first.AnalyticCylinderAxis!.SequenceEqual(second.AnalyticCylinderAxis!)) continue;

            var centre = ElementBuilder.TransformGeometryPoint(origin, transform);
            var axis = ElementBuilder.TransformGeometryPoint(first.AnalyticCylinderAxis!, transform);
            double dx = axis[0] - transform[9], dy = axis[1] - transform[10], dz = axis[2] - transform[11];
            double xy = Math.Sqrt(dx * dx + dy * dy);
            if (!(xy > tolerance) || !(Math.Abs(dz) > tolerance)) continue;
            double projection = xy / Math.Sqrt(xy * xy + dz * dz);
            double alongX = dx / xy, alongY = dy / xy;
            var vertices = faces.Where(face => face.OuterVertices != null).SelectMany(face => face.OuterVertices!)
                .Select(point => ElementBuilder.TransformGeometryPoint(point, transform)).ToArray();

            // At the extremal lateral planes the cylinder is tangent to the plan view.
            double Along(double[] point) => point[0] * alongX + point[1] * alongY;
            double Across(double[] point) => (point[1] - centre[1]) * alongX - (point[0] - centre[0]) * alongY;
            foreach (double offset in new[] { -first.AnalyticCylinderRadius, first.AnalyticCylinderRadius })
            {
                var tangent = vertices.Where(point => Math.Abs(Across(point) - offset) < tolerance).ToArray();
                var a = tangent.MinBy(Along);
                var b = tangent.MaxBy(Along);
                if (a == null || b == null || !(Along(b) - Along(a) > tolerance)) continue;
                Point p = (a[0], a[1]), q = (b[0], b[1]);
                double dp = distance(p), dq = distance(q);
                if (!(dp * dq < 0)) continue;
                double fraction = dp / (dp - dq);
                Point cut = (p.X + fraction * (q.X - p.X), p.Y + fraction * (q.Y - p.Y));
                Point above = dp < 0 ? p : q;
                strokes.Add(new((cut.X * FeetToMillimetres, cut.Y * FeetToMillimetres),
                    (above.X * FeetToMillimetres, above.Y * FeetToMillimetres), style, projection));
            }
        }
    }

    private static void AddStairLine(List<(double X1, double Y1, double X2, double Y2, int StyleId)> lines,
        Point from, Point to, int style) => lines.Add((from.X * FeetToMillimetres, from.Y * FeetToMillimetres,
        to.X * FeetToMillimetres, to.Y * FeetToMillimetres, style));

    private static bool JoinsTread(TfBlockDeserializer.StairPlanLine tread, Point a, Point b)
    {
        static bool Same(Point p, Point q) => Math.Abs(p.X - q.X) <= 1e-7 && Math.Abs(p.Y - q.Y) <= 1e-7;
        Point start = (tread.X1, tread.Y1), end = (tread.X2, tread.Y2);
        return Same(a, start) && Same(b, end) || Same(a, end) && Same(b, start);
    }
}
