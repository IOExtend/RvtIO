using System.Globalization;
using System.Runtime.InteropServices;
using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Parsing;

/// <summary>One piece of the centre line of a bar, in feet and model coordinates. A line is Origin + Axis * t for t in
/// [Start, End]; an arc is Origin (its centre) + Radius * (Axis cos a + Axis2 sin a) for a in [Start, End].</summary>
internal sealed record RebarSegment(bool IsArc, double[] Origin, double[] Axis, double[] Axis2, double Radius, double Start, double End)
{
    /// <summary>The segment moved by a Trf (row-major 3x3 followed by the origin: 12 numbers).</summary>
    internal RebarSegment Moved(double[] trf) =>
        this with { Origin = Point(trf, Origin), Axis = Vector(trf, Axis), Axis2 = IsArc ? Vector(trf, Axis2) : Axis2 };

    /// <summary>The lowest Z of the piece: the end points, and for an arc the lowest point of its circle when the arc passes it.</summary>
    internal double MinZ() => Range(2).Min;

    /// <summary>The least and greatest coordinate of the piece along one axis: its end points, and for an arc the extreme points
    /// of its circle that the arc passes.</summary>
    internal (double Min, double Max) Range(int k)
    {
        if (!IsArc)
        {
            double a = Origin[k] + Axis[k] * Start, b = Origin[k] + Axis[k] * End;
            return (Math.Min(a, b), Math.Max(a, b));
        }
        // c(a) = ck + r (xk cos a + yk sin a) = ck + r R cos(a - phi); greatest at a = phi, least at a = phi + pi (mod 2 pi)
        double first = Origin[k] + Radius * (Axis[k] * Math.Cos(Start) + Axis2[k] * Math.Sin(Start));
        double last = Origin[k] + Radius * (Axis[k] * Math.Cos(End) + Axis2[k] * Math.Sin(End));
        double min = Math.Min(first, last), max = Math.Max(first, last);
        double r = Math.Sqrt(Axis[k] * Axis[k] + Axis2[k] * Axis2[k]);
        if (r > 0)
        {
            double phi = Math.Atan2(Axis2[k], Axis[k]);
            double from = Math.Min(Start, End), to = Math.Max(Start, End);
            bool Passes(double angle) => angle + Math.Ceiling((from - angle) / (2 * Math.PI)) * 2 * Math.PI <= to;
            if (Passes(phi)) max = Math.Max(max, Origin[k] + Radius * r);
            if (Passes(phi + Math.PI)) min = Math.Min(min, Origin[k] - Radius * r);
        }
        return (min, max);
    }

    private static double[] Vector(double[] t, double[] v) =>
        [t[0] * v[0] + t[1] * v[1] + t[2] * v[2], t[3] * v[0] + t[4] * v[1] + t[5] * v[2], t[6] * v[0] + t[7] * v[1] + t[8] * v[2]];

    private static double[] Point(double[] t, double[] p)
    {
        var v = Vector(t, p);
        return [v[0] + t[9], v[1] + t[10], v[2] + t[11]];
    }
}

/// <summary>The bars one reinforcement element stands for: the bar type, the system it belongs to (RebarInSystem), and per bar the
/// centre line pieces in model coordinates (feet). <see cref="BarLength"/> is the stored length of one bar, when the element has one;
/// <see cref="ShapeName"/> is the name of the RebarShape of a shape driven bar (RebarInstBase.m_shapeId);
/// the diameters (feet) and the name are those of the bar type (RebarBarType.m_barNominalDiameter, m_barModelDiameter, SymbolInfo.m_name);
/// <see cref="LengthRoundingMillimetres"/> is the total length rounding of the document (ReinforcementSettings, nearest), 0 for none;
/// <see cref="InAssembly"/> is true for a bar that is a member of an assembly (AssemblyGroupMembership cell).
/// A RebarContainer holds no bars of its own: <see cref="Items"/> are its items (one bar each, <see cref="ItemIndex"/> is the index of the item
/// in the container) and <see cref="BarTypeName"/> is the name of the container type.
/// <see cref="OnlyBarOfSystem"/> is true for a RebarInSystem that is the one RebarInSystem of its system.
/// <see cref="ModelPaths"/> gives the bar paths with Revit model placement when it differs from the IFC exporter convention.
/// <see cref="PositionIndexes"/> is the 0-based bar position of each entry of <see cref="Bars"/> among the <see cref="PositionCount"/> positions of the
/// set (positions the set excludes have no bar); <see cref="Stepped"/> is true when the bars of a set written one by one stand at ModelPaths (one move), not at Bars (two moves, as the stored positions give).</summary>
internal sealed record RebarBars(int BarTypeId, int SystemId, double? BarLength, IReadOnlyList<IReadOnlyList<RebarSegment>> Bars,
    double NominalDiameter = 0, double ModelDiameter = 0, string? BarTypeName = null, double LengthRoundingMillimetres = 0, string? ShapeName = null,
    bool InAssembly = false, IReadOnlyList<RebarBars>? Items = null, int ItemIndex = -1, bool OnlyBarOfSystem = false, int ShapeId = 0, bool IsFreeForm = false,
    IReadOnlyList<IReadOnlyList<RebarSegment>>? ModelPaths = null, IReadOnlyList<int>? PositionIndexes = null, int PositionCount = 0, bool Stepped = false)
{
    internal RebarViewVisibility? ViewVisibility { get; init; }
    internal RebarSetValues? SetValues { get; init; }
}

internal sealed record RebarViewVisibility(IReadOnlySet<int> Solid, IReadOnlySet<int> Unobscured);

/// <summary>A beam system (JoistSystem): its type (JoistSystemAttr, <see cref="TypeName"/> from SymbolInfo.m_name) and the beams it holds
/// (HeldBeam.m_existingBeamId, in stored order, deleted ones left out).</summary>
internal sealed record JoistSystemData(int TypeId, string? TypeName, IReadOnlyList<int> BeamIds);

/// <summary>What only a scene reads of a reinforcement element, so that the exports stay as they are: the bars of a set that
/// <see cref="RebarBars"/> does not give (bars of varying length, the held instances of an area reinforcement) and the stored values
/// of an area reinforcement or a fabric area; a fabric sheet has its type and the values of its area.</summary>
internal sealed record SceneReinforcement(RebarBars? Bars = null, AreaReinforcementValues? Area = null, FabricAreaValues? FabricArea = null,
    int? SheetTypeId = null, (double Length, double Width)? CutSize = null, int? ContainerTypeId = null);

/// <summary>One layer of a RebarSystem as stored. Face 0 is the exterior one and direction 0 the major one; a hook type name is null
/// where the layer has no hook or the name of its hook type was not read.</summary>
internal sealed record AreaReinforcementLayer(int Face, int Direction, bool Active, bool FloorParameters, double Spacing, int Lines,
    int BarTypeId, string? BarTypeName, int HookTypeId, string? HookTypeName, int HookOrientation);

/// <summary>The layers, the layout rule and the additional cover offsets (feet) of a RebarSystem.</summary>
internal sealed record AreaReinforcementValues(IReadOnlyList<AreaReinforcementLayer> Layers, int? LayoutRule, double? TopOffset, double? BottomOffset);

/// <summary>The stored values of a FabricArea; lengths are in feet.</summary>
internal sealed record FabricAreaValues(int SheetTypeId, int LapSplicePosition, double MajorLapSplice, double MinorLapSplice, double CoverOffset,
    int? Location = null);

/// <summary>The reinforcement and the beam systems of a file by element id.</summary>
internal sealed record AreaSketchPlane(double[] Origin, double[] XAxis, double[] YAxis);

/// <summary>One stored value under the id of its parameter: a row of the element's parameter stores, or a field of the record that
/// is what Revit shows for that built-in parameter. HOST_ID_PARAM holds the host of a bar.</summary>
internal readonly record struct StoredRebarValue(int ParameterId, Model.StorageType Type, object Value);

internal sealed record ReinforcementData(Dictionary<uint, RebarBars> Bars, Dictionary<uint, JoistSystemData> Joists,
    Dictionary<uint, AreaSketchPlane> AreaPlanes, Dictionary<uint, bool> WireframePlans,
    Dictionary<uint, ViewModelDisplay> ThreeDimensionalDisplay,
    Dictionary<int, GraphicalColumnSchedule> ColumnSchedules, Dictionary<int, GraphicalColumnPlacement> ColumnPlacements,
    Dictionary<uint, PlanWire> PlanWires, Dictionary<uint, IReadOnlyList<MatchlineSegment>> Matchlines)
{
    /// <summary>Assembly code to description; null for a code the file describes in more than one way.</summary>
    internal Dictionary<string, string?> AssemblyDescriptions { get; } = new(StringComparer.Ordinal);
    internal Dictionary<int, string?> FillPatternCaptions { get; } = new();
    internal Dictionary<int, string?> KeyNames { get; } = new();
    /// <summary>The axis length of each mitred mullion type, which is the Length of its mullions.</summary>
    internal Dictionary<int, double> MitredMullionAxes { get; } = new();
    /// <summary>What reinforcement bars, containers and bar types store as parameters, by element.</summary>
    internal Dictionary<uint, IReadOnlyList<StoredRebarValue>> StoredValues { get; } = new();
    internal Dictionary<uint, SceneReinforcement> Scene { get; } = [];
    /// <summary>The members the structural connections join; null where the connections were not all read.</summary>
    internal HashSet<int>? ConnectedMembers { get; set; }
    internal double? PipeFittingAnnotationSize { get; set; }
    internal double? DuctFittingAnnotationSize { get; set; }
    internal (double PaperSize, int Drop, int Rise)? ConduitRiseDropSymbol { get; set; }
    internal (double PaperSize, int Drop, int Rise)? CableTrayRiseDropSymbol { get; set; }
    internal Dictionary<uint, ViewModelDisplay> SectionDisplays { get; } = [];
    internal HashSet<int> ViewsWithoutAnalyticalModels { get; } = [];
    internal Dictionary<uint, ElectricalCircuit> Circuits { get; } = [];
    internal HomeRunArrowSettings? HomeRunArrows { get; set; }
    /// <summary>The plane of the plan, section and 3D views, by the fields of the view block.</summary>
    internal Dictionary<uint, (double[] Origin, double[] Horiz, double[] Vert, double[] ViewDir)> ViewPlanes { get; } = [];
}

/// <summary>
/// Centre lines of the reinforcement of a Revit file, read with the schema-driven field walk (<see cref="WideBlockWalker"/>, classes and
/// fields by NAME of the file's own schema, so every release is read the same way).
///   Rebar (shape driven): RebarInstBase.m_oCacheData -> RebarInstCache -> m_noSelfIntersectingCenterlineCurves[0] -> OneBarCenterlineCurves
///     -> the GLine / GArc pieces of the first bar; bar i is that bar moved by RebarInstBase.m_barPositionsRelativeToFirstBarArr[i] (a Trf).
///   RebarSystem (area reinforcement): four RebarSystemLayer, each with m_uncutCurves (one GLine per bar, already placed); the
///     RebarInSystem element (HeldRebarInstanceKey.m_layer, m_systemId) is the bars of one layer.
/// The queued objects of a walk are numbered in reading order; the children of a queued object are the queue entries it appended
/// (<see cref="WideBlockWalker.Walk.QueueCountAtStart"/> .. <see cref="WideBlockWalker.Walk.QueueEnd"/>), which is how a pointer array is
/// followed. An element whose structure is not the one above (other curve classes, counts that do not add up) yields nothing.
/// </summary>
internal static partial class RebarReader
{
    private const string Positions = "m_barPositionsRelativeToFirstBarArr";

