using RvtIO.BuiltIns;
using RvtIO.Model;
using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Parsing;

internal static class GraphicalColumnScheduleReader
{
    private const string View = "DBViewGraphSchedColumn.";
    private const string Grid = "GridIntPnt.";
    private const string Viewport = "Viewport.";
    private const string Placement = "GCSViewport.";

    internal static string? Key(SchemaClass declaring, SchemaField field)
    {
        bool wanted = declaring.Name switch
        {
            "DBViewGraphSchedColumn" => field.Name is "m_visLevelIds" or "m_hiddenLevelIds" or "m_visGridIntPntArr"
                or "m_columnsPerRow" or "m_groupSimilar" or "m_groupInfoArr" or "m_widthScale"
                or "m_heightAbove" or "m_heightBelow" or "m_heightBetween" or "m_meshWidth" or "m_sideWidth"
                or "m_title" or "m_titleHeight" or "m_titleHeightLast" or "m_aoAttrs",
            "DBView" => field.Name == "m_scale",
            "Element" => field.Name == "m_pParamValueSetInt",
            "ParamValueInt" => field.Name is "m_paramId" or "m_value",
            "GCSTextInfo" => field.Name == "m_height",
            "LineAndTextAttr" => field.Name is "m_fontId" or "m_bBold" or "m_bItalic",
            "GridIntPnt" => field.Name is "m_grid0Id" or "m_grid1Id" or "m_offset0" or "m_offset1" or "m_columnIdArr",
            "GCSViewport" => field.Name is "m_rowsFrom" or "m_rowsThru",
            "Viewport" => field.Name is "m_offset" or "m_dbViewId" or "m_labelOrigin" or "m_labelLength"
                or "m_viewportOrientation",
            _ => false,
        };
        return wanted ? AllItemsKeyPrefix + declaring.Name + "." + field.Name : null;
    }

    internal static GraphicalColumnSchedule? ReadView(Walk walk)
    {
        if (!walk.Exact) return null;
        var fields = walk.Captures;
        var root = fields.Where(field => field.QueueIndex == -1).ToArray();
        var levels = Ids(root, View + "m_visLevelIds");
        var hidden = Ids(root, View + "m_hiddenLevelIds");
        var positions = ReadPositions(root);
        var text = Reals(root, "GCSTextInfo.m_height");
        var widths = Reals(root, View + "m_widthScale@");
        var stylePointers = fields.Where(field => field.AtRoot && field.Kind == CaptureKind.PointerClass
            && field.Key.StartsWith(AllItemsKeyPrefix + View + "m_aoAttrs@", StringComparison.Ordinal)).ToArray();
        if (levels is not { Length: > 0 } || hidden == null || positions is not { Length: > 0 }
            || Integer(root, View + "m_columnsPerRow") is not (> 0 and <= int.MaxValue and long columns)
            || Integer(root, View + "m_groupSimilar") != 0 || Integer(root, View + "m_groupInfoArr#") != 0
            || widths.Length != 3 || widths.Any(value => value != 1)
            || Real(root, "DBView.m_scale") is not (>= 1d / int.MaxValue and <= 1 and double scale)
            || Real(root, View + "m_meshWidth") is not (> 0 and double meshWidth)
            || Real(root, View + "m_sideWidth") is not (> 0 and double sideWidth)
            || Real(root, View + "m_heightAbove") is not (>= 0 and double above)
            || Real(root, View + "m_heightBelow") is not (> 0 and double below)
            || Real(root, View + "m_heightBetween") is not (>= 0 and double between)
            || Real(root, View + "m_titleHeight") is not (>= 0 and double titleHeight)
            || Real(root, View + "m_titleHeightLast") is not (>= 0 and double titleHeightLast)
            || text.Length != 3 || text.Any(value => !double.IsFinite(value) || value <= 0)
            || stylePointers.Length != 3) return null;

        GraphicalColumnSchedule.TextStyle Style(int textIndex, int pointerIndex)
        {
            int queueIndex = stylePointers[pointerIndex].QueuePosition;
            var style = fields.Where(field => field.QueueIndex == queueIndex);
            int fontId = Integer(style, "LineAndTextAttr.m_fontId") is > 0 and <= int.MaxValue and long id ? (int)id : 0;
            return new(text[textIndex], Integer(style, "LineAndTextAttr.m_bBold") == 1, fontId,
                Integer(style, "LineAndTextAttr.m_bItalic") == 1);
        }

        bool flatColors = walk.RootPointers?.TryGetValue("DBView.m_pViewDisplayMgr", out int manager) == true
            && fields.Any(field => field.QueueIndex == manager && field is { Key: "ViewDisplayModel.m_surfaces", Integer: 7 });
        return new(levels, hidden.ToHashSet(), positions, (int)columns, scale, meshWidth, sideWidth,
            above, below, between, titleHeight, titleHeightLast, flatColors, Find(root, View + "m_title")?.Text ?? "",
            Style(0, 1), Style(1, 2), Style(2, 0)) { DetailLevel = DetailLevel(walk) };
    }

