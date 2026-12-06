using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private const int RebarCategory = (int)BuiltInCategory.OST_Rebar;

    internal sealed record SectionRebarPiece((double X, double Y)[] Points, double Radius, double Depth);

    internal static List<SectionRebarPiece> CollectSectionRebar(RvtDocument document,
        double[] horizontal, double[] vertical, double[] look, double near, double? farDepth,
        (double X0, double Y0, double X1, double Y1) crop, IReadOnlySet<int>? hidden, HashSet<int>? hiddenCategories)
    {
        var pieces = new List<SectionRebarPiece>();
        if (hiddenCategories?.Contains(RebarCategory) == true) return pieces;
        double far = farDepth ?? double.PositiveInfinity;
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != RebarCategory || hidden?.Contains(element.Id) == true
                || element.RebarBars is not { ModelDiameter: > 0 and < double.PositiveInfinity } bar) continue;
            double radius = bar.ModelDiameter * FeetToMillimetres / 2;
            if (!double.IsFinite(radius)) continue;
            if (element.BoundingBox is { Length: 6 } box
                && (!Overlaps(box, horizontal, crop.X0, crop.X1)
                    || !Overlaps(box, vertical, crop.Y0, crop.Y1) || !Overlaps(box, look, near, far))) continue;
            foreach (var path in bar.ModelPaths ?? bar.Bars)
            foreach (var segment in path)
                AddPiece(segment, radius);
        }
        return pieces;

        void AddPiece(RebarSegment segment, double radius)
        {
            if (segment.Origin.Length != 3 || segment.Axis.Length != 3
                || !double.IsFinite(segment.Start) || !double.IsFinite(segment.End)
                || segment.Start == segment.End
                || segment.IsArc && (segment.Axis2.Length != 3 || !(segment.Radius > 0 && double.IsFinite(segment.Radius))
                    || Math.Abs(segment.End - segment.Start) > 2 * Math.PI)) return;
            int count = segment.IsArc ? ArcSampler.ArcCount(segment.Radius, segment.End - segment.Start, 0.001) : 1;
            var points = new List<(double X, double Y)>();
            double depth = double.PositiveInfinity;
            var previous = At(segment.Start);
            for (int i = 1; i <= count; i++)
            {
                var next = At(segment.Start + (segment.End - segment.Start) * i / count);
                if (Clip(previous, next, out var a, out var b))
                {
                    if (points.Count > 0 && double.Hypot(a.X - points[^1].X, a.Y - points[^1].Y) > 1e-7)
                        Flush();
                    if (points.Count == 0) points.Add((a.X, a.Y));
                    points.Add((b.X, b.Y));
                    depth = Math.Min(depth, Math.Min(a.Z, b.Z));
                }
                else Flush();
                previous = next;
            }
            Flush();

            (double X, double Y, double Z) At(double t)
            {
                double[] point = new double[3];
                var (sin, cos) = segment.IsArc ? Math.SinCos(t) : (0d, 0d);
                for (int axis = 0; axis < 3; axis++)
                    point[axis] = segment.Origin[axis] + (segment.IsArc
                        ? segment.Radius * (segment.Axis[axis] * cos + segment.Axis2[axis] * sin)
                        : segment.Axis[axis] * t);
                return (Project(point, horizontal), Project(point, vertical), Project(point, look));
            }

            void Flush()
            {
                if (points.Count == 0) return;
                pieces.Add(new(points.ToArray(), radius, depth));
                points.Clear();
                depth = double.PositiveInfinity;
            }
        }

        bool Clip((double X, double Y, double Z) a, (double X, double Y, double Z) b,
            out (double X, double Y, double Z) from, out (double X, double Y, double Z) to)
        {
            from = to = default;
            double start = 0, finish = 1;
            if (!Range(a.Z, b.Z, near, far) || !Range(a.X, b.X, crop.X0, crop.X1)
                || !Range(a.Y, b.Y, crop.Y0, crop.Y1)) return false;
            from = Mix(start);
            to = Mix(finish);
            return true;

            (double, double, double) Mix(double t) =>
                (a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Z + t * (b.Z - a.Z));

            bool Range(double first, double last, double low, double high)
            {
                if (!double.IsFinite(first) || !double.IsFinite(last)) return false;
                if (first == last) return low <= first && first <= high;
                double u = (low - first) / (last - first), v = (high - first) / (last - first);
                start = Math.Max(start, Math.Min(u, v));
                finish = Math.Min(finish, Math.Max(u, v));
                return start <= finish;
            }
        }

        static bool Overlaps(double[] box, double[] axis, double low, double high)
        {
            double min = 0, max = 0;
            for (int i = 0; i < 3; i++)
            {
                min += axis[i] * box[axis[i] < 0 ? i + 3 : i];
                max += axis[i] * box[axis[i] < 0 ? i : i + 3];
            }
            return min * FeetToMillimetres <= high && max * FeetToMillimetres >= low;
        }
    }

    /// <summary>A Coarse view draws a bar along its axis as a single line and a bar cut across as a filled
    /// diamond; the other detail levels outline the bar's body.</summary>
    private static void DrawSectionRebar(PdfPage page, RvtDocument? document, IReadOnlyList<SectionRebarPiece> pieces,
        double scale, Func<double, double> toX, Func<double, double> toY, (double X0, double Y0, double X1, double Y1) crop,
        bool coarse = false)
    {
        double pen = 0.18;
        if (document != null && PenWidths.TryGetWidth(document, RebarCategory, false, (int)Math.Round(scale), out double width))
            pen = width;
        int rgb = document != null && PenWidths.TryGetStyle(document, RebarCategory, false, out _, out int color) ? color : 0;
        var ink = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        var white = new PdfColor(1, 1, 1);
        page.BeginClip(toX(crop.X0), toY(crop.Y0), (crop.X1 - crop.X0) / scale, (crop.Y1 - crop.Y0) / scale);
        foreach (var piece in pieces.OrderByDescending(piece => piece.Depth))
        {
            var points = new List<(double X, double Y)> { piece.Points[0] };
            foreach (var point in piece.Points.Skip(1))
                if (double.Hypot(point.X - points[^1].X, point.Y - points[^1].Y) > 1e-7) points.Add(point);
            double radius = piece.Radius / scale;
            if (coarse)
            {
                double x = toX(points[0].X), y = toY(points[0].Y);
                if (points.Count == 1)
                    page.DrawPolyline([(x, y - radius), (x + radius, y), (x, y + radius), (x - radius, y)], pen, true,
                        ink, ink);
                else
                    page.DrawPolyline(points.Select(point => (toX(point.X), toY(point.Y))).ToArray(), pen, false, null, ink);
                continue;
            }
            if (points.Count == 1)
            {
                page.DrawFilledCircle(toX(points[0].X), toY(points[0].Y), radius, pen, white, ink);
                continue;
            }

            var outline = new (double X, double Y)[2 * points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                var before = points[Math.Max(0, i - 1)];
                var after = points[Math.Min(i + 1, points.Count - 1)];
                double dx = after.X - before.X, dy = after.Y - before.Y;
                if (dx == 0 && dy == 0)
                    (dx, dy) = (points[i].X - before.X, points[i].Y - before.Y);
                double length = double.Hypot(dx, dy);
                double nx = -radius * dy / length, ny = radius * dx / length;
                double x = toX(points[i].X), y = toY(points[i].Y);
                outline[i] = (x + nx, y + ny);
                outline[^(i + 1)] = (x - nx, y - ny);
            }
            page.DrawPolyline(outline, pen, true, white, ink);
        }
        page.EndClip();
    }
}
