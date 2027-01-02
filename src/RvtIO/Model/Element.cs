using System.Text.Json.Serialization;

namespace RvtIO.Model
{
    internal sealed record FamilyCutLoopData(
        IReadOnlyList<double[]> Vertices,
        double[] Direction,
        int CutIndex);

    /// <summary>The datum plane of a grid (DatumPlane.m_pSurface): its parameter envelope [u0, v0, u1, v1], world origin
    /// and X / Y vectors, feet.</summary>
    internal sealed record GridPlaneData(double[] Envelope, double[] Origin, double[] XVector, double[] YVector);

    /// <summary>What drives a family instance: no curve, a curve whose family has an offset from its host, or another curve.</summary>
    internal enum FamilyCurveDriverKind : byte { None, Generic, Other }

    /// <summary>Where a family instance stands, as it stores it: FamInst.m_elevation, its level, schedule level and host.</summary>
    internal sealed record InstancePlacement(double? Elevation, int? LevelId, int? ScheduleLevelId, int? HostId, bool OnWorkPlane)
    {
        /// <summary>The curve driver was decoded as a null pointer. One that was not decoded may drive the instance, and its
        /// origin then tells no height.</summary>
        public bool CurveDriverIsNull { get; init; }
    }

    /// <summary>One end of a structural framing member: the end of a referenced member and the level its attachment
    /// names, the attachment distance in feet and, for an independent justification, its y and z justification.</summary>
    internal readonly record struct FramingEndFacts(int ReferencedEnd, int LevelReference, double Distance, int? YJustification, int? ZJustification,
        double? YOffset = null, double? ZOffset = null);

    // A null Storage with Created == false means a later explicit rule owns the parameter.
    internal readonly record struct NativeTableOriginal(bool Created, StorageType? Storage = null,
        object? Value = null, bool HasNoRevitValue = false);

    internal readonly record struct NativeTableRow(int ParamId, string[] Domains, StorageType Storage,
        object Value, bool HasNoRevitValue, NativeTableOriginal Original = default);

    /// <summary>A Revit element: an instance or a type, with its identity, parameters and geometry.</summary>
    public class Element
    {
        // The side objects of an element. Most records of a large model are lines, sketch lines and dimensions that have none
        // of them, so an element holds one reference for all.
        private Parts? _parts;

        private Parts PartsForWrite() =>
            _parts ?? LazyInitializer.EnsureInitialized(ref _parts, static () => new Parts());

        private sealed class Parts
        {
            internal StairData? Stairs;
            internal DrawingData? Drawing;
            internal WallData? Wall;
            internal MepData? Mep;
            internal SpaceData? Space;
            internal TypeReferenceData? TypeReferences;
            internal CurveDriverData? CurveDriver;
            internal FamilyPlacementData? FamilyPlacement;
            internal ViewData? View;
            internal DetailData? Detail;
            internal PlanGraphicsData? PlanGraphics;
            internal StructureData? Structure;
            internal MaterialData? Material;
            internal HostTypeData? HostType;
            internal FamilySymbolData? FamilySymbol;
            internal DetailLevelData? DetailLevel;
            internal RareData? Rare;
            internal SourceIdData? SourceIds;
            internal IReadOnlyList<Parsing.SolidQuantities.Shell?>? LevelShells;
            internal IReadOnlyList<int>? LevelSolidCounts;
            internal List<MaterialLayer>? Layers;
            internal InstanceTransform? Transform;
            internal int[]? BoundingBoxDimensionParamIds;
        }

        private sealed record StairData
        {
            internal int? RailingAttrId;
            internal int? BaseRailingSymbolId;
            internal double? RailingTopHeightFeet;
            internal int? TypeId;
            internal int? BaseLevelId;
            internal bool TypeLinkIsResolved;
            internal ushort? TypeClassId;
            internal Internal.StairComponentSource.CoreComponent[]? Core;
            internal int[]? CopyLevelIds;
            internal bool SceneCopiesUnverified;
            internal Parsing.TfBlockDeserializer.StairRunInput? RunInput;
            internal Parsing.TfBlockDeserializer.StairLandingInput? LandingInput;
            internal StairRunTypeFacts? RunType;
            internal StairLandingTypeFacts? LandingType;
            internal StairElementFacts? Element;
            internal StairsTypeFacts? Type;
            internal string? OccurrenceName;
            internal List<Parameter>? NameParameters;
            internal int? RailingHostId;
            internal double? MinInsideTreadFeet;
            internal double? NosingFeet;
            internal int? ActualNumberOfRisers;
            internal double? ActualRiserHeightFeet;
            internal double? ActualTreadDepthFeet;
            internal string? ComponentTypeName;
        }

        private StairData? _stairs
        {
            get => _parts?.Stairs;
            set { if (value != null || _parts != null) PartsForWrite().Stairs = value; }
        }

        // Clearing fields during validation must not allocate storage on unrelated elements.
        private StairData? StairDataForWrite(bool create) =>
            _stairs ?? (create ? LazyInitializer.EnsureInitialized(ref PartsForWrite().Stairs, static () => new StairData()) : null);

        internal void ClearSerializedStairTypeAndDimensions()
        {
            if (_stairs is not { } stairs) return;
            stairs.TypeId = null;
            stairs.TypeLinkIsResolved = false;
            stairs.BaseLevelId = null;
            stairs.TypeClassId = null;
            stairs.ActualNumberOfRisers = null;
            stairs.ActualRiserHeightFeet = null;
            stairs.ActualTreadDepthFeet = null;
        }


        // Most parsed records carry neither drawing fields nor stair or railing data.
        private DrawingData? _drawing
        {
            get => _parts?.Drawing;
            set { if (value != null || _parts != null) PartsForWrite().Drawing = value; }
        }

        private sealed class DrawingData
        {
            internal string? Text;
            internal double[]? TextPosition;
            internal double? TextFontSizePoints;
            internal int? ViewportScale;
            internal int? ImageWidth;
            internal int? ImageHeight;
            internal double[]? ViewOrigin;
            internal double[]? ViewHorizontalDirection;
            internal double[]? ViewVerticalDirection;
            internal double[]? ViewDirection;
            internal int? ViewportViewId;
            internal int? ViewportViewLink;
            internal double[]? ViewportOffset;

            internal DrawingData ShallowCopy() => (DrawingData)MemberwiseClone();
        }

        private WallData? _wall
        {
            get => _parts?.Wall;
            set { if (value != null || _parts != null) PartsForWrite().Wall = value; }
        }

        private sealed class WallData
        {
            internal IReadOnlyList<int>? OwnWallCutoutInstanceIds;
            internal IReadOnlyList<Parsing.TfBlockDeserializer.OwnWallCutoutStep>? OwnWallCutoutSteps;
            internal double[][]? OwnWallAxisLine;
            internal double[][]? OwnWallTrimmedAxis;
            internal int? OwnWallCrossSection;
            internal Parsing.TfBlockDeserializer.OwnWallHelperInput? OwnWallHelper;
            internal double? ValidatedWallTypeThicknessFeet;
            internal double? ValidatedBasicWallTypeWidthFeet;
            internal GeometryData? OwnPrimaryPlanarBody;
            internal double[]? OwnWallSide0NormalCurrent;
            internal GeometryData? OwnCurrentCutPairBodyCurrent;
            internal bool? SerializedWallFlipped;
            internal bool? SerializedWallJoinedToTop;
            internal bool? SerializedWallJoinedToBase;
            internal int? SerializedUpToLevelId;
            internal int? SerializedWallBaseLevelId;
            internal bool FillsRemovedOpening;
            internal IReadOnlyList<Parsing.TfBlockDeserializer.WallEndJoin>? SerializedWallEndJoins;
            internal int? SerializedCurtainWallFunction;
            internal string? SerializedCurtainWallTypeName;
            internal string? SerializedBasicWallTypeName;
            internal bool IsSerializedStackedWallType;
            internal int? SerializedBasicWallTypeFunction;
            internal int? SerializedCurtainHostId;
            internal int[]? SerializedCurtainPanelOrder;

            internal WallData ShallowCopy() => (WallData)MemberwiseClone();
        }

        private MepData? _mep
        {
            get => _parts?.Mep;
            set { if (value != null || _parts != null) PartsForWrite().Mep = value; }
        }

        private sealed class MepData
        {
            internal IReadOnlyList<(int Index, int Direction, int SystemType)>? SerializedMepConnectors;
            internal IReadOnlyList<(int Index, int Direction, IReadOnlyList<(int Id, int Index, int Type)> Refs)>? SerializedConnectorGraph;
            internal IReadOnlyList<int>? SerializedConnectorSystems;
            internal IReadOnlyList<int>? SerializedConnectorModes;
            internal (string Name, int TypeId)? SerializedMepSystem;
            internal int? SerializedCurveSystemTypeId;
            internal int? SerializedCircuitBaseEquipmentId;
            internal string? ValidatedDuctTypeName;
            internal string? ValidatedMepTypeName;
            internal string? ValidatedMepFamilyName;
            internal int? SerializedMepCurveTypeId;
            internal ElectricalPanelFacts? SerializedElectricalPanel;

            internal MepData ShallowCopy() => (MepData)MemberwiseClone();
        }

        private SpaceData? _space
        {
            get => _parts?.Space;
            set { if (value != null || _parts != null) PartsForWrite().Space = value; }
        }

        private sealed class SpaceData
        {
            internal GeometryData? SerializedSpaceBoundary;
            internal GeometryData? SerializedCurvedSpaceBoundary;
            internal GeometryData? SerializedLiteralSpaceBoundary;
            internal IReadOnlyList<(double X, double Y)>? SerializedPlanBoundary;
            internal int? SerializedRoomPhaseId;
            internal double? SerializedRoomPlanAreaSquareFeet;
            internal int? SerializedRoomId;
            internal bool? SerializedRoomIsLocationless;
            internal bool? SerializedZoneIsDefault;
            internal int? SerializedSpaceZoneId;
            internal Dictionary<string, double>? NativeRoomFields;
            internal int? EnergyBuildingTypeId;

            internal SpaceData ShallowCopy() => (SpaceData)MemberwiseClone();
        }

        private TypeReferenceData? _typeReferences
        {
            get => _parts?.TypeReferences;
            set { if (value != null || _parts != null) PartsForWrite().TypeReferences = value; }
        }

        private sealed class TypeReferenceData
        {
            internal int? SerializedSystemTypeId;
            internal ushort? SerializedSystemTypeClassId;
            internal string? ValidatedFloorTypeReferenceName;
            internal string? ValidatedFloorOwnTypeName;
            internal bool ValidatedFloorTypeReferenceIsExplicit;
            internal bool ValidatedFloorTypeReferenceIsBlocked;
            internal int? SerializedCeilingTypeId;
            internal string? ValidatedCeilingTypeReferenceName;
            internal bool ValidatedCeilingTypeReferenceIsExplicit;
            internal bool ValidatedCeilingTypeReferenceIsBlocked;
            internal string? ValidatedWindowTypeReferenceName;
            internal bool ValidatedWindowTypeReferenceIsExplicit;
            internal bool ValidatedWindowTypeReferenceIsBlocked;
            internal string? ValidatedProxyTypeReferenceName;
            internal bool ValidatedProxyTypeReferenceIsExplicit;
            internal bool ValidatedProxyTypeReferenceIsBlocked;
            internal string? ValidatedDistributionTypeReferenceName;
            internal bool ValidatedDistributionTypeReferenceIsExplicit;
            internal bool ValidatedDistributionTypeReferenceIsBlocked;
            internal string? ValidatedRoofOrRailingTypeReferenceName;
            internal bool ValidatedRoofOrRailingTypeReferenceIsExplicit;
            internal bool ValidatedRoofOrRailingTypeReferenceIsBlocked;
            internal string? ValidatedSystemFamilyName;
            internal string? ValidatedCorniceTypeName;

            internal TypeReferenceData ShallowCopy() => (TypeReferenceData)MemberwiseClone();
        }

        private CurveDriverData? _curveDriver
        {
            get => _parts?.CurveDriver;
            set { if (value != null || _parts != null) PartsForWrite().CurveDriver = value; }
        }

        private sealed class CurveDriverData
        {
            internal LocationCurve? NativeModelArc;
            internal (double? StartZ, double? EndZ) CurveDriverEndZ;
            internal (double X, double Y, double Z)? CurveDriverLineDirection;
            internal double? CurveDriverLineLength;
            internal int? CurveDriverRefLevelId;
            internal double? CurveDriverRotation;

            internal CurveDriverData ShallowCopy() => (CurveDriverData)MemberwiseClone();
        }

        private FamilyPlacementData? _familyPlacement
        {
            get => _parts?.FamilyPlacement;
            set { if (value != null || _parts != null) PartsForWrite().FamilyPlacement = value; }
        }

        private sealed class FamilyPlacementData
        {
            internal (double X, double Y)? InstanceOriginXY;
            internal double? InstanceOriginZ;
            internal double? PlacementOriginZ;
            internal int[]? RegenOnlyParents;
            internal bool? InstanceUsesOffsetPosition;
            internal int? InstanceReferenceCount;
            internal bool? InstanceIsAdaptiveComponent;
            internal bool? InstanceIsVertical;
            internal bool? InstanceIsUnanchored;
            internal bool InstanceHasNoConnectors;
            internal bool MiddleElevationAtEnd;
            internal InstancePlacement? Placement;
            internal int? NativeStructuralType;
            internal (int BaseLevel, double BaseOffset, int TopLevel, double TopOffset)? FamilyLevelRefs;
            internal double? FramingCopingDistance;
            internal (FramingEndFacts Start, FramingEndFacts End)? FramingEnds;
            internal double? SymbolFramingLength;

            internal FamilyPlacementData ShallowCopy() => (FamilyPlacementData)MemberwiseClone();
        }

        // Fields of views, viewports and callouts: few elements of a model are views.
        private ViewData? _view
        {
            get => _parts?.View;
            set { if (value != null || _parts != null) PartsForWrite().View = value; }
        }

        private ViewData ViewDataForWrite() =>
            _view ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().View, static () => new ViewData());

        private sealed class ViewData
        {
            internal double[]? ViewportLabelOrigin;
            internal double? ViewportLabelLength;
            internal ViewCropFrame? ViewCrop;
            internal ViewModelBounds? OrthographicModelBounds;
            internal bool HasSavedOrthographicProjection;
            internal ViewModelDisplay? OrthographicDisplay;
            internal ViewModelDisplay? SectionDisplay;
            internal ViewSolarStudy? SolarStudy;
            internal bool? ViewAnnotationCropActive;
            internal (double Left, double Right, double Top, double Bottom)? ViewAnnotationCrop;
            internal (int ParentId, double[] Head, double[]? Elbow)? SectionCallout;
            internal (int ParentId, int TargetViewId, ViewCropFrame Boundary, double[] Head, double[]? Elbow)? ReferenceCallout;
            internal int? SectionViewerId;

            internal ViewData ShallowCopy() => (ViewData)MemberwiseClone();
        }

        // Fields of detail, legend, image and site annotations.
        private DetailData? _detail
        {
            get => _parts?.Detail;
            set { if (value != null || _parts != null) PartsForWrite().Detail = value; }
        }

