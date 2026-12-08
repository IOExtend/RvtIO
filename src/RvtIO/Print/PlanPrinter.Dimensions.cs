using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record PrintedDimension(RevitFileInfo.PlanDimension Dimension,
        RevitFileInfo.PlanDimensionStyle Style, string[] Labels, string[]? AlternateLabels, double LineWidth, double TickWidth);

    private static bool PlanDimensionCategoryHidden(RevitFileInfo data, int viewId) =>
        data.ViewHiddenCategories?.GetValueOrDefault(viewId)?.Contains((int)BuiltInCategory.OST_Dimensions) == true;

    internal static bool HasVisiblePlanDimensions(RvtDocument document, int viewId)
    {
        var data = document.RawData;
        return !PlanDimensionCategoryHidden(data, viewId)
            && document.Collector().OfCategory(BuiltInCategory.OST_Dimensions).WhereElementIsNotElementType().Any(element =>
                element.OwnerViewId == viewId && !ViewPhaseVisibility.Hides(data, viewId, element.Id));
    }

    internal static List<PrintedDimension> CollectPlanDimensions(RvtDocument document, int viewId, ViewCropFrame crop,
        double scale)
        => crop.Right is [1, 0, 0] && crop.Up is [0, 1, 0] ? CollectDimensions(document, viewId, scale) : [];

    private static List<PrintedDimension> CollectDimensions(RvtDocument document, int viewId, double scale,
        ViewCropFrame? projection = null)
    {
        var data = document.RawData;
        if (PlanDimensionCategoryHidden(data, viewId)
            || data.PlanDimensions?.GetValueOrDefault(viewId) is not { Count: > 0 } dimensions
            || data.PlanDimensionStyles == null)
            return [];
        var result = new List<PrintedDimension>(dimensions.Count);
        foreach (var saved in dimensions)
        {
            var d = projection == null ? saved.Direction : Project(saved.Direction, projection);
            if (Math.Abs(d[2]) > 1e-8 || Math.Abs(d[0] * d[0] + d[1] * d[1] - 1) > 1e-8
                || ViewPhaseVisibility.Hides(data, viewId, saved.ElementId)
                || !data.PlanDimensionStyles.TryGetValue(saved.StyleId, out var style))
                continue;
            string?[] labels;
            string[]? alternateLabels = null;
            if (saved.EqualityText is { } equal)
                labels = Enumerable.Repeat(equal, saved.Values.Count).ToArray();
            else if (data.SerializedFormatSettings is { } formatting)
            {
                labels = saved.Values.Select(value =>
                    CompactValueFormatter.Format(value, ProjectLengthUnits.LengthSpecName, formatting)).ToArray();
                if (style.AlternateFormatBelow is { } option)
                {
                    var formatted = saved.Values.Select(value => CompactValueFormatter.Format(value, option, formatting)).ToArray();
                    if (formatted.Any(string.IsNullOrEmpty)) continue;
                    alternateLabels = formatted.Select(label => label!).ToArray();
                }
            }
            else continue;
            if (labels.Any(string.IsNullOrEmpty)) continue;
            var dimension = projection == null ? saved : saved with
            {
                Direction = d, Origin = Project(saved.Origin, projection),
                References = saved.References.Select(point => Project(point, projection)).ToArray(),
            };
            // Where the arrows of a segment would meet, Revit moves them out. That layout is not drawn, so such a
            // dimension is not one the sheet prints.
            if (style.ArrowAngle > 0 && dimension.References.Zip(dimension.References.Skip(1)).Any(segment =>
                    Math.Abs((segment.Second[0] - segment.First[0]) * d[0] + (segment.Second[1] - segment.First[1]) * d[1])
                        < 4 * style.TickSizeFeet * scale))
                continue;
            result.Add(new(dimension, style, labels.Select(label => label!).ToArray(), alternateLabels,
                PlanAnnotationWidth(document, style.LineCategory, 0.1), PlanAnnotationWidth(document, style.TickCategory, 0.5)));
        }
        return result;

        static double[] Project(double[] value, ViewCropFrame frame) =>
            [Dot(value, frame.Right), Dot(value, frame.Up), Dot(value, frame.Look)];
        static double Dot(double[] value, double[] axis) => value[0] * axis[0] + value[1] * axis[1] + value[2] * axis[2];
    }

    internal static double PlanAnnotationWidth(RvtDocument document, int category, double fallback)
    {
        if (document.RawData.GraphicsStylePens?.Values.FirstOrDefault(pen =>
                pen.CategoryId == category && pen.GStyleType == 1) is { PenNumber: > 0 } pen
            && PenWidths.TryAnnotationWidth(document, pen.PenNumber, out double width))
            return width;
        return fallback;
    }

    internal static void DrawPlanDimensions(PdfPage page, List<PrintedDimension> dimensions, PlanContent content,
        double scale, double originX, double originY)
        => DrawDimensions(page, dimensions, content.MinX, content.MinY, scale, originX, originY);

    internal static void DrawSectionDimensions(PdfPage page, RvtDocument document, Element view, ViewCropFrame crop,
        double scale, double originX, double originY, double minX, double minY)
    {
        var dimensions = CollectDimensions(document, view.Id, scale, crop);
        if (dimensions.Count == 0) return;
        bool clip = SheetComposer.BeginViewportAnnotationClip(page, view, crop,
            x => originX + (x - minX) / scale, y => originY + (y - minY) / scale);
        DrawDimensions(page, dimensions, minX, minY, scale, originX, originY);
        if (clip) page.EndClip();
    }

    private static void DrawDimensions(PdfPage page, List<PrintedDimension> dimensions, double minX, double minY,
        double scale, double originX, double originY)
    {
        double modelToPaper = FeetToMillimetres / scale;
        double X(double feet) => feet * modelToPaper - minX / scale + originX;
        double Y(double feet) => feet * modelToPaper - minY / scale + originY;
        foreach (var printed in dimensions)
        {
            var (dimension, style, labels, alternateLabels, lineWidth, tickWidth) = printed;
            double dx = dimension.Direction[0], dy = dimension.Direction[1];
            double ox = dimension.Origin[0], oy = dimension.Origin[1];
            var along = dimension.References.Select(point => ((point[0] - ox) * dx + (point[1] - oy) * dy)
                * modelToPaper).ToArray();
            double first = along[0], last = along[^1];
            double extension = style.LineExtensionFeet * FeetToMillimetres;
            double arrow = style.ArrowAngle > 0 ? style.TickSizeFeet * FeetToMillimetres : 0;
            Line(Math.Min(first, last) - extension, 0, Math.Max(first, last) + extension, 0, lineWidth);
            double tick = style.TickSizeFeet * FeetToMillimetres / 2;
            if (arrow > 0)
            {
                // Open arrows inside each segment, their tips on its two witness lines.
                double half = arrow * Math.Tan(style.ArrowAngle / 2);
                for (int i = 0; i + 1 < along.Length; i++)
                {
                    double step = arrow * Math.Sign(along[i + 1] - along[i]);
                    foreach (var (tip, back) in new[] { (along[i], along[i] + step), (along[i + 1], along[i + 1] - step) })
                    {
                        Line(tip, 0, back, half, tickWidth);
                        Line(tip, 0, back, -half, tickWidth);
                    }
                }
            }
            for (int i = 0; i < along.Length; i++)
            {
                var reference = dimension.References[i];
                double distance = (-(reference[0] - ox) * dy + (reference[1] - oy) * dx) * modelToPaper;
                double gap = (dimension.WitnessGaps?.GetValueOrDefault(i, style.WitnessGapFeet)
                    ?? style.WitnessGapFeet) * FeetToMillimetres;
                if (Math.Abs(distance) > 1e-6)
                {
                    // The witness line starts the gap short of the element and runs its extension past the dimension
                    // line. An element nearer than the gap puts that start across the line, and the extension with it.
                    double side = Math.Sign(distance);
                    double nearReference = distance - side * gap;
                    bool startsOnTheLine = Math.Abs(nearReference) <= 1e-6;
                    if (!startsOnTheLine) Line(along[i], 0, along[i], nearReference, lineWidth);
                    Line(along[i], 0, along[i], -(startsOnTheLine ? side : Math.Sign(nearReference))
                        * style.WitnessExtensionFeet * FeetToMillimetres, lineWidth);
                }
                if (arrow > 0) continue;
                Line(along[i] - tick, -tick, along[i], 0, tickWidth);
                Line(along[i], 0, along[i] + tick, tick, tickWidth);
            }

            if (page.Owner.Font is not { } font) continue;
            double inkHeight = style.TextHeightFeet * FeetToMillimetres;
            double textHeight = inkHeight / (font.CapHeight > 0 ? (double)font.CapHeight / font.UnitsPerEm : 0.7);
            if (font.CapHeight > 0
                && SheetComposer.SymbolLabelTextSize(font, inkHeight, style.TextHeightFeet) is > 0 and double roundedSize)
                textHeight = roundedSize;
            double textGap = style.TextGapFeet * FeetToMillimetres - textHeight * font.Descent / font.UnitsPerEm;
            double rotation = Math.Atan2(dy, dx) * 180 / Math.PI;
            double textSide = 1;
            if (rotation < -89.999) { rotation += 180; textSide = -1; }
            else if (rotation > 90.001) { rotation -= 180; textSide = -1; }
            for (int i = 0; i < labels.Length; i++)
            {
                var placement = dimension.Labels?.GetValueOrDefault(i) ?? default;
                double middle = (along[i] + along[i + 1]) / 2;
                double offset = placement.Along * modelToPaper;
                double labelX = middle + offset, normalOffset = placement.Across * modelToPaper;
                double labelY = normalOffset + textSide * textGap;
                if (dimension.LeaderEnabled && style.CurvedLeaderForMovedText && (offset != 0 || normalOffset != 0))
                {
                    double halfWidth = labels[i].Sum(c => font.AdvanceOf(font.GlyphOf(c)))
                        * textHeight / (2 * font.UnitsPerEm);
                    // The leader is a quarter ellipse from the dimension line to the near edge of the label.
                    double du = Math.CopySign(Math.Max(0, Math.Abs(offset) - halfWidth), offset);
                    double dv = labelY + textSide * inkHeight / 2;
                    var angles = GRepParserV2.RefineAngularSamples([0, Math.PI / 2],
                        Math.Max(Math.Abs(du), Math.Abs(dv)) / FeetToMillimetres);
                    page.DrawPolyline(angles.Select(a => Position(middle + du * (1 - Math.Cos(a)), dv * Math.Sin(a))).ToList(),
                        lineWidth);
                }
                Text(labels[i], labelX, labelY);
                if ((alternateLabels?[i] ?? placement.Below) is { Length: > 0 } below)
                    Text(below, labelX, normalOffset - textSide * (textGap + inkHeight));
            }

            (double X, double Y) Position(double u, double v) =>
                (X(ox) + u * dx - v * dy, Y(oy) + u * dy + v * dx);

            void Text(string text, double u, double v)
            {
                if (style.OpaqueText)
                {
                    double half = page.MeasureText(text, textHeight) / 2;
                    double bottom = v - textSide * 0.225 * textHeight, top = v + textSide * 0.9 * textHeight;
                    page.FillPolygons([[Position(u - half, bottom), Position(u + half, bottom),
                        Position(u + half, top), Position(u - half, top)]], new PdfColor(1, 1, 1));
                }
                var point = Position(u, v);
                page.DrawTextRotated(text, point.X, point.Y, textHeight, rotation, PdfTextAlignment.Center);
            }

            void Line(double u0, double v0, double u1, double v1, double width)
            {
                var a = Position(u0, v0);
                var b = Position(u1, v1);
                page.DrawLine(a.X, a.Y, b.X, b.Y, width);
            }
        }
    }
}
