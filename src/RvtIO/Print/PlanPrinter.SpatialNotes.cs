using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static void DrawSectionNotes(PdfPage page, RvtDocument document, Element? view, double scale,
        double originX, double originY, double minX, double minY, ViewCropFrame? crop = null)
    {
        if (view?.RootClassName != "DBViewSection"
            || view.ViewHorizontalDirection is not { Length: 3 } right
            || view.ViewVerticalDirection is not { Length: 3 } up
            || document.RawData.PlanNotes?.GetValueOrDefault(view.Id) is not { Count: > 0 })
            return;

        var clip = SheetComposer.ViewportAnnotationRect(view, crop, ToX, ToY);
        if (clip.HasValue)
        {
            var (x0, y0, x1, y1) = clip.Value;
            page.BeginClip(x0, y0, x1 - x0, y1 - y0);
        }
        DrawSpatialNotes(page, document, view, right, up, point =>
            (ToX(Dot(point, right) * FeetToMillimetres), ToY(Dot(point, up) * FeetToMillimetres)));
        if (clip.HasValue) page.EndClip();

        double ToX(double x) => (x - minX) / scale + originX;
        double ToY(double y) => (y - minY) / scale + originY;
    }

    internal static void DrawSpatialNotes(PdfPage page, RvtDocument document, Element view, double[] right, double[] up,
        Func<double[], (double X, double Y)> project)
    {
        if (page.Owner.Font is not { } font
            || document.RawData.PlanNotes?.GetValueOrDefault(view.Id) is not { Count: > 0 } notes) return;

        var hiddenCategories = view.OrthographicDisplay?.HiddenCategories
            ?? document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        if (hiddenCategories?.Contains((int)BuiltInCategory.OST_TextNotes) == true) return;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        foreach (var note in notes)
        {
            if (note.SpatialLayout is not { } layout || hidden?.Contains(note.ElementId) == true
                || hiddenCategories?.Contains(note.CategoryId) == true) continue;
            double bx = Dot(layout.Base, right), by = Dot(layout.Base, up);
            double ux = Dot(layout.Up, right), uy = Dot(layout.Up, up);
            if (!(Math.Abs(bx * bx + by * by - 1) <= 1e-8
                && Math.Abs(ux + by) <= 1e-8 && Math.Abs(uy - bx) <= 1e-8)) continue;

            var anchor = project(layout.Origin);
            var alignment = layout.RightAligned ? PdfTextAlignment.Right : PdfTextAlignment.Left;
            double angle = Math.Atan2(by, bx) * 180 / Math.PI;
            double width = note.WidthFeet * FeetToMillimetres;
            double height = note.HeightFeet * FeetToMillimetres;
            double pen = PlanAnnotationWidth(document, note.CategoryId, 0.1);
            var topLeft = layout.RightAligned ? Shift(anchor, -width, 0) : anchor;
            foreach (var leader in note.Leaders)
                DrawPlanNoteLeader(page, project(leader.End), project(leader.Elbow), project(leader.Anchor),
                    note.ArcLeaders, note.ArrowSizeFeet * FeetToMillimetres, note.ArrowAngle, note.ArrowFilled, pen);
            if (note.Opaque)
                page.DrawPolyline([topLeft, Shift(topLeft, width, 0),
                    Shift(topLeft, width, -height), Shift(topLeft, 0, -height)], 0, true, 1);

            double size = note.FontPoints * 25.4 / 72;
            var lines = note.Wrap && view.RootClassName == "DBViewSection"
                ? WrapDraftingNoteText(note.Text, width, text => page.MeasureText(text, size))
                : WrapPlanNoteText(page, note.Text, size, width, note.Wrap, breakLongWords: true);
            double baseline = size * font.Ascent / font.UnitsPerEm;
            // Revit measures regular Arial with the system layout and sets a right-aligned line by that width, while
            // the glyphs keep their unhinted advances, so the line ends short of the anchor by the difference.
            double systemAscent = 0;
            bool systemLayout = layout.RegularArial && font.HasArialMetrics
                && ArialLayout.TryMeasureAtSize(font, " ", size, out _, out systemAscent);
            if (systemLayout) baseline = systemAscent;
            double pitch = height / lines.Count;
            for (int i = 0; i < lines.Count; i++)
            {
                var pos = Shift(anchor, 0, -baseline - pitch * i);
                if (systemLayout && layout.RightAligned
                    && ArialLayout.TryMeasureAtSize(font, lines[i], size, out double lineWidth, out _))
                {
                    pos = Shift(anchor, -lineWidth, -baseline - pitch * i);
                    page.DrawTextRotated(lines[i], pos.X, pos.Y, size, angle, PdfTextAlignment.Left);
                }
                else
                    page.DrawTextRotated(lines[i], pos.X, pos.Y, size, angle, alignment);
            }

            (double X, double Y) Shift((double X, double Y) p, double x, double y) =>
                (p.X + bx * x + ux * y, p.Y + by * x + uy * y);
        }
    }

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
