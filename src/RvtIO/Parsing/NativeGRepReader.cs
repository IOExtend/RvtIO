using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

/// <summary>Reads geometry from a GRep in the file's own class schema.</summary>
internal sealed partial class NativeGRepReader(SchemaDocument schema, bool captureSceneGraph = false,
    bool includeDetailLevels = true, bool fineCircularEdges = false, bool keepSurfaces = false)
{
    internal sealed record Instance(long SymbolId, double[] Transform, int NodeIndex);

    internal sealed record FacetedMesh(long? MaterialId, uint? Flags, GRepParserV2.PolyMeshRec Topology);

    internal sealed record Geometry(double[]? BoundingBox, double[]? TightBoundingBox,
        IReadOnlyList<Instance> Instances, IReadOnlyList<FacetedMesh> Meshes, IReadOnlyList<PlanarFace> PlanarFaces);

    private const string Bounds = "bounds";
    private const string TightBounds = "tight";
    private const string Placement = "placement";
    private const string MeshTopology = "mesh";
    private const string MeshMaterial = "material";
    private const string Basis = "basis";
    private const string Origin = "origin";
    private const string Symbol = "symbol";
    private const string Flags = "flags";

    private readonly WideBlockWalker walker = new(schema, captureSceneGraph ? CaptureSceneField : CaptureField, [],
        captureQueueLinks: captureSceneGraph);
    private readonly Dictionary<int, bool> facetedLayouts = ReadFacetedLayouts(schema);

    internal Geometry? Read(byte[] data, int offset, int size)
    {
        using var rental = walker.RentWalk();
        if (ReadSource(data, offset, size, rental.Value) is not { } walk) return null;
        return ReadPrimitives(data, walk, new NodeFields(walk), includePlanarFaces: true);
    }

    private WideBlockWalker.Walk? ReadSource(byte[] data, int offset, int size, WideBlockWalker.Walk reusable)
    {
        if (offset < 0 || size < sizeof(ushort) || offset > data.Length - size) return null;
        int rootClass = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        if (walker.Class(rootClass)?.Name is not ("GElement" or "GRep")) return null;
        var walk = walker.Run(data, offset, size, rootClass, reusable: reusable, recordQueueBoundaries: false);
        return walk.Exact ? walk : null;
    }

    private readonly ref struct NodeFields
    {
        private readonly ReadOnlySpan<WideBlockWalker.Capture> captures;
        private readonly ReadOnlySpan<int> starts;

        internal NodeFields(WideBlockWalker.Walk walk)
        {
            captures = CollectionsMarshal.AsSpan(walk.Captures);
            var offsets = walk.CaptureStartBuffer();
            int next = 0;
            // The walk visits the root (-1) and then each queued object in order.
            for (int node = -1; node < walk.Queue.Count; node++)
            {
                offsets[node + 1] = next;
                while (next < captures.Length && captures[next].QueueIndex == node) next++;
            }
            offsets[^1] = next;
            starts = offsets;
        }

        internal ReadOnlySpan<WideBlockWalker.Capture> this[int node] =>
            captures[starts[node + 1]..starts[node + 2]];
    }

    private Geometry ReadPrimitives(byte[] data, WideBlockWalker.Walk walk,
        NodeFields fieldsByNode, bool includePlanarFaces)
    {
        var rootFields = fieldsByNode[-1];
        var bounds = ReadBox(rootFields, Bounds);
        var tightBounds = ReadBox(rootFields, TightBounds);
        var instances = new List<Instance>();
        var meshes = new List<FacetedMesh>();
        foreach (var pointer in walk.Captures)
        {
            if (pointer.Key is not (MeshTopology or Placement) || pointer.Kind != WideBlockWalker.CaptureKind.PointerClass
                || pointer.QueueIndex < 0 || pointer.QueuePosition < 0 || pointer.QueuePosition >= walk.Queue.Count
                || pointer.Integer != walk.Queue[pointer.QueuePosition])
                continue;
            var owner = walker.Class(walk.Queue[pointer.QueueIndex]);
            var ownerFields = fieldsByNode[pointer.QueueIndex];
            if (pointer.Key == MeshTopology && owner?.Name == "GPolyMesh"
                && facetedLayouts.TryGetValue(walk.Queue[pointer.QueuePosition], out bool edgeVisibility))
            {
                int start = walk.QueueStart[pointer.QueuePosition];
                int end = pointer.QueuePosition + 1 < walk.QueueStart.Count
                    ? walk.QueueStart[pointer.QueuePosition + 1] : walk.Position;
                if (GRepParserV2.TryDecodeFacetedTopology(data, start, end, edgeVisibility, pointer.QueueIndex,
                    out var topology, out bool valid, out int consumed) && valid && consumed == end - start)
                {
                    long? material = TryValue(ownerFields, MeshMaterial, WideBlockWalker.CaptureKind.Integer, out var storedMaterial)
                        ? storedMaterial.Integer : null;
                    uint? flags = TryValue(ownerFields, Flags, WideBlockWalker.CaptureKind.Integer, out var storedFlags)
                        ? unchecked((uint)storedFlags.Integer) : null;
                    meshes.Add(new(material, flags, topology));
                }
                continue;
            }
            if (pointer.Key != Placement || owner?.Name != "GInstance"
                || walker.Class(walk.Queue[pointer.QueuePosition])?.Name != "InstanceInfo"
                || IsHiddenInstance(ownerFields))
                continue;

            var info = fieldsByNode[pointer.QueuePosition];
            if (!TryValue(info, Symbol, WideBlockWalker.CaptureKind.Integer, out var symbol) || symbol.Integer <= 0)
                continue;
            var transform = new double[12];
            if (!ReadVectors(info, Basis, transform.AsSpan(0, 9))
                || !ReadVector(info, Origin, transform.AsSpan(9, 3))
                || !GRepParserV2.IsPlausibleInstanceBasis(transform))
                continue;
            instances.Add(new(symbol.Integer, transform, pointer.QueueIndex));
        }
        return new(bounds, tightBounds, instances, meshes, includePlanarFaces ? ReadPlanarFaces(data, walk, fieldsByNode) : []);
    }

    private static bool IsHiddenInstance(ReadOnlySpan<WideBlockWalker.Capture> fields)
    {
        foreach (ref readonly var capture in fields)
            if (capture.Key == Flags && GRepParserV2.IsHiddenInstanceVariant(unchecked((uint)capture.Integer)))
                return true;
        return false;
    }

    private static string? CaptureField(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("GRep", "m_bBox") => Bounds,
        ("GRep", "m_tightbBox") => TightBounds,
        ("GInstance", "m_instanceInfo") => Placement,
        ("GPolyMesh", "m_pFacetedTopology") => MeshTopology,
        ("GPolyMesh", "m_materialID") => MeshMaterial,
        ("GInfo", "m_flags") => Flags,
        ("InstInfoBase", "m_symbolId") => Symbol,
        ("Trf", "m_3x3") => Basis,
        ("Trf", "m_or") => Origin,
        _ => CapturePlanarField(declaring, field),
    };

    private static Dictionary<int, bool> ReadFacetedLayouts(SchemaDocument schema)
    {
        var classes = schema.ById;
        var layouts = new Dictionary<int, bool>();
        foreach (var type in classes.Values)
        {
            if (type.Name is not ("FacetedTopology0" or "FacetedTopology8")) continue;
            var chain = new Stack<SchemaClass>();
            int currentId = type.Id;
            while (currentId != 0 && chain.Count < 64 && classes.TryGetValue(currentId, out var current))
            {
                chain.Push(current);
                currentId = current.Base;
            }
            if (currentId != 0) continue;

            bool edgeVisibility = type.Name == "FacetedTopology8";
            var fields = chain.SelectMany(item => item.Fields.Where(field => field.Stored)).ToArray();
            if (fields.Length != (edgeVisibility ? 6 : 5)
                || fields[0] is not { Name: "m_normalsFlag", Type: 4, Mods: 0 }
                || fields[1] is not { Name: "m_commonNormal", Type: 6, Mods: 16, Fixed: 3 }
                || !IsTripleArray(fields[2], "m_normalsArr", 6)
                || !IsTripleArray(fields[3], "m_pointsArr", 6)
                || !IsTripleArray(fields[4], "m_facetsArr", 3)
                || edgeVisibility && fields[5] is not { Name: "m_edgeVisFlagsArr", Type: 2, Mods: 80 })
                continue;
            layouts.Add(type.Id, edgeVisibility);
        }
        return layouts;
    }

    private static bool IsTripleArray(SchemaField field, string name, byte scalarType) =>
        field.Name == name && field is { Type: 13, Mods: 80, Args: [{ Mods: 16, Fixed: 3 } item] }
        && item.Type == scalarType;

    private static double[]? ReadBox(ReadOnlySpan<WideBlockWalker.Capture> fields, string key)
    {
        Span<double> box = stackalloc double[6];
        int written = 0;
        foreach (ref readonly var field in fields)
        {
            if (!field.AtRoot || field.Kind != WideBlockWalker.CaptureKind.Real
                || field.Key.Length != key.Length + 4 || !field.Key.StartsWith(key, StringComparison.Ordinal)) continue;
            var suffix = field.Key.AsSpan(key.Length);
            if (suffix[0] != '@' || suffix[1] is not ('0' or '1')
                || suffix[2] != '/' || suffix[3] is < '0' or > '2') continue;

            int index = (suffix[1] - '0') * 3 + suffix[3] - '0';
            int bit = 1 << index;
            if ((written & bit) != 0 || !double.IsFinite(field.Real) || Math.Abs(field.Real) >= 1e7) return null;
            box[index] = field.Real;
            written |= bit;
        }
        return written == 0b11_1111 && box[0] <= box[3] && box[1] <= box[4] && box[2] <= box[5] ? box.ToArray() : null;
    }

    // A box is two stored XYZ tuples. A transform basis is three stored XYZ tuples.
    private static bool ReadVectors(ReadOnlySpan<WideBlockWalker.Capture> fields, string key, Span<double> values)
    {
        for (int index = 0; index < values.Length; index++)
            if (!ReadCoordinate(fields, $"{key}@{index / 3}/{index % 3}", out values[index])) return false;
        return true;
    }

    private static bool ReadVector(ReadOnlySpan<WideBlockWalker.Capture> fields, string key, Span<double> values)
    {
        for (int index = 0; index < values.Length; index++)
            if (!ReadCoordinate(fields, $"{key}@{index}", out values[index])) return false;
        return true;
    }

    private static bool ReadCoordinate(ReadOnlySpan<WideBlockWalker.Capture> fields, string key, out double value)
    {
        bool found = TryValue(fields, key, WideBlockWalker.CaptureKind.Real, out var capture);
        value = capture.Real;
        return found && double.IsFinite(value) && Math.Abs(value) < 1e7;
    }

    private static bool TryValue(ReadOnlySpan<WideBlockWalker.Capture> fields, string key, WideBlockWalker.CaptureKind kind,
        out WideBlockWalker.Capture value)
    {
        value = default;
        bool found = false;
        foreach (ref readonly var field in fields)
        {
            if (field.Key != key || field.Kind != kind) continue;
            if (found) return false;
            value = field;
            found = true;
        }
        return found;
    }
}
