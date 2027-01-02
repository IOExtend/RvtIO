namespace RvtIO.Internal;

/// <param name="StyleIds">The saved line style of each curve, -1 where it has none.</param>
/// <param name="DetailLevel">The one view detail level (1 coarse, 2 medium, 3 fine) that shows the symbol; null when
/// it shows at every level.</param>
internal sealed record DoorPlanSymbol((double Lo, double Hi)? CutRange,
    IReadOnlyList<RvtIO.Parsing.GRepParserV2.ArcRec> Curves, IReadOnlyList<int>? StyleIds = null,
    int? DetailLevel = null);

internal sealed record StyledModelLine(double[] Start, double[] End, int StyleId);
internal sealed record DetailSymbolFill(IReadOnlyList<List<double[]>> Rings, int PatternId, int StyleId, uint Color,
    bool Masking = false, IReadOnlyList<StyledModelLine>? Outline = null);
internal sealed record RepeatingDetailPlacement(int SymbolId, int Count, double[] Transform, double[] Step);
/// <summary>One line or arc of a detail family in the family's plane; an arc is a run of short chords.</summary>
internal sealed record DetailSymbolCurve(IReadOnlyList<double[]> Points, int StyleId);
/// <param name="SymbolLines">The curves of an annotation symbol, in paper feet of the symbol's plane.</param>
/// <param name="SymbolFills">The filled faces of an annotation symbol, in paper feet of the symbol's plane.</param>
internal sealed record DetailGraphics(IReadOnlyList<DetailSymbolFill>? Fills, RepeatingDetailPlacement? Repetition,
    IReadOnlyList<DetailSymbolCurve>? Lines = null, IReadOnlyList<DetailSymbolCurve>? SymbolLines = null,
    IReadOnlyList<DetailSymbolFill>? SymbolFills = null);
/// <summary>A label of an annotation kept with a family type: its text, its top left corner and reading direction in the
/// symbol's plane in paper feet, and the font size of the stored text in points.</summary>
internal sealed record PretaggedLabel(string Text, double X, double Y, double DirectionX, double DirectionY, double FontPoints);
/// <summary>An annotation a family type keeps for plan views. Its anchor is a point of the family in model feet; its
/// curves and labels are in paper feet around that point. The detail condition, when present, limits the view detail
/// levels that draw it.</summary>
internal sealed record PretaggedSymbol(double[] Anchor, IReadOnlyList<DetailSymbolCurve> Curves,
    IReadOnlyList<PretaggedLabel> Labels, (int Comparison, int Level)? Detail);
/// <summary>A device that shows the annotations of its type: where its family stands in the model. The top of an
/// annotation points along the family's z axis, away from the face that holds the device.</summary>
internal sealed record DeviceSymbolPlacement(double[] Origin, double[] BasisX, double[] BasisY, double[] BasisZ,
    IReadOnlyList<PretaggedSymbol> Symbols);
/// <summary>A placed annotation symbol: its curves, the transform from the symbol to the model (it carries the view
/// scale), and its leaders in model feet. The arrowhead length is in paper feet.</summary>
internal sealed record AnnotationSymbolDrawing(double[] Transform, IReadOnlyList<DetailSymbolCurve> Curves,
    IReadOnlyList<RvtIO.Parsing.TfBlockDeserializer.PlanNoteLeader> Leaders, double ArrowSize, double ArrowAngle,
    bool ArrowFilled);
internal sealed record PlacedRepeatingDetail(RepeatingDetailPlacement Placement, IReadOnlyList<DetailSymbolFill> Fills);
internal sealed record CoarseDuctTap(int HostId, int BranchId, IReadOnlyList<StyledModelLine> Strokes);
internal sealed record CoarsePipeElbow(double[] Corner, double Radius, double[] Start, double[] End,
    IReadOnlyList<StyledModelLine> Strokes);
internal enum PipeFittingPart { Elbow = 5, Tee = 6, Transition = 7 }
/// <param name="Symbol">For a transition whose family z axis is vertical: the lines it draws in a plan below Fine
/// detail, at the size of its body.</param>
internal sealed record PlacedPipeFitting(PipeFittingPart Part, double[] Origin, CoarsePipeElbow? Elbow,
    IReadOnlyList<StyledModelLine>? Symbol = null);
