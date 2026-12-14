using System.Collections;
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
    private readonly MemoryStream output = new(PageBytes);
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
        element.Geometry?.ArchiveFaces(StoreForExport);
        element.SerializedComputedSymbolGeometry?.ArchiveFaces(StoreForExport);
        element.FamilyCutGeometry?.ArchiveFaces(StoreForExport);
    }

    private IReadOnlyList<GeoFace> StoreForExport(List<GeoFace> faces) => Store(faces, retainSourceLoops: true);

    private void ArchiveBody(GeometryData? body)
    {
        if (body == null) return;
        body.ArchiveFaces(faces => Store(faces, retainSourceLoops: false));
        body.KeepSceneMeshNodeFacts();
    }

    private IReadOnlyList<GeoFace> Store(List<GeoFace> faces, bool retainSourceLoops)
    {
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        var pages = new List<Page>();
        List<ExportSourceLoops>? sourceLoops = null;
        List<(int Face, ExactSurface Surface)>? surfaces = null;
        int first = 0;
        int omittedBytes = 0;
        bool canPlace = true;
        for (int i = 0; i < faces.Count; i++)
        {
            var face = faces[i];
            if (retainSourceLoops && (face.FirstSourceLoop != null || face.SourceLoops != null))
                (sourceLoops ??= []).Add(new(i - first, face.FirstSourceLoop, face.SourceLoops));
            if (face.Surface is { } surface) (surfaces ??= []).Add((i - first, surface));
            // A restored page still owns separate origins. Budget them when splitting
            // pages so large polygons keep the same placement and replay limits.
            omittedBytes += WriteFace(writer, face, retainSourceLoops);
            long restoredBytes = output.Length + omittedBytes;
            if (restoredBytes < PageBytes && i + 1 < faces.Count) continue;
            if (restoredBytes > 2 * PageBytes) canPlace = false;
            omittedBytes = 0;
            var block = storage.Add(output.GetBuffer().AsSpan(0, checked((int)output.Length)));
            pages.Add(new Page(first, i + 1, block, sourceLoops, surfaces));
            sourceLoops = null;
            surfaces = null;
            first = i + 1;
            output.SetLength(0);
            if (output.Capacity > 2 * PageBytes) output.Capacity = PageBytes;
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
            using var reader = new BinaryReader(new MemoryStream(storage.Read(page.Block), writable: false));
            var faces = new GeoFace[page.End - page.First];
            for (int i = 0; i < faces.Length; i++) faces[i] = ReadFace(reader);
            if (page.SourceLoops != null)
                foreach (var loops in page.SourceLoops)
                {
                    faces[loops.Face].FirstSourceLoop = loops.First;
                    faces[loops.Face].SourceLoops = loops.All;
                }
            if (page.Surfaces != null)
                foreach (var (index, surface) in page.Surfaces)
                    faces[index].Surface = surface;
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

    // IFC groups regions of the same serialized face by shared source loop identity.
    private readonly record struct ExportSourceLoops(int Face, IReadOnlyList<double[]>? First,
        IReadOnlyList<List<double[]>>? All);

    private sealed record Page(int First, int End, PartitionChunks.Chunk Block, List<ExportSourceLoops>? SourceLoops,
        List<(int Face, ExactSurface Surface)>? Surfaces);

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

    private int WriteFace(BinaryWriter writer, GeoFace face, bool retainSourceLoops)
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
            writer.Write((ushort)fields);
        }
        WriteOptional(writer, face.RenderStyleId, static (output, value) => output.Write(value));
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
        WriteOptional(writer, face.Area, static (output, value) => output.Write(value));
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
        WriteOptional(writer, face.QuadratureArea, static (output, value) => output.Write(value));
        writer.Write(face.CurvedSurface);
        writer.Write(face.PlaneSurface);
        if ((fields & FaceFields.PlaneXAxis) != 0) WriteArray(writer, face.PlaneXAxis);
        if ((fields & FaceFields.PlaneYAxis) != 0) WriteArray(writer, face.PlaneYAxis);
        writer.Write(face.SourceFace);
        writer.Write(face.MeshMarker);
        if ((fields & FaceFields.FirstSourceLoop) != 0) WriteRing(writer, firstSourceLoop);
        if ((fields & FaceFields.SourceLoops) != 0) WriteRings(writer, sourceLoops);
        writer.Write(face.GeometryNode);
        writer.Write(face.NodeOrder);
        writer.Write(face.GeometryStyle);
        WriteOptional(writer, face.GInfoFlags, static (output, value) => output.Write(value));
        WriteOptional(writer, face.NestedRenderStyleId, static (output, value) => output.Write(value));
        if ((fields & FaceFields.EdgeIndices) != 0) WriteArray(writer, face.EdgeIndices);
        return fromCorner ? 3 * sizeof(double) : 0;
    }

    private GeoFace ReadFace(BinaryReader reader)
    {
        var fields = compactFields ? (FaceFields)reader.ReadUInt16() : FaceFields.All;
        int? renderStyleId = ReadOptional(reader, static input => input.ReadInt32());
        int length = reader.ReadInt32();
        bool fromCorner = compactFields && length == FirstCornerOrigin;
        var origin = fromCorner ? new double[3] : ReadArray<double>(reader, length)!;
        var face = new GeoFace(origin, ReadAxis(reader), ReadAxis(reader), ReadArray<double>(reader)!)
        {
            RenderStyleId = renderStyleId,
            Envelope = (fields & FaceFields.Envelope) != 0 ? ReadArray<double>(reader) : null,
            Area = ReadOptional(reader, static input => input.ReadDouble()),
            InnerLoops = (fields & FaceFields.InnerLoops) != 0 ? ReadRing(reader) : null,
            OuterVertices = (fields & FaceFields.OuterVertices) != 0 ? ReadRing(reader) : null,
            InnerVertices = (fields & FaceFields.InnerVertices) != 0 ? ReadRings(reader) : null,
            AlternativeOuterVertices = (fields & FaceFields.AlternativeVertices) != 0 ? ReadRing(reader) : null,
            AnalyticCylinderOrigin = (fields & FaceFields.CylinderOrigin) != 0 ? ReadArray<double>(reader) : null,
            AnalyticCylinderAxis = (fields & FaceFields.CylinderAxis) != 0 ? ReadArray<double>(reader) : null,
            AnalyticCylinderReferenceDirection = (fields & FaceFields.CylinderReferenceDirection) != 0 ? ReadArray<double>(reader) : null,
            AnalyticCylinderRadius = reader.ReadDouble(),
            MeshEdgeBounds = (fields & FaceFields.MeshEdgeBounds) != 0 ? ReadArray<double>(reader) : null,
            MeshPlaneEnvelopeCorners = (fields & FaceFields.MeshPlaneCorners) != 0 ? ReadArray<double>(reader) : null,
            MeshArcs = (fields & FaceFields.MeshArcs) != 0 ? ReadArcs(reader) : null,
            QuadratureArea = ReadOptional(reader, static input => input.ReadDouble()),
            CurvedSurface = reader.ReadBoolean(),
            PlaneSurface = reader.ReadBoolean(),
            PlaneXAxis = (fields & FaceFields.PlaneXAxis) != 0 ? ReadArray<double>(reader) : null,
            PlaneYAxis = (fields & FaceFields.PlaneYAxis) != 0 ? ReadArray<double>(reader) : null,
            SourceFace = reader.ReadUInt32(),
            MeshMarker = reader.ReadUInt32(),
            FirstSourceLoop = (fields & FaceFields.FirstSourceLoop) != 0 ? ReadRing(reader) : null,
            SourceLoops = (fields & FaceFields.SourceLoops) != 0 ? ReadRings(reader) : null,
            GeometryNode = reader.ReadInt32(),
            NodeOrder = reader.ReadInt64(),
            GeometryStyle = reader.ReadInt32(),
            GInfoFlags = ReadOptional(reader, static input => input.ReadUInt32()),
            NestedRenderStyleId = ReadOptional(reader, static input => input.ReadInt32()),
            EdgeIndices = (fields & FaceFields.EdgeIndices) != 0 ? ReadArray<int>(reader)?.ToList() : null,
        };
        if (fromCorner)
        {
            if (face.OuterVertices is not { Count: > 0 } outer || outer[0] is not { Length: 3 } first)
                throw new InvalidDataException("Missing first corner for the archived face origin.");
            // Callers can edit the origin independently of the polygon.
            first.AsSpan().CopyTo(origin);
        }
        return face;
    }

    private static void WriteOptional<T>(BinaryWriter writer, T? value, Action<BinaryWriter, T> write) where T : struct
    {
        writer.Write(value.HasValue);
        if (value is T item) write(writer, item);
    }

    private static T? ReadOptional<T>(BinaryReader reader, Func<BinaryReader, T> read) where T : struct =>
        reader.ReadBoolean() ? read(reader) : null;

    private static void WriteArray<T>(BinaryWriter writer, T[]? values) where T : unmanaged
    {
        writer.Write(values?.Length ?? -1);
        if (values != null) writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private static void WriteAxis(BinaryWriter writer, double[] axis)
    {
        if (ReferenceEquals(axis, GeoFace.DeferredAxis)) writer.Write(DeferredAxisMarker);
        else WriteArray(writer, axis);
    }

    private static double[] ReadAxis(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        return count == DeferredAxisMarker ? GeoFace.DeferredAxis : ReadArray<double>(reader, count)!;
    }

    private static T[]? ReadArray<T>(BinaryReader reader) where T : unmanaged =>
        ReadArray<T>(reader, reader.ReadInt32());

    private static T[]? ReadArray<T>(BinaryReader reader, int count) where T : unmanaged
    {
        if (count == -1) return null;
        var values = new T[count];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    private static void WriteRing(BinaryWriter writer, IReadOnlyList<double[]>? ring)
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
        if (triples)
            for (int i = 0; i < count; i++) writer.Write(MemoryMarshal.AsBytes(ring[i].AsSpan()));
        else
            for (int i = 0; i < count; i++) WriteArray(writer, ring[i]);
    }

    private static List<double[]>? ReadRing(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        bool triples = count < -1;
        if (triples) count = -(count + 1);
        var points = new List<double[]>(count);
        for (int i = 0; i < count; i++)
            points.Add(ReadArray<double>(reader, triples ? 3 : reader.ReadInt32())!);
        return points;
    }

    private static void WriteRings(BinaryWriter writer, IReadOnlyList<List<double[]>>? rings)
    {
        writer.Write(rings?.Count ?? -1);
        if (rings != null)
            foreach (var ring in rings) WriteRing(writer, ring);
    }

    private static List<List<double[]>>? ReadRings(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        var rings = new List<List<double[]>>(count);
        for (int i = 0; i < count; i++) rings.Add(ReadRing(reader)!);
        return rings;
    }

    private static void WriteArcs(BinaryWriter writer, IReadOnlyList<Arc>? arcs)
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
            writer.Write(arc.Edge);
        }
    }

    private static List<Arc>? ReadArcs(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        var arcs = new List<Arc>(count);
        for (int i = 0; i < count; i++)
            arcs.Add(new Arc(ReadArray<double>(reader)!, ReadArray<double>(reader)!, ReadArray<double>(reader)!,
                reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadUInt32()));
        return arcs;
    }

    private static void WriteArray(BinaryWriter writer, List<int>? values)
    {
        writer.Write(values?.Count ?? -1);
        if (values != null) writer.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(values)));
    }
}
