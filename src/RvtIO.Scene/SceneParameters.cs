using System.Globalization;
using IOScene;
using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Scene;

/// <summary>The parameters of the elements of a document as Revit's properties show them: the caption and the text.</summary>
/// <remarks>Only a value the file stores, or one the reader derives exactly from what it stores, is written, and only where its text is
/// known. The reader also holds estimates and defaults, which are often the value Revit shows and sometimes not.</remarks>
internal sealed partial class SceneParameters
{
    private readonly RvtDocument _document;
    private readonly HashSet<string>? _sharedText;
    private readonly Dictionary<int, string>? _sharedKeys;

    /// <param name="document">The document.</param>
    /// <param name="shareEqual">Reuse immutable captions, keys and values on scratch reads without sharing mutable properties.</param>
    internal SceneParameters(RvtDocument document, bool shareEqual = false)
    {
        _document = document;
        _sharedText = shareEqual ? new(StringComparer.Ordinal) : null;
        _sharedKeys = shareEqual ? new() : null;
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
        void Add(int id, string name, string text) => properties.Add(Property(id, name, text));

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
        // Only a number, integer or reference of the file uses IsExact; strings and unset values have a text of their own.
        bool IsExact(Parameter parameter) => parameter.StorageType != StorageType.String
            && !Parameter.IsTypeElementIdParameter(parameter.Id) && parameter.HasRevitValue && (IsStored(parameter)
                || !isType && !parameter.ReplacesNativeFields && BuiltInCount(parameter.Id) == 1 && IsDerived(element, recordClass, parameter.Id));
        // Independent justification has a value at each end; Revit then hides the common ones, which the record keeps.
        bool endsJustified = parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.YZ_JUSTIFICATION, Value: 1 } && IsStored(parameter));
        // A column's stored FAMILY_LEVEL_PARAM is suppressed only when the associated level actually lists a Level.
        bool hasListedLevel = parameters.Exists(parameter => parameter is { Id: (int)BuiltInParameter.LEVEL_PARAM, Value: int level } && level > 0
            && Caption(parameter) != null && BuiltInText(element, parameter, isType, hasPhase, IsExact(parameter)) != null);
        // With the values of framing members and those of placed elements and opening types, which have files of their own.
        var derived = Derived(element, isType, recordClass, parameters)
            .Concat(isType ? [] : FramingValues(element, recordClass, parameters))
            .Concat(isType ? [] : ReinforcementValues(element))
            .Concat(PlacedValues(element, isType, recordClass, parameters))
            .Concat(RebarStoredValues(element, isType)).ToList();
        // A displayable stored offset is the one Revit shows; the offset that follows from the placement is only its fallback.
        const int freeHostOffset = (int)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM;
        // Any displayable stored entry of the offset wins, whatever its position in the list; an unset entry is not one.
        if (derived.Exists(value => value.Id == freeHostOffset)
            && parameters.Exists(parameter => parameter.Id == freeHostOffset && IsStored(parameter)
                && IsListed(element, freeHostOffset, hasListedLevel) && Caption(parameter) is not null
                && BuiltInText(element, parameter, isType, hasPhase, IsExact(parameter)) is not null))
            derived.RemoveAll(value => value.Id == freeHostOffset);
        bool hostIsWorkPlane = HostIsWorkPlane(element);
        bool hostOnLevel = !hostIsWorkPlane && element.SerializedHostId is > 0 and var onPlane && PlaneDatum(onPlane) is int planeDatum
            && LevelName(planeDatum) != null && derived.Exists(value => value.Id == (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM);
        // The host of a work plane as "Work Plane", and the place of that row; listed only where the element has no other.
        (int Index, string Name, string Text)? hostPlane = null;
        foreach (var parameter in parameters)
        {
            // Written below; what the reader holds under the same id is a default or an estimate.
            if (derived.Exists(value => value.Id == parameter.Id)) continue;
            if (endsJustified && parameter.Id is (int)BuiltInParameter.Y_JUSTIFICATION or (int)BuiltInParameter.Z_JUSTIFICATION) continue;
            if (IsIfcParameter(parameter.Id) && parameter.Value is not string)
                continue;
            if (!IsListed(element, parameter.Id, hasListedLevel) || Caption(parameter) is not { } caption) continue;
            // A face based instance on a level names the level its "Host" and has no "Work Plane".
            if (parameter.Id == (int)BuiltInParameter.SKETCH_PLANE_PARAM && hostOnLevel) continue;
            if (hostIsWorkPlane && parameter.Id == (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM)
            {
                if (Label((int)BuiltInParameter.SKETCH_PLANE_PARAM) is { } plane && BuiltInText(element, parameter, isType, hasPhase, IsExact(parameter)) is { } host)
                    hostPlane = (properties.Count, plane, host);
                continue;
            }
            string? text = parameter.Id < 0 ? BuiltInText(element, parameter, isType, hasPhase, IsExact(parameter)) : UserText(parameter, isType);
            if (text is { } && (parameter.Id > 0 || parameter.StorageType == StorageType.String || written.Add((parameter.Id, text))))
            {
                Add(parameter.Id, caption, text);
                if (parameter.Id < 0) (writtenBuiltIns ??= []).Add(parameter.Id);
            }
        }
        const int workPlane = (int)BuiltInParameter.SKETCH_PLANE_PARAM;
        if (hostPlane is var (at, hostCaption, hostLabel))
        {
            var row = Property(workPlane, hostCaption, hostLabel);
            if (!properties.Exists(property => property.Key == row.Key))
            {
                properties.Insert(at, row);
                // The host is the work plane: the plane is not also "<not associated>".
                derived.RemoveAll(value => value.Id == workPlane);
            }
        }
        foreach (var (id, caption, text) in derived)
            if ((caption ?? Label(id)) is { Length: > 0 } name) Add(id, name, text);
        // Revit lists only the name of a rebar container type.
        foreach (var (id, label, value) in recordClass == "RebarContainerType" ? [] : IfcParameters(element))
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

    /// <summary>Whether Revit lists a parameter that the reader fills for more elements than have it.</summary>
    private bool IsListed(Element element, int id, bool hasListedLevel) => id switch
    {
        (int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM =>
            (CompactHeaderCategory.Of(element) ?? element.CategoryId) is (int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Windows
            && element.FamilyCurveDriver == FamilyCurveDriverKind.None && FamilyOf(element)?.FamilyInstancesHaveSill == true
            && PlacementAllowsHostHeights(element),
        (int)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM =>
            element.FamilyCurveDriver == FamilyCurveDriverKind.Generic || IsGenericModelOnALine(element)
            || element.FamilyCurveDriver == FamilyCurveDriverKind.None && FamilyOf(element)?.FamilyInstancesHaveHostOffset == true
                && PlacementAllowsHostHeights(element)
                && CompactHeaderCategory.Of(element) != (int)BuiltInCategory.OST_StructuralFoundation,
        // Listed with a symbolic representation of the family (CompactFramingUserData), but not for a brace.
        (int)BuiltInParameter.STRUCTURAL_STICK_SYMBOL_LOCATION =>
            element.NativeStructuralType != BraceType && FamilyOf(element)?.FamilySymbolicRepresentation is not (null or 0),
        // A brace lists no level offsets; the reader fills them for every member on a level.
        (int)BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION or (int)BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION =>
            element.NativeStructuralType != BraceType,
        // The stored flag of a roof soffit reads unset where Revit shows it set.
        (int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING => RecordClass(element) != "RoofSoffit",
        // Up to a level the file keeps the height a wall had without one; Revit shows the one in WallHeight. An opening and a fill store their own.
        (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM => !IsWallUpToLevel(element, RecordClass(element), element.ReadParameters),
        // A wall that fills an opening has no attachment.
        (int)BuiltInParameter.WALL_TOP_IS_ATTACHED or (int)BuiltInParameter.WALL_BOTTOM_IS_ATTACHED
            or (int)BuiltInParameter.WALL_HEIGHT_TYPE => !FillsAnOpening(element),
        // The reader holds a default for every family instance; the ones that have it are in Derived.
        (int)BuiltInParameter.INSTANCE_OFFSET_POS_PARAM => RecordClass(element) != "FamilyInstance",
        // Framing elevations are only written by FramingValues, which checks the project datum and drive line.
        (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP or (int)BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM
            when element.CategoryId == (int)BuiltInCategory.OST_StructuralFraming && RecordClass(element) == "FamilyInstance" => false,
        // A column has a base and a top level; a second "Level" beside the one it is associated with can be either.
        // A stair has a base and a top level and no "Level".
        (int)BuiltInParameter.FAMILY_LEVEL_PARAM => element.SerializedStairElement == null
            && (element.CategoryId is not ((int)BuiltInCategory.OST_Columns or (int)BuiltInCategory.OST_StructuralColumns) || !hasListedLevel),
        _ => !HidesThermalValue(element, id),
    };

    private Element? FamilyOf(Element element) => _document.GetTypeElement(element)?.SymbolFamilyId is int family ? _document.GetElement(family) : null;

    // What the instance itself must be for its sill height and its offset from the host to be listed: not an adaptive component,
    // and, with references, not one that keeps its offset position.
    private static bool PlacementAllowsHostHeights(Element element) => element.InstanceIsAdaptiveComponent != true
        && !(element.InstanceReferenceCount is > 0 && element.InstanceUsesOffsetPosition == true);

    private SceneProperty Property(int id, string name, string text)
    {
        string? key = null;
        if (id < 0 && (_sharedKeys == null || !_sharedKeys.TryGetValue(id, out key)))
        {
            key = "revit:bip:" + id.ToString(CultureInfo.InvariantCulture);
            _sharedKeys?.Add(id, key);
        }
        return new() { Key = key, Name = ShareText(name), Value = SceneValue.FromText(ShareText(text)) };
    }

    private string ShareText(string text)
    {
        if (_sharedText == null) return text;
        if (_sharedText.TryGetValue(text, out var shared)) return shared;
        _sharedText.Add(text);
        return text;
    }

    /// <summary>The caption Revit shows, else the name the reader has; null for a parameter of the file whose name is not known.</summary>
    private string? Caption(Parameter parameter)
    {
        int id = parameter.Id;
        if (id < 0)
            return id switch
            {
                (int)BuiltInParameter.IFC_EXPORT_ELEMENT_AS => "Export to IFC As",
                // Revit renamed these after 2022, and the third in 2027; the labels were observed before.
                (int)BuiltInParameter.OMNICLASS_CODE when Release is 0 or > 2022 => "Classification Number",
                (int)BuiltInParameter.OMNICLASS_DESCRIPTION when Release is 0 or > 2022 => "Classification Title",
                (int)BuiltInParameter.RBS_ELEC_APPARENT_LOAD when Release >= 2027 => "Apparent Power",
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

    private string? BuiltInText(Element element, Parameter parameter, bool isType, bool hasPhase, bool isExact)
    {
        if (isType && parameter.Id == (int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM && element.InstancesHaveStructuralMaterial == true) return null;
        // The exports have a referenced material in place of a stored "<By Category>".
        if (parameter.Id == (int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM && element.StoresMaterialByCategory) return "<By Category>";
        if (parameter.StorageType == StorageType.String) return parameter.HasRevitValue ? parameter.Value as string : null;
        // The file names its types and references by id; the names of the type are in the scene element.
        if (Parameter.IsTypeElementIdParameter(parameter.Id)) return parameter.SourceElementId;
        // The constraints a wall stores in fields of its own are the ones Revit shows; a parameter that an export rule or another
        // parameter store put in their place does not change them.
        int? constraint = parameter.Id == (int)BuiltInParameter.WALL_HEIGHT_TYPE ? element.SerializedUpToLevelId
            : parameter.Id == (int)BuiltInParameter.WALL_BASE_CONSTRAINT ? element.SerializedWallBaseLevelId : null;
        if (constraint is int level) return Reference(parameter, level, SourceId(level));
        if (!parameter.HasRevitValue)
            return parameter is { StorageType: StorageType.ElementId, Value: -1 } ? parameter.Id switch
            {
                // A Revit 2022 record stores the empty phase and connections as well; the reader keeps them beside its own default.
                (int)BuiltInParameter.PHASE_DEMOLISHED => hasPhase && (IsStored(parameter) || element.SerializedDemolishedPhaseId == -1) ? "None" : null,
                (int)BuiltInParameter.STRUCT_CONNECTION_BEAM_START or (int)BuiltInParameter.STRUCT_CONNECTION_BEAM_END
                    or (int)BuiltInParameter.STRUCT_CONNECTION_COLUMN_BASE or (int)BuiltInParameter.STRUCT_CONNECTION_COLUMN_TOP =>
                    element.StructuralConnectionTypes != null ? "None" : null,
                (int)BuiltInParameter.WALL_HEIGHT_TYPE when isType => null,
                // The record of the segment stores that it has no material of its own.
                (int)BuiltInParameter.RBS_PIPE_MATERIAL_PARAM when RecordClass(element) == "RbsPipeCurve" => "<By Category>",
                // A corner mullion has neither a position nor a profile in Revit.
                (int)BuiltInParameter.MULLION_PROFILE when !element.ReadParameters.Any(other => other.Id == (int)BuiltInParameter.MULLION_POSITION) => null,
                // The type of a basic wall holds the fields of the mullions too.
                _ when parameter.Id != (int)BuiltInParameter.MULLION_PROFILE && IsFamilyTypeReference(parameter.Id) && RecordClass(element) != "NewCurtainWallType" => null,
                _ => IsStored(parameter) ? Choices.GetValueOrDefault((parameter.Id, -1)) : null,
            } : null;
        if (!isExact) return parameter.SourceElementId;
        ApiParameterDefinitions.TryGet(parameter.Id, out _, out _, out string spec);
        return parameter.StorageType switch
        {
            StorageType.Double when parameter.Value is double value => Measure(value, spec),
            StorageType.Integer when parameter.Value is int value => UnitSchemaEvaluator.DisplayNameKey(spec) switch
            {
                // Any other number, such as -1, is no answer.
                BoolSpec => value switch { 0 => "No", 1 => "Yes", _ => null },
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
        // A pipe takes these from its stored system connector and from the record of its segment.
        if (recordClass == "RbsPipeCurve" && (BuiltInParameter)id is BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM
                or BuiltInParameter.RBS_PIPE_CLASS_PARAM or BuiltInParameter.RBS_PIPE_MATERIAL_PARAM or BuiltInParameter.RBS_SECTION)
            return true;
        // The second reference and computed wall height are legacy fallbacks, not either authored constraint.
        if (id is (int)BuiltInParameter.WALL_HEIGHT_TYPE or (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM) return false;
        if (element.SillLevelUnknown && id is (int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM
            or (int)BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM) return false;
        if (recordClass == "SWall")
            // An attachment is known only where the record that tells it was read; the reader's default is No.
            return id == (int)BuiltInParameter.CURVE_ELEM_LENGTH || id == (int)BuiltInParameter.WALL_TOP_IS_ATTACHED && element.SerializedWallJoinedToTop != null
                || id == (int)BuiltInParameter.WALL_BOTTOM_IS_ATTACHED && element.SerializedWallJoinedToBase != null
                || IsGivenExactly(recordClass, id);
        // A curved wall's base attachment is verified in the same record; its length is not derived, so only this flag is.
        if (recordClass == "ArcWall" && id == (int)BuiltInParameter.WALL_BOTTOM_IS_ATTACHED && element.SerializedWallJoinedToBase != null) return true;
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

    private string? Reference(Parameter parameter) =>
        parameter.Value is int id ? Reference(parameter, id, parameter.SourceElementId) : parameter.SourceElementId;

    /// <summary>The text of a reference to <paramref name="id"/>. Where that element has none it is <paramref name="sourceId"/>, the
    /// id of the same element in the file.</summary>
    private string? Reference(Parameter parameter, int id, string? sourceId)
    {
        // A negative id is a choice of Revit, not an element.
        if (Choices.TryGetValue((parameter.Id, id), out string? choice)) return choice;
        bool top = parameter.Id == (int)BuiltInParameter.WALL_HEIGHT_TYPE;
        string? name;
        if (top || parameter.Id == (int)BuiltInParameter.WALL_BASE_CONSTRAINT)
        {
            var target = _document.GetElement(id);
            // A known non-level, or an element stored without a category (-1), is not a constraint; a target that was not read, or whose
            // category was not, can still have a source id.
            int? category = target?.CategoryId ?? target?.NativeHeaderCategoryId;
            if (category is not (null or (int)BuiltInCategory.OST_Levels)) return null;
            name = category != null && target is { Name.Length: > 0 } ? target.Name : null;
        }
        else name = IsFamilyTypeReference(parameter.Id) ? NameOfFamilyType(id) : NameOfReference(id);
        if (name == null) return sourceId;
        return top ? "Up to level: " + name : name;
    }

    /// <summary>The id of an element in the file as text, where it differs from the key of the document; else null.</summary>
    private string? SourceId(int key) => _document.RawData.GetSourceElementId(key) is var id && id != key
        ? id.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>The profile of a mullion type, and the panel and the mullions of a curtain wall type.</summary>
    private static bool IsFamilyTypeReference(int id) => (BuiltInParameter)id is BuiltInParameter.MULLION_PROFILE or BuiltInParameter.AUTO_PANEL_WALL
        or BuiltInParameter.AUTO_MULLION_INTERIOR_VERT or BuiltInParameter.AUTO_MULLION_INTERIOR_HORIZ
        or BuiltInParameter.AUTO_MULLION_BORDER1_VERT or BuiltInParameter.AUTO_MULLION_BORDER1_HORIZ
        or BuiltInParameter.AUTO_MULLION_BORDER2_VERT or BuiltInParameter.AUTO_MULLION_BORDER2_HORIZ;

    /// <summary>The names the type and its family store themselves, which the reader joins with a colon alone; a name can hold a colon.</summary>
    private string? NameOfFamilyType(int id) => _document.GetElement(id) switch
    {
        { ValidatedIfcTypeObjectName: { } full, ValidatedIfcTypeOwnName: { Length: > 0 } type } when full.EndsWith(":" + type, StringComparison.Ordinal)
            => $"{full[..^(type.Length + 1)]} : {type}",
        // A wall type that fills the cells of a curtain wall has no family element; its system family names it.
        { ValidatedSystemFamilyName: { Length: > 0 } family, Name: { Length: > 0 } type } => $"{family} : {type}",
        _ => null,
    };

    /// <summary>The name of a referenced level, material or phase; null for any other element, whose text in Revit is not known.</summary>
    private string? NameOfReference(int id) => _document.GetElement(id) is { } element && (element.CategoryId switch
    {
        // The name of the element can be the one of its appearance.
        (int)BuiltInCategory.OST_Materials => element.SerializedMaterialName,
        (int)BuiltInCategory.OST_Levels or (int)BuiltInCategory.OST_Phases or (int)BuiltInCategory.OST_PipeSegments
            or (int)BuiltInCategory.OST_PipeSchedules or (int)BuiltInCategory.OST_PipingSystem => element.Name,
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
        ["autodesk.spec.aec.electrical:apparentPower"] = (Foot * Foot, "VA"),
        ["autodesk.spec.aec.structural:force"] = (Foot / 1000, "kN"),
        ["autodesk.spec.aec.structural:sectionProperty"] = (30.48, "cm"),
        ["autodesk.spec.aec.structural:sectionArea"] = (30.48 * 30.48, "cm²"),
        ["autodesk.spec.aec.structural:sectionModulus"] = (30.48 * 30.48 * 30.48, "cm³"),
        ["autodesk.spec.aec.structural:momentOfInertia"] = (30.48 * 30.48 * 30.48 * 30.48, "cm⁴"),
        ["autodesk.spec.aec.structural:reinforcementVolume"] = (30.48 * 30.48 * 30.48, "cm³"),
        ["autodesk.spec.aec.structural:surfaceAreaPerUnitLength"] = (Foot, "m²/m"),
        ["autodesk.spec.aec.structural:weightPerUnitLength"] = (1 / 9.80665, "kgf/m"),
        ["autodesk.spec.aec.energy:heatTransferCoefficient"] = (1, "W/(m²·K)"),
        ["autodesk.spec.aec.piping:roughness"] = (304.8, "mm"),
        ["autodesk.spec.aec.piping:slope"] = (100, "%"),
        // No insulation thickness: a pipe or duct stores zero also where an insulation element wraps it.
        ["autodesk.spec.aec.structural:moment"] = (Foot * Foot / 1000, "kN·m"),
        ["autodesk.spec.aec.structural:massPerUnitLength"] = (1 / Foot, "kg/m"),
        ["autodesk.spec.measurable:currency"] = (1, ""),
    };

    /// <summary>The texts Revit shows for the stored number of a choice, each seen in its output. A number not listed is left out.</summary>
    private static readonly Dictionary<(int Id, int Value), string> Choices = new()
    {
        // Revit shows this color as its number; white is the only one seen.
        [((int)BuiltInParameter.FBX_LIGHT_COLOR_FILTER, 16777215)] = "16777215",
        [((int)BuiltInParameter.FUNCTION_PARAM, 0)] = "Interior",
        [((int)BuiltInParameter.FUNCTION_PARAM, 1)] = "Exterior",
        [((int)BuiltInParameter.FUNCTION_PARAM, 3)] = "Retaining",
        [((int)BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, 0)] = "Non-bearing",
        [((int)BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, 1)] = "Bearing",
        [((int)BuiltInParameter.WALL_CROSS_SECTION, 1)] = "Vertical",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 0)] = "Wall Centerline",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 2)] = "Finish Face: Exterior",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 3)] = "Finish Face: Interior",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 4)] = "Core Face: Exterior",
        [((int)BuiltInParameter.WALL_KEY_REF_PARAM, 5)] = "Core Face: Interior",
        [((int)BuiltInParameter.TYPE_WALL_CLOSURE, 0)] = "By host",
        [((int)BuiltInParameter.STAIRSTYPE_HAS_LEFT_SUPPORT, 0)] = "None",
        [((int)BuiltInParameter.STAIRSTYPE_HAS_LEFT_SUPPORT, 1)] = "Stringer (Closed)",
        [((int)BuiltInParameter.STAIRSTYPE_HAS_RIGHT_SUPPORT, 0)] = "None",
        [((int)BuiltInParameter.STAIRSTYPE_HAS_RIGHT_SUPPORT, 1)] = "Stringer (Closed)",
        [((int)BuiltInParameter.STAIRS_RAILING_CONNECTION, 0)] = "Trim",
        [((int)BuiltInParameter.STAIRS_RAILING_CONNECTION, 1)] = "Weld",
        [((int)BuiltInParameter.STAIRS_RAILING_ANGLED_CONNECTION, 0)] = "Add Vertical/Horizontal Segments",
        [((int)BuiltInParameter.STAIRS_RAILING_TANGENT_CONNECTION, 2)] = "Extend Rails to Meet",
        [((int)BuiltInParameter.SPACING_LAYOUT_VERT, 0)] = "None",
        [((int)BuiltInParameter.SPACING_LAYOUT_VERT, 1)] = "Fixed Distance",
        [((int)BuiltInParameter.SPACING_LAYOUT_VERT, 3)] = "Maximum Spacing",
        [((int)BuiltInParameter.SPACING_LAYOUT_HORIZ, 0)] = "None",
        [((int)BuiltInParameter.SPACING_LAYOUT_HORIZ, 1)] = "Fixed Distance",
        [((int)BuiltInParameter.SPACING_LAYOUT_HORIZ, 3)] = "Maximum Spacing",
        // The stored justification counts along each grid's own direction: the two grids use different numbers.
        [((int)BuiltInParameter.SPACING_JUSTIFICATION_HORIZ, 1)] = "Beginning",
        [((int)BuiltInParameter.SPACING_JUSTIFICATION_VERT, 4)] = "Beginning",
        [((int)BuiltInParameter.SPACING_JUSTIFICATION_VERT, 2)] = "Center",
        [((int)BuiltInParameter.SPACING_JUSTIFICATION_VERT, 5)] = "End",
        [((int)BuiltInParameter.AUTO_JOIN_CONDITION_WALL, 0)] = "Not Defined",
        [((int)BuiltInParameter.AUTO_JOIN_CONDITION_WALL, 1)] = "Vertical Grid Continuous",
        [((int)BuiltInParameter.AUTO_JOIN_CONDITION_WALL, 4)] = "Border and Horizontal Grid Continuous",
        [((int)BuiltInParameter.ANALYTICAL_DEFINE_THERMAL_PROPERTIES_BY, 0)] = "Building Type",
        [((int)BuiltInParameter.ANALYTICAL_DEFINE_THERMAL_PROPERTIES_BY, 1)] = "Schematic Type",
        [((int)BuiltInParameter.STRUCTURAL_SECTION_SHAPE, 0)] = "Not Defined",
        [((int)BuiltInParameter.STRUCTURAL_SECTION_SHAPE, 14)] = "Rectangular HSS",
        [((int)BuiltInParameter.STRUCTURAL_SECTION_SHAPE, 31)] = "Rectangle",
        [((int)BuiltInParameter.MULLION_POSITION, -3)] = "Perpendicular to Face",
        [((int)BuiltInParameter.MULLION_PROFILE, -3)] = "System Mullion Profile: Rectangular",
        [((int)BuiltInParameter.MULLION_PROFILE, -1)] = "Default",
        [((int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, -1)] = "<By Category>",
        [((int)BuiltInParameter.AUTO_MULLION_INTERIOR_VERT, -1)] = "None",
        [((int)BuiltInParameter.AUTO_MULLION_INTERIOR_HORIZ, -1)] = "None",
        [((int)BuiltInParameter.AUTO_MULLION_BORDER1_VERT, -1)] = "None",
        [((int)BuiltInParameter.AUTO_MULLION_BORDER1_HORIZ, -1)] = "None",
        [((int)BuiltInParameter.AUTO_MULLION_BORDER2_VERT, -1)] = "None",
        [((int)BuiltInParameter.AUTO_MULLION_BORDER2_HORIZ, -1)] = "None",
        [((int)BuiltInParameter.WALL_HEIGHT_TYPE, -1)] = "Unconnected",
        [((int)BuiltInParameter.ROOF_EAVE_CUT_PARAM, 33615)] = "Plumb Cut",
        [((int)BuiltInParameter.ROOF_EAVE_CUT_PARAM, 33618)] = "Two Cut - Square",
        [((int)BuiltInParameter.ROOF_EAVE_CUT_PARAM, 33619)] = "Two Cut - Plumb",
        [((int)BuiltInParameter.Z_JUSTIFICATION, 0)] = "Top",
        [((int)BuiltInParameter.Z_JUSTIFICATION, 2)] = "Origin",
        [((int)BuiltInParameter.Z_JUSTIFICATION, 3)] = "Bottom",
        [((int)BuiltInParameter.Y_JUSTIFICATION, 0)] = "Left",
        [((int)BuiltInParameter.Y_JUSTIFICATION, 2)] = "Origin",
        [((int)BuiltInParameter.Y_JUSTIFICATION, 3)] = "Right",
        [((int)BuiltInParameter.YZ_JUSTIFICATION, 0)] = "Uniform",
        [((int)BuiltInParameter.YZ_JUSTIFICATION, 1)] = "Independent",
        [((int)BuiltInParameter.INSTANCE_STRUCT_USAGE_PARAM, 0)] = "Other",
        [((int)BuiltInParameter.INSTANCE_STRUCT_USAGE_PARAM, 3)] = "Girder",
        [((int)BuiltInParameter.INSTANCE_STRUCT_USAGE_PARAM, 4)] = "Joist",
        [((int)BuiltInParameter.INSTANCE_STRUCT_USAGE_PARAM, 6)] = "Other",
        [((int)BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_TYPE, 1)] = "Distance",
        [((int)BuiltInParameter.STRUCTURAL_BEAM_START_ATTACHMENT_TYPE, 4)] = "End Elevation",
        [((int)BuiltInParameter.STRUCTURAL_BEAM_END_ATTACHMENT_TYPE, 1)] = "Distance",
        [((int)BuiltInParameter.STRUCTURAL_BEAM_END_ATTACHMENT_TYPE, 4)] = "End Elevation",
        [((int)BuiltInParameter.STRUCTURAL_STICK_SYMBOL_LOCATION, 0)] = "Center of Geometry",
        [((int)BuiltInParameter.STRUCTURAL_STICK_SYMBOL_LOCATION, 1)] = "Top of Geometry",
        [((int)BuiltInParameter.STRUCTURAL_STICK_SYMBOL_LOCATION, 3)] = "Location Line",
        [((int)BuiltInParameter.SLANTED_COLUMN_TYPE_PARAM, 0)] = "Vertical",
        [((int)BuiltInParameter.COLUMN_TOP_ATTACH_JUSTIFICATION_PARAM, 0)] = "Minimum Intersection",
        [((int)BuiltInParameter.COLUMN_TOP_ATTACH_JUSTIFICATION_PARAM, 2)] = "Maximum Intersection",
        [((int)BuiltInParameter.STAIRS_TRISERTYPE_RISER_TREAD_CONNECTION, 0)] = "Extend Riser Behind Tread",
        [((int)BuiltInParameter.STAIRS_TRISERTYPE_RISER_TREAD_CONNECTION, 1)] = "Extend Tread Under Riser",
        [((int)BuiltInParameter.RAMP_ATTR_SHAPE, 1)] = "Solid",
        [((int)BuiltInParameter.RBS_PIPE_FLOW_STATE_PARAM, 0)] = "Laminar",
        [((int)BuiltInParameter.RBS_CURVE_VERT_OFFSET_PARAM, 0)] = "Middle",
        [((int)BuiltInParameter.RBS_CURVE_VERT_OFFSET_PARAM, 1)] = "Bottom",
        [((int)BuiltInParameter.RBS_CURVE_HOR_OFFSET_PARAM, 0)] = "Center",
        [((int)BuiltInParameter.ROOF_RAFTER_OR_TRUSS_PARAM, 0)] = "Truss",
        [((int)BuiltInParameter.RBS_ELEC_CIRCUIT_NUMBERING_TYPE, 1)] = "Default",
        [((int)BuiltInParameter.STAIRS_RUNTYPE_UNDERSIDE_SURFACE_TYPE, 1)] = "Smooth",
        [((int)BuiltInParameter.STAIRS_TRISERTYPE_NOSING_PLACEMENT, 0)] = "Front Only",
        [((int)BuiltInParameter.STAIRS_TRISERTYPE_NOSING_PROFILE, -1)] = "Default",
        [((int)BuiltInParameter.STAIRS_TRISERTYPE_TREAD_PROFILE, -1)] = "Default",
        [((int)BuiltInParameter.STAIRS_TRISERTYPE_RISER_PROFILE, -1)] = "Default",
    };
}
