using System.Globalization;
using RvtIO.Internal;

namespace RvtIO.Parsing;

/// <summary>
/// Turns the walk of an element block of a 64-bit-id file (<see cref="WideBlockWalker"/>) into the record the downstream
/// rules read (<see cref="TfBlockDeserializer.NativeParams"/>): the four parameter stores, the family parameter records
/// (NamedParam), the captured fields under their "Declaring:Name" keys and the cell classes.
/// The keys and class tags of that record are the ones of the Revit 2022 tables the rules were written against
/// ("160:m_styleSymbolId", class tag 127 for a rectangular duct profile ...). A class of the file is translated to its 2022
/// number by NAME, and only when the 2022 class declares a field of that name; a field or class tag without a 2022
/// counterpart is left out (the rules then see "not decoded"), never guessed.
/// </summary>
internal sealed partial class WideNativeParams
{
    private static readonly string[] StoreNames = ["ParamValueSetDouble", "ParamValueSetInt", "ParamValueSetAString", "ParamValueSetElementId"];
    internal static readonly string[] StoreRowClasses = ["ParamValueDouble", "ParamValueInt", "ParamValueAString", "ParamValueElementId"];

    /// <summary>The text fields that hold the own name of an element, as "Declaring.field", in the order they are tried. Each is
    /// exact for every root class that has it in the Revit 2025 files checked; the fields that were not exact
    /// (FillPattern, TilePattern, the family type pairs of a Family) are not listed. ParamDef.m_caption names the parameter
    /// elements only (a symbol queues ParamDefs too).</summary>
    private static readonly string[] NameFields =
    [
        "SymbolInfo.m_name", "FamilyBase.m_name", "FamilySurrogateBase.m_name", "Category.m_name", "Material.m_name",
        "AppearanceAsset.m_Name", "LinePattern.m_name", "DBView.m_viewName", "DatumPlane.m_text", "RbsSystem.m_strName",
        "HVACLoadSpaceTypeElem.m_name", "HVACLoadScheduleElem.m_strName", "FilterElement.m_name", "ElectricalLoadClassification.m_name",
        "ElectricalDemandFactorDefinition.m_name", "LoadMiscBaseElem.m_name", "RbsSegment.m_name", "MEPAnalyticalDistributionNode.m_strName",
        "ColorFillSchema.m_strName", "PanelScheduleTemplate.m_name", "InteriorElev.m_name", "PhaseFilterElem.m_name",
        "SunAndShadowSettings.m_sName", "ViewSheetSet.m_name", "GeoLocation.m_name", "ProjectPhase.m_name",
        "RevisionNumberingSequence.m_sequenceName", "PrintSettings.m_name", "KeynoteTable.m_name", "PropertySetLibrary.m_name",
        "ParamDef.m_caption",
    ];

    /// <summary>Revit's internal names ("SecretInternal..." styles) are not the names Revit prints.</summary>
    internal const string InternalNamePrefix = "SecretInternal";

    private static readonly Dictionary<string, int> NameFieldOrder = NameFields
        .Select((name, index) => (name, index)).ToDictionary(field => field.name, field => field.index, StringComparer.Ordinal);

    internal const string GroupTypeKey = "301:m_groupTypeId";

    /// <summary>The GUID of a shared parameter as text (ParamElemExternal.m_externalParamKey).</summary>
    internal const string SharedParameterKey = "2873:m_externalParamKey";

    private const string ParamDefPointerKey = "2870:m_pParamDef.class";

    internal const string ViewerViewKey = "viewer:m_dbViewId";

    /// <summary>The stored name of a view. Only integer fields are kept under their bare name as well.</summary>
    internal const string ViewNameKey = "108:m_viewName";

    private static readonly string HostLayerPointer = TfClassNames.Key("HostObjAttr", "m_pCompoundStructure");
    private static readonly string HostLayerArray = TfClassNames.Key("CompoundStructure", "m_layers");
    private const string HostStructureKeyPrefix = "hoststructure:";
    private const string TilePatternPointer = "tile:m_oTilePattern";
    private const string TilePatternId = "tile:m_revitPatternId";
    internal const string TilePatternName = "tile:m_name";

    private const string RailTopHeightKey = "490:m_topRailHeight";

    // the stored length of a railing symbol and the railing it belongs to (the source of the railing Length quantity)
    private const string RailApproxLengthKey = "492:m_approxLength";
    private const string RailBaseIdKey = "492:m_baseRailingId";

    private const string PlaneOriginKey = "plane:m_origin";

    private const string SketchTrfPointerKey = "sketchplane:m_oTrf";
    private const string TrfOriginKey = "trf:m_or";

    private const string PartDividedKey = WideBlockWalker.AllItemsKeyPrefix + "partDivided";

    private const string LineKeyPrefix = "gline:";

    private const string SplineNodeKeyPrefix = "snode:";

    // the key of the Revit 2022 table: the field is a captured key (TfBlockDeserializer.RoomRuleFieldKeys), so KeyOf names it this way
    private const string RoomPhaseKey = "3471:m_phaseId";

    /// <summary>The own field of a system type root that decides its system family (Floor / Foundation Slab, stair construction method ...),
    /// the ones <see cref="TfBlockDeserializer.TryExtractSystemTypeRoot"/> reads; they are not keyed by the Revit 2022 capture list.</summary>
    private static readonly HashSet<string> SystemDiscriminatorFields =
        ["m_footingType", "m_constructionMethod", "m_hasMonolithicSupport", "m_topsideSurfaceType", "m_bWithFitting"];

    private const string DiscriminatorKey = "sys:discriminator";

    private static readonly string SymbolMaterialKey = TfClassNames.Key("Symbol", "m_renderStyleId");

    private readonly WideBlockWalker _walker;
    private readonly SchemaDocument _schema;
    private readonly Dictionary<string, int> _r22ByName;
    private readonly Dictionary<int, TfBlockDeserializer.TfClass> _r22;
    private readonly HashSet<string> _bases;
    private readonly Dictionary<int, int> _toR22 = new();
    private readonly HashSet<int> _storeIds;
    private readonly int _namedParam;
    private readonly bool _captureSceneMetadata;
    private readonly bool _captureIfcHostMetadata;
    private readonly bool _captureCurveLengths;
    // The extra key of a field that a record holds too, with the key of the record. The walker asks for keys from its threads.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _recordKeys = new(StringComparer.Ordinal);

    internal WideNativeParams(SchemaDocument schema, ElementIdMap? ids = null,
        bool captureSceneMetadata = false, bool captureIfcHostMetadata = false, bool captureCurveLengths = false)
    {
        _schema = schema;
        _captureSceneMetadata = captureSceneMetadata;
        _captureIfcHostMetadata = captureIfcHostMetadata;
        _captureCurveLengths = captureCurveLengths;
        _r22 = TfBlockDeserializer.Schemas;
        _r22ByName = new(StringComparer.Ordinal);
        foreach (var (id, c) in _r22.OrderBy(pair => pair.Key)) _r22ByName.TryAdd(c.Name, id);
        // "Declaring:Name" of every captured key, without the "@index" / "#" suffix
        _bases = TfBlockDeserializer.CapturedKeys.Select(CaptureBase).ToHashSet(StringComparer.Ordinal);
        _bases.Add(GroupTypeKey);
        _bases.Add(ParamDefPointerKey);
        _bases.Add(SharedParameterKey);
        _bases.Add(ViewerViewKey);
        _bases.Add(RailApproxLengthKey);
        _bases.Add(RailBaseIdKey);
        _bases.UnionWith(Revit2027ApiValues.RootFields);
        foreach (var c in schema.Classes) _toR22[c.Id] = _r22ByName.GetValueOrDefault(c.Name);
        _storeIds = schema.Classes.Where(c => StoreNames.Contains(c.Name)).Select(c => c.Id).ToHashSet();
        _namedParam = schema.Classes.FirstOrDefault(c => c.Name == "NamedParam")?.Id ?? -1;
        _walker = new WideBlockWalker(schema, KeyOf,
            ["ParamValueDouble", "ParamValueInt", "ParamValueAString", "ParamValueElementId", "NamedParam", "ForgeTypeId", "FormatOptions", "AUnits",
                "CompoundStructureLayer", "CompoundStructure", "AnalyticalPropertiesCell", "GridSegment", "Connector", "ConnectorId", "SegmentConnectorCalculation", "MEPFamilyConnectorCalculationHvac",
                "MEPFamilyConnectorCalculationPiping", "MEPFamilyConnectorCalculationElectrical", "SegmentConnectorPosition",
                "DimSegInfo", "DimSegValue", "SpacingRuleInst", "SpacingRule", "HostFaceInfo",
                .. (captureIfcHostMetadata || captureSceneMetadata ? new[] { "GridSegment" } : Array.Empty<string>()),
                .. (captureSceneMetadata ? new[] { "FamilyLevelRef" } : Array.Empty<string>())], ids: ids);
    }

