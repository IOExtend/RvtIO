using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static void DrawWires(PdfPage page, RvtDocument document, int viewId, PlanContent content,
        double scale, double originX, double originY)
    {
        const int category = (int)BuiltInCategory.OST_Wire;
        if (document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId)?.Contains(category) == true)
            return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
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
            page.DrawPolyline(points.Length == 3 ? WireSpline(points[0], points[1], points[2], wire.Circular) : points,
                width, false, null, color);
        }
    }

    internal static IReadOnlyList<Point> WireSpline(Point a, Point b, Point c, bool circular)
    {
        // An arc wire is emitted as a degree-two rational spline. The middle saved vertex is its control point;
        // the circular flag weights that control by the cosine of the starting tangent against the chord.
        double tx = b.X - a.X, ty = b.Y - a.Y, dx = c.X - a.X, dy = c.Y - a.Y;
        double length = Math.Sqrt((tx * tx + ty * ty) * (dx * dx + dy * dy));
        double weight = circular && length > 0 ? Math.Clamp((tx * dx + ty * dy) / length, 0, 1) : 1;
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
}
