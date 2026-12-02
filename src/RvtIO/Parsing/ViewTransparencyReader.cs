using RvtIO.Model;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Parsing;

internal static class ViewTransparencyReader
{
    private const string Pair = "std::pair< ElementId, int >";
    private const string PatternPair = "std::pair< ElementId, ElementId >";
    private const string ColorPair = "std::pair< ElementId, unsigned long >";
    private const string Settings = AllItemsKeyPrefix + "AdHocOverrides.m_oaSettings";

    internal static string? Key(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("AdHocOverrides", "m_oaSettings") => Settings,
        ("DBView", "m_oAdHocOverrides" or "m_oGraphicOverrides")
        or ("AdHocOverrides", "m_elementMap")
        or ("GraphicOverrides", "m_surfacesTransparency" or "m_detailLevels"
            or "m_fillPatternsProj" or "m_fillPatternsCut" or "m_fillColorsProj" or "m_fillColorsCut" or "m_fillHiddenProj")
        or ("AdHocGraphicSettings", "m_pOverrideGraphicSettings")
        or ("OverrideGraphicSettings", "m_oSurfacesTransparency")
        or ("GSurfacesTransparencyOverrider", "m_transparency")
        or (Pair or PatternPair or ColorPair, "first" or "second") => declaring.Name + "." + field.Name,
        _ => null,
    };

    internal static ViewModelDisplay Apply(WideBlockWalker walker, Walk walk, ViewModelDisplay display)
    {
        if (!walk.Exact) return display;
        IReadOnlyDictionary<int, int>? categories = null, elements = null;
        IReadOnlyDictionary<int, (int PatternId, int Color)>? projectionFills = null;
        if (Root("m_oGraphicOverrides", "GraphicOverrides") is int graphic)
        {
            if (Pairs(walk, graphic, "GraphicOverrides.m_surfacesTransparency", "GraphicOverrides.m_detailLevels")
                is { Count: > 0 } categoryMap)
                categories = categoryMap.Where(pair => pair.Key < 0 && pair.Value is > 0 and <= 100)
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
            if (display.Surfaces == 4 && display.ShowSurfacePatterns
                && walk.Captures.Any(c => c.QueueIndex == graphic && c is { Key: "GraphicOverrides.m_fillHiddenProj#", Integer: 0 })
                && Pairs(walk, graphic, "GraphicOverrides.m_fillPatternsProj", "GraphicOverrides.m_fillPatternsCut", PatternPair) is { Count: > 0 } patterns
                && Pairs(walk, graphic, "GraphicOverrides.m_fillColorsProj", "GraphicOverrides.m_fillColorsCut", ColorPair) is { Count: > 0 } colors)
            {
                projectionFills = patterns.Where(pair => pair.Value > 0 && colors.TryGetValue(pair.Key, out int rgb)
                    && rgb is >= 0 and <= 0xffffff).ToDictionary(pair => pair.Key, pair => (pair.Value, colors[pair.Key]));
            }
        }

        if (Root("m_oAdHocOverrides", "AdHocOverrides") is int adHoc
            && Pairs(walk, adHoc, "AdHocOverrides.m_elementMap", Settings) is { Count: > 0 } slots)
        {
            var values = new Dictionary<int, int>();
            var bySlot = new Dictionary<int, int?>();
            foreach (var (element, slot) in slots)
            {
                if (element <= 0 || slot < 0) continue;
                if (!bySlot.TryGetValue(slot, out int? percent))
                    bySlot[slot] = percent = TransparencyOfSlot(adHoc, slot);
                if (percent is int value) values.Add(element, value);
            }
            if (values.Count > 0) elements = values;
        }
        return display with
        {
            CategoryTransparency = categories,
            ElementTransparency = elements,
            CategoryProjectionFills = projectionFills,
        };

        int? Root(string field, string expected) => walk.RootPointers?.TryGetValue("DBView." + field, out int index) == true
            && walker.Class(walk.Queue[index])?.Name == expected ? index : null;

        int? Child(int parent, string key, string expectedClass)
        {
            var pointer = walk.Captures.FirstOrDefault(c => c.QueueIndex == parent && c.Key == key
                && c.Kind == CaptureKind.PointerClass && c.Integer > 0);
            return pointer.Key != null && pointer.QueuePosition >= walk.QueueCountAtStart[parent]
                && pointer.QueuePosition < walk.QueueEnd[parent]
                && walker.Class(walk.Queue[pointer.QueuePosition])?.Name == expectedClass ? pointer.QueuePosition : null;
        }

        int? TransparencyOfSlot(int parent, int slot)
        {
            if (Child(parent, Settings + "@" + slot, "AdHocGraphicSettings") is not int setting
                || Child(setting, "AdHocGraphicSettings.m_pOverrideGraphicSettings", "OverrideGraphicSettings") is not int graphic
                || Child(graphic, "OverrideGraphicSettings.m_oSurfacesTransparency", "GSurfacesTransparencyOverrider") is not int transparency)
                return null;
            var percent = walk.Captures.FirstOrDefault(c => c.QueueIndex == transparency
                && c.Key == "GSurfacesTransparencyOverrider.m_transparency" && c.Kind == CaptureKind.Integer).Integer;
            return percent is > 0 and <= 100 ? (int)percent : null;
        }
    }

    private static Dictionary<int, int>? Pairs(Walk walk, int owner, string array, string nextArray, string pairClass = Pair)
    {
        var start = walk.Captures.FirstOrDefault(c => c.QueueIndex == owner && c.Key == array + "#");
        var end = walk.Captures.FirstOrDefault(c => c.QueueIndex == owner && c.Key == nextArray + "#");
        if (start.Key == null || end.Key == null || end.ValueOffset <= start.ValueOffset) return null;
        var pairs = walk.Captures.Where(c => c.QueueIndex == owner && c.DeclaringClass == pairClass
            && c.Kind == CaptureKind.Integer && c.ValueOffset > start.ValueOffset && c.ValueOffset < end.ValueOffset).ToArray();
        if (pairs.Length != 2 * start.Integer) return null;
        var map = new Dictionary<int, int>();
        for (int i = 0; i < pairs.Length; i += 2)
        {
            if (pairs[i] is not { Field: "first", Integer: >= int.MinValue and <= int.MaxValue and long key }
                || pairs[i + 1] is not { Field: "second", Integer: >= int.MinValue and <= int.MaxValue and long value }
                || !map.TryAdd((int)key, (int)value)) return null;
        }
        return map;
    }
}
