using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO;

public partial class RvtFileReader
{
    internal static void RecordPretaggedSymbols(
        ParsingState state, byte[] data, int start, uint size, ushort classId, uint owner)
    {
        if (classId != 1829 || start < 0 || start > data.Length - 4 || BitConverter.ToUInt32(data, start) != owner) return;
        state.PretaggedSymbols[owner] = state.PretaggedSymbols.TryGetValue(owner, out var old)
            ? (old.BlockCount + 1, null)
            : (1, GRepParserV2.ReadPretaggedSymbols(data, start, size));
    }

    /// <summary>Gives each electrical device on a vertical face the annotation its type keeps for plan views. The top of
    /// the annotation points away from the face. Only a family that maintains its annotation orientation is read: how
    /// Revit turns the annotation of the others is not known.</summary>
    private static void ReadDeviceSymbols(RevitFileInfo info, ParsingState state)
    {
        foreach (var element in info.Elements)
        {
            if (element.IsDiscovered || element.RootClassName != "FamilyInstance" || element.TypeId <= 0
                || !IsElectricalDevice(element.CategoryId)
                || state.PretaggedSymbols.GetValueOrDefault((uint)element.TypeId)
                    is not { BlockCount: 1, Symbols: { } symbols }
                || element.Transform is not
                    { Origin: { Length: 3 } origin, BasisX: { Length: 3 } x, BasisY: { Length: 3 } y, BasisZ: { Length: 3 } normal }
                || !origin.All(double.IsFinite) || !x.All(double.IsFinite) || !y.All(double.IsFinite)
                || Math.Abs(normal[2]) > 1e-6 || Math.Abs(normal[0] * normal[0] + normal[1] * normal[1] - 1) > 1e-6
                || state.NativeParams.GetValueOrDefault((uint)element.TypeId)?.Fields
                    .GetValueOrDefault("1829:m_familyId") is not (> 0 and int family)
                || state.NativeParams.GetValueOrDefault((uint)family)?.Fields
                    .GetValueOrDefault("1773:m_bElecKeepAnnotationOrientation") != 1) continue;
            element.DeviceSymbol = new(origin, x, y, normal, symbols);
        }

        static bool IsElectricalDevice(int? category) => category
            is (int)BuiltInCategory.OST_ElectricalFixtures or (int)BuiltInCategory.OST_LightingDevices
            or (int)BuiltInCategory.OST_DataDevices or (int)BuiltInCategory.OST_CommunicationDevices
            or (int)BuiltInCategory.OST_FireAlarmDevices or (int)BuiltInCategory.OST_NurseCallDevices
            or (int)BuiltInCategory.OST_SecurityDevices or (int)BuiltInCategory.OST_TelephoneDevices;
    }