    /// <summary>The Detail Level of the view (1 coarse, 2 medium, 3 fine), one of the integer parameters its record
    /// stores; 0 when the record has none.</summary>
    private static int DetailLevel(Walk walk)
    {
        if (walk.RootPointers?.TryGetValue(AllItemsKeyPrefix + "Element.m_pParamValueSetInt", out int set) != true) return 0;
        var parameters = walk.Captures.Where(field => field.QueueIndex == set).ToArray();
        int at = Array.FindIndex(parameters, field => field.Key == AllItemsKeyPrefix + "ParamValueInt.m_paramId"
            && field.Integer == (long)BuiltInParameter.VIEW_DETAIL_LEVEL);
        return at >= 0 && at + 1 < parameters.Length && parameters[at + 1] is { Integer: >= 1 and <= 3 } value
            && value.Key == AllItemsKeyPrefix + "ParamValueInt.m_value" ? (int)value.Integer : 0;
    }

    internal static GraphicalColumnPlacement? ReadPlacement(Walk walk)
    {
        if (!walk.Exact) return null;
        var root = walk.Captures.Where(field => field.AtRoot).ToArray();
        var offset = Reals(root, Viewport + "m_offset@");
        var label = Reals(root, Viewport + "m_labelOrigin@");
        if (Integer(root, Viewport + "m_dbViewId") is not (> 0 and <= int.MaxValue and long viewId)
            || Integer(root, Viewport + "m_viewportOrientation") != 0
            || Integer(root, Placement + "m_rowsFrom") is not (> 0 and <= int.MaxValue and long first)
            || Integer(root, Placement + "m_rowsThru") is not (> 0 and <= int.MaxValue and long last) || last < first
            || offset.Length != 3 || offset.Any(value => !double.IsFinite(value))) return null;

        return new((int)viewId, offset, (int)first, (int)last,
            label.Length == 3 && label.All(double.IsFinite) ? label : null, Real(root, Viewport + "m_labelLength"));
    }

    private static GraphicalColumnSchedule.Position[]? ReadPositions(Capture[] root)
    {
        var fields = root.Where(field => field.Key.StartsWith(AllItemsKeyPrefix + Grid, StringComparison.Ordinal)).ToArray();
        var positions = new List<GraphicalColumnSchedule.Position>();
        int start = 0;
        while (start < fields.Length)
        {
            if (fields[start].Key != AllItemsKeyPrefix + Grid + "m_offset0") return null;
            int end = Array.FindIndex(fields, start + 1, field => field.Key == AllItemsKeyPrefix + Grid + "m_offset0");
            if (end < 0) end = fields.Length;
            var position = new ArraySegment<Capture>(fields, start, end - start);
            var ids = Ids(position, Grid + "m_columnIdArr");
            if (ids is not { Length: > 0 }
                || Integer(position, Grid + "m_grid0Id") is not (>= -1 and <= int.MaxValue and long grid0)
                || Integer(position, Grid + "m_grid1Id") is not (>= -1 and <= int.MaxValue and long grid1)
                || Real(position, Grid + "m_offset0") is not double offset0
                || Real(position, Grid + "m_offset1") is not double offset1) return null;
            positions.Add(new((int)grid0, (int)grid1, offset0, offset1, ids));
            start = end;
        }
        return positions.Count == Integer(root, View + "m_visGridIntPntArr#") ? positions.ToArray() : null;
    }

    private static int[]? Ids(IEnumerable<Capture> fields, string key)
    {
        var ids = fields.Where(field => field.Kind == CaptureKind.Integer
            && field.Key.StartsWith(AllItemsKeyPrefix + key + "@", StringComparison.Ordinal)).ToArray();
        if (Integer(fields, key + "#") != ids.Length) return null;
        for (int i = 0; i < ids.Length; i++)
            if (ids[i].Key != AllItemsKeyPrefix + key + "@" + i || ids[i].Integer is <= 0 or > int.MaxValue) return null;
        return ids.Select(field => (int)field.Integer).ToArray();
    }

    private static Capture? Find(IEnumerable<Capture> fields, string key) =>
        fields.Where(field => field.Key == AllItemsKeyPrefix + key).Select(field => (Capture?)field).FirstOrDefault();

    private static long? Integer(IEnumerable<Capture> fields, string key) =>
        Find(fields, key) is { Kind: CaptureKind.Integer } field ? field.Integer : null;

    private static double? Real(IEnumerable<Capture> fields, string key) =>
        Find(fields, key) is { Kind: CaptureKind.Real } field && double.IsFinite(field.Real) ? field.Real : null;

    private static double[] Reals(IEnumerable<Capture> fields, string key) =>
        fields.Where(field => field.Kind == CaptureKind.Real
            && (key.EndsWith('@') ? field.Key.StartsWith(AllItemsKeyPrefix + key, StringComparison.Ordinal)
                : field.Key == AllItemsKeyPrefix + key)).Select(field => field.Real).ToArray();
}