        private DetailData DetailDataForWrite() =>
            _detail ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().Detail, static () => new DetailData());

        private sealed class DetailData
        {
            internal (double Width, double Scale, bool Mirrored)? DetailInsulation;
            internal Parsing.TfBlockDeserializer.BreakLineProfile? DetailBreak;
            internal Parsing.TfBlockDeserializer.RegionSketch? FilledRegionSketch;
            internal IReadOnlyList<Internal.DetailSymbolFill>? DetailSymbolFills;
            internal IReadOnlyList<Internal.DetailSymbolCurve>? DetailSymbolLines;
            internal InstanceTransform? DetailSymbolPlacement;
            internal Internal.AnnotationSymbolDrawing? AnnotationSymbol;
            internal Internal.DeviceSymbolPlacement? DeviceSymbol;
            internal Internal.PlacedRepeatingDetail? RepeatingDetail;
            internal (int ForegroundId, int BackgroundId, int BackgroundColor, int CategoryId, bool Masking)? FilledRegionStyle;
            internal (double X, double Y, double Radius)? DetailCircle;
            internal (double Width, double Height)? ImagePaperSize;
            internal int? ImageHolderId;
            internal (double X, double Y)? RoomLegendOrigin;
            internal (double Width, double Height)? ColorLegendSwatch;
            internal (double Width, double Height)? ImageInstanceScale;
            internal IReadOnlyList<(double X, double Y)>? SitePropertyCurve;
            internal (double X, double Y)? SitePropertyArcCenter;
            internal Parsing.PlanWire? PlanWire;
            internal Parsing.ElectricalCircuit? ElectricalCircuit;
            internal IReadOnlyList<Parsing.MatchlineSegment>? Matchline;

            internal DetailData ShallowCopy() => (DetailData)MemberwiseClone();
        }

        // Plan symbols and coarse MEP graphics, read for printing.
        private PlanGraphicsData? _planGraphics
        {
            get => _parts?.PlanGraphics;
            set { if (value != null || _parts != null) PartsForWrite().PlanGraphics = value; }
        }

        private PlanGraphicsData PlanGraphicsDataForWrite() =>
            _planGraphics ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().PlanGraphics, static () => new PlanGraphicsData());

        private sealed class PlanGraphicsData
        {
            internal (IReadOnlyList<RvtIO.Internal.DoorPlanSymbol> Symbols, double[] Transform)? OwnDoorPlanSymbols;
            internal (IReadOnlyList<RvtIO.Internal.DoorPlanSymbol> Symbols, double[] Transform)? OwnWindowPlanSymbols;
            internal RvtIO.Internal.PlanFixtureGraphics? PlacedPlanFixtureGraphics;
            internal IReadOnlyList<RvtIO.Internal.StyledModelLine>? MechanicalPlanStrokes;
            internal IReadOnlyList<RvtIO.Internal.StyledModelLine>? CarrierStrokes;
            internal bool CarrierLinesReplaceBody;
            internal double[][]? FlexDuctAxisNodes;
            internal RvtIO.Internal.CoarseDuctTap? MechanicalPlanTap;
            internal RvtIO.Internal.CoarsePipeElbow? MechanicalPlanPipeElbow;
            internal RvtIO.Internal.PlacedPipeFitting? PipeFitting;

            internal PlanGraphicsData ShallowCopy() => (PlanGraphicsData)MemberwiseClone();
        }

        // Fields of reinforcement, beam systems and structural connections.
        private StructureData? _structure
        {
            get => _parts?.Structure;
            set { if (value != null || _parts != null) PartsForWrite().Structure = value; }
        }

        private StructureData StructureDataForWrite() =>
            _structure ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().Structure, static () => new StructureData());

        private sealed class StructureData
        {
            internal Parsing.RebarBars? RebarBars;
            internal Parsing.SceneReinforcement? SceneReinforcement;
            internal Parsing.AreaSketchPlane? AreaReinforcementPlane;
            internal Parsing.JoistSystemData? JoistSystem;
            internal (int First, int Second)? StructuralConnectionTypes;
            internal double? MullionAxisLength;
            internal double? WideDriveLength;
            internal double? LocationLength;
            internal (double? TopRailHeight, bool NoTopRail, bool NoHandrail, bool NoSecondHandrail)? RailingRails;
            internal (double Width, double Height)? CurtainCellSize;
            internal Parsing.HostSolidSizes? SolidSizes;
            internal (int BaseLevel, double BaseOffset, int TopLevel, double TopOffset)? ColumnLevels;

            internal StructureData ShallowCopy() => (StructureData)MemberwiseClone();
        }

        /// <summary>Quantities measured from the closed solids of a host or a structural member, in internal units; see
        /// <c>ElementBuilder.MeasureHostSolids</c>.</summary>
        internal Parsing.HostSolidSizes? SolidSizes
        {
            get => _structure?.SolidSizes;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().SolidSizes = value;
            }
        }

        // Fields of material elements.
        private MaterialData? _material
        {
            get => _parts?.Material;
            set { if (value != null || _parts != null) PartsForWrite().Material = value; }
        }

        private MaterialData MaterialDataForWrite() =>
            _material ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().Material, static () => new MaterialData());

        private sealed class MaterialData
        {
            internal string? SerializedMaterialName;
            internal double? SerializedMaterialTransparency;
            internal bool? SerializedMaterialUsesRenderAppearance;
            internal int? SerializedMaterialAssetColor;
            internal bool HasShadingAppearance;

            internal MaterialData ShallowCopy() => (MaterialData)MemberwiseClone();
        }

        // Compound structures of wall, floor, roof and ceiling types.
        private HostTypeData? _hostType
        {
            get => _parts?.HostType;
            set { if (value != null || _parts != null) PartsForWrite().HostType = value; }
        }

        private HostTypeData HostTypeDataForWrite() =>
            _hostType ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().HostType, static () => new HostTypeData());

        private sealed class HostTypeData
        {
            internal Internal.RawCompoundStructureLayer[]? SerializedCeilingTypeLayers;
            internal Internal.RawCompoundStructureLayer[]? SerializedHostTypeLayers;
            internal (int Exterior, int Interior)? SerializedHostTypeShellLayers;
            internal Internal.HostTypeFields? SerializedHostTypeFields;
            internal int? SerializedVariableLayerIndex;
            internal double? ValidatedCeilingTypeThicknessFeet;
            internal double? SceneCeilingTypeThicknessFeet;
            internal string? ValidatedHostTypeLayerSetName;
            internal (int Profile, int Material)? SerializedSweepType;

            internal HostTypeData ShallowCopy() => (HostTypeData)MemberwiseClone();
        }

        // Fields of families and family symbols.
        private FamilySymbolData? _familySymbol
        {
            get => _parts?.FamilySymbol;
            set { if (value != null || _parts != null) PartsForWrite().FamilySymbol = value; }
        }

        private FamilySymbolData FamilySymbolDataForWrite() =>
            _familySymbol ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().FamilySymbol, static () => new FamilySymbolData());

        private sealed class FamilySymbolData
        {
            internal int? SymbolFamilyId;
            internal bool? FamilyIsHostBased;
            internal bool? FamilyAllowsRawHost;
            internal bool? FamilyInstancesHaveHostOffset;
            internal bool? FamilyInstancesHaveSill;
            internal int? FamilySymbolicRepresentation;
            internal int? FamilyStructuralMaterialType;
            internal bool? InstancesHaveStructuralMaterial;
            internal bool? IsCornerMullion;
            internal string? FamilyOmniClassCode;
            internal string? FamilyStructuralCodeName;
            internal bool? UnhostedFamilyIsInPlace;
            internal bool FamilyElevationIsFixed;
            internal int? FamilyLightSourceBits;
            internal GeometryData? FamilyCutGeometry;
            internal double[]? FamilyCutClosurePlaneOrigin;
            internal double[]? FamilyCutClosurePlaneNormal;
            internal List<FamilyCutLoopData>? FamilyCutLoops;
            internal int? SerializedCutLoopCount;
            internal int? SerializedFamilySymbolFunction;
            internal int? FamilyCategoryToRestore;
            internal bool IsFamilyDefinition;

            internal FamilySymbolData ShallowCopy() => (FamilySymbolData)MemberwiseClone();
        }

        // Coarse and Medium detail-level alternatives of doors, windows, columns and framing.
        private DetailLevelData? _detailLevel
        {
            get => _parts?.DetailLevel;
            set { if (value != null || _parts != null) PartsForWrite().DetailLevel = value; }
        }

        private DetailLevelData DetailLevelDataForWrite() =>
            _detailLevel ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().DetailLevel, static () => new DetailLevelData());

        private sealed class DetailLevelData
        {
            internal double? CoarseSurfaceArea;
            internal bool HasMediumAlternatives;
            internal GeometryData? MediumGeometry;

            internal DetailLevelData ShallowCopy() => (DetailLevelData)MemberwiseClone();
        }

        // Fields that few elements of any kind carry: design options, datum planes, railings, site boundaries, hosts of hosts,
        // group and family labels, light sources.
        private RareData? _rare
        {
            get => _parts?.Rare;
            set { if (value != null || _parts != null) PartsForWrite().Rare = value; }
        }

        private RareData RareDataForWrite() =>
            _rare ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().Rare, static () => new RareData());

        private sealed class RareData
        {
            internal (int ParamId, int TypeId)[]? RebarCovers;
            internal double? RebarCoverDistance;
            internal bool? FloorAnalyticalModel;
            internal int? PropertySetType;
            internal int? NativePrimaryDesignOptionId;
            internal int? NativeDesignOptionSetId;
            internal string? NativeDesignOptionName;
            internal GridPlaneData? LevelPlane;
            internal GridPlaneData? GridPlane;
            internal double[]? SerializedGridLevelInterval;
            internal double? ValidatedRailingLengthFeet;
            internal (int SurfaceId, int BoundaryElementId)? SerializedSiteBoundary;
            internal int? SerializedHostParentId;
            internal int[]? SerializedWallTopAttachmentTargets;
            internal string? SerializedGroupFamilyLabel;
            internal string? SerializedUiFamilyLabel;
            internal GeometryData? LightSourceGeometry;
            internal GeometryData? SerializedComputedSymbolGeometry;
            internal List<int>? ExplicitHostIds;
            internal List<int>? ExtraHostIds;
            internal int[]? SerializedPhaseStatusPresentation;
            internal int[]? PartDividedElementIds;

            internal RareData ShallowCopy() => (RareData)MemberwiseClone();
        }

        // Source IDs of an element whose own, type or host key was remapped from a 64-bit ID: only files that hold such IDs
        // have them, and only on the elements that refer to one.
        private SourceIdData? _sourceIds
        {
            get => _parts?.SourceIds;
            set { if (value != null || _parts != null) PartsForWrite().SourceIds = value; }
        }

        private SourceIdData SourceIdDataForWrite() =>
            _sourceIds ?? LazyInitializer.EnsureInitialized(ref PartsForWrite().SourceIds, static () => new SourceIdData());

        private sealed class SourceIdData
        {
            internal long? NativeId;
            internal long? NativeTypeId;
            internal long? NativeHostId;

            internal SourceIdData ShallowCopy() => (SourceIdData)MemberwiseClone();
        }

        // Fields that a few percent of the elements of a model carry (nested instances, sketch planes, cut-out steps, name
        // tables, extensible storage) and that no other side object takes. A field that a pass sets on most elements and
        // clears again stays out of it: its first write would make this object for those elements. Specialized tuples are
        // held boxed: the present values keep the empty fields reference-sized and a shallow copy shares them.
        private SparseData? _sparse;

        private SparseData SparseDataForWrite() =>
            _sparse ?? LazyInitializer.EnsureInitialized(ref _sparse, static () => new SparseData());

        private sealed class SparseData
        {
            internal object? MediumSolidTotals;
            internal object? ColumnAttachment;
            internal object? OwnSingleFamilyCutout;
            internal object? SerializedAreaScheme;
            internal IReadOnlyList<ExtensibleStorageEntity>? ExtensibleStorage;
            internal Dictionary<string, object>? DebugNativeFields;
            internal Dictionary<string, List<string>>? RefStrings;
            internal int TypeGuessOnNoType;
            internal int TypeIdOnNoType;
            internal string? ValidatedIfcTypeObjectName;
            internal string? ValidatedIfcTypeOwnName;
            internal int? SuperInstanceId;
            internal List<List<double[]>>? SketchLoops;
            internal int? SketchPlaneDatumId;
            internal int? ValidatedOriginalFamilySymbolId;
            internal (int Id, bool Instance)[]? NativeNamedParameters;
            internal List<int>? CuttingElementIds;
            internal List<(ushort ClassId, int ElementId, bool Cutout)>? CutOutSteps;
            internal ReplacedCategory? Replaced;
            internal string? StoredViewName;
            internal bool StandsForAView;

            internal SparseData ShallowCopy() => (SparseData)MemberwiseClone();
        }

        // The nullable fields below that most elements of a model carry as a value hold the value alone; one bit each says
        // whether it is present. A Nullable<int> takes eight bytes, an int four, so the bits of all of them cost one word.
        [Flags]
        private enum Present
        {
            SerializedCreatedPhaseId = 1 << 0,
            SerializedDemolishedPhaseId = 1 << 1,
            InstanceSymbolId = 1 << 2,
            AssocSketchPlaneId = 1 << 3,
            DocumentAccessHandle = 1 << 4,
            SerializedFamilyId = 1 << 5,
            SerializedUnplacedOwnerId = 1 << 6,
            SerializedOwnerDbViewId = 1 << 7,
            NativeHeaderCategoryId = 1 << 8,
            NativeHeaderDesignOptionId = 1 << 9,
            SerializedOwningElementId = 1 << 10,
            SerializedGroupId = 1 << 11,
            NativeCellListTag = 1 << 12,
            NativeRecordClass = 1 << 13,
            NativeMasterSymbolId = 1 << 14,
            CategoryId = 1 << 15,
            SketchLoopKey = 1 << 16,
            HostId = 1 << 17,
            SerializedHostId = 1 << 18,
            WorksetId = 1 << 19,
            OriginalElementId = 1 << 20,
            SerializedExportId = 1 << 21,
            SerializedHandleExportId = 1 << 22,
        }

        private int _present;
        private int _serializedCreatedPhaseId;
        private int _serializedDemolishedPhaseId;
        private int _instanceSymbolId;
        private int _assocSketchPlaneId;
        private int _documentAccessHandle;
        private int _serializedFamilyId;
        private int _serializedUnplacedOwnerId;
        private int _serializedOwnerDbViewId;
        private int _nativeHeaderCategoryId;
        private int _nativeHeaderDesignOptionId;
        private int _serializedOwningElementId;
        private int _serializedGroupId;
        private int _nativeCellListTag;
        private int _nativeRecordClass;
        private int _nativeMasterSymbolId;
        private int _categoryId;
        private int _sketchLoopKey;
        private int _hostId;
        private int _serializedHostId;
        private int _worksetId;
        private long _originalElementId;
        private Guid _serializedExportId;
        private Guid _serializedHandleExportId;

        // The bit is read before the value, so a value seen with its bit set is one that was stored.
        private T? ReadPacked<T>(Present bit, ref T slot) where T : struct =>
            (Volatile.Read(ref _present) & (int)bit) != 0 ? slot : null;

        // The value is stored before the bit is set, and a bit is changed without touching the others, so a reader sees the
        // old or the new value and two threads setting different fields of one element lose neither bit.
        private void WritePacked<T>(Present bit, ref T slot, T? value) where T : struct
        {
            if (value is { } present)
            {
                slot = present;
                Interlocked.Or(ref _present, (int)bit);
            }
            else if ((Volatile.Read(ref _present) & (int)bit) != 0) Interlocked.And(ref _present, ~(int)bit);
        }
        /// <summary>A copy that shares member values with this element; the caller replaces what it changes.</summary>
        internal Element ShallowCopy()
        {
            var copy = (Element)MemberwiseClone();
            if (_parts is { } parts)
                copy._parts = new()
                {
                    LevelShells = parts.LevelShells, LevelSolidCounts = parts.LevelSolidCounts, Layers = parts.Layers, Transform = parts.Transform,
                    BoundingBoxDimensionParamIds = parts.BoundingBoxDimensionParamIds,
                };
            copy._drawing = _drawing?.ShallowCopy();
            if (_stairs is { } stairs) copy._stairs = stairs with { };
            copy._wall = _wall?.ShallowCopy();
            copy._mep = _mep?.ShallowCopy();
            copy._space = _space?.ShallowCopy();
            copy._typeReferences = _typeReferences?.ShallowCopy();
            copy._curveDriver = _curveDriver?.ShallowCopy();
            copy._familyPlacement = _familyPlacement?.ShallowCopy();
            copy._view = _view?.ShallowCopy();
            copy._detail = _detail?.ShallowCopy();
            copy._planGraphics = _planGraphics?.ShallowCopy();
            copy._structure = _structure?.ShallowCopy();
            copy._material = _material?.ShallowCopy();
            copy._hostType = _hostType?.ShallowCopy();
            copy._familySymbol = _familySymbol?.ShallowCopy();
            copy._detailLevel = _detailLevel?.ShallowCopy();
            copy._rare = _rare?.ShallowCopy();
            copy._sourceIds = _sourceIds?.ShallowCopy();
            copy._sparse = _sparse?.ShallowCopy();
            return copy;
        }

        /// <summary>The document-local element key used by the existing 32-bit APIs. Use <see cref="ElementId"/>
        /// for the ID as stored in the RVT.</summary>
        public int Id { get; set; }

        /// <summary>The exact Revit element ID.</summary>
        [JsonIgnore]
        public long ElementId => NativeId ?? Id;

        /// <summary>The source ID as decimal text when it differs from the local key.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceElementId => NativeId?.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The exact type element ID, or the native unresolved sentinel.</summary>
        [JsonIgnore]
        public long TypeElementId => NativeTypeId ?? TypeId;

        /// <summary>The source type ID as decimal text when it differs from the local key.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceTypeId => NativeTypeId?.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The exact host element ID when a host was resolved.</summary>
        [JsonIgnore]
        public long? HostElementId => NativeHostId ?? HostId;

        /// <summary>The source host ID as decimal text when it differs from the local key.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceHostId => NativeHostId?.ToString(System.Globalization.CultureInfo.InvariantCulture);

        internal long? NativeId
        {
            get => _sourceIds?.NativeId;
            set
            {
                if (value != null || _sourceIds != null) SourceIdDataForWrite().NativeId = value;
            }
        }

        internal long? NativeTypeId
        {
            get => _sourceIds?.NativeTypeId;
            set
            {
                if (value != null || _sourceIds != null) SourceIdDataForWrite().NativeTypeId = value;
            }
        }

        internal long? NativeHostId
        {
            get => _sourceIds?.NativeHostId;
            set
            {
                if (value != null || _sourceIds != null) SourceIdDataForWrite().NativeHostId = value;
            }
        }

        /// <summary>The element ID recorded in the creation history, when available.</summary>
        [JsonIgnore]
        public long? OriginalElementId
        {
            get => ReadPacked(Present.OriginalElementId, ref _originalElementId);
            internal set => WritePacked(Present.OriginalElementId, ref _originalElementId, value);
        }

        /// <summary>The full creation ID as decimal text when it exceeds the supported UniqueId derivation range.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceOriginalElementId => OriginalElementId is > uint.MaxValue
            ? OriginalElementId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

        /// <summary>Resolved type element id; nonpositive when unresolved.</summary>
        public int TypeId { get; set; }

        /// <summary>
        /// True when the element was reconstructed from an orphan binary block and has no
        /// corresponding element-table record. Such blocks are useful for resolving nested
        /// family geometry, but are not standalone document instances.
        /// </summary>
        [JsonIgnore]
        internal bool IsBlockOnly { get; set; }

        /// <summary>True when the element record was recovered outside ElemTable.</summary>
        [JsonIgnore]
        internal bool IsDiscovered { get; set; }

        /// <summary>True when this element owns an exact serialized Level root block.</summary>
        [JsonIgnore]
        internal bool IsNativeLevel { get; set; }
        /// <summary>SCHEDULE_LEVEL_PARAM was decided from the stored association/schedule level fields; later inferred levels must not replace it.</summary>
        internal bool ScheduleLevelFromStoredFields { get; set; }

        /// <summary>The reader computed Sill Height without the elevation of a level: neither it nor Head Height is exact.</summary>
        internal bool SillLevelUnknown { get; set; }

        /// <summary>The file stores no structural material ("&lt;By Category&gt;"), and the reader put a referenced one in its place.</summary>
        internal bool StoresMaterialByCategory { get; set; }

        /// <summary>Z of each end of the FamInstCurveDriver drive curve (CurveDriver.m_pCrv GLine), project coordinates (feet).
        /// Null for an end with no position.</summary>
        [JsonIgnore]
        internal (double? StartZ, double? EndZ) CurveDriverEndZ
        {
            get => _curveDriver?.CurveDriverEndZ ?? default;
            set
            {
                if (value != default || _curveDriver != null) (_curveDriver ??= new()).CurveDriverEndZ = value;
            }
        }

        /// <summary><see cref="CurveDriverEndZ"/> of a line with both ends, for what needs the whole line.</summary>
        [JsonIgnore]
        internal (double StartZ, double EndZ)? CurveDriverLineZ
        {
            get => CurveDriverEndZ is (double start, double end) ? (start, end) : null;
            set => CurveDriverEndZ = value is { } line ? (line.StartZ, line.EndZ) : (null, null);
        }

        /// <summary>The circular drive curve owned by this curve element, in internal coordinates.</summary>
        internal LocationCurve? NativeModelArc
        {
            get => _curveDriver?.NativeModelArc;
            set
            {
                if (value != null || _curveDriver != null) (_curveDriver ??= new()).NativeModelArc = value;
            }
        }

        /// <summary>Unit direction of the straight drive curve (CurveDriver.m_pCrv GLine dirVec); absent for an arc driver.</summary>
        [JsonIgnore]
        internal (double X, double Y, double Z)? CurveDriverLineDirection
        {
            get => _curveDriver?.CurveDriverLineDirection;
            set
            {
                if (value != null || _curveDriver != null) (_curveDriver ??= new()).CurveDriverLineDirection = value;
            }
        }

        /// <summary>Length of the straight drive curve (CurveDriver.m_pCrv GLine: the end-parameter span times the stored direction vector), feet.</summary>
        [JsonIgnore]
        internal double? CurveDriverLineLength
        {
            get => _curveDriver?.CurveDriverLineLength;
            set
            {
                if (value != null || _curveDriver != null) (_curveDriver ??= new()).CurveDriverLineLength = value;
            }
        }

        /// <summary>StructuralUserData.m_copingDistance as stored (-1 when the member has no coped end).</summary>
        [JsonIgnore]
        internal double? FramingCopingDistance
        {
            get => _familyPlacement?.FramingCopingDistance;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).FramingCopingDistance = value;
            }
        }

        /// <summary>What a framing member stores for each of its ends, as stored.</summary>
        [JsonIgnore]
        internal (FramingEndFacts Start, FramingEndFacts End)? FramingEnds
        {
            get => _familyPlacement?.FramingEnds;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).FramingEnds = value;
            }
        }

        /// <summary>FamInstCurveDriver.m_refLevelId as stored (-1 when the driver has no reference level of its own).</summary>
        [JsonIgnore]
        internal int? CurveDriverRefLevelId
        {
            get => _curveDriver?.CurveDriverRefLevelId;
            set
            {
                if (value != null || _curveDriver != null) (_curveDriver ??= new()).CurveDriverRefLevelId = value;
            }
        }

        /// <summary>Material whose appearance came from a shading (0x09B6) payload or its shading holder.</summary>
        [JsonIgnore]
        internal bool HasShadingAppearance
        {
            get => _material?.HasShadingAppearance ?? false;
            set
            {
                if (value || _material != null) MaterialDataForWrite().HasShadingAppearance = value;
            }
        }

        /// <summary>FamilyInstance.m_instOrigin z as stored (the placement height relative to the instance's host/level).</summary>
        [JsonIgnore]
        internal double? InstanceOriginZ
        {
            get => _familyPlacement?.InstanceOriginZ;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceOriginZ = value;
            }
        }

        /// <summary>World z of the one placement the instance's own graphics hold, where no <see cref="Transform"/> is built.</summary>
        [JsonIgnore]
        internal double? PlacementOriginZ
        {
            get => _familyPlacement?.PlacementOriginZ;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).PlacementOriginZ = value;
            }
        }

        /// <summary>ElementParents.m_regenOnly of a framing member's header.</summary>
        [JsonIgnore]
        internal int[]? RegenOnlyParents
        {
            get => _familyPlacement?.RegenOnlyParents;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).RegenOnlyParents = value;
            }
        }

        /// <summary>FamilyInstance.m_refs FamilyLevelRef pair as stored: base (first) and top (second) level and offset.</summary>
        [JsonIgnore]
        internal (int BaseLevel, double BaseOffset, int TopLevel, double TopOffset)? FamilyLevelRefs
        {
            get => _familyPlacement?.FamilyLevelRefs;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).FamilyLevelRefs = value;
            }
        }

        /// <summary>Domain-checked field rows in application order. The first row for each id also
        /// records whether to remove or restore that parameter when no row matches its final domain.</summary>
        [JsonIgnore]
        internal NativeTableRow[]? NativeTableAddedParams { get; set; }

        /// <summary>StructCurveDriverBase.m_rotation as stored.</summary>
        [JsonIgnore]
        internal double? CurveDriverRotation
        {
            get => _curveDriver?.CurveDriverRotation;
            set
            {
                if (value != null || _curveDriver != null) (_curveDriver ??= new()).CurveDriverRotation = value;
            }
        }

        /// <summary>Element.m_createdPhaseId / m_demolishedPhaseId as stored.</summary>
        [JsonIgnore]
        internal int? SerializedCreatedPhaseId
        {
            get => ReadPacked(Present.SerializedCreatedPhaseId, ref _serializedCreatedPhaseId);
            set => WritePacked(Present.SerializedCreatedPhaseId, ref _serializedCreatedPhaseId, value);
        }
        [JsonIgnore]
        internal int? SerializedDemolishedPhaseId
        {
            get => ReadPacked(Present.SerializedDemolishedPhaseId, ref _serializedDemolishedPhaseId);
            set => WritePacked(Present.SerializedDemolishedPhaseId, ref _serializedDemolishedPhaseId, value);
        }

        /// <summary>Length in feet of the axis of an untrimmed mullion, which is its Length in Revit.</summary>
        [JsonIgnore]
        internal double? MullionAxisLength
        {
            get => _structure?.MullionAxisLength;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().MullionAxisLength = value;
            }
        }

        /// <summary>Length in feet of the drive curve of a family instance of the wide layout; the narrow one keeps
        /// <see cref="CurveDriverLineLength"/>, which the exports read.</summary>
        [JsonIgnore]
        internal double? WideDriveLength
        {
            get => _structure?.WideDriveLength;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().WideDriveLength = value;
            }
        }

        /// <summary>Length in feet of a straight wall or a railing, which keeps no location curve.</summary>
        [JsonIgnore]
        internal double? LocationLength
        {
            get => _structure?.LocationLength;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().LocationLength = value;
            }
        }

        /// <summary>Top rail height in feet of a railing type, and which of its rails name no type.</summary>
        [JsonIgnore]
        internal (double? TopRailHeight, bool NoTopRail, bool NoHandrail, bool NoSecondHandrail)? RailingRails
        {
            get => _structure?.RailingRails;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().RailingRails = value;
            }
        }

        /// <summary>Base and top of a column of the wide layout, whose level references the reader does not keep.</summary>
        [JsonIgnore]
        internal (int BaseLevel, double BaseOffset, int TopLevel, double TopOffset)? ColumnLevels
        {
            get => _structure?.ColumnLevels;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().ColumnLevels = value;
            }
        }

        /// <summary>Width and height in feet of a rectangular curtain panel.</summary>
        [JsonIgnore]
        internal (double Width, double Height)? CurtainCellSize
        {
            get => _structure?.CurtainCellSize;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().CurtainCellSize = value;
            }
        }

        /// <summary>Structural connection type ids of the two ends as stored (StructFramUserData / StructColumnUserData
        /// m_connectionType: start/base, end/top).</summary>
        [JsonIgnore]
        internal (int First, int Second)? StructuralConnectionTypes
        {
            get => _structure?.StructuralConnectionTypes;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().StructuralConnectionTypes = value;
            }
        }

        /// <summary>Drops <paramref name="id"/> from <see cref="BoundingBoxDimensionParamIds"/>.</summary>
        internal void RemoveBoundingBoxDimension(int id)
        {
            if (BoundingBoxDimensionParamIds?.Contains(id) == true)
                BoundingBoxDimensionParamIds = Array.FindAll(BoundingBoxDimensionParamIds, other => other != id);
        }

        /// <summary>Parameter ids whose value is a bounding-box estimate (AddBboxDimensionsIfMissing). Many elements hold one array:
        /// a change makes a new one.</summary>
        [JsonIgnore]
        internal int[]? BoundingBoxDimensionParamIds
        {
            get => _parts?.BoundingBoxDimensionParamIds;
            set
            {
                if (value != null || _parts != null) PartsForWrite().BoundingBoxDimensionParamIds = value;
            }
        }

        /// <summary>Ids of the parameters here that belong to another family than the element's own: those of the components nested in it.</summary>
        [JsonIgnore]
        internal HashSet<int>? NestedComponentParamIds { get; set; }

        /// <summary>The total surface (feet squared) of the solids of a door or window at the Coarse detail level; null when the
        /// element has no detail-level alternatives, so its Coarse solids are the Fine ones.</summary>
        [JsonIgnore]
        internal double? CoarseSurfaceArea
        {
            get => _detailLevel?.CoarseSurfaceArea;
            set
            {
                if (value != null || _detailLevel != null) DetailLevelDataForWrite().CoarseSurfaceArea = value;
            }
        }

        /// <summary>The geometry of a column has Medium detail-level alternatives that differ from the Fine solids (a tube drawn with sharp
        /// corners at the Medium level and with round ones at the Fine level); without them the Medium solids are the Fine ones.</summary>
        [JsonIgnore]
        internal bool HasMediumAlternatives
        {
            get => _detailLevel?.HasMediumAlternatives ?? false;
            set
            {
                if (value || _detailLevel != null) DetailLevelDataForWrite().HasMediumAlternatives = value;
            }
        }

        /// <summary>The geometry of a structural framing member, column or cable tray fitting at the Medium detail level, for a view drawn at that level;
        /// null when the element has no alternatives for it, so the Medium geometry is <see cref="Geometry"/> (the Fine one).</summary>
        [JsonIgnore]
        internal GeometryData? MediumGeometry
        {
            get => _detailLevel?.MediumGeometry;
            set
            {
                if (value != null || _detailLevel != null) DetailLevelDataForWrite().MediumGeometry = value;
            }
        }

        /// <summary>The volume (cubic metres) and surface (square metres) of the taken solids of a column at the Medium level when it
        /// differs from the Fine one; null when the element has no alternatives or its Medium solids have no surface integrals.</summary>
        [JsonIgnore]
        internal (double Volume, double Area)? MediumSolidTotals
        {
            get => ((double Volume, double Area)?)_sparse?.MediumSolidTotals;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().MediumSolidTotals = value;
            }
        }

        /// <summary>EnergyDataSettings.m_buildingTypeId as stored (the project's HVAC load building type).</summary>
        [JsonIgnore]
        internal int? EnergyBuildingTypeId
        {
            get => _space?.EnergyBuildingTypeId;
            set
            {
                if (value != null || _space != null) (_space ??= new()).EnergyBuildingTypeId = value;
            }
        }

        /// <summary>The instance's own geometry symbol (InstanceInfo m_symbolId) as stored.</summary>
        [JsonIgnore]
        internal int? InstanceSymbolId
        {
            get => ReadPacked(Present.InstanceSymbolId, ref _instanceSymbolId);
            set => WritePacked(Present.InstanceSymbolId, ref _instanceSymbolId, value);
        }

        /// <summary>Framing length regenerated into an instance symbol: StructSetbackSymFamRef.m_Length, equal at both ends.</summary>
        [JsonIgnore]
        internal double? SymbolFramingLength
        {
            get => _familyPlacement?.SymbolFramingLength;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).SymbolFramingLength = value;
            }
        }

        /// <summary>The attachment record of a column end (AttachInfo 699): <c>IsTop</c> is m_baseOrTop = 1.</summary>
        [JsonIgnore]
        internal (bool IsTop, double Offset, int Justification)? ColumnAttachment
        {
            get => ((bool IsTop, double Offset, int Justification)?)_sparse?.ColumnAttachment;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().ColumnAttachment = value;
            }
        }

        /// <summary>FamilyInstance.m_useOffsetPos as stored: whether the instance keeps its offset when its grid moves.</summary>
        [JsonIgnore]
        internal bool? InstanceUsesOffsetPosition
        {
            get => _familyPlacement?.InstanceUsesOffsetPosition;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceUsesOffsetPosition = value;
            }
        }

        /// <summary>FamilyInstance.m_refs# as stored: the number of references of the instance.</summary>
        [JsonIgnore]
        internal int? InstanceReferenceCount
        {
            get => _familyPlacement?.InstanceReferenceCount;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceReferenceCount = value;
            }
        }

        /// <summary>Whether the first FamilyInstance.m_refs entry is a FlexGeomInstFamRef, as stored.</summary>
        [JsonIgnore]
        internal bool? InstanceIsAdaptiveComponent
        {
            get => _familyPlacement?.InstanceIsAdaptiveComponent;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceIsAdaptiveComponent = value;
            }
        }

        /// <summary>FamilyInstance.m_instOrigin x and y as stored (project coordinates, feet).</summary>
        [JsonIgnore]
        internal (double X, double Y)? InstanceOriginXY
        {
            get => _familyPlacement?.InstanceOriginXY;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceOriginXY = value;
            }
        }

        /// <summary>FamilyInstance.m_bVertical as stored.</summary>
        [JsonIgnore]
        internal bool? InstanceIsVertical
        {
            get => _familyPlacement?.InstanceIsVertical;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceIsVertical = value;
            }
        }

        /// <summary>FamilyInstance.m_assocSketchPlaneId as stored.</summary>
        [JsonIgnore]
        internal int? AssocSketchPlaneId
        {
            get => ReadPacked(Present.AssocSketchPlaneId, ref _assocSketchPlaneId);
            set => WritePacked(Present.AssocSketchPlaneId, ref _assocSketchPlaneId, value);
        }

        /// <summary>The instance is a curtain cell or mullion (CurtainCellFamRef / MullionFamRef with its own m_hostId).</summary>
        [JsonIgnore]
        internal bool IsCurtainMemberInstance { get; set; }

        /// <summary>The curve driver of a family instance (FamilyInstance.m_pCurveDriver).</summary>
        [JsonIgnore]
        internal FamilyCurveDriverKind FamilyCurveDriver { get; set; }

        /// <summary>The class name of the drive curve of a family instance (CurveDriver.m_pCrv) as the file names it; null when
        /// the file does not store one that was read.</summary>
        [JsonIgnore]
        internal string? FamilyDriverCurveClass { get; set; }

        /// <summary>For a family instance that can list "Moves With Nearby Elements", which it has unlocked: whether it refers to no
        /// element; null otherwise. See <c>ApplyFamilyPlacement</c>.</summary>
        [JsonIgnore]
        internal bool? InstanceIsUnanchored
        {
            get => _familyPlacement?.InstanceIsUnanchored;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).InstanceIsUnanchored = value;
            }
        }

        /// <summary>A family instance whose stored connector manager is null.</summary>
        [JsonIgnore]
        internal bool InstanceHasNoConnectors
        {
            get => _familyPlacement?.InstanceHasNoConnectors == true;
            set
            {
                if (value || _familyPlacement != null) (_familyPlacement ??= new()).InstanceHasNoConnectors = value;
            }
        }

        /// <summary>A pipe, duct or other MEP curve whose stored end reference is its end, not its start.</summary>
        [JsonIgnore]
        internal bool MiddleElevationAtEnd
        {
            get => _familyPlacement?.MiddleElevationAtEnd == true;
            set
            {
                if (value || _familyPlacement != null) (_familyPlacement ??= new()).MiddleElevationAtEnd = value;
            }
        }

        /// <summary>The stored placement of a family instance.</summary>
        [JsonIgnore]
        internal InstancePlacement? Placement
        {
            get => _familyPlacement?.Placement;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).Placement = value;
            }
        }

        /// <summary>For a family whose instances can list "Moves With Nearby Elements": whether it is in place; null for a hosted one.</summary>
        [JsonIgnore]
        internal bool? UnhostedFamilyIsInPlace
        {
            get => _familySymbol?.UnhostedFamilyIsInPlace;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().UnhostedFamilyIsInPlace = value;
            }
        }

        /// <summary>FamilyBase.m_lightSourceDefBits of a lighting family: the shape and distribution of its light source.</summary>
        [JsonIgnore]
        internal int? FamilyLightSourceBits
        {
            get => _familySymbol?.FamilyLightSourceBits;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyLightSourceBits = value;
            }
        }

        /// <summary>A loaded family whose instances keep a fixed elevation; they all list "Elevation from Level".</summary>
        [JsonIgnore]
        internal bool FamilyElevationIsFixed
        {
            get => _familySymbol?.FamilyElevationIsFixed == true;
            set
            {
                if (value || _familySymbol != null) FamilySymbolDataForWrite().FamilyElevationIsFixed = value;
            }
        }

        /// <summary>FamilySymbol.m_familyId as stored.</summary>
        [JsonIgnore]
        internal int? SymbolFamilyId
        {
            get => _familySymbol?.SymbolFamilyId;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().SymbolFamilyId = value;
            }
        }

        // FamilyBase category of a family that had no category of its own when the passes started.
        [JsonIgnore]
        internal int? FamilyCategoryToRestore
        {
            get => _familySymbol?.FamilyCategoryToRestore;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyCategoryToRestore = value;
            }
        }

        // The file stores the category of a family for this element: it is a family definition, whatever category it has.
        [JsonIgnore]
        internal bool IsFamilyDefinition
        {
            get => _familySymbol?.IsFamilyDefinition ?? false;
            set
            {
                if (value || _familySymbol != null) FamilySymbolDataForWrite().IsFamilyDefinition = value;
            }
        }

        // A family is a definition, not a type or an occurrence, with its category restored or stored. Ownership is not a type
        // link either.
        internal bool CanInferTypeFrom(Element other) => !IsFamilyDefinition && !other.IsFamilyDefinition
            && SymbolFamilyId != other.Id && other.SymbolFamilyId != Id;

        /// <summary>FamilyBase.m_omniClassCode as stored, for the categories whose families the reader gives no such parameter too.</summary>
        [JsonIgnore]
        internal string? FamilyOmniClassCode
        {
            get => _familySymbol?.FamilyOmniClassCode;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyOmniClassCode = value;
            }
        }

        /// <summary>FamilyBase.m_structuralCodeName as stored.</summary>
        [JsonIgnore]
        internal string? FamilyStructuralCodeName
        {
            get => _familySymbol?.FamilyStructuralCodeName;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyStructuralCodeName = value;
            }
        }

        /// <summary><see cref="CanInferTypeFrom"/>, and the schema of the file does not say that the other element is no symbol. Every type
        /// is one; a sketch, a part or an instance the element refers to is its neighbour. Nor is this element a symbol by that schema: a
        /// type has no type. The type of a view is a view type and not, say, the browser organization the project browser refers to; the type
        /// of a bar is a bar type and not that of its hook.</summary>
        internal bool CanTakeTypeFrom(Element other) => CanInferTypeFrom(other)
            && NativeIsSymbol != true && other.NativeIsSymbol != false
            && !(NativeRootClassChain?.Contains("DBView") == true && other.NativeRootClassChain?.Contains("DBViewType") == false)
            && !(NativeRootClassName is "Rebar" or "RebarInSystem" && other.NativeRootClassName is { } type && type != "RebarBarType");

        /// <summary>Family.m_bIsHostBased as stored (wall/ceiling/floor/roof-hosted family templates).</summary>
        [JsonIgnore]
        internal bool? FamilyIsHostBased
        {
            get => _familySymbol?.FamilyIsHostBased;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyIsHostBased = value;
            }
        }

        /// <summary>Whether Revit lists "Offset from Host" for the instances of this family that no curve drives; see <c>ApplyFamilyPlacement</c>.</summary>
        [JsonIgnore]
        internal bool? FamilyInstancesHaveHostOffset
        {
            get => _familySymbol?.FamilyInstancesHaveHostOffset;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyInstancesHaveHostOffset = value;
            }
        }

        /// <summary>Whether Revit lists "Sill Height" for the doors and windows of this family; see <c>ApplyFamilyPlacement</c>.</summary>
        [JsonIgnore]
        internal bool? FamilyInstancesHaveSill
        {
            get => _familySymbol?.FamilyInstancesHaveSill;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyInstancesHaveSill = value;
            }
        }

        /// <summary>The symbolic representation a family stores (0: from the family), also where the reader has no parameter for it.</summary>
        [JsonIgnore]
        internal int? FamilySymbolicRepresentation
        {
            get => _familySymbol?.FamilySymbolicRepresentation;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilySymbolicRepresentation = value;
            }
        }

        /// <summary>The kind of structural material a family stores (1: steel).</summary>
        [JsonIgnore]
        internal int? FamilyStructuralMaterialType
        {
            get => _familySymbol?.FamilyStructuralMaterialType;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyStructuralMaterialType = value;
            }
        }

        /// <summary>The mullion type has the profile of a corner mullion.</summary>
        [JsonIgnore]
        internal bool? IsCornerMullion
        {
            get => _familySymbol?.IsCornerMullion;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().IsCornerMullion = value;
            }
        }

        /// <summary>The structural material of this family type is a parameter of its instances: the value of the type is only their default.</summary>
        [JsonIgnore]
        internal bool? InstancesHaveStructuralMaterial
        {
            get => _familySymbol?.InstancesHaveStructuralMaterial;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().InstancesHaveStructuralMaterial = value;
            }
        }

        /// <summary>The raw host is permitted for curtain/mullion families,
        /// curve-driven structural framing, or a nonzero Family.m_refTypeIds[0]. SketchPlane hosts are resolved separately.</summary>
        [JsonIgnore]
        internal bool? FamilyAllowsRawHost
        {
            get => _familySymbol?.FamilyAllowsRawHost;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyAllowsRawHost = value;
            }
        }

        /// <summary>SketchPlane datum reference (PlaneRef m_datumPlaneId) as stored.</summary>
        [JsonIgnore]
        internal int? SketchPlaneDatumId
        {
            get => _sparse?.SketchPlaneDatumId;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().SketchPlaneDatumId = value;
            }
        }

        /// <summary>Complete planar boundary cache of this unique OST_Rooms owner, in
        /// project coordinates (feet). Kept out of physical geometry and public JSON.</summary>
        [JsonIgnore]
        internal GeometryData? SerializedSpaceBoundary
        {
            get => _space?.SerializedSpaceBoundary;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedSpaceBoundary = value;
            }
        }

        /// <summary>The cache of a room whose boundary also holds analytic cylinders (a round wall): the current profile body of the room is
        /// written from the face meshes of its Geometry node. Kept apart from <see cref="SerializedSpaceBoundary"/> (planar boundaries
        /// only), which the legacy profile target and the room area read.</summary>
        internal GeometryData? SerializedCurvedSpaceBoundary
        {
            get => _space?.SerializedCurvedSpaceBoundary;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedCurvedSpaceBoundary = value;
            }
        }

        /// <summary>The planar cache of a room read literally (loops of the coedges as they are, no welding, no closed-shell validation): the
        /// body of a room whose welded cache is refused or is no manifold shell. See GRepParserV2.ParseLiteralPlanarSpaceBoundary.</summary>
        internal GeometryData? SerializedLiteralSpaceBoundary
        {
            get => _space?.SerializedLiteralSpaceBoundary;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedLiteralSpaceBoundary = value;
            }
        }

        /// <summary>The outline (feet, plan coordinates) of a room or area that has no geometry block, from its circuit in the level room plan: the profile
        /// The current profile extrudes for it. Null when there is none or the circuit cannot be read exactly (see Parsing.RoomPlanBoundary).</summary>
        internal IReadOnlyList<(double X, double Y)>? SerializedPlanBoundary
        {
            get => _space?.SerializedPlanBoundary;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedPlanBoundary = value;
            }
        }

        /// <summary>The planar boundary of a room, else its curved one: what the current profile export reads.</summary>
        internal GeometryData? SerializedSpaceBoundaryCurrent => SerializedSpaceBoundary ?? SerializedCurvedSpaceBoundary;

        /// <summary>RoomElem.m_phaseId from a unique, validated room owner root.</summary>
        [JsonIgnore]
        internal int? SerializedRoomPhaseId
        {
            get => _space?.SerializedRoomPhaseId;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedRoomPhaseId = value;
            }
        }

        /// <summary>The area (square feet) of the circuit RoomElem.m_cachedCircuitId names in the single level room plan
        /// that holds this room, less its islands.</summary>
        [JsonIgnore]
        internal double? SerializedRoomPlanAreaSquareFeet
        {
            get => _space?.SerializedRoomPlanAreaSquareFeet;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedRoomPlanAreaSquareFeet = value;
            }
        }

        /// <summary>Exact serialized Element.m_docAccess handle.</summary>
        [JsonIgnore]
        internal int? DocumentAccessHandle
        {
            get => ReadPacked(Present.DocumentAccessHandle, ref _documentAccessHandle);
            set => WritePacked(Present.DocumentAccessHandle, ref _documentAccessHandle, value);
        }

        /// <summary>Exact serialized Element.m_famId value.</summary>
        [JsonIgnore]
        internal int? SerializedFamilyId
        {
            get => ReadPacked(Present.SerializedFamilyId, ref _serializedFamilyId);
            set => WritePacked(Present.SerializedFamilyId, ref _serializedFamilyId, value);
        }

        [JsonIgnore]
        internal double? ValidatedRailingLengthFeet
        {
            get => _rare?.ValidatedRailingLengthFeet;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().ValidatedRailingLengthFeet = value;
            }
        }

        /// <summary>Exact serialized Element.m_unplacedOwnerId value.</summary>
        [JsonIgnore]
        internal int? SerializedUnplacedOwnerId
        {
            get => ReadPacked(Present.SerializedUnplacedOwnerId, ref _serializedUnplacedOwnerId);
            set => WritePacked(Present.SerializedUnplacedOwnerId, ref _serializedUnplacedOwnerId, value);
        }

        /// <summary>Exact serialized Element.m_ownerDBViewId value.</summary>
        [JsonIgnore]
        internal int? SerializedOwnerDbViewId
        {
            get => ReadPacked(Present.SerializedOwnerDbViewId, ref _serializedOwnerDbViewId);
            set => WritePacked(Present.SerializedOwnerDbViewId, ref _serializedOwnerDbViewId, value);
        }

        /// <summary>Exact serialized DBView.m_viewerId value: the section annotation element of a
        /// section/elevation view, null when the reader decoded none.</summary>
        [JsonIgnore]
        internal int? SectionViewerId
        {
            get => _view?.SectionViewerId;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().SectionViewerId = value;
            }
        }

        /// <summary>
        /// The id of the view that owns this element, as stored in the element's <c>m_ownerDBViewId</c>: the sheet or
        /// drawing view whose annotations and view-specific graphics hold it (a text note placed on a sheet names the
        /// sheet, a detail line of a plan names the plan). Null when the reader decoded no owner, when the stored owner
        /// is not a view (the project, -1) or when it is the element itself. A stored owner id is returned as stored
        /// even when no element of the document has that id, so a caller can tell a dangling link from an absent one.
        /// </summary>
        [JsonIgnore]
        public int? OwnerViewId =>
            SerializedOwnerDbViewId is int id && id > 0 && id != Id ? id : null;

        /// <summary>The plain text of a text note, decoded from the RTF string Revit stores for it; null for every other
        /// element and for a text note whose block was not decoded.</summary>
        [JsonIgnore]
        public string? Text
        {
            get => _drawing?.Text;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).Text = value;
            }
        }

        /// <summary>The position of a text note in the coordinates of its view (feet), [x, y, z]; null when not
        /// decoded.</summary>
        [JsonIgnore]
        public double[]? TextPosition
        {
            get => _drawing?.TextPosition;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).TextPosition = value;
            }
        }

        /// <summary>The font size of the text note in points, when the stored RTF declares one.</summary>
        [JsonIgnore]
        public double? TextFontSizePoints
        {
            get => _drawing?.TextFontSizePoints;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).TextFontSizePoints = value;
            }
        }

        /// <summary>The view scale of a viewport (the denominator), decoded from the viewport record; null when the
        /// reader did not decode it.</summary>
        [JsonIgnore]
        public int? ViewportScale
        {
            get => _drawing?.ViewportScale;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewportScale = value;
            }
        }

        /// <summary>The pixel width of an image symbol, when the reader decoded it.</summary>
        [JsonIgnore]
        public int? ImageWidth
        {
            get => _drawing?.ImageWidth;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ImageWidth = value;
            }
        }

        /// <summary>The pixel height of an image symbol, when the reader decoded it.</summary>
        [JsonIgnore]
        public int? ImageHeight
        {
            get => _drawing?.ImageHeight;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ImageHeight = value;
            }
        }

        /// <summary>The origin of a view's plane (feet), [x, y, z]; null when the reader did not decode it.</summary>
        [JsonIgnore]
        public double[]? ViewOrigin
        {
            get => _drawing?.ViewOrigin;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewOrigin = value;
            }
        }

        /// <summary>The horizontal axis of a view's plane, a unit vector; null when not decoded.</summary>
        [JsonIgnore]
        public double[]? ViewHorizontalDirection
        {
            get => _drawing?.ViewHorizontalDirection;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewHorizontalDirection = value;
            }
        }

        /// <summary>The vertical axis of a view's plane, a unit vector; null when not decoded.</summary>
        [JsonIgnore]
        public double[]? ViewVerticalDirection
        {
            get => _drawing?.ViewVerticalDirection;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewVerticalDirection = value;
            }
        }

        /// <summary>The direction a view looks at, a unit vector; null when not decoded.</summary>
        [JsonIgnore]
        public double[]? ViewDirection
        {
            get => _drawing?.ViewDirection;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewDirection = value;
            }
        }

        /// <summary>For a viewport: the element id of the view it displays; null when the reader did not decode it.</summary>
        [JsonIgnore]
        public int? ViewportViewId
        {
            get => _drawing?.ViewportViewId;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewportViewId = value;
            }
        }

        /// <summary>For a viewport of a file read by its own schema: the view its link names, also where <see cref="ViewportViewId"/> is null
        /// because the placement of the view is not valid.</summary>
        internal int? ViewportViewLink
        {
            get => _drawing?.ViewportViewLink;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewportViewLink = value;
            }
        }

        /// <summary>For a viewport: the offset of the displayed view on the sheet (feet), [x, y, z]; null when not
        /// decoded.</summary>
        [JsonIgnore]
        public double[]? ViewportOffset
        {
            get => _drawing?.ViewportOffset;
            set
            {
                if (value != null || _drawing != null) (_drawing ??= new()).ViewportOffset = value;
            }
        }

        /// <summary>For a viewport: the origin of the view title's extension line on the sheet (feet), [x, y, z];
        /// null when the reader did not decode it.</summary>
        [JsonIgnore]
        public double[]? ViewportLabelOrigin
        {
            get => _view?.ViewportLabelOrigin;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().ViewportLabelOrigin = value;
            }
        }

        /// <summary>For a viewport: the length of the view title's extension line (feet); null when the reader
        /// did not decode it.</summary>
        [JsonIgnore]
        public double? ViewportLabelLength
        {
            get => _view?.ViewportLabelLength;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().ViewportLabelLength = value;
            }
        }

        /// <summary>For a view: the crop frame of its viewer (the crop region Revit prints), in view feet: the
        /// origin and the right/up axes of the view, and the crop rectangle. Null when the reader did not decode
        /// it; <see cref="ViewCropFrame.Active"/> is false when no side is active (Revit prints the whole model)
        /// or the rectangle runs past ±10000 feet.</summary>
        [JsonIgnore]
        public ViewCropFrame? ViewCrop
        {
            get => _view?.ViewCrop;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().ViewCrop = value;
            }
        }

        internal ViewModelBounds? OrthographicModelBounds
        {
            get => _view?.OrthographicModelBounds;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().OrthographicModelBounds = value;
            }
        }
        internal bool HasSavedOrthographicProjection
        {
            get => _view?.HasSavedOrthographicProjection ?? false;
            set
            {
                if (value || _view != null) ViewDataForWrite().HasSavedOrthographicProjection = value;
            }
        }
        internal ViewModelDisplay? OrthographicDisplay
        {
            get => _view?.OrthographicDisplay;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().OrthographicDisplay = value;
            }
        }
        internal ViewModelDisplay? SectionDisplay
        {
            get => _view?.SectionDisplay;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().SectionDisplay = value;
            }
        }
        internal ViewSolarStudy? SolarStudy
        {
            get => _view?.SolarStudy;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().SolarStudy = value;
            }
        }

        internal bool? ViewAnnotationCropActive
        {
            get => _view?.ViewAnnotationCropActive;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().ViewAnnotationCropActive = value;
            }
        }

        // Annotation crop offsets are in paper feet, relative to the model crop.
        internal (double Left, double Right, double Top, double Bottom)? ViewAnnotationCrop
        {
            get => _view?.ViewAnnotationCrop;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().ViewAnnotationCrop = value;
            }
        }

        internal (int ParentId, double[] Head, double[]? Elbow)? SectionCallout
        {
            get => _view?.SectionCallout;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().SectionCallout = value;
            }
        }
        internal (int ParentId, int TargetViewId, ViewCropFrame Boundary, double[] Head, double[]? Elbow)? ReferenceCallout
        {
            get => _view?.ReferenceCallout;
            set
            {
                if (value != null || _view != null) ViewDataForWrite().ReferenceCallout = value;
            }
        }

        internal (double Width, double Scale, bool Mirrored)? DetailInsulation
        {
            get => _detail?.DetailInsulation;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DetailInsulation = value;
            }
        }
        internal Parsing.TfBlockDeserializer.BreakLineProfile? DetailBreak
        {
            get => _detail?.DetailBreak;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DetailBreak = value;
            }
        }
        internal Parsing.TfBlockDeserializer.RegionSketch? FilledRegionSketch
        {
            get => _detail?.FilledRegionSketch;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().FilledRegionSketch = value;
            }
        }
        internal IReadOnlyList<Internal.DetailSymbolFill>? DetailSymbolFills
        {
            get => _detail?.DetailSymbolFills;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DetailSymbolFills = value;
            }
        }
        internal IReadOnlyList<Internal.DetailSymbolCurve>? DetailSymbolLines
        {
            get => _detail?.DetailSymbolLines;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DetailSymbolLines = value;
            }
        }
        /// <summary>Where the detail graphics stand, for an element whose graphics are not placed by
        /// <see cref="Transform"/>.</summary>
        internal InstanceTransform? DetailSymbolPlacement
        {
            get => _detail?.DetailSymbolPlacement;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DetailSymbolPlacement = value;
            }
        }
        internal Internal.AnnotationSymbolDrawing? AnnotationSymbol
        {
            get => _detail?.AnnotationSymbol;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().AnnotationSymbol = value;
            }
        }
        internal Internal.DeviceSymbolPlacement? DeviceSymbol
        {
            get => _detail?.DeviceSymbol;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DeviceSymbol = value;
            }
        }
        internal Internal.PlacedRepeatingDetail? RepeatingDetail
        {
            get => _detail?.RepeatingDetail;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().RepeatingDetail = value;
            }
        }
        internal (int ForegroundId, int BackgroundId, int BackgroundColor, int CategoryId, bool Masking)? FilledRegionStyle
        {
            get => _detail?.FilledRegionStyle;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().FilledRegionStyle = value;
            }
        }
        internal (double X, double Y, double Radius)? DetailCircle
        {
            get => _detail?.DetailCircle;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().DetailCircle = value;
            }
        }
        internal (double Width, double Height)? ImagePaperSize
        {
            get => _detail?.ImagePaperSize;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().ImagePaperSize = value;
            }
        }
        internal int? ImageHolderId
        {
            get => _detail?.ImageHolderId;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().ImageHolderId = value;
            }
        }
        internal (double X, double Y)? RoomLegendOrigin
        {
            get => _detail?.RoomLegendOrigin;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().RoomLegendOrigin = value;
            }
        }
        internal (double Width, double Height)? ColorLegendSwatch
        {
            get => _detail?.ColorLegendSwatch;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().ColorLegendSwatch = value;
            }
        }
        internal (double Width, double Height)? ImageInstanceScale
        {
            get => _detail?.ImageInstanceScale;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().ImageInstanceScale = value;
            }
        }
        internal IReadOnlyList<(double X, double Y)>? SitePropertyCurve
        {
            get => _detail?.SitePropertyCurve;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().SitePropertyCurve = value;
            }
        }
        internal (double X, double Y)? SitePropertyArcCenter
        {
            get => _detail?.SitePropertyArcCenter;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().SitePropertyArcCenter = value;
            }
        }

        /// <summary>Exact BaseRailing.m_baseRailingSymbolId stored by this occurrence.</summary>
        [JsonIgnore]
        internal int? SerializedBaseRailingSymbolId
        {
            get => _stairs?.BaseRailingSymbolId;
            set => StairDataForWrite(value is not null)?.BaseRailingSymbolId = value;
        }

        /// <summary>Own unique InstanceInfo.m_symbolId resolving to a FamilySymbol
        /// with known semantic kind/owner prefix. The original symbol,
        /// separate from the display FamilyTypeId and geometry inference.</summary>
        [JsonIgnore]
        internal int? ValidatedOriginalFamilySymbolId
        {
            get => _sparse?.ValidatedOriginalFamilySymbolId;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().ValidatedOriginalFamilySymbolId = value;
            }
        }

        /// <summary>Hand flip differs from facing flip in the one own FamilyInstance root (a mirrored insert); null when
        /// the root is not unique or the flags are not read.</summary>
        [JsonIgnore]
        internal bool? SerializedFlippedSymbol { get; set; }

        /// <summary>One active own computed-symbol cut with paired InstanceInfo transform;
        /// only a unique, non-inplace family with no nested instances is admitted.</summary>
        [JsonIgnore]
        internal (int SymbolId, int HostId, double[] Transform, FamilyCutLoopData Loop)? OwnSingleFamilyCutout
        {
            get => ((int SymbolId, int HostId, double[] Transform, FamilyCutLoopData Loop)?)_sparse?.OwnSingleFamilyCutout;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().OwnSingleFamilyCutout = value;
            }
        }
        internal (IReadOnlyList<RvtIO.Internal.DoorPlanSymbol> Symbols, double[] Transform)? OwnDoorPlanSymbols
        {
            get => _planGraphics?.OwnDoorPlanSymbols;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().OwnDoorPlanSymbols = value;
            }
        }
        internal (IReadOnlyList<RvtIO.Internal.DoorPlanSymbol> Symbols, double[] Transform)? OwnWindowPlanSymbols
        {
            get => _planGraphics?.OwnWindowPlanSymbols;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().OwnWindowPlanSymbols = value;
            }
        }
        internal RvtIO.Internal.PlanFixtureGraphics? PlacedPlanFixtureGraphics
        {
            get => _planGraphics?.PlacedPlanFixtureGraphics;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().PlacedPlanFixtureGraphics = value;
            }
        }
        internal IReadOnlyList<RvtIO.Internal.StyledModelLine>? MechanicalPlanStrokes
        {
            get => _planGraphics?.MechanicalPlanStrokes;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().MechanicalPlanStrokes = value;
            }
        }
        /// <summary>The one-line drawing of a conduit or cable tray (its location line) or of one of their fittings (the
        /// lines its family shows), in model feet.</summary>
        internal IReadOnlyList<RvtIO.Internal.StyledModelLine>? CarrierStrokes
        {
            get => _planGraphics?.CarrierStrokes;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().CarrierStrokes = value;
            }
        }
        /// <summary>True for a conduit or tray and for a fitting whose family shows none of its body where it shows the
        /// lines; a junction box keeps its body and only adds the lines.</summary>
        internal bool CarrierLinesReplaceBody
        {
            get => _planGraphics?.CarrierLinesReplaceBody ?? false;
            set
            {
                if (value || _planGraphics != null) PlanGraphicsDataForWrite().CarrierLinesReplaceBody = value;
            }
        }
        /// <summary>Saved Hermite nodes: parameter, position in feet, and tangent.</summary>
        internal double[][]? FlexDuctAxisNodes
        {
            get => _planGraphics?.FlexDuctAxisNodes;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().FlexDuctAxisNodes = value;
            }
        }
        internal RvtIO.Internal.CoarseDuctTap? MechanicalPlanTap
        {
            get => _planGraphics?.MechanicalPlanTap;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().MechanicalPlanTap = value;
            }
        }
        internal RvtIO.Internal.CoarsePipeElbow? MechanicalPlanPipeElbow
        {
            get => _planGraphics?.MechanicalPlanPipeElbow;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().MechanicalPlanPipeElbow = value;
            }
        }
        internal RvtIO.Internal.PlacedPipeFitting? PipeFitting
        {
            get => _planGraphics?.PipeFitting;
            set
            {
                if (value != null || _planGraphics != null) PlanGraphicsDataForWrite().PipeFitting = value;
            }
        }

        /// <summary>Own phase-4 cutout instance IDs in source order, not inferred inverse hosts.</summary>
        [JsonIgnore]
        internal IReadOnlyList<int>? OwnWallCutoutInstanceIds
        {
            get => _wall?.OwnWallCutoutInstanceIds;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallCutoutInstanceIds = value;
            }
        }

        [JsonIgnore]
        internal IReadOnlyList<Parsing.TfBlockDeserializer.OwnWallCutoutStep>? OwnWallCutoutSteps
        {
            get => _wall?.OwnWallCutoutSteps;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallCutoutSteps = value;
            }
        }

        [JsonIgnore]
        internal double[][]? OwnWallAxisLine
        {
            get => _wall?.OwnWallAxisLine;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallAxisLine = value;
            }
        }

        /// <summary>The location line of a straight own wall, bounded by its trimmed curve: start and end
        /// point, feet. Null when the side faces of the wall are not both known.</summary>
        [JsonIgnore]
        internal double[][]? OwnWallTrimmedAxis
        {
            get => _wall?.OwnWallTrimmedAxis;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallTrimmedAxis = value;
            }
        }

        [JsonIgnore]
        internal int? OwnWallCrossSection
        {
            get => _wall?.OwnWallCrossSection;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallCrossSection = value;
            }
        }

        /// <summary>Profile helper of the own wall root; null when the root is not readable or not unique.</summary>
        [JsonIgnore]
        internal Parsing.TfBlockDeserializer.OwnWallHelperInput? OwnWallHelper
        {
            get => _wall?.OwnWallHelper;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallHelper = value;
            }
        }

        /// <summary>Exact BaseRailing.m_stairsRailingAttrId stored by this occurrence.</summary>
        [JsonIgnore]
        internal int? SerializedStairsRailingAttrId
        {
            get => _stairs?.RailingAttrId;
            set => StairDataForWrite(value is not null)?.RailingAttrId = value;
        }

        /// <summary>Exact BaseRailingAttr.m_topRailHeight reached through
        /// <see cref="SerializedStairsRailingAttrId"/>, in Revit internal feet.</summary>
        [JsonIgnore]
        internal double? SerializedRailingTopHeightFeet
        {
            get => _stairs?.RailingTopHeightFeet;
            set => StairDataForWrite(value is not null)?.RailingTopHeightFeet = value;
        }

        /// <summary>Exact StairsElement.m_typeId from this occurrence's unique complete
        /// class-3681 root, after resolving one unique class-3742 StairsType target.</summary>
        [JsonIgnore]
        internal int? SerializedStairTypeId
        {
            get => _stairs?.TypeId;
            set => StairDataForWrite(value is not null)?.TypeId = value;
        }

        /// <summary>Exact StairsElement.m_baseLevelId of the same class-3681 root (STAIRS_BASE_LEVEL_PARAM).</summary>
        [JsonIgnore]
        internal int? SerializedStairBaseLevelId
        {
            get => _stairs?.BaseLevelId;
            set => StairDataForWrite(value is not null)?.BaseLevelId = value;
        }

        /// <summary>True only while <see cref="SerializedStairTypeId"/> resolves to the
        /// unique materialized stair type validated by its own exact class-3742 root.</summary>
        [JsonIgnore]
        internal bool SerializedStairTypeLinkIsResolved
        {
            get => _stairs?.TypeLinkIsResolved ?? false;
            set => StairDataForWrite(value)?.TypeLinkIsResolved = value;
        }

        /// <summary>Exact raw Tf class of this materialized StairsType target. Kept after
        /// public TypeId normalization so the exporter can revalidate the raw boundary.</summary>
        [JsonIgnore]
        internal ushort? SerializedStairsTypeClassId
        {
            get => _stairs?.TypeClassId;
            set => StairDataForWrite(value is not null)?.TypeClassId = value;
        }

        /// <summary>Own semantic class from a single validated Element base prefix;
        /// not the first geometry frame or the public normalized TypeId.</summary>
        [JsonIgnore]
        internal ushort? SerializedOwnElementClassId { get; set; }

        /// <summary>True when the element class root was counted once in <c>OwnedElementClassRoots</c> with its class: by the records of the
        /// project's block when every stream is read by its framing, else by the stream walk, after the schema index seeded the roots of a file
        /// with its own class schema. The Length surrogate of a stair run was calibrated on the files where this holds, so only those runs get it.</summary>
        [JsonIgnore]
        internal bool OwnClassRootSeededOnce { get; set; }

        /// <summary>The type parameters of this stair part were filled from the type its stair stores, not read from the part.</summary>
        [JsonIgnore]
        internal bool StairTypeParametersFilled { get; set; }

        /// <summary>ElementHeader.m_categroryId stored in the element's record
        /// (<see cref="Parsing.ElementHeaderCategory"/>; -1 is the null id). Unlike <see cref="CategoryId"/> it is never derived from
        /// other data. Null when the walk accepted no record of this id or its records disagree.</summary>
        [JsonIgnore]
        internal int? NativeHeaderCategoryId
        {
            get => ReadPacked(Present.NativeHeaderCategoryId, ref _nativeHeaderCategoryId);
            set => WritePacked(Present.NativeHeaderCategoryId, ref _nativeHeaderCategoryId, value);
        }

        /// <summary>FamilyInstance.m_structType as stored (StructuralType: 0 non-structural, 1 beam, 2 brace, 3 column, 4 footing, 5 unknown
        /// framing); null when the walk did not read it.</summary>
        [JsonIgnore]
        internal int? NativeStructuralType
        {
            get => _familyPlacement?.NativeStructuralType;
            set
            {
                if (value != null || _familyPlacement != null) (_familyPlacement ??= new()).NativeStructuralType = value;
            }
        }

        /// <summary>ElementHeader.m_designOptionId of a file with 64-bit ids; null when not decoded.</summary>
        [JsonIgnore]
        internal int? NativeHeaderDesignOptionId
        {
            get => ReadPacked(Present.NativeHeaderDesignOptionId, ref _nativeHeaderDesignOptionId);
            set => WritePacked(Present.NativeHeaderDesignOptionId, ref _nativeHeaderDesignOptionId, value);
        }

        /// <summary>PhaseFilterElem.m_phaseStatusPresentation: how a phase filter presents each element status
        /// (Revit's ElementOnPhaseStatus order; 0 = not displayed). Null for another element.</summary>
        [JsonIgnore]
        internal int[]? SerializedPhaseStatusPresentation
        {
            get => _rare?.SerializedPhaseStatusPresentation;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedPhaseStatusPresentation = value;
            }
        }

        /// <summary>DesignOptionSet.m_mainDesignOption of a design option set (class 1080): the primary option; null when not decoded.</summary>
        [JsonIgnore]
        internal int? NativePrimaryDesignOptionId
        {
            get => _rare?.NativePrimaryDesignOptionId;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().NativePrimaryDesignOptionId = value;
            }
        }

        /// <summary>DesignOption.m_DesignOptionSetId of a design option (class 1074); null when not decoded.</summary>
        [JsonIgnore]
        internal int? NativeDesignOptionSetId
        {
            get => _rare?.NativeDesignOptionSetId;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().NativeDesignOptionSetId = value;
            }
        }

        /// <summary>DesignOption.m_strName or DesignOptionSet.m_strName; null when not decoded.</summary>
        [JsonIgnore]
        internal string? NativeDesignOptionName
        {
            get => _rare?.NativeDesignOptionName;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().NativeDesignOptionName = value;
            }
        }

        /// <summary>Whether the root class derives from Symbol, by the class schema of a file with 64-bit ids; null for the other files.</summary>
        [JsonIgnore]
        internal bool? NativeIsSymbol { get; set; }

        /// <summary>Name, in the file's own class schema, of the Element-derived class of this element's root block (Revit 2025 layout;
        /// null for the other layouts, whose root class is <see cref="SerializedOwnElementClassId"/>).</summary>
        [JsonIgnore]
        internal string? NativeRootClassName { get; set; }

        /// <summary>The bars of a reinforcement element (Rebar, RebarInSystem), null for every other element.</summary>
        [JsonIgnore]
        internal Parsing.RebarBars? RebarBars
        {
            get => _structure?.RebarBars;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().RebarBars = value;
            }
        }
        /// <summary>What only a scene reads of a reinforcement element; see <see cref="Parsing.SceneReinforcement"/>.</summary>
        [JsonIgnore]
        internal Parsing.SceneReinforcement? SceneReinforcement
        {
            get => _structure?.SceneReinforcement;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().SceneReinforcement = value;
            }
        }
        /// <summary>The bars a viewer shows: those only a scene reads, else <see cref="RebarBars"/>.</summary>
        [JsonIgnore]
        internal Parsing.RebarBars? ViewerRebarBars => SceneReinforcement?.Bars ?? RebarBars;
        internal Parsing.PlanWire? PlanWire
        {
            get => _detail?.PlanWire;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().PlanWire = value;
            }
        }
        internal Parsing.ElectricalCircuit? ElectricalCircuit
        {
            get => _detail?.ElectricalCircuit;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().ElectricalCircuit = value;
            }
        }
        internal IReadOnlyList<Parsing.MatchlineSegment>? Matchline
        {
            get => _detail?.Matchline;
            set
            {
                if (value != null || _detail != null) DetailDataForWrite().Matchline = value;
            }
        }

        [JsonIgnore]
        internal Parsing.AreaSketchPlane? AreaReinforcementPlane
        {
            get => _structure?.AreaReinforcementPlane;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().AreaReinforcementPlane = value;
            }
        }

        /// <summary>The type and the beams of a beam system (JoistSystem), null for every other element.</summary>
        [JsonIgnore]
        internal Parsing.JoistSystemData? JoistSystem
        {
            get => _structure?.JoistSystem;
            set
            {
                if (value != null || _structure != null) StructureDataForWrite().JoistSystem = value;
            }
        }

        /// <summary>For a file with a <see cref="NativeRootClassName"/>: that class followed by its base classes in the file's schema.</summary>
        [JsonIgnore]
        internal IReadOnlyList<string>? NativeRootClassChain { get; set; }

        /// <summary>Name of the element's own root class in every layout: the schema name for a file of its own class numbering
        /// (<see cref="NativeRootClassName"/>), else the name of <see cref="SerializedOwnElementClassId"/> in the Revit 2022 table;
        /// null when the reader decoded no root class.</summary>
        [JsonIgnore]
        internal string? RootClassName => NativeRootClassName
            ?? (SerializedOwnElementClassId is ushort id ? Parsing.TfClassNames.NameOf(id) : null);

        /// <summary><see cref="RootClassName"/> for the property rules. For a file that numbers its classes itself
        /// (<see cref="NativeRootClassName"/>) the rules run too: their unvalidated cases are guarded where they are decided (the
        /// identity block, the parameter provenance filter).</summary>
        [JsonIgnore]
        internal string? RuleClassName => RootClassName;

        /// <summary><see cref="RootClassIs"/> for the same rules as <see cref="RuleClassName"/>.</summary>
        internal bool RuleClassIs(string className) => RootClassIs(className);

        /// <summary>True when the root class is <paramref name="className"/> or derives from it; false when the class is unknown.</summary>
        internal bool RootClassIs(string className) => NativeRootClassName != null
            ? NativeRootClassChain?.Contains(className) == true
            : SerializedOwnElementClassId is ushort id && Parsing.TfClassNames.IsSubclassOf(Parsing.TfClassNames.NameOf(id) ?? "", className);

        /// <summary>Independent CRC-validated Global/ElemTable owning element id.</summary>
        [JsonIgnore]
        internal int? SerializedOwningElementId
        {
            get => ReadPacked(Present.SerializedOwningElementId, ref _serializedOwningElementId);
            set => WritePacked(Present.SerializedOwningElementId, ref _serializedOwningElementId, value);
        }

        /// <summary>Own helper core, reciprocally owned and equal to the native typed
        /// inverse ownership set. Ordering is not an API naming ordinal.</summary>
        [JsonIgnore]
        internal Internal.StairComponentSource.CoreComponent[]? SerializedStairCore
        {
            get => _stairs?.Core;
            set => StairDataForWrite(value is not null)?.Core = value;
        }
        /// <summary>Levels a multistory stair is repeated on, in stored order.</summary>
        [JsonIgnore]
        internal int[]? SerializedStairCopyLevelIds
        {
            get => _stairs?.CopyLevelIds;
            set => StairDataForWrite(value is not null)?.CopyLevelIds = value;
        }

        /// <summary>A competing root could not be ruled out; keep the stored levels for IFC, but do not repeat scene geometry.</summary>
        [JsonIgnore]
        internal bool StairSceneCopiesUnverified
        {
            get => _stairs?.SceneCopiesUnverified ?? false;
            set => StairDataForWrite(value)?.SceneCopiesUnverified = value;
        }

        /// <summary>Single complete own run graph's native style and cached API path
        /// directions, with independent semantic class and reciprocal ElemRec owner.</summary>
        [JsonIgnore]
        internal Parsing.TfBlockDeserializer.StairRunInput? SerializedStairRunInput
        {
            get => _stairs?.RunInput;
            set => StairDataForWrite(value is not null)?.RunInput = value;
        }

        /// <summary>What a landing's own record stores of its place in its stair.</summary>
        [JsonIgnore]
        internal Parsing.TfBlockDeserializer.StairLandingInput? SerializedStairLandingInput
        {
            get => _stairs?.LandingInput;
            set => StairDataForWrite(value is not null)?.LandingInput = value;
        }

        [JsonIgnore]
        internal StairRunTypeFacts? SerializedStairRunType
        {
            get => _stairs?.RunType;
            set => StairDataForWrite(value is not null)?.RunType = value;
        }

        [JsonIgnore]
        internal StairElementFacts? SerializedStairElement
        {
            get => _stairs?.Element;
            set => StairDataForWrite(value is not null)?.Element = value;
        }

        [JsonIgnore]
        internal StairsTypeFacts? SerializedStairsType
        {
            get => _stairs?.Type;
            set => StairDataForWrite(value is not null)?.Type = value;
        }

        [JsonIgnore]
        internal StairLandingTypeFacts? SerializedStairLandingType
        {
            get => _stairs?.LandingType;
            set => StairDataForWrite(value is not null)?.LandingType = value;
        }

        /// <summary>Native IDS_STAIR instance name from the saved locale's resource,
        /// admitted only for a complete own native stair/type/core. Not the type Name.</summary>
        [JsonIgnore]
        internal string? ValidatedStairOccurrenceName
        {
            get => _stairs?.OccurrenceName;
            set => StairDataForWrite(value is not null)?.OccurrenceName = value;
        }

        /// <summary>Own complete parameter-store scope for native instance naming;
        /// null is unvalidated, an empty list is validated absence. Never public heuristics.</summary>
        [JsonIgnore]
        internal List<Parameter>? SerializedStairNameParameters
        {
            get => _stairs?.NameParameters;
            set => StairDataForWrite(value is not null)?.NameParameters = value;
        }

        /// <summary>Own single class-485 BaseRailing.m_stairsId, separately from
        /// ElemRec ownership, registered lists, and the adjustment start component.</summary>
        [JsonIgnore]
        internal int? SerializedRailingStairHostId
        {
            get => _stairs?.RailingHostId;
            set => StairDataForWrite(value is not null)?.RailingHostId = value;
        }

        /// <summary>Material.m_name from this material's own single MaterialElem root.</summary>
        [JsonIgnore]
        internal string? SerializedMaterialName
        {
            get => _material?.SerializedMaterialName;
            set
            {
                if (value != null || _material != null) MaterialDataForWrite().SerializedMaterialName = value;
            }
        }

        /// <summary>The transparency of the material as the file stores it (a float fraction, 0.975 where the Revit parameter
        /// is the integer percent 97); null when the block did not give it.</summary>
        [JsonIgnore]
        internal double? SerializedMaterialTransparency
        {
            get => _material?.SerializedMaterialTransparency;
            set
            {
                if (value != null || _material != null) MaterialDataForWrite().SerializedMaterialTransparency = value;
            }
        }

        /// <summary>Whether the material uses the appearance asset in place of its stored shading colour.</summary>
        [JsonIgnore]
        internal bool? SerializedMaterialUsesRenderAppearance
        {
            get => _material?.SerializedMaterialUsesRenderAppearance;
            set
            {
                if (value != null || _material != null) MaterialDataForWrite().SerializedMaterialUsesRenderAppearance = value;
            }
        }

        /// <summary>The colour (Revit 0x00BBGGRR) of the material's appearance asset, the one a Realistic view draws; null when the
        /// asset holds no plain colour (a texture, or an asset the file does not store).</summary>
        [JsonIgnore]
        internal int? SerializedMaterialAssetColor
        {
            get => _material?.SerializedMaterialAssetColor;
            set
            {
                if (value != null || _material != null) MaterialDataForWrite().SerializedMaterialAssetColor = value;
            }
        }

        /// <summary>The lowest and highest elevation (feet) at which a Grid is shown in plan views
        /// (the V envelope of its DatumPlane surface).</summary>
        [JsonIgnore]
        internal double[]? SerializedGridLevelInterval
        {
            get => _rare?.SerializedGridLevelInterval;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedGridLevelInterval = value;
            }
        }

        /// <summary>Ordered layers of this CompoundCeilingType's own CompoundStructure,
        /// from its single exact class-646 root.</summary>
        [JsonIgnore]
        internal Internal.RawCompoundStructureLayer[]? SerializedCeilingTypeLayers
        {
            get => _hostType?.SerializedCeilingTypeLayers;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SerializedCeilingTypeLayers = value;
            }
        }

        /// <summary>Own ordered HostObjAttr CompoundStructure layer field records, separate from
        /// legacy public Layers so source cannot change geometry or material contents.</summary>
        [JsonIgnore]
        internal Internal.RawCompoundStructureLayer[]? SerializedHostTypeLayers
        {
            get => _hostType?.SerializedHostTypeLayers;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SerializedHostTypeLayers = value;
            }
        }
        internal (int Exterior, int Interior)? SerializedHostTypeShellLayers
        {
            get => _hostType?.SerializedHostTypeShellLayers;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SerializedHostTypeShellLayers = value;
            }
        }

        /// <summary>SweepHostAttr.m_profileId and Symbol.m_renderStyleId of a gutter, fascia or slab edge type.</summary>
        [JsonIgnore]
        internal (int Profile, int Material)? SerializedSweepType
        {
            get => _hostType?.SerializedSweepType;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SerializedSweepType = value;
            }
        }

        /// <summary>What a wall, floor, roof or ceiling type stores beside its layers, from its single exact root; the coarse fill is
        /// the one a wall's cut is drawn with in a coarse-detail view.</summary>
        [JsonIgnore]
        internal Internal.HostTypeFields? SerializedHostTypeFields
        {
            get => _hostType?.SerializedHostTypeFields;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SerializedHostTypeFields = value;
            }
        }

        /// <summary>Index of the layer of variable thickness a roof or floor type names in its compound structure.</summary>
        [JsonIgnore]
        internal int? SerializedVariableLayerIndex
        {
            get => _hostType?.SerializedVariableLayerIndex;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SerializedVariableLayerIndex = value;
            }
        }

        /// <summary>Own thick CompoundCeilingType's original getter result, in internal feet.
        /// Only the validated null-vertical-structure branch; not a public parameter override.</summary>
        [JsonIgnore]
        internal double? ValidatedCeilingTypeThicknessFeet
        {
            get => _hostType?.ValidatedCeilingTypeThicknessFeet;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().ValidatedCeilingTypeThicknessFeet = value;
            }
        }

        /// <summary>Thickness of an own thick ceiling type for Scene, without unset layer widths.</summary>
        [JsonIgnore]
        internal double? SceneCeilingTypeThicknessFeet
        {
            get => _hostType?.SceneCeilingTypeThicknessFeet;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().SceneCeilingTypeThicknessFeet = value;
            }
        }

        /// <summary>Own basic-wall type getter, bound through the exact occurrence type link.
        /// Separate from legacy Layers and propagated parameters; internal feet.</summary>
        [JsonIgnore]
        internal double? ValidatedWallTypeThicknessFeet
        {
            get => _wall?.ValidatedWallTypeThicknessFeet;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).ValidatedWallTypeThicknessFeet = value;
            }
        }

        /// <summary>The width a basic wall type decodes from its own record, set on the type itself; internal feet.
        /// Kept apart from <see cref="ValidatedWallTypeThicknessFeet"/>, which belongs to the walls of the type.</summary>
        [JsonIgnore]
        internal double? ValidatedBasicWallTypeWidthFeet
        {
            get => _wall?.ValidatedBasicWallTypeWidthFeet;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).ValidatedBasicWallTypeWidthFeet = value;
            }
        }

        // Kept separate until the writer has completed the host/void contract.
        [JsonIgnore]
        internal GeometryData? OwnPrimaryPlanarBody
        {
            get => _wall?.OwnPrimaryPlanarBody;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnPrimaryPlanarBody = value;
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        internal double[]? OwnWallSide0NormalCurrent
        {
            get => _wall?.OwnWallSide0NormalCurrent;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnWallSide0NormalCurrent = value;
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        internal GeometryData? OwnCurrentCutPairBodyCurrent
        {
            get => _wall?.OwnCurrentCutPairBodyCurrent;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).OwnCurrentCutPairBodyCurrent = value;
            }
        }

        /// <summary>VWall.m_isFlipped read from the wall's own native record; null when not decoded.</summary>
        [JsonIgnore]
        internal bool? SerializedWallFlipped
        {
            get => _wall?.SerializedWallFlipped;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedWallFlipped = value;
            }
        }

        /// <summary>GroupMembership.m_groupId of the element: the model group instance it belongs to.</summary>
        [JsonIgnore]
        internal int? SerializedGroupId
        {
            get => ReadPacked(Present.SerializedGroupId, ref _serializedGroupId);
            set => WritePacked(Present.SerializedGroupId, ref _serializedGroupId, value);
        }

        /// <summary>ElectricalFamInstDesignPropertyManager's own numbers, which only electrical equipment keeps.</summary>
        internal sealed record ElectricalPanelFacts(int CircuitNumbering, double ApparentLoad, double DemandLoad,
            double ApparentCurrent, double DemandCurrent);

        [JsonIgnore]
        internal ElectricalPanelFacts? SerializedElectricalPanel
        {
            get => _mep?.SerializedElectricalPanel;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedElectricalPanel = value;
            }
        }

        /// <summary>FamInstDesignPropertyManager.m_idRoom of a family instance: the room it is in.</summary>
        [JsonIgnore]
        internal int? SerializedRoomId
        {
            get => _space?.SerializedRoomId;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedRoomId = value;
            }
        }

        /// <summary>AreaMeasureElem.m_areaElemName and m_areaElemDescription of an area scheme.</summary>
        [JsonIgnore]
        internal (string Name, string Description)? SerializedAreaScheme
        {
            get => ((string Name, string Description)?)_sparse?.SerializedAreaScheme;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().SerializedAreaScheme = value;
            }
        }

        /// <summary>RoomElem.m_bIsLocationless: the room or area is not placed in a plan.</summary>
        [JsonIgnore]
        internal bool? SerializedRoomIsLocationless
        {
            get => _space?.SerializedRoomIsLocationless;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedRoomIsLocationless = value;
            }
        }

        /// <summary>True for the defining (template) instance of a group type and for its members: they are stored
        /// in the file but are not elements of the model.</summary>
        [JsonIgnore]
        internal bool IsGroupTemplate { get; set; }

        /// <summary>The localized "Model Group" family label of a model group instance.</summary>
        [JsonIgnore]
        internal string? SerializedGroupFamilyLabel
        {
            get => _rare?.SerializedGroupFamilyLabel;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedGroupFamilyLabel = value;
            }
        }

        /// <summary>The family label Revit puts before the name of a level ("Level") or a topography surface
        /// ("Surface") in its "Family:Type" names, in the locale of the system family names.</summary>
        [JsonIgnore]
        internal string? SerializedUiFamilyLabel
        {
            get => _rare?.SerializedUiFamilyLabel;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedUiFamilyLabel = value;
            }
        }

        /// <summary>StairsType.m_minTreadWidthOnInsideBoundary in feet (own stairs type root).</summary>
        [JsonIgnore]
        internal double? SerializedStairsTypeMinInsideTreadFeet
        {
            get => _stairs?.MinInsideTreadFeet;
            set => StairDataForWrite(value is not null)?.MinInsideTreadFeet = value;
        }

        /// <summary>StairsRunType's own fields in feet and element ids; the thickness of a tread or riser it has not is 0.</summary>
        internal sealed record StairRunTypeFacts(bool Monolithic, double StructuralDepth, int Material, int Underside,
            int NosingPlacement, int NosingProfile, int TreadProfile, int RiserProfile, int TreadMaterial, int RiserMaterial,
            double TreadThickness, double RiserThickness);

        /// <summary>StairsLandingType's own fields, the thickness in feet.</summary>
        internal sealed record StairLandingTypeFacts(bool Monolithic, double Thickness, int Material, bool SameAsRun);

        /// <summary>The heights and tread depth (feet) and the counts a stair's own record stores.</summary>
        internal sealed record StairElementFacts(double Height, int Risers, double RiserHeight, double TreadDepth, int FirstNumber);

        /// <summary>The components a stair type names: element ids, the style number of each side support and whether it has a
        /// middle one.</summary>
        internal sealed record StairsTypeFacts(int RunType, int LandingType, int CutMarkType, int LeftStyle, int RightStyle,
            int LeftSupportType, int RightSupportType, bool MiddleSupport);

        /// <summary>StairsRunType.m_nosingLength in feet (own stairs run type root).</summary>
        [JsonIgnore]
        internal double? SerializedStairRunTypeNosingFeet
        {
            get => _stairs?.NosingFeet;
            set => StairDataForWrite(value is not null)?.NosingFeet = value;
        }

        /// <summary>Family instance connectors in stored order: Connector.m_nIndex, the stored hvac (2381) or
        /// piping (2382) connector calculation direction and its system type (null when the domains are mixed
        /// or the connector objects do not match the calculations one to one).</summary>
        [JsonIgnore]
        internal IReadOnlyList<(int Index, int Direction, int SystemType)>? SerializedMepConnectors
        {
            get => _mep?.SerializedMepConnectors;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedMepConnectors = value;
            }
        }

        /// <summary>Every connector of the element in stored order: Connector.m_nIndex, the stored flow direction
        /// (SegmentConnectorCalculation.m_eDirection, 0 when none) and Connector.m_arrRefs, the connected
        /// (element id, connector index, connection type) entries. The element's own other connectors are among them.</summary>
        [JsonIgnore]
        internal IReadOnlyList<(int Index, int Direction, IReadOnlyList<(int Id, int Index, int Type)> Refs)>? SerializedConnectorGraph
        {
            get => _mep?.SerializedConnectorGraph;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedConnectorGraph = value;
            }
        }

        /// <summary>The MEP system element each connector of <see cref="SerializedConnectorGraph"/> belongs to, in the
        /// same order (the connector's m_idSystem from the segment calculation of a curve or the hvac/piping
        /// calculation of a family instance; 0 or negative for none).</summary>
        [JsonIgnore]
        internal IReadOnlyList<int>? SerializedConnectorSystems
        {
            get => _mep?.SerializedConnectorSystems;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedConnectorSystems = value;
            }
        }

        /// <summary>The mode of each connector of <see cref="SerializedConnectorGraph"/>, in the same order; null when the walk of
        /// the file does not know the mode (Revit 2022 layout).</summary>
        [JsonIgnore]
        internal IReadOnlyList<int>? SerializedConnectorModes
        {
            get => _mep?.SerializedConnectorModes;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedConnectorModes = value;
            }
        }

        /// <summary>The vertical extent (feet) of a Grid's finite surface: the interval of levels the grid belongs to.
        /// Null for a grid whose surface was not decoded.</summary>
        [JsonIgnore]
        internal (double Min, double Max)? SerializedGridZInterval
        {
            get => SerializedGridLevelInterval is { Length: 2 } interval ? (interval[0], interval[1]) : null;
            set => SerializedGridLevelInterval = value is { } v ? [v.Min, v.Max] : null;
        }

        /// <summary>MEPCurve.m_idSystemType, the system type an MEP curve (duct, flex duct, pipe) stores itself, also when it
        /// belongs to no system (its System Type parameter is then -1); null when the element stores none.</summary>
        [JsonIgnore]
        internal int? SerializedCurveSystemTypeId
        {
            get => _mep?.SerializedCurveSystemTypeId;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedCurveSystemTypeId = value;
            }
        }

        /// <summary>ZoneElement.m_bDefault of an HVAC zone (whether it is the default zone); null for other elements.</summary>
        [JsonIgnore]
        internal bool? SerializedZoneIsDefault
        {
            get => _space?.SerializedZoneIsDefault;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedZoneIsDefault = value;
            }
        }

        /// <summary>RoomElem.m_zoneElementId of a space: the HVAC zone it belongs to; null when it belongs to none.</summary>
        [JsonIgnore]
        internal int? SerializedSpaceZoneId
        {
            get => _space?.SerializedSpaceZoneId;
            set
            {
                if (value != null || _space != null) (_space ??= new()).SerializedSpaceZoneId = value;
            }
        }

        /// <summary>RbsSystem.m_strName and m_typeId of an MEP system element (piping or duct system); null for other elements.</summary>
        [JsonIgnore]
        internal (string Name, int TypeId)? SerializedMepSystem
        {
            get => _mep?.SerializedMepSystem;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedMepSystem = value;
            }
        }

        /// <summary>The base equipment (panel) of an electrical circuit, from its connector manager; null for other elements and for a circuit with none.</summary>
        [JsonIgnore]
        internal int? SerializedCircuitBaseEquipmentId
        {
            get => _mep?.SerializedCircuitBaseEquipmentId;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedCircuitBaseEquipmentId = value;
            }
        }

        /// <summary>Own SymbolInfo type name with the original localized system family,
        /// used for LayerSet metadata and IFC floor/ceiling Type.Name; the name remains
        /// separate from the public Name/FamilyName projection.</summary>
        [JsonIgnore]
        internal string? ValidatedHostTypeLayerSetName
        {
            get => _hostType?.ValidatedHostTypeLayerSetName;
            set
            {
                if (value != null || _hostType != null) HostTypeDataForWrite().ValidatedHostTypeLayerSetName = value;
            }
        }

        /// <summary>Whether the wall's own root carries a top attachment
        /// (JoinToRoofGStep with m_baseOrTop = 1); null when unvalidated.</summary>
        [JsonIgnore]
        internal bool? SerializedWallJoinedToTop
        {
            get => _wall?.SerializedWallJoinedToTop;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedWallJoinedToTop = value;
            }
        }

        /// <summary>Whether the wall's own root carries a base attachment
        /// (JoinToRoofGStep with m_baseOrTop = 0); null when unvalidated.</summary>
        [JsonIgnore]
        internal bool? SerializedWallJoinedToBase
        {
            get => _wall?.SerializedWallJoinedToBase;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedWallJoinedToBase = value;
            }
        }

        /// <summary>The level a wall is up to as the file stores it (m_upToLevelId), kept apart from the top constraint an export
        /// rule may replace with another level. Null when the file stores none.</summary>
        [JsonIgnore]
        internal int? SerializedUpToLevelId
        {
            get => _wall?.SerializedUpToLevelId;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedUpToLevelId = value;
            }
        }

        /// <summary>The level a wall stands on as the file stores it (m_assocLevelId, -1 for none), kept apart from the base
        /// constraint another parameter store may hold. Null when the field was not read.</summary>
        [JsonIgnore]
        internal int? SerializedWallBaseLevelId
        {
            get => _wall?.SerializedWallBaseLevelId;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedWallBaseLevelId = value;
            }
        }

        /// <summary>The wall closes the opening of a door or window that a later phase removes (InfillInfo.m_type).</summary>
        [JsonIgnore]
        internal bool FillsRemovedOpening
        {
            get => _wall?.FillsRemovedOpening == true;
            set
            {
                if (value || _wall != null) (_wall ??= new()).FillsRemovedOpening = value;
            }
        }

        /// <summary>The analytical model switch of a floor; null where the floor has no such cell.</summary>
        [JsonIgnore]
        internal bool? FloorAnalyticalModel
        {
            get => _rare?.FloorAnalyticalModel;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().FloorAnalyticalModel = value;
            }
        }

        /// <summary>The CoverType chosen for each rebar cover parameter of a host with active cover settings.</summary>
        [JsonIgnore]
        internal (int ParamId, int TypeId)[]? RebarCovers
        {
            get => _rare?.RebarCovers;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().RebarCovers = value;
            }
        }

        /// <summary>The distance of a CoverType, in feet.</summary>
        [JsonIgnore]
        internal double? RebarCoverDistance
        {
            get => _rare?.RebarCoverDistance;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().RebarCoverDistance = value;
            }
        }

        /// <summary>PropertySetElement.m_propertySetType as stored: the kind of the asset; null when not read.</summary>
        [JsonIgnore]
        internal int? PropertySetType
        {
            get => _rare?.PropertySetType;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().PropertySetType = value;
            }
        }

        /// <summary>Targets from this wall's verified native top-attachment geometry steps.</summary>
        internal int[]? SerializedWallTopAttachmentTargets
        {
            get => _rare?.SerializedWallTopAttachmentTargets;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedWallTopAttachmentTargets = value;
            }
        }

        /// <summary>The export id of the element: its episode GUID with the last
        /// 32 bits XORed with the original element id (Global/History and Global/ElemTable);
        /// null when either table is not read exactly.</summary>
        [JsonIgnore]
        internal Guid? SerializedExportId
        {
            get => ReadPacked(Present.SerializedExportId, ref _serializedExportId);
            set => WritePacked(Present.SerializedExportId, ref _serializedExportId, value);
        }

        /// <summary>The episode GUID with its last 32 bits XORed with the element's current id (not its original id):
        /// the base the current profile gives a sub-element GUID.</summary>
        [JsonIgnore]
        internal Guid? SerializedHandleExportId
        {
            get => ReadPacked(Present.SerializedHandleExportId, ref _serializedHandleExportId);
            set => WritePacked(Present.SerializedHandleExportId, ref _serializedHandleExportId, value);
        }

        /// <summary>Own wall/floor/ceiling type link, validated against one unique
        /// materialized type's exact root and category. Never a public type guess.</summary>
        [JsonIgnore]
        internal int? SerializedSystemTypeId
        {
            get => _typeReferences?.SerializedSystemTypeId;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).SerializedSystemTypeId = value;
            }
        }

        /// <summary>Exact own native root class of that wall/floor/ceiling type.
        /// Kept independently of localization and the public TypeId normalization.</summary>
        [JsonIgnore]
        internal ushort? SerializedSystemTypeClassId
        {
            get => _typeReferences?.SerializedSystemTypeClassId;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).SerializedSystemTypeClassId = value;
            }
        }

        /// <summary>Control joins of the wall's own driver: per end (0 start, 1 end) the joined
        /// element and its joined end; null when the wall block is not read exactly.</summary>
        [JsonIgnore]
        internal IReadOnlyList<Parsing.TfBlockDeserializer.WallEndJoin>? SerializedWallEndJoins
        {
            get => _wall?.SerializedWallEndJoins;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedWallEndJoins = value;
            }
        }

        /// <summary>Exact StairsElement.m_actualNumberOfRisers occurrence value.</summary>
        [JsonIgnore]
        internal int? SerializedActualNumberOfRisers
        {
            get => _stairs?.ActualNumberOfRisers;
            set => StairDataForWrite(value is not null)?.ActualNumberOfRisers = value;
        }

        /// <summary>Exact StairsElement.m_actualRiserHeight in Revit internal feet.</summary>
        [JsonIgnore]
        internal double? SerializedActualRiserHeightFeet
        {
            get => _stairs?.ActualRiserHeightFeet;
            set => StairDataForWrite(value is not null)?.ActualRiserHeightFeet = value;
        }

        /// <summary>Exact StairsElement.m_actualTreadDepth in Revit internal feet.</summary>
        [JsonIgnore]
        internal double? SerializedActualTreadDepthFeet
        {
            get => _stairs?.ActualTreadDepthFeet;
            set => StairDataForWrite(value is not null)?.ActualTreadDepthFeet = value;
        }

        /// <summary>Exact WallType.m_function serialized by this element's own
        /// NewCurtainWallType root block (0=Interior, 1=Exterior, ...).</summary>
        [JsonIgnore]
        internal int? SerializedCurtainWallFunction
        {
            get => _wall?.SerializedCurtainWallFunction;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedCurtainWallFunction = value;
            }
        }

        /// <summary>FUNCTION_PARAM stored by this FamilySymbol's own FamilyParams prefix (the first
        /// matching NamedParam, its separate integer member), accepted only for a unique root block
        /// and a value from 0 to 5. A symbol without such a record has no value here, which is not
        /// validation that the parameter is absent.</summary>
        [JsonIgnore]
        internal int? SerializedFamilySymbolFunction
        {
            get => _familySymbol?.SerializedFamilySymbolFunction;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().SerializedFamilySymbolFunction = value;
            }
        }

        /// <summary>Ids of the built-in parameters the element stores in its own parameter value sets
        /// (double, integer, text and element id containers) and as negative NamedParams. Exactly
        /// these parameters of an element are listed, so a stored parameter with an empty text value is
        /// still "held" for a property that reads it by name.</summary>
        [JsonIgnore]
        internal IReadOnlyCollection<int>? NativeStoredParameterIds { get; set; }

        /// <summary>Ids of the parameters stored in the element's four root parameter stores (double, integer,
        /// string, element id value sets); null when the element's native record was not decoded.
        /// <see cref="NativeParameterStoresComplete"/> tells whether every store of the record was read.</summary>
        internal IReadOnlyCollection<int>? NativeParameterStoreIds { get; set; }

        internal bool NativeParameterStoresComplete { get; set; }

        /// <summary>Element.m_cellList of the decoded record: 0 when the element has no cell list, otherwise the class
        /// tag of the owned CellList object (or -1 for a plain handle); null when the record was not decoded.</summary>
        internal int? NativeCellListTag
        {
            get => ReadPacked(Present.NativeCellListTag, ref _nativeCellListTag);
            set => WritePacked(Present.NativeCellListTag, ref _nativeCellListTag, value);
        }

        /// <summary>Class tags of the cells held by <see cref="NativeCellListTag"/>'s CellList; null when the deferred
        /// walk of the record did not reach the CellList object.</summary>
        internal int[]? NativeCellClasses { get; set; }

        /// <summary>The deferred walk of the record consumed every queued object: <see cref="NativeCellClasses"/> and
        /// <see cref="NativeNamedParameters"/> are complete.</summary>
        internal bool NativeTailWalkComplete { get; set; }

        /// <summary>Negative (built-in) ids of the NamedParams the record's FamilyParams hold, with their instance flag.</summary>
        internal (int Id, bool Instance)[]? NativeNamedParameters
        {
            get => _sparse?.NativeNamedParameters;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().NativeNamedParameters = value;
            }
        }

        /// <summary>Values of the schema fields the parameter-list rules read (<see cref="RvtIO.Parsing.TfBlockDeserializer.ListFactFieldKeys"/>),
        /// keyed Declaring:Name; a field the record did not hold is absent.</summary>
        internal NativeListFieldValues? NativeListFields
        {
            get => _nativeListFields is { } stored ? NativeListFieldValues.FromStored(stored) : null;
            set => _nativeListFields = value?.Stored;
        }

        private long[]? _nativeListFields;

        /// <summary>For a part maker, the elements of this document it divides into parts (PartMaker.m_dividedElementIds);
        /// null for other elements.</summary>
        internal int[]? PartDividedElementIds
        {
            get => _rare?.PartDividedElementIds;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().PartDividedElementIds = value;
            }
        }

        /// <summary>Values of the schema fields the room of a family instance is found from
        /// (<see cref="RvtIO.Parsing.TfBlockDeserializer.RoomRuleFieldKeys"/>), keyed Declaring:Name; a field the record did not hold is
        /// absent.</summary>
        internal Dictionary<string, double>? NativeRoomFields
        {
            get => _space?.NativeRoomFields;
            set
            {
                if (value != null || _space != null) (_space ??= new()).NativeRoomFields = value;
            }
        }

        /// <summary>Tf class tag of the element's record (the class the record is an instance of, by its schema name); null when the
        /// record was not walked.</summary>
        internal int? NativeRecordClass
        {
            get => ReadPacked(Present.NativeRecordClass, ref _nativeRecordClass);
            set => WritePacked(Present.NativeRecordClass, ref _nativeRecordClass, value);
        }

        /// <summary>A duct or piping system type (RbsSystemType, class 3190).</summary>
        [JsonIgnore]
        internal bool IsSystemType => NativeRecordClass is { } recordClass
            && Parsing.TfBlockDeserializer.IsSubclassOf(recordClass, 3190);

        /// <summary>The record of the element was read by the schema the file stores, not by the layout of Revit 2022.</summary>
        [JsonIgnore]
        internal bool ReadByOwnSchema { get; set; }

        /// <summary>The references of the element lie behind the six doubles of an outline.</summary>
        [JsonIgnore]
        internal bool ReferencesBehindDoubles { get; set; }

        /// <summary>A graphic style (class 2050), a category element (632), a system type, or a line or a sketch of a file read by its own schema:
        /// none of them has a type, so none is guessed for it.</summary>
        [JsonIgnore]
        internal bool HasNoType => NativeRecordClass is 2050 or 632 || IsSystemType
            || ReadByOwnSchema && NativeRecordClass is int recordClass && Internal.ParsingState.IsLineOrSketch(recordClass);

        /// <summary>The vertical extent of a Grid's datum plane in feet, [lowest, highest]: the V interval of
        /// <c>DatumPlane.m_pSurface</c> placed at its origin. The grid is put on the levels inside it.
        /// Null for other elements and planes that are not vertical.</summary>
        [JsonIgnore]
        internal double[]? GridElevationRangeFeet { get => SerializedGridLevelInterval; set => SerializedGridLevelInterval = value; }

        /// <summary>Own unique NewCurtainWallType SymbolInfo name, not a mark or an
        /// occurrence-name fallback. Kept separate from public identity/name fields.</summary>
        [JsonIgnore]
        internal string? SerializedCurtainWallTypeName
        {
            get => _wall?.SerializedCurtainWallTypeName;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedCurtainWallTypeName = value;
            }
        }

        /// <summary>Own unique BasicWallType SymbolInfo name, independent of public name fallbacks.</summary>
        [JsonIgnore]
        internal string? SerializedBasicWallTypeName
        {
            get => _wall?.SerializedBasicWallTypeName;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedBasicWallTypeName = value;
            }
        }

        /// <summary>Own unique StackedWallType root. Such a type's placed parent wall is
        /// a container, not a separate IFC wall product; its component walls remain sources.</summary>
        [JsonIgnore]
        internal bool IsSerializedStackedWallType
        {
            get => _wall?.IsSerializedStackedWallType ?? false;
            set
            {
                if (value || _wall != null) (_wall ??= new()).IsSerializedStackedWallType = value;
            }
        }

        /// <summary>Element name (first useful string found near this element in the binary stream).</summary>
        public string? Name { get; set; }

        /// <summary>Exact floor Reference source reached through the instance's own
        /// serialized m_floorAttributesId. An explicit instance/type Reference has priority;
        /// otherwise the fallback is admitted only from one unique type-owned 0xFFFF077B
        /// block. This is isolated from <see cref="Name"/>: it may override only floor/slab-
        /// opening Reference properties, never IFC identity fields.</summary>
        [JsonIgnore]
        internal string? ValidatedFloorTypeReferenceName
        {
            get => _typeReferences?.ValidatedFloorTypeReferenceName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedFloorTypeReferenceName = value;
            }
        }

        /// <summary>The own name of the floor type (its unique HostObjAttr root, validated), set when no Reference parameter
        /// decides the floor Reference. The current IFC profile prefers it to <see cref="ValidatedFloorTypeReferenceName"/>, which
        /// ends in a text parameter of a type that carries some.</summary>
        [JsonIgnore]
        internal string? ValidatedFloorOwnTypeName
        {
            get => _typeReferences?.ValidatedFloorOwnTypeName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedFloorOwnTypeName = value;
            }
        }

        /// <summary>True when <see cref="ValidatedFloorTypeReferenceName"/> came from an
        /// explicit instance/type Reference parameter rather than the terminal type name.
        /// Such a value can create the main product Pset even when the parsed element name
        /// is missing.</summary>
        [JsonIgnore]
        internal bool ValidatedFloorTypeReferenceIsExplicit
        {
            get => _typeReferences?.ValidatedFloorTypeReferenceIsExplicit ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedFloorTypeReferenceIsExplicit = value;
            }
        }

        /// <summary>An exact floor/type relationship was validated, but a higher-priority
        /// Reference parameter could not be reproduced deterministically. Lower-priority
        /// name source must not leak past that parameter.</summary>
        [JsonIgnore]
        internal bool ValidatedFloorTypeReferenceIsBlocked
        {
            get => _typeReferences?.ValidatedFloorTypeReferenceIsBlocked ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedFloorTypeReferenceIsBlocked = value;
            }
        }

        /// <summary>Exact Ceiling.m_ceilingAttributesId carried from this occurrence's
        /// own class-642 root block after owner, class, uniqueness and category validation.
        /// It is isolated from the public type graph and must never rewrite
        /// <see cref="TypeId"/> or type-related parameters.</summary>
        [JsonIgnore]
        internal int? SerializedCeilingTypeId
        {
            get => _typeReferences?.SerializedCeilingTypeId;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).SerializedCeilingTypeId = value;
            }
        }

        /// <summary>Exact ceiling QTO Reference source reached through
        /// <see cref="SerializedCeilingTypeId"/>. It is isolated from product identity,
        /// public names, the structural type graph and material resolution.</summary>
        [JsonIgnore]
        internal string? ValidatedCeilingTypeReferenceName
        {
            get => _typeReferences?.ValidatedCeilingTypeReferenceName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedCeilingTypeReferenceName = value;
            }
        }

        /// <summary>True when the validated ceiling Reference came from an explicit
        /// instance/serialized-type parameter rather than terminal type-name source.</summary>
        [JsonIgnore]
        internal bool ValidatedCeilingTypeReferenceIsExplicit
        {
            get => _typeReferences?.ValidatedCeilingTypeReferenceIsExplicit ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedCeilingTypeReferenceIsExplicit = value;
            }
        }

        /// <summary>The exact ceiling relationship was validated, but a higher-priority
        /// Reference parameter could not be reproduced deterministically.</summary>
        [JsonIgnore]
        internal bool ValidatedCeilingTypeReferenceIsBlocked
        {
            get => _typeReferences?.ValidatedCeilingTypeReferenceIsBlocked ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedCeilingTypeReferenceIsBlocked = value;
            }
        }

        /// <summary>Exact window Reference source reached through the instance's own
        /// directly-decoded FamilyInstance.m_masterSymbolId (never the general TypeId/
        /// FamilyTypeId fan-out, which can be canonicalized from this same field but can
        /// also be inherited from an earlier, unreliable heuristic). The terminal name comes
        /// from the resolved symbol's ElementNameTable entry - the name-holder record
        /// of the name table scanner for FamilySymbol ids. Isolated
        /// from <see cref="Name"/>: it may override only Pset_QuantityTakeOff/Pset_WindowCommon
        /// Reference, never IFC identity fields.</summary>
        [JsonIgnore]
        internal string? ValidatedWindowTypeReferenceName
        {
            get => _typeReferences?.ValidatedWindowTypeReferenceName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedWindowTypeReferenceName = value;
            }
        }

        /// <summary>True when <see cref="ValidatedWindowTypeReferenceName"/> came from an
        /// explicit instance/type Reference parameter rather than the resolved symbol's
        /// name-table terminal name.</summary>
        [JsonIgnore]
        internal bool ValidatedWindowTypeReferenceIsExplicit
        {
            get => _typeReferences?.ValidatedWindowTypeReferenceIsExplicit ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedWindowTypeReferenceIsExplicit = value;
            }
        }

        /// <summary>An exact window/symbol relationship was validated, but a higher-priority
        /// Reference parameter could not be reproduced deterministically. Lower-priority
        /// name-table source must not leak past that parameter.</summary>
        [JsonIgnore]
        internal bool ValidatedWindowTypeReferenceIsBlocked
        {
            get => _typeReferences?.ValidatedWindowTypeReferenceIsBlocked ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedWindowTypeReferenceIsBlocked = value;
            }
        }

        /// <summary>Exact IfcBuildingElementProxy Reference source, same mechanism and
        /// precedence as <see cref="ValidatedWindowTypeReferenceName"/> - the instance's own
        /// directly-decoded FamilyInstance.m_masterSymbolId, resolved through
        /// ElementNameTable, never the general TypeId/FamilyTypeId fan-out (that fan-out
        /// runs before ApplyNativeParams canonicalizes TypeId from this same field).
        /// Unlike Window, the proxy population spans
        /// many BuiltInCategory ids (generic model, specialty/mechanical/electrical equipment,
        /// planting, mass, ...), so the gate here is a category set, not a single constant.
        /// Isolated from <see cref="Name"/>: it may override only Pset_QuantityTakeOff/
        /// Pset_BuildingElementProxyCommon Reference, never IFC identity fields.</summary>
        [JsonIgnore]
        internal string? ValidatedProxyTypeReferenceName
        {
            get => _typeReferences?.ValidatedProxyTypeReferenceName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedProxyTypeReferenceName = value;
            }
        }

        /// <summary>True when <see cref="ValidatedProxyTypeReferenceName"/> came from an
        /// explicit instance/type Reference parameter rather than the resolved symbol's
        /// name-table terminal name.</summary>
        [JsonIgnore]
        internal bool ValidatedProxyTypeReferenceIsExplicit
        {
            get => _typeReferences?.ValidatedProxyTypeReferenceIsExplicit ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedProxyTypeReferenceIsExplicit = value;
            }
        }

        /// <summary>An exact proxy/symbol relationship was validated, but a higher-priority
        /// Reference parameter could not be reproduced deterministically. Lower-priority
        /// name-table source must not leak past that parameter.</summary>
        [JsonIgnore]
        internal bool ValidatedProxyTypeReferenceIsBlocked
        {
            get => _typeReferences?.ValidatedProxyTypeReferenceIsBlocked ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedProxyTypeReferenceIsBlocked = value;
            }
        }

        /// <summary>Own FamilyInstance -> FamilySymbol -> SymbolInfo validation, confined to
        /// distribution-flow QTO/Common Reference. Never changes product/type identity.</summary>
        [JsonIgnore]
        internal string? ValidatedDistributionTypeReferenceName
        {
            get => _typeReferences?.ValidatedDistributionTypeReferenceName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedDistributionTypeReferenceName = value;
            }
        }
        [JsonIgnore]
        internal bool ValidatedDistributionTypeReferenceIsExplicit
        {
            get => _typeReferences?.ValidatedDistributionTypeReferenceIsExplicit ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedDistributionTypeReferenceIsExplicit = value;
            }
        }
        [JsonIgnore]
        internal bool ValidatedDistributionTypeReferenceIsBlocked
        {
            get => _typeReferences?.ValidatedDistributionTypeReferenceIsBlocked ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedDistributionTypeReferenceIsBlocked = value;
            }
        }

        /// <summary>Own RoofAttributes/StairsRailingAttr name for QTO Reference only.</summary>
        [JsonIgnore]
        internal string? ValidatedRoofOrRailingTypeReferenceName
        {
            get => _typeReferences?.ValidatedRoofOrRailingTypeReferenceName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedRoofOrRailingTypeReferenceName = value;
            }
        }
        [JsonIgnore]
        internal bool ValidatedRoofOrRailingTypeReferenceIsExplicit
        {
            get => _typeReferences?.ValidatedRoofOrRailingTypeReferenceIsExplicit ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedRoofOrRailingTypeReferenceIsExplicit = value;
            }
        }
        [JsonIgnore]
        internal bool ValidatedRoofOrRailingTypeReferenceIsBlocked
        {
            get => _typeReferences?.ValidatedRoofOrRailingTypeReferenceIsBlocked ?? false;
            set
            {
                if (value || _typeReferences != null) (_typeReferences ??= new()).ValidatedRoofOrRailingTypeReferenceIsBlocked = value;
            }
        }

        /// <summary>Localized system family name of THIS type element (Revit's own resource
        /// string for its exact root class). Set only on type elements; occurrences read it
        /// through their type link. Never derived from names or marks.</summary>
        [JsonIgnore]
        internal string? ValidatedSystemFamilyName
        {
            get => _typeReferences?.ValidatedSystemFamilyName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedSystemFamilyName = value;
            }
        }

        /// <summary>THIS stair component type's own SymbolInfo name, independent of
        /// the public Name/TypeId propagation. Never a borrowed level or occurrence name.</summary>
        [JsonIgnore]
        internal string? ValidatedStairComponentTypeName
        {
            get => _stairs?.ComponentTypeName;
            set => StairDataForWrite(value is not null)?.ComponentTypeName = value;
        }

        /// <summary>THIS CorniceAttr type's own SymbolInfo name. Never a borrowed
        /// public Name; used only with its original system family for IFC type naming.</summary>
        [JsonIgnore]
        internal string? ValidatedCorniceTypeName
        {
            get => _typeReferences?.ValidatedCorniceTypeName;
            set
            {
                if (value != null || _typeReferences != null) (_typeReferences ??= new()).ValidatedCorniceTypeName = value;
            }
        }

        /// <summary>THIS circular duct type's own SymbolInfo name, independent of
        /// general Name propagation; used only for IFC type-object naming.</summary>
        [JsonIgnore]
        internal string? ValidatedDuctTypeName
        {
            get => _mep?.ValidatedDuctTypeName;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).ValidatedDuctTypeName = value;
            }
        }

        /// <summary>THIS pipe, flex pipe, pipe insulation or cable tray type's own SymbolInfo name; the name table can hold a
        /// different string for these types.</summary>
        [JsonIgnore]
        internal string? ValidatedMepTypeName
        {
            get => _mep?.ValidatedMepTypeName;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).ValidatedMepTypeName = value;
            }
        }

        /// <summary>Localized system family name of THIS pipe, flex pipe, pipe insulation or cable tray type. Kept apart
        /// from <see cref="ValidatedSystemFamilyName"/>: only the current profile naming reads it (the legacy profile has no such
        /// products).</summary>
        [JsonIgnore]
        internal string? ValidatedMepFamilyName
        {
            get => _mep?.ValidatedMepFamilyName;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).ValidatedMepFamilyName = value;
            }
        }

        /// <summary>The type of THIS MEP curve occurrence (pipe, flex pipe, pipe insulation, duct, cable tray) read
        /// from its own RbsCurve.m_idType and checked against the type's exact root class. The general
        /// FamilyTypeId can name another element's symbol for these occurrences.</summary>
        [JsonIgnore]
        internal int? SerializedMepCurveTypeId
        {
            get => _mep?.SerializedMepCurveTypeId;
            set
            {
                if (value != null || _mep != null) (_mep ??= new()).SerializedMepCurveTypeId = value;
            }
        }

        /// <summary>Exact FamilyInstance.m_masterSymbolId decoded for THIS occurrence
        /// (schema field presence, not an identity/name value). Set only when the native
        /// parameter store actually carries the field (see ApplyNativeParams). Used to gate
        /// IfcRailingType emission: only component-family railings have an own m_masterSymbolId
        /// and are typed; system-family railings have no such field and are never typed.
        /// This is a schema-presence fact, not ElementId/Tag/family/type-name branching - the same kind
        /// of signal <see cref="ValidatedProxyTypeReferenceName"/> already reads directly from
        /// NativeParams.Fields["m_masterSymbolId"].</summary>
        [JsonIgnore]
        internal int? NativeMasterSymbolId
        {
            get => ReadPacked(Present.NativeMasterSymbolId, ref _nativeMasterSymbolId);
            set => WritePacked(Present.NativeMasterSymbolId, ref _nativeMasterSymbolId, value);
        }

        /// <summary>The element's type id came from the field its root class keeps it in
        /// (<see cref="RvtIO.Parsing.NativeTypePointers"/>), so type guesses must not replace it.</summary>
        internal bool TypeFromNativePointer { get; set; }

        /// <summary>The id of the graphic style or the category element that a guess of this element's type named (0: none did).
        /// Neither is a type: the element has none through that guess, and no other guess puts a type in its place.</summary>
        internal int TypeGuessOnNoType
        {
            get => _sparse?.TypeGuessOnNoType ?? 0;
            set
            {
                if (value != 0 || _sparse != null) SparseDataForWrite().TypeGuessOnNoType = value;
            }
        }

        /// <summary>The id of the graphic style or the category element that the guess of <see cref="TypeId"/> named (0: none did),
        /// which leaves the element without a type id.</summary>
        internal int TypeIdOnNoType
        {
            get => _sparse?.TypeIdOnNoType ?? 0;
            set
            {
                if (value != 0 || _sparse != null) SparseDataForWrite().TypeIdOnNoType = value;
            }
        }

        /// <summary>Set when the reader replaced or took back a guessed category of this element at the end of the read: what it
        /// had before. What decides a type or a name later still goes by it, so that only the category changes, no type and
        /// no name.</summary>
        internal ReplacedCategory? Replaced
        {
            get => _sparse?.Replaced;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().Replaced = value;
            }
        }

        /// <summary>In a file read by its own schema: the stored name of a view, or of the view a viewer belongs to or a drawing shows. Null
        /// where the file stores none.</summary>
        [JsonIgnore]
        internal string? StoredViewName
        {
            get => _sparse?.StoredViewName;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().StoredViewName = value;
            }
        }

        /// <summary>In a file read by its own schema: a view, or a viewer or a drawing whose view the file stores. Its name is
        /// <see cref="StoredViewName"/> or none.</summary>
        [JsonIgnore]
        internal bool StandsForAView
        {
            get => _sparse?.StandsForAView == true;
            set
            {
                if (value || _sparse != null) SparseDataForWrite().StandsForAView = value;
            }
        }

        /// <summary>A view type or a class derived from it (that of an area plan).</summary>
        internal bool IsViewType => NativeRootClassName == "DBViewType" || NativeRootClassChain?.Contains("DBViewType") == true;

        /// <summary>A viewport or an element of a class derived from it.</summary>
        internal bool IsViewport => NativeRootClassName == "Viewport" || NativeRootClassChain?.Contains("Viewport") == true;

        /// <summary>The category the passes that guess types and names compare, see <see cref="Replaced"/>.</summary>
        internal int? GuessCategoryId => Replaced is { } before ? before.Id : CategoryId;

        /// <summary>The category an element had before the reader replaced it. <paramref name="OfFamily"/> marks a family, whose
        /// ELEM_CATEGORY_PARAM is its header category, not its category.</summary>
        internal sealed record ReplacedCategory(int? Id, string? Name, bool OfFamily);

        /// <summary>The element's record stores a name of its own: a type, a font element or a view. A type link on such a record is a
        /// guess, so it gives the element no name. Also set for an element whose type link is that of its owner.</summary>
        internal bool StoresOwnName { get; set; }

        /// <summary>Closed-shell quantities of the solids at the Coarse, Medium and Fine detail levels (index 0, 1, 2); null at a level whose
        /// solids are not all closed shells of plane faces. See <c>ElementBuilder.ApplyInstanceQuantities</c>.</summary>
        [JsonIgnore]
        internal IReadOnlyList<Parsing.SolidQuantities.Shell?> LevelShells
        {
            get => _parts?.LevelShells ?? EmptyLevelShells;
            set { if (value != EmptyLevelShells || _parts != null) PartsForWrite().LevelShells = value; }
        }

        private static readonly IReadOnlyList<Parsing.SolidQuantities.Shell?> EmptyLevelShells = [null, null, null];

        /// <summary>Number of solids at Coarse, Medium and Fine.</summary>
        [JsonIgnore]
        internal IReadOnlyList<int> LevelSolidCounts
        {
            get => _parts?.LevelSolidCounts ?? EmptyLevelSolidCounts;
            set { if (value != EmptyLevelSolidCounts || _parts != null) PartsForWrite().LevelSolidCounts = value; }
        }

        private static readonly IReadOnlyList<int> EmptyLevelSolidCounts = [0, 0, 0];

        /// <summary>Revit BuiltInCategory ID (e.g. -2000011 = OST_Walls).</summary>
        public int? CategoryId
        {
            get => ReadPacked(Present.CategoryId, ref _categoryId);
            set => WritePacked(Present.CategoryId, ref _categoryId, value);
        }

        /// <summary>BuiltInCategory name (e.g. "OST_Walls").</summary>
        public string? Category { get; set; }

        private List<Parameter>? _parameters = new();
        private IReadOnlyList<Parameter>? _storedParameters;

        /// <summary>The parameters of the element.</summary>
        public List<Parameter> Parameters
        {
            get
            {
                if (_parameters == null && _storedParameters != null)
                    // The archived list is no ICollection, so ToList would grow the list one parameter at a time.
                    _parameters = _storedParameters is IArchivedParameters archived
                        ? archived.CopyToList() : _storedParameters.ToList();
                return _parameters!;
            }
            set
            {
                _parameters = value;
                _storedParameters = null;
            }
        }

        internal IReadOnlyList<Parameter> ReadParameters => _parameters ?? _storedParameters!;

        internal void RemovePresentPositiveParameterIds(HashSet<int> ids)
        {
            if (_parameters == null && _storedParameters is IArchivedParameters archived)
                archived.RemovePresentPositiveParameterIds(ids);
            else
                foreach (var parameter in ReadParameters)
                    if (parameter.Id > 0 && ids.Remove(parameter.Id) && ids.Count == 0) break;
        }

        internal int FamilyNameReferenceId
        {
            get
            {
                if (_parameters == null && _storedParameters is IArchivedParameters archived)
                    return archived.FamilyNameReferenceId;
                foreach (var parameter in ReadParameters)
                    if (parameter.Id == (int)BuiltIns.BuiltInParameter.ELEM_FAMILY_PARAM)
                        return parameter.Value is int id && id > 0 ? id : 0;
                return 0;
            }
        }

        // A record struct, so the lists that archive equal facts can share them. The elevation is kept as its bits: 0.0 and -0.0 are
        // different facts.
        internal record struct ParameterNameFacts
        {
            private long elevationBits;
            private int productTypeId;
            private bool hasElevation;
            internal bool HasCategoryByName { get; private set; }
            internal bool HasEmptyTypeParameter { get; private set; }
            // Zero means no reference. Multiple distinct IDs require the complete list, including duplicate built-ins.
            internal readonly int? SingleProductTypeId => productTypeId < 0 ? null : productTypeId;
            internal bool HasElevationParameter { get; private set; }
            internal bool IsStoredLevel { get; private set; }
            internal bool HasUnnamedDefinition { get; private set; }
            internal readonly double? FirstElevation => hasElevation ? BitConverter.Int64BitsToDouble(elevationBits) : null;

            internal bool Observe(Parameter parameter)
            {
                if (parameter.Id == -1012107 && parameter.Value is (int)BuiltIns.BuiltInCategory.OST_Levels)
                    IsStoredLevel = true;
                if (parameter.Id == (int)BuiltIns.BuiltInParameter.LEVEL_ELEV && !HasElevationParameter)
                {
                    HasElevationParameter = true;
                    if (parameter.Value is double value)
                    {
                        elevationBits = BitConverter.DoubleToInt64Bits(value);
                        hasElevation = true;
                    }
                }
                int typeId = ProductRules.ProductTypeId(parameter);
                if (typeId > 0 && productTypeId != typeId)
                    productTypeId = productTypeId == 0 ? typeId : -1;

                // Document synthesis looks up the exact definition name, independently of the numeric ID.
                string? name = parameter.DefinitionName;
                if (name == "ELEM_CATEGORY_PARAM") HasCategoryByName = true;
                if (name is "SYMBOL_ID_PARAM" or "ELEM_FAMILY_PARAM" && !parameter.HasValue)
                    HasEmptyTypeParameter = true;
                if (parameter.Id <= 0 || !string.IsNullOrEmpty(name)) return false;
                HasUnnamedDefinition = true;
                return true;
            }
        }

        internal ParameterNameFacts? ArchivedParameterNameFacts =>
            _parameters == null && _storedParameters is IArchivedParameters archived ? archived.NameFacts : null;

        internal enum ProductParameter
        {
            PhaseCreated = (int)BuiltIns.BuiltInParameter.PHASE_CREATED,
            ExportToIfc = (int)BuiltIns.BuiltInParameter.IFC_EXPORT_ELEMENT,
            ExportTypeToIfc = (int)BuiltIns.BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE,
        }

        // Compare nullable integers directly in archive keys to avoid interpreted comparer calls in browser AOT.
        internal readonly record struct ProductParameterValues(int? PhaseCreated, int? ExportToIfc, int? ExportTypeToIfc)
        {
            public bool Equals(ProductParameterValues other) => PhaseCreated == other.PhaseCreated
                && ExportToIfc == other.ExportToIfc && ExportTypeToIfc == other.ExportTypeToIfc;

            public override int GetHashCode() => HashCode.Combine(
                PhaseCreated.HasValue, PhaseCreated.GetValueOrDefault(),
                ExportToIfc.HasValue, ExportToIfc.GetValueOrDefault(),
                ExportTypeToIfc.HasValue, ExportTypeToIfc.GetValueOrDefault());
        }

        internal int? FirstProductParameterInteger(ProductParameter parameter)
        {
            if (_parameters == null && _storedParameters is IArchivedParameters archived)
            {
                var values = archived.ProductParameters;
                return parameter switch
                {
                    ProductParameter.PhaseCreated => values.PhaseCreated,
                    ProductParameter.ExportToIfc => values.ExportToIfc,
                    ProductParameter.ExportTypeToIfc => values.ExportTypeToIfc,
                    _ => throw new ArgumentOutOfRangeException(nameof(parameter)),
                };
            }
            foreach (var value in ReadParameters)
                if (value.Id == (int)parameter) return value.Value as int?;
            return null;
        }

        internal readonly record struct ArchivedPhaseParameter(int Index, int? ElementId)
        {
            internal bool IsPresent => Index >= 0;

            public bool Equals(ArchivedPhaseParameter other) => Index == other.Index && ElementId == other.ElementId;

            public override int GetHashCode() => HashCode.Combine(Index, ElementId.HasValue, ElementId.GetValueOrDefault());
        }

        internal readonly record struct TypeParameterReference(int IndexPlusOne, int TargetId)
        {
            internal bool IsPresent => IndexPlusOne > 0;
            internal int Index => IndexPlusOne - 1;

            internal static TypeParameterReference Read(Parameter parameter, int index) =>
                new(index + 1, parameter.Value is int id ? id : 0);
        }

        internal TypeParameterReference ReadTypeParameterReference(BuiltIns.BuiltInParameter id)
        {
            if (_parameters == null && _storedParameters is IArchivedParameters archived)
                return archived.ReadTypeParameterReference(id);
            int index = 0;
            foreach (var parameter in ReadParameters)
            {
                if (parameter.Id == (int)id) return TypeParameterReference.Read(parameter, index);
                index++;
            }
            return default;
        }

        internal readonly record struct WorksetParameter(int Index, int? Value, bool HasStoredInteger)
        {
            internal static WorksetParameter Absent => new(-1, null, false);

            public bool Equals(WorksetParameter other) => Index == other.Index && Value == other.Value
                && HasStoredInteger == other.HasStoredInteger;

            public override int GetHashCode() =>
                HashCode.Combine(Index, Value.HasValue, Value.GetValueOrDefault(), HasStoredInteger);

            internal static WorksetParameter Read(Parameter parameter, int index)
                => new(index, parameter.Value is int value ? value : null, parameter.StorageType == StorageType.Integer
                    && !parameter.HasNoRevitValue && !parameter.HasResolvedZeroElementId);
        }

        internal interface IArchivedParameters : IReadOnlyList<Parameter>
        {
            void RemovePresentPositiveParameterIds(HashSet<int> ids);
            bool TryIndexBuiltIns(Dictionary<int, int> firstIndex);
            int FamilyNameReferenceId { get; }
            ParameterNameFacts NameFacts { get; }
            int FamilyTypeId { get; }
            int FamilyAndTypeReferenceId { get; }
            int? FirstBuiltInTypeParameterValue { get; }
            TypeParameterReference ReadTypeParameterReference(BuiltIns.BuiltInParameter id);
            int FirstTypeVote { get; }
            Parameter.ZeroReferenceKinds ZeroReferences { get; }
            int FirstPositiveCreatedPhase { get; }
            ArchivedPhaseParameter CreatedPhase { get; }
            ArchivedPhaseParameter DemolishedPhase { get; }
            WorksetParameter Workset { get; }
            bool HasHostQuantityPlaceholder { get; }
            bool HasFreeHostParameter { get; }
            bool NeedsValueFinalization { get; }
            LocalParameterRules LocalRules { get; }
            ProductParameterValues ProductParameters { get; }
            void ApplyMainModelDesignOptionName();
            bool HasFamilyParameter { get; }
            // Null means the ID is not tracked or the list needs a resident edit.
            bool? HasGeometryParameter(int id);
            // Only missing built-ins, in emission order. Set bits identify the final
            // additions in CommonTypeLevelDefaults order.
            void AppendDefaults(ReadOnlySpan<Parameter> additions, uint commonDefaults = 0);
            void ApplyCategoryAndFamilyDefaults(int? category, List<Parameter> additions);
            void ApplyEditedByDefault(string user);
            void AppendWorkset(int value);
            int? EditableFamilyLevel { get; }
            void ReplaceFamilyLevel(int value);
            bool TryReplacePhase(bool created, int value);
            /// <summary>A new list of the parameters, copied from the decoded page in one step.</summary>
            List<Parameter> CopyToList();
        }

        [Flags]
        internal enum LocalParameterRules : byte
        {
            None = 0,
            WallBaseConstraint = 1,
            UnresolvedCreatedPhase = 2,
            WallStructuralUsage = 4,
            ScheduleLevel = 8,
            PanelDimensions = 16,
            UnresolvedSymbolId = 32,
            MissingForgeId = 64,
            ForgePlaceholder = 128,
        }

        internal bool CanSkipArchivedLocalRule(LocalParameterRules rule) =>
            _parameters == null && _storedParameters is IArchivedParameters archived && (archived.LocalRules & rule) == 0;

        internal int? FirstBuiltInTypeParameterValue
        {
            get
            {
                if (_parameters == null && _storedParameters is IArchivedParameters archived)
                    return archived.FirstBuiltInTypeParameterValue;
                foreach (var parameter in ReadParameters)
                    if (parameter.Id == (int)BuiltIns.BuiltInParameter.ELEM_TYPE_PARAM)
                        return parameter.Value as int?;
                return null;
            }
        }

        // The type vote considers all three built-in IDs in parameter order and ignores small IDs.
        internal int FirstTypeVote
        {
            get
            {
                if (_parameters == null && _storedParameters is IArchivedParameters archived)
                    return archived.FirstTypeVote;
                foreach (var parameter in ReadParameters)
                    if (parameter.Id is -1002050 or -1002052 or -1002000 && parameter.Value is int id && id > 1000)
                        return id;
                return -1;
            }
        }

        internal bool TryGetArchivedPhases(out ArchivedPhaseParameter created, out ArchivedPhaseParameter demolished)
        {
            if (_parameters == null && _storedParameters is IArchivedParameters archived)
            {
                created = archived.CreatedPhase;
                demolished = archived.DemolishedPhase;
                return true;
            }

            created = demolished = default;
            return false;
        }

        internal bool TryReplaceArchivedPhase(bool created, int value) =>
            _parameters == null && _storedParameters is IArchivedParameters archived && archived.TryReplacePhase(created, value);

        internal bool TryApplyArchivedEditedBy(string user)
        {
            if (_parameters != null || _storedParameters is not IArchivedParameters archived) return false;
            archived.ApplyEditedByDefault(user);
            return true;
        }

        internal bool TryAppendArchivedWorkset(int value)
        {
            if (_parameters != null || _storedParameters is not IArchivedParameters archived) return false;
            archived.AppendWorkset(value);
            return true;
        }

        internal WorksetParameter? ArchivedWorkset =>
            _parameters == null && _storedParameters is IArchivedParameters archived ? archived.Workset : null;

        internal int FirstPositiveCreatedPhase
        {
            get
            {
                if (_parameters == null && _storedParameters is IArchivedParameters archived)
                    return archived.FirstPositiveCreatedPhase;
                foreach (var parameter in ReadParameters)
                    if (parameter.Id == -1012100 && parameter.Value is int phase && phase > 0) return phase;
                return -1;
            }
        }

        internal bool HasHostQuantityPlaceholder =>
            _parameters == null && _storedParameters is IArchivedParameters archived
                ? archived.HasHostQuantityPlaceholder
                : ReadParameters.Any(Parameter.IsHostQuantityPlaceholder);

        internal bool HasFreeHostParameter =>
            _parameters == null && _storedParameters is IArchivedParameters archived
                ? archived.HasFreeHostParameter
                : ReadParameters.Any(parameter => parameter.Id == (int)BuiltIns.BuiltInParameter.INSTANCE_FREE_HOST_PARAM);

        internal bool CanSkipArchivedValueFinalization =>
            _parameters == null && _storedParameters is IArchivedParameters { NeedsValueFinalization: false };

        internal Parameter.ZeroReferenceKinds? ArchivedZeroReferences =>
            _parameters == null && _storedParameters is IArchivedParameters archived ? archived.ZeroReferences : null;

        internal bool TryApplyArchivedMainModelDesignOptionName()
        {
            if (_parameters != null || _storedParameters is not IArchivedParameters archived) return false;
            archived.ApplyMainModelDesignOptionName();
            return true;
        }

        internal bool TryApplyArchivedCategoryAndFamilyDefaults(List<Parameter> additions)
        {
            if (_parameters != null || _storedParameters is not IArchivedParameters archived) return false;
            archived.ApplyCategoryAndFamilyDefaults(CategoryId, additions);
            return true;
        }

        internal void ArchiveParameters(Func<List<Parameter>, IReadOnlyList<Parameter>?, IReadOnlyList<Parameter>?> store)
        {
            if (_parameters == null) return;
            var archived = _parameters.Count == 0 ? Array.Empty<Parameter>() : store(_parameters, _storedParameters);
            _storedParameters = archived;
            if (archived != null)
            {
                _parameters = null;
            }
        }

        /// <summary>The axis-aligned outline the element header stores: [minX, minY, minZ, maxX, maxY, maxZ] in Revit internal
        /// units (feet, project coordinates) - the box the application reports. Null when the header stores no outline; the
        /// tighter box of the decoded geometry stays on the geometry.</summary>
        public double[]? BoundingBox { get; set; }

        /// <summary>True when <see cref="BoundingBox"/> is the outline the element header stores (the box the application reports), which
        /// the reader sets for every element whose header stores one, and not a box taken from decoded geometry. An element that has no decoded
        /// geometry at all can have an outline, so the outline says nothing about the geometry: see <see cref="DecodedBox"/>.</summary>
        internal bool BoundingBoxIsHeaderOutline { get; set; }

        /// <summary>The box the element carries apart from the outline of its header, the one the IFC export measures bodies by and takes the presence
        /// of geometry from: <see cref="BoundingBox"/> of an element that was not read from a file (its box is its own), and the tight box of the
        /// decoded <see cref="Geometry"/> of an element whose box is the outline of its header, none when it has no geometry (the application
        /// reports an outline for a roof that only holds curtain panels). Everything that reads the box of an element in the IFC export reads this one.</summary>
        internal double[]? DecodedBox => BoundingBoxIsHeaderOutline ? Geometry?.BoundingBox : BoundingBox;

        private string? _uniqueId;
        private bool _uniqueIdFromExportId;

        /// <summary>
        /// Revit UniqueId: the creation episode GUID followed by the original element ID in hexadecimal (at least eight
        /// digits). Both are read from the element's history in the document's element table. Null when the
        /// file holds no history for the element (for example an element found only in a stream), since its UniqueId cannot
        /// be known then.
        /// </summary>
        public string? UniqueId
        {
            get => _uniqueIdFromExportId
                ? Parsing.ElementExportIds.UniqueIdFromExportId(SerializedExportId!.Value, (ulong)OriginalElementId!.Value)
                : _uniqueId;
            set
            {
                _uniqueIdFromExportId = false;
                _uniqueId = value;
            }
        }

        internal void DeferUniqueId()
        {
            _uniqueId = null;
            _uniqueIdFromExportId = true;
        }

        /// <summary>Fully decoded public Extensible Storage entities owned by this element, when available.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ExtensibleStorageEntity>? ExtensibleStorage
        {
            get => _sparse?.ExtensibleStorage;
            internal set
            {
                if (value != null || _sparse != null) SparseDataForWrite().ExtensibleStorage = value;
            }
        }

        /// <summary>Family/type name resolved from FamId or ELEM_TYPE_PARAM reference.</summary>
        public string? FamilyName { get; set; }

        /// <summary>Diagnostic (RVTIO_ALL_FIELDS=1): all named scalar schema fields, "Declaring:Name" -> value.</summary>
        public Dictionary<string, object>? DebugNativeFields
        {
            get => _sparse?.DebugNativeFields;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().DebugNativeFields = value;
            }
        }

        /// <summary>Export-only Family:Type display name from this element's own name-table
        /// entry and parent-family chain. Never inherited from its TypeId or occurrences.</summary>
        [JsonIgnore]
        internal string? ValidatedIfcTypeObjectName
        {
            get => _sparse?.ValidatedIfcTypeObjectName;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().ValidatedIfcTypeObjectName = value;
            }
        }

        /// <summary>The type-name part of <see cref="ValidatedIfcTypeObjectName"/>, without the family.</summary>
        [JsonIgnore]
        internal string? ValidatedIfcTypeOwnName
        {
            get => _sparse?.ValidatedIfcTypeOwnName;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().ValidatedIfcTypeOwnName = value;
            }
        }

        /// <summary>WallType.m_function from a unique validated own BasicWallType root.</summary>
        [JsonIgnore]
        internal int? SerializedBasicWallTypeFunction
        {
            get => _wall?.SerializedBasicWallTypeFunction;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedBasicWallTypeFunction = value;
            }
        }

        /// <summary>IDs of directly referenced elements.</summary>
        public List<int>? References
        {
            get
            {
                if (_references != null && _references is not List<int>)
                    _references = _references.ToList();
                return (List<int>?)_references;
            }
            set => _references = value;
        }

        private IReadOnlyList<int>? _references;
        internal IReadOnlyList<int>? ReadReferences => _references;

        internal void SetReferences(IEnumerable<int> references, bool editable) =>
            _references = editable ? references.ToList() : references.ToArray();

        internal void ArchiveReferences(Func<int[], IReadOnlyList<int>> store)
        {
            // Short arrays already take less space than an index into scratch.
            if (_references is int[] { Length: > 32 } values)
                _references = store(values);
        }

        /// <summary>Strings found near referenced elements, grouped by their TypeId.</summary>
        public Dictionary<string, List<string>>? RefStrings
        {
            get => _sparse?.RefStrings;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().RefStrings = value;
            }
        }

        /// <summary>Parsed geometry from GRep block (faces, edges, vertices).</summary>
        public GeometryData? Geometry { get; set; }

        /// <summary>Exact FamilySymbol complex-cut BRep in family-local coordinates.</summary>
        [JsonIgnore]
        internal GeometryData? FamilyCutGeometry
        {
            get => _familySymbol?.FamilyCutGeometry;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyCutGeometry = value;
            }
        }

        /// <summary>Dummy-host closure plane used to substitute the real host thickness.</summary>
        [JsonIgnore]
        internal double[]? FamilyCutClosurePlaneOrigin
        {
            get => _familySymbol?.FamilyCutClosurePlaneOrigin;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyCutClosurePlaneOrigin = value;
            }
        }

        [JsonIgnore]
        internal double[]? FamilyCutClosurePlaneNormal
        {
            get => _familySymbol?.FamilyCutClosurePlaneNormal;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyCutClosurePlaneNormal = value;
            }
        }

        /// <summary>Exact InsertableObj.m_pCutLoops profiles and their serialized cut
        /// directions from the FamilySymbol block, in family-local coordinates.</summary>
        [JsonIgnore]
        internal List<FamilyCutLoopData>? FamilyCutLoops
        {
            get => _familySymbol?.FamilyCutLoops;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().FamilyCutLoops = value;
            }
        }

        /// <summary>Number of InsertableObj.m_pCutLoops entries of a FamilySymbol, whether or
        /// not they decode: Revit can cut a wall out with the instance's profile
        /// only when there is one.</summary>
        [JsonIgnore]
        internal int? SerializedCutLoopCount
        {
            get => _familySymbol?.SerializedCutLoopCount;
            set
            {
                if (value != null || _familySymbol != null) FamilySymbolDataForWrite().SerializedCutLoopCount = value;
            }
        }

        /// <summary>Elements recorded by this host's serialized cut-out geometry steps.</summary>
        [JsonIgnore]
        internal List<int>? CuttingElementIds
        {
            get => _sparse?.CuttingElementIds;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().CuttingElementIds = value;
            }
        }

        /// <summary>Every element named by this host's cut-out geometry steps, in step order: the cutter
        /// of each inserted-element step (<c>Cutout</c>, as in <see cref="CuttingElementIds"/>) and the other
        /// host of each host-to-host pair step (CutPairGStep and its siblings). Null when not every tracked
        /// step decoded.</summary>
        [JsonIgnore]
        internal List<(ushort ClassId, int ElementId, bool Cutout)>? CutOutSteps
        {
            get => _sparse?.CutOutSteps;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().CutOutSteps = value;
            }
        }

        /// <summary>The element's location curve, such as a wall axis or a grid datum line.</summary>
        public LocationCurve? Location { get; set; }

        /// <summary>For a grid: its datum plane.</summary>
        [JsonIgnore]
        internal GridPlaneData? GridPlane
        {
            get => _rare?.GridPlane;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().GridPlane = value;
            }
        }

        /// <summary>For a level: its datum plane (envelope, origin, X / Y vectors, feet).</summary>
        [JsonIgnore]
        internal GridPlaneData? LevelPlane
        {
            get => _rare?.LevelPlane;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().LevelPlane = value;
            }
        }

        /// <summary>CompoundStructure layers (wall/floor/ceiling types). Each layer has thickness, function, material.</summary>
        public List<MaterialLayer>? Layers
        {
            get => _parts?.Layers;
            set { if (value != null || _parts != null) PartsForWrite().Layers = value; }
        }

        /// <summary>Dimension / constraint geometry (reference points + measured value), decoded from 0x091F blocks.</summary>
        public DimensionData? Dimension { get; set; }

        /// <summary>
        /// For a sketch-owning element (the element that references its OST_SketchLines):
        /// the closed sketch loops, each an ordered list of [x, y, z] boundary points (feet).
        /// Reconstructed from the member sketch lines by shared-endpoint connectivity.
        /// </summary>
        public List<List<double[]>>? SketchLoops
        {
            get => _sparse?.SketchLoops;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().SketchLoops = value;
            }
        }

        /// <summary>For a sketch line in a simple closed loop of its owner's sketch (every
        /// endpoint shared by exactly two of the owner's lines): the smallest line id of that
        /// loop. Revit numbers the openings of a host's sketch in this order.</summary>
        [JsonIgnore]
        internal int? SketchLoopKey
        {
            get => ReadPacked(Present.SketchLoopKey, ref _sketchLoopKey);
            set => WritePacked(Present.SketchLoopKey, ref _sketchLoopKey, value);
        }

        /// <summary>Host element ID for inserts (doors/windows -> host wall).</summary>
        public int? HostId
        {
            get => ReadPacked(Present.HostId, ref _hostId);
            set => WritePacked(Present.HostId, ref _hostId, value);
        }

        /// <summary>
        /// Exact InsertableInst.m_hostId stored in the RVT stream. A value of -1 is
        /// significant: the instance is not a host-cutting insert, even when its generic
        /// reference graph contains a wall.
        /// </summary>
        public int? SerializedHostId
        {
            get => ReadPacked(Present.SerializedHostId, ref _serializedHostId);
            set => WritePacked(Present.SerializedHostId, ref _serializedHostId, value);
        }

        internal (int SurfaceId, int BoundaryElementId)? SerializedSiteBoundary
        {
            get => _rare?.SerializedSiteBoundary;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedSiteBoundary = value;
            }
        }

        /// <summary>
        /// The workset ID of the element as returned by Autodesk.Revit.DB.Element.WorksetId.
        /// Revit 2027 uses 0 for the default workset of a non-workshared file and -1 for its ELEM_PARTITION_PARAM.
        /// Null when no workset can be resolved.
        /// </summary>
        public int? WorksetId
        {
            get => ReadPacked(Present.WorksetId, ref _worksetId);
            set => WritePacked(Present.WorksetId, ref _worksetId, value);
        }

        /// <summary>Own direct CurtainCellFamRef/MullionFamRef membership, distinct from
        /// the host which this instance can cut. Attached only from a unique native root.</summary>
        [JsonIgnore]
        internal int? SerializedCurtainHostId
        {
            get => _wall?.SerializedCurtainHostId;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedCurtainHostId = value;
            }
        }

        /// <summary>The geometry of an instance whose own Faces are all unfilled (a void or cut helper, see
        /// <see cref="ProductRules.HasOnlyUnfilledFaces"/>) while its computed symbol has filled ones: the symbol's geometry placed by the
        /// instance's own transform, with that symbol as its one mapped instance. The current profile exports such an instance with the body of the
        /// symbol (for example louvers whose own geometry is the box they fill). Null for any other element.</summary>
        [JsonIgnore]
        internal GeometryData? SerializedComputedSymbolGeometry
        {
            get => _rare?.SerializedComputedSymbolGeometry;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedComputedSymbolGeometry = value;
            }
        }

        /// <summary>The solids of the Light Source of the element, alone (Revit's exporter writes the Light Source subcategory of a
        /// lighting fixture family as part of the body): closed shells made of faces whose graphics style has the category
        /// OST_LightingFixtureSource. The current profile exports the element with them appended to a copy of its full
        /// <see cref="Geometry"/> (see IfcExporter.UseLightSourceGeometryCurrent); null when the element has none.</summary>
        [JsonIgnore]
        internal GeometryData? LightSourceGeometry
        {
            get => _rare?.LightSourceGeometry;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().LightSourceGeometry = value;
            }
        }

        /// <summary>The panels of a curtain wall in the order its CurtainGrid stores them (m_panelIds, the grids of its
        /// drivers one after the other): the order they are exported in. Null for any other element and for a wall whose
        /// root did not decode exactly.</summary>
        [JsonIgnore]
        internal int[]? SerializedCurtainPanelOrder
        {
            get => _wall?.SerializedCurtainPanelOrder;
            set
            {
                if (value != null || _wall != null) (_wall ??= new()).SerializedCurtainPanelOrder = value;
            }
        }

        /// <summary>Exact host-of-host m_hostId reached through this element's own
        /// serialized m_hostId and the raw NativeParams record of that direct host.
        /// Unlike <see cref="HostId"/>, this remains available when the intermediary
        /// host has no materialized <see cref="Element"/>.</summary>
        [JsonIgnore]
        internal int? SerializedHostParentId
        {
            get => _rare?.SerializedHostParentId;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().SerializedHostParentId = value;
            }
        }

        /// <summary>Additional hosts stored by InsertableInst.m_extraHostIds.</summary>
        public List<int>? ExtraHostIds
        {
            get => _rare?.ExtraHostIds;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().ExtraHostIds = value;
            }
        }

        /// <summary>Explicit hosts stored by InsertableInst.m_explicitHostIds.</summary>
        public List<int>? ExplicitHostIds
        {
            get => _rare?.ExplicitHostIds;
            set
            {
                if (value != null || _rare != null) RareDataForWrite().ExplicitHostIds = value;
            }
        }

        /// <summary>Owning nested FamilyInstance stored by FamilyInstance.m_superInstanceId.</summary>
        public int? SuperInstanceId
        {
            get => _sparse?.SuperInstanceId;
            set
            {
                if (value != null || _sparse != null) SparseDataForWrite().SuperInstanceId = value;
            }
        }

        /// <summary>
        /// FamilyInstance placement transform: position + orientation in world coordinates.
        /// Origin = [x, y, z] in feet. BasisX/Y/Z = rotation axes (unit vectors).
        /// </summary>
        public InstanceTransform? Transform
        {
            get => _parts?.Transform;
            set { if (value != null || _parts != null) PartsForWrite().Transform = value; }
        }

        /// <summary>The first parameter with the given id (<see cref="Parameter.Id"/>), or null. The result is read-only: for an
        /// element whose parameters are archived it is decoded from the archive, so an assignment to it is not kept. To change a
        /// parameter or to remove it, use <see cref="ParameterByIdForEdit"/>.</summary>
        internal Parameter? ParameterById(int id)
        {
            foreach (var parameter in ReadParameters)
                if (parameter.Id == id) return parameter;
            return null;
        }

        /// <summary>The first parameter with the given id of the editable <see cref="Parameters"/> list (an archived list is
        /// copied into it first), or null. What is assigned to the result, or removed with it, stays on the element.</summary>
        internal Parameter? ParameterByIdForEdit(int id)
        {
            foreach (var parameter in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Parameters))
                if (parameter.Id == id) return parameter;
            return null;
        }

        /// <summary>
        /// Find the first parameter with the given name.
        /// Matches against Definition.Name (display name).
        /// </summary>
        public Parameter? LookupParameter(string name)
        {
            foreach (var p in ReadParameters)
                if (p.DefinitionName == name) return p;
            return null;
        }

        /// <summary>
        /// Find the first parameter by BuiltInParameter enum value.
        /// </summary>
        public Parameter? LookupParameter(BuiltIns.BuiltInParameter bip)
        {
            int bipId = (int)bip;
            foreach (var p in ReadParameters)
                if (p.DefinitionId == bipId) return p;
            return null;
        }

        /// <summary>
        /// Find all parameters matching the given name.
        /// </summary>
        public IReadOnlyList<Parameter> GetParameters(string name)
        {
            var result = new List<Parameter>();
            foreach (var p in ReadParameters)
                if (p.DefinitionName == name) result.Add(p);
            return result;
        }

        /// <summary>
        /// Get the type element ID (from ELEM_TYPE_PARAM).
        /// Returns -1 if no type reference found.
        /// </summary>
        [JsonIgnore]
        public int FamilyTypeId => GetTypeReferenceId(includeFamilyAndType: false);

        internal int GetTypeReferenceId(bool includeFamilyAndType)
        {
            if (_parameters == null && _storedParameters is IArchivedParameters archived)
                return includeFamilyAndType ? archived.FamilyAndTypeReferenceId : archived.FamilyTypeId;
            return FindTypeReferenceId(ReadParameters, includeFamilyAndType);
        }

        internal static int FindTypeReferenceId(IReadOnlyList<Parameter> parameters, bool includeFamilyAndType)
        {
            foreach (var parameter in parameters)
                if (parameter.Value is int id && id > 0 && (parameter.DefinitionName is "ELEM_TYPE_PARAM"
                    || includeFamilyAndType && parameter.DefinitionName is "ELEM_FAMILY_AND_TYPE_PARAM"))
                    return id;
            return -1;
        }

        /// <summary>
        /// Get parameter value by name, with typed access.
        /// Returns null if parameter not found.
        /// </summary>
        public Parameter? this[string paramName] => LookupParameter(paramName);

        /// <summary>
        /// Get parameter value by BuiltInParameter enum.
        /// Returns null if parameter not found.
        /// </summary>
        public Parameter? this[BuiltIns.BuiltInParameter bip] => LookupParameter(bip);

        /// <inheritdoc />
        public override string ToString()
        {
            var name = Name ?? $"#{Id}";
            var cat = Category ?? CategoryId?.ToString() ?? "?";
            return $"Element({Id}: {name} [{cat}])";
        }
    }
}
