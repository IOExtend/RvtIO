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
        geometry.Coarse = new GRepData();
        Assert.False(BrowserSourceGeometry.WriteGeometryReply(writer, codec, geometry, allowSourceReplay: true));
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