    internal static string? Key(SchemaClass declaring, SchemaField field)
    {
        string name = declaring.Name;
        bool wanted = name switch
        {
            "GCurve" => field.Name == "m_endParams",
            "GLine" or "GArc" or "Trf" or "OneBarCenterlineCurves" or "RebarInstCache" or "HeldRebarInstanceKey" or "Outline" => true,
            "HeldRebarInstance" => field.Name == "m_rebarInSystemId",
            "RebarInstBase" => field.Name is Positions or "m_barTypeId" or "m_barLength" or "m_includedBars" or "m_numberOfBarPositions" or "m_individualBarsTrf" or "m_shapeId"
                or "m_hookTypeId0" or "m_hookTypeId1" or "m_hookOrient0" or "m_hookOrient1" or "m_endTreatmentTypeId0" or "m_endTreatmentTypeId1"
                or "m_orientationAngleAtStart" or "m_orientationAngleAtEnd" or "m_couplerId"
                or "m_endPar" or "m_maxSpacing" or "m_layoutRule" or "m_includeFirstBar" or "m_includeLastBar" or "m_distributionType" or "m_numberingPartition",
            "std::pair< ElementId, ParamVectorIterator >" => field.Name == "first",
            "ParamVectorIterator" => field.Name is "m_index" or "m_ste",
            "ParamVectorValues" => field.Name == "m_doubles",
            "ParamVectorIdMap" => field.Name == "m_map",
            "RebarShape" => field.Name is "m_hookOri" or "m_style" or "m_oMultiplanarDefinition" or "m_stirrupTieAttachment" or "m_higherEnd" or "m_orientationAngle",
            "RebarShapeDefinitionBySegments" => field.Name is "m_edges" or "m_vertices",
            "RebarShapeEdge" => field.Name is "m_constraints" or "m_arcHeightParamId" or "m_radiusParamId" or "m_type",
            "RebarShapeVertex" => field.Name is "m_constraints" or "m_bendAngle" or "m_turn",
            "RebarShapeConstraintEdgeLength" => field.Name is "m_paramId" or "m_refType",
            "RebarShapeConstraintProjEdgeLength" => field.Name is "m_paramId" or "m_refType",
            "XYZ" => field.Name == "m_xyz",
            "RebarHookType" => field.Name is "m_hookAngle" or "m_straightLineMultiplier" or "m_style",
            "std::pair< ElementId, HookLengthSettings >" => field.Name == "first",
            "HookLengthSettings" => field.Name is "m_hookLength" or "m_offsetLength" or "m_tangentLength",
            "RebarSystemLayer" => field.Name is "m_barType" or "m_active" or "m_uncutCurves" or "m_individualLineTrf"
                or "m_uncutRebarInstances" or "m_includedUncutBars"
                or "m_spacing" or "m_hookType" or "m_face" or "m_direction" or "m_hookOrientation" or "m_numberOfLines" or "m_bUseFloorParameters",
            "RebarSystem" => field.Name is "m_additionalTopCoverOffset" or "m_additionalBottomCoverOffset" or "m_ruleType",
            "FabricSheet" => field.Name is "m_sheetTypeId" or "m_oBendingPolyLine" or "m_sheetBoundaryCacheInSheetSpace",
            "CurveLoop" => field.Name == "m_curves",
            "FabricWireType" => field.Name == "m_wireDiameter",
            "FabricSheetType" => field.Type != 14 || field.Name is "m_sheetMaterial" or "m_majorDirectionWireType" or "m_minorDirectionWireType",
            "NumberingPartitionDataCell" => field.Name == "m_numberingPartition",
            NumberOfSchema => field.Name == "first",
            "SubelementId" => field.Name is "m_elementId" or "m_subelementKeyValue",
            "std::pair< SubelementId, int >" => field.Name == "second",
            "NumberingSchema" => field.Name is "m_numberingParameterId" or "m_minimumNumberOfDigits",
            "StructuralConnectionHandler" => field.Name == "m_inputMemberIds",
            "InputMemberId" => field.Name == "m_elementId",
            "FabricArea" => field.Name is "m_fabricSheetTypeId" or "m_lapSplicePosition" or "m_majorLapSpliceLength"
                or "m_minorLapSpliceLength" or "m_coverOffset" or "m_hostId" or "m_fabricLocation",
            "RebarVarDistribData" => field.Name == "m_arrVarianceData",
            "RebarSystemBase" => field.Name is "m_sketchId" or "m_hostId",
            "DBView" => field.Name == "m_pViewDisplayMgr",
            "ViewDisplayModel" => field.Name is "m_surfaces" or "m_bShowSurfacePatterns" or "m_edges" or "m_transparency",
            "ViewDisplayMgr" => field.Name == "m_lighting",
            "ViewDisplayLighting" or "ViewDisplayShadows" => true,
            "Sketch" => field.Name is "m_absorbedCurves" or "m_pPlane" or "m_sketchPlaneId",
            "SketchBase" => field.Name == "m_userId",
            "ElementIdPlusIndex" => field.Name == "m_elementId",
            "SlopeOffsetCurveData" => field.Name is "m_definingCurve" or "m_angle",
            "SlopeCurveData" => field.Name == "m_useAngle",
            "ProfileRoof" => field.Name == "m_upToLevelId",
            "SlabShapeEditGStep" => field.Name == "m_dormant",
            "Roof" => field.Name is "m_extrusionDepth" or "m_baseOffset" or "m_baseLevelId",
            "FaceRoof" => field.Name == "m_facesOnTop",
            "CoverSettingsCell" => field.Name == "m_active",
            "BaseRailing" => field.Name == "m_stairsRailingAttrId",
            "Symbol" => field.Name == "m_renderStyleId",
            "HostFaceInfo" => field.Name is "m_paramId" or "m_setting",
            "ConnectorDataCell" => field.Name == "m_domain",
            "std::pair< ElementId, ElementId >" => field.Name is "first" or "second",
            "NamedParam" => field.Name is "m_paramId" or "m_value" or "m_int",
            "Matchline" => field.Name is "m_sketchId" or "m_bottomLevelId" or "m_topLevelId"
                or "m_bottomOffset" or "m_topOffset",
            "Plane" => field.Name is "m_origin" or "m_xVec" or "m_yVec",
            "RebarInSystem" => field.Name == "m_systemId",
            "RebarContainer" => field.Name is "m_rebarContainerTypeId" or "m_hostId",
            "Rebar" => field.Name == "m_hostId",
            "Element" => field.Name is "m_cellList" or "m_createdPhaseId" or "m_demolishedPhaseId" or "m_assocLevelId",
            "RebarVisibilityCell" => field.Name is "m_showSolidViewIds" or "m_detailViewIds",
            "FamilyInstance" => field.Name is "m_instOrigin" or "m_RefDir" or "m_zAxis",
            "GroupMembership" => field.Name == "m_groupId",
            "RebarBarType" => field.Name is "m_barDiameter" or "m_barNominalDiameter" or "m_barModelDiameter" or "m_standardBendDiam" or "m_standardHookBendDiam" or "m_stirrupTieBendDiam"
                or "m_maximumBendRadius" or "m_deformationType" or "m_barMaterial" or "m_barStyleCategory",
            "SymbolInfo" => field.Name == "m_name",
            "JoistSystem" => field.Name == "m_symbolId",
            "HeldBeam" => field.Name is "m_existingBeamId" or "m_beamDeleted",
            "ForgeTypeId" => field.Name == "m_typeId",
            "FillPattern" => field.Name == "m_name" || field is { Name: "m_grids" or "m_gridsArr", Type: 14, Mods: 0x51 },
            "RefTableElem" => field.Name == "m_name",
            "RebarRoundingDataItem" => field.Name is "m_totalLengthRounding" or "m_totalLengthRoundingMethod",
            "RbsPipeSettingsElem" => field.Name is "m_bPipeUseAnnoScaleFor1LineFittings" or "m_dPipeFittingAnnotationSize",
            "RbsDuctSettingsElem" => field.Name == "m_dDuctFittingAnnotationSize",
            "ConduitSettingsElem" or "CableTraySettingsElem" =>
                field.Name is "m_dRiseDropAnnotationSize" or "m_e1LineDropType" or "m_e1LineRiseType",
            _ => false,
        };
        if (!wanted || field.Type == 9)
            return ViewTransparencyReader.Key(declaring, field) ?? GraphicalColumnScheduleReader.Key(declaring, field)
                ?? PlanWireReader.Key(declaring, field) ?? ViewCategoryFilterReader.Key(declaring, field)
                ?? ViewProjectionStyleReader.Key(declaring, field) ?? ViewPlaneReader.Key(declaring, field);
        string key = name + "." + field.Name;
        return field.Name is "m_includedBars" or "m_includedUncutBars" or "m_doubles" or "m_absorbedCurves"
            or "m_showSolidViewIds" or "m_detailViewIds"
            ? WideBlockWalker.AllItemsKeyPrefix + key : key;
    }

    internal static WideBlockWalker CreateWalker(SchemaDocument schema, ElementIdMap? ids = null, bool parameterStores = false) =>
        new(schema, Key, parameterStores ? ["ClassificationEntry", "HeldElement", .. WideNativeParams.StoreRowClasses] : ["ClassificationEntry"],
            captureRootPointers: true, ids: ids);

    /// <summary>The entries of an assembly code table. Copies or tables that give a code different descriptions
    /// leave it null: which one is current is not known.</summary>
    internal static void AddAssemblyCodes(Dictionary<string, string?> codes, WideBlockWalker.Walk table)
    {
        foreach (var (_, _, values) in table.Records)
            if (values.GetValueOrDefault("m_key") is string { Length: > 0 } key
                && values.GetValueOrDefault("m_description") is string description)
                codes[key] = codes.TryGetValue(key, out var prior) && prior != description ? null : description;
    }

    /// <summary>The stored parameter values of one reinforcement element or bar type; of the stores only those that were read
    /// to their end.</summary>
    internal static List<StoredRebarValue> StoredValuesOf(WideBlockWalker walker, WideBlockWalker.Walk walk,
        Dictionary<int, List<WideBlockWalker.Capture>> byQueue, bool isBarType)
    {
        var result = new List<StoredRebarValue>();
        int leading = WideNativeParams.LeadingParameterStoreCount(walker, walk);
        if (walk.QueueEnd.Count >= leading)
            foreach (var (classId, queue, values) in walk.Records)
            {
                if (queue < 0 || queue >= leading || values.GetValueOrDefault("m_paramId") is not long parameter
                    || parameter is < int.MinValue or > int.MaxValue) continue;
                object? value = values.GetValueOrDefault("m_value");
                switch (walker.Class(classId)?.Name)
                {
                    case "ParamValueDouble" when value is double number && Model.Parameter.IsSetDouble(number):
                        result.Add(new((int)parameter, Model.StorageType.Double, number)); break;
                    case "ParamValueInt" when value is long whole and >= int.MinValue and <= int.MaxValue:
                        result.Add(new((int)parameter, Model.StorageType.Integer, (int)whole)); break;
                    case "ParamValueAString" when value is string text:
                        result.Add(new((int)parameter, Model.StorageType.String, text)); break;
                    case "ParamValueElementId" when value is long reference and >= int.MinValue and <= int.MaxValue:
                        result.Add(new((int)parameter, Model.StorageType.ElementId, (int)reference)); break;
                }
            }
        var root = byQueue.GetValueOrDefault(-1);
        if (!isBarType)
        {
            if ((IntegerOf(root, "Rebar.m_hostId") ?? IntegerOf(root, "RebarContainer.m_hostId") ?? IntegerOf(root, "RebarSystemBase.m_hostId")
                ?? IntegerOf(root, "FabricArea.m_hostId")) is > 0 and <= int.MaxValue and long host)
                result.Add(new((int)BuiltInParameter.HOST_ID_PARAM, Model.StorageType.ElementId, (int)host));
            if (GroupOf(walker, walk, byQueue) is > 0 and <= int.MaxValue and long assembly)
                result.Add(new((int)BuiltInParameter.ASSEMBLY_NAME, Model.StorageType.ElementId, (int)assembly));
            // a set keeps its partition in its bar instance, a system in a cell; the items of a container each have their own
            string partitionKey = IntegerOf(root, "Rebar.m_hostId") != null ? "RebarInstBase.m_numberingPartition" : "NumberingPartitionDataCell.m_numberingPartition";
            if (byQueue.Values.SelectMany(list => list).FirstOrDefault(c => c.Key == partitionKey).Text is { Length: > 0 } partition)
                result.Add(new((int)BuiltInParameter.NUMBER_PARTITION_PARAM, Model.StorageType.String, partition));
            // the element of a fabric sheet does not hold its phases
            if (IntegerOf(root, "FabricSheet.m_sheetTypeId") != null)
                foreach (var (parameter, field) in new[] { (BuiltInParameter.PHASE_CREATED, "Element.m_createdPhaseId"), (BuiltInParameter.PHASE_DEMOLISHED, "Element.m_demolishedPhaseId") })
                    if (IntegerOf(root, field) is >= -1 and <= int.MaxValue and long phase)
                        result.Add(new((int)parameter, Model.StorageType.ElementId, (int)phase));
            return result;
        }
        void Number(BuiltInParameter parameter, string field)
        {
            // the body of the type holds the value the record stores; it replaces one the store listed for the same parameter
            if (RealOf(root, "RebarBarType." + field) is double number && Model.Parameter.IsSetDouble(number) && number > 0)
            {
                result.RemoveAll(value => value.ParameterId == (int)parameter);
                result.Add(new((int)parameter, Model.StorageType.Double, number));
            }
        }
        void Whole(BuiltInParameter parameter, string field, Model.StorageType type)
        {
            if (IntegerOf(root, "RebarBarType." + field) is >= int.MinValue and <= int.MaxValue and long whole)
            {
                result.RemoveAll(value => value.ParameterId == (int)parameter);
                result.Add(new((int)parameter, type, (int)whole));
            }
        }
        // Revit 2020 keeps one diameter
        if (RealOf(root, "RebarBarType.m_barNominalDiameter") == null) Number(BuiltInParameter.REBAR_BAR_DIAMETER, "m_barDiameter");
        Number(BuiltInParameter.REBAR_BAR_DIAMETER, "m_barNominalDiameter");
        Number(BuiltInParameter.REBAR_MODEL_BAR_DIAMETER, "m_barModelDiameter");
        Number(BuiltInParameter.REBAR_STANDARD_BEND_DIAMETER, "m_standardBendDiam");
        Number(BuiltInParameter.REBAR_STANDARD_HOOK_BEND_DIAMETER, "m_standardHookBendDiam");
        Number(BuiltInParameter.REBAR_BAR_STIRRUP_BEND_DIAMETER, "m_stirrupTieBendDiam");
        Number(BuiltInParameter.REBAR_BAR_MAXIMUM_BEND_RADIUS, "m_maximumBendRadius");
        Whole(BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE, "m_deformationType", Model.StorageType.Integer);
        Whole(BuiltInParameter.MATERIAL_ID_PARAM, "m_barMaterial", Model.StorageType.ElementId);
        // Revit captions the style category of a bar type "Subcategory".
        Whole(BuiltInParameter.REBAR_BAR_STYLE, "m_barStyleCategory", Model.StorageType.ElementId);
        if (byQueue.Values.SelectMany(list => list).FirstOrDefault(c => c.Key == "SymbolInfo.m_name").Text is { Length: > 0 } name)
            result.Add(new((int)BuiltInParameter.SYMBOL_NAME_PARAM, Model.StorageType.String, name));
        return result;
    }

    /// <summary>The number of an element in each numbering schema (NumberingDataCell). A number of a part of the element, such as one
    /// bar of a varying set, is not the element's.</summary>
    internal static IEnumerable<(int Schema, int Number)> ReadNumbers(uint id, IEnumerable<WideBlockWalker.Capture> captures)
    {
        long schema = -1, element = -1, part = 0;
        foreach (var c in captures)
            if (c.Key == NumberOfSchema + ".first") schema = c.Integer;
            else if (c.Key == "SubelementId.m_elementId") element = c.Integer;
            else if (c.Key == "SubelementId.m_subelementKeyValue") part = c.Integer;
            else if (c.Key == "std::pair< SubelementId, int >.second" && element == id && part == -1
                && schema is > 0 and <= int.MaxValue && c.Integer is > 0 and <= int.MaxValue) yield return ((int)schema, (int)c.Integer);
    }

    private const string NumberOfSchema = "std::pair< ElementId, std::pair< SubelementId, int > >";

