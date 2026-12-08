using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    /// <summary>One inch of paper in millimetres: a section mark in a section view stands this far past the crop.</summary>
    private const double SectionViewMarkOvershootMillimetres = 25.4;

    /// <summary>The angle tolerance of the reference, a tenth of a degree: a section that far from square to a view
    /// still marks it.</summary>
    private const double SectionViewMarkSkew = Math.PI / 1800;

    /// <summary>Draws the marks of the other sections that cross a vertical view: a straight section whose plane is
    /// square to the view direction, whose width crosses the line the view is cut along, in a view no coarser than
    /// the section allows and at heights the view covers. It shows as a filled head and tail line over the heights of
    /// the other section, ending one inch of paper outside the view where that section runs past its edge, or where
    /// the view moved the end. The head is at the top and looks the way the other section looks.</summary>
    internal static void DrawSectionViewMarks(PdfPage page, RvtDocument document, Element view, ViewCropFrame crop,
        double scale, double originX, double originY, double minX, double minY)
    {
        if (page.Owner.Font == null || !(scale > 0) || document.RawData.SectionViews == null
            || !IsVertical(crop)
            || document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id)
                ?.Contains((int)BuiltInCategory.OST_Sections) == true) return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var savedEnds = document.RawData.SectionViewEnds?.GetValueOrDefault(view.Id);
        double pen = PenWidths.TryGetAnnotationWidth(document, (int)BuiltInCategory.OST_Sections, out double width)
            ? width : 0.1;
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
                || other.ViewCrop is not { } otherCrop || !IsVertical(otherCrop)
                || (other.ViewDirection ?? otherCrop.Look) is not { Length: 3 } direction
                || Math.Abs(direction[2]) > 1e-6)
                continue;

            // A callout of another section marks that view only, as for a plan.
            if (record.ParentViewId > 0 && document.GetElement(record.ParentViewId)?.RootClassName
                    is "DBViewSection" or "DBViewElevation")
                continue;

            // A section hides in views coarser than its own limit, the way a plan hides it.
            if (record.CoarserScale > 0 && 1.0 / scale < record.CoarserScale - 1e-9) continue;

            (double Across, double Depth) Place(double x, double y) =>
                ((x - crop.OriginX) * crop.Right[0] + (y - crop.OriginY) * crop.Right[1],
                    (x - crop.OriginX) * crop.Look[0] + (y - crop.OriginY) * crop.Look[1]);
            var first = Place(cut[0][0], cut[0][1]);
            var last = Place(cut[^1][0], cut[^1][1]);
            if (!(Math.Abs(last.Depth - first.Depth) > 1e-9)) continue;
            double slope = (last.Across - first.Across) / (last.Depth - first.Depth);
            // A jogged trace has no single place across the view.
            if (Math.Abs(slope) > Math.Tan(SectionViewMarkSkew)
                || cut.Any(point => Place(point[0], point[1]) is var p
                    && Math.Abs(p.Across - first.Across - slope * (p.Depth - first.Depth)) > 1e-3))
                continue;
            // The mark stands where the section meets the plane of this view.
            double across = first.Across - slope * first.Depth;
            // The section reaches the view with its saved cut, or else with the width of its crop.
            double Edge(double u) => Place(otherCrop.OriginX + u * otherCrop.Right[0],
                otherCrop.OriginY + u * otherCrop.Right[1]).Depth;
            static bool Crosses(double from, double to) => Math.Min(from, to) <= 0 && Math.Max(from, to) >= 0;
            if (across < left || across > right || !(Crosses(first.Depth, last.Depth)
                    || otherCrop.Active && Crosses(Edge(otherCrop.X0), Edge(otherCrop.X1)))) continue;
            double otherBottom = otherCrop.OriginZ + Math.Min(otherCrop.Y0, otherCrop.Y1);
            double otherTop = otherCrop.OriginZ + Math.Max(otherCrop.Y0, otherCrop.Y1);
            if (otherTop < viewBottom || otherBottom > viewTop) continue;

            // A section that runs past an edge of the view ends one inch of paper outside it.
            double top = otherTop > viewTop ? viewTop + overshoot : otherTop;
            double bottom = otherBottom < viewBottom ? viewBottom - overshoot : otherBottom;
            // An end moved in this view stays there: feet down from the point of the section's saved cut.
            if (crop.Active && savedEnds?.TryGetValue(viewerId, out var saved) == true)
            {
                if (saved.Head != 0) top = cut[0][2] - saved.Head;
                if (saved.Tail != 0) bottom = cut[0][2] - saved.Tail;
            }
            double x = originX + (across + crop.OriginX * crop.Right[0] + crop.OriginY * crop.Right[1])
                * FeetToMillimetres / scale - minX / scale;
            double side = direction[0] * crop.Right[0] + direction[1] * crop.Right[1];
            if (!(top > bottom) || !(Math.Abs(side) > Math.Cos(SectionViewMarkSkew))) continue;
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
