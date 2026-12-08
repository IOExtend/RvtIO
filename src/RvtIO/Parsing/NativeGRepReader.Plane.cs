using System.Buffers.Binary;

namespace RvtIO.Parsing;

internal sealed partial class NativeGRepReader
{
    internal sealed record Plane(double[] Origin, double[] X, double[] Y, double[] Envelope, byte Orientation);
    internal sealed record PlanarFace(uint Handle, int NodeIndex, uint FirstLoopHandle, int? FirstLoopNode,
        long? RenderStyleId, Plane Surface, IReadOnlyList<PlanarLoop>? Loops);

    private const string Faces = WideBlockWalker.AllItemsKeyPrefix + "brepFaces";
    private const string FaceSurface = "faceSurface";
    private const string FirstLoop = "faceFirstLoop";
    private const string FaceStyle = "faceStyle";
    private const int PlaneSize = 13 * sizeof(double) + sizeof(byte);
    private readonly Dictionary<int, GRepParserV2.SurfKind> analyticLayouts = ReadAnalyticLayouts(schema);

    private static string? CapturePlanarField(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("GBRep", "m_pFaces") => Faces,
        ("Face", "m_pSurf") => FaceSurface,
        ("GFace", "m_pFirstLoop") => FirstLoop,
        ("GFace", "m_renderStyleId") => FaceStyle,
        _ => CapturePlanarTopologyField(declaring, field),
    };

    private List<PlanarFace> ReadPlanarFaces(byte[] data, WideBlockWalker.Walk walk,
        NodeFields fieldsByNode)
    {
        var result = new List<PlanarFace>();
        var edgesByBody = new Dictionary<int, Dictionary<uint, int?>>();
        foreach (var owner in walk.Captures)
        {
            if (owner.Kind != WideBlockWalker.CaptureKind.PointerClass
                || !owner.Key.StartsWith(Faces + "@", StringComparison.Ordinal)
                || !OwnsNode(walk, owner, "Face")) continue;

            var face = fieldsByNode[owner.QueuePosition];
            if (!TryValue(face, FaceSurface, WideBlockWalker.CaptureKind.PointerClass, out var surface)
                || !OwnsNode(walk, surface, "Plane")
                || !TryValue(face, FirstLoop, WideBlockWalker.CaptureKind.PointerClass, out var loop)) continue;

            uint loopHandle = Handle(data, loop);
            if (loopHandle != 0 && !OwnsNode(walk, loop, "EdgeLoop")) continue;
            if (analyticLayouts.GetValueOrDefault(walk.Queue[surface.QueuePosition]) != GRepParserV2.SurfKind.Plane
                || ReadPlane(data, walk, surface.QueuePosition) is not { } plane) continue;

            long? style = TryValue(face, FaceStyle, WideBlockWalker.CaptureKind.Integer, out var storedStyle)
                ? storedStyle.Integer : null;
            uint faceHandle = Handle(data, owner);
            IReadOnlyList<PlanarLoop>? loops = loopHandle == 0 ? [] : null;
            if (loopHandle != 0 && planarEdgesHaveUvLayout && IsTracked(faceHandle))
            {
                if (!edgesByBody.TryGetValue(owner.QueueIndex, out var edges))
                {
                    edges = ReadEdgeAnchors(data, walk, fieldsByNode[owner.QueueIndex]);
                    edgesByBody.Add(owner.QueueIndex, edges);
                }
                loops = ReadFaceLoops(data, walk, fieldsByNode, edges, faceHandle, loop);
            }
            result.Add(new(faceHandle, owner.QueuePosition, loopHandle,
                loopHandle == 0 ? null : loop.QueuePosition, style, plane, loops));
        }
        return result;
    }

    private bool OwnsNode(WideBlockWalker.Walk walk, WideBlockWalker.Capture pointer, string className) =>
        pointer.ValueOffset >= 0 && pointer.QueuePosition >= 0 && pointer.QueuePosition < walk.Queue.Count
        && walk.Queue[pointer.QueuePosition] == pointer.Integer
        && walker.Class(walk.Queue[pointer.QueuePosition])?.Name == className;