internal sealed record PlanFixtureGraphics(List<StyledModelLine> Lines, List<List<double[]>> Masks,
    PlanFixtureProjection? MediumProjection = null, PlanFixtureProjection? CoarseProjection = null)
{
    internal PlanFixtureProjection? MediumUndersideProjection { get; init; }
    internal (double Bottom, double Top)? PlacedHeightRange { get; init; }
}

internal sealed record PlanFixtureProjection(List<StyledModelLine> Lines, List<List<double[]>> Masks)
{
    internal List<(double[] Centre, double Radius)>? CircularRims { get; init; }
}

internal record GRepData
{
    public int GStyleElemId { get; set; }
    public uint Flags { get; set; }
    public double[]? BoundingBox { get; set; }

    /// <summary>The m_bbox of the root representation, as read for the family symbol bounding box: the tight box (<see cref="BoundingBox"/>)
    /// is smaller where non-visible geometry reaches out of the visible one.</summary>
    public double[]? RootBoundingBox { get; set; }
    public List<GRepFace> Faces { get { if (Volatile.Read(ref _again) != null) Fill(); return _faces; } set { if (Volatile.Read(ref _again) != null) Fill(); _faces = value; } }

    /// <summary>Inactive physical faces with directly decoded surfaces; the simple-wall test looks at them.</summary>
    public List<GRepFace>? InactiveFaces { get { if (Volatile.Read(ref _again) != null) Fill(); return _inactiveFaces; } set { if (Volatile.Read(ref _again) != null) Fill(); _inactiveFaces = value; } }

    /// <summary>The Geometry nodes written as triangle sets (see GRepParserV2.BuildNodes); null when the mesher is off or no node qualifies.</summary>
    public List<RvtIO.Parsing.GeometryNode>? MeshNodes { get { if (Volatile.Read(ref _again) != null) Fill(); return _meshNodes; } set { if (Volatile.Read(ref _again) != null) Fill(); _meshNodes = value; } }

    /// <summary>The faces of Geometry nodes that only bit 0x40000000 of their GInfo keeps out of <see cref="Faces"/>, with their
    /// polygons, in the order of the block; null when there are none. Which of them are solids of a Light Source is told by the
    /// graphics style of their node (ElementBuilder.BuildLightSourceGeometry), which the file gives only once it is read.</summary>
    public List<GRepFace>? LightSourceFaces { get; set; }

    /// <summary>The closed shells of <see cref="LightSourceFaces"/>, as indices into that list.</summary>
    public List<GRepSolid>? LightSourceSolids { get; set; }

    private List<GRepFace> _faces = new();
    private List<GRepFace>? _inactiveFaces;
    private List<RvtIO.Parsing.GeometryNode>? _meshNodes;
    private List<RvtIO.Parsing.MeshNodeMeasure>? _nodeMeasures;
    private List<GRepSolid> _solids = new();

    /// <summary>What the readers that do not need the faces themselves ask of them: their number, the most frequent material
    /// and graphics style (the box a large symbol is replaced by, see ElementBuilder.BuildPlacedSymbolGeometry), and the
    /// materials and graphics styles in the order the faces first name them (what the block refers to).</summary>
    internal sealed record FaceSummary(int Count, int Material, int Style, (bool IsStyle, int Id)[] Named);

    private FaceSummary? _summary;
    private Func<GRepData?>? _again;

    /// <summary>The summary of the faces while they are left to be decoded again; null when they are there.</summary>
    internal FaceSummary? FacesOnDemand => Volatile.Read(ref _again) == null ? null : _summary;

    /// <summary>The number of faces, without decoding them when they are left to demand.</summary>
    internal int FaceCount => FacesOnDemand?.Count ?? _faces.Count;

    /// <summary>Drops the faces, the inactive faces, the mesh nodes, their measures and the solids: <paramref name="again"/>
    /// decodes the block a second time when one of the five is read, and until then <paramref name="summary"/> answers.</summary>
    internal void LeaveFacesToDemand(FaceSummary summary, Func<GRepData?> again)
    {
        _summary = summary;
        _faces = [];
        _inactiveFaces = null;
        _meshNodes = null;
        _nodeMeasures = null;
        _solids = [];
        // the candidates of a Light Source are read by the element built from the block, before the block is left to demand
        LightSourceFaces = null;
        LightSourceSolids = null;
        Volatile.Write(ref _again, again);
    }

