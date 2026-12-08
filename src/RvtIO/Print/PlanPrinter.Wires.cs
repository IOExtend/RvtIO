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
        PenWidths.TryGetStyle(document, category, false, out int pen, out int rgb);
        double width = PenWidths.TryAnnotationWidth(document, pen, out double saved) ? saved : 0.1;
        var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        Point Paper(Point p) => ((p.X * FeetToMillimetres - content.MinX) / scale + originX,
            (p.Y * FeetToMillimetres - content.MinY) / scale + originY);

        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != viewId || element.PlanWire is not { } wire || hidden?.Contains(element.Id) == true)
                continue;

            var points = wire.Points.Select(Paper).ToArray();
            var start = AtDeviceSymbol(Printed, element, 0, wire.StartOffset, points[0]);
            var end = AtDeviceSymbol(Printed, element, 1, wire.EndOffset, points[^1]);
            var path = points.Length == 3
                ? WireSpline(points[0], points[1], points[2], wire.Circular,
                    wire.StartClearance * FeetToMillimetres / scale, wire.EndClearance * FeetToMillimetres / scale,
                    start, end)
                : [start ?? points[0], end ?? points[^1]];
            if (clip is { } bounds)
            {
                foreach (var visible in WirePathsInCrop(path, bounds))
                    page.DrawPolyline(visible, width, false, null, color);
            }
            else
                page.DrawPolyline(path, width, false, null, color);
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
        double startClearance = 0, double endClearance = 0, Point? startAt = null, Point? endAt = null)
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
        var points = new List<Point> { a };
        Append(0, a, 1, c, 0);
        return points;

        void Append(double t0, Point start, double t1, Point end, int depth)
        {
            double t = (t0 + t1) / 2;
            double u = 1 - t;
            double aa = u * u, bb = 2 * t * u * weight, cc = t * t;
            double sum = aa + bb + cc;
            Point middle = ((aa * a.X + bb * b.X + cc * c.X) / sum, (aa * a.Y + bb * b.Y + cc * c.Y) / sum);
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
        Point At(double t)
        {
            double u = 1 - t;
            double aa = u * u, bb = 2 * t * u * weight, cc = t * t;
            double sum = aa + bb + cc;
            return ((aa * a.X + bb * b.X + cc * c.X) / sum, (aa * a.Y + bb * b.Y + cc * c.Y) / sum);
        }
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
