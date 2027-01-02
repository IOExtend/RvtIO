using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Parsing;

/// <summary>Stores the expanded face lists of a scene read in the caller's geometry scratch stream.</summary>
internal sealed class GeometryFaceStore(PartitionChunks.Backing storage, bool? compact = null)
{
    private const int PageBytes = 64 * 1024;
    private const int DeferredAxisMarker = -2;
    private const int FirstCornerOrigin = -2;
    private readonly bool compactFields = compact
        ?? Environment.GetEnvironmentVariable("RVTIO_COMPACT_FACE_ARCHIVE") == "1";
    private readonly ParameterArchiveWriter output = new();
    private readonly object pageLock = new();
    private Page? cachedPage;
    private Placement? cachedPlacement;
    private GeoFace[]? cachedFaces;

    internal void Archive(Element element)
    {
        ArchiveBody(element.Geometry);
        ArchiveBody(element.SerializedComputedSymbolGeometry);
    }

    internal void ArchiveForExport(Element element)
    {
        ArchiveForExport(element.Geometry);
        ArchiveForExport(element.SerializedComputedSymbolGeometry);
        ArchiveForExport(element.FamilyCutGeometry);
    }

    private void ArchiveForExport(GeometryData? geometry)
    {
        if (geometry == null) return;
        geometry.ArchiveFaces(StoreForExport);
        geometry.ArchiveMeshNodes(StoreMeshNodes);
    }

    private readonly MemoryStream nodeOutput = new();
    private BrowserGRepWire? nodeCodec;
    // The face topology of a node is stored once while a node still holds it: the placements of a symbol hold the faces of
    // the symbol's nodes, each with a placement of its own.
    private readonly ConditionalWeakTable<IReadOnlyList<RvtIO.Geometry.Meshing.BrFace>, StoredNodeFaces> storedFaces = new();

    private sealed class StoredNodeFaces(Func<IReadOnlyList<RvtIO.Geometry.Meshing.BrFace>> read)
    {
        private WeakReference<IReadOnlyList<RvtIO.Geometry.Meshing.BrFace>>? restored;

        internal IReadOnlyList<RvtIO.Geometry.Meshing.BrFace> Read()
        {
            lock (this)
            {
                if (restored?.TryGetTarget(out var faces) == true) return faces;
                faces = read();
                restored = new(faces);
                return faces;
            }
        }
    }

    private readonly record struct StoredNode(GeometryNode Header, StoredNodeFaces Faces);

