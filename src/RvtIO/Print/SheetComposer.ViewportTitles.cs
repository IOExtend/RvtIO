using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class SheetComposer
{
    private static bool DrawViewportTitle(PdfPage page, RvtDocument document, Element viewport, Element? view,
        string viewName, int scale, double originX, double originY)
    {
        if (document.RawData.ViewportTitles?.GetValueOrDefault(viewport.Id) is not { } title) return false;
        if (!title.ShowLabel) return true;
        if (viewport.ViewportLabelOrigin is not { Length: >= 2 } origin
            || page.Owner.Font is not { } font
            || document.RawData.ViewportTitleStyles?.GetValueOrDefault(title.SymbolId) is not { } style)
            return false;

        double x = origin[0] * FeetToMillimetres - originX, y = origin[1] * FeetToMillimetres - originY;
        double pen = PenWidths.TryAnnotationWidth(document, 1, out double width) ? width : 0.1;
        if (title.ShowExtensionLine && viewport.ViewportLabelLength is > 0 and double length)
            page.DrawLine(x, y, x + length * FeetToMillimetres, y, pen);
        foreach (var line in style.Lines)
            page.DrawLine(x + line.X0 * FeetToMillimetres, y + line.Y0 * FeetToMillimetres,
                x + line.X1 * FeetToMillimetres, y + line.Y1 * FeetToMillimetres, pen);
        foreach (var arc in style.Arcs)
            page.DrawArc(x + arc.X * FeetToMillimetres, y + arc.Y * FeetToMillimetres,
                arc.Radius * FeetToMillimetres, arc.Start, arc.End, pen);
        // A family can word a part of its title itself, such as a note that the view has no scale.
        if (document.RawData.TitleBlockTexts?.GetValueOrDefault(title.SymbolId) is { } texts)
            DrawFamilyTexts(page, texts, x, y);

        string? sheetTitle = view?.LookupParameter(BuiltInParameter.VIEW_DESCRIPTION)?.Value as string;
        foreach (var (label, fontPoints, wrap) in style.Labels)
        {
            string? value = (BuiltInParameter)label.ParamId switch
            {
                BuiltInParameter.VIEWPORT_VIEW_NAME => string.IsNullOrEmpty(sheetTitle) ? viewName : sheetTitle,
                BuiltInParameter.VIEWPORT_DETAIL_NUMBER =>
                    viewport.LookupParameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.Value as string,
                BuiltInParameter.VIEWPORT_SCALE => title.CustomScale
                    ?? (view?.RootClassName == "DBView3d" ? null : $" 1 : {scale}"),
                _ => null,
            };
            if (string.IsNullOrEmpty(value)) continue;
            var position = PlanPrinter.AnnotationLabelLayout(font, label, fontPoints, x, y);
            string text = label.Prefix + value + label.Suffix;
            double lineWidth = label.Width * FeetToMillimetres;
            // Revit lays out a label of regular Arial by its widths in the system layout, as it does on a title block.
            bool arial = OperatingSystem.IsWindows() && string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
                && label.By == 0 && label.Bx > 0
                && document.RawData.RegularArialSymbolLabelStyles?.Contains(label.AttrId) == true;
            bool wrapped = wrap && lineWidth > 0 && Measure(text) > lineWidth;
            var lines = !wrapped && !text.Contains('\n') ? [text]
                : arial ? PlanPrinter.WrapDraftingNoteText(text, wrapped ? lineWidth : double.PositiveInfinity, Measure)
                : PlanPrinter.WrapPlanNoteText(page, text, position.Size, lineWidth, wrap && lineWidth > 0);
            double lineHeight = label.Height * FeetToMillimetres;
            double first = position.Baseline;
            // A label anchored at its bottom edge ends on its baseline, so its lines grow upward from it.
            if ((label.Flags & 0x400) != 0) first += lineHeight * (lines.Count - 1) / 2;
            else if ((label.Flags & 0x800) != 0) first += lineHeight * (lines.Count - 1);
            for (int i = 0; i < lines.Count; i++)
            {
                double baseline = first - i * lineHeight;
                if (arial && WindowsArialLayout.TryMeasureAtSize(lines[i], position.Size, out double layoutWidth, out _))
                {
                    double left = position.Alignment switch
                    {
                        PdfTextAlignment.Center => position.X - layoutWidth / 2 - WindowsArialLayout.HalfPixelMillimetres,
                        PdfTextAlignment.Right => position.X - layoutWidth,
                        _ => position.X,
                    };
                    page.DrawText(lines[i], left, baseline, position.Size);
                }
                else page.DrawText(lines[i], position.X, baseline, position.Size, position.Alignment);
            }

            double Measure(string line) => arial && WindowsArialLayout.TryMeasureAtSize(line, position.Size, out double measured, out _)
                ? measured : page.MeasureText(line, position.Size);
        }
        return true;
    }
}