    /// <summary>The stored fields of a fabric sheet type, by the built-in parameter that shows each.</summary>
    internal static List<StoredRebarValue> SheetTypeValues(List<WideBlockWalker.Capture>? root)
    {
        var result = new List<StoredRebarValue>();
        foreach (var (parameter, field) in SheetTypeLengths)
            if (RealOf(root, "FabricSheetType." + field) is double length && Model.Parameter.IsSetDouble(length))
                result.Add(new(parameter, Model.StorageType.Double, length));
        foreach (var (parameter, field) in SheetTypeWholes)
            if (IntegerOf(root, "FabricSheetType." + field) is >= -1 and <= int.MaxValue and long whole)
                result.Add(new(parameter, field.StartsWith("m_sheetMaterial", StringComparison.Ordinal) || field.EndsWith("WireType", StringComparison.Ordinal)
                    ? Model.StorageType.ElementId : Model.StorageType.Integer, (int)whole));
        // a calculated mass is not the stored one
        if (IntegerOf(root, "FabricSheetType.m_isSheetMassCalculated") == 0 && RealOf(root, "FabricSheetType.m_userEnteredSheetMass") is double mass
            && Model.Parameter.IsSetDouble(mass) && mass > 0)
            result.Add(new(SheetMass, Model.StorageType.Double, mass));
        return result;
    }

    // Built-in parameters that BuiltInParameter does not name; their captions are in the parameter table.
    internal const int SheetMass = -1017621, MajorLapSplice = -1017605, MinorLapSplice = -1017606, MajorLayoutPattern = -1017611, MinorLayoutPattern = -1017618,
        OverallLength = -1017607, MajorStart = -1017609, MajorEnd = -1017610, OverallWidth = -1017614, MinorStart = -1017616, MinorEnd = -1017617,
        MajorWires = -1017612, MinorWires = -1017619, MajorWireType = -1017603, MinorWireType = -1017604;

    private static readonly (int Parameter, string Field)[] SheetTypeLengths =
    [
        (MajorLapSplice, "m_majorLapSpliceLength"), (MinorLapSplice, "m_minorLapSpliceLength"),
        (OverallLength, "m_overallLength"), (MajorStart, "m_majorStartOverhang"), (MajorEnd, "m_majorEndOverhang"), (-1017613, "m_majorSpacing"),
        (OverallWidth, "m_overallWidth"), (MinorStart, "m_minorStartOverhang"), (MinorEnd, "m_minorEndOverhang"), (-1017620, "m_minorSpacing"),
    ];

    private static readonly (int Parameter, string Field)[] SheetTypeWholes =
    [
        (MajorLayoutPattern, "m_majorLayoutPattern"), (MinorLayoutPattern, "m_minorLayoutPattern"),
        (MajorWires, "m_majorNumberOfWires"), (MinorWires, "m_minorNumberOfWires"),
        ((int)BuiltInParameter.MATERIAL_ID_PARAM, "m_sheetMaterial"),
        (MajorWireType, "m_majorDirectionWireType"), (MinorWireType, "m_minorDirectionWireType"),
    ];

    /// <summary>The text Revit shows for a fill pattern: its name, or the solid fill for a pattern without line grids.
    /// Copies that disagree or have an unread grid array leave it null.</summary>
    internal static void AddFillPatternCaption(Dictionary<int, string?> captions, int id, WideBlockWalker walker, WideBlockWalker.Walk pattern)
    {
        var names = pattern.Captures.Where(c => c.Key == "FillPattern.m_name").Take(2).ToArray();
        if (names is not [{ Text: { } name, QueueIndex: var owner }]) return;
        var counts = pattern.Captures.Where(c => c.QueueIndex == owner && c.Kind == WideBlockWalker.CaptureKind.Integer
            && c.Key is "FillPattern.m_grids#" or "FillPattern.m_gridsArr#").Take(2).ToArray();
        string? caption = null;
        // Null slots do not queue a grid. Match the decoded grids of this array to its stored count.
        if (counts is [{ Integer: var count, Field: var field }] && pattern.QueueLinks is { } links
            && count == Enumerable.Range(0, links.Count).Count(i => links[i].Parent == owner && links[i].Field == field
                && walker.Class(pattern.Queue[i])?.Name == "FillGrid"))
            caption = count == 0 ? "<Solid fill>" : name;
        captions[id] = captions.TryGetValue(id, out var prior) && prior != caption ? null : caption;
    }

    /// <summary>The name of a key schedule row, which is what a parameter referring to the row shows. Copies that disagree
    /// leave it null.</summary>
    internal static void AddKeyName(Dictionary<int, string?> names, int id, WideBlockWalker.Walk entry)
    {
        if (entry.Captures.Where(c => c.Key == "RefTableElem.m_name").Take(2).ToArray() is not [{ Text: { } name }]) return;
        names[id] = names.TryGetValue(id, out var prior) && prior != name ? null : name;
    }

    /// <summary>The lighting of a 3D view's display manager, read from the fields the manager itself or its inline lighting
    /// and shadow settings own; a field the walk did not capture reads -1.</summary>
    internal static ViewLighting ReadLighting(WideBlockWalker.Walk view, int manager)
    {
        long Field(string key) => view.Captures
            .Where(f => f.QueueIndex == manager && f.Key == key)
            .Select(f => f.Integer).DefaultIfEmpty(-1).First();
        return new(Field("ViewDisplayMgr.m_lighting"), Field("ViewDisplayLighting.m_ambientLightIntensity"),
            Field("ViewDisplayLighting.m_sunlightIntensity"), Field("ViewDisplayLighting.m_shadowIntensity"),
            Field("ViewDisplayLighting.m_sunAndShadowSettingsId"), Field("ViewDisplayShadows.m_castShadows"),
            Field("ViewDisplayShadows.m_ambientShadows"));
    }

    /// <summary>True for the schema of Revit 2020 and 2021, whose RebarSystemLayer has no m_uncutCurves: the bars of a system are the held
    /// instances of its RebarSystemGStep, not curves of the layers.</summary>
    internal static bool HeldLayout(FileSchema schema) =>
        schema.ByName("RebarSystemLayer") is { } layer && layer.Fields.All(f => f.Name != "m_uncutCurves");