    private void Fill()
    {
        var again = Volatile.Read(ref _again);
        if (again == null) return;
        // one reader decodes, the others wait for its lists
        lock (again)
        {
            if (!ReferenceEquals(Volatile.Read(ref _again), again)) return;
            // The faces counted before they went are the faces that come back; anything else is a block that did not decode
            // the second time as it did the first, and is not passed off as the block.
            if (again() is not { } block || block._faces.Count != _summary!.Count)
                throw new InvalidOperationException("A geometry block could not be decoded again to the faces it gave.");
            _faces = block._faces;
            _inactiveFaces = block._inactiveFaces;
            _meshNodes = block._meshNodes;
            _nodeMeasures = block._nodeMeasures;
            _solids = block._solids;
            Volatile.Write(ref _again, null);
        }
    }

    /// <summary>The area and signed volume of every Geometry node whose faces are all planes, cylinders and cones (the surface integrals the exporter's
    /// NetVolumeCalculator and NetSurfaceAreaCalculator sum), in the frame of the symbol; a negative volume marks a closed node the exporter takes no
    /// solid from. Null when none is measured.</summary>
    public List<RvtIO.Parsing.MeshNodeMeasure>? NodeMeasures { get { if (Volatile.Read(ref _again) != null) Fill(); return _nodeMeasures; } set { if (Volatile.Read(ref _again) != null) Fill(); _nodeMeasures = value; } }

    /// <summary>The cache is the boundary of a room with a round wall (see GRepParserV2.ParseCurvedSpaceBoundary), not a planar one.</summary>
    public bool CurvedSpaceBoundary { get; set; }

    /// <summary>Connected BRep shells recovered from face adjacency.  A GElement may own
    /// several independent solids; keeping them separate is required for valid IFC
    /// ClosedShell items and for lossless family geometry.</summary>
    public List<GRepSolid> Solids { get { if (Volatile.Read(ref _again) != null) Fill(); return _solids; } set { if (Volatile.Read(ref _again) != null) Fill(); _solids = value; } }

    /// <summary>Geometry nodes (id = queue index + 1, graphics style, material of their faces) that are exported as solids
    /// but whose faces are all display surfaces (GInfo bit 0x00200000), so no body face of them is decoded. Material
    /// bookkeeping only: they add no polygon to <see cref="Faces"/>.</summary>
    public List<(int Node, int Style, int RenderStyleId)>? DisplayOnlyNodes { get; set; }

    // Exact own primary-body Faces are identities, not coordinate-scan duplicates.
    public bool PreserveSourceFaceIdentity { get; set; }

    /// <summary>The faces form an intentionally open sheet (for example terrain), so
    /// solid-only cleanup must not remove coplanar triangulation facets.</summary>
    public bool IsOpenSurface { get; set; }

    internal (double Volume, double Area, int Count)? LightingBodyMeasures { get; set; }
    internal (double Volume, double Area, int Count)? SourceBodyMeasures { get; set; }
    internal (double Top, double Bottom)? SourceCapAreas { get; set; }
    internal (double Area, double Volume)? TrimmedBodyMeasures { get; set; }
    internal double? FilledArea { get; set; }

    /// <summary>Faces left out because the triangulation of their trim loops ran out of its work budget (see
    /// GRepParserV2.TrimWorkBudget); they have no polygon here rather than one without their trim.</summary>
    public int UntriangulatedFaces { get; set; }

    /// <summary>
    /// 3x4 transform matrix [r00,r01,r02,tx, r10,r11,r12,ty, r20,r21,r22,tz]
    /// mapping from local to world coordinates. Null if identity or not found.
    /// </summary>
    public double[]? Transform { get; set; }

    /// <summary>When the element's GRep is a GInstance (family instances: doors, windows,
    /// furniture...), the FAMILY SYMBOL element id whose GRep holds the actual geometry  - 
    /// this element's shape = symbol shape x InstanceTransform. Mirrors IfcMappedItem.</summary>
    public int SymbolElemId { get; set; }

    /// <summary>GInstance placement: rows = basisX(3), basisY(3), basisZ(3), origin(3)  - 
    /// 12 doubles, local->world (feet).</summary>
    public double[]? InstanceTransform { get; set; }

    /// <summary>Every nested GInstance owned by this representation. Complex family
    /// symbols contain many independent mapped children; retaining only one loses solids.</summary>
    public List<GRepInstance> Instances { get; set; } = new();

