using RvtIO.Parsing;

namespace RvtIO.Model
{
    /// <summary>
    /// Parsed geometry representation from GRep blocks (classIdx &amp; 0xFFFF == 0x07D7).
    /// Mirrors the Geometry/Face/Edge hierarchy of Revit's geometry model.
    /// </summary>
    public class GeometryData
    {
        /// <summary>A geometry with every value of this one, whose lists are shared with it: a caller that changes one replaces it
        /// by a list of its own. The faces are read first, so that a geometry left to demand is the one that is copied.</summary>
        internal GeometryData ShallowCopy()
        {
            _ = Faces;
            return (GeometryData)MemberwiseClone();
        }

        /// <summary>GStyle element ID (material/graphics style reference).</summary>
        public int GStyleElemId { get; set; }

        /// <summary>Flags from GInfoBlob header.</summary>
        public uint Flags { get; set; }

        /// <summary>Outer bounding box [minX, minY, minZ, maxX, maxY, maxZ] in feet.</summary>
        public double[]? BoundingBox { get; set; }

        /// <summary>The m_bbox of the root representation (feet, in the frame of the geometry), which may exceed the tight box.</summary>
        internal double[]? RootBoundingBox { get; set; }

        private IReadOnlyList<GeoFace>? storedFaces;
        private (int BoundaryCount, bool Taken, bool Untaken, bool OnlyUnfilled, bool FewCylinderFaces) storedFaceFacts;

        /// <summary>List of geometry nodes (GGroups containing faces/edges).</summary>
        public List<GeoFace> Faces
        {
            get
            {
                if (storedFaces is { } stored)
                {
                    _faces = stored.ToList();
                    storedFaces = null;
                    return _faces;
                }
                return Volatile.Read(ref _facesOnDemand) == null ? _faces : BuildFacesOnDemand();
            }
            set
            {
                storedFaces = null;
                if (Volatile.Read(ref _facesOnDemand) is not { } build) { _faces = value; return; }
                // behind a reader that is building the faces left to demand, so that the list set here is the one that stays
                lock (build)
                {
                    // the lists that were dropped with the faces come back first: they are not what the caller sets
                    if (_restOnDemand && ReferenceEquals(Volatile.Read(ref _facesOnDemand), build)) build();
                    _faces = value;
                    _factsOnDemand = null;
                    Volatile.Write(ref _facesOnDemand, null);
                }
            }
        }

        private List<GeoFace> _faces = new();
        private Func<List<GeoFace>>? _facesOnDemand;
        private FaceFacts? _factsOnDemand;

        /// <summary>What a reader learns of the faces without reading them: their number, whether one belongs to a taken Geometry
        /// node, whether none of them is filled, and the single closed shell they bound.</summary>
        internal sealed record FaceFacts(int Count, bool AnyTakenNode, bool OnlyUnfilled, RvtIO.Parsing.SolidQuantities.Shell? Shell)
        {
            /// <summary>False when the shell was not measured before the faces were dropped: a reader that asks for it has the
            /// faces built and measures them.</summary>
            internal bool ShellMeasured { get; init; } = true;
        }

        /// <summary>The facts of the faces while they are left to be built on demand; null when the faces are there.</summary>
        internal FaceFacts? FacesOnDemand => Volatile.Read(ref _facesOnDemand) == null ? null : _factsOnDemand;

        /// <summary>Drops the faces: <paramref name="build"/> gives the same list again when <see cref="Faces"/> is read, and until
        /// then <paramref name="facts"/> answer what the readers on the way to a scene ask of them.</summary>
        internal void LeaveFacesToDemand(FaceFacts facts, Func<List<GeoFace>> build)
        {
            storedFaces = null;
            _factsOnDemand = facts;
            _faces = [];
            Volatile.Write(ref _facesOnDemand, build);
        }

        /// <summary>Drops the faces and, with them, the lists of the decoded block that the geometry holds besides them
        /// (<see cref="InactiveFaces"/>, <see cref="MeshNodes"/>, <see cref="NodeMeasures"/>): <paramref name="rebuild"/> gives the
        /// geometry of the block again, and a read of any of the four takes them from it.</summary>
        internal void LeaveGeometryToDemand(FaceFacts facts, Func<GeometryData?> rebuild)
        {
            _inactiveFaces = null;
            _meshNodes = null;
            _nodeMeasures = null;
            _restOnDemand = true;
            LeaveFacesToDemand(facts, () =>
            {
                // The faces counted before they went are the faces that come back; anything else is a block that did not decode
                // the second time as it did the first, and is not passed off as the geometry.
                if (rebuild() is not { } again || again._faces.Count != facts.Count)
                    throw new InvalidOperationException("The geometry block of an element could not be decoded again to the faces it gave.");
                _inactiveFaces = again._inactiveFaces;
                _meshNodes = again._meshNodes;
                _nodeMeasures = again._nodeMeasures;
                return again._faces;
            });
        }

        // Set when the three lists below were dropped with the faces; they are there again once the faces are. A list set by a
        // caller while they are dropped stays: the dropped ones come back first.
        private bool _restOnDemand;
        private List<GeoFace>? _inactiveFaces;
        private List<RvtIO.Parsing.GeometryNode>? _meshNodes;
        private List<RvtIO.Parsing.MeshNodeMeasure>? _nodeMeasures;

        private void BuildRestOnDemand()
        {
            if (_restOnDemand && Volatile.Read(ref _facesOnDemand) != null) BuildFacesOnDemand();
        }