    internal static ReinforcementData Read(
        IReadOnlyList<IReadOnlyList<byte[]>> streams, FileSchema schema, IReadOnlySet<uint> wanted,
        IReadOnlyDictionary<Guid, SchemaField[]?>? entitySchemas = null, bool passUnknownEntities = false,
        IReadOnlyList<PartitionFraming.Framed?>? framed = null, ElementIdMap? ids = null, bool collectPrintGraphics = true,
        bool readSceneTables = false, bool readSceneBars = false, bool readConnections = false)
    {
        var result = new Dictionary<uint, RebarBars>();
        var joists = new Dictionary<uint, JoistSystemData>();
        var joistTypeNames = new Dictionary<int, string>();
        var shapeNames = new Dictionary<int, string>();
        var areaPlanes = new Dictionary<uint, AreaSketchPlane>();
        var wireframePlans = new Dictionary<uint, bool>();
        var threeDimensionalDisplay = new Dictionary<uint, ViewModelDisplay>();
        var columnSchedules = new Dictionary<int, GraphicalColumnSchedule>();
        var columnPlacements = new Dictionary<int, GraphicalColumnPlacement>();
        var reinforcement = new ReinforcementData(result, joists, areaPlanes, wireframePlans, threeDimensionalDisplay,
            columnSchedules, columnPlacements, new(), new());
        var wire = schema.ByName("RbsWireCurve")?.Id;
        var circuit = schema.ByName("RbsElectricalSystem")?.Id;
        var wireSettings = schema.ByName("RbsWireSettingsElem")?.Id;
        var matchline = schema.ByName("Matchline")?.Id;
        var rebar = schema.ByName("Rebar")?.Id;
        var system = schema.ByName("RebarSystem")?.Id;
        var inSystem = schema.ByName("RebarInSystem")?.Id;
        var barType = schema.ByName("RebarBarType")?.Id;
        var settings = schema.ByName("ReinforcementSettings")?.Id;
        var shape = schema.ByName("RebarShape")?.Id;
        var hookType = schema.ByName("RebarHookType")?.Id;
        // the container classes exist in the schema of Revit 2022 and later; a file without them has no containers
        var container = schema.ByName("RebarContainer")?.Id;
        var containerType = schema.ByName("RebarContainerType")?.Id;
        var joist = schema.ByName("JoistSystem")?.Id;
        var joistType = schema.ByName("JoistSystemAttr")?.Id;
        var plan = schema.ByName("DBViewPlan")?.Id;
        var threeDimensionalView = schema.ByName("DBView3d")?.Id;
        var sectionView = schema.ByName("DBViewSection")?.Id;
        var graphicalView = schema.ByName("DBViewGraphSchedColumn")?.Id;
        var graphicalViewport = schema.ByName("GCSViewport")?.Id;
        var pipeSettings = schema.ByName("RbsPipeSettingsElem")?.Id;
        var ductSettings = schema.ByName("RbsDuctSettingsElem")?.Id;
        var conduitSettings = schema.ByName("ConduitSettingsElem")?.Id;
        var traySettings = schema.ByName("CableTraySettingsElem")?.Id;
        if (rebar == null || system == null || inSystem == null || barType == null || settings == null || shape == null || joist == null || joistType == null) return reinforcement;
        var assemblyCodes = readSceneTables ? schema.ByName("AssemblyCodeTable")?.Id : null;
        var fillPattern = readSceneTables ? schema.ByName("FillPatternElem")?.Id : null;
        var keyEntry = readSceneTables ? schema.ByName("RefTableElem")?.Id : null;
        var walker = CreateWalker(schema.Document, ids, parameterStores: readSceneTables);
        if (entitySchemas != null) walker.UseEntitySchemas(entitySchemas, passUnknownEntities);
        var layers = new Dictionary<uint, List<Layer>>();
        var members = new Dictionary<uint, (int System, int Layer, int Index, bool InAssembly)>();
        var diameters = new Dictionary<int, (double Nominal, double Model, string? Name)>();
        var barKinds = new Dictionary<int, BarKind>();
        var shapeDefinitions = new Dictionary<int, ShapeDefinition>();
        var shapeStyles = new Dictionary<int, (int? Style, int? Attachment)>();
        var hookNames = new Dictionary<int, string>();
        var ownRounding = new HashSet<uint>();
        var hookKinds = new Dictionary<int, HookKind>();
        var pending = new Dictionary<uint, PendingBar>();
        var barVisibility = new Dictionary<uint, RebarViewVisibility>();
        var containers = new Dictionary<uint, (int TypeId, int HostId, bool InAssembly, List<PendingBar> Items)>();
        var containerNames = new Dictionary<int, string>();
        var held = new Dictionary<(uint System, int Layer, int Index), PendingBar>();
        var areaSketches = new Dictionary<uint, uint>();
        var areaValues = new Dictionary<uint, AreaReinforcementValues>();
        var sceneHeld = new Dictionary<(uint System, int Layer, int Index), PendingBar>();
        var heldCounts = new Dictionary<(uint System, int Layer), int>();
        var fabricArea = readSceneTables ? schema.ByName("FabricArea")?.Id : null;
        var heldElement = readSceneTables ? schema.ByName("HeldElement")?.Id : null;
        var fabricSheet = readSceneTables ? schema.ByName("FabricSheet")?.Id : null;
        var fabricSheetType = readSceneTables ? schema.ByName("FabricSheetType")?.Id : null;
        var wireType = readSceneTables ? schema.ByName("FabricWireType")?.Id : null;
        var numbering = readSceneTables ? schema.ByName("NumberingSchema")?.Id : null;
        // A recovery walk can find connections but cannot prove their absence.
        var connected = readConnections && WideElementRecords.IdWidth(schema) is int idWidth
            && framed is { Count: > 0 } && framed.All(frame => frame?.IdWidth == idWidth) ? new HashSet<int>() : null;
        var connection = connected != null ? schema.ByName("StructuralConnectionHandler") : null;
        var inputMember = schema.ByName("InputMemberId");
        int? memberSize = connection?.Fields.Any(field => field.Name == "m_inputMemberIds" && field.Mods == 0x50 && field.Ref == inputMember?.Id) == true
            && inputMember != null ? schema.FixedSize(inputMember.Id) : null;
        var connectionClasses = connection == null ? null : schema.Classes.Keys.Where(cls => schema.IsSubclassOf(cls, connection.Id)).ToHashSet();
        bool IsConnection(int cls) => connectionClasses?.Contains(cls) == true;
        bool connectionUnread = false;
        var numberings = new Dictionary<int, (int Parameter, int Digits)>();
        var numbers = new Dictionary<uint, List<(int Schema, int Number)>>();
        var areaOfSheet = new Dictionary<uint, uint>();
        var matchlineSketches = new Dictionary<uint, uint>();
        bool heldLayout = HeldLayout(schema);
        double rounding = 0;
        int pipeSettingsCount = 0, ductSettingsCount = 0, conduitSettingsCount = 0, traySettingsCount = 0, wireSettingsCount = 0;
        void NoteAnalyticalModels(uint viewId, WideBlockWalker.Walk view)
        {
            ViewCategoryFilterReader.Read(walker, view, out bool? excluded);
            if (excluded == true) reinforcement.ViewsWithoutAnalyticalModels.Add((int)viewId);
            if (ViewPlaneReader.Read(view) is { } viewPlane) reinforcement.ViewPlanes.TryAdd(viewId, viewPlane);
        }
        void Keep(uint id, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue, bool isBarType)
        {
            if (!reinforcement.StoredValues.ContainsKey(id) && StoredValuesOf(walker, walk, byQueue, isBarType) is { Count: > 0 } stored)
                reinforcement.StoredValues.Add(id, stored);
            if (!isBarType && ReadNumbers(id, walk.Captures).ToList() is { Count: > 0 } own) numbers.TryAdd(id, own);
        }
        var mullionType = readSceneTables ? schema.ByName("SysMullionFamSym")?.Id : null;
        // every field of a mullion type: its trim objects share class names with curves the other readers must not capture
        WideBlockWalker? mullionWalker = null;
        // roofs and floors by the sketch lines that give them a slope
        var footprintRoof = readSceneTables ? schema.ByName("ProfileRoof")?.Id : null;
        var extrusionRoof = readSceneTables ? schema.ByName("Roof")?.Id : null;
        var faceRoof = readSceneTables ? schema.ByName("FaceRoof")?.Id : null;
        var floor = readSceneTables ? schema.ByName("Floor")?.Id : null;
        var ceiling = readSceneTables ? schema.ByName("Ceiling")?.Id : null;
        var varSketch = readSceneTables ? schema.ByName("VarSketch")?.Id : null;
        var sloped = new HashSet<uint>();
        var outlined = new HashSet<uint>();
        var extruded = new HashSet<uint>();
        // the sketch of an element by the element that names it; null where two do
        var sketchOf = new Dictionary<uint, (long Plane, List<uint> Lines)?>();
        // The narrow element walk of Revit 2022 ends before the cover settings of some of these records.
        var wall = readSceneBars ? schema.ByName("SWall")?.Id : null;
        var arcWall = readSceneBars ? schema.ByName("ArcWall")?.Id : null;
        var stairs = readSceneBars ? schema.ByName("StairsElement")?.Id : null;
        var covers = new Dictionary<uint, List<(int ParamId, int TypeId)>>();
        var edited = new Dictionary<uint, int?>(); // 1 for a floor whose shape is edited; null where two copies differ
        var family = readSceneTables ? schema.ByName("Family")?.Id : null;
        var connectors = new Dictionary<uint, List<StoredRebarValue>?>();
        void NoteCovers(uint id, WideBlockWalker.Walk host)
        {
            if (!host.Exact) return;
            var read = HostCovers(host.Captures);
            // Two copies that differ give no cover, and the element walk, which read one of them, none either.
            // Copies that disagree on whether any cover is active prove none (-2); copies that differ only in type keep the covers
            // they share, whose type is -1 where they disagree.
            if (!covers.TryAdd(id, read) && !covers[id].SequenceEqual(read))
            {
                bool bothActive = covers[id].Count > 0 && read.Count > 0 && covers[id].TrueForAll(cover => cover.TypeId != -2);
                covers[id] = covers[id].Concat(read).Select(cover => (cover.ParamId, bothActive ? -1 : -2)).Distinct().ToList();
            }
        }
        // The type a railing stores, and the material of a slab edge type, which the element read does not give in every layout.
        var railing = readSceneBars ? schema.ByName("BaseRailing")?.Id : null;
        var edgeSlabType = readSceneTables ? schema.ByName("EdgeSlabAttr")?.Id : null;
        var links = new Dictionary<uint, (BuiltInParameter Parameter, long Target)?>();
        bool ReadClass(int cls) => cls == railing || cls == edgeSlabType || cls == wall || cls == arcWall || cls == stairs || cls == family || cls == footprintRoof || cls == extrusionRoof || cls == faceRoof || cls == floor || cls == ceiling || cls == varSketch || cls == mullionType || cls == assemblyCodes || cls == fillPattern || cls == keyEntry || cls == fabricArea || cls == fabricSheet || cls == fabricSheetType || cls == wireType
            || cls == numbering || IsConnection(cls) || cls == rebar || cls == system || cls == inSystem || cls == barType || cls == settings
            || cls == shape || cls == joist || cls == joistType || cls == hookType || cls == container || cls == containerType
            || collectPrintGraphics && (cls == ductSettings || cls == pipeSettings || cls == conduitSettings || cls == traySettings
                || cls == wire || cls == circuit || cls == wireSettings || cls == matchline
                || cls == graphicalView || cls == graphicalViewport || cls == plan || cls == threeDimensionalView || cls == sectionView);
        bool rootsCovered = WideElementRecords.VisitRoots(streams, schema, wanted, ReadClass, (id, data, offset, size, cls) =>
        {
            if (cls == ceiling) { outlined.Add(id); return; }
            if (cls == floor)
            {
                sloped.Add(id);
                outlined.Add(id);
                var slab = walker.Run(data, offset, size, cls);
                if (!slab.Exact) return;
                int shape = slab.Captures.Any(c => c.Key == "SlabShapeEditGStep.m_dormant" && c.Integer == 0) ? 1 : 0;
                if (!edited.TryAdd(id, shape) && edited[id] != shape) edited[id] = null;
                if (readSceneBars) NoteCovers(id, slab);
                return;
            }
            if (cls == wall || cls == arcWall || cls == stairs) { NoteCovers(id, walker.Run(data, offset, size, cls)); return; }
            if (cls == railing || cls == edgeSlabType)
            {
                var owner = walker.Run(data, offset, size, cls);
                if (!owner.Exact) return;
                var (parameter, key) = cls == railing ? (BuiltInParameter.ELEM_TYPE_PARAM, "BaseRailing.m_stairsRailingAttrId")
                    : (BuiltInParameter.SLAB_EDGE_MATERIAL_PARAM, "Symbol.m_renderStyleId");
                (BuiltInParameter, long)? read = (parameter, owner.Captures.FirstOrDefault(c => c.AtRoot && c.Key == key).Integer);
                if (!links.TryAdd(id, read) && links[id] != read) links[id] = null;
                return;
            }
            if (cls == family)
            {
                var loaded = walker.Run(data, offset, size, cls, trackQueueLinks: true);
                if (!loaded.Exact || loaded.QueueLinks is not { } links) return;
                var read = ElectricalConnector(loaded.Captures, queue => links[queue].Parent);
                if (!connectors.TryAdd(id, read) && (connectors[id] is not { } prior || !prior.SequenceEqual(read))) connectors[id] = null;
                return;
            }
            if (cls == varSketch)
            {
                var drawn = walker.Run(data, offset, size, cls);
                if (!drawn.Exact || drawn.Captures.FirstOrDefault(c => c.Key == "SketchBase.m_userId").Integer is not (> 0 and <= int.MaxValue and long user)) return;
                var lines = drawn.Captures.Where(c => c.Key == "ElementIdPlusIndex.m_elementId" && c.Integer is > 0 and <= int.MaxValue)
                    .Select(c => (uint)c.Integer).ToList();
                long plane = drawn.Captures.FirstOrDefault(c => c.Key == "Sketch.m_sketchPlaneId").Integer;
                if (!sketchOf.TryAdd((uint)user, (plane, lines))) sketchOf[(uint)user] = null;
                return;
            }
            if (cls == footprintRoof || cls == extrusionRoof || cls == faceRoof)
            {
                var roof = walker.Run(data, offset, size, cls);
                if (!roof.Exact) return;
                var roofQueue = ByQueue(roof);
                var root = roofQueue.GetValueOrDefault(-1);
                if (cls == footprintRoof) sloped.Add(id);
                if (cls == extrusionRoof) extruded.Add(id);
                var values = cls == footprintRoof ? FootprintRoofValues(StoredValuesOf(walker, roof, roofQueue, isBarType: false), root) : RoofFieldValues(root);
                if (values.Count > 0) reinforcement.StoredValues.TryAdd(id, values);
                return;
            }
            if (cls == mullionType)
            {
                mullionWalker ??= new(schema.Document, (declaring, field) => declaring.Name + "." + field.Name, [], ids: ids);
                var mullion = mullionWalker.Run(data, offset, size, cls, trackQueueLinks: true);
                if (MitredMullionAxis(classId => mullionWalker.Class(classId)?.Name, mullion) is { } axis) reinforcement.MitredMullionAxes.TryAdd((int)id, axis);
                return;
            }
            if (cls == assemblyCodes)
            {
                var table = walker.Run(data, offset, size, cls);
                if (table.Exact) AddAssemblyCodes(reinforcement.AssemblyDescriptions, table);
                return;
            }
            if (cls == fillPattern)
            {
                var pattern = walker.Run(data, offset, size, cls, trackQueueLinks: true);
                if (pattern.Exact) AddFillPatternCaption(reinforcement.FillPatternCaptions, (int)id, walker, pattern);
                return;
            }
            if (cls == keyEntry)
            {
                var entry = walker.Run(data, offset, size, cls);
                if (entry.Exact) AddKeyName(reinforcement.KeyNames, (int)id, entry);
                return;
            }
            if (cls == fabricArea)
            {
                var area = walker.Run(data, offset, size, cls);
                if (!area.RootRead) return;
                var areaQueue = ByQueue(area);
                Keep(id, area, areaQueue, isBarType: false);
                if (ReadFabricArea(areaQueue.GetValueOrDefault(-1)) is { } values) reinforcement.Scene.TryAdd(id, new(FabricArea: values));
                foreach (var (classId, _, entry) in area.Records)
                {
                    if (classId != heldElement || entry.GetValueOrDefault("m_elemDeleted") is not 0L
                        || entry.GetValueOrDefault("m_elemId") is not (long sheet and > 0 and <= int.MaxValue)) continue;
                    // Distinct live areas make the owner unknown, regardless of record order.
                    uint sheetId = (uint)sheet;
                    if (!areaOfSheet.TryAdd(sheetId, id) && areaOfSheet[sheetId] != id) areaOfSheet[sheetId] = 0;
                }
                return;
            }
            if (cls == fabricSheet)
            {
                var sheet = walker.Run(data, offset, size, cls);
                if (!sheet.RootRead) return;
                var sheetQueue = ByQueue(sheet);
                Keep(id, sheet, sheetQueue, isBarType: false);
                if (IntegerOf(sheetQueue.GetValueOrDefault(-1), "FabricSheet.m_sheetTypeId") is (-1 or (> 0 and <= int.MaxValue)) and long sheetType)
                    reinforcement.Scene.TryAdd(id, new(SheetTypeId: (int)sheetType, CutSize: CutSize(walker, sheet, sheetQueue)));
                return;
            }
            if (cls == wireType)
            {
                var wireWalk = walker.Run(data, offset, size, cls);
                // no scene element is a wire type: its diameter is kept under that of a bar, for the areas of the sheet types
                if (wireWalk.RootRead && RealOf(ByQueue(wireWalk).GetValueOrDefault(-1), "FabricWireType.m_wireDiameter") is double diameter
                    && Model.Parameter.IsSetDouble(diameter) && diameter > 0)
                    reinforcement.StoredValues.TryAdd(id, [new((int)BuiltInParameter.REBAR_BAR_DIAMETER, Model.StorageType.Double, diameter)]);
                return;
            }
            if (cls == fabricSheetType)
            {
                var type = walker.Run(data, offset, size, cls);
                if (type.RootRead && SheetTypeValues(ByQueue(type).GetValueOrDefault(-1)) is { Count: > 0 } fields) reinforcement.StoredValues.TryAdd(id, fields);
                return;
            }
            if (IsConnection(cls))
            {
                if (connectionUnread) return;
                var joined = walker.Run(data, offset, size, cls);
                const string listKey = "StructuralConnectionHandler.m_inputMemberIds#";
                if (!joined.RootRead || memberSize is not > 0 || joined.Captures.FirstOrDefault(field => field.AtRoot
                    && field.Key == listKey) is not { Key: listKey, Offset: >= 0 and var at } list)
                {
                    connectionUnread = true;
                    return;
                }
                // Only IDs captured inside this inline array are evidence about the connection.
                int count = 0;
                long first = at + sizeof(uint), end = first + list.Integer * memberSize.Value;
                foreach (var member in joined.Captures)
                    if (member.Key == "InputMemberId.m_elementId" && member.IsElementId && member.QueueIndex == -1
                        && member.Offset >= first && member.Offset < end && member.Integer is > 0 and <= int.MaxValue)
                    {
                        count++;
                        connected!.Add((int)member.Integer);
                    }
                connectionUnread = count != list.Integer;
                return;
            }
            if (cls == numbering)
            {
                var root = ByQueue(walker.Run(data, offset, size, cls)).GetValueOrDefault(-1);
                if (IntegerOf(root, "NumberingSchema.m_numberingParameterId") is < 0 and >= int.MinValue and long parameter)
                    numberings.TryAdd((int)id, ((int)parameter, (int)Math.Clamp(IntegerOf(root, "NumberingSchema.m_minimumNumberOfDigits") ?? 1, 1, 20)));
                return;
            }
            if (cls == ductSettings)
            {
                var settingsWalk = walker.Run(data, offset, size, cls);
                ductSettingsCount++;
                reinforcement.DuctFittingAnnotationSize = ductSettingsCount == 1 && settingsWalk.Exact
                    && settingsWalk.Captures.FirstOrDefault(field => field is { AtRoot: true,
                        Key: "RbsDuctSettingsElem.m_dDuctFittingAnnotationSize" }).Real is > 0 and double sizeOnPaper
                    && double.IsFinite(sizeOnPaper)
                        ? sizeOnPaper : null;
                return;
            }
            if (cls == pipeSettings)
            {
                var settingsWalk = walker.Run(data, offset, size, cls);
                pipeSettingsCount++;
                reinforcement.PipeFittingAnnotationSize = pipeSettingsCount == 1 && settingsWalk.Exact
                    && settingsWalk.Captures.Any(field => field is { AtRoot: true,
                        Key: "RbsPipeSettingsElem.m_bPipeUseAnnoScaleFor1LineFittings", Integer: 1 })
                    && settingsWalk.Captures.FirstOrDefault(field => field is { AtRoot: true,
                        Key: "RbsPipeSettingsElem.m_dPipeFittingAnnotationSize" }).Real is > 0 and double sizeOnPaper
                    && double.IsFinite(sizeOnPaper)
                        ? sizeOnPaper : null;
                return;
            }
            if (cls == conduitSettings || cls == traySettings)
            {
                bool conduit = cls == conduitSettings;
                string owner = conduit ? "ConduitSettingsElem" : "CableTraySettingsElem";
                var settingsWalk = walker.Run(data, offset, size, cls);
                var captured = settingsWalk.Captures.Where(field => field.AtRoot).ToList();
                double diameter = captured.FirstOrDefault(field => field.Key == owner + ".m_dRiseDropAnnotationSize").Real;
                (double, int, int)? symbol = (conduit ? ++conduitSettingsCount : ++traySettingsCount) == 1 && settingsWalk.Exact
                    && diameter > 0 && double.IsFinite(diameter)
                    && captured.Where(field => field.Key == owner + ".m_e1LineDropType").ToArray() is [var drop]
                    && captured.Where(field => field.Key == owner + ".m_e1LineRiseType").ToArray() is [var rise]
                        ? (diameter, (int)drop.Integer, (int)rise.Integer) : null;
                if (conduit) reinforcement.ConduitRiseDropSymbol = symbol;
                else reinforcement.CableTrayRiseDropSymbol = symbol;
                return;
            }
            if (cls == wire)
            {
                if (PlanWireReader.Read(walker.Run(data, offset, size, cls)) is { } path)
                    reinforcement.PlanWires.TryAdd(id, path);
                return;
            }
            if (cls == circuit)
            {
                if (PlanWireReader.ReadCircuit(walker.Run(data, offset, size, cls)) is { } read)
                    reinforcement.Circuits.TryAdd(id, read);
                return;
            }
            if (cls == wireSettings)
            {
                var read = PlanWireReader.ReadArrowSettings(walker.Run(data, offset, size, cls));
                reinforcement.HomeRunArrows = ++wireSettingsCount == 1 ? read : null;
                return;
            }
            if (cls == matchline)
            {
                if (ReadMatchlineSketch(walker.Run(data, offset, size, cls)) is uint sketchId)
                    matchlineSketches.TryAdd(id, sketchId);
                return;
            }
            if (cls == graphicalView)
            {
                var view = walker.Run(data, offset, size, cls);
                if (GraphicalColumnScheduleReader.ReadView(view) is { } schedule)
                    columnSchedules.TryAdd((int)id, schedule with
                    {
                        HiddenCategories = ViewCategoryFilterReader.Read(walker, view, out _),
                        CategoryProjection = ViewProjectionStyleReader.Category(walker, view, (int)BuiltInCategory.OST_StructuralColumns),
                        StickProjection = ViewProjectionStyleReader.Category(walker, view,
                            (int)BuiltInCategory.OST_StructuralColumnStickSymbols),
                        ElementProjections = ViewProjectionStyleReader.Elements(walker, view),
                    });
                return;
            }
            if (cls == graphicalViewport)
            {
                if (GraphicalColumnScheduleReader.ReadPlacement(walker.Run(data, offset, size, cls)) is { } placement)
                    columnPlacements.TryAdd((int)id, placement);
                return;
            }
            if (cls == plan)
            {
                // The file schema reaches the display manager through inline RVT link overrides.
                var view = walker.Run(data, offset, size, cls);
                NoteAnalyticalModels(id, view);
                if (view.Exact && view.RootPointers?.TryGetValue("DBView.m_pViewDisplayMgr", out int manager) == true
                    && walker.Class(view.Queue[manager])?.Name == "ViewDisplayMgr"
                    && view.Captures.Any(field => field is { Key: "ViewDisplayModel.m_surfaces", Integer: 1 }
                        && field.QueueIndex == manager))
                    wireframePlans.TryAdd(id, view.Captures.Any(field =>
                        field is { Key: "ViewDisplayModel.m_bShowSurfacePatterns", Integer: 1 }
                        && field.QueueIndex == manager));
                return;
            }
            if (cls == threeDimensionalView || cls == sectionView)
            {
                var view = walker.Run(data, offset, size, cls);
                NoteAnalyticalModels(id, view);
                if (view.Exact && view.RootPointers?.TryGetValue("DBView.m_pViewDisplayMgr", out int manager) == true
                    && walker.Class(view.Queue[manager])?.Name == "ViewDisplayMgr")
                {
                    long Field(string key, long fallback) => view.Captures
                        .Where(f => f.QueueIndex == manager && f.Key == key)
                        .Select(f => f.Integer).DefaultIfEmpty(fallback).First();
                    if (Field("ViewDisplayModel.m_surfaces", -1) is >= 1 and <= int.MaxValue and long surfaces
                        && Field("ViewDisplayModel.m_transparency", -1) is >= 0 and <= 100 and long transparency
                        && Field("ViewDisplayModel.m_edges", -1) is >= 0 and <= 1 and long edges)
                    {
                        var display = ViewTransparencyReader.Apply(walker, view,
                            new((int)surfaces, edges == 1, Field("ViewDisplayModel.m_bShowSurfacePatterns", 0) == 1,
                                (int)transparency));
                        display = display with { Lighting = ReadLighting(view, manager) };
                        if (cls == sectionView)
                        {
                            if (display.ElementTransparency is { Count: > 0 } || display.CategoryTransparency is { Count: > 0 })
                                reinforcement.SectionDisplays.TryAdd(id, display);
                        }
                        else
                        {
                            var hiddenCategories = ViewCategoryFilterReader.Read(walker, view, out bool? analyticalModelsExcluded);
                            threeDimensionalDisplay.TryAdd(id, display with
                            {
                                HiddenCategories = hiddenCategories,
                                AnalyticalModelsExcluded = analyticalModelsExcluded,
                            });
                        }
                    }
                }
                return;
            }
            var walk = walker.Run(data, offset, size, cls, cls == shape ? (w, first) => ConstraintsValid(walker, w, first) : null);
            // The parameter stores are read first, so an element whose walk stops later still has them.
            var byQueue = ByQueue(walk);
            if (readSceneTables && (cls == rebar || cls == system || cls == inSystem || cls == container) && walk.RootRead) Keep(id, walk, byQueue, isBarType: false);
            if (cls == rebar && ReadViewVisibility(walker, walk) is { } visibility) barVisibility[id] = visibility;
            if ((cls == rebar || cls == system || cls == inSystem || cls == barType) && HoldsRounding(walker, walk)) ownRounding.Add(id);
            if (cls == system && walk.RootRead &&
                walk.Captures.FirstOrDefault(capture => capture.AtRoot && capture.Key == "RebarSystemBase.m_sketchId").Integer is > 0 and <= int.MaxValue and long sketch)
                areaSketches.TryAdd(id, (uint)sketch);
            // The bar of a Rebar that stopped behind an extensible storage entity is its RebarInstance, read before the entity payloads.
            if (cls == rebar && walk.BeforeEntityBlobs() is { } beforeBlobs)
            {
                if (ReadPending(walker, beforeBlobs, ByQueue(beforeBlobs)) is { } afterEntity) pending.TryAdd(id, afterEntity);
                return;
            }
            // a type or shape block may stop at a class the schema does not declare after its name (RebarShape: tag 31065); an element must be whole
            if (!walk.RootRead || walk.Error != null && cls != shape && cls != barType && cls != joistType) return;
            if (readSceneTables && cls == barType) Keep(id, walk, byQueue, isBarType: true);
            if (cls == barType)
            {
                double? Real(string key) => byQueue.GetValueOrDefault(-1)?.Where(c => c.Key == key && c.Kind == WideBlockWalker.CaptureKind.Real)
                    .Select(c => (double?)c.Real).FirstOrDefault();
                string? name = byQueue.Values.SelectMany(list => list).Where(c => c.Key == "SymbolInfo.m_name").Select(c => c.Text).FirstOrDefault();
                if (Real("RebarBarType.m_barNominalDiameter") is double nominal && Real("RebarBarType.m_barModelDiameter") is double model)
                    diameters.TryAdd((int)id, (nominal, model, name));
                // Revit 2020 keeps one diameter
                else if (Real("RebarBarType.m_barDiameter") is double single) diameters.TryAdd((int)id, (single, single, name));
                if (ReadBarKind(byQueue) is { } kind) barKinds.TryAdd((int)id, kind);
            }
            else if (cls == hookType)
            {
                var root = byQueue.GetValueOrDefault(-1);
                if (RealOf(root, "RebarHookType.m_hookAngle") is double angle && RealOf(root, "RebarHookType.m_straightLineMultiplier") is double multiplier
                    && Integer(root, "RebarHookType.m_style") is long style)
                    hookKinds.TryAdd((int)id, new HookKind(angle, multiplier, (int)style));
                if (byQueue.Values.SelectMany(list => list).Where(c => c.Key == "SymbolInfo.m_name").Select(c => c.Text).FirstOrDefault() is { } hookName)
                    hookNames.TryAdd((int)id, hookName);
            }
            else if (cls == containerType)
            {
                if (byQueue.Values.SelectMany(list => list).Where(c => c.Key == "SymbolInfo.m_name").Select(c => c.Text).FirstOrDefault() is { } containerName)
                {
                    containerNames.TryAdd((int)id, containerName);
                    if (readSceneTables)
                        reinforcement.StoredValues.TryAdd(id, [new((int)BuiltInParameter.SYMBOL_NAME_PARAM, Model.StorageType.String, containerName)]);
                }
            }
            else if (cls == container)
            {
                // The stored type of a container depends neither on its host nor on its items; Scene checks the class it names.
                if (readSceneTables && walk.RootRead
                    && IntegerOf(byQueue.GetValueOrDefault(-1), "RebarContainer.m_rebarContainerTypeId") is > 0 and <= int.MaxValue and long stored)
                    reinforcement.Scene.TryAdd(id, new(ContainerTypeId: (int)stored));
                if (ReadContainer(walker, walk, byQueue) is { } found) containers.TryAdd(id, found);
            }
            else if (cls == settings) rounding = Rounding(byQueue);
            else if (cls == shape)
            {
                if (byQueue.Values.SelectMany(list => list).Where(c => c.Key == "SymbolInfo.m_name").Select(c => c.Text).FirstOrDefault() is { } shapeName)
                    shapeNames.TryAdd((int)id, shapeName);
                int? ShapeField(string key) => IntegerOf(byQueue.GetValueOrDefault(-1) ?? [], key) is long value ? (int)value : null;
                shapeStyles.TryAdd((int)id, (ShapeField("RebarShape.m_style"), ShapeField("RebarShape.m_stirrupTieAttachment")));
                if (ReadShapeDefinition(walker, walk, byQueue) is { } definition) shapeDefinitions.TryAdd((int)id, definition);
            }
            else if (cls == joistType)
            {
                if (byQueue.Values.SelectMany(list => list).Where(c => c.Key == "SymbolInfo.m_name").Select(c => c.Text).FirstOrDefault() is { } typeName)
                    joistTypeNames.TryAdd((int)id, typeName);
            }
            else if (cls == joist) { if (ReadJoist(byQueue) is { } found) joists.TryAdd(id, found); }
            else if (cls == rebar)
            {
                if (ReadRebar(walker, walk, byQueue) is { } bars) result.TryAdd(id, bars);
                else if (ReadPending(walker, walk, byQueue) is { } shapeDriven) pending.TryAdd(id, shapeDriven);
            }
            else if (cls == system)
            {
                if (ReadLayers(walker, walk, byQueue) is { } found) layers.TryAdd(id, found);
                if (heldLayout)
                {
                    foreach (var ((layer, index), bar) in ReadHeld(walk.Captures)) held.TryAdd((id, layer, index), bar);
                }
                else if (readSceneBars)
                {
                    foreach (var ((layer, index), bar) in ReadHeld(walk.Captures, stepsWhenEmpty: true)) sceneHeld.TryAdd((id, layer, index), bar);
                    foreach (var layer in walk.Captures.Where(c => c.Key == "HeldRebarInstanceKey.m_layer").GroupBy(c => (int)c.Integer))
                        heldCounts.TryAdd((id, layer.Key), layer.Count());
                }
                if (readSceneTables && ReadAreaValues(byQueue) is { } values) areaValues.TryAdd(id, values);
            }
            else if (ReadMember(walker, walk, byQueue) is { } member) members.TryAdd(id, member);
        }, framed, ids, connected != null ? IsConnection : null);
        if (rootsCovered && !connectionUnread) reinforcement.ConnectedMembers = connected;
        void AddStored(uint id, BuiltInParameter parameter, Model.StorageType type, object value) =>
            reinforcement.StoredValues[id] = [.. reinforcement.StoredValues.GetValueOrDefault(id) ?? [], new((int)parameter, type, value)];
        foreach (var (id, reshaped) in edited)
            if (reshaped is int flag) AddStored(id, (BuiltInParameter)SlabShapeEdited, Model.StorageType.Integer, flag);
        foreach (var (id, read) in covers)
            foreach (var (parameter, type) in read)
                AddStored(id, (BuiltInParameter)parameter, Model.StorageType.ElementId, type);
        foreach (var (id, link) in links)
            if (link is (var parameter, > 0 and <= int.MaxValue and var target))
                AddStored(id, parameter, Model.StorageType.ElementId, (int)target);
        foreach (var (id, read) in connectors)
            foreach (var value in read ?? [])
                AddStored(id, (BuiltInParameter)value.ParameterId, value.Type, value.Value!);
        foreach (var id in extruded)
            if (sketchOf.GetValueOrDefault(id) is var (plane, _) && plane is > 0 and <= int.MaxValue)
                AddStored(id, BuiltInParameter.SKETCH_PLANE_PARAM, Model.StorageType.ElementId, (int)plane);
        var lineIds = sloped.Concat(outlined).SelectMany(id => sketchOf.GetValueOrDefault(id)?.Lines ?? []).ToHashSet();
        if (lineIds.Count > 0)
        {
            var slopes = new Dictionary<uint, SketchSlope>();
            WideElementRecords.VisitRoots(streams, schema, lineIds, cls => walker.IsA(cls, "CurveElem"), (id, data, offset, size, cls) =>
            {
                var line = walker.Run(data, offset, size, cls);
                if (!line.Exact) return;
                var read = SketchSlopeOf(line.Captures);
                // an ellipse or a spline has no length here
                if (line.Queue.Any(item => walker.IsA(item, "GCurve") && walker.Class(item)?.Name is not ("GLine" or "GArc")))
                    read = read with { Length = null };
                slopes.TryAdd(id, read);
            }, framed, ids);
            SketchSlope? Line(uint line) => slopes.TryGetValue(line, out var read) ? read : null;
            foreach (var id in sloped)
                if (sketchOf.GetValueOrDefault(id) is var (_, lines) && SlopeOf(lines.Select(Line)) is double slope)
                    AddStored(id, BuiltInParameter.ROOF_SLOPE, Model.StorageType.Double, slope);
            foreach (var id in outlined)
                if (sketchOf.GetValueOrDefault(id) is var (_, lines) && PerimeterOf(lines.Select(Line)) is double perimeter)
                    AddStored(id, BuiltInParameter.HOST_PERIMETER_COMPUTED, Model.StorageType.Double, perimeter);
        }
        if (areaSketches.Count > 0 || matchlineSketches.Count > 0)
        {
            const string curvesKey = WideBlockWalker.AllItemsKeyPrefix + "Sketch.m_absorbedCurves";
            var planes = new Dictionary<uint, AreaSketchPlane>();
            var matchlineProfiles = new Dictionary<uint, IReadOnlyList<MatchlineSegment>>();
            var matchlineIds = matchlineSketches.Values.ToHashSet();
            WideElementRecords.VisitRoots(streams, schema, areaSketches.Values.Concat(matchlineIds).ToHashSet(),
                cls => walker.IsA(cls, "Sketch"), (id, data, offset, size, cls) =>
            {
                var walk = walker.Run(data, offset, size, cls);
                if (matchlineIds.Contains(id) && ReadMatchlineProfile(walker, walk, curvesKey) is { } profile)
                    matchlineProfiles.TryAdd(id, profile);
                // A sketch with a single direction line takes its reinforcement boundary from the host face.
                if (!walk.RootRead || walk.Captures.FirstOrDefault(c => c.AtRoot && c.Key == curvesKey + "#").Integer != 1
                    || walk.Captures.FirstOrDefault(c => c.AtRoot && c.Key == curvesKey + "@0") is not
                        { Kind: WideBlockWalker.CaptureKind.PointerClass, Integer: >= 0 and <= int.MaxValue } direction
                    || walker.Class((int)direction.Integer)?.Name != "GLine"
                    || walk.RootPointers?.TryGetValue("Sketch.m_pPlane", out int plane) != true
                    || plane >= walk.QueueEnd.Count || walker.Class(walk.Queue[plane])?.Name != "Plane")
                    return;

                double[]? Vector(string field)
                {
                    var values = walk.Captures.Where(c => c.QueueIndex == plane && c.Kind == WideBlockWalker.CaptureKind.Real
                        && c.Field == field).Select(c => c.Real).ToArray();
                    return values.Length == 3 && values.All(double.IsFinite) ? values : null;
                }
                if (Vector("m_origin") is { } origin && Vector("m_xVec") is { } x && Vector("m_yVec") is { } y)
                    planes.TryAdd(id, new(origin, x, y));
            }, framed, ids);
            foreach (var (id, sketch) in areaSketches)
                if (planes.TryGetValue(sketch, out var plane)) areaPlanes.Add(id, plane);
            foreach (var (id, sketch) in matchlineSketches)
                if (matchlineProfiles.TryGetValue(sketch, out var profile)) reinforcement.Matchlines.Add(id, profile);
        }
        RebarBars? Solve(PendingBar bar) =>
            diameters.TryGetValue(bar.BarTypeId, out var barDiameters) && barKinds.TryGetValue(bar.BarTypeId, out var kind)
            && shapeDefinitions.TryGetValue(bar.ShapeId, out var definition) ? SolveShapeDriven(bar, definition, hookKinds, kind, barDiameters.Model) : null;
        // bars of varying length are not given to the exports
        var sceneBars = new Dictionary<uint, RebarBars>();
        foreach (var (id, bar) in pending)
        {
            if (bar.PerBar != null && !readSceneBars) continue;
            if (Solve(bar) is { } solved) (bar.PerBar == null ? result : sceneBars).TryAdd(id, solved);
            // the checked values of an instance stay with it where its shape cannot be drawn: the scene lists them without bars
            else if (bar.Values != null && readSceneBars)
                sceneBars.TryAdd(id, new RebarBars(bar.BarTypeId, 0, bar.PerBar == null ? bar.BarLength : null, [], ShapeId: bar.ShapeId,
                    InAssembly: bar.InAssembly) { SetValues = bar.Values });
        }
        // the items of a container that can be solved; their bar types come with the pass, like those of the other bars. They are in the
        // coordinates of the host instance, so a container whose host has no frame is not written.
        var hostFrames = ReadHostFrames(walker, streams, framed, schema, containers.Values.Select(c => (uint)c.HostId).ToHashSet(), ids);
        foreach (var (id, (typeId, hostId, inAssembly, items)) in containers)
        {
            if (!hostFrames.TryGetValue((uint)hostId, out var hostFrame)) continue;
            var solvedItems = new List<RebarBars>();
            for (int index = 0; index < items.Count; index++)
                if (Solve(items[index]) is { } solvedItem && diameters.TryGetValue(items[index].BarTypeId, out var itemDiameters))
                    solvedItems.Add(solvedItem with
                    {
                        ItemIndex = index, InAssembly = inAssembly, ShapeName = null, NominalDiameter = itemDiameters.Nominal, ModelDiameter = itemDiameters.Model,
                        BarTypeName = itemDiameters.Name, LengthRoundingMillimetres = rounding,
                        Bars = MovePaths(solvedItem.Bars, hostFrame),
                        ModelPaths = solvedItem.ModelPaths is { } modelPaths ? MovePaths(modelPaths, hostFrame) : null,
                    });
            if (solvedItems.Count > 0 && containerNames.TryGetValue(typeId, out var typeName))
                result.TryAdd(id, new RebarBars(-1, 0, null, [], BarTypeName: typeName, Items: solvedItems, InAssembly: inAssembly));
        }
        var barsOfSystem = members.Values.GroupBy(member => member.System).ToDictionary(group => group.Key, group => group.Count());
        foreach (var (id, (systemId, layerIndex, index, inAssembly)) in members)
        {
            bool only = barsOfSystem[systemId] == 1;
            if (held.TryGetValue(((uint)systemId, layerIndex, index), out var heldBar))
            {
                if (HeldBy(heldBar, id) && Solve(heldBar) is { } solvedHeld)
                    result.TryAdd(id, solvedHeld with { SystemId = systemId, ShapeName = null, InAssembly = inAssembly, OnlyBarOfSystem = only });
                continue;
            }
            if (!layers.TryGetValue((uint)systemId, out var found) || layerIndex < 0 || layerIndex >= found.Count) continue;
            var layer = found[layerIndex];
            // a held instance that names another member is not this member's
            var cutBar = sceneHeld.TryGetValue(((uint)systemId, layerIndex, index), out var heldCut) && HeldBy(heldCut, id) ? heldCut : null;
            if (CutMemberBars(layer, heldCounts.GetValueOrDefault(((uint)systemId, layerIndex)), cutBar != null ? Solve(cutBar) : null) is { } cutBars)
                sceneBars.TryAdd(id, cutBars with
                {
                    SystemId = systemId, ShapeName = null, InAssembly = inAssembly, OnlyBarOfSystem = only,
                    SetValues = cutBar is { Unplaced: true } ? cutBar.Values : cutBars.SetValues,
                });
            // the cut instances of the layer are the ones exported; the uncut instances are those of a layer nothing cut
            var cut = layer.Cuts != null && index >= 0 && index < layer.Cuts.Count && diameters.TryGetValue(layer.BarTypeId, out var barDiameters)
                ? CutBars(layer.Lines, layer.Cuts[index], barDiameters.Model / 2) : null;
            if (cut == null && (index < 0 || index >= layer.Instances.Count)) continue;
            result.TryAdd(id, new RebarBars(layer.BarTypeId, systemId, null, cut ?? layer.Instances[index], InAssembly: inAssembly, OnlyBarOfSystem: only)
            {
                SetValues = MemberSetValues(layer, only),
            });
        }
        // the diameters of the bar types come with the pass, so they are attached once every element was read
        RebarBars? Attached(uint id, RebarBars bars) => !diameters.TryGetValue(bars.BarTypeId, out var d) ? null : bars with
        {
            NominalDiameter = d.Nominal, ModelDiameter = d.Model, BarTypeName = d.Name, LengthRoundingMillimetres = rounding,
            ViewVisibility = barVisibility.GetValueOrDefault(id),
            SetValues = bars.SetValues is { } set ? set with
            {
                ShapeName = shapeNames.GetValueOrDefault(set.ShapeId),
                ShapeStyle = shapeStyles.GetValueOrDefault(set.ShapeId).Style,
                StirrupAttachment = shapeStyles.GetValueOrDefault(set.ShapeId).Attachment,
                HookName0 = set.HookId0 is int hook0 ? hookNames.GetValueOrDefault(hook0) : null,
                HookName1 = set.HookId1 is int hook1 ? hookNames.GetValueOrDefault(hook1) : null,
                OwnRounding = ownRounding.Contains(id) || ownRounding.Contains((uint)bars.BarTypeId) || ownRounding.Contains((uint)bars.SystemId),
            } : null,
            ShapeName = bars.ShapeName != null && int.TryParse(bars.ShapeName, NumberStyles.None, CultureInfo.InvariantCulture, out int shapeId)
                ? shapeNames.GetValueOrDefault(shapeId) : null,
        };
        foreach (var (id, bars) in result.ToList())
            if (bars.Items != null) continue;
            else if (Attached(id, bars) is { } attached) result[id] = attached;
            else result.Remove(id);
        foreach (var (id, bars) in sceneBars)
            if (Attached(id, bars) is { } attached) reinforcement.Scene[id] = new(attached);
        foreach (var (id, values) in areaValues)
            reinforcement.Scene[id] = new(Area: values with
            {
                Layers = values.Layers.Select(layer => layer with
                {
                    BarTypeName = diameters.GetValueOrDefault(layer.BarTypeId).Name,
                    HookTypeName = hookNames.GetValueOrDefault(layer.HookTypeId),
                }).ToList(),
            });
        void Append(uint id, IEnumerable<StoredRebarValue> values) =>
            reinforcement.StoredValues[id] = [.. reinforcement.StoredValues.GetValueOrDefault(id) ?? [], .. values];
        foreach (var (id, own) in numbers)
            Append(id, own.Where(number => numberings.ContainsKey(number.Schema)).Select(number => new StoredRebarValue(numberings[number.Schema].Parameter,
                Model.StorageType.String, number.Number.ToString("D" + numberings[number.Schema].Digits, CultureInfo.InvariantCulture))));
        // a bar of an area reinforcement and a sheet of a fabric area have the host of the whole, and a bar its partition
        if (readSceneTables)
            foreach (var (id, whole) in members.Select(pair => (pair.Key, (uint)pair.Value.System)).Concat(areaOfSheet.Where(pair => pair.Value != 0).Select(pair => (pair.Key, pair.Value))))
                Append(id, (reinforcement.StoredValues.GetValueOrDefault(whole) ?? []).Where(value => value.ParameterId == (int)BuiltInParameter.HOST_ID_PARAM
                    || value.ParameterId == (int)BuiltInParameter.NUMBER_PARTITION_PARAM));
        foreach (var (id, area) in areaOfSheet)
            if (area != 0 && reinforcement.Scene.TryGetValue(id, out var sheet) && reinforcement.Scene.TryGetValue(area, out var whole))
                reinforcement.Scene[id] = sheet with { FabricArea = whole.FabricArea };
        foreach (var (id, data) in joists.ToList())
            joists[id] = data with { TypeName = joistTypeNames.GetValueOrDefault(data.TypeId) };
        return reinforcement;
    }

