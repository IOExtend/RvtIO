using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class SheetComposer
{
    private static readonly ViewCropFrame SheetPlane = new(0, 0, 0, [1, 0, 0], [0, 1, 0], [0, 0, -1],
        0, 0, 0, 0, false);

    private static (double X, double Y, double Width, double Height)? DrawDraftingViewport(
        PdfPage page, RvtDocument document, Element view, double originX, double originY, int scale)
    {
        if (view.ViewCrop is not { } crop || scale <= 0 || !Orthonormal(crop.Right, crop.Up)) return null;
        return DrawPlanarContent(page, document, view, crop, originX, originY, scale, sheetOwned: false);
    }

    private static (double X, double Y, double Width, double Height)? DrawPlanarContent(PdfPage page,
        RvtDocument document, Element view, ViewCropFrame crop, double originX, double originY, int scale,
        bool sheetOwned, bool roundLineCaps = false)
    {
        int lineCategory = (int)BuiltInCategory.OST_Lines;
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        var hiddenElements = document.RawData.ViewHiddenElements?.GetValueOrDefault(view.Id);
        var styles = document.RawData.GraphicsStylePens;
        double factor = FeetToMillimetres / scale;
        double left = double.PositiveInfinity, bottom = double.PositiveInfinity;
        double right = double.NegativeInfinity, top = double.NegativeInfinity;

        var origin = new[] { crop.OriginX, crop.OriginY, crop.OriginZ };
        double paperX = originX - Dot(origin, crop.Right) * factor;
        double paperY = originY - Dot(origin, crop.Up) * factor;
        (double X, double Y) Project(double[] point) =>
            (paperX + Dot(point, crop.Right) * factor, paperY + Dot(point, crop.Up) * factor);

        var frame = (X: originX + crop.X0 * factor, Y: originY + crop.Y0 * factor,
            Width: (crop.X1 - crop.X0) * factor, Height: (crop.Y1 - crop.Y0) * factor);
        if (crop.Active && (!(frame.Width > 0) || !(frame.Height > 0)
            || !double.IsFinite(frame.X + frame.Y + frame.Width + frame.Height))) return null;
        bool clipping = false;

        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != view.Id || hiddenElements?.Contains(element.Id) == true
                || element.CategoryId is int category && hiddenCategories?.Contains(category) == true) continue;
            if (element.RootClassName == "ImportInstance")
            {
                DrawDraftingImport(page, document, element, scale, Project, BeginCurve, Include, hiddenCategories);
                continue;
            }
            if (element.CategoryId != lineCategory || element.RootClassName != "CurveElem") continue;
            var curve = element.Location ?? element.NativeModelArc;
            if (curve == null) continue;

            int styleId = element.LookupParameter(BuiltInParameter.BUILDING_CURVE_GSTYLE)?.Value as int? ?? -1;
            var style = styles?.GetValueOrDefault(styleId);
            if (style is { } stored && hiddenCategories?.Contains(stored.CategoryId) == true) continue;
            int penNumber = style is { PenNumber: > 0 } ? style.Value.PenNumber : 1;
            double savedPen = 0;
            bool hasPen = sheetOwned ? PenWidths.TryAnnotationWidth(document, penNumber, out savedPen)
                : document.RawData.PenWidthTable is { } table && PenWidths.TryPenWidth(table, penNumber, scale, out savedPen);
            double pen = hasPen ? savedPen : 0.1;
            int rgb = style?.Color ?? 0;
            var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);

            if (curve is { CurveType: "Line", StartPoint.Length: 3, EndPoint.Length: 3 })
            {
                var a = Project(curve.StartPoint);
                var b = Project(curve.EndPoint);
                double length = double.Hypot(b.X - a.X, b.Y - a.Y);
                if (!(length > 0) || !double.IsFinite(length)) continue;
                BeginCurve();
                bool dashed = SetDash(length);
                page.DrawLine(a.X, a.Y, b.X, b.Y, pen, color, roundLineCaps);
                if (dashed) page.ResetDash();
                Include(a.X, a.Y, pen / 2);
                Include(b.X, b.Y, pen / 2);
            }
            else if (curve is { CurveType: "Arc", ArcCenter.Length: 3, ArcRadius: > 0 and var radius,
                ArcXDirection.Length: 3, ArcYDirection.Length: 3 })
            {
                double ux = Dot(curve.ArcXDirection, crop.Right), uy = Dot(curve.ArcXDirection, crop.Up);
                double vx = Dot(curve.ArcYDirection, crop.Right), vy = Dot(curve.ArcYDirection, crop.Up);
                double orientation = ux * vy - uy * vx;
                if (!(Math.Abs(Math.Abs(orientation) - 1) < 1e-8)) continue;
                double sign = Math.Sign(orientation);
                double angle = Math.Atan2(uy, ux);
                double a = (angle + sign * curve.ArcStartParameter) * 180 / Math.PI;
                double b = (angle + sign * curve.ArcEndParameter) * 180 / Math.PI;
                var c = Project(curve.ArcCenter);
                double r = radius * factor;
                if (!double.IsFinite(a) || !double.IsFinite(b) || Math.Abs(b - a) > 360.000001 || a == b
                    || !double.IsFinite(c.X) || !double.IsFinite(c.Y) || !double.IsFinite(r)) continue;
                BeginCurve();
                bool dashed = SetDash(r * Math.Abs(b - a) * Math.PI / 180);
                page.DrawArc(c.X, c.Y, r, a, b, pen, color);
                if (dashed) page.ResetDash();
                Include(c.X, c.Y, r + pen / 2);
            }

            bool SetDash(double length)
            {
                if (style is not { } storedStyle
                    || !LinePatterns.TryGetPatternDashes(document, storedStyle.LinePatternId, out var dashes)) return false;
                page.SetDashPoints(LinePatterns.FitEndpointDashes(length * 72 / 25.4, dashes));
                return true;
            }
        }

        if (!sheetOwned && page.Owner.Font is { } font && crop.Right is [1, 0, 0] && crop.Up is [0, 1, 0]
            && document.RawData.PlanNotes?.GetValueOrDefault(view.Id) is { } notes)
        {
            double ToX(double x) => paperX + x * factor;
            double ToY(double y) => paperY + y * factor;
            foreach (var note in notes)
            {
                if (hiddenElements?.Contains(note.ElementId) == true
                    || hiddenCategories?.Contains((int)BuiltInCategory.OST_TextNotes) == true
                    || hiddenCategories?.Contains(note.CategoryId) == true) continue;
                double x = ToX(note.X), y = ToY(note.Y);
                BeginCurve();
                if (note.DraftingLayout is { } layout)
                {
                    double size = note.FontPoints * 25.4 / 72;
                    double ascent = size * font.Ascent / font.UnitsPerEm;
                    double height = note.HeightFeet * FeetToMillimetres;
                    double shift = layout.Bottom ? size * font.Descent / font.UnitsPerEm
                        : ascent - (layout.Centered ? height / 2 : 0);
                    if (layout.Bottom && note.Opaque)
                    {
                        double width = note.WidthFeet * FeetToMillimetres;
                        page.DrawRectangle(x - (layout.Centered ? width / 2 : 0), y, width, height, 0, 1);
                    }
                    var alignment = layout.Centered ? PdfTextAlignment.Center : PdfTextAlignment.Left;
                    page.DrawTextRotated(note.Text, x + Math.Sin(layout.Angle) * shift, y - Math.Cos(layout.Angle) * shift,
                        size, layout.Angle * 180 / Math.PI, alignment);
                    if (note.Underlined && layout.Angle == 0) page.DrawTextUnderline(note.Text, x, y - shift, size, alignment);
                }
                else
                    PlanPrinter.DrawTextNote(page, document, note, ToX, ToY);
                Include(x, y, Math.Max(note.HeightFeet, note.WidthFeet) * FeetToMillimetres);
            }
        }

        if (clipping) page.EndClip();
        if (!sheetOwned)
        {
            var annotations = CircularAnnotations.Project(document, view.Id, crop.Right, crop.Up);
            CircularAnnotations.DrawViewport(page, document, view, annotations, scale, paperX, paperY, 0, 0,
                crop.Active ? crop : null);
            foreach (var (x, y, annotationScale, style) in annotations)
                Include(paperX + x / scale, paperY + y / scale, style.Outline.Radius * annotationScale * factor);
        }
        if (!double.IsFinite(left)) return null;
        return crop.Active ? frame : (left, bottom, right - left, top - bottom);

        void BeginCurve()
        {
            if (!crop.Active || clipping) return;
            page.BeginClip(frame.X, frame.Y, frame.Width, frame.Height);
            clipping = true;
        }

        void Include(double x, double y, double margin)
        {
            left = Math.Min(left, x - margin);
            bottom = Math.Min(bottom, y - margin);
            right = Math.Max(right, x + margin);
            top = Math.Max(top, y + margin);
        }

        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    }
}
