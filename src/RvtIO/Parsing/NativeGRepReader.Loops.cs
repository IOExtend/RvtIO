using System.Buffers.Binary;

namespace RvtIO.Parsing;

internal sealed partial class NativeGRepReader
{
    internal readonly record struct Uv(double U, double V);
    internal sealed record PlanarEdge(uint Handle, int FaceSide, byte Flags, IReadOnlyList<Uv> Points);
    internal sealed record PlanarLoop(uint Handle, IReadOnlyList<PlanarEdge> Edges);

    private const string Edges = WideBlockWalker.AllItemsKeyPrefix + "brepEdges";
    private const string LoopNext = "loopNext";
    private const string LoopFace = "loopFace";
    private const string LoopFirstEdge = "loopFirstEdge";
    private const string LoopLastEdge = "loopLastEdge";
    private const string LoopOpen = "loopOpen";
    private const string EdgeFaces = "edgeFaces";
    private const string EdgeNext = "edgeNext";
    private const string EdgePrevious = "edgePrevious";
    private const string EdgeFlags = "edgeFlags";
    private const string EdgeInterior = "edgeInterior";

    private readonly bool planarEdgesHaveUvLayout = HasEdgePointLayout(schema);

    private static string? CapturePlanarTopologyField(SchemaClass declaring, SchemaField field) =>
        (declaring.Name, field.Name) switch
        {
            ("Geometry", "m_pEdges") => Edges,
            ("GEdgeLoop", "m_nextLoop") => LoopNext,
            ("GEdgeLoop", "m_pFace") => LoopFace,
            ("GEdgeLoop", "m_next") => LoopFirstEdge,
            ("GEdgeLoop", "m_prev") => LoopLastEdge,
            ("GEdgeLoop", "m_open") => LoopOpen,
            ("GEdge", "m_pFace") => EdgeFaces,
            ("GEdge", "m_next") => EdgeNext,
            ("GEdge", "m_prev") => EdgePrevious,
            ("GEdge", "m_flags") => EdgeFlags,
            ("GEdge", "m_interiorEdgePnts") => EdgeInterior,
            _ => null,
        };

    private static bool HasEdgePointLayout(SchemaDocument schema)
    {
        var classes = schema.ById;
        return classes.Values.Any(edge => edge.Name == "GEdge"
            && edge.Fields.Where(field => field.Stored).ToArray() is
            [
                { Name: "m_pFace", Type: 14, Mods: 19, Fixed: 2 },
                { Name: "m_next", Type: 14, Mods: 19, Fixed: 2 },
                { Name: "m_prev", Type: 14, Mods: 19, Fixed: 2 },
                { Name: "m_interiorEdgePnts", Type: 14, Mods: 80, Ref: int pointId },
                { Name: "m_firstAndLastEdgePnts", Type: 14, Mods: 16, Fixed: 2, Ref: int endpointId },
                { Name: "m_flags", Type: 2, Mods: 0 },
            ]
            && endpointId == pointId && classes.TryGetValue(pointId, out var point) && point is { Name: "EdgePnt", Base: 0 }
            && point.Fields.Where(field => field.Stored).ToArray() is
                [{ Name: "uv", Type: 13, Mods: 16, Fixed: 2, Args: [{ Type: 7, Mods: 16, Fixed: 2 }] }]);
    }

    private Dictionary<uint, int?> ReadEdgeAnchors(byte[] data, WideBlockWalker.Walk walk,
        ReadOnlySpan<WideBlockWalker.Capture> anchors)
    {
        var edges = new Dictionary<uint, int?>();
        foreach (var pointer in anchors)
        {
            if (pointer.Kind != WideBlockWalker.CaptureKind.PointerClass
                || !pointer.Key.StartsWith(Edges + "@", StringComparison.Ordinal)
                || !OwnsNode(walk, pointer, "Edge")) continue;
            uint handle = Handle(data, pointer);
            if (IsTracked(handle) && !edges.TryAdd(handle, pointer.QueuePosition)) edges[handle] = null;
        }
        return edges;
    }

