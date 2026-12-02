using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static void DrawSpatialNotes(PdfPage page, RvtDocument document, Element view, ViewCropFrame camera,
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
            double bx = Dot(layout.Base, camera.Right), by = Dot(layout.Base, camera.Up);
            double ux = Dot(layout.Up, camera.Right), uy = Dot(layout.Up, camera.Up);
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
                    note.ArcLeaders, note.ArrowSizeFeet * FeetToMillimetres, note.ArrowAngle, pen);
            if (note.Opaque)
                page.DrawPolyline([topLeft, Shift(topLeft, width, 0),
                    Shift(topLeft, width, -height), Shift(topLeft, 0, -height)], 0, true, 1);

            double size = note.FontPoints * 25.4 / 72;
            var lines = WrapPlanNoteText(page, note.Text, size, width, note.Wrap, breakLongWords: true);
            double baseline = size * font.Ascent / font.UnitsPerEm;
            double pitch = height / lines.Count;
            for (int i = 0; i < lines.Count; i++)
            {
                var pos = Shift(anchor, 0, -baseline - pitch * i);
                page.DrawTextRotated(lines[i], pos.X, pos.Y, size, angle, alignment);
            }

            (double X, double Y) Shift((double X, double Y) p, double x, double y) =>
                (p.X + bx * x + ux * y, p.Y + by * x + uy * y);
        }
    }

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
