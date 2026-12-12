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

    // A part lies inside the element it was divided from; the margin absorbs the rounding of the saved boxes.
    private const double ContainmentTolerance = 0.01;

    // Parts split an element without overlap; a little is lost where the division cuts a gap between them.
    private const double FilledFraction = 0.9;

    private static readonly ConditionalWeakTable<RvtDocument, HashSet<int>> DividedCache = new();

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
        if (element.CategoryId == (int)BuiltInCategory.OST_Parts)
            return mode == ShowOriginalOnly || IsExcluded(element) || DividedElements(document).Contains(element.Id);
        return mode == ShowPartsOnly && DividedElements(document).Contains(element.Id);
    }

    /// <summary>A part the user excluded is not drawn in any view.</summary>
    internal static bool IsExcluded(Element part) =>
        part.LookupParameter(BuiltInParameter.DPART_EXCLUDED)?.Value is int excluded && excluded != 0;

    /// <summary>The elements that were divided into parts, and the parts that were divided again: Revit draws only the
    /// last parts. The file links a part to what it divides through the part maker, which the reader does not keep, so
    /// an element or a part counts as divided when the smaller parts of its category and type that lie inside its box
    /// fill most of its volume.</summary>
    internal static IReadOnlySet<int> DividedElements(RvtDocument document) =>
        DividedCache.GetValue(document, FindDividedElements);

    private static HashSet<int> FindDividedElements(RvtDocument document)
    {
        var divided = new HashSet<int>();
        var parts = new List<(int Id, int Category, string Type, double[] Box, double Volume)>();
        foreach (var element in document.Elements)
            if (element.CategoryId == (int)BuiltInCategory.OST_Parts
                && element.LookupParameter(BuiltInParameter.DPART_ORIGINAL_CATEGORY_ID)?.Value is int category
                && element.LookupParameter(BuiltInParameter.DPART_ORIGINAL_TYPE)?.Value is string { Length: > 0 } type
                && element.BoundingBox is { Length: 6 } box && SolidVolume(element) is > 0 and double volume)
                parts.Add((element.Id, category, type, box, volume));
        if (parts.Count == 0) return divided;
        bool Filled(int id, int category, string type, double[] box, double volume)
        {
            double inside = 0;
            foreach (var part in parts)
                if (part.Id != id && part.Category == category && part.Type == type
                    && part.Volume < volume * (1 - 1e-6) && Contains(box, part.Box))
                    inside += part.Volume;
            return inside >= volume * FilledFraction;
        }
        foreach (var part in parts)
            if (Filled(part.Id, part.Category, part.Type, part.Box, part.Volume)) divided.Add(part.Id);
        var categories = parts.Select(part => part.Category).ToHashSet();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId is not int category || !categories.Contains(category)
                || element.BoundingBox is not { Length: 6 } box) continue;
            double volume = SolidVolume(element);
            if (volume > 0 && TypeName(document, element) is { } type && Filled(element.Id, category, type, box, volume))
                divided.Add(element.Id);
        }
        return divided;
    }

    /// <summary>The volume enclosed by the planar faces of an element, or 0 when it has none.</summary>
    internal static double SolidVolume(Element element)
    {
        if (element.Geometry is not { Faces.Count: > 0 } geometry) return 0;
        double sum = 0;
        foreach (var face in geometry.Faces)
        {
            if (face.Retired || face.OuterVertices is not { Count: >= 3 } outer || face.Normal is not { Length: 3 } normal) continue;
            double area = LoopArea(outer, normal);
            foreach (var hole in face.InnerVertices ?? []) area -= LoopArea(hole, normal);
            sum += (normal[0] * outer[0][0] + normal[1] * outer[0][1] + normal[2] * outer[0][2]) * area;
        }
        return Math.Abs(sum) / 3;
    }

    private static double LoopArea(List<double[]> loop, double[] normal)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            var a = loop[i];
            var b = loop[(i + 1) % loop.Count];
            x += a[1] * b[2] - a[2] * b[1];
            y += a[2] * b[0] - a[0] * b[2];
            z += a[0] * b[1] - a[1] * b[0];
        }
        return Math.Abs(x * normal[0] + y * normal[1] + z * normal[2]) / 2;
    }

    private static string? TypeName(RvtDocument document, Element element) =>
        element.TypeId is > 0 and int typeId && document.GetElement(typeId)?.Name is { Length: > 0 } typeName
            ? typeName : element.Name;

    private static bool Contains(double[] outer, double[] inner)
    {
        for (int axis = 0; axis < 3; axis++)
            if (inner[axis] < outer[axis] - ContainmentTolerance || inner[axis + 3] > outer[axis + 3] + ContainmentTolerance)
                return false;
        return true;
    }
}
