using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class GeometryReplayArchiveTests
{
    [Fact]
    public void ArchivedGraphPreservesSharedFacesAndCoordinates()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var face = new GRepFace { Vertices = [[-0.0, 1.25, 2.75]] };
        var source = new GRepData { Faces = [face, face] };

        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(source));
        var result = archive.Read(record);

        Assert.Equal(2, result.Faces.Count);
        Assert.Same(result.Faces[0], result.Faces[1]);
        Assert.NotSame(face, result.Faces[0]);
        var vertex = Assert.Single(result.Faces[0].Vertices!);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(vertex[0]));
        Assert.Equal(1.25, vertex[1]);
        Assert.Equal(2.75, vertex[2]);
    }

    // Every settable value of every record of the graph: a field added to one of them and not to the codec fails here.
    [Fact]
    public void EveryValueOfADecodedBlockComesBackFromTheArchive()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var source = (GRepData)Filled(typeof(GRepData), [])!;

        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(source));

        Assert.Equal(Described(source), Described(archive.Read(record)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlockWithDoorOrWindowPlanSymbolsIsLeftToTheSourceDecode(bool window)
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        DoorPlanSymbol[] symbols = [new(null, [])];

        Assert.Null(archive.TryWrite(window ? new GRepData { WindowPlanSymbols = symbols } : new GRepData { DoorPlanSymbols = symbols }));
    }

    // The block bytes and the deferred decode belong to the store; the surfaces and curve evaluators stay in memory beside
    // the record, and the faces of one solid refer to each other (each has a test of its own).
    private static readonly string[] NotInTheRecord =
        ["Source", "CoarseQuantities", "DoorPlanSymbols", "WindowPlanSymbols", "Surface", "ProfileAt", "Solid"];

    private static IEnumerable<PropertyInfo> Values(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.SetMethod != null && property.GetIndexParameters().Length == 0
                && property.Name != "Rare" && !NotInTheRecord.Contains(property.Name))
            .OrderBy(property => property.Name, StringComparer.Ordinal);

    // Every number is another one, so that two values the record swaps do not come back as they were.
    private static int lastNumber;

    private static object? Filled(Type type, Dictionary<Type, int> open)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(int)) return ++lastNumber;
        if (type == typeof(uint)) return (uint)++lastNumber;
        if (type == typeof(long)) return (long)++lastNumber;
        if (type == typeof(ushort)) return checked((ushort)++lastNumber);
        if (type == typeof(double)) return ++lastNumber + 0.5;
        if (type == typeof(bool)) return true;
        if (type.IsEnum) return Enum.GetValues(type).GetValue(1);
        if (type.IsArray)
        {
            var element = type.GetElementType()!;
            var array = Array.CreateInstance(element, element == typeof(double) ? 3 : 1);
            for (int i = 0; i < array.Length; i++) array.SetValue(Filled(element, open), i);
            return array;
        }
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();
            if (definition == typeof(List<>) || definition == typeof(IReadOnlyList<>))
            {
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(arguments))!;
                if (Filled(arguments[0], open) is { } item) list.Add(item);
                return list;
            }
            if (definition == typeof(IReadOnlySet<>))
                return Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(arguments),
                    Filled(arguments[0].MakeArrayType(), open));
            if (definition == typeof(Dictionary<,>))
            {
                var dictionary = (System.Collections.IDictionary)Activator.CreateInstance(type)!;
                dictionary.Add(Filled(arguments[0], open)!, Filled(arguments[1], open));
                return dictionary;
            }
            if (type.IsAssignableTo(typeof(ITuple)))
                return Activator.CreateInstance(type, arguments.Select(argument => Filled(argument, open)).ToArray());
        }

        // A block holds its Coarse and Medium forms, which hold none of their own here.
        if (open.GetValueOrDefault(type) == 2) return null;
        open[type] = open.GetValueOrDefault(type) + 1;
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(candidate => candidate.GetParameters() is var parameters
                && !(parameters.Length == 1 && parameters[0].ParameterType == type))
            .MaxBy(candidate => candidate.GetParameters().Length)!;
        object value = constructor.Invoke(constructor.GetParameters()
            .Select(parameter => Filled(parameter.ParameterType, open)).ToArray());
        foreach (var property in Values(type))
        {
            // The other value than the default one, so that a flag which starts as true is checked too.
            object? given = property.PropertyType == typeof(bool)
                ? !(bool)property.GetValue(value)!
                : Filled(property.PropertyType, open);
            property.SetValue(value, given);
        }
        open[type]--;
        return value;
    }

    private static string Described(object? value)
    {
        var text = new System.Text.StringBuilder();
        Describe(value, "block");
        return text.ToString();

        void Describe(object? item, string path)
        {
            if (item == null) text.Append(path).AppendLine(" = null");
            else if (item.GetType() is { IsPrimitive: true } or { IsEnum: true })
                text.Append(path).Append(" = ").AppendLine(Convert.ToString(item, CultureInfo.InvariantCulture));
            else if (item is System.Collections.IEnumerable items)
            {
                int index = 0;
                foreach (var element in items) Describe(element, $"{path}[{index++}]");
                text.Append(path).Append(" count ").Append(index).AppendLine();
            }
            else if (item is ITuple tuple)
                for (int i = 0; i < tuple.Length; i++) Describe(tuple[i], $"{path}.{i}");
            else
                foreach (var property in Values(item.GetType()))
                    Describe(property.GetValue(item), $"{path}.{property.Name}");
        }
    }

    [Fact]
    public void LocalArchivePreservesExactFamilySurfaceByFace()
    {
        using var scratch = new MemoryStream();
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2)!;
        var plain = new GRepFace { Vertices = [[2, 0, 0]] };
        var curved = new GRepFace { Vertices = [[2, 0, 0]], Surface = surface };
        var geometry = new GRepData { Faces = [plain, curved, curved] };
        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(geometry));
        var result = archive.Read(record);

        Assert.Null(result.Faces[0].Surface);
        Assert.Same(surface, result.Faces[1].Surface);
        Assert.Same(result.Faces[1], result.Faces[2]);
        Assert.False(new BrowserGRepWire(writer: writer).TryWrite(geometry));
    }

    [Fact]
    public void ArchiveWritesTheSameRecordAsTheWireWriterAfterAnOversizeRecord()
    {
        using var scratch = new MemoryStream();
        using var wireBytes = new MemoryStream();
        using var writer = new BinaryWriter(wireBytes);
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        double[] shared = [-0.0, 1, 2];
        var face = new GRepFace { Vertices = [shared, [3, 4, 5], shared] };
        var source = new GRepData { BoundingBox = shared, Faces = [face, face] };
        Assert.Null(archive.TryWrite(new GRepData { BoundingBox = new double[530_000] }));

        Assert.True(new BrowserGRepWire(writer: writer).TryWrite(source));
        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(source));

        Assert.Equal(wireBytes.ToArray(), scratch.ToArray());
        var restored = archive.Read(record);
        Assert.Same(restored.Faces[0], restored.Faces[1]);
        Assert.Same(restored.BoundingBox, restored.Faces[0].Vertices![0]);
    }

    [Fact]
    public void LocalArchiveRetainsRevolvedEvaluatorsInWireOrder()
    {
        using var scratch = new MemoryStream();
        using var workerPacket = new MemoryStream();
        using var writer = new BinaryWriter(workerPacket);
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));

        static BrFace Face(Func<double, double[]>? evaluate) => new()
        {
            SurfaceKind = SurfaceKind.Revolved,
            Loops = [],
            Revolved = new()
            {
                Origin = [0, 0, 0], Axis = [0, 0, 1], U0 = 0, V0 = 0,
                ProfileAt = evaluate, GeEnvelope = [0, 1, 0, Math.PI],
            },
        };

        Func<double, double[]> first = u => [u, 1, 0];
        Func<double, double[]> second = u => [0, u, 2];
        var ordinary = Face(null);
        var curved = Face(first);
        var source = new GRepData { MeshNodes = [new(1, 1, [ordinary, curved, curved, Face(second)], 1)] };
        Assert.False(new BrowserGRepWire(writer: writer).TryWrite(source));

        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(source));
        var next = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(
            new GRepData { MeshNodes = [new(2, 2, [ordinary], 1)] }));
        var faces = Assert.Single(archive.Read(record).MeshNodes!).Faces;
        Assert.Null(faces[0].Revolved!.ProfileAt);
        Assert.Same(first, faces[1].Revolved!.ProfileAt);
        Assert.Same(faces[1], faces[2]);
        Assert.Same(second, faces[3].Revolved!.ProfileAt);
        Assert.Null(Assert.Single(Assert.Single(archive.Read(next).MeshNodes!).Faces).Revolved!.ProfileAt);
    }

    [Fact]
    public void WorkerEncodingIsStoredInScratchWithCurrentInstanceMetadata()
    {
        using var scratch = new MemoryStream();
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        var geometry = new GRepData { Faces = [new GRepFace { Vertices = [[1, 2, 3]] }] };
        Assert.True(new BrowserGRepWire(writer: writer).TryWrite(geometry));
        var encoded = packet.ToArray();
        var store = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        var placement = new GRepInstance { SymbolElemId = 85, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 3, 4] };
        geometry.Instances.Add(placement);
        geometry.SymbolElemId = placement.SymbolElemId;
        geometry.InstanceTransform = placement.Transform;
        store.Set(7, geometry, new PartitionChunks.Block([], 0, 0, null), encoded: encoded);
        Array.Clear(encoded);

        Assert.True(scratch.Length > 0);
        var replayed = store[7];
        Assert.Equal(85, replayed.SymbolElemId);
        Assert.Same(placement, Assert.Single(replayed.Instances));
        Assert.Equal(new double[] { 1, 2, 3 }, Assert.Single(Assert.Single(replayed.Faces).Vertices!));
    }

    [Fact]
    public void ReplayRetainsTheDeferredQuantityFactoryOfTheRoot()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var store = new GRepBlockStore(archive);
        var source = new GRepData { GStyleElemId = 73 };
        var quantities = new GRepData();
        int calls = 0;
        source.SetCoarseQuantityFactory(() => { calls++; return quantities; });
        store.Set(1, source, new PartitionChunks.Block([], 0, 0, null));

        var actual = store[1];

        Assert.NotSame(source, actual);
        Assert.Equal(73, actual.GStyleElemId);
        Assert.Null(actual.CoarseQuantityAvailability);
        Assert.Equal(0, calls);
        Assert.Same(quantities, actual.CoarseQuantities);
        Assert.Same(quantities, actual.CoarseQuantities);
        Assert.Equal(1, calls);
        GC.KeepAlive(source);
    }

    [Fact]
    public void TheArchiveLeavesNestedDeferredQuantitiesOnTheOriginalPath()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var nested = new GRepData();
        int calls = 0;
        nested.SetCoarseQuantityFactory(() => { calls++; return null; });
        var source = new GRepData { Coarse = nested };
        source.SetCoarseQuantityFactory(() => null);

        Assert.Null(archive.TryWrite(source, allowDeferredRootQuantities: true));
        Assert.Equal(0, calls);
        Assert.Equal(0, scratch.Length);
    }

    [Fact]
    public void UnsupportedAndOverLimitRecordsLeaveTheArchiveAvailable()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch));
        var lazy = new GRepData();
        int calls = 0;
        lazy.SetCoarseQuantityFactory(() => { calls++; return null; });

        Assert.Null(archive.TryWrite(lazy));
        Assert.Equal(0, calls);
        Assert.Null(archive.TryWrite(new GRepData { BoundingBox = new double[530_000] }));
        Assert.Equal(0, scratch.Length);

        var accepted = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(new GRepData { GStyleElemId = 73 }));
        Assert.Equal(73, archive.Read(accepted).GStyleElemId);
    }

    [Fact]
    public void LargeSourceRecordCanBeReplayedAboveTheDefaultArchiveLimit()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch), largeSourceRecords: true);
        var source = new GRepData { BoundingBox = new double[530_000] };
        source.BoundingBox[0] = 1.25;
        source.BoundingBox[^1] = 2.75;

        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(source));

        Assert.Equal(source.BoundingBox, archive.Read(record).BoundingBox);
    }
}