        private List<GeoFace> BuildFacesOnDemand()
        {
            var build = Volatile.Read(ref _facesOnDemand);
            if (build == null) return _faces;
            // one reader builds, the others wait for its list
            lock (build)
            {
                if (ReferenceEquals(Volatile.Read(ref _facesOnDemand), build))
                {
                    _faces = build();
                    _factsOnDemand = null;
                    Volatile.Write(ref _facesOnDemand, null);
                }
            }
            return _faces;
        }

        internal IReadOnlyList<GeoFace> ReadFaces => storedFaces ?? Faces;

        /// <summary>The faces for one look: those of a whole placement left to demand are built and stay left to demand.</summary>
        internal IReadOnlyList<GeoFace> PeekFaces() =>
            _restOnDemand || Volatile.Read(ref _facesOnDemand) is not { } build ? ReadFaces : build();

        // Give readers fast indexed access without replacing the archive with a resident list.
        internal IReadOnlyList<GeoFace> SnapshotFaces()
        {
            if (storedFaces is not { } stored) return Faces;
            var snapshot = new List<GeoFace>(stored.Count);
            snapshot.AddRange(stored);
            return snapshot;
        }

        // A circular extrusion needs at least three sides with an analytic radius.
        // Only reject a list whose original faces we counted when archiving it.
        internal bool HasTooFewCylinderFaces => storedFaces != null && storedFaceFacts.FewCylinderFaces;

        internal int BoundaryFaceCount => storedFaces == null
            ? Faces?.Count(HasOuterBoundary) ?? 0
            : storedFaceFacts.BoundaryCount;

        internal bool HasTakenFaceNode => storedFaces != null ? storedFaceFacts.Taken
            : FacesOnDemand?.AnyTakenNode ?? ReadFaces.Any(face => face.HasTakenNode);

        /// <summary>Whether what is drawn of the faces depends on whether those of untaken nodes are left out.</summary>
        internal bool HasUntakenFaceNode => storedFaces != null ? storedFaceFacts.Untaken
            : ReadFaces.Any(face => face.DisplayFace.GeometryNode < 0 || face.DisplayFace.VoidFormForUntakenNode);

        internal bool HasOnlyUnfilledFaces => storedFaces != null ? storedFaceFacts.OnlyUnfilled
            : FacesOnDemand is { } left ? left.Count > 0 && left.OnlyUnfilled
            : ReadFaces is { Count: > 0 } faces && faces.All(ProductRules.IsUnfilledFace);

        internal void ArchiveFaces(Func<List<GeoFace>, IReadOnlyList<GeoFace>> store)
        {
            if (storedFaces != null || FacesOnDemand != null || _faces is not { Count: > 0 } faces) return;
            storedFaces = store(faces);
            int boundaries = 0, cylinders = 0;
            bool taken = false, untaken = false, onlyUnfilled = true;
            foreach (var face in faces)
            {
                if (HasOuterBoundary(face)) boundaries++;
                if (face.AnalyticCylinderRadius > 0) cylinders++;
                taken |= face.HasTakenNode;
                untaken |= face.DisplayFace.GeometryNode < 0 || face.DisplayFace.VoidFormForUntakenNode;
                onlyUnfilled = onlyUnfilled && ProductRules.IsUnfilledFace(face);
            }
            storedFaceFacts = (boundaries, taken, untaken, onlyUnfilled, cylinders < 3);
            _faces = [];
        }

        // Every face of a whole placement has an outer boundary and retains its source slot.
        internal void ArchiveWholePlacement(IReadOnlyList<GeoFace> pages, FaceFacts facts, bool untaken)
        {
            if (storedFaces != null || FacesOnDemand != null || _faces.Count != 0 || pages.Count != facts.Count)
                throw new InvalidOperationException("Invalid face list for an archived placement.");
            storedFaces = pages;
            storedFaceFacts = (facts.Count, facts.AnyTakenNode, untaken, facts.OnlyUnfilled, false);
        }

        private static bool HasOuterBoundary(GeoFace face) => face.OuterVertices is { Count: >= 3 };

        /// <summary>Classifier-only faces: no boundary and no rendered geometry.</summary>
        internal List<GeoFace>? InactiveFaces { get { BuildRestOnDemand(); return _inactiveFaces; } set { BuildRestOnDemand(); _inactiveFaces = value; } }

        /// <summary>The Geometry nodes written as triangle sets, in the frame of <see cref="Faces"/> (see GRepParserV2.BuildNodes).</summary>
        internal List<RvtIO.Parsing.GeometryNode>? MeshNodes
        {
            get
            {
                BuildRestOnDemand();
                return _meshNodesOnDemand is { } restore ? RestoredMeshNodes(restore) : _meshNodes;
            }
            set
            {
                BuildRestOnDemand();
                _meshNodesOnDemand = null;
                _restoredMeshNodes = null;
                _meshNodes = value;
            }
        }

        // The nodes of a built element that went to the export scratch: read back when the exporter asks for them, and kept only
        // while something still holds the list it was given.
        private Func<List<RvtIO.Parsing.GeometryNode>>? _meshNodesOnDemand;
        private WeakReference<List<RvtIO.Parsing.GeometryNode>>? _restoredMeshNodes;
        private int _storedMeshNodeCount;

        private List<RvtIO.Parsing.GeometryNode> RestoredMeshNodes(Func<List<RvtIO.Parsing.GeometryNode>> restore)
        {
            lock (restore)
            {
                if (_restoredMeshNodes?.TryGetTarget(out var nodes) == true) return nodes;
                nodes = restore();
                _restoredMeshNodes = new(nodes);
                return nodes;
            }
        }

