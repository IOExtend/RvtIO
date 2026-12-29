using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class SheetComposer
{
    private static void DrawDraftingImport(PdfPage page, RvtDocument document, Element element, int scale,
        Func<double[], (double X, double Y)> project, Action beginContent,
        Action<double, double, double> include, HashSet<int>? hiddenCategories)
    {
        if (element.Geometry?.Instances is not { Count: > 0 } instances
            || document.RawData.ImportedCadGraphics is not { } symbols) return;

        var activeSymbols = new HashSet<int>();
        foreach (var instance in instances)
            DrawSymbol(instance.SymbolId, instance.Transform.ToArray());

        void DrawSymbol(int symbolId, double[]? transform)
        {
            if (!symbols.TryGetValue(symbolId, out var graphics)
                || transform is not { Length: 12 } || !transform.All(double.IsFinite)
                || activeSymbols.Count >= 64 || !activeSymbols.Add(symbolId)) return;
            (double X, double Y) Map(double[] point) => project(ElementBuilder.TransformGeometryPoint(point, transform));
            var origin = Map([0, 0, 0]);
            (double X, double Y) Vector(double[] vector)
            {
                var p = Map(vector);
                return (p.X - origin.X, p.Y - origin.Y);
            }

            foreach (var graphic in graphics)
            {
                var style = document.RawData.GraphicsStylePens?.GetValueOrDefault(graphic.StyleId);
                if (style is { } stored && hiddenCategories?.Contains(stored.CategoryId) == true) continue;
                int penNumber = style is { PenNumber: > 0 } ? style.Value.PenNumber : 1;
                double pen = document.RawData.PenWidthTable is { } table
                    && PenWidths.TryPenWidth(table, penNumber, scale, out double savedPen) ? savedPen : 0.1;
                int rgb = style?.Color ?? 0;
                var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);

                switch (graphic)
                {
                    case ImportedCadGraphic.Instance nested:
                        DrawSymbol(nested.SymbolId, ElementBuilder.ComposeTransforms(transform, nested.Transform));
                        break;
                    case ImportedCadGraphic.Region region:
                    {
                        var rings = region.Rings.Select(ring => (IReadOnlyList<(double X, double Y)>)ring.Select(Map).ToArray())
                            .ToArray();
                        if (rings.Any(ring => !ring.All(Finite))) break;
                        if (region.Color <= 0xffffff)
                            color = new((region.Color & 255) / 255d, ((region.Color >> 8) & 255) / 255d,
                                ((region.Color >> 16) & 255) / 255d);
                        beginContent();
                        if (region.Grids.Count == 0)
                            page.FillPolygons(rings, color, evenOdd: true);
                        else
                        {
                            double hatchPen = document.RawData.PenWidthTable is { } pens
                                && PenWidths.TryPenWidth(pens, 1, scale, out double savedHatchPen) ? savedHatchPen : 0.18;
                            foreach (var grid in region.Grids)
                            {
                                double sin = Math.Sin(grid.Angle), cos = Math.Cos(grid.Angle);
                                var line = Vector([cos, sin, 0]);
                                var step = Vector([-sin * grid.Spacing, cos * grid.Spacing, 0]);
                                double along = double.Hypot(line.X, line.Y);
                                if (!double.IsFinite(along) || along == 0) continue;
                                double spacing = Math.Abs(line.X * step.Y - line.Y * step.X) / along;
                                var anchor = Map([grid.X, grid.Y, 0]);
                                page.FillWithLinePattern(rings, new PdfLinePattern(spacing, Math.Atan2(line.Y, line.X),
                                    anchor.X, anchor.Y, hatchPen) { Color = color }, evenOdd: true);
                            }
                        }
                        foreach (var ring in rings)
                            foreach (var point in ring) include(point.X, point.Y, 0);
                        break;
                    }
                    case ImportedCadGraphic.Path path:
                    {
                        var points = path.Points.Select(Map).ToArray();
                        if (!points.All(Finite)) break;
                        double length = 0;
                        for (int i = 1; i < points.Length; i++)
                            length += double.Hypot(points[i].X - points[i - 1].X, points[i].Y - points[i - 1].Y);
                        if (!(length > 0) || !double.IsFinite(length)) break;
                        beginContent();
                        bool dashed = !path.Filled && SetDash(length);
                        page.DrawPolyline(points, path.Filled ? 0 : pen, path.Filled, path.Filled ? color : null, color);
                        if (dashed) page.ResetDash();
                        foreach (var point in points) include(point.X, point.Y, path.Filled ? 0 : pen / 2);
                        break;
                    }
                    case ImportedCadGraphic.Arc { Curve: var arc, Filled: false }:
                    {
                        var u = Vector(arc.ArcXDirection!);
                        var v = Vector(arc.ArcYDirection!);
                        double units = double.Hypot(u.X, u.Y);
                        if (!CircleBasis(u, v, units)) break;
                        var center = Map(arc.ArcCenter!);
                        double radius = arc.ArcRadius!.Value * units;
                        if (!Finite(center) || !double.IsFinite(radius) || radius <= 0) break;
                        double angle = Math.Atan2(u.Y, u.X);
                        double sign = Math.Sign(u.X * v.Y - u.Y * v.X);
                        double start = (angle + sign * arc.ArcStartParameter) * 180 / Math.PI;
                        double end = arc.ArcStartParameter == 0 && arc.ArcEndParameter == 0
                            ? start + 360 : (angle + sign * arc.ArcEndParameter) * 180 / Math.PI;
                        if (start == end) break;
                        beginContent();
                        bool dashed = SetDash(radius * Math.Abs(end - start) * Math.PI / 180);
                        page.DrawArc(center.X, center.Y, radius, start, end, pen, color);
                        if (dashed) page.ResetDash();
                        include(center.X, center.Y, radius + pen / 2);
                        break;
                    }
                    case ImportedCadGraphic.Text text when text.Alignment is 0 or 56 or 126 or 138 or 186:
                    {
                        var fontName = document.RawData.ImportedCadFontNames?.GetValueOrDefault(text.FontId);
                        var namedFont = fontName == null ? null : page.Owner.FindNamedFont(fontName);
                        var font = namedFont ?? page.Owner.Font;
                        if (font == null) break;
                        var u = Vector(text.Baseline);
                        var v = Vector(text.Up);
                        double units = double.Hypot(u.X, u.Y);
                        if (!CircleBasis(u, v, units) || u.X * v.Y - u.Y * v.X <= 0) break;
                        var point = Map(text.Point);
                        double em = text.Height * units * font.UnitsPerEm / (font.Ascent - font.Descent);
                        double size = Math.Round(em * 72 / 25.4 * 2) / 2 * 25.4 / 72;
                        if (!Finite(point) || !double.IsFinite(size) || size <= 0) break;
                        string[] lines = text.Value.Split('\n');
                        double pitch = text.LineHeight * units;
                        double height = text.Height * units + (lines.Length - 1) * pitch;
                        double shift = size * font.Ascent / font.UnitsPerEm - (text.Alignment switch
                        {
                            56 or 126 or 186 => height / 2,
                            138 => height,
                            _ => 0,
                        });
                        var alignment = text.Alignment switch
                        {
                            126 => PdfTextAlignment.Center,
                            138 or 186 => PdfTextAlignment.Right,
                            _ => PdfTextAlignment.Left,
                        };
                        double savedWidth = lines.Length == 1 ? text.Width * units : 0;
                        double angle = Math.Atan2(u.Y, u.X) * 180 / Math.PI;
                        beginContent();
                        foreach (string line in lines)
                        {
                            double offset = savedWidth > 0 ? alignment switch
                            {
                                PdfTextAlignment.Center => savedWidth / 2,
                                PdfTextAlignment.Right => savedWidth,
                                _ => 0,
                            } : 0;
                            double x = point.X - (v.X * shift + u.X * offset) / units;
                            double y = point.Y - (v.Y * shift + u.Y * offset) / units;
                            page.DrawTextRotated(line, x, y, size, angle,
                                savedWidth > 0 ? PdfTextAlignment.Left : alignment, 0, color, namedFont);
                            include(x, y, Math.Max(size, line.Sum(ch => font.AdvanceOf(font.GlyphOf(ch)))
                                * font.WidthScale * size / font.UnitsPerEm));
                            shift += pitch;
                        }
                        break;
                    }
                }

                bool SetDash(double length)
                {
                    if (style is not { } saved || !LinePatterns.TryGetPatternDashes(document, saved.LinePatternId, out var dashes))
                        return false;
                    page.SetDashPoints(LinePatterns.FitEndpointDashes(length * 72 / 25.4, dashes));
                    return true;
                }
            }
            activeSymbols.Remove(symbolId);
        }

        static bool Finite((double X, double Y) p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

        static bool CircleBasis((double X, double Y) u, (double X, double Y) v, double units) =>
            double.IsFinite(units) && units > 0
            && Math.Abs(double.Hypot(v.X, v.Y) - units) < 1e-8 * units
            && Math.Abs(u.X * v.X + u.Y * v.Y) < 1e-8 * units * units;
    }
}
