using System.Runtime.InteropServices;
using RvtIO.Internal;
using Pt3 = RvtIO.Geometry.Meshing.Pt3;

namespace RvtIO.Parsing;

/// <summary>
/// Schema-driven decoder for G-tree geometry blocks (classIdx low16 = 0x07D7 GElement). The grammar is
/// documented in the file format notes.
/// </summary>
internal static partial class GRepParserV2
{
    // Geometric approximation target used for analytic and spline surfaces. RVT geometry is stored
    // in feet; 0.25 mm keeps sub-millimetre chord error without tying mesh density to any family,
    // category, or absolute model size.
    private const double TessellationChordToleranceFeet = 0.25 / 304.8;

    /// <summary>
    /// Faces of one representation after which its remaining surfaces are tessellated coarsely.
    /// </summary>
    private const int CoarseTessellationFaceBudget = 100000;

    /// <summary>The block being decoded keeps the stored points of its circular edges (see <see cref="Parse"/>).</summary>
    [ThreadStatic] private static bool t_fineCircularEdges;

    /// <summary>The patches of the curved faces of the block being decoded keep their surfaces (see <see cref="Parse"/>).</summary>
    [ThreadStatic] private static bool t_keepSurfaces;

    [ThreadStatic] private static bool t_coarseTessellation;

    /// <summary>Faces of the geometry being built that were left out because their trim triangulation ran out of its budget.</summary>
    [ThreadStatic] private static int t_untriangulatedFaces;

    private static double ChordTolerance => TessellationChordToleranceFeet * (t_coarseTessellation ? 16 : 1);

    private sealed class DecodeStop : Exception { }
    // A new object for every throw, for the reason given at TfBlockDeserializer.Fail.
    private static DecodeStop Stop => new();

    /// <summary>
    /// Serialized class ids of the Face and Edge objects whose per-block counts feed <see
    /// cref="GRepData.QueueSummary"/>.
    /// </summary>
    internal const ushort GFaceClass = 1589;
    internal const ushort EdgeClass = 1243;
    /// <summary>Class "Geometry" (a GBRep): one stored solid.</summary>
    internal const ushort SolidClass = 2092;

    internal sealed record InstanceRec(
        int SymbolElemId, double[] Transform, int OwnerQueueIndex);

    internal sealed record SheetImagePlacement(int SymbolId, double X, double Y, double ScaleX, double ScaleY);

    internal sealed class Cur
    {
        public byte[] D = [];
        public int Pos, End;
        public int EmptyItems; // inline items read that took no bytes: the length of the block does not limit them
        private int probeEmptyItems;

        /// <summary>Takes back the items without bytes a rolled back probe has counted, until all probes of the block together have
        /// passed ten times the limit of one read. From then on, or once over the limit, the count stays and further probes stop early.</summary>
        internal void ForgetProbeEmptyItems(int before)
        {
            if (EmptyItems > TfBlockDeserializer.MaxEmptyItems || probeEmptyItems > 10 * TfBlockDeserializer.MaxEmptyItems) return;
            probeEmptyItems += EmptyItems - before;
            EmptyItems = before;
        }

        public int ElementId;
        public ushort RootClass;
        public bool Debug;
        public bool NativeWallBody;
        public bool IncludeNonVisible;
        public bool SawDetailCondition; // a node was judged below a detail-level condition
        public List<SheetImagePlacement>? SheetImages;
        public Dictionary<int, ImportedCadGraphic>? ImportedCad;
        public Dictionary<int, (int Face, uint Color, bool Patterned)>? ImportedCadFills;
        public Dictionary<int, ImportedCadGraphic.Grid>? ImportedCadGrids;
        public Dictionary<int, ModelFilter>? ModelFilters;
        public bool? HasRootMappedSource;
        public int BlockStart, BlockEnd; // this block's payload bounds (plane scan)
        public int LastEdgeEnd; // pos after the last decoded Edge
        public List<(ushort Cls, int V)> Queue = new();
        private RingGraph? ringGraph;
        public RingGraph RingGraph => ringGraph ??= new();

        // Collected geometry.
        public int FaceCount; // faces seen (schema-walked)
        public List<uint> FaceOrder = new(); // face handle (queue v) in processing order
        public FastMap<uint, int> FaceRenderStyle = new(); // GFace.m_renderStyleId (the face material) by face handle
        public Dictionary<uint, (int Id, double U, double V, double Du, double Dv, int Color)>? FacePatternPlacers;
        public FastMap<uint, uint> FaceFlagsV9 = new(); // GFace.m_faceFlags_v9 by face handle
        public List<ushort> SurfClasses = new(); // surface classId per face, in queue order
        public List<EdgeRec> Edges = new();
        // Serialized polygon meshes. The owning GPolyMesh queue index is retained so its GInfo
        // state can be applied without relying on non-unique pointer handles.
        public List<PolyMeshRec> PolyMeshes = new();
        // RVTIO_MESH_DIAG: FacetedTopology classes walked, GPolyMesh nodes met and why a mesh was
        // not drawn.
        public FastMap<ushort, int> FtWalked = new();
        public List<string> FtNotes = new();
        public int MeshDropOwner, MeshDropBranch, MeshDropFlags;
        public string? StopNote;
        // GInstance capture: family-symbol reference + placement.
        public int SymbolId;
        public double[]? InstTrf;
        public List<InstanceRec> Instances = new();
        // Authoritative bounds serialized on the root GRep (schema class 2008). These are not
        // inferred from recovered faces: m_tightbBox is Revit's exact geometry extent, while m_bBox
        // is the broader display extent.
        public double[]? RootBoundingBox;
        public double[]? RootTightBoundingBox;
        public double[]? FamilyClosurePlaneOrigin;
        public double[]? FamilyClosurePlaneNormal;

        // Surfaces captured DURING the walk (their byte positions are exact there), in arrival
        // order - pairs with FaceOrder when the walk completes.
        public List<SurfaceRec> WalkedSurfaces = new();

        // A Face queues its m_pSurf object by handle. Preserve that relationship instead of relying
        // on surface arrival order: after a queue resync the order can contain gaps, while the
        // handles remain authoritative.
        public FastMap<uint, uint> SurfaceOwnerByHandle = new();
        public FastMap<int, uint> SurfaceOwnerByQueueIndex = new();
        public FastMap<uint, SurfaceRec> DirectSurfaceByFace = new();

        // Profile curves captured during the walk, keyed by object handle (queue v). SurfRev
        // references its profile GArc/GLine by handle.
        public FastMap<uint, ArcRec> Curves = new();

        // Blob tags are per-class sequential ordinals: tag(k-th item of class) = base + k.
        public FastMap<ushort, int> ClassWalked = new();
        public FastMap<ushort, int> TagBase = new();
        public List<int> DebugItemStarts = new();
        public ResyncUndo? ProbeUndo;

        // Grammar-first tail harvest: face-handle -> surface pairs recovered from unwalked regions
        // (post-gap objects belong to queue entries that never got enqueued).
        public FastMap<uint, SurfaceRec> HarvestSurf = new();

        // Exact deferred-pointer graph. QueueLinks is also needed by production geometry ownership;
        // QueueChildren keeps condition links and direct root-filter contents outside diagnostics.
        public int CurrentObjectHandle;
        public ushort CurrentObjectClass;
        public int CurrentQueueIndex = -1;
        // Queue entries, rather than serialized handles, are the object identities here.
        public List<(int ParentQueueIndex, string Field)> QueueLinks = new();
        public FastMap<int, List<int>> QueueChildren = new();
        public Dictionary<int, Dictionary<string, int>> QueueInts = new();
        public Dictionary<int, Dictionary<string, List<double>>> QueueDoubles = new();
        public Dictionary<int, Dictionary<string, List<byte>>> QueueBytes = new();
        public FastMap<int, (int Tag, int Control, int Category, uint Flags)> ObjectGInfo = new();
        public List<(int Index, int Tag, int StyleId, ArcRec Line)>? ViewLineCandidates;
        public List<(int Index, int StyleId, ArcRec Curve)>? DetailLineCandidates;
        public List<(int Index, int StyleId, ArcRec Curve)>? SymbolLineCandidates;
        public bool CollectPretagged;
        public List<(int Index, int StyleId, ArcRec Curve)>? PretaggedCurves;
        public List<(int Index, PretaggedLabel Label)>? PretaggedLabels;
        public List<double[]>? PretaggingTranslations;
        public List<(int Filter, uint Handle, uint Flags, bool Filled, int StyleId)>? PlanCurveCandidates;
        public List<(int FaceIndex, uint Handle)>? PlanMaskCandidates;
        public List<(int FaceIndex, int PatternId, uint Color, bool Masking)>? DetailFillCandidates;
        public Dictionary<int, (int Count, double[] Step)>? DetailArrays;
        public List<InstanceRec>? DetailArraySymbols;

        public EdgeRec? CapEdge; // non-null while walking an Edge
        public bool ExactPlanarSpaceBoundary;
        /// <summary>
        /// An exact space boundary whose Faces may include analytic cylinders (a room with a round
        /// wall): such a body is written from the Revit face meshes of its Geometry node.
        /// </summary>
        public bool CurvedSpaceBoundary;

        /// <summary>
        /// Distance below which the world vertices of the planar Faces of an exact space boundary
        /// are one vertex (0: none).
        /// </summary>
        public double WeldFeet;
        private readonly List<double[]> _weldSeen = new();
        private readonly List<int> _weldSeenCluster = new();
        private readonly List<double[]> _weldRepresentatives = new();

        /// <summary>The representative of the vertex cluster of <paramref name="point"/>.</summary>
        public double[] Weld(double[] point)
        {
            int cluster = -1;
            for (int i = 0; i < _weldSeen.Count; i++)
            {
                var known = _weldSeen[i];
                if (Math.Abs(known[0] - point[0]) > WeldFeet || Math.Abs(known[1] - point[1]) > WeldFeet
                    || Math.Abs(known[2] - point[2]) > WeldFeet)
                    continue;
                int other = _weldSeenCluster[i];
                if (cluster < 0) cluster = other;
                else if (cluster != other)
                {
                    Array.Copy(_weldRepresentatives[cluster], _weldRepresentatives[other], 3);
                    for (int j = 0; j < _weldSeenCluster.Count; j++)
                        if (_weldSeenCluster[j] == other) _weldSeenCluster[j] = cluster;
                }
            }
            if (cluster < 0)
            {
                cluster = _weldRepresentatives.Count;
                _weldRepresentatives.Add((double[])point.Clone());
            }
            _weldSeen.Add(point);
            _weldSeenCluster.Add(cluster);
            return _weldRepresentatives[cluster];
        }
        public FastMap<int, SpaceEdgeLoopRec> SpaceEdgeLoops = new();
        /// <summary>
        /// Faces of the loop fallback that collapsed into a sliver under the weld and are not part
        /// of the shell.
        /// </summary>
        public int CollapsedFaces;
        // Face handle -> Face.m_pFirstLoop was serialized as a null pointer (a dead Face: it has no
        // boundary and is not part of the shell). EdgeLoop queue indices whose m_nextLoop is null
        // end their Face's loop list.
        public FastMap<uint, bool> FaceHasFirstLoop = new();
        public HashSet<int> LastLoops = new();

        public int U32() => TryU32(out int value) ? value : throw Stop;

        public bool TryU32(out int value)
        {
            value = 0;
            if (End - Pos < sizeof(int)) return false;
            value = LittleEndianBytes.I32(D, Pos);
            Pos += sizeof(int);
            return true;
        }
        public double F64() => TryF64(out double value) ? value : throw Stop;

        public bool TryF64(out double value)
        {
            value = 0;
            if (End - Pos < sizeof(double)) return false;
            value = LittleEndianBytes.F64(D, Pos);
            Pos += sizeof(double);
            return true;
        }

        public void Take(int n) { if (!TryTake(n)) throw Stop; }

        public bool TryTake(int n)
        {
            if (n > End - Pos) return false;
            Pos += n;
            return true;
        }

        /// <summary>An element identifier: four bytes, or the width of the identifier of the file read by its own layout.</summary>
        public bool TryId(out int value)
        {
            value = 0;
            int width = TfBlockDeserializer.IdWidthOfFile;
            if (width > End - Pos) return false;
            value = TfBlockDeserializer.ReadIdAt(D, Pos);
            Pos += width;
            return true;
        }
        public bool CanRead(int n) => Pos + n <= End;
    }

    /// <summary>A point's UV in both adjacent faces: (uA,vA) and (uB,vB).</summary>
    internal struct EdgeUV { public double UA, VA, UB, VB; }

    /// <summary>The points of an edge in order (start, interior points, end) without a copy of the list.</summary>
    internal readonly struct EdgePointView(EdgeUV start, List<EdgeUV> interior, EdgeUV end)
    {
        public int Count => interior.Count + 2;
        public EdgeUV this[int index] => index == 0 ? start : index == interior.Count + 1 ? end : interior[index - 1];
        public List<EdgeUV> ToList()
        {
            var points = new List<EdgeUV>(interior.Count + 2) { start };
            points.AddRange(interior);
            points.Add(end);
            return points;
        }
    }

    private readonly record struct PlaneRec(double[] O, double[] X, double[] Y);

    internal enum SurfKind { Unknown, Plane, Cylinder, Cone, Rev, Ruled, Hermite }

    /// <summary>
    /// A face's surface: plane (O,X,Y), cylinder (O,X,Y,Z frame + R), cone (O,X,Y,Z + half-angle)
    /// or surface of revolution (frame + profile-curve handle).
    /// </summary>
    internal struct SurfaceRec
    {
        public SurfKind Kind;
        public double[] O = new double[3], X = new double[3], Y = new double[3], Z = new double[3];
        public double R; // radius (cyl) or halfAngle (cone)
        public double[]? Env; // uv bounds [umin,vmin,umax,vmax] from Surface base
        public byte Orient; // Surface.m_orientFlag, the u8 after the envelope
        public uint ProfileHandle; // SurfRev: profile / RuledSurf: curve1
        public uint ProfileHandle2; // RuledSurf: curve2 (0xFFFFFFFF = use point)
        public double[]? P1, P2; // RuledSurf: fallback apex points
        public List<HermiteSurfaceNode>? HermiteNodes;
        public double[]? UParams, VParams;
        public SurfaceRec() { }
        public bool IsCyl => Kind is SurfKind.Cylinder or SurfKind.Cone;
    }

    internal sealed class HermiteSurfaceNode
    {
        public double[] Point = new double[3];
        public double[] Du = new double[3];
        public double[] Dv = new double[3];
        public double[] Duv = new double[3];
    }

    internal sealed class PolyMeshRec
    {
        public int OwnerQueueIndex;
        public List<double[]> Points = new();
        public List<(int A, int B, int C)> Triangles = new();
        public List<byte> EdgeVisibility = new();
    }

    /// <summary>
    /// A profile curve for surfaces of revolution / ruled surfaces. R != 0: arc - circle of radius
    /// R about C in the (X,Y) plane; R == 0: line - C + t*X.
    /// </summary>
    internal struct ArcRec
    {
        public double[] C = new double[3], X = new double[3], Y = new double[3];
        public double R, RY, T0, T1;
        public List<HermiteNode>? HermiteNodes;
        public int NurbDegree;
        public bool NurbClosed;
        public bool NurbRational;
        public List<NurbControlPoint>? NurbControlPoints;
        public double[]? NurbKnots;
        public ArcRec() { }
        public double[] Eval(double t)
        {
            if (NurbControlPoints is { Count: > 0 } controls
                && NurbKnots is { Length: > 0 } knots)
                return EvaluateNurbSpline(t, NurbDegree, NurbClosed,
                    NurbRational, controls, knots);
            if (HermiteNodes is { Count: > 0 } nodes)
            {
                if (nodes.Count == 1 || t <= nodes[0].T) return (double[])nodes[0].Point.Clone();
                if (t >= nodes[^1].T) return (double[])nodes[^1].Point.Clone();
                int segment = 0;
                while (segment + 1 < nodes.Count && t > nodes[segment + 1].T) segment++;
                var a = nodes[segment];
                var b = nodes[segment + 1];
                double dt = b.T - a.T;
                if (Math.Abs(dt) < 1e-15) return (double[])a.Point.Clone();
                double u = (t - a.T) / dt;
                double u2 = u * u, u3 = u2 * u;
                double h00 = 2 * u3 - 3 * u2 + 1;
                double h10 = u3 - 2 * u2 + u;
                double h01 = -2 * u3 + 3 * u2;
                double h11 = u3 - u2;
                return new[]
                {
                    h00 * a.Point[0] + h10 * dt * a.Tangent[0] + h01 * b.Point[0] + h11 * dt * b.Tangent[0],
                    h00 * a.Point[1] + h10 * dt * a.Tangent[1] + h01 * b.Point[1] + h11 * dt * b.Tangent[1],
                    h00 * a.Point[2] + h10 * dt * a.Tangent[2] + h01 * b.Point[2] + h11 * dt * b.Tangent[2],
                };
            }
            return R == 0
                ? new[] { C[0] + t * X[0], C[1] + t * X[1], C[2] + t * X[2] }
                : new[]
            {
                C[0] + R * Math.Cos(t) * X[0] + (RY == 0 ? R : RY) * Math.Sin(t) * Y[0],
                C[1] + R * Math.Cos(t) * X[1] + (RY == 0 ? R : RY) * Math.Sin(t) * Y[1],
                C[2] + R * Math.Cos(t) * X[2] + (RY == 0 ? R : RY) * Math.Sin(t) * Y[2],
            };
        }
    }

    internal sealed class NurbControlPoint
    {
        public double Weight;
        public double[] Point = new double[3];
    }

    internal sealed class HermiteNode
    {
        public double T;
        public double[] Point = new double[3];
        public double[] Tangent = new double[3];
    }

    /// <summary>
    /// Revit reads the points of an edge as the file stores them (see <see
    /// cref="EdgeRec.AuthoredPoints"/>); RVTIO_X_RAWUV=0 uses the resampled points of the legacy
    /// sampling.
    /// </summary>
    private static readonly bool MeshStoredEdgePoints = Environment.GetEnvironmentVariable("RVTIO_X_RAWUV") != "0";

    /// <summary>
    /// RVTIO_X_RAWPTS=0 hands the Revit decoder the point lists the dense path has rewritten
    /// (see <see cref="EdgeRec.AuthoredPoints"/>).
    /// </summary>
    private static readonly bool MeshRawEdgePoints = Environment.GetEnvironmentVariable("RVTIO_X_RAWPTS") != "0";

    internal sealed class EdgeRec
    {
        public uint Handle;
        public int QueueIndex = -1;
        public uint FaceA, FaceB;
        public uint NextA, NextB, PrevA, PrevB;
        public EdgeUV Start, EndP; // UV in both faces at each endpoint
        public List<EdgeUV> Interior = new(); // tessellation points along a curved edge
        public byte Flags;
        public bool HasEndpoints;
        public List<double[]>? SharedBoundaryPoints;
        /// <summary>
        /// The points as the file stores them, for an edge whose Start, Interior and EndP the
        /// legacy sampling replaced (see <see cref="ResampleCircularEdge"/>): Revit reads
        /// the stored points, and the last bits of the end points decide the arcs of the faces.
        /// </summary>
        public EdgeUV? AuthoredStart, AuthoredEndP;
        public List<EdgeUV>? AuthoredInterior;
        /// <summary>
        /// The points exactly as the file stores them (Revit's edge point list), captured
        /// before the dense path rewrites Start, Interior and EndP (arc resampling, the periodic
        /// unwrap and the refinement by the trim grids); null for an edge that was created later.
        /// </summary>
        public EdgeUV RawStart, RawEndP;
        public List<EdgeUV>? RawInterior;
        /// <summary>
        /// A Face of the edge is a ruled or Hermite surface: the free form track samples the edge
        /// once for all its users, from the list the dense path has refined with the grids of the
        /// free form faces (see <see cref="FreeformPoints"/>).
        /// </summary>
        public bool FreeformShared;
        public bool HasAuthoredInterior => (MeshRawEdgePoints && RawInterior != null && !FreeformShared
            ? RawInterior : FreeformInterior).Count > 0;
        private List<EdgeUV> FreeformInterior => MeshStoredEdgePoints ? AuthoredInterior ?? Interior : Interior;
        /// <summary>
        /// The points of the edge for the Revit decoder in order: start, interior points, end.
        /// </summary>
        public List<EdgeUV> AuthoredPoints() => AuthoredView().ToList();
        /// <summary>
        /// The points of <see cref="AuthoredPoints"/> read in place, for a caller that only reads
        /// them before the edge changes.
        /// </summary>
        public EdgePointView AuthoredView() =>
            MeshRawEdgePoints && RawInterior != null && !FreeformShared
                ? new EdgePointView(RawStart, RawInterior, RawEndP)
                : FreeformView();
        /// <summary>
        /// The points the free form track works on: a shared edge is sampled once and refined with
        /// the grids of the free form faces next to it.
        /// </summary>
        public List<EdgeUV> FreeformPoints() => FreeformView().ToList();
        /// <summary>The points of <see cref="FreeformPoints"/> read in place.</summary>
        public EdgePointView FreeformView() =>
            new(MeshStoredEdgePoints ? AuthoredStart ?? Start : Start, FreeformInterior, MeshStoredEdgePoints ? AuthoredEndP ?? EndP : EndP);
        public EdgeUV StoredStart => MeshRawEdgePoints && RawInterior != null && !FreeformShared ? RawStart : MeshStoredEdgePoints ? AuthoredStart ?? Start : Start;
        public EdgeUV StoredEndP => MeshRawEdgePoints && RawInterior != null && !FreeformShared ? RawEndP : MeshStoredEdgePoints ? AuthoredEndP ?? EndP : EndP;
    }

    /// <summary>Diagnostic counters (RVTIO_GREPV2_DBG): elements V2 produced world faces for.</summary>
    public static long DbgWorldElems, DbgWorldFaces;

    /// <summary>
    /// Reads the complete, suppressed planar boundary cache of a RoomElem. The caller must
    /// independently confirm the unique RoomElem owner and OST_Rooms category. This is not physical
    /// product geometry.
    /// </summary>
    internal static GRepData? ParseExactPlanarSpaceBoundary(
        byte[] data, int start, uint size, uint owner) =>
        ParseExactPlanarSpaceBoundary(data, start, size, owner, 0)
        ?? ParseExactPlanarSpaceBoundary(data, start, size, owner, LoopVertexTolerance)
        ?? ParseExactPlanarSpaceBoundary(data, start, size, owner, ShortCurveToleranceFt);

    /// <summary>
    /// The cache of a room whose boundary also holds analytic cylinders (a round wall), read like
    /// the planar cache; the Geometry node of the room then carries the Revit face meshes the
    /// body is written from.
    /// </summary>
    internal static GRepData? ParseCurvedSpaceBoundary(byte[] data, int start, uint size, uint owner)
    {
        var result = ParseExactPlanarSpaceBoundary(data, start, size, owner, 0, curved: true)
            ?? ParseExactPlanarSpaceBoundary(data, start, size, owner, LoopVertexTolerance, curved: true)
            ?? ParseExactPlanarSpaceBoundary(data, start, size, owner, ShortCurveToleranceFt, curved: true);
        if (result != null) result.CurvedSpaceBoundary = true;
        return result;
    }

    /// <summary>Revit's short-curve tolerance, inch.</summary>
    internal const double ShortCurveToleranceFt = 1.0 / 32 / 12;

    private static GRepData? ParseExactPlanarSpaceBoundary(
        byte[] data, int start, uint size, uint owner, double weldFeet, bool curved = false, bool literal = false)
    {
        var header = BlockHeader.Narrow;
        long end = header.End(start, size);
        if (start < 0 || start > data.Length - header.MinimumLength || size < 4 || end > data.Length
            || owner == 0 || owner > int.MaxValue
            || BitConverter.ToUInt32(data, start) != owner
            || BitConverter.ToUInt32(data, start + header.SizeOffset) != size
            || header.ClassTag(data, start) != 2007
            || BitConverter.ToUInt32(data, (int)end - 4) != size)
            return null;
        var fields = TfBlockDeserializer.SerializationFields(2007);
        if (fields == null) return null;
        var c = new Cur
        {
            D = data, Pos = start + header.FieldsOffset, End = (int)end - 4,
            BlockStart = start + header.FieldsOffset, BlockEnd = (int)end,
            RootClass = 2007, ElementId = (int)owner,
            CurrentObjectHandle = (int)owner, CurrentObjectClass = 2007,
            ExactPlanarSpaceBoundary = true, WeldFeet = weldFeet, CurvedSpaceBoundary = curved,
        };
        try
        {
            foreach (var field in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fields)) ReadField(c, field, 0);
            for (int qi = 0; qi < c.Queue.Count; qi++)
            {
                // The cache holds one direct Geometry, with planar Faces,
                // Edges/EdgeLoops and optional face fill graphics only.
                if (c.Queue.Count > 100_000
                    || c.Queue[qi].Cls is not (2092 or 1589 or 1243 or 1254
                        or 522 or 2014 or 1848 or 1850) && !(curved && c.Queue[qi].Cls == 983))
                    return null;
                WalkQueueItem(c, qi);
            }
            if (c.Pos != c.End || c.Queue.Count == 0
                || c.Queue[0].Cls != 2092 || c.QueueLinks[0] != (-1, "m_subNodes")
                || c.Queue.Count(item => item.Cls == 2092) != 1
                || !c.ObjectGInfo.TryGetValue(c.Queue[0].V, out var geometryInfo)
                || geometryInfo.Flags != 0x0008C004u)
                return null;
            var faces = c.Queue.Select((item, index) => (item, index))
                .Where(entry => entry.item.Cls == 1589).ToList();
            if (faces.Count < 4 || c.FaceOrder.Count != faces.Count
                || c.DirectSurfaceByFace.Count != faces.Count
                || c.WalkedSurfaces.Count != faces.Count
                || c.Edges.Count < 6)
                return null;
            var handles = new HashSet<int>();
            foreach (var (item, index) in c.Queue.Select((item, index) => (item, index)))
            {
                if (item.Cls is not (2092 or 1589 or 1243)) continue;
                if (item.V <= 0 || !handles.Add(item.V)) return null;
                if (item.Cls == 2092) continue;
                if (c.QueueLinks[index] != (0, item.Cls == 1589 ? "m_pFaces" : "m_pEdges"))
                    return null;
            }
            var faceHandles = faces.Select(entry => (uint)entry.item.V).ToHashSet();
            foreach (var (item, _) in faces)
                if (!c.ObjectGInfo.TryGetValue(item.V, out var info)
                    || info.Flags != 0x40088204u
                    || !c.DirectSurfaceByFace.TryGetValue((uint)item.V, out var surface)
                    || surface.Kind != SurfKind.Plane && !(curved && surface.Kind == SurfKind.Cylinder))
                    return null;
            // (a cache of planes only is the planar reader's)
            if (curved && !faces.Any(entry => c.DirectSurfaceByFace[(uint)entry.item.V].Kind == SurfKind.Cylinder))
                return null;
            var edgeCounts = new Dictionary<uint, int>(faceHandles.Count);
            foreach (var edge in c.Edges)
            {
                if (!edge.HasEndpoints || edge.FaceA == edge.FaceB
                    || !faceHandles.Contains(edge.FaceA) || !faceHandles.Contains(edge.FaceB))
                    return null;
                edgeCounts[edge.FaceA] = edgeCounts.GetValueOrDefault(edge.FaceA) + 1;
                edgeCounts[edge.FaceB] = edgeCounts.GetValueOrDefault(edge.FaceB) + 1;
            }
            if (edgeCounts.Count != faceHandles.Count || edgeCounts.Values.Any(count => count < 3))
                return null;
            if (literal) return BuildLiteralSpaceBoundary(c);
            if (weldFeet > 0) RegisterSpaceWeldPoints(c);
            var result = BuildGeometry(c) ?? (curved ? null : BuildExactPlanarSpaceLoops(c));
            // BuildGeometry confirms coverage of every authored Face, including disjoint coplanar
            // regions. Export independently checks coordinate-edge closure and winding; the number
            // of output polygons is not the number of source Faces.
            if (result == null || result.Faces.Count + c.CollapsedFaces < faces.Count
                || result.Solids.Count != 1 || !result.Solids[0].IsClosed
                || result.Solids[0].FaceIndices.Distinct().Count() != result.Faces.Count
                || result.Faces.Any(face => face.Vertices is not { Count: >= 3 }
                    || face.Vertices.Concat((face.InnerVertices ?? []).SelectMany(ring => ring))
                        .Any(point => point.Length != 3 || point.Any(value => !double.IsFinite(value)))))
                return null;
            return result;
        }
        catch (DecodeStop) { return null; }
        catch (ArgumentException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    /// <summary>
    /// Puts every vertex of every Edge into the weld clusters before any Face is built, so that a
    /// cluster merged late (a third point bridging two earlier ones) cannot change a segment that
    /// was already computed.
    /// </summary>
    private static void RegisterSpaceWeldPoints(Cur c)
    {
        foreach (uint face in c.FaceOrder)
        {
            if (!c.DirectSurfaceByFace.TryGetValue(face, out var surface) || surface.Kind != SurfKind.Plane) continue;
            var plane = ToPlane(surface);
            foreach (var edge in c.Edges)
            {
                if (edge.FaceA != face && edge.FaceB != face) continue;
                var points = new List<EdgeUV> { edge.Start };
                points.AddRange(edge.Interior);
                points.Add(edge.EndP);
                foreach (var point in points)
                    if ((edge.FaceA == face ? World(plane, point.UA, point.VA) : World(plane, point.UB, point.VB)) is { } world)
                        c.Weld(world);
            }
        }
    }

    internal sealed class SpaceEdgeLoopRec
    {
        public uint Face, Next, Prev;
        public byte Open;
    }

    // Fallback for distinct authored loops that touch at a vertex. A coordinate-only graph merges
    // those loops and can lose a cycle.
    private static GRepData? BuildExactPlanarSpaceLoops(Cur c)
    {
        var loopIndices = Enumerable.Range(0, c.Queue.Count)
            .Where(index => c.Queue[index].Cls == 1254).ToList();
        if (loopIndices.Count == 0 || c.SpaceEdgeLoops.Count != loopIndices.Count) return null;
        var handles = c.Queue.Where(item => item.Cls is 2092 or 1589 or 1243)
            .Select(item => item.V).ToHashSet();
        var loopsByFace = new Dictionary<uint, List<int>>();
        foreach (int index in loopIndices)
        {
            int handle = c.Queue[index].V;
            if (handle <= 0 || !handles.Add(handle)
                || !c.ObjectGInfo.TryGetValue(handle, out var info)
                || info.Flags != 0x00080004u) return null;
            int current = index;
            while (c.Queue[current].Cls == 1254)
            {
                var link = c.QueueLinks[current];
                if (link.ParentQueueIndex < 0 || link.ParentQueueIndex >= current) return null;
                ushort parentClass = c.Queue[link.ParentQueueIndex].Cls;
                if (!(parentClass == 1254 && link.Field == "m_nextLoop")
                    && !(parentClass == 1589 && link.Field == "m_pFirstLoop")) return null;
                current = link.ParentQueueIndex;
            }
            uint face = (uint)c.Queue[current].V;
            if (!c.SpaceEdgeLoops.TryGetValue(index, out var loop)
                || loop.Face != face || loop.Open != 0) return null;
            if (!loopsByFace.TryGetValue(face, out var indices)) loopsByFace[face] = indices = [];
            indices.Add(index);
        }
        if (!c.FaceOrder.ToHashSet().SetEquals(loopsByFace.Keys)) return null;
        var result = new GRepData();
        var faceHandles = new List<uint>();
        var bounds = ValidBox(c.RootTightBoundingBox) ? c.RootTightBoundingBox : c.RootBoundingBox;
        foreach (uint face in c.FaceOrder)
        {
            var plane = ToPlane(c.DirectSurfaceByFace[face]);
            var owned = c.Edges.Where(edge => edge.FaceA == face || edge.FaceB == face)
                .ToDictionary(edge => edge.Handle);
            uint Next(EdgeRec edge) => edge.FaceA == face ? edge.NextA : edge.NextB;
            uint Prev(EdgeRec edge) => edge.FaceA == face ? edge.PrevA : edge.PrevB;
            var used = new HashSet<uint>();
            var rings = new List<List<double[]>>();
            var allSegments = new List<(double[] A, double[] B)>();
            foreach (int index in loopsByFace[face])
            {
                var loop = c.SpaceEdgeLoops[index];
                uint sentinel = (uint)c.Queue[index].V;
                uint previous = sentinel, current = loop.Next;
                var segments = new List<(double[] A, double[] B)>();
                while (current != sentinel)
                {
                    if (!owned.TryGetValue(current, out var edge)
                        || !used.Add(current) || Prev(edge) != previous) return null;
                    double[]? Point(EdgeUV point) => edge.FaceA == face
                        ? World(plane, point.UA, point.VA) : World(plane, point.UB, point.VB);
                    var points = new List<EdgeUV> { edge.Start };
                    points.AddRange(edge.Interior); points.Add(edge.EndP);
                    for (int i = 0; i + 1 < points.Count; i++)
                    {
                        var a = Point(points[i]); var b = Point(points[i + 1]);
                        if (a == null || b == null) return null;
                        if (c.WeldFeet > 0)
                        {
                            a = c.Weld(a);
                            b = c.Weld(b);
                            if (a[0] == b[0] && a[1] == b[1] && a[2] == b[2]) continue; // an edge shorter than the weld tolerance has collapsed
                        }
                        segments.Add((a, b));
                    }
                    previous = current;
                    current = Next(edge);
                }
                if (previous != loop.Prev) return null;
                // A loop whose vertices all fall into one or two weld clusters is a sliver of the
                // cache with no area.
                if (c.WeldFeet > 0 && segments.SelectMany(s => new[] { s.A, s.B })
                        .Select(point => (point[0], point[1], point[2])).Distinct().Count() < 3)
                    continue;
                var found = c.RingGraph.OrderRings(segments);
                if (found.Count != 1 || !HasExactPlanarTrimCoverage(segments,
                    [new GRepFace { Vertices = found[0] }])) return null;
                rings.Add(found[0]);
                allSegments.AddRange(segments);
            }
            if (!used.SetEquals(owned.Keys)) return null;
            if (rings.Count == 0)
            {
                c.CollapsedFaces++;
                continue;
            }
            var regions = ClassifyCoplanarRings(rings, exactPredicates: true).Select(region => new GRepFace
            {
                Vertices = region.Outer,
                InnerVertices = region.Holes.Count > 0 ? region.Holes : null,
                Origin = region.Outer[0], XVector = region.Normal,
                PlaneX = (double[])plane.X.Clone(), PlaneY = (double[])plane.Y.Clone(),
                SourceFace = face,
                SourceLoops = rings,
                PlaneSurface = true,
            }).ToList();
            // Degree two was confirmed separately for each serialized loop. Different loops may share
            // vertices, but never segments or partially emitted rings.
            if (!HasExactPlanarTrimCoverage(allSegments, regions, requireDisjointCycles: false)
                || regions.Any(region => !ReferenceEquals(region, ClipToSerializedBounds(region, bounds))))
                return null;
            result.Faces.AddRange(regions);
            faceHandles.AddRange(Enumerable.Repeat(face, regions.Count));
        }
        result.Solids = BuildTopologicalSolids(result.Faces, faceHandles,
            c.Edges.Select(edge => (edge.FaceA, edge.FaceB)));
        var vertices = result.Faces.SelectMany(face => face.Vertices!
            .Concat((face.InnerVertices ?? []).SelectMany(ring => ring))).ToList();
        if (vertices.Count == 0) return null;
        result.BoundingBox = bounds is { Length: 6 } ? (double[])bounds.Clone()
            : Enumerable.Range(0, 3).Select(axis => vertices.Min(point => point[axis]))
                .Concat(Enumerable.Range(0, 3).Select(axis => vertices.Max(point => point[axis]))).ToArray();
        return result;
    }

    /// <summary>
    /// Face handle to its EdgeLoop queue indices in serialized order (Face.m_pFirstLoop, then the
    /// m_nextLoop chain), for the Faces whose whole loop list was walked: every loop is closed and
    /// the last one ends the chain.
    /// </summary>
    /// <summary>Whether every loop is closed and names the face.</summary>
    private static bool LoopsOfFace(Cur c, List<int> indices, uint face)
    {
        foreach (int index in CollectionsMarshal.AsSpan(indices))
            if (c.SpaceEdgeLoops[index].Open != 0 || c.SpaceEdgeLoops[index].Face != face) return false;
        return true;
    }

    private static Dictionary<uint, List<int>> CompleteFaceLoops(Cur c)
    {
        var byFace = new Dictionary<uint, List<(int Depth, int Index)>>();
        foreach (var (index, loop) in c.SpaceEdgeLoops)
        {
            if (index >= c.Queue.Count || index >= c.QueueLinks.Count || c.Queue[index].Cls is not (1254 or 1257)) continue;
            int depth = 0, current = index;
            uint face = 0;
            while (current < c.QueueLinks.Count)
            {
                var (parent, field) = c.QueueLinks[current];
                if (parent < 0 || parent >= current) break;
                if (c.Queue[parent].Cls is 1254 or 1257 && field == "m_nextLoop") { depth++; current = parent; continue; }
                if (c.Queue[parent].Cls == 1589 && field == "m_pFirstLoop") face = (uint)c.Queue[parent].V;
                break;
            }
            if (face == 0) continue;
            if (!byFace.TryGetValue(face, out var list)) byFace[face] = list = [];
            list.Add((depth, index));
        }
        var result = new Dictionary<uint, List<int>>();
        foreach (var (face, list) in byFace)
        {
            // plain loops: a sort or LINQ over the value tuple runs in the interpreter of the browser build; the indexes are distinct,
            // so this insertion sort by depth, then index, gives the order of List.Sort
            var items = CollectionsMarshal.AsSpan(list);
            for (int i = 1; i < items.Length; i++)
            {
                var item = items[i];
                int j = i - 1;
                for (; j >= 0 && (items[j].Depth > item.Depth || items[j].Depth == item.Depth && items[j].Index > item.Index); j--) items[j + 1] = items[j];
                items[j + 1] = item;
            }
            var indices = new List<int>(items.Length);
            bool chained = true;
            for (int position = 0; position < items.Length; position++)
            {
                indices.Add(items[position].Index);
                if (items[position].Depth != position) chained = false;
            }
            if (!c.FaceHasFirstLoop.GetValueOrDefault(face) || !chained || !c.LastLoops.Contains(indices[^1])
                || !LoopsOfFace(c, indices, face))
                continue;
            result[face] = indices;
        }
        return result;
    }

    /// <summary>Edge handle to the Edge record; null marks a handle that two Edges claim.</summary>
    private static FastMap<uint, EdgeRec?> EdgesByHandle(Cur c)
    {
        var map = new FastMap<uint, EdgeRec?>();
        foreach (var edge in c.Edges)
            if (edge.Handle != 0 && !map.TryAdd(edge.Handle, edge)) map[edge.Handle] = null;
        return map;
    }

    private const double LoopVertexTolerance = 0.0005233832795;

    /// <summary>
    /// Boundary rings of a planar Face from its serialized EdgeLoops: each loop is the doubly
    /// linked list Loop.m_next, Edge.m_next[side]... back to the loop, so the Edges that name the
    /// Face as a neighbour but belong to no loop of it (leftovers of a cut) never reach the ring
    /// search. The caller discards the collected segments if a loop fails validation.
    /// </summary>
    private static List<List<double[]>>? TryOrderLoopRings(Cur c, uint face, List<int> loopIndices,
        FastMap<uint, EdgeRec?> edges, PlaneRec plane, List<(double[] A, double[] B)> allSegments,
        HashSet<uint> loopEdges, List<StyledModelLine>? outline = null, HashSet<List<double[]>>? againstFileWalk = null)
    {
        const double Tol = 1e-5 / 0.3048; // the OrderRingsW lattice
        static (long X, long Y, long Z) Key(double[] p) =>
            ((long)Math.Round(p[0] / Tol), (long)Math.Round(p[1] / Tol), (long)Math.Round(p[2] / Tol));
        var rings = new List<List<double[]>>(loopIndices.Count);
        var used = new FastSet<uint>();
        var edgeEnds = new List<int>();
        Span<int> noncollapsed = stackalloc int[3]; // Only distinguish zero, one, two, or more than two.
        foreach (int index in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(loopIndices))
        {
            var loop = c.SpaceEdgeLoops[index];
            uint sentinel = (uint)c.Queue[index].V;
            uint previous = sentinel, current = loop.Next;
            int loopStart = allSegments.Count;
            int noncollapsedCount = 0;
            bool directionForward = false;
            edgeEnds.Clear();
            while (current != sentinel)
            {
                if (!edges.TryGetValue(current, out var edge) || edge == null || !used.Add(current)
                    || edge.FaceA == edge.FaceB || edge.FaceA != face && edge.FaceB != face) return null;
                bool sideA = edge.FaceA == face;
                if ((sideA ? edge.PrevA : edge.PrevB) != previous) return null;
                int pointCount = edge.Interior.Count + 2;
                int styleId = outline != null && c.ObjectGInfo.TryGetValue((int)current, out var info)
                    && (info.Flags & 0x20u) == 0 ? info.Category : 0;
                var shared = edge.SharedBoundaryPoints;
                double[]? last = null;
                for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                {
                    double[]? world;
                    if (shared != null && shared.Count == pointCount) world = shared[pointIndex];
                    else
                    {
                        var point = pointIndex == 0 ? edge.Start
                            : pointIndex == pointCount - 1 ? edge.EndP : edge.Interior[pointIndex - 1];
                        world = sideA ? World(plane, point.UA, point.VA) : World(plane, point.UB, point.VB);
                    }
                    if (world == null) return null;
                    if (c.WeldFeet > 0) world = c.Weld(world);
                    if (last != null)
                    {
                        // A coedge that collapses on the ring lattice contributes no direction.
                        if (noncollapsedCount < noncollapsed.Length
                            && (noncollapsedCount == 0 || noncollapsed[noncollapsedCount - 1] != edgeEnds.Count)
                            && Key(last) != Key(world))
                        {
                            if (noncollapsedCount == 0) directionForward = MeshCoedgeForward(edge, sideA);
                            noncollapsed[noncollapsedCount++] = edgeEnds.Count;
                        }
                        allSegments.Add((last, world));
                        if (styleId > 0) outline!.Add(new(last, world, styleId));
                    }
                    last = world;
                }
                edgeEnds.Add(allSegments.Count);
                previous = current;
                current = sideA ? edge.NextA : edge.NextB;
            }
            if (previous != loop.Prev) return null;
            var ring = JoinLoopEdges(allSegments, loopStart, edgeEnds, noncollapsed[..noncollapsedCount],
                out bool directionReversed, out bool told);
            if (ring == null) return null;
            bool runsAgainstFile = noncollapsedCount > 0 && directionForward == directionReversed;
            // A loop whose points do not tell its way runs the way the file walks it, as every loop they tell does; the face takes
            // its normal from the way of its outer ring. The only loop of a face keeps its start: prints close the dashes of a
            // round pile at the seam of its cap. A loop beside holes is turned back to front, which keeps room profiles starting
            // where they did.
            if (!told && runsAgainstFile)
            {
                if (loopIndices.Count == 1) ring.Reverse(1, ring.Count - 1);
                else ring.Reverse();
                runsAgainstFile = false;
            }
            // The ring is joined from its points, so where they tell its way it may run against the walk the file stores for the loop.
            if (runsAgainstFile) againstFileWalk?.Add(ring);
            // Consecutive lattice vertices already differ, including across the closing side.
            // A triangle therefore has three distinct sides. A quad repeats a side only at a folded corner.
            if (ring.Count == 4 && (Key(ring[0]) == Key(ring[2]) || Key(ring[1]) == Key(ring[3]))) return null;
            if (ring.Count > 4 && RepeatsLatticeSide(ring)) return null;
            rings.Add(ring);
        }
        foreach (uint edge in used) loopEdges.Add(edge);
        return rings;

        // Whether two sides of the ring join the same two lattice vertices, in either direction.
        // A short ring compares its sides pairwise instead of hashing them.
        static bool RepeatsLatticeSide(List<double[]> ring)
        {
            var points = CollectionsMarshal.AsSpan(ring);
            if (points.Length > 64)
            {
                var distinct = new HashSet<((long, long, long), (long, long, long))>(points.Length);
                var ka = Key(points[^1]);
                foreach (var point in points)
                {
                    var kb = Key(point);
                    if (!distinct.Add(ka.CompareTo(kb) < 0 ? (ka, kb) : (kb, ka))) return true;
                    ka = kb;
                }
                return false;
            }
            Span<long> sides = stackalloc long[points.Length * 6];
            var previous = Key(points[^1]);
            for (int i = 0; i < points.Length; i++)
            {
                var next = Key(points[i]);
                var (lo, hi) = previous.CompareTo(next) < 0 ? (previous, next) : (next, previous);
                var side = sides.Slice(i * 6, 6);
                side[0] = lo.X; side[1] = lo.Y; side[2] = lo.Z; side[3] = hi.X; side[4] = hi.Y; side[5] = hi.Z;
                for (int j = 0; j < i; j++)
                    if (sides.Slice(j * 6, 6).SequenceEqual(side)) return true;
                previous = next;
            }
            return false;
        }

        // Points of one OrderRingsW lattice bin that follow each other collapse into one vertex; a
        // ring needs three. Keep the full chain for joining, but only visible edges can resolve winding from endpoints.
        static List<double[]>? JoinLoopEdges(List<(double[] A, double[] B)> segments, int start, List<int> ends, ReadOnlySpan<int> noncollapsed,
            out bool directionReversed, out bool told)
        {
            static double Distance(double[] a, double[] b) => Math.Sqrt((a[0] - b[0]) * (a[0] - b[0])
                + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));
            directionReversed = false;
            told = false;
            if (ends.Count == 0) return null;
            (double FromStart, double FromEnd) ReachEndpoints(int firstEdge, int nextEdge)
            {
                var nextStart = segments[ends[nextEdge - 1]].A;
                var nextEnd = segments[ends[nextEdge] - 1].B;
                double Reach(double[] point) => Math.Min(Distance(point, nextStart), Distance(point, nextEnd));
                int firstStart = firstEdge == 0 ? start : ends[firstEdge - 1];
                return (Reach(segments[firstStart].A), Reach(segments[ends[firstEdge] - 1].B));
            }
            var join = ends.Count > 1 ? ReachEndpoints(0, 1) : default;
            bool reverse = join.FromStart < join.FromEnd;
            int directionEdge = noncollapsed.IsEmpty ? -1 : noncollapsed[0];
            told = noncollapsed.Length > 2;
            if (noncollapsed.Length == 2)
            {
                // A pair that meets at both endpoints, like a circle in halves, can run either way.
                var reach = directionEdge == 0 && noncollapsed[1] == 1 ? join : ReachEndpoints(directionEdge, noncollapsed[1]);
                told = reach.FromStart > LoopVertexTolerance || reach.FromEnd > LoopVertexTolerance;
            }
            var first = reverse ? segments[ends[0] - 1].B : segments[start].A;
            var ring = new List<double[]>(ends[^1] - start) { first };
            var lastKey = Key(first);
            var last = first;
            for (int i = 0; i < ends.Count; i++)
            {
                int end = ends[i];
                if (i != 0)
                {
                    double toStart = Distance(last, segments[start].A), toEnd = Distance(last, segments[end - 1].B);
                    if (Math.Min(toStart, toEnd) > LoopVertexTolerance) return null;
                    reverse = toEnd < toStart;
                }
                if (i == directionEdge) directionReversed = reverse;
                for (int offset = 0; offset < end - start; offset++)
                {
                    last = reverse ? segments[end - 1 - offset].A : segments[start + offset].B;
                    if (i == ends.Count - 1 && offset == end - start - 1) break; // closing point
                    var key = Key(last);
                    if (key != lastKey) ring.Add(last);
                    lastKey = key;
                }
                start = end;
            }
            if (Distance(last, first) > LoopVertexTolerance) return null;
            if (ring.Count > 1 && Key(first) == lastKey) ring.RemoveAt(ring.Count - 1);
            return ring.Count >= 3 ? ring : null;
        }
    }

    internal enum BodyMeasure { None, VisibleVolume, RawBodies, DirectionalRawSurface }

    /// <summary>
    /// Decodes a GRep block at the Fine detail level, and also at the Coarse level when the block
    /// holds detail-level alternatives that differ (<see cref="GRepData.Coarse"/>).
    /// </summary>
    /// <param name="nativeWallBody">Use native Low edge sampling only after confirming a unique own wall root and GRep.</param>
    /// <param name="shareEqualVertices">Make the equal vertices of the block one array (<see cref="ShareEqualVertices"/>).</param>
    /// <param name="keepSource">Remember on the block where its bytes lie (<see cref="GRepData.Source"/>).</param>
    /// <param name="fineCircularEdges">Keep the points the file stores on the circular edge of a cylinder and a plane, which the low detail level
    /// of Revit samples more coarsely (<see cref="RvtReaderOptions.FineCircularEdges"/>).</param>
    /// <param name="keepSurfaces">Keep on every patch of a curved face the surface it lies on (<see cref="GRepFace.Surface"/>), to show
    /// the face round; asked for a family file.</param>
    /// <param name="collectPlanFixtures">Receives the plan graphics of a fixture block that was walked to its end.</param>
    /// <param name="collectDetailGraphics">Receives model-scale detail graphics from a complete display graph.</param>
    public static GRepData? Parse(byte[] d, int blockStart, uint dataSize, bool nativeWallBody = false, bool requireCompleteWalk = false,
        bool measureSourceNodes = false, bool measureLighting = false, bool measureFills = false, BodyMeasure bodyMeasure = BodyMeasure.None,
        bool shareEqualVertices = false, bool keepSource = false, bool fineCircularEdges = false, bool keepSurfaces = false,
        Action<PlanFixtureGraphics>? collectPlanFixtures = null, Action<DetailGraphics>? collectDetailGraphics = null)
    {
        GRepData? block;
        t_fineCircularEdges = fineCircularEdges;
        t_keepSurfaces = keepSurfaces;
        try
        {
            block = ParseLevels(d, blockStart, dataSize, nativeWallBody, requireCompleteWalk, measureSourceNodes, measureLighting,
                measureFills, bodyMeasure, collectPlanFixtures, collectDetailGraphics);
        }
        finally { t_fineCircularEdges = false; t_keepSurfaces = false; }
        if (shareEqualVertices && block != null) ShareEqualVertices(block);
        if (keepSource && block != null) block.Source = (d, blockStart, dataSize);
        return block;
    }

    /// <summary>A copy of the bytes a block is decoded from: decoded at offset 0 with the same size it gives the same block. The
    /// copy goes a little beyond the block where the array does: the decoder reads the fixed head of an object before it tests
    /// that the object lies inside the block, and so can look at the bytes that follow.</summary>
    internal static byte[] BlockBytes(byte[] d, int blockStart, uint dataSize) =>
        d.AsSpan(blockStart, Math.Min(BlockLength(d, blockStart, dataSize) + BytesReadBeyondABlock, d.Length - blockStart)).ToArray();

    private const int BytesReadBeyondABlock = 256;

    /// <summary>The number of bytes a block is decoded from: its header and data, as far as the array goes.</summary>
    internal static int BlockLength(byte[] d, int blockStart, uint dataSize) => (int)Math.Min(BlockHeader.Narrow.End(blockStart, dataSize), d.Length) - blockStart;

    private static GRepData? ParseLevels(byte[] d, int blockStart, uint dataSize, bool nativeWallBody, bool requireCompleteWalk,
        bool measureSourceNodes, bool measureLighting, bool measureFills, BodyMeasure bodyMeasure,
        Action<PlanFixtureGraphics>? collectPlanFixtures = null, Action<DetailGraphics>? collectDetailGraphics = null)
    {
        if (!requireCompleteWalk && !measureSourceNodes && !measureLighting && !measureFills && bodyMeasure == BodyMeasure.None)
            return ParseCore(d, blockStart, dataSize, nativeWallBody, includeDetailLevels: true,
                collectPlanFixtures: collectPlanFixtures, collectDetailGraphics: collectDetailGraphics);
        var fine = ParseCore(d, blockStart, dataSize, nativeWallBody, requireCompleteWalk: requireCompleteWalk, measureSourceNodes: measureSourceNodes,
            measureLighting: measureLighting, measureFills: measureFills, bodyMeasure: bodyMeasure,
            collectPlanFixtures: collectPlanFixtures, collectDetailGraphics: collectDetailGraphics);
        if (fine is not { HasDetailLevelAlternatives: true }) return fine;
        try
        {
            t_detailLevel = CoarseDetailLevel;
            var coarse = ParseCore(d, blockStart, dataSize, nativeWallBody, requireCompleteWalk: requireCompleteWalk, measureSourceNodes: measureSourceNodes,
                measureLighting: measureLighting, measureFills: measureFills, bodyMeasure: bodyMeasure);
            if (coarse == null && requireCompleteWalk) return null;
            coarse ??= new GRepData();
            if (!IsSameDetailLevelGeometry(fine, coarse)) fine.Coarse = coarse;
            t_detailLevel = 2;
            var medium = ParseCore(d, blockStart, dataSize, nativeWallBody, requireCompleteWalk: requireCompleteWalk, measureSourceNodes: measureSourceNodes,
                measureLighting: measureLighting, measureFills: measureFills, bodyMeasure: bodyMeasure);
            if (medium == null && requireCompleteWalk) return null;
            medium ??= new GRepData();
            if (!IsSameDetailLevelGeometry(fine, medium)) fine.Medium = medium;
            fine.HasDetailLevelAlternatives = fine.Medium != null;
        }
        finally { t_detailLevel = 0; }
        return fine;
    }

    private static bool SameVertices(List<double[]>? a, List<double[]>? b)
    {
        if ((a?.Count ?? 0) != (b?.Count ?? 0)) return false;
        if (a == null || b == null) return true;
        for (int i = 0; i < a.Count; i++)
            for (int k = 0; k < 3 && k < a[i].Length && k < b[i].Length; k++)
                if (Math.Abs(a[i][k] - b[i][k]) > 1e-9) return false;
        return true;
    }

    /// <summary>
    /// True when the two levels hold the same faces and the same nested instances, so that the
    /// Coarse level need not be kept.
    /// </summary>
    internal static bool IsSameDetailLevelGeometry(GRepData fine, GRepData coarse) =>
        fine.LightingBodyMeasures == coarse.LightingBodyMeasures
        && fine.SourceBodyMeasures == coarse.SourceBodyMeasures && fine.SourceCapAreas == coarse.SourceCapAreas
        && fine.TrimmedBodyMeasures == coarse.TrimmedBodyMeasures
        && fine.FilledArea == coarse.FilledArea
        && fine.Faces.Count == coarse.Faces.Count
        && fine.Faces.Zip(coarse.Faces).All(pair => SameVertices(pair.First.Vertices, pair.Second.Vertices))
        && fine.Instances.Count == coarse.Instances.Count
        && fine.Instances.Zip(coarse.Instances).All(pair => pair.First.SymbolElemId == pair.Second.SymbolElemId
            && pair.First.Transform.SequenceEqual(pair.Second.Transform));

    internal static IReadOnlyList<SheetImagePlacement> ReadSheetImages(byte[] block)
    {
        if (block.Length < 20) return [];
        var header = BlockHeader.Narrow;
        uint size = BitConverter.ToUInt32(block, header.SizeOffset);
        if (size != block.Length - header.MinimumLength || BitConverter.ToUInt32(block, block.Length - 4) != size) return [];
        var images = new List<SheetImagePlacement>();
        ParseCore(block, 0, size, false, sheetImages: images);
        return images;
    }

    internal static GRepData? ParseNativeWallBodyCandidate(byte[] data, int start, uint size)
        => ParseCore(data, start, size, nativeWallBody: true, includeDetailLevels: true, requireCylinderEdgeBounds: true);

    /// <summary>
    /// The deferred decode of the quantity view of a block. It is made here and not inside <see cref="ParseCore"/>: a lambda
    /// written there shares its closure with the others of that method and would keep the whole parse context of the block,
    /// the decompressed partition included, alive for as long as the block is.
    /// </summary>
    internal static Func<GRepData?> CoarseQuantityFactory(byte[] source, uint dataSize, bool nativeWallBody)
    {
        // The decode runs when the quantities are asked for, after the file's own layout (if it is read by one) has gone out of scope.
        var reenter = TfBlockDeserializer.CaptureView();
        return () =>
        {
            int previousDetailLevel = t_detailLevel;
            using var view = reenter();
            try
            {
                t_detailLevel = CoarseDetailLevel;
                return ParseCore(source, 0, dataSize, nativeWallBody, includeNonVisible: true);
            }
            finally { t_detailLevel = previousDetailLevel; }
        };
    }

    private static bool TryReadRootFields(Cur c, List<TfBlockDeserializer.TfField> rootFields)
    {
        try
        {
            foreach (var f in rootFields) ReadField(c, f, 0);
            return true;
        }
        catch (DecodeStop) { return false; }
    }

    private static bool TryWalkQueueItem(Cur c, int qi, int itemStart, int resyncs, List<StyledModelLine>? analyticalLines, bool detailGraphics)
    {
        try
        {
            WalkQueueItem(c, qi);
            if (c.ImportedCad != null)
                CaptureImportedCadNode(c, qi, itemStart);
            if (analyticalLines != null)
                CaptureAnalyticalLine(c, qi, itemStart, analyticalLines);
            if (resyncs == 0 && c.Queue[qi].Cls == 2014)
                CaptureFacePattern(c, qi, itemStart);
            if (detailGraphics && resyncs == 0 && c.Queue[qi].Cls == 1975)
                CaptureDetailArray(c, qi, itemStart);
            if (c.CollectPretagged && c.Queue[qi].Cls == RichTextClass)
                CapturePretaggedLabel(c, qi, itemStart);
            return true;
        }
        catch (DecodeStop) { return false; }
    }

    private static GRepData? ParseCore(byte[] d, int blockStart, uint dataSize, bool nativeWallBody, bool includeNonVisible = false,
        bool requireCompleteWalk = false, bool measureSourceNodes = false, bool measureLighting = false, bool measureFills = false,
        BodyMeasure bodyMeasure = BodyMeasure.None, bool includeDetailLevels = false, bool requireCylinderEdgeBounds = false,
        List<SheetImagePlacement>? sheetImages = null, Action<PlanFixtureGraphics>? collectPlanFixtures = null,
        Action<IReadOnlyList<ImportedCadGraphic>>? collectImportedCad = null,
        Action<DetailGraphics>? collectDetailGraphics = null,
        Action<IReadOnlyList<StyledModelLine>>? collectAnalyticalGraphics = null,
        Action<IReadOnlyList<PretaggedSymbol>>? collectPretaggedSymbols = null,
        Action<DetailGraphics>? collectLegendHolder = null)
    {
        var header = BlockHeader.Narrow;
        int payloadStart = blockStart + header.FieldsOffset;
        int payloadEnd = (int)Math.Min(header.End(blockStart, dataSize), d.Length);
        if (payloadEnd - payloadStart < 8) return null;
        ushort classId = header.ClassTag(d, blockStart);
        if (TfBlockDeserializer.SerializationFields(classId) is not { } rootFields) return null;
        int elementId = blockStart + 4 <= d.Length ? BitConverter.ToInt32(d, blockStart) : 0;
        bool targeted = (Environment.GetEnvironmentVariable("RVTIO_GREPV2_DBG_ID") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(token => int.TryParse(token, out int dbgId) && dbgId == elementId);
        bool dbg = Environment.GetEnvironmentVariable("RVTIO_GREPV2_DBG") == "1" || targeted;
        var c = new Cur
        {
            D = d, Pos = payloadStart, End = payloadEnd - 4,
            BlockStart = payloadStart, BlockEnd = payloadEnd,
            ElementId = elementId, Debug = dbg,
            NativeWallBody = nativeWallBody,
            IncludeNonVisible = includeNonVisible,
            RootClass = classId,
            CurrentObjectHandle = elementId,
            CurrentObjectClass = classId,
            SheetImages = sheetImages,
            ImportedCad = collectImportedCad == null ? null : new(),
            // A legend component's record takes its curves the same way: every one whose own flags show it.
            CollectPretagged = collectPretaggedSymbols != null || collectLegendHolder != null,
        };
        if (targeted)
        {
            var raw = new byte[payloadEnd - blockStart];
            Array.Copy(d, blockStart, raw, 0, raw.Length);
            File.WriteAllBytes(Path.Combine(Path.GetTempPath(), $"grep_schema_{elementId}.bin"), raw);
        }
        var analyticalLines = collectAnalyticalGraphics == null ? null : new List<StyledModelLine>();
        int resyncs = 0;
        // The walk stops with DecodeStop. Each catch sits in a small helper: in the browser's AOT build a method that
        // catches an exception goes on in the interpreter from its handler to its end, so a catch here would run the
        // rest of this walk, and everything after it, interpreted.
        bool stopped = false;
        try
        {
            if (!TryReadRootFields(c, rootFields)) stopped = true;
            else
            {
                if (dbg)
                    DiagnosticSink.WriteLine($"  V2 eid={elementId} root bbox=[{string.Join(',', c.RootBoundingBox ?? [])}] tight=[{string.Join(',', c.RootTightBoundingBox ?? [])}]");
                for (int qi = 0; qi < c.Queue.Count; qi++)
                {
                    int itemStart = c.Pos;
                    if (targeted) c.DebugItemStarts.Add(itemStart);
                    if (TryWalkQueueItem(c, qi, itemStart, resyncs, analyticalLines, collectDetailGraphics != null)) continue;
                    if (requireCompleteWalk) return null;
                    if (dbg)
                    {
                        var failed = qi < c.Queue.Count ? c.Queue[qi] : default;
                        var previous = qi > 0 && qi - 1 < c.Queue.Count ? c.Queue[qi - 1] : default;
                        int hexStart = Math.Max(c.BlockStart, itemStart);
                        int hexLen = Math.Min(192, c.BlockEnd - hexStart);
                        DiagnosticSink.WriteLine($"  V2 decode-stop qi={qi} cls={failed.Cls} handle={failed.V} prevCls={previous.Cls} prevHandle={previous.V} start={itemStart} pos={c.Pos} bytes={BitConverter.ToString(c.D, hexStart, hexLen)}");
                        var failedSchema = TfBlockDeserializer.SerializationFields(failed.Cls);
                        if (failedSchema != null)
                            DiagnosticSink.WriteLine($"    schema {failed.Cls}: {string.Join(" | ", failedSchema.Select(f => $"{f.Declaring}.{f.Name}:t{f.Type:X2}/m{f.Mods:X2}/r{f.Ref}/n{f.Cnt}"))}");
                        File.WriteAllLines(Path.Combine(Path.GetTempPath(), $"grep_schema_{elementId}_queue.txt"),
                            c.Queue.Select((x, index) => $"{index}\t{x.Cls}\t{x.V}\t{(index < c.DebugItemStarts.Count ? c.DebugItemStarts[index] : -1)}"));
                    }
                    if (MeshDiagPath != null && c.StopNote == null && qi < c.Queue.Count)
                        c.StopNote = $"qi={qi}/{c.Queue.Count} cls={c.Queue[qi].Cls}"
                            + $"({R22ClassDefs.Names.GetValueOrDefault(c.Queue[qi].Cls)}) pos={itemStart - c.BlockStart}";
                    // Format-variant boundary or a zero gap left by desync recovery: scan forward
                    // for the next GInfoBlob anchor and relock the queue there.
                    if (++resyncs > 64 || !TryResync(c, ref qi)) { stopped = true; break; }
                }
            }
        }
        catch (DecodeStop) { stopped = true; }
        catch (Exception ex) { if (requireCompleteWalk) return null; if (dbg) DiagnosticSink.WriteLine($"  V2 exc {ex.GetType().Name}: {ex.Message} at pos={c.Pos} faces={c.FaceCount} edges={c.Edges.Count}"); }
        if (stopped)
        {
            if (requireCompleteWalk) return null;
            if (dbg) DiagnosticSink.WriteLine($"  V2 stop at pos={c.Pos}/{c.End} faces={c.FaceCount} edges={c.Edges.Count} queue={c.Queue.Count}");
        }
        if (sheetImages != null && c.Pos != c.End) sheetImages.Clear();

        if (requireCompleteWalk && c.Pos != c.End) return null;
        if (collectAnalyticalGraphics != null)
        {
            if (analyticalLines is { Count: > 0 } && c.Queue.Count > 1
                && c.Queue[0].Cls == 2009 && c.QueueLinks[0] == (-1, "m_subNodes")
                && c.Queue.Skip(1).All(item => item.Cls == 1736)
                && c.QueueLinks.Skip(1).All(link => link == (0, "m_subNodes")))
                collectAnalyticalGraphics(analyticalLines);
            return null;
        }
        if (collectPretaggedSymbols != null)
        {
            if (BuildPretaggedSymbols(c) is { } symbols) collectPretaggedSymbols(symbols);
            return null;
        }
        if (collectLegendHolder != null)
        {
            if (BuildLegendHolderGraphics(c) is { } holder) collectLegendHolder(holder);
            return null;
        }
        if (collectImportedCad != null)
        {
            AddImportedCadRegionsAndInstances(c);
            if (c.ImportedCad is { Count: > 0 } && OrderedImportedCadGraphics(c) is { Count: > 0 } graphics)
                collectImportedCad(graphics);
            return null;
        }

        // Grammar-first harvest of a large unwalked tail: post-gap objects belong to queue entries
        // whose parents were never walked (never enqueued) - the queue can't reach them, but the
        // object grammar identifies them directly.
        if (HarvestsTail(c.BlockEnd - c.Pos, c.Queue.Count)) HarvestTail(c);

        if (dbg) DiagnosticSink.WriteLine($"  V2 eid={elementId} done pos={c.Pos}/{c.End} faces={c.FaceCount} edges={c.Edges.Count} direct={c.DirectSurfaceByFace.Count} harvested={c.HarvestSurf.Count}");
        if (targeted)
        {
            foreach (var conditionGroup in c.Queue
                .Select((item, index) => (item.Cls, item.V, Index: index))
                .Where(item => item.Cls is >= 1992 and <= 2003)
                .GroupBy(item => item.Cls).OrderBy(group => group.Key))
            {
                var valueGroups = conditionGroup.Select(item => c.QueueInts.GetValueOrDefault(item.Index))
                    .Where(values => values != null)
                    .Select(values => string.Join(',', values!.OrderBy(pair => pair.Key)
                        .Select(pair => $"{pair.Key}={pair.Value}")))
                    .GroupBy(value => value).OrderByDescending(group => group.Count())
                    .Select(group => $"[{group.Key}]x{group.Count()}");
                DiagnosticSink.WriteLine($"    condition-class {conditionGroup.Key}: count={conditionGroup.Count()} values={string.Join(' ', valueGroups)}");
            }
            var graphPath = Path.Combine(Path.GetTempPath(), $"grep_schema_{elementId}_{classId}_graph.tsv");
            File.WriteAllLines(graphPath, new[] { "queue\tclass\tname\thandle\tparent\tfield\tginfo\tints\tdoubles\tbytes" }
                .Concat(c.Queue.Select((item, index) =>
                {
                    var link = index < c.QueueLinks.Count ? c.QueueLinks[index] : (-2, "<missing>");
                    string ints = c.QueueInts.TryGetValue(index, out var iv)
                        ? string.Join(';', iv.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")) : "";
                    string doubles = c.QueueDoubles.TryGetValue(index, out var dv)
                        ? string.Join(';', dv.OrderBy(x => x.Key).Select(x => $"{x.Key}=[{string.Join(',', x.Value.Select(v => v.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)))}]")) : "";
                    string bytes = c.QueueBytes.TryGetValue(index, out var bv)
                        ? string.Join(';', bv.OrderBy(x => x.Key).Select(x => $"{x.Key}=[{string.Join(',', x.Value)}]")) : "";
                    string name = R22ClassDefs.Names.GetValueOrDefault(item.Cls) ?? "";
                    string ginfo = c.ObjectGInfo.TryGetValue(item.V, out var gi)
                        ? $"tag={gi.Tag};control={gi.Control};category={gi.Category};flags=0x{gi.Flags:X8}" : "";
                    return $"{index}\t{item.Cls}\t{name}\t{item.V}\t{link.Item1}\t{link.Item2}\t{ginfo}\t{ints}\t{doubles}\t{bytes}";
                })));
            DiagnosticSink.WriteLine($"    object graph: {graphPath}");
            var edgePath = Path.Combine(Path.GetTempPath(), $"grep_schema_{elementId}_{classId}_edges.tsv");
            File.WriteAllLines(edgePath,
                new[] { "queue\thandle\tfaceA\tfaceB\tnextA\tnextB\tprevA\tprevB\tflags\tginfo\tinterior" }
                    .Concat(c.Edges.Select(edge =>
                    {
                        string ginfo = c.ObjectGInfo.TryGetValue((int)edge.Handle, out var gi)
                            ? $"tag={gi.Tag};control={gi.Control};category={gi.Category};flags=0x{gi.Flags:X8}"
                            : "";
                        return $"{edge.QueueIndex}\t{edge.Handle}\t{edge.FaceA}\t{edge.FaceB}"
                            + $"\t{edge.NextA}\t{edge.NextB}\t{edge.PrevA}\t{edge.PrevB}"
                            + $"\t0x{edge.Flags:X2}\t{ginfo}\t{edge.Interior.Count}";
                    })));
            var edgePointPath = Path.Combine(Path.GetTempPath(), $"grep_schema_{elementId}_{classId}_edge_points.tsv");
            var edgePointLines = new List<string>
            {
                "queue\thandle\tpoint\tkind\tfaceA\tuA\tvA\tfaceB\tuB\tvB",
            };
            string Number(double value) => value.ToString("G17",
                System.Globalization.CultureInfo.InvariantCulture);
            foreach (var edge in c.Edges)
            {
                var points = new List<(string Kind, EdgeUV Point)> { ("start", edge.Start) };
                points.AddRange(edge.Interior.Select(point => ("interior", point)));
                points.Add(("end", edge.EndP));
                for (int pointIndex = 0; pointIndex < points.Count; pointIndex++)
                {
                    var point = points[pointIndex];
                    edgePointLines.Add($"{edge.QueueIndex}\t{edge.Handle}\t{pointIndex}\t{point.Kind}"
                        + $"\t{edge.FaceA}\t{Number(point.Point.UA)}\t{Number(point.Point.VA)}"
                        + $"\t{edge.FaceB}\t{Number(point.Point.UB)}\t{Number(point.Point.VB)}");
                }
            }
            File.WriteAllLines(edgePointPath, edgePointLines);
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), $"grep_schema_{elementId}_loops.tsv"),
                new[] { "queue\thandle\tparentFaceOrLoop\tfield\tpFace\tnext\tprev\topen" }
                    .Concat(c.SpaceEdgeLoops.OrderBy(pair => pair.Key).Select(pair =>
                    {
                        var (parent, field) = pair.Key < c.QueueLinks.Count ? c.QueueLinks[pair.Key] : (-1, "");
                        string owner = parent >= 0 && parent < c.Queue.Count ? $"{c.Queue[parent].Cls}/{c.Queue[parent].V}" : "-";
                        return $"{pair.Key}\t{c.Queue[pair.Key].V}\t{owner}\t{field}\t{pair.Value.Face}\t{pair.Value.Next}\t{pair.Value.Prev}\t{pair.Value.Open}";
                    })));
            DiagnosticSink.WriteLine($"    authored edges: {edgePath}; points: {edgePointPath}");
            foreach (var filter in c.Queue.Select((item, index) => (item.Cls, item.V, Index: index))
                .Where(item => item.Cls == 2015))
            {
                var childIndices = c.QueueChildren.GetValueOrDefault(filter.Index) ?? [];
                var conditions = childIndices.Where(childIndex => c.QueueLinks[childIndex].Field == "m_oConditions").ToList();
                if (conditions.Count == 0) continue;
                DiagnosticSink.WriteLine($"    filter q{filter.Index}/h{filter.V}: "
                    + string.Join(" | ", childIndices.Select(childIndex =>
                    {
                        var child = c.Queue[childIndex];
                        return $"{c.QueueLinks[childIndex].Field}->q{childIndex}/h{child.V}/{child.Cls}";
                    })));
                foreach (int conditionIndex in conditions)
                {
                    var condition = c.Queue[conditionIndex];
                    var values = c.QueueInts.GetValueOrDefault(conditionIndex);
                    var vectors = c.QueueDoubles.GetValueOrDefault(conditionIndex);
                    var bytes = c.QueueBytes.GetValueOrDefault(conditionIndex);
                    DiagnosticSink.WriteLine($"      condition q{conditionIndex}/h{condition.V}/{condition.Cls}: "
                        + (values == null ? "" : string.Join(',', values.Select(pair => $"{pair.Key}={pair.Value}")))
                        + (vectors == null ? "" : " " + string.Join(',', vectors.Select(pair => $"{pair.Key}=[{string.Join(',', pair.Value.Select(v => v.ToString("G8")))}]")))
                        + (bytes == null ? "" : " " + string.Join(',', bytes.Select(pair => $"{pair.Key}=[{string.Join(',', pair.Value)}]"))));
                }
            }
        }
        // BuildGeometry computes MeshEdgeBounds only when a directly decoded cylinder is present.
        // The wall candidate must have these bounds on every face.
        if (requireCylinderEdgeBounds && !c.DirectSurfaceByFace.Values.Any(surface => surface.Kind == SurfKind.Cylinder)
            && !IsDecodeTracingEnabled())
            return null;
        if (collectPlanFixtures != null && c.Pos == c.End && resyncs == 0
            && ReadPlanFixtureGraphics(c) is { } planGraphics)
            collectPlanFixtures(planGraphics);
        if (collectDetailGraphics != null && c.Pos == c.End && resyncs == 0)
        {
            var fills = ReadDetailSymbolFills(c);
            var repetition = ReadRepeatingDetail(c);
            var lines = ReadDetailSymbolLines(c);
            var symbolLines = ReadAnnotationSymbolLines(c);
            var symbolFills = ReadAnnotationSymbolFills(c);
            if (fills != null || repetition != null || lines != null || symbolLines != null || symbolFills != null)
                collectDetailGraphics(new(fills, repetition, lines, symbolLines, symbolFills));
        }
        var built = BuildRepresentation(c, requireCompleteWalk, measureSourceNodes, measureLighting, measureFills, bodyMeasure);
        if (built != null && c.Pos == c.End)
        {
            built.ViewFacingLines = ReadViewFacingLines(c);
            if (resyncs == 0)
            {
                built.DoorPlanSymbols = ReadDoorPlanSymbols(c);
                built.WindowPlanSymbols = ReadDoorPlanSymbols(c, lineDrawings: true);
                built.CoarseStrokes = ReadCoarseStrokes(c);
                built.PipeElbow = ReadCoarsePipeElbow(c);
                built.BelowFineStrokes = ReadCoarseStrokes(c, belowFine: true);
                built.BelowFineTopStrokes = ReadCoarseStrokes(c, belowFine: true, fromAbove: true);
                built.BodyOnlyInFine = built.BelowFineStrokes != null && HasBodyOnlyAt(c, 3);
                built.BodyOnlyAboveCoarse = built.CoarseStrokes != null && HasBodyOnlyAt(c, 2, 3);
            }
        }
        if (built != null && !includeNonVisible && t_detailLevel == 0
            && c.Queue.Any(node => (node.Cls == SolidClass || ShouldAttachSymbolGeometry(node.Cls))
                && c.ObjectGInfo.TryGetValue(node.V, out var info) && IsHiddenInstanceVariant(info.Flags)))
        {
            // Retain only this block, not the decompressed partition; decode quantities only when a consumer needs them.
            built.SetCoarseQuantityFactory(
                CoarseQuantityFactory(d.AsSpan(blockStart, payloadEnd - blockStart).ToArray(), dataSize, nativeWallBody));
        }
        if (MeshDiagPath != null) WriteMeshDiag(c, built, payloadEnd - blockStart);
        if (includeDetailLevels && built is { HasDetailLevelAlternatives: true })
        {
            // Detail conditions filter the decoded graph during geometry building.
            // Full diagnostics also report the field walk for each representation.
            bool replayDiagnostics = c.Debug || MeshDiagPath != null
                || Environment.GetEnvironmentVariable("RVTIO_TOPO") is { Length: > 0 };
            PopulateVisibleDetailLevels(c, built,
                replayDiagnostics ? () => ParseCore(d, blockStart, dataSize, nativeWallBody) : null);
        }
        return built;
    }

    private static void PopulateVisibleDetailLevels(Cur c, GRepData built, Func<GRepData?>? replay)
    {
        int previousLevel = t_detailLevel;
        try
        {
            var coarse = BuildAtLevel(CoarseDetailLevel);
            if (!ReferenceEquals(built, coarse) && !IsSameDetailLevelGeometry(built, coarse)) built.Coarse = coarse;
            if (replay == null && SameDetailFilters(c, CoarseDetailLevel, MediumDetailLevel))
            {
                // Keep separate level identities for quantity checks while sharing their decoded geometry.
                if (built.Coarse != null) built.Medium = coarse with { };
                built.HasDetailLevelAlternatives = built.Medium != null;
                return;
            }

            var medium = BuildAtLevel(MediumDetailLevel);
            if (!ReferenceEquals(built, medium) && !IsSameDetailLevelGeometry(built, medium)) built.Medium = medium;
            // The flag stays only for a Medium body that differs; an equal one is proven by the comparison above.
            built.HasDetailLevelAlternatives = built.Medium != null;
        }
        finally { t_detailLevel = previousLevel; }

        GRepData BuildAtLevel(int level)
        {
            if (replay == null && SameDetailFilters(c, FineDetailLevel, level)) return built;
            t_detailLevel = level;
            c.SawDetailCondition = false;
            if (replay != null) return replay() ?? new GRepData();

            foreach (var edge in c.Edges)
                if (edge.RawInterior is { } raw)
                {
                    // Tessellation rewrites the working points and their cached samples.
                    edge.Start = edge.RawStart;
                    edge.EndP = edge.RawEndP;
                    edge.Interior = raw;
                    edge.AuthoredStart = edge.AuthoredEndP = null;
                    edge.AuthoredInterior = null;
                    edge.SharedBoundaryPoints = null;
                    edge.FreeformShared = false;
                }
            return BuildRepresentation(c) ?? new GRepData();
        }
    }

    // The first differing branch must be at a filter the reference level visited.
    private static bool SameDetailFilters(Cur c, int reference, int level) =>
        c.ModelFilters != null && c.ModelFilters.Values.All(filter => filter.Allows(reference) == filter.Allows(level));

    private static GRepData? BuildRepresentation(Cur c, bool requireCompleteWalk = false,
        bool measureSourceNodes = false, bool measureLighting = false, bool measureFills = false,
        BodyMeasure bodyMeasure = BodyMeasure.None)
    {
        var built = BuildGeometry(c, requireCompleteWalk, measureSourceNodes, measureLighting, measureFills, bodyMeasure);
        if (built == null) return null;
        int faces = 0, edges = 0, solids = 0;
        var counts = KeepStoredClassCounts ? new Dictionary<ushort, int>() : null;
        foreach (var (cls, _) in c.Queue)
        {
            switch (cls)
            {
                case GFaceClass: faces++; break;
                case EdgeClass: edges++; break;
                case SolidClass: solids++; break;
            }
            if (counts != null) counts[cls] = counts.GetValueOrDefault(cls) + 1;
        }
        built.QueueSummary = (faces, edges, solids);
        built.QueueClassCounts = counts;
        if (faces == 0)
        {
            if (measureLighting) built.LightingBodyMeasures = (0, 0, 0);
            if (bodyMeasure != BodyMeasure.None) built.SourceBodyMeasures = (0, 0, 0);
        }
        built.HasDetailLevelAlternatives = c.SawDetailCondition;
        built.RootBoundingBox = ValidBox(c.RootBoundingBox) ? c.RootBoundingBox : null;
        return built;
    }

    /// <summary>Keep per-class object counts for the IFC type key diagnostics.</summary>
    private static readonly bool KeepStoredClassCounts = Environment.GetEnvironmentVariable("RVTIO_TYPEKEY_DIAG") is { Length: > 0 };

    private static readonly string? MeshDiagPath =
        Environment.GetEnvironmentVariable("RVTIO_MESH_DIAG") is { Length: > 0 } meshDiag ? meshDiag : null;

    internal static bool IsDecodeTracingEnabled() => MeshDiagPath != null
        || Environment.GetEnvironmentVariable("RVTIO_GREPV2_DBG") == "1"
        || Environment.GetEnvironmentVariable("RVTIO_GREPV2_DBG_ID") is { Length: > 0 }
        || Environment.GetEnvironmentVariable("RVTIO_TOPO") is { Length: > 0 }
        || Environment.GetEnvironmentVariable("RVTIO_GREP_SLOW") is { Length: > 0 };
    private static readonly object MeshDiagLock = new();
    private static readonly HashSet<string> MeshDiagSeen = new();
    private static readonly HashSet<ushort> FacetedTopologyClasses = MeshDiagPath == null ? []
        : TfBlockDeserializer.Schemas.Keys.Where(id => TfBlockDeserializer.IsSubclassOf(id, 1207))
            .Select(id => (ushort)id).ToHashSet();

    private static void WriteMeshDiag(Cur c, GRepData? built, int blockSize)
    {
        int polyMeshNodes = c.Queue.Count(item => item.Cls == 2038);
        // Blocks that hold only curves (detail lines, model lines) are not geometry candidates.
        if (polyMeshNodes == 0 && c.FtWalked.Count == 0
            && (built != null || !c.Queue.Any(item => item.Cls is 2092 or 1589 or 1243))
            && !c.FtNotes.Any(note => note.StartsWith("instance-", StringComparison.Ordinal)))
            return;
        string forms = string.Join(',', c.FtWalked.OrderBy(pair => pair.Key)
            .Select(pair => $"{pair.Key}({R22ClassDefs.Names.GetValueOrDefault(pair.Key)})x{pair.Value}"));
        string queue = string.Join(',', c.Queue.GroupBy(item => item.Cls).OrderByDescending(group => group.Count())
            .Take(8).Select(group => $"{group.Key}({R22ClassDefs.Names.GetValueOrDefault(group.Key)})x{group.Count()}"));
        string line = $"eid={c.ElementId} size={blockSize} root={c.RootClass} result={(built == null ? "null" : "geometry")} "
            + $"polymeshNodes={polyMeshNodes} forms=[{forms}] decoded={c.PolyMeshes.Count} "
            + $"dropped(owner={c.MeshDropOwner},branch={c.MeshDropBranch},flags={c.MeshDropFlags}) "
            + $"notes=[{string.Join(';', c.FtNotes.Take(12))}] stop={c.StopNote ?? "-"} pos={c.Pos - c.BlockStart}/{c.End - c.BlockStart} "
            + $"queue={c.Queue.Count} top=[{queue}] edges={c.Edges.Count} faces={built?.Faces.Count ?? -1} "
            + $"instances={built?.Instances.Count ?? c.Instances.Count}\n";
        // The same block is decoded by several passes (chunk scan, anchored walk, targeted scan).
        lock (MeshDiagLock)
            if (MeshDiagSeen.Add(line)) File.AppendAllText(MeshDiagPath!, line);
    }

    // GInfoBlob anchor: [tag][ctrl=0][gstyle][known flags]. A later release stores the style first and as a wide id.
    private static int NextGInfoAnchor(byte[] data, int start, int end)
    {
        var shape = TfBlockDeserializer.GInfoLayout;
        for (int off = start; off + shape.Size <= end; off++)
        {
            // Every accepted flag starts with 04 on little-endian machines.
            if (BitConverter.IsLittleEndian)
            {
                int skip = data.AsSpan(off + shape.Flags, end - off - (shape.Size - 1)).IndexOf((byte)0x04);
                if (skip < 0) break;
                off += skip;
            }
            if (BitConverter.ToInt32(data, off + shape.Control) != 0) continue;
            uint flags = BitConverter.ToUInt32(data, off + shape.Flags);
            if (flags is not (0x80004 or 0x88004 or 0x88204 or 0x1080004 or 0x1088004)) continue;
            if (!TfBlockDeserializer.TryPeekIdAt(data, off + shape.Category, out int style)) continue;
            if (style != -1 && !TfBlockDeserializer.IsElementKey(style, 0xFFFFFF)) continue;
            int tag = BitConverter.ToInt32(data, off + shape.Tag);
            if (tag >= -1 && tag < 0x100000) return off;
        }
        return -1;
    }

    internal sealed class DirectContextRecovery
    {
        private byte[]? buffer;
        private PartitionChunks.WindowSource? source;
        private long from, until;

        // GDirectContext3D contains only inline values. No child enters the walk,
        // so only HarvestTail can supply geometry. Keep any possible anchor.
        internal bool CanSkip(ushort classId, PartitionChunks.Block block)
        {
            if (classId != 2006 || block.WindowRange is not { } range) return false;
            buffer ??= new byte[64 * 1024];
            long start = range.Start, end = start + range.Length;
            if (range.Source != source || start < from || start > until)
            {
                source = range.Source;
                from = until = start;
            }

            // The target scan can find overlapping blocks at successive offsets.
            // Recheck the seam so even an anchor spanning two reads is visible.
            while (until < end)
            {
                long position = Math.Max(from, until - (TfBlockDeserializer.GInfoLayout.Size - 1));
                int count = (int)Math.Min(buffer.Length, end - position);
                range.Source.Read(position, buffer.AsSpan(0, count));
                if (NextGInfoAnchor(buffer, 0, count) >= 0) return false;
                until = position + count;
            }
            return true;
        }
    }

    /// <summary>Whether the unwalked tail of a block is worth a harvest. In a file read by its own layout, a block whose root gave no
    /// node is no graphics block: an identifier inside another block only looked like its header.</summary>
    internal static bool HarvestsTail(int tailLength, int nodes) =>
        tailLength > 4096 && (nodes > 0 || !TfBlockDeserializer.FileViewActive);

    /// <summary>Anchor-to-anchor structural parse of an unwalked region.</summary>
    private static void HarvestTail(Cur c)
    {
        var d = c.D;
        var anchors = new List<int>();
        for (int off = c.Pos; (off = NextGInfoAnchor(d, off, c.BlockEnd)) >= 0; off++)
            anchors.Add(off);
        if (anchors.Count < 4) return;

        int edges0 = c.Edges.Count, surfs0 = c.HarvestSurf.Count;
        // Overlapping scan windows can leak into the NEXT triplet when a GFilling is degenerate,
        // pairing the same surface with several face handles - keep only the first claim per
        // surface position.
        var claimed = new HashSet<(long, long, long, long)>();
        int g = GInfoExtra; // the file's GInfo is longer by this where its identifiers are wider
        for (int i = 0; i < anchors.Count; i++)
        {
            int a = anchors[i];
            int next = i + 1 < anchors.Count ? anchors[i + 1] : c.BlockEnd;
            int span = next - a;
            uint fl = GInfoStyle(d, a).Flags;
            // The offsets below count from a 16-byte GInfo.
            a += g;
            span -= g;

            // Edge: [blob][faceA][faceB][nextx2][prevx2][nInterior][32xn][EdgePntx2 = 64][flags]
            if (span >= 109 && a + 44 <= c.BlockEnd)
            {
                uint fa = BitConverter.ToUInt32(d, a + 16), fb = BitConverter.ToUInt32(d, a + 20);
                int nInt = BitConverter.ToInt32(d, a + 40);
                if (fa > 0 && fa < 0x100000 && fb > 0 && fb < 0x100000 && nInt >= 0 && nInt < 512
                    && 109 + 32 * nInt <= span && span <= 109 + 32 * nInt + 4)
                {
                    int interiorPos = a + 44;
                    int fp = interiorPos + 32 * nInt;
                    var e = new EdgeRec { FaceA = fa, FaceB = fb, HasEndpoints = true };
                    bool fin = true;
                    for (int pointIndex = 0; pointIndex < nInt; pointIndex++)
                    {
                        int pointPos = interiorPos + 32 * pointIndex;
                        var point = new EdgeUV
                        {
                            UA = BitConverter.ToDouble(d, pointPos),
                            VA = BitConverter.ToDouble(d, pointPos + 8),
                            UB = BitConverter.ToDouble(d, pointPos + 16),
                            VB = BitConverter.ToDouble(d, pointPos + 24),
                        };
                        if (!IsFinite(point.UA) || !IsFinite(point.VA)
                            || !IsFinite(point.UB) || !IsFinite(point.VB))
                        { fin = false; break; }
                        e.Interior.Add(point);
                    }
                    var vals = new double[8];
                    for (int k = 0; k < 8; k++)
                    {
                        vals[k] = BitConverter.ToDouble(d, fp + 8 * k);
                        if (!IsFinite(vals[k])) { fin = false; break; }
                    }
                    if (fin)
                    {
                        e.Start = new EdgeUV { UA = vals[0], VA = vals[1], UB = vals[2], VB = vals[3] };
                        e.EndP = new EdgeUV { UA = vals[4], VA = vals[5], UB = vals[6], VB = vals[7] };
                        c.Edges.Add(e);
                        continue;
                    }
                }
            }

            // EdgeLoop: face handle at +20; its surface follows in the triplet
            // [EdgeLoop][GFilling][Surface].
            if (fl is 0x80004 or 0x88204 && span >= 60 && span <= 400)
            {
                uint faceH = BitConverter.ToUInt32(d, a + 20);
                if (faceH == 0 || faceH >= 0x100000 || c.HarvestSurf.ContainsKey(faceH)) continue;
                int scanEnd = Math.Min(a + 420, c.BlockEnd);
                // Rev before cyl: a Rev payload's frame would false-match the cyl signature.
                foreach (ushort scls in (ReadOnlySpan<ushort>)[522, 3881, 983, 763])
                {
                    var found = ScanSurfacesGuided(d, a + 65, scanEnd, new List<ushort> { scls }, c.Curves);
                    if (found.Count == 1 && found[0].Kind != SurfKind.Unknown)
                    {
                        var sfound = found[0];
                        var key = ((long)Math.Round(sfound.O[0] * 1e4), (long)Math.Round(sfound.O[1] * 1e4),
                                   (long)Math.Round(sfound.O[2] * 1e4), (long)Math.Round((sfound.Env?[0] ?? 0) * 1e6));
                        if (!claimed.Add(key)) break; // surface already paired
                        c.HarvestSurf[faceH] = sfound;
                        break;
                    }
                }
            }
        }
        System.Threading.Interlocked.Add(ref DbgHarvestEdges, c.Edges.Count - edges0);
        System.Threading.Interlocked.Add(ref DbgHarvestSurfs, c.HarvestSurf.Count - surfs0);
    }

    public static long DbgHarvestEdges, DbgHarvestSurfs;

    /// <summary>
    /// Decode the flattened topology payload declared by FacetedTopology0/8. FacetedTopology0 ends
    /// after the facet array; FacetedTopology8 alone appends the edge-visibility array.
    /// </summary>
    internal static bool TryDecodeFacetedTopology(byte[] data, int start, int end,
        bool hasEdgeVisibility, int ownerQueueIndex, out PolyMeshRec mesh,
        out bool valid, out int consumed)
    {
        mesh = new PolyMeshRec { OwnerQueueIndex = ownerQueueIndex };
        valid = false;
        consumed = 0;
        int p = start;
        if (start < 0 || end < start || end > data.Length || p + 20 > end) return false;
        p += 4; // normalsFlag
        p += 12; // commonNormal (3*f32)

        bool TryReadCount(out uint count)
        {
            count = 0;
            if (p + 4 > end) return false;
            count = BitConverter.ToUInt32(data, p);
            p += 4;
            return true;
        }

        if (!TryReadCount(out uint normalCount)) return false;
        if (normalCount != 0xFFFFFFFF)
        {
            if (normalCount > 10_000_000 || p + 12L * normalCount > end) return false;
            p += checked(12 * (int)normalCount);
        }

        if (!TryReadCount(out uint pointCount)
            || pointCount == 0xFFFFFFFF || pointCount > 10_000_000
            || p + 12L * pointCount > end)
            return false;
        mesh.Points = new List<double[]>((int)pointCount);
        valid = true;
        for (int pointIndex = 0; pointIndex < pointCount; pointIndex++, p += 12)
        {
            var point = new[]
            {
                (double)BitConverter.ToSingle(data, p),
                (double)BitConverter.ToSingle(data, p + 4),
                (double)BitConverter.ToSingle(data, p + 8),
            };
            if (point.Any(value => !IsFinite(value))) valid = false;
            mesh.Points.Add(point);
        }

        if (!TryReadCount(out uint facetCount)
            || facetCount == 0xFFFFFFFF || facetCount > 20_000_000
            || p + 6L * facetCount > end)
            return false;
        mesh.Triangles = new List<(int A, int B, int C)>((int)facetCount);
        for (int facetIndex = 0; facetIndex < facetCount; facetIndex++, p += 6)
        {
            int a = BitConverter.ToUInt16(data, p);
            int b = BitConverter.ToUInt16(data, p + 2);
            int c = BitConverter.ToUInt16(data, p + 4);
            if (a >= pointCount || b >= pointCount || c >= pointCount) valid = false;
            mesh.Triangles.Add((a, b, c));
        }

        if (hasEdgeVisibility)
        {
            if (!TryReadCount(out uint edgeFlagCount)) return false;
            if (edgeFlagCount == 0xFFFFFFFF) edgeFlagCount = 0;
            if (edgeFlagCount > 20_000_000 || p + (long)edgeFlagCount > end) return false;
            mesh.EdgeVisibility = new List<byte>((int)edgeFlagCount);
            for (int flagIndex = 0; flagIndex < edgeFlagCount; flagIndex++)
                mesh.EdgeVisibility.Add(data[p + flagIndex]);
            p += (int)edgeFlagCount;
        }

        consumed = p - start;
        return true;
    }

    private static void ReadSheetImage(Cur c)
    {
        // ImageInfoScaled starts with the base/up vectors and the inline Trf basis and origin.
        ReadOnlySpan<double> basis = [1, 0, 0, 0, 1, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1];
        // The symbol id is as wide as an element id of the file; the 4-byte m_cda behind it and the two scales follow it.
        int widen = TfBlockDeserializer.IdWidthOfFile - 4;
        if (!c.CanRead(168 + widen)) return;
        int start = c.Pos;
        for (int i = 0; i < basis.Length; i++)
            if (BitConverter.ToDouble(c.D, start + 8 * i) != basis[i]) return;
        double x = BitConverter.ToDouble(c.D, start + 120);
        double y = BitConverter.ToDouble(c.D, start + 128);
        double z = BitConverter.ToDouble(c.D, start + 136);
        int symbol = TfBlockDeserializer.ReadIdAt(c.D, start + 144);
        double sx = BitConverter.ToDouble(c.D, start + 152 + widen);
        double sy = BitConverter.ToDouble(c.D, start + 160 + widen);
        if (symbol > 0 && z == 0 && Math.Abs(x) < 100 && Math.Abs(y) < 100
            && sx is > 0 and < 100 && sy is > 0 and < 100)
            c.SheetImages!.Add(new SheetImagePlacement(symbol, x, y, sx, sy));
    }

    private static ReadOnlySpan<byte> FillingRecord(Cur c, int start)
    {
        // The record is read by its Revit 2022 layout: a file of another release is brought to it first. Its GInfo is rewritten in
        // the 2022 order and size, its pattern identifier narrowed, and where it stores no m_uvScale on the placer (the scale of the
        // pattern in u and v, at byte 60) the field is zero, so that the later offsets hold and no scale is invented.
        ReadOnlySpan<byte> record = c.D.AsSpan(start, c.Pos - start);
        var shape = TfBlockDeserializer.GInfoLayout;
        int idWidth = TfBlockDeserializer.IdWidthOfFile;
        bool noUvScale = TfBlockDeserializer.FieldAbsentFromFile(1855, "m_uvScale");
        // The class tag of the data pointer is the file's own number even where nothing else differs.
        if (TfBlockDeserializer.FileViewActive)
        {
            // [GInfo][face 4][placer 42 or 58][data pointer 4 or 6][pattern id][color 4][flags 4]
            int placerSize = noUvScale ? 42 : 58;
            int dataSize = record.Length - shape.Size - 4 - placerSize - idWidth - 8;
            if (dataSize is not (4 or 6)) return default;
            var rebuilt = new byte[16 + 4 + 58 + dataSize + 12];
            BitConverter.TryWriteBytes(rebuilt.AsSpan(0), BitConverter.ToInt32(record[shape.Tag..]));
            BitConverter.TryWriteBytes(rebuilt.AsSpan(4), BitConverter.ToInt32(record[shape.Control..]));
            BitConverter.TryWriteBytes(rebuilt.AsSpan(8), TfBlockDeserializer.ReadIdAt(c.D, start + shape.Category));
            BitConverter.TryWriteBytes(rebuilt.AsSpan(12), BitConverter.ToUInt32(record[shape.Flags..]));
            int from = shape.Size, to = 16;
            record.Slice(from, 4 + 40).CopyTo(rebuilt.AsSpan(to)); // face, scale, origin, direction
            from += 44; to += 44;
            if (noUvScale)
                to += 16; // zero: a scale the file does not store is no unit scale, so the placed pattern below is not taken
            else
            {
                record.Slice(from, 16).CopyTo(rebuilt.AsSpan(to));
                from += 16; to += 16;
            }
            record.Slice(from, 2 + dataSize).CopyTo(rebuilt.AsSpan(to)); // mirrored, placed draft, data pointer
            // The class of a stored pointer is the file's number for it.
            if (dataSize == 6)
                BitConverter.TryWriteBytes(rebuilt.AsSpan(to + 2 + 4), TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(record[(from + 2 + 4)..])));
            from += 2 + dataSize; to += 2 + dataSize;
            BitConverter.TryWriteBytes(rebuilt.AsSpan(to), TfBlockDeserializer.ReadIdAt(c.D, start + from));
            from += idWidth; to += 4;
            record.Slice(from, 8).CopyTo(rebuilt.AsSpan(to));
            record = rebuilt;
        }
        return record;
    }

    private static void CaptureFacePattern(Cur c, int qi, int start)
    {
        if (c.QueueLinks[qi] is not (>= 0 and var parent, "m_pGFilling")
            || c.Queue[parent] is not (1589, var face)) return;
        var record = FillingRecord(c, start);
        if (c.RootClass == 2007 && !c.IncludeNonVisible && record.Length == 94)
        {
            var fill = record[..94];
            if (BitConverter.ToInt32(fill[16..]) == face && BitConverter.ToUInt32(fill[78..]) == 0
                && BitConverter.ToInt32(fill[82..]) is > 0 and int pattern && BitConverter.ToInt32(fill[90..]) == 4)
                (c.DetailFillCandidates ??= []).Add((parent, pattern, BitConverter.ToUInt32(fill[86..]), false));
            // A blank pattern with the saved background-color token forms the mask of a 2D symbol.
            if (BitConverter.ToInt32(fill[16..]) == face && BitConverter.ToUInt32(fill[78..]) == 0
                && BitConverter.ToInt32(fill[82..]) == -1 && BitConverter.ToUInt32(fill[86..]) == 0x01000000u
                && BitConverter.ToInt32(fill[90..]) == 34)
            {
                (c.PlanMaskCandidates ??= []).Add((parent, (uint)face));
                (c.DetailFillCandidates ??= []).Add((parent, -1, 0, true));
            }
            return;
        }
        if (record.Length != 96) return;

        // GFilling: GInfo, face back-reference, FillPatternPlacer, FillPatternData pointer, id, color, flags.
        var data = record;
        uint color = BitConverter.ToUInt32(data[88..]);
        if (BitConverter.ToInt32(data[16..]) != face
            || BitConverter.ToUInt32(data[78..]) != uint.MaxValue || BitConverter.ToUInt16(data[82..]) != 1850)
            return;
        int id = BitConverter.ToInt32(data[84..]);
        int flags = BitConverter.ToInt32(data[92..]);
        if (c.RootClass == 2007 && !c.IncludeNonVisible && id > 0 && flags == 8 && color <= DetailColorFromStyle)
            (c.DetailFillCandidates ??= []).Add((parent, id, color, true));
        if (color > 0xffffff || flags != 9) return;
        // Unit scales and an orthonormal plane basis preserve the saved model spacing.
        if (id <= 0 || BitConverter.ToDouble(data[20..]) != 1 || BitConverter.ToDouble(data[60..]) != 1
            || BitConverter.ToDouble(data[68..]) != 1 || data[76] != 0 || data[77] != 0) return;
        double u = BitConverter.ToDouble(data[28..]), v = BitConverter.ToDouble(data[36..]);
        double du = BitConverter.ToDouble(data[44..]), dv = BitConverter.ToDouble(data[52..]);
        if (!IsFinite(u) || !IsFinite(v) || !IsFinite(du) || !IsFinite(dv)
            || Math.Abs(du * du + dv * dv - 1) > 1e-9) return;
        (c.FacePatternPlacers ??= new())[(uint)face] = (id, u, v, du, dv, (int)color);
    }

    private static ModelFacePattern? PlacedFacePattern(Cur c, uint face)
    {
        if (c.FacePatternPlacers?.TryGetValue(face, out var placer) != true
            || !c.DirectSurfaceByFace.TryGetValue(face, out var surface) || surface.Kind != SurfKind.Plane
            || World(ToPlane(surface), placer.U, placer.V) is not { } origin) return null;

        var u = new double[3];
        var v = new double[3];
        for (int axis = 0; axis < 3; axis++)
        {
            u[axis] = placer.Du * surface.X[axis] + placer.Dv * surface.Y[axis];
            v[axis] = -placer.Dv * surface.X[axis] + placer.Du * surface.Y[axis];
        }
        return new ModelFacePattern(placer.Id, origin, u, v, placer.Color);
    }

    internal static void WalkQueueItem(Cur c, int qi)
    {
        if (!TryWalkQueueItem(c, qi)) throw Stop;
    }

    private static bool TryWalkQueueItem(Cur c, int qi)
    {
                var (cls, v) = c.Queue[qi];
                c.CurrentQueueIndex = qi;
                c.CurrentObjectHandle = v;
                c.CurrentObjectClass = cls;
                var qf = TfBlockDeserializer.SerializationFields(cls);
                if (qf == null) return false;
                if (cls == 2197 && c.SheetImages != null && c.QueueLinks[qi] is (int parent, "m_imageInfo")
                    && parent >= 0 && c.Queue[parent].Cls == 2022)
                    ReadSheetImage(c);
                if (c.ProbeUndo is null or { TrackTagBase: true })
                {
                    // Blob-headed items: refresh the class's tag base (tag = base + ordinal).
                    if (qf.Count > 0 && qf[0].Name == "m_GInfo" && c.CanRead(TfBlockDeserializer.GInfoLayout.Size))
                    {
                        int tag0 = BitConverter.ToInt32(c.D, c.Pos + TfBlockDeserializer.GInfoLayout.Tag);
                        if (tag0 >= 0 && tag0 < 0x100000)
                            c.TagBase[cls] = tag0 - c.ClassWalked.GetValueOrDefault(cls);
                    }
                    SetProbeValue(c.ClassWalked, cls, c.ClassWalked.GetValueOrDefault(cls) + 1, c.ProbeUndo?.ClassWalked);
                }
                if (MeshDiagPath != null && FacetedTopologyClasses.Contains(cls))
                    c.FtWalked[cls] = c.FtWalked.GetValueOrDefault(cls) + 1;
                if (c.ImportedCad != null && cls == 2037)
                    ReadImportedCadPolyline(c);
                else if (c.ImportedCad != null && cls == 2056)
                    ReadImportedCadText(c);
                else if (cls == 1589) // Face -> walk schema, record handle + surface class
                {
                    int qBefore = c.Queue.Count;
                    foreach (var sf in qf)
                    {
                        if (sf.Name == "m_renderStyleId" && sf.Type == 14 && c.CanRead(TfBlockDeserializer.IdWidthOfFile))
                            c.FaceRenderStyle[(uint)v] = TfBlockDeserializer.ReadIdAt(c.D, c.Pos);
                        if (sf.Name == "m_faceFlags_v9" && sf.Type == 5 && c.CanRead(4))
                            c.FaceFlagsV9[(uint)v] = BitConverter.ToUInt32(c.D, c.Pos);
                        if (!TryReadField(c, sf, 1)) return false;
                    }
                    c.FaceCount++;
                    c.FaceOrder.Add((uint)v);
                    // The face's m_pSurf pointer queued its surface class during the walk.
                    ushort surf = 0;
                    for (int k = qBefore; k < c.Queue.Count; k++)
                        if (c.Queue[k].Cls is 522 or 983 or 763 or 3489 or 3881 or 2158 or 3576 or 2602 or 3954)
                        {
                            surf = c.Queue[k].Cls;
                            SetProbeValue(c.SurfaceOwnerByQueueIndex, k, (uint)v, c.ProbeUndo?.SurfaceOwnerByQueueIndex);
                            SetProbeValue(c.SurfaceOwnerByHandle, (uint)c.Queue[k].V, (uint)v, c.ProbeUndo?.SurfaceOwnerByHandle);
                            break;
                        }
                    c.SurfClasses.Add(surf);
                }
                else if (cls == 1243) // Edge -> capture endpoints via schema walk
                {
                    // The fixed layout is that of Revit 2022: a category identifier of another width moves every offset.
                    if (EdgeHasFixedLayout() && TfBlockDeserializer.IdWidthOfFile == 4 && TryReadCompleteEdge(c, (uint)v, qi)) return true;
                    c.CapEdge = new EdgeRec { Handle = (uint)v, QueueIndex = qi };
                    foreach (var sf in qf)
                        if (!TryReadField(c, sf, 1)) return false;
                    if (c.CapEdge.HasEndpoints) c.Edges.Add(c.CapEdge);
                    c.CapEdge = null;
                    c.LastEdgeEnd = c.Pos; // surfaces are laid out after the edges
                }
                else if (cls == 522 || cls == 983 || cls == 763) // surfaces: read in place
                {
                    // Layout: [Envelope 4xf64 uv][orient u8] then Plane: [O,X,Y] (105 total) /
                    // CylSurf|ConeSurf: [O,X,Y,Z][R] (137).
                    // Check the length first: a block replayed from scratch is an exact-size buffer, so the
                    // envelope reads below must not run past it before the guard can raise Stop.
                    int need = cls == 522 ? 105 : 137;
                    if (!c.CanRead(need)) throw Stop;
                    var env = new double[4];
                    for (int k = 0; k < 4; k++) env[k] = BitConverter.ToDouble(c.D, c.Pos + 8 * k);
                    int fp = c.Pos + 33;
                    var sr = new SurfaceRec
                    {
                        Kind = cls == 522 ? SurfKind.Plane : cls == 983 ? SurfKind.Cylinder : SurfKind.Cone,
                        Env = env, Orient = c.D[c.Pos + 32],
                    };
                    for (int k = 0; k < 3; k++)
                    {
                        sr.O[k] = BitConverter.ToDouble(c.D, fp + 8 * k);
                        sr.X[k] = BitConverter.ToDouble(c.D, fp + 24 + 8 * k);
                        sr.Y[k] = BitConverter.ToDouble(c.D, fp + 48 + 8 * k);
                        if (cls != 522) sr.Z[k] = BitConverter.ToDouble(c.D, fp + 72 + 8 * k);
                    }
                    if (cls != 522) sr.R = BitConverter.ToDouble(c.D, fp + 96);
                    bool sane = IsFinite(sr.O[0]) && IsFinite(sr.O[1]) && IsFinite(sr.O[2])
                        && IsFinite(sr.X[0]) && IsFinite(sr.Y[0]) && (cls == 522 || IsFinite(sr.R));
                    c.Take(need);
                    if (sane && c.RootClass == 1829 && cls == 522
                        && qi < c.QueueLinks.Count
                        && c.QueueLinks[qi].ParentQueueIndex < 0
                        && c.QueueLinks[qi].Field == "m_closurePlanes")
                    {
                        c.FamilyClosurePlaneOrigin = (double[])sr.O.Clone();
                        c.FamilyClosurePlaneNormal = Normalize(Cross(sr.X, sr.Y));
                    }
                    CaptureSurface(c, qi, (uint)v, sane ? sr : new SurfaceRec { Kind = SurfKind.Unknown });
                }
                else if (cls == 2158) // HermiteSurface
                {
                    // [Envelope 4*f64][orient u8][periodic 2*u8][constructedOK u8] [nodeCount
                    // u32][nodes: point,du,dv,duv = 12*f64] [uCount u32][uParams f64*] [vCount
                    // u32][vParams f64*].
                    if (!c.CanRead(40)) throw Stop;
                    int p = c.Pos;
                    var env = new double[4];
                    for (int k = 0; k < 4; k++) env[k] = BitConverter.ToDouble(c.D, p + 8 * k);
                    p += 36;
                    uint nodeCount = BitConverter.ToUInt32(c.D, p); p += 4;
                    if (nodeCount == 0xFFFFFFFF || nodeCount > 1_000_000
                        || p + 96L * nodeCount > c.End) throw Stop;
                    var surface = new SurfaceRec
                    {
                        Kind = SurfKind.Hermite,
                        Env = env, Orient = c.D[c.Pos + 32],
                        HermiteNodes = new List<HermiteSurfaceNode>((int)nodeCount),
                    };
                    bool valid = true;
                    for (int nodeIndex = 0; nodeIndex < nodeCount; nodeIndex++, p += 96)
                    {
                        var node = new HermiteSurfaceNode();
                        for (int k = 0; k < 3; k++)
                        {
                            node.Point[k] = BitConverter.ToDouble(c.D, p + 8 * k);
                            node.Du[k] = BitConverter.ToDouble(c.D, p + 24 + 8 * k);
                            node.Dv[k] = BitConverter.ToDouble(c.D, p + 48 + 8 * k);
                            node.Duv[k] = BitConverter.ToDouble(c.D, p + 72 + 8 * k);
                        }
                        if (node.Point.Any(x => !IsFinite(x)) || node.Du.Any(x => !IsFinite(x))
                            || node.Dv.Any(x => !IsFinite(x)) || node.Duv.Any(x => !IsFinite(x)))
                            valid = false;
                        surface.HermiteNodes.Add(node);
                    }
                    double[] ReadParameters()
                    {
                        if (p + 4 > c.End) throw Stop;
                        uint count = BitConverter.ToUInt32(c.D, p); p += 4;
                        if (count == 0xFFFFFFFF) return [];
                        if (count > 1_000_000 || p + 8L * count > c.End) throw Stop;
                        var values = new double[(int)count];
                        for (int i = 0; i < values.Length; i++, p += 8)
                        {
                            values[i] = BitConverter.ToDouble(c.D, p);
                            if (!IsFinite(values[i])) valid = false;
                        }
                        return values;
                    }
                    surface.UParams = ReadParameters();
                    surface.VParams = ReadParameters();
                    c.Take(p - c.Pos);
                    if (valid && surface.UParams.Length >= 2 && surface.VParams.Length >= 2
                        && surface.HermiteNodes.Count == surface.UParams.Length * surface.VParams.Length)
                        CaptureSurface(c, qi, (uint)v, surface);
                    else
                        CaptureSurface(c, qi, (uint)v, new SurfaceRec { Kind = SurfKind.Unknown });
                }
                else if (cls == 3881) // SurfRev: frame + profile-curve ptr
                {
                    // [Envelope 4xf64][orient u8][center,X,Y,Z 12xf64][ptr profile 6] = 135b.
                    if (!c.CanRead(135)) throw Stop;
                    var env = new double[4];
                    for (int k = 0; k < 4; k++) env[k] = BitConverter.ToDouble(c.D, c.Pos + 8 * k);
                    int fp = c.Pos + 33;
                    var sr = new SurfaceRec { Kind = SurfKind.Rev, Env = env, Orient = c.D[c.Pos + 32] };
                    for (int k = 0; k < 3; k++)
                    {
                        sr.O[k] = BitConverter.ToDouble(c.D, fp + 8 * k);
                        sr.X[k] = BitConverter.ToDouble(c.D, fp + 24 + 8 * k);
                        sr.Y[k] = BitConverter.ToDouble(c.D, fp + 48 + 8 * k);
                        sr.Z[k] = BitConverter.ToDouble(c.D, fp + 72 + 8 * k);
                    }
                    uint pv = BitConverter.ToUInt32(c.D, fp + 96);
                    ushort pcls = TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(c.D, fp + 100));
                    sr.ProfileHandle = pv;
                    c.Take(135);
                    // Keep the walk in sync: the profile ptr enqueues its object.
                    if (pv != 0xFFFFFFFF && pcls != 0) Enqueue(c, pcls, (int)pv, "m_pProfile");
                    bool sane = IsFinite(sr.O[0]) && IsFinite(sr.X[0]) && IsFinite(sr.Z[0]);
                    CaptureSurface(c, qi, (uint)v, sane ? sr : new SurfaceRec { Kind = SurfKind.Unknown });
                }
                else if (cls == 1974) // GArc -> capture profile geometry
                {
                    // [GInfo 16][endParams 2xf64][xVec 3][yVec 3][radius][center 3][bFilled] =
                    // 113b. Where a file stores the category in a wider identifier its GInfo is longer by the difference (g).
                    int g = GInfoExtra;
                    if (!c.CanRead(113 + g)) throw Stop;
                    var ar = new ArcRec
                    {
                        T0 = BitConverter.ToDouble(c.D, c.Pos + 16 + g),
                        T1 = BitConverter.ToDouble(c.D, c.Pos + 24 + g),
                        R = BitConverter.ToDouble(c.D, c.Pos + 80 + g),
                    };
                    for (int k = 0; k < 3; k++)
                    {
                        ar.X[k] = BitConverter.ToDouble(c.D, c.Pos + 32 + g + 8 * k);
                        ar.Y[k] = BitConverter.ToDouble(c.D, c.Pos + 56 + g + 8 * k);
                        ar.C[k] = BitConverter.ToDouble(c.D, c.Pos + 88 + g + 8 * k);
                    }
                    CapturePlanCutCurve(c, qi, (uint)v, c.D[c.Pos + 112 + g] != 0);
                    CaptureDetailLine(c, qi, ar);
                    c.Take(113 + g);
                    if (IsFinite(ar.R) && IsFinite(ar.C[0]) && Math.Abs(ar.R) > 1e-9 && Math.Abs(ar.R) < 1e5)
                        c.Curves[(uint)v] = ar;
                }
                else if (cls == 2010) // GEllipse profile geometry
                {
                    // [GInfo 16][endParams 2*f64][center 3][xVec 3][yVec 3] [xLen f64][yLen f64] =
                    // 120 bytes (longer by g where the file's GInfo is).
                    int g = GInfoExtra;
                    if (!c.CanRead(120 + g)) throw Stop;
                    var ellipse = new ArcRec
                    {
                        T0 = BitConverter.ToDouble(c.D, c.Pos + 16 + g),
                        T1 = BitConverter.ToDouble(c.D, c.Pos + 24 + g),
                        R = BitConverter.ToDouble(c.D, c.Pos + 104 + g),
                        RY = BitConverter.ToDouble(c.D, c.Pos + 112 + g),
                    };
                    for (int k = 0; k < 3; k++)
                    {
                        ellipse.C[k] = BitConverter.ToDouble(c.D, c.Pos + 32 + g + 8 * k);
                        ellipse.X[k] = BitConverter.ToDouble(c.D, c.Pos + 56 + g + 8 * k);
                        ellipse.Y[k] = BitConverter.ToDouble(c.D, c.Pos + 80 + g + 8 * k);
                    }
                    CapturePlanCutCurve(c, qi, (uint)v, false);
                    c.Take(120 + g);
                    if (IsFinite(ellipse.R) && IsFinite(ellipse.RY)
                        && Math.Abs(ellipse.R) > 1e-9 && Math.Abs(ellipse.R) < 1e5
                        && Math.Abs(ellipse.RY) > 1e-9 && Math.Abs(ellipse.RY) < 1e5)
                        c.Curves[(uint)v] = ellipse;
                }
                else if (cls == 2028) // GNurbSpline
                {
                    // Treating those 32-byte records as four-byte handles leaves the cursor in the
                    // middle of the spline.
                    if (!TryReadField(c, qf[0], 1)) return false; // GNode.m_GInfo
                    if (!TryDecodeNurbSplinePayload(c.D, c.Pos, c.End,
                            out var curve, out int consumed))
                        throw Stop;
                    c.Take(consumed);
                    c.Curves[(uint)v] = curve;
                }
                else if (cls == 1736) // GLine -> capture as degenerate curve (R=0)
                {
                    // [GInfo 16][endParams 2xf64][origin 3][dirVec 3] = 80b (longer by g where the file's GInfo is).
                    int g = GInfoExtra;
                    if (!c.CanRead(80 + g)) throw Stop;
                    var ln = new ArcRec
                    {
                        R = 0,
                        T0 = BitConverter.ToDouble(c.D, c.Pos + 16 + g),
                        T1 = BitConverter.ToDouble(c.D, c.Pos + 24 + g),
                    };
                    for (int k = 0; k < 3; k++)
                    {
                        ln.C[k] = BitConverter.ToDouble(c.D, c.Pos + 32 + g + 8 * k);
                        ln.X[k] = BitConverter.ToDouble(c.D, c.Pos + 56 + g + 8 * k);
                    }
                    if (c.RootClass == 2007 && !c.IncludeNonVisible
                        && c.QueueLinks[qi] is (>= 0 and int parentIndex, "m_subNodes")
                        && c.Queue[parentIndex].Cls == 2015)
                    {
                        var gi = TfBlockDeserializer.GInfoLayout;
                        int style = TfBlockDeserializer.ReadIdAt(c.D, c.Pos + gi.Category);
                        uint flags = BitConverter.ToUInt32(c.D, c.Pos + gi.Flags);
                        if (style > 0 && !IsHiddenInstanceVariant(flags) && IsPhysicalBodySurface(flags))
                            (c.ViewLineCandidates ??= []).Add((qi, BitConverter.ToInt32(c.D, c.Pos + gi.Tag), style, ln));
                    }
                    CapturePlanCutCurve(c, qi, (uint)v, false);
                    CaptureDetailLine(c, qi, ln);
                    c.Take(80 + g);
                    if (IsFinite(ln.C[0]) && IsFinite(ln.X[0]))
                        c.Curves[(uint)v] = ln;
                }
                else if (cls == 2020) // GHermiteSpline profile curve
                {
                    // [GInfo 16][endParams 2*f64][periodic u8][count u32] followed by count * [t,
                    // point xyz, tangent xyz] (7*f64).
                    int g = GInfoExtra; // the file's GInfo is longer by this where its identifiers are wider
                    if (!c.CanRead(37 + g)) throw Stop;
                    var curve = new ArcRec
                    {
                        T0 = BitConverter.ToDouble(c.D, c.Pos + 16 + g),
                        T1 = BitConverter.ToDouble(c.D, c.Pos + 24 + g),
                        HermiteNodes = new List<HermiteNode>(),
                    };
                    uint count = BitConverter.ToUInt32(c.D, c.Pos + 33 + g);
                    if (count == 0xFFFFFFFF) { c.Take(37 + g); return true; }
                    if (count > 1_000_000 || !c.CanRead(37 + g + 56 * (int)count)) throw Stop;
                    int nodePos = c.Pos + 37 + g;
                    bool valid = true;
                    var (parameterAt, pointAt, tangentAt) = SplineNodeLayout();
                    for (int nodeIndex = 0; nodeIndex < count; nodeIndex++, nodePos += 56)
                    {
                        var node = new HermiteNode { T = BitConverter.ToDouble(c.D, nodePos + parameterAt) };
                        for (int k = 0; k < 3; k++)
                        {
                            node.Point[k] = BitConverter.ToDouble(c.D, nodePos + pointAt + 8 * k);
                            node.Tangent[k] = BitConverter.ToDouble(c.D, nodePos + tangentAt + 8 * k);
                        }
                        if (!IsFinite(node.T) || node.Point.Any(p => !IsFinite(p))
                            || node.Tangent.Any(p => !IsFinite(p)))
                        { valid = false; break; }
                        curve.HermiteNodes.Add(node);
                    }
                    c.Take(37 + g + 56 * (int)count);
                    if (valid && curve.HermiteNodes.Count >= 2)
                    {
                        curve.HermiteNodes.Sort((a, b) => a.T.CompareTo(b.T));
                        curve.T0 = curve.HermiteNodes[0].T;
                        curve.T1 = curve.HermiteNodes[^1].T;
                        c.Curves[(uint)v] = curve;
                    }
                }
                else if (cls == 3489) // RuledSurf: two curves + apex points
                {
                    // [Envelope 32][orient 1][ptr curve1 6][ptr curve2 6][Point1 3xf64][Point2
                    // 3xf64] = 93b.
                    if (!c.CanRead(89)) throw Stop;
                    var env = new double[4];
                    for (int k = 0; k < 4; k++) env[k] = BitConverter.ToDouble(c.D, c.Pos + 8 * k);
                    int rp = c.Pos + 33;
                    var sr = new SurfaceRec { Kind = SurfKind.Ruled, Env = env, Orient = c.D[c.Pos + 32] };
                    (uint Value, ushort Class) ReadCurvePointer()
                    {
                        if (rp + 4 > c.End) throw Stop;
                        uint value = BitConverter.ToUInt32(c.D, rp); rp += 4;
                        if (value == 0) return (0, 0);
                        if (rp + 2 > c.End) throw Stop;
                        ushort curveClass = TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(c.D, rp)); rp += 2;
                        return (value, curveClass);
                    }
                    var curve1 = ReadCurvePointer();
                    var curve2 = ReadCurvePointer();
                    uint v1 = curve1.Value, v2 = curve2.Value;
                    ushort c1 = curve1.Class, c2 = curve2.Class;
                    sr.ProfileHandle = v1; sr.ProfileHandle2 = v2;
                    if (rp + 48 > c.End) throw Stop;
                    sr.P1 = new double[3]; sr.P2 = new double[3];
                    for (int k = 0; k < 3; k++)
                    {
                        sr.P1[k] = BitConverter.ToDouble(c.D, rp + 8 * k);
                        sr.P2[k] = BitConverter.ToDouble(c.D, rp + 24 + 8 * k);
                    }
                    c.Take(rp + 48 - c.Pos);
                    if (v1 != 0xFFFFFFFF && c1 != 0) Enqueue(c, c1, (int)v1, "m_pCurve1");
                    if (v2 != 0xFFFFFFFF && c2 != 0) Enqueue(c, c2, (int)v2, "m_pCurve2");
                    CaptureSurface(c, qi, (uint)v, sr);
                }
                else if (cls is 1632 or 1663) // FacetedTopology0 / FacetedTopology8
                {
                    // Exact flattened base-class layout: FloatNormalsFacetedTopology: flags, common
                    // normal, normal array FloatFacetedTopology: point array FacetedTopology0:
                    // triangle array FacetedTopology8 only.
                    int ownerQueueIndex = qi < c.QueueLinks.Count
                        ? c.QueueLinks[qi].ParentQueueIndex : -1;
                    if (!TryDecodeFacetedTopology(c.D, c.Pos, c.End,
                        hasEdgeVisibility: cls == 1663, ownerQueueIndex,
                        out var mesh, out bool valid, out int consumed))
                        throw Stop;
                    c.Take(consumed);
                    if (valid && mesh.Points.Count > 0 && mesh.Triangles.Count > 0
                        && mesh.OwnerQueueIndex >= 0
                        && mesh.OwnerQueueIndex < c.Queue.Count
                        && c.Queue[mesh.OwnerQueueIndex].Cls == 2038)
                        c.PolyMeshes.Add(mesh);
                    else if (MeshDiagPath != null)
                        c.FtNotes.Add($"rejected:cls={cls},valid={valid},points={mesh.Points.Count},"
                            + $"facets={mesh.Triangles.Count},owner="
                            + (mesh.OwnerQueueIndex >= 0 && mesh.OwnerQueueIndex < c.Queue.Count
                                ? c.Queue[mesh.OwnerQueueIndex].Cls : -1));
                }
                else if (cls == 2238) // InstanceInfo -> symbol ref + placement
                {
                    // Layout: [m_Trf: 12xf64 = basisX/Y/Z + origin]
                    // [m_symbolId: i32] [m_cda: u32]. Preceded in-stream by the GInstance's own
                    // fields which the generic walk already consumed.
                    // A file of another release may store more fields or wider identifiers: its own size and offsets then stand.
                    if (!TryInstanceInfoShape(out int infoSize, out int basisOffset, out int originOffset, out int symbolOffset)) throw Stop;
                    if (c.Pos + infoSize > c.End) throw Stop;
                    var trf = new double[12];
                    bool ok = true;
                    for (int i = 0; i < 12; i++)
                    {
                        trf[i] = BitConverter.ToDouble(c.D, c.Pos + (i < 9 ? basisOffset + 8 * i : originOffset + 8 * (i - 9)));
                        if (!IsFinite(trf[i])) { ok = false; break; }
                    }
                    bool isElementId = TfBlockDeserializer.TryReadElementKeyAt(c.D, c.Pos + symbolOffset, out int symId);
                    if (c.Debug)
                        DiagnosticSink.WriteLine($"  V2 InstanceInfo qi={qi} ok={ok} symbol={symId} owner="
                            + (qi < c.QueueLinks.Count && c.QueueLinks[qi].ParentQueueIndex >= 0
                                ? c.Queue[c.QueueLinks[qi].ParentQueueIndex].Cls : -1)
                            + $" trf=[{string.Join(',', trf.Select(value => value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)))}]");
                    c.Take(infoSize);
                    if (ok && isElementId)
                    {
                        // The basis rows must form a plausible placement (rigid, or uniformly
                        // scaled).
                        bool plausibleBasis = IsPlausibleInstanceBasis(trf);
                        int ownerQueueIndex = qi < c.QueueLinks.Count
                            ? c.QueueLinks[qi].ParentQueueIndex : -1;
                        ushort ownerClass = ownerQueueIndex >= 0 && ownerQueueIndex < c.Queue.Count
                            ? c.Queue[ownerQueueIndex].Cls : (ushort)0;

                        // GComponentRef records component ownership, not drawable symbol geometry
                        // for the parent.
                        if (MeshDiagPath != null && !plausibleBasis)
                            c.FtNotes.Add($"instance-rejected:symbol={symId}");
                        bool hiddenVariant = ownerQueueIndex >= 0
                            && c.ObjectGInfo.TryGetValue(c.Queue[ownerQueueIndex].V, out var ownerInfo)
                            && IsHiddenInstanceVariant(ownerInfo.Flags);
                        if (MeshDiagPath != null && hiddenVariant)
                            c.FtNotes.Add($"instance-hidden:symbol={symId}");
                        if (plausibleBasis && !c.IncludeNonVisible && ownerClass == 1975
                            && c.QueueLinks[qi].Field == "m_instanceInfo" && c.DetailArrays?.ContainsKey(ownerQueueIndex) == true)
                            (c.DetailArraySymbols ??= []).Add(new(symId, trf, ownerQueueIndex));
                        if (plausibleBasis && (!hiddenVariant || c.IncludeNonVisible) && ShouldAttachSymbolGeometry(ownerClass))
                        {
                            if (c.SymbolId == 0)
                            {
                                c.SymbolId = symId;
                                c.InstTrf = trf;
                            }
                            if (!c.Instances.Any(x => x.SymbolElemId == symId
                                && x.Transform.SequenceEqual(trf)
                                && x.OwnerQueueIndex == ownerQueueIndex))
                                c.Instances.Add(new InstanceRec(
                                    symId, trf, ownerQueueIndex));
                        }
                    }
                }
                else
                {
                    foreach (var sf in qf)
                        if (!TryReadField(c, sf, 1)) return false;
                }
        return true;
    }

    /// <summary>The size of an InstanceInfo in the file being read and where the basis and the origin of its transform and its symbol
    /// lie: 104, 0, 72 and 96 in the Revit 2022 layout. False when the file stores the class in a way that does not give these places.</summary>
    internal static bool TryInstanceInfoShape(out int size, out int basis, out int origin, out int symbol)
    {
        (size, basis, origin, symbol) = (104, 0, 72, 96);
        if (!TfBlockDeserializer.FileViewActive) return true;
        if (TfBlockDeserializer.FixedShapeInFile(2238, "m_symbolId", TfBlockDeserializer.IdWidthOfFile) is not { } symbolShape
            || TfBlockDeserializer.FixedShapeInFile(2238, "m_Trf", 12 * sizeof(double)) is not { } transformShape
            || !TryTransformShape(out int basisInTransform, out int originInTransform)) return false;
        (size, basis, origin, symbol) = (symbolShape.Size, transformShape.Offset + basisInTransform,
            transformShape.Offset + originInTransform, symbolShape.Offset);
        return true;
    }

    /// <summary>Where the basis and the origin of a Trf lie in the file being read: 0 and 72 in the Revit 2022 layout.</summary>
    private static bool TryTransformShape(out int basis, out int origin)
    {
        (basis, origin) = (0, 72);
        if (!TfBlockDeserializer.FileViewActive) return true;
        if (TfBlockDeserializer.FixedShapeInFile(78, "m_3x3", 9 * sizeof(double)) is not { } basisShape
            || TfBlockDeserializer.FixedShapeInFile(78, "m_or", 3 * sizeof(double)) is not { } originShape) return false;
        (basis, origin) = (basisShape.Offset, originShape.Offset);
        return true;
    }

    private static bool EdgeHasFixedLayout() => TfBlockDeserializer.OfTable("EdgeHasFixedLayout", () => TfBlockDeserializer.SerializationFields(EdgeClass) is
        [{ Declaring: 1246, Name: "m_GInfo", Type: 14, Mods: 0 },
         { Declaring: 1244, Name: "m_pFace", Type: 14, Mods: 19, Cnt: 2 },
         { Declaring: 1244, Name: "m_next", Type: 14, Mods: 19, Cnt: 2 },
         { Declaring: 1244, Name: "m_prev", Type: 14, Mods: 19, Cnt: 2 },
         { Declaring: 1244, Name: "m_interiorEdgePnts", Type: 14, Mods: 80 },
         { Declaring: 1244, Name: "m_firstAndLastEdgePnts", Type: 14, Mods: 16, Cnt: 2, Ref: 1248 },
         { Declaring: 1244, Name: "m_flags", Type: 2, Mods: 0 }]);

    // GNode.m_GInfo, the three handle pairs, the counted UV samples, two endpoints and flags.
    // Fall back before consuming anything on a short or invalid item: the recovery walk
    // uses the exact position and partial state at which the field reader stops.
    private static bool TryReadCompleteEdge(Cur c, uint handle, int queueIndex)
    {
        const int prefix = 44, sampleSize = 32, tail = 2 * sampleSize + 1;
        int start = c.Pos;
        if (c.End - start < prefix + tail) return false;
        var bytes = c.D.AsSpan(start, c.End - start);
        int category = BitConverter.ToInt32(bytes[8..]);
        if (category < -3_000_000) return false;
        uint count = BitConverter.ToUInt32(bytes[40..]);
        if (count == uint.MaxValue) count = 0;
        if (count > 100_000 || count > (bytes.Length - prefix - tail) / sampleSize) return false;
        int endPoints = prefix + (int)count * sampleSize;
        if (handle != 0)
            c.ObjectGInfo[(int)handle] = (BitConverter.ToInt32(bytes), BitConverter.ToInt32(bytes[4..]),
                category, BitConverter.ToUInt32(bytes[12..]));
        // Dry runs discard the entire edge; its fields do not enqueue any children.
        if (c.ProbeUndo == null)
        {
            var edge = new EdgeRec
            {
                Handle = handle, QueueIndex = queueIndex, HasEndpoints = true,
                FaceA = BitConverter.ToUInt32(bytes[16..]), FaceB = BitConverter.ToUInt32(bytes[20..]),
                NextA = BitConverter.ToUInt32(bytes[24..]), NextB = BitConverter.ToUInt32(bytes[28..]),
                PrevA = BitConverter.ToUInt32(bytes[32..]), PrevB = BitConverter.ToUInt32(bytes[36..]),
                Start = System.Runtime.InteropServices.MemoryMarshal.Read<EdgeUV>(bytes[endPoints..]),
                EndP = System.Runtime.InteropServices.MemoryMarshal.Read<EdgeUV>(bytes[(endPoints + sampleSize)..]),
                Flags = bytes[endPoints + 2 * sampleSize],
            };
            if (count > 0)
            {
                System.Runtime.InteropServices.CollectionsMarshal.SetCount(edge.Interior, (int)count);
                System.Runtime.InteropServices.MemoryMarshal.Cast<byte, EdgeUV>(bytes[prefix..endPoints])
                    .CopyTo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(edge.Interior));
            }
            c.Edges.Add(edge);
        }
        c.LastEdgeEnd = c.Pos = start + endPoints + tail;
        c.CapEdge = null;
        return true;
    }

    /// <summary>
    /// The serialized control points are homogeneous XYZW records and the full knot vector follows
    /// them inline.
    /// </summary>
    internal static bool TryDecodeNurbSplinePayload(
        byte[] data, int start, int end, out int consumed)
        => TryDecodeNurbSplinePayload(data, start, end, out _, out consumed);

    internal static bool TryDecodeNurbSplinePayload(
        byte[] data, int start, int end, out ArcRec curve, out int consumed)
    {
        curve = default;
        consumed = 0;
        if (start < 0 || end < start || end > data.Length || start + 30 > end)
            return false;
        int p = start;
        double parameter0 = BitConverter.ToDouble(data, p);
        double parameter1 = BitConverter.ToDouble(data, p + 8);
        int degree = BitConverter.ToInt32(data, p + 16);
        byte closed = data[p + 20], rational = data[p + 21];
        p += 22;
        if (!IsFinite(parameter0) || !IsFinite(parameter1)
            || degree <= 0 || degree > 64 || closed > 1 || rational > 1)
            return false;

        uint controlCount = BitConverter.ToUInt32(data, p);
        p += 4;
        if (controlCount == 0xFFFFFFFF || controlCount == 0 || controlCount > 1_000_000
            || p + 32L * controlCount + 4 > end)
            return false;
        var controls = new List<NurbControlPoint>((int)controlCount);
        for (uint controlIndex = 0; controlIndex < controlCount; controlIndex++, p += 32)
        {
            double weight = BitConverter.ToDouble(data, p);
            var point = new NurbControlPoint { Weight = weight };
            for (int component = 0; component < 3; component++)
                point.Point[component] = BitConverter.ToDouble(data, p + 8 * (component + 1));
            if (!IsFinite(weight) || point.Point.Any(value => !IsFinite(value))
                || (rational != 0 && weight == 0))
                return false;
            controls.Add(point);
        }

        uint knotCount = BitConverter.ToUInt32(data, p);
        p += 4;
        // A degree-p spline with n+1 control points has n+p+2 knots.
        if (knotCount != controlCount + (uint)degree + 1
            || p + 8L * knotCount > end)
            return false;
        var knots = new double[(int)knotCount];
        double previous = double.NegativeInfinity;
        for (uint knotIndex = 0; knotIndex < knotCount; knotIndex++, p += 8)
        {
            double knot = BitConverter.ToDouble(data, p);
            if (!IsFinite(knot) || knot < previous) return false;
            knots[knotIndex] = knot;
            previous = knot;
        }
        double domainStart = knots[degree];
        double domainEnd = knots[controls.Count];
        if (!(domainStart < domainEnd)
            || parameter0 < domainStart || parameter1 > domainEnd
            || parameter0 > parameter1)
            return false;
        curve = new ArcRec
        {
            T0 = parameter0,
            T1 = parameter1,
            NurbDegree = degree,
            NurbClosed = closed != 0,
            NurbRational = rational != 0,
            NurbControlPoints = controls,
            NurbKnots = knots,
        };
        consumed = p - start;
        return true;
    }

    internal static double[] EvaluateNurbSpline(double parameter, int degree,
        bool closed, bool rational, IReadOnlyList<NurbControlPoint> controls,
        IReadOnlyList<double> knots)
    {
        int lastControl = controls.Count - 1;
        if (degree < 1 || lastControl < degree
            || knots.Count != controls.Count + degree + 1)
            return [double.NaN, double.NaN, double.NaN];

        double domainStart = knots[degree];
        double domainEnd = knots[lastControl + 1];
        if (!IsFinite(parameter) || !IsFinite(domainStart) || !IsFinite(domainEnd)
            || domainEnd <= domainStart)
            return [double.NaN, double.NaN, double.NaN];
        if (closed)
        {
            double period = domainEnd - domainStart;
            if (parameter < domainStart || parameter > domainEnd)
            {
                parameter = domainStart + (parameter - domainStart) % period;
                if (parameter < domainStart) parameter += period;
            }
        }
        parameter = Math.Clamp(parameter, domainStart, domainEnd);

        int span;
        if (parameter >= domainEnd)
        {
            span = lastControl;
        }
        else
        {
            int low = degree, high = lastControl + 1;
            span = (low + high) / 2;
            while (parameter < knots[span] || parameter >= knots[span + 1])
            {
                if (parameter < knots[span]) high = span;
                else low = span;
                span = (low + high) / 2;
            }
        }

        var basis = new double[degree + 1];
        var left = new double[degree + 1];
        var right = new double[degree + 1];
        basis[0] = 1;
        for (int order = 1; order <= degree; order++)
        {
            left[order] = parameter - knots[span + 1 - order];
            right[order] = knots[span + order] - parameter;
            double saved = 0;
            for (int index = 0; index < order; index++)
            {
                double denominator = right[index + 1] + left[order - index];
                double term = denominator == 0 ? 0 : basis[index] / denominator;
                basis[index] = saved + right[index + 1] * term;
                saved = left[order - index] * term;
            }
            basis[order] = saved;
        }

        var result = new double[3];
        double weightSum = 0;
        for (int index = 0; index <= degree; index++)
        {
            var control = controls[span - degree + index];
            double weight = rational ? control.Weight : 1;
            double coefficient = basis[index] * weight;
            weightSum += coefficient;
            for (int component = 0; component < 3; component++)
                result[component] += coefficient * control.Point[component];
        }
        if (weightSum == 0 || !IsFinite(weightSum))
            return [double.NaN, double.NaN, double.NaN];
        for (int component = 0; component < 3; component++)
            result[component] /= weightSum;
        return result;
    }

    internal static bool ShouldAttachSymbolGeometry(ushort ownerClass)
        => ownerClass == 1976;

    /// <summary>
    /// A GInstance whose GInfo.flags carry all three visibility bits 0xE0 is a variant that is
    /// hidden for the type the symbol belongs to.
    /// </summary>
    internal static bool IsHiddenInstanceVariant(uint nodeFlags) => (nodeFlags & 0xE0u) == 0xE0u;

    private static void CapturePlanCutCurve(Cur c, int index, uint handle, bool filled)
    {
        if (c.RootClass != 2007 || c.IncludeNonVisible
            || c.QueueLinks[index] is not (>= 0 and int filter, "m_subNodes")
            || c.Queue[filter].Cls != 2015 || c.QueueLinks[filter] != (-1, "m_subNodes"))
            return;
        var gi = TfBlockDeserializer.GInfoLayout;
        int style = BitConverter.ToInt32(c.D, c.Pos + gi.Control) == 0 ? TfBlockDeserializer.ReadIdAt(c.D, c.Pos + gi.Category) : -1;
        (c.PlanCurveCandidates ??= []).Add((filter, handle, BitConverter.ToUInt32(c.D, c.Pos + gi.Flags), filled, style));
    }

    /// <summary>The curve groups a family symbol shows in a plan seen from above: a door's swing or closed leaf, or,
    /// with <paramref name="lineDrawings"/>, the groups of straight lines a window family draws in place of its model
    /// geometry. A door whose swing is split between groups of the view detail levels gets one symbol per level.</summary>
    internal static List<DoorPlanSymbol>? ReadDoorPlanSymbols(Cur c, bool lineDrawings = false)
    {
        if (c.PlanCurveCandidates == null) return null;
        var parts = new List<((double Lo, double Hi)? CutRange, ushort Condition, (int Comparison, int Level)? Detail,
            List<ArcRec> Curves, int[] Styles)>();
        foreach (var group in c.PlanCurveCandidates.GroupBy(candidate => candidate.Filter))
        {
            var conditions = c.QueueChildren.GetValueOrDefault(group.Key)?.Where(index =>
                c.QueueLinks[index].Field == "m_oConditions").ToArray();
            if (conditions is not { Length: 1 or 2 }) continue;
            var directions = conditions.Where(index => c.Queue[index].Cls is 1995 or 1996).ToArray();
            if (directions is not [int condition] || !IsHorizontalPlanCondition(c, condition, out var values))
                continue;
            (int Comparison, int Level)? detail = null;
            if (conditions.Length == 2)
            {
                int other = conditions[0] == condition ? conditions[1] : conditions[0];
                if (c.Queue[other].Cls != 1999 || c.QueueInts.GetValueOrDefault(other) is not { } saved
                    || saved.GetValueOrDefault("m_param") != 3
                    || !saved.TryGetValue("m_comp", out int comparison) || comparison is < -1 or > 5
                    || !saved.TryGetValue("m_value", out int level) || level is < 1 or > 3)
                    continue;
                detail = (comparison, level);
            }
            (double Lo, double Hi)? cutRange = null;
            if (c.Queue[condition].Cls == 1995)
            {
                if (values.GetValueOrDefault("m_rangeLo") is not [double lo]
                    || values.GetValueOrDefault("m_rangeHi") is not [double hi]
                    || !IsFinite(lo) || !IsFinite(hi) || hi <= lo)
                    continue;
                cutRange = (lo, hi);
            }
            // shortcut: require a complete set of direct line and circular-arc children.
            if (c.QueueChildren[group.Key].Count != group.Count() + conditions.Length
                || !c.ObjectGInfo.TryGetValue(c.Queue[group.Key].V, out var filterInfo)
                || (filterInfo.Flags & 0x20u) != 0)
                continue;
            var curves = new List<ArcRec>();
            foreach (var item in group)
            {
                if (item.Filled || (item.Flags & 0x20u) != 0
                    || !c.Curves.TryGetValue(item.Handle, out var curve) || curve.RY != 0 || !IsPlanCutCurve(curve))
                    break;
                curves.Add(curve);
            }
            if (curves.Count != group.Count()) continue;
            parts.Add((cutRange, c.Queue[condition].Cls, detail, curves, group.Select(item => item.StyleId).ToArray()));
        }

        bool IsSymbol(List<ArcRec> curves) => lineDrawings ? curves.All(curve => curve.R == 0)
            : curves.Any(curve => curve.R > 0) && curves.Any(curve => curve.R == 0) || IsRectangularDoorOutline(curves);
        var symbols = parts.Where(part => part.Detail == null && IsSymbol(part.Curves))
            .Select(part => new DoorPlanSymbol(part.CutRange, part.Curves, part.Styles)).ToList();
        // A door family can draw its leaf in one group and the swing of each detail level in others.
        if (symbols.Count == 0 && !lineDrawings && parts.Any(part => part.Detail != null))
            for (int level = 1; level <= 3; level++)
                foreach (var shown in parts.Where(part => part.Detail is not { } detail
                        || CompareSerializedInteger(level, detail.Comparison, detail.Level))
                    .GroupBy(part => (part.Condition, part.CutRange)))
                {
                    var curves = shown.SelectMany(part => part.Curves).ToList();
                    if (IsSymbol(curves))
                        symbols.Add(new(shown.Key.CutRange, curves,
                            shown.SelectMany(part => part.Styles).ToArray(), level));
                }
        return symbols.Count == 0 ? null : symbols;
    }
    private static bool IsRectangularDoorOutline(IReadOnlyList<ArcRec> curves)
    {
        if (curves.Count != 4 || curves.Any(curve => curve.R != 0)) return false;
        const double tolerance = 1e-8;
        for (int i = 0; i < curves.Count; i++)
        {
            var edge = curves[i];
            var next = curves[(i + 1) % curves.Count];
            double length = double.Hypot(edge.X[0], edge.X[1]);
            double nextLength = double.Hypot(next.X[0], next.X[1]);
            double dot = edge.X[0] * next.X[0] + edge.X[1] * next.X[1];
            if (!double.IsFinite(dot) || Math.Abs(dot) > tolerance * length * nextLength) return false;
            for (int axis = 0; axis < 3; axis++)
            {
                double end = edge.C[axis] + edge.T1 * edge.X[axis];
                double start = next.C[axis] + next.T0 * next.X[axis];
                if (!(Math.Abs(end - start) <= tolerance)) return false;
            }
        }
        return true;
    }

    private static bool IsHorizontalPlanCondition(Cur c, int condition,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Dictionary<string, List<double>>? values,
        bool fromBelow = false)
    {
        values = c.QueueDoubles.GetValueOrDefault(condition);
        // The direction comparison distinguishes the two sides of the family's XY plane.
        return c.QueueInts.GetValueOrDefault(condition)?.GetValueOrDefault("m_comp") == (fromBelow ? 7 : 6)
            && c.QueueBytes.GetValueOrDefault(condition)?.GetValueOrDefault("m_negateDirCondition") is [0]
            && values?.GetValueOrDefault("m_dir") is [0, 0, 1];
    }

    private static bool ExcludesTopPlan(Cur c, int node)
    {
        while (node >= 0 && node < c.QueueLinks.Count && c.QueueLinks[node] is (>= 0 and int parent, "m_subNodes"))
        {
            if (c.Queue[parent].Cls == 2015
                && c.QueueChildren.TryGetValue(parent, out var children)
                && children.Any(child => c.QueueLinks[child].Field == "m_oConditions"
                    && c.Queue[child].Cls == 1996
                    && c.QueueInts.GetValueOrDefault(child)?.GetValueOrDefault("m_comp") == 8
                    && c.QueueBytes.GetValueOrDefault(child)?.GetValueOrDefault("m_negateDirCondition") is [1]
                    && c.QueueDoubles.GetValueOrDefault(child)?.GetValueOrDefault("m_dir") is [var x, var y, var z]
                    && Math.Abs(x) < 1e-9 && Math.Abs(y) < 1e-9 && Math.Abs(Math.Abs(z) - 1) < 1e-9))
                return true;
            node = parent;
        }
        return false;
    }

    internal static PlanFixtureGraphics? ReadPlanFixtureGraphics(Cur c)
    {
        var lines = new List<StyledModelLine>();
        foreach (var group in (c.PlanCurveCandidates ?? []).GroupBy(candidate => candidate.Filter))
        {
            // The unconditional line branch is complete, including any tagged non-printing lines.
            if (c.QueueChildren[group.Key].Count != group.Count()
                || !c.ObjectGInfo.TryGetValue(c.Queue[group.Key].V, out var filterInfo)
                || (filterInfo.Flags & 0x20u) != 0
                || c.QueueChildren[group.Key].Any(index => c.QueueLinks[index].Field != "m_subNodes" || c.Queue[index].Cls != 1736))
                continue;
            var visible = group.Where(item => (item.Flags & 0x20u) == 0).ToArray();
            var strokes = new List<StyledModelLine>();
            foreach (var item in visible)
            {
                if (item.StyleId <= 0 || !c.Curves.TryGetValue(item.Handle, out var curve)
                    || !IsPlanCutCurve(curve)) break;
                var start = Enumerable.Range(0, 3).Select(i => curve.C[i] + curve.T0 * curve.X[i]).ToArray();
                var end = Enumerable.Range(0, 3).Select(i => curve.C[i] + curve.T1 * curve.X[i]).ToArray();
                if (!start.All(IsFinite) || !end.All(IsFinite) || start.SequenceEqual(end)) break;
                strokes.Add(new(start, end, item.StyleId));
            }
            if (strokes.Count == visible.Length) lines.AddRange(strokes);
        }
        var mediumProjection = ReadHorizontalFixtureProjection(c, 2);
        var coarseProjection = ReadHorizontalFixtureProjection(c, 1);
        var underside = ReadHorizontalFixtureProjection(c, 2, fromBelow: true);
        if (lines.Count == 0 && mediumProjection == null && coarseProjection == null && underside == null)
            (mediumProjection, underside) = ReadAxialFixture(c);
        return lines.Count == 0 && mediumProjection == null && coarseProjection == null && underside == null ? null
            : new(lines, lines.Count == 0 ? [] : ReadPlanFixtureMasks(c), mediumProjection, coarseProjection)
                { MediumUndersideProjection = underside };
    }

    internal static PlanFixtureProjection? ReadHorizontalFixtureProjection(Cur c, int detailLevel, bool fromBelow = false)
    {
        if (c.PlanMaskCandidates == null && c.PlanCurveCandidates == null) return null;
        var lines = new List<StyledModelLine>();
        var masks = new List<List<double[]>>();
        var curvesByFilter = (c.PlanCurveCandidates ?? []).ToLookup(candidate => candidate.Filter);
        Dictionary<uint, List<int>>? loopsByFace = null;
        FastMap<uint, EdgeRec?>? edges = null;
        foreach (var (filter, children) in c.QueueChildren)
        {
            if (c.Queue[filter].Cls != 2015 || c.QueueLinks[filter] != (-1, "m_subNodes")
                || !c.ObjectGInfo.TryGetValue(c.Queue[filter].V, out var filterInfo)
                || (filterInfo.Flags & 0x20u) != 0)
                continue;
            var conditions = children.Where(index => c.QueueLinks[index].Field == "m_oConditions").ToArray();
            if (!conditions.Any(index => c.Queue[index].Cls == 1996 && IsHorizontalPlanCondition(c, index, out _, fromBelow)))
                continue;
            if (conditions.Length > 2) return null;
            if (conditions.Length == 2)
            {
                var detailConditions = conditions.Where(index => c.Queue[index].Cls == 1999).ToArray();
                if (detailConditions is not [int detail]
                    || c.QueueInts.GetValueOrDefault(detail) is not { } values
                    || values.GetValueOrDefault("m_param") != 3
                    || !values.TryGetValue("m_comp", out int comparison) || comparison is < -1 or > 5
                    || values.GetValueOrDefault("m_value") is not (>= 1 and <= 3 and var level))
                    return null;
                if (!CompareSerializedInteger(detailLevel, comparison, level)) continue;
            }

            var drawable = children.Where(index => c.QueueLinks[index].Field == "m_subNodes").ToArray();
            var geometries = drawable.Where(index => c.Queue[index].Cls == 2092).ToArray();
            if (drawable.Length != geometries.Length + curvesByFilter[filter].Count()) return null;
            foreach (int geometry in geometries)
            {
                if (!c.ObjectGInfo.TryGetValue(c.Queue[geometry].V, out var geometryInfo)
                    || (geometryInfo.Flags & 0x20u) != 0
                    || c.PlanMaskCandidates?.Where(candidate => c.QueueLinks[candidate.FaceIndex] == (geometry, "m_pFaces"))
                        .ToArray() is not [var candidate]
                    || !c.ObjectGInfo.TryGetValue((int)candidate.Handle, out var faceInfo)
                    || (faceInfo.Flags & (DisplaySurfaceBit | 0x20u)) != DisplaySurfaceBit
                    || !c.DirectSurfaceByFace.TryGetValue(candidate.Handle, out var surface) || surface.Kind != SurfKind.Plane
                    || Math.Abs(surface.X[2]) > 1e-9 || Math.Abs(surface.Y[2]) > 1e-9
                    || !(loopsByFace ??= CompleteFaceLoops(c)).TryGetValue(candidate.Handle, out var loops))
                    return null;
                var segments = new List<(double[] A, double[] B)>();
                var loopEdges = new HashSet<uint>();
                if (TryOrderLoopRings(c, candidate.Handle, loops, edges ??= EdgesByHandle(c), ToPlane(surface), segments, loopEdges) is not { } rings)
                    return null;
                if (rings is [var mask]) masks.Add(mask);

                var styles = loopEdges.Select(edge => c.ObjectGInfo.GetValueOrDefault((int)edge)).ToArray();
                if (styles.Any(style => (style.Flags & 0x20u) == 0))
                {
                    if (styles.Select(style => style.Category).Distinct().ToArray() is not [> 0 and int styleId]
                        || styles.Any(style => (style.Flags & 0x20u) != 0))
                        return null;
                    lines.AddRange(segments.Select(segment => new StyledModelLine(segment.A, segment.B, styleId)));
                }
            }

            foreach (var item in curvesByFilter[filter])
            {
                if ((item.Flags & 0x20u) != 0) continue;
                if (item.Filled || item.StyleId <= 0 || !c.Curves.TryGetValue(item.Handle, out var curve))
                    return null;
                // An unbounded GArc stores zero for both end parameters.
                if (curve.R > 0 && curve.RY == 0 && curve.T0 == 0 && curve.T1 == 0) curve.T1 = Math.Tau;
                if (!IsPlanCutCurve(curve) || (curve.RY != 0 && (!IsFinite(curve.RY) || curve.RY < 0)))
                    return null;
                var parameters = curve.R == 0 ? [curve.T0, curve.T1]
                    : RefineAngularSamples([curve.T0, curve.T1], Math.Max(curve.R, curve.RY));
                var start = curve.Eval(parameters[0]);
                if (!start.All(IsFinite)) return null;
                foreach (double parameter in parameters.Skip(1))
                {
                    var end = curve.Eval(parameter);
                    if (!end.All(IsFinite)) return null;
                    if (!start.SequenceEqual(end)) lines.Add(new(start, end, item.StyleId));
                    start = end;
                }
            }
        }
        return lines.Count == 0 ? null : new(lines, masks);
    }

    internal static List<List<double[]>> ReadPlanFixtureMasks(Cur c)
    {
        var masks = new List<List<double[]>>();
        if (c.PlanMaskCandidates == null) return masks;
        var loopsByFace = CompleteFaceLoops(c);
        var edges = EdgesByHandle(c);
        foreach (var (faceIndex, face) in c.PlanMaskCandidates)
        {
            if (c.QueueLinks[faceIndex] is not (>= 0 and int geometry, "m_pFaces")
                || c.Queue[geometry].Cls != 2092
                || !c.ObjectGInfo.TryGetValue(c.Queue[geometry].V, out var geometryInfo)
                || (geometryInfo.Flags & 0x20u) != 0
                || c.QueueLinks[geometry] is not (>= 0 and int filter, "m_subNodes")
                || c.Queue[filter].Cls != 2015 || c.QueueLinks[filter] != (-1, "m_subNodes")
                || !c.ObjectGInfo.TryGetValue(c.Queue[filter].V, out var filterInfo) || (filterInfo.Flags & 0x20u) != 0
                || c.QueueChildren.GetValueOrDefault(filter)?.Where(i => c.QueueLinks[i].Field == "m_oConditions").ToArray()
                    is not [int condition] || c.Queue[condition].Cls != 1996 || !IsHorizontalPlanCondition(c, condition, out _)
                || !c.DirectSurfaceByFace.TryGetValue(face, out var surface) || surface.Kind != SurfKind.Plane
                || Math.Abs(surface.X[2]) > 1e-9 || Math.Abs(surface.Y[2]) > 1e-9
                || loopsByFace.GetValueOrDefault(face) is not { Count: 1 } loops
                || TryOrderLoopRings(c, face, loops, edges, ToPlane(surface), [], []) is not [var ring])
                continue;
            masks.Add(ring);
        }
        return masks;
    }

    private static bool IsPlanCutCurve(ArcRec curve)
    {
        if (!IsFinite(curve.T0) || !IsFinite(curve.T1) || curve.T1 <= curve.T0
            || !curve.C.All(IsFinite) || !curve.X.All(IsFinite) || Math.Abs(curve.X[2]) > 1e-9)
            return false;
        if (curve.R == 0) return curve.X[0] != 0 || curve.X[1] != 0;
        return curve.R > 0 && curve.T1 - curve.T0 <= Math.Tau + 1e-9
            && curve.Y.All(IsFinite) && Math.Abs(curve.Y[2]) <= 1e-9
            && Math.Abs(curve.X[0] * curve.X[0] + curve.X[1] * curve.X[1] - 1) <= 1e-9
            && Math.Abs(curve.Y[0] * curve.Y[0] + curve.Y[1] * curve.Y[1] - 1) <= 1e-9
            && Math.Abs(curve.X[0] * curve.Y[0] + curve.X[1] * curve.Y[1]) <= 1e-9;
    }

    /// <summary>The lines the filters of <paramref name="owner"/> draw for one viewing direction each, and the lines of
    /// <see cref="ReadSideViewLines"/>.</summary>
    internal static List<ViewFacingLine>? ReadViewFacingLines(Cur c, int owner = -1)
    {
        if (c.ViewLineCandidates == null) return null;
        // shortcut: require matching opposite elevation filters until asymmetric direction modes are decoded.
        var alternatives = new List<(int Tag, int Side, ViewFacingLine Line)>();
        foreach (var (index, tag, style, curve) in c.ViewLineCandidates)
        {
            int filter = c.QueueLinks[index].ParentQueueIndex;
            if (c.QueueLinks[filter].ParentQueueIndex != owner) continue;
            var conditions = c.QueueChildren.GetValueOrDefault(filter)?.Where(i =>
                i < c.QueueLinks.Count && c.QueueLinks[i].Field == "m_oConditions").ToArray();
            if (conditions is not ({ Length: 1 } or { Length: 2 })) continue;
            int direction = conditions.FirstOrDefault(i => c.Queue[i].Cls == 1996, -1);
            if (direction < 0) continue;
            int side = c.QueueInts.GetValueOrDefault(direction)?.GetValueOrDefault("m_comp") ?? 0;
            if (side is not (6 or 7)
                || c.QueueBytes.GetValueOrDefault(direction)?.GetValueOrDefault("m_negateDirCondition") is not [0]
                || c.QueueDoubles.GetValueOrDefault(direction)?.GetValueOrDefault("m_dir") is not { Count: 3 } axis
                || Normalize(axis.ToArray()) is not { } unitAxis) continue;
            (int Comparison, int Level)? detailCondition = null;
            if (conditions.Length == 2)
            {
                int detail = conditions.FirstOrDefault(i => c.Queue[i].Cls == 1999, -1);
                if (detail < 0 || (detailCondition = ReadLineDetailCondition(c, detail)) == null) continue;
            }
            if (LineEnds(curve) is not var (start, end)) continue;
            alternatives.Add((tag, side, new(start, end, unitAxis, style, detailCondition)));
        }
        var result = new List<ViewFacingLine>();
        // Family lines are often untagged, so one tag and style can hold several pairs, along one view axis or more.
        foreach (var group in alternatives.GroupBy(item => (item.Tag, item.Line.StyleId)))
        {
            var others = group.Where(item => item.Side == 7).Select(item => item.Line).ToList();
            foreach (var a in group.Where(item => item.Side == 6).Select(item => item.Line))
                for (int i = 0; i < others.Count; i++)
                {
                    var b = others[i];
                    double spacing;
                    if (a.DetailCondition != b.DetailCondition || !a.Axis.SequenceEqual(b.Axis)
                        || !(owner < 0 ? SameSpan(a, b, out spacing) : SameRun(a, b, out spacing))) continue;
                    var reverse = a.Axis.Select(value => -value).ToArray();
                    result.Add(a with { Axis = spacing >= 0 ? reverse : a.Axis });
                    result.Add(b with { Axis = spacing >= 0 ? a.Axis : reverse });
                    others.RemoveAt(i);
                    break;
                }
        }
        result.AddRange(ReadSideViewLines(c, owner));
        // An instance with lines that do not pair gets an empty list: the symbol's uncut lines must not stand in for them.
        return result.Count > 0 || owner >= 0 && alternatives.Count > 0 ? result : null;

        static bool SameSpan(ViewFacingLine a, ViewFacingLine b, out double spacing) =>
            SameProjection(a.Start, b.Start, a.Axis, out spacing)
            && SameProjection(a.End, b.End, a.Axis, out double endSpacing) && Math.Abs(spacing - endSpacing) <= 1e-9;

        // A cut back instance ends each side where its own face ends, so only the run of the two lines has to match.
        static bool SameRun(ViewFacingLine a, ViewFacingLine b, out double spacing)
        {
            spacing = 0;
            if (Normalize([a.End[0] - a.Start[0], a.End[1] - a.Start[1], a.End[2] - a.Start[2]]) is not { } u) return false;
            double Along(double[] p) => (p[0] - a.Start[0]) * u[0] + (p[1] - a.Start[1]) * u[1] + (p[2] - a.Start[2]) * u[2];
            double[] Foot(double at) => [a.Start[0] + at * u[0], a.Start[1] + at * u[1], a.Start[2] + at * u[2]];
            double from = Along(b.Start), to = Along(b.End);
            return Math.Min(Along(a.End), Math.Max(from, to)) > Math.Max(0, Math.Min(from, to))
                && SameProjection(Foot(from), b.Start, a.Axis, out spacing)
                && SameProjection(Foot(to), b.End, a.Axis, out double endSpacing) && Math.Abs(spacing - endSpacing) <= 1e-9;
        }

        static bool SameProjection(double[] a, double[] b, double[] axis, out double spacing)
        {
            double x = a[0] - b[0], y = a[1] - b[1], z = a[2] - b[2];
            spacing = x * axis[0] + y * axis[1] + z * axis[2];
            return Math.Abs(x - spacing * axis[0]) <= 1e-9 && Math.Abs(y - spacing * axis[1]) <= 1e-9
                && Math.Abs(z - spacing * axis[2]) <= 1e-9;
        }
    }

    /// <summary>The lines a family draws at a view detail level from every direction but a few, such as the webs of a
    /// joist: their group has one detail condition and, for each of those directions, a condition that turns down a view
    /// along it. The groups between it and <paramref name="owner"/> have no condition.</summary>
    private static List<ViewFacingLine> ReadSideViewLines(Cur c, int owner)
    {
        var groups = new Dictionary<int, ((int Comparison, int Level) Detail, double[][] HiddenAlong)?>();
        var lines = new List<ViewFacingLine>();
        foreach (var (index, _, style, curve) in c.ViewLineCandidates!)
        {
            int filter = c.QueueLinks[index].ParentQueueIndex;
            if (!groups.TryGetValue(filter, out var rule)) groups.Add(filter, rule = ReadRule(filter));
            if (rule is var (detail, hiddenAlong) && LineEnds(curve) is var (start, end))
                lines.Add(new(start, end, new double[3], style, detail, hiddenAlong));
        }
        return lines;

        ((int, int), double[][])? ReadRule(int filter)
        {
            (int, int)? detail = null;
            var hiddenAlong = new List<double[]>();
            foreach (int condition in Conditions(filter))
                if (c.Queue[condition].Cls == 1999 && detail == null
                    && ReadLineDetailCondition(c, condition) is { } read)
                    detail = read;
                else if (c.Queue[condition].Cls == 1996
                    && c.QueueInts.GetValueOrDefault(condition)?.GetValueOrDefault("m_comp") == 8
                    && c.QueueBytes.GetValueOrDefault(condition)?.GetValueOrDefault("m_negateDirCondition") is [1]
                    && c.QueueDoubles.GetValueOrDefault(condition)?.GetValueOrDefault("m_dir") is { Count: 3 } direction
                    && Normalize(direction.ToArray()) is { } unit)
                    hiddenAlong.Add(unit);
                else
                    return null;
            if (detail is not { } level || hiddenAlong.Count == 0 || IsHidden(filter)) return null;
            for (int parent = c.QueueLinks[filter].ParentQueueIndex; parent != owner; parent = c.QueueLinks[parent].ParentQueueIndex)
                if (parent < 0 || c.Queue[parent].Cls is not (2009 or 2015) || Conditions(parent).Any() || IsHidden(parent))
                    return null;
            return (level, hiddenAlong.ToArray());
        }

        IEnumerable<int> Conditions(int node) => c.QueueChildren.GetValueOrDefault(node)?
            .Where(i => i < c.QueueLinks.Count && c.QueueLinks[i].Field == "m_oConditions") ?? [];

        bool IsHidden(int node) => c.ObjectGInfo.TryGetValue(c.Queue[node].V, out var info) && (info.Flags & 0x20u) != 0;
    }

    private static (int Comparison, int Level)? ReadLineDetailCondition(Cur c, int condition) =>
        c.QueueInts.GetValueOrDefault(condition) is { } values && values.GetValueOrDefault("m_param") == 3
            && values.TryGetValue("m_comp", out int comparison) && comparison is >= -1 and <= 5
            && values.TryGetValue("m_value", out int level) && level is >= 1 and <= 3
            ? (comparison, level) : null;

    private static (double[] Start, double[] End)? LineEnds(ArcRec line)
    {
        var start = Enumerable.Range(0, 3).Select(i => line.C[i] + line.T0 * line.X[i]).ToArray();
        var end = Enumerable.Range(0, 3).Select(i => line.C[i] + line.T1 * line.X[i]).ToArray();
        return start.All(IsFinite) && end.All(IsFinite) && !start.SequenceEqual(end) ? (start, end) : null;
    }

    /// <summary>
    /// Plausibility gate for the 3x3 part of a serialized GInstance placement (InstanceInfo.m_Trf),
    /// which also rejects a misparsed record.
    /// </summary>
    internal static bool IsPlausibleInstanceBasis(double[] transform)
    {
        if (transform.Length < 9 || transform.Take(9).Any(value => !double.IsFinite(value))) return false;
        double Dot(int first, int second) => transform[first] * transform[second]
            + transform[first + 1] * transform[second + 1] + transform[first + 2] * transform[second + 2];
        double x = Dot(0, 0), y = Dot(3, 3), z = Dot(6, 6);
        if (x > 0.5 && x < 2 && y > 0.5 && y < 2) return true;
        const double Relative = 1e-9;
        return x > 1e-8 && x < 1e8
            && Math.Abs(y - x) <= Relative * x && Math.Abs(z - x) <= Relative * x
            && Math.Abs(Dot(0, 3)) <= Relative * x && Math.Abs(Dot(0, 6)) <= Relative * x
            && Math.Abs(Dot(3, 6)) <= Relative * x;
    }

    /// <summary>
    /// A sole root GInstance is the source of a complete resolved body stored beside it in the same
    /// GRep. Expanding that source again duplicates the occurrence.
    /// </summary>
    internal static bool ShouldAttachMappedInstance(
        bool hasCompleteResolvedBody, int rootMappedInstanceCount,
        int parentQueueIndex)
        => !hasCompleteResolvedBody
            || rootMappedInstanceCount != 1
            || parentQueueIndex >= 0;

    private static void CaptureSurface(Cur c, int queueIndex, uint surfaceHandle, SurfaceRec surface)
    {
        c.WalkedSurfaces.Add(surface);
        if (surface.Kind == SurfKind.Unknown) return;
        if (c.SurfaceOwnerByQueueIndex.TryGetValue(queueIndex, out uint faceHandle)
            || c.SurfaceOwnerByHandle.TryGetValue(surfaceHandle, out faceHandle))
            SetProbeValue(c.DirectSurfaceByFace, faceHandle, surface, c.ProbeUndo?.DirectSurfaceByFace);
    }

    internal sealed class ResyncUndo
    {
        public bool TrackTagBase;
        public readonly List<(ushort Key, int Previous, bool Existed)> ClassWalked = [];
        public readonly List<(uint Key, uint Previous, bool Existed)> SurfaceOwnerByHandle = [];
        public readonly List<(int Key, uint Previous, bool Existed)> SurfaceOwnerByQueueIndex = [];
        public readonly List<(uint Key, SurfaceRec Previous, bool Existed)> DirectSurfaceByFace = [];
        public readonly List<(uint Key, bool Previous, bool Existed)> FaceHasFirstLoop = [];
        public readonly List<int> LastLoops = [];

        public void Restore(Cur c)
        {
            RestoreProbeValues(c.ClassWalked, ClassWalked);
            RestoreProbeValues(c.SurfaceOwnerByHandle, SurfaceOwnerByHandle);
            RestoreProbeValues(c.SurfaceOwnerByQueueIndex, SurfaceOwnerByQueueIndex);
            RestoreProbeValues(c.DirectSurfaceByFace, DirectSurfaceByFace);
            RestoreProbeValues(c.FaceHasFirstLoop, FaceHasFirstLoop);
            for (int i = LastLoops.Count - 1; i >= 0; i--)
                c.LastLoops.Remove(LastLoops[i]);
            LastLoops.Clear();
        }
    }

    private static void SetProbeValue<TKey, TValue>(FastMap<TKey, TValue> map, TKey key, TValue value,
        List<(TKey Key, TValue Previous, bool Existed)>? writes) where TKey : IEquatable<TKey>
    {
        if (writes != null)
        {
            bool existed = map.TryGetValue(key, out var previous);
            writes.Add((key, previous!, existed));
        }
        map[key] = value;
    }

    private static void RestoreProbeValues<TKey, TValue>(FastMap<TKey, TValue> map,
        List<(TKey Key, TValue Previous, bool Existed)> writes) where TKey : IEquatable<TKey>
    {
        for (int i = writes.Count - 1; i >= 0; i--)
        {
            var (key, previous, existed) = writes[i];
            if (existed) map[key] = previous;
            else map.Remove(key);
        }
        writes.Clear();
    }

    /// <summary>Removes the child links of the queue entries from <paramref name="first"/> on, whichever rule of
    /// <c>Enqueue</c> recorded them, so that a rolled back trial leaves no index behind.</summary>
    internal static void ForgetQueueChildren(Cur c, int first)
    {
        for (int i = c.QueueLinks.Count - 1; i >= first; i--)
        {
            int parent = c.QueueLinks[i].ParentQueueIndex;
            if (parent >= 0 && c.QueueChildren.TryGetValue(parent, out var children) && children.Count > 0 && children[^1] == i)
                children.RemoveAt(children.Count - 1);
        }
    }

    /// <summary>
    /// Blob-anchored queue relock after a walk failure (format-variant boundary or a zero gap
    /// spliced in by desync recovery).
    /// </summary>
    private static bool TryResync(Cur c, ref int qi)
    {
        // Queue indices per class - the tag-jump target list (tag = TagBase[cls] + ordinal).
        var byClass = new Dictionary<ushort, List<int>>();
        for (int i = 0; i < c.Queue.Count; i++)
        {
            if (!byClass.TryGetValue(c.Queue[i].Cls, out var l)) byClass[c.Queue[i].Cls] = l = new();
            l.Add(i);
        }
        ResyncUndo? undo = null;

        bool DryRun(int off, int qj, bool preserveTagJumpMap = false)
        {
            var snap = (Pos: c.Pos, Q: c.Queue.Count, FO: c.FaceOrder.Count, SC: c.SurfClasses.Count,
                E: c.Edges.Count, PM: c.PolyMeshes.Count, WS: c.WalkedSurfaces.Count, FC: c.FaceCount,
                Sym: c.SymbolId, Trf: c.InstTrf, LE: c.LastEdgeEnd, Ins: c.Instances.Count, Empty: c.EmptyItems);
            // Preserve the active tag-jump enumerator. The remaining probes only validate the payload.
            var savedTagBase = preserveTagJumpMap ? new FastMap<ushort, int>(c.TagBase) : null;
            c.ProbeUndo = undo ??= new ResyncUndo();
            undo.TrackTagBase = preserveTagJumpMap;
            c.Pos = off;
            bool ok = true;
            int want = Math.Min(10, c.Queue.Count - qj);
            try
            {
                for (int k = 0; k < want; k++)
                    if (!TryWalkQueueItem(c, qj + k)) { ok = false; break; }
            }
            catch (DecodeStop) { ok = false; }
            finally { c.ProbeUndo = null; }
            // Roll the dry run back - the caller's loop re-walks for real.
            c.Pos = snap.Pos;
            c.ForgetProbeEmptyItems(snap.Empty);
            // Only existing queue entries were visited. Their new children are the appended suffix.
            ForgetQueueChildren(c, snap.Q);
            c.Queue.RemoveRange(snap.Q, c.Queue.Count - snap.Q);
            if (c.QueueLinks.Count > snap.Q)
                c.QueueLinks.RemoveRange(snap.Q, c.QueueLinks.Count - snap.Q);
            c.FaceOrder.RemoveRange(snap.FO, c.FaceOrder.Count - snap.FO);
            c.SurfClasses.RemoveRange(snap.SC, c.SurfClasses.Count - snap.SC);
            c.Edges.RemoveRange(snap.E, c.Edges.Count - snap.E);
            c.PolyMeshes.RemoveRange(snap.PM, c.PolyMeshes.Count - snap.PM);
            c.WalkedSurfaces.RemoveRange(snap.WS, c.WalkedSurfaces.Count - snap.WS);
            c.FaceCount = snap.FC; c.SymbolId = snap.Sym; c.InstTrf = snap.Trf;
            c.Instances.RemoveRange(snap.Ins, c.Instances.Count - snap.Ins);
            c.LastEdgeEnd = snap.LE; c.CapEdge = null;
            if (savedTagBase != null) c.TagBase = savedTagBase;
            undo.Restore(c);
            return ok && want >= 6;
        }

        int anchorsTried = 0;
        int anchorCap = Math.Max(160, (c.BlockEnd - c.BlockStart) / 1024);
        for (int off = c.Pos + 1; anchorsTried < anchorCap && (off = NextGInfoAnchor(c.D, off, c.BlockEnd)) >= 0; off++)
        {
            int tag = BitConverter.ToInt32(c.D, off + TfBlockDeserializer.GInfoLayout.Tag);
            anchorsTried++;

            // Tag-jump first: the anchor's tag maps to a queue ordinal per class.
            if (tag >= 0)
            {
                var tagJumpMap = c.TagBase;
                foreach (var (cls, baseT) in tagJumpMap)
                {
                    if (!byClass.TryGetValue(cls, out var lst)) continue;
                    int ord = tag - baseT;
                    // EXACT ordinal only - +/-slack is a wrong-relock source (mis-pairs
                    // FaceOrder with surfaces for the whole block).
                    if (ord >= 0 && ord < lst.Count)
                    {
                        int qj = lst[ord];
                        if (qj > qi && qj < c.Queue.Count
                            && DryRun(off, qj, ReferenceEquals(tagJumpMap, c.TagBase)))
                        { c.Pos = off; qi = qj - 1; return true; }
                    }
                }
            }

            // Fallback: window scan over the next pending items - near anchors only (distant
            // windows produced wrong relocks; distant recovery is tag-jump's job).
            if (anchorsTried <= 160)
            {
                int qHi = Math.Min(qi + 48, c.Queue.Count);
                for (int qj = qi; qj < qHi; qj++)
                    if (DryRun(off, qj)) { c.Pos = off; qi = qj - 1; return true; }
            }
        }
        return false;
    }


    private static void ReadField(Cur c, TfBlockDeserializer.TfField f, int depth)
    {
        if (!TryReadField(c, f, depth)) throw Stop;
    }

    // Recovery tests many candidate offsets. Report the common category and count
    // mismatches at the consumed position so DryRun can roll back without unwinding.
    private static bool TryReadField(Cur c, TfBlockDeserializer.TfField f, int depth)
    {
        if (depth > 48) throw Stop;

        if (f.NameIs("m_GInfo"))
        {
            // GInfo is a declared four-field value object, not opaque padding: tag, control
            // command, category ElementId, flags.
            var shape = TfBlockDeserializer.GInfoLayout;
            if (!c.CanRead(shape.Size)) return false;
            int tag = BitConverter.ToInt32(c.D, c.Pos + shape.Tag);
            int control = BitConverter.ToInt32(c.D, c.Pos + shape.Control);
            int categoryId = TfBlockDeserializer.ReadIdAt(c.D, c.Pos + shape.Category);
            uint flags = BitConverter.ToUInt32(c.D, c.Pos + shape.Flags);
            c.Take(shape.Size);
            if (categoryId < -3_000_000) return false;
            if (c.CurrentObjectHandle != 0)
                c.ObjectGInfo[c.CurrentObjectHandle] = (tag, control, categoryId, flags);
            return true;
        }

        // GRep.m_bBox / m_tightbBox are two inline XYZ points. Capture them only on the root
        // object; nested GRep objects have their own coordinate space and must not replace the
        // owning element's extent.
        if (depth == 0 && f.Declaring == 2008
            && f.Name is "m_bBox" or "m_tightbBox"
            && f.Type == 0x0D && (f.Mods >> 4) == 1 && f.Cnt == 2)
        {
            var box = new double[6];
            for (int i = 0; i < 6; i++) box[i] = c.F64();
            if (ValidBox(box))
            {
                if (f.Name == "m_tightbBox") c.RootTightBoundingBox = box;
                else c.RootBoundingBox = box;
            }
            return true;
        }

        // Surface(523).m_Envelope has NO ref in the schema but is serialized INLINE as Envelope = 2
        // uv corners x 16 bytes = 32.
        if (f.Declaring == 523 && f.Name == "m_Envelope") { c.Take(32); return true; }

        // FamilyDB serializes these POD entries as int[2], as in the exact Tf reader.
        if (c.RootClass == 1829 && f is { Declaring: 1829, Name: "m_dummyHostInsertionFaceTags",
                Type: 13, Mods: 80, Ref: null, Cnt: null })
        {
            uint count = (uint)c.U32();
            if (count == uint.MaxValue) return true;
            if (count > 1_000_000 || count > (c.End - c.Pos) / 8) throw Stop;
            c.Take((int)count * 8);
            return true;
        }
        if (c.CollectPretagged && f is { Declaring: 1829, Name: "m_pretaggingTranslations", Type: 13, Mods: 80 })
        {
            uint count = (uint)c.U32();
            if (count == uint.MaxValue) return true;
            if (count > (c.End - c.Pos) / 24) throw Stop;
            var moves = new List<double[]>((int)count);
            for (uint index = 0; index < count; index++) moves.Add([c.F64(), c.F64(), c.F64()]);
            c.PretaggingTranslations = moves;
            return true;
        }
        if (c.RootClass == 1829 && f is { Declaring: 1763, Name: "second", Type: 14, Mods: 0, Ref: 1763 })
        {
            if (TfBlockDeserializer.Schemas[1763].Name != "std::pair< int, FamSubInstDescriptor >"
                || !TfBlockDeserializer.TryGetClass(1724, out var descriptor)
                || descriptor.Name != "FamSubInstDescriptor") throw Stop;
            f = f with { Ref = 1724 };
        }

        // FamilySymbol's embedded complex-cut BRep reaches the geometry walker through
        // FamSymHandleMgr.
        if (f.Declaring == 140 && f.Name == "m_foreignElemIdRef") { c.Take(TfBlockDeserializer.IdWidthOfFile); return true; }
        if (f.Declaring == 1729 && f.Name == "m_handleMap")
        {
            uint count = (uint)c.U32();
            if (count == 0xFFFFFFFF) return true;
            if (count > 100_000) throw Stop;
            var fields = TfBlockDeserializer.SerializationFields(1730) ?? throw Stop;
            for (uint index = 0; index < count; index++)
                foreach (var field in CollectionsMarshal.AsSpan(fields)) ReadField(c, field, depth + 1);
            return true;
        }
        if (f.Declaring == 1730 && f.Name == "second")
        {
            var fields = TfBlockDeserializer.SerializationFields(1727) ?? throw Stop;
            foreach (var field in CollectionsMarshal.AsSpan(fields)) ReadField(c, field, depth + 1);
            return true;
        }
        if (f.Declaring == 1758 && f.Name == "m_flags") { c.Take(3); return true; }
        if (f.Declaring == 322 && f.Name == "second") { c.Take(TfBlockDeserializer.IdWidthOfFile); return true; }
        if (f.Declaring == 714 && f.Name == "m_params")
        {
            ReadInlineContainer(c, 715, depth);
            return true;
        }
        if (f.Declaring == 714 && f.Name == "m_geomRefHandles")
        {
            ReadInlineStruct(c, 716, depth);
            return true;
        }
        if (f.Declaring == 716 && f.Name == "m_offsetGeomMap")
        {
            ReadInlineContainer(c, 717, depth);
            return true;
        }
        if (f.Declaring == 496 && f.Name == "m_PatternPositionMap")
        {
            ReadInlineContainer(c, 497, depth);
            return true;
        }
        if (f.Declaring == 496 && f.Name == "m_substituteFaceMap")
        {
            ReadInlineContainer(c, 498, depth);
            return true;
        }
        if (f.Declaring == 497 && f.Name == "second")
        {
            ReadInlineStruct(c, 78, depth);
            return true;
        }
        if (f.Declaring == 498 && f.Name == "second")
        {
            ReadInlineStruct(c, 91, depth);
            return true;
        }

        // GHermiteSpline stores its nodes inline. One node is a 3D point, a 3D tangent and a curve
        // parameter (7 doubles = 56 bytes); the Formats schema exposes the dynamic container but
        // does not carry an item-class reference.
        if (f.Declaring == 2020 && f.Name == "m_NodeArray")
        {
            if (!c.TryU32(out int count)) return false;
            uint n = (uint)count;
            if (n == 0xFFFFFFFF) return true;
            if (n > 1_000_000) return false;
            c.Take(56 * (int)n);
            return true;
        }

        // GeomGenerator history entries have class-declared fixed widths: FaceHistEntry=16,
        // CurveHistEntry=24, EdgeHistEntry=20 bytes.
        if (f.Declaring == 97 && f.Name is "m_faceHistTable" or "m_curveHistTableSet"
            or "m_edgeHistTable" or "m_edgeHistTableReverse")
        {
            uint n = (uint)c.U32();
            if (n == 0xFFFFFFFF) return true;
            if (n > 100000) throw Stop;
            int recordSize = f.Name switch
            {
                "m_faceHistTable" => 16,
                "m_curveHistTableSet" => 24,
                _ => 20,
            };
            c.Take(recordSize * (int)n);
            return true;
        }
        // Exact spatial fallback also needs the sentinel's own face/first/last/open contract, not
        // only the back-references found on adjacent Edge objects.
        if (c.CurrentObjectClass is 1254 or 1257 && f.Declaring == 1255
            && f.Name is "m_pFace" or "m_next" or "m_prev" or "m_open")
        {
            if (!c.SpaceEdgeLoops.TryGetValue(c.CurrentQueueIndex, out var loop))
                c.SpaceEdgeLoops[c.CurrentQueueIndex] = loop = new();
            switch (f.Name)
            {
                case "m_pFace": loop.Face = (uint)c.U32(); break;
                case "m_next": loop.Next = (uint)c.U32(); break;
                case "m_prev": loop.Prev = (uint)c.U32(); break;
                case "m_open":
                    if (!c.CanRead(1)) throw Stop;
                    loop.Open = c.D[c.Pos++]; break;
            }
            return true;
        }
        // Edge back-references to its two adjacent faces (2xu32 fixed array).
        if (c.CapEdge != null && f.Name == "m_pFace")
        {
            uint a = (uint)c.U32(), b = (uint)c.U32();
            c.CapEdge.FaceA = a; c.CapEdge.FaceB = b;
            return true;
        }
        if (c.CapEdge != null && f.Name == "m_next")
        {
            c.CapEdge.NextA = (uint)c.U32();
            c.CapEdge.NextB = (uint)c.U32();
            return true;
        }
        if (c.CapEdge != null && f.Name == "m_prev")
        {
            c.CapEdge.PrevA = (uint)c.U32();
            c.CapEdge.PrevB = (uint)c.U32();
            return true;
        }
        if (f.NameIs("m_interiorEdgePnts"))
        {
            uint n = (uint)c.U32();
            if (n == 0xFFFFFFFF) return true;
            if (n > 100000) throw Stop;
            // A probe rolls its edge back. UV samples have fixed width and no value-dependent validation.
            if (c.ProbeUndo != null)
            {
                if (32L * n > c.End - c.Pos) throw Stop;
                c.Pos += (int)n * 32;
                return true;
            }
            // Each EdgePnt contains the UV coordinates in both adjacent faces. Every sample is part
            // of the serialized trim polyline; dropping them collapses a closed circular edge to a
            // zero-length chord.
            for (uint i = 0; i < n; i++)
            {
                var point = ReadUV(c);
                c.CapEdge?.Interior.Add(point);
            }
            return true;
        }
        if (f.NameIs("m_firstAndLastEdgePnts"))
        {
            var s = ReadUV(c);
            var e = ReadUV(c);
            if (c.CapEdge != null) { c.CapEdge.Start = s; c.CapEdge.EndP = e; c.CapEdge.HasEndpoints = true; }
            return true;
        }
        if (c.CapEdge != null && f.Name == "m_flags")
        {
            if (!c.CanRead(1)) throw Stop;
            c.CapEdge.Flags = c.D[c.Pos++];
            return true;
        }

        int hi = f.Mods >> 4;
        if (hi == 6) return TryReadString(c);
        if (hi == 1)
        {
            int n = f.Cnt ?? 0;
            for (int i = 0; i < n; i++)
                if (!TryReadScalar(c, f, depth)) return false;
            return true;
        }
        if (hi == 5)
        {
            if (!c.TryU32(out int count)) return false;
            uint n = (uint)count;
            if (n == 0xFFFFFFFF) return true;
            if (n > 1_000_000) return false;
            for (uint i = 0; i < n; i++)
                if (!TryReadScalar(c, f, depth)) return false;
            return true;
        }
        return TryReadScalar(c, f, depth);
    }

    /// <summary>Where the parameter, the point and the tangent of a spline node lie in its 56 bytes, as the file lays out the class: the
    /// parameter comes first in the 2022 layout, and some files store it after the point and the tangent.</summary>
    private static (int Parameter, int Point, int Tangent) SplineNodeLayout()
    {
        if (TfBlockDeserializer.SerializationFields(2021) is not { } fields) return (0, 8, 32);
        int total = 0, parameter = 0, point = 8, tangent = 32;
        foreach (var f in fields)
        {
            switch (f.Name)
            {
                case "m_iParametr": parameter = total; total += 8; break;
                case "m_iPoint": point = total; total += 24; break;
                case "m_iTangent": tangent = total; total += 24; break;
                default: return (0, 8, 32);
            }
        }
        return total == 56 ? (parameter, point, tangent) : (0, 8, 32);
    }

    private static void ReadInlineContainer(Cur c, int classId, int depth)
    {
        uint count = (uint)c.U32();
        if (count == 0xFFFFFFFF) return;
        if (count > 100_000) throw Stop;
        for (uint index = 0; index < count; index++)
            ReadInlineStruct(c, classId, depth);
    }

    private static void ReadInlineStruct(Cur c, int classId, int depth)
    {
        var fields = TfBlockDeserializer.SerializationFields(classId) ?? throw Stop;
        int start = c.Pos;
        foreach (var field in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fields)) ReadField(c, field, depth + 1);
        CountEmptyItem(c, start);
    }

    private static void CountEmptyItem(Cur c, int start)
    {
        if (c.Pos == start && ++c.EmptyItems > TfBlockDeserializer.MaxEmptyItems) throw Stop;
    }

    private static bool TryReadScalar(Cur c, TfBlockDeserializer.TfField f, int depth)
    {
        switch (f.Type)
        {
            case 0x01: case 0x02: case 0x03:
            {
                if (!c.CanRead(1)) return false;
                byte value = c.D[c.Pos++];
                bool captureConditionCut = c.CurrentObjectClass is 1995 or 1996
                    && f.Name == "m_negateDirCondition";
                if (c.CurrentQueueIndex >= 0
                    && ((c.Debug && c.CurrentObjectClass is >= 1992 and <= 2003)
                        || captureConditionCut))
                {
                    if (!c.QueueBytes.TryGetValue(c.CurrentQueueIndex, out var values))
                        c.QueueBytes[c.CurrentQueueIndex] = values = new();
                    if (!values.TryGetValue(f.Name, out var fieldValues))
                        values[f.Name] = fieldValues = new();
                    fieldValues.Add(value);
                }
                return true;
            }
            case 0x0B: return c.TryTake(8); // a 64-bit integer, which a later release stores where Revit 2022 has none
            case 0x04:
            {
                int value;
                if (f.Wide && !f.WideIdentifier)
                {
                    if (!c.CanRead(8)) return false;
                    int? narrow = TfBlockDeserializer.NarrowFieldScalar(f, LittleEndianBytes.I64(c.D, c.Pos));
                    c.Pos += 8;
                    if (narrow is not int scalar) return true;
                    value = scalar;
                }
                else if (!(f.Wide ? c.TryId(out value) : c.TryU32(out value))) return false;
                bool captureModelCondition = c.CurrentObjectClass is 1999 or 2002
                    || c.RootClass == 2007 && (c.CurrentObjectClass is 1995 or 1996) && f.Name == "m_comp"
                    || c.CollectPretagged && c.CurrentObjectClass == 1996 && f.Name == "m_comp";
                if (c.CurrentQueueIndex >= 0
                    && ((c.Debug && c.CurrentObjectClass is >= 1992 and <= 2015)
                        || captureModelCondition))
                {
                    if (!c.QueueInts.TryGetValue(c.CurrentQueueIndex, out var values))
                        c.QueueInts[c.CurrentQueueIndex] = values = new();
                    values[f.Name] = value;
                }
                return true;
            }
            case 0x05: return c.TryTake(f.Wide ? 8 : 4);
            case 0x06: return c.TryTake(4);
            case 0x07:
            {
                if (!c.TryF64(out double value)) return false;
                if (c.CurrentQueueIndex >= 0 && (c.Debug && c.CurrentObjectClass is >= 1992 and <= 2003
                    || c.RootClass == 2007 && c.CurrentObjectClass == 1995
                        && f.Name is "m_dir" or "m_rangeLo" or "m_rangeHi"
                    || c.CurrentObjectClass == 1996 && f.Name == "m_dir"
                        && c.QueueInts.GetValueOrDefault(c.CurrentQueueIndex)?.GetValueOrDefault("m_comp") is 6 or 7 or 8))
                {
                    if (!c.QueueDoubles.TryGetValue(c.CurrentQueueIndex, out var values))
                        c.QueueDoubles[c.CurrentQueueIndex] = values = new();
                    if (!values.TryGetValue(f.Name, out var fieldValues))
                        values[f.Name] = fieldValues = new();
                    fieldValues.Add(value);
                }
                return true;
            }
            case 0x0A: return c.TryTake(8);
            case 0x08: return TryReadString(c);
            case 0x09: return c.TryTake(16);
            // POD array item: ref 524(Envelope)/1248(EdgePnt) = 2xf64 UV (16b); else 3xf64 point
            // (24b). field already loops cnt times for fixed arrays (hi==1).
            case 0x0D: return c.TryTake((f.Mods >> 4) == 1 ? (f.Ref is 524 or 1248 ? 16 : 24) : 8 * (f.Cnt ?? 3));
            case 0x0E:
            {
                int lo = f.Mods & 0x0F;
                if (lo == 3) return c.TryTake(4);
                if (lo is 1 or 2) return TryReadPtr(c, f.Name);
                // A field the file stores as another class than Revit 2022 does (a handle where 2022 has a record, or the reverse).
                if (f.FileRef is int fileRef)
                {
                    if (fileRef < 0) return TryReadPoly(c, f.Name);
                    if (TfBlockDeserializer.SerializationFields(fileRef) is not { } stored) return false;
                    int storedStart = c.Pos;
                    foreach (var sf in CollectionsMarshal.AsSpan(stored))
                        if (!TryReadField(c, sf, depth + 1)) return false;
                    CountEmptyItem(c, storedStart);
                    return true;
                }
                if (f.Ref == 20)
                {
                    // GPolyMesh.m_materialID: the material of the mesh (the mesh has no faces to
                    // carry a render style).
                    if (c.CurrentObjectClass == 2038 && f.Name == "m_materialID" && c.CurrentQueueIndex >= 0
                        && c.CanRead(TfBlockDeserializer.IdWidthOfFile))
                    {
                        if (!c.QueueInts.TryGetValue(c.CurrentQueueIndex, out var meshValues))
                            c.QueueInts[c.CurrentQueueIndex] = meshValues = new();
                        meshValues[f.Name] = TfBlockDeserializer.ReadIdAt(c.D, c.Pos);
                    }
                    return c.TryTake(TfBlockDeserializer.IdWidthOfFile);
                }
                if (f.Ref.HasValue)
                {
                    var sub = TfBlockDeserializer.SerializationFields(f.Ref.Value);
                    if (sub == null) return false;
                    int itemStart = c.Pos;
                    foreach (var sf in CollectionsMarshal.AsSpan(sub))
                        if (!TryReadField(c, sf, depth + 1)) return false;
                    CountEmptyItem(c, itemStart);
                    return true;
                }
                return TryReadPoly(c, f.Name);
            }
            default: return false;
        }
    }

    // A GInfo is a tag, a control, a category identifier and flags: 16 bytes with a four-byte identifier. A decoder that reads a
    // record by its Revit 2022 offsets adds this to every offset behind the GInfo.
    private static int GInfoExtra => TfBlockDeserializer.GInfoLayout.Size - 16;

    // The category (graphics style) and the flags of the GInfo at a position, wherever the file stores them in it.
    private static (int Style, uint Flags) GInfoStyle(byte[] data, int start)
    {
        var layout = TfBlockDeserializer.GInfoLayout;
        return (TfBlockDeserializer.ReadIdAt(data, start + layout.Category), BitConverter.ToUInt32(data, start + layout.Flags));
    }

    private static bool TryReadString(Cur c)
    {
        return c.TryU32(out int count) && (uint)count <= 100000 && c.TryTake(2 * count);
    }

    private static bool TryReadPtr(Cur c, string field)
    {
        if (!c.TryU32(out int v)) return false;
        if (field == "m_pFirstLoop" && c.CurrentObjectClass == 1589)
            SetProbeValue(c.FaceHasFirstLoop, (uint)c.CurrentObjectHandle, v != 0, c.ProbeUndo?.FaceHasFirstLoop);
        else if (field == "m_nextLoop" && v == 0 && c.CurrentObjectClass is 1254 or 1257 && c.CurrentQueueIndex >= 0)
        {
            if (c.LastLoops.Add(c.CurrentQueueIndex))
                c.ProbeUndo?.LastLoops.Add(c.CurrentQueueIndex);
        }
        return v == 0 || TryReadReference(c, v, field);
    }

    private static bool TryReadPoly(Cur c, string field)
        => c.TryU32(out int v) && (v != -1 || TryReadReference(c, v, field));

    private static bool TryReadReference(Cur c, int handle, string field)
    {
        if (!c.CanRead(2)) return false;
        ushort cls = TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(c.D, c.Pos)); c.Pos += 2;
        if (cls == 4) return TryReadGInfoTail(c);
        if (!TfBlockDeserializer.HasClass(cls)) return false;
        Enqueue(c, cls, handle, field);
        return true;
    }

    private static void Enqueue(Cur c, ushort cls, int handle, string field)
        => Enqueue(c, cls, handle, field, c.CurrentQueueIndex);

    private static void Enqueue(Cur c, ushort cls, int handle, string field, int parent)
    {
        int childIndex = c.Queue.Count;
        c.Queue.Add((cls, handle));
        c.QueueLinks.Add((parent, field));
        if (parent >= 0 && (c.Debug || field == "m_oConditions"
            || c.ImportedCad != null && field is "m_subNodes" or "m_pFaces" or "m_data" or "m_fillGrids"
            || c.RootClass == 2007 && !c.IncludeNonVisible && field == "m_subNodes"
                && c.Queue[parent].Cls == 2015 && c.QueueLinks[parent] == (-1, "m_subNodes")))
        {
            if (!c.QueueChildren.TryGetValue(parent, out var children))
                c.QueueChildren[parent] = children = new();
            children.Add(childIndex);
        }
    }

    private static bool TryReadGInfoTail(Cur c)
    {
        if (!c.CanRead(2)) return false;
        ushort tk = BitConverter.ToUInt16(c.D, c.Pos); c.Pos += 2;
        if ((tk & 0xFF) != 8) return false;
        int kind = tk >> 8;
        return kind == 0 || kind == 1 && c.TryTake(6 * 8 + 2 * 4);
    }

    private static EdgeUV ReadUV(Cur c)
    {
        // EdgePnt = [(uA,vA),(uB,vB)] = 4xf64 = the point's UV in both adjacent faces.
        double ua = c.F64(), va = c.F64(), ub = c.F64(), vb = c.F64();
        return new EdgeUV { UA = ua, VA = va, UB = ub, VB = vb };
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && Math.Abs(v) < 1e7;

    private static double[] Cross(double[] first, double[] second) =>
    [
        first[1] * second[2] - first[2] * second[1],
        first[2] * second[0] - first[0] * second[2],
        first[0] * second[1] - first[1] * second[0],
    ];

    private static double[]? Normalize(double[] vector)
    {
        double length = Math.Sqrt(vector.Sum(value => value * value));
        return length > 0 && double.IsFinite(length)
            ? vector.Select(value => value / length).ToArray()
            : null;
    }

    private static bool ValidBox(double[]? box) => box is { Length: 6 }
        && box.All(IsFinite)
        && box[0] <= box[3] && box[1] <= box[4] && box[2] <= box[5];


    private static GRepData? BuildGeometry(Cur c, bool requireCompleteWalk = false, bool measureSourceNodes = false, bool measureLighting = false,
        bool measureFills = false, BodyMeasure bodyMeasure = BodyMeasure.None)
    {
        t_coarseTessellation = false;
        int enclosingUntriangulated = t_untriangulatedFaces;
        t_untriangulatedFaces = 0;
        try
        {
            var geometry = BuildGeometryCore(c, requireCompleteWalk, measureSourceNodes, measureLighting, measureFills, bodyMeasure);
            if (geometry != null) geometry.UntriangulatedFaces = t_untriangulatedFaces;
            return geometry;
        }
        finally
        {
            t_coarseTessellation = false;
            t_untriangulatedFaces = enclosingUntriangulated;
        }
    }

    /// <summary>The faces whose first loop is missing, in the order of the map.</summary>
    private static HashSet<uint> FacesWithoutFirstLoop(FastMap<uint, bool> faceHasFirstLoop)
    {
        var faces = new HashSet<uint>();
        foreach (var (face, hasFirstLoop) in faceHasFirstLoop) if (!hasFirstLoop) faces.Add(face);
        return faces;
    }

    /// <summary>The taken Geometry nodes that hold only display faces (at least <see cref="MinSolidFaces"/> of them), by node id: each
    /// with the style of its first face and the render style most of its faces carry (the smallest id on a tie, 0 when none has one).</summary>
    private static List<(int Node, int Style, int RenderStyleId)> DisplayOnlyNodes(Cur c, HashSet<uint> displayFaceHandles,
        Dictionary<uint, (int Node, int Style)> geometryNodeByFace, HashSet<int> nodesWithBodyFace)
    {
        var facesByNode = new Dictionary<int, List<uint>>();
        foreach (uint handle in displayFaceHandles)
        {
            if (!geometryNodeByFace.TryGetValue(handle, out var owner) || owner.Node <= 0 || nodesWithBodyFace.Contains(owner.Node)) continue;
            if (!facesByNode.TryGetValue(owner.Node, out var faces)) facesByNode[owner.Node] = faces = [];
            faces.Add(handle);
        }
        var nodes = new List<int>();
        foreach (var (node, faces) in facesByNode) if (faces.Count >= MinSolidFaces) nodes.Add(node);
        nodes.Sort();
        var result = new List<(int Node, int Style, int RenderStyleId)>(nodes.Count);
        var styleCounts = new Dictionary<int, int>();
        foreach (int node in nodes)
        {
            var faces = facesByNode[node];
            styleCounts.Clear();
            foreach (uint handle in faces)
                if (c.FaceRenderStyle.GetValueOrDefault(handle) is > 0 and int id)
                    styleCounts[id] = styleCounts.GetValueOrDefault(id) + 1;
            int renderStyle = 0, best = 0;
            foreach (var (id, count) in styleCounts)
                if (count > best || count == best && id < renderStyle) (renderStyle, best) = (id, count);
            result.Add((node, geometryNodeByFace[faces[0]].Style, renderStyle));
        }
        return result;
    }

    private static GRepData? BuildGeometryCore(Cur c, bool requireCompleteWalk, bool measureSourceNodes, bool measureLighting, bool measureFills,
        BodyMeasure bodyMeasure)
    {
        if (c.Edges.Count == 0 || (c.FaceOrder.Count == 0 && c.HarvestSurf.Count == 0))
            return PolyMeshGeometry(c) ?? (c.Instances.Count > 0 ? InstanceGeometry(c) : null);

        // Scan the block for Plane(522) signatures - 9 consecutive f64 [O, X, Y] where X,Y are
        // orthonormal - in stream order.
        List<SurfaceRec> surfaces;
        if (c.WalkedSurfaces.Count >= c.FaceOrder.Count && c.FaceOrder.Count > 0)
            surfaces = c.WalkedSurfaces;
        else
        {
            // HYBRID pairing: surfaces captured during the walk are byte-exact for the first N
            // faces; only the remainder (past the walk's stop position) is scanned.
            surfaces = new List<SurfaceRec>(c.WalkedSurfaces);
            if (c.SurfClasses.Count > surfaces.Count)
            {
                var rest = c.SurfClasses.GetRange(surfaces.Count, c.SurfClasses.Count - surfaces.Count);
                int scanStart = Math.Max(c.BlockStart, Math.Min(c.Pos, c.BlockEnd));
                surfaces.AddRange(ScanSurfacesGuided(c.D, scanStart, c.BlockEnd, rest, c.Curves));
            }
        }
        if (surfaces.Count == 0 && c.DirectSurfaceByFace.Count == 0 && c.HarvestSurf.Count == 0)
            return PolyMeshGeometry(c) ?? (c.Instances.Count > 0 ? InstanceGeometry(c) : null);

        int nMap = Math.Min(c.FaceOrder.Count, surfaces.Count);
        var handleToSurf = new FastMap<uint, SurfaceRec>(c.DirectSurfaceByFace);
        for (int i = 0; i < nMap; i++)
            if (!handleToSurf.ContainsKey(c.FaceOrder[i]) && surfaces[i].Kind != SurfKind.Unknown)
                handleToSurf[c.FaceOrder[i]] = surfaces[i];
        // Grammar-first harvested pairs (unwalked tails) - walked pairs take precedence.
        foreach (var kv in c.HarvestSurf)
            if (!handleToSurf.ContainsKey(kv.Key))
                handleToSurf[kv.Key] = kv.Value;

        if (c.Debug)
        {
            var edgeHandles = c.Edges.SelectMany(e => new[] { e.FaceA, e.FaceB })
                .Where(h => h != 0 && h != 0xFFFFFFFF).Distinct().OrderBy(h => h).ToArray();
            var missing = edgeHandles.Where(h => !handleToSurf.ContainsKey(h)).ToArray();
            DiagnosticSink.WriteLine($"  V2 eid={c.ElementId} surface-map order={c.FaceOrder.Count}/{surfaces.Count} direct={c.DirectSurfaceByFace.Count} total={handleToSurf.Count} edgeHandles={edgeHandles.Length} missing=[{string.Join(',', missing)}]");
            foreach (ushort curveClass in handleToSurf.Values
                .Where(s => s.Kind is SurfKind.Rev or SurfKind.Ruled)
                .Select(s => c.Queue.FirstOrDefault(x => x.V == (int)s.ProfileHandle).Cls)
                .Where(cls => cls != 0 && cls is not (1736 or 1974 or 2020)).Distinct())
            {
                var schema = TfBlockDeserializer.SerializationFields(curveClass);
                if (schema != null)
                    DiagnosticSink.WriteLine($"    curve schema {curveClass}: {string.Join(" | ", schema.Select(f => $"{f.Declaring}.{f.Name}:t{f.Type:X2}/m{f.Mods:X2}/r{f.Ref}/n{f.Cnt}"))}");
            }
            foreach (uint h in edgeHandles.Where(handleToSurf.ContainsKey))
            {
                int ec = c.Edges.Count(e => e.FaceA == h || e.FaceB == h);
                var mappedSurface = handleToSurf[h];
                ushort profileClass = c.Queue.FirstOrDefault(x => x.V == (int)mappedSurface.ProfileHandle).Cls;
                string profile = mappedSurface.Kind is SurfKind.Rev or SurfKind.Ruled
                    ? $", profile={mappedSurface.ProfileHandle}/{profileClass}, curve={c.Curves.ContainsKey(mappedSurface.ProfileHandle)}"
                    : "";
                DiagnosticSink.WriteLine($"    face {h}: {mappedSurface.Kind}, edges={ec}, direct={c.DirectSurfaceByFace.ContainsKey(h)}, harvested={c.HarvestSurf.ContainsKey(h)}{profile}");
            }
        }

        foreach (var rawEdge in c.Edges) { rawEdge.RawStart = rawEdge.Start; rawEdge.RawEndP = rawEdge.EndP; rawEdge.RawInterior = rawEdge.Interior; }
        // Per face handle: collect its edge UV segments (in that face's own surface frame).
        var byFace = new Dictionary<uint, List<(double U1, double V1, double U2, double V2)>>();
        var cylinderLoopEdges = new Dictionary<uint, HashSet<uint>>();
        var curvedLoopEdges = new Dictionary<uint, HashSet<uint>>();
        var sourceEdgesByHandle = EdgesByHandle(c);
        var completeLoops = CompleteFaceLoops(c);
        // A cut leaves the edges of the former surface in the block, linked into no loop. They can repeat a whole side, which loses the
        // face in tessellation; the body then counts as incomplete and gets a second copy from its type.
        foreach (var (face, indices) in completeLoops)
        {
            if (!handleToSurf.TryGetValue(face, out var sourceSurface)) continue;
            if ((sourceSurface.Kind != SurfKind.Plane && !c.ExactPlanarSpaceBoundary
                    || c.NativeWallBody && sourceSurface.Kind == SurfKind.Cylinder)
                && TryGetFaceLoopEdges(c, face, indices, sourceEdgesByHandle) is { Count: > 0 } sourceLoopEdges)
            {
                var loopEdgeHandles = new HashSet<uint>();
                foreach (var edge in sourceLoopEdges) loopEdgeHandles.Add(edge.Handle);
                curvedLoopEdges[face] = loopEdgeHandles;
                if (c.NativeWallBody && c.DirectSurfaceByFace.TryGetValue(face, out var directSurface)
                    && directSurface.Kind == SurfKind.Cylinder)
                    cylinderLoopEdges[face] = loopEdgeHandles;
            }
        }
        var sharedCylinderEdges = new HashSet<uint>();
        foreach (var handles in cylinderLoopEdges.Values) foreach (uint handle in handles) sharedCylinderEdges.Add(handle);
        bool anyDirectCylinder = false;
        foreach (var surface in c.DirectSurfaceByFace.Values)
            if (surface.Kind == SurfKind.Cylinder) { anyDirectCylinder = true; break; }
        var meshEdgeBounds = anyDirectCylinder
            ? ReadFaceEdgeBounds(c, completeLoops, sourceEdgesByHandle) : new Dictionary<uint, double[]>();
        var meshArcsByFace = new Dictionary<uint, List<Arc>>();
        var arcEdges = new HashSet<uint>();
        void SampleCircularEdge(EdgeRec edge, SurfaceRec firstSurface, SurfaceRec secondSurface, bool resample)
        {
            if (ResampleCircularEdge(edge, firstSurface, secondSurface, resample) is not { } arc || !arcEdges.Add(edge.Handle)) return;
            uint planeFace = firstSurface.Kind == SurfKind.Plane ? edge.FaceA : edge.FaceB;
            if (!meshArcsByFace.TryGetValue(planeFace, out var arcs)) meshArcsByFace[planeFace] = arcs = [];
            arcs.Add(arc);
        }
        foreach (var edge in c.Edges)
            if (sharedCylinderEdges.Contains(edge.Handle)
                && c.DirectSurfaceByFace.TryGetValue(edge.FaceA, out var firstSurface)
                && c.DirectSurfaceByFace.TryGetValue(edge.FaceB, out var secondSurface))
                SampleCircularEdge(edge, firstSurface, secondSurface, !t_fineCircularEdges);
        // Every other circular edge between a vertical-axis cylinder and a plane square to it is
        // sampled the same way (the renderer samples each edge of a Brep with the arc sampler); the
        // file stores its own, finer points.
        foreach (var edge in c.Edges)
            if (!arcEdges.Contains(edge.Handle)
                && handleToSurf.TryGetValue(edge.FaceA, out var anySurfaceA) && handleToSurf.TryGetValue(edge.FaceB, out var anySurfaceB))
                SampleCircularEdge(edge, anySurfaceA, anySurfaceB, !c.NativeWallBody && !t_fineCircularEdges);
        foreach (var edge in c.Edges)
            if (sharedCylinderEdges.Contains(edge.Handle) && (edge.Flags & 6) == 6
                && TryGetEdgePoints(c, edge) is { } shared && shared.Count == edge.Interior.Count + 2)
                edge.SharedBoundaryPoints = shared;
        var authoredWorldEdges = new Dictionary<uint, List<(double[] First, double[] Second)>>();
        var incompleteWorldEdges = new HashSet<uint>();
        void Add(uint h, double u1, double v1, double u2, double v2, EdgeRec edge, int pointIndex, bool captureWorld)
        {
            if (!handleToSurf.ContainsKey(h)) return;
            if (!byFace.TryGetValue(h, out var l)) byFace[h] = l = new();
            l.Add((u1, v1, u2, v2));
            if (captureWorld && cylinderLoopEdges.ContainsKey(h))
            {
                if (edge.SharedBoundaryPoints is not { } shared) incompleteWorldEdges.Add(h);
                else
                {
                    if (!authoredWorldEdges.TryGetValue(h, out var world)) authoredWorldEdges[h] = world = new();
                    world.Add((shared[pointIndex], shared[pointIndex + 1]));
                }
            }
        }
        void CollectFaceSegments(bool captureWorld = false, HashSet<uint>? changedFaces = null)
        {
            foreach (var e in c.Edges)
            {
                bool firstFace = (changedFaces == null || changedFaces.Contains(e.FaceA))
                    && (!curvedLoopEdges.TryGetValue(e.FaceA, out var firstLoopEdges) || firstLoopEdges.Contains(e.Handle));
                bool secondFace = (changedFaces == null || changedFaces.Contains(e.FaceB))
                    && (!curvedLoopEdges.TryGetValue(e.FaceB, out var secondLoopEdges) || secondLoopEdges.Contains(e.Handle));
                if (!firstFace && !secondFace) continue;
                var a = e.Start;
                for (int i = 0; i <= e.Interior.Count; i++)
                {
                    var b = i < e.Interior.Count ? e.Interior[i] : e.EndP;
                    if (firstFace)
                        Add(e.FaceA, a.UA, a.VA, b.UA, b.VA, e, i, captureWorld);
                    if (secondFace)
                        Add(e.FaceB, a.UB, a.VB, b.UB, b.VB, e, i, captureWorld);
                    a = b;
                }
            }
        }
        // For a curved face of several loops, the queue index of the stored loop of each of its segments, in the order
        // CollectFaceSegments adds them. Few faces need it, so it is read only when asked for.
        Func<List<int>>? StoredLoopOfSegments(uint face) =>
            !curvedLoopEdges.ContainsKey(face) || completeLoops[face] is not { Count: > 1 } indices ? null : () =>
            {
                var loopOfEdge = new FastMap<uint, int>();
                foreach (int index in indices)
                    if (TryGetFaceLoopEdges(c, face, [index], sourceEdgesByHandle) is { } loopEdges)
                        foreach (var edge in loopEdges) loopOfEdge[edge.Handle] = index;
                var result = new List<int>();
                foreach (var edge in c.Edges)
                    if ((edge.FaceA == face || edge.FaceB == face) && loopOfEdge.TryGetValue(edge.Handle, out int loop))
                        for (int i = 0; i <= edge.Interior.Count; i++) result.Add(loop);
                return result;
            };
        CollectFaceSegments(captureWorld: true);
        var authoredSamplingEdges = byFace;
        // Refinement builds a new byFace map. Keep each periodic face's authored sampling
        // in its normalized frame for both the grid and the later tessellation.
        var periodicSamplingEdges = new Dictionary<uint, List<(double U1, double V1, double U2, double V2)>>();

        // Analytic face tessellation uses the U/V coordinates of every serialized trim vertex as
        // its interior grid. A grid line can intersect another topological edge between two
        // authored samples.
        var trimGrids = new Dictionary<uint,
            (List<double> U, List<double> V, bool SplitV, bool PeriodicU)>();
        // A Face whose m_pFirstLoop is null has no boundary and is not part of the shell (it is
        // what remains of a Face after a cut: GInfo flags 0x8204, no EdgeLoop and no GFilling); the
        // Edges that still name it as a neighbour belong to no loop of the live Faces.
        var deadFaces = c.ExactPlanarSpaceBoundary
            ? new HashSet<uint>()
            : FacesWithoutFirstLoop(c.FaceHasFirstLoop);
        foreach (var (handle, sourceEdges) in authoredSamplingEdges)
        {
            if (deadFaces.Contains(handle)) continue;
            var surface = handleToSurf[handle];
            if (surface.Kind == SurfKind.Ruled)
            {
                if (!TryEdgeParameterBounds(sourceEdges,
                        out double ruledUMin, out _, out double ruledUMax, out _))
                    continue;
                var ruledSamples = RuledParameterSamples(
                    surface, c.Curves, sourceEdges, ruledUMin, ruledUMax);
                if (ruledSamples != null)
                    trimGrids[handle] = (ruledSamples, [], false, false);
                continue;
            }
            if (surface.Kind is not (SurfKind.Cylinder or SurfKind.Cone or SurfKind.Rev))
                continue;
            var normalized = NormalizePeriodicEdges(sourceEdges, 2 * Math.PI);
            if (surface.Kind == SurfKind.Rev
                && c.Curves.TryGetValue(surface.ProfileHandle, out var profile))
                normalized = CloseRevolutionPoleEdges(normalized, profile);
            periodicSamplingEdges.Add(handle, normalized);
            if (!TryEdgeParameterBounds(normalized,
                    out double uMin, out double vMin, out double uMax, out double vMax))
                continue;
            bool splitV = surface.Kind == SurfKind.Rev;
            if (!splitV)
            {
                splitV = c.RingGraph.OrderUvRings(normalized, StoredLoopOfSegments(handle)).Count == 1;
            }
            List<double> uSamples;
            List<double> vSamples;
            if (surface.Kind == SurfKind.Rev
                && c.Curves.TryGetValue(surface.ProfileHandle, out var curve)
                && curve.NurbControlPoints is { Count: > 0 })
            {
                (uSamples, vSamples) = RevolutionInteriorParameterSamples(
                    curve, uMin, uMax, vMin, vMax);
            }
            else
            {
                uSamples = ParameterSamples(normalized, true, uMin, uMax);
                vSamples = ParameterSamples(normalized, false, vMin, vMax);
            }
            trimGrids[handle] = (uSamples, vSamples, splitV, true);
        }

        List<double>? splitFractions = null;
        HashSet<uint>? changedFaces = null;
        foreach (var edge in c.Edges)
        {
            bool periodicA = handleToSurf.TryGetValue(edge.FaceA, out var surfaceA)
                && surfaceA.Kind is SurfKind.Cylinder or SurfKind.Cone or SurfKind.Rev;
            bool periodicB = handleToSurf.TryGetValue(edge.FaceB, out var surfaceB)
                && surfaceB.Kind is SurfKind.Cylinder or SurfKind.Cone or SurfKind.Rev;
            bool splitA = trimGrids.TryGetValue(edge.FaceA, out var gridA);
            bool splitB = trimGrids.TryGetValue(edge.FaceB, out var gridB);
            if (!periodicA && !periodicB && !splitA && !splitB
                && (edge.SharedBoundaryPoints == null || edge.SharedBoundaryPoints.Count == edge.Interior.Count + 2))
                continue;

            var points = new List<EdgeUV>(edge.Interior.Count + 2) { edge.Start };
            points.AddRange(edge.Interior);
            points.Add(edge.EndP);
            bool unwrapped = false;
            if (periodicA || periodicB)
            {
                for (int index = 1; index < points.Count; index++)
                {
                    var point = points[index];
                    var previous = points[index - 1];
                    if (periodicA)
                        point.UA += Math.Round((previous.UA - point.UA) / (2 * Math.PI))
                            * (2 * Math.PI);
                    if (periodicB)
                        point.UB += Math.Round((previous.UB - point.UB) / (2 * Math.PI))
                            * (2 * Math.PI);
                    unwrapped |= BitConverter.DoubleToInt64Bits(point.UA) != BitConverter.DoubleToInt64Bits(points[index].UA)
                        || BitConverter.DoubleToInt64Bits(point.UB) != BitConverter.DoubleToInt64Bits(points[index].UB);
                    points[index] = point;
                }
            }

            List<EdgeUV>? refined = null;
            List<double[]>? sharedRefined = null;
            var sharedPoints = edge.SharedBoundaryPoints;
            if (sharedPoints?.Count != points.Count) sharedPoints = null;
            var fractions = splitFractions ??= new();
            for (int index = 0; index + 1 < points.Count; index++)
            {
                var first = points[index];
                var second = points[index + 1];
                fractions.Clear();
                void AddFractions(double start, double end,
                    IReadOnlyList<double> samples, bool periodic)
                {
                    double delta = end - start;
                    if (delta == 0) return;
                    double middle = (start + end) / 2;
                    for (int si = 0; si < samples.Count; si++)
                    {
                        double sample = samples[si];
                        long shift = periodic
                            ? (long)Math.Round((middle - sample) / (2 * Math.PI)) : 0;
                        int firstOffset = periodic ? -1 : 0;
                        int lastOffset = periodic ? 1 : 0;
                        for (int offset = firstOffset; offset <= lastOffset; offset++)
                        {
                            double value = sample + (shift + offset) * (2 * Math.PI);
                            double fraction = (value - start) / delta;
                            if (fraction > 0 && fraction < 1) fractions.Add(fraction);
                        }
                    }
                }
                if (splitA)
                {
                    AddFractions(first.UA, second.UA, gridA.U, gridA.PeriodicU);
                    if (gridA.SplitV)
                        AddFractions(first.VA, second.VA, gridA.V, periodic: false);
                }
                if (splitB)
                {
                    AddFractions(first.UB, second.UB, gridB.U, gridB.PeriodicU);
                    if (gridB.SplitV)
                        AddFractions(first.VB, second.VB, gridB.V, periodic: false);
                }
                IntegerSort.Sort(fractions);
                double previousFraction = 0;
                foreach (double fraction in fractions)
                {
                    if (fraction == previousFraction) continue;
                    previousFraction = fraction;
                    if (refined == null)
                    {
                        refined = points.GetRange(0, index + 1);
                        sharedRefined = sharedPoints?.GetRange(0, index + 1);
                    }
                    refined.Add(new EdgeUV
                    {
                        UA = first.UA + (second.UA - first.UA) * fraction,
                        VA = first.VA + (second.VA - first.VA) * fraction,
                        UB = first.UB + (second.UB - first.UB) * fraction,
                        VB = first.VB + (second.VB - first.VB) * fraction,
                    });
                    if (sharedRefined != null)
                    {
                        var firstPoint = edge.SharedBoundaryPoints![index];
                        var secondPoint = edge.SharedBoundaryPoints[index + 1];
                        sharedRefined.Add(Enumerable.Range(0, 3)
                            .Select(axis => firstPoint[axis] + (secondPoint[axis] - firstPoint[axis]) * fraction).ToArray());
                    }
                }
                refined?.Add(second);
                if (sharedRefined != null) sharedRefined.Add(edge.SharedBoundaryPoints![index + 1]);
            }
            edge.SharedBoundaryPoints = refined == null ? sharedPoints : sharedRefined;
            if (refined == null && !unwrapped) continue;
            var updated = refined ?? points;
            edge.Start = updated[0];
            edge.EndP = updated[^1];
            edge.Interior = updated.GetRange(1, updated.Count - 2);
            changedFaces ??= [];
            changedFaces.Add(edge.FaceA);
            changedFaces.Add(edge.FaceB);
        }

        if (changedFaces != null)
        {
            // Preserve face order and the authored sampling lists for edges that did not change.
            byFace = new(authoredSamplingEdges);
            foreach (uint handle in changedFaces)
                if (byFace.ContainsKey(handle)) byFace[handle] = [];
            CollectFaceSegments(changedFaces: changedFaces);
        }

        var gd = new GRepData
        {
            Faces = new List<GRepFace>(),
            FamilyClosurePlaneOrigin = c.FamilyClosurePlaneOrigin,
            FamilyClosurePlaneNormal = c.FamilyClosurePlaneNormal,
        };
        // GInfo distinguishes final body geometry from the cached construction/display branches
        // stored beside it in the same GRep. Geometry nodes carrying model control commands have
        // bit 0x4000; intermediate array states do not.
        var bodyFaceHandles = new HashSet<uint>();
        // faces that only the display-surface bit keeps out of the body (see
        // GRepData.DisplayOnlyNodes)
        var displayFaceHandles = new HashSet<uint>();
        // faces that only bit 0x40000000 keeps out of the body: the solid of a Light Source subcategory is one of them, and
        // which graphics style is that subcategory is known only once the file is read (see GRepData.LightSourceFaces)
        var lightSourceCandidates = new HashSet<uint>();
        var lightSourceHandles = new List<uint>();
        var lightingFaceHandles = measureLighting || bodyMeasure == BodyMeasure.DirectionalRawSurface ? new HashSet<uint>() : null;
        var regionFaces = new HashSet<uint>();
        // plain loops in this method: LINQ over value types runs in the interpreter of the browser build
        var walkedFaceHandles = new HashSet<uint>(c.FaceOrder.Count);
        foreach (uint handle in c.FaceOrder) walkedFaceHandles.Add(handle);
        var complexCutGeometryIndices = new HashSet<int>();
        if (c.RootClass == 1829)
            for (int index = 0; index < c.Queue.Count; index++)
                if (c.Queue[index].Cls == 2092
                    && index < c.QueueLinks.Count
                    && c.QueueLinks[index].ParentQueueIndex < 0
                    && c.QueueLinks[index].Field == "m_complexCutGeoms")
                    complexCutGeometryIndices.Add(index);
        gd.IsFamilyComplexCut = complexCutGeometryIndices.Count > 0;
        for (int faceQueueIndex = 0; faceQueueIndex < c.Queue.Count; faceQueueIndex++)
        {
            var item = c.Queue[faceQueueIndex];
            if (item.Cls != 1589 || item.V <= 0) continue;
            if (complexCutGeometryIndices.Count > 0)
            {
                int cutAncestor = faceQueueIndex;
                bool belongsToComplexCut = false;
                while (cutAncestor >= 0 && cutAncestor < c.QueueLinks.Count)
                {
                    cutAncestor = c.QueueLinks[cutAncestor].ParentQueueIndex;
                    if (complexCutGeometryIndices.Contains(cutAncestor))
                    {
                        belongsToComplexCut = true;
                        break;
                    }
                }
                if (belongsToComplexCut) bodyFaceHandles.Add((uint)item.V);
                continue;
            }
            // GFace.m_faceRegions lists the sub-regions of a Face (split face): the Face itself
            // stays whole and is the one the exporter sees, so a region is never a Face of the
            // shell.
            if (!c.ExactPlanarSpaceBoundary && faceQueueIndex < c.QueueLinks.Count
                && c.QueueLinks[faceQueueIndex].Field == "m_faceRegions")
            {
                regionFaces.Add((uint)item.V);
                continue;
            }
            bool body = IsPhysicalModelBranch(c, faceQueueIndex);
            if (body) bodyFaceHandles.Add((uint)item.V);
            else if (IsPhysicalModelBranch(c, faceQueueIndex, allowDisplaySurface: true))
                displayFaceHandles.Add((uint)item.V);
            else if (!c.ExactPlanarSpaceBoundary && walkedFaceHandles.Contains((uint)item.V)
                && IsPhysicalModelBranch(c, faceQueueIndex, keepSourceBit: true))
                lightSourceCandidates.Add((uint)item.V);
            if (lightingFaceHandles != null && (body || IsPhysicalModelBranch(c, faceQueueIndex, forLightingQuantity: true)))
                lightingFaceHandles.Add((uint)item.V);
        }
        var inactiveBodyFaceList = new List<uint>();
        foreach (uint handle in bodyFaceHandles) if (deadFaces.Contains(handle)) inactiveBodyFaceList.Add(handle);
        var inactiveBodyFaceHandles = inactiveBodyFaceList.ToArray();
        bodyFaceHandles.ExceptWith(deadFaces);
        displayFaceHandles.ExceptWith(deadFaces);
        lightSourceCandidates.ExceptWith(deadFaces);
        var loopsByFace = c.ExactPlanarSpaceBoundary && !c.CurvedSpaceBoundary ? new Dictionary<uint, List<int>>() : completeLoops;
        if (bodyMeasure != BodyMeasure.None)
        {
            var selected = lightingFaceHandles ?? bodyFaceHandles;
            if (lightingFaceHandles == null)
            {
                var nodes = ResolveGeometryNodes(c.Queue, c.QueueLinks, c.ObjectGInfo);
                selected.RemoveWhere(face => nodes.TryGetValue(face, out var node) && node.Node < 0);
            }
            else selected.ExceptWith(deadFaces);
            gd.SourceBodyMeasures = selected.Count == 0 ? (0, 0, 0)
                : MeasureClosedSourceBodies(c, selected, handleToSurf, loopsByFace,
                    volumeOnly: bodyMeasure == BodyMeasure.VisibleVolume, rawCoedges: bodyMeasure != BodyMeasure.VisibleVolume);
            AttachInstances(gd, c, selected.Count != 0);
            return gd;
        }
        if (measureFills) gd.FilledArea = MeasureFilledFaces(c, handleToSurf, loopsByFace);
        // The rings of an exact space boundary come from its segment graph; its serialized loops
        // only name the bounds of the IfcFace Revit writes for each Face (one bound per
        // loop, however many disjoint regions the Face owns).
        var spaceLoopsByFace = c.ExactPlanarSpaceBoundary && !c.CurvedSpaceBoundary ? completeLoops : null;
        if (Environment.GetEnvironmentVariable("RVTIO_TOPO") is { Length: > 0 } topologyPath
            && (Environment.GetEnvironmentVariable("RVTIO_TOPO_EID") is not { Length: > 0 } topologyEids
                || topologyEids.Split(',').Contains(c.ElementId.ToString())))
            DumpTopology(c, handleToSurf, bodyFaceHandles, spaceLoopsByFace ?? loopsByFace, topologyPath);
        var chainFaces = new HashSet<uint>();
        var chainEdges = new HashSet<uint>();
        if (c.Debug)
            DiagnosticSink.WriteLine($"  V2 eid={c.ElementId} body-selection={bodyFaceHandles.Count}/{c.FaceOrder.Count} faces dead={deadFaces.Count} loop-lists={loopsByFace.Count}");
        if (lightingFaceHandles != null)
        {
            lightingFaceHandles.ExceptWith(deadFaces);
            gd.LightingBodyMeasures = lightingFaceHandles.Count == 0 ? (0, 0, 0)
                : MeasureClosedSourceBodies(c, lightingFaceHandles, handleToSurf, loopsByFace);
            // A directional quantity with no nested instances needs only the source integral.
            if (gd.LightingBodyMeasures.HasValue && c.Instances.Count == 0 && !c.ExactPlanarSpaceBoundary)
                return gd;
        }

        // Revit's solid is a Geometry node, whatever number of disjoint shells it holds,
        // and a node it does not take is marked with a negative id (the faces stay in the geometry
        // for every other consumer): see ResolveGeometryNodes.
        var geometryNodeByFace = ResolveGeometryNodes(c.Queue, c.QueueLinks, c.ObjectGInfo, c.IncludeNonVisible);
        var excludedFromTopPlan = new HashSet<int>();
        if (c.RootClass == 2007 && c.Pos == c.End)
        {
            var seenNodes = new HashSet<int>();
            foreach (var owner in geometryNodeByFace.Values)
                if (owner.Node != 0 && seenNodes.Add(owner.Node) && ExcludesTopPlan(c, Math.Abs(owner.Node) - 1))
                    excludedFromTopPlan.Add(owner.Node);
        }
        // a candidate of a Light Source belongs to a taken Geometry node with a graphics style, or is not kept
        lightSourceCandidates.RemoveWhere(handle => !(geometryNodeByFace.TryGetValue(handle, out var owner) && owner.Node > 0 && owner.Style > 0));
        foreach (uint handle in inactiveBodyFaceHandles)
        {
            if (!c.DirectSurfaceByFace.TryGetValue(handle, out var surface) || surface.Kind == SurfKind.Unknown
                || !geometryNodeByFace.TryGetValue(handle, out var owner) || owner.Node <= 0) continue;
            var normal = surface.Kind == SurfKind.Plane ? Normalize(Cross(surface.X, surface.Y)) : new double[3];
            if (normal == null) continue;
            (gd.InactiveFaces ??= []).Add(new GRepFace
            {
                SourceFace = handle, GeometryNode = owner.Node, XVector = normal,
                CurvedSurface = surface.Kind != SurfKind.Plane,
            });
        }
        var instanceOwners = new HashSet<int>();
        foreach (var instance in c.Instances) instanceOwners.Add(instance.OwnerQueueIndex);
        var nodeOrders = ComputeNodeOrders(c.Queue, c.QueueLinks, instanceOwners);
        var meshFaceAreas = ComputeFaceAreas(c, handleToSurf, bodyFaceHandles, spaceLoopsByFace ?? loopsByFace, sourceEdgesByHandle);
        // Its polygons stay out of the geometry; the node is only recorded, with the material of
        // its faces, for the material list of the product.
        var nodesWithBodyFace = new HashSet<int>();
        foreach (uint handle in bodyFaceHandles)
            if (geometryNodeByFace.TryGetValue(handle, out var owner) && owner.Node > 0) nodesWithBodyFace.Add(owner.Node);
        var displayOnlyNodes = DisplayOnlyNodes(c, displayFaceHandles, geometryNodeByFace, nodesWithBodyFace);
        if (MeshEnabled && (!c.ExactPlanarSpaceBoundary || c.CurvedSpaceBoundary))
        {
            // the curved ones of those nodes are triangle sets like any other node of Revit
            // (the face meshes need no polygon)
            var displayNodeSet = new HashSet<int>();
            if (MeshDisplayNodes) foreach (var node in displayOnlyNodes) displayNodeSet.Add(node.Node);
            var displayFaces = new HashSet<uint>();
            if (displayNodeSet.Count > 0)
                foreach (uint handle in displayFaceHandles)
                    if (geometryNodeByFace.TryGetValue(handle, out var owner) && displayNodeSet.Contains(owner.Node)) displayFaces.Add(handle);
            var nodeMeasures = new List<MeshNodeMeasure>();
            gd.MeshNodes = BuildNodes(c, handleToSurf, displayFaces.Count > 0 ? bodyFaceHandles.Concat(displayFaces).ToHashSet() : bodyFaceHandles,
                inactiveBodyFaceHandles, loopsByFace, sourceEdgesByHandle, geometryNodeByFace, nodeOrders,
                displayFaces.Count > 0 ? displayOnlyNodes : null, nodeMeasures, measureSourceNodes);
            if (nodeMeasures.Count > 0) gd.NodeMeasures = nodeMeasures;
        }
        if (displayOnlyNodes.Count > 0) gd.DisplayOnlyNodes = displayOnlyNodes;

        // m_tightbBox is the schema-defined extent of the root representation. It is also a
        // structural consistency check: a decoded face outside it cannot belong to this GRep and
        // indicates a desynchronised deferred-object walk.
        // The serialized root extent covers visible geometry only. Hidden quantity solids can lie outside it.
        double[]? authoritativeBounds = c.IncludeNonVisible ? null : ValidBox(c.RootTightBoundingBox)
            ? c.RootTightBoundingBox
            : c.RootBoundingBox;
        var faceIndicesByHandle = new Dictionary<uint, List<int>>();
        var faceHandleByIndex = new List<uint>();
        var rejectedFaceHandles = new HashSet<uint>();
        var kindCounts = new Dictionary<string, int>();
        bool kindDiag = Environment.GetEnvironmentVariable("RVTIO_GREP_SLOW") is { Length: > 0 };
        // One surface for all the patches of a face.
        var exactSurfaces = t_keepSurfaces ? new Dictionary<uint, ExactSurface?>() : null;
        ExactSurface? ExactOf(uint handle)
        {
            if (!exactSurfaces!.TryGetValue(handle, out var exact))
                exactSurfaces[handle] = exact = handleToSurf.TryGetValue(handle, out var surface) ? ExactSurfaceOf(surface, c.Curves) : null;
            return exact;
        }
        // The box is that of the stored edge points, so a face whose stored points lie inside belongs to it whatever its patches
        // reach: only a face with a stored point outside the box is cut by it.
        Dictionary<uint, List<double[]>?>? storedPointsInside = null;
        List<double[]>? StoredPointsInsideBounds(uint handle)
        {
            if (authoritativeBounds is not { Length: >= 6 } box) return null;
            storedPointsInside ??= [];
            if (!storedPointsInside.TryGetValue(handle, out var inside))
                storedPointsInside[handle] = inside = handleToSurf.TryGetValue(handle, out var surface)
                    && completeLoops.TryGetValue(handle, out var loops)
                    ? StoredEdgePointsWithin(c, handle, surface, loops, sourceEdgesByHandle, box) : null;
            return inside;
        }
        void AddFace(uint handle, GRepFace face)
        {
            if (kindDiag)
            {
                string kindName = handleToSurf.TryGetValue(handle, out var counted) ? counted.Kind.ToString() : "direct/none";
                kindCounts[kindName] = kindCounts.GetValueOrDefault(kindName) + 1;
            }
            bool lightSource = lightSourceCandidates.Contains(handle);
            if (!lightSource && !bodyFaceHandles.Contains(handle) && walkedFaceHandles.Contains(handle)) return;
            // (the serialized box covers the visible geometry; the solid of a light source lies in the symbol whole)
            var boundedFace = face;
            if (!lightSource && !IsWithinSerializedBounds(face, authoritativeBounds))
            {
                // The points are kept: the box of an instance of the symbol is told them again once they are placed.
                if (StoredPointsInsideBounds(handle) is { } stored) face.StoredPoints = stored;
                else boundedFace = ClipToSerializedBounds(face, authoritativeBounds);
            }
            if (c.ExactPlanarSpaceBoundary && !ReferenceEquals(boundedFace, face))
                throw Stop;
            if (boundedFace == null)
            {
                rejectedFaceHandles.Add(handle);
                if (c.Debug)
                {
                    var rejected = (face.Vertices ?? []).Concat((face.InnerVertices ?? []).SelectMany(x => x)).ToArray();
                    if (rejected.Length > 0)
                        DiagnosticSink.WriteLine($"    reject face {handle}: box=[{rejected.Min(p => p[0]):G8},{rejected.Min(p => p[1]):G8},{rejected.Min(p => p[2]):G8},{rejected.Max(p => p[0]):G8},{rejected.Max(p => p[1]):G8},{rejected.Max(p => p[2]):G8}]");
                }
                return;
            }
            if (!ReferenceEquals(boundedFace, face)) rejectedFaceHandles.Add(handle);
            // A patch the bounds cut keeps no surface: the corners the cut makes are not on it.
            else if (exactSurfaces != null && face.CurvedSurface) boundedFace.Surface = ExactOf(handle);
            var (faceNode, faceStyle) = geometryNodeByFace.GetValueOrDefault(handle, (0, -1));
            bool hasFaceGInfo = c.ObjectGInfo.TryGetValue((int)handle, out var faceGInfo);
            // Every caller hands over a face it has just made, and the clip returns that face or a new one: nothing else
            // holds it, so it is completed in place and not copied.
            face = boundedFace;
            face.SourceFace = handle;
            face.GeometryNode = faceNode;
            face.NodeOrder = faceNode != 0 ? nodeOrders.GetValueOrDefault(Math.Abs(faceNode) - 1) : 0;
            face.GeometryStyle = faceStyle;
            face.ExcludedFromTopPlan = excludedFromTopPlan.Contains(faceNode);
            face.ModelPattern = PlacedFacePattern(c, handle);
            face.GInfoFlags = hasFaceGInfo ? faceGInfo.Flags : null;
            face.GInfoTag = hasFaceGInfo ? faceGInfo.Tag : null;
            face.MeshEdgeBounds = meshEdgeBounds.GetValueOrDefault(handle);
            // (the circular Edges of the loops the face was built from; the others are
            // leftovers of an earlier state of the join)
            List<Arc>? liveArcs = null;
            if (meshArcsByFace.GetValueOrDefault(handle) is { } faceArcs)
            {
                bool ofAChain = chainFaces.Contains(handle);
                foreach (var arc in faceArcs)
                    if (!ofAChain || chainEdges.Contains(arc.Edge)) (liveArcs ??= new()).Add(arc);
            }
            face.MeshArcs = liveArcs;
            face.QuadratureArea = meshFaceAreas.TryGetValue(handle, out double meshFaceArea) ? meshFaceArea : null;
            face.MeshPlaneEnvelopeCorners = c.DirectSurfaceByFace.TryGetValue(handle, out var sourcePlane)
                && sourcePlane.Kind == SurfKind.Plane && sourcePlane.Env is { Length: 4 } sourceEnv
                && World(ToPlane(sourcePlane), sourceEnv[0], sourceEnv[1]) is { } minCorner
                && World(ToPlane(sourcePlane), sourceEnv[2], sourceEnv[3]) is { } maxCorner
                ? [.. minCorner, .. maxCorner] : null;
            if (c.FaceRenderStyle.TryGetValue(handle, out int renderStyleId)) face.RenderStyleId = renderStyleId;
            if (lightSource)
            {
                (gd.LightSourceFaces ??= []).Add(face);
                lightSourceHandles.Add(handle);
                return;
            }
            int index = gd.Faces.Count;
            gd.Faces.Add(face);
            faceHandleByIndex.Add(handle);
            if (!faceIndicesByHandle.TryGetValue(handle, out var indices))
                faceIndicesByHandle[handle] = indices = new();
            indices.Add(index);
            if (face.Vertices is { } outer)
                foreach (var p in outer) Bump(p);
            if (face.InnerVertices is { } holes)
                foreach (var hole in holes)
                    foreach (var p in hole) Bump(p);
        }
        double minx = double.MaxValue, miny = double.MaxValue, minz = double.MaxValue;
        double maxx = double.MinValue, maxy = double.MinValue, maxz = double.MinValue;
        void Bump(double[] p)
        {
            minx = Math.Min(minx, p[0]); maxx = Math.Max(maxx, p[0]);
            miny = Math.Min(miny, p[1]); maxy = Math.Max(maxy, p[1]);
            minz = Math.Min(minz, p[2]); maxz = Math.Max(maxz, p[2]);
        }

        foreach (var kv in byFace)
        {
            if (deadFaces.Contains(kv.Key) || regionFaces.Contains(kv.Key)) continue;
            t_coarseTessellation = gd.Faces.Count >= CoarseTessellationFaceBudget;
            var surf = handleToSurf[kv.Key];
            bool emitPolygons = c.Debug || kindDiag || bodyFaceHandles.Contains(kv.Key) || lightSourceCandidates.Contains(kv.Key) || !walkedFaceHandles.Contains(kv.Key);
            if (surf.Kind == SurfKind.Hermite)
            {
                if (!emitPolygons) continue;
                foreach (var quad in TessellateHermiteSurface(surf, kv.Value))
                {
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, CurvedSurface = true });
                }
                continue;
            }
            if (surf.Kind == SurfKind.Rev)
            {
                if (c.Curves.TryGetValue(surf.ProfileHandle, out var arc))
                {
                    var sampling = periodicSamplingEdges[kv.Key];
                    var trim = ReferenceEquals(kv.Value, authoredSamplingEdges[kv.Key]) ? sampling
                        : CloseRevolutionPoleEdges(NormalizePeriodicEdges(kv.Value, 2 * Math.PI), arc);
                    foreach (var quad in TessellateRevolution(c.RingGraph, surf, arc, trim, sampling, kv.Value.Count >= 3, emitPolygons,
                                 OutwardClockwiseUv(c, kv.Key, surf), StoredLoopOfSegments(kv.Key)))
                    {
                        var (n, _) = NewellNormalArea(quad);
                        AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, CurvedSurface = true });
                    }
                }
                continue;
            }
            if (surf.Kind == SurfKind.Ruled)
            {
                foreach (var quad in TessellateRuled(c.RingGraph, surf, c.Curves, kv.Value,
                             authoredSamplingEdges.GetValueOrDefault(kv.Key), emitPolygons, StoredLoopOfSegments(kv.Key)))
                {
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, CurvedSurface = true });
                }
                continue;
            }
            if (surf.IsCyl)
            {
                // Cylindrical face: tessellate over the u(angle)/v(axial) span of its edges.
                var normalizedSamples = periodicSamplingEdges[kv.Key];
                var normalizedEdges = ReferenceEquals(kv.Value, authoredSamplingEdges[kv.Key]) ? normalizedSamples
                    : NormalizePeriodicEdges(kv.Value, 2 * Math.PI);
                if (c.Debug)
                {
                    if (TryEdgeParameterBounds(normalizedEdges,
                            out double diagnosticUMin, out double diagnosticVMin,
                            out double diagnosticUMax, out double diagnosticVMax))
                    {
                        var diagnosticUSamples = ParameterSamples(normalizedSamples,
                            useU: true, diagnosticUMin, diagnosticUMax);
                        var diagnosticVSamples = ParameterSamples(normalizedSamples,
                            useU: false, diagnosticVMin, diagnosticVMax);
                        double? initialGridAspect = null;
                        if (surf.Kind == SurfKind.Cylinder)
                        {
                            var angularChords = diagnosticUSamples.Zip(
                                    diagnosticUSamples.Skip(1),
                                    (first, second) => 2 * Math.Abs(surf.R)
                                        * Math.Sin(Math.Min(Math.PI, Math.Abs(second - first)) / 2))
                                .Where(length => length > 1e-12)
                                .ToList();
                            var axialSteps = diagnosticVSamples.Zip(
                                    diagnosticVSamples.Skip(1),
                                    (first, second) => Math.Abs(second - first))
                                .Where(length => length > 1e-12)
                                .ToList();
                            if (angularChords.Count > 0 && axialSteps.Count > 0)
                            {
                                double longest = Math.Max(angularChords.Max(), axialSteps.Max());
                                double shortest = Math.Min(angularChords.Min(), axialSteps.Min());
                                initialGridAspect = longest / shortest;
                            }
                        }
                        string surfaceScale = surf.Kind == SurfKind.Cylinder
                            ? $"radius={Math.Abs(surf.R):G8}"
                            : $"half-angle={Math.Abs(surf.R):G8}";
                        DiagnosticSink.WriteLine($"    trim-grid face={kv.Key} kind={surf.Kind} "
                            + $"edges={normalizedEdges.Count} u={diagnosticUSamples.Count} "
                            + $"v={diagnosticVSamples.Count} "
                            + $"range=[{diagnosticUMin:G8},{diagnosticVMin:G8},"
                            + $"{diagnosticUMax:G8},{diagnosticVMax:G8}] "
                            + $"{surfaceScale} "
                            + $"initial-grid-aspect={initialGridAspect?.ToString("G8") ?? "n/a"}");
                    }
                }
                IEnumerable<List<double[]>> cylinderPatches = TessellateCylinder(c.RingGraph, surf, normalizedEdges,
                    normalizedSamples, kv.Value.Count >= 3,
                    incompleteWorldEdges.Contains(kv.Key) ? null : authoredWorldEdges.GetValueOrDefault(kv.Key), emitPolygons,
                    OutwardClockwiseUv(c, kv.Key, surf), StoredLoopOfSegments(kv.Key));
                if (c.Debug)
                {
                    var materializedPatches = cylinderPatches.ToList();
                    DiagnosticSink.WriteLine($"    trim-grid face={kv.Key} patches={materializedPatches.Count}");
                    cylinderPatches = materializedPatches;
                }
                var cylinder = AnalyticCylinder(surf);
                foreach (var quad in cylinderPatches)
                {
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, CylindricalPatchFace(surf, cylinder, quad, n));
                }
                continue;
            }
            // Planar face: map UVs -> world, order into a ring.
            var segs = new List<(double[] A, double[] B)>();
            List<List<double[]>>? loopRings = null;
            HashSet<List<double[]>>? againstFileWalk = null;
            if (loopsByFace.TryGetValue(kv.Key, out var faceLoops))
            {
                againstFileWalk = new(ReferenceEqualityComparer.Instance);
                loopRings = TryOrderLoopRings(c, kv.Key, faceLoops, sourceEdgesByHandle, ToPlane(surf), segs, chainEdges,
                    againstFileWalk: againstFileWalk);
                if (loopRings == null) segs.Clear(); else chainFaces.Add(kv.Key);
            }
            // The loop walk above records shared edges even for a filtered face. Its polygons
            // are discarded by AddFace. Welding and diagnostics still need the original walk.
            if (!emitPolygons && c.WeldFeet == 0) continue;
            if (loopRings == null)
                foreach (var s in kv.Value)
                {
                    var a = World(ToPlane(surf), s.U1, s.V1);
                    var b = World(ToPlane(surf), s.U2, s.V2);
                    if (a != null && b != null)
                        segs.Add(c.WeldFeet > 0 ? (c.Weld(a), c.Weld(b)) : (a, b));
                }
            if (segs.Count < 3) continue;
            var rings = RingsByArea(loopRings ?? c.RingGraph.OrderRings(segs));
            if (c.Debug)
                DiagnosticSink.WriteLine($"    face {kv.Key}: segments={segs.Count}, rings={rings.Count}, loops=[{string.Join(',', rings.Select(r => $"{r.Ring.Count}:{r.Shape.Area:G6}"))}]");
            if (rings.Count == 0) continue;

            // The largest cycle that holds more than the outer ring; the first of equal ones.
            List<double[]>? alternativeOuter = null;
            double alternativeArea = rings[0].Shape.Area;
            foreach (var ring in c.RingGraph.OrderRings(segs, includeContainingCycles: true))
            {
                double area = NewellNormalArea(ring).Area;
                if (area > alternativeArea) (alternativeOuter, alternativeArea) = (ring, area);
            }

            List<List<double[]>>? spaceSourceLoops = null;
            if (spaceLoopsByFace != null && spaceLoopsByFace.TryGetValue(kv.Key, out var spaceFaceLoops))
            {
                spaceSourceLoops = TryOrderLoopRings(c, kv.Key, spaceFaceLoops, sourceEdgesByHandle, ToPlane(surf), [], []);
            }

            // One serialized Face handle can own several disconnected coplanar regions. Only a
            // strictly contained loop is a hole; treating every smaller/equal loop as an inner
            // bound drops valid caps and merges otherwise independent solids.
            foreach (var region in ClassifyCoplanarRings(
                         rings.Select(candidate => candidate.Ring).ToList(),
                         exactPredicates: c.ExactPlanarSpaceBoundary,
                         againstFileWalk: loopRings == null ? null : againstFileWalk))
                AddFace(kv.Key, new GRepFace
                {
                    Vertices = region.Outer,
                    InnerVertices = region.Holes.Count > 0 ? region.Holes : null,
                    AlternativeOuterVertices = ReferenceEquals(region.Outer, rings[0].Ring)
                        ? alternativeOuter : null,
                    Origin = region.Outer[0],
                    XVector = region.Normal,
                    PlaneX = (double[])surf.X.Clone(),
                    PlaneY = (double[])surf.Y.Clone(),
                    FirstSourceLoop = loopRings?[0],
                    SourceLoops = loopRings ?? spaceSourceLoops,
                    PlaneSurface = surf.Kind == SurfKind.Plane,
                    FileNormalZ = surf.Kind == SurfKind.Plane && c.FaceFlagsV9.ContainsKey(kv.Key)
                        ? MeshCross(surf.X, surf.Y)[2] * (MeshFlipped(c, kv.Key, surf) ? -1 : 1) : null,
                });
        }

        // Faces whose surface was found but whose UV edges were never captured (the queue walk
        // bailed at a format-variant boundary before reaching their Edge records): emit them from
        // the surface ENVELOPE - the env quad in the plane's frame.
        double coreDiag = 0;
        double[]? core = null;
        if (gd.Faces.Count > 0 && IsFinite(minx) && IsFinite(maxx))
        {
            coreDiag = Math.Sqrt((maxx - minx) * (maxx - minx) + (maxy - miny) * (maxy - miny) + (maxz - minz) * (maxz - minz));
            double m = Math.Max(coreDiag * 0.5, 1.0);
            core = new[] { minx - m, miny - m, minz - m, maxx + m, maxy + m, maxz + m };
        }
        bool InCore(List<double[]> poly)
        {
            if (core == null) return true;
            foreach (var p in poly)
                if (p[0] < core[0] || p[1] < core[1] || p[2] < core[2] ||
                    p[0] > core[3] || p[1] > core[4] || p[2] > core[5]) return false;
            return true;
        }
        foreach (var kv in handleToSurf)
        {
            if (byFace.ContainsKey(kv.Key) || deadFaces.Contains(kv.Key)) continue;
            // Grammar-harvested pairs carry stronger provenance (blob-anchored EdgeLoop -> face
            // handle -> signature-validated surface in its triplet span) - and tail regions
            // legitimately extend past the walked core; don't core-gate them.
            bool harvested = c.HarvestSurf.ContainsKey(kv.Key);
            bool Pass(List<double[]> poly) => harvested || InCore(poly);
            var s = kv.Value;
            if (s.Env is not { Length: 4 } env || !IsFinite(env[0]) || !IsFinite(env[3])) continue;
            double du = env[2] - env[0], dv = env[3] - env[1];
            if (du <= 1e-9 || dv <= 1e-9 || du > 1e4 || dv > 1e4) continue;
            if (s.Kind == SurfKind.Plane)
            {
                var quad = new List<double[]>();
                bool ok = true;
                foreach (var (u, v) in new[] { (env[0], env[1]), (env[2], env[1]), (env[2], env[3]), (env[0], env[3]) })
                {
                    var p = World(ToPlane(s), u, v);
                    if (p == null) { ok = false; break; }
                    quad.Add(p);
                }
                if (!ok || !Pass(quad)) continue;
                var (n, area) = NewellNormalArea(quad);
                if (area < 1e-6) continue;
                AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, PlaneX = (double[])s.X.Clone(), PlaneY = (double[])s.Y.Clone(), PlaneSurface = true });
            }
            else if (s.IsCyl)
            {
                var cylinder = AnalyticCylinder(s);
                foreach (var quad in TessellateCylinder(c.RingGraph, s, [], [], hasAuthoredTrim: false))
                {
                    if (!Pass(quad)) continue;
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, CylindricalPatchFace(s, cylinder, quad, n));
                }
            }
            else if (s.Kind == SurfKind.Hermite)
            {
                foreach (var quad in TessellateHermiteSurface(s, new List<(double, double, double, double)>()))
                {
                    if (!Pass(quad)) continue;
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, CurvedSurface = true });
                }
            }
            else if (s.Kind == SurfKind.Rev && c.Curves.TryGetValue(s.ProfileHandle, out var arc))
            {
                foreach (var quad in TessellateRevolution(c.RingGraph, s, arc, [], [], hasAuthoredTrim: false))
                {
                    if (!Pass(quad)) continue;
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, CurvedSurface = true });
                }
            }
            else if (s.Kind == SurfKind.Ruled)
            {
                foreach (var quad in TessellateRuled(c.RingGraph, s, c.Curves, new List<(double, double, double, double)>()))
                {
                    if (!Pass(quad)) continue;
                    var (n, _) = NewellNormalArea(quad);
                    AddFace(kv.Key, new GRepFace { Vertices = quad, Origin = quad[0], XVector = n, CurvedSurface = true });
                }
            }
        }

        if (requireCompleteWalk && gd.LightingBodyMeasures == null && !bodyFaceHandles.SetEquals(faceIndicesByHandle.Keys))
        {
            // The display bounds can clip a complete body, including the ends of circular piles.
            if (!measureSourceNodes || MeasureClosedSourceBodies(c, bodyFaceHandles, handleToSurf, loopsByFace) is not { } measures) return null;
            gd.SourceBodyMeasures = measures;
            gd.SourceCapAreas = MeasureHorizontalCaps(c, bodyFaceHandles, handleToSurf, loopsByFace);
        }

        // The closed shells of the Light Source candidates (their faces are in no body, so gd.Faces does not hold them)
        List<GRepSolid> LightSourceShells(List<GRepFace> faces) => BuildTopologicalSolids(faces, lightSourceHandles,
            c.Edges.Where(edge => (lightSourceCandidates.Contains(edge.FaceA) || lightSourceCandidates.Contains(edge.FaceB))
                    && !deadFaces.Contains(edge.FaceA) && !deadFaces.Contains(edge.FaceB))
                .Select(edge => (edge.FaceA, edge.FaceB)));

        if (gd.Faces.Count == 0 && gd.LightingBodyMeasures == null && gd.SourceBodyMeasures == null
            && !(requireCompleteWalk && bodyFaceHandles.Count == 0))
            // the body comes from a mesh or from the symbols placed in it: the Light Source of the block goes with it
            return WithLightSourceCandidates(PolyMeshGeometry(c) ?? (c.Instances.Count > 0 ? InstanceGeometry(c) : null),
                gd.LightSourceFaces, LightSourceShells);

        if (c.ExactPlanarSpaceBoundary)
        {
            // A lost Face cannot be compensated by another Face splitting into regions.
            if (!bodyFaceHandles.SetEquals(faceIndicesByHandle.Keys)) return null;
            // Matching Face/polygon counts do not confirm complete regions: one Face may lose a
            // second loop while still contributing its first polygon. Confirm every authored trim,
            // even in the one-polygon-per-Face group.
            foreach (uint handle in bodyFaceHandles)
            {
                if (handleToSurf[handle].Kind != SurfKind.Plane) continue;
                var plane = ToPlane(handleToSurf[handle]);
                var segments = new List<(double[] A, double[] B)>();
                foreach (var segment in authoredSamplingEdges[handle])
                {
                    var a = World(plane, segment.U1, segment.V1);
                    var b = World(plane, segment.U2, segment.V2);
                    if (a == null || b == null) return null;
                    segments.Add(c.WeldFeet > 0 ? (c.Weld(a), c.Weld(b)) : (a, b));
                }
                if (!HasExactPlanarTrimCoverage(segments,
                        faceIndicesByHandle[handle].Select(index => gd.Faces[index]).ToList(),
                        subdividedSource: c.CurvedSpaceBoundary))
                    return null;
            }
        }

        if (c.Debug)
        {
            var missingFaces = handleToSurf.Keys.Where(h => !faceIndicesByHandle.ContainsKey(h)).OrderBy(h => h).ToList();
            DiagnosticSink.WriteLine($"  V2 eid={c.ElementId} emitted={gd.Faces.Count} handles={faceIndicesByHandle.Count} missing-emitted=[{string.Join(',', missingFaces)}]");
            foreach (var group in missingFaces
                .GroupBy(h => handleToSurf[h].Kind)
                .OrderBy(g => g.Key))
            {
                var segmentCounts = group
                    .GroupBy(h => byFace.TryGetValue(h, out var segments) ? segments.Count : 0)
                    .OrderBy(g => g.Key)
                    .Select(g => $"{g.Key}:{g.Count()}");
                DiagnosticSink.WriteLine($"    missing kind={group.Key} count={group.Count()} edgeSegments=[{string.Join(',', segmentCounts)}]");
            }
            foreach (var group in faceIndicesByHandle
                .GroupBy(kv => handleToSurf[kv.Key].Kind)
                .OrderBy(g => g.Key))
                DiagnosticSink.WriteLine($"    emitted kind={group.Key} handles={group.Count()} parts={group.Sum(kv => kv.Value.Count)}");
            foreach (var group in byFace
                .Where(kv => handleToSurf[kv.Key].Kind is not SurfKind.Plane)
                .Select(kv =>
                {
                    var surface = handleToSurf[kv.Key];
                    var diagnosticEdges = surface.Kind is SurfKind.Cylinder or SurfKind.Cone or SurfKind.Rev
                        ? NormalizePeriodicEdges(kv.Value, 2 * Math.PI)
                        : kv.Value;
                    if (surface.Kind == SurfKind.Rev
                        && c.Curves.TryGetValue(surface.ProfileHandle, out var profile))
                        diagnosticEdges = CloseRevolutionPoleEdges(diagnosticEdges, profile);
                    var rings = c.RingGraph.OrderUvRings(diagnosticEdges, StoredLoopOfSegments(kv.Key));
                    return (Kind: handleToSurf[kv.Key].Kind,
                        Segments: kv.Value.Count, Rings: rings.Count);
                })
                .GroupBy(x => (x.Kind, x.Segments, x.Rings))
                .OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Segments).ThenBy(g => g.Key.Rings))
                DiagnosticSink.WriteLine($"    trim kind={group.Key.Kind} segments={group.Key.Segments} rings={group.Key.Rings} handles={group.Count()}");
            foreach (var group in c.FaceOrder
                .Where(handle => c.ObjectGInfo.ContainsKey((int)handle))
                .GroupBy(handle =>
                {
                    var info = c.ObjectGInfo[(int)handle];
                    return (info.Control, info.Category, info.Flags);
                })
                .OrderByDescending(group => group.Count()))
                DiagnosticSink.WriteLine($"    face-ginfo control={group.Key.Control} category={group.Key.Category} flags=0x{group.Key.Flags:X8} handles={group.Count()} emitted={group.Count(handle => faceIndicesByHandle.ContainsKey(handle))}");
            DiagnosticSink.WriteLine($"    rejected-by-root-bounds handles={rejectedFaceHandles.Count}");
            foreach (var pair in faceIndicesByHandle.OrderBy(x => x.Key))
            {
                var pts = pair.Value.SelectMany(i => gd.Faces[i].Vertices ?? []).ToArray();
                if (pts.Length == 0) continue;
                var box = new[]
                {
                    pts.Min(p => p[0]), pts.Min(p => p[1]), pts.Min(p => p[2]),
                    pts.Max(p => p[0]), pts.Max(p => p[1]), pts.Max(p => p[2]),
                };
                DiagnosticSink.WriteLine($"    emitted face {pair.Key}: parts={pair.Value.Count}, box=[{string.Join(',', box.Select(x => x.ToString("G8", System.Globalization.CultureInfo.InvariantCulture)))}]");
            }
        }

        // Edge.m_pFace is the serialized BRep topology and is authoritative for solid membership.
        var solidEdges = new List<(uint FaceA, uint FaceB)>(c.Edges.Count);
        foreach (var edge in c.Edges)
            if (chainEdges.Contains(edge.Handle)
                || !deadFaces.Contains(edge.FaceA) && !deadFaces.Contains(edge.FaceB)
                    && !regionFaces.Contains(edge.FaceA) && !regionFaces.Contains(edge.FaceB)
                    && !chainFaces.Contains(edge.FaceA) && !chainFaces.Contains(edge.FaceB))
                solidEdges.Add((edge.FaceA, edge.FaceB));
        gd.Solids.AddRange(BuildTopologicalSolids(gd.Faces, faceHandleByIndex, solidEdges));
        if (gd.LightSourceFaces is { Count: > 0 } lightSourceFaces)
            gd.LightSourceSolids = LightSourceShells(lightSourceFaces);
        if (measureSourceNodes && gd.Solids.Count > 1)
        {
            // The saved framing cut keeps the trimmed body's faces and the detached pieces in separate shells.
            var keptFaces = bodyFaceHandles.Where(face => (c.ObjectGInfo.GetValueOrDefault((int)face).Flags & 0x00080000u) != 0).ToHashSet();
            if (keptFaces.Count > 0 && keptFaces.Count < bodyFaceHandles.Count
                && gd.Solids.Any(solid => solid.IsClosed && keptFaces.SetEquals(solid.FaceIndices.Select(index => gd.Faces[index].SourceFace))))
                gd.TrimmedBodyMeasures = MeasureAnalyticSolid(c, c.FaceOrder.Where(keptFaces.Contains), handleToSurf, loopsByFace, EdgesByHandle(c), true);
        }

        // Paint regions carry material and trim loops. Keep them with the parent without adding shell faces.
        if (regionFaces.Count > 0)
        {
            FastMap<uint, EdgeRec?>? edgeByHandle = null;
            for (int index = 0; index < c.QueueLinks.Count; index++)
            {
                if (c.QueueLinks[index] is not (>= 0 and int parentIndex, "m_faceRegions")
                    || c.Queue[index] is not (1589, > 0 and int handle)
                    || c.Queue[parentIndex] is not (1589, > 0 and int parent)
                    || deadFaces.Contains((uint)handle)
                    || !faceIndicesByHandle.TryGetValue((uint)parent, out var indices)
                    || c.FaceRenderStyle.GetValueOrDefault((uint)handle) is not (> 0 and int material)
                    || !c.DirectSurfaceByFace.TryGetValue((uint)handle, out var surface) || surface.Kind != SurfKind.Plane
                    || !loopsByFace.TryGetValue((uint)handle, out var loops)
                    || TryOrderLoopRings(c, (uint)handle, loops, edgeByHandle ??= EdgesByHandle(c),
                        ToPlane(surface), [], []) is not { } rings) continue;

                var regions = ClassifyCoplanarRings(rings)
                    .Select(region => new SurfaceMaterialRegion(material, region.Outer, region.Holes)
                    {
                        Tag = c.ObjectGInfo.TryGetValue((int)handle, out var info) ? info.Tag : null,
                    }).ToList();
                foreach (int faceIndex in indices)
                {
                    var face = gd.Faces[faceIndex];
                    if (face.PlaneSurface && regions.Count > 0)
                        (face.SurfaceRegions ??= []).AddRange(regions);
                }
            }
        }

        int polyMeshFaceCount = AppendPolyMeshes(gd, c);
        gd.BoundingBox = authoritativeBounds is { Length: 6 }
            ? (double[])authoritativeBounds.Clone()
            : GeometryBounds(gd.Faces) ?? new[] { minx, miny, minz, maxx, maxy, maxz };
        bool hasCompleteResolvedBody = bodyFaceHandles.Count > 0
            && (gd.SourceBodyMeasures.HasValue || bodyFaceHandles.All(faceIndicesByHandle.ContainsKey))
            && polyMeshFaceCount == 0;
        AttachInstances(gd, c, hasCompleteResolvedBody);
        System.Threading.Interlocked.Increment(ref DbgWorldElems);
        System.Threading.Interlocked.Add(ref DbgWorldFaces, gd.Faces.Count);
        if (kindDiag && gd.Faces.Count > 100000)
            DiagnosticSink.WriteLine($"GRep eid={c.ElementId} faces={gd.Faces.Count} by surface kind: "
                + string.Join(", ", kindCounts.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}")));
        if (gd.MeshNodes != null && rejectedFaceHandles.Count > 0)
            gd.MeshNodes = gd.MeshNodes.Select(node => node.Faces.Any(face => rejectedFaceHandles.Contains((uint)face.Marker))
                ? node with { SourceMeasures = null } : node).ToList();
        return gd;
    }

    /// <summary>
    /// Confirms that disjoint source trim cycles were partitioned without losing or inventing edges.
    /// Equality uses the existing OrderRingsW/IFC 0.01 mm lattice; coordinates themselves are
    /// neither rounded nor changed.
    /// </summary>
    internal static bool HasExactPlanarTrimCoverage(
        IReadOnlyList<(double[] A, double[] B)> source,
        IReadOnlyList<GRepFace> regions, bool requireDisjointCycles = true, bool subdividedSource = false)
    {
        if (source.Count < 3 || regions.Count == 0) return false;
        const double latticeFeet = 1e-5 / 0.3048;
        static (long X, long Y, long Z)? Key(double[] point)
        {
            if (point.Length != 3) return null;
            var bins = new long[3];
            for (int axis = 0; axis < 3; axis++)
            {
                double bin = Math.Round(point[axis] / latticeFeet);
                if (!double.IsFinite(bin) || bin <= long.MinValue || bin >= long.MaxValue)
                    return null;
                bins[axis] = (long)bin;
            }
            return (bins[0], bins[1], bins[2]);
        }
        // Each segment adds at most one edge and two vertices, so neither table grows while it is filled.
        var edges = new HashSet<((long, long, long) A, (long, long, long) B)>(source.Count);
        var degrees = new Dictionary<(long, long, long), int>(2 * source.Count);
        foreach (var (start, end) in source)
        {
            if (Key(start) is not { } a || Key(end) is not { } b || a == b)
                return false;
            if (!edges.Add(a.CompareTo(b) < 0 ? (a, b) : (b, a))) return false;
            degrees[a] = degrees.GetValueOrDefault(a) + 1;
            degrees[b] = degrees.GetValueOrDefault(b) + 1;
        }
        if (requireDisjointCycles && degrees.Values.Any(degree => degree != 2)) return false;
        var authoredVertices = subdividedSource ? degrees.Keys.ToHashSet() : null;
        foreach (var region in regions)
        {
            if (region.Vertices is not { Count: >= 3 }) return false;
            foreach (var ring in new[] { region.Vertices }.Concat(region.InnerVertices ?? []))
            {
                if (ring.Count < 3) return false;
                // the vertices a trim grid added to a refined Edge are not ends of an authored
                // segment: the polygon owns the segment they cut
                var corners = subdividedSource ? ring.Where(point => Key(point) is { } key && authoredVertices!.Contains(key)).ToList() : ring;
                if (corners.Count < 3) return false;
                for (int index = 0; index < corners.Count; index++)
                {
                    if (Key(corners[index]) is not { } a
                        || Key(corners[(index + 1) % corners.Count]) is not { } b || a == b
                        || !edges.Remove(a.CompareTo(b) < 0 ? (a, b) : (b, a)))
                        return false;
                }
            }
        }
        return edges.Count == 0;
    }

    /// <summary><paramref name="block"/> (null: none), a block whose body comes from a mesh or from placed symbols and which has no
    /// face of its own, with the Light Source candidates of the walk that returned it and their closed shells
    /// (<paramref name="shellsOf"/>), which <c>ElementBuilder.BuildLightSourceGeometry</c> reads.</summary>
    internal static GRepData? WithLightSourceCandidates(GRepData? block, List<GRepFace>? candidates,
        Func<List<GRepFace>, List<GRepSolid>> shellsOf)
    {
        if (block == null || candidates is not { Count: > 0 }) return block;
        block.LightSourceFaces = candidates;
        block.LightSourceSolids = shellsOf(candidates);
        return block;
    }

    internal static List<GRepSolid> BuildTopologicalSolids(
        IReadOnlyList<GRepFace> faces,
        IReadOnlyList<uint> faceHandles,
        IEnumerable<(uint FaceA, uint FaceB)> serializedEdges)
    {
        if (faces.Count != faceHandles.Count)
            throw new ArgumentException("Every emitted face must have a serialized Face handle.");

        // plain loops: LINQ over int and over the edge tuples runs in the interpreter of the browser build
        var indicesByHandle = new Dictionary<uint, List<int>>();
        for (int index = 0; index < faceHandles.Count; index++)
        {
            if (!indicesByHandle.TryGetValue(faceHandles[index], out var sameHandle)) indicesByHandle[faceHandles[index]] = sameHandle = [];
            sameHandle.Add(index);
        }
        var parent = new int[faces.Count];
        for (int index = 0; index < parent.Length; index++) parent[index] = index;
        int Find(int index)
        {
            int root = index;
            while (parent[root] != root) root = parent[root];
            while (index != root)
            {
                int next = parent[index];
                parent[index] = root;
                index = next;
            }
            return root;
        }
        void Union(int first, int second)
        {
            int firstRoot = Find(first), secondRoot = Find(second);
            if (firstRoot != secondRoot) parent[secondRoot] = firstRoot;
        }

        foreach (var indices in indicesByHandle.Values)
            for (int i = 1; i < indices.Count; i++)
                Union(indices[0], indices[i]);

        static bool ValidHandle(uint handle) => handle != 0 && handle != 0xFFFFFFFF;
        var connected = new HashSet<uint>();
        var dangling = new HashSet<uint>();
        foreach (var edge in CollectionsMarshal.AsSpan(serializedEdges as List<(uint FaceA, uint FaceB)> ?? [.. serializedEdges]))
        {
            indicesByHandle.TryGetValue(edge.FaceA, out var first);
            indicesByHandle.TryGetValue(edge.FaceB, out var second);
            if (first != null && second != null && ValidHandle(edge.FaceA) && ValidHandle(edge.FaceB))
            {
                Union(first[0], second[0]);
                connected.Add(edge.FaceA);
                connected.Add(edge.FaceB);
            }
            else
            {
                if (first != null) dangling.Add(edge.FaceA);
                if (second != null) dangling.Add(edge.FaceB);
            }
        }

        var solids = new List<GRepSolid>();
        var components = new List<List<int>>();
        var componentOfRoot = new Dictionary<int, List<int>>();
        for (int index = 0; index < faces.Count; index++)
        {
            int root = Find(index);
            if (!componentOfRoot.TryGetValue(root, out var members)) { componentOfRoot[root] = members = []; components.Add(members); }
            members.Add(index);
        }
        foreach (var faceIndices in components)
        {
            if (faceIndices.Count < 4) continue;

            // Every valid edge between emitted faces joined their components above.
            bool topologicallyClosed = true;
            foreach (int index in faceIndices)
                if (!connected.Contains(faceHandles[index]) || dangling.Contains(faceHandles[index])) { topologicallyClosed = false; break; }
            bool closed = topologicallyClosed || IsExactClosedShell(faces, faceIndices);
            solids.Add(new GRepSolid { FaceIndices = faceIndices, IsClosed = closed });
        }

        return solids;
    }

    /// <summary>
    /// A polygonal shell is closed exactly when every undirected boundary edge is used by two face
    /// loops.
    /// </summary>
    internal static bool IsExactClosedShell(
        IReadOnlyList<GRepFace> faces, IReadOnlyCollection<int> faceIndices)
    {
        static (long X, long Y, long Z) Key(double[] point) =>
            (BitConverter.DoubleToInt64Bits(point[0]), BitConverter.DoubleToInt64Bits(point[1]),
                BitConverter.DoubleToInt64Bits(point[2]));
        static LatticeSide EdgeKey((long X, long Y, long Z) a, (long X, long Y, long Z) b)
            => a.CompareTo(b) <= 0
                ? new(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z))
                : new(new(b.X, b.Y, b.Z), new(a.X, a.Y, a.Z));

        // A closed shell has half as many edges as ring corners. The count only sizes the table, so a face that the
        // loop below rejects may stop it early.
        int corners = 0;
        foreach (int faceIndex in faceIndices)
        {
            if ((uint)faceIndex >= faces.Count) break;
            var counted = faces[faceIndex];
            if (counted.Vertices is not { Count: >= 3 } countedOuter) continue;
            corners += countedOuter.Count;
            if (counted.InnerVertices is { } countedHoles)
                foreach (var hole in countedHoles) corners += hole.Count;
        }
        var edgeUses = new FastMap<LatticeSide, (int Count, int DirectionBalance)>(corners / 2);
        foreach (int faceIndex in faceIndices)
        {
            if ((uint)faceIndex >= faces.Count) return false;
            var face = faces[faceIndex];
            IEnumerable<IReadOnlyList<double[]>> rings = face.Vertices is { Count: >= 3 } outer
                ? new[] { (IReadOnlyList<double[]>)outer }
                    .Concat(face.InnerVertices ?? Enumerable.Empty<List<double[]>>())
                : Enumerable.Empty<IReadOnlyList<double[]>>();
            foreach (var ring in rings)
            {
                if (ring.Count < 3 || ring.Any(point => point.Length < 3)) return false;
                for (int index = 0; index < ring.Count; index++)
                {
                    var a = Key(ring[index]);
                    var b = Key(ring[(index + 1) % ring.Count]);
                    if (a == b) return false;
                    var edge = EdgeKey(a, b);
                    ref var use = ref edgeUses.GetValueRefOrAddDefault(edge, out _);
                    int direction = a.CompareTo(b) <= 0 ? 1 : -1;
                    use = (use.Count + 1, use.DirectionBalance + direction);
                }
            }
        }
        if (edgeUses.Count == 0) return false;
        foreach (var use in edgeUses.Values)
            if (use.Count != 2 || use.DirectionBalance != 0) return false;
        return true;
    }

    /// <summary>
    /// The Geometry node that owns each Face, with the graphics style (GStyleElem id, -1 for none)
    /// in the node's GInfo.
    /// </summary>
    internal static Dictionary<uint, (int Node, int Style)> ResolveGeometryNodes(
        IReadOnlyList<(ushort Cls, int V)> queue, IReadOnlyList<(int ParentQueueIndex, string Field)> links,
        IReadOnlyDictionary<int, (int Tag, int Control, int Category, uint Flags)> gInfo,
        bool includeNonVisible = false)
    {
        const ushort faceClass = 1589, geometryClass = 2092;
        const uint visibilityBits = 0x1E0;
        var nodeByFace = new Dictionary<uint, int>();
        var nodesWithVisibleFace = new HashSet<int>();
        for (int faceIndex = 0; faceIndex < queue.Count && faceIndex < links.Count; faceIndex++)
        {
            var face = queue[faceIndex];
            if (face.Cls != faceClass || face.V <= 0) continue;
            for (int owner = links[faceIndex].ParentQueueIndex;
                owner >= 0 && owner < queue.Count && owner < links.Count; owner = links[owner].ParentQueueIndex)
                if (queue[owner].Cls == geometryClass)
                {
                    nodeByFace[(uint)face.V] = owner + 1;
                    if (gInfo.TryGetValue(face.V, out var faceInfo) && (faceInfo.Flags & visibilityBits) == 0)
                        nodesWithVisibleFace.Add(owner + 1);
                    break;
                }
        }
        var result = new Dictionary<uint, (int Node, int Style)>();
        foreach (var (handle, node) in nodeByFace)
        {
            bool hasInfo = gInfo.TryGetValue(queue[node - 1].V, out var nodeInfo);
            bool taken = includeNonVisible || (nodesWithVisibleFace.Contains(node) && !(hasInfo && (nodeInfo.Flags & visibilityBits) != 0));
            result[handle] = (taken ? node : -node, hasInfo ? nodeInfo.Category : -1);
        }
        return result;
    }

    /// <summary>
    /// Bits an order key keeps for one nesting level of GInstance symbols: the first level in bits
    /// 42..62, a nested symbol's own keys one level lower (see <see cref="NestOrderKey"/>).
    /// </summary>
    internal const int OrderLevelShift = 21;
    internal const int OrderTopShift = 2 * OrderLevelShift;

    /// <summary>
    /// Revit collects the solids of a GElement by walking its nodes depth first.
    /// </summary>
    internal static Dictionary<int, long> ComputeNodeOrders(IReadOnlyList<(ushort Cls, int V)> queue,
        IReadOnlyList<(int ParentQueueIndex, string Field)> links, IReadOnlyCollection<int> instanceOwners)
    {
        const ushort geometryClass = 2092;
        int count = Math.Min(queue.Count, links.Count);
        var children = new List<int>?[count];
        var roots = new List<int>();
        for (int index = 0; index < count; index++)
        {
            int parent = links[index].ParentQueueIndex;
            if (parent < 0 || parent >= count) roots.Add(index);
            else (children[parent] ??= new List<int>()).Add(index);
        }
        var owners = instanceOwners as ISet<int> ?? instanceOwners.ToHashSet();
        var orders = new Dictionary<int, long>();
        var stack = new Stack<int>();
        for (int index = roots.Count - 1; index >= 0; index--) stack.Push(roots[index]);
        long rank = 0;
        while (stack.Count > 0)
        {
            int node = stack.Pop();
            if (queue[node].Cls == geometryClass || owners.Contains(node))
                orders[node] = ++rank << OrderTopShift;
            if (children[node] is { } list)
                for (int index = list.Count - 1; index >= 0; index--) stack.Push(list[index]);
        }
        return orders;
    }

    /// <summary>
    /// The order key of a node of a symbol placed at a GInstance whose own key is <paramref
    /// name="instanceKey"/>: the node's key moves one level down and is added to the instance's.
    /// </summary>
    internal static long NestOrderKey(long instanceKey, long nodeKey) => instanceKey | (nodeKey >> OrderLevelShift);

    internal const uint DisplaySurfaceBit = 0x00200000u;

    internal const int MinSolidFaces = 4;

    internal static bool IsPhysicalBodySurface(uint flags)
        => (flags & (DisplaySurfaceBit | 0x04000000u | 0x40000000u)) == 0;

    /// <summary>The GInfo flags of a drawable node as <see cref="IsPhysicalBodySurface"/> judges them. Bit 0x40000000 stays for a
    /// Face, except for the faces of an exactly decoded space boundary, and is not judged for a GPolyMesh: the polygon mesh of an RPC
    /// entourage carries it, and the current profile exports all facets of such a mesh as the body of the proxy.</summary>
    internal static uint NodeSurfaceFlags(int nodeClass, bool exactPlanarSpaceBoundary, uint flags)
        => exactPlanarSpaceBoundary && nodeClass == 1589 || nodeClass == 2038 ? flags & ~0x40000000u : flags;

    internal readonly record struct ModelFilter(int DetailLevels, bool HasDetail, bool HasDirection, bool AllEvaluated)
    {
        public bool Allows(int detail) => (DetailLevels & (1 << detail)) != 0;
    }

    private static ModelFilter ReadModelFilter(Cur c, int parent)
    {
        int allowed = (1 << CoarseDetailLevel) | (1 << 2) | (1 << FineDetailLevel);
        bool hasDetail = false, hasDirection = false, allEvaluated = true;
        if (c.QueueChildren.TryGetValue(parent, out var children))
            foreach (int child in children)
            {
                if (child < 0 || child >= c.Queue.Count || child >= c.QueueLinks.Count
                    || c.QueueLinks[child].Field != "m_oConditions") continue;
                bool? negated = c.QueueBytes.TryGetValue(child, out var values)
                    && values.TryGetValue("m_negateDirCondition", out var bytes)
                    && bytes.Count > 0 ? bytes[0] != 0 : null;
                c.QueueInts.TryGetValue(child, out var intValues);
                int? IntField(string name) => intValues != null && intValues.TryGetValue(name, out int value) ? value : null;
                var condition = new SerializedModelCondition(c.Queue[child].Cls, negated,
                    IntField("m_comp"), IntField("m_param"), IntField("m_value"));
                hasDetail |= IsDetailCondition(condition);
                hasDirection |= condition.Class == 1996;
                allEvaluated &= IsEvaluatedModelCondition(condition);
                for (int detail = CoarseDetailLevel; detail <= FineDetailLevel; detail++)
                    if (!AllowsUncutModelCondition(condition, detail)) allowed &= ~(1 << detail);
            }
        return new ModelFilter(allowed, hasDetail, hasDirection, allEvaluated);
    }

    private static bool HasRootMappedSource(Cur c)
    {
        foreach (var instance in c.Instances)
        {
            int owner = instance.OwnerQueueIndex;
            if (owner >= 0 && owner < c.QueueLinks.Count && owner < c.Queue.Count
                && c.QueueLinks[owner].ParentQueueIndex < 0
                && (!c.ObjectGInfo.TryGetValue(c.Queue[owner].V, out var info) || IsPhysicalBodySurface(info.Flags)))
                return true;
        }
        return false;
    }

    /// <summary>Evaluate the serialized ownership path of a drawable GNode.</summary>
    private static bool IsPhysicalModelBranch(Cur c, int nodeQueueIndex, bool allowDisplaySurface = false, bool forLightingQuantity = false,
        bool keepSourceBit = false)
    {
        // (a display surface is taken only below filters whose every condition is one this decoder
        // evaluates)
        if (nodeQueueIndex < 0 || nodeQueueIndex >= c.Queue.Count
            || nodeQueueIndex >= c.QueueLinks.Count)
            return false;

        var node = c.Queue[nodeQueueIndex];
        if (c.ObjectGInfo.TryGetValue(node.V, out var nodeInfo)
            && !IsPhysicalBodySurface(NodeSurfaceFlags(node.Cls, c.ExactPlanarSpaceBoundary, nodeInfo.Flags)
                & (allowDisplaySurface ? ~DisplaySurfaceBit : ~0u) & (forLightingQuantity || keepSourceBit ? ~0x40000000u : ~0u)))
            return false;

        bool body = true;
        bool checkedGeometry = false;
        bool graphicalGeometryState = false;
        int ancestor = nodeQueueIndex;
        while (body && ancestor >= 0 && ancestor < c.QueueLinks.Count)
        {
            ancestor = c.QueueLinks[ancestor].ParentQueueIndex;
            if (ancestor < 0 || ancestor >= c.Queue.Count) break;
            var ancestorItem = c.Queue[ancestor];
            if (ancestorItem.Cls == 2092 && !checkedGeometry)
            {
                checkedGeometry = true;
                if (c.ObjectGInfo.TryGetValue(ancestorItem.V, out var geometryInfo))
                {
                    graphicalGeometryState = (geometryInfo.Flags & 0x000000E0u) != 0;
                    body = forLightingQuantity || IsPhysicalBodyGeometry(geometryInfo.Flags, c.IncludeNonVisible);
                }
            }
            if (ancestorItem.Cls != 2015) continue;

            var filters = c.ModelFilters ??= new();
            if (!filters.TryGetValue(ancestor, out var filter))
                filters.Add(ancestor, filter = ReadModelFilter(c, ancestor));
            c.SawDetailCondition |= filter.HasDetail;
            bool hasRootMappedSource = c.HasRootMappedSource ??= HasRootMappedSource(c);
            body = (forLightingQuantity || IsPhysicalBodyGeometryState(graphicalGeometryState, hasRootMappedSource, filter.HasDirection, filter.HasDetail))
                && filter.Allows(t_detailLevel == 0 ? FineDetailLevel : t_detailLevel)
                && (!allowDisplaySurface || filter.AllEvaluated);
        }
        return body;
    }

    /// <summary>
    /// A model Geometry node must carry control bit 0x4000 and must not be suppressed.
    /// Graphical-state ownership is evaluated separately against the node's serialized parent
    /// conditions.
    /// </summary>
    internal static bool IsPhysicalBodyGeometry(uint flags, bool includeNonVisible = false)
        => ((flags & 0x00004000u) != 0 || (includeNonVisible && IsHiddenInstanceVariant(flags)))
            && (flags & 0x40000000u) == 0;

    /// <summary>
    /// The conditions whose meaning in a 3D export is known: a detail-level GConditionInt
    /// (parameter 3) and a negated view-direction GConditionDir.
    /// </summary>
    internal static bool IsEvaluatedModelCondition(SerializedModelCondition condition)
        => condition.Class switch
        {
            1999 or 2002 => condition.Parameter == 3,
            1996 => condition.Negated == true,
            _ => false,
        };

    internal static bool IsPhysicalBodyGeometryState(
        bool graphicalState, bool hasRootMappedSource,
        IReadOnlyCollection<SerializedModelCondition> conditions)
        => IsPhysicalBodyGeometryState(graphicalState, hasRootMappedSource,
            conditions.Any(condition => condition.Class == 1996), conditions.Any(IsDetailCondition));

    private static bool IsPhysicalBodyGeometryState(bool graphicalState, bool hasRootMappedSource,
        bool hasDirectionCondition, bool hasDetailCondition)
        => !(hasDirectionCondition && (graphicalState || hasRootMappedSource))
            && !(hasDetailCondition && graphicalState);

    /// <summary>A condition of a serialized model: class, negation, comparison, parameter and value.</summary>
    internal readonly record struct SerializedModelCondition(
        ushort Class, bool? Negated, int? Comparison, int? Parameter, int? Value);

    private static bool IsDetailCondition(SerializedModelCondition condition)
        => condition.Class is 1999 or 2002 && condition.Parameter == 3;

    /// <summary>
    /// IFC is exported as an uncut three-dimensional model at Revit's Fine detail level. Revit
    /// serializes cut and detail alternatives as sibling GFilter branches.
    /// </summary>
    internal static bool AllowsFineUncutModelBranch(
        IEnumerable<SerializedModelCondition> conditions)
        => conditions.All(condition => AllowsUncutModelCondition(condition, FineDetailLevel));

    private static bool AllowsUncutModelCondition(SerializedModelCondition condition, int detail)
        => condition.Class switch
        {
            1995 => condition.Negated == true,
            1999 or 2002 when condition.Parameter == 3
                && condition.Comparison is int comparison
                && condition.Value is int value
                => CompareSerializedInteger(detail, comparison, value),
            _ => true,
        };

    /// <summary>
    /// The detail-level values a GConditionInt on parameter 3 compares against: Coarse 1, Medium 2,
    /// Fine 3.
    /// </summary>
    internal const int CoarseDetailLevel = 1, MediumDetailLevel = 2, FineDetailLevel = 3;

    /// <summary>The detail level the decoding thread evaluates (0 is Fine).</summary>
    [ThreadStatic] private static int t_detailLevel;

    /// <summary>
    /// Revit CompareMode values used by GConditionInt. Unknown modes are satisfied, which is the
    /// serialized runtime contract; rejecting them would silently discard geometry.
    /// </summary>
    internal static bool CompareSerializedInteger(int actual, int comparison, int expected)
        => comparison switch
        {
            -1 or 3 => actual == expected,
            0 => actual != expected,
            1 => actual < expected,
            2 => actual <= expected,
            4 => actual >= expected,
            5 => actual > expected,
            _ => true,
        };

    /// <summary>
    /// Checks a UV-reconstructed face against the serialized representation bounds. <see
    /// cref="double.Epsilon"/> is the smallest subnormal value, not the relative precision of an
    /// IEEE-754 double.
    /// </summary>
    internal static bool IsWithinSerializedBounds(GRepFace face, double[]? bounds)
    {
        if (bounds is not { Length: >= 6 }) return true;
        double roundoff = SerializedBoundsRoundoff(bounds);
        // Asked of every face of every block: plain loops over the outer ring and then the holes, the order the points
        // were tested in, without the iterators and the empty lists a query would make for each face.
        if (face.Vertices is { } outer)
            foreach (var point in outer)
                if (!WithinSerializedBounds(point, bounds, roundoff)) return false;
        if (face.InnerVertices is { } holes)
            foreach (var hole in holes)
                foreach (var point in hole)
                    if (!WithinSerializedBounds(point, bounds, roundoff)) return false;
        return true;
    }

    /// <summary>How far a point may lie outside the serialized box and still be on it: a few units of the last place of the
    /// largest coordinate of the box.</summary>
    private static double SerializedBoundsRoundoff(double[] bounds)
    {
        const double MachineEpsilon = 2.2204460492503131e-16;
        return 64 * MachineEpsilon * Math.Max(1.0, MaxAbsIgnoringNaN(bounds[0], bounds[1], bounds[2], bounds[3], bounds[4], bounds[5]));
    }

    private static bool WithinSerializedBounds(double[] point, double[] bounds, double roundoff) => point.Length >= 3
        && point[0] >= bounds[0] - roundoff && point[0] <= bounds[3] + roundoff
        && point[1] >= bounds[1] - roundoff && point[1] <= bounds[4] + roundoff
        && point[2] >= bounds[2] - roundoff && point[2] <= bounds[5] + roundoff;

    /// <summary>
    /// Clips a reconstructed polygon to the exact serialized representation extent. Rejecting the
    /// whole polygon when one tessellation vertex crosses m_tightbBox loses the valid portion of
    /// analytic surfaces.
    /// </summary>
    internal static GRepFace? ClipToSerializedBounds(GRepFace face, double[]? bounds)
    {
        if (bounds is not { Length: >= 6 } || IsWithinSerializedBounds(face, bounds)) return face;
        if (face.Vertices is not { Count: >= 3 } vertices
            || face.InnerVertices is { Count: > 0 }) return null;

        static List<double[]> Clip(
            List<double[]> input, int axis, double limit, bool keepGreater)
        {
            if (input.Count == 0) return input;
            bool Inside(double[] point) => keepGreater
                ? point[axis] >= limit : point[axis] <= limit;
            double[] Intersection(double[] a, double[] b)
            {
                double denominator = b[axis] - a[axis];
                double t = denominator == 0 ? 0 : (limit - a[axis]) / denominator;
                t = Math.Clamp(t, 0, 1);
                var point = new[]
                {
                    a[0] + (b[0] - a[0]) * t,
                    a[1] + (b[1] - a[1]) * t,
                    a[2] + (b[2] - a[2]) * t,
                };
                point[axis] = limit;
                return point;
            }

            var output = new List<double[]>();
            var previous = input[^1];
            bool previousInside = Inside(previous);
            foreach (var current in input)
            {
                bool currentInside = Inside(current);
                if (currentInside)
                {
                    if (!previousInside) output.Add(Intersection(previous, current));
                    output.Add(current);
                }
                else if (previousInside)
                    output.Add(Intersection(previous, current));
                previous = current;
                previousInside = currentInside;
            }
            for (int index = output.Count - 1; index >= 0 && output.Count > 1; index--)
            {
                int next = (index + 1) % output.Count;
                if (output[index].SequenceEqual(output[next])) output.RemoveAt(index);
            }
            return output;
        }

        var clipped = vertices.Select(point => (double[])point.Clone()).ToList();
        for (int axis = 0; axis < 3 && clipped.Count >= 3; axis++)
        {
            clipped = Clip(clipped, axis, bounds[axis], keepGreater: true);
            clipped = Clip(clipped, axis, bounds[axis + 3], keepGreater: false);
        }
        if (clipped.Count < 3 || NewellNormalArea(clipped).Area < 1e-12) return null;
        return face with
        {
            Vertices = clipped,
            Origin = (double[])clipped[0].Clone(),
            AlternativeOuterVertices = null,
        };
    }

    private static GRepData? PolyMeshGeometry(Cur c)
    {
        var geometry = new GRepData { Faces = new List<GRepFace>() };
        if (AppendPolyMeshes(geometry, c) == 0) return null;

        var authoritativeBounds = ValidBox(c.RootTightBoundingBox)
            ? c.RootTightBoundingBox : c.RootBoundingBox;
        geometry.BoundingBox = authoritativeBounds is { Length: 6 }
            ? (double[])authoritativeBounds.Clone()
            : GeometryBounds(geometry.Faces);
        AttachInstances(geometry, c, hasCompleteResolvedBody: false);
        System.Threading.Interlocked.Increment(ref DbgWorldElems);
        System.Threading.Interlocked.Add(ref DbgWorldFaces, geometry.Faces.Count);
        return geometry;
    }

    /// <summary>
    /// Materializes exact FacetedTopology triangles owned by active GPolyMesh nodes. Selection uses
    /// the serialized GInfo model/suppression bits, just as the BRep path does for Geometry/Face
    /// nodes.
    /// </summary>
    internal static int AppendPolyMeshes(GRepData target, Cur c)
    {
        const uint modelGeometryFlag = 0x00004000;
        int firstAddedFace = target.Faces.Count;
        int includedMeshes = 0;

        foreach (var mesh in c.PolyMeshes)
        {
            if (mesh.OwnerQueueIndex < 0 || mesh.OwnerQueueIndex >= c.Queue.Count) continue;
            var owner = c.Queue[mesh.OwnerQueueIndex];
            if (owner.Cls != 2038) { c.MeshDropOwner++; continue; }
            if (!IsPhysicalModelBranch(c, mesh.OwnerQueueIndex)) { c.MeshDropBranch++; continue; }
            if (c.ObjectGInfo.TryGetValue(owner.V, out var info)
                && (info.Flags & modelGeometryFlag) == 0)
            {
                c.MeshDropFlags++;
                if (MeshDiagPath != null) c.FtNotes.Add($"flags=0x{info.Flags:X8}");
                continue;
            }

            int meshFaceStart = target.Faces.Count;
            int? meshMaterial = c.QueueInts.GetValueOrDefault(mesh.OwnerQueueIndex)?.GetValueOrDefault("m_materialID") is > 0 and int materialId
                ? materialId : null;
            int meshStyle = c.ObjectGInfo.TryGetValue(owner.V, out var meshInfo) ? meshInfo.Category : -1;
            var edgeUse = new Dictionary<(int A, int B), int>();
            foreach (var (a, b, d) in mesh.Triangles)
            {
                if ((uint)a >= mesh.Points.Count || (uint)b >= mesh.Points.Count
                    || (uint)d >= mesh.Points.Count) continue;
                var vertices = new List<double[]>(3)
                {
                    mesh.Points[a], mesh.Points[b], mesh.Points[d],
                };
                var (normal, _) = NewellNormalArea(vertices);
                target.Faces.Add(new GRepFace
                {
                    Vertices = vertices,
                    Origin = vertices[0],
                    XVector = normal,
                    RenderStyleId = meshMaterial,
                    PolygonMesh = true,
                    PolyMeshStyle = meshStyle,
                });
                AddEdge(a, b);
                AddEdge(b, d);
                AddEdge(d, a);
            }

            void AddEdge(int a, int b)
            {
                var edge = a <= b ? (a, b) : (b, a);
                edgeUse[edge] = edgeUse.GetValueOrDefault(edge) + 1;
            }

            int meshFaceCount = target.Faces.Count - meshFaceStart;
            if (meshFaceCount == 0) continue;
            includedMeshes++;
            bool closed = edgeUse.Count > 0 && edgeUse.Values.All(count => count == 2);
            if (MeshDiagPath != null)
                c.FtNotes.Add($"drawn:points={mesh.Points.Count},facets={meshFaceCount},closed={closed}");
            if (closed)
                target.Solids.Add(new GRepSolid
                {
                    FaceIndices = Enumerable.Range(meshFaceStart, meshFaceCount).ToList(),
                    IsClosed = true,
                });
            else
                target.IsOpenSurface = true;
        }

        if (c.Debug && includedMeshes > 0)
            DiagnosticSink.WriteLine($"  V2 eid={c.ElementId} polymeshes={includedMeshes}/{c.PolyMeshes.Count} triangles={target.Faces.Count - firstAddedFace}");
        return target.Faces.Count - firstAddedFace;
    }

    private static double[]? GeometryBounds(IEnumerable<GRepFace> faces)
    {
        var points = faces.SelectMany(face => face.Vertices ?? []).ToList();
        if (points.Count == 0) return null;
        return new[]
        {
            points.Min(point => point[0]),
            points.Min(point => point[1]),
            points.Min(point => point[2]),
            points.Max(point => point[0]),
            points.Max(point => point[1]),
            points.Max(point => point[2]),
        };
    }

    private static GRepData? InstanceGeometry(Cur c)
    {
        var bounds = ValidBox(c.RootTightBoundingBox) ? c.RootTightBoundingBox : c.RootBoundingBox;
        var result = new GRepData
        {
            BoundingBox = bounds is { Length: 6 } ? (double[])bounds.Clone() : null,
        };
        AttachInstances(result, c, hasCompleteResolvedBody: false);
        return result.Instances.Count > 0 ? result : null;
    }

    private static void AttachInstances(
        GRepData target, Cur c, bool hasCompleteResolvedBody)
    {
        var physicalInstances = c.Instances
            .Where(x => IsPhysicalModelBranch(c, x.OwnerQueueIndex))
            .ToList();
        int rootMappedInstanceCount = physicalInstances.Count(x =>
            c.QueueLinks[x.OwnerQueueIndex].ParentQueueIndex < 0);
        var nodeOrders = ComputeNodeOrders(c.Queue, c.QueueLinks, c.Instances.Select(x => x.OwnerQueueIndex).ToHashSet());
        target.Instances = physicalInstances
            .Where(x => ShouldAttachMappedInstance(hasCompleteResolvedBody,
                rootMappedInstanceCount,
                c.QueueLinks[x.OwnerQueueIndex].ParentQueueIndex))
            .Select(x => new GRepInstance
            {
                SymbolElemId = x.SymbolElemId,
                Transform = (double[])x.Transform.Clone(),
                NodeOrder = nodeOrders.GetValueOrDefault(x.OwnerQueueIndex),
            }).ToList();
        if (c.Debug && target.Instances.Count != c.Instances.Count)
            DiagnosticSink.WriteLine($"  V2 eid={c.ElementId} instance-selection="
                + $"{target.Instances.Count}/{c.Instances.Count}");
        var primary = target.Instances.FirstOrDefault();
        if (primary != null)
        {
            target.SymbolElemId = primary.SymbolElemId;
            target.InstanceTransform = primary.Transform;
        }
        if (hasCompleteResolvedBody && rootMappedInstanceCount == 1)
        {
            var source = physicalInstances.First(x => c.QueueLinks[x.OwnerQueueIndex].ParentQueueIndex < 0);
            int embedded = c.QueueLinks.IndexOf((source.OwnerQueueIndex, "m_oEmbeddedSymbolGRep"));
            target.ResolvedBodySource = new()
            {
                SymbolElemId = source.SymbolElemId, Transform = (double[])source.Transform.Clone(),
                ViewFacingLines = embedded < 0 ? null : ReadViewFacingLines(c, embedded),
            };
        }
    }

    private static double[]? World(PlaneRec pl, double u, double v)
    {
        double x = pl.O[0] + u * pl.X[0] + v * pl.Y[0];
        double y = pl.O[1] + u * pl.X[1] + v * pl.Y[1];
        double z = pl.O[2] + u * pl.X[2] + v * pl.Y[2];
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z)) return null;
        return new[] { x, y, z };
    }

    private static PlaneRec ToPlane(in SurfaceRec surface) => new(surface.O, surface.X, surface.Y);

    /// <summary>
    /// Find the face surfaces guided by the EXPECTED class sequence from the queue: for each
    /// expected class, scan forward for its byte signature. Keeps face[i] and surface[i] alignment
    /// exact and disambiguates cylinder vs cone (both 104b).
    /// </summary>
    private static List<SurfaceRec> ScanSurfacesGuided(byte[] d, int start, int end, List<ushort> expected,
        FastMap<uint, ArcRec>? curves = null)
    {
        var res = new List<SurfaceRec>();
        int lim = Math.Min(end, d.Length);
        static Pt3 V(byte[] b, int p) => new(BitConverter.ToDouble(b, p), BitConverter.ToDouble(b, p + 8), BitConverter.ToDouble(b, p + 16));
        static bool Unit(Pt3 v) => Math.Abs(v.Norm - 1) < 1e-9;
        static bool Fin3(Pt3 v) => IsFinite(v.X) && IsFinite(v.Y) && IsFinite(v.Z);

        // Surface payload = base Surface(523) fields FIRST: [m_Envelope: 4xf64 uv bounds]
        // [m_orientFlag: u8 in {0,1}], then the surface's own frame.
        bool HasSurfPrefix(int p)
        {
            if (p < 33) return false;
            double uMin = BitConverter.ToDouble(d, p - 33), vMin = BitConverter.ToDouble(d, p - 25);
            double uMax = BitConverter.ToDouble(d, p - 17), vMax = BitConverter.ToDouble(d, p - 9);
            return IsFinite(uMin) && IsFinite(vMin) && IsFinite(uMax) && IsFinite(vMax)
                && d[p - 1] <= 1 && uMin < uMax && vMin < vMax;
        }

        double[] ReadEnvelope(int p) => [BitConverter.ToDouble(d, p - 33), BitConverter.ToDouble(d, p - 25),
            BitConverter.ToDouble(d, p - 17), BitConverter.ToDouble(d, p - 9)];

        bool TryPlane(int p, out SurfaceRec sr)
        {
            sr = default;
            if (p + 72 > lim || !HasSurfPrefix(p)) return false;
            var o = V(d, p); var x = V(d, p + 24); var y = V(d, p + 48);
            if (!(Fin3(o) && Fin3(x) && Fin3(y) && Unit(x) && Unit(y) && Math.Abs(x.Dot(y)) < 1e-9)) return false;
            sr = new SurfaceRec { Kind = SurfKind.Plane, O = o.ToArray(), X = x.ToArray(), Y = y.ToArray(), Env = ReadEnvelope(p), Orient = d[p - 1] };
            return true;
        }
        bool TryFrame(int p, SurfKind kind, out SurfaceRec sr)
        {
            sr = default;
            if (p + 104 > lim || !HasSurfPrefix(p)) return false;
            var o = V(d, p); var x = V(d, p + 24); var y = V(d, p + 48); var z = V(d, p + 72);
            double r = BitConverter.ToDouble(d, p + 96);
            if (!(Fin3(o) && Fin3(x) && Fin3(y) && Fin3(z) && IsFinite(r))) return false;
            if (!(Unit(x) && Unit(y) && Unit(z))) return false;
            if (Math.Abs(x.Dot(y)) > 1e-9 || Math.Abs(x.Dot(z)) > 1e-9 || Math.Abs(y.Dot(z)) > 1e-9) return false;
            if (Math.Abs(Math.Abs(z.Dot(Pt3.Cross(x, y))) - 1) > 1e-6) return false;
            if (kind == SurfKind.Cylinder && !(Math.Abs(r) > 1e-4 && Math.Abs(r) < 1e5)) return false;
            if (kind == SurfKind.Cone && !(Math.Abs(r) > 1e-4 && Math.Abs(r) < 1.56)) return false;
            sr = new SurfaceRec { Kind = kind, O = o.ToArray(), X = x.ToArray(), Y = y.ToArray(), Z = z.ToArray(), R = r, Env = ReadEnvelope(p), Orient = d[p - 1] };
            return true;
        }

        // SurfRev: same orthonormal frame as CylSurf but followed by a 6-byte pointer to its
        // profile curve instead of an f64 radius - validate via the pointer's class (GArc 1974 /
        // GLine 1736).
        bool TryRev(int p, out SurfaceRec sr)
        {
            sr = default;
            if (p + 102 > lim || !HasSurfPrefix(p)) return false;
            var o = V(d, p); var x = V(d, p + 24); var y = V(d, p + 48); var z = V(d, p + 72);
            if (!(Fin3(o) && Fin3(x) && Fin3(y) && Fin3(z))) return false;
            if (!(Unit(x) && Unit(y) && Unit(z))) return false;
            if (Math.Abs(x.Dot(y)) > 1e-9 || Math.Abs(x.Dot(z)) > 1e-9 || Math.Abs(y.Dot(z)) > 1e-9) return false;
            uint pv = BitConverter.ToUInt32(d, p + 96);
            ushort pcls = TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(d, p + 100));
            if (pcls != 1974 && pcls != 1736) return false;
            sr = new SurfaceRec { Kind = SurfKind.Rev, O = o.ToArray(), X = x.ToArray(), Y = y.ToArray(), Z = z.ToArray(), Env = ReadEnvelope(p), ProfileHandle = pv, Orient = d[p - 1] };
            return true;
        }
        bool FindArcAfter(int p, SurfaceRec rev, out ArcRec arc)
        {
            arc = default;
            var axis = Pt3.From(rev.Z);
            int stop = Math.Min(lim - 112, p + 8192);
            for (int q = p; q < stop; q++)
            {
                var x = V(d, q); var y = V(d, q + 24);
                if (!(Fin3(x) && Fin3(y) && Unit(x) && Unit(y) && Math.Abs(x.Dot(y)) < 1e-9)) continue;
                double r = BitConverter.ToDouble(d, q + 48);
                var cc = V(d, q + 56);
                if (!(IsFinite(r) && Math.Abs(r) > 1e-6 && Math.Abs(r) < 1e4 && Fin3(cc))) continue;
                // Meridian plane: the arc plane's normal must be perpendicular the revolution axis.
                if (Math.Abs(Pt3.Cross(x, y).Dot(axis)) > 0.05) continue;
                arc = new ArcRec { R = r, X = x.ToArray(), Y = y.ToArray(), C = cc.ToArray() };
                arc.T0 = BitConverter.ToDouble(d, q - 16); arc.T1 = BitConverter.ToDouble(d, q - 8);
                return true;
            }
            return false;
        }

        int pos = Math.Max(0, start);
        int foundCount = 0;
        foreach (var cls in expected)
        {
            var kind = cls switch { 983 => SurfKind.Cylinder, 763 => SurfKind.Cone, 522 => SurfKind.Plane, 3881 => SurfKind.Rev, _ => SurfKind.Unknown };
            if (kind == SurfKind.Unknown) { res.Add(new SurfaceRec { Kind = SurfKind.Unknown }); continue; }
            bool found = false;
            for (int p = pos; p < lim; p++)
            {
                SurfaceRec sr;
                bool hit = kind == SurfKind.Plane ? TryPlane(p, out sr)
                         : kind == SurfKind.Rev ? TryRev(p, out sr)
                         : TryFrame(p, kind, out sr);
                if (hit)
                {
                    // A Rev surface needs its profile arc: try to locate the GArc payload further
                    // in the stream (BuildGeometry skips the face if none found).
                    if (kind == SurfKind.Rev && curves != null && !curves.ContainsKey(sr.ProfileHandle)
                        && FindArcAfter(p + 102, sr, out var arc))
                        curves[sr.ProfileHandle] = arc;
                    res.Add(sr);
                    pos = p + (kind == SurfKind.Plane ? 72 : kind == SurfKind.Rev ? 102 : 104);
                    found = true;
                    foundCount++;
                    break;
                }
            }
            if (!found) res.Add(new SurfaceRec { Kind = SurfKind.Unknown });
        }

        // Fallback: some blocks (e.g. slabs whose surfaces sit in a packed tail region) store
        // surfaces WITHOUT the standard [Envelope][orient] prefix - rescan without the prefix
        // requirement so their planar geometry isn't lost entirely.
        if (foundCount == 0 && expected.Count > 0)
        {
            res.Clear();
            for (int p = Math.Max(0, start); p + 72 <= lim && res.Count < expected.Count;)
            {
                var o = V(d, p); var x = V(d, p + 24); var y = V(d, p + 48);
                if (Fin3(o) && Fin3(x) && Fin3(y) && Unit(x) && Unit(y) && Math.Abs(x.Dot(y)) < 1e-9)
                {
                    res.Add(new SurfaceRec { Kind = SurfKind.Plane, O = o.ToArray(), X = x.ToArray(), Y = y.ToArray() });
                    p += 72;
                    continue;
                }
                p++;
            }
            while (res.Count < expected.Count) res.Add(new SurfaceRec { Kind = SurfKind.Unknown });
        }
        return res;
    }

    /// <summary>
    /// Tessellate a cylindrical face into quads. The edge UVs are (u=angle rad, v=axial ft): P =
    /// center + R*(cos u*X + sin u*Y) + v*Z. Sample the u-range spanned by the face's edges into
    /// steps, at the two v extremes.
    /// </summary>
    private static IEnumerable<List<double[]>> TessellateHermiteSurface(SurfaceRec s,
        List<(double U1, double V1, double U2, double V2)> edges)
    {
        if (s.HermiteNodes is not { Count: > 0 } nodes
            || s.UParams is not { Length: >= 2 } uKnots
            || s.VParams is not { Length: >= 2 } vKnots
            || nodes.Count != uKnots.Length * vKnots.Length) yield break;

        double uMin, vMin, uMax, vMax;
        if (!TryEdgeParameterBounds(edges, out uMin, out vMin, out uMax, out vMax))
        {
            uMin = s.Env is { Length: 4 } env ? env[0] : uKnots[0];
            vMin = s.Env is { Length: 4 } ? s.Env[1] : vKnots[0];
            uMax = s.Env is { Length: 4 } ? s.Env[2] : uKnots[^1];
            vMax = s.Env is { Length: 4 } ? s.Env[3] : vKnots[^1];
        }
        if (uMax <= uMin || vMax <= vMin) yield break;

        var uSamples = ParameterSamples(edges, true, uMin, uMax);
        var vSamples = ParameterSamples(edges, false, vMin, vMax);
        uSamples.AddRange(uKnots.Where(u => u > uMin && u < uMax));
        vSamples.AddRange(vKnots.Where(v => v > vMin && v < vMax));
        static void SortUnique(List<double> values)
        {
            IntegerSort.Sort(values);
            double span = values.Count > 1 ? Math.Abs(values[^1] - values[0]) : 0;
            double eps = Math.Max(1e-12, span * 1e-12);
            for (int i = values.Count - 1; i > 0; i--)
                if (values[i] - values[i - 1] <= eps) values.RemoveAt(i);
        }
        SortUnique(uSamples); SortUnique(vSamples);
        // Every trim vertex becomes a grid line in both directions, so a densely trimmed surface (a
        // bent pipe fitting) would make a mesh of the product of the two counts: millions of quads
        // and tens of gigabytes for one section.
        int MaxHermiteGridLines = t_coarseTessellation ? 24 : 200;
        uSamples = ThinSamples(uSamples, uKnots, MaxHermiteGridLines);
        vSamples = ThinSamples(vSamples, vKnots, MaxHermiteGridLines);
        if (uSamples.Count < 2 || vSamples.Count < 2) yield break;

        static Pt3 Hermite(Pt3 p0, Pt3 p1, Pt3 d0, Pt3 d1,
            double t, double parameterSpan)
        {
            double t2 = t * t, t3 = t2 * t;
            double h00 = 2 * t3 - 3 * t2 + 1;
            double h10 = t3 - 2 * t2 + t;
            double h01 = -2 * t3 + 3 * t2;
            double h11 = t3 - t2;
            return new Pt3(
                h00 * p0.X + h10 * parameterSpan * d0.X + h01 * p1.X + h11 * parameterSpan * d1.X,
                h00 * p0.Y + h10 * parameterSpan * d0.Y + h01 * p1.Y + h11 * parameterSpan * d1.Y,
                h00 * p0.Z + h10 * parameterSpan * d0.Z + h01 * p1.Z + h11 * parameterSpan * d1.Z);
        }
        Pt3 Eval(double u, double v)
        {
            int ui = Array.BinarySearch(uKnots, u);
            if (ui < 0) ui = ~ui - 1;
            ui = Math.Clamp(ui, 0, uKnots.Length - 2);
            int vi = Array.BinarySearch(vKnots, v);
            if (vi < 0) vi = ~vi - 1;
            vi = Math.Clamp(vi, 0, vKnots.Length - 2);
            double du = uKnots[ui + 1] - uKnots[ui];
            double dv = vKnots[vi + 1] - vKnots[vi];
            double tu = Math.Abs(du) < 1e-15 ? 0 : (u - uKnots[ui]) / du;
            double tv = Math.Abs(dv) < 1e-15 ? 0 : (v - vKnots[vi]) / dv;
            var n00 = nodes[vi * uKnots.Length + ui];
            var n10 = nodes[vi * uKnots.Length + ui + 1];
            var n01 = nodes[(vi + 1) * uKnots.Length + ui];
            var n11 = nodes[(vi + 1) * uKnots.Length + ui + 1];
            var p0 = Hermite(Pt3.From(n00.Point), Pt3.From(n10.Point), Pt3.From(n00.Du), Pt3.From(n10.Du), tu, du);
            var p1 = Hermite(Pt3.From(n01.Point), Pt3.From(n11.Point), Pt3.From(n01.Du), Pt3.From(n11.Du), tu, du);
            var dv0 = Hermite(Pt3.From(n00.Dv), Pt3.From(n10.Dv), Pt3.From(n00.Duv), Pt3.From(n10.Duv), tu, du);
            var dv1 = Hermite(Pt3.From(n01.Dv), Pt3.From(n11.Dv), Pt3.From(n01.Duv), Pt3.From(n11.Duv), tu, du);
            return Hermite(p0, p1, dv0, dv1, tv, dv);
        }

        static bool ValidPoint(Pt3 point) => IsFinite(point.X) && IsFinite(point.Y) && IsFinite(point.Z);

        // Reuse sampled coordinates across neighboring cells. Each face still owns its vertices.
        var currentRow = new Pt3[vSamples.Count];
        var nextRow = new Pt3[vSamples.Count];
        for (int j = 0; j < vSamples.Count; j++) currentRow[j] = Eval(uSamples[0], vSamples[j]);
        for (int i = 0; i + 1 < uSamples.Count; i++)
        {
            for (int j = 0; j < vSamples.Count; j++) nextRow[j] = Eval(uSamples[i + 1], vSamples[j]);
            for (int j = 0; j + 1 < vSamples.Count; j++)
            {
                var a = currentRow[j];
                var b = nextRow[j];
                var c = nextRow[j + 1];
                var d = currentRow[j + 1];
                if (ValidPoint(a) && ValidPoint(b) && ValidPoint(c) && ValidPoint(d))
                    yield return [a.ToArray(), b.ToArray(), c.ToArray(), d.ToArray()];
            }
            (currentRow, nextRow) = (nextRow, currentRow);
        }
    }

    /// <summary>
    /// Samples as they are when there are at most <paramref name="maxCount"/> of them; otherwise
    /// the first and last, every knot inside and evenly spaced picks of the others up to the limit.
    /// </summary>
    internal static List<double> ThinSamples(List<double> samples, double[] knots, int maxCount)
    {
        if (samples.Count <= maxCount) return samples;
        double first = samples[0], last = samples[^1];
        var kept = new SortedSet<double> { first, last };
        foreach (double knot in knots)
            if (knot > first && knot < last) kept.Add(knot);
        int others = Math.Max(0, maxCount - kept.Count);
        for (int k = 1; k <= others; k++)
            kept.Add(samples[(int)((long)k * (samples.Count - 1) / (others + 1))]);
        return kept.ToList();
    }

    /// <summary>
    /// The sample lists, thinned so that their grid has no more cells than a face may have: every trim vertex is a grid line
    /// in both directions, so a surface of a huge radius or a densely trimmed one would otherwise reach tens of gigabytes. A
    /// list of two samples keeps its cell, and the other takes what the limit leaves it.
    /// </summary>
    private static (List<double> U, List<double> V) LimitGridCells(List<double> uSamples, List<double> vSamples)
    {
        int maxCells = t_coarseTessellation ? 1024 : 20000;
        long cells = (long)(uSamples.Count - 1) * (vSamples.Count - 1);
        if (cells <= maxCells) return (uSamples, vSamples);
        double scale = Math.Sqrt((double)maxCells / cells);
        int uCells = (int)Math.Min(maxCells, Math.Max(1, (uSamples.Count - 1) * scale));
        int vCells = (int)Math.Min(maxCells / uCells, Math.Max(1, (vSamples.Count - 1) * scale));
        return (ThinSamples(uSamples, [], uCells + 1), ThinSamples(vSamples, [], vCells + 1));
    }

    internal static IEnumerable<List<double[]>> TessellateCylinder(RingGraph ringGraph, SurfaceRec s,
        List<(double U1, double V1, double U2, double V2)> edges,
        List<(double U1, double V1, double U2, double V2)> samplingEdges, bool hasAuthoredTrim,
        IReadOnlyList<(double[] First, double[] Second)>? worldBoundary = null, bool emitPolygons = true, bool? clockwise = null,
        Func<List<int>>? storedLoopOfEdges = null)
    {
        if (worldBoundary?.Count != samplingEdges.Count) worldBoundary = null;
        double uMin, uMax, vMin, vMax;
        if (!TryEdgeParameterBounds(edges, out uMin, out vMin, out uMax, out vMax))
        {
            if (s.Env is not { Length: 4 } env || env[2] - env[0] >= 7 || env[3] - env[1] >= 1e5)
                yield break;
            uMin = env[0]; vMin = env[1]; uMax = env[2]; vMax = env[3];
        }
        if (uMin > uMax || vMin > vMax) yield break;
        double du = uMax - uMin, dv = vMax - vMin;
        if (Math.Abs(s.R) < 1e-6 || (du < 1e-6 && dv < 1e-6)) yield break;
        double maxRadius = s.Kind == SurfKind.Cone
            ? Math.Max(Math.Abs(vMin * Math.Sin(s.R)), Math.Abs(vMax * Math.Sin(s.R)))
            : Math.Abs(s.R);
        var uSamples = ParameterSamples(samplingEdges, useU: true, uMin, uMax);
        var vSamples = ParameterSamples(samplingEdges, useU: false, vMin, vMax);
        if (!hasAuthoredTrim)
        {
            uSamples = RefineAngularSamples(uSamples, maxRadius);
            AddAngularCoordinateExtrema(uSamples, uMin, uMax, s.X, s.Y);
        }
        double[] P(double u, double v)
        {
            double radial = s.Kind == SurfKind.Cone ? v * Math.Sin(s.R) : s.R;
            double axial = s.Kind == SurfKind.Cone ? v * Math.Cos(s.R) : v;
            return new[]
            {
                s.O[0] + radial * (Math.Cos(u) * s.X[0] + Math.Sin(u) * s.Y[0]) + axial * s.Z[0],
                s.O[1] + radial * (Math.Cos(u) * s.X[1] + Math.Sin(u) * s.Y[1]) + axial * s.Z[1],
                s.O[2] + radial * (Math.Cos(u) * s.X[2] + Math.Sin(u) * s.Y[2]) + axial * s.Z[2],
            };
        }
        var trimPoint = emitPolygons ? TrimBoundaryEvaluator(samplingEdges, P, worldBoundary) : null;
        var trimmed = TessellateTrimmedGrid(
            ringGraph, edges, uSamples, vSamples, trimPoint, refineV: false, clockwise, storedLoopOfEdges);
        if (trimPoint == null) yield break;
        if (trimmed != null)
        {
            foreach (var polygon in trimmed) yield return polygon;
            yield break;
        }
        (uSamples, vSamples) = LimitGridCells(uSamples, vSamples);
        for (int i = 0; i + 1 < uSamples.Count; i++)
        {
            double ua = uSamples[i], ub = uSamples[i + 1];
            for (int j = 0; j + 1 < vSamples.Count; j++)
            {
                double va = vSamples[j], vb = vSamples[j + 1];
                var quad = new List<double[]> { P(ua, va), P(ub, va), P(ub, vb), P(ua, vb) };
                if (clockwise == true) quad.Reverse(); // the cell above runs counter-clockwise in (u, v)
                bool ok = true;
                foreach (var q in quad) if (!IsFinite(q[0]) || !IsFinite(q[1]) || !IsFinite(q[2])) { ok = false; break; }
                if (ok) yield return quad;
            }
        }
    }

    /// <summary>
    /// Tessellate a surface of revolution: the profile arc (world-space circle segment) revolved
    /// around the axis (surface O, Z). u = revolution angle, v = profile arc parameter (radians).
    /// Pipe elbows are the common case (torus patch).
    /// </summary>
    internal static IEnumerable<List<double[]>> TessellateRevolution(RingGraph ringGraph, SurfaceRec s, ArcRec arc,
        List<(double U1, double V1, double U2, double V2)> edges,
        List<(double U1, double V1, double U2, double V2)> samplingEdges, bool hasAuthoredTrim, bool emitPolygons = true,
        bool? clockwise = null, Func<List<int>>? storedLoopOfEdges = null)
    {
        double uMin, uMax, vMin, vMax;
        if (!TryEdgeParameterBounds(edges, out uMin, out vMin, out uMax, out vMax))
        {
            if (s.Env is not { Length: 4 } env || env[2] - env[0] >= 7 || env[3] - env[1] >= 7)
                yield break;
            uMin = env[0]; vMin = env[1]; uMax = env[2]; vMax = env[3];
        }
        if (uMin > uMax || vMin > vMax) yield break;
        double du = uMax - uMin, dv = vMax - vMin;
        if (du < 1e-9 && dv < 1e-9) yield break;
        // Revit stores the profile in the revolved surface's local xz plane. Its documented
        // parameterization is S(u,v) = O + C1(v)cos(u)X + C1(v)sin(u)Y + C2(v)Z.
        double[] Point(double u, double v)
        {
            double[] profile = arc.Eval(v);
            double radial = profile[0];
            double axial = profile[2];
            return new[]
            {
                s.O[0] + radial * Math.Cos(u) * s.X[0] + radial * Math.Sin(u) * s.Y[0] + axial * s.Z[0],
                s.O[1] + radial * Math.Cos(u) * s.X[1] + radial * Math.Sin(u) * s.Y[1] + axial * s.Z[1],
                s.O[2] + radial * Math.Cos(u) * s.X[2] + radial * Math.Sin(u) * s.Y[2] + axial * s.Z[2],
            };
        }
        List<double> uSamples;
        List<double> vSamples;
        if (arc.NurbControlPoints is { Count: > 0 })
        {
            (uSamples, vSamples) = RevolutionInteriorParameterSamples(
                arc, uMin, uMax, vMin, vMax);
            if (!hasAuthoredTrim)
                AddAngularCoordinateExtrema(uSamples, uMin, uMax, s.X, s.Y);
        }
        else
        {
            uSamples = ParameterSamples(samplingEdges, useU: true, uMin, uMax);
            vSamples = ParameterSamples(samplingEdges, useU: false, vMin, vMax);
            if (!hasAuthoredTrim && arc.HermiteNodes is { Count: > 0 } profileNodes)
            {
                double eps = Math.Max(1e-10, Math.Abs(dv) * 1e-10);
                foreach (var node in profileNodes)
                    if (node.T >= vMin - eps && node.T <= vMax + eps)
                        vSamples.Add(Math.Clamp(node.T, vMin, vMax));
                IntegerSort.Sort(vSamples);
                for (int i = vSamples.Count - 1; i > 0; i--)
                    if (vSamples[i] - vSamples[i - 1] <= eps) vSamples.RemoveAt(i);
            }
            else if (!hasAuthoredTrim && Math.Abs(arc.R) > 1e-12)
            {
                double ry = arc.RY == 0 ? arc.R : arc.RY;
                AddAngularCoordinateExtrema(vSamples, vMin, vMax,
                    arc.X.Select(value => value * arc.R).ToArray(),
                    arc.Y.Select(value => value * ry).ToArray());
            }
            double maxRevolutionRadius = 0;
            foreach (double v in vSamples)
                maxRevolutionRadius = Math.Max(
                    maxRevolutionRadius, Math.Abs(arc.Eval(v)[0]));
            if (!hasAuthoredTrim)
            {
                uSamples = RefineAngularSamples(uSamples, maxRevolutionRadius);
                AddAngularCoordinateExtrema(uSamples, uMin, uMax, s.X, s.Y);
                if (vSamples.Count == 2 && Math.Abs(arc.R) > 1e-12)
                    vSamples = RefineAngularSamples(vSamples,
                        Math.Max(Math.Abs(arc.R), Math.Abs(arc.RY)));
            }
            else uSamples = RefineUncrossedAngles(uSamples, samplingEdges, arc, maxRevolutionRadius);
        }
        var trimPoint = emitPolygons ? TrimBoundaryEvaluator(samplingEdges, Point) : null;
        var trimmed = TessellateTrimmedGrid(
            ringGraph, edges, uSamples, vSamples, trimPoint, refineV: true, clockwise, storedLoopOfEdges);
        if (trimPoint == null) yield break;
        if (trimmed != null)
        {
            foreach (var polygon in trimmed) yield return polygon;
            yield break;
        }
        (uSamples, vSamples) = LimitGridCells(uSamples, vSamples);
        for (int i = 0; i + 1 < uSamples.Count; i++)
        {
            double ua = uSamples[i], ub = uSamples[i + 1];
            for (int j = 0; j + 1 < vSamples.Count; j++)
            {
                double va = vSamples[j], vb = vSamples[j + 1];
                var quad = new List<double[]> { Point(ua, va), Point(ua, vb), Point(ub, vb), Point(ub, va) };
                if (clockwise == false) quad.Reverse(); // the cell above runs clockwise in (u, v)
                bool ok = true;
                foreach (var q in quad) if (!IsFinite(q[0]) || !IsFinite(q[1]) || !IsFinite(q[2])) { ok = false; break; }
                if (ok) yield return quad;
            }
        }
    }

    /// <summary>
    /// The angular samples of a trimmed surface of revolution, with the steps of <see cref="RefineAngularSamples"/> in every
    /// gap that no trim edge off the axis spans. A face closed through the poles has only edges of no length there, so
    /// without this the angles between its meridians would be one flat strip.
    /// </summary>
    internal static List<double> RefineUncrossedAngles(List<double> samples,
        List<(double U1, double V1, double U2, double V2)> edges, ArcRec profile, double radius)
    {
        if (samples.Count < 2) return samples;
        double eps = 2 * Math.Max(1e-10, Math.Abs(samples[^1] - samples[0]) * 1e-10);
        var turning = edges.Where(edge => Math.Abs(edge.U2 - edge.U1) > eps
            && !(Math.Abs(edge.V2 - edge.V1) <= PoleEdgeResolution && IsOnAxis(profile, (edge.V1 + edge.V2) / 2))).ToList();
        var result = new List<double>(samples.Count) { samples[0] };
        for (int i = 0; i + 1 < samples.Count; i++)
        {
            double low = samples[i], high = samples[i + 1];
            if (turning.Any(edge => Math.Min(edge.U1, edge.U2) <= low + eps && Math.Max(edge.U1, edge.U2) >= high - eps))
                result.Add(high);
            else result.AddRange(RefineAngularSamples([low, high], radius).Skip(1));
            if (result.Count > MaxRefinedSamples) return samples;
        }
        return result;
    }

    // The distance in the parameters within which two ends of trim edges are one corner of the loop.
    private const double PoleEdgeResolution = 1e-4;

    /// <summary>True when the profile point at <paramref name="v"/> is on the axis (its radial coordinate is zero).</summary>
    private static bool IsOnAxis(ArcRec profile, double v)
    {
        var point = profile.Eval(v);
        if (point.Any(value => !IsFinite(value))) return false;
        double scale = Math.Max(1, point.Max(Math.Abs));
        return Math.Abs(point[0]) <= scale * 64 * Math.ScaleB(1.0, -52);
    }

    private static List<double> ParameterSamples(
        List<(double U1, double V1, double U2, double V2)> edges,
        bool useU, double min, double max)
    {
        double eps = Math.Max(1e-10, Math.Abs(max - min) * 1e-10);
        // At most two values per edge are added, so the list never grows while it is filled.
        var values = new List<double>(2 + 2 * edges.Count) { min, max };
        foreach (var edge in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(edges))
        {
            double a = useU ? edge.U1 : edge.V1;
            double b = useU ? edge.U2 : edge.V2;
            if (IsFinite(a) && a >= min - eps && a <= max + eps) values.Add(Math.Clamp(a, min, max));
            if (IsFinite(b) && b >= min - eps && b <= max + eps) values.Add(Math.Clamp(b, min, max));
        }
        IntegerSort.Sort(values);
        var result = new List<double>(values.Count);
        foreach (double value in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values))
            if (result.Count == 0 || value - result[^1] > eps)
                result.Add(value);
        return result;
    }

    /// <summary>
    /// Builds an interior parameter grid for a serialized curve. Boundary samples stay in the trim
    /// polygon itself; promoting every boundary coordinate to a full grid line creates an O(n^2)
    /// mesh for dense NURBS trims.
    /// </summary>
    private static List<double> CurveInteriorParameterSamples(
        ArcRec curve, double min, double max)
    {
        if (!IsFinite(min) || !IsFinite(max) || max <= min) return [min, max];
        // The knots and the Hermite parameters are filtered, never repeated: that is the most that can be added.
        var samples = new List<double>(2 + (curve.NurbKnots?.Length ?? 0) + (curve.HermiteNodes?.Count ?? 0)) { min, max };
        if (curve.NurbKnots is { Length: > 0 } knots)
            samples.AddRange(knots.Where(value => value > min && value < max));
        if (curve.HermiteNodes is { Count: > 0 } nodes)
            samples.AddRange(nodes.Select(node => node.T)
                .Where(value => value > min && value < max));
        IntegerSort.Sort(samples);
        double duplicateEpsilon = Math.Max(1e-12, (max - min) * 1e-12);
        for (int index = samples.Count - 1; index > 0; index--)
            if (samples[index] - samples[index - 1] <= duplicateEpsilon)
                samples.RemoveAt(index);

        if (curve.NurbControlPoints is not { Count: > 0 }
            && curve.HermiteNodes is not { Count: > 0 })
        {
            if (Math.Abs(curve.R) > 1e-12)
                return RefineAngularSamples(samples,
                    Math.Max(Math.Abs(curve.R), Math.Abs(curve.RY)));
            return samples;
        }

        double ChordError(double first, double second)
        {
            var start = curve.Eval(first);
            var end = curve.Eval(second);
            double error = 0;
            foreach (double fraction in new[] { 0.25, 0.5, 0.75 })
            {
                var actual = curve.Eval(first + (second - first) * fraction);
                double squared = 0;
                for (int component = 0; component < 3; component++)
                {
                    double chord = start[component]
                        + (end[component] - start[component]) * fraction;
                    double delta = actual[component] - chord;
                    squared += delta * delta;
                }
                error = Math.Max(error, Math.Sqrt(squared));
            }
            return error;
        }

        var source = samples.ToArray();
        var refined = new List<double> { source[0] };
        void Append(double first, double second)
        {
            double middle = (first + second) / 2;
            if (middle == first || middle == second
                || ChordError(first, second) <= ChordTolerance)
            {
                refined.Add(second);
                return;
            }
            Append(first, middle);
            Append(middle, second);
        }
        for (int index = 0; index + 1 < source.Length; index++)
            Append(source[index], source[index + 1]);
        return refined;
    }

    private static (List<double> U, List<double> V) RevolutionInteriorParameterSamples(
        ArcRec profile, double uMin, double uMax, double vMin, double vMax)
    {
        var vSamples = CurveInteriorParameterSamples(profile, vMin, vMax);
        double radius = vSamples.Select(value => Math.Abs(profile.Eval(value)[0]))
            .Where(IsFinite).DefaultIfEmpty(0).Max();
        var uSamples = RefineAngularSamples([uMin, uMax], radius);
        return (uSamples, vSamples);
    }

    /// <summary>
    /// Convert the angular coordinate of a periodic surface to one continuous parameter interval.
    /// </summary>
    internal static List<(double U1, double V1, double U2, double V2)> NormalizePeriodicEdges(
        List<(double U1, double V1, double U2, double V2)> edges, double period)
    {
        if (edges.Count == 0 || !IsFinite(period) || period <= 0) return edges;
        static bool FiniteEdge((double U1, double V1, double U2, double V2) edge) =>
            IsFinite(edge.U1) && IsFinite(edge.V1) && IsFinite(edge.U2) && IsFinite(edge.V2);
        if (edges.Exists(static edge => !FiniteEdge(edge)))
        {
            edges = edges.Where(FiniteEdge).ToList();
            if (edges.Count == 0) return edges;
        }

        const double keyResolution = 1e-9;
        static long Key(double value) => (long)Math.Round(value / keyResolution);
        // A closed trim loop has one node per edge; a loop of another shape only grows the tables, as before.
        var nodeByKey = new FastMap<LatticeKey, int>(edges.Count);
        var raw = new List<(double U, double V)>(edges.Count);
        int Node(double u, double v)
        {
            double angle = u * (2 * Math.PI / period);
            ref int index = ref nodeByKey.GetValueRefOrAddDefault(new(Key(Math.Cos(angle)), Key(Math.Sin(angle)), Key(v)), out bool exists);
            if (exists) return index;
            index = raw.Count;
            raw.Add((u, v));
            return index;
        }

        var graphEdges = new (int A, int B)[edges.Count];
        for (int i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            graphEdges[i] = (Node(e.U1, e.V1), Node(e.U2, e.V2));
        }

        // Accumulate the end of each adjacency list, then fill backward so that BFS
        // sees both endpoints' neighbors in the original edge insertion order.
        var offsets = new int[raw.Count + 1];
        foreach (var edge in graphEdges)
        {
            offsets[edge.A]++;
            offsets[edge.B]++;
        }
        for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
        var neighbors = new int[offsets[^1]];
        for (int i = graphEdges.Length - 1; i >= 0; i--)
        {
            var edge = graphEdges[i];
            neighbors[--offsets[edge.B]] = edge.A;
            neighbors[--offsets[edge.A]] = edge.B;
        }
        var unwrapped = new double[raw.Count];
        Array.Fill(unwrapped, double.NaN);
        var queue = new Queue<int>();
        for (int seed = 0; seed < raw.Count; seed++)
        {
            if (!double.IsNaN(unwrapped[seed])) continue;
            unwrapped[seed] = raw[seed].U;
            queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                for (int i = offsets[current]; i < offsets[current + 1]; i++)
                {
                    int other = neighbors[i];
                    if (!double.IsNaN(unwrapped[other])) continue;
                    double delta = raw[other].U - raw[current].U;
                    delta -= Math.Round(delta / period) * period;
                    unwrapped[other] = unwrapped[current] + delta;
                    queue.Enqueue(other);
                }
            }
        }

        var result = new List<(double U1, double V1, double U2, double V2)>(edges.Count);
        for (int edgeIndex = 0; edgeIndex < graphEdges.Length; edgeIndex++)
        {
            var edge = graphEdges[edgeIndex];
            result.Add((unwrapped[edge.A], raw[edge.A].V,
                unwrapped[edge.B], raw[edge.B].V));
        }
        return result;
    }

    /// <summary>
    /// Close a trim loop at a surface-of-revolution pole. At a profile parameter whose radial
    /// coordinate is zero, every angular parameter maps to the same 3D point and RVT omits the
    /// degenerate boundary edge.
    /// </summary>
    internal static List<(double U1, double V1, double U2, double V2)> CloseRevolutionPoleEdges(
        List<(double U1, double V1, double U2, double V2)> edges, ArcRec profile)
    {
        if (edges.Count < 2) return edges;
        static (long U, long V) Key(double u, double v) =>
            ((long)Math.Round(u / PoleEdgeResolution), (long)Math.Round(v / PoleEdgeResolution));

        // Two ends per edge, and one node per end of a closed loop: the table is not regrown while it is filled.
        var nodes = new Dictionary<(long U, long V), (int Degree, double U, double V)>(edges.Count);
        void Add(double u, double v)
        {
            var key = Key(u, v);
            if (nodes.TryGetValue(key, out var node))
                nodes[key] = (node.Degree + 1, node.U, node.V);
            else
                nodes[key] = (1, u, v);
        }
        foreach (var edge in edges)
        {
            Add(edge.U1, edge.V1);
            Add(edge.U2, edge.V2);
        }

        var additions = new List<(double U1, double V1, double U2, double V2)>();
        foreach (var group in nodes.Values.Where(node => node.Degree % 2 != 0)
            .GroupBy(node => (long)Math.Round(node.V / PoleEdgeResolution)))
        {
            var ends = group.OrderBy(node => node.U).ToList();
            if (ends.Count != 2) continue;
            if (!IsOnAxis(profile, (ends[0].V + ends[1].V) / 2)) continue;
            additions.Add((ends[0].U, ends[0].V, ends[1].U, ends[1].V));
        }
        if (additions.Count == 0) return edges;
        var result = new List<(double U1, double V1, double U2, double V2)>(edges.Count + additions.Count);
        result.AddRange(edges);
        result.AddRange(additions);
        return result;
    }

    private static bool TryEdgeParameterBounds(
        List<(double U1, double V1, double U2, double V2)> edges,
        out double uMin, out double vMin, out double uMax, out double vMax)
    {
        uMin = vMin = double.MaxValue;
        uMax = vMax = double.MinValue;
        foreach (var edge in edges)
        {
            for (int endpoint = 0; endpoint < 2; endpoint++)
            {
                var (u, v) = endpoint == 0 ? (edge.U1, edge.V1) : (edge.U2, edge.V2);
                if (!IsFinite(u) || !IsFinite(v)) continue;
                uMin = Math.Min(uMin, u); uMax = Math.Max(uMax, u);
                vMin = Math.Min(vMin, v); vMax = Math.Max(vMax, v);
            }
        }
        return uMin <= uMax && vMin <= vMax;
    }

    /// <summary>The largest absolute value of six numbers as <c>Select(Math.Abs).Max()</c> gives it: NaN counts as the smallest value, so it is the
    /// result only when all six are NaN (then the last one).</summary>
    internal static double MaxAbsIgnoringNaN(double a, double b, double c, double d, double e, double f)
    {
        Span<double> values = [Math.Abs(a), Math.Abs(b), Math.Abs(c), Math.Abs(d), Math.Abs(e), Math.Abs(f)];
        int index = 0;
        double value = values[0];
        while (double.IsNaN(value))
        {
            if (++index == values.Length) return value;
            value = values[index];
        }
        for (index++; index < values.Length; index++)
            if (values[index] > value) value = values[index];
        return value;
    }

    private readonly record struct TrimChordProjection(
        (double U1, double V1, double U2, double V2) Authored,
        double Du, double Dv, double LengthSquared,
        double MinU, double MaxU, double MinV, double MaxV);

    internal static Func<double, double, double[]> TrimBoundaryEvaluator(
        IReadOnlyList<(double U1, double V1, double U2, double V2)> authoredEdges,
        Func<double, double, double[]> evaluate,
        IReadOnlyList<(double[] First, double[] Second)>? worldBoundary = null)
    {
        // The chord test runs for every vertex of every cell: it reads the edges from an array, not through the interface.
        var edges = authoredEdges as (double U1, double V1, double U2, double V2)[] ?? [.. authoredEdges];
        double edgeScale = 1.0;
        var projections = new TrimChordProjection[edges.Length];
        for (int index = 0; index < projections.Length; index++)
        {
            var edge = edges[index];
            edgeScale = Math.Max(edgeScale, MaxAbsIgnoringNaN(edge.U1, edge.V1, edge.U2, edge.V2, 0, 0));
            double du = edge.U2 - edge.U1, dv = edge.V2 - edge.V1;
            // Bound the rounded projection endpoints using the same arithmetic as the exact test.
            double endU = edge.U1 + du, endV = edge.V1 + dv;
            projections[index] = new(edge, du, dv, du * du + dv * dv,
                Math.Min(edge.U1, endU), Math.Max(edge.U1, endU),
                Math.Min(edge.V1, endV), Math.Max(edge.V1, endV));
        }
        // The two ends of a trim edge are the same two points for every vertex that lies on the edge, and a strip of a pipe
        // has every corner of every cell on one: each end is evaluated when it is first asked for, and only read after.
        var ends = worldBoundary == null ? new (double[]? First, double[]? Second)[edges.Length] : null;
        return (u, v) => EvaluateTrimBoundaryChord(u, v, projections, evaluate, worldBoundary, edgeScale, ends);
    }

    private static double[] EvaluateTrimBoundaryChord(double u, double v,
        TrimChordProjection[] projections,
        Func<double, double, double[]> evaluate, IReadOnlyList<(double[] First, double[] Second)>? worldBoundary,
        double edgeScale, (double[]? First, double[]? Second)[]? ends)
    {
        const double toleranceFactor = 128 * 2.2204460492503131e-16;
        double scale = Math.Max(edgeScale, Math.Max(Math.Abs(u), Math.Abs(v)));
        bool useBounds = IsFinite(scale);
        double maxTolerance = toleranceFactor * scale;
        double maxDistanceSquared = maxTolerance * maxTolerance;
        int bestEdge = -1;
        double bestDistanceSquared = double.PositiveInfinity;
        for (int edgeIndex = 0; edgeIndex < projections.Length; edgeIndex++)
        {
            ref readonly var projection = ref projections[edgeIndex];
            if (useBounds && (Outside(u, projection.MinU, projection.MaxU, maxDistanceSquared)
                || Outside(v, projection.MinV, projection.MaxV, maxDistanceSquared)))
                continue;
            double lengthSquared = projection.LengthSquared;
            if (lengthSquared == 0 || !IsFinite(lengthSquared)) continue;
            var edge = projection.Authored;
            double du = projection.Du, dv = projection.Dv;
            double fraction = ((u - edge.U1) * du + (v - edge.V1) * dv)
                / lengthSquared;
            double parameterScale = Math.Max(1,
                MaxAbsIgnoringNaN(u, v, edge.U1, edge.V1, edge.U2, edge.V2));
            double parameterTolerance = toleranceFactor * parameterScale;
            if (fraction < -parameterTolerance || fraction > 1 + parameterTolerance)
                continue;
            fraction = Math.Clamp(fraction, 0, 1);
            double projectedU = edge.U1 + du * fraction;
            double projectedV = edge.V1 + dv * fraction;
            double deltaU = u - projectedU, deltaV = v - projectedV;
            double distanceSquared = deltaU * deltaU + deltaV * deltaV;
            if (distanceSquared > parameterTolerance * parameterTolerance
                || distanceSquared >= bestDistanceSquared)
                continue;
            bestEdge = edgeIndex;
            bestDistanceSquared = distanceSquared;
        }
        if (bestEdge < 0) return evaluate(u, v);
        ref readonly var winner = ref projections[bestEdge];
        var boundary = winner.Authored;
        double boundaryDu = winner.Du, boundaryDv = winner.Dv;
        // Orthogonal projection mixes both rounded coordinates; two adjacent clipping cells can
        // then produce fractions separated by one floating-point bit for the same topological
        // point.
        double bestFraction = Math.Abs(boundaryDu) >= Math.Abs(boundaryDv)
            ? (u - boundary.U1) / boundaryDu
            : (v - boundary.V1) / boundaryDv;
        bestFraction = Math.Clamp(bestFraction, 0, 1);
        double[] first, second;
        if (ends == null) (first, second) = worldBoundary![bestEdge];
        else
        {
            first = ends[bestEdge].First ??= evaluate(boundary.U1, boundary.V1);
            second = ends[bestEdge].Second ??= evaluate(boundary.U2, boundary.V2);
        }
        return
        [
            first[0] + (second[0] - first[0]) * bestFraction,
            first[1] + (second[1] - first[1]) * bestFraction,
            first[2] + (second[2] - first[2]) * bestFraction,
        ];

        static bool Outside(double point, double low, double high, double limitSquared)
        {
            double distance = Math.Max(low - point, point - high);
            return distance > 0 && distance * distance > limitSquared;
        }
    }


    /// <summary>Triangulates one exact UV outer loop with zero or more inner loops. Null when the loops do not triangulate, or
    /// when the triangulation would spend more than <paramref name="budget"/>, by default one near-linear in the vertices.</summary>
    internal static List<List<double[]>>? TriangulateTrimRings(
        IReadOnlyList<List<double[]>> sourceRings, TrimWorkBudget? budget = null)
    {
        if (sourceRings.Count == 0) return null;
        return CutTrimRegions([sourceRings], budget ?? TrimWorkBudget.ForVertices(sourceRings.Sum(ring => ring.Count)));
    }

    // The regions of one face. When one of them does not cut as it is read, all are cut again with their points on a lattice:
    // two reads of one face (a loaded family's and its instance's) differ by rounding noise, which must not choose the
    // triangles of any of them.
    private static List<List<double[]>>? CutTrimRegions(
        IReadOnlyList<IReadOnlyList<List<double[]>>> regions, TrimWorkBudget budget)
    {
        try
        {
            if (CutEach(regions, region => TriangulateTrimRingsWithin(region, budget)) is { } asRead) return asRead;
            // The lattice only chooses the triangles: their corners are the points as read.
            var read = new Dictionary<(double, double), double[]>();
            foreach (var point in regions.SelectMany(region => region).SelectMany(ring => ring))
                read.TryAdd((Step(point[0]), Step(point[1])), point);
            return CutEach(regions.Select(OnLattice).ToList(), region =>
                    TriangulateTrimRingsWithin(region, Fresh(region), recover: true)
                    // An ear whose edge carries a far vertex of the loop pinches the rest into no polygon.
                    ?? TriangulateTrimRingsWithin(region, Fresh(region), recover: true, vertexOnEdgeBlocks: true))
                ?.Select(triangle => triangle.Select(point => (double[])read[(point[0], point[1])].Clone()).ToList())
                .ToList();
        }
        catch (TrimWorkExceeded)
        {
            return null;
        }

        static List<List<double[]>>? CutEach(IReadOnlyList<IReadOnlyList<List<double[]>>> loops,
            Func<IReadOnlyList<List<double[]>>, List<List<double[]>>?> cut)
        {
            var result = new List<List<double[]>>();
            foreach (var region in loops)
            {
                if (cut(region) is not { } triangles) return null;
                result.AddRange(triangles);
            }
            return result;
        }
        static TrimWorkBudget Fresh(IReadOnlyList<List<double[]>> region) =>
            TrimWorkBudget.ForVertices(region.Sum(ring => ring.Count));
        static IReadOnlyList<List<double[]>> OnLattice(IReadOnlyList<List<double[]>> region) => region
            .Select(ring => ring.Select(point => new[] { Step(point[0]), Step(point[1]) }).ToList()).ToList();
        static double Step(double value) => Math.Round(value * (1 << 30)) / (1 << 30);
    }

    // With recover, slivers that the double arithmetic refuses are cut off, and what is left on one line ends the loop.
    private static List<List<double[]>>? TriangulateTrimRingsWithin(
        IReadOnlyList<List<double[]>> sourceRings, TrimWorkBudget budget, bool recover = false, bool vertexOnEdgeBlocks = false)
    {
        static bool Same(double[] first, double[] second) =>
            first[0] == second[0] && first[1] == second[1];
        decimal Orientation(double[] first, double[] second, double[] point)
        {
            budget.Spend();
            decimal firstU = ExactDecimal.From(first[0]), firstV = ExactDecimal.From(first[1]);
            return (ExactDecimal.From(second[0]) - firstU) * (ExactDecimal.From(point[1]) - firstV)
                - (ExactDecimal.From(second[1]) - firstV) * (ExactDecimal.From(point[0]) - firstU);
        }
        static decimal SignedArea(IReadOnlyList<double[]> ring)
        {
            decimal twiceArea = 0;
            for (int index = 0; index < ring.Count; index++)
            {
                var first = ring[index];
                var second = ring[(index + 1) % ring.Count];
                twiceArea += ExactDecimal.From(first[0]) * ExactDecimal.From(second[1])
                    - ExactDecimal.From(second[0]) * ExactDecimal.From(first[1]);
            }
            return twiceArea / 2;
        }
        static List<double[]> Clean(IEnumerable<double[]> source)
        {
            var clean = new List<double[]>();
            foreach (var point in source)
                if (point.Length >= 2 && double.IsFinite(point[0])
                    && double.IsFinite(point[1])
                    && (clean.Count == 0 || !Same(clean[^1], point)))
                    clean.Add([point[0], point[1]]);
            if (clean.Count > 1 && Same(clean[0], clean[^1])) clean.RemoveAt(clean.Count - 1);
            return clean;
        }
        List<double[]> SimplifyCollinear(IReadOnlyList<double[]> source)
        {
            // The input coordinates are owned by Clean and stay read-only until the output is copied.
            var clean = new List<double[]>(source);
            // Removing a vertex changes the neighbours of only the two beside it, so the scan for the next removable vertex
            // resumes at the one before (at the start after the last, the start's predecessor): the first removable vertex,
            // as a rescan from the start finds it, without the quadratic rescans.
            int index = 0;
            while (index < clean.Count && clean.Count > 3)
            {
                var previous = clean[(index - 1 + clean.Count) % clean.Count];
                var current = clean[index];
                var next = clean[(index + 1) % clean.Count];
                if (Orientation(previous, current, next) != 0
                    || ExactDecimal.From(current[0]) < Math.Min(ExactDecimal.From(previous[0]), ExactDecimal.From(next[0]))
                    || ExactDecimal.From(current[0]) > Math.Max(ExactDecimal.From(previous[0]), ExactDecimal.From(next[0]))
                    || ExactDecimal.From(current[1]) < Math.Min(ExactDecimal.From(previous[1]), ExactDecimal.From(next[1]))
                    || ExactDecimal.From(current[1]) > Math.Max(ExactDecimal.From(previous[1]), ExactDecimal.From(next[1])))
                {
                    index++;
                    continue;
                }
                bool last = index == clean.Count - 1;
                clean.RemoveAt(index);
                index = last ? 0 : Math.Max(0, index - 1);
            }
            return clean;
        }
        bool OnSegment(double[] point, double[] first, double[] second) =>
            Orientation(first, second, point) == 0
            && ExactDecimal.From(point[0]) >= Math.Min(ExactDecimal.From(first[0]), ExactDecimal.From(second[0]))
            && ExactDecimal.From(point[0]) <= Math.Max(ExactDecimal.From(first[0]), ExactDecimal.From(second[0]))
            && ExactDecimal.From(point[1]) >= Math.Min(ExactDecimal.From(first[1]), ExactDecimal.From(second[1]))
            && ExactDecimal.From(point[1]) <= Math.Max(ExactDecimal.From(first[1]), ExactDecimal.From(second[1]));
        bool Intersects(double[] firstA, double[] secondA,
            double[] firstB, double[] secondB)
        {
            decimal ab1 = Orientation(firstA, secondA, firstB);
            decimal ab2 = Orientation(firstA, secondA, secondB);
            decimal ba1 = Orientation(firstB, secondB, firstA);
            decimal ba2 = Orientation(firstB, secondB, secondA);
            if (ab1 == 0 && OnSegment(firstB, firstA, secondA)) return true;
            if (ab2 == 0 && OnSegment(secondB, firstA, secondA)) return true;
            if (ba1 == 0 && OnSegment(firstA, firstB, secondB)) return true;
            if (ba2 == 0 && OnSegment(secondA, firstB, secondB)) return true;
            return (ab1 < 0) != (ab2 < 0) && (ba1 < 0) != (ba2 < 0);
        }

        var ringData = sourceRings.Select(Clean).Select(original =>
            {
                var simplified = SimplifyCollinear(original);
                return (Original: original, Simplified: simplified,
                    Area: simplified.Count >= 3 ? SignedArea(simplified) : 0);
            })
            .Where(ring => ring.Area != 0)
            .OrderByDescending(ring => decimal.Abs(ring.Area)).ToList();
        // on the lattice a loop can be left without area: it has no triangles, and the other loops still have theirs
        if (ringData.Count == 0) return recover ? [] : null;
        var outerData = ringData[0];
        var outer = outerData.Simplified;
        if (outerData.Area < 0)
        {
            outer.Reverse();
            outerData.Original.Reverse();
        }
        var outerBands = new TrimEdgeBands([outer], budget, Orientation, OnSegment);
        var holeData = ringData.Skip(1)
            .Where(hole => outerBands.RingsStrictlyContaining(hole.Simplified[0]).Count > 0).ToList();
        foreach (var hole in holeData)
            if (hole.Area > 0)
            {
                hole.Simplified.Reverse();
                hole.Original.Reverse();
            }
        var holes = holeData.Select(hole => hole.Simplified).ToList();

        var allBoundaryRings = new[] { outer }.Concat(holes).ToList();
        // Inside the outer ring (0) and inside no hole.
        var regionBands = new TrimEdgeBands(allBoundaryRings, budget, Orientation, OnSegment);
        bool InsideRegion(double[] point) =>
            regionBands.RingsStrictlyContaining(point) is [0];
        var bridges = new List<(double[] First, double[] Second)>();
        var polygon = new List<double[]>(outer);
        foreach (var hole in holes.OrderByDescending(ring => ring.Max(point => point[0]))
            .ThenBy(ring => ring.Min(point => point[1])))
        {
            int holeIndex = Enumerable.Range(0, hole.Count)
                .OrderByDescending(index => hole[index][0])
                .ThenBy(index => hole[index][1]).First();
            var holePoint = hole[holeIndex];
            // The nearest candidate that passes, on equal distances the first in the polygon: tried nearest first, the first
            // that passes is that one, and most holes need one or two tries instead of a test of every candidate.
            budget.Spend(polygon.Count);
            var candidates = new PriorityQueue<int, (double Distance, int Index)>(
                Enumerable.Range(0, polygon.Count)
                    .Where(candidateIndex => !Same(polygon[candidateIndex], holePoint))
                    .Select(candidateIndex =>
                    {
                        double dx = polygon[candidateIndex][0] - holePoint[0];
                        double dy = polygon[candidateIndex][1] - holePoint[1];
                        return (candidateIndex, (dx * dx + dy * dy, candidateIndex));
                    })
                    .Where(candidate => candidate.Item2.Item1 < double.PositiveInfinity));
            int outerIndex = -1;
            while (candidates.TryDequeue(out int candidateIndex, out _))
            {
                budget.Spend();
                var candidate = polygon[candidateIndex];
                // Only an edge that meets the vertical range of the bridge can cross it.
                bool blocked = regionBands.AnyEdge(Math.Min(holePoint[1], candidate[1]), Math.Max(holePoint[1], candidate[1]),
                    (ringIndex, edgeIndex) =>
                    {
                        var ring = allBoundaryRings[ringIndex];
                        var first = ring[edgeIndex];
                        var second = ring[(edgeIndex + 1) % ring.Count];
                        return !(Same(first, holePoint) || Same(second, holePoint)
                                || Same(first, candidate) || Same(second, candidate))
                            && Intersects(holePoint, candidate, first, second);
                    });
                if (blocked || bridges.Any(bridge => Intersects(
                        holePoint, candidate, bridge.First, bridge.Second)))
                    continue;
                var midpoint = new[] { (holePoint[0] + candidate[0]) / 2,
                    (holePoint[1] + candidate[1]) / 2 };
                if (!InsideRegion(midpoint)) continue;
                outerIndex = candidateIndex;
                break;
            }
            if (outerIndex < 0) return null;
            var outerPoint = polygon[outerIndex];
            var insertion = new List<double[]> { holePoint };
            for (int offset = 1; offset < hole.Count; offset++)
                insertion.Add(hole[(holeIndex + offset) % hole.Count]);
            insertion.Add(holePoint);
            insertion.Add(outerPoint);
            polygon.InsertRange(outerIndex + 1, insertion);
            bridges.Add((holePoint, outerPoint));
        }

        // Ear clipping takes on each pass the first ear of the ring from its start, the lowest polygon index that remains.
        // Whether a vertex is an ear changes only when a neighbour goes, or the point that blocked its triangle goes, so only
        // those vertices are tested again, in polygon order, ahead of the vertices not tested yet: the same ears in the same
        // order as a scan of the whole ring on each pass. A grid of the remaining points finds those in a triangle.
        var triangles = new List<List<double[]>>();
        int count = polygon.Count;
        var nextOf = new int[count];
        var previousOf = new int[count];
        for (int index = 0; index < count; index++)
        {
            nextOf[index] = (index + 1) % count;
            previousOf[index] = (index - 1 + count) % count;
        }
        int start = 0;
        var remaining = new TrimPointTree(polygon, budget);
        var gone = new bool[count];
        var tests = new int[count];
        var waiting = new List<(int Vertex, int Test)>?[count];
        var retest = new PriorityQueue<int, int>();
        var queued = new bool[count];
        int untested = 0;
        void Retest(int vertex)
        {
            if (vertex >= untested || queued[vertex]) return;
            queued[vertex] = true;
            retest.Enqueue(vertex, vertex);
        }
        int NextCandidate()
        {
            while (retest.TryPeek(out int vertex, out _) && gone[vertex])
            {
                retest.Dequeue();
                queued[vertex] = false;
            }
            bool hasRetest = retest.TryPeek(out int lowest, out _);
            if (untested < polygon.Count && (!hasRetest || untested < lowest))
            {
                int vertex = untested;
                untested = nextOf[vertex] > vertex ? nextOf[vertex] : polygon.Count;
                return vertex;
            }
            if (!hasRetest) return -1;
            retest.Dequeue();
            queued[lowest] = false;
            return lowest;
        }
        // The centroid times three against the boundary times three, in decimal: exact where (a + b + c) / 3 in double rounds
        // out of a sliver.
        bool CentroidInsideExactly(double[] a, double[] b, double[] c)
        {
            decimal x = ExactDecimal.From(a[0]) + ExactDecimal.From(b[0]) + ExactDecimal.From(c[0]), y = ExactDecimal.From(a[1]) + ExactDecimal.From(b[1]) + ExactDecimal.From(c[1]);
            bool inside = false;
            foreach (var ring in allBoundaryRings)
                for (int index = 0; index < ring.Count; index++)
                {
                    budget.Spend();
                    double[] from = ring[index], to = ring[(index + 1) % ring.Count];
                    decimal x1 = 3 * ExactDecimal.From(from[0]), y1 = 3 * ExactDecimal.From(from[1]), x2 = 3 * ExactDecimal.From(to[0]), y2 = 3 * ExactDecimal.From(to[1]);
                    decimal side = (x2 - x1) * (y - y1) - (y2 - y1) * (x - x1);
                    if (side == 0 && x >= Math.Min(x1, x2) && x <= Math.Max(x1, x2) && y >= Math.Min(y1, y2) && y <= Math.Max(y1, y2))
                        return false;
                    if (y1 > y != y2 > y && side > 0 == y2 > y1) inside = !inside;
                }
            return inside;
        }
        bool IsEar(int index, bool exact = false)
        {
            if (!exact) tests[index]++;
            int previousIndex = previousOf[index], nextIndex = nextOf[index];
            var previous = polygon[previousIndex];
            var current = polygon[index];
            var next = polygon[nextIndex];
            if (Orientation(previous, current, next) <= 0) return false;
            bool Within(double[] first, double[] second, double[] point) =>
                Orientation(first, second, point) is var side && (side > 0 || vertexOnEdgeBlocks && side == 0);
            int blocker = remaining.FirstInTriangle(previous, current, next,
                pointIndex => pointIndex != index && pointIndex != previousIndex && pointIndex != nextIndex
                    && !(vertexOnEdgeBlocks && (Same(polygon[pointIndex], previous) || Same(polygon[pointIndex], current)
                        || Same(polygon[pointIndex], next)))
                    && Within(previous, current, polygon[pointIndex])
                    && Within(current, next, polygon[pointIndex])
                    && Within(next, previous, polygon[pointIndex]));
            if (blocker >= 0)
            {
                if (!exact) (waiting[blocker] ??= new List<(int, int)>()).Add((index, tests[index]));
                return false;
            }
            if (exact) return CentroidInsideExactly(previous, current, next);
            var centroid = new[] { (previous[0] + current[0] + next[0]) / 3,
                (previous[1] + current[1] + next[1]) / 3 };
            return InsideRegion(centroid);
        }
        // What is left on one line has no area: the loop is cut up, and there is no triangle to make of it.
        bool NothingLeft()
        {
            for (int vertex = start, step = 0; step < count; vertex = nextOf[vertex], step++)
                if (Orientation(polygon[previousOf[vertex]], polygon[vertex], polygon[nextOf[vertex]]) != 0) return false;
            return true;
        }
        // Each iteration removes one vertex, stops or returns; the trim budget limits the search for ears.
        while (count > 3)
        {
            int ear;
            while ((ear = NextCandidate()) >= 0 && !IsEar(ear)) { }
            // A straight side of a loop read with rounding noise leaves only slivers, which the test in double arithmetic refuses.
            for (int vertex = start, step = 0; recover && ear < 0 && step < count; vertex = nextOf[vertex], step++)
                if (IsEar(vertex, exact: true)) ear = vertex;
            if (recover && ear < 0 && NothingLeft()) break;
            if (ear < 0) return null;
            int previousIndex = previousOf[ear], nextIndex = nextOf[ear];
            triangles.Add([polygon[previousIndex], polygon[ear], polygon[nextIndex]]);
            remaining.Remove(ear);
            gone[ear] = true;
            nextOf[previousIndex] = nextIndex;
            previousOf[nextIndex] = previousIndex;
            if (ear == start) start = nextIndex;
            count--;
            Retest(previousIndex);
            Retest(nextIndex);
            if (waiting[ear] is { } blocked)
                foreach (var (vertex, test) in blocked)
                    if (!gone[vertex] && tests[vertex] == test) Retest(vertex);
        }
        if (!(recover && NothingLeft()))
        {
            if (count != 3 || Orientation(polygon[start], polygon[nextOf[start]], polygon[nextOf[nextOf[start]]]) <= 0)
                return null;
            triangles.Add([polygon[start], polygon[nextOf[start]], polygon[nextOf[nextOf[start]]]]);
        }

        // Ear clipping operates on the topologically equivalent ring with intermediate collinear UV
        // samples removed. A grid of the original samples finds those on each edge.
        var boundaryChains = new Dictionary<(double, double, double, double), List<double[]>>();
        foreach (var ring in new[] { outerData }.Concat(holeData))
        {
            var samples = new TrimPointTree(ring.Original, budget);
            for (int index = 0; index < ring.Simplified.Count; index++)
            {
                var first = ring.Simplified[index];
                var second = ring.Simplified[(index + 1) % ring.Simplified.Count];
                var onEdge = new List<int>();
                samples.FirstInTriangle(first, second, second,
                    sample =>
                    {
                        if (OnSegment(ring.Original[sample], first, second)) onEdge.Add(sample);
                        return false;
                    });
                IntegerSort.Sort(onEdge);
                var chain = onEdge.Select(sample => ring.Original[sample])
                    .OrderBy(point => (point[0] - first[0]) * (point[0] - first[0])
                        + (point[1] - first[1]) * (point[1] - first[1]))
                    .ToList();
                if (chain.Count < 2) continue;
                boundaryChains[(first[0], first[1], second[0], second[1])] = chain;
                boundaryChains[(second[0], second[1], first[0], first[1])] =
                    chain.AsEnumerable().Reverse().ToList();
            }
        }
        var restored = new List<List<double[]>>(triangles.Count);
        foreach (var triangle in triangles)
        {
            var polygonWithSamples = new List<double[]>();
            for (int index = 0; index < triangle.Count; index++)
            {
                var first = triangle[index];
                var second = triangle[(index + 1) % triangle.Count];
                polygonWithSamples.Add((double[])first.Clone());
                if (!boundaryChains.TryGetValue(
                        (first[0], first[1], second[0], second[1]), out var chain))
                    continue;
                for (int sample = 1; sample + 1 < chain.Count; sample++)
                    polygonWithSamples.Add((double[])chain[sample].Clone());
            }
            restored.Add(polygonWithSamples);
        }
        return restored;
    }

    /// <summary>
    /// Partitions a Face's exact UV loops into independent trim regions before triangulation. Null when a region does not
    /// triangulate, or when the triangulation of the regions would spend more than a budget near-linear in the vertices.
    /// </summary>
    internal static List<List<double[]>>? TriangulateTrimRegions(IReadOnlyList<List<double[]>> sourceRings) =>
        TriangulateTrimRegions(sourceRings, out _);

    /// <summary>
    /// Partitions a Face's exact UV loops into independent trim regions before triangulation. Null when a region does not
    /// triangulate, or when the triangulation ran out of <paramref name="budget"/> (by default one near-linear in the vertices),
    /// which <paramref name="outOfBudget"/> tells apart.
    /// </summary>
    internal static List<List<double[]>>? TriangulateTrimRegions(
        IReadOnlyList<List<double[]>> sourceRings, out bool outOfBudget, TrimWorkBudget? budget = null)
    {
        outOfBudget = false;
        static bool Same(double[] first, double[] second) =>
            first[0] == second[0] && first[1] == second[1];
        static decimal SignedArea(IReadOnlyList<double[]> ring)
        {
            decimal twiceArea = 0;
            for (int index = 0; index < ring.Count; index++)
            {
                var first = ring[index];
                var second = ring[(index + 1) % ring.Count];
                twiceArea += ExactDecimal.From(first[0]) * ExactDecimal.From(second[1])
                    - ExactDecimal.From(second[0]) * ExactDecimal.From(first[1]);
            }
            return twiceArea / 2;
        }

        var rings = sourceRings.Select(source =>
            {
                var clean = new List<double[]>();
                foreach (var point in source)
                    if (point.Length >= 2 && double.IsFinite(point[0])
                        && double.IsFinite(point[1])
                        && (clean.Count == 0 || !Same(clean[^1], point)))
                        clean.Add([point[0], point[1]]);
                if (clean.Count > 1 && Same(clean[0], clean[^1]))
                    clean.RemoveAt(clean.Count - 1);
                return clean;
            })
            .Where(ring => ring.Count >= 3 && SignedArea(ring) != 0)
            .ToList();
        if (rings.Count == 0) return null;

        budget ??= TrimWorkBudget.ForVertices(rings.Sum(ring => ring.Count));
        decimal Orientation(double[] first, double[] second, double[] point)
        {
            budget.Spend();
            return (ExactDecimal.From(second[0]) - ExactDecimal.From(first[0]))
                    * (ExactDecimal.From(point[1]) - ExactDecimal.From(first[1]))
                - (ExactDecimal.From(second[1]) - ExactDecimal.From(first[1]))
                    * (ExactDecimal.From(point[0]) - ExactDecimal.From(first[0]));
        }
        bool OnSegment(double[] point, double[] first, double[] second) =>
            Orientation(first, second, point) == 0
            && ExactDecimal.From(point[0]) >= Math.Min(ExactDecimal.From(first[0]), ExactDecimal.From(second[0]))
            && ExactDecimal.From(point[0]) <= Math.Max(ExactDecimal.From(first[0]), ExactDecimal.From(second[0]))
            && ExactDecimal.From(point[1]) >= Math.Min(ExactDecimal.From(first[1]), ExactDecimal.From(second[1]))
            && ExactDecimal.From(point[1]) <= Math.Max(ExactDecimal.From(first[1]), ExactDecimal.From(second[1]));

        try
        {
            // The parent of a ring is the smallest ring that strictly contains its first point, on equal areas the first.
            var areas = rings.Select(ring => decimal.Abs(SignedArea(ring))).ToArray();
            var bands = new TrimEdgeBands(rings, budget, Orientation, OnSegment);
            var parent = Enumerable.Repeat(-1, rings.Count).ToArray();
            for (int child = 0; child < rings.Count; child++)
            {
                decimal parentArea = decimal.MaxValue;
                foreach (int candidate in bands.RingsStrictlyContaining(rings[child][0]))
                {
                    if (candidate == child) continue;
                    if (areas[candidate] < parentArea
                        || (areas[candidate] == parentArea && candidate < parent[child]))
                    {
                        parentArea = areas[candidate];
                        parent[child] = candidate;
                    }
                }
            }

            int Depth(int index)
            {
                int depth = 0;
                var seen = new HashSet<int> { index };
                while (parent[index] >= 0)
                {
                    index = parent[index];
                    if (!seen.Add(index)) return int.MaxValue;
                    depth++;
                }
                return depth;
            }

            var regions = new List<List<List<double[]>>>();
            for (int outer = 0; outer < rings.Count; outer++)
            {
                int depth = Depth(outer);
                if (depth == int.MaxValue) return null;
                if ((depth & 1) != 0) continue;
                var region = new List<List<double[]>> { rings[outer] };
                region.AddRange(Enumerable.Range(0, rings.Count)
                    .Where(index => parent[index] == outer)
                    .Select(index => rings[index]));
                regions.Add(region);
            }
            var result = CutTrimRegions(regions, budget);
            if (result == null)
            {
                outOfBudget = budget.Exhausted;
                return null;
            }
            return result.Count > 0 ? result : null;
        }
        catch (TrimWorkExceeded)
        {
            outOfBudget = true;
            return null;
        }
    }

    /// <summary>
    /// Tessellates the exact UV trim region while retaining the Edge-authored boundary.
    /// Surface.Envelope describes the underlying analytic surface and may include regions outside a
    /// Face; the EdgeLoop is authoritative. Null when the loops do not triangulate (the caller then draws the untrimmed grid);
    /// empty, with the face counted as untriangulated, when their triangulation ran out of its work budget.
    /// </summary>
    private static List<List<double[]>>? TessellateTrimmedGrid(RingGraph ringGraph,
        List<(double U1, double V1, double U2, double V2)> edges,
        List<double> uSamples, List<double> vSamples,
        Func<double, double, double[]>? evaluate, bool refineV, bool? clockwise = null, Func<List<int>>? storedLoopOfEdges = null)
    {
        if (edges.Count < 3 || uSamples.Count < 2 || vSamples.Count < 2) return null;
        // A densely trimmed cylinder of an equipment model reaches hundreds of thousands of cells and tens of gigabytes
        // for one section.
        (uSamples, vSamples) = LimitGridCells(uSamples, vSamples);
        var rings = ringGraph.OrderUvRings(edges, storedLoopOfEdges);
        if (rings.Count == 0 || rings.Any(ring => ring.Count < 3)) return null;

        List<List<double[]>>? sourcePolygons;
        if (rings.Count == 1)
        {
            if (evaluate == null) return null;
            sourcePolygons =
            [
                rings[0].Select(point => new[] { point[0], point[1] }).ToList(),
            ];
        }
        else
        {
            var trimRings = rings.Select(ring => ring.Select(point =>
                new[] { point[0], point[1] }).ToList()).ToList();
            sourcePolygons = TriangulateTrimRegions(trimRings, out bool outOfBudget);
            if (outOfBudget)
            {
                // Valid loops can be adversarial for the triangulation; the face is left out and counted rather than drawn
                // as its untrimmed surface grid, which would fill its holes and pass its outer trim.
                t_untriangulatedFaces++;
                DiagnosticSink.WriteLine($"trim triangulation: a face of {trimRings.Count} loops and "
                    + $"{trimRings.Sum(ring => ring.Count)} vertices ran out of its work budget and is left out");
                return [];
            }
        }
        // Filtered faces still contribute failures of the trim triangulation to the model.
        // Clipping its successful result to a grid only produces render polygons.
        if (evaluate == null || sourcePolygons == null || sourcePolygons.Count == 0) return null;
        // The windings of the loops and of the trim regions follow neither the sense of the face nor each other.
        if (clockwise is { } wanted)
            sourcePolygons = sourcePolygons.Select(polygon => WoundInUv(polygon, wanted)).ToList();

        return ClipGridCells(sourcePolygons, uSamples, vSamples, rings.Count == 1 || refineV, evaluate);
    }

    /// <summary>
    /// The winding in (u, v) that draws a patch of a cylinder, cone or revolved face with its normal out of the solid, as the mesh
    /// builder of the face takes it (<c>OrientToSurface = !Flipped</c> of the cylinder, <c>cw = Flipped</c> of the revolution):
    /// clockwise for a face the file flips against its surface, counter-clockwise for one it does not. Null when the file gives no
    /// flags for the face, or the frame of a cone or a revolution is left handed (the patches of those keep their winding).
    /// </summary>
    private static bool? OutwardClockwiseUv(Cur c, uint face, SurfaceRec surface)
    {
        if (!c.FaceFlagsV9.ContainsKey(face)) return null;
        if (surface.Kind != SurfKind.Cylinder && Dot3(MeshCross(surface.X, surface.Y), surface.Z) < 0) return null;
        return MeshFlipped(c, face, surface);
    }

    /// <summary>The polygon, reversed when it does not run the wanted way round in (u, v); a polygon without area stays as it is.</summary>
    private static List<double[]> WoundInUv(List<double[]> polygon, bool clockwise)
    {
        double twiceArea = 0;
        for (int index = 0; index < polygon.Count; index++)
        {
            var first = polygon[index];
            var second = polygon[(index + 1) % polygon.Count];
            twiceArea += first[0] * second[1] - second[0] * first[1];
        }
        if (twiceArea == 0 || (twiceArea < 0) == clockwise) return polygon;
        var reversed = new List<double[]>(polygon);
        reversed.Reverse();
        return reversed;
    }

    /// <summary>Scratch arrays of <see cref="ClipGridCells"/>, kept per thread so that the grid cells of a face allocate nothing
    /// but their result. A point is two doubles (u, v) one after the other.</summary>
    private sealed class GridClipBuffers
    {
        public double[] Source = [], UTemp = [], UClipped = [], VTemp = [], VClipped = [], Clean = [];
        public bool InUse;
    }

    [ThreadStatic] private static GridClipBuffers? t_gridClipBuffers;
    private const double GridClipTolerance = 1e-12;

    /// <summary>Clips every source polygon against every grid cell of the sample lines and evaluates the corners of what is left.
    /// <paramref name="allVCells"/>: the cells are cut in V as well; otherwise one cell spans all of V.
    /// The arithmetic and its order are those of the earlier per-cell implementation that built a list of arrays for every cell.</summary>
    internal static List<List<double[]>> ClipGridCells(List<List<double[]>> sourcePolygons, List<double> uSamples, List<double> vSamples,
        bool allVCells, Func<double, double, double[]> evaluate)
    {
        var buffers = t_gridClipBuffers ??= new GridClipBuffers();
        if (buffers.InUse) buffers = new GridClipBuffers(); // evaluate called back into this method on the same thread
        buffers.InUse = true;
        try
        {
            var result = new List<List<double[]>>();
            int vCellCount = allVCells ? vSamples.Count - 1 : 1;
            foreach (var source in sourcePolygons)
            {
                int sourceCount = source.Count;
                if (buffers.Source.Length < 2 * sourceCount) buffers.Source = new double[2 * sourceCount];
                double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
                for (int index = 0; index < sourceCount; index++)
                {
                    double u = source[index][0];
                    minU = Math.Min(minU, u);
                    maxU = Math.Max(maxU, u);
                    buffers.Source[2 * index] = u;
                    buffers.Source[2 * index + 1] = source[index][1];
                }
                bool finiteU = double.IsFinite(minU) && double.IsFinite(maxU);
                for (int uIndex = 0; uIndex + 1 < uSamples.Count; uIndex++)
                {
                    double uStart = uSamples[uIndex], uEnd = uSamples[uIndex + 1];
                    if (finiteU && (maxU < uStart - GridClipTolerance || minU > uEnd + GridClipTolerance))
                        continue;
                    int uTempCount = ClipFlat(buffers.Source, sourceCount, 0, uStart, true, ref buffers.UTemp);
                    int uCount = ClipFlat(buffers.UTemp, uTempCount, 0, uEnd, false, ref buffers.UClipped);
                    if (uCount == 0) continue;
                    double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
                    if (vCellCount > 1)
                        for (int index = 0; index < uCount; index++)
                        {
                            double v = buffers.UClipped[2 * index + 1];
                            minV = Math.Min(minV, v);
                            maxV = Math.Max(maxV, v);
                        }
                    bool finiteV = double.IsFinite(minV) && double.IsFinite(maxV);
                    for (int vIndex = 0; vIndex < vCellCount; vIndex++)
                    {
                        double[] polygon = buffers.UClipped;
                        int count = uCount;
                        if (vCellCount > 1)
                        {
                            double vStart = vSamples[vIndex], vEnd = vSamples[vIndex + 1];
                            if (finiteV && (maxV < vStart - GridClipTolerance || minV > vEnd + GridClipTolerance))
                                continue;
                            int vTempCount = ClipFlat(buffers.UClipped, uCount, 1, vStart, true, ref buffers.VTemp);
                            count = ClipFlat(buffers.VTemp, vTempCount, 1, vEnd, false, ref buffers.VClipped);
                            polygon = buffers.VClipped;
                        }
                        count = CleanFlat(polygon, count, ref buffers.Clean);
                        polygon = buffers.Clean;
                        if (count < 3 || Math.Abs(SignedAreaFlat(polygon, count)) < 1e-14) continue;
                        var world = new List<double[]>(count);
                        for (int index = 0; index < count; index++)
                            world.Add(evaluate(polygon[2 * index], polygon[2 * index + 1]));
                        bool finite = true;
                        foreach (var point in world)
                        {
                            foreach (double value in point)
                                if (!IsFinite(value)) { finite = false; break; }
                            if (!finite) break;
                        }
                        if (finite) result.Add(world);
                    }
                }
            }
            return result;
        }
        finally { buffers.InUse = false; }
    }

    /// <summary>One Sutherland-Hodgman step: keeps the part of the polygon (points from <paramref name="input"/>) on one side of the line
    /// axis = value, and writes it to <paramref name="output"/>. Returns the number of points written.</summary>
    private static int ClipFlat(double[] input, int count, int axis, double value, bool keepGreater, ref double[] output)
    {
        if (count == 0) return 0;
        if (output.Length < 4 * count) output = new double[Math.Max(4 * count, 2 * output.Length)];
        double[] target = output;
        int written = 0;
        int previousIndex = count - 1;
        double previousX = input[2 * previousIndex], previousY = input[2 * previousIndex + 1];
        bool previousInside = Inside(axis == 0 ? previousX : previousY);
        for (int index = 0; index < count; index++)
        {
            double currentX = input[2 * index], currentY = input[2 * index + 1];
            bool currentInside = Inside(axis == 0 ? currentX : currentY);
            if (currentInside)
            {
                if (!previousInside) Intersect(previousX, previousY, currentX, currentY);
                target[2 * written] = currentX; target[2 * written + 1] = currentY; written++;
            }
            else if (previousInside)
            {
                Intersect(previousX, previousY, currentX, currentY);
            }
            previousX = currentX; previousY = currentY;
            previousInside = currentInside;
        }
        return written;

        bool Inside(double coordinate) => keepGreater
            ? coordinate >= value - GridClipTolerance
            : coordinate <= value + GridClipTolerance;

        void Intersect(double firstX, double firstY, double secondX, double secondY)
        {
            // Adjacent clipped cells can traverse their shared source segment in opposite
            // directions.
            double firstAxis = axis == 0 ? firstX : firstY, secondAxis = axis == 0 ? secondX : secondY;
            double firstOther = axis == 0 ? firstY : firstX, secondOther = axis == 0 ? secondY : secondX;
            if (firstAxis > secondAxis || (firstAxis == secondAxis && firstOther > secondOther))
            {
                (firstX, secondX) = (secondX, firstX);
                (firstY, secondY) = (secondY, firstY);
                (firstAxis, secondAxis) = (secondAxis, firstAxis);
            }
            double denominator = secondAxis - firstAxis;
            double fraction = Math.Abs(denominator) < 1e-20
                ? 0 : (value - firstAxis) / denominator;
            fraction = Math.Clamp(fraction, 0, 1);
            double x = firstX + (secondX - firstX) * fraction;
            double y = firstY + (secondY - firstY) * fraction;
            if (axis == 0) x = value; else y = value;
            target[2 * written] = x; target[2 * written + 1] = y; written++;
        }
    }

    /// <summary>Drops the points that repeat their predecessor within a span-relative epsilon, and the closing repeat of the first point.</summary>
    private static int CleanFlat(double[] polygon, int count, ref double[] clean)
    {
        double span = 1;
        if (count != 0)
        {
            // LINQ Max/Min over doubles: Max ignores NaN unless every value is NaN, Min returns the first NaN.
            span = Math.Max(
                MaxIgnoringNaN(polygon, count, 0) - MinPropagatingNaN(polygon, count, 0),
                MaxIgnoringNaN(polygon, count, 1) - MinPropagatingNaN(polygon, count, 1));
        }
        double epsilon = Math.Max(1e-12, span * 1e-10);
        if (clean.Length < 2 * count) clean = new double[2 * count];
        int kept = 0;
        for (int index = 0; index < count; index++)
        {
            double x = polygon[2 * index], y = polygon[2 * index + 1];
            if (kept == 0 || Math.Abs(x - clean[2 * kept - 2]) > epsilon
                || Math.Abs(y - clean[2 * kept - 1]) > epsilon)
            {
                clean[2 * kept] = x; clean[2 * kept + 1] = y; kept++;
            }
        }
        if (kept > 1 && Math.Abs(clean[0] - clean[2 * kept - 2]) <= epsilon
            && Math.Abs(clean[1] - clean[2 * kept - 1]) <= epsilon)
            kept--;
        return kept;
    }

    private static double SignedAreaFlat(double[] polygon, int count)
    {
        double area = 0;
        for (int index = 0; index < count; index++)
        {
            int next = (index + 1) % count;
            area += polygon[2 * index] * polygon[2 * next + 1] - polygon[2 * next] * polygon[2 * index + 1];
        }
        return area / 2;
    }

    /// <summary>The value <c>Enumerable.Max</c> gives for doubles: NaN counts as the smallest value, so it is the result only when every value is NaN
    /// (then the last one). <paramref name="count"/> must be above 0.</summary>
    internal static double MaxIgnoringNaN(double[] points, int count, int component)
    {
        int index = 0;
        double value = points[component];
        while (double.IsNaN(value))
        {
            if (++index == count) return value;
            value = points[2 * index + component];
        }
        for (index++; index < count; index++)
        {
            double next = points[2 * index + component];
            if (next > value) value = next;
        }
        return value;
    }

    /// <summary>The value <c>Enumerable.Min</c> gives for doubles: the first NaN if there is one. <paramref name="count"/> must be above 0.</summary>
    internal static double MinPropagatingNaN(double[] points, int count, int component)
    {
        double value = points[component];
        if (double.IsNaN(value)) return value;
        for (int index = 1; index < count; index++)
        {
            double next = points[2 * index + component];
            if (next < value) value = next;
            else if (double.IsNaN(next)) return next;
        }
        return value;
    }

    /// <summary>The most samples the angular refinement of one face gives; a face that asks for more keeps its source samples.</summary>
    internal const int MaxRefinedSamples = 1 << 20;

    internal static List<double> RefineAngularSamples(List<double> source, double radius)
    {
        if (source.Count < 2 || !IsFinite(radius) || radius <= 1e-12) return source;
        double cosine = Math.Clamp(1 - ChordTolerance / radius, -1, 1);
        double maxStep = 2 * Math.Acos(cosine);
        // Four sides are the minimum non-degenerate representation of a closed circular boundary
        // when its radius is below the requested linear resolution.
        maxStep = Math.Min(maxStep, Math.PI / 2);
        if (!IsFinite(maxStep) || maxStep <= 1e-12) return source;

        // More than a face may have: an angle read from a file can be of any size, even infinite.
        static int Segments(double a, double b, double maxStep)
        {
            double steps = Math.Abs(b - a) / maxStep;
            return steps > MaxRefinedSamples ? MaxRefinedSamples + 1 : Math.Max(1, (int)Math.Ceiling(steps));
        }
        // The exact length of the result: the first sample and every segment of every pair.
        long total = 1;
        for (int i = 0; i + 1 < source.Count; i++)
        {
            total += Segments(source[i], source[i + 1], maxStep);
            if (total > MaxRefinedSamples) return source;
        }
        var refined = new List<double>((int)total) { source[0] };
        for (int i = 0; i + 1 < source.Count; i++)
        {
            double a = source[i], b = source[i + 1];
            int segments = Segments(a, b, maxStep);
            for (int j = 1; j <= segments; j++)
                refined.Add(a + (b - a) * j / segments);
        }
        return refined;
    }

    /// <summary>
    /// Add exact parameters at which any XYZ coordinate of cos(u)*xVector + sin(u)*yVector reaches
    /// an extremum.
    /// </summary>
    private static void AddAngularCoordinateExtrema(
        List<double> samples, double min, double max,
        IReadOnlyList<double> xVector, IReadOnlyList<double> yVector)
    {
        if (samples.Count < 2 || max < min) return;
        double eps = Math.Max(1e-12, Math.Abs(max - min) * 1e-12);
        int dimensions = Math.Min(xVector.Count, yVector.Count);
        for (int coordinate = 0; coordinate < dimensions; coordinate++)
        {
            double x = xVector[coordinate], y = yVector[coordinate];
            if (!IsFinite(x) || !IsFinite(y) || Math.Abs(x) + Math.Abs(y) < 1e-15) continue;
            double first = Math.Atan2(y, x);
            long n0 = (long)Math.Ceiling((min - first - eps) / Math.PI);
            long n1 = (long)Math.Floor((max - first + eps) / Math.PI);
            if (n1 - n0 > 100_000) continue;
            for (long n = n0; n <= n1; n++)
            {
                double value = first + n * Math.PI;
                if (value >= min - eps && value <= max + eps)
                    samples.Add(Math.Clamp(value, min, max));
            }
        }
        IntegerSort.Sort(samples);
        for (int index = samples.Count - 1; index > 0; index--)
            if (samples[index] - samples[index - 1] <= eps)
                samples.RemoveAt(index);
    }

    /// <summary>
    /// Build the deterministic curve-parameter grid shared by ruled-surface tessellation and
    /// topological boundary refinement.
    /// </summary>
    internal static List<double>? RuledParameterSamples(SurfaceRec surface,
        IReadOnlyDictionary<uint, ArcRec> curves,
        List<(double U1, double V1, double U2, double V2)> edges,
        double uMin, double uMax)
    {
        ArcRec? a1 = curves.TryGetValue(surface.ProfileHandle, out var t1) ? t1 : null;
        ArcRec? a2 = curves.TryGetValue(surface.ProfileHandle2, out var t2) ? t2 : null;
        if (a1 == null && a2 == null || uMin > uMax) return null;
        double du = uMax - uMin;
        var uSamples = ParameterSamples(edges, useU: true, uMin, uMax);

        // Ruled-surface u is normalized to each source curve interval. Convert the deterministic
        // curve grid back to that common domain.
        void AddSerializedCurveSamples(ArcRec? curve)
        {
            if (!curve.HasValue) return;
            var value = curve.Value;
            if (value.HermiteNodes is not { Count: > 0 }
                && value.NurbControlPoints is not { Count: > 0 }) return;
            double curveSpan = value.T1 - value.T0;
            if (!IsFinite(curveSpan) || Math.Abs(curveSpan) < 1e-12) return;
            double eps = Math.Max(1e-10, Math.Abs(du) * 1e-10);
            double first = value.T0 + uMin * curveSpan;
            double second = value.T0 + uMax * curveSpan;
            double parameterMin = Math.Min(first, second);
            double parameterMax = Math.Max(first, second);
            foreach (double parameter in CurveInteriorParameterSamples(
                         value, parameterMin, parameterMax))
            {
                double u = (parameter - value.T0) / curveSpan;
                if (IsFinite(u) && u >= uMin - eps && u <= uMax + eps)
                    uSamples.Add(Math.Clamp(u, uMin, uMax));
            }
        }

        AddSerializedCurveSamples(a1);
        AddSerializedCurveSamples(a2);
        IntegerSort.Sort(uSamples);
        double sampleEps = Math.Max(1e-10, Math.Abs(du) * 1e-10);
        for (int i = uSamples.Count - 1; i > 0; i--)
            if (uSamples[i] - uSamples[i - 1] <= sampleEps)
                uSamples.RemoveAt(i);

        // Circular and elliptical curves have no serialized interior knots. In that case the
        // angular subdivision is derived from the exact curve parameter span.
        bool arcy = (a1?.R ?? 0) != 0 || (a2?.R ?? 0) != 0;
        if (uSamples.Count == 2 && arcy)
        {
            double radius = Math.Max(
                a1.HasValue ? Math.Max(Math.Abs(a1.Value.R), Math.Abs(a1.Value.RY)) : 0,
                a2.HasValue ? Math.Max(Math.Abs(a2.Value.R), Math.Abs(a2.Value.RY)) : 0);
            uSamples = RefineAngularSamples(uSamples, radius);
        }
        return uSamples;
    }

    /// <summary>
    /// Tessellate a ruled surface: straight lines sweeping from curve1 to curve2 (a missing curve
    /// degenerates to its apex point). u = curve parameter, v = ruling parameter normalized to the
    /// envelope.
    /// </summary>
    private static IEnumerable<List<double[]>> TessellateRuled(RingGraph ringGraph, SurfaceRec s,
        FastMap<uint, ArcRec> curves,
        List<(double U1, double V1, double U2, double V2)> edges,
        List<(double U1, double V1, double U2, double V2)>? samplingEdges = null, bool emitPolygons = true,
        Func<List<int>>? storedLoopOfEdges = null)
    {
        ArcRec? a1 = curves.TryGetValue(s.ProfileHandle, out var t1) ? t1 : null;
        ArcRec? a2 = curves.TryGetValue(s.ProfileHandle2, out var t2) ? t2 : null;
        if (a1 == null && a2 == null) yield break;
        double uMin, uMax, vMin, vMax;
        if (!TryEdgeParameterBounds(edges, out uMin, out vMin, out uMax, out vMax))
        {
            if (s.Env is not { Length: 4 } env || env[2] - env[0] >= 1e4)
                yield break;
            uMin = env[0]; uMax = env[2]; vMin = env[1]; vMax = env[3];
        }
        if (uMin > uMax || vMax - vMin < 1e-12) yield break;
        samplingEdges ??= edges;
        var uSamples = RuledParameterSamples(s, curves, samplingEdges, uMin, uMax);
        if (uSamples == null || uSamples.Count < 2) yield break;
        static double[] EvalNormalized(ArcRec curve, double u)
            => curve.Eval(curve.T0 + u * (curve.T1 - curve.T0));
        double[] C1(double u) => a1 is { } c1 ? EvalNormalized(c1, u) : s.P1 ?? new double[3];
        double[] C2(double u) => a2 is { } c2 ? EvalNormalized(c2, u) : s.P2 ?? new double[3];
        double[] Point(double u, double v)
        {
            var p1 = C1(u); var p2 = C2(u);
            return new[]
            {
                (1 - v) * p1[0] + v * p2[0],
                (1 - v) * p1[1] + v * p2[1],
                (1 - v) * p1[2] + v * p2[2],
            };
        }
        var trimPoint = emitPolygons ? TrimBoundaryEvaluator(samplingEdges, Point) : null;

        // Clip the frozen interior grid by the refined trim loop.
        var trimmed = TessellateTrimmedGrid(ringGraph, edges, uSamples,
            [vMin, vMax], trimPoint, refineV: false, storedLoopOfEdges: storedLoopOfEdges);
        if (trimPoint == null) yield break;
        if (trimmed != null)
        {
            foreach (var polygon in trimmed) yield return polygon;
            yield break;
        }

        for (int i = 0; i + 1 < uSamples.Count; i++)
        {
            double ua = uSamples[i], ub = uSamples[i + 1];
            var quad = new List<double[]>
            {
                trimPoint(ua, vMin), trimPoint(ub, vMin),
                trimPoint(ub, vMax), trimPoint(ua, vMax),
            };
            bool ok = true;
            foreach (var q in quad) if (!IsFinite(q[0]) || !IsFinite(q[1]) || !IsFinite(q[2])) { ok = false; break; }
            if (ok) yield return quad;
        }
    }

    // Each decoder reuses these buffers across faces. Returned rings own their lists and point references.
    /// <summary>A point binned on a lattice, or a pair of node indices: integers compared and hashed directly.</summary>
    internal readonly struct LatticeKey(long x, long y, long z) : IEquatable<LatticeKey>
    {
        private readonly long _x = x, _y = y, _z = z;

        public bool Equals(LatticeKey other) => _x == other._x && _y == other._y && _z == other._z;

        public override bool Equals(object? obj) => obj is LatticeKey other && Equals(other);

        public override int GetHashCode()
        {
            const ulong Golden = 0x9E3779B97F4A7C15UL;
            ulong h = (ulong)_x * Golden;
            h = (h ^ (ulong)_y) * Golden;
            h = (h ^ (ulong)_z) * Golden;
            return (int)(h >> 32);
        }
    }

    /// <summary>Two lattice points in a fixed order: the side of a ring that joins them.</summary>
    internal readonly struct LatticeSide(LatticeKey a, LatticeKey b) : IEquatable<LatticeSide>
    {
        private readonly LatticeKey _a = a, _b = b;

        public bool Equals(LatticeSide other) => _a.Equals(other._a) && _b.Equals(other._b);

        public override bool Equals(object? obj) => obj is LatticeSide other && Equals(other);

        public override int GetHashCode() => (int)((uint)_a.GetHashCode() * 0x9E3779B9u ^ (uint)_b.GetHashCode());
    }

    internal sealed class RingGraph
    {
        private readonly FastMap<LatticeKey, int> nodeByKey = new();
        private readonly FastSet<LatticeKey> seenEdges = new();
        public readonly List<double[]> Points = new();
        public readonly List<(int A, int B)> Edges = new();
        public int[] AdjacentStart = [];
        public int[] AdjacentEdges = [];

        public List<List<double[]>> OrderRings(List<(double[] A, double[] B)> edges,
            bool includeContainingCycles = false, bool preferLargestCyclePerComponent = false)
        {
            Clear();
            foreach (var (a, b) in edges)
                Add(Node(a[0], a[1], a[2], a), Node(b[0], b[1], b[2], b));
            return FindRings(this, includeContainingCycles, preferLargestCyclePerComponent);
        }

        /// <summary>The rings of the trim edges of a face. <paramref name="storedLoopOfEdges"/> gives the loop the file stores each
        /// edge in; it is asked only when the edges alone do not tell the loops apart.</summary>
        public List<List<double[]>> OrderUvRings(List<(double U1, double V1, double U2, double V2)> edges,
            Func<List<int>>? storedLoopOfEdges = null)
        {
            Clear();
            foreach (var e in edges)
                Add(Node(e.U1, e.V1, 0, null), Node(e.U2, e.V2, 0, null));
            return TouchingRings(this, () => StoredLoops(edges, storedLoopOfEdges?.Invoke())) ?? FindRings(this, false, false);
        }

        /// <summary>The nodes of each stored loop in turn. Null unless every side of the graph is on exactly one loop and every loop
        /// is one closed line that does not meet itself.</summary>
        private List<List<int>>? StoredLoops(List<(double U1, double V1, double U2, double V2)> edges, List<int>? loopOfEdges)
        {
            // The poles of a revolved face and the edges with no finite end change the number of edges.
            if (loopOfEdges?.Count != edges.Count) return null;
            var neighbours = new Dictionary<int, Dictionary<int, List<int>>>();
            int sides = 0;
            for (int i = 0; i < edges.Count; i++)
            {
                int a = Node(edges[i].U1, edges[i].V1, 0, null), b = Node(edges[i].U2, edges[i].V2, 0, null);
                if (a == b) continue;
                sides++;
                if (!neighbours.TryGetValue(loopOfEdges[i], out var ofLoop)) neighbours[loopOfEdges[i]] = ofLoop = new();
                foreach (var (node, other) in ((int, int)[])[(a, b), (b, a)])
                {
                    if (!ofLoop.TryGetValue(node, out var ends)) ofLoop[node] = ends = new(2);
                    ends.Add(other);
                }
            }
            if (sides != Edges.Count) return null;
            var loops = new List<List<int>>(neighbours.Count);
            foreach (var ofLoop in neighbours.Values)
            {
                if (ofLoop.Values.Any(ends => ends.Count != 2)) return null;
                int first = ofLoop.Keys.First();
                var loop = new List<int> { first };
                for (int previous = first, node = ofLoop[first][0]; node != first;)
                {
                    loop.Add(node);
                    var ends = ofLoop[node];
                    (previous, node) = (node, ends[0] == previous ? ends[1] : ends[0]);
                }
                if (loop.Count != ofLoop.Count) return null;
                loops.Add(loop);
            }
            return loops;
        }

        private int Node(double x, double y, double z, double[]? point)
        {
            // Keep the first representative of each bin on the IFC writer's 0.01 mm lattice.
            const double Tol = 1e-5 / 0.3048;
            var key = new LatticeKey((long)Math.Round(x / Tol), (long)Math.Round(y / Tol), (long)Math.Round(z / Tol));
            ref int n = ref nodeByKey.GetValueRefOrAddDefault(key, out bool exists);
            if (!exists)
            {
                n = Points.Count;
                Points.Add(point ?? [x, y, z]);
            }
            return n;
        }

        private void Add(int a, int b)
        {
            if (a != b && seenEdges.Add(a < b ? new(a, b, 0) : new(b, a, 0))) Edges.Add((a, b));
        }

        private void Clear()
        {
            nodeByKey.Clear();
            seenEdges.Clear();
            Points.Clear();
            Edges.Clear();
        }
    }

    internal static List<List<double[]>> OrderRingsW(
        List<(double[] A, double[] B)> edges, bool includeContainingCycles = false,
        bool preferLargestCyclePerComponent = false) =>
        new RingGraph().OrderRings(edges, includeContainingCycles, preferLargestCyclePerComponent);

    /// <summary>Every loop of a graph in which loops meet at points and share no side, as the loops of the cone of a chamfer do
    /// where it meets the cap it cuts. Two loops that meet at more than one point enclose further ones between them, so there the
    /// loops are those of <paramref name="storedLoops"/>. Null for any other graph, which <see cref="FindRings"/> reads: one with
    /// no point on two loops, with loops that share a side, with a loop that has no point of its own, or with a loop that meets
    /// another and lies inside one.</summary>
    private static List<List<double[]>>? TouchingRings(RingGraph graph, Func<List<List<int>>?> storedLoops)
    {
        var points = graph.Points;
        // Most graphs are plain loops: they are told apart before anything is allocated, in a buffer FindRings clears itself.
        if (graph.AdjacentStart.Length <= points.Count) graph.AdjacentStart = new int[points.Count + 1];
        var degree = graph.AdjacentStart;
        Array.Clear(degree, 0, points.Count);
        bool branched = false;
        foreach (var (a, b) in graph.Edges)
            branched |= ++degree[a] > 2 | ++degree[b] > 2;
        if (!branched) return null;

        var adjacent = new List<(int Node, int Edge)>[points.Count];
        for (int node = 0; node < points.Count; node++) adjacent[node] = [];
        for (int edge = 0; edge < graph.Edges.Count; edge++)
        {
            var (a, b) = graph.Edges[edge];
            adjacent[a].Add((b, edge));
            adjacent[b].Add((a, edge));
        }

        // Each edge outside a depth-first tree closes one loop with the path of the tree between its ends. No two loops share a
        // side exactly where no two of these paths share an edge.
        List<List<int>>? OnlyLoops()
        {
            var depth = new int[points.Count];
            var up = new (int Node, int Edge)[points.Count];
            var onLoop = new bool[graph.Edges.Count];
            var found = new List<List<int>>();
            var stack = new Stack<(int Node, int Slot)>();
            for (int root = 0; root < points.Count; root++)
            {
                if (depth[root] != 0) continue;
                (depth[root], up[root]) = (1, (-1, -1));
                stack.Push((root, 0));
                while (stack.TryPop(out var at))
                {
                    var (node, slot) = at;
                    if (slot == adjacent[node].Count) continue;
                    stack.Push((node, slot + 1));
                    var (other, edge) = adjacent[node][slot];
                    if (depth[other] == 0)
                    {
                        (depth[other], up[other]) = (depth[node] + 1, (node, edge));
                        stack.Push((other, 0));
                    }
                    else if (edge != up[node].Edge && depth[other] < depth[node])
                    {
                        var loop = new List<int> { node };
                        for (int step = node; step != other; step = up[step].Node)
                        {
                            if (onLoop[up[step].Edge]) return null;
                            onLoop[up[step].Edge] = true;
                            loop.Add(up[step].Node);
                        }
                        found.Add(loop);
                    }
                }
            }
            return found;
        }

        if ((OnlyLoops() ?? storedLoops()) is not { } loops) return null;
        var uses = new int[points.Count];
        foreach (var loop in loops)
            foreach (int node in loop) uses[node]++;
        if (uses.All(count => count < 2)) return null;
        var rings = new List<List<double[]>>(loops.Count);
        var meeting = new List<List<double[]>>(loops.Count);
        foreach (var loop in loops)
        {
            // A ring starts at a point of its own: which ring lies inside which is read from the first points.
            int first = loop.FindIndex(node => uses[node] == 1);
            if (first < 0) return null;
            var ring = loop.Skip(first).Concat(loop.Take(first)).Select(node => points[node]).ToList();
            if (NewellNormalArea(ring).Area < 1e-8) continue;
            rings.Add(ring);
            if (loop.Any(node => uses[node] > 1)) meeting.Add(ring);
        }
        // shortcut: the trim triangulation takes no hole that touches the loop around it, so a graph with a loop that meets
        // others and lies inside one is read as before; change that when a face with such a hole is met.
        bool holds = meeting.Any(ring => rings.Any(other => other != ring && RvtIO.Geometry.Meshing.GeTess.InsideEvenOdd(
            (ring[0][0], ring[0][1]), [[.. other.Select(point => (point[0], point[1]))]])));
        return holds ? null : rings;
    }

    private static List<List<double[]>> FindRings(RingGraph graph,
        bool includeContainingCycles, bool preferLargestCyclePerComponent)
    {
        // The key of an edge set: its sorted indices joined by commas.
        static string SortedKey(HashSet<int> edgeSet)
        {
            var sorted = new int[edgeSet.Count];
            edgeSet.CopyTo(sorted);
            Array.Sort(sorted);
            return string.Join(',', (IEnumerable<int>)sorted);
        }

        var points = graph.Points;
        var graphEdges = graph.Edges;
        if (graphEdges.Count < 3) return new();

        // The edges of node n are adjacentEdges[adjacentStart[n] .. adjacentStart[n + 1]), in ascending edge index.
        if (graph.AdjacentStart.Length <= points.Count) graph.AdjacentStart = new int[points.Count + 1];
        var adjacentStart = graph.AdjacentStart;
        Array.Clear(adjacentStart, 0, points.Count);
        foreach (var edge in graphEdges)
        {
            adjacentStart[edge.A]++;
            adjacentStart[edge.B]++;
        }
        bool degreeTwo = graphEdges.Count == points.Count;
        int end = 0;
        for (int i = 0; i < points.Count; i++)
        {
            int degreeOfNode = adjacentStart[i];
            degreeTwo &= degreeOfNode == 2;
            end += degreeOfNode;
            adjacentStart[i] = end;
        }
        adjacentStart[points.Count] = end;
        if (graph.AdjacentEdges.Length < end) graph.AdjacentEdges = new int[end];
        var adjacentEdges = graph.AdjacentEdges;
        // Fill backwards from each node's end offset. This leaves its start offset and keeps edge order.
        for (int i = graphEdges.Count - 1; i >= 0; i--)
        {
            var edge = graphEdges[i];
            adjacentEdges[--adjacentStart[edge.A]] = i;
            adjacentEdges[--adjacentStart[edge.B]] = i;
        }

        if (degreeTwo)
        {
            var ring = TraceSimpleRing(0, null);
            if (ring.Count == points.Count)
                return NewellNormalArea(ring).Area >= 1e-8 ? [ring] : [];
        }

        // In a degree-two component, the first surviving edge fixes the start and the
        // alternate path between its ends fixes the direction, including after peeling.
        List<double[]> TraceSimpleRing(int firstEdge, bool[]? surviving)
        {
            var target = graphEdges[firstEdge];
            int previous = firstEdge, node = target.A;
            // A ring visits each point at most once, and the unmasked call is the degree-two case where it visits them all.
            var ring = surviving == null ? new List<double[]>(points.Count) : new List<double[]>();
            ring.Add(points[node]);
            while (node != target.B)
                for (int slot = adjacentStart[node]; slot < adjacentStart[node + 1]; slot++)
                {
                    int next = adjacentEdges[slot];
                    if (next == previous || surviving != null && !surviving[next]) continue;
                    var edge = graphEdges[next];
                    node = edge.A == node ? edge.B : edge.A;
                    ring.Add(points[node]);
                    previous = next;
                    break;
                }
            return ring;
        }

        // Peel open chains. They are common after a recovered stream gap, but can never participate
        // in a Face boundary. The remaining 2-core contains only cycles.
        var active = Enumerable.Repeat(true, graphEdges.Count).ToArray();
        var degree = new int[points.Count];
        for (int i = 0; i < points.Count; i++) degree[i] = adjacentStart[i + 1] - adjacentStart[i];
        var peel = new Queue<int>(Enumerable.Range(0, points.Count).Where(i => degree[i] < 2));
        while (peel.Count > 0)
        {
            int node = peel.Dequeue();
            for (int slot = adjacentStart[node]; slot < adjacentStart[node + 1]; slot++)
            {
                int edgeIndex = adjacentEdges[slot];
                if (!active[edgeIndex]) continue;
                active[edgeIndex] = false;
                var e = graphEdges[edgeIndex];
                int other = e.A == node ? e.B : e.A;
                degree[node]--;
                if (--degree[other] == 1) peel.Enqueue(other);
            }
        }

        var componentByNode = Enumerable.Repeat(-1, points.Count).ToArray();
        var branchedComponents = new List<bool>();
        for (int seed = 0; seed < points.Count; seed++)
        {
            if (degree[seed] < 2 || componentByNode[seed] >= 0) continue;
            int component = branchedComponents.Count;
            bool branched = false;
            var queue = new Queue<int>();
            componentByNode[seed] = component;
            queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                branched |= degree[node] > 2;
                for (int slot = adjacentStart[node]; slot < adjacentStart[node + 1]; slot++)
                {
                    int edgeIndex = adjacentEdges[slot];
                    if (!active[edgeIndex]) continue;
                    var edge = graphEdges[edgeIndex];
                    int other = edge.A == node ? edge.B : edge.A;
                    if (componentByNode[other] >= 0) continue;
                    componentByNode[other] = component;
                    queue.Enqueue(other);
                }
            }
            branchedComponents.Add(branched);
        }
        int componentCount = branchedComponents.Count;

        // For every surviving edge, find the shortest alternate path between its ends. Together
        // they form the smallest cycle containing that edge. In a degree-2 component only the
        // first edge needs a search, and it fixes the original order and direction of the loop.
        var candidates = new List<(List<double[]> Ring, HashSet<int>? Edges, double Area, int Component)>();
        var seenCycles = new HashSet<string>();
        var visitedSimpleLoops = new bool[componentCount];
        bool hasBranches = branchedComponents.Contains(true);
        var pathPrevNode = hasBranches ? new int[points.Count] : [];
        var pathPrevEdge = hasBranches ? new int[points.Count] : [];
        var pathQueue = new Queue<int>();
        for (int excluded = 0; excluded < graphEdges.Count; excluded++)
        {
            if (!active[excluded]) continue;
            var target = graphEdges[excluded];
            int component = componentByNode[target.A];
            if (!branchedComponents[component])
            {
                if (visitedSimpleLoops[component]) continue;
                visitedSimpleLoops[component] = true;
                var simpleRing = TraceSimpleRing(excluded, active);
                double simpleArea = NewellNormalArea(simpleRing).Area;
                if (simpleArea >= 1e-8) candidates.Add((simpleRing, null, simpleArea, component));
                continue;
            }
            Array.Fill(pathPrevNode, -1);
            pathQueue.Clear();
            pathPrevNode[target.A] = target.A;
            pathQueue.Enqueue(target.A);
            while (pathQueue.Count > 0 && pathPrevNode[target.B] < 0)
            {
                int node = pathQueue.Dequeue();
                for (int slot = adjacentStart[node]; slot < adjacentStart[node + 1]; slot++)
                {
                    int edgeIndex = adjacentEdges[slot];
                    if (edgeIndex == excluded || !active[edgeIndex]) continue;
                    var edge = graphEdges[edgeIndex];
                    int other = edge.A == node ? edge.B : edge.A;
                    if (pathPrevNode[other] >= 0) continue;
                    pathPrevNode[other] = node;
                    pathPrevEdge[other] = edgeIndex;
                    pathQueue.Enqueue(other);
                }
            }
            if (pathPrevNode[target.B] < 0) continue;

            var cycleNodes = new List<int>();
            var cycleEdges = new HashSet<int> { excluded };
            for (int node = target.B; ; node = pathPrevNode[node])
            {
                cycleNodes.Add(node);
                if (node == target.A) break;
                cycleEdges.Add(pathPrevEdge[node]);
            }
            cycleNodes.Reverse();
            if (cycleNodes.Count < 3) continue;
            string cycleKey = SortedKey(cycleEdges);
            if (!seenCycles.Add(cycleKey)) continue;
            var ring = cycleNodes.Select(i => points[i]).ToList();
            double area = NewellNormalArea(ring).Area;
            if (area >= 1e-8) candidates.Add((ring, cycleEdges, area, component));
        }

        // Shortest paths can prefer a collinear zero-area shortcut and never expose the real inner
        // cycle (roof reveals are a common example).
        int activeEdgeCount = active.Count(x => x);
        if (hasBranches && points.Count <= 48 && activeEdgeCount <= 64)
        {
            int cycleBudget = 4096;
            var visited = new bool[points.Count];
            void SearchCycles(int start, int node, List<int> pathNodes, List<int> pathEdges)
            {
                if (cycleBudget <= 0 || pathNodes.Count > 32) return;
                for (int slot = adjacentStart[node]; slot < adjacentStart[node + 1]; slot++)
                {
                    int edgeIndex = adjacentEdges[slot];
                    if (!active[edgeIndex]) continue;
                    var edge = graphEdges[edgeIndex];
                    int other = edge.A == node ? edge.B : edge.A;
                    if (other == start)
                    {
                        if (pathNodes.Count < 3) continue;
                        var cycleEdges = new HashSet<int>(pathEdges) { edgeIndex };
                        string cycleKey = SortedKey(cycleEdges);
                        if (!seenCycles.Add(cycleKey)) continue;
                        cycleBudget--;
                        var ring = pathNodes.Select(i => points[i]).ToList();
                        double area = NewellNormalArea(ring).Area;
                        if (area >= 1e-8)
                            candidates.Add((ring, cycleEdges, area, componentByNode[start]));
                        continue;
                    }
                    // The start is the smallest node in the cycle. This removes rotated duplicates;
                    // the edge-set key above removes the reverse traversal.
                    if (other < start || visited[other]) continue;
                    visited[other] = true;
                    pathNodes.Add(other);
                    pathEdges.Add(edgeIndex);
                    SearchCycles(start, other, pathNodes, pathEdges);
                    pathEdges.RemoveAt(pathEdges.Count - 1);
                    pathNodes.RemoveAt(pathNodes.Count - 1);
                    visited[other] = false;
                }
            }

            for (int start = 0; start < points.Count && cycleBudget > 0; start++)
            {
                int component = componentByNode[start];
                if (component < 0 || !branchedComponents[component]) continue;
                visited[start] = true;
                SearchCycles(start, start, new List<int> { start }, new List<int>());
                visited[start] = false;
            }
        }

        if (!includeContainingCycles)
        {
            // Per component, in ascending order, the first candidate in the order of discovery that no later one beats on
            // (area rounded to 8 places, extent, ring size): what OrderBy(...).ThenBy(...).ThenBy(...).First() gives, ties keep the earlier.
            bool Beats(int challenger, int best)
            {
                int order = Math.Round(candidates[challenger].Area, 8).CompareTo(Math.Round(candidates[best].Area, 8));
                if (order == 0) order = ExtentScore(candidates[challenger].Ring).CompareTo(ExtentScore(candidates[best].Ring));
                if (order == 0) order = candidates[challenger].Ring.Count.CompareTo(candidates[best].Ring.Count);
                return (preferLargestCyclePerComponent ? -order : order) < 0;
            }
            var bestByComponent = new SortedDictionary<int, int>();
            for (int index = 0; index < candidates.Count; index++)
                if (!bestByComponent.TryGetValue(candidates[index].Component, out int best) || Beats(index, best))
                    bestByComponent[candidates[index].Component] = index;
            var primary = new List<List<double[]>>(bestByComponent.Count);
            foreach (int best in bestByComponent.Values) primary.Add(candidates[best].Ring);
            return primary;
        }

        // A recovered graph component may contain an outer EdgeLoop and opening EdgeLoops joined by
        // non-boundary records.
        var result = new List<List<double[]>>();
        static double ExtentScore(List<double[]> ring)
        {
            double dx = ring.Max(p => p[0]) - ring.Min(p => p[0]);
            double dy = ring.Max(p => p[1]) - ring.Min(p => p[1]);
            double dz = ring.Max(p => p[2]) - ring.Min(p => p[2]);
            return dx * dx + dy * dy + dz * dz;
        }
        foreach (var component in candidates.GroupBy(c => c.Component).OrderBy(g => g.Key))
        {
            if (!branchedComponents[component.Key])
            {
                result.Add(component.First().Ring);
                continue;
            }
            var cycles = component.OrderBy(c => c.Area)
                .ThenBy(c => ExtentScore(c.Ring))
                .ThenBy(c => c.Ring.Count).ToList();
            var primary = cycles[0];
            var outerMatch = cycles.Skip(1)
                .Where(cycle => !cycle.Edges!.Overlaps(primary.Edges!))
                .Select(cycle =>
                {
                    bool contains = RingContains(cycle.Ring, primary.Ring, out bool touchesBoundary);
                    return (Cycle: cycle, Contains: contains, TouchesBoundary: touchesBoundary);
                })
                .Where(match => match.Contains)
                .OrderByDescending(match => match.Cycle.Area)
                .ThenByDescending(match => ExtentScore(match.Cycle.Ring))
                .FirstOrDefault();
            if (outerMatch.Cycle.Ring == null)
            {
                result.Add(primary.Ring);
                continue;
            }

            var outer = outerMatch.Cycle;
            result.Add(outer.Ring);
            // A true hole is strictly inside the outer boundary. A cycle touching that boundary
            // describes a notch/opening cut and must not become an IfcFaceBound.
            if (!outerMatch.TouchesBoundary) result.Add(primary.Ring);
            var selectedEdges = new HashSet<int>();
            selectedEdges.UnionWith(outer.Edges!);
            selectedEdges.UnionWith(primary.Edges!);
            foreach (var cycle in cycles)
            {
                if (cycle.Edges!.Overlaps(selectedEdges)
                    || !RingContains(outer.Ring, cycle.Ring, out bool touchesBoundary)
                    || touchesBoundary) continue;
                result.Add(cycle.Ring);
                selectedEdges.UnionWith(cycle.Edges);
            }
        }
        return result.OrderByDescending(ring => NewellNormalArea(ring).Area).ToList();

        static bool RingContains(IReadOnlyList<double[]> outer, IReadOnlyList<double[]> inner,
            out bool touchesBoundary)
        {
            touchesBoundary = false;
            var normal = NewellNormalArea(outer.ToList()).Normal;
            int dropAxis = Math.Abs(normal[0]) >= Math.Abs(normal[1])
                && Math.Abs(normal[0]) >= Math.Abs(normal[2]) ? 0
                : Math.Abs(normal[1]) >= Math.Abs(normal[2]) ? 1 : 2;
            (double X, double Y) Project(double[] point) => dropAxis switch
            {
                0 => (point[1], point[2]),
                1 => (point[0], point[2]),
                _ => (point[0], point[1]),
            };
            var polygon = outer.Select(Project).ToArray();
            foreach (var point3d in inner)
            {
                var point = Project(point3d);
                bool inside = false;
                bool onBoundary = false;
                for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
                {
                    var a = polygon[j];
                    var b = polygon[i];
                    double cross = (b.X - a.X) * (point.Y - a.Y)
                        - (b.Y - a.Y) * (point.X - a.X);
                    if (cross == 0
                        && point.X >= Math.Min(a.X, b.X) && point.X <= Math.Max(a.X, b.X)
                        && point.Y >= Math.Min(a.Y, b.Y) && point.Y <= Math.Max(a.Y, b.Y))
                    {
                        onBoundary = true;
                        break;
                    }
                    if ((a.Y > point.Y) != (b.Y > point.Y)
                        && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                }
                if (onBoundary)
                {
                    touchesBoundary = true;
                    continue;
                }
                if (!inside) return false;
            }
            return true;
        }
    }

    internal static List<(List<double[]> Outer, List<List<double[]>> Holes, double[] Normal)>
        ClassifyCoplanarRings(IReadOnlyList<List<double[]>> sourceRings, bool exactPredicates = false,
            HashSet<List<double[]>>? againstFileWalk = null)
    {
        // The rings of positive area, the largest first and equal areas in ring order (a stable sort).
        var rings = new List<(List<double[]> Ring, (double[] Normal, double Area) Shape)>(sourceRings.Count);
        for (int source = 0; source < sourceRings.Count; source++)
        {
            var ring = sourceRings[source];
            if (ring.Count < 3) continue;
            var shape = NewellNormalArea(ring);
            if (shape.Area > 0) rings.Add((ring, shape));
        }
        if (rings.Count == 0) return [];
        {
            // Insertion sort is stable, and the containment search below is quadratic in the rings anyway.
            var span = CollectionsMarshal.AsSpan(rings);
            for (int i = 1; i < span.Length; i++)
            {
                var item = span[i];
                int j = i - 1;
                while (j >= 0 && span[j].Shape.Area < item.Shape.Area) { span[j + 1] = span[j]; j--; }
                span[j + 1] = item;
            }
        }

        static bool StrictlyContains(IReadOnlyList<double[]> outer, double[] normal,
            IReadOnlyList<double[]> inner, bool exactPredicates)
        {
            int dropAxis = Math.Abs(normal[0]) >= Math.Abs(normal[1])
                && Math.Abs(normal[0]) >= Math.Abs(normal[2]) ? 0
                : Math.Abs(normal[1]) >= Math.Abs(normal[2]) ? 1 : 2;
            (double X, double Y) Project(double[] point) => dropAxis switch
            {
                0 => (point[1], point[2]),
                1 => (point[0], point[2]),
                _ => (point[0], point[1]),
            };
            var polygon = outer.Select(Project).ToArray();
            // A finite binary64 value is an integer multiple of 2^-1074. Keeping that integer makes
            // orientation exact, including subnormal values. No decimal conversion, tolerance, or
            // coordinate snapping is involved.
            static System.Numerics.BigInteger BinaryInteger(double value)
            {
                if (!double.IsFinite(value)) throw new ArgumentException("Nonfinite ring coordinate.");
                ulong bits = BitConverter.DoubleToUInt64Bits(value);
                int exponent = (int)((bits >> 52) & 0x7FF);
                ulong mantissa = bits & 0x000FFFFFFFFFFFFFul;
                if (exponent != 0) mantissa |= 0x0010000000000000ul;
                var integer = (System.Numerics.BigInteger)mantissa << Math.Max(0, exponent - 1);
                return (bits >> 63) == 0 ? integer : -integer;
            }
            var exactPolygon = exactPredicates
                ? polygon.Select(p => (X: BinaryInteger(p.X), Y: BinaryInteger(p.Y))).ToArray() : null;
            var decimalPolygon = exactPredicates ? null : new (decimal X, decimal Y)[polygon.Length];
            bool firstPoint = true;
            foreach (var point3d in inner)
            {
                var point = Project(point3d);
                var exactPoint = exactPredicates ? (X: BinaryInteger(point.X), Y: BinaryInteger(point.Y)) : default;
                var decimalPoint = exactPredicates ? default : (X: ExactDecimal.From(point.X), Y: ExactDecimal.From(point.Y));
                if (firstPoint && decimalPolygon != null)
                    decimalPolygon[0] = (ExactDecimal.From(polygon[0].X), ExactDecimal.From(polygon[0].Y));
                int winding = 0;
                for (int index = 0; index < polygon.Length; index++)
                {
                    int next = (index + 1) % polygon.Length;
                    var first = polygon[index];
                    var second = polygon[next];
                    int orientation;
                    if (exactPolygon != null)
                    {
                        var a = exactPolygon[index];
                        var b = exactPolygon[next];
                        orientation = ((b.X - a.X) * (exactPoint.Y - a.Y)
                            - (b.Y - a.Y) * (exactPoint.X - a.X)).Sign;
                        if (orientation == 0 && point.X >= Math.Min(first.X, second.X)
                            && point.X <= Math.Max(first.X, second.X)
                            && point.Y >= Math.Min(first.Y, second.Y)
                            && point.Y <= Math.Max(first.Y, second.Y)) return false;
                    }
                    else
                    {
                        var vertices = decimalPolygon!;
                        if (firstPoint && next != 0) vertices[next] = (ExactDecimal.From(second.X), ExactDecimal.From(second.Y));
                        var a = vertices[index];
                        var b = vertices[next];
                        decimal determinant = (b.X - a.X) * (decimalPoint.Y - a.Y)
                            - (b.Y - a.Y) * (decimalPoint.X - a.X);
                        orientation = Math.Sign(determinant);
                        if (orientation == 0
                            && decimalPoint.X >= Math.Min(a.X, b.X) && decimalPoint.X <= Math.Max(a.X, b.X)
                            && decimalPoint.Y >= Math.Min(a.Y, b.Y) && decimalPoint.Y <= Math.Max(a.Y, b.Y)) return false;
                    }
                    if (first.Y <= point.Y && point.Y < second.Y && orientation > 0) winding++;
                    else if (second.Y <= point.Y && point.Y < first.Y && orientation < 0)
                        winding--;
                }
                if (winding == 0) return false;
                firstPoint = false;
            }
            return true;
        }

        // A file walks a hole the other way round than the boundary it is in. Such a ring lies in the outer one even where a
        // chord of a circle nearly touching it leaves one of its points outside; the point farthest from the outer ring tells.
        var reaching = new HashSet<(int Outer, int Hole)>();
        bool WalkedAsHole(int outerAt, int innerAt)
        {
            var (outer, inner) = (rings[outerAt], rings[innerAt]);
            if (againstFileWalk == null) return false;
            double dot = 0;
            for (int axis = 0; axis < 3; axis++) dot += outer.Shape.Normal[axis] * inner.Shape.Normal[axis];
            if (againstFileWalk.Contains(outer.Ring) != againstFileWalk.Contains(inner.Ring)) dot = -dot;
            if (dot >= 0 || !BoxesMeet(outer.Ring, inner.Ring)) return false;
            var farthest = inner.Ring.MaxBy(point => Distance(point, NearestOnRing(outer.Ring, point)))!;
            if (!StrictlyContains(outer.Ring, outer.Shape.Normal, [farthest], exactPredicates)) return false;
            reaching.Add((outerAt, innerAt));
            return true;
        }

        // the two loops of one plane can differ across it by rounding noise
        static bool BoxesMeet(List<double[]> first, List<double[]> second) => Enumerable.Range(0, 3).All(axis =>
            first.Min(point => point[axis]) <= second.Max(point => point[axis]) + 1e-9
            && second.Min(point => point[axis]) <= first.Max(point => point[axis]) + 1e-9);

        static double Distance(double[] a, double[] b) =>
            Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));

        static double[] NearestOnRing(List<double[]> ring, double[] point)
        {
            var nearest = ring[0];
            double best = double.PositiveInfinity;
            for (int index = 0; index < ring.Count; index++)
            {
                double[] a = ring[index], b = ring[(index + 1) % ring.Count];
                double along = 0, length = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    along += (point[axis] - a[axis]) * (b[axis] - a[axis]);
                    length += (b[axis] - a[axis]) * (b[axis] - a[axis]);
                }
                double t = length == 0 ? 0 : Math.Clamp(along / length, 0, 1);
                double[] candidate = [a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]), a[2] + t * (b[2] - a[2])];
                double gap = Distance(point, candidate);
                if (gap < best) (nearest, best) = (candidate, gap);
            }
            return nearest;
        }

        var parent = new int[rings.Count];
        parent[0] = -1;
        var depth = new int[rings.Count];
        bool Holds(int candidate, int index) =>
            StrictlyContains(rings[candidate].Ring, rings[candidate].Shape.Normal, rings[index].Ring, exactPredicates)
            || WalkedAsHole(candidate, index);
        for (int index = 1; index < rings.Count; index++)
        {
            // The parent is the smallest larger ring that holds this one, the first in ring order among equal areas.
            // Rings are sorted by area, largest first, so the search walks back from this ring and stops at the first
            // area that has a ring holding it. WalkedAsHole records only the pairs it is asked about, and the holes
            // below read only the pair of a ring and its parent.
            double area = rings[index].Shape.Area;
            int found = -1;
            int candidate = index - 1;
            while (candidate >= 0 && rings[candidate].Shape.Area <= area) candidate--;
            for (; candidate >= 0; candidate--)
            {
                if (!Holds(candidate, index)) continue;
                found = candidate;
                double foundArea = rings[candidate].Shape.Area;
                for (int earlier = candidate - 1; earlier >= 0 && rings[earlier].Shape.Area == foundArea; earlier--)
                    if (Holds(earlier, index)) found = earlier;
                break;
            }
            parent[index] = found;
            depth[index] = found < 0 ? 0 : depth[found] + 1;
        }

        var result = new List<(
            List<double[]> Outer, List<List<double[]>> Holes, double[] Normal)>();
        for (int index = 0; index < rings.Count; index++)
        {
            if (depth[index] % 2 != 0) continue;
            var outer = rings[index].Ring;
            var normal = rings[index].Shape.Normal;
            var holes = new List<List<double[]>>();
            for (int candidate = 0; candidate < rings.Count; candidate++)
            {
                if (parent[candidate] != index || depth[candidate] % 2 != 1) continue;
                var hole = rings[candidate].Ring;
                var holeNormal = rings[candidate].Shape.Normal;
                double dot = holeNormal[0] * normal[0] + holeNormal[1] * normal[1]
                    + holeNormal[2] * normal[2];
                if (dot > 0) hole.Reverse();
                // A hole cannot reach past its boundary: the chords of the outer circle do, so such a point lies on
                // them. The loop as read, which the face keeps as its source loop, keeps its points.
                if (reaching.Contains((index, candidate)))
                {
                    var kept = new List<double[]>(hole.Count);
                    foreach (var point in hole)
                        kept.Add(StrictlyContains(outer, normal, [point], exactPredicates) ? point : NearestOnRing(outer, point));
                    hole = kept;
                }
                holes.Add(hole);
            }
            result.Add((outer, holes, normal));
        }
        return result;
    }

    // The rings of at least 1e-6 square feet with their Newell normal and area, the largest first
    // and equal areas in ring order, as a stable OrderByDescending of the area gives them.
    private static List<(List<double[]> Ring, (double[] Normal, double Area) Shape)> RingsByArea(List<List<double[]>> source)
    {
        var rings = new List<(List<double[]> Ring, (double[] Normal, double Area) Shape)>(source.Count);
        foreach (var ring in CollectionsMarshal.AsSpan(source))
        {
            var shape = NewellNormalArea(ring);
            if (shape.Area >= 1e-6) rings.Add((ring, shape));
        }
        // Insertion sort is stable; a face has few rings.
        var span = CollectionsMarshal.AsSpan(rings);
        for (int i = 1; i < span.Length; i++)
        {
            var item = span[i];
            int j = i - 1;
            while (j >= 0 && span[j].Shape.Area < item.Shape.Area) { span[j + 1] = span[j]; j--; }
            span[j + 1] = item;
        }
        return rings;
    }

    private static (double[] Normal, double Area) NewellNormalArea(List<double[]> ring)
    {
        var (x, y, z, area) = NewellComponents(ring);
        return ([x, y, z], area);
    }

    internal static (double X, double Y, double Z, double Area) NewellComponents(List<double[]> ring)
    {
        double nx = 0, ny = 0, nz = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % ring.Count];
            nx += (a[1] - b[1]) * (a[2] + b[2]);
            ny += (a[2] - b[2]) * (a[0] + b[0]);
            nz += (a[0] - b[0]) * (a[1] + b[1]);
        }
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        double area = len / 2;
        if (len > 1e-12) { nx /= len; ny /= len; nz /= len; }
        return (nx, ny, nz, area);
    }


}