        /// <summary>Moves the mesh nodes to the export scratch once the faces went there: the nodes hold the face topology the
        /// exporter meshes, the largest part of a built element. <paramref name="store"/> gives a way to read them back, or null
        /// when it cannot keep them, and then they stay.</summary>
        internal void ArchiveMeshNodes(Func<List<RvtIO.Parsing.GeometryNode>, Func<List<RvtIO.Parsing.GeometryNode>>?> store)
        {
            if (storedFaces == null || _restOnDemand || _meshNodesOnDemand != null || _meshNodes is not { Count: > 0 } nodes) return;
            if (store(nodes) is not { } restore) return;
            _meshNodesOnDemand = restore;
            _storedMeshNodeCount = nodes.Count;
            _meshNodes = null;
        }

        private MeshNodeSummary[]? sceneMeshNodes;

        private readonly record struct MeshNodeSummary(int Node, bool Curved,
            (double Area, double Volume)? Measures, int[]? Markers);

        internal int MeshNodeCount => _meshNodesOnDemand != null ? _storedMeshNodeCount : MeshNodes?.Count ?? sceneMeshNodes?.Length ?? 0;

        // The scene tessellates the polygons. Keep the analytic node facts used to compute element properties.
        // The placements of a symbol have the same markers: with shared they hold one array.
        internal void KeepSceneMeshNodeFacts(SharedTopology? shared = null)
        {
            int[] Share(int[] markers) => shared?.Markers.Share(markers) ?? markers;
            if (MeshNodes is not { Count: > 0 } nodes) return;
            sceneMeshNodes = nodes.Select(node => new MeshNodeSummary(node.Node,
                node.Faces.Any(face => face.SurfaceKind != RvtIO.Geometry.Meshing.SurfaceKind.Plane),
                node.SourceMeasures, node.SourceMeasures.HasValue ? Share(node.Faces.Select(face => (int)face.Marker).ToArray()) : null)).ToArray();
            MeshNodes = null;
        }

        /// <summary>The topology of built scene elements that is only read from there on: the placements of a symbol have the same
        /// solids, node measures and node facts, and hold one object for them.</summary>
        internal sealed class SharedTopology
        {
            internal readonly RvtIO.Internal.SharedArrays Markers = new();
            private readonly System.Collections.Concurrent.ConcurrentDictionary<List<GeoBrepSolid>, List<GeoBrepSolid>> solids = new(
                Content<List<GeoBrepSolid>, GeoBrepSolid>((x, y) => x.IsClosed == y.IsClosed && x.FaceIndices.SequenceEqual(y.FaceIndices), SolidHash));
            private readonly System.Collections.Concurrent.ConcurrentDictionary<List<RvtIO.Parsing.MeshNodeMeasure>, List<RvtIO.Parsing.MeshNodeMeasure>> measures = new(
                Content<List<RvtIO.Parsing.MeshNodeMeasure>, RvtIO.Parsing.MeshNodeMeasure>((x, y) => x.Node == y.Node && Same(x.Area, y.Area)
                    && Same(x.Volume, y.Volume) && ReferenceEquals(x.SourceFaces, y.SourceFaces), item => HashCode.Combine(item.Node, item.Area, item.Volume)));
            private readonly System.Collections.Concurrent.ConcurrentDictionary<MeshNodeSummary[], MeshNodeSummary[]> nodes = new(
                Content<MeshNodeSummary[], MeshNodeSummary>((x, y) => x.Node == y.Node && x.Curved == y.Curved
                    && ReferenceEquals(x.Markers, y.Markers) && x.Measures.HasValue == y.Measures.HasValue
                    && Same(x.Measures.GetValueOrDefault().Area, y.Measures.GetValueOrDefault().Area)
                    && Same(x.Measures.GetValueOrDefault().Volume, y.Measures.GetValueOrDefault().Volume),
                    item => HashCode.Combine(item.Node, item.Curved, item.Measures.GetValueOrDefault().Area)));

            /// <summary>Gives <paramref name="body"/> the topology of an earlier body with the same content.</summary>
            internal void Share(GeometryData body)
            {
                if (body.BrepSolids is { Count: > 0 } own) body.BrepSolids = solids.GetOrAdd(own, own);
                if (body.NodeMeasures is { Count: > 0 } measured) body.NodeMeasures = measures.GetOrAdd(measured, measured);
                if (body.sceneMeshNodes is { Length: > 0 } facts) body.sceneMeshNodes = nodes.GetOrAdd(facts, facts);
            }

            private static int SolidHash(GeoBrepSolid solid)
            {
                var faces = solid.FaceIndices;
                int count = faces.Count;
                int first = count == 0 ? 0 : faces[0];
                var code = new HashCode();
                code.Add(solid.IsClosed);
                code.Add(count);
                code.Add(first);
                // Encode deviations from the implied run. A list with the same indices as a run must hash identically.
                if (!faces.IsRun)
                    for (int i = 1; i < count; i++)
                    {
                        int face = faces[i];
                        if (face == unchecked(first + i)) continue;
                        code.Add(i);
                        code.Add(face);
                    }
                return code.ToHashCode();
            }

            // 0 and -0 are two numbers here.
            private static bool Same(double x, double y) => BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y);

            private static EqualityComparer<TList> Content<TList, T>(Func<T, T, bool> same, Func<T, int> hash) where TList : class, IReadOnlyList<T> =>
                EqualityComparer<TList>.Create(
                    (x, y) =>
                    {
                        if (ReferenceEquals(x, y)) return true;
                        if (x == null || y == null || x.Count != y.Count) return false;
                        for (int i = 0; i < x.Count; i++)
                            if (!same(x[i], y[i])) return false;
                        return true;
                    },
                    list =>
                    {
                        var code = new HashCode();
                        for (int i = 0; i < list.Count; i++) code.Add(hash(list[i]));
                        return code.ToHashCode();
                    });
        }

