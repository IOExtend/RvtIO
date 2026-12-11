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
            var pointers = new List<(RevitFileInfo.PlanElevationArrow Arrow, double Dx, double Dy, double Tip)>();
            foreach (var arrow in mark.Arrows)
            {
                if (hidden?.Contains(arrow.Id) == true || hidden?.Contains(arrow.ViewId) == true
                    || 1 / scale < arrow.CoarserScale || document.GetElement(arrow.ViewId) is not
                        { ViewDirection: [var dx, var dy, 0], ViewCrop: { } elevationCrop } elevation
                    || elevationCrop.Up is not [0, 0, 1]
                    || cut < elevationCrop.OriginZ + elevationCrop.Y0 || cut > elevationCrop.OriginZ + elevationCrop.Y1
                    || !ShowsMarkOf(plan, elevation))
                    continue;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (!(length > 0) || !double.IsFinite(length)) continue;
                // The pointer family ends where its own geometry ends; without it, where the tangents of the circle meet.
                double tip = document.GetElement(arrow.SymbolId)?.BoundingBox is { Length: 6 } pointer
                    && pointer[4] * FeetToMillimetres > r && pointer[4] * FeetToMillimetres < 3 * r
                    ? pointer[4] * FeetToMillimetres : r / Math.Cos(mark.ArrowHalfAngle);
                pointers.Add((arrow, dx / length, dy / length, tip));
            }
            // A marker whose views this plan leaves out is not drawn; one that has no views keeps its circle.
            if (mark.Arrows.Count > 0 && pointers.Count == 0) continue;
            if (crop.Active && plan.ViewAnnotationCropActive == true)
            {
                var (left, right, top, bottom) = plan.ViewAnnotationCrop ?? (0, 0, 0, 0);
                double margin = pointers.Select(pointer => pointer.Tip).DefaultIfEmpty(r).Max() * scale / FeetToMillimetres;
                if (u - margin < crop.X0 - left * scale || u + margin > crop.X1 + right * scale
                    || v - margin < crop.Y0 - bottom * scale || v + margin > crop.Y1 + top * scale)
                    continue;
            }

            // A view that is on no sheet has no numbers: its mark shows a dash.
            var placed = pointers.Select(pointer =>
            {
                var viewport = document.Elements.FirstOrDefault(element =>
                    element.ViewportViewId == pointer.Arrow.ViewId && element.OwnerViewId is > 0);
                string detail = viewport?.LookupParameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.Value
                    is string { Length: > 0 } saved ? saved : "-";
                string sheet = viewport?.OwnerViewId is int sheetId
                    ? document.GetElement(sheetId)?.LookupParameter(BuiltInParameter.SHEET_NUMBER)?.Value as string ?? "-" : "-";
                return (Detail: detail, Sheet: sheet);
            }).ToList();
            var sheets = placed.Select(entry => entry.Sheet).Distinct().ToList();
            page.DrawPolyline(ElevationPrinter.DatumCircle(x, y, r, 25), pen, true);
            // What the circle shows for views on different sheets is not known, so it is left empty then.
            if (sheets.Count <= 1)
            {
                // The text of a turned marker stays level, but its place turns with the marker.
                var (cos, sin) = Turn(document, mark);
                DrawLabel(page, document, mark.BodyId, BuiltInParameter.VIEWER_SHEET_NUMBER,
                    sheets.Count == 1 ? sheets[0] : "-", x, y, (cos, sin), (-sin, cos));
            }

            for (int index = 0; index < pointers.Count; index++)
            {
                var (arrow, dx, dy, tip) = pointers[index];
                double direction = Math.Atan2(dy, dx);
                var points = new List<(double X, double Y)> { (x + dx * tip, y + dy * tip) };
                for (int i = 0; i <= 12; i++)
                {
                    double a = direction + mark.ArrowHalfAngle * (2.0 * i / 12 - 1);
                    points.Add((x + r * Math.Cos(a), y + r * Math.Sin(a)));
                }
                page.DrawPolyline(points, pen, true, mark.Filled ? 0 : null);
                // The pointers of the first two slots mirror those of the other two, so that on a marker that is not
                // turned every label is below or to the left. The sides turn with the marker.
                var side = arrow.Slot < 2 ? (dy, -dx) : (-dy, dx);
                DrawLabel(page, document, arrow.SymbolId, BuiltInParameter.VIEWER_DETAIL_NUMBER,
                    placed[index].Detail, x, y, side, (dx, dy));
                if (document.GetElement(arrow.ViewId)?.LookupParameter(BuiltInParameter.VIEW_NAME)?.Value is string viewName)
                    DrawLabel(page, document, arrow.SymbolId, BuiltInParameter.VIEW_NAME, viewName, x, y, side, (dx, dy),
                        turnsWithPointer: true);
            }
        }
    }

    /// <summary>The cosine and sine of the angle a marker is turned by, from where one of its pointers looks. A
    /// marker without views shows no sign of it and counts as not turned.</summary>
    private static (double Cos, double Sin) Turn(RvtDocument document, RevitFileInfo.PlanElevationMark mark)
    {
        foreach (var arrow in mark.Arrows)
        {
            if (document.GetElement(arrow.ViewId)?.ViewDirection is not [var dx, var dy, 0]) continue;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0) || !double.IsFinite(length)) continue;
            var (bx, by) = arrow.Slot switch { 0 => (-1, 0), 1 => (0, 1), 2 => (1, 0), _ => (0, -1) };
            return ((bx * dx + by * dy) / length, (bx * dy - by * dx) / length);
        }
        return (1, 0);
    }

    /// <summary>Draws a label of a family at its place along the family's sideways and forward axes.</summary>
    private static void DrawLabel(PdfPage page, RvtDocument document, int symbolId, BuiltInParameter parameter,
        string value, double x, double y, (double X, double Y) side, (double X, double Y) forward,
        bool turnsWithPointer = false)
    {
        var label = document.RawData.TitleBlockLabels?.GetValueOrDefault(symbolId)
            ?.FirstOrDefault(candidate => candidate.ParamId == (int)parameter);
        if (label is not { Bx: 1, By: 0, Hx: 0, Hy: 1 } || page.Owner.Font is not { } font) return;
        double cap = document.RawData.TitleBlockCapHeightsFeet?.GetValueOrDefault(label.AttrId) ?? 0;
        double height = label.Height * FeetToMillimetres;
        double size = SheetComposer.SymbolLabelTextSize(font, height, cap);
        bool opaque = document.RawData.OpaqueSymbolLabelStyles?.Contains(label.AttrId) == true;
        // A name runs along the sideways axis, turned to point right or up so that it never reads upside down. The
        // numbers stay level.
        var (rx, ry) = turnsWithPointer ? side : (1.0, 0.0);
        if (rx < -1e-9 || rx <= 1e-9 && ry < 0) (rx, ry) = (-rx, -ry);
        SheetComposer.DrawTitleBlockText(page, [label.Prefix + value + label.Suffix],
            x + (label.Ox * side.X + label.Oy * forward.X) * FeetToMillimetres,
            y + (label.Ox * side.Y + label.Oy * forward.Y) * FeetToMillimetres,
            size, height, label.Flags, rx, ry, -ry, rx, opaque);
    }
}
