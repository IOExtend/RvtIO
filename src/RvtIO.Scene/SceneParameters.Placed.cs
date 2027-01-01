using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Model;

namespace RvtIO.Scene;

// Values of placed elements and of door and window types that need more than their own field.
internal sealed partial class SceneParameters
{
    private IEnumerable<(int Id, string? Caption, string Text)> PlacedValues(Element element, bool isType, string? recordClass, List<Parameter> parameters)
    {
        // A generic model on a driving line keeps its offset with its placement. Framing members of that kind list none.
        if (!isType && IsGenericModelOnALine(element) && element.Placement?.Elevation is { } feet
            && IsSetLength(feet) && Length(feet) is { } offset)
            yield return ((int)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, null, offset);

        // A curtain wall has no layers to take a structural material from. Revit 2027 shows the row empty, so only 2022 was compared.
        if (!isType && Release == 2022 && recordClass is "SWall" or "ArcWall"
            && !parameters.Exists(parameter => parameter.Id == (int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)
            && _document.GetTypeElement(element) is { } wallType && RecordClass(wallType) == "NewCurtainWallType")
            yield return ((int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, null, "<By Category>");

        // Revit shows the resistance of a door or window type as the inverse of the transmittance it stores.
        if (isType && IsOpeningType(element) && StoresThermalDefinition(element)
            && StoredValue(element, BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT) is double transmittance && transmittance > 0)
        {
            double resistance = 1 / transmittance;
            if (double.IsFinite(resistance))
                yield return ((int)BuiltInParameter.ANALYTICAL_THERMAL_RESISTANCE, null, Number(resistance, "(m²·K)/W"));
        }
    }

    /// <summary>A generic model on a straight driving line: the offset it keeps is the elevation of its placement, and the
    /// stored offset of the same row wins over it.</summary>
    private static bool IsGenericModelOnALine(Element element) =>
        element.FamilyCurveDriver == FamilyCurveDriverKind.Other && element.FamilyDriverCurveClass == "GLine"
        && (CompactHeaderCategory.Of(element) ?? element.CategoryId) == (int)BuiltInCategory.OST_GenericModel;

    /// <summary>A door or window type that does not store how its thermal properties are defined shows none of them, although
    /// the record keeps the values of a construction.</summary>
    private bool HidesThermalValue(Element element, int id) =>
        (BuiltInParameter)id is BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT or BuiltInParameter.ANALYTICAL_SOLAR_HEAT_GAIN_COEFFICIENT
            or BuiltInParameter.ANALYTICAL_VISUAL_LIGHT_TRANSMITTANCE or BuiltInParameter.ANALYTIC_CONSTRUCTION_LOOKUP_TABLE
        && IsOpeningType(element) && !StoresThermalDefinition(element);

    private bool IsOpeningType(Element element) => RecordClass(element) == "FamilySymbol"
        && (CompactHeaderCategory.Of(element) ?? element.CategoryId) is (int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Windows;

    private static bool StoresThermalDefinition(Element type) =>
        StoredValue(type, BuiltInParameter.ANALYTICAL_DEFINE_THERMAL_PROPERTIES_BY) is int;

    private static object? StoredValue(Element element, BuiltInParameter id) =>
        element.ReadParameters.FirstOrDefault(parameter => parameter.Id == (int)id && parameter.HasRevitValue && IsStored(parameter))?.Value;
}