        internal bool TryGetMeshNodeMeasures(int node, IEnumerable<uint> markers, out (double Area, double Volume) measures)
        {
            if (sceneMeshNodes != null)
            {
                foreach (var summary in sceneMeshNodes)
                {
                    if (summary.Node != node) continue;
                    if (summary.Measures is { } source && markers.ToHashSet().SetEquals(summary.Markers!.Select(marker => (uint)marker)))
                    {
                        measures = source;
                        return true;
                    }
                    break;
                }
            }
            else if (MeshNodes?.FirstOrDefault(item => item.Node == node) is { SourceMeasures: { } source } original
                && markers.ToHashSet().SetEquals(original.Faces.Select(face => (uint)face.Marker)))
            {
                measures = source;
                return true;
            }
            measures = default;
            return false;
        }

        /// <summary>The surface integrals of the Geometry nodes (see GRepData.NodeMeasures), under the node ids of <see cref="Faces"/>.</summary>
        internal List<RvtIO.Parsing.MeshNodeMeasure>? NodeMeasures { get { BuildRestOnDemand(); return _nodeMeasures; } set { BuildRestOnDemand(); _nodeMeasures = value; } }

        /// <summary>A Geometry node written as a triangle set has a face that is not a plane (a round end, a hole): the body is the face meshes,
        /// whatever the dense polygons of the planar faces close into.</summary>
        internal bool HasCurvedFace(IReadOnlyCollection<int>? nodes = null) => sceneMeshNodes != null
            ? sceneMeshNodes.Any(node => node.Curved && (nodes == null || nodes.Contains(node.Node)))
            : MeshNodes?.Any(node => (nodes == null || nodes.Contains(node.Node))
                && node.Faces.Any(face => face.SurfaceKind != RvtIO.Geometry.Meshing.SurfaceKind.Plane)) == true;

        /// <summary>List of edges with 3D coordinates.</summary>
        public List<GeoEdge>? Edges { get; set; }

        internal List<RvtIO.Internal.ViewFacingLine>? ViewFacingLines { get; set; }

        /// <summary>Unique vertices [x, y, z] in feet, deduplicated across all faces.</summary>
        public List<double[]>? Vertices { get; set; }

        /// <summary>Extruded solids (e.g. wall extrusions). Computed from bbox + width param.</summary>
        public List<GeoSolid>? Solids { get; set; }

        /// <summary>Topological BRep shells decoded directly from Revit geometry. Face
        /// indices refer to <see cref="Faces"/>; separate shells are separate solids.</summary>
        public List<GeoBrepSolid>? BrepSolids { get; set; }

        /// <summary>
        /// 3x4 transform matrix [r00,r01,r02,tx, r10,r11,r12,ty, r20,r21,r22,tz]
        /// from local to world coordinates. Null if identity or not found.
        /// </summary>
        public double[]? Transform { get; set; }

        /// <summary>Nested family-symbol geometry references retained from GInstance
        /// nodes. The transform maps the referenced symbol's local coordinates into this
        /// representation's coordinate system.</summary>
        public List<GeoInstance>? Instances { get; set; }

        /// <summary>Top-level GInstance nodes whose transformed symbol faces make up this
        /// element's complete face list. Used by the IFC writer to retain the native
        /// representation-map structure instead of duplicating the expanded mesh.</summary>
        internal List<GeoInstance>? ExactMappedInstances { get; set; }

        /// <summary>A symbol placed into this geometry was cut by the tight box of the owning GRep, or left out because it lay
        /// outside it (ElementBuilder.ClipGeometryToBounds): the faces are not the placed symbols as they are.</summary>
        internal bool PlacedSymbolClipped { get; set; }

        /// <summary>A component placed at a rescaled placement was replaced by its tight box (ElementBuilder.ScaledComponentFaceBudget).</summary>
        internal bool PlacedSymbolBox { get; set; }

        /// <summary>A GInstance of this geometry, or of a symbol it places at any depth, placed nothing: its symbol has no
        /// geometry.</summary>
        internal bool UnresolvedSymbol { get; set; }

        /// <summary>Faces of this geometry, or of the symbols placed into it, that are left out because the triangulation of their
        /// trim loops ran out of its work budget: they have no polygon in <see cref="Faces"/>, so the geometry is partial.</summary>
        internal int UntriangulatedFaces { get; set; }

        /// <summary>Number of stored GFace and Edge objects in the GRep block this geometry was
        /// built from (null when the block's object graph was not walked). Such node counts of a family instance's
        /// geometry are compared with its symbol's to decide whether the
        /// instance carries a geometry of its own.</summary>
        internal (int Faces, int Edges)? StoredNodeSummary { get; set; }

        /// <summary>Number of stored Geometry (solid) objects of the same block; null when the object graph was not walked.
        /// The solids of a family instance's geometry and of its symbol's are counted as well.</summary>
        internal int? StoredSolids { get; set; }

        /// <summary>Geometry nodes of the block that are exported as solids and that have no polygon in <see cref="Faces"/>: a
        /// node of display surfaces only, or a node whose polygons all duplicate those of another node (identical solids
        /// in two nodes). Each has the graphics style of the node and the dominant material of its faces (0 for none);
        /// they only count as pieces of the product's material list.</summary>
        internal List<(int Node, int Style, int RenderStyleId)>? GhostNodes { get; set; }