    /// <summary>The class number of the Revit 2022 table for a class of the file, 0 when that class has none.</summary>
    internal int R22Id(int classId) => _toR22.GetValueOrDefault(classId);

    internal WideBlockWalker Walker => _walker;

    private string? KeyOf(SchemaClass declaring, SchemaField field)
    {
        string? record = RecordKey(declaring, field);
        if (ExtraKey(declaring, field) is not { } extra) return record;
        // The walk holds one key for a field. Build puts the value under the key of the record again.
        if (record != null && record != extra) _recordKeys[extra] = record;
        return extra;
    }

    /// <summary>The key of a field that a read of the source geometry, of the IFC hosts or of the curve lengths reads.</summary>
    private string? ExtraKey(SchemaClass declaring, SchemaField field)
    {
        if (_captureSceneMetadata && (declaring.Name, field.Name) == ("FamilySymbol", "m_refs")) return MullionReferencesKey;
        if (_captureSceneMetadata && SceneMetadataKey(declaring, field) is { } sceneMetadataKey) return sceneMetadataKey;
        if (_captureSceneMetadata && StairComponentKey(declaring, field) is { } stairComponentKey) return stairComponentKey;
        if ((_captureIfcHostMetadata || _captureSceneMetadata
                // Wall attachment history and the grid segments used to check wall width.
                && declaring.Name is "Element" or "GeomStepList" or "GeomStep" or "JoinToRoofGStep" or "WallCutoutGStepBase" or "PairBaseGStep"
                    or "RectangularGrid")
            && IfcHostKey(declaring, field) is { } ifcHostKey) return ifcHostKey;
        if (_captureIfcHostMetadata && IfcSymbolKey(declaring, field) is { } ifcSymbolKey) return ifcSymbolKey;
        // The System Length of a framing member (scene) needs the same curve fields as the curve-length option.
        if ((_captureCurveLengths || _captureSceneMetadata) && (declaring.Name, field.Name) is
            ("GCurve", "m_endParams") or ("GArc", "m_radius") or ("GEllipse", "m_xLen" or "m_yLen"))
            return field.Name == "m_endParams" ? LineKeyPrefix + field.Name : field.Name;
        return null;
    }

    /// <summary>The key of a field in the record of an element, null when the record does not hold it.</summary>
    private string? RecordKey(SchemaClass declaring, SchemaField field)
    {
        // the point of a spot dimension and the length format of a dimension type (AddSpotDimension, AddLinearFormatDefault)
        if ((declaring.Name, field.Name) == ("Dimension", "m_refPnts")) return DimensionPointsKey;
        if ((declaring.Name, field.Name) == ("DimensionStyle", "m_oLinFormatOptions")) return LinearFormatKey;
        // the border mullion types of a curtain wall type: a template field, keyed as the captured "key@entry/id"
        if (field.Name == "m_bordMullions" && _toR22.GetValueOrDefault(declaring.Id) == 513) return "513:m_bordMullions";
        if (RoomPlanKeyOf(declaring, field) is { } roomPlanKey) return roomPlanKey;
        if (field.Type is 9 or 13) return null;
        if (declaring.Name == "HostObjAttr" && field.Name == "m_pCompoundStructure") return HostLayerPointer;
        if (declaring.Name == "CompoundStructure" && field.Name == "m_layers") return HostLayerArray;
        if (declaring.Name == "CompoundStructure" && field.Name == "m_oVertRegStructure") return VerticalStructure;
        // the own scalar fields of the compound structure a host type reads (HostTypeStructure), and the flag of a thick ceiling type
        if (declaring.Name == "CompoundStructure" && field.Name is "m_variableLayerIdx" or "m_numShellLayersExt" or "m_numShellLayersInt"
            || declaring.Name == "CompoundCeilingType" && field.Name == "m_isThick"
            || declaring.Name == "VerticalRegionsStructure" && field.Name == "m_wallSweeps")
            return HostStructureKeyPrefix + field.Name;
        if ((declaring.Name, field.Name) == ("TilePatternType", "m_oTilePattern")) return TilePatternPointer;
        if ((declaring.Name, field.Name) == ("TilePattern", "m_revitPatternId")) return TilePatternId;
        if ((declaring.Name, field.Name) == ("TilePattern", "m_name")) return TilePatternName;
        if ((declaring.Name, field.Name) == ("Sketch", "m_absorbedCurves")) return SketchAbsorbedCurves;
        // the elements a part maker divides into parts: every item of the array (NativeParams.PartDividedElementIds)
        if ((declaring.Name, field.Name) == ("PartMaker", "m_dividedElementIds")) return PartDividedKey;
        // Element.m_docAccess is a ControlledDocAccess whose only field is the back reference to the document (1 = this document)
        if (declaring.Name == "ControlledDocAccess" && field.Name == "m_pDoc") return "0:m_docAccess";
        // a parameter definition of the 2023+ layouts names its group by a ForgeTypeId (ParamDef.m_groupTypeId) instead of the
        // BuiltInParameterGroup number of ParamDef.m_groupElemId; the kind of the owned ParamDef is the class its ParamElem queues
        if (declaring.Name == "ParamDef" && field.Name == "m_groupTypeId") return GroupTypeKey;
        if (declaring.Name == "ParamElem" && field.Name == "m_pParamDef") return ParamDefPointerKey;
        if (declaring.Name == "ParamElemExternal" && field.Name == "m_externalParamKey") return SharedParameterKey;
        // the view a viewer (a section mark, ...) stands for
        if (declaring.Name == "Viewer" && field.Name == "m_dbViewId") return ViewerViewKey;
        // the top rail height of a railing type (BaseRailingAttr and its subclasses, by the file's own class names), which
        // ElementBuilder.ApplySerializedRailingData reads bare as the shipped 2022 walk stores it
        if (declaring.Name == "BaseRailingAttr" && field.Name == "m_topRailHeight") return RailTopHeightKey;
        if (declaring.Name == "BaseRailingSym" && field.Name == "m_approxLength") return RailApproxLengthKey;
        if (declaring.Name == "BaseRailingSym" && field.Name == "m_baseRailingId") return RailBaseIdKey;
        int r22 = _toR22.GetValueOrDefault(declaring.Id);
        string key = r22.ToString(CultureInfo.InvariantCulture) + ":" + field.Name;
        if (Revit2027ApiValues.RootFields.Contains(key)) return key;
        bool keyed = r22 != 0 && _r22[r22].Fields.Any(f => f.Name == field.Name) && _bases.Contains(key);
        bool rootName = TfBlockDeserializer.CapturedFieldNames.Contains(field.Name);
        bool name = field.Type == 8 && NameFieldOrder.ContainsKey(declaring.Name + "." + field.Name);
        if (keyed || rootName || name) return key;
        // the origin of the plane a datum plane (a Level) stands on, read by LevelElevation
        if (declaring.Name == "Plane" && field.Name == "m_origin") return PlaneOriginKey;
        // the transform of a sketch plane and its origin, read by SketchPlaneElevation
        if ((declaring.Name, field.Name) == ("SketchPlane", "m_oTrf")) return SketchTrfPointerKey;
        if ((declaring.Name, field.Name) == ("Trf", "m_or")) return TrfOriginKey;
        // the straight drive curve (AddDriveLine)
        if ((declaring.Name, field.Name) is ("GLine", "m_origin" or "m_dirVec") or ("GCurve", "m_endParams"))
            return LineKeyPrefix + field.Name;
        // the nodes of the Hermite spline that drives a flexible duct or pipe (AddFlexCurveNodes)
        if (declaring.Name == "SplineNode" && field.Name is "m_iParametr" or "m_iPoint" or "m_iTangent")
            return SplineNodeKeyPrefix + field.Name;
        // the contours a toposurface caches (AddSiteContours)
        if (declaring.Name == "std::pair< double, ContourWrapper >" && field.Name == "first") return ContourLevelKey;
        if (declaring.Name == "ContourWrapper" && field.Name == "m_pData") return ContourDataKey;
        if (declaring.Name == "ContourWrapper" && field.Name == "m_isPrimary") return ContourPrimaryKey;
        if (declaring.Name == "ContourPolylineWrapper" && field.Name == "m_arrXYZ") return ContourPointsKey;
        // the phases of the project in their authored order and the phase of a room, read by ProjectPhaseOrder and RoomPhase
        if (declaring.Name == "AllProjectPhases" && field.Name == "m_phaseIds") return WideBlockWalker.AllItemsKeyPrefix + "phases";
        if (declaring.Name == "RoomElem" && field.Name == "m_phaseId") return RoomPhaseKey;
        if (declaring.Name == "PhaseFilterElem" && field.Name == "m_phaseStatusPresentation")
            return WideBlockWalker.AllItemsKeyPrefix + "phaseStatus";
        return SystemDiscriminatorFields.Contains(field.Name) ? DiscriminatorKey : null;
    }

