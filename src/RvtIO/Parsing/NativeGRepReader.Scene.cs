using System.Buffers.Binary;
using RvtIO.Internal;

namespace RvtIO.Parsing;

internal sealed partial class NativeGRepReader
{
    private const string InfoTag = "sceneTag";
    private const string InfoControl = "sceneControl";
    private const string InfoCategory = "sceneCategory";
    private const string FaceFlags = "sceneFaceFlags";
    private const string ConditionField = "sceneCondition";

    private static readonly Lazy<Dictionary<string, ushort>> GeometryClassIds = new(() =>
        TfBlockDeserializer.Schemas.OrderBy(pair => pair.Key).GroupBy(pair => pair.Value.Name)
            .ToDictionary(group => group.Key, group => (ushort)group.First().Key, StringComparer.Ordinal));

    internal GRepData? ReadSceneGeometry(byte[] data, int offset, int size, int elementId, Func<long, int> runtimeId) =>
        ReadSceneGeometry(data, offset, size, elementId, runtimeId, out _);

    internal GRepData? ReadSceneGeometry(byte[] data, int offset, int size, int elementId,
        Func<long, int> runtimeId, out string? unsupported)
    {
        unsupported = "source graph";
        using var rental = walker.RentWalk();
        if (ReadSource(data, offset, size, rental.Value) is not { QueueLinks: { } links } walk || links.Count != walk.Queue.Count)
            return null;

        var root = walker.Class(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)))!;
        var fieldsByNode = new NodeFields(walk);
        var primitives = ReadPrimitives(data, walk, fieldsByNode, includePlanarFaces: false);
        var graph = new GRepParserV2.SourceGeometry(elementId, GeometryClassIds.Value.GetValueOrDefault(root.Name),
            primitives, walk.Queue.Count);
        int meshIndex = 0;
        for (int index = 0; index < walk.Queue.Count; index++)
        {
            var link = links[index];
            if (walker.Class(walk.Queue[index]) is not { } type) return null;
            unsupported = type.Name;
            ushort classId = GeometryClassIds.Value.GetValueOrDefault(type.Name);
            if (classId == 0 && walker.IsA(walk.Queue[index], "GNode")) return null;
            graph.AddNode(classId, link.Handle, link.Parent, link.Field);

            var fields = fieldsByNode[index];
            if (TryUInt(fields, Flags, out uint flags) && ReadInteger(fields, InfoTag) is long tag
                && ReadInteger(fields, InfoControl) is long control && ReadInteger(fields, InfoCategory) is long category)
                graph.SetNodeInfo(link.Handle, (int)tag, (int)control, runtimeId(category), flags);

            if (link.Field is "m_pProfileCurve" or "m_pProfileCurve1" or "m_pProfileCurve2")
            {
                if (ReadProfileCurve(data, walk, index, type, fields) is not { } curve) return null;
                graph.AddCurve(link.Handle, curve);
            }

            switch (type.Name)
            {
                case "Face":
                    if (!TryValue(fields, FirstLoop, WideBlockWalker.CaptureKind.PointerClass, out var firstLoop)
                        || !TryValue(fields, FaceSurface, WideBlockWalker.CaptureKind.PointerClass, out var surface)) return null;
                    GRepParserV2.SurfaceRec? decoded = null;
                    if (surface.Integer != 0)
                    {
                        decoded = ReadSceneSurface(data, walk, surface, fieldsByNode);
                        if (decoded == null)
                        {
                            unsupported = walker.Class((int)surface.Integer)?.Name ?? "face surface";
                            return null;
                        }
                    }
                    graph.SetFace(link.Handle, firstLoop.Integer != 0,
                        ReadInteger(fields, FaceStyle) is long style ? runtimeId(style) : null,
                        TryUInt(fields, FaceFlags, out uint faceFlags) ? faceFlags : null, decoded);
                    break;
                case "EdgeLoop":
                case "EdgeLoopWithChainEnvelopes":
                    if (!TryUInt(fields, LoopFace, out uint face) || !TryUInt(fields, LoopFirstEdge, out uint first)
                        || !TryUInt(fields, LoopLastEdge, out uint last) || !TryUInt(fields, LoopOpen, out uint open)
                        || open > byte.MaxValue
                        || !TryValue(fields, LoopNext, WideBlockWalker.CaptureKind.PointerClass, out var nextLoop)) return null;
                    graph.AddLoop(index, face, first, last, (byte)open, nextLoop.Integer == 0);
                    break;
                case "Edge":
                    if (!planarEdgesHaveUvLayout || ReadSceneEdge(data, fields, index, link.Handle) is not { } edge) return null;
                    graph.AddEdge(edge);
                    break;
                case "GPolyMesh":
                    if (!TryValue(fields, MeshTopology, WideBlockWalker.CaptureKind.PointerClass, out var topology)
                        || topology.Integer == 0) break;
                    // ReadPrimitives emits meshes in the order their owners' fields are visited.
                    var meshes = primitives.Meshes;
                    while (meshIndex < meshes.Count && meshes[meshIndex].Topology.OwnerQueueIndex < index) meshIndex++;
                    if (meshIndex == meshes.Count || meshes[meshIndex].Topology.OwnerQueueIndex != index) return null;
                    break;
            }
            if (link.Field == "m_oConditions")
                foreach (var condition in fields)
                    if (condition.Key == ConditionField && condition.Kind == WideBlockWalker.CaptureKind.Integer)
                        graph.AddConditionValue(index, condition.Field, (int)condition.Integer);
        }
        unsupported = null;
        return graph.Build(runtimeId, includeDetailLevels, fineCircularEdges, keepSurfaces);
    }

    private static string? CaptureSceneField(SchemaClass declaring, SchemaField field)
    {
        var key = CaptureField(declaring, field);
        if (key != null) return key;
        return (declaring.Name, field.Name) switch
        {
            ("GInfo", "m_tag") => InfoTag,
            ("GInfo", "m_controlCommand") => InfoControl,
            ("GInfo", "m_categoryId") => InfoCategory,
            ("GFace", "m_faceFlags_v9") => FaceFlags,
            (_, "m_comp" or "m_param" or "m_value" or "m_negateDirCondition")
                when declaring.Name.StartsWith("GCondition", StringComparison.Ordinal) => ConditionField,
            _ => CaptureProfileField(declaring, field),
        };
    }

    private static long? ReadInteger(ReadOnlySpan<WideBlockWalker.Capture> fields, string key) =>
        TryValue(fields, key, WideBlockWalker.CaptureKind.Integer, out var value) ? value.Integer : null;

    private GRepParserV2.SurfaceRec? ReadSceneSurface(byte[] data, WideBlockWalker.Walk walk,
        WideBlockWalker.Capture pointer, NodeFields fields)
    {
        int index = pointer.QueuePosition;
        if (index < 0 || index >= walk.Queue.Count || walk.Queue[index] != pointer.Integer
            || !analyticLayouts.TryGetValue(walk.Queue[index], out var kind)) return null;

        if (kind == GRepParserV2.SurfKind.Plane)
            return ReadPlane(data, walk, index) is { } plane
                ? new GRepParserV2.SurfaceRec { Kind = kind, O = plane.Origin, X = plane.X, Y = plane.Y,
                    Env = plane.Envelope, Orient = plane.Orientation }
                : null;
        if (kind is GRepParserV2.SurfKind.Rev or GRepParserV2.SurfKind.Ruled)
            return ReadProfileSurface(data, walk, index, kind, fields[index]);

        const int vectorSize = 3 * sizeof(double);
        int start = walk.QueueStart[index];
        int end = index + 1 < walk.QueueStart.Count ? walk.QueueStart[index + 1] : walk.Position;
        if (kind == GRepParserV2.SurfKind.Hermite) return ReadSceneHermiteSurface(data, start, end);
        if (end - start != PlaneSize + vectorSize + sizeof(double)) return null;
        int originAt = start + 4 * sizeof(double) + sizeof(byte);
        var envelope = ReadDoubles(data, start, 4);
        var origin = ReadDoubles(data, originAt, 3);
        var x = ReadDoubles(data, originAt + vectorSize, 3);
        var y = ReadDoubles(data, originAt + 2 * vectorSize, 3);
        var z = ReadDoubles(data, originAt + 3 * vectorSize, 3);
        double radius = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(originAt + 4 * vectorSize));
        return envelope == null || origin == null || x == null || y == null || z == null || !double.IsFinite(radius)
            ? null
            : new GRepParserV2.SurfaceRec
            {
                Kind = kind, O = origin, X = x, Y = y, Z = z, R = radius, Env = envelope, Orient = data[originAt - 1],
            };
    }

    private static GRepParserV2.SurfaceRec? ReadSceneHermiteSurface(byte[] data, int start, int end)
    {
        const int nodeSize = 12 * sizeof(double), surfacePrefix = 36;
        int cursor = start + surfacePrefix;
        if (!ReadCount(out int count) || count < 4 || count * (long)nodeSize > end - cursor
            || ReadDoubles(data, start, 4) is not { } envelope) return null;
        var nodes = new List<GRepParserV2.HermiteSurfaceNode>(count);
        for (int index = 0; index < count; index++, cursor += nodeSize)
        {
            const int vectorSize = 3 * sizeof(double);
            if (ReadDoubles(data, cursor, 3) is not { } point
                || ReadDoubles(data, cursor + vectorSize, 3) is not { } du
                || ReadDoubles(data, cursor + 2 * vectorSize, 3) is not { } dv
                || ReadDoubles(data, cursor + 3 * vectorSize, 3) is not { } duv) return null;
            nodes.Add(new() { Point = point, Du = du, Dv = dv, Duv = duv });
        }
        var u = ReadParameters();
        var v = ReadParameters();
        if (u is not { Length: >= 2 } || v is not { Length: >= 2 } || (long)u.Length * v.Length != nodes.Count
            || cursor != end) return null;
        return new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Hermite, Env = envelope, Orient = data[start + 4 * sizeof(double)],
            HermiteNodes = nodes, UParams = u, VParams = v,
        };

        bool ReadCount(out int count)
        {
            count = 0;
            if (end - cursor < sizeof(uint)) return false;
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(cursor));
            cursor += sizeof(uint);
            if (stored > 1_000_000) return false;
            count = (int)stored;
            return true;
        }

        double[]? ReadParameters()
        {
            if (!ReadCount(out int length) || length * (long)sizeof(double) > end - cursor) return null;
            var values = ReadDoubles(data, cursor, length);
            cursor += length * sizeof(double);
            return values;
        }
    }

    private static GRepParserV2.EdgeRec? ReadSceneEdge(byte[] data, ReadOnlySpan<WideBlockWalker.Capture> fields,
        int index, uint handle)
    {
        if (!TryUInt(fields, EdgeFaces + "@0", out uint faceA) || !TryUInt(fields, EdgeFaces + "@1", out uint faceB)
            || !TryUInt(fields, EdgeNext + "@0", out uint nextA) || !TryUInt(fields, EdgeNext + "@1", out uint nextB)
            || !TryUInt(fields, EdgePrevious + "@0", out uint prevA) || !TryUInt(fields, EdgePrevious + "@1", out uint prevB)
            || !TryReadEdgePoints(data, fields, out var points, out byte flags)) return null;

        int count = points.Length / EdgePointStride - 2;
        var interior = new List<GRepParserV2.EdgeUV>(count);
        for (int indexInEdge = 0; indexInEdge < count; indexInEdge++)
            interior.Add(ReadPoint(points[(indexInEdge * EdgePointStride)..]));
        return new()
        {
            Handle = handle, QueueIndex = index, HasEndpoints = true, FaceA = faceA, FaceB = faceB,
            NextA = nextA, NextB = nextB, PrevA = prevA, PrevB = prevB, Flags = flags, Interior = interior,
            Start = ReadPoint(points[(count * EdgePointStride)..]), EndP = ReadPoint(points[((count + 1) * EdgePointStride)..]),
        };

        static GRepParserV2.EdgeUV ReadPoint(ReadOnlySpan<byte> bytes) => new()
        {
            UA = BinaryPrimitives.ReadDoubleLittleEndian(bytes),
            VA = BinaryPrimitives.ReadDoubleLittleEndian(bytes[sizeof(double)..]),
            UB = BinaryPrimitives.ReadDoubleLittleEndian(bytes[(2 * sizeof(double))..]),
            VB = BinaryPrimitives.ReadDoubleLittleEndian(bytes[(3 * sizeof(double))..]),
        };
    }
}
