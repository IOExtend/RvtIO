using System.Text.RegularExpressions;
using RvtIO.Model;

namespace RvtIO.Ifc;

public partial class IfcExporter
{
    private const int SpecialityEquipmentCategoryId = -2001350;
    private const int GenericModelCategoryId = -2000151;

    // Revit's own "Export to IFC As" and "IFC Predefined Type" parameters of an instance and of a type.
    private const int IfcExportAsParamId = -1019014;
    private const int IfcExportTypeAsParamId = -1019015;
    private const int IfcPredefinedTypeParamId = -1019016;
    private const int IfcTypePredefinedTypeParamId = -1019017;

    /// <summary>The values that both IfcTransportElementTypeEnum of IFC2X3 and of IFC4 have, without USERDEFINED, which needs a
    /// name of its own.</summary>
    private static readonly string[] TransportElementTypes = ["ELEVATOR", "ESCALATOR", "MOVINGWALKWAY", "NOTDEFINED"];

    /// <summary>A family of Specialty Equipment or Generic Models that is an elevator or escalator itself: the noun ends the name,
    /// only a drive or use variant may follow a hyphen and no spaced hyphen may precede it. "Elevator Door-Center", "Elevator Pit
    /// Ladder", "Elevator-Call Button" and "Balustrade - Escalator" are parts of one and do not match; "lift" alone is left out
    /// (scissor lift, car lift).</summary>
    private static readonly Regex TransportFamilyName = new(
        @"^(?:(?![\s_]-|-[\s_]).)*?(?<![^\s_])(?:elevator|escalator|passenger[\s_]+lift)(?:[\s_]*\d+)?"
        + @"(?:\s*-\s*(?:hydraulic|traction|electric|mrl|machine[\s-]room[\s-]less|passenger|service|freight|goods|glass|panoramic|straight|\d+))*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"Ladder for Elevator" ends with the noun but is not an elevator.</summary>
    private static readonly Regex TransportPartName = new(
        @"(?<![a-z])(?:door|doors|for|of|to|at)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>An accessory is a part whatever its position: "Call Button - Elevator" is not an elevator.</summary>
    private static readonly Regex TransportAccessoryName = new(
        @"(?<![a-z])(?:call[\s_-]*button|buttons?|control[\s_-]*panels?|hall[\s_-]*lanterns?|hand[\s_-]*rails?|indicators?|displays?|ladders?"
        + @"|balustrades?|counter[\s_-]*weights?)(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsTransportMappingCategory(int? categoryId) =>
        categoryId is VerticalCirculationCategoryId or SpecialityEquipmentCategoryId or GenericModelCategoryId;

    /// <summary>Whether the current profile writes the element as IfcTransportElement: every element of Vertical Circulation, and
    /// an element of Specialty Equipment or Generic Models that says so in "IfcExportAs" or, without such a parameter, whose family
    /// is named as an elevator or escalator. Other elements of the two categories stay what they were.</summary>
    internal static bool IsTransportElementCurrent(Element element, IReadOnlyDictionary<int, Element> elementsById)
    {
        if (!IsTransportMappingCategory(element.CategoryId)) return false;
        if (element.CategoryId == VerticalCirculationCategoryId) return true;
        Element? type = TransportElementTypeElement(element, elementsById);
        if (DeclaredIfcExportAs(element, type) is { } declared) return IsTransportElementClass(declared.Class);
        string? family = TransportElementFamilyName(element, type);
        return family != null && TransportFamilyName.IsMatch(family)
            && !TransportPartName.IsMatch(family) && !TransportAccessoryName.IsMatch(family);
    }

    /// <summary>OperationType (IFC2X3) or PredefinedType (IFC4) of a transport element and of its type: the value the user set
    /// in "IfcExportAs" or "IfcExportType", else what the family name says, else NOTDEFINED.</summary>
    internal static string ResolveTransportElementTypeCurrent(Element element, IReadOnlyDictionary<int, Element> elementsById)
    {
        Element? type = TransportElementTypeElement(element, elementsById);
        var instanceMapping = InstanceIfcExportAs(element);
        var typeMapping = TypeIfcExportAs(type);
        // The user maps the element to another class, so nothing is derived for it.
        if ((instanceMapping ?? typeMapping) is { } other && !IsTransportElementClass(other.Class)) return "NOTDEFINED";
        // Every value of the instance comes before any of the type, whether it is a suffix of "IfcExportAs" or a field of its own.
        string? declared = instanceMapping?.PredefinedType
            ?? InstanceIfcOverrideText(element, IfcPredefinedTypeParamId, "IfcExportType", "IfcType");
        // A different IFC class on the type cannot supply a transport predefined type.
        if (declared == null && (typeMapping is not { } mapping || IsTransportElementClass(mapping.Class)))
            declared = typeMapping?.PredefinedType
                ?? IfcOverrideText(type, IfcTypePredefinedTypeParamId, "IfcExportType[Type]", "IfcType[Type]", "IfcExportType", "IfcType");
        if (declared != null)
            return TransportElementTypes.FirstOrDefault(value => value.Equals(declared, StringComparison.OrdinalIgnoreCase)) ?? "NOTDEFINED";

        string family = TransportElementFamilyName(element, type) ?? "";
        var words = Regex.Split(family.ToLowerInvariant(), "[^a-z]+");
        // An "Elevator Door" or a call button is no elevator.
        if (TransportPartName.IsMatch(family) || TransportAccessoryName.IsMatch(family)) return "NOTDEFINED";
        bool escalator = words.Contains("escalator") || words.Contains("escalators");
        bool elevator = words.Contains("elevator") || words.Contains("elevators") || words.Contains("lift") || words.Contains("lifts");
        return escalator == elevator ? "NOTDEFINED" : escalator ? "ESCALATOR" : "ELEVATOR";
    }

    /// <summary>The optional OperationType of an IFC2X3 occurrence, unset when not defined.</summary>
    private static string TransportOperationArgument(string transportType) =>
        transportType == "NOTDEFINED" ? "$" : $".{transportType}.";

    private static Element? TransportElementTypeElement(Element element, IReadOnlyDictionary<int, Element> elementsById)
    {
        int typeObjectId = ResolveTypeObjectElementId(element, elementsById, currentProfile: true);
        if (typeObjectId > 0 && typeObjectId != element.Id && elementsById.TryGetValue(typeObjectId, out Element? typeObject))
            return typeObject;
        // Some records link their type only through the master symbol or the resolved TypeId.
        if (element.NativeMasterSymbolId is int masterSymbolId
            && TryGetTransportTypeElement(element, masterSymbolId, elementsById, out typeObject))
            return typeObject;
        return TryGetTransportTypeElement(element, element.TypeId, elementsById, out typeObject) ? typeObject : null;
    }

    private static bool TryGetTransportTypeElement(Element element, int typeId, IReadOnlyDictionary<int, Element> elementsById,
        out Element? type)
    {
        type = null;
        if (typeId <= 0 || typeId == element.Id || !elementsById.TryGetValue(typeId, out Element? candidate)
            || candidate.Id != typeId || candidate.CategoryId != element.CategoryId) return false;
        // A type has no type of its own, or is a validated symbol.
        if (candidate.TypeId > 0 && candidate.TypeId != candidate.Id
            && candidate.NativeIsSymbol != true && candidate.ValidatedIfcTypeObjectName == null) return false;
        type = candidate;
        return true;
    }

    private static string? TransportElementFamilyName(Element element, Element? type)
    {
        if (type?.ValidatedIfcTypeObjectName is { } full && full.IndexOf(':') is > 0 and var separator)
            return full[..separator];
        return string.IsNullOrEmpty(type?.FamilyName) ? element.FamilyName : type.FamilyName;
    }

    /// <summary>"IfcExportAs" of the instance, else of its type; null when unset.</summary>
    private static (string Class, string? PredefinedType)? DeclaredIfcExportAs(Element element, Element? type) =>
        InstanceIfcExportAs(element) ?? TypeIfcExportAs(type);

    private static (string Class, string? PredefinedType)? InstanceIfcExportAs(Element element) =>
        SplitIfcExportAs(InstanceIfcOverrideText(element, IfcExportAsParamId, "IfcExportAs"));

    private static (string Class, string? PredefinedType)? TypeIfcExportAs(Element? type) =>
        SplitIfcExportAs(IfcOverrideText(type, IfcExportTypeAsParamId, "IfcExportAs[Type]", "IfcExportAs"));

    /// <summary>Splits "IfcClass.PREDEFINEDTYPE" at the dot.</summary>
    private static (string Class, string? PredefinedType)? SplitIfcExportAs(string? text)
    {
        if (text == null) return null;
        int dot = text.IndexOf('.');
        return dot < 0 ? (text.Trim(), null) : (text[..dot].Trim(), text[(dot + 1)..].Trim());
    }

    private static bool IsTransportElementClass(string ifcClass) =>
        ifcClass.Equals("IfcTransportElement", StringComparison.OrdinalIgnoreCase)
        || ifcClass.Equals("IfcTransportElementType", StringComparison.OrdinalIgnoreCase);

    /// <summary>The instance value of a built-in override parameter, or its named fallback on a record without
    /// "Export to IFC"; null when "Export to IFC" is By Type, where the settings of the type apply.</summary>
    private static string? InstanceIfcOverrideText(Element element, int builtInId, params string[] names) =>
        element.FirstProductParameterInteger(Element.ProductParameter.ExportToIfc) == 0
            ? null : IfcOverrideText(element, builtInId, names);

    /// <summary>The text of Revit's own parameter, else of the first of the named parameters; empty for a value that is set but
    /// cannot be read, null when nothing is set.</summary>
    private static string? IfcOverrideText(Element? element, int builtInId, params string[] names)
    {
        if (element == null) return null;
        if (element.ReadParameters.FirstOrDefault(p => p.Id == builtInId)?.Value is string { Length: > 0 } builtIn)
            return builtIn;
        foreach (string name in names)
        {
            var result = ExactIfcStringParameterResolver.Resolve(element, name);
            if (result.State != ExactIfcStringParameterState.Absent) return result.Value ?? "";
        }
        return null;
    }
}
