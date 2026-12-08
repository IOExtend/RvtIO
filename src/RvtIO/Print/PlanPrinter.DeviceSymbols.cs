using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    // The detail level of a view that shows the annotations of devices. A ceiling plan looks up, and they are kept for
    // views that look down.
    private static int? DeviceSymbolDetail(RvtDocument document, int viewId)
    {
        var view = document.GetElement(viewId);
        return view?.NativeListFields?.GetValueOrDefault(TfClassNames.Key("DBViewPlan", "m_planViewType")) == 2
            ? null : view?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value as int?;
    }

    private static bool ShowsAtDetail(Internal.PretaggedSymbol symbol, int detail) =>
        symbol.Detail is not { } condition
        || GRepParserV2.CompareSerializedInteger(detail, condition.Comparison, condition.Level);

    /// <summary>Draws the annotations of the electrical devices a floor plan shows. They keep their paper size at any
    /// view scale.</summary>
    internal static void DrawDeviceSymbols(PdfPage page, RvtDocument document, int viewId, int levelId,
        PlanContent content, double scale, double originX, double originY)
    {
        if (DeviceSymbolDetail(document, viewId) is not int detail) return;

        var range = GetPlanRange(document, levelId, viewId);
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        int viewScale = (int)Math.Round(scale);
        foreach (var element in document.Elements)
        {
            if (element.DeviceSymbol is not { } device || hidden?.Contains(element.Id) == true
                || element.CategoryId is int category && hiddenCategories?.Contains(category) == true
                || !FurnitureInView(element, levelId, range)) continue;

            Point origin = default;
            foreach (var symbol in device.Symbols)
            {
                if (!ShowsAtDetail(symbol, detail)) continue;
                // The anchor is a point of the family: it moves and scales with the model.
                double AnchorAt(int axis) => device.Origin[axis] + symbol.Anchor[0] * device.BasisX[axis]
                    + symbol.Anchor[1] * device.BasisY[axis] + symbol.Anchor[2] * device.BasisZ[axis];
                origin = ((AnchorAt(0) * FeetToMillimetres - content.MinX) / scale + originX,
                    (AnchorAt(1) * FeetToMillimetres - content.MinY) / scale + originY);
                foreach (var curve in symbol.Curves)
                    DrawSymbolCurve(curve);
                foreach (var label in symbol.Labels)
                    DrawSymbolLabel(label);
            }

            // The symbol's own x axis points to the right of a reader who sees its top away from the face.
            Point Turned(double x, double y) => (x * device.BasisZ[1] + y * device.BasisZ[0],
                y * device.BasisZ[1] - x * device.BasisZ[0]);
            Point OnPage(double x, double y)
            {
                var turned = Turned(x, y);
                return (origin.X + turned.X * FeetToMillimetres, origin.Y + turned.Y * FeetToMillimetres);
            }
            void DrawSymbolCurve(Internal.DetailSymbolCurve curve)
            {
                double width = 0.1;
                var color = new PdfColor(0, 0, 0);
                if (document.RawData.GraphicsStylePens?.TryGetValue(curve.StyleId, out var style) == true
                    && style.GStyleType == 1)
                {
                    if (hiddenCategories?.Contains(style.CategoryId) == true) return;
                    color = new PdfColor((style.Color & 255) / 255d, ((style.Color >> 8) & 255) / 255d,
                        ((style.Color >> 16) & 255) / 255d);
                    if (document.RawData.PenWidthTable is { } widths
                        && PenWidths.TryPenWidth(widths, style.PenNumber, viewScale, out double saved))
                        width = saved;
                }
                page.DrawPolyline(curve.Points.Select(point => OnPage(point[0], point[1])).ToArray(), width, false, null,
                    color);
            }
            void DrawSymbolLabel(Internal.PretaggedLabel label)
            {
                if (page.Owner.Font is not { } font) return;
                double size = label.FontPoints * 25.4 / 72;
                double ascent = string.Equals(font.Name, "Arial", StringComparison.OrdinalIgnoreCase)
                    && WindowsArialLayout.TryMeasureAtSize(" ", size, out _, out double arial)
                    ? arial : size * font.Ascent / font.UnitsPerEm;
                // The stored point is the top left corner; the baseline lies one ascent under it in the symbol's plane.
                double drop = ascent / FeetToMillimetres;
                var baseline = OnPage(label.X + drop * label.DirectionY, label.Y - drop * label.DirectionX);
                var direction = Turned(label.DirectionX, label.DirectionY);
                page.DrawTextRotated(label.Text, baseline.X, baseline.Y, size,
                    Math.Atan2(direction.Y, direction.X) * 180 / Math.PI);
            }
        }
    }
}
