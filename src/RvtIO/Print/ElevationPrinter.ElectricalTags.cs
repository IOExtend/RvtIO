using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal static void DrawElectricalEquipmentTags(PdfPage page, RvtDocument document, Element view,
        ViewCropFrame crop, double scale, double originX, double originY, double minX, double minY)
    {
        const int tagCategory = (int)BuiltInCategory.OST_ElectricalEquipmentTags;
        const int equipmentCategory = (int)BuiltInCategory.OST_ElectricalEquipment;
        if (page.Owner.Font is not { } font
            || document.RawData.ElectricalEquipmentTags?.GetValueOrDefault(view.Id) is not { Count: > 0 } tags
            || document.RawData.PlanOpeningTagStyles is not { Count: > 0 } styles
            || document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id) is { } hiddenCategories
                && (hiddenCategories.Contains(tagCategory) || hiddenCategories.Contains(equipmentCategory)))
            return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        double ToX(double x) => originX + (x - minX) / scale;
        double ToY(double y) => originY + (y - minY) / scale;
        bool? clipped = null;
        foreach (var tag in tags)
        {
            if (hidden?.Contains(tag.ElementId) == true || !styles.TryGetValue(tag.SymbolId, out var style)
                || document.GetElement(tag.ElementId) is not { CategoryId: equipmentCategory } equipment
                || equipment.LookupParameter(BuiltInParameter.RBS_ELEC_PANEL_NAME)?.Value
                    is not string { Length: > 0 } value)
                continue;

            clipped ??= SheetComposer.BeginViewportAnnotationClip(page, view, crop, ToX, ToY);
            var head = new[] { tag.X, tag.Y, tag.Z };
            double x = ToX(Project(head, crop.Right)), y = ToY(Project(head, crop.Up));
            var label = style.Label;
            var (labelX, _, baseline, size, alignment) = PlanPrinter.AnnotationLabelLayout(font, label, style.FontPoints, x, y);
            // A vertically centred panel label aligns the capitals with the head, independent of its wrapping box.
            if ((label.Flags & 0xe00) == 0x400
                && document.RawData.TitleBlockCapHeightsFeet?.GetValueOrDefault(label.AttrId) is > 0 and double capHeight)
                baseline = y + (label.Oy - capHeight / 2) * FeetToMillimetres;
            page.DrawText(label.Prefix + value + label.Suffix, labelX, baseline, size, alignment);
        }
        if (clipped == true) page.EndClip();
    }
}