    private static uint Handle(byte[] data, WideBlockWalker.Capture pointer) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pointer.ValueOffset));

    private static Dictionary<int, GRepParserV2.SurfKind> ReadAnalyticLayouts(SchemaDocument schema)
    {
        var classes = schema.ById;
        var layouts = new Dictionary<int, GRepParserV2.SurfKind>();
        foreach (var type in classes.Values.Where(type => type.Name is "Plane" or "CylSurf" or "ConeSurf" or "SurfRev" or "RuledSurf" or "HermiteSurf"
            && classes.TryGetValue(type.Base, out var surface) && surface is { Name: "Surface", Base: 0 }
            && surface.Fields.Where(field => field.Stored).ToArray() is
            [
                { Name: "m_Envelope", Type: 14, Mods: 0, Ref: int envelopeId },
                { Name: "m_orientFlag", Type: 1, Mods: 0 },
            ]
            && classes.TryGetValue(envelopeId, out var envelope) && envelope is { Name: "Envelope", Base: 0 }
            && envelope.Fields.Where(field => field.Stored).ToArray() is
                [{ Name: "m_corners", Type: 13, Mods: 16, Fixed: 2, Args: [{ Type: 7, Mods: 16, Fixed: 2 }] }]))
        {
            var fields = type.Fields.Where(field => field.Stored).ToArray();
            if (type.Name == "Plane" && fields is
                [
                    { Name: "m_origin", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_xVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_yVec", Type: 7, Mods: 16, Fixed: 3 },
                ])
            {
                layouts.Add(type.Id, GRepParserV2.SurfKind.Plane);
            }
            else if (fields is
                [
                    { Name: "m_center", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_xVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_yVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_zVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Type: 7, Mods: 0 } radius,
                ])
            {
                if (type.Name == "CylSurf" && radius.Name == "m_radius") layouts.Add(type.Id, GRepParserV2.SurfKind.Cylinder);
                if (type.Name == "ConeSurf" && radius.Name == "m_halfAngle") layouts.Add(type.Id, GRepParserV2.SurfKind.Cone);
            }
            else if (type.Name == "SurfRev" && fields is
                [
                    { Name: "m_center", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_xVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_yVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_zVec", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_pProfileCurve", Type: 14, Mods: 1 },
                ])
                layouts.Add(type.Id, GRepParserV2.SurfKind.Rev);
            else if (type.Name == "RuledSurf" && fields is
                [
                    { Name: "m_pProfileCurve1", Type: 14, Mods: 1 },
                    { Name: "m_pProfileCurve2", Type: 14, Mods: 1 },
                    { Name: "m_Point1", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_Point2", Type: 7, Mods: 16, Fixed: 3 },
                ])
                layouts.Add(type.Id, GRepParserV2.SurfKind.Ruled);
            else if (type.Name == "HermiteSurf" && fields is
                [
                    { Name: "m_periodic", Type: 1, Mods: 16, Fixed: 2 },
                    { Name: "m_constructedOK", Type: 1, Mods: 0 },
                    { Name: "m_NodeArray", Type: 14, Mods: 80, Ref: int nodeId },
                    { Name: "m_uParams", Type: 7, Mods: 80 },
                    { Name: "m_vParams", Type: 7, Mods: 80 },
                ]
                && classes.TryGetValue(nodeId, out var node) && node is { Name: "SplineSrfNode", Base: 0 }
                && node.Fields.Where(field => field.Stored).ToArray() is
                [
                    { Name: "m_iPoint", Type: 7, Mods: 16, Fixed: 3 },
                    { Name: "m_iTangent", Type: 13, Mods: 16, Fixed: 2, Args: [{ Type: 7, Mods: 16, Fixed: 3 }] },
                    { Name: "m_iMixedDer", Type: 7, Mods: 16, Fixed: 3 },
                ])
                layouts.Add(type.Id, GRepParserV2.SurfKind.Hermite);
        }
        return layouts;
    }

    private static Plane? ReadPlane(byte[] data, WideBlockWalker.Walk walk, int node)
    {
        int start = walk.QueueStart[node];
        int end = node + 1 < walk.QueueStart.Count ? walk.QueueStart[node + 1] : walk.Position;
        if (end - start != PlaneSize) return null;

        var envelope = ReadDoubles(data, start, 4);
        byte orientation = data[start + 4 * sizeof(double)];
        int originAt = start + 4 * sizeof(double) + sizeof(byte);
        var origin = ReadDoubles(data, originAt, 3);
        var x = ReadDoubles(data, originAt + 3 * sizeof(double), 3);
        var y = ReadDoubles(data, originAt + 6 * sizeof(double), 3);
        return envelope == null || origin == null || x == null || y == null ? null : new(origin, x, y, envelope, orientation);
    }

    private static double[]? ReadDoubles(byte[] data, int start, int count)
    {
        var values = new double[count];
        for (int index = 0; index < values.Length; index++)
        {
            double value = BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(start + index * sizeof(double)));
            if (!double.IsFinite(value)) return null;
            values[index] = value;
        }
        return values;
    }
}