    /// <summary>The sole root GInstance left out of <see cref="Instances"/> because the body resolved from it is stored beside
    /// it; the family lines of the symbol are not repeated in that body.</summary>
    public GRepInstance? ResolvedBodySource { get; set; }

    /// <summary>Authored projection strokes with view filters, in the representation's own frame.</summary>
    public List<ViewFacingLine>? ViewFacingLines { get; set; }
    public List<StyledModelLine>? CoarseStrokes { get; set; }
    public CoarsePipeElbow? PipeElbow { get; set; }
    /// <summary>The curves a family shows below Fine detail only.</summary>
    public List<StyledModelLine>? BelowFineStrokes { get; set; }
    /// <summary>The curves a family shows below Fine detail in a view along its z axis, those it hides from its sides
    /// included.</summary>
    public List<StyledModelLine>? BelowFineTopStrokes { get; set; }
    public bool BodyOnlyInFine { get; set; }
    public bool BodyOnlyAboveCoarse { get; set; }
    public IReadOnlyList<DoorPlanSymbol>? DoorPlanSymbols { get; set; }
    public IReadOnlyList<DoorPlanSymbol>? WindowPlanSymbols { get; set; }

    /// <summary>For a FamilySymbol complex cutter, the authored dummy-host closure plane
    /// in family-local coordinates. Replacing the symmetric dummy-host slab delimited by
    /// this plane with the real host slab preserves every authored reveal/protrusion.</summary>
    public double[]? FamilyClosurePlaneOrigin { get; set; }
    public double[]? FamilyClosurePlaneNormal { get; set; }

    /// <summary>True only when the schema walk found the root FamilySymbol
    /// m_complexCutGeoms field and selected faces below that exact branch.</summary>
    public bool IsFamilyComplexCut { get; set; }

    public (int Faces, int Edges, int Solids)? QueueSummary { get; set; }
    public Dictionary<ushort, int>? QueueClassCounts { get; set; }

    /// <summary>True when the serialized graph of this block holds detail-level alternatives (a GConditionInt on the detail
    /// level below a GFilter), so that the Coarse level can differ from the Fine level this record holds.</summary>
    public bool HasDetailLevelAlternatives { get; set; }

    /// <summary>The same block at Revit's Coarse detail level, kept only when it differs from this (Fine) one. The "Area" of a door
    /// or window is computed from the solids of this level (see IfcExporter.DoorWindowQuantitiesCurrent).</summary>
    public GRepData? Coarse { get; set; }

    private Lazy<GRepData?>? _coarseQuantities;
    private bool _coarseQuantitiesDeferred;

    /// <summary>Coarse solids including non-visible objects, used only for computed door/window surface quantities.</summary>
    public GRepData? CoarseQuantities
    {
        get => _coarseQuantities?.Value;
        set
        {
            _coarseQuantities = value == null ? null : new Lazy<GRepData?>(() => value);
            _coarseQuantitiesDeferred = false;
        }
    }
    internal bool? CoarseQuantityAvailability
    {
        get
        {
            if (_coarseQuantities == null) return false;
            if (!_coarseQuantitiesDeferred) return true;
            return _coarseQuantities.IsValueCreated ? _coarseQuantities.Value != null : null;
        }
    }

    internal void SetCoarseQuantityFactory(Func<GRepData?> factory)
    {
        _coarseQuantities = new(factory);
        _coarseQuantitiesDeferred = true;
    }

    /// <summary>The same block at the Medium detail level, kept only when it differs from this (Fine) one.</summary>
    public GRepData? Medium { get; set; }

    /// <summary>Where the bytes this block was decoded from lie, when the decoder was asked to remember (see
    /// ElementBuilder.ChooseUndrawnFaces, which clears it): the array holds a whole stream segment.</summary>
    internal (byte[] Data, int Start, uint Size)? Source { get; set; }
}

internal record GRepInstance
{
    public int SymbolElemId { get; set; }
    public double[] Transform { get; set; } = new double[12];

    /// <summary>Where the GInstance node stands in the depth-first walk of the nodes (see GRepParserV2.ComputeNodeOrders).</summary>
    public long NodeOrder { get; set; }

    /// <summary>The family lines of the graphics the instance embeds, in symbol coordinates. Set only on
    /// <see cref="GRepData.ResolvedBodySource"/>.</summary>
    public List<ViewFacingLine>? ViewFacingLines { get; set; }
}