    /// <summary>Ordered layers from the unique CompoundStructure owned by the exact host type root.</summary>
    internal List<CompoundLayer>? HostTypeLayers(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (!walk.Exact || !_walker.IsA(rootClassId, "HostObjAttr")
            || walk.Captures.Where(c => c.AtRoot && c.Key == HostLayerPointer && c.Kind == WideBlockWalker.CaptureKind.PointerClass)
                .Take(2).ToArray() is not [{ Integer: > 0 and <= ushort.MaxValue } pointer])
            return null;

        int rootQueueSize = walk.QueueCountAtStart.FirstOrDefault();
        if (Enumerable.Range(0, rootQueueSize).Where(i => walk.Queue[i] == pointer.Integer).Take(2).ToArray() is not [int index]
            || _walker.Class(walk.Queue[index])?.Name != "CompoundStructure"
            || walk.Captures.Where(c => c.QueueIndex == index && c.Key == HostLayerArray + "#").Take(2).ToArray() is not [{ Integer: > 0 } count])
            return null;

        var layers = new List<CompoundLayer>();
        foreach (var record in walk.Records)
        {
            if (record.QueueIndex != index || _walker.Class(record.ClassId)?.Name != "CompoundStructureLayer") continue;
            var values = record.Values;
            if (values.GetValueOrDefault("m_layerWidth") is not double width || !double.IsFinite(width) || width < 0
                || values.GetValueOrDefault("m_layerFunction") is not long function || function is < int.MinValue or > int.MaxValue
                || values.GetValueOrDefault("m_materialId") is not long material || material is < int.MinValue or > int.MaxValue)
                return null;
            layers.Add(new() { ThicknessFt = width, Function = (int)function, MaterialId = (int)material, LayerIndex = layers.Count });
        }
        return layers.Count == count.Integer ? layers : null;
    }