    private IReadOnlyList<PlanarLoop>? ReadFaceLoops(byte[] data, WideBlockWalker.Walk walk,
        NodeFields fieldsByNode, Dictionary<uint, int?> edges, uint face,
        WideBlockWalker.Capture loop)
    {
        var loops = new List<PlanarLoop>();
        var usedLoops = new HashSet<uint>();
        var usedEdges = new HashSet<uint>();
        while (OwnsNode(walk, loop, "EdgeLoop"))
        {
            uint sentinel = Handle(data, loop);
            var fields = fieldsByNode[loop.QueuePosition];
            if (!IsTracked(sentinel) || edges.ContainsKey(sentinel) || !usedLoops.Add(sentinel)
                || !TryUInt(fields, LoopOpen, out uint open) || open != 0
                || !TryUInt(fields, LoopFace, out uint owner) || owner != face
                || !TryUInt(fields, LoopFirstEdge, out uint first) || !TryUInt(fields, LoopLastEdge, out uint last)
                || !TryValue(fields, LoopNext, WideBlockWalker.CaptureKind.PointerClass, out var nextLoop)) return null;

            var visits = new List<PlanarEdge>();
            uint previous = sentinel, current = first;
            while (current != sentinel)
            {
                if (!usedEdges.Add(current) || !edges.TryGetValue(current, out int? node) || node is not int edgeNode
                    || !ReadEdge(data, fieldsByNode[edgeNode], current, face, previous, out uint next, out var edge)) return null;
                visits.Add(edge);
                previous = current;
                current = next;
            }
            if (previous != last) return null;
            loops.Add(new(sentinel, visits));
            if (nextLoop.Integer == 0) return loops;
            loop = nextLoop;
        }
        return null;
    }

    private static bool ReadEdge(byte[] data, ReadOnlySpan<WideBlockWalker.Capture> fields, uint handle, uint face, uint previous,
        out uint next, out PlanarEdge result)
    {
        next = 0;
        result = null!;
        if (!TryUInt(fields, EdgeFaces + "@0", out uint faceA) || !TryUInt(fields, EdgeFaces + "@1", out uint faceB)
            || faceA == faceB || faceA != face && faceB != face) return false;

        int side = faceA == face ? 0 : 1;
        if (!TryUInt(fields, $"{EdgePrevious}@{side}", out uint readPrevious) || readPrevious != previous
            || !TryUInt(fields, $"{EdgeNext}@{side}", out next)
            || !TryReadEdgePoints(data, fields, out var raw, out byte flags) || (flags & 6) != 6) return false;

        int count = raw.Length / EdgePointStride - 2;
        var points = new Uv[count + 2];
        int offset = side * 2 * sizeof(double);
        for (int index = 0; index < points.Length; index++)
        {
            double u = BinaryPrimitives.ReadDoubleLittleEndian(raw[offset..]);
            double v = BinaryPrimitives.ReadDoubleLittleEndian(raw[(offset + sizeof(double))..]);
            if (!double.IsFinite(u) || !double.IsFinite(v)) return false;
            int point = index < count ? index + 1 : index == count ? 0 : points.Length - 1;
            points[point] = new(u, v);
            offset += EdgePointStride;
        }
        result = new(handle, side, flags, points);
        return true;
    }

    private const int EdgePointStride = 4 * sizeof(double);

    private static bool TryReadEdgePoints(byte[] data, ReadOnlySpan<WideBlockWalker.Capture> fields,
        out ReadOnlySpan<byte> points, out byte flags)
    {
        points = default;
        flags = 0;
        if (!TryValue(fields, EdgeFlags, WideBlockWalker.CaptureKind.Integer, out var storedFlags)
            || storedFlags.Integer is < 0 or > byte.MaxValue
            || !TryValue(fields, EdgeInterior + "#", WideBlockWalker.CaptureKind.Integer, out var count)
            || count.Integer is < 0 or > int.MaxValue || count.ValueOffset < 0) return false;

        // GEdge writes the counted interior points first, then the fixed start and end points.
        int pointsAt = count.ValueOffset + sizeof(uint);
        long length = (count.Integer + 2) * EdgePointStride;
        if (storedFlags.ValueOffset - (long)pointsAt != length) return false;
        points = data.AsSpan(pointsAt, (int)length);
        flags = (byte)storedFlags.Integer;
        return true;
    }

    private static bool IsTracked(uint handle) => handle is > 2 and < uint.MaxValue;

    // A 32-bit field is captured as a signed integer: its bits are the unsigned value.
    private static bool TryUInt(ReadOnlySpan<WideBlockWalker.Capture> fields, string key, out uint value)
    {
        bool found = TryValue(fields, key, WideBlockWalker.CaptureKind.Integer, out var capture);
        value = unchecked((uint)capture.Integer);
        return found && capture.Integer is >= int.MinValue and <= uint.MaxValue;
    }
}