internal sealed record ModelFacePattern(int PatternId, double[] Origin, double[] U, double[] V, int Color = 0);

/// <param name="Axis">The one viewing direction the line is drawn for.</param>
/// <param name="HiddenAlong">Set for a line that is drawn for every viewing direction except along these; its
/// <paramref name="Axis"/> is then zero.</param>
internal sealed record ViewFacingLine(double[] Start, double[] End, double[] Axis, int StyleId,
    (int Comparison, int Level)? DetailCondition = null, double[][]? HiddenAlong = null);

internal sealed record SurfaceMaterialRegion(int MaterialId, List<double[]> Outer, List<List<double[]>> Holes)
{
    /// <summary>GInfo tag of the serialized Face of the region, the number the geometry history of its element gives it; null when
    /// not read.</summary>
    public int? Tag { get; init; }
}

internal record GRepFace
{
    public List<SurfaceMaterialRegion>? SurfaceRegions { get; set; }

    public bool ExcludedFromTopPlan { get; set; }

    /// <summary>GFace.m_renderStyleId: the material element of the face; absent when not read.</summary>
    public int? RenderStyleId { get; set; }
    public ModelFacePattern? ModelPattern { get; set; }

    public bool Orient { get; set; }

    // Faces are the most numerous objects of a read. The schema-driven decoder gives a face its origin and its normal and
    // never fills the Y vector and the inner loops, so a default made with the face would be dropped for the first two and
    // kept unread for the other two: each default is made when it is first read.
    public double[] Origin { get => _origin ?? Made(ref _origin, new double[3]); set => _origin = value; }
    public double[] XVector { get => _xVector ?? Made(ref _xVector, new double[3]); set => _xVector = value; }
    private double[]? _origin, _xVector;

    /// <summary>The origin the face was given; null while it has none, where <see cref="Origin"/> would make the default.</summary>
    internal double[]? OriginIfSet => _origin;

    // The scratch and worker codecs must not allocate defaults just to write them out.
    internal double[]? XVectorIfSet => _xVector;
    internal double[]? YVectorIfSet => _rare?.YVector;
    internal List<double[]>? InnerLoopsIfSet => _rare?.InnerLoops;

    // The faces of a symbol are read by the elements built in parallel: all of them get the one default.
    private static T Made<T>(ref T? field, T made) where T : class => Interlocked.CompareExchange(ref field, made, null) ?? made;

    /// <summary>Explicit polygon vertices [x,y,z] (feet) from the schema-driven decoder
    /// (GRepParserV2) - real tessellated boundary, not an envelope. When set, downstream
    /// geometry uses these directly instead of reconstructing from Envelope+plane.</summary>
    public List<double[]>? Vertices { get; set; }

    /// <summary>Exact analytic-cylinder provenance from the serialized GSurface. These
    /// values describe the source surface in feet and are set only for SurfCylinder,
    /// never for a cone or for a cylinder inferred from polygon coordinates.</summary>
    public double[]? AnalyticCylinderOrigin { get; set; }
    public double[]? AnalyticCylinderAxis { get; set; }
    public double[]? AnalyticCylinderReferenceDirection { get; set; }
    public double AnalyticCylinderRadius { get; set; }

    /// <summary>Bounds of the authored Edge samples evaluated on each Edge's first active Face.</summary>
    public double[]? MeshEdgeBounds { get; set; }

    /// <summary>True for a tessellated patch of a non-planar surface (cylinder, cone, revolution, ruled, Hermite).</summary>
    public bool CurvedSurface { get; init; }
    public bool PolygonMesh { get; init; }
    /// <summary>The graphics style (GStyleElem id) in the GInfo of the GPolyMesh node of a polygon mesh face; -1 for none.</summary>
    public int PolyMeshStyle { get; init; } = -1;

    /// <summary>The face lies on a plane surface of the file (GSurface class Plane). When every face of a closed shell lies
    /// on a plane, all its edges are straight lines and the shell is a polyhedron whose volume is exact.
    /// False for faces tessellated from other surfaces (CurvedSurface) and for faces of unknown
    /// surface.</summary>
    public bool PlaneSurface { get; init; }

    /// <summary>Handle of the serialized Face this region came from; one Face can own several coplanar regions.</summary>
    public uint SourceFace { get; set; }

