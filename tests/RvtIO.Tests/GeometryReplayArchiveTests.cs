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
    public void ConcurrentReplaysAndFailedRecordsDoNotShareFacesOrCoordinates()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch), sceneMeshFactsOnly: true);
        var records = Enumerable.Range(0, 16).Select(i =>
        {
            var face = new GRepFace { Vertices = [[i, 2, 3]] };
            var data = new GRepData { Faces = [face, face] };
            return Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(data));
        }).ToArray();
        var truncated = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWriteEncoded([1, 0, 0, 0]));
        var first = archive.Read(records[0]);
        Assert.Throws<EndOfStreamException>(() => archive.Read(truncated));

        Parallel.For(0, 128, i =>
        {
            int index = i % records.Length;
            var data = archive.Read(records[index]);
            Assert.Same(data.Faces[0], data.Faces[1]);
            var point = Assert.Single(data.Faces[0].Vertices!);
            Assert.Equal((double)index, point[0]);
            point[0] = -1;
        });
        Assert.Equal(0, Assert.Single(first.Faces[0].Vertices!)[0]);
        Assert.Equal(0, Assert.Single(archive.Read(records[0]).Faces[0].Vertices!)[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FaceTransportKeepsDefaultsLazyAndPreservesExplicitSharing(bool stream)
    {
        var untouched = new GRepFace();
        double[] explicitZero = [0, -0.0, 0];
        double[] empty = new double[0];
        var loops = new List<double[]>();
        var explicitFace = new GRepFace
        {
            Origin = explicitZero, XVector = explicitZero, YVector = explicitZero, InnerLoops = loops,
            Envelope = empty, Vertices = [explicitZero, empty, Array.Empty<double>()],
        };
        var source = new GRepData { Faces = [untouched, explicitFace, explicitFace with { }] };
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true);
        Assert.True(new BrowserGRepWire(writer: writer).TryWrite(source));
        AssertLazy(untouched);
        bytes.Position = 0;
        using var reader = new BinaryReader(bytes);
        var result = stream
            ? new BrowserGRepWire(reader: reader).Read()
            : new BrowserGRepWire(bytes.ToArray()).ReadRecord(0, (int)bytes.Length);
        var face = result.Faces[0];
        AssertLazy(face);
        Assert.Same(Array.Empty<double>(), face.Envelope);
        Assert.Equal(new double[3], face.YVector);
        Assert.Same(face.YVector, face.YVectorIfSet);
        Assert.Empty(face.InnerLoops);
        Assert.Same(face.InnerLoops, face.InnerLoopsIfSet);

        var first = result.Faces[1];
        var second = result.Faces[2];
        Assert.NotSame(first, second);
        Assert.Same(first.Origin, first.XVector);
        Assert.Same(first.YVector, first.Origin);
        Assert.Same(first.YVector, second.YVector);
        Assert.Same(first.InnerLoops, second.InnerLoops);
        Assert.NotSame(face.InnerLoops, first.InnerLoops);
        Assert.Same(first.Envelope, first.Vertices![1]);
        Assert.NotSame(first.Envelope, face.Envelope);
        Assert.Same(first.Vertices[2], face.Envelope);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(first.YVector[1]));

        static void AssertLazy(GRepFace value)
        {
            Assert.Null(value.OriginIfSet);
            Assert.Null(value.XVectorIfSet);
            Assert.Null(value.YVectorIfSet);
            Assert.Null(value.InnerLoopsIfSet);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue + 1)]
    public void InvalidCoordinateLengthsAreNotSharedEmptyArrays(int length)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write(1);  // geometry reference
        writer.Write(0);  // style
        writer.Write(0u); // flags
        writer.Write(2);  // bounding box reference
        writer.Write(length);
        var bytes = packet.ToArray();
        Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length));
        packet.Position = 0;
        using var reader = new BinaryReader(packet);
        Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(reader: reader).Read());
    }

    [Theory]
    [InlineData(false, int.MaxValue)]
    [InlineData(true, int.MaxValue)]
    [InlineData(false, -1)]
    [InlineData(true, -1)]
    [InlineData(true, 1000)]
    public void AMapCountThatTheRecordCannotHoldIsRejectedBeforeItAllocates(bool stream, int count)
    {
        byte[] bytes = Encode(new GRepData { QueueClassCounts = new() { [7] = 9 } }, false);
        // The map is one entry: its count, the key and the value.
        byte[] entry = [1, 0, 0, 0, 7, 0, 9, 0, 0, 0];
        int at = bytes.AsSpan().IndexOf(entry);
        Assert.True(at >= 0);
        BitConverter.TryWriteBytes(bytes.AsSpan(at), count);

        if (stream)
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(reader: reader).Read());
        }
        else Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACoordinateCountPastTheEndOfTheRecordIsRejectedBeforeItAllocates(bool stream)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write(1);  // geometry reference
        writer.Write(0);  // style
        writer.Write(0u); // flags
        writer.Write(2);  // bounding box reference
        writer.Write(int.MaxValue);
        var bytes = packet.ToArray();
        if (stream)
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(reader: reader).Read());
        }
        else Assert.Throws<EndOfStreamException>(() => new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScenePatchesRestoreTheFullFaceEncodingIncludingReferenceOrder(bool stream)
    {
        double[] origin = [-0.0, 1, 2], normal = [0, 0, 1];
        var arc = new Internal.Arc(origin, [1, 0, 0], [0, 1, 0], 2, 0, Math.PI);
        var source = new GRepFace
        {
            SourceFace = 7, GeometryStyle = 19, RenderStyleId = 13, CurvedSurface = true,
            Origin = origin, XVector = normal, Vertices = [origin, normal], MeshArcs = [arc],
            MeshEdgeBounds = [1, 2, 3], AnalyticCylinderRadius = -0.0, QuadratureArea = -0.0,
        };
        var faces = new List<GRepFace> { source };
        for (int i = 0; i < 96; i++)
        {
            double[] point = [i, -i, 0];
            faces.Add(source with
            {
                Origin = point, XVector = normal, Vertices = [point, origin, faces[^1].Origin],
                MeshArcs = new List<Internal.Arc> { arc },
            });
        }
        faces.Add(source with { Vertices = [], MeshArcs = null });
        faces.Add(source with { Vertices = null, MeshArcs = [] });
        faces.Add(source with { Vertices = [new double[0], Array.Empty<double>(), [1, 2]] });
        faces.Add(source with { Vertices = Enumerable.Repeat(origin, byte.MaxValue).ToList() });
        faces.Add(source with { Vertices = faces[1].Vertices, MeshArcs = faces[1].MeshArcs });
        faces.Add(source with { AnalyticCylinderRadius = 0.0 });
        faces.Add(source with { QuadratureArea = 0.0 });
        faces.Add(source with { QuadratureArea = double.NaN });
        faces.Add(source with { QuadratureArea = BitConverter.Int64BitsToDouble(0x7ff8000000000001) });
        faces.Add(source with { MeshEdgeBounds = [.. source.MeshEdgeBounds!] });
        faces.Add(source with { FirstSourceLoop = source.Vertices, GeometryNode = 2 });
        faces.Add(source);
        faces.Add(new GRepFace());
        faces.Add(new GRepFace());
        var data = new GRepData { Faces = faces, InactiveFaces = [faces[1]] };

        byte[] full = Encode(data, false);
        byte[] scene = Encode(data, true);
        Assert.True(scene.Length < full.Length);
        using var reader = new BinaryReader(new MemoryStream(scene));
        var decoded = stream ? new BrowserGRepWire(reader: reader).Read()
            : new BrowserGRepWire(scene).ReadRecord(0, scene.Length);
        Assert.Equal(full, Encode(decoded, false));
        Assert.Same(decoded.Faces[1], Assert.Single(decoded.InactiveFaces!));
        Assert.Same(decoded.Faces[0].Origin, decoded.Faces[96].Vertices![1]);
        Assert.Null(decoded.Faces[^1].OriginIfSet);
        Assert.Null(decoded.Faces[^1].XVectorIfSet);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReusedWireRestartsFaceAndRingReferencesForEachRecord(bool scene)
    {
        double[] origin = [-0.0, 1, 2];
        List<double[]> ring = [origin, [1, 2, 3], [0, 1, 0]];
        var arc = new Internal.Arc(origin, [1, 0, 0], [0, 1, 0], 2, 0, Math.PI);
        var face = new GRepFace
        {
            Origin = origin, Vertices = ring, FirstSourceLoop = ring, InnerVertices = [ring],
            SourceLoops = [ring], MeshArcs = [arc], QuadratureArea = -0.0,
            RenderStyleId = -1, GInfoFlags = uint.MaxValue, GInfoTag = int.MinValue,
        };
        var data = new GRepData { Faces = [face, face with { MeshArcs = [arc] }], InactiveFaces = [face] };
        byte[] expected = Encode(data, scene);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        var encoder = new BrowserGRepWire(writer: writer, sceneMeshFactsOnly: scene);
        Assert.True(encoder.TryWrite(data));
        Assert.True(encoder.TryWrite(data));
        Assert.Equal(expected.Concat(expected), buffer.ToArray());

        var decoder = new BrowserGRepWire(buffer.ToArray());
        var first = decoder.ReadRecord(0, expected.Length);
        Assert.Throws<EndOfStreamException>(() => decoder.ReadRecord(expected.Length, expected.Length - 1));
        var second = decoder.ReadRecord(expected.Length, expected.Length);
        var copy = second.Faces[0];
        Assert.NotSame(first.Faces[0], copy);
        Assert.NotSame(first.Faces[0].Vertices, copy.Vertices);
        Assert.Same(copy, Assert.Single(second.InactiveFaces!));
        Assert.Same(copy.Vertices, Assert.Single(copy.InnerVertices!));
        Assert.Same(copy.Vertices, Assert.Single(copy.SourceLoops!));
        Assert.Same(Assert.Single(copy.MeshArcs!), Assert.Single(second.Faces[1].MeshArcs!));
        Assert.Equal(uint.MaxValue, copy.GInfoFlags);
        Assert.Equal(int.MinValue, copy.GInfoTag);
        Assert.Equal(-1, copy.RenderStyleId);
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(copy.QuadratureArea!.Value));
        Assert.Equal(Encode(data, false), Encode(second, false));
    }

    [Fact]
    public void FullArchiveCompactsPatchesWithoutDroppingMeshOrDetailData()
    {
        double[] point = [-0.0, 1, 2];
        var source = new GRepFace { Origin = point, Vertices = [point], SourceLoops = [[point]] };
        var face = new BrFace { SurfaceKind = SurfaceKind.Plane, Loops = [], Envelope = [1, 2, 3, 4] };
        var geometry = new GRepData
        {
            Faces = [source, source with { Vertices = [point, [0, 1, 2]] }],
            MeshNodes = [new(1, 1, [face], 1)],
            Coarse = new() { Faces = [source with { Origin = [1, 2, 3] }] },
            Medium = new() { Faces = [source] },
        };
        var expected = Encode(geometry, false);
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch), largeSourceRecords: true);
        var record = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(geometry));
        Assert.True(record.Chunk.Length < expected.Length);
        var copy = archive.Read(record);
        Assert.Equal(expected, Encode(copy, false));
        Assert.Same(copy.Faces[0], Assert.Single(copy.Medium!.Faces));
        Assert.Same(copy.Faces[0].Origin, copy.Coarse!.Faces[0].Vertices![0]);
        Assert.Equal(face.Envelope, Assert.Single(Assert.Single(copy.MeshNodes!).Faces).Envelope);
    }

    private static byte[] Encode(GRepData geometry, bool scene)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        Assert.True(new BrowserGRepWire(writer: writer, sceneMeshFactsOnly: scene).TryWrite(geometry));
        return bytes.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DerivedPatchNormalPreservesBitsAndReferenceSlots(bool stream)
    {
        var seed = new GRepFace { SourceFace = 7 };
        double[] normal = [0, 0, 1];
        double[] origin = [0, 0, 0];
        List<double[]> quad = [origin, [1, 0, 0], [1, 1, 0], [0, 1, 0]];
        var patch = seed with { Origin = origin, XVector = normal, Vertices = quad };
        var data = new GRepData { Faces = [seed, patch] };
        var compact = Encode(data, true);
        // The explicitly negative zero must travel verbatim, even though it compares equal.
        data.Faces[1] = patch with { XVector = [-0.0, 0, 1] };
        Assert.Equal(compact.Length + 1 + 3 * sizeof(double), Encode(data, true).Length);

        double[] point = [0, 0, 1];
        data.Faces.Insert(1, patch);
        data.Faces.Add(patch with { Origin = normal });
        data.Faces.Add(patch with { Origin = point, XVector = point, Vertices = [point, [1, 0, 1], [0, 1, 1]] });
        data.Faces.Add(patch with { XVector = [0, 0, Math.BitIncrement(1.0)] });
        data.Faces.Add(patch with { XVector = [double.NaN, 0, 1] });
        data.Faces.Add(patch with { XVector = [0, 0, 1], Vertices = [[0, 0], origin, point] });
        var bytes = Encode(data, true);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        var decoded = stream ? new BrowserGRepWire(reader: reader).Read()
            : new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length);
        Assert.Equal(Encode(data, false), Encode(decoded, false));
        Assert.Same(decoded.Faces[1].XVector, decoded.Faces[3].Origin);
        Assert.Same(decoded.Faces[4].XVector, decoded.Faces[4].Vertices![0]);
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(decoded.Faces[2].XVector[0]));
    }

    [Fact]
    public void ScenePatchSurfacesBelongToIndividualSlotsAndRecordsAreIndependent()
    {
        using var scratch = new MemoryStream();
        var archive = new GeometryReplayArchive(new PartitionChunks.Backing(scratch), sceneMeshFactsOnly: true);
        var surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2)!;
        var plain = new GRepFace { SourceFace = 3 };
        var curved = plain with { Surface = surface };
        var data = new GRepData { Faces = [curved, plain, curved with { }, plain] };
        var first = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(data));
        var second = Assert.IsType<GeometryReplayArchive.Record>(archive.TryWrite(data));
        Assert.Equal(first.Chunk.Length, second.Chunk.Length);
        var replay = GeometryReplayArchive.ReadHeld(archive.Hold(second));
        Assert.Same(surface, replay.Faces[0].Surface);
        Assert.Null(replay.Faces[1].Surface);
        Assert.Same(surface, replay.Faces[2].Surface);
        Assert.Same(replay.Faces[1], replay.Faces[3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScenePatchCoordinatesRejectInvalidSlotsAndIncompleteTriples(bool truncated)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        var source = new GRepFace { SourceFace = 9 };
        double[] vector = [1.25, 2.25, 3.25];
        var data = new GRepData { Faces = [source, source with { Origin = vector }] };
        Assert.True(new BrowserGRepWire(writer: writer, sceneMeshFactsOnly: true).TryWrite(data));
        var bytes = packet.ToArray();
        int start = bytes.AsSpan().IndexOf(System.Runtime.InteropServices.MemoryMarshal.AsBytes(vector.AsSpan()));
        Assert.True(start > 0);
        if (truncated)
            Assert.Throws<EndOfStreamException>(() => new BrowserGRepWire(bytes).ReadRecord(0, start + sizeof(double)));
        else
        {
            bytes[start - 1] = byte.MaxValue;
            Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length));
        }
    }

    [Theory]
    [InlineData(true, -1)]
    [InlineData(false, -1)]
    [InlineData(false, int.MaxValue)]
    public void AWorkerFaceListMustFitInItsRecord(bool array, int count)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write(1); // geometry
        writer.Write(0); // style
        writer.Write(0u); // flags
        writer.Write(0); // bounding box
        writer.Write(0); // root bounding box
        writer.Write(2); // list of faces
        writer.Write(array);
        writer.Write(count);
        var bytes = packet.ToArray();
        Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(17)]
    public void SceneRejectsAPatchWithoutAnEarlierFace(byte tag)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write(1); // geometry
        writer.Write(0); // style
        writer.Write(0u); // flags
        writer.Write(0); // bounding box
        writer.Write(0); // root bounding box
        writer.Write(2); // list of faces
        writer.Write(false);
        writer.Write(1);
        writer.Write(3); // first face
        writer.Write(tag);
        var bytes = packet.ToArray();
        Assert.Throws<InvalidDataException>(() => new BrowserGRepWire(bytes).ReadRecord(0, bytes.Length));
    }

    [Fact]
    public void SceneReplayKeepsMeshNodeFactsAndPolygonsWithoutHoldingAnalyticSurfaces()
    {
        var curved = new BrFace
        {
            Marker = 7, SurfaceKind = SurfaceKind.Revolved, Loops = [],
            Revolved = new()
            {
                Origin = [0, 0, 0], Axis = [0, 0, 1], U0 = 0, V0 = 0,
                ProfileAt = u => [u, 1, 0], GeEnvelope = [0, 1, 0, Math.PI],
            },
        };
        var flat = new BrFace { Marker = 8, SurfaceKind = SurfaceKind.Plane, Loops = [] };
        var polygon = new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]] };
        var source = new GRepData
        {
            Faces = [polygon, polygon],
            InactiveFaces = [polygon],
            NodeMeasures = [new MeshNodeMeasure(10, 12, -5)],
            MeshNodes =
            [
                new(10, 2, [curved, flat], 1, [1, 2, 3]) { SourceMeasures = (12, 5), Style = 13, RenderStyleId = 17 },
                new(11, 3, [flat], 2) { Ghost = true },
            ],
        };

        GeometryReplayArchive.Record held;
        using (var scratch = new MemoryStream())
        {
            var backing = new PartitionChunks.Backing(scratch);
            var scene = new GeometryReplayArchive(backing, sceneMeshFactsOnly: true);
            var record = Assert.IsType<GeometryReplayArchive.Record>(scene.TryWrite(source));
            Assert.Null(record.Profiles);
            held = scene.Hold(record);
            // The full archive still has the original evaluator, even after the scene write.
            var full = new GeometryReplayArchive(backing);
            var original = Assert.IsType<GeometryReplayArchive.Record>(full.TryWrite(source));
            Assert.True(record.Chunk.Length < original.Chunk.Length);
            Assert.Same(curved, source.MeshNodes[0].Faces[0]);
            Assert.Same(curved.Revolved.ProfileAt, full.Read(original).MeshNodes![0].Faces[0].Revolved!.ProfileAt);
        }

        var replay = GeometryReplayArchive.ReadHeld(held);
        Assert.Equal(2, replay.Faces.Count);
        Assert.Same(replay.Faces[0], replay.Faces[1]);
        Assert.Equal(polygon.Vertices, replay.Faces[0].Vertices);
        Assert.Same(replay.Faces[0], Assert.Single(replay.InactiveFaces!));
        Assert.Equal(new MeshNodeMeasure(10, 12, -5), Assert.Single(replay.NodeMeasures!));
        var node = replay.MeshNodes![0];
        Assert.Same(node.Faces[1], replay.MeshNodes[1].Faces[0]);
        Assert.Equal((2L, 13, 17), (node.NodeOrder, node.Style, node.RenderStyleId));
        Assert.Equal(source.MeshNodes[0].Placement, node.Placement);
        Assert.True(replay.MeshNodes[1].Ghost);
        var body = new Model.GeometryData { MeshNodes = replay.MeshNodes };
        body.KeepSceneMeshNodeFacts();
        Assert.Equal(2, body.MeshNodeCount);
        Assert.True(body.HasCurvedFace([10]));
        Assert.False(body.HasCurvedFace([11]));
        Assert.True(body.TryGetMeshNodeMeasures(10, [8, 7], out var measures));
        Assert.Equal((12.0, 5.0), measures);
        Assert.False(body.TryGetMeshNodeMeasures(10, [7], out _));
        Assert.False(body.TryGetMeshNodeMeasures(11, [8], out _));
    }

    [Fact]
    public void OnlyReplayableSourceRecordsCanOmitBodiesWithLocalEvaluators()
    {
        var surface = new BrFace
        {
            SurfaceKind = SurfaceKind.Revolved, Loops = [],
            Revolved = new()
            {
                Origin = [0, 0, 0], Axis = [0, 0, 1], U0 = 0, V0 = 0,
                ProfileAt = u => [u, 1, 0], GeEnvelope = [0, 1, 0, Math.PI],
            },
        };
        var geometry = new GRepData
        {
            Faces = [new GRepFace { Vertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]] }],
            MeshNodes = [new(1, 1, [surface], 1)],
            BoundingBox = [0, 0, 0, 1, 1, 0],
        };
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        var codec = new BrowserGRepWire(writer: writer);
        Assert.True(BrowserSourceGeometry.WriteGeometryReply(writer, codec, geometry, allowSourceReplay: true));
        var bytes = packet.ToArray();
        Assert.Equal(2, bytes[0]);
        var (header, rank, end) = new BrowserGRepWire(bytes).ReadSceneHeader(1, bytes.Length - 1, headerOnly: true);
        Assert.Equal(bytes.Length, end);
        Assert.Equal(GRepBlockStore.Rank.From(geometry), rank);
        Assert.Equal(geometry.BoundingBox, header.BoundingBox);
        Assert.Empty(header.Faces);
        Assert.False(BrowserSourceGeometry.WriteGeometryReply(writer, codec, geometry));

        // A scene only needs the rendered triangles and the mesh face's surface kind.
        using var compact = new MemoryStream();
        using var compactWriter = new BinaryWriter(compact);
        var sceneCodec = new BrowserGRepWire(writer: compactWriter, sceneMeshFactsOnly: true);
        Assert.True(BrowserSourceGeometry.WriteGeometryReply(compactWriter, sceneCodec, geometry, allowSourceReplay: true));
        var encoded = compact.ToArray();
        Assert.Equal(0, encoded[0]);
        var reader = new BrowserGRepWire(encoded);
        var (_, sceneRank, start) = reader.ReadSceneHeader(1, encoded.Length - 1);
        Assert.Equal(rank, sceneRank);
        var restored = reader.ReadRecord(start, encoded.Length - start);
        var face = Assert.Single(Assert.Single(restored.MeshNodes!).Faces);
        Assert.Equal(SurfaceKind.Revolved, face.SurfaceKind);
        Assert.Null(face.Revolved);
        Assert.Equal(geometry.Faces[0].Vertices![2], Assert.Single(restored.Faces).Vertices![2]);

        geometry.Coarse = new GRepData();
        CheckDetailHeader(geometry, GRepBlockStore.DetailAlternatives.Coarse);
        geometry.Coarse = null;
        CheckDetailHeader(new GRepData { Coarse = geometry }, GRepBlockStore.DetailAlternatives.Coarse);
        CheckDetailHeader(new GRepData { Medium = geometry }, GRepBlockStore.DetailAlternatives.Medium);
        CheckDetailHeader(new GRepData { Coarse = new(), Medium = geometry },
            GRepBlockStore.DetailAlternatives.Coarse | GRepBlockStore.DetailAlternatives.Medium);

        // Shared placements require the full graph so the merge can update both lists.
        geometry.Coarse = new GRepData { Instances = geometry.Instances };
        Assert.False(BrowserSourceGeometry.WriteGeometryReply(writer, codec, geometry, allowSourceReplay: true));

        void CheckDetailHeader(GRepData source, GRepBlockStore.DetailAlternatives expected)
        {
            packet.SetLength(0);
            Assert.True(BrowserSourceGeometry.WriteGeometryReply(writer, codec, source, allowSourceReplay: true));
            var reply = packet.ToArray();
            Assert.Equal(5, reply[0]);
            Assert.Equal((byte)expected, reply[1]);
            var (root, saved, offset) = new BrowserGRepWire(reply).ReadSceneHeader(2, reply.Length - 2, headerOnly: true);
            Assert.Equal(reply.Length, offset);
            Assert.Equal(GRepBlockStore.Rank.From(source) with { Alternatives = 0 }, saved);
            Assert.Equal(source.BoundingBox, root.BoundingBox);
            Assert.False(BrowserSourceGeometry.WriteGeometryReply(writer, codec, source));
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
    public void TheQuantityViewOfABlockNoLongerHeldIsDecodedFromItsBytesAlone()
    {
        using var scratch = new MemoryStream();
        var store = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(scratch)));
        // The bytes are too short for a geometry block: decoding the block at its own detail level again would fail.
        StoreWithDeferredQuantities(store, new PartitionChunks.Block(new byte[8], 0, 8, null));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var replayed = store[1];

        Assert.Equal(73, replayed.GStyleElemId);
        Assert.Null(replayed.CoarseQuantityAvailability);
        Assert.Null(replayed.CoarseQuantities);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StoreWithDeferredQuantities(GRepBlockStore store, PartitionChunks.Block block)
    {
        var source = new GRepData { GStyleElemId = 73 };
        source.SetCoarseQuantityFactory(() => new GRepData());
        store.Set(1, source, block);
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
