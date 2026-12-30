using System.Runtime.InteropServices;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    // The ids of the elements that pass, in list order. A loop: Select and ToHashSet over the ids run interpreted in the
    // browser build.
    private static HashSet<int> IdsOf(List<Element> elements, Func<Element, bool> predicate)
    {
        var ids = new HashSet<int>();
        foreach (var element in CollectionsMarshal.AsSpan(elements))
            if (predicate(element)) ids.Add(element.Id);
        return ids;
    }

    private static void ReadFamilyAnnotations(RevitFileInfo info, ParsingState state,
        IReadOnlyList<PartitionFraming.Framed?> frames)
    {
        var tags = new Dictionary<int, List<RevitFileInfo.PlanRoomTag>>();
        var openings = new Dictionary<int, List<RevitFileInfo.PlanOpeningTag>>();
        var openingSymbols = new HashSet<int>();
        var lightingTags = new Dictionary<int, List<RevitFileInfo.PlanLightingTag>>();
        var lightingSymbols = new HashSet<int>();
        var lightingTagIds = IdsOf(info.Elements, e => e.CategoryId == (int)BuiltInCategory.OST_LightingFixtureTags);
        var wireTags = new Dictionary<int, List<RevitFileInfo.PlanWireTag>>();
        var wireSymbols = new HashSet<int>();
        var wireTagIds = IdsOf(info.Elements, e => e.CategoryId == (int)BuiltInCategory.OST_WireTags);
        var equipmentTags = new Dictionary<int, List<RevitFileInfo.ElectricalEquipmentTag>>();
        var equipmentSymbols = new HashSet<int>();
        var equipmentTagIds = IdsOf(info.Elements, e => e.CategoryId == (int)BuiltInCategory.OST_ElectricalEquipmentTags);
        var structuralTags = new Dictionary<int, List<RevitFileInfo.StructuralSectionTag>>();
        var structuralSymbols = new HashSet<int>();
        var keynotes = new Dictionary<int, List<RevitFileInfo.SectionKeynote>>();
        var keynoteSymbols = new HashSet<int>();
        var keynoteIds = info.Elements.Where(e => e.CategoryId == (int)BuiltInCategory.OST_KeynoteTags
            && e.RootClassName == "KeynoteTag").ToDictionary(e => e.Id);
        var structuralTagCategories = info.Elements.Where(e => e.CategoryId is
            (int)BuiltInCategory.OST_StructuralColumnTags or (int)BuiltInCategory.OST_StructuralFramingTags
            or (int)BuiltInCategory.OST_StructuralFoundationTags).ToDictionary(e => e.Id, e => e.CategoryId!.Value);
        var sections = IdsOf(info.Elements, e => e.RootClassName == "DBViewSection");
        var plantingTags = new Dictionary<int, List<RevitFileInfo.SitePlantingTag>>();
        var plantingSymbols = new HashSet<int>();
        var propertyTags = new Dictionary<int, List<RevitFileInfo.PlanOpeningTag>>();
        var propertySymbols = new HashSet<int>();
        var columnTags = new Dictionary<int, List<GraphicalColumnTag>>();
        var columnSymbols = new HashSet<int>();
        var propertyTargets = IdsOf(info.Elements, element => element.SitePropertyCurve is { Count: >= 2 });
        var plantingTargets = IdsOf(info.Elements, e => e.CategoryId == (int)BuiltInCategory.OST_Planting);
        var openingTargets = IdsOf(info.Elements, element =>
                element.CategoryId is (int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Windows);
        var wallTargets = IdsOf(info.Elements, element => element.CategoryId == (int)BuiltInCategory.OST_Walls);
        var wallTagIds = IdsOf(info.Elements, e => e.CategoryId == (int)BuiltInCategory.OST_WallTags);
        var symbols = new HashSet<int>();
        var viewportTitles = new Dictionary<int, RevitFileInfo.ViewportTitle>();
        var titleSymbols = new HashSet<int>();
        foreach (var (id, native) in state.NativeParams.Having(NativeParameterStore.Features.PlanTag))
        {
            var fields = native.Fields;
            if (fields.GetValueOrDefault("m_id") != (int)id) continue;
            if (fields.GetValueOrDefault("1990:m_attrId") is > 0 and int attributesId
                && state.NativeParams.TryGetValue((uint)attributesId, out var attributes)
                && attributes.Fields.GetValueOrDefault("m_id") == attributesId
                && attributes.Fields.TryGetValue("4124:m_showLabel", out int showLabel)
                && showLabel is 0 or 1
                && attributes.Fields.TryGetValue("4124:m_showExtensionLine", out int showLine)
                && showLine is 0 or 1)
            {
                int titleSymbol = attributes.Fields.GetValueOrDefault("4124:m_familyTagId");
                string? customScale = null;
                if (fields.GetValueOrDefault("1990:m_dbViewId") is > 0 and int titleView
                    && state.NativeParams.TryGetValue((uint)titleView, out var viewParams)
                    && viewParams.Fields.GetValueOrDefault("108:m_bCustomScaleName") == 1)
                    customScale = viewParams.StringFields.GetValueOrDefault("108:m_strCustomScaleName");
                // shortcut: use the fallback for rotated titles until their family transform is verified.
                bool horizontal = fields.GetValueOrDefault("1990:m_viewportOrientation", -1) == 0;
                viewportTitles.Add((int)id, new(horizontal ? titleSymbol : 0, showLabel == 1, showLine == 1, customScale));
                if (horizontal && showLabel == 1 && titleSymbol > 0) titleSymbols.Add(titleSymbol);
            }
            var values = native.DoubleFields;
            int view = fields.GetValueOrDefault("m_ownerDBViewId");
            var head = Point("3934:m_headLocation");
            if (view <= 0 || head == null
                || values.GetValueOrDefault("3934:m_rotationAngle", double.NaN) != 0
                || ViewPhaseVisibility.Hides(info, view, (int)id)) continue;

            int orientation = fields.GetValueOrDefault("3934:m_orientation", -1);
            if (keynoteIds.TryGetValue((int)id, out var keynote) && keynote.OwnerViewId == view && sections.Contains(view)
                && orientation == 0 && fields.GetValueOrDefault("2277:m_keyValueVaries", -1) == 0
                && fields.GetValueOrDefault("527:m_symbolId") is > 0 and int keynoteSymbol
                && keynote.TypeId == keynoteSymbol && Point3("3934:m_headLocation") is { } keynoteHead)
            {
                double[]? end = null, elbow = null;
                int leader = fields.GetValueOrDefault("527:m_leader", -1);
                if (leader == 1)
                {
                    if (fields.GetValueOrDefault("527:m_leaderEndCondition", -1) != 1
                        || fields.GetValueOrDefault("527:m_tagRelOffsetCondition", -1) != 1
                        || fields.GetValueOrDefault("527:m_isRelPosValid", -1) != 1
                        || fields.GetValueOrDefault("3936:m_needReconcile", -1) != 0
                        || Point3("3936:m_endOffset") is not { } endOffset) continue;
                    end = KeynotePoint(keynoteHead, endOffset);
                    int straight = fields.GetValueOrDefault("3936:m_isStraightLeader", -1);
                    if (straight == 0 && Point3("3936:m_elbowOffset") is { } elbowOffset)
                        elbow = KeynotePoint(keynoteHead, elbowOffset);
                    else if (straight != 1) continue;
                }
                else if (leader != 0) continue;

                if (!keynotes.TryGetValue(view, out var list)) keynotes.Add(view, list = []);
                list.Add(new((int)id, keynoteSymbol, native.StringFields.GetValueOrDefault("2277:m_keyValue") ?? "",
                    native.StringFields.GetValueOrDefault("2277:m_keynoteText") ?? "", keynoteHead, elbow, end));
                keynoteSymbols.Add(keynoteSymbol);
                continue;
            }
            if (structuralTagCategories.TryGetValue((int)id, out int structuralCategory)
                && sections.Contains(view) && orientation is 0 or 1
                && fields.GetValueOrDefault("3934:m_isSpatialElementTag", -1) == 0
                && fields.GetValueOrDefault("527:singleTaggedElement") == 1
                && fields.GetValueOrDefault("3935:linkedElementId") == -1
                && fields.GetValueOrDefault("3935:elementOrLinkId") is > 0 and int structuralTarget
                && fields.GetValueOrDefault("527:m_symbolId") is > 0 and int structuralSymbol
                && Point3("3934:m_headLocation") is { } structuralHead)
            {
                double? offset = null;
                double[]? elbow = null;
                double[]? boxAttachment = null;
                int relativeMode = fields.GetValueOrDefault("527:m_tagRelOffsetCondition", -1);
                if (fields.GetValueOrDefault("527:m_leader", -1) == 1
                    && fields.GetValueOrDefault("527:m_leaderEndCondition", -1) == 0
                    && fields.GetValueOrDefault("527:m_isRelPosValid", -1) == 1
                    && fields.GetValueOrDefault("3936:m_needReconcile", -1) == 0)
                {
                    int straight = fields.GetValueOrDefault("3936:m_isStraightLeader", -1);
                    if (relativeMode == 2)
                    {
                        if (straight == 1 && orientation == 1 && Point3("3934:m_relHeadLocation") is { } relative)
                            offset = relative[1];
                        else if (straight == 0)
                            elbow = Point3("3936:m_elbowOffset");
                    }
                    else if (relativeMode == 1 && orientation == 0 && straight == 0
                        && Point3("3934:m_relHeadLocation") is { } fromBox)
                    {
                        boxAttachment = [structuralHead[0] - fromBox[0], structuralHead[1] - fromBox[1],
                            structuralHead[2] - fromBox[2]];
                        elbow = Point3("3936:m_elbowOffset");
                    }
                }
                if (!structuralTags.TryGetValue(view, out var list)) structuralTags.Add(view, list = []);
                list.Add(new((int)id, structuralTarget, structuralSymbol, structuralCategory, structuralHead,
                    orientation == 1, offset, elbow, boxAttachment));
                structuralSymbols.Add(structuralSymbol);
            }
            if (info.GraphicalColumnSchedules?.ContainsKey(view) == true)
            {
                double z = values.GetValueOrDefault("3934:m_headLocation@2", double.NaN);
                if (orientation is 0 or 1 && double.IsFinite(z)
                    && fields.GetValueOrDefault("3934:m_isSpatialElementTag", -1) == 0
                    && fields.GetValueOrDefault("527:singleTaggedElement") == 1
                    && fields.GetValueOrDefault("3935:linkedElementId") == -1
                    && fields.GetValueOrDefault("527:m_leader", -1) == 0
                    && fields.GetValueOrDefault("3935:elementOrLinkId") is > 0 and int column
                    && fields.GetValueOrDefault("527:m_symbolId") is > 0 and int columnSymbol)
                {
                    if (!columnTags.TryGetValue(view, out var columnTagList)) columnTags.Add(view, columnTagList = []);
                    columnTagList.Add(new(column, columnSymbol, head.Value.X, z, orientation == 1));
                    columnSymbols.Add(columnSymbol);
                }
                continue;
            }
            if (orientation != 0) continue;
            int spatial = fields.GetValueOrDefault("3934:m_isSpatialElementTag", -1);
            if (spatial == 0 && fields.GetValueOrDefault("527:singleTaggedElement") == 1
                && fields.GetValueOrDefault("3935:linkedElementId") == -1)
            {
                int target = fields.GetValueOrDefault("3935:elementOrLinkId");
                int tagSymbol = fields.GetValueOrDefault("527:m_symbolId");
                int leader = fields.GetValueOrDefault("527:m_leader", -1);
                if (tagSymbol > 0 && leader == 0 && openingTargets.Contains(target))
                {
                    if (!openings.TryGetValue(view, out var openingTags)) openings.Add(view, openingTags = new());
                    openingTags.Add(new(target, tagSymbol, head.Value.X, head.Value.Y));
                    openingSymbols.Add(tagSymbol);
                }
                if (tagSymbol > 0 && wallTargets.Contains(target) && wallTagIds.Contains((int)id))
                {
                    double? offset = leader == 1 && fields.GetValueOrDefault("527:m_leaderEndCondition", -1) == 0
                        && fields.GetValueOrDefault("527:m_tagRelOffsetCondition", -1) == 2
                        && fields.GetValueOrDefault("527:m_isRelPosValid", -1) == 1
                        && fields.GetValueOrDefault("3936:m_isStraightLeader", -1) == 1
                        && fields.GetValueOrDefault("3936:m_needReconcile", -1) == 0
                        ? Point("3934:m_relHeadLocation")?.Y : null;
                    if (leader == 0 || offset != null)
                    {
                        if (!openings.TryGetValue(view, out var wallTags)) openings.Add(view, wallTags = new());
                        wallTags.Add(new(target, tagSymbol, head.Value.X, head.Value.Y, offset));
                        openingSymbols.Add(tagSymbol);
                    }
                }
                if (tagSymbol > 0 && leader == 0 && target > 0 && lightingTagIds.Contains((int)id))
                {
                    if (!lightingTags.TryGetValue(view, out var typeTags)) lightingTags.Add(view, typeTags = []);
                    typeTags.Add(new(target, tagSymbol, head.Value.X, head.Value.Y));
                    lightingSymbols.Add(tagSymbol);
                }
                if (tagSymbol > 0 && leader == 0 && target > 0 && wireTagIds.Contains((int)id))
                {
                    if (!wireTags.TryGetValue(view, out var circuitTags)) wireTags.Add(view, circuitTags = []);
                    circuitTags.Add(new(target, tagSymbol, head.Value.X, head.Value.Y));
                    wireSymbols.Add(tagSymbol);
                }
                if (tagSymbol > 0 && leader == 0 && target > 0 && equipmentTagIds.Contains((int)id)
                    && values.TryGetValue("3934:m_headLocation@2", out double z) && double.IsFinite(z))
                {
                    if (!equipmentTags.TryGetValue(view, out var panelTags)) equipmentTags.Add(view, panelTags = []);
                    panelTags.Add(new(target, tagSymbol, head.Value.X, head.Value.Y, z));
                    equipmentSymbols.Add(tagSymbol);
                }
                if (tagSymbol > 0 && leader == 0 && propertyTargets.Contains(target)
                    && fields.GetValueOrDefault("527:m_tagRelOffsetCondition", -1) == 2
                    && fields.GetValueOrDefault("527:m_isRelPosValid", -1) == 1)
                {
                    if (!propertyTags.TryGetValue(view, out var siteTags)) propertyTags.Add(view, siteTags = []);
                    siteTags.Add(new(target, tagSymbol, head.Value.X, head.Value.Y));
                    propertySymbols.Add(tagSymbol);
                }
                if (tagSymbol > 0 && leader == 1 && plantingTargets.Contains(target)
                    && fields.GetValueOrDefault("527:m_leaderEndCondition", -1) == 1
                    && fields.GetValueOrDefault("527:m_tagRelOffsetCondition", -1) == 1
                    && fields.GetValueOrDefault("527:m_isRelPosValid", -1) == 1
                    && fields.GetValueOrDefault("3936:m_isStraightLeader", -1) == 0
                    && fields.GetValueOrDefault("3936:m_needReconcile", -1) == 0
                    && Point("3936:m_elbowOffset") is { } elbow && Point("3936:m_endOffset") is { } end)
                {
                    if (!plantingTags.TryGetValue(view, out var siteTags)) plantingTags.Add(view, siteTags = new());
                    double x = head.Value.X, y = head.Value.Y;
                    siteTags.Add(new(target, tagSymbol, x, y, (x + elbow.X, y + elbow.Y), (x + end.X, y + end.Y)));
                    plantingSymbols.Add(tagSymbol);
                    openingSymbols.Add(tagSymbol);
                }
                continue;
            }

            int room = fields.GetValueOrDefault("3475:roomOrLinkId");
            int symbol = fields.GetValueOrDefault("3475:m_symbolId");
            var displacement = Point("3475:m_tagOffset");
            if (spatial != 1 || fields.GetValueOrDefault("3475:linkedRoomId") != -1
                || room <= 0 || symbol <= 0 || displacement == null) continue;
            var origin = (X: head.Value.X + displacement.Value.X, Y: head.Value.Y + displacement.Value.Y);
            var anchor = fields.GetValueOrDefault("3475:m_bLeader") == 1
                && fields.GetValueOrDefault("3475:m_bLeaderIsStraight") == 1 ? Point("3475:m_leaderAnchor") : null;
            if (!tags.TryGetValue(view, out var items)) tags.Add(view, items = new());
            items.Add(new(room, symbol, origin.X, origin.Y, anchor, anchor != null ? head : null));
            symbols.Add(symbol);

            (double X, double Y)? Point(string key)
            {
                double x = values.GetValueOrDefault(key + "@0", double.NaN);
                double y = values.GetValueOrDefault(key + "@1", double.NaN);
                return Math.Abs(x) < 1_000_000 && Math.Abs(y) < 1_000_000 ? (x, y) : null;
            }

            double[]? Point3(string key) => Point(key) is { } p
                && values.GetValueOrDefault(key + "@2", double.NaN) is > -1_000_000 and < 1_000_000 and var z
                ? [p.X, p.Y, z] : null;
        }
        info.ViewportTitles = viewportTitles;
        var outlineInstances = info.Elements.Where(element => element.OwnerViewId is > 0 && !element.IsDiscovered
            && element.CategoryId == (int)BuiltInCategory.OST_GenericAnnotation && element.RootClassName == "FamilyInstance"
            && element.TypeId > 0
            && state.TitleBlockTexts.GetValueOrDefault((uint)element.TypeId) is { BlockCount: 1, Texts.Count: 0 }
            && state.TitleBlockLabels.GetValueOrDefault((uint)element.TypeId) is { BlockCount: 1, Labels.Count: 0 })
            .ToList();
        var legendViews = IdsOf(info.Elements, element => element.RootClassName == "DBViewLegend");
        var legendInstances = legendViews.Count == 0 ? [] : info.Elements.Where(element =>
            element.OwnerViewId is int owner && legendViews.Contains(owner) && !element.IsDiscovered
            && element.RootClassName == "FamilyInstance" && element.TypeId > 0).ToList();
        var calloutHeads = info.Elements.Where(element => element.CategoryId == (int)BuiltInCategory.OST_CalloutHeads
            && element.RootClassIs("FamilySymbol")).ToDictionary(element => element.Id);
        var datumSymbols = state.DatumHeads.Values.Where(head => head != null).Select(head => head!.SymbolId).ToHashSet();
        if (symbols.Count == 0 && openingSymbols.Count == 0 && titleSymbols.Count == 0
            && propertySymbols.Count == 0 && columnSymbols.Count == 0 && outlineInstances.Count == 0
            && lightingSymbols.Count == 0 && wireSymbols.Count == 0 && equipmentSymbols.Count == 0
            && structuralSymbols.Count == 0
            && keynoteSymbols.Count == 0 && calloutHeads.Count == 0 && datumSymbols.Count == 0 && legendInstances.Count == 0)
            return;

        var annotationSymbols = symbols.Union(openingSymbols).Union(titleSymbols).Union(propertySymbols).Union(columnSymbols)
            .Union(outlineInstances.Select(e => e.TypeId)).Union(lightingSymbols).Union(wireSymbols).Union(equipmentSymbols)
            .Union(structuralSymbols).Union(keynoteSymbols).Union(calloutHeads.Keys).Union(datumSymbols)
            .Union(legendInstances.Select(element => element.TypeId));
        var contentKeys = new Dictionary<int, string>();
        foreach (int symbol in annotationSymbols)
        {
            if (state.NativeParams.TryGetValue((uint)symbol, out var type)
                && type.Fields.TryGetValue("1829:m_familyId", out int family) && family > 0
                && state.NativeParams.TryGetValue((uint)family, out var familyParams)
                && familyParams.StringFields.TryGetValue("1740:contentDoc", out string? key))
                contentKeys.Add(symbol, key);
        }
        var legendKeys = legendInstances.Select(e => e.TypeId).Distinct().Where(contentKeys.ContainsKey)
            .Select(type => contentKeys[type]).ToHashSet(StringComparer.Ordinal);
        var source = ReadTagFamilyGraphics(frames, new HashSet<string>(contentKeys.Values, StringComparer.Ordinal), legendKeys);
        var datumHeadRadii = new Dictionary<int, double>();
        foreach (var symbol in info.Elements)
        {
            if (!datumSymbols.Contains(symbol.Id) || !contentKeys.TryGetValue(symbol.Id, out var key)
                || source.GetValueOrDefault(key) is not { UnresolvedCurves: false } graphics) continue;
            bool gridHead = symbol.CategoryId == (int)BuiltInCategory.OST_GridHeads;
            if ((gridHead || symbol.CategoryId == (int)BuiltInCategory.OST_LevelHeads)
                && CircularDatumRadius(gridHead, symbol.BoundingBox, graphics.Arcs, graphics.Lines.Count, graphics.HasFill)
                    is double radius)
                datumHeadRadii.Add(symbol.Id, radius);
        }
        if (datumHeadRadii.Count > 0) info.CircularDatumHeadRadiiFeet = datumHeadRadii;
        var elements = info.Elements.Where(e => symbols.Contains(e.Id) || plantingSymbols.Contains(e.Id) || keynoteSymbols.Contains(e.Id))
            .ToDictionary(e => e.Id);
        var styles = new Dictionary<int, RevitFileInfo.PlanRoomTagStyle>();
        var openingStyles = new Dictionary<int, RevitFileInfo.PlanOpeningTagStyle>();
        var titleStyles = new Dictionary<int, RevitFileInfo.ViewportTitleStyle>();
        var propertyStyles = new Dictionary<int, IReadOnlyList<(TfBlockDeserializer.TitleBlockLabel Label, double FontPoints)>>();
        var columnStyles = new Dictionary<int, (TfBlockDeserializer.TitleBlockLabel Label, double FontPoints)>();
        var structuralStyles = new Dictionary<int, RevitFileInfo.StructuralSectionTagStyle>();
        var keynoteStyles = new Dictionary<int, RevitFileInfo.SectionKeynoteStyle>();
        var circularCalloutHeads = new HashSet<int>();
        foreach (int symbol in annotationSymbols)
        {
            if (!state.TitleBlockLabels.TryGetValue((uint)symbol, out var symbolLabels)
                || symbolLabels is not { BlockCount: 1, Labels: { Count: > 0 } labels }) continue;
            var graphics = contentKeys.TryGetValue(symbol, out var key) ? source.GetValueOrDefault(key) : null;
            if (calloutHeads.TryGetValue(symbol, out var head))
            {
                if (graphics != null && IsCircularCalloutHead(graphics, head.BoundingBox)
                    && labels.Count(label => label.ParamId == (int)BuiltInParameter.VIEWER_DETAIL_NUMBER) == 1
                    && labels.Count(label => label.ParamId == (int)BuiltInParameter.VIEWER_SHEET_NUMBER) == 1)
                    circularCalloutHeads.Add(symbol);
                continue;
            }
            var styled = labels.Where(label => label.Bx == 1 && label.By == 0 && label.Hx == 0 && label.Hy == 1)
                .Select(label =>
                {
                    var text = graphics?.Text.GetValueOrDefault((label.Ox, label.Oy)) ?? default;
                    return (Label: label, text.FontPoints, text.Wrap);
                })
                .ToList();
            if (keynoteSymbols.Contains(symbol))
            {
                if (graphics is { HasFill: false, Arcs.Count: 0, Lines.Count: 4 }
                    && labels.Count == 1 && styled is [{ FontPoints: > 0, Label: var label } entry]
                    && label.ParamId is (int)BuiltInParameter.KEYNOTE_NUMBER or (int)BuiltInParameter.KEYNOTE_TEXT
                    && label.Parameters == null && label.Height is > 0 and < 1 && label.Width is > 0 and < 1
                    && elements.GetValueOrDefault(symbol) is { BoundingBox: { Length: 6 } keynoteFrame } type
                    && type.LookupParameter(BuiltInParameter.LEADER_ARROWHEAD)?.AsElementId() is not > 0
                    && FrameMatchesBounds(graphics.Lines, keynoteFrame))
                    keynoteStyles.Add(symbol, new(label, entry.FontPoints, keynoteFrame));
                continue;
            }
            if (structuralSymbols.Contains(symbol))
            {
                if (graphics is { HasFill: false } && labels.Count == 1
                    && styled is [{ FontPoints: > 0 } entry]
                    && (entry.Label.Flags & 0xf80) == 0x480
                    && entry.Label.Height is > 0 and < 1 && entry.Label.Width is > 0 and < 1
                    && ReadStructuralTagStyle(state, symbol, entry.Label, entry.FontPoints) is { } structural)
                    structuralStyles.Add(symbol, structural);
            }
            if (columnSymbols.Contains(symbol))
            {
                if (graphics is { UnresolvedCurves: false, HasFill: false, Lines.Count: 0, Arcs.Count: 0 }
                    && styled is [{ FontPoints: > 0 } entry]
                    && entry.Label.ParamId == (int)BuiltInParameter.ALL_MODEL_TYPE_NAME)
                    columnStyles[symbol] = (entry.Label, entry.FontPoints);
                continue;
            }
            if (titleSymbols.Contains(symbol))
            {
                if (graphics is { UnresolvedCurves: false } && styled.Count == labels.Count
                    && styled.All(entry => entry.FontPoints > 0 && entry.Label.ParamId is
                        (int)BuiltInParameter.VIEWPORT_VIEW_NAME or (int)BuiltInParameter.VIEWPORT_DETAIL_NUMBER
                        or (int)BuiltInParameter.VIEWPORT_SCALE))
                    titleStyles[symbol] = new(styled, graphics.Lines, graphics.Arcs);
                continue;
            }
            if (wireSymbols.Contains(symbol))
            {
                if (graphics is { HasFill: false, UnresolvedCurves: false } && labels.Count == 1
                    && styled is [{ FontPoints: > 0 } entry]
                    && entry.Label.ParamId == (int)BuiltInParameter.RBS_ELEC_WIRE_CIRCUITS)
                    openingStyles[symbol] = new(entry.Label, entry.FontPoints, graphics.Lines, graphics.Arcs);
                continue;
            }
            if (lightingSymbols.Contains(symbol) || equipmentSymbols.Contains(symbol))
            {
                int parameter = equipmentSymbols.Contains(symbol) ? (int)BuiltInParameter.RBS_ELEC_PANEL_NAME
                    : (int)BuiltInParameter.ALL_MODEL_TYPE_MARK;
                // The label can be read independently of the type-dependent box outline.
                if (graphics is { HasFill: false }
                    && styled is [{ FontPoints: > 0 } entry] && entry.Label.ParamId == parameter)
                    openingStyles[symbol] = new(entry.Label, entry.FontPoints, [], []);
                continue;
            }
            if (openingSymbols.Contains(symbol))
            {
                bool hasFrame = graphics is { Lines.Count: 4, Arcs.Count: 0 } && plantingSymbols.Contains(symbol)
                    && elements.GetValueOrDefault(symbol)?.BoundingBox is { Length: 6 } plantingBox
                    && FrameMatchesBounds(graphics.Lines, plantingBox);
                if ((graphics is { UnresolvedCurves: false } || hasFrame) && graphics!.Lines.Count + graphics.Arcs.Count > 0
                    && styled is [{ FontPoints: > 0 } entry]
                    && entry.Label.ParamId is (int)BuiltInParameter.ALL_MODEL_MARK or (int)BuiltInParameter.ALL_MODEL_TYPE_MARK)
                    openingStyles[symbol] = new(entry.Label, entry.FontPoints, graphics.Lines, graphics.Arcs);
                continue;
            }
            if (propertySymbols.Contains(symbol))
            {
                if (graphics is { UnresolvedCurves: false, HasFill: false, Lines.Count: 0, Arcs.Count: 0 }
                    && styled.Count == labels.Count
                    && styled.All(entry => entry.Label is { Height: > 0, SingleParameterFormat: not null }
                        && entry.Label.ParamId is (int)BuiltInParameter.PROPERTY_SEGMENT_N_S
                            or (int)BuiltInParameter.PROPERTY_SEGMENT_BEARING
                            or (int)BuiltInParameter.PROPERTY_SEGMENT_E_W
                            or (int)BuiltInParameter.PROPERTY_SEGMENT_DISTANCE))
                    propertyStyles[symbol] = styled.Select(entry => (entry.Label, entry.FontPoints)).ToList();
                continue;
            }
            if (styled.Count == 0 || structuralSymbols.Contains(symbol) && !symbols.Contains(symbol)) continue;
            // A cached planar symbol bound confirms that the family's four lines are enabled on this type.
            var lines = graphics is { Lines.Count: 4 } && elements.GetValueOrDefault(symbol)?.BoundingBox is { Length: 6 } box
                && FrameMatchesBounds(graphics.Lines, box) ? graphics.Lines : [];
            styles[symbol] = new(styled.Select(entry => (entry.Label, entry.FontPoints)).ToList(), lines);
        }
        info.PlanRoomTags = tags;
        info.GraphicalColumnTags = columnTags;
        info.GraphicalColumnTagStyles = columnStyles;
        info.StructuralSectionTags = structuralTags;
        info.StructuralSectionTagStyles = structuralStyles;
        info.SectionKeynotes = keynotes;
        info.SectionKeynoteStyles = keynoteStyles;
        info.PlanRoomTagStyles = styles;
        info.PlanOpeningTags = openings;
        info.PlanLightingTags = lightingTags;
        info.PlanWireTags = wireTags;
        info.ElectricalEquipmentTags = equipmentTags;
        info.SitePlantingTags = plantingTags;
        info.SitePropertyTags = propertyTags;
        info.SitePropertyTagStyles = propertyStyles;
        info.PlanOpeningTagStyles = openingStyles;
        info.ViewportTitleStyles = titleStyles;
        info.CircularCalloutHeads = circularCalloutHeads;

        var outlines = new Dictionary<int, List<RevitFileInfo.PlanOutlineAnnotation>>();
        foreach (var element in outlineInstances)
        {
            int owner = element.OwnerViewId!.Value;
            if (!contentKeys.TryGetValue(element.TypeId, out var key)
                || source.GetValueOrDefault(key) is not { UnresolvedCurves: false, HasFill: false } graphics
                || graphics.Lines.Count + graphics.Arcs.Count == 0
                || ViewPhaseVisibility.Hides(info, owner, element.Id)
                || state.ComputedFamilySymbols.GetValueOrDefault((uint)element.Id)
                    is not { BlockCount: 1, Symbol: { Transform.Length: 12 } computed }
                || computed.SymbolId != element.TypeId
                || graphics.Lines.Select(line => line.StyleId).Concat(graphics.Arcs.Select(arc => arc.StyleId)).Any(id =>
                    info.GraphicsStylePens?.GetValueOrDefault(id) is not { Color: 0, PenNumber: > 0, LinePatternId: -3000010 or -1 }))
                continue;
            if (!outlines.TryGetValue(owner, out var list)) outlines.Add(owner, list = []);
            list.Add(new(computed.Transform, graphics.Lines, graphics.Arcs));
        }
        info.PlanOutlineAnnotations = outlines;

        var legendSymbols = new Dictionary<int, List<RevitFileInfo.LegendSymbol>>();
        foreach (var element in legendInstances)
        {
            int owner = element.OwnerViewId!.Value;
            if (ViewPhaseVisibility.Hides(info, owner, element.Id)
                || !contentKeys.TryGetValue(element.TypeId, out var key)
                || source.GetValueOrDefault(key) is not { UnresolvedCurves: false } graphics
                || state.ComputedFamilySymbols.GetValueOrDefault((uint)element.Id)
                    is not { BlockCount: 1, Symbol: { Transform.Length: 12 } computed }
                || computed.SymbolId != element.TypeId
                || state.TitleBlockTexts.GetValueOrDefault((uint)element.TypeId) is not { BlockCount: 1, Texts.Count: 0 }
                || state.TitleBlockLabels.GetValueOrDefault((uint)element.TypeId) is not { BlockCount: 1, Labels: { } labels })
                continue;

            var previews = new List<(TfBlockDeserializer.TitleBlockLabel Label, double FontPoints, string Sample)>();
            foreach (var label in labels)
                if ((label.Bx, label.By, label.Hx, label.Hy) == (1d, 0d, 0d, 1d)
                    && graphics.Text.TryGetValue((label.Ox, label.Oy), out var text) && text.Sample.Length > 0
                    && !text.Sample.Contains('\n'))
                    previews.Add((label, text.FontPoints, text.Sample));
            if (previews.Count != labels.Count || previews.Count + graphics.Lines.Count + graphics.Arcs.Count == 0)
                continue;
            IReadOnlyList<TfBlockDeserializer.TitleBlockLine> lines = graphics.Lines;
            RevitFileInfo.LegendFill? fill = null;
            if (graphics.HasFill)
            {
                if (ReadLegendFill(info, graphics) is not { } filled) continue;
                (fill, lines) = filled;
            }
            if (!legendSymbols.TryGetValue(owner, out var list)) legendSymbols.Add(owner, list = []);
            list.Add(new(element.Id, computed.Transform, lines, graphics.Arcs, previews, fill == null ? [] : [fill]));
        }
        if (legendSymbols.Count > 0) info.LegendSymbols = legendSymbols;
    }

    private static RevitFileInfo.StructuralSectionTagStyle? ReadStructuralTagStyle(ParsingState state, int id,
        TfBlockDeserializer.TitleBlockLabel label, double points)
    {
        if (!state.NativeParams.TryGetValue((uint)label.AttrId, out var attributes)
            || attributes.Fields.GetValueOrDefault("625:m_bBold") != 0
            || attributes.Fields.GetValueOrDefault("625:m_bItalic") != 0
            || attributes.Fields.GetValueOrDefault("625:m_bUnderline") != 0
            || attributes.Fields.GetValueOrDefault("625:m_background", -1) != 1) return null;
        int fontId = attributes.Fields.GetValueOrDefault("625:m_fontId");
        bool arial = fontId > 0 && state.NativeParams.TryGetValue((uint)fontId, out var font)
            && string.Equals(font.StringFields.GetValueOrDefault("1923:m_name"), "Arial", StringComparison.OrdinalIgnoreCase);
        double gap = attributes.DoubleFields.GetValueOrDefault("3931:m_leaderOffsetSheet");
        int arrow = state.NativeParams.GetValueOrDefault((uint)id)?.ElementIds
            .FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LEADER_ARROWHEAD).Value ?? -1;
        double size = 0, angle = 0;
        if (arrow > 0 && state.NativeParams.GetValueOrDefault((uint)arrow) is { } tick
            && tick.Fields.GetValueOrDefault("2295:m_tickType") == 8
            && tick.Fields.GetValueOrDefault("2295:m_arrowFilled") == 1)
        {
            size = tick.Doubles.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.ARROW_SIZE).Value;
            angle = tick.Doubles.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LEADER_ARROW_WIDTH).Value;
        }
        return new(label, points, arial, gap is >= 0 and < 1 ? gap : 0,
            size is > 0 and < 1 ? size : 0, angle is > 0 and < Math.PI ? angle : 0);
    }

    private static double[] KeynotePoint(double[] head, double[] offset) =>
        [head[0] + offset[0], head[1] + offset[1], head[2] + offset[2]];

    private sealed class TagFamilyGraphics
    {
        internal Dictionary<(double X, double Y), (double FontPoints, bool Wrap, string Sample)> Text { get; } = new();
        internal List<TfBlockDeserializer.TitleBlockLine> Lines { get; } = new();
        internal List<TfBlockDeserializer.FamilyAnnotationArc> Arcs { get; } = new();
        internal LegendRegions? LegendRegions { get; init; }
        internal bool UnresolvedCurves { get; set; }
        internal bool HasFill { get; set; }
    }

    private sealed class LegendRegions
    {
        internal List<(int Sketch, int Attribute)> Regions { get; } = [];
        internal Dictionary<int, (int Pattern, int Category)> Attributes { get; } = [];
        internal Dictionary<int, List<int>> Colors { get; } = [];
        internal Dictionary<int, List<TfBlockDeserializer.TitleBlockLine>> SketchLines { get; } = [];
    }

    private static (RevitFileInfo.LegendFill Fill, IReadOnlyList<TfBlockDeserializer.TitleBlockLine> Lines)?
        ReadLegendFill(RevitFileInfo info, TagFamilyGraphics graphics)
    {
        if (graphics.Arcs.Count != 0 || graphics.LegendRegions is not { Regions: [var region] } data
            || !data.Attributes.TryGetValue(region.Attribute, out var attributes)
            || info.FillPatterns?.GetValueOrDefault(attributes.Pattern).Grids is not { Count: 0 }
            || data.Colors.GetValueOrDefault(attributes.Category) is not [int color]
            || data.SketchLines.GetValueOrDefault(region.Sketch) is not { Count: >= 3 } boundary)
            return null;

        // This region has separate inked curves on its perimeter. Draw the fill once, and use those curves for the strokes.
        var boundarySet = boundary.ToHashSet();
        var lines = graphics.Lines.Where(line => !boundarySet.Contains(line)).ToList();
        if (boundary.Any(edge => !lines.Any(line =>
            Same(edge.X0, edge.Y0, line.X0, line.Y0) && Same(edge.X1, edge.Y1, line.X1, line.Y1)
            || Same(edge.X0, edge.Y0, line.X1, line.Y1) && Same(edge.X1, edge.Y1, line.X0, line.Y0))))
            return null;

        var segments = boundary.Select(line => (new[] { line.X0, line.Y0, 0 }, new[] { line.X1, line.Y1, 0 })).ToList();
        if (GRepParserV2.OrderRingsW(segments) is not [var ring] || ring.Count != boundary.Count) return null;
        return (new(ring.Select(point => (point[0], point[1])).ToList(), color), lines);

        static bool Same(double x, double y, double a, double b) => Math.Abs(x - a) < 1e-8 && Math.Abs(y - b) < 1e-8;
    }

    private static bool IsCircularCalloutHead(TagFamilyGraphics graphics, double[]? box)
    {
        if (graphics.HasFill || graphics.UnresolvedCurves || box is not { Length: 6 }) return false;
        double radius = box[3];
        if (!(radius > 0 && Math.Abs(box[0] + radius) < 1e-8
            && Math.Abs(box[1] + radius) < 1e-8 && Math.Abs(box[4] - radius) < 1e-8)
            || graphics.Arcs.Any(arc => Math.Abs(arc.X) > 1e-8 || Math.Abs(arc.Y) > 1e-8
                || Math.Abs(arc.Radius - radius) > 1e-8))
            return false;
        return graphics.Arcs is [var circle] && Math.Abs(Math.Abs(circle.End - circle.Start) - 360) < 1e-6
            || graphics.Arcs.Count == 2 && graphics.Arcs.All(arc => Math.Abs(Math.Abs(arc.End - arc.Start) - 180) < 1e-6)
                && Math.Abs(Math.Cos((graphics.Arcs[0].Start + graphics.Arcs[0].End
                    - graphics.Arcs[1].Start - graphics.Arcs[1].End) * (Math.PI / 360)) + 1) < 1e-8;
    }

    internal static double? CircularDatumRadius(bool gridHead, double[]? box,
        IReadOnlyList<TfBlockDeserializer.FamilyAnnotationArc> arcs, int straightEdges, bool hasFill)
    {
        if (box is not { Length: 6 } || box[2] != 0 || box[5] != 0) return null;
        double radius = box[4];
        double center = gridHead ? 0 : radius;
        const double tolerance = 1e-8;
        if (!(radius is > 0 and < 1 && Math.Abs(box[1] + radius) < tolerance
            && Math.Abs(box[0] - (center - radius)) < tolerance && Math.Abs(box[3] - (center + radius)) < tolerance)
            || arcs.Any(arc => Math.Abs(arc.X - center) > tolerance || Math.Abs(arc.Y) > tolerance
                || Math.Abs(arc.Radius - radius) > tolerance)) return null;

        // A saved circle may have a seam opening smaller than the printed outline width.
        if (arcs.Count(ClosesWithinStroke) != 1) return null;
        if (gridHead) return !hasFill && straightEdges == 0 && arcs.Count == 1 ? radius : null;
        return hasFill && straightEdges == 4 && arcs.Count == 3 && HasQuarter(135) && HasQuarter(315) ? radius : null;

        bool HasQuarter(double midpoint) => arcs.Any(arc => Math.Abs(Math.Abs(arc.End - arc.Start) - 90) < 1e-6
            && Math.Cos((arc.End + arc.Start - 2 * midpoint) * Math.PI / 360) > 1 - tolerance);

        bool ClosesWithinStroke(TfBlockDeserializer.FamilyAnnotationArc arc)
        {
            double degrees = Math.Abs(arc.End - arc.Start);
            return degrees is > 270 and <= 360 + tolerance
                && 2 * radius * Math.Sin((360 - degrees) * Math.PI / 360) * 304.8 < 0.1;
        }
    }

    private static Dictionary<string, TagFamilyGraphics> ReadTagFamilyGraphics(
        IReadOnlyList<PartitionFraming.Framed?> frames, HashSet<string> keys, HashSet<string> legendKeys)
    {
        var result = new Dictionary<string, TagFamilyGraphics>(StringComparer.Ordinal);
        if (keys.Count == 0) return result;
        var seen = new HashSet<(string Key, ulong Owner)>();
        foreach (var frame in frames)
        {
            if (frame?.FamilyAnnotationItems is not { } items) continue;
            foreach (var (key, item) in items)
            {
                if (!keys.Contains(key) || !seen.Add((key, item.Owner))) continue;
                var (data, start, _) = frame.Bytes(item);
                uint size = BitConverter.ToUInt32(data, start + 8);
                ushort tag = BlockHeader.Narrow.ClassTag(data, start);
                if (!result.TryGetValue(key, out var graphics))
                    result.Add(key, graphics = new() { LegendRegions = legendKeys.Contains(key) ? new() : null });
                if (tag == 1860) graphics.HasFill = true;
                if (graphics.LegendRegions is { } regions)
                    ReadLegendRegionRecord(regions, data, start, size, tag, item.Owner);
                if (tag == 838)
                {
                    var curve = TfBlockDeserializer.ReadFamilyAnnotationCurve(data, start, size);
                    if (curve is { Line: { } line })
                    {
                        graphics.Lines.Add(line);
                        if (graphics.LegendRegions is { } regionsForCurve && curve.Value.SketchId > 0)
                        {
                            int sketch = curve.Value.SketchId;
                            if (!regionsForCurve.SketchLines.TryGetValue(sketch, out var edges))
                                regionsForCurve.SketchLines.Add(sketch, edges = []);
                            edges.Add(line);
                        }
                    }
                    if (curve is { Arc: { } arc }) graphics.Arcs.Add(arc);
                    if (curve is not { TypeDependent: false }) graphics.UnresolvedCurves = true;
                }
                if (tag == 3927 && TfBlockDeserializer.ExtractParams(data, start, size, tag) is { } note
                    && note.PlanNoteText is { FontSizePoints: > 0 and <= 200 } text
                    && note.DoubleFields.TryGetValue("3928:m_orig@0", out double x)
                    && note.DoubleFields.TryGetValue("3928:m_orig@1", out double y))
                    graphics.Text.TryAdd((x, y), (text.FontSizePoints.Value,
                        note.Fields.GetValueOrDefault("3928:m_bNoWrapping", 1) == 0, text.Text));
            }
        }
        return result;
    }

    private static void ReadLegendRegionRecord(LegendRegions regions, byte[] data, int start, uint size,
        ushort tag, ulong owner, bool allowDefaultColor = false)
    {
        if (tag == 1860)
        {
            var fields = TfBlockDeserializer.ExtractParams(data, start, size, tag)?.Fields;
            regions.Regions.Add(fields?.GetValueOrDefault("1860:m_bMasking", -1) == 0
                ? (fields.GetValueOrDefault("1861:m_sketchId"), fields.GetValueOrDefault("1860:m_attrId"))
                : (-1, -1));
        }
        else if (tag == 1862 && owner <= int.MaxValue)
        {
            var fields = TfBlockDeserializer.ExtractParams(data, start, size, tag)?.Fields;
            if (fields?.GetValueOrDefault("1862:m_backgroundPatternElemId") == -1
                && fields.GetValueOrDefault("1862:m_fillPatternElemId") is > 0 and int pattern
                && fields.GetValueOrDefault("625:m_categoryId") is > 0 and int category)
                regions.Attributes.Add((int)owner, (pattern, category));
        }
        else if (tag == 2050 && TfBlockDeserializer.TryExtractGraphicsStyleFull(data, start, size, tag,
            out int category, out _, out int type, out _, out int color, out _, out _)
            && type == 1 && color >= (allowDefaultColor ? -1 : 0) && color <= 0xFFFFFF)
        {
            if (!regions.Colors.TryGetValue(category, out var colors)) regions.Colors.Add(category, colors = []);
            colors.Add(color);
        }
    }

    private static bool FrameMatchesBounds(List<TfBlockDeserializer.TitleBlockLine> lines, double[] box)
    {
        if (box[2] != box[5] || !(box[0] < box[3] && box[1] < box[4])) return false;
        const double tolerance = 1e-6;
        var corners = new[] { (box[0], box[1]), (box[3], box[1]), (box[3], box[4]), (box[0], box[4]) };
        for (int i = 0; i < 4; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            if (!lines.Any(line => Matches(a, line.X0, line.Y0) && Matches(b, line.X1, line.Y1)
                                || Matches(b, line.X0, line.Y0) && Matches(a, line.X1, line.Y1))) return false;
        }
        return true;

        static bool Matches((double X, double Y) point, double x, double y) =>
            Math.Abs(point.X - x) < tolerance && Math.Abs(point.Y - y) < tolerance;
    }
}