    /// <summary>The bars of a member whose layer the host cut into more held instances than the layer has instances of its own: only the held
    /// instance says which bars are those of the member, and a member whose held instance was not read has none. Null for another layer.</summary>
    internal static RebarBars? CutMemberBars(Layer layer, int heldCount, RebarBars? heldBars) =>
        layer.Cuts != null || heldCount <= layer.Instances.Count ? null : heldBars ?? new RebarBars(layer.BarTypeId, 0, null, []);

    /// <summary>The set values of a member; the instance of the layer stands for all its bars only when it is the one member of its system.</summary>
    internal static RebarSetValues? MemberSetValues(Layer layer, bool only) =>
        layer.Values is { } values ? values with { Whole = values.Whole && only } : null;

    /// <summary>The stored layers of a RebarSystem, null when one of them is not whole.</summary>
    internal static AreaReinforcementValues? ReadAreaValues(Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        var root = byQueue.GetValueOrDefault(-1);
        if (root == null) return null;
        // m_spacing is the first stored field of a layer
        var groups = new List<List<WideBlockWalker.Capture>>();
        foreach (var c in root)
        {
            if (c.DeclaringClass != "RebarSystemLayer") continue;
            if (c.Field == "m_spacing") groups.Add([]);
            if (groups.Count > 0) groups[^1].Add(c);
        }
        var layers = new List<AreaReinforcementLayer>();
        foreach (var g in groups)
        {
            if (RealOf(g, "RebarSystemLayer.m_spacing") is not double spacing || IntegerOf(g, "RebarSystemLayer.m_barType") is not long barType
                || IntegerOf(g, "RebarSystemLayer.m_hookType") is not long hook || IntegerOf(g, "RebarSystemLayer.m_face") is not (>= 0 and <= 1 and long face)
                || IntegerOf(g, "RebarSystemLayer.m_direction") is not (>= 0 and <= 1 and long direction)
                || IntegerOf(g, "RebarSystemLayer.m_hookOrientation") is not long orientation
                || IntegerOf(g, "RebarSystemLayer.m_numberOfLines") is not long lines || IntegerOf(g, "RebarSystemLayer.m_active") is not long active
                || IntegerOf(g, "RebarSystemLayer.m_bUseFloorParameters") is not long floor) return null;
            layers.Add(new((int)face, (int)direction, active != 0, floor != 0,
                spacing, (int)lines, (int)barType, null, (int)hook, null, (int)orientation));
        }
        return layers.Count == 0 ? null : new(layers, (int?)IntegerOf(root, "RebarSystem.m_ruleType"),
            RealOf(root, "RebarSystem.m_additionalTopCoverOffset"), RealOf(root, "RebarSystem.m_additionalBottomCoverOffset"));
    }