    // A node keeps its own fields; its faces are written as the geometry replay archive writes a block, in a geometry that
    // holds only a node with them.
    private Func<List<GeometryNode>>? StoreMeshNodes(List<GeometryNode> nodes)
    {
        var stored = new StoredNode[nodes.Count];
        lock (nodeOutput)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (!storedFaces.TryGetValue(node.Faces, out var faces))
                {
                    if (StoreFaces(node.Faces) is not { } read) return null;
                    faces = new StoredNodeFaces(read);
                    storedFaces.Add(node.Faces, faces);
                }
                stored[i] = new(node with { Faces = [] }, faces);
            }
        }
        return () =>
        {
            var restored = new List<GeometryNode>(stored.Length);
            foreach (var (header, faces) in stored) restored.Add(header with { Faces = faces.Read() });
            return restored;
        };
    }

    private Func<IReadOnlyList<RvtIO.Geometry.Meshing.BrFace>>? StoreFaces(IReadOnlyList<RvtIO.Geometry.Meshing.BrFace> faces)
    {
        nodeOutput.SetLength(0);
        nodeCodec ??= new BrowserGRepWire(writer: new BinaryWriter(nodeOutput));
        if (!nodeCodec.TryWriteArchive(new GRepData { Faces = [], MeshNodes = [new GeometryNode(0, 0, faces, 0)] },
                allowDeferredRootQuantities: false, out var profiles, out var surfaces))
            return null;
        var chunk = storage.Add(nodeOutput.GetBuffer().AsSpan(0, checked((int)nodeOutput.Length)));
        return () =>
        {
            // The faces are decoded before another chunk is read, and the bytes of recent mesh-node records stay in the
            // store's buffers so a replay after a collection reads them there again instead of from the scratch stream.
            lock (pageLock)
            {
                var encoded = ReadRecentBytes(chunk);
                var geometry = new BrowserGRepWire(encoded, profiles, surfaces).ReadRecord(0, encoded.Length);
                return geometry.MeshNodes is [var node] ? node.Faces
                    : throw new InvalidDataException("The stored faces of a mesh node did not read back.");
            }
        };
    }

    private IReadOnlyList<GeoFace> StoreForExport(List<GeoFace> faces) => Store(faces, retainSourceLoops: true);

    private readonly GeometryData.SharedTopology topology = new();

    private void ArchiveBody(GeometryData? body)
    {
        if (body == null) return;
        body.ArchiveFaces(faces => Store(faces, retainSourceLoops: false));
        body.KeepSceneMeshNodeFacts(topology);
        topology.Share(body);
        body.RootBoundingBox = null; // read by the IFC export only
    }

    private IReadOnlyList<GeoFace> Store(List<GeoFace> faces, bool retainSourceLoops)
    {
        output.Reset();
        var pages = new List<Page>();
        List<ExportSourceLoops>? sourceLoops = null;
        List<(int Face, bool Drawn, ExactSurface Surface)>? surfaces = null;
        int first = 0;
        int omittedBytes = 0;
        bool canPlace = true;
        for (int i = 0; i < faces.Count; i++)
        {
            var face = faces[i];
            if (retainSourceLoops && (face.FirstSourceLoop != null || face.SourceLoops != null))
                (sourceLoops ??= []).Add(new(i - first, face.FirstSourceLoop, face.SourceLoops));
            if (face.Surface is { } surface) (surfaces ??= []).Add((i - first, false, surface));
            if (face.DrawnDuplicate?.Surface is { } drawnSurface) (surfaces ??= []).Add((i - first, true, drawnSurface));
            // A restored page still owns separate origins. Budget them when splitting
            // pages so large polygons keep the same placement and replay limits.
            omittedBytes += WriteFace(output, face, retainSourceLoops);
            long restoredBytes = (long)output.Length + omittedBytes;
            if (restoredBytes < PageBytes && i + 1 < faces.Count) continue;
            if (restoredBytes > 2 * PageBytes) canPlace = false;
            omittedBytes = 0;
            var block = storage.Add(output.Written);
            pages.Add(new Page(first, i + 1, block, sourceLoops, surfaces));
            sourceLoops = null;
            surfaces = null;
            first = i + 1;
            output.Reset();
        }
        return new FaceList(this, pages.ToArray(), faces.Count, canPlace);
    }

    // A direct placement only removes faces. With no cuts and the same count,
    // every face still occupies its source slot, even across page boundaries.
    internal static void ArchivePlacement(GeometryData body, IReadOnlyList<GeoFace> source, GRepInstance instance, double[]? bounds)
    {
        if (PlacedFaces(source, body.Faces.Count, instance, bounds) is { } placed)
            body.ArchiveFaces(_ => placed);
    }

    internal static IReadOnlyList<GeoFace>? PlacedFaces(IReadOnlyList<GeoFace> source, int count,
        GRepInstance instance, double[]? bounds)
    {
        if (source is not FaceList { CanPlace: true } pages || pages.Count != count) return null;
        return pages.Place(new Placement((double[])instance.Transform.Clone(), instance.NodeOrder, (double[]?)bounds?.Clone()));
    }

    private sealed record Placement(double[] Transform, long Order, double[]? Bounds)
    {
        internal GeoFace[] Apply(GeoFace[] faces)
        {
            var local = new GeometryData { Faces = [.. faces] };
            var placed = ElementBuilder.TransformGeometry(local, Transform, omitUnassignedNodes: true);
            if (placed != null && Bounds != null)
            {
                var original = placed;
                placed = ElementBuilder.ClipGeometryToBounds(placed, Bounds, out bool clipped, ownsSource: true);
                if (clipped || ReferenceEquals(original, placed))
                    throw new InvalidDataException("An archived placement changed its clipping on replay.");
            }
            if (placed == null || placed.Faces.Count != faces.Length)
                throw new InvalidDataException("An archived placement lost faces on replay.");
            var result = new GeometryData();
            ElementBuilder.AppendPlacedGeometry(result, placed, Order);
            return result.Faces.ToArray();
        }
    }

    private GeoFace[] ReadPage(Page page, Placement? placement)
    {
        lock (pageLock)
        {
            if (ReferenceEquals(cachedPage, page) && ReferenceEquals(cachedPlacement, placement)) return cachedFaces!;
            var reader = new ParameterArchiveReader(ReadRecentBytes(page.Block).Span);
            var faces = new GeoFace[page.End - page.First];
            for (int i = 0; i < faces.Length; i++) faces[i] = ReadFace(ref reader);
            if (reader.HasRemaining) throw new InvalidDataException("Trailing bytes in archived face page.");
            if (page.SourceLoops != null)
                foreach (var loops in page.SourceLoops)
                {
                    faces[loops.Face].FirstSourceLoop = loops.First;
                    faces[loops.Face].SourceLoops = loops.All;
                }
            if (page.Surfaces != null)
                foreach (var (index, drawn, surface) in page.Surfaces)
                    (drawn ? faces[index].DrawnDuplicate! : faces[index]).Surface = surface;
            if (placement != null) faces = placement.Apply(faces);
            if (page.Block.Length <= 2 * PageBytes)
            {
                cachedPlacement = placement;
                cachedPage = page;
                cachedFaces = faces;
            }
            return faces;
        }
    }

    // The bytes of the face pages and mesh-node records read last, in buffers this store keeps. A page is larger than the
    // runtime's large-object threshold, so reading each page into an array of its own made the collector run full collections
    // again and again in the browser. The export reads the same pages again, so the buffers also keep the pages a cache of the
    // storage would have kept. Mesh-node records share the topology of their faces only through weak references, so a replay
    // after a collection reads them again as well and finds their bytes here. Short chunks stay on the exact-size cache of the
    // storage so reading them allocates no slot of its own.
    private const int RecentPages = 16;
    private const int RecentPageBytes = 2 * PageBytes;
    private const int SmallChunkBytes = 8 * 1024;
    private readonly PartitionChunks.Chunk?[] recentChunks = new PartitionChunks.Chunk?[RecentPages];
    private readonly byte[]?[] recentBytes = new byte[RecentPages][];
    private int nextRecent;

    // Callers keep pageLock until they are done with the bytes: the next read into the same buffer overwrites them.
    private ReadOnlyMemory<byte> ReadRecentBytes(PartitionChunks.Chunk chunk)
    {
        if (chunk.Length > RecentPageBytes || chunk.Length <= SmallChunkBytes) return storage.Read(chunk);
        for (int i = 0; i < RecentPages; i++)
            if (ReferenceEquals(recentChunks[i], chunk)) return recentBytes[i].AsMemory(0, chunk.Length);
        int slot = nextRecent;
        nextRecent = (slot + 1) % RecentPages;
        var buffer = recentBytes[slot] ??= new byte[RecentPageBytes];
        recentChunks[slot] = null;
        storage.ReadSlice(chunk, 0, buffer.AsSpan(0, chunk.Length));
        recentChunks[slot] = chunk;
        return buffer.AsMemory(0, chunk.Length);
    }

    // IFC groups regions of the same serialized face by shared source loop identity.
    private readonly record struct ExportSourceLoops(int Face, IReadOnlyList<double[]>? First,
        IReadOnlyList<List<double[]>>? All);

    private sealed record Page(int First, int End, PartitionChunks.Chunk Block, List<ExportSourceLoops>? SourceLoops,
        List<(int Face, bool Drawn, ExactSurface Surface)>? Surfaces);

    private sealed class FaceList(GeometryFaceStore store, Page[] pages, int count, bool canPlace, Placement? placement = null) : IReadOnlyList<GeoFace>
    {
        // A single polygon can be larger than a page. Avoid holding two copies
        // of such a polygon while applying its transform.
        internal bool CanPlace { get; } = canPlace;
        internal FaceList Place(Placement transform) => new(store, pages, count, false, transform);

        public int Count => count;
        public GeoFace this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                int lo = 0, hi = pages.Length - 1;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (index < pages[mid].End) hi = mid;
                    else lo = mid + 1;
                }
                return store.ReadPage(pages[lo], placement)[index - pages[lo].First];
            }
        }

        public IEnumerator<GeoFace> GetEnumerator()
        {
            foreach (var page in pages)
                foreach (var face in store.ReadPage(page, placement))
                    yield return face;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Flags]
    private enum FaceFields : ushort
    {
        Envelope = 1 << 0,
        InnerLoops = 1 << 1,
        OuterVertices = 1 << 2,
        InnerVertices = 1 << 3,
        AlternativeVertices = 1 << 4,
        CylinderOrigin = 1 << 5,
        CylinderAxis = 1 << 6,
        CylinderReferenceDirection = 1 << 7,
        MeshEdgeBounds = 1 << 8,
        MeshPlaneCorners = 1 << 9,
        MeshArcs = 1 << 10,
        PlaneXAxis = 1 << 11,
        PlaneYAxis = 1 << 12,
        FirstSourceLoop = 1 << 13,
        SourceLoops = 1 << 14,
        EdgeIndices = 1 << 15,
        All = ushort.MaxValue,
    }

    // The members that few faces have: one byte tells which of them follow, in both forms of a face.
    [Flags]
    private enum RareFields : byte
    {
        ModelPattern = 1 << 0,
        SurfaceRegions = 1 << 1,
        PolyMeshStyle = 1 << 2,
        PolygonMesh = 1 << 3,
        ExcludedFromTopPlan = 1 << 4,
        StoredPoints = 1 << 5,
        DrawnDuplicate = 1 << 6,
        PlacedFromUnfilled = 1 << 7,
    }

    private int WriteFace(ParameterArchiveWriter writer, GeoFace face, bool retainSourceLoops)
    {
        var firstSourceLoop = retainSourceLoops ? null : face.FirstSourceLoop;
        var sourceLoops = retainSourceLoops ? null : face.SourceLoops;
        var fields = FaceFields.All;
        if (compactFields)
        {
            fields =
                (face.Envelope != null ? FaceFields.Envelope : 0)
                | (face.InnerLoops != null ? FaceFields.InnerLoops : 0)
                | (face.OuterVertices != null ? FaceFields.OuterVertices : 0)
                | (face.InnerVertices != null ? FaceFields.InnerVertices : 0)
                | (face.AlternativeOuterVertices != null ? FaceFields.AlternativeVertices : 0)
                | (face.AnalyticCylinderOrigin != null ? FaceFields.CylinderOrigin : 0)
                | (face.AnalyticCylinderAxis != null ? FaceFields.CylinderAxis : 0)
                | (face.AnalyticCylinderReferenceDirection != null ? FaceFields.CylinderReferenceDirection : 0)
                | (face.MeshEdgeBounds != null ? FaceFields.MeshEdgeBounds : 0)
                | (face.MeshPlaneEnvelopeCorners != null ? FaceFields.MeshPlaneCorners : 0)
                | (face.MeshArcs != null ? FaceFields.MeshArcs : 0)
                | (face.PlaneXAxis != null ? FaceFields.PlaneXAxis : 0)
                | (face.PlaneYAxis != null ? FaceFields.PlaneYAxis : 0)
                | (firstSourceLoop != null ? FaceFields.FirstSourceLoop : 0)
                | (sourceLoops != null ? FaceFields.SourceLoops : 0)
                | (face.EdgeIndices != null ? FaceFields.EdgeIndices : 0);
            writer.WriteUInt16((ushort)fields);
        }
        writer.Write(face.RenderStyleId.HasValue);
        if (face.RenderStyleId is { } renderStyleId) writer.Write(renderStyleId);
        // Mesh origins often coincide with the first corner. Preserve the exact bits
        // of signed zero and NaN payloads when the two triples are distinct arrays.
        var origin = face.Origin;
        bool fromCorner = compactFields && origin is { Length: 3 } && face.OuterVertices is { Count: > 0 } outer
            && outer[0] is { Length: 3 } first && (ReferenceEquals(origin, first)
                || MemoryMarshal.AsBytes(origin.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(first.AsSpan())));
        if (fromCorner)
            writer.Write(FirstCornerOrigin);
        else
            WriteArray(writer, origin);
        WriteAxis(writer, face.StoredXVector);
        WriteAxis(writer, face.StoredYVector);
        WriteArray(writer, face.Normal);
        if ((fields & FaceFields.Envelope) != 0) WriteArray(writer, face.Envelope);
        writer.Write(face.Area.HasValue);
        if (face.Area is { } area) writer.Write(area);
        if ((fields & FaceFields.InnerLoops) != 0) WriteRing(writer, face.InnerLoops);
        if ((fields & FaceFields.OuterVertices) != 0) WriteRing(writer, face.OuterVertices);
        if ((fields & FaceFields.InnerVertices) != 0) WriteRings(writer, face.InnerVertices);
        if ((fields & FaceFields.AlternativeVertices) != 0) WriteRing(writer, face.AlternativeOuterVertices);
        if ((fields & FaceFields.CylinderOrigin) != 0) WriteArray(writer, face.AnalyticCylinderOrigin);
        if ((fields & FaceFields.CylinderAxis) != 0) WriteArray(writer, face.AnalyticCylinderAxis);
        if ((fields & FaceFields.CylinderReferenceDirection) != 0) WriteArray(writer, face.AnalyticCylinderReferenceDirection);
        writer.Write(face.AnalyticCylinderRadius);
        if ((fields & FaceFields.MeshEdgeBounds) != 0) WriteArray(writer, face.MeshEdgeBounds);
        if ((fields & FaceFields.MeshPlaneCorners) != 0) WriteArray(writer, face.MeshPlaneEnvelopeCorners);
        if ((fields & FaceFields.MeshArcs) != 0) WriteArcs(writer, face.MeshArcs);
        writer.Write(face.QuadratureArea.HasValue);
        if (face.QuadratureArea is { } quadratureArea) writer.Write(quadratureArea);
        writer.Write(face.CurvedSurface);
        writer.Write(face.PlaneSurface);
        if ((fields & FaceFields.PlaneXAxis) != 0) WriteArray(writer, face.PlaneXAxis);
        if ((fields & FaceFields.PlaneYAxis) != 0) WriteArray(writer, face.PlaneYAxis);
        writer.WriteUInt32(face.SourceFace);
        writer.WriteUInt32(face.MeshMarker);
        if ((fields & FaceFields.FirstSourceLoop) != 0) WriteRing(writer, firstSourceLoop);
        if ((fields & FaceFields.SourceLoops) != 0) WriteRings(writer, sourceLoops);
        writer.Write(face.GeometryNode);
        writer.Write(face.NodeOrder);
        writer.Write(face.GeometryStyle);
        writer.Write(face.GInfoFlags.HasValue);
        if (face.GInfoFlags is { } gInfoFlags) writer.WriteUInt32(gInfoFlags);
        // A placed copy of a retired or hidden face has no flags of its own and stays undrawn.
        writer.Write(face.PlacedFromRetired);
        writer.Write(face.PlacedFromHidden);
        writer.Write(face.VoidForm);
        writer.Write(face.VoidFormForUntakenNode);
        writer.Write(face.GInfoTag);
        writer.Write(face.NestedRenderStyleId.HasValue);
        if (face.NestedRenderStyleId is { } nestedRenderStyleId) writer.Write(nestedRenderStyleId);
        if ((fields & FaceFields.EdgeIndices) != 0) WriteArray(writer, face.EdgeIndices);
        var rare = (face.ModelPattern != null ? RareFields.ModelPattern : 0)
            | (face.SurfaceRegions != null ? RareFields.SurfaceRegions : 0)
            | (face.PolyMeshStyle != -1 ? RareFields.PolyMeshStyle : 0)
            | (face.PolygonMesh ? RareFields.PolygonMesh : 0)
            | (face.ExcludedFromTopPlan ? RareFields.ExcludedFromTopPlan : 0)
            | (face.StoredPoints != null ? RareFields.StoredPoints : 0)
            | (face.DrawnDuplicate != null ? RareFields.DrawnDuplicate : 0)
            | (face.PlacedFromUnfilled ? RareFields.PlacedFromUnfilled : 0);
        writer.Write((byte)rare);
        if ((rare & RareFields.ModelPattern) != 0) WritePattern(writer, face.ModelPattern!);
        if ((rare & RareFields.SurfaceRegions) != 0) WriteRegions(writer, face.SurfaceRegions!);
        if ((rare & RareFields.PolyMeshStyle) != 0) writer.Write(face.PolyMeshStyle);
        if ((rare & RareFields.StoredPoints) != 0) WriteRing(writer, face.StoredPoints);
        int saved = fromCorner ? 3 * sizeof(double) : 0;
        if (face.DrawnDuplicate is { } drawn) saved += WriteFace(writer, drawn, retainSourceLoops: false);
        return saved;
    }

    private GeoFace ReadFace(ref ParameterArchiveReader reader, bool allowDrawnDuplicate = true)
    {
        var fields = compactFields ? (FaceFields)reader.ReadUInt16() : FaceFields.All;
        int? renderStyleId = reader.ReadBoolean() ? reader.ReadInt32() : null;
        int length = reader.ReadInt32();
        bool fromCorner = compactFields && length == FirstCornerOrigin;
        var origin = fromCorner ? new double[3] : ReadArray<double>(ref reader, length)!;
        var face = new GeoFace(origin, ReadAxis(ref reader), ReadAxis(ref reader), ReadArray<double>(ref reader)!)
        {
            RenderStyleId = renderStyleId,
            Envelope = (fields & FaceFields.Envelope) != 0 ? ReadArray<double>(ref reader) : null,
            Area = reader.ReadBoolean() ? reader.ReadDouble() : null,
            InnerLoops = (fields & FaceFields.InnerLoops) != 0 ? ReadRing(ref reader) : null,
            OuterVertices = (fields & FaceFields.OuterVertices) != 0 ? ReadRing(ref reader) : null,
            InnerVertices = (fields & FaceFields.InnerVertices) != 0 ? ReadRings(ref reader) : null,
            AlternativeOuterVertices = (fields & FaceFields.AlternativeVertices) != 0 ? ReadRing(ref reader) : null,
            AnalyticCylinderOrigin = (fields & FaceFields.CylinderOrigin) != 0 ? ReadArray<double>(ref reader) : null,
            AnalyticCylinderAxis = (fields & FaceFields.CylinderAxis) != 0 ? ReadArray<double>(ref reader) : null,
            AnalyticCylinderReferenceDirection = (fields & FaceFields.CylinderReferenceDirection) != 0 ? ReadArray<double>(ref reader) : null,
            AnalyticCylinderRadius = reader.ReadDouble(),
            MeshEdgeBounds = (fields & FaceFields.MeshEdgeBounds) != 0 ? ReadArray<double>(ref reader) : null,
            MeshPlaneEnvelopeCorners = (fields & FaceFields.MeshPlaneCorners) != 0 ? ReadArray<double>(ref reader) : null,
            MeshArcs = (fields & FaceFields.MeshArcs) != 0 ? ReadArcs(ref reader) : null,
            QuadratureArea = reader.ReadBoolean() ? reader.ReadDouble() : null,
            CurvedSurface = reader.ReadBoolean(),
            PlaneSurface = reader.ReadBoolean(),
            PlaneXAxis = (fields & FaceFields.PlaneXAxis) != 0 ? ReadArray<double>(ref reader) : null,
            PlaneYAxis = (fields & FaceFields.PlaneYAxis) != 0 ? ReadArray<double>(ref reader) : null,
            SourceFace = reader.ReadUInt32(),
            MeshMarker = reader.ReadUInt32(),
            FirstSourceLoop = (fields & FaceFields.FirstSourceLoop) != 0 ? ReadRing(ref reader) : null,
            SourceLoops = (fields & FaceFields.SourceLoops) != 0 ? ReadRings(ref reader) : null,
            GeometryNode = reader.ReadInt32(),
            NodeOrder = reader.ReadInt64(),
            GeometryStyle = reader.ReadInt32(),
            GInfoFlags = reader.ReadBoolean() ? reader.ReadUInt32() : null,
            PlacedFromRetired = reader.ReadBoolean(),
            PlacedFromHidden = reader.ReadBoolean(),
            VoidForm = reader.ReadBoolean(),
            VoidFormForUntakenNode = reader.ReadBoolean(),
            GInfoTag = reader.ReadInt32(),
            NestedRenderStyleId = reader.ReadBoolean() ? reader.ReadInt32() : null,
            EdgeIndices = (fields & FaceFields.EdgeIndices) != 0 ? ReadArray<int>(ref reader)?.ToList() : null,
        };
        var rare = (RareFields)reader.ReadByte();
        if (!allowDrawnDuplicate && (rare & RareFields.DrawnDuplicate) != 0)
            throw new InvalidDataException("Nested display face in archived face page.");
        if ((rare & RareFields.ModelPattern) != 0) face.ModelPattern = ReadPattern(ref reader);
        if ((rare & RareFields.SurfaceRegions) != 0) face.SurfaceRegions = ReadRegions(ref reader);
        if ((rare & RareFields.PolyMeshStyle) != 0) face.PolyMeshStyle = reader.ReadInt32();
        face.PolygonMesh = (rare & RareFields.PolygonMesh) != 0;
        face.ExcludedFromTopPlan = (rare & RareFields.ExcludedFromTopPlan) != 0;
        face.PlacedFromUnfilled = (rare & RareFields.PlacedFromUnfilled) != 0;
        if ((rare & RareFields.StoredPoints) != 0) face.StoredPoints = ReadRing(ref reader);
        if ((rare & RareFields.DrawnDuplicate) != 0) face.DrawnDuplicate = ReadFace(ref reader, allowDrawnDuplicate: false);
        if (fromCorner)
        {
            if (face.OuterVertices is not { Count: > 0 } outer || outer[0] is not { Length: 3 } first)
                throw new InvalidDataException("Missing first corner for the archived face origin.");
            // Callers can edit the origin independently of the polygon.
            first.AsSpan().CopyTo(origin);
        }
        return face;
    }

    private static void WriteArray<T>(ParameterArchiveWriter writer, T[]? values) where T : unmanaged
    {
        writer.Write(values?.Length ?? -1);
        if (values != null) writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private static void WriteAxis(ParameterArchiveWriter writer, double[] axis)
    {
        if (ReferenceEquals(axis, GeoFace.DeferredAxis)) writer.Write(DeferredAxisMarker);
        else WriteArray(writer, axis);
    }

    private static double[] ReadAxis(ref ParameterArchiveReader reader)
    {
        int count = reader.ReadInt32();
        return count == DeferredAxisMarker ? GeoFace.DeferredAxis : ReadArray<double>(ref reader, count)!;
    }

    private static T[]? ReadArray<T>(ref ParameterArchiveReader reader) where T : unmanaged =>
        ReadArray<T>(ref reader, reader.ReadInt32());

    private static T[]? ReadArray<T>(ref ParameterArchiveReader reader, int count) where T : unmanaged
    {
        if (count == -1) return null;
        CheckCount(count, Unsafe.SizeOf<T>(), reader.Remaining);
        var values = new T[count];
        var bytes = MemoryMarshal.AsBytes(values.AsSpan());
        reader.Take(bytes.Length).CopyTo(bytes);
        return values;
    }

    private static void CheckCount(int count, int minimumBytes, int remaining)
    {
        if ((uint)count > (uint)(remaining / minimumBytes))
            throw new InvalidDataException("Invalid count in archived face page.");
    }

    private const int PointBytes = 3 * sizeof(double);

    private static void WriteRing(ParameterArchiveWriter writer, IReadOnlyList<double[]>? ring)
    {
        if (ring == null)
        {
            writer.Write(-1);
            return;
        }
        int count = ring.Count;
        bool triples = count != 0;
        for (int i = 0; i < count; i++)
            if (ring[i] is not { Length: 3 })
            {
                triples = false;
                break;
            }
        // Count -1 denotes null. Lower counts encode nonempty rings of fixed-size triples.
        writer.Write(triples ? -count - 1 : count);
        if (!triples)
        {
            for (int i = 0; i < count; i++) WriteArray(writer, ring[i]);
            return;
        }
        var bytes = writer.Reserve(checked(count * PointBytes));
        for (int i = 0; i < count; i++)
            MemoryMarshal.AsBytes(ring[i].AsSpan()).CopyTo(bytes.Slice(i * PointBytes, PointBytes));
    }

    private static List<double[]>? ReadRing(ref ParameterArchiveReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        bool triples = count < -1;
        if (triples) count = -(count + 1);
        CheckCount(count, triples ? PointBytes : sizeof(int), reader.Remaining);
        var points = new List<double[]>(count);
        if (!triples)
        {
            for (int i = 0; i < count; i++) points.Add(ReadArray<double>(ref reader)!);
            return points;
        }
        var bytes = reader.Take(count * PointBytes);
        for (int i = 0; i < count; i++)
        {
            var point = bytes.Slice(i * PointBytes, PointBytes);
            points.Add(MemoryMarshal.Cast<byte, double>(point).ToArray());
        }
        return points;
    }

    private static void WritePattern(ParameterArchiveWriter writer, ModelFacePattern pattern)
    {
        writer.Write(pattern.PatternId);
        WriteArray(writer, pattern.Origin);
        WriteArray(writer, pattern.U);
        WriteArray(writer, pattern.V);
        writer.Write(pattern.Color);
    }

    private static ModelFacePattern ReadPattern(ref ParameterArchiveReader reader) => new(reader.ReadInt32(),
        ReadArray<double>(ref reader)!, ReadArray<double>(ref reader)!, ReadArray<double>(ref reader)!, reader.ReadInt32());

    private static void WriteRegions(ParameterArchiveWriter writer, IReadOnlyList<SurfaceMaterialRegion> regions)
    {
        writer.Write(regions.Count);
        foreach (var region in regions)
        {
            writer.Write(region.MaterialId);
            WriteRing(writer, region.Outer);
            WriteRings(writer, region.Holes);
            writer.Write(region.Tag.HasValue);
            if (region.Tag is int tag) writer.Write(tag);
        }
    }

    private static List<SurfaceMaterialRegion> ReadRegions(ref ParameterArchiveReader reader)
    {
        int count = reader.ReadInt32();
        // A region holds at least a material id and two counts.
        CheckCount(count, 3 * sizeof(int), reader.Remaining);
        var regions = new List<SurfaceMaterialRegion>(count);
        for (int i = 0; i < count; i++)
            regions.Add(new(reader.ReadInt32(), ReadRing(ref reader)!, ReadRings(ref reader)!) { Tag = reader.ReadBoolean() ? reader.ReadInt32() : null });
        return regions;
    }

    private static void WriteRings(ParameterArchiveWriter writer, IReadOnlyList<List<double[]>>? rings)
    {
        writer.Write(rings?.Count ?? -1);
        if (rings != null)
            foreach (var ring in rings) WriteRing(writer, ring);
    }

    private static List<List<double[]>>? ReadRings(ref ParameterArchiveReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        CheckCount(count, sizeof(int), reader.Remaining);
        var rings = new List<List<double[]>>(count);
        for (int i = 0; i < count; i++) rings.Add(ReadRing(ref reader)!);
        return rings;
    }

    private static void WriteArcs(ParameterArchiveWriter writer, IReadOnlyList<Arc>? arcs)
    {
        writer.Write(arcs?.Count ?? -1);
        if (arcs == null) return;
        foreach (var arc in arcs)
        {
            WriteArray(writer, arc.Centre);
            WriteArray(writer, arc.X);
            WriteArray(writer, arc.Y);
            writer.Write(arc.Radius);
            writer.Write(arc.First);
            writer.Write(arc.Last);
            writer.WriteUInt32(arc.Edge);
        }
    }

    private static List<Arc>? ReadArcs(ref ParameterArchiveReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        const int minimumArcBytes = 3 * sizeof(int) + 3 * sizeof(double) + sizeof(uint);
        CheckCount(count, minimumArcBytes, reader.Remaining);
        var arcs = new List<Arc>(count);
        for (int i = 0; i < count; i++)
            arcs.Add(new Arc(ReadArray<double>(ref reader)!, ReadArray<double>(ref reader)!, ReadArray<double>(ref reader)!,
                reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadUInt32()));
        return arcs;
    }

    private static void WriteArray(ParameterArchiveWriter writer, List<int>? values)
    {
        writer.Write(values?.Count ?? -1);
        if (values != null) writer.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(values)));
    }
}
