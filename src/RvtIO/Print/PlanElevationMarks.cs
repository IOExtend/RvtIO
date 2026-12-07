using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

internal static class PlanElevationMarks
{
    private const double FeetToMillimetres = 304.8;

    private const int Coordination = 4095;

    /// <summary>Whether a view shows the mark of another view: a view of one discipline hides the marks of views of
    /// another one, and a coordination view shows all of them.</summary>
    internal static bool ShowsMarkOf(Element view, Element target) =>
        view.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is not int own || own == Coordination
        || target.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is not int other || other == Coordination
        || own == other;

    internal static void Draw(PdfPage page, RvtDocument document, Element plan, ViewCropFrame crop,
        double scale, double sheetX, double sheetY)
    {
        if (document.RawData.PlanElevationMarks is not { Count: > 0 } marks
            || document.RawData.ViewHiddenCategories?.GetValueOrDefault(plan.Id)
                ?.Contains((int)BuiltInCategory.OST_Elev) == true
            || crop.Right is not [1, 0, 0] || crop.Up is not [0, 1, 0]
            || document.RawData.PlanViewRanges?.GetValueOrDefault(plan.Id) is not
                ({ Length: > 0 } offsets, { Length: > 0 } levels)
            || document.GetElement(levels[0])?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is not double level)
            return;

        double cut = level + offsets[0];
        if (!double.IsFinite(cut)) return;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, plan.Id);
        double pen = PenWidths.TryGetPenNumber(document, (int)BuiltInCategory.OST_ElevationMarks, false, out int weight)
            && PenWidths.TryAnnotationWidth(document, weight, out double width) ? width : 0.1;
        foreach (var mark in marks)
        {
            double u = mark.X - crop.OriginX, v = mark.Y - crop.OriginY;
            // The box of a view that is not cropped limits nothing.
            if (crop.Active && (u < crop.X0 || u > crop.X1 || v < crop.Y0 || v > crop.Y1) || hidden?.Contains(mark.Id) == true
                || document.GetElement(mark.BodyId) is not { BoundingBox: { Length: 6 } box })
                continue;

            double r = (box[3] - box[0]) * FeetToMillimetres / 2;
            if (!(r is > 0 and <= 100) || Math.Abs(box[3] - box[0] - box[4] + box[1]) > 1e-6) continue;
            double x = sheetX + u * FeetToMillimetres / scale;
            double y = sheetY + v * FeetToMillimetres / scale;
            // The pointer family ends where its own geometry ends; without it, where the tangents of the circle meet.
            double tipLength = document.GetElement(mark.ArrowSymbolId)?.BoundingBox is { Length: 6 } pointer
                && pointer[4] * FeetToMillimetres > r && pointer[4] * FeetToMillimetres < 3 * r
                ? pointer[4] * FeetToMillimetres : r / Math.Cos(mark.ArrowHalfAngle);
            if (crop.Active && plan.ViewAnnotationCropActive == true)
            {
                var (left, right, top, bottom) = plan.ViewAnnotationCrop ?? (0, 0, 0, 0);
                double margin = tipLength * scale / FeetToMillimetres;
                if (u - margin < crop.X0 - left * scale || u + margin > crop.X1 + right * scale
                    || v - margin < crop.Y0 - bottom * scale || v + margin > crop.Y1 + top * scale)
                    continue;
            }

            if (hidden?.Contains(mark.ArrowId) == true || hidden?.Contains(mark.ViewId) == true
                || 1 / scale < mark.CoarserScale || document.GetElement(mark.ViewId) is not
                    { ViewDirection: [var dx, var dy, 0], ViewCrop: { } elevationCrop }
                || elevationCrop.Up is not [0, 0, 1]
                || cut < elevationCrop.OriginZ + elevationCrop.Y0 || cut > elevationCrop.OriginZ + elevationCrop.Y1
                || !ShowsMarkOf(plan, document.GetElement(mark.ViewId)!))
                continue;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0) || !double.IsFinite(length)) continue;
            dx /= length;
            dy /= length;

            var viewport = document.Elements.FirstOrDefault(element => element.ViewportViewId == mark.ViewId);
            // A view that is on no sheet has no detail number: its mark shows a dash.
            string detail = viewport?.LookupParameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.Value is string { Length: > 0 } saved
                ? saved : "-";
            string number = viewport?.OwnerViewId is int sheetId
                ? document.GetElement(sheetId)?.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value as string ?? "-" : "-";
            page.DrawPolyline(ElevationPrinter.DatumCircle(x, y, r, 25), pen, true);
            DrawLabel(page, document, mark.BodyId, BuiltInParameter.VIEWER_SHEET_NUMBER, number, x, y, 0, 1);

            double direction = Math.Atan2(dy, dx);
            var points = new List<(double X, double Y)> { (x + dx * tipLength, y + dy * tipLength) };
            for (int i = 0; i <= 12; i++)
            {
                double a = direction + mark.ArrowHalfAngle * (2.0 * i / 12 - 1);
                points.Add((x + r * Math.Cos(a), y + r * Math.Sin(a)));
            }
            page.DrawPolyline(points, pen, true, mark.Filled ? 0 : null);
            DrawLabel(page, document, mark.ArrowSymbolId, BuiltInParameter.VIEWER_DETAIL_NUMBER, detail, x, y, dx, dy);
            if (document.GetElement(mark.ViewId)?.LookupParameter(BuiltInParameter.VIEW_NAME)?.Value is string viewName)
                DrawLabel(page, document, mark.ArrowSymbolId, BuiltInParameter.VIEW_NAME, viewName, x, y, dx, dy,
                    turnsWithPointer: true);
        }
    }

    private static void DrawLabel(PdfPage page, RvtDocument document, int symbolId, BuiltInParameter parameter,
        string value, double x, double y, double dx, double dy, bool turnsWithPointer = false)
    {
        var label = document.RawData.TitleBlockLabels?.GetValueOrDefault(symbolId)
            ?.FirstOrDefault(candidate => candidate.ParamId == (int)parameter);
        if (label is not { Bx: 1, By: 0, Hx: 0, Hy: 1 } || page.Owner.Font is not { } font) return;
        double cap = document.RawData.TitleBlockCapHeightsFeet?.GetValueOrDefault(label.AttrId) ?? 0;
        double height = label.Height * FeetToMillimetres;
        double size = SheetComposer.SymbolLabelTextSize(font, height, cap);
        bool opaque = document.RawData.OpaqueSymbolLabelStyles?.Contains(label.AttrId) == true;
        // The sideways axis of the pointer always points right or up, so a turned pointer never reads upside down:
        // a label keeps its side of the pointer, and a name also runs along that axis. The numbers stay level.
        double ax = dy, ay = -dx;
        if (ax < -1e-9 || ax <= 1e-9 && ay < 0) (ax, ay) = (-ax, -ay);
        var (rx, ry) = turnsWithPointer ? (ax, ay) : (1.0, 0.0);
        SheetComposer.DrawTitleBlockText(page, [label.Prefix + value + label.Suffix],
            x + (label.Ox * ax + label.Oy * dx) * FeetToMillimetres,
            y + (label.Ox * ay + label.Oy * dy) * FeetToMillimetres,
            size, height, label.Flags, rx, ry, -ry, rx, opaque);
    }
}