    internal static FabricAreaValues? ReadFabricArea(List<WideBlockWalker.Capture>? root) =>
        root != null && IntegerOf(root, "FabricArea.m_fabricSheetTypeId") is long type && IntegerOf(root, "FabricArea.m_lapSplicePosition") is long position
        && RealOf(root, "FabricArea.m_majorLapSpliceLength") is double major && RealOf(root, "FabricArea.m_minorLapSpliceLength") is double minor
        && RealOf(root, "FabricArea.m_coverOffset") is double cover
            ? new((int)type, (int)position, major, minor, cover, (int?)IntegerOf(root, "FabricArea.m_fabricLocation")) : null;

    /// <summary>The length and width of the box around the outline of a flat sheet, in the axes of the sheet. Null for a bent sheet
    /// and for an outline that was not read whole.</summary>
    internal static (double Length, double Width)? CutSize(WideBlockWalker walker, WideBlockWalker.Walk sheet,
        Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        var root = byQueue.GetValueOrDefault(-1);
        // a flat sheet stores no bending line: a null pointer
        if (!sheet.Exact || root?.FirstOrDefault(c => c.Key == "FabricSheet.m_oBendingPolyLine") is not { Key: not null, Integer: 0 }
            || IntegerOf(root, "FabricSheet.m_sheetBoundaryCacheInSheetSpace#") is not (> 0 and long count)) return null;
        var loops = Enumerable.Range(0, sheet.Queue.Count).Where(q => walker.Class(sheet.Queue[q])?.Name == "CurveLoop").ToList();
        if (loops.Count != count) return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (int loop in loops)
        {
            var curves = Children(sheet, loop).ToList();
            if (curves.Count == 0 || IntegerOf(byQueue.GetValueOrDefault(loop), "CurveLoop.m_curves#") != curves.Count) return null;
            foreach (int q in curves)
            {
                if (Curve(walker, sheet, byQueue, q) is not { } piece) return null;
                var (x, y) = (piece.Range(0), piece.Range(1));
                (minX, maxX, minY, maxY) = (Math.Min(minX, x.Min), Math.Max(maxX, x.Max), Math.Min(minY, y.Min), Math.Max(maxY, y.Max));
            }
        }
        return maxX > minX && maxY > minY && Model.Parameter.IsSetDouble(maxX - minX) && Model.Parameter.IsSetDouble(maxY - minY)
            ? (maxX - minX, maxY - minY) : null;
    }

