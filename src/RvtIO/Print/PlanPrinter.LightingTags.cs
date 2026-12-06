using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal static void DrawPlanLightingTags(PdfPage page, RvtDocument document, int view,
        Func<double, double> toX, Func<double, double> toY)
    {
        const int tagsCategory = (int)BuiltInCategory.OST_LightingFixtureTags;
        const int fixtureCategory = (int)BuiltInCategory.OST_LightingFixtures;
        if (page.Owner.Font == null || document.RawData.PlanLightingTags?.GetValueOrDefault(view) is not { Count: > 0 } tags
            || document.RawData.PlanOpeningTagStyles is not { Count: > 0 } styles
            || document.RawData.ViewHiddenCategories?.GetValueOrDefault(view) is { } hiddenCategories
                && (hiddenCategories.Contains(tagsCategory) || hiddenCategories.Contains(fixtureCategory)))
            return;

        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view);
        double pen = PlanAnnotationWidth(document, tagsCategory, 0.1);
        foreach (var tag in tags)
        {
            if (hidden?.Contains(tag.ElementId) == true || !styles.TryGetValue(tag.SymbolId, out var style)
                || document.GetElement(tag.ElementId) is not { CategoryId: fixtureCategory, TypeId: > 0 } fixture
                || document.GetElement(fixture.TypeId)?.LookupParameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)?.Value
                    is not string { Length: > 0 } mark)
                continue;

            DrawTagSymbol(page, document, style, mark, toX(tag.X * FeetToMillimetres), toY(tag.Y * FeetToMillimetres), pen);
        }
    }
}
