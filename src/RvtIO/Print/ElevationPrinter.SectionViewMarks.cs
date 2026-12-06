using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    /// <summary>One inch of paper in millimetres: a section mark in a section view stands this far past the crop.</summary>
    private const double SectionViewMarkOvershootMillimetres = 25.4;

    /// <summary>Draws the marks of the other sections that cross a vertical view: a straight section whose plane is
    /// square to the view direction, whose trace crosses the line the view is cut along, in a view no coarser than
    /// the section allows and at heights the view covers. It shows as a filled head and tail line standing the crop
    /// height plus one inch of paper past each edge, narrowed to the heights of the section itself. The head is at
    /// the top and looks the way the other section looks.</summary>
    internal static void DrawSectionViewMarks(PdfPage page, RvtDocument document, Element view, ViewCropFrame crop,
        double scale, double originX, double originY, double minX, double minY)
    {
        if (page.Owner.Font == null || !(scale > 0) || document.RawData.SectionViews == null
            || !IsVertical(crop)) return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        double pen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Sections, false, (int)Math.Round(scale),
            out double width) ? width : 0.1;
        double viewBottom = crop.OriginZ + Math.Min(crop.Y0, crop.Y1), viewTop = crop.OriginZ + Math.Max(crop.Y0, crop.Y1);
        double overshoot = SectionViewMarkOvershootMillimetres * scale / FeetToMillimetres;
        // The other section marks where its plane meets the line this view is cut along: across the width of
        // the cut line the file saved, or of the crop where the view saved none.
        double left = Math.Min(crop.X0, crop.X1) - 1e-6, right = Math.Max(crop.X0, crop.X1) + 1e-6;
        if (view.SectionViewerId is int ownViewer && document.RawData.SectionViews.TryGetValue(ownViewer, out var own)
            && own.FrontCut is { Count: >= 2 } ownCut)
        {
            var along = ownCut.Select(point => (point[0] - crop.OriginX) * crop.Right[0]
                + (point[1] - crop.OriginY) * crop.Right[1]).ToList();
            (left, right) = (along.Min() - 1e-6, along.Max() + 1e-6);
        }
        foreach (var other in document.Elements)
        {
            if (other.Id == view.Id || other.CategoryId != (int)BuiltInCategory.OST_Views
                || other.RootClassName is not ("DBViewSection" or "DBViewElevation")
                || other.SectionViewerId is not int viewerId || viewerId <= 0
                || hidden?.Contains(other.Id) == true || hidden?.Contains(viewerId) == true
                || document.RawData.SectionViews.TryGetValue(viewerId, out var record) != true
                || record.FrontCut is not { Count: >= 2 } cut
                || other.ViewDirection is not { Length: 3 } direction
                || other.ViewCrop is not { } otherCrop || !IsVertical(otherCrop)
                || Math.Abs(direction[2]) > 1e-6)
                continue;

            // A section hides in views coarser than its own limit, the way a plan hides it.
            if (record.CoarserScale > 0 && 1.0 / scale < record.CoarserScale - 1e-9) continue;

            double across = double.PositiveInfinity, acrossMax = double.NegativeInfinity;
            double near = double.PositiveInfinity, far = double.NegativeInfinity;
            foreach (var point in cut)
            {
                double dx = point[0] - crop.OriginX, dy = point[1] - crop.OriginY;
                double u = dx * crop.Right[0] + dy * crop.Right[1];
                double depth = dx * crop.Look[0] + dy * crop.Look[1];
                across = Math.Min(across, u);
                acrossMax = Math.Max(acrossMax, u);
                near = Math.Min(near, depth);
                far = Math.Max(far, depth);
            }
            // A jogged trace has no single place across the view.
            if (acrossMax - across > 1e-3 || across < left || acrossMax > right || near > 0 || far < 0)
                continue;
            double otherBottom = otherCrop.OriginZ + Math.Min(otherCrop.Y0, otherCrop.Y1);
            double otherTop = otherCrop.OriginZ + Math.Max(otherCrop.Y0, otherCrop.Y1);
            if (otherTop < viewBottom || otherBottom > viewTop) continue;

            double top = Math.Min(viewTop + overshoot, otherTop), bottom = Math.Max(viewBottom - overshoot, otherBottom);
            double x = originX + (cut[0][0] * crop.Right[0] + cut[0][1] * crop.Right[1]) * FeetToMillimetres / scale
                - minX / scale;
            double side = direction[0] * crop.Right[0] + direction[1] * crop.Right[1];
            if (!(top > bottom) || Math.Abs(Math.Abs(side) - 1) > 1e-6) continue;
            double ToY(double z) => originY + (z * FeetToMillimetres - minY) / scale;
            PlanPrinter.DrawFilledSectionMark(page, document, other.Id, [(x, ToY(top)), (x, ToY(bottom))],
                0, -1, Math.Sign(side), 0, pen);
        }
    }

    /// <summary>True when the view stands upright: its up axis is the vertical and it looks along the horizontal.</summary>
    private static bool IsVertical(ViewCropFrame crop) =>
        crop.Up.Length == 3 && crop.Look.Length == 3 && crop.Right.Length == 3
        && Math.Abs(crop.Up[0]) < 1e-6 && Math.Abs(crop.Up[1]) < 1e-6 && crop.Up[2] > 1 - 1e-6
        && Math.Abs(crop.Look[2]) < 1e-6 && Math.Abs(crop.Right[2]) < 1e-6;
}
