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
}
