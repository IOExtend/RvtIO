using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

internal sealed partial class SceneParameters
{
    /// <summary>What reinforcement bars, containers and bar types store as parameters (<see cref="RebarReader"/>): the parameter
    /// lists of the elements do not hold it in every layout.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> RebarStoredValues(Element element, bool isType) =>
        _document.RawData.RebarStoredValues?.TryGetValue((uint)element.Id, out var stored) == true
            ? stored.SelectMany(value => RebarValue(element, isType, value)).Concat(isType ? SheetTypeValues(element) : []) : [];

    private int? RebarGroup(Element element) =>
        _document.RawData.RebarStoredValues?.TryGetValue((uint)element.Id, out var stored) == true
            ? stored.FirstOrDefault(value => value.ParameterId == (int)BuiltInParameter.ASSEMBLY_NAME).Value as int? : null;

    private IEnumerable<(int Id, string? Caption, string Text)> RebarValue(Element element, bool isType, StoredRebarValue stored)
    {
        int id = stored.ParameterId;
        int reference = stored.Value is int whole ? whole : -1;
        if (id == (int)BuiltInParameter.HOST_ID_PARAM)
        {
            var host = _document.GetElement(reference);
            // A bar can name the splitter of its host, which names the host.
            if (host != null && RecordClass(host) == "RegenSplitterElem")
                host = host.ReadParameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.HOST_ID_PARAM && IsStored(p))?.Value is int real
                    ? _document.GetElement(real) : null;
            if (host == null) yield break;
            if (HostCategories.GetValueOrDefault(RvtSceneReader.CategoryName(host)) is { } category)
                yield return ((int)BuiltInParameter.REBAR_HOST_CATEGORY, null, category);
            // Revit lists no host mark for a container.
            if (element.RootClassName != "RebarContainer"
                && host.ReadParameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.ALL_MODEL_MARK)?.Value is string { Length: > 0 } mark)
                yield return ((int)BuiltInParameter.REBAR_ELEM_HOST_MARK, null, mark);
            yield break;
        }
        // The group is listed with the assembly members (AssemblyValues).
        if (id == (int)BuiltInParameter.ASSEMBLY_NAME) yield break;
        // The units of bars are not in the shared table: other elements list numbers of these specs that were not compared.
        if (stored.Value is double length && (id > 0 || isType) && IsBarLength(id))
        {
            // the unset sentinel of a length is not a length
            if (IsSetLength(length)) yield return (id, DefinitionOf(id)?.Caption, Number(length * 304.8, "mm"));
            yield break;
        }
        if (id is (int)BuiltInParameter.PHASE_CREATED or (int)BuiltInParameter.PHASE_DEMOLISHED)
        {
            foreach (var phase in id == (int)BuiltInParameter.PHASE_CREATED ? PhaseValues(reference, null) : PhaseValues(null, reference)) yield return phase;
            yield break;
        }
        var parameter = BipHelpers.MakeStoredBipParam(id, stored.Type, Parameter.BoxParsedValue(stored.Value), false, true);
        parameter.FromNativeFields = true;
        if (id > 0)
        {
            if (DefinitionOf(id) is { Caption.Length: > 0 } definition && UserText(parameter, isType) is { } own)
                yield return (id, definition.Caption, own);
            yield break;
        }
        string? text = (BuiltInParameter)id switch
        {
            BuiltInParameter.ALL_MODEL_IMAGE => _document.GetElement(reference) is { Name.Length: > 0 } image
                && image.CategoryId == (int)BuiltInCategory.OST_RasterImages ? image.Name : null,
            BuiltInParameter.MATERIAL_ID_PARAM => reference == -1 ? "<By Category>" : NameOfReference(reference),
            BuiltInParameter.REBAR_BAR_STYLE => _document.GetElement(reference) is { Name.Length: > 0 } style
                && RecordClass(style) == "CategoryElem" ? style.Name : null,
            // Only the stored number of a deformed bar was seen in Revit's output.
            BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE => reference == 0 ? "Deformed" : null,
            // Of the other rows only the texts of a bar and the numbers of its type; the rest belong to parameters listed elsewhere.
            BuiltInParameter.ALL_MODEL_MARK or BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS => stored.Value is string { Length: > 0 } entered ? entered : null,
            BuiltInParameter.NUMBER_PARTITION_PARAM or BuiltInParameter.REBAR_NUMBER or BuiltInParameter.FABRIC_NUMBER => stored.Value as string,
            (BuiltInParameter)RebarReader.SheetMass => stored.Value is double mass ? Number(mass, "kg") : null,
            (BuiltInParameter)RebarReader.MajorWires or (BuiltInParameter)RebarReader.MinorWires => Count(reference),
            // the one layout seen
            (BuiltInParameter)RebarReader.MajorLayoutPattern or (BuiltInParameter)RebarReader.MinorLayoutPattern => reference == 0 ? "Actual Spacing" : null,
            (BuiltInParameter)RebarReader.MajorWireType or (BuiltInParameter)RebarReader.MinorWireType =>
                _document.GetElement(reference) is { Name.Length: > 0 } wire && RecordClass(wire) == "FabricWireType" ? wire.Name : null,
            _ => isType && stored.Type is StorageType.String or StorageType.Double && stored.Value is not ""
                ? BuiltInText(element, parameter, isType, hasPhase: false, isExact: true) : null,
        };
        if (text != null) yield return (id, null, text);
    }

    /// <summary>What follows from the stored fields of a fabric sheet type: the sheet without its overhangs and the mass per area.</summary>
    private IEnumerable<(int Id, string? Caption, string Text)> SheetTypeValues(Element element)
    {
        double? Stored(int id) => StoredRebar(element.Id, id);
        if (Stored(RebarReader.OverallLength) is not { } length || Stored(RebarReader.OverallWidth) is not { } width) yield break;
        if (Stored(RebarReader.MajorStart) is { } majorStart && Stored(RebarReader.MajorEnd) is { } majorEnd)
            yield return (SheetLength, null, Number((length - majorStart - majorEnd) * 304.8, "mm"));
        if (Stored(RebarReader.MinorStart) is { } minorStart && Stored(RebarReader.MinorEnd) is { } minorEnd)
            yield return (SheetWidth, null, Number((width - minorStart - minorEnd) * 304.8, "mm"));
        if (Stored(RebarReader.SheetMass) is { } mass && length > 0 && width > 0)
            yield return (SheetMassPerArea, null, Number(mass / (length * width * Foot * Foot), "kg/m²"));
        // compared in this release only
        if (Release != 2022) yield break;
        // The wires of one direction per length across them: the section of the type's wire over its spacing.
        foreach (var (area, wire, spacing, layout) in new[]
            { (MajorArea, RebarReader.MajorWireType, MajorSpacing, RebarReader.MajorLayoutPattern),
              (MinorArea, RebarReader.MinorWireType, MinorSpacing, RebarReader.MinorLayoutPattern) })
            // the one layout seen, whose wires stand at the spacing
            if (StoredWhole(element.Id, layout) == 0 && Stored(spacing) is > 0 and double apart
                && StoredWhole(element.Id, wire) is int type && StoredRebar(type, (int)BuiltInParameter.REBAR_BAR_DIAMETER) is { } diameter)
                // feet of steel section per foot to cm² per metre
                yield return (area, null, Number(Math.PI * diameter * diameter / 4 / apart * Foot * 10000, "cm²/m"));
        // a sheet without a material of its own, the one case seen
        if (StoredWhole(element.Id, (int)BuiltInParameter.MATERIAL_ID_PARAM) == -1)
            yield return (PhysicalMaterialAsset, null, "Unassigned");
    }

    private const int SheetLength = -1017608, SheetWidth = -1017615, SheetMassPerArea = -1017624, MajorSpacing = -1017613,
        MinorSpacing = -1017620, MajorArea = -1017622, MinorArea = -1017623, PhysicalMaterialAsset = -1017602;

    private int? StoredWhole(int element, int id) =>
        _document.RawData.RebarStoredValues?.TryGetValue((uint)element, out var stored) == true
            ? stored.FirstOrDefault(value => value.ParameterId == id).Value as int? : null;

    private double? StoredRebar(int element, int id) =>
        _document.RawData.RebarStoredValues?.TryGetValue((uint)element, out var stored) == true
            ? stored.FirstOrDefault(value => value.ParameterId == id).Value as double? : null;

    private bool IsBarLength(int id)
    {
        string? spec = null;
        if (id > 0) spec = DefinitionOf(id) is { Caption.Length: > 0 } definition ? definition.Spec : null;
        else if (ApiParameterDefinitions.TryGet(id, out _, out _, out string builtIn)) spec = builtIn;
        return spec != null && UnitSchemaEvaluator.DisplayNameKey(spec)
            is "autodesk.spec.aec.structural:barDiameter" or "autodesk.spec.aec.structural:reinforcementLength"
                or "autodesk.spec.aec.structural:reinforcementSpacing";
    }

    // The singular Revit shows for the category of a host, for the categories seen in its output.
    private static readonly Dictionary<string, string> HostCategories = new(StringComparer.Ordinal)
    {
        ["Floors"] = "Floor",
        ["Parts"] = "Part",
        ["Structural Columns"] = "Structural Column",
    };
}