    private static IReadOnlyList<IReadOnlyList<RebarSegment>> MovePaths(IReadOnlyList<IReadOnlyList<RebarSegment>> paths, double[] frame) =>
        paths.Select(path => (IReadOnlyList<RebarSegment>)path.Select(piece => piece.Moved(frame)).ToList()).ToList();

    internal static RebarViewVisibility? ReadViewVisibility(WideBlockWalker walker, WideBlockWalker.Walk walk)
    {
        if (!walk.Exact) return null;
        if (walk.RootPointers?.TryGetValue("Element.m_cellList", out int cells) != true)
            return HasNullCellList(walk.Captures) ? EmptyVisibility : null;
        if (walker.Class(walk.Queue[cells])?.Name != "CellList") return null;
        // plain loops here: LINQ over the capture struct runs in the interpreter of the browser build
        int index = -1, found = 0;
        if (cells < walk.QueueEnd.Count)
            for (int i = walk.QueueCountAtStart[cells]; i < walk.QueueEnd[cells] && found < 2; i++)
                if (walker.Class(walk.Queue[i])?.Name == "RebarVisibilityCell") { if (found++ == 0) index = i; }
        if (found == 0) return EmptyVisibility;
        if (found != 1 || Views("m_showSolidViewIds") is not { } solid
            || Views("m_detailViewIds") is not { } unobscured) return null;
        return solid.Count + unobscured.Count == 0 ? EmptyVisibility : new(solid, unobscured);

        HashSet<int>? Views(string field)
        {
            string key = WideBlockWalker.AllItemsKeyPrefix + "RebarVisibilityCell." + field;
            string countKey = key + "#";
            var captures = CollectionsMarshal.AsSpan(walk.Captures);
            int at = -1;
            for (int i = 0; i < captures.Length; i++) if (captures[i].QueueIndex == index && captures[i].Key == countKey) { at = i; break; }
            if (at < 0) return null;
            var views = new HashSet<int>();
            foreach (ref readonly var capture in captures)
                if (capture.QueueIndex == index && capture.Field == field && capture.Key != countKey
                    && (capture is not { Kind: WideBlockWalker.CaptureKind.Integer, Integer: > 0 and <= int.MaxValue and long id } || !views.Add((int)id))) return null;
            return captures[at].Integer == views.Count ? views : null;
        }
    }

    /// <summary>Whether the root captured a null Element.m_cellList pointer.</summary>
    private static bool HasNullCellList(List<WideBlockWalker.Capture> captures)
    {
        foreach (ref readonly var c in CollectionsMarshal.AsSpan(captures))
            if (c.AtRoot && c.Key == "Element.m_cellList" && c.Kind == WideBlockWalker.CaptureKind.PointerClass && c.Integer == 0) return true;
        return false;
    }

    private static readonly RebarViewVisibility EmptyVisibility = new(new HashSet<int>(), new HashSet<int>());

    /// <summary>A RebarContainer: its type and the shape driven bar of each of its RebarContainerItem objects (the walk of the root queues them in
    /// the order of the items); null when an item cannot be read.</summary>
    private static (int TypeId, int HostId, bool InAssembly, List<PendingBar> Items)? ReadContainer(
        WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        var root = byQueue.GetValueOrDefault(-1);
        if (walk.Error != null || Integer(root, "RebarContainer.m_rebarContainerTypeId") is not long typeId || Integer(root, "RebarContainer.m_hostId") is not long hostId) return null;
        bool inAssembly = InAssembly(walker, walk, byQueue);
        var items = new List<PendingBar>();
        for (int q = 0; q < walk.Queue.Count; q++)
        {
            if (walker.Class(walk.Queue[q])?.Name != "RebarContainerItem") continue;
            if (!byQueue.TryGetValue(q, out var caps) || ReadPending(caps, inAssembly, containerItem: true) is not { } item) return null;
            items.Add(item);
        }
        return items.Count == 0 ? null : ((int)typeId, (int)hostId, inAssembly, items);
    }

