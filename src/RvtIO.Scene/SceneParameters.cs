using System.Globalization;
using IOScene;
using RvtIO.BuiltIns;
#if !RVTIO_NATIVE_CORE
using RvtIO.Compact;
#endif
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

/// <summary>The parameters of the elements of a document as Revit's properties show them: the caption and the text.</summary>
/// <remarks>Only a value the file stores, or one the reader derives exactly from what it stores, is written, and only where its text is
/// known. The reader also holds estimates and defaults, which are often the value Revit shows and sometimes not.</remarks>
internal sealed class SceneParameters
{
    private readonly RvtDocument _document;

    internal SceneParameters(RvtDocument document)
    {
        _document = document;
#if !RVTIO_NATIVE_CORE
        _gate = CompactValueGate.ForLayout(document.RawData.GeometryUndecoded);
#endif
    }

#if RVTIO_NATIVE_CORE
    // The build without the export layers has no tables of them: fewer parameters, and the captions of the API definitions.
    private static bool IsIfcParameter(int id) => false;
    private static IEnumerable<(int Id, string Label, string Text)> IfcParameters(Element element) => [];
    private static bool IsGivenExactly(string recordClass, int id) => false;
    private static string? Label(int id) => ApiParameterDefinitions.TryGet(id, out string name, out _, out _) ? name : null;
#else
    // Without the file: indexing it would read the parameters of every element back from the archive.
    private readonly CompactIfcParameters _ifc = new();
    private readonly CompactValueGate _gate;

    private static bool IsIfcParameter(int id) => CompactIfcParameters.OwnedIds.Contains(id);
    private IEnumerable<(int Id, string Label, string Text)> IfcParameters(Element element) =>
        _ifc.GetEntries(element).Select(entry => (entry.Id, entry.Property.Label, entry.Property.Value));
    private bool IsGivenExactly(string recordClass, int id) => _gate.Of(recordClass, id) == CompactValueGate.Source.Derived;
    private static string? Label(int id) =>
        CompactLabels.TryGetLabels(id, out _, out string label) || CompactLabels.TryGetParameterLabel(id, out label) ? label : null;
#endif

    private static string? RecordClass(Element element) => element.NativeRootClassName
        ?? (element.NativeRecordClass is int tag && TfBlockDeserializer.TryGetClass(tag, out var schema) ? schema.Name : null);