    /// <summary>Gives each generic annotation placed in a drafting view the curves stored with its type and its own
    /// leaders. A symbol with fixed text is left to the readers that know how to set the text.</summary>
    private static void ReadDraftingAnnotationSymbols(RevitFileInfo info, ParsingState state)
    {
        var views = info.Elements.Where(e => e.RootClassName == "DBViewAnonDrafting").Select(e => e.Id).ToHashSet();
        if (views.Count == 0) return;
        foreach (var element in info.Elements)
        {
            if (element.OwnerViewId is not int view || !views.Contains(view) || element.TypeId <= 0 || element.IsDiscovered
                || element.CategoryId != (int)BuiltInCategory.OST_GenericAnnotation
                || element.RootClassName != "FamilyInstance"
                || state.TitleBlockTexts.GetValueOrDefault((uint)element.TypeId) is not { BlockCount: 1, Texts.Count: 0 }
                || state.DetailGraphicsByElement.GetValueOrDefault((uint)element.TypeId)?.SymbolLines is not { } curves
                || state.ComputedFamilySymbols.GetValueOrDefault((uint)element.Id)
                    is not { BlockCount: 1, Symbol: { Transform.Length: 12 } computed }
                || computed.SymbolId != element.TypeId) continue;

            double size = 0, angle = 0;
            bool filled = false;
            int arrow = state.NativeParams.GetValueOrDefault((uint)element.TypeId)?.ElementIds
                .FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LEADER_ARROWHEAD).Value ?? -1;
            if (arrow > 0 && state.NativeParams.GetValueOrDefault((uint)arrow) is { } tick
                && tick.Fields.GetValueOrDefault("2295:m_tickType") == 8)
            {
                size = tick.Doubles.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.ARROW_SIZE).Value;
                angle = tick.Doubles.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.LEADER_ARROW_WIDTH).Value;
                filled = tick.Fields.GetValueOrDefault("2295:m_arrowFilled") == 1;
                if (size is not (> 0 and < 1) || angle is not (> 0 and < Math.PI)) size = angle = 0;
            }
            element.AnnotationSymbol = new(computed.Transform, curves,
                state.NativeParams.GetValueOrDefault((uint)element.Id)?.PlanNoteLeaders ?? [], size, angle, filled);
        }
    }

    /// <summary>Gives each view the spot coordinates drawn in it whose leader bends once into a shoulder that runs to
    /// the right of the bend, with the north and east values Revit saved for each and the arrowhead, symbol and text
    /// of its type. How Revit lays out any other spot (a shoulder to the left, an elevation in the text, text below
    /// the shoulder or turned with it) is not known, and such a spot is left out.</summary>
    internal static void ReadSpotCoordinates(RevitFileInfo info, ParsingState state)
    {
        Dictionary<int, List<RevitFileInfo.SpotCoordinate>>? byView = null;
        var styles = new Dictionary<int, RevitFileInfo.SpotCoordinateStyle?>();
        foreach (var (id, saved) in state.NativeParams.Having(NativeParameterStore.Features.SpotCoordinate))
        {
            if (saved is not { SpotPoint: { } point, SpotValues: [_, var east, var north] }) continue;
            var fields = saved.Fields;
            double[] bend =
            [
                saved.DoubleFields.GetValueOrDefault("3657:m_bendOrPosPtOffset@0", double.NaN),
                saved.DoubleFields.GetValueOrDefault("3657:m_bendOrPosPtOffset@1", double.NaN),
                saved.DoubleFields.GetValueOrDefault("3657:m_bendOrPosPtOffset@2", double.NaN),
            ];
            if (fields.GetValueOrDefault("m_id") != (int)id
                || fields.GetValueOrDefault("m_ownerDBViewId") is not (> 0 and int view)
                || fields.GetValueOrDefault("m_styleSymbolId") is not (> 0 and int styleId)
                || fields.GetValueOrDefault("160:m_flags") != 12
                || fields.GetValueOrDefault("160:m_useEqualityFormula") != 0
                || fields.GetValueOrDefault("160:m_showLabelGP") != 0
                || fields.GetValueOrDefault("159:m_multiReferenceAnnotationId") > 0
                || saved.CellClasses is { Length: > 0 }
                || fields.GetValueOrDefault("m_displayElevation", -1) != 0
                || fields.GetValueOrDefault("3657:m_leader") != 1 || fields.GetValueOrDefault("3657:m_leaderLine") != 1
                || fields.GetValueOrDefault("3657:m_bendLeader") != 1
                || saved.DoubleFields.GetValueOrDefault("3657:m_bendOffsetOriented@0", double.NaN) != 0
                || saved.DoubleFields.GetValueOrDefault("3657:m_bendOffsetOriented@1", double.NaN) != 0
                || saved.DoubleFields.GetValueOrDefault("3657:m_horizLeaderLength") is not (> 0 and < 1_000 and var shoulder)
                || !(bend[0] is > 0 and < 1_000) || !(Math.Abs(bend[1]) < 1_000) || bend[2] != 0
                || point.Any(value => !(Math.Abs(value) < 1_000_000))
                || !(Math.Abs(east) < 1_000_000) || !(Math.Abs(north) < 1_000_000))
                continue;
            if (!styles.TryGetValue(styleId, out var style)) styles.Add(styleId, style = ReadStyle(styleId));
            if (style == null) continue;
            byView ??= [];
            if (!byView.TryGetValue(view, out var spots)) byView.Add(view, spots = []);
            spots.Add(new((int)id, point, [point[0] + bend[0], point[1] + bend[1], point[2]], shoulder, north, east, style));
        }
        info.SpotCoordinates = byView;

        RevitFileInfo.SpotCoordinateStyle? ReadStyle(int styleId)
        {
            if (!state.NativeParams.TryGetValue((uint)styleId, out var style)) return null;
            var fields = style.Fields;
            string? northIndicator = style.StringFields.GetValueOrDefault("173:m_seIndNS");
            string? eastIndicator = style.StringFields.GetValueOrDefault("173:m_seIndEW");
            int fontId = fields.GetValueOrDefault("625:m_fontId"), arrowId = fields.GetValueOrDefault("174:m_arrowHeadStyleId");
            int category = fields.GetValueOrDefault("625:m_categoryId");
            int symbolId = style.ElementIds.FirstOrDefault(p => p.ParamId == (int)BuiltInParameter.SPOT_ELEV_SYMBOL).Value;
            // A coordinate type showing the north value over the east one, each after its indicator, in horizontal text
            // above the shoulder in the project's length format, with a filled arrowhead.
            if (fields.GetValueOrDefault("174:m_dimensionStyleType", -1) != 5
                || fields.GetValueOrDefault("174:m_textAlignment") != 1
                || fields.GetValueOrDefault("174:linearFormatUsesDefault") != 1
                || fields.GetValueOrDefault("174:m_alternateUnits", -1) != 0
                || !string.IsNullOrEmpty(style.StringFields.GetValueOrDefault("174:m_prefix"))
                || !string.IsNullOrEmpty(style.StringFields.GetValueOrDefault("174:m_suffix"))
                || fields.GetValueOrDefault("173:m_seTopValue") != 1 || fields.GetValueOrDefault("173:m_seBotValue") != 2
                || fields.GetValueOrDefault("173:m_seIndType", -1) != 0
                || fields.GetValueOrDefault("173:m_seTextLoc", -1) != 0
                || fields.GetValueOrDefault("173:m_seTextOrientation", -1) != 0
                || fields.GetValueOrDefault("173:m_seIncludeElevation", -1) != 0
                || fields.GetValueOrDefault("173:m_seVerticalFlip", -1) != 0
                || fields.GetValueOrDefault("173:m_seRotateWithComponent", -1) != 0
                || fields.GetValueOrDefault("625:m_bBold", -1) != 0 || fields.GetValueOrDefault("625:m_bItalic", -1) != 0
                || fields.GetValueOrDefault("625:m_bUnderline", -1) != 0
                || !IsIndicator(northIndicator) || !IsIndicator(eastIndicator)
                || category <= 0 || fontId <= 0 || arrowId <= 0 || symbolId <= 0
                || !state.NativeParams.TryGetValue((uint)fontId, out var font)
                || !state.NativeParams.TryGetValue((uint)arrowId, out var arrow)
                || arrow.Fields.GetValueOrDefault("2295:m_tickType", -1) != 8
                || arrow.Fields.GetValueOrDefault("2295:m_arrowFilled", -1) != 1
                || state.DetailGraphicsByElement.GetValueOrDefault((uint)symbolId)
                    is not { SymbolLines: { Count: > 0 } curves } symbol)
                return null;
            double height = font.DoubleFields.GetValueOrDefault("1923:m_size");
            double gap = Stored(style, BuiltInParameter.TEXT_DIST_TO_LINE);
            double offset = style.DoubleFields.GetValueOrDefault("173:m_seHorizOffset", double.NaN);
            double size = Stored(arrow, BuiltInParameter.ARROW_SIZE);
            double angle = Stored(arrow, BuiltInParameter.LEADER_ARROW_WIDTH);
            bool regularArial = string.Equals(font.StringFields.GetValueOrDefault("1923:m_name"), "Arial",
                StringComparison.OrdinalIgnoreCase);
            return height is > 0 and < 1 && gap is >= 0 and < 1 && offset is >= 0 and < 1
                && Stored(style, BuiltInParameter.TEXT_WIDTH_SCALE) == 1 && size is > 0 and < 1 && angle is > 0 and < Math.PI
                && fields.GetValueOrDefault("625:m_background", -1) is 0 or 1
                ? new(height, gap, offset, northIndicator!, eastIndicator!, fields["625:m_background"] == 0, regularArial,
                    category, size, angle, curves, symbol.SymbolFills ?? [])
                : null;
        }

        static bool IsIndicator(string? text) => !string.IsNullOrWhiteSpace(text) && !text.Contains('\n') && !text.Contains('\r');

        static double Stored(TfBlockDeserializer.NativeParams item, BuiltInParameter parameter)
        {
            foreach (var (id, value) in item.Doubles)
                if (id == (int)parameter) return value;
            return double.NaN;
        }
    }
}
