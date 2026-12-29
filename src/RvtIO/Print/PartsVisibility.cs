using System.Runtime.CompilerServices;
using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

/// <summary>The Parts Visibility of a view: whether it draws the parts an element was divided into, the element
/// itself, or both. Revit hides the divided element where a view shows parts only, and the parts where it shows the
/// original only.</summary>
internal static class PartsVisibility
{
    internal const int ShowPartsOnly = 0;
    internal const int ShowOriginalOnly = 1;
    internal const int ShowPartsAndOriginal = 2;

    private sealed record Division(HashSet<int> Divided, bool PartsDrawable);

    private static readonly ConditionalWeakTable<RvtDocument, Division> Divisions = new();

    /// <summary>The saved Parts Visibility of a view; a view that saves none shows the original.</summary>
    internal static int Mode(Element view) =>
        view.LookupParameter(BuiltInParameter.VIEW_PARTS_VISIBILITY)?.Value
            is int mode and (ShowPartsOnly or ShowOriginalOnly or ShowPartsAndOriginal) ? mode : ShowOriginalOnly;

    /// <summary>What a view draws: a view that shows parts only but hides the Parts category draws the originals.</summary>
    internal static int Mode(Element view, IReadOnlySet<int>? hiddenCategories)
    {
        int mode = Mode(view);
        return mode == ShowPartsOnly && hiddenCategories?.Contains((int)BuiltInCategory.OST_Parts) == true
            ? ShowOriginalOnly : mode;
    }

    /// <summary>Whether a view in the given mode leaves the element out because of its parts.</summary>
    internal static bool Hides(RvtDocument document, int mode, Element element)
    {
        var division = Divisions.GetValue(document, Divide);
        // The reader does not recover the geometry of parts in every release. Where a part has none, a view of parts
        // keeps the original elements and leaves the parts out, so that neither vanishes nor lies over the other.
        if (mode == ShowPartsOnly && !division.PartsDrawable) mode = ShowOriginalOnly;
        if (element.CategoryId == (int)BuiltInCategory.OST_Parts)
            return mode == ShowOriginalOnly || IsExcluded(element) || division.Divided.Contains(element.Id);
        return mode == ShowPartsOnly && division.Divided.Contains(element.Id);
    }

    /// <summary>A part the user excluded is not drawn in any view.</summary>
    internal static bool IsExcluded(Element part) =>
        part.LookupParameter(BuiltInParameter.DPART_EXCLUDED)?.Value is int excluded && excluded != 0;

    /// <summary>The elements that were divided into parts, and the parts that were divided again, as their part makers
    /// name them: Revit draws only the last parts.</summary>
    internal static IReadOnlySet<int> DividedElements(RvtDocument document) =>
        Divisions.GetValue(document, Divide).Divided;

    private static Division Divide(RvtDocument document)
    {
        var divided = new HashSet<int>();
        foreach (var element in document.Elements)
            if (element.PartDividedElementIds is { } ids) divided.UnionWith(ids);
        // a part that was divided again or excluded never prints, so it needs no geometry
        bool drawable = !document.Elements.Any(element => element.CategoryId == (int)BuiltInCategory.OST_Parts
            && !divided.Contains(element.Id) && !IsExcluded(element) && element.Geometry is not { Faces.Count: > 0 });
        return new(divided, drawable);
    }
}