    /// <summary>The Geometry node that owns the Face (queue index + 1 of the nearest Geometry ancestor in the
    /// serialized graph; 0 when not known). Each Geometry node is exported as one solid.</summary>
    public int GeometryNode { get; set; }

    /// <summary>Where the Geometry node that owns the Face stands in the depth-first walk of the nodes (0 when not known).</summary>
    public long NodeOrder { get; set; }

    /// <summary>The graphics style (GStyleElem id) in the GInfo of the Geometry node that owns the Face; -1 for none.</summary>
    public int GeometryStyle { get; set; } = -1;

    /// <summary>GInfo flags of the serialized Face (null when not read).</summary>
    public uint? GInfoFlags { get; set; }

    /// <summary>Face tag used by the owning element's geometry history.</summary>
    public int? GInfoTag { get; set; }

    // What follows is what few faces hold: what a planar face of the file carries besides its polygon (a patch of a
    // cylinder, as most faces of a model of pipes are, has none of it), and what no decoder of today fills. A face holds
    // it in an object of its own, made when the first of these is given a value (or the Y vector or the inner loops are
    // read), so that the other faces are little more than half as large.
    private RareFields? _rare;
    private RareFields Rare => _rare ?? Interlocked.CompareExchange(ref _rare, new RareFields(), null) ?? _rare!;

    private sealed class RareFields
    {
        internal static readonly RareFields Default = new();

        public double[] Envelope = Array.Empty<double>();
        public double[]? YVector;
        public List<double[]>? InnerLoops;
        public List<List<double[]>>? InnerVertices;
        public List<double[]>? FirstSourceLoop;
        public IReadOnlyList<List<double[]>>? SourceLoops;
        public List<double[]>? AlternativeOuterVertices;
        public double[]? MeshPlaneEnvelopeCorners;
        public IReadOnlyList<Arc>? MeshArcs;
        public double? QuadratureArea;
        public double? FileNormalZ;
        public double[]? PlaneX, PlaneY;
        public ExactSurface? Surface;
        public List<double[]>? StoredPoints;

        internal RareFields Copy() => (RareFields)MemberwiseClone();

        // As the fields of a record compare: values by value, arrays and lists by identity. A face without the object
        // compares as one whose object holds the defaults.
        internal static bool Same(RareFields? one, RareFields? other)
        {
            if (ReferenceEquals(one, other)) return true;
            one ??= Default;
            other ??= Default;
            return ReferenceEquals(one.Envelope, other.Envelope) && ReferenceEquals(one.YVector, other.YVector)
                && ReferenceEquals(one.InnerLoops, other.InnerLoops) && ReferenceEquals(one.InnerVertices, other.InnerVertices)
                && ReferenceEquals(one.FirstSourceLoop, other.FirstSourceLoop) && ReferenceEquals(one.SourceLoops, other.SourceLoops)
                && ReferenceEquals(one.AlternativeOuterVertices, other.AlternativeOuterVertices)
                && ReferenceEquals(one.MeshPlaneEnvelopeCorners, other.MeshPlaneEnvelopeCorners) && ReferenceEquals(one.MeshArcs, other.MeshArcs)
                && Nullable.Equals(one.QuadratureArea, other.QuadratureArea) && Nullable.Equals(one.FileNormalZ, other.FileNormalZ)
                && ReferenceEquals(one.PlaneX, other.PlaneX) && ReferenceEquals(one.PlaneY, other.PlaneY)
                && ReferenceEquals(one.Surface, other.Surface) && ReferenceEquals(one.StoredPoints, other.StoredPoints);
        }
    }

    public double[] Envelope
    {
        get => _rare is { } rare ? rare.Envelope : Array.Empty<double>();
        set { if (_rare != null || !ReferenceEquals(value, Array.Empty<double>())) Rare.Envelope = value; }
    }

    public double[] YVector
    {
        get { var rare = Rare; return rare.YVector ?? Made(ref rare.YVector, new double[3]); }
        set { if (value != null || _rare != null) Rare.YVector = value; }
    }

    public List<double[]> InnerLoops
    {
        get { var rare = Rare; return rare.InnerLoops ?? Made(ref rare.InnerLoops, new()); }
        set { if (value != null || _rare != null) Rare.InnerLoops = value; }
    }

    /// <summary>Explicit inner boundary rings (holes) of a schema-decoded face.</summary>
    public List<List<double[]>>? InnerVertices
    {
        get => _rare?.InnerVertices;
        set { if (value != null || _rare != null) Rare.InnerVertices = value; }
    }

