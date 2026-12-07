using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static void DrawMatchlines(PdfPage page, RvtDocument document, Element view, PlanContent content,
        double scale, double originX, double originY, bool cropped)
    {
        const int category = (int)BuiltInCategory.OST_Matchline;
        if (view.ViewCrop is not { Right: [1, 0, 0], Up: [0, 1, 0] } crop || crop.Active != cropped
            || document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id)?.Contains(category) == true
            || !PenWidths.TryGetStyle(document, category, false, out int pen, out int rgb)
            || !PenWidths.TryAnnotationWidth(document, pen, out double width)
            || !LinePatterns.TryGetDashes(document, category, out var dashes))
            return;

        (double X0, double Y0, double X1, double Y1)? clip = null;
        if (cropped)
        {
            if (view.ViewAnnotationCropActive != true || view.ViewAnnotationCrop is not { } offsets) return;
            var bounds = SheetComposer.CropContentRect(crop);
            double factor = FeetToMillimetres * scale;
            clip = (bounds.X0 - offsets.Left * factor, bounds.Y0 - offsets.Bottom * factor,
                bounds.X1 + offsets.Right * factor, bounds.Y1 + offsets.Top * factor);
        }

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
        foreach (var element in document.Elements)
        {
            if (element.Matchline is not { } profile || hidden?.Contains(element.Id) == true) continue;
            foreach (var segment in profile)
            {
                double x0 = segment.X0 * FeetToMillimetres, y0 = segment.Y0 * FeetToMillimetres;
                double x1 = segment.X1 * FeetToMillimetres, y1 = segment.Y1 * FeetToMillimetres;
                if (clip is { } b && !ElevationPrinter.ClipSegment(x0, y0, x1, y1, b.X0, b.Y0, b.X1, b.Y1,
                    out x0, out y0, out x1, out y1)) continue;
                double dx = x1 - x0, dy = y1 - y0;
                double length = Math.Sqrt(dx * dx + dy * dy) / scale;
                if (!(length > 0 && double.IsFinite(length))) continue;
                var fitted = LinePatterns.FitEndpointDashes(length * 72 / 25.4, dashes);
                page.DrawRoundDashedPolyline(
                    [((x0 - content.MinX) / scale + originX, (y0 - content.MinY) / scale + originY),
                     ((x1 - content.MinX) / scale + originX, (y1 - content.MinY) / scale + originY)], width, fitted, color);
            }
        }
    }
}