        /// <summary>Object count per serialized class id of the same block; kept only while RVTIO_TYPEKEY_DIAG is set.</summary>
        internal Dictionary<ushort, int>? StoredClassCounts { get; set; }
    }

    /// <summary>A placed copy of a symbol geometry.</summary>
    public class GeoInstance
    {
        /// <summary>The id of the symbol that is placed.</summary>
        public int SymbolId { get; set; }
        /// <summary>The 12 values of the placement transform: the 3x3 matrix row by row, then the translation, so a point p of the
        /// symbol maps to (t[9] + p.X t[0] + p.Y t[1] + p.Z t[2], t[10] + p.X t[3] + ..., t[11] + p.X t[6] + ...) and the basis vectors are the
        /// columns (see <see cref="RvtIO.Meshes.MeshTransform.FromRowMajor"/>).</summary>
        public PlacementMatrix Transform { get; set; } = PlacementMatrix.Zero;

        /// <summary>Where the GInstance stands among the nodes of its GRep in the depth-first walk (internal order key).</summary>
        internal long NodeOrder { get; set; }
    }

    /// <summary>A planar face defined by origin + two direction vectors.</summary>
    public class GeoFace
    {
        /// <summary>Creates a face with zeroed plane vectors.</summary>
        public GeoFace() : this(new double[3], new double[3])
        {
            _xVector = new double[3];
            _yVector = new double[3];
        }

        internal GeoFace(double[] origin, double[] normal, bool includePlaneAxes = true)
        {
            _origin = origin;
            Normal = normal;
            _xVector = includePlaneAxes ? DeferredAxis : [];
            _yVector = includePlaneAxes ? DeferredAxis : [];
        }

        // Faces are the most numerous objects of a document. Few of them hold what a planar face of the file carries besides
        // its polygon, or the envelope, the area, the inner loops and the edge indices that only a face made by a caller
        // has: a face holds those in an object of its own, made when the first of them is given a value, and the other
        // faces are that much smaller. What every placed face is given (the mesh marker, the nested material) stays here.
        private RareFields? _rare;
        private RareFields Rare => _rare ?? Interlocked.CompareExchange(ref _rare, new RareFields(), null) ?? _rare!;

        private sealed class RareFields
        {
            public double[]? Envelope;
            public double? Area;
            public List<double[]>? InnerLoops;
            public List<List<double[]>>? InnerVertices;
            public List<double[]>? AlternativeOuterVertices;
            public double[]? MeshPlaneEnvelopeCorners;
            public IReadOnlyList<RvtIO.Internal.Arc>? MeshArcs;
            public double? QuadratureArea;
            public double[]? PlaneXAxis, PlaneYAxis;
            public IReadOnlyList<double[]>? FirstSourceLoop;
            public IReadOnlyList<List<double[]>>? SourceLoops;
            public List<int>? EdgeIndices;
            public RvtIO.Internal.ExactSurface? Surface;
            public List<double[]>? StoredPoints;
            public GeoFace? DrawnDuplicate;

            internal RareFields Copy() => (RareFields)MemberwiseClone();
        }

        /// <summary>The curved surface of the file a patch lies on; read only for the faces of a family document.</summary>
        internal RvtIO.Internal.ExactSurface? Surface
        {
            get => _rare?.Surface;
            set { if (value != null || _rare != null) Rare.Surface = value; }
        }

        /// <summary>The points the file stores on the edges of this face, in the frame of the vertices, for a face that lies beyond the box
        /// of its representation though all of these points lie within it; null for every other face.</summary>
        internal List<double[]>? StoredPoints
        {
            get => _rare?.StoredPoints;
            set { if (value != null || _rare != null) Rare.StoredPoints = value; }
        }

        /// <summary>A face with every value of this one: giving the copy a value leaves this face as it is.</summary>
        internal GeoFace Copy()
        {
            var copy = (GeoFace)MemberwiseClone();
            copy._rare = _rare?.Copy();
            return copy;
        }

        internal GeoFace(double[] origin, double[] xVector, double[] yVector, double[] normal)
        {
            _origin = origin;
            Normal = normal;
            _xVector = xVector;
            _yVector = yVector;
        }

        // Placed polygon faces expose writable zero axes, which a mesh export rarely reads.
        internal static readonly double[] DeferredAxis = new double[0];
        internal double[] StoredXVector => Volatile.Read(ref _xVector);
        internal double[] StoredYVector => Volatile.Read(ref _yVector);
        private double[] _xVector;
        private double[] _yVector;

        private static double[] GetAxis(ref double[] field)
        {
            var axis = Volatile.Read(ref field);
            if (!ReferenceEquals(axis, DeferredAxis)) return axis;
            var zero = new double[3];
            var previous = Interlocked.CompareExchange(ref field, zero, DeferredAxis);
            return ReferenceEquals(previous, DeferredAxis) ? zero : previous;
        }

        // A saved direction filter excludes this face along the vertical axis of its current frame.
        internal bool ExcludedFromTopPlan { get; set; }

        /// <summary>GFace.m_renderStyleId: the material element id of the face (internal; not serialized).</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal int? RenderStyleId { get; set; }
        internal RvtIO.Internal.ModelFacePattern? ModelPattern { get; set; }
        internal IReadOnlyList<RvtIO.Internal.SurfaceMaterialRegion>? SurfaceRegions { get; set; }

        /// <summary>Plane origin [x, y, z] in feet.</summary>
        public double[] Origin
        {
            get => GetAxis(ref _origin);
            set => Volatile.Write(ref _origin, value);
        }

        private double[] _origin;

        /// <summary>Plane X direction vector [x, y, z].</summary>
        public double[] XVector
        {
            get => GetAxis(ref _xVector);
            set => Volatile.Write(ref _xVector, value);
        }

        /// <summary>Plane Y direction vector [x, y, z].</summary>
        public double[] YVector
        {
            get => GetAxis(ref _yVector);
            set => Volatile.Write(ref _yVector, value);
        }

        /// <summary>Normal = XVector x YVector (computed).</summary>
        public double[] Normal { get; set; }

        /// <summary>2D envelope of the face in parametric space [minU, minV, maxU, maxV].</summary>
        public double[]? Envelope
        {
            get => _rare?.Envelope;
            set { if (value != null || _rare != null) Rare.Envelope = value; }
        }

        /// <summary>Net face area in ft^2 = envelope area minus inner-loop (opening) areas.</summary>
        public double? Area
        {
            get => _rare?.Area;
            set { if (value != null || _rare != null) Rare.Area = value; }
        }

        /// <summary>Inner loop envelopes (openings/holes). Each = [minU, minV, maxU, maxV].</summary>
        public List<double[]>? InnerLoops
        {
            get => _rare?.InnerLoops;
            set { if (value != null || _rare != null) Rare.InnerLoops = value; }
        }

        /// <summary>Outer boundary vertices [x,y,z] computed from envelope + plane. 4 corners CCW.</summary>
        public List<double[]>? OuterVertices { get; set; }

        /// <summary>Inner loop (opening) vertices. Each list = 4 corners CCW for one opening.</summary>
        public List<List<double[]>>? InnerVertices
        {
            get => _rare?.InnerVertices;
            set { if (value != null || _rare != null) Rare.InnerVertices = value; }
        }

        /// <summary>Alternative containing cycle from the same exact GRep edge graph.
        /// Internal because it is validation input, not an additional rendered face.</summary>
        internal List<double[]>? AlternativeOuterVertices
        {
            get => _rare?.AlternativeOuterVertices;
            set { if (value != null || _rare != null) Rare.AlternativeOuterVertices = value; }
        }

        /// <summary>Serialized analytic-cylinder source for this tessellated patch.
        /// Internal provenance used to recover semantic IFC swept solids without
        /// classifying regular polygon meshes as circles.</summary>
        internal double[]? AnalyticCylinderOrigin { get; set; }
        internal double[]? AnalyticCylinderAxis { get; set; }
        internal double[]? AnalyticCylinderReferenceDirection { get; set; }
        internal double AnalyticCylinderRadius { get; set; }

        /// <summary>Bounds of this source Face's authored Edge points in the same frame as the vertices.</summary>
        internal double[]? MeshEdgeBounds { get; set; }
        internal double[]? MeshPlaneEnvelopeCorners
        {
            get => _rare?.MeshPlaneEnvelopeCorners;
            set { if (value != null || _rare != null) Rare.MeshPlaneEnvelopeCorners = value; }
        }

        /// <summary>The circular edges of a planar face with their stored parameter spans (see <c>Internal.Arc</c>).</summary>
        internal IReadOnlyList<RvtIO.Internal.Arc>? MeshArcs
        {
            get => _rare?.MeshArcs;
            set { if (value != null || _rare != null) Rare.MeshArcs = value; }
        }

        /// <summary>The area of the serialized Face of this region (see GRepFace.QuadratureArea); null: the polygon area.</summary>
        internal double? QuadratureArea
        {
            get => _rare?.QuadratureArea;
            set { if (value != null || _rare != null) Rare.QuadratureArea = value; }
        }

        /// <summary>True for a tessellated patch of a non-planar surface.</summary>
        internal bool CurvedSurface { get; set; }

        /// <summary>Triangle supplied directly by a serialized polygon mesh.</summary>
        internal bool PolygonMesh { get; set; }

        /// <summary>The graphics style (GStyleElem id) of the polygon mesh node of a mesh face; -1 for none.</summary>
        internal int PolyMeshStyle { get; set; } = -1;

        /// <summary>The face lies on a plane surface of the file (GRepFace.PlaneSurface); kept through placing and copying of
        /// the geometry.</summary>
        internal bool PlaneSurface { get; set; }

        /// <summary>The u/v frame axes of the serialized planar surface (the face envelope is evaluated in this frame).</summary>
        internal double[]? PlaneXAxis
        {
            get => _rare?.PlaneXAxis;
            set { if (value != null || _rare != null) Rare.PlaneXAxis = value; }
        }
        internal double[]? PlaneYAxis
        {
            get => _rare?.PlaneYAxis;
            set { if (value != null || _rare != null) Rare.PlaneYAxis = value; }
        }

        /// <summary>Handle of the serialized Face this region came from (0 when unknown); one face per handle.</summary>
        internal uint SourceFace { get; set; }

        /// <summary>The handle of the serialized Face of a face that was placed from a symbol (the placed copies drop <see cref="SourceFace"/>): the
        /// key of the face meshes of the node the face belongs to.</summary>
        internal uint MeshMarker { get; set; }
        internal IReadOnlyList<double[]>? FirstSourceLoop
        {
            get => _rare?.FirstSourceLoop;
            set { if (value != null || _rare != null) Rare.FirstSourceLoop = value; }
        }

        /// <summary>All the loops of the serialized Face this region came from, in the order of the file (shared by the regions of
        /// one Face); the bounds of an IfcFace are written in that order.</summary>
        internal IReadOnlyList<List<double[]>>? SourceLoops
        {
            get => _rare?.SourceLoops;
            set { if (value != null || _rare != null) Rare.SourceLoops = value; }
        }

        /// <summary>The Geometry node that owns the face in its GRep (0 when not known). Each Geometry
        /// node is exported as one solid, however many disjoint shells it holds; ids are unique within one GeometryData.</summary>
        internal int GeometryNode { get; set; }

        /// <summary>Where the Geometry node of the face stands in the depth-first walk of the nodes, nested symbols
        /// inline at their GInstance (0 when not known): the order of the Body items. Not unique across nodes of other
        /// GRep levels beyond the third.</summary>
        internal long NodeOrder { get; set; }

        /// <summary>The graphics style (GStyleElem id) of the Geometry node that owns the face; -1 for none.</summary>
        internal int GeometryStyle { get; set; } = -1;

        /// <summary>GInfo flags of the serialized Face this polygon came from; null for a face placed from a nested symbol
        /// or not read (see <see cref="ProductRules.HasOnlyUnfilledFaces"/>).</summary>
        internal uint? GInfoFlags { get; set; }

        /// <summary>GInfo tag of that face, the number its element's geometry history gives it; meaningful only with
        /// <see cref="GInfoFlags"/>.</summary>
        internal int GInfoTag { get; set; }

        /// <summary>Whether the serialized Face is what a cut left of an earlier state of its solid (see
        /// <see cref="ProductRules.FaceActiveFlag"/>), or the face is a placed copy of such a Face. False for a face whose flags are
        /// not known.</summary>
        internal bool Retired => PlacedFromRetired
            || GInfoFlags is uint flags && (flags & ProductRules.FaceActiveFlag) == 0;

        /// <summary>Whether the visibility bits of its flags hide the face (the body of a curtain wall, the covered ends of its
        /// mullions), or it is a placed copy of such a face.</summary>
        internal bool HiddenByVisibility => PlacedFromHidden
            || GInfoFlags is uint flags && GRepParserV2.IsHiddenInstanceVariant(flags);

        /// <summary>Set on a face placed from a symbol whose Face is <see cref="Retired"/>: a placed copy has no
        /// <see cref="GInfoFlags"/> of its own.</summary>
        internal bool PlacedFromRetired { get; set; }

        /// <summary>Set on a face placed from a symbol whose Face is <see cref="HiddenByVisibility"/>.</summary>
        internal bool PlacedFromHidden { get; set; }

        /// <summary>Fill provenance for placed faces, without giving them the source face's own GInfo flags.</summary>
        internal bool PlacedFromUnfilled { get; set; }

        internal bool KnownUnfilled => PlacedFromUnfilled || ProductRules.IsUnfilledFace(this);

        /// <summary>Whether the face is retired or hidden: no view of Revit draws it.</summary>
        internal bool EarlierState => Retired || HiddenByVisibility;

        // This outline can be drawn by a different source face without changing the face referenced by a solid.
        internal GeoFace? DrawnDuplicate
        {
            get => _rare?.DrawnDuplicate;
            set { if (value != null || _rare != null) Rare.DrawnDuplicate = value; }
        }

        internal GeoFace DisplayFace => DrawnDuplicate ?? this;

        internal bool HasTakenNode => GeometryNode > 0 || DisplayFace.GeometryNode > 0;

        /// <summary>Whether the face belongs to a void form alone (see <see cref="ProductRules.IsVoidFormFace"/>) and is not to be drawn. A
        /// placed copy keeps it, having neither the flags nor the style of its own.</summary>
        internal bool VoidForm { get; set; }

        /// <summary>Set on a <see cref="VoidForm"/> face that a filled face of an untaken node was left out as a repeat of: where the
        /// faces of untaken nodes are drawn, this face is drawn for that one.</summary>
        internal bool VoidFormForUntakenNode { get; set; }

        /// <summary>The material of a face that was placed here from a nested symbol (GInstance); RenderStyleId is
        /// left unset for such faces. The solids of nested instances are collected like the instance's own.</summary>
        internal int? NestedRenderStyleId { get; set; }

        /// <summary>Edge indices belonging to this face.</summary>
        public List<int>? EdgeIndices
        {
            get => _rare?.EdgeIndices;
            set { if (value != null || _rare != null) Rare.EdgeIndices = value; }
        }
    }

    /// <summary>An edge connecting two 3D points.</summary>
    public class GeoEdge
    {
        /// <summary>Creates an edge with two independent zero-valued points.</summary>
        public GeoEdge() : this(new double[3], new double[3]) { }

        internal GeoEdge(double[] start, double[] end) => (Start, End) = (start, end);

        /// <summary>Start point [x, y, z] in feet.</summary>
        public double[] Start { get; set; }

        /// <summary>End point [x, y, z] in feet.</summary>
        public double[] End { get; set; }
    }

    /// <summary>
    /// Extruded solid: a 2D profile swept along a direction.
    /// Used for walls (rectangle profile extruded vertically).
    /// All dimensions in feet.
    /// </summary>
    public class GeoSolid
    {
        /// <summary>Position of the solid base center [x, y, z] in feet.</summary>
        public double[] Position { get; set; } = new double[3];

        /// <summary>Direction of profile X-axis [x, y, z] (wall length direction for walls).</summary>
        public double[] RefDirection { get; set; } = new double[3];

        /// <summary>Extrusion direction [x, y, z] (typically [0,0,1] for walls).</summary>
        public double[] ExtrusionDirection { get; set; } = [0, 0, 1];

        /// <summary>Profile width in feet (along RefDirection - wall length for walls).</summary>
        public double ProfileWidth { get; set; }

        /// <summary>Profile depth in feet (perpendicular to RefDirection - wall thickness for walls).</summary>
        public double ProfileDepth { get; set; }

        /// <summary>Extrusion height in feet.</summary>
        public double ExtrusionHeight { get; set; }

        /// <summary>Rectangular openings cut through this solid.</summary>
        public List<GeoOpening>? Openings { get; set; }
    }

    /// <summary>A connected boundary-representation shell recovered from Revit's GRep.</summary>
    public class GeoBrepSolid
    {
        /// <summary>The indices of the faces of the solid.</summary>
        public FaceIndexList FaceIndices { get; set; } = new();
        /// <summary>Whether the faces close the solid.</summary>
        public bool IsClosed { get; set; }
    }

    /// <summary>
    /// A rectangular opening (void) in a solid element.
    /// Position is relative to the parent solid's local coordinate system.
    /// All dimensions in feet.
    /// </summary>
    public class GeoOpening
    {
        /// <summary>Center position [x, y, z] in feet relative to parent solid origin.</summary>
        public double[] Position { get; set; } = new double[3];

        /// <summary>Opening width in feet (along parent solid RefDirection).</summary>
        public double Width { get; set; }

        /// <summary>Opening height in feet (vertical).</summary>
        public double Height { get; set; }
    }

    /// <summary>
    /// An element location curve in the document's world coordinates, in feet.
    /// </summary>
    public class LocationCurve
    {
        /// <summary>"Line" or "Arc".</summary>
        public string CurveType { get; set; } = "Line";

        // Distinguish an explicit null from an omitted point without allocating a default array on construction.
        private static readonly double[] UnknownEndpoint = new double[0];

        /// <summary>Start point [x, y, z] in feet (world coordinates).</summary>
        public double[] StartPoint
        {
            get => ReferenceEquals(field, UnknownEndpoint) ? null! : field ??= new double[3];
            set => field = value ?? UnknownEndpoint;
        }

        /// <summary>End point [x, y, z] in feet (world coordinates).</summary>
        public double[] EndPoint
        {
            get => ReferenceEquals(field, UnknownEndpoint) ? null! : field ??= new double[3];
            set => field = value ?? UnknownEndpoint;
        }

        /// <summary>Direction vector [x, y, z] (unit, world coordinates). For lines only. The object never changes and can be shared
        /// by many curves; <see cref="DirectionVector.ToArray"/> gives a copy to change.</summary>
        public DirectionVector? Direction { get; set; }

        /// <summary>Curve length in feet.</summary>
        public double Length { get; set; }

        /// <summary>Lines only: origin, direction (not unit) and end parameters of the curve driver the line was built from.</summary>
        internal double[]? DriverOrigin { get => _rare?.DriverOrigin; set { if (Holds(value != null)) _rare.DriverOrigin = value; } }
        internal double[]? DriverDirection { get => _rare?.DriverDirection; set { if (Holds(value != null)) _rare.DriverDirection = value; } }
        internal double[]? DriverEndParams { get => _rare?.DriverEndParams; set { if (Holds(value != null)) _rare.DriverEndParams = value; } }

        /// <summary>For arcs: center point [x, y, z] in feet (world coordinates).</summary>
        public double[]? ArcCenter { get => _rare?.ArcCenter; set { if (Holds(value != null)) _rare.ArcCenter = value; } }

        /// <summary>For arcs: radius in feet.</summary>
        public double? ArcRadius { get => _rare?.ArcRadius; set { if (Holds(value != null)) _rare.ArcRadius = value; } }

        /// <summary>For arcs: the unit X and Y axes of the stored arc and the parameters of its start and end
        /// (<c>Centre + R * (cos t * X + sin t * Y)</c>); the normal of the arc is X x Y.</summary>
        internal double[]? ArcXDirection { get => _rare?.ArcXDirection; set { if (Holds(value != null)) _rare.ArcXDirection = value; } }
        internal double[]? ArcYDirection { get => _rare?.ArcYDirection; set { if (Holds(value != null)) _rare.ArcYDirection = value; } }
        internal double ArcStartParameter { get => _rare?.ArcStartParameter ?? 0; set { if (Holds(true)) _rare.ArcStartParameter = value; } }
        internal double ArcEndParameter { get => _rare?.ArcEndParameter ?? 0; set { if (Holds(true)) _rare.ArcEndParameter = value; } }

        // A drawing has hundreds of thousands of plain lines, which have none of these.
        private Rare? _rare;

        [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(_rare))]
        private bool Holds(bool value)
        {
            if (value) _rare ??= new();
            return _rare != null;
        }

        private sealed class Rare
        {
            internal double[]? DriverOrigin, DriverDirection, DriverEndParams, ArcCenter, ArcXDirection, ArcYDirection;
            internal double? ArcRadius;
            internal double ArcStartParameter, ArcEndParameter;
        }
    }

    /// <summary>
    /// Dimension / constraint geometry decoded from 0x091F blocks.
    /// Revit stores dimensions and dimension-like constraints (OST_Dimensions,
    /// OST_WeakDims, OST_Constraints) as an ordered list of reference points
    /// (the witness-line endpoints). Consecutive points form measured segments;
    /// the distance between them is the dimension value.
    /// </summary>
    public class DimensionData
    {
        /// <summary>Ordered reference points [x, y, z] in feet (world coordinates).</summary>
        public List<double[]> Points { get; set; } = new();

        /// <summary>Measured segment lengths in feet (distance between consecutive points).</summary>
        public List<double> Segments { get; set; } = new();

        /// <summary>
        /// Primary measured value in feet = distance between the first two reference points.
        /// For a single-segment linear dimension this is the dimension value.
        /// </summary>
        public double Value { get; set; }
    }

    /// <summary>
    /// FamilyInstance placement transform in world coordinates.
    /// Equivalent to Revit FamilyInstance.GetTransform().
    /// </summary>
    public class InstanceTransform
    {
        /// <summary>Origin point [x, y, z] in feet (translation component of transform).</summary>
        public double[] Origin { get; set; } = new double[3];

        /// <summary>X basis vector [x, y, z] (first column of rotation matrix).</summary>
        public double[] BasisX { get; set; } = new double[3];

        /// <summary>Y basis vector [x, y, z] (second column of rotation matrix).</summary>
        public double[] BasisY { get; set; } = new double[3];

        /// <summary>Z basis vector [x, y, z] (third column of rotation matrix).</summary>
        public double[] BasisZ { get; set; } = new double[3];

        /// <summary>Family symbol (type) element ID.</summary>
        public int SymbolId { get; set; }
    }
}