    public List<double[]>? FirstSourceLoop
    {
        get => _rare?.FirstSourceLoop;
        init { if (value != null || _rare != null) Rare.FirstSourceLoop = value; }
    }

    /// <summary>All the loops of the serialized Face in the order the file lists them (the first one is <see cref="FirstSourceLoop"/>),
    /// the same list for every region the Face was split into; null when the loops were not read in order.</summary>
    public IReadOnlyList<List<double[]>>? SourceLoops
    {
        get => _rare?.SourceLoops;
        init { if (value != null || _rare != null) Rare.SourceLoops = value; }
    }

    /// <summary>An independently closed containing cycle recovered from the same authored
    /// edge graph. Kept separate so incomplete/notched topology does not replace the primary
    /// decoded face; consumers may use it only after validating the owning solid.</summary>
    public List<double[]>? AlternativeOuterVertices
    {
        get => _rare?.AlternativeOuterVertices;
        set { if (value != null || _rare != null) Rare.AlternativeOuterVertices = value; }
    }

    public double[]? MeshPlaneEnvelopeCorners
    {
        get => _rare?.MeshPlaneEnvelopeCorners;
        set { if (value != null || _rare != null) Rare.MeshPlaneEnvelopeCorners = value; }
    }

    /// <summary>The circular Edges (cylinder meets this plane square to its axis) on the boundary of a planar face, with the
    /// stored parameter span a profile arc is sampled over.</summary>
    public IReadOnlyList<Arc>? MeshArcs
    {
        get => _rare?.MeshArcs;
        set { if (value != null || _rare != null) Rare.MeshArcs = value; }
    }

    /// <summary>The area of the serialized planar Face (RvtIO.Geometry.Meshing.FaceArea), the same for every
    /// region of the Face; set only for a Face with a curved Edge, whose quadrature differs from the polygon area.</summary>
    public double? QuadratureArea
    {
        get => _rare?.QuadratureArea;
        set { if (value != null || _rare != null) Rare.QuadratureArea = value; }
    }

    /// <summary>The z of the unit normal of a planar face as the file orients it (the surface normal, turned by the flags of
    /// the face); null when the flags were not read. XVector follows the winding of the ring, which can run either way.</summary>
    public double? FileNormalZ
    {
        get => _rare?.FileNormalZ;
        init { if (value != null || _rare != null) Rare.FileNormalZ = value; }
    }

    /// <summary>Serialized frame axes of the planar surface this face lies on (the plane's u/v directions).</summary>
    public double[]? PlaneX
    {
        get => _rare?.PlaneX;
        init { if (value != null || _rare != null) Rare.PlaneX = value; }
    }

    public double[]? PlaneY
    {
        get => _rare?.PlaneY;
        init { if (value != null || _rare != null) Rare.PlaneY = value; }
    }

    /// <summary>The surface a patch of a curved face lies on, read only where the faces are to be shown round (a family file);
    /// null for every other face, and for a surface that is not read.</summary>
    public ExactSurface? Surface
    {
        get => _rare?.Surface;
        set { if (value != null || _rare != null) Rare.Surface = value; }
    }

    /// <summary>The points the file stores on the edges of this face, placed on its surface, for a face that lies beyond the serialized
    /// box of its representation though all of these points lie within it (the patches of a curved face bulge past the chords of its
    /// edges); null for every other face.</summary>
    public List<double[]>? StoredPoints
    {
        get => _rare?.StoredPoints;
        set { if (value != null || _rare != null) Rare.StoredPoints = value; }
    }

    public GRepFace() { }

