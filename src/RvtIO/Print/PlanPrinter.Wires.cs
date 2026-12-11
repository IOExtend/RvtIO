using System.Globalization;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static bool IsElectrical(Element? view) =>
        view?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 8;

    internal static void DrawWires(PdfPage page, RvtDocument document, int viewId, PlanContent content,
        double scale, double originX, double originY, (double X0, double Y0, double X1, double Y1)? clip = null)
    {
        const int category = (int)BuiltInCategory.OST_Wire;
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        if (hiddenCategories?.Contains(category) == true)
            return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        int? detail = DeviceSymbolDetail(document, viewId);
        // The device whose annotation this view prints, by id.
        Internal.DeviceSymbolPlacement? Printed(int id) =>
            detail is int level && document.GetElement(id) is { DeviceSymbol: { } device } element
            && hidden?.Contains(id) != true
            && !(element.CategoryId is int own && hiddenCategories?.Contains(own) == true)
            && device.Symbols.Any(symbol => ShowsAtDetail(symbol, level)) ? device : null;
        // The arrows are a subcategory of wires, with its own pen and colour, which a view can turn off.
        const int arrows = (int)BuiltInCategory.OST_WireHomeRunArrows;
        var arrowhead = hiddenCategories?.Contains(arrows) == true ? null : HomeRunArrowhead(document);
        static PdfColor Ink(int rgb) => new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        PenWidths.TryGetStyle(document, category, false, out int pen, out int rgb);
        double width = PenWidths.TryAnnotationWidth(document, pen, out double saved) ? saved : 0.1;
        var color = Ink(rgb);
        var arrowColor = color;
        double arrowWidth = width;
        if (PenWidths.TryGetStyle(document, arrows, false, out int arrowPen, out int arrowRgb))
        {
            arrowColor = Ink(arrowRgb);
            if (PenWidths.TryAnnotationWidth(document, arrowPen, out double arrowSaved)) arrowWidth = arrowSaved;
        }
        Point Paper(Point p) => ((p.X * FeetToMillimetres - content.MinX) / scale + originX,
            (p.Y * FeetToMillimetres - content.MinY) / scale + originY);

        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != viewId || element.PlanWire is not { } wire || hidden?.Contains(element.Id) == true)
                continue;

            var points = wire.Points.Select(Paper).ToArray();
            var start = AtDeviceSymbol(Printed, element, 0, wire.StartOffset, points[0]);
            var end = AtDeviceSymbol(Printed, element, 1, wire.EndOffset, points[^1]);
            Point first = start ?? points[0], last = end ?? points[^1];
            var curve = points.Length == 3
                ? WireCurve(points[0], points[1], points[2], wire.Circular,
                    wire.StartClearance * FeetToMillimetres / scale, wire.EndClearance * FeetToMillimetres / scale,
                    start, end)
                // A straight wire is the same curve with its control point half way.
                : new WireArc(first, ((first.X + last.X) / 2, (first.Y + last.Y) / 2), last, 1);
            var path = curve.Flatten();
            if (clip is { } bounds)
            {
                foreach (var visible in WirePathsInCrop(path, bounds))
                    page.DrawPolyline(visible, width, false, null, color);
            }
            else
                page.DrawPolyline(path, width, false, null, color);

            if (arrowhead is { } head && WireArrows(document, element) is var (arrowEnd, count))
                foreach (var triangle in ArrowTriangles(curve, path, arrowEnd, count, head.Size, head.Angle))
                {
                    if (clip is { } crop && triangle.Any(p => p.X < crop.X0 || p.Y < crop.Y0 || p.X > crop.X1 || p.Y > crop.Y1))
                        continue;
                    page.FillPolygons([triangle], arrowColor);
                    // Revit also strokes the three edges, each as a line of its own.
                    page.DrawSegments(triangle.Select((a, i) => (a.X, a.Y, triangle[(i + 1) % 3].X, triangle[(i + 1) % 3].Y)),
                        arrowWidth, arrowColor);
                }
        }
    }

    // The arrowhead of home runs, in paper millimetres. Only the filled arrow and the setting of one arrow for each
    // circuit are read.
    private static (double Size, double Angle)? HomeRunArrowhead(RvtDocument document)
    {
        if (document.RawData.HomeRunArrows is not { CountStyle: 0 } settings
            || document.GetElement(settings.ArrowheadId) is not { } type
            || type.LookupParameter(BuiltInParameter.ARROW_TYPE)?.Value is not 8
            || type.LookupParameter(BuiltInParameter.ARROW_FILLED)?.Value is not 1
            || type.LookupParameter(BuiltInParameter.ARROW_SIZE)?.Value is not (double size and > 0 and < 1)
            || type.LookupParameter(BuiltInParameter.LEADER_ARROW_WIDTH)?.Value is not (double angle and > 0 and < Math.PI))
            return null;
        return (size * FeetToMillimetres, angle);
    }

    /// <summary>The arrows that point from a wire toward its panel: the end they point at and their number, one for
    /// each circuit the wire carries. A home run, with one end at a device and the other connected to nothing, carries
    /// every circuit its wires reach. A wire further on carries the circuits behind it when none of them is also on its
    /// home run side and all of them have numbers. Null for any other wire, and when one of the circuits has more than
    /// one pole, whose arrows are not known, or could not be read.</summary>
    internal static (int End, int Count)? WireArrows(RvtDocument document, Element wire) =>
        WireRun(document, wire) is var (end, circuits) ? (end, circuits.Count) : null;

    // The same, with the circuits themselves.
    private static (int End, HashSet<int> Circuits)? WireRun(RvtDocument document, Element wire)
    {
        bool first = WireEndConnected(wire, 0), last = WireEndConnected(wire, 1);
        if (!first && !last) return null;
        if (first != last)
        {
            var run = WalkWires(document, wire, first ? 0 : 1);
            return run.Circuits.Count > 0 && !run.Unsupported ? (first ? 1 : 0, run.Circuits) : null;
        }

        var start = WalkWires(document, wire, 0);
        var end = WalkWires(document, wire, 1);
        if (start.HomeRun == end.HomeRun) return null;
        var (near, far, nearEnd) = start.HomeRun ? (start, end, 0) : (end, start, 1);
        return near.Circuits.Count > 0 && far.Circuits.Count > 0 && !near.Circuits.Overlaps(far.Circuits)
            && !near.Unsupported && !far.Unsupported && !near.Unnumbered && !far.Unnumbered
            ? (nearEnd, far.Circuits) : null;
    }

    /// <summary>The circuits a wire's tag shows. A home run lists their numbers in rising order, or one
    /// "&lt;unnamed&gt;" when none of them has a number yet; a wire connected to nothing is "&lt;unnamed&gt;" too. Null for
    /// any other wire, and for numbers whose order is not known.</summary>
    internal static string? TaggedCircuits(RvtDocument document, Element wire)
    {
        const string unnamed = "<unnamed>";
        if (wire.SerializedConnectorGraph == null) return null;
        bool first = WireEndConnected(wire, 0), last = WireEndConnected(wire, 1);
        if (!first && !last) return unnamed;
        if (first == last || WireRun(document, wire) is not var (_, circuits)) return null;

        var numbers = circuits.Select(id => document.GetElement(id)!.ElectricalCircuit!.Number).ToArray();
        if (numbers.All(number => number.Length == 0)) return unnamed;
        if (numbers.Length == 1) return numbers[0];

        var ordered = new SortedDictionary<int, string>();
        foreach (var number in numbers)
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
                || !ordered.TryAdd(slot, number))
                return null;
        return string.Join(",", ordered.Values);
    }

    /// <summary>Draws the saved tags of wires with the circuits each one carries.</summary>
    internal static void DrawWireTags(PdfPage page, RvtDocument document, int viewId, PlanContent content,
        double scale, double originX, double originY)
    {
        const int category = (int)BuiltInCategory.OST_WireTags;
        if (page.Owner.Font == null || document.RawData.PlanWireTags?.GetValueOrDefault(viewId) is not { Count: > 0 } tags
            || document.RawData.PlanOpeningTagStyles is not { Count: > 0 } styles
            || document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId) is { } hiddenCategories
                && (hiddenCategories.Contains(category) || hiddenCategories.Contains((int)BuiltInCategory.OST_Wire)))
            return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        double pen = PlanAnnotationWidth(document, category, 0.1);
        foreach (var tag in tags)
        {
            if (hidden?.Contains(tag.WireId) == true || !styles.TryGetValue(tag.SymbolId, out var style)
                || document.GetElement(tag.WireId) is not { PlanWire: not null } wire
                || TaggedCircuits(document, wire) is not { } circuits)
                continue;

            DrawTagSymbol(page, document, style, circuits,
                (tag.X * FeetToMillimetres - content.MinX) / scale + originX,
                (tag.Y * FeetToMillimetres - content.MinY) / scale + originY, pen);
        }
    }

    private static bool WireEndConnected(Element wire, int end) => wire.SerializedConnectorGraph?.Any(connector =>
        connector.Index == end && connector.Refs.Any(other => other.Type == 1 && other.Id != wire.Id)) == true;

    private readonly record struct WireSide(HashSet<int> Circuits, bool HomeRun, bool Unsupported, bool Unnumbered);

    // What lies beyond one end of a wire: the circuits of the devices, and whether a home run of this view is there.
    private static WireSide WalkWires(RvtDocument document, Element wire, int end)
    {
        var circuits = new HashSet<int>();
        bool homeRun = false, unsupported = false, unnumbered = false;
        var seen = new HashSet<(int Id, int Port)> { (wire.Id, -1) };
        var queue = new Queue<(Element Element, int Port)>();
        queue.Enqueue((wire, end));
        while (queue.Count > 0)
        {
            var (element, port) = queue.Dequeue();
            foreach (var connector in element.SerializedConnectorGraph!)
            {
                // A wire conducts between all its connectors; a device only within the connector the wire meets.
                if (port >= 0 && connector.Index != port) continue;
                foreach (var other in connector.Refs)
                {
                    if (other.Id == element.Id || document.GetElement(other.Id) is not { } next) continue;
                    if (next.ElectricalCircuit is { } circuit)
                    {
                        circuits.Add(next.Id);
                        unsupported |= circuit.Poles != 1;
                        unnumbered |= circuit.Number.Length == 0;
                        continue;
                    }
                    // A circuit that was not read would be missing from the count.
                    unsupported |= next.CategoryId == (int)BuiltInCategory.OST_ElectricalCircuit;
                    // A panel holds every circuit it feeds; a run does not pass through it.
                    if (other.Type != 1 || next.SerializedConnectorGraph == null
                        || next.CategoryId == (int)BuiltInCategory.OST_ElectricalEquipment) continue;
                    bool isWire = next.CategoryId == (int)BuiltInCategory.OST_Wire;
                    if (isWire && next.OwnerViewId != wire.OwnerViewId) continue;
                    int at = isWire ? -1 : other.Index;
                    if (!seen.Add((next.Id, at))) continue;
                    homeRun |= isWire && WireEndConnected(next, 0) != WireEndConnected(next, 1);
                    queue.Enqueue((next, at));
                }
            }
        }
        return new(circuits, homeRun, unsupported, unnumbered);
    }

    /// <summary>The arrows at one end of a wire. Each points at that end along the tangent of the wire, its tip one arrow
    /// size beyond its place; the places step back from the end by the arrow size, taken as a share of the wire's length
    /// in the parameter of its curve.</summary>
    private static IEnumerable<Point[]> ArrowTriangles(WireArc curve, IReadOnlyList<Point> path, int end, int count,
        double size, double angle)
    {
        double total = 0;
        for (int i = 1; i < path.Count; i++)
            total += Math.Sqrt(Math.Pow(path[i].X - path[i - 1].X, 2) + Math.Pow(path[i].Y - path[i - 1].Y, 2));
        if (!(total > 0)) yield break;

        double length = size / Math.Cos(angle / 2), wing = length * Math.Tan(angle / 2);
        for (int i = 0; i < count; i++)
        {
            double back = Math.Min(1, i * size / total);
            double t = end == 0 ? back : 1 - back;
            var tangent = curve.Tangent(t);
            double run = Math.Sqrt(tangent.X * tangent.X + tangent.Y * tangent.Y) * (end == 0 ? -1 : 1);
            if (run == 0) continue;
            double dx = tangent.X / run, dy = tangent.Y / run;
            var place = curve.At(t);
            Point tip = (place.X + size * dx, place.Y + size * dy);
            Point middle = (tip.X - length * dx, tip.Y - length * dy);
            yield return [tip, (middle.X - wing * dy, middle.Y + wing * dx), (middle.X + wing * dy, middle.Y - wing * dx)];
        }
    }

    internal static IEnumerable<IReadOnlyList<Point>> WirePathsInCrop(IReadOnlyList<Point> path,
        (double X0, double Y0, double X1, double Y1) clip)
    {
        var visible = new List<Point>();
        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            if (visible.Count > 0 && !Inside(a))
            {
                yield return visible;
                visible = [];
            }
            if (!ElevationPrinter.ClipSegment(a.X, a.Y, b.X, b.Y, clip.X0, clip.Y0, clip.X1, clip.Y1,
                out double x0, out double y0, out double x1, out double y1)) continue;

            if (visible.Count == 0)
                visible.Add((x0, y0));
            visible.Add((x1, y1));
        }
        if (visible.Count > 0)
            yield return visible;

        bool Inside(Point p) => p.X >= clip.X0 && p.Y >= clip.Y0 && p.X <= clip.X1 && p.Y <= clip.Y1;
    }

    /// <summary>The page point an end starts from when it follows a device whose annotation symbol the view prints: Revit
    /// saves it with the wire, on the paper, along the axes of the device. Null for any other end.</summary>
    private static Point? AtDeviceSymbol(Func<int, Internal.DeviceSymbolPlacement?> printed, Element wire, int end,
        (double X, double Z)? offset, Point saved)
    {
        // A point a quarter of a paper foot from its device is on no symbol.
        if (offset is not { } along || !(Math.Abs(along.X) < 0.25 && Math.Abs(along.Z) < 0.25)
            || wire.SerializedConnectorGraph is not { } connectors) return null;
        foreach (var connector in connectors)
        {
            if (connector.Index != end) continue;
            foreach (var other in connector.Refs)
                // The z axis of the device points away from its face; only a device whose x axis is level is read.
                if (other.Id != wire.Id && printed(other.Id) is { } device && Math.Abs(device.BasisX[2]) < 1e-6)
                    return (saved.X + (along.X * device.BasisX[0] + along.Z * device.BasisZ[0]) * FeetToMillimetres,
                        saved.Y + (along.X * device.BasisX[1] + along.Z * device.BasisZ[1]) * FeetToMillimetres);
        }
        return null;
    }

    /// <param name="startClearance">Half extent in paper millimetres of the device symbol at <paramref name="a"/>; the wire
    /// starts where the saved curve leaves that square. Zero keeps the saved point.</param>
    /// <param name="endClearance">The same at <paramref name="c"/>.</param>
    /// <param name="startAt">The point on a device symbol the wire starts from instead; it replaces the clearance.</param>
    /// <param name="endAt">The same at <paramref name="c"/>.</param>
    internal static IReadOnlyList<Point> WireSpline(Point a, Point b, Point c, bool circular,
        double startClearance = 0, double endClearance = 0, Point? startAt = null, Point? endAt = null) =>
        WireCurve(a, b, c, circular, startClearance, endClearance, startAt, endAt).Flatten();

    private static WireArc WireCurve(Point a, Point b, Point c, bool circular,
        double startClearance, double endClearance, Point? startAt, Point? endAt)
    {
        // An arc wire is emitted as a degree-two rational spline. The middle saved vertex is its control point;
        // the circular flag weights that control by the cosine of the starting tangent against the chord.
        double weight = WireWeight(a, b, c, circular);
        if (startClearance > 0 || endClearance > 0 || startAt != null || endAt != null)
        {
            // An end attached to a device stops at its symbol. Revit cuts the saved curve where it leaves the square around
            // that end, then draws the arc between the two cut points around the same control vertex, so the new arc
            // bulges more than the part of the saved curve it replaces.
            var start = startAt ?? (startClearance > 0 ? CurveExit(a, b, c, weight, startClearance) : a);
            var end = endAt ?? (endClearance > 0 ? CurveExit(c, b, a, weight, endClearance) : c);
            (a, c) = (start, end);
            weight = WireWeight(a, b, c, circular);
        }
        return new(a, b, c, weight);
    }

    /// <summary>A rational curve of degree two in paper millimetres.</summary>
    private readonly record struct WireArc(Point A, Point B, Point C, double Weight)
    {
        internal Point At(double t)
        {
            double u = 1 - t;
            double aa = u * u, bb = 2 * t * u * Weight, cc = t * t;
            double sum = aa + bb + cc;
            return ((aa * A.X + bb * B.X + cc * C.X) / sum, (aa * A.Y + bb * B.Y + cc * C.Y) / sum);
        }

        /// <summary>The direction of travel from <see cref="A"/> to <see cref="C"/> at <paramref name="t"/>.</summary>
        internal Point Tangent(double t)
        {
            double u = 1 - t;
            double sum = u * u + 2 * t * u * Weight + t * t;
            double aa = -2 * u, bb = 2 * (1 - 2 * t) * Weight, cc = 2 * t;
            var at = At(t);
            double rate = aa + bb + cc;
            return ((aa * A.X + bb * B.X + cc * C.X - rate * at.X) / sum,
                (aa * A.Y + bb * B.Y + cc * C.Y - rate * at.Y) / sum);
        }

        internal IReadOnlyList<Point> Flatten()
        {
            var curve = this;
            var points = new List<Point> { A };
            Append(0, A, 1, C, 0);
            return points;

            void Append(double t0, Point start, double t1, Point end, int depth)
            {
                double t = (t0 + t1) / 2;
                Point middle = curve.At(t);
                double ex = middle.X - (start.X + end.X) / 2, ey = middle.Y - (start.Y + end.Y) / 2;
                // Flatten the curve in paper millimetres with a tolerance below a nominal PDF pen width.
                if (depth < 12 && ex * ex + ey * ey > 0.01 * 0.01)
                {
                    Append(t0, start, t, middle, depth + 1);
                    Append(t, middle, t1, end, depth + 1);
                }
                else
                    points.Add(end);
            }
        }
    }

    private static double WireWeight(Point a, Point b, Point c, bool circular)
    {
        double tx = b.X - a.X, ty = b.Y - a.Y, dx = c.X - a.X, dy = c.Y - a.Y;
        double length = Math.Sqrt((tx * tx + ty * ty) * (dx * dx + dy * dy));
        return circular && length > 0 ? Math.Clamp((tx * dx + ty * dy) / length, 0, 1) : 1;
    }

    /// <summary>The point where the curve from <paramref name="a"/> first leaves the square of half size
    /// <paramref name="half"/> centred on <paramref name="a"/>, looked for along the first half of the curve; <paramref name="a"/>
    /// itself when the curve stays inside.</summary>
    private static Point CurveExit(Point a, Point b, Point c, double weight, double half)
    {
        var curve = new WireArc(a, b, c, weight);
        Point At(double t) => curve.At(t);
        bool Outside(Point p) => Math.Max(Math.Abs(p.X - a.X), Math.Abs(p.Y - a.Y)) >= half;

        const int steps = 256;
        for (int i = 1; i <= steps; i++)
        {
            double hi = 0.5 * i / steps;
            if (!Outside(At(hi))) continue;

            double lo = 0.5 * (i - 1) / steps;
            for (int iteration = 0; iteration < 40; iteration++)
            {
                double middle = (lo + hi) / 2;
                if (Outside(At(middle))) hi = middle;
                else lo = middle;
            }
            return At(hi);
        }
        return a;
    }
}