    /// <summary>The parameters of an element, or of a type when <paramref name="isType"/>.</summary>
    /// <param name="element">The element.</param>
    /// <param name="isType">The element is the type of others.</param>
    internal List<SceneProperty> Read(Element element, bool isType)
    {
        var properties = new List<SceneProperty>();
        void Add(int id, string name, string text) => properties.Add(new SceneProperty
        {
            Name = name,
            Key = id < 0 ? "revit:bip:" + id.ToString(CultureInfo.InvariantCulture) : null,
            Value = SceneValue.FromText(text),
        });

        // Built-in parameters can share a caption and a text, and each has its own key. Only a repeated entry of one of them is left out.
        var written = new HashSet<(int Id, string Text)>();
        // The built-in entries written from the parameter list; the IFC entries repeat an authored operation.
        HashSet<int>? writtenBuiltIns = null;

        string? recordClass = RecordClass(element);
        var parameters = element.ReadParameters.ToList();
        bool hasPhase = parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.PHASE_CREATED, HasRevitValue: true } && IsStored(parameter));
        Dictionary<int, int>? builtInCounts = null;
        int BuiltInCount(int id)
        {
            if (builtInCounts == null)
            {
                builtInCounts = new();
                foreach (var other in parameters)
                    if (other.Id < 0) builtInCounts[other.Id] = builtInCounts.GetValueOrDefault(other.Id) + 1;
            }
            return builtInCounts.GetValueOrDefault(id);
        }
        foreach (var parameter in parameters)
        {
            if (IsIfcParameter(parameter.Id) && parameter.Value is not string)
                continue;
            if (Caption(parameter) is not { } caption) continue;
            string? text;
            if (parameter.Id < 0)
            {
                // Only a number, integer or reference of the file uses IsExact; strings and unset values have a text of their own.
                bool needsExact = parameter.StorageType != StorageType.String
                    && !Parameter.IsTypeElementIdParameter(parameter.Id) && parameter.HasRevitValue;
                bool isExact = needsExact && (IsStored(parameter)
                    || !isType && !parameter.ReplacesNativeFields && BuiltInCount(parameter.Id) == 1 && IsDerived(element, recordClass, parameter.Id));
                text = BuiltInText(parameter, isType, hasPhase, isExact);
            }
            else
                text = UserText(parameter, isType);
            if (text is { } && (parameter.Id > 0 || parameter.StorageType == StorageType.String || written.Add((parameter.Id, text))))
            {
                Add(parameter.Id, caption, text);
                if (parameter.Id < 0) (writtenBuiltIns ??= []).Add(parameter.Id);
            }
        }
        foreach (var (id, label, value) in IfcParameters(element))
        {
            if (writtenBuiltIns?.Contains(id) == true) continue;
            string text = id switch
            {
                // No entry where the file stores the choice of the user, whose text is not known.
                (int)BuiltInParameter.IFC_EXPORT_ELEMENT => "By Type",
                (int)BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE => "Default",
                _ => value,
            };
            if (text.Length > 0) Add(id, label, text);
        }
        return properties;
    }

    /// <summary>The caption Revit shows, else the name the reader has; null for a parameter of the file whose name is not known.</summary>
    private string? Caption(Parameter parameter)
    {
        int id = parameter.Id;
        if (id < 0)
            return id switch
            {
                (int)BuiltInParameter.IFC_EXPORT_ELEMENT_AS => "Export to IFC As",
                // The captions were observed before Revit renamed these two; they say OmniClass.
                (int)BuiltInParameter.OMNICLASS_CODE => "Classification Number",
                (int)BuiltInParameter.OMNICLASS_DESCRIPTION => "Classification Title",
                _ when Label(id) is { Length: > 0 } label => label,
                _ => parameter.DefinitionName ?? id.ToString(CultureInfo.InvariantCulture),
            };
        if (DefinitionOf(id) is { Caption.Length: > 0 } definition) return definition.Caption;
        // The reader falls back to the id of the definition ("revit.local.family:...").
        return parameter.DefinitionName is { } own && !own.StartsWith("revit.local.", StringComparison.Ordinal) ? own : null;
    }

    private UserParameterDefinition? DefinitionOf(int id) =>
        _document.RawData.UserParameters?.TryGetDefinition(id, out var definition) == true ? definition : null;

    /// <summary>The text of a shared, project or family parameter.</summary>
    private string? UserText(Parameter parameter, bool isType)
    {
        var definition = DefinitionOf(parameter.Id);
        // Revit shows a material parameter without a material as the material of the category.
        if (definition is { Storage: StorageType.ElementId, Spec: { } reference } && UnitSchemaEvaluator.DisplayNameKey(reference) == MaterialSpec
            && parameter.Value is -1 && !(isType && definition.Instance == true)) return "<By Category>";
        if (!parameter.HasRevitValue) return null;
        return parameter.StorageType switch
        {
            StorageType.ElementId => Reference(parameter),
            StorageType.Integer when definition?.IsYesNo == true && parameter.Value is int flag => flag != 0 ? "Yes" : "No",
            StorageType.Double when definition?.Spec is { } spec && parameter.Value is double value => Measure(value, spec) ?? RvtSceneReader.DisplayText(parameter),
            _ => RvtSceneReader.DisplayText(parameter),
        };
    }

    private string? BuiltInText(Parameter parameter, bool isType, bool hasPhase, bool isExact)
    {
        if (parameter.StorageType == StorageType.String) return parameter.HasRevitValue ? parameter.Value as string : null;
        // The file names its types and references by id; the names of the type are in the scene element.
        if (Parameter.IsTypeElementIdParameter(parameter.Id)) return parameter.SourceElementId;
        if (!parameter.HasRevitValue)
            return IsStored(parameter) && parameter is { StorageType: StorageType.ElementId, Value: -1 } ? parameter.Id switch
            {
                (int)BuiltInParameter.PHASE_DEMOLISHED when hasPhase => "None",
                (int)BuiltInParameter.WALL_HEIGHT_TYPE when !isType => "Unconnected",
                _ => null,
            } : null;
        if (!isExact) return parameter.SourceElementId;
        ApiParameterDefinitions.TryGet(parameter.Id, out _, out _, out string spec);
        return parameter.StorageType switch
        {
            StorageType.Double when parameter.Value is double value => Measure(value, spec),
            StorageType.Integer when parameter.Value is int value => UnitSchemaEvaluator.DisplayNameKey(spec) switch
            {
                BoolSpec => value != 0 ? "Yes" : "No",
                IntegerSpec => value.ToString(CultureInfo.InvariantCulture),
                _ => Choices.GetValueOrDefault((parameter.Id, value)),
            },
            StorageType.ElementId => Reference(parameter),
            _ => null,
        };
    }

    private static bool IsStored(Parameter parameter) => (parameter.FromNativeFields || parameter.EqualsNativeFields) && !parameter.ReplacesNativeFields;

    /// <summary>Whether the reader derives the value of an element, which no field of the file holds, exactly.</summary>
    private bool IsDerived(Element element, string? recordClass, int id)
    {
        if (recordClass == null) return false;
        // The second reference and computed wall height are legacy fallbacks, not either authored constraint.
        if (id is (int)BuiltInParameter.WALL_HEIGHT_TYPE or (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM) return false;
        if (element.SillLevelUnknown && id is (int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM
            or (int)BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM) return false;
        if (recordClass == "SWall")
            // An attachment is known only where the record that tells it was read; the reader's default is No.
            return id == (int)BuiltInParameter.CURVE_ELEM_LENGTH || id == (int)BuiltInParameter.WALL_TOP_IS_ATTACHED && element.SerializedWallJoinedToTop != null
                || IsGivenExactly(recordClass, id);
        if (!IsGivenExactly(recordClass, id)) return false;
        // The compact export takes these of a family instance from its solids and its stored fields; only the area of a system panel
        // is the one the reader holds.
        return recordClass != "FamilyInstance" || id switch
        {
            (int)BuiltInParameter.HOST_VOLUME_COMPUTED or (int)BuiltInParameter.SCHEDULE_LEVEL_PARAM => false,
            (int)BuiltInParameter.HOST_AREA_COMPUTED => element.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels
                && _document.GetTypeElement(element) is { } type && RecordClass(type) == "SysPanelFamSym",
            _ => true,
        };
    }

    private string? Reference(Parameter parameter)
    {
        if (parameter.Value is not int id) return parameter.SourceElementId;
        // A negative id is a choice of Revit, not an element.
        if (Choices.TryGetValue((parameter.Id, id), out string? choice)) return choice;
        if ((parameter.Id == (int)BuiltInParameter.MULLION_PROFILE ? NameOfFamilyType(id) : NameOfReference(id)) is not { } name) return parameter.SourceElementId;
        return parameter.Id == (int)BuiltInParameter.WALL_HEIGHT_TYPE ? "Up to level: " + name : name;
    }

    /// <summary>The names the type and its family store themselves, which the reader joins with a colon alone; a name can hold a colon.</summary>
    private string? NameOfFamilyType(int id) =>
        _document.GetElement(id) is { ValidatedIfcTypeObjectName: { } full, ValidatedIfcTypeOwnName: { Length: > 0 } type } && full.EndsWith(":" + type, StringComparison.Ordinal)
            ? $"{full[..^(type.Length + 1)]} : {type}" : null;

    /// <summary>The name of a referenced level, material or phase; null for any other element, whose text in Revit is not known.</summary>
    private string? NameOfReference(int id) => _document.GetElement(id) is { } element && (element.CategoryId switch
    {
        // The name of the element can be the one of its appearance.
        (int)BuiltInCategory.OST_Materials => element.SerializedMaterialName,
        (int)BuiltInCategory.OST_Levels or (int)BuiltInCategory.OST_Phases => element.Name,
        _ => null,
    }) is { Length: > 0 } name ? name : null;

    private const string BoolSpec = "autodesk.spec:spec.bool";
    private const string IntegerSpec = "autodesk.spec:spec.int64";
    private const string MaterialSpec = "autodesk.spec.aec:material";

    /// <summary>The value in the metric unit of its spec, as Revit's internal unit (feet, else SI) converts to it; null for a spec
    /// whose unit is not listed.</summary>
    private static string? Measure(double value, string? spec) =>
        spec != null && double.IsFinite(value) && Units.TryGetValue(UnitSchemaEvaluator.DisplayNameKey(spec), out var unit) ? Number(value * unit.Factor, unit.Symbol) : null;

    private static string Number(double value, string unit) =>
        string.Create(CultureInfo.InvariantCulture, $"{Rounded(value):0.#########}{(unit.Length > 0 ? " " : "")}{unit}");

    /// <summary>Six significant digits, or a whole number from 100000 on, without the residue of a sum near zero and without a negative zero.</summary>
    private static double Rounded(double value) =>
        (Math.Abs(value) < 1e5 ? Math.Round(double.Parse(value.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), 9) : Math.Round(value)) + 0.0;

    private const double Foot = 0.3048;

    private static readonly Dictionary<string, (double Factor, string Symbol)> Units = new(StringComparer.Ordinal)
    {
        ["autodesk.spec.aec:length"] = (304.8, "mm"),
        ["autodesk.spec.aec.piping:pipeSize"] = (304.8, "mm"),
        ["autodesk.spec.aec:area"] = (Foot * Foot, "m²"),
        ["autodesk.spec.aec:volume"] = (Foot * Foot * Foot, "m³"),
        ["autodesk.spec.aec:angle"] = (180.0 / Math.PI, "°"),
        ["autodesk.spec.aec:number"] = (1, ""),
        ["autodesk.spec.aec.electrical:potential"] = (Foot * Foot, "V"),
        ["autodesk.spec.aec.electrical:current"] = (1, "A"),
        ["autodesk.spec.aec.electrical:power"] = (Foot * Foot, "W"),
        ["autodesk.spec.aec.electrical:wattage"] = (Foot * Foot, "W"),
        ["autodesk.spec.aec.piping:flow"] = (Foot * Foot * Foot * 1000, "L/s"),
        ["autodesk.spec.aec.structural:force"] = (Foot / 1000, "kN"),
    };

    /// <summary>The texts Revit shows for the stored number of a choice, each seen in its output. A number not listed is left out.</summary>
    private static readonly Dictionary<(int Id, int Value), string> Choices = new()
    {
        [((int)BuiltInParameter.FUNCTION_PARAM, 0)] = "Interior",
        [((int)BuiltInParameter.FUNCTION_PARAM, 1)] = "Exterior",
        [((int)BuiltInParameter.FUNCTION_PARAM, 3)] = "Retaining",
        [((int)BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, 0)] = "Non-bearing",
        [((int)BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, 1)] = "Bearing",
        [((int)BuiltInParameter.WALL_CROSS_SECTION, 1)] = "Vertical",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 0)] = "Wall Centerline",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 2)] = "Finish Face: Exterior",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 3)] = "Finish Face: Interior",
        [((int)BuiltInParameter.TYPE_WALL_CLOSURE, 0)] = "By host",
        [((int)BuiltInParameter.STAIRS_RAILING_CONNECTION, 0)] = "Trim",
        [((int)BuiltInParameter.STAIRS_RAILING_ANGLED_CONNECTION, 0)] = "Add Vertical/Horizontal Segments",
        [((int)BuiltInParameter.STAIRS_RAILING_TANGENT_CONNECTION, 2)] = "Extend Rails to Meet",
        [((int)BuiltInParameter.SPACING_LAYOUT_VERT, 1)] = "Fixed Distance",
        [((int)BuiltInParameter.AUTO_JOIN_CONDITION_WALL, 1)] = "Vertical Grid Continuous",
        [((int)BuiltInParameter.ANALYTICAL_DEFINE_THERMAL_PROPERTIES_BY, 1)] = "Schematic Type",
        [((int)BuiltInParameter.MULLION_POSITION, -3)] = "Perpendicular to Face",
        [((int)BuiltInParameter.MULLION_PROFILE, -3)] = "System Mullion Profile: Rectangular",
        [((int)BuiltInParameter.ROOF_EAVE_CUT_PARAM, 33615)] = "Plumb Cut",
    };
}
