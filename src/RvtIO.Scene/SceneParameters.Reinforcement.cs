using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

// The stored values of area reinforcement and of fabric areas.
internal sealed partial class SceneParameters
{
    // The ids of one value for the exterior major, exterior minor, interior major and interior minor layer of a wall follow each
    // other, except those of "Direction".
    private static readonly int[] ActiveLayerIds =
    [
        (int)BuiltInParameter.REBAR_SYSTEM_ACTIVE_FRONT_DIR_1, (int)BuiltInParameter.REBAR_SYSTEM_ACTIVE_FRONT_DIR_2,
        (int)BuiltInParameter.REBAR_SYSTEM_ACTIVE_BACK_DIR_1, (int)BuiltInParameter.REBAR_SYSTEM_ACTIVE_BACK_DIR_2,
    ];

    private IEnumerable<(int Id, string? Caption, string Text)> ReinforcementValues(Element element)
    {
        // which id and which text each stored value takes was compared in this release only
        if (Release != 2022) yield break;
        if (element.SceneReinforcement?.Area is { } area)
        {
            // Only the layers of a wall were compared; those that take the parameters of a floor list nothing.
            bool wall = area.Layers.All(layer => !layer.FloorParameters);
            foreach (var layer in wall ? area.Layers : [])
            {
                int slot = layer.Face * 2 + layer.Direction;
                yield return (ActiveLayerIds[slot], null, layer.Active ? "1" : "0");
                if (layer.BarTypeName is { Length: > 0 } bar)
                    yield return ((int)BuiltInParameter.REBAR_SYSTEM_BAR_TYPE_FRONT_DIR_1 - slot, null, bar);
                if ((layer.HookTypeId == -1 ? "None" : layer.HookTypeName) is { Length: > 0 } hook)
                    yield return ((int)BuiltInParameter.REBAR_SYSTEM_HOOK_TYPE_FRONT_DIR_1 - slot, null, hook);
                // the two orientations seen
                if (layer.HookOrientation is 0 or 2)
                    yield return ((int)BuiltInParameter.REBAR_SYSTEM_HOOK_ORIENT_FRONT_DIR_1 - slot, null,
                        layer.HookOrientation == 2 ? "Towards Interior" : "Towards Exterior");
                if (StoredLength(layer.Spacing) is { } spacing)
                    yield return ((int)BuiltInParameter.REBAR_SYSTEM_SPACING_FRONT_DIR_1 - slot, null, spacing);
                yield return ((int)BuiltInParameter.REBAR_SYSTEM_NUMBER_OF_LINES_FRONT_DIR_1 - slot, null, Count(layer.Lines));
            }
            if (wall && area.TopOffset is { } exterior && StoredLength(exterior) is { } exteriorText)
                yield return (AdditionalExteriorCoverOffset, null, exteriorText);
            if (wall && area.BottomOffset is { } interior && StoredLength(interior) is { } interiorText)
                yield return (AdditionalInteriorCoverOffset, null, interiorText);
            // the one rule seen
            if (wall && area.LayoutRule == 3) yield return (LayoutRule, null, "Maximum Spacing");
        }
        else if (element.SceneReinforcement is { SheetTypeId: int type, FabricArea: { } whole })
        {
            if (StoredLength(whole.CoverOffset) is { } cover) yield return (FabricCoverOffset, null, cover);
            // whether a sheet takes the lengths of its area or of its type was not seen: only where they agree
            if (StoredLength(whole.MajorLapSplice) is { } major && StoredRebar(type, RebarReader.MajorLapSplice) == whole.MajorLapSplice)
                yield return (MajorLapSpliceLength, null, major);
            if (StoredLength(whole.MinorLapSplice) is { } minor && StoredRebar(type, RebarReader.MinorLapSplice) == whole.MinorLapSplice)
                yield return (MinorLapSpliceLength, null, minor);
        }
        else if (element.SceneReinforcement?.FabricArea is { } fabric)
        {
            if (_document.GetElement(fabric.SheetTypeId) is { Name.Length: > 0 } sheet)
                yield return (FabricSheet, null, sheet.Name);
            // the one position seen
            if (fabric.LapSplicePosition == 1) yield return (LapSplicePosition, null, "Major Half-way Stagger");
            if (StoredLength(fabric.MajorLapSplice) is { } major) yield return (MajorLapSpliceLength, null, major);
            if (StoredLength(fabric.MinorLapSplice) is { } minor) yield return (MinorLapSpliceLength, null, minor);
            if (StoredLength(fabric.CoverOffset) is { } cover) yield return (FabricCoverOffset, null, cover);
        }
    }

    // Built-in parameters that BuiltInParameter does not name; their captions are in the parameter table.
    private const int LayoutRule = -1018001;
    private const int AdditionalExteriorCoverOffset = -1018026;
    private const int AdditionalInteriorCoverOffset = -1018027;
    private const int FabricSheet = -1017701;
    private const int LapSplicePosition = -1017704;
    private const int MajorLapSpliceLength = -1017706;
    private const int MinorLapSpliceLength = -1017707;
    private const int FabricCoverOffset = -1017708;
}