    /// <summary>The scene thickness of an exact thick ceiling root, independent of its fill and layer metadata.</summary>
    internal double? SceneCeilingThickness(WideBlockWalker.Walk walk)
    {
        if (!walk.Exact
            || walk.Captures.Where(c => c.AtRoot && c.Key == HostStructureKeyPrefix + "m_isThick").Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.Integer, Integer: 1 }]
            || walk.Captures.Where(c => c.AtRoot && c.Key == HostLayerPointer).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass } pointer]) return null;
        if (pointer.Integer == 0) return 0;
        if (pointer.TargetQueueIndex is not int index || _walker.Class(walk.Queue[index])?.Name != "CompoundStructure") return null;

        if (walk.Captures.Where(c => c.QueueIndex == index && c.Key == VerticalStructure).Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: 0 }]
            || walk.Captures.Where(c => c.QueueIndex == index && c.Key == HostLayerArray + "#").Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.Integer } count]) return null;

        double sum = 0;
        int widths = 0;
        foreach (var record in walk.Records)
        {
            if (record.QueueIndex != index || _walker.Class(record.ClassId)?.Name != "CompoundStructureLayer") continue;
            if (record.Values.GetValueOrDefault("m_layerWidth") is not double width || width < 0 || !Model.Parameter.IsSetDouble(width))
                return null;
            sum += width;
            widths++;
        }
        return widths == count.Integer ? sum : null;
    }

    /// <summary>The fields of the type beside its layers, from its compound structure and its analytical properties.</summary>
    internal HostTypeFields? HostTypeFields(WideBlockWalker.Walk walk, List<CompoundLayer> layers)
    {
        var structures = walk.Records.Where(r => _walker.Class(r.ClassId)?.Name == "CompoundStructure").Take(2).ToArray();
        if (structures is not [{ Values: var values }] || Int(values, "m_coarseScaleFillPatternElemId") is not int pattern
            || Int(values, "m_coarseScaleFillColor") is not int color)
            return null;
        var cells = walk.Records.Where(r => _walker.Class(r.ClassId)?.Name == "AnalyticalPropertiesCell").Take(2).ToArray();
        double? absorptance = cells is [var cell] && cell.Values.GetValueOrDefault("m_absorptance") is double a and >= 0 and <= 1 ? a : null;
        int? roughness = cells is [var other] && Int(other.Values, "m_roughness") is int r and >= 1 and <= 6 ? r : null;
        return new(pattern, color, Int(values, "m_endCap"), Int(values, "m_openingWrapping"), Int(values, "m_structuralMaterialLayerIndex"))
        {
            Absorptance = absorptance,
            VariableLayer = Int(values, "m_variableLayerIdx"),
            Roughness = roughness,
            Layers = layers.Select(l => (l.ThicknessFt, l.MaterialId)).ToArray(),
        };

        static int? Int(Dictionary<string, object?> record, string name) =>
            record.GetValueOrDefault(name) is long value and >= int.MinValue and <= int.MaxValue ? (int)value : null;
    }

    /// <summary>The compound structure of a host type as the Revit 2022 reader keeps it (TfBlockDeserializer.TryExtractHostTypeLayers):
    /// every stored field of each layer, the shell layer counts, the variable layer and the ceiling's thick flag.
    /// Null as <see cref="HostTypeLayers"/> is: the walk must be exact and the type's own structure unique.</summary>
    internal HostStructure? HostTypeStructure(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (HostTypeLayers(walk, rootClassId) is null) return null;
        long pointer = walk.Captures.Single(c => c.AtRoot && c.Key == HostLayerPointer && c.Kind == WideBlockWalker.CaptureKind.PointerClass).Integer;
        int index = Enumerable.Range(0, walk.QueueCountAtStart.FirstOrDefault()).Single(i => walk.Queue[i] == pointer);

        var raw = new List<RawCompoundStructureLayer>();
        foreach (var record in walk.Records)
        {
            if (record.QueueIndex != index || _walker.Class(record.ClassId)?.Name != "CompoundStructureLayer") continue;
            var values = record.Values;
            if (values.GetValueOrDefault("m_layerWidth") is not double width
                || values.GetValueOrDefault("m_layerFunction") is not long function
                || values.GetValueOrDefault("m_embeddingType") is not long embedding
                || values.GetValueOrDefault("m_materialId") is not long material
                || values.GetValueOrDefault("m_profileId") is not long profile
                || values.GetValueOrDefault("m_layerId") is not long layerId
                || values.GetValueOrDefault("m_layerCapFlag") is not long cap
                || new[] { function, embedding, material, profile, layerId }.Any(v => v is < int.MinValue or > int.MaxValue)
                || cap is < 0 or > byte.MaxValue)
                return null;
            raw.Add(new(BitConverter.DoubleToInt64Bits(width), (int)function, (int)embedding, (int)material, (int)profile, (int)layerId, (byte)cap));
        }

        // a field the structure's own record stores once; absent or repeated is not read
        long? Keyed(string key) =>
            walk.Captures.Where(c => c.QueueIndex == index && c.Key == key).Take(2).ToArray() is [var only] ? only.Integer : null;
        long? Own(string field) => Keyed(HostStructureKeyPrefix + field);
        int? variable = Own("m_variableLayerIdx") is long variableIndex && variableIndex >= 0 && variableIndex < raw.Count ? (int)variableIndex : null;
        (int, int)? shell = Own("m_numShellLayersExt") is long exterior && Own("m_numShellLayersInt") is long interior
            && exterior >= 0 && interior >= 0 && exterior + interior < raw.Count ? ((int)exterior, (int)interior) : null;
        // A structure without a vertical region grid is a plain sum of its layers.
        bool? verticalIsNull = Keyed(VerticalStructure) is long vertical ? vertical == 0 : null;
        bool? isThick = walk.Captures.Where(c => c.AtRoot && c.Key == HostStructureKeyPrefix + "m_isThick").Take(2).ToArray() is [var thick]
            ? thick.Integer == 1 : null;
        // the width of a wall type with a vertical region grid: the extent of the grid's segments of orientation 0 (across the wall)
        double? gridWidth = null, gridWidthWhole = null;
        bool gridHasSweeps = false;
        if (walk.Captures.Where(c => c.QueueIndex == index && c.Key == VerticalStructure).Take(2).ToArray()
                is [{ TargetQueueIndex: int gridOwner }])
        {
            gridHasSweeps = HasWallSweeps(walk, gridOwner);
            var across = new List<double>();
            foreach (var record in walk.Records)
            {
                if (record.QueueIndex != gridOwner || _walker.Class(record.ClassId)?.Name != "GridSegment"
                    || record.Values.GetValueOrDefault("m_orientation") is not long orientation || orientation != 0) continue;
                if (record.Values.GetValueOrDefault("m_coordinate") is not double coordinate || !double.IsFinite(coordinate)) { across.Clear(); break; }
                across.Add(coordinate);
            }
            // A grid with a boundary at coordinate 0 starts there, as the Revit 2022 read measures it: a boundary left of the origin bounds a
            // region beside the layers (a sweep or a partial-height band). Without a boundary at 0 the layers themselves lie across it.
            if (across.Count > 0) gridWidthWhole = across.Max() - across.Min();
            if (across.Contains(0)) across.RemoveAll(coordinate => coordinate < 0);
            if (across.Count > 0) gridWidth = across.Max() - across.Min();
        }
        return new(raw.ToArray(), variable, shell, verticalIsNull, isThick, gridWidth, gridWidthWhole, gridHasSweeps);
    }

    /// <summary>Whether a vertical region structure of the record stores wall sweeps, of the one at a queue position when given:
    /// a boundary of its grid can then be a sweep's and not a layer's.</summary>
    internal static bool HasWallSweeps(WideBlockWalker.Walk walk, int? queueIndex = null) =>
        walk.Captures.Any(c => (queueIndex == null || c.QueueIndex == queueIndex)
            && c.Key == HostStructureKeyPrefix + "m_wallSweeps#" && c.Integer > 0);

    /// <summary>What <see cref="HostTypeStructure"/> reads of a host type.</summary>
    internal readonly record struct HostStructure(RawCompoundStructureLayer[] Layers, int? VariableLayerIndex,
        (int Exterior, int Interior)? ShellLayers, bool? VerticalRegionsAreNull, bool? IsThick,
        double? VerticalGridWidthFeet, double? VerticalGridWidthWholeFeet, bool VerticalGridHasSweeps)
    {
        /// <summary>The getters of the thickness add the layers in order; a structure with a vertical region grid is not a layer
        /// sum.</summary>
        internal double? PlainLayerSumFeet
        {
            get
            {
                if (VerticalRegionsAreNull != true) return null;
                double sum = 0;
                foreach (var layer in Layers) sum += BitConverter.Int64BitsToDouble(layer.LayerWidthBits);
                return double.IsFinite(sum) ? sum : null;
            }
        }

        /// <summary>CEILING_THICKNESS of a ceiling type: only a thick one adds up its layers.</summary>
        internal double? CeilingThicknessFeet => IsThick == true ? PlainLayerSumFeet : null;
    }

    /// <summary>The own name of the element: the first non-empty text at the first <see cref="NameFields"/> field the walk reached.</summary>
    internal string? OwnName(WideBlockWalker.Walk walk, int rootClassId)
    {
        // the SymbolInfo name of a leader or dimension style is not always the name Revit prints
        if (_walker.IsA(rootClassId, "LeaderStyle") || _walker.IsA(rootClassId, "DimensionStyle")) return null;
        Span<bool> seen = stackalloc bool[NameFields.Length];
        seen.Clear();
        int best = NameFields.Length;
        string? name = null;
        foreach (var c in walk.Captures)
        {
            if (c.Kind != WideBlockWalker.CaptureKind.Text || !NameFieldOrder.TryGetValue(c.DeclaringClass + "." + c.Field, out int rank)
                || rank >= best || seen[rank]) continue;
            seen[rank] = true; // The first text for a given field decides, even when it cannot name the element.
            if (c.Text is not { Length: > 0 } text || text.StartsWith(InternalNamePrefix, StringComparison.Ordinal)
                || (NameFields[rank] == "ParamDef.m_caption" && !_walker.IsA(rootClassId, "ParamElem"))) continue;
            if (rank == 0) return text;
            best = rank;
            name = text;
        }
        return name;
    }

    /// <summary>The elevation (feet) of a Level: the Z of the origin of its datum plane, which the Revit 2022 reader takes from the
    /// surface queued by DatumPlane.m_pSurface. Null for another class or when the plane was not reached.</summary>
    internal double? LevelElevation(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (!_walker.IsA(rootClassId, "Level")) return null;
        foreach (var c in walk.Captures)
            if (c.Key == PlaneOriginKey + "@2" && c.Kind == WideBlockWalker.CaptureKind.Real && double.IsFinite(c.Real)) return c.Real;
        return null;
    }

    /// <summary>The Z of the origin of the transform a sketch plane stores (SketchPlane.m_oTrf, Trf.m_or): the elevation of the plane,
    /// which the Revit 2022 reader takes from a fixed offset of the block. Null for another class or when the transform was not reached.</summary>
    internal double? SketchPlaneElevation(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (!_walker.IsA(rootClassId, "SketchPlane")) return null;
        int? transform = null;
        foreach (var c in walk.Captures)
            if (c.AtRoot && c.Key == SketchTrfPointerKey && c.Kind == WideBlockWalker.CaptureKind.PointerClass && c.TargetQueueIndex is int target)
            {
                transform = target;
                break;
            }
        if (transform == null) return null;
        foreach (var c in walk.Captures)
            if (c.QueueIndex == transform && c.Key == TrfOriginKey + "@2" && c.Kind == WideBlockWalker.CaptureKind.Real && double.IsFinite(c.Real))
                return c.Real;
        return null;
    }

    /// <summary>The ids of the project phases in their authored order (AllProjectPhases.m_phaseIds); null for another class.</summary>
    internal int[]? ProjectPhaseOrder(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (!_walker.IsA(rootClassId, "AllProjectPhases")) return null;
        var ids = new SortedDictionary<int, int>();
        string prefix = WideBlockWalker.AllItemsKeyPrefix + "phases@";
        foreach (var c in walk.Captures)
            if (c.Key.StartsWith(prefix, StringComparison.Ordinal) && c.Kind == WideBlockWalker.CaptureKind.Integer
                && c.Integer is >= 0 and <= int.MaxValue)
                ids[int.Parse(c.Key[prefix.Length..], CultureInfo.InvariantCulture)] = (int)c.Integer;
        return ids.Count == 0 ? null : ids.Values.ToArray();
    }

    /// <summary>How a phase filter presents each element status (PhaseFilterElem.m_phaseStatusPresentation); null for another class.</summary>
    internal int[]? PhaseStatusPresentation(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (!_walker.IsA(rootClassId, "PhaseFilterElem")) return null;
        var values = new SortedDictionary<int, int>();
        string prefix = WideBlockWalker.AllItemsKeyPrefix + "phaseStatus@";
        foreach (var c in walk.Captures)
            if (c.Key.StartsWith(prefix, StringComparison.Ordinal) && c.Kind == WideBlockWalker.CaptureKind.Integer
                && c.Integer is >= 0 and <= int.MaxValue)
                values[int.Parse(c.Key[prefix.Length..], CultureInfo.InvariantCulture)] = (int)c.Integer;
        return values.Count == 0 ? null : values.Values.ToArray();
    }

    /// <summary>The phase of a room (RoomElem.m_phaseId); null for another class or a room without one.</summary>
    internal int? RoomPhase(WideBlockWalker.Walk walk, int rootClassId)
    {
        if (!_walker.IsA(rootClassId, "RoomElem")) return null;
        foreach (var c in walk.Captures)
            if (c.Key == RoomPhaseKey && c.Kind == WideBlockWalker.CaptureKind.Integer && c.Integer is >= 0 and <= int.MaxValue)
                return (int)c.Integer;
        return null;
    }

    /// <summary>The discriminator of a system type root: the value of the field of <see cref="SystemDiscriminatorFields"/> that the root
    /// class itself declares. Null for a class without one.</summary>
    internal int? SystemDiscriminator(WideBlockWalker.Walk walk, int rootClassId)
    {
        string rootName = _walker.Class(rootClassId)!.Name;
        foreach (var c in walk.Captures)
            if (c.AtRoot && c.DeclaringClass == rootName && SystemDiscriminatorFields.Contains(c.Field)
                && c.Kind == WideBlockWalker.CaptureKind.Integer && c.Integer is >= int.MinValue and <= int.MaxValue)
                return (int)c.Integer;
        return null;
    }

    private static string CaptureBase(string key)
    {
        int suffix = key.AsSpan().IndexOfAny('@', '#');
        return suffix < 0 ? key : key[..suffix];
    }

    /// <summary>Only the leading run of queued parameter stores contributes typed values.</summary>
    internal static int LeadingParameterStoreCount(WideBlockWalker walker, WideBlockWalker.Walk walk, HashSet<int>? storeIds = null)
    {
        int leading = 0;
        while (leading < walk.Queue.Count && (storeIds?.Contains(walk.Queue[leading])
            ?? StoreNames.Contains(walker.Class(walk.Queue[leading])?.Name)))
            leading++;
        return leading;
    }

    /// <summary>The record of a walked block, null when the root fields could not be read. <paramref name="walk"/> is the walk of the block.</summary>
    internal TfBlockDeserializer.NativeParams? Build(WideBlockWalker.Walk walk, int rootClassId = -1)
    {
        if (!walk.RootRead) return null;
        var np = new TfBlockDeserializer.NativeParams();
        // The Revit 2022 rule that reads the Material parameter of a wall sweep type from its render style does not hold for every
        // type of a Revit 2025 file (Revit prints "None" for some with the same field set). The one of a mullion or system panel type does.
        bool hasSymbolMaterial = rootClassId >= 0 && _walker.Class(rootClassId)?.Name is "SysMullionFamSym" or "SysPanelFamSym";
        // keyed captures: the key is "<2022 id>:<name>[@i|#]"; a root field is also kept under its bare name
        foreach (var c in walk.Captures)
        {
            if (c.Key.Contains('#') && !c.AtRoot) continue;      // a count is kept for the root arrays only
            if (c.Key == SymbolMaterialKey && !(hasSymbolMaterial && c.AtRoot)) continue;
            string key = _recordKeys.TryGetValue(c.Key, out var recordKey) ? recordKey : c.Key;
            bool keyed = !key.StartsWith("0:", StringComparison.Ordinal) && _bases.Contains(CaptureBase(key))
                && (c.AtRoot || !Revit2027ApiValues.RootFields.Contains(key));
            if (c.Kind == WideBlockWalker.CaptureKind.PointerClass)
            {
                int value = (int)c.Integer;
                if (value > 0)
                {
                    value = R22Id(value);
                    if (value == 0)
                    {
                        // A curve unknown to the 2022 table is not a null driver curve in Scene.
                        if (keyed && key == "87:m_pCrv" && _walker.Class((int)c.Integer) is { } curve)
                            np.StringFields[key] = curve.Name;
                        continue;
                    }
                }
                if (keyed) np.Fields[key] = value;
                continue;
            }
            string? bare = null;
            if (c.AtRoot || key == "0:m_docAccess")
            {
                // The declared name is shared by the schema. Aliases and indexed fields keep the full key after the colon.
                int start = key.IndexOf(':') + 1;
                string name = key.AsSpan(start).SequenceEqual(c.Field.AsSpan()) ? c.Field : key[start..];
                if (TfBlockDeserializer.CapturedFieldNames.Contains(CaptureBase(name))) bare = name;
            }
            if (c.Kind == WideBlockWalker.CaptureKind.Integer)
            {
                if (c.Integer < int.MinValue || c.Integer > int.MaxValue) continue;
                if (keyed) np.Fields[key] = (int)c.Integer;
                if (bare != null) np.Fields[bare] = (int)c.Integer;
            }
            else if (c.Kind == WideBlockWalker.CaptureKind.Real)
            {
                if (keyed) np.DoubleFields[key] = c.Real;
                if (bare != null) np.DoubleFields[bare] = c.Real;
                if (c.AtRoot && key == RailTopHeightKey) np.DoubleFields["m_topRailHeight"] = c.Real;
                if (c.AtRoot && key == RailApproxLengthKey) np.DoubleFields["m_approxLength"] = c.Real;
            }
            else if (c.Text != null)
            {
                if (keyed) np.StringFields[key] = c.Text;
                if (bare != null) np.StringFields[bare] = c.Text;
                if (_captureSceneMetadata && c.AtRoot && c.DeclaringClass == "DatumPlane" && c.Field == "m_text"
                    && _walker.IsA(rootClassId, "Level") && !string.IsNullOrWhiteSpace(c.Text))
                {
                    np.Fields["__isLevel"] = 1;
                    np.StringFields["m_text"] = c.Text;
                }
            }
        }

        // parameter stores: the leading run of the queue
        int leading = LeadingParameterStoreCount(_walker, walk, _storeIds);
        // A store behind the leading run is read as "not decoded completely". A material queues four stores of its own in the ParamSet of its
        // physical properties, behind the stores of the element; they hold no parameter of the element, so only the objects the
        // root queued count. Another class keeps the whole queue: the Class and Property Set Name of a property set element are
        // values of its nested objects.
        bool laterStore = false;
        int rootQueued = rootClassId >= 0 && _walker.IsA(rootClassId, "MaterialElem") && walk.QueueCountAtStart.Count > 0
            ? walk.QueueCountAtStart[0] : walk.Queue.Count;
        // Objects queued behind an extensible storage entity without values are not counted: the walk used to stop at that entity, and passing it must not
        // change which elements list their unset parameters (the reference output lists them).
        if (walk.EmptyEntityAt >= 0 && walk.EmptyEntityAt + 1 < walk.QueueCountAtStart.Count)
            rootQueued = Math.Min(rootQueued, walk.QueueCountAtStart[walk.EmptyEntityAt + 1]);
        // The stores of a property set element hold its own parameters (its name, description, keywords and the values of its
        // physical or thermal asset), queued behind the ParamSet of the asset; a material keeps its physical properties
        // (PHY_MATERIAL_PARAM_*) in such later stores too. Both are read; a later store of a material is accepted by that id only,
        // as its other ids belong to other parameters of the element.
        bool propertySet = rootClassId >= 0 && _walker.IsA(rootClassId, "PropertySetElement");
        bool material = rootClassId >= 0 && _walker.IsA(rootClassId, "MaterialElem");
        if (!propertySet)
            for (int i = leading; i < rootQueued; i++) laterStore |= _storeIds.Contains(walk.Queue[i]);
        int finished = walk.QueueEnd.Count;
        np.RootParameterStoresComplete = !laterStore && finished >= leading;
        foreach (var (classId, queueIndex, values) in walk.Records)
        {
            if (_walker.Class(classId)!.Name == "HostFaceInfo")
            {
                // the CoverType of one face (CoverSettingsCell.m_stableFaceRefsMap)
                TfBlockDeserializer.KeepRebarCover(np, Int(values, "m_paramId", 0), Int(values, "m_setting", 0));
                continue;
            }
            if (queueIndex >= 0 && (queueIndex < leading || IsOwnLaterStore(classId, values, propertySet, material)))
            {
                string name = _walker.Class(classId)!.Name;
                int id = Int(values, "m_paramId", int.MinValue);
                if (id == int.MinValue) { np.RootParameterStoresComplete = false; continue; }
                switch (name)
                {
                    case "ParamValueDouble": np.Doubles.Add((id, Real(values, "m_value"))); break;
                    case "ParamValueInt": np.Ints.Add((id, Int(values, "m_value", 0))); break;
                    case "ParamValueAString": np.Strings.Add((id, values.GetValueOrDefault("m_value") as string ?? "")); break;
                    case "ParamValueElementId": np.ElementIds.Add((id, Int(values, "m_value", -1))); break;
                }
            }
            // a NamedParam read inline from a field of the root (FamilySymbol.m_subInstData: the instance parameters of the components
            // nested in the family) is not a parameter of the element; the element's own ones are the items of its queued FamilyParams
            else if (classId == _namedParam)
            {
                var record = new TfBlockDeserializer.NamedParamRecord(
                    Int(values, "m_paramId", -1), values.GetValueOrDefault("m_str") as string, Real(values, "m_value"),
                    Int(values, "m_elemId", -1), Int(values, "m_int", 0),
                    Int(values, "m_instance", 0) != 0, Int(values, "m_reporting", 0) != 0);
                if (values.ContainsKey(WideBlockWalker.RootFieldKey)) np.InlineNamedParams.Add(record);
                else np.NamedParams.Add(record);
            }
        }

        AddConnectorRecords(np, walk);
        AddCurtainGridRecords(np, walk);
        AddDriveLine(np, walk, rootClassId);
        AddMullionAxis(np, walk, rootClassId);
        AddColumnLevels(np, walk);
        // Scene requires an exact drive-curve length; the general curve measurement approximates ellipses with chords.
        if (_captureSceneMetadata && rootClassId >= 0 && R22Id(rootClassId) == 1794
            && CurveElementLength(walk, allowApproximateEllipse: false) is { } driveLength)
            np.DoubleFields[DriveLengthKey] = driveLength;
        AddFlexCurveNodes(np, walk, rootClassId);
        AddSpotDimension(np, walk, rootClassId);
        AddLinearFormatDefault(np, walk, rootClassId);
        AddSiteContours(np, walk, rootClassId);
        foreach (var c in walk.Captures)
            if (c.Kind == WideBlockWalker.CaptureKind.Integer && c.Integer is > 0 and <= int.MaxValue
                && c.Key.StartsWith(PartDividedKey + "@", StringComparison.Ordinal))
                (np.PartDividedElementIds ??= []).Add((int)c.Integer);
        if (rootClassId >= 0 && _walker.Class(rootClassId)?.Name == "TilePatternType") ReadTilePatternName(np, walk);
        if (rootClassId >= 0 && _walker.Class(rootClassId)?.Name == "VarSketch" && ReadSketchLineArea(walk) is double area)
            np.DoubleFields[SketchLineArea] = area;
        if (walk.Exact && rootClassId >= 0 && _walker.Class(rootClassId)?.Name == "Roof")
        {
            var extrusions = Enumerable.Range(0, walk.Queue.Count)
                .Where(slot => _walker.Class(walk.Queue[slot])?.Name == "ExtrusionGStep").Take(2).ToArray();
            if (extrusions is [var step])
                np.RoofExtrusionFaceTags = walk.Captures.Where(c => c.QueueIndex == step && c.DeclaringClass == "FaceHistEntry"
                    && c.Field == "m_id" && c.Kind == WideBlockWalker.CaptureKind.Integer && c.Integer is >= 0 and <= int.MaxValue)
                    .Select(c => (int)c.Integer).ToHashSet();
        }

        // cell classes: what the CellList object queued
        for (int qi = 0; qi < walk.QueueEnd.Count; qi++)
        {
            if (_walker.Class(walk.Queue[qi])?.Name != "CellList") continue;
            np.CellClasses = Enumerable.Range(walk.QueueCountAtStart[qi], walk.QueueEnd[qi] - walk.QueueCountAtStart[qi])
                .Select(i => R22Id(walk.Queue[i])).ToArray();
            break;
        }
        np.TailWalkComplete = walk.Exact;
        return np;
    }

    private static readonly HashSet<int> PhysicalMaterialParameterIds = Enum.GetValues<BuiltIns.BuiltInParameter>()
        .Where(parameter => parameter.ToString().StartsWith("PHY_MATERIAL_PARAM_", StringComparison.Ordinal))
        .Select(parameter => (int)parameter).ToHashSet();

    /// <summary>A parameter store of a property set element (any), or of a material when it stores a physical property, read
    /// from behind the leading run of the queue.</summary>
    private bool IsOwnLaterStore(int classId, Dictionary<string, object?> values, bool propertySet, bool material)
    {
        if (!propertySet && !material) return false;
        if (_walker.Class(classId)?.Name is not ("ParamValueDouble" or "ParamValueInt" or "ParamValueAString" or "ParamValueElementId"))
            return false;
        return propertySet || PhysicalMaterialParameterIds.Contains(Int(values, "m_paramId", int.MinValue));
    }

    private void ReadTilePatternName(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk)
    {
        if (!walk.Exact || walk.Captures.Where(c => c.AtRoot && c.Key == TilePatternPointer
            && c.Kind == WideBlockWalker.CaptureKind.PointerClass).Take(2).ToArray() is not [{ Integer: > 0 } pointer]) return;
        int rootQueueSize = walk.QueueCountAtStart.FirstOrDefault();
        if (Enumerable.Range(0, rootQueueSize).Where(i => walk.Queue[i] == pointer.Integer).Take(2).ToArray() is not [int index]
            || !_walker.IsA(walk.Queue[index], "TilePattern")) return;
        if (walk.Captures.Where(c => c.QueueIndex == index && c.Key == TilePatternName && c.Kind == WideBlockWalker.CaptureKind.Text)
            .Take(2).ToArray() is not [{ Text: { Length: > 0 } name }]) return;
        if (walk.Captures.Where(c => c.QueueIndex == index && c.Key == TilePatternId && c.Kind == WideBlockWalker.CaptureKind.Integer)
            .Take(2).ToArray() is not [{ Integer: var pattern }]) return;
        np.StringFields[TilePatternName] = (pattern, name) switch
        {
            (0, "<No Pattern>") => "_No Pattern",
            (2, "Triangle") or (7, "Triangle Checkerboard") or (10, "Triangle Step") => name + " (bent)",
            _ => name,
        };
    }

    /// <summary>The straight drive curve under the keys the Revit 2022 walk gives it ("87:m_pCrv.origin@i", ".dirVec@i",
    /// ".endParams@i"). A framing line with only one known bound keeps just enough to project that end's elevation.</summary>
    private void AddDriveLine(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk, int rootClassId)
    {
        if (rootClassId < 0) return;
        // a framing family instance (beam, brace) owns a FamInstCurveDriver; its root R22 class is the FamilyInstance one
        bool framing = _walker.IsA(rootClassId, "FamilyInstance");
        // a scene also draws model and separation lines, whose CurveElem owns its driver the same way
        if (!framing && R22Id(rootClassId) is not (3148 or 3210 or 3134 or 598 or 3524)
            && !(_captureSceneMetadata && R22Id(rootClassId) == 838)) return;
        bool wall = R22Id(rootClassId) == 3524;
        int line = -1;
        if (!framing && R22Id(rootClassId) == 838)
        {
            // A model or separation line owns its driver through m_pCurveDriver, and the driver owns its curve through m_pCrv.
            // The driver may queue other lines; only the target of m_pCrv is the curve, as in CurveElementLength.
            int driver = SingleLinkedObject(walk, -1, "m_pCurveDriver");
            int curve = driver >= 0 && _walker.IsA(walk.Queue[driver], "CurveDriver") ? SingleLinkedObject(walk, driver, "m_pCrv") : -1;
            if (curve < 0 || _walker.Class(walk.Queue[curve])?.Name != "GLine") return;
            line = curve;
        }
        else
        for (int owner = 0; owner < walk.QueueEnd.Count; owner++)
        {
            if (!_walker.IsA(walk.Queue[owner], "CurveDriver")) continue;
            // only the driver the instance itself queued (the 2022 walk reads the line of a FamInstCurveDriver of the root queue)
            if (framing && (owner >= walk.QueueCountAtStart[0] || R22Id(walk.Queue[owner]) != 1708)) continue;
            if (wall && (owner >= walk.QueueCountAtStart[0] || _walker.Class(walk.Queue[owner])?.Name != "VWallDriver")) continue;
            if (framing)
            {
                // the driver queues other lines too (a second GLine); its own curve is the target of CurveDriver.m_pCrv
                if (walk.Captures.Where(c => c.QueueIndex == owner && c is { DeclaringClass: "CurveDriver", Field: "m_pCrv", TargetQueueIndex: not null })
                        .Take(2).ToArray() is [{ TargetQueueIndex: int curve }] && _walker.Class(walk.Queue[curve])?.Name == "GLine")
                {
                    if (line >= 0) return;
                    line = curve;
                }
                continue;
            }
            for (int child = walk.QueueCountAtStart[owner]; child < walk.QueueEnd[owner]; child++)
            {
                if (_walker.Class(walk.Queue[child])?.Name != "GLine") continue;
                if (line >= 0) return;
                line = child;
            }
        }
        if (line < 0) return;
        var values = new Dictionary<string, double>();
        foreach (var c in walk.Captures)
            if (c.QueueIndex == line && c.Kind == WideBlockWalker.CaptureKind.Real && c.Key.StartsWith(LineKeyPrefix, StringComparison.Ordinal)
                && double.IsFinite(c.Real))
                values[c.Key[LineKeyPrefix.Length..]] = c.Real;
        string[] targets = ["origin", "dirVec", "endParams"];
        string[] sources = ["m_origin", "m_dirVec", "m_endParams"];
        int[] counts = [3, 3, 2];
        for (int part = 0; part < 2; part++)
            for (int i = 0; i < counts[part]; i++)
                if (!values.ContainsKey($"{sources[part]}@{i}")) return;
        bool hasStart = values.TryGetValue("m_endParams@0", out double start);
        bool hasEnd = values.TryGetValue("m_endParams@1", out double end);
        if (!hasStart || !hasEnd)
        {
            if (!framing || !(hasStart || hasEnd)) return;
            np.DoubleFields["87:m_pCrv.origin@2"] = values["m_origin@2"];
            np.DoubleFields["87:m_pCrv.dirVec@2"] = values["m_dirVec@2"];
            if (hasStart) np.DoubleFields["87:m_pCrv.endParams@0"] = start;
            if (hasEnd) np.DoubleFields["87:m_pCrv.endParams@1"] = end;
            return;
        }
        for (int part = 0; part < 3; part++)
            for (int i = 0; i < counts[part]; i++)
                np.DoubleFields[$"87:m_pCrv.{targets[part]}@{i}"] = values[$"{sources[part]}@{i}"];
    }

    /// <summary>The single queued object linked to <paramref name="parent"/> (-1 for the root) through <paramref name="field"/>, or -1
    /// when there is none or more than one.</summary>
    internal static int SingleLinkedObject(WideBlockWalker.Walk walk, int parent, string field)
    {
        if (walk.QueueLinks is not { } links || links.Count != walk.Queue.Count) return -1;
        int match = -1;
        for (int i = 0; i < links.Count; i++)
        {
            if (links[i].Parent != parent || links[i].Field != field) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    internal const string MullionAxisKey = "wide:m_pCurve";
    private const string MullionReferencesKey = "scene:mullionRefs";

    /// <summary>The base and top level references of a column (FamilyInstance.m_refs, in that order), when neither end is
    /// attached to another element. The plain keys above keep only the last of the two.</summary>
    private void AddColumnLevels(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk)
    {
        if (!_captureSceneMetadata) return;
        var ends = walk.Records.Where(r => _walker.Class(r.ClassId)!.Name == "FamilyLevelRef").Select(r => r.Values).ToList();
        if (ends.Count != 2) return;
        // Each end must say whether it is attached: a field the schema did not decode is not an unattached end.
        if (ends.Exists(end => !TryInt(end, "m_attachedId", out int attached) || attached > 0)) return;
        // The level and the offset are stored only when decoded; a missing offset is not zero.
        var levels = new int[2];
        var offsets = new double[2];
        for (int i = 0; i < 2; i++)
            if (!TryInt(ends[i], "m_elemId", out levels[i]) || !TryReal(ends[i], "m_offset", out offsets[i]) || !double.IsFinite(offsets[i])) return;
        for (int i = 0; i < 2; i++)
        {
            np.Fields[ColumnLevelKey + i + ".level"] = levels[i];
            np.DoubleFields[ColumnLevelKey + i + ".offset"] = offsets[i];
        }
    }

    internal const string ColumnLevelKey = "wide:columnLevel";

    internal const string DriveLengthKey = "wide:driveLength";

    /// <summary>The nominal axis of a mullion for the scene: the GLine of the first reference (MullionSymFamRef) of its own symbol.
    /// Kept under a key of its own, which the parameter rules of the exports do not read.</summary>
    private void AddMullionAxis(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk, int rootClassId)
    {
        // A null slot does not queue an object. The first queue link can therefore belong to a later reference.
        if (!_captureSceneMetadata || rootClassId < 0 || _walker.Class(rootClassId)?.Name != "SysMullionFamSym"
            || walk.QueueLinks is not { } links
            || walk.Captures.Where(c => c.AtRoot && c.Key == MullionReferencesKey + "@0").Take(2).ToArray()
                is not [{ Kind: WideBlockWalker.CaptureKind.PointerClass, TargetQueueIndex: int reference }]
            || (uint)reference >= (uint)walk.Queue.Count || _walker.Class(walk.Queue[reference])?.Name != "MullionSymFamRef") return;
        int line = -1;
        for (int i = 0; i < links.Count && i < walk.Queue.Count; i++)
        {
            if (links[i].Parent != reference || links[i].Field != "m_pCurve") continue;
            if (line >= 0) return;
            line = i;
        }
        if (line < 0 || _walker.Class(walk.Queue[line])?.Name != "GLine") return;
        // The axis is the length only when both trims of this same reference are decoded as null: a trimmed end shortens it,
        // and a trim that was not decoded is not known to be absent.
        if (!IsNullPointer(walk, reference, "m_trimEnd0") || !IsNullPointer(walk, reference, "m_trimEnd1")) return;
        foreach (var c in walk.Captures)
            if (c.QueueIndex == line && c.Kind == WideBlockWalker.CaptureKind.Real && c.Key.StartsWith(LineKeyPrefix, StringComparison.Ordinal)
                && c.Key[LineKeyPrefix.Length..] is var part && (part.StartsWith("m_dirVec@", StringComparison.Ordinal) || part.StartsWith("m_endParams@", StringComparison.Ordinal)))
                np.DoubleFields[MullionAxisKey + "." + part[2..]] = c.Real;
    }

    /// <summary>Whether the pointer field of a queued object was decoded exactly once, as a null pointer.</summary>
    private static bool IsNullPointer(WideBlockWalker.Walk walk, int queueIndex, string field) =>
        walk.Captures.Where(c => c.QueueIndex == queueIndex && c.Field == field).ToList()
            is [{ Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: 0 }];

    /// <summary>Length in feet of the curve owned by a CurveElem or a FamilyInstance through its serialized driver.</summary>
    internal double? CurveElementLength(WideBlockWalker.Walk walk, bool allowApproximateEllipse = true)
    {
        if (!walk.Exact || walk.QueueLinks is not { } links || links.Count != walk.Queue.Count) return null;
        int driver = FindOwnedObject(-1, "m_pCurveDriver");
        if (driver < 0 || !_walker.IsA(walk.Queue[driver], "CurveDriver")) return null;
        int curve = FindOwnedObject(driver, "m_pCrv");
        if (curve < 0 || ReadValue(LineKeyPrefix + "m_endParams@0") is not double start
            || ReadValue(LineKeyPrefix + "m_endParams@1") is not double end) return null;

        double length = _walker.Class(walk.Queue[curve])?.Name switch
        {
            "GLine" => Math.Abs(end - start),
            // The radius and both endpoints must be set before testing for a full turn. Only exactly equal
            // endpoints imply a full turn, so a tiny nonzero sweep keeps its length.
            "GArc" when ReadValue("m_radius") is > 0 and < 1e29 and double radius
                && Math.Abs(start) < 1e29 && Math.Abs(end) < 1e29
                => (end == start ? 2 * Math.PI : Math.Abs(end - start)) * radius,
            "GEllipse" when allowApproximateEllipse && ReadValue("m_xLen") is > 0 and double xRadius
                && ReadValue("m_yLen") is > 0 and double yRadius
                => TfBlockDeserializer.MeasureCurveEllipse(start, end, xRadius, yRadius),
            _ => 0,
        };
        return double.IsFinite(length) && length > 1e-9 ? length : null;

        int FindOwnedObject(int parent, string field)
        {
            int match = -1;
            for (int i = 0; i < links.Count; i++)
            {
                if (links[i].Parent != parent || links[i].Field != field) continue;
                if (match >= 0) return -1;
                match = i;
            }
            return match;
        }

        double? ReadValue(string key)
        {
            double? result = null;
            foreach (var value in walk.Captures)
            {
                if (value.QueueIndex != curve || value.Kind != WideBlockWalker.CaptureKind.Real || value.Key != key) continue;
                if (result != null || !double.IsFinite(value.Real)) return null;
                result = value.Real;
            }
            return result;
        }
    }

    /// <summary>The nodes of the Hermite spline that drives a flexible duct or pipe (the GHermiteSpline its CurveDriver queued), seven
    /// values each (parameter, point, tangent), under the keys of the Revit 2022 walk ("87:m_pCrv.nodes", "87:m_pCrv.node{i}@{k}"), which
    /// ElementBuilder.FlexCurveLength reads. Nothing is written for another root, a driver without exactly one spline, or nodes that
    /// are not complete.</summary>
    private void AddFlexCurveNodes(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk, int rootClassId)
    {
        if (rootClassId < 0 || R22Id(rootClassId) is not (3177 or 3180)) return;
        int spline = -1;
        for (int owner = 0; owner < walk.QueueEnd.Count; owner++)
        {
            if (!_walker.IsA(walk.Queue[owner], "CurveDriver")) continue;
            for (int child = walk.QueueCountAtStart[owner]; child < walk.QueueEnd[owner]; child++)
            {
                if (_walker.Class(walk.Queue[child])?.Name != "GHermiteSpline") continue;
                if (spline >= 0) return;
                spline = child;
            }
        }
        if (spline < 0) return;
        var values = new List<double>();
        string[] order = ["m_iParametr", "m_iPoint@0", "m_iPoint@1", "m_iPoint@2", "m_iTangent@0", "m_iTangent@1", "m_iTangent@2"];
        foreach (var c in walk.Captures)
        {
            if (c.QueueIndex != spline || c.Kind != WideBlockWalker.CaptureKind.Real || !c.Key.StartsWith(SplineNodeKeyPrefix, StringComparison.Ordinal)) continue;
            if (c.Key[SplineNodeKeyPrefix.Length..] != order[values.Count % order.Length] || !double.IsFinite(c.Real)) return;
            values.Add(c.Real);
        }
        if (values.Count < 2 * order.Length || values.Count % order.Length != 0) return;
        for (int i = 0; i < values.Count; i++)
            np.DoubleFields[$"87:m_pCrv.node{i / order.Length}@{i % order.Length}"] = values[i];
        np.DoubleFields["87:m_pCrv.nodes"] = values.Count / order.Length;
    }

    /// <summary>The connectors of the element and their calculations under the keys of the Revit 2022 walk
    /// (<c>CopyOccurrence</c>): "771#k:m_nIndex" and the ConnectorId entries of connector k, "3556#j:..." (2381, 2382, 2380) for
    /// the j-th calculation of its class and "calc#n:class/occurrence" for the n-th calculation of any class. Unlike the 2022 walk
    /// this one knows which objects a connector queued: "771#k:m_mode" is its mode and "771#k:calcClass/calcOccurrence" name the
    /// calculation among its own modifiers (absent for a connector with none, such as a communication or surface connector).
    /// A ConnectorId item is stored before the Connector that holds it.</summary>
    private void AddConnectorRecords(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk)
    {
        var pending = new List<Dictionary<string, object?>>();
        var occurrences = new Dictionary<string, int>();
        var ownerOfQueued = new Dictionary<int, int>();
        int connectors = 0, calculations = 0;
        foreach (var (classId, queueIndex, values) in walk.Records)
        {
            string name = _walker.Class(classId)!.Name;
            if (name == "ConnectorId") { pending.Add(values); continue; }
            if (name == "Connector")
            {
                string prefix = "771#" + connectors.ToString(CultureInfo.InvariantCulture) + ":";
                np.Fields[prefix + "m_nIndex"] = Int(values, "m_nIndex", 0);
                np.Fields[prefix + "m_mode"] = Int(values, "m_mode", 0);
                if (queueIndex >= 0 && queueIndex < walk.QueueEnd.Count)
                    for (int child = walk.QueueCountAtStart[queueIndex]; child < walk.QueueEnd[queueIndex]; child++)
                        ownerOfQueued[child] = connectors;
                np.Fields[prefix + "m_arrRefs#"] = pending.Count;
                for (int i = 0; i < pending.Count; i++)
                {
                    np.Fields[$"{prefix}m_arrRefs@{i}:id"] = Int(pending[i], "m_id", 0);
                    np.Fields[$"{prefix}m_arrRefs@{i}:index"] = Int(pending[i], "m_nIndex", 0);
                    np.Fields[$"{prefix}m_arrRefs@{i}:type"] = Int(pending[i], "m_connType", 0);
                }
                pending.Clear();
                connectors++;
                continue;
            }
            int r22 = R22Id(classId);
            if (r22 == 3558 && ownerOfQueued.TryGetValue(queueIndex, out int segmentConnector)
                && values.GetValueOrDefault("m_paramOnCurve") is double parameter && double.IsFinite(parameter))
                np.DoubleFields[$"771#{segmentConnector}:m_paramOnCurve"] = parameter;
            if (r22 is not (3556 or 2380 or 2381 or 2382)) continue;
            int occurrence = occurrences.GetValueOrDefault(name);
            occurrences[name] = occurrence + 1;
            string order = "calc#" + calculations.ToString(CultureInfo.InvariantCulture) + ":";
            np.Fields[order + "class"] = r22;
            np.Fields[order + "occurrence"] = occurrence;
            string calc = r22.ToString(CultureInfo.InvariantCulture) + "#" + occurrence.ToString(CultureInfo.InvariantCulture) + ":";
            foreach (string field in new[] { "m_idSystem", "m_nSection", "m_eSystemType", "m_eDirection", "m_idDownstreamCircuit" })
                if (values.ContainsKey(field)) np.Fields[calc + field] = Int(values, field, 0);
            if (ownerOfQueued.TryGetValue(queueIndex, out int owner) && !np.Fields.ContainsKey($"771#{owner}:calcClass"))
            {
                np.Fields[$"771#{owner}:calcClass"] = r22;
                np.Fields[$"771#{owner}:calcOccurrence"] = occurrence;
            }
            calculations++;
        }
    }

    /// <summary>The grids of a curtain wall under the keys of the Revit 2022 walk: the SpacingRuleInst pair of its CGDriver
    /// (vertical, then horizontal) and the SpacingRule of each line spec of its type (<c>CopyOccurrence</c>).</summary>
    private void AddCurtainGridRecords(TfBlockDeserializer.NativeParams np, WideBlockWalker.Walk walk)
    {
        var instances = new List<Dictionary<string, object?>>();
        int rules = 0;
        foreach (var (classId, queueIndex, values) in walk.Records)
        {
            string name = _walker.Class(classId)!.Name;
            if (name == "SpacingRuleInst" && queueIndex >= 0 && queueIndex < walk.Queue.Count
                && _walker.IsA(walk.Queue[queueIndex], "WallCGDriver"))
                instances.Add(values);
            if (name != "SpacingRule") continue;
            string prefix = "1169#" + (rules++).ToString(CultureInfo.InvariantCulture) + ":";
            if (TryInt(values, "m_layoutType", out int layoutType)) np.Fields[prefix + "m_layoutType"] = layoutType;
            if (TryInt(values, "m_adjustBorder", out int adjustBorder)) np.Fields[prefix + "m_adjustBorder"] = adjustBorder;
            if (TryReal(values, "m_spacing", out double spacing)) np.DoubleFields[prefix + "m_spacing"] = spacing;
        }
        if (instances.Count != 2) return;
        for (int i = 0; i < 2; i++)
        {
            string prefix = "368#" + i.ToString(CultureInfo.InvariantCulture) + ":";
            if (TryInt(instances[i], "m_fixedNum", out int fixedNum)) np.Fields[prefix + "m_fixedNum"] = fixedNum;
            if (TryInt(instances[i], "m_justify", out int justify)) np.Fields[prefix + "m_justify"] = justify;
            if (TryReal(instances[i], "m_angle", out double angle)) np.DoubleFields[prefix + "m_angle"] = angle;
            if (TryReal(instances[i], "m_origin", out double origin)) np.DoubleFields[prefix + "m_origin"] = origin;
        }
    }

    private static bool TryInt(Dictionary<string, object?> values, string name, out int value)
    {
        if (values.GetValueOrDefault(name) is long raw && raw >= int.MinValue && raw <= int.MaxValue)
        {
            value = (int)raw;
            return true;
        }
        value = 0;
        return false;
    }

    private static bool TryReal(Dictionary<string, object?> values, string name, out double value)
    {
        if (values.GetValueOrDefault(name) is double raw)
        {
            value = raw;
            return true;
        }
        value = 0;
        return false;
    }

    private static int Int(Dictionary<string, object?> values, string name, int fallback) =>
        values.GetValueOrDefault(name) is long v && v >= int.MinValue && v <= int.MaxValue ? (int)v : fallback;

    private static double Real(Dictionary<string, object?> values, string name) =>
        values.GetValueOrDefault(name) is double v ? v : 0;
}