    // The copy of a 'with' expression: every field, and the rare ones in an object of its own, so that a value given to the
    // copy is not given to the face it was copied from.
    protected GRepFace(GRepFace original)
    {
        RenderStyleId = original.RenderStyleId;
        Orient = original.Orient;
        _origin = original._origin;
        _xVector = original._xVector;
        Vertices = original.Vertices;
        AnalyticCylinderOrigin = original.AnalyticCylinderOrigin;
        AnalyticCylinderAxis = original.AnalyticCylinderAxis;
        AnalyticCylinderReferenceDirection = original.AnalyticCylinderReferenceDirection;
        AnalyticCylinderRadius = original.AnalyticCylinderRadius;
        MeshEdgeBounds = original.MeshEdgeBounds;
        CurvedSurface = original.CurvedSurface;
        PlaneSurface = original.PlaneSurface;
        SourceFace = original.SourceFace;
        GeometryNode = original.GeometryNode;
        NodeOrder = original.NodeOrder;
        GeometryStyle = original.GeometryStyle;
        GInfoFlags = original.GInfoFlags;
        GInfoTag = original.GInfoTag;
        SurfaceRegions = original.SurfaceRegions;
        ExcludedFromTopPlan = original.ExcludedFromTopPlan;
        ModelPattern = original.ModelPattern;
        PolygonMesh = original.PolygonMesh;
        PolyMeshStyle = original.PolyMeshStyle;
        _rare = original._rare?.Copy();
    }

    // Two faces are equal as two records with these fields would be: values by value, arrays and lists by identity.
    public virtual bool Equals(GRepFace? other) =>
        other is not null && EqualityContract == other.EqualityContract
        && RenderStyleId == other.RenderStyleId && Orient == other.Orient
        && ReferenceEquals(_origin, other._origin) && ReferenceEquals(_xVector, other._xVector) && ReferenceEquals(Vertices, other.Vertices)
        && ReferenceEquals(AnalyticCylinderOrigin, other.AnalyticCylinderOrigin) && ReferenceEquals(AnalyticCylinderAxis, other.AnalyticCylinderAxis)
        && ReferenceEquals(AnalyticCylinderReferenceDirection, other.AnalyticCylinderReferenceDirection)
        && AnalyticCylinderRadius.Equals(other.AnalyticCylinderRadius) && ReferenceEquals(MeshEdgeBounds, other.MeshEdgeBounds)
        && CurvedSurface == other.CurvedSurface && PlaneSurface == other.PlaneSurface && SourceFace == other.SourceFace
        && GeometryNode == other.GeometryNode && NodeOrder == other.NodeOrder && GeometryStyle == other.GeometryStyle
        && GInfoFlags == other.GInfoFlags && GInfoTag == other.GInfoTag
        && ReferenceEquals(SurfaceRegions, other.SurfaceRegions) && ExcludedFromTopPlan == other.ExcludedFromTopPlan
        && Equals(ModelPattern, other.ModelPattern) && PolygonMesh == other.PolygonMesh && PolyMeshStyle == other.PolyMeshStyle
        && RareFields.Same(_rare, other._rare);

    public override int GetHashCode() => HashCode.Combine(SourceFace, GeometryNode, NodeOrder, RenderStyleId, GInfoFlags, GInfoTag);
}

/// <summary>A circular Edge as the file stores it: the circle (centre, unit X and Y, radius, in feet) and the parameters of its two
/// ends. A point is <c>Centre + Radius * (cos(t) * X + sin(t) * Y)</c>; a profile sampler takes <c>ceil(|Last - First| /
/// (pi / 16))</c> equal steps over the stored span. <c>Edge</c> is the handle
/// of the Edge it belongs to.</summary>
internal sealed record Arc(double[] Centre, double[] X, double[] Y, double Radius, double First, double Last, uint Edge = 0)
{
    /// <summary>The same arc in another frame: <paramref name="point"/> maps the centre, <paramref name="vector"/> the two axes (a proper
    /// rotation), <paramref name="scale"/> the radius.</summary>
    public Arc Transformed(Func<double[], double[]> point, Func<double[], double[]> vector, double scale) =>
        new(point(Centre), vector(X), vector(Y), Radius * scale, First, Last);

    public double[] UnitAt(double t) =>
    [
        Math.Cos(t) * X[0] + Math.Sin(t) * Y[0],
        Math.Cos(t) * X[1] + Math.Sin(t) * Y[1],
        Math.Cos(t) * X[2] + Math.Sin(t) * Y[2],
    ];

    public double[] At(double t) =>
    [
        Centre[0] + Radius * (Math.Cos(t) * X[0] + Math.Sin(t) * Y[0]),
        Centre[1] + Radius * (Math.Cos(t) * X[1] + Math.Sin(t) * Y[1]),
        Centre[2] + Radius * (Math.Cos(t) * X[2] + Math.Sin(t) * Y[2]),
    ];
}

internal record GRepSolid
{
    public List<int> FaceIndices { get; set; } = new();
    public bool IsClosed { get; set; }
}