    /// <summary>The frame (row-major 3x3 of the columns x direction (m_RefDir), its cross product with the axis, axis, then the origin: 12 numbers) of
    /// each of the FamilyInstance elements <paramref name="hosts"/> (FamilyInstance.m_instOrigin, m_RefDir and m_zAxis); a host that is no
    /// FamilyInstance or whose values are not a frame has none.</summary>
    private static Dictionary<uint, double[]> ReadHostFrames(WideBlockWalker walker, IReadOnlyList<IReadOnlyList<byte[]>> streams,
        IReadOnlyList<PartitionFraming.Framed?>? framed, FileSchema schema, IReadOnlySet<uint> hosts, ElementIdMap? ids)
    {
        var frames = new Dictionary<uint, double[]>();
        if (hosts.Count == 0) return frames;
        WideElementRecords.VisitRoots(streams, schema, hosts, cls => walker.Class(cls)?.Name == "FamilyInstance",
            (id, data, offset, size, cls) =>
        {
            var root = ByQueue(walker.Run(data, offset, size, cls)).GetValueOrDefault(-1);
            double[]? Vector(string key)
            {
                var v = new double[3];
                for (int i = 0; i < 3; i++)
                    if (RealOf(root, $"{key}@{i}") is not double r || !double.IsFinite(r)) return null;
                    else v[i] = r;
                return v;
            }
            if (Vector("FamilyInstance.m_instOrigin") is not { } origin || Vector("FamilyInstance.m_RefDir") is not { } x || Vector("FamilyInstance.m_zAxis") is not { } z) return;
            double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            if (Math.Abs(Dot(x, x) - 1) > 1e-9 || Math.Abs(Dot(z, z) - 1) > 1e-9 || Math.Abs(Dot(x, z)) > 1e-9) return;
            double[] y = [z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0]];
            frames.TryAdd(id, [x[0], y[0], z[0], x[1], y[1], z[1], x[2], y[2], z[2], origin[0], origin[1], origin[2]]);
        }, framed, ids);
        return frames;
    }

    private static JoistSystemData? ReadJoist(Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        if (!byQueue.TryGetValue(-1, out var root) || Integer(root, "JoistSystem.m_symbolId") is not long typeId) return null;
        // HeldBeam is an inline structure of the counted array m_heldBeams: its fields come in stored order, one group per beam
        var beams = new List<int>();
        long? beam = null;
        foreach (var c in root)
        {
            if (c.DeclaringClass != "HeldBeam" || c.Kind != WideBlockWalker.CaptureKind.Integer) continue;
            if (c.Field == "m_existingBeamId") beam = c.Integer;
            else if (c.Field == "m_beamDeleted" && beam is long id)
            {
                if (c.Integer == 0 && id > 0) beams.Add((int)id);
                beam = null;
            }
        }
        return new JoistSystemData((int)typeId, null, beams);
    }

    /// <summary>The total length rounding of ReinforcementSettings in millimetres, 0 when the document has none (no rounding cell) or its
    /// method is not "nearest" (0), the only one supported.</summary>
    private static double Rounding(Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        var all = byQueue.Values.SelectMany(list => list).ToList();
        double? value = all.Where(c => c.Key == "RebarRoundingDataItem.m_totalLengthRounding" && c.Kind == WideBlockWalker.CaptureKind.Real)
            .Select(c => (double?)c.Real).FirstOrDefault();
        long? method = all.Where(c => c.Key == "RebarRoundingDataItem.m_totalLengthRoundingMethod" && c.Kind == WideBlockWalker.CaptureKind.Integer)
            .Select(c => (long?)c.Integer).FirstOrDefault();
        string? unit = all.Where(c => c.Key == "ForgeTypeId.m_typeId").Select(c => c.Text).FirstOrDefault();
        double? millimetres = unit switch
        {
            not null when unit.StartsWith("autodesk.unit.unit:millimeters-", StringComparison.Ordinal) => 1,
            not null when unit.StartsWith("autodesk.unit.unit:centimeters-", StringComparison.Ordinal) => 10,
            not null when unit.StartsWith("autodesk.unit.unit:meters-", StringComparison.Ordinal) => 1000,
            not null when unit.StartsWith("autodesk.unit.unit:fractionalInches-", StringComparison.Ordinal)
                || unit.StartsWith("autodesk.unit.unit:inches-", StringComparison.Ordinal) => 25.4,
            not null when unit.StartsWith("autodesk.unit.unit:feet-", StringComparison.Ordinal) => 304.8,
            _ => null,
        };
        return value is double v && v > 0 && method == 0 && millimetres is double scale ? v * scale : 0;
    }

    // The captures of each queued object (-1: the root), each list in walk order and the objects in the order of their first
    // capture. The lists are made at their final size: grown one capture at a time they copied every capture of the walk
    // about twice over, the largest share of what the rebar read allocates.
    internal static Dictionary<int, List<WideBlockWalker.Capture>> ByQueue(WideBlockWalker.Walk walk)
    {
        var captures = CollectionsMarshal.AsSpan(walk.Captures);
        int min = 0, max = -1;
        for (int i = 0; i < captures.Length; i++)
        {
            int queueIndex = captures[i].QueueIndex;
            if (i == 0 || queueIndex < min) min = queueIndex;
            if (i == 0 || queueIndex > max) max = queueIndex;
        }
        var counts = new int[max - min + 1];
        int objects = 0;
        for (int i = 0; i < captures.Length; i++)
            if (counts[captures[i].QueueIndex - min]++ == 0) objects++;
        var byQueue = new Dictionary<int, List<WideBlockWalker.Capture>>(objects);
        var lists = new List<WideBlockWalker.Capture>?[counts.Length];
        for (int i = 0; i < captures.Length; i++)
        {
            ref readonly var capture = ref captures[i];
            ref var list = ref lists[capture.QueueIndex - min];
            if (list == null) byQueue.Add(capture.QueueIndex, list = new(counts[capture.QueueIndex - min]));
            list.Add(capture);
        }
        return byQueue;
    }

    /// <summary>The bars of the walk of a Rebar root block (null when the block is not the cached shape driven layout).</summary>
    internal static RebarBars? ReadRebar(WideBlockWalker walker, WideBlockWalker.Walk walk) => ReadRebar(walker, walk, ByQueue(walk));

    /// <summary>One layer of a system: the bars of each of its RebarInstance objects (the RebarInSystem of key m_index is one of them).</summary>
    internal sealed record Layer(int BarTypeId, IReadOnlyList<IReadOnlyList<IReadOnlyList<RebarSegment>>> Instances,
        IReadOnlyList<IReadOnlyList<RebarSegment>> Lines, IReadOnlyList<CutInstance>? Cuts = null)
    {
        /// <summary>The set values of the one RebarInstance of the layer; null with several.</summary>
        internal RebarSetValues? Values { get; init; }
    }

    /// <summary>One instance of a layer after the host cut it: the first bar (RebarInstCache -> OneBarCenterlineCurves -> GLine) and the
    /// bounding box of all its bars (Outline: the centre lines widened by the bar radius), in feet.</summary>
    internal sealed record CutInstance(RebarSegment First, double[] Min, double[] Max);

    /// <summary>The bars of a cut instance: the first bar moved to every line of the layer (the layer lines are the bar positions, all
    /// parallel and equal apart from the offset across the line) whose moved bar lies inside the Outline of the instance. The first bar
    /// sits on one line of the layer (offset across the line below 1e-7 ft), else null.</summary>
    internal static IReadOnlyList<IReadOnlyList<RebarSegment>>? CutBars(IReadOnlyList<IReadOnlyList<RebarSegment>> lines, CutInstance cut, double radius)
    {
        const double Tolerance = 1e-6;
        var first = cut.First;
        double[] Across(double[] from, double[] to)
        {
            double[] v = [to[0] - from[0], to[1] - from[1], to[2] - from[2]];
            double along = v[0] * first.Axis[0] + v[1] * first.Axis[1] + v[2] * first.Axis[2];
            return [v[0] - along * first.Axis[0], v[1] - along * first.Axis[1], v[2] - along * first.Axis[2]];
        }
        int home = lines.ToList().FindIndex(line => line[0].Origin is { } o && Across(first.Origin, o).All(c => Math.Abs(c) < 1e-7));
        if (home < 0) return null;
        var bars = new List<(double Distance, IReadOnlyList<RebarSegment> Bar)>();
        foreach (var line in lines)
        {
            var shift = Across(lines[home][0].Origin, line[0].Origin);
            double[] from = [first.Origin[0] + shift[0] + first.Axis[0] * first.Start, first.Origin[1] + shift[1] + first.Axis[1] * first.Start, first.Origin[2] + shift[2] + first.Axis[2] * first.Start];
            double[] to = [from[0] + first.Axis[0] * (first.End - first.Start), from[1] + first.Axis[1] * (first.End - first.Start), from[2] + first.Axis[2] * (first.End - first.Start)];
            bool inside = Enumerable.Range(0, 3).All(i => Math.Min(from[i], to[i]) - radius >= cut.Min[i] - Tolerance && Math.Max(from[i], to[i]) + radius <= cut.Max[i] + Tolerance);
            if (inside) bars.Add((Math.Sqrt(shift.Sum(c => c * c)), [first with { Origin = [first.Origin[0] + shift[0], first.Origin[1] + shift[1], first.Origin[2] + shift[2]] }]));
        }
        return bars.Count == 0 ? null : bars.OrderBy(bar => bar.Distance).Select(bar => bar.Bar).ToList();
    }

    private static long? Integer(IEnumerable<WideBlockWalker.Capture>? captures, string key) =>
        captures?.FirstOrDefault(c => c.Key == key && c.Kind == WideBlockWalker.CaptureKind.Integer) is { } c ? c.Integer : null;

    private static (int System, int Layer, int Index, bool InAssembly)? ReadMember(
        WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        if (!byQueue.TryGetValue(-1, out var root)) return null;
        if (Integer(root, "RebarInSystem.m_systemId") is not long systemId
            || Integer(root, "HeldRebarInstanceKey.m_layer") is not long layer
            || Integer(root, "HeldRebarInstanceKey.m_index") is not long index)
            return null;
        return ((int)systemId, (int)layer, (int)index, InAssembly(walker, walk, byQueue));
    }

    /// <summary>The membership cell of an assembly is a queued object of the element's CellList .</summary>
    private static bool InAssembly(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue) =>
        GroupOf(walker, walk, byQueue) != null;

    /// <summary>The assembly instance the element is a member of, null for none.</summary>
    private static long? GroupOf(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        foreach (var (queue, captures) in byQueue)
            if (queue >= 0 && queue < walk.Queue.Count && walker.Class(walk.Queue[queue])?.Name == "AssemblyGroupMembership"
                && Integer(captures, "GroupMembership.m_groupId") is > 0 and long group) return group;
        return null;
    }

    internal static List<Layer>? ReadLayers(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        if (!byQueue.TryGetValue(-1, out var root) || walk.QueueCountAtStart.Count == 0) return null;
        // the layers are consecutive fields of the root; per layer the capture groups open with m_barType
        var groups = new List<List<WideBlockWalker.Capture>>();
        foreach (var c in root)
        {
            if (c.DeclaringClass != "RebarSystemLayer") continue;
            if (c.Field == "m_barType") groups.Add([]);
            if (groups.Count > 0) groups[^1].Add(c);
        }
        if (groups.Count == 0) return null;
        var counts = groups.Select(g => ((int)(Integer(g, "RebarSystemLayer.m_uncutCurves#") ?? -1),
            (int)(Integer(g, "RebarSystemLayer.m_uncutRebarInstances#") ?? -1))).ToList();
        if (counts.Any(c => c.Item1 < 0 || c.Item2 < 0)) return null;
        // the pointers of the layers are the last entries of the root's queue, in field order
        int at = walk.QueueCountAtStart[0] - counts.Sum(c => c.Item1 + c.Item2);
        if (at < 0) return null;
        var result = new List<Layer>();
        for (int i = 0; i < groups.Count; i++)
        {
            var bars = new List<IReadOnlyList<RebarSegment>>();
            var flags = groups[i].Where(c => c.Key.StartsWith(WideBlockWalker.AllItemsKeyPrefix, StringComparison.Ordinal) && c.Key.Contains('@')).Select(c => c.Integer).ToList();
            for (int k = 0; k < counts[i].Item1; k++)
            {
                var segment = Curve(walker, walk, byQueue, at + k);
                if (segment == null) return null;
                if (flags.Count == counts[i].Item1 && flags[k] == 0) continue;
                bars.Add([segment]);
            }
            // the lines of a layer are cut into runs of consecutive lines, one run per
            // RebarInstance, as long as its m_numberOfBarPositions says
            var sizes = Enumerable.Range(at + counts[i].Item1, counts[i].Item2)
                .Select(q => Integer(byQueue.GetValueOrDefault(q), "RebarInstBase.m_numberOfBarPositions") ?? -1).ToList();
            var instances = new List<IReadOnlyList<IReadOnlyList<RebarSegment>>>();
            if (counts[i].Item2 == 1) instances.Add(bars);
            else if (sizes.All(n => n >= 0) && sizes.Sum() == bars.Count)
            {
                int from = 0;
                foreach (long n in sizes) { instances.Add(bars.GetRange(from, (int)n)); from += (int)n; }
            }
            at += counts[i].Item1 + counts[i].Item2;
            result.Add(new Layer((int)(Integer(groups[i], "RebarSystemLayer.m_barType") ?? -1), instances, bars)
            {
                Values = counts[i].Item2 == 1 && byQueue.TryGetValue(at - counts[i].Item2, out var instanceCaps) ? ReadSetValues(instanceCaps) : null,
            });
        }
        return WithCuts(walker, walk, byQueue, result);
    }

    /// <summary>The RebarInstCache objects that no RebarInstance owns are the instances the host cut; in a layer nothing cut each
    /// instance owns its cache. They belong to the one layer that has lines; with several such layers the owner is not known and the
    /// layers stay as they are.</summary>
    private static List<Layer> WithCuts(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue, List<Layer> layers)
    {
        var owned = new HashSet<int>();
        for (int q = 0; q < walk.Queue.Count; q++)
            if (walker.Class(walk.Queue[q])?.Name == "RebarInstance")
                foreach (int child in Children(walk, q)) owned.Add(child);
        var orphans = Enumerable.Range(0, walk.Queue.Count).Where(q => walker.Class(walk.Queue[q])?.Name == "RebarInstCache" && !owned.Contains(q)).ToList();
        int withLines = layers.Count(layer => layer.Lines.Count > 0);
        if (orphans.Count == 0) return layers;
        // the host cut bars: the uncut instance of a layer no longer counts the bars of its elements
        layers = layers.Select(layer => layer.Values is { } values ? layer with { Values = values with { Whole = false } } : layer).ToList();
        if (withLines != 1) return layers;
        var cuts = new List<CutInstance>();
        foreach (int cache in orphans)
        {
            if (!byQueue.TryGetValue(cache, out var caps)) return layers;
            var oneBars = Children(walk, cache).ToList();
            if (oneBars.Count != 1) return layers;
            var curves = Children(walk, oneBars[0]).Select(q => Curve(walker, walk, byQueue, q)).ToList();
            double[] outline = caps.Where(c => c.Key.StartsWith("Outline.m_minmax@", StringComparison.Ordinal) && c.Kind == WideBlockWalker.CaptureKind.Real).Select(c => c.Real).ToArray();
            if (curves.Count != 1 || curves[0] is not { IsArc: false } line || outline.Length != 6) return layers;
            cuts.Add(new CutInstance(line, outline[..3], outline[3..]));
        }
        return layers.Select(layer => layer.Lines.Count > 0 ? layer with { Cuts = cuts } : layer).ToList();
    }

    private static RebarBars? ReadRebar(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue)
    {
        int instance = walk.Queue.FindIndex(c => walker.Class(c)?.Name is "RebarInstance" or "RebarInstFreeForm");
        if (instance < 0 || !byQueue.TryGetValue(instance, out var caps)) return null;
        bool freeForm = walker.Class(walk.Queue[instance])?.Name == "RebarInstFreeForm";
        // the lists of the cache are two counts, then the OneBarCenterlineCurves objects of the first and of the second list
        int cache = Children(walk, instance).FirstOrDefault(q => walker.Class(walk.Queue[q])?.Name == "RebarInstCache", -1);
        if (cache < 0 || !byQueue.TryGetValue(cache, out var cacheCaps)) return null;
        long firstCount = Integer(cacheCaps, "RebarInstCache.m_noSelfIntersectingCenterlineCurves#") ?? -1;
        long secondCount = Integer(cacheCaps, "RebarInstCache.m_selfIntersectingCenterlineCurves#") ?? -1;
        if (firstCount < 0 || secondCount < 0) return null;
        var lists = Children(walk, cache).ToList();
        if (lists.Count != firstCount + secondCount) return null;
        // the list of bars without self intersection is the one exported
        var oneBar = firstCount > 0 ? lists[0] : secondCount > 0 ? lists[(int)firstCount] : -1;
        if (oneBar < 0) return null;
        var flags = IncludedFlags(caps);
        var bars = new List<IReadOnlyList<RebarSegment>>();
        var positionIndexes = new List<int>();
        int positionCount = 0;
        List<IReadOnlyList<RebarSegment>>? modelPaths = null;
        if (freeForm)
        {
            // The free-form cache stores one already positioned path for each bar.
            long count = Integer(caps, "RebarInstBase.m_numberOfBarPositions") ?? -1;
            if ((firstCount > 0 ? firstCount : secondCount) != count || (flags.Count != 0 && flags.Count != count))
                return null;
            for (int i = 0; i < count; i++)
            {
                if (flags.Count != 0 && flags[i] == 0) continue;
                if (ReadPath(lists[i]) is not { } path) return null;
                bars.Add(path);
            }
        }
        else
        {
            if (ReadPath(oneBar) is not { } first) return null;
            if (!Transforms(caps).TryGetValue(Positions, out var positions) || positions.Count == 0) return null;
            positionCount = positions.Count;
            modelPaths = new();
            for (int i = 0; i < positions.Count; i++)
            {
                if (flags.Count == positions.Count && flags[i] == 0) continue;
                var placed = first.Select(s => s.Moved(positions[i])).ToList();
                modelPaths.Add(placed);
                // The IFC compatibility path applies the position transform twice.
                bars.Add(placed.Select(s => s.Moved(positions[i])).ToList());
                positionIndexes.Add(i);
            }
        }
        double? length = caps.FirstOrDefault(c => c.Key == "RebarInstBase.m_barLength" && c.Kind == WideBlockWalker.CaptureKind.Real) is { } l ? l.Real : null;
        // the shape id travels in ShapeName until the shapes are read
        long shape = Integer(caps, "RebarInstBase.m_shapeId") ?? 0;
        return new RebarBars((int)(Integer(caps, "RebarInstBase.m_barTypeId") ?? -1), 0, length, bars,
            ShapeName: shape.ToString(CultureInfo.InvariantCulture), InAssembly: InAssembly(walker, walk, byQueue),
            ShapeId: shape is > 0 and <= int.MaxValue ? (int)shape : 0, IsFreeForm: freeForm, ModelPaths: modelPaths,
            PositionIndexes: freeForm ? null : positionIndexes, PositionCount: positionCount)
        {
            // what the fields of a free form set mean for its properties is not known
            SetValues = freeForm ? null : ReadSetValues(caps),
        };

        IReadOnlyList<RebarSegment>? ReadPath(int bar)
        {
            var path = new List<RebarSegment>();
            foreach (int q in Children(walk, bar))
            {
                if (Curve(walker, walk, byQueue, q) is not { } segment) return null;
                path.Add(segment);
            }
            return path.Count > 0 ? path : null;
        }
    }

    /// <summary>The queue indexes the queued object <paramref name="q"/> appended while it was read.</summary>
    private static IEnumerable<int> Children(WideBlockWalker.Walk walk, int q)
    {
        if (q >= walk.QueueEnd.Count) yield break;
        for (int i = walk.QueueCountAtStart[q]; i < walk.QueueEnd[q]; i++) yield return i;
    }

    /// <summary>The Trf arrays of one object by field name, in reading order: 9 numbers of m_3x3 (rows), then the 3 of m_or.</summary>
    private static Dictionary<string, List<double[]>> Transforms(List<WideBlockWalker.Capture> captures)
    {
        var result = new Dictionary<string, List<double[]>>(StringComparer.Ordinal);
        // a RebarInstance of Revit 2020 has no counted array of transforms: its only Trf is the frame of the shape
        List<double[]>? target = result[Trailing] = [];
        long expected = 0;
        var current = new double[12];
        foreach (var c in captures)
        {
            if (c.Key.EndsWith('#') && c.Field is Positions or "m_individualBarsTrf" or "m_individualLineTrf")
            {
                target = result[c.Field] = [];
                expected = c.Integer;
                // the Trf behind the last counted array belong to the next field (RebarInstance.m_shapeInstTrf)
                if (expected == 0) target = result[Trailing] = [];
                current = new double[12];
            }
            else if (target != null && c.DeclaringClass == "Trf" && c.Kind == WideBlockWalker.CaptureKind.Real)
            {
                if (c.Key.StartsWith("Trf.m_3x3@", StringComparison.Ordinal))
                {
                    var parts = c.Key[(c.Key.IndexOf('@') + 1)..].Split('/');
                    current[int.Parse(parts[0], CultureInfo.InvariantCulture) * 3 + int.Parse(parts[1], CultureInfo.InvariantCulture)] = c.Real;
                }
                else
                {
                    int axis = int.Parse(c.Key[(c.Key.IndexOf('@') + 1)..], CultureInfo.InvariantCulture);
                    current[9 + axis] = c.Real;
                    if (axis == 2)
                    {
                        target.Add(current);
                        current = new double[12];
                        if (target.Count == expected && !ReferenceEquals(target, result.GetValueOrDefault(Trailing))) target = result[Trailing] = [];
                    }
                }
            }
        }
        return result;
    }

    private static RebarSegment? Curve(WideBlockWalker walker, WideBlockWalker.Walk walk, Dictionary<int, List<WideBlockWalker.Capture>> byQueue, int q)
    {
        if (q < 0 || q >= walk.Queue.Count || !byQueue.TryGetValue(q, out var caps)) return null;
        double[]? Numbers(string key, int n)
        {
            var v = new double[n];
            for (int i = 0; i < n; i++)
            {
                var c = caps.FirstOrDefault(c => c.Key == key + "@" + i && c.Kind == WideBlockWalker.CaptureKind.Real);
                if (c.Key is null) return null;
                v[i] = c.Real;
            }
            return v;
        }
        var ends = Numbers("GCurve.m_endParams", 2);
        if (ends == null) return null;
        switch (walker.Class(walk.Queue[q])?.Name)
        {
            case "GLine":
                return Numbers("GLine.m_origin", 3) is { } o && Numbers("GLine.m_dirVec", 3) is { } d
                    ? new RebarSegment(false, o, d, [0, 0, 0], 0, ends[0], ends[1]) : null;
            case "GArc":
                return Numbers("GArc.m_center", 3) is { } c && Numbers("GArc.m_xVec", 3) is { } x && Numbers("GArc.m_yVec", 3) is { } y
                    && caps.FirstOrDefault(k => k.Key == "GArc.m_radius") is { } r
                    ? new RebarSegment(true, c, x, y, r.Real, ends[0], ends[1]) : null;
            default:
                return null;
        }
    }
}
