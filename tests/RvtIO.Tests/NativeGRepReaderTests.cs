using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class NativeGRepReaderTests
{
    [Fact]
    public void SourceBoundsComeFromTheRootRatherThanAnInlineGRep()
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(100, "GRep", 0,
                    Field("m_bBox", 13, 16, count: 2, args: [Field("", 7, 16, count: 3)])),
                Class(102, "GElement", 100, Field("m_inline", 14, reference: 100)),
            ],
        };
        double[] rootBounds = [-1, -2, -3, 10, 20, 30];
        double[] childBounds = [1, 2, 3, 4, 5, 6];
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)102);
            foreach (double value in rootBounds.Concat(childBounds)) writer.Write(value);
        }

        byte[] stored = payload.ToArray();
        var geometry = Assert.IsType<NativeGRepReader.Geometry>(new NativeGRepReader(schema).Read(stored, 0, stored.Length));

        Assert.Equal(rootBounds, geometry.BoundingBox);
        Assert.Null(geometry.TightBoundingBox);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0xE0, false)]
    public void SourceSchemaReadsBoundsAndAnInstanceWithAWideId(int flags, bool visible)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId", 0),
                Class(21, "Identifier", 0, Field("m_id64", 11)),
                Class(100, "GRep", 0,
                    Field("m_bBox", 13, 16, count: 2, args: [Field("", 7, 16, count: 3)]),
                    Field("m_tightbBox", 13, 16, count: 2, args: [Field("", 7, 16, count: 3)]),
                    Field("m_subNodes", 14, 81)),
                Class(102, "GElement", 100),
                Class(200, "GInfo", 0, Field("m_flags", 5)),
                Class(202, "GInstance", 0, Field("m_GInfo", 14, reference: 200), Field("m_instanceInfo", 14, 1)),
                Class(300, "Trf", 0,
                    Field("m_3x3", 13, 16, count: 3, args: [Field("", 7, 16, count: 3)]),
                    Field("m_or", 7, 16, count: 3)),
                Class(301, "InstInfoBase", 0, Field("m_Trf", 14, reference: 300), Field("m_symbolId", 14, reference: 20)),
                Class(302, "InstanceInfo", 301),
            ],
        };
        double[] box = [-1, -2, -3, 10, 20, 30];
        double[] tight = [1, 2, 3, 4, 5, 6];
        double[] transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 8, 9, 10];
        const long symbolId = 4_500_000_003;
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)102);
            foreach (double value in box.Concat(tight)) writer.Write(value);
            writer.Write(1u);
            writer.Write(17u);
            writer.Write((ushort)202);
            writer.Write(flags);
            writer.Write(18u);
            writer.Write((ushort)302);
            foreach (double value in transform) writer.Write(value);
            writer.Write(symbolId);
        }

        byte[] stored = payload.ToArray();
        var reader = new NativeGRepReader(schema);
        var geometry = Assert.IsType<NativeGRepReader.Geometry>(reader.Read(stored, 0, stored.Length));
        Assert.Equal(box, geometry.BoundingBox);
        Assert.Equal(tight, geometry.TightBoundingBox);
        if (visible)
        {
            var instance = Assert.Single(geometry.Instances);
            Assert.Equal(symbolId, instance.SymbolId);
            Assert.Equal(transform, instance.Transform);
            Assert.Equal(0, instance.NodeIndex);
        }
        else Assert.Empty(geometry.Instances);
        Assert.Null(reader.Read(stored, 0, stored.Length - 1));
    }

    [Theory]
    [InlineData(0, 5_100_000_077L, false)]
    [InlineData(1_048_576, 123L, false)]
    [InlineData(0, 123L, true)]
    [InlineData(0, 2_147_483_647L, false)]
    public void SourceFacetedMeshKeepsItsTrianglesAndMaterialId(int paddingLength, long materialId, bool acceptsWorker)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId", 0),
                Class(21, "Identifier", 0, Field("m_id64", 11)),
                Class(100, "GElement", 0, Field("m_padding", 2, 80), Field("m_subNodes", 14, 81)),
                Class(200, "GPolyMesh", 0, Field("m_pFacetedTopology", 14, 1),
                    Field("m_materialID", 14, reference: 20)),
                Class(300, "FloatNormalsFacetedTopology", 0, Field("m_normalsFlag", 4),
                    Field("m_commonNormal", 6, 16, count: 3),
                    Field("m_normalsArr", 13, 80, args: [Field("", 6, 16, count: 3)])),
                Class(301, "FloatFacetedTopology", 300,
                    Field("m_pointsArr", 13, 80, args: [Field("", 6, 16, count: 3)])),
                Class(302, "FacetedTopology0", 301,
                    Field("m_facetsArr", 13, 80, args: [Field("", 3, 16, count: 3)])),
                Class(303, "FacetedTopology8", 302, Field("m_edgeVisFlagsArr", 2, 80)),
            ],
        };
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)100);
            writer.Write((uint)paddingLength);
            writer.Write(new byte[paddingLength]);
            writer.Write(1u);
            writer.Write(17u);
            writer.Write((ushort)200);
            writer.Write(18u);
            writer.Write((ushort)303);
            writer.Write(materialId);
            writer.Write(0u);
            writer.Write(0f);
            writer.Write(0f);
            writer.Write(1f);
            writer.Write(0u);
            writer.Write(3u);
            foreach (float value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) writer.Write(value);
            writer.Write(1u);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)2);
            writer.Write(1u);
            writer.Write((byte)7);
        }

        byte[] stored = payload.ToArray();
        var geometry = Assert.IsType<NativeGRepReader.Geometry>(new NativeGRepReader(schema).Read(stored, 0, stored.Length));
        var mesh = Assert.Single(geometry.Meshes);
        Assert.Equal(materialId, mesh.MaterialId);
        Assert.Equal(3, mesh.Topology.Points.Count);
        Assert.Equal(new double[] { 0, 1, 0 }, mesh.Topology.Points[2]);
        Assert.Equal((0, 1, 2), Assert.Single(mesh.Topology.Triangles));
        Assert.Equal((byte)7, Assert.Single(mesh.Topology.EdgeVisibility!));

        var sceneReader = new NativeGRepReader(schema, captureSceneGraph: true);
        int MapId(long id) => id == materialId ? 999 : (int)id;
        var built = sceneReader.ReadSceneGeometry(stored, 0, stored.Length, elementId: 19, MapId);
        Assert.NotNull(built);
        var rendered = Assert.Single(built.Faces);
        Assert.Equal(999, rendered.RenderStyleId);
        Assert.Equal(new double[] { 0, 0, 0 }, rendered.Vertices![0]);
        Assert.Equal(new double[] { 1, 0, 0 }, rendered.Vertices[1]);
        Assert.Equal(new double[] { 0, 1, 0 }, rendered.Vertices[2]);
        Assert.Null(sceneReader.ReadSceneGeometry(stored, 0, stored.Length - 1, elementId: 19, MapId));
        var reread = sceneReader.ReadSceneGeometry(stored, 0, stored.Length, elementId: 19, MapId);
        Assert.NotNull(reread);
        Assert.Equal(rendered.RenderStyleId, Assert.Single(reread.Faces).RenderStyleId);

        // A direct scene can discard the decoded graph and replay the original bytes from scratch.
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var raw = new PartitionChunks.Block(stored, 0, stored.Length, backing);
        var store = new GRepBlockStore();
        store.Set(19, built, raw, (uint)stored.Length, source: new(new NativeGRepReader(schema, captureSceneGraph: true),
            id => id == materialId ? 999 : (int)id, 19));
        var reconstructed = Assert.Single(store[19].Faces);
        Assert.Equal(rendered.RenderStyleId, reconstructed.RenderStyleId);
        Assert.Equal(rendered.Vertices[2], reconstructed.Vertices![2]);

        using var record = new MemoryStream();
        using (var writer = new BinaryWriter(record, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(19L);
            writer.Write(0u);
            writer.Write((uint)stored.Length);
            writer.Write(stored);
            writer.Write((uint)stored.Length);
        }
        byte[] frameBytes = record.ToArray();
        var frame = new PartitionFraming.Framed([frameBytes], [new(103, 19, 0, frameBytes.Length)], 8);
        var state = new ParsingState();
        RvtFileReader.ReadSourceSceneGeometry(state, schema, [frame], diag: null);
        Assert.True(state.GrepBlocks.TryGetValue(19, out var matched));
        Assert.Equal(rendered.Vertices[2], Assert.Single(matched.Faces).Vertices![2]);

        var ids = new ElementIdMap([]);
        Assert.Equal(int.MaxValue, ids.Key(5_100_000_078));
        var workerSchema = TfSchemaReader.ReadJson(TfSchemaReader.WriteJson(schema));
        foreach (bool includeDetailLevels in new[] { false, true })
        foreach (bool archiveGeometry in new[] { false, true })
        {
            var worker = new BrowserSourceGeometry.Worker(workerSchema, includeDetailLevels);
            bool? accepted = null;
            using var batch = new BrowserSourceGeometry.Batch(packet => SourceWorkerReply(worker.Decode(packet)), ids, (job, result) =>
            {
                accepted = result.HasValue;
                Assert.Equal(19L, job.Owner);
                if (result is not { } decoded) return;

                var geometryFromWorker = decoded.Geometry!;
                if (archiveGeometry)
                {
                    Assert.Empty(geometryFromWorker.Faces);
                    Assert.Equal(rendered.Vertices!.Count, decoded.DeferredSceneRank!.Value.VertexCount);
                    using var archiveData = new MemoryStream();
                    var archived = new GRepBlockStore(new GeometryReplayArchive(new PartitionChunks.Backing(archiveData)));
                    BlockParser.ApplyGRepBlock(archived, 19, geometryFromWorker, raw, (uint)stored.Length,
                        encoded: decoded.Encoding, deferredSceneRank: decoded.DeferredSceneRank);
                    Assert.True(archived.TryGetRank(19, out var savedRank));
                    Assert.Equal(decoded.DeferredSceneRank.Value, savedRank);

                    BlockParser.ApplyGRepBlock(archived, 20, geometryFromWorker, raw, (uint)stored.Length,
                        source: new(new NativeGRepReader(schema, captureSceneGraph: true, includeDetailLevels: false),
                            id => (int)id, 19), encoded: new byte[sizeof(int)], deferredSceneRank: decoded.DeferredSceneRank);
                    Assert.Equal(rendered.Vertices[2], Assert.Single(archived[20].Faces).Vertices![2]);
                    var mismatch = savedRank with { Alternatives = GRepBlockStore.DetailAlternatives.Medium };
                    foreach (var bytes in new[] { decoded.Encoding, ReadOnlyMemory<byte>.Empty })
                    {
                        BlockParser.ApplyGRepBlock(archived, 21, geometryFromWorker, raw, (uint)stored.Length,
                            source: new(new NativeGRepReader(schema, captureSceneGraph: true, includeDetailLevels: false),
                                id => (int)id, 19), encoded: bytes, deferredSceneRank: mismatch);
                        Assert.Throws<InvalidDataException>(() => archived[21]);
                        archived.Remove(21);
                    }
                    geometryFromWorker = archived[19];
                }
                var face = Assert.Single(geometryFromWorker.Faces);
                Assert.Equal((int)materialId, face.RenderStyleId);
                Assert.Equal(rendered.Vertices[2], face.Vertices![2]);
            }, archiveGeometry);
            batch.Add(new(19, stored, 0, stored.Length, raw));
            batch.Flush();
            Assert.Equal(acceptsWorker, accepted);
        }

        if (paddingLength != BrowserPendingGeometry.MaxPacketBytes) return;
        // With a scratch-backed queue the same large input travels alone. A reply that cannot
        // fit even in an otherwise empty slot must still reproduce the face from its source.
        var decoder = new BrowserSourceGeometry.Worker(workerSchema, includeDetailLevels: false);
        foreach (bool scene in new[] { false, true })
        foreach (bool overflow in new[] { false, true })
        {
            using var queue = new RecordingGeometryQueue(false, packet =>
            {
                Assert.Equal(scene, BitConverter.ToInt32(packet) < 0);
                return overflow ? EncodeOversize(packet) : decoder.Decode(packet);
            });
            var blocks = new GRepBlockStore(new GeometryReplayArchive(backing, largeSourceRecords: true,
                sceneMeshFactsOnly: scene));
            using var batch = new BrowserSourceGeometry.Batch(null, ids, (job, result) =>
            {
                var decoded = Assert.IsType<BrowserSourceGeometry.Result>(result);
                Assert.NotNull(decoded.DeferredSceneRank);
                Assert.Equal(overflow, decoded.Encoding.IsEmpty);
                BlockParser.ApplyGRepBlock(blocks, 19, decoded.Geometry!, job.Stored, (uint)job.Length,
                    source: new(sceneReader, id => (int)id, 19), encoded: decoded.Encoding, deferredSceneRank: decoded.DeferredSceneRank);
            }, archiveGeometry: true, pipeline: queue, sceneMeshFactsOnly: scene);
            batch.Add(new(19, stored, 0, stored.Length, raw));
            batch.Flush();
            Assert.Equal(1, queue.Submitted);
            Assert.Equal(1, batch.Deferred);
            var recovered = Assert.Single(blocks[19].Faces);
            Assert.Equal((int)materialId, recovered.RenderStyleId);
            Assert.Equal(rendered.Vertices[2], recovered.Vertices![2]);
        }

        byte[] EncodeOversize(byte[] packet) => BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
        {
            output.Write(1);
            output.Write(19);
            var large = new GRepData { Faces = built.Faces, Transform = new double[BrowserPendingGeometry.SingleResultBytes / sizeof(double)] };
            return BrowserSourceGeometry.WriteGeometryReply(output, codec, large, allowSourceReplay: true);
        }, boundOutput: true, singleSource: true);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlySingleSceneRepliesShareBitIdenticalSourceVertices(bool scene, bool single)
    {
        double[] first = [0.0, 2, 3], second = [0.0, 2, 3], signed = [-0.0, 2, 3];
        var geometry = new GRepData
        {
            Faces =
            [
                new() { Vertices = [first], Origin = first },
                new() { Vertices = [second, signed], Origin = second },
            ],
        };
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        var codec = new BrowserGRepWire(writer: writer, sceneMeshFactsOnly: scene);
        Assert.True(BrowserSourceGeometry.WriteGeometryReply(writer, codec, geometry, allowSourceReplay: single));
        var bytes = output.ToArray();
        var reader = new BrowserGRepWire(bytes);
        int offset = reader.ReadSceneHeader(1, bytes.Length - 1).BodyOffset;
        var faces = reader.ReadRecord(offset, bytes.Length - offset).Faces;
        var vertices = faces[1].Vertices!;
        Assert.Equal(scene && single, ReferenceEquals(faces[0].Vertices![0], vertices[0]));
        Assert.Same(vertices[0], faces[1].Origin);
        Assert.NotSame(vertices[0], vertices[1]);
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(vertices[1][0]));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public void DetailHeadersPreserveAlternativeLookupAndMergedPlacements(bool coarse, bool medium, bool conditional)
    {
        var detail = new GRepData { Instances = [new() { SymbolElemId = 31 }] };
        var geometry = new GRepData
        {
            Instances = [new() { SymbolElemId = 21 }],
            Faces = [new() { RenderStyleId = 12, Vertices = [[0, 1, 2]] }],
            Coarse = coarse ? detail : null,
            Medium = medium ? detail with { } : null,
            HasDetailLevelAlternatives = conditional,
        };
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var blocks = new GRepBlockStore(new GeometryReplayArchive(backing, largeSourceRecords: true));
        byte[]? reply = null;
        using var batch = new BrowserSourceGeometry.Batch(packet => reply = SourceWorkerReply(
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19);
                return BrowserSourceGeometry.WriteGeometryReply(output, codec, geometry);
            })), ids: null, (_, result) =>
        {
            var accepted = Assert.IsType<BrowserSourceGeometry.Result>(result);
            Assert.False(accepted.Encoding.IsEmpty);
            Assert.Equal(GRepBlockStore.Rank.From(geometry), accepted.DeferredSceneRank);
            var header = Assert.IsType<GRepData>(accepted.Geometry);
            Assert.Empty(header.Faces);
            var stored = new PartitionChunks.Block([42], 0, 1, backing);
            BlockParser.ApplyGRepBlock(blocks, 19, header, stored, 1,
                encoded: accepted.Encoding, deferredSceneRank: accepted.DeferredSceneRank);
        }, archiveGeometry: true);
        batch.Add(new(19, [], 0, 0, null));
        batch.Flush();
        Array.Clear(reply!);
        Assert.Equal(1, batch.Deferred);
        Assert.Equal(coarse, blocks.HasDetailAlternative(19, GRepBlockStore.DetailAlternatives.Coarse, []));
        Assert.Equal(medium, blocks.HasDetailAlternative(19, GRepBlockStore.DetailAlternatives.Medium, []));
        // A Fine-only worker does not build the alternative, but its header still rules out using Fine at Medium.
        Assert.Equal(conditional, blocks.HasDetailAlternative(19, GRepBlockStore.DetailAlternatives.Conditional, []));
        Assert.False(blocks.HasDetailAlternative(19, GRepBlockStore.DetailAlternatives.CoarseQuantities, []));
        BlockParser.ApplyGRepBlock(blocks, 19, new() { Instances = [new() { SymbolElemId = 22 }] }, null, 0);
        var replay = blocks[19];
        Assert.Equal(12, Assert.Single(replay.Faces).RenderStyleId);
        Assert.Equal(new[] { 21, 22 }, replay.Instances.Select(i => i.SymbolElemId));
        if (coarse) Assert.Equal(31, Assert.Single(replay.Coarse!.Instances).SymbolElemId);
        if (medium) Assert.Equal(31, Assert.Single(replay.Medium!.Instances).SymbolElemId);
        if (coarse && medium) Assert.Same(replay.Coarse!.Instances, replay.Medium!.Instances);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(255)]
    public void InvalidDetailMaskFallsBackBeforeUsingTheBody(byte mask)
    {
        using var batch = new BrowserSourceGeometry.Batch(packet => SourceWorkerReply(
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19);
                output.Write((byte)4);
                output.Write(mask);
                codec.WriteSceneHeader(new GRepData());
                return codec.TryWrite(new GRepData());
            })), ids: null, (_, result) => Assert.Null(result), archiveGeometry: true);
        batch.Add(new(19, [], 0, 0, null));
        batch.Flush();
        Assert.Equal(0, batch.Accepted);
    }

    [Fact]
    public void DetailOverflowDiscardsOnlyItsFrameInABatch()
    {
        int written = 0;
        using var batch = new BrowserSourceGeometry.Batch(packet => SourceWorkerReply(
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19 + written);
                var geometry = written++ == 0
                    ? new GRepData { Medium = new() { Transform = new double[BrowserPendingGeometry.SingleResultBytes / sizeof(double)] } }
                    : new GRepData { Coarse = new() { SymbolElemId = 31 } };
                return BrowserSourceGeometry.WriteGeometryReply(output, codec, geometry);
            }, boundOutput: true, compactPatches: true)), ids: null, (job, result) =>
        {
            if (job.Owner == 19) Assert.Null(result);
            else
            {
                Assert.Equal(20, job.Owner);
                var accepted = Assert.IsType<BrowserSourceGeometry.Result>(result);
                Assert.Equal(31, accepted.Geometry?.Coarse?.SymbolElemId);
            }
        });
        batch.Add(new(19, [], 0, 0, null));
        batch.Add(new(20, [], 0, 0, null));
        batch.Flush();
        Assert.Equal(2, written);
        Assert.Equal(1, batch.Accepted);
    }

    [Fact]
    public void LargeDetailReplyKeepsOnlyTheHeaderWhenItsOwnSlotOverflows()
    {
        using var queue = new RecordingGeometryQueue(false, packet =>
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19);
                var large = new GRepData { Medium = new() { Transform = new double[BrowserPendingGeometry.SingleResultBytes / sizeof(double)] } };
                return BrowserSourceGeometry.WriteGeometryReply(output, codec, large, allowSourceReplay: true);
            }, boundOutput: true, singleSource: true));
        using var batch = new BrowserSourceGeometry.Batch(null, null, (_, result) =>
        {
            var accepted = Assert.IsType<BrowserSourceGeometry.Result>(result);
            Assert.True(accepted.Encoding.IsEmpty);
            Assert.Equal(GRepBlockStore.DetailAlternatives.Medium, accepted.DeferredSceneRank!.Value.Alternatives);
        }, archiveGeometry: true, pipeline: queue);
        byte[] data = new byte[BrowserPendingGeometry.MaxPacketBytes];
        batch.Add(new(19, data, 0, data.Length, null));
        batch.Flush();
        Assert.Equal(1, batch.Deferred);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void SourceWorkerDecodesResidentOrSharedDetailGeometriesBeforeMerging(bool archiveGeometry, bool shared)
    {
        var geometry = new GRepData
        {
            Coarse = new GRepData { SymbolElemId = 20 },
            Medium = new GRepData { SymbolElemId = 21 },
        };
        if (shared) geometry.Coarse.Instances = geometry.Instances;
        BrowserSourceGeometry.Result? accepted = null;
        using var batch = new BrowserSourceGeometry.Batch(packet => SourceWorkerReply(
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19);
                return BrowserSourceGeometry.WriteGeometryReply(output, codec, geometry);
            })), ids: null, (_, result) => accepted = result, archiveGeometry);

        batch.Add(new(19, [], 0, 0, null));
        batch.Flush();

        Assert.NotNull(accepted);
        var decoded = accepted.Value;
        Assert.Null(decoded.DeferredSceneRank);
        Assert.True(decoded.Encoding.IsEmpty);
        Assert.Equal(20, decoded.Geometry?.Coarse?.SymbolElemId);
        Assert.Equal(21, decoded.Geometry?.Medium?.SymbolElemId);
        if (shared) Assert.Same(decoded.Geometry!.Instances, decoded.Geometry.Coarse!.Instances);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void QueuedSourceGeometryKeepsCommitOrderAcrossOversizeAndFailedReplies(bool failFirstPacket, bool scene)
    {
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        using var worker = new RecordingGeometryQueue(failFirstPacket);
        byte[] first = [10, 11, 12, 13];
        var stored = new PartitionChunks.Block(first, 1, 2, backing);
        byte[] second = [20, 21, 22, 23];
        byte[] large = new byte[BrowserPendingGeometry.MaxPacketBytes];
        byte[] last = [40, 41, 42, 43];
        var committed = new List<long>();
        using var batch = new BrowserSourceGeometry.Batch(null, null, (job, result) =>
        {
            committed.Add(job.Owner);
            Assert.Equal(2, worker.Submitted);
            Assert.Equal(job.Owner == 202 || (job.Owner is 101 or 102) && failFirstPacket, !result.HasValue);
            var (bytes, start) = job.OpenInput();
            if (job.Owner == 101) Assert.Equal(new byte[] { 11, 12 }, bytes.AsSpan(start, job.Length).ToArray());
            if (job.Owner == 102) Assert.Equal(new byte[] { 21, 22 }, bytes.AsSpan(start, job.Length).ToArray());
            if (job.Owner == 202) Assert.Same(large, bytes);
            if (job.Owner == 303) Assert.Equal(new byte[] { 41, 42 }, bytes.AsSpan(start, job.Length).ToArray());
        }, pipeline: worker, sceneMeshFactsOnly: scene);

        batch.Add(new(101, first, 1, 2, stored));
        batch.Add(new(102, second, 1, 2, null));
        batch.Add(new(202, large, 0, large.Length, null));
        batch.Add(new(303, last, 1, 2, null));
        Assert.Empty(committed);
        batch.Flush();

        Assert.Equal(new long[] { 101, 102, 202, 303 }, committed);
        Assert.Equal(1, batch.LocalWithPendingPackets);
        Assert.Equal(3, batch.MaxQueued);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedGeometryReplaysBorrowedAndCrossingRecordsAfterSegmentsAreReleased(bool fail)
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch))
        {
            new byte[] { 0, 1, 2, 3, 4 }, Array.Empty<byte>(), new byte[] { 5, 6, 7, 8 },
        };
        var source = new BrowserSourceGeometry.QueuedSource(chunks);
        var buffer = new PartitionFraming.SegmentBuffer();
        byte[][] expected = [[1, 2], [3, 4, 5, 6], [7, 8]];
        int applied = 0;
        using var queue = new RecordingGeometryQueue(fail, packet =>
        {
            int at = 0;
            foreach (var bytes in expected)
            {
                at += BrowserPendingGeometry.FrameHeaderSize + BrowserPendingGeometry.BlockHeaderSize;
                Assert.True(packet.AsSpan(at, bytes.Length).SequenceEqual(bytes));
                at += bytes.Length;
            }
            Assert.Equal(packet.Length, at);
            return BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, _) =>
            {
                output.Write(1);
                output.Write(0);
                return true;
            });
        });
        using var batch = new BrowserSourceGeometry.Batch(null, null, (job, result) =>
        {
            Assert.Equal(fail, !result.HasValue);
            Assert.Equal(applied + 1, job.Owner);
            var (bytes, start) = job.OpenInput();
            Assert.True(bytes.AsSpan(start, job.Length).SequenceEqual(expected[applied++]));
        }, archiveGeometry: true, pipeline: queue);

        var first = source.Read(new(103, 1, 1, 2), buffer);
        batch.Add(first);
        var crossing = source.Read(new(103, 2, 3, 4), buffer);
        Assert.Empty(crossing.Data);
        batch.Add(crossing);
        var last = source.Read(new(103, 3, 7, 2), buffer);
        Assert.Same(first.Data, last.Data);
        batch.Add(last);
        chunks.Clear();
        Array.Clear(last.Data);
        Assert.Equal(0, applied);
        batch.Flush();
        Assert.Equal(1, queue.Submitted);
        Assert.Equal(3, applied);
        Assert.Equal(9, scratch.Length);
    }

    [Theory]
    [InlineData(BrowserPendingGeometry.MaxPacketBytes, true)]
    [InlineData(BrowserPendingGeometry.MaxSinglePacketBytes - BrowserPendingGeometry.FrameHeaderSize - BrowserPendingGeometry.BlockHeaderSize, true)]
    [InlineData(BrowserPendingGeometry.MaxSinglePacketBytes - BrowserPendingGeometry.FrameHeaderSize - BrowserPendingGeometry.BlockHeaderSize + 1, false)]
    public void LargeScenePacketsPreserveInputOnFailedReply(int length, bool sent)
    {
        byte[] data = new byte[length];
        data[0] = 17;
        data[^1] = 23;
        using var queue = new RecordingGeometryQueue(failFirstPacket: true);
        var applied = new List<long>();
        using var batch = new BrowserSourceGeometry.Batch(null, null, (job, result) =>
        {
            applied.Add(job.Owner);
            if (job.Owner != 1) return;
            Assert.Null(result);
            var (bytes, offset) = job.OpenInput();
            Assert.True(bytes.AsSpan(offset, job.Length).SequenceEqual(data));
        }, archiveGeometry: true, pipeline: queue);
        batch.Add(new(1, data, 0, data.Length, null));
        batch.Add(new(2, [42], 0, 1, null));
        batch.Flush();
        Assert.Equal(sent ? 2 : 1, queue.Submitted);
        Assert.Equal(new long[] { 1, 2 }, applied);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void MalformedSceneHeaderFallsBackToLocalDecode(byte marker, bool extraByte)
    {
        using var queue = new RecordingGeometryQueue(false, packet =>
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19);
                output.Write(marker);
                codec.WriteSceneHeader(new GRepData());
                if (extraByte) output.Write((byte)1);
                return true;
            }));
        int applied = 0;
        using var batch = new BrowserSourceGeometry.Batch(null, null, (_, result) =>
        {
            Assert.Null(result);
            applied++;
        }, archiveGeometry: true, pipeline: queue);
        byte[] data = new byte[BrowserPendingGeometry.MaxPacketBytes];
        batch.Add(new(19, data, 0, data.Length, null));
        batch.Flush();
        Assert.Equal(1, queue.Submitted);
        Assert.Equal(1, applied);
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(2, 5, 2)]
    [InlineData(4, 1, 1)]
    [InlineData(4, 0, 0)]
    public void GeometryWaitAdvancesOnlyAvailableRecordChunks(int pendingPolls, int available, int expected)
    {
        int polls = 0, attempts = 0;
        using var queue = new RecordingGeometryQueue(failFirstPacket: true,
            pending: ticket => ticket == 0 && polls++ < pendingPolls);
        var applied = new List<long>();
        using var batch = new BrowserSourceGeometry.Batch(null, null, (job, result) =>
        {
            Assert.Equal(job.Owner == 1, !result.HasValue);
            applied.Add(job.Owner);
        }, archiveGeometry: true, pipeline: queue, advanceRecords: () => ++attempts <= available);

        var data = new byte[BrowserPendingGeometry.MaxPacketBytes];
        batch.Add(new(1, data, 0, data.Length, null));
        batch.Add(new(2, [3], 0, 1, null));
        batch.Flush();

        Assert.Equal(new long[] { 1, 2 }, applied);
        Assert.Equal(expected, batch.OverlappedChunks);
        Assert.Equal(Math.Min(available + 1, pendingPolls), attempts);
    }

    private sealed class RecordingGeometryQueue(bool failFirstPacket, Func<byte[], byte[]>? decode = null,
        Func<int, bool>? pending = null) : BrowserSourceGeometry.IQueue
    {
        private readonly List<byte[]> replies = [];
        public int Capacity => 3;
        public int Submitted => replies.Count;

        public int Submit(Span<byte> packet)
        {
            int ticket = replies.Count;
            replies.Add(failFirstPacket && ticket == 0 ? [] : SourceWorkerReply(
                decode?.Invoke(packet.ToArray()) ?? BrowserPendingGeometry.EncodeWorkerBatch(packet.ToArray(), (_, _, output, _) =>
                {
                    output.Write(1);
                    output.Write(0);
                    return true;
                })));
            return ticket;
        }

        public bool IsPending(int ticket) => pending?.Invoke(ticket) ?? false;
        public byte[] Collect(int ticket) => replies[ticket];
        public void Dispose() { }
    }

    private static byte[] SourceWorkerReply(byte[] body)
    {
        using var response = new MemoryStream();
        using var reply = new BinaryWriter(response);
        reply.Write(body.Length);
        reply.Write(body);
        reply.Write(0);
        reply.Write(0);
        reply.Write(0);
        return response.ToArray();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SourceBRepReadsPlaneAndOnlyConsistentClosedLoops(bool brokenBackLink, bool openLoop)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId", 0),
                Class(21, "Identifier", 0, Field("m_id64", 11)),
                Class(100, "GElement", 0, Field("m_subNodes", 14, 81)),
                Class(201, "GBRep", 0, Field("m_pFaces", 14, 81)),
                Class(202, "Geometry", 201, Field("m_pEdges", 14, 81)),
                Class(301, "GFace", 0, Field("m_pFirstLoop", 14, 1), Field("m_renderStyleId", 14, reference: 20)),
                Class(302, "Face", 301, Field("m_pSurf", 14, 1)),
                Class(401, "Envelope", 0, Field("m_corners", 13, 16, count: 2, args: [Field("", 7, 16, count: 2)])),
                Class(402, "Surface", 0, Field("m_Envelope", 14, reference: 401), Field("m_orientFlag", 1)),
                Class(403, "Plane", 402, Field("m_origin", 7, 16, count: 3), Field("m_xVec", 7, 16, count: 3),
                    Field("m_yVec", 7, 16, count: 3)),
                Class(501, "GEdgeLoop", 0, Field("m_nextLoop", 14, 1), Field("m_pFace", 14, 3),
                    Field("m_next", 14, 3), Field("m_prev", 14, 3), Field("m_open", 1)),
                Class(502, "EdgeLoop", 501),
                Class(601, "EdgePnt", 0, Field("uv", 13, 16, count: 2, args: [Field("", 7, 16, count: 2)])),
                Class(602, "GEdge", 0, Field("m_pFace", 14, 19, count: 2), Field("m_next", 14, 19, count: 2),
                    Field("m_prev", 14, 19, count: 2), Field("m_interiorEdgePnts", 14, 80, reference: 601),
                    Field("m_firstAndLastEdgePnts", 14, 16, count: 2, reference: 601), Field("m_flags", 2)),
                Class(603, "Edge", 602),
            ],
        };

        const uint faceHandle = 30, loopHandle = 50;
        const long style = 5_181_200_999;
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((ushort)100);
        writer.Write(1u);
        Pointer(17, 202);
        writer.Write(1u);
        Pointer(faceHandle, 302);
        writer.Write(3u);
        for (uint handle = 60; handle < 63; handle++) Pointer(handle, 603);
        Pointer(loopHandle, 502);
        writer.Write(style);
        Pointer(40, 403);

        Edge(0, 61, loopHandle, (0, 0), (4, 0), midpoint: (2, 0));
        Edge(1, 62, brokenBackLink ? loopHandle : 60, (4, 0), (4, 6));
        Edge(0, loopHandle, 61, (4, 6), (0, 0));

        writer.Write(0u);
        writer.Write(faceHandle);
        writer.Write(60u);
        writer.Write(62u);
        writer.Write(openLoop ? (byte)1 : (byte)0);
        foreach (double number in new double[] { 0, 0, 4, 6 }) writer.Write(number);
        writer.Write((byte)1);
        foreach (double number in new double[] { 9, 8, 7, 1, 0, 0, 0, 1, 0 }) writer.Write(number);

        byte[] stored = payload.ToArray();
        var geometry = Assert.IsType<NativeGRepReader.Geometry>(new NativeGRepReader(schema).Read(stored, 0, stored.Length));
        var face = Assert.Single(geometry.PlanarFaces);
        Assert.Equal(faceHandle, face.Handle);
        Assert.Equal(loopHandle, face.FirstLoopHandle);
        Assert.Equal(style, face.RenderStyleId);
        Assert.Equal(new double[] { 9, 8, 7 }, face.Surface.Origin);
        Assert.Equal(new double[] { 0, 0, 4, 6 }, face.Surface.Envelope);
        Assert.Equal((byte)1, face.Surface.Orientation);
        if (brokenBackLink || openLoop)
        {
            Assert.Null(face.Loops);
            return;
        }
        var loop = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<NativeGRepReader.PlanarLoop>>(face.Loops));
        Assert.Collection(loop.Edges,
            edge => Assert.Equal(new NativeGRepReader.Uv[] { new(0, 0), new(2, 0), new(4, 0) }, edge.Points),
            edge => { Assert.Equal(1, edge.FaceSide); Assert.Equal(new NativeGRepReader.Uv(4, 6), edge.Points[1]); },
            edge => Assert.Equal(62u, edge.Handle));

        var ids = new ElementIdMap([]);
        int localStyle = ids.Key(style);
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];
        Assert.Null(Assert.Single(FamilyRecordReader.FilledFaces(geometry, 1, identity)!).NestedRenderStyleId);
        Assert.Equal(localStyle, Assert.Single(FamilyRecordReader.FilledFaces(geometry, 1, identity, ids)!).NestedRenderStyleId);

        void Pointer(uint handle, ushort type) { writer.Write(handle); writer.Write(type); }

        void Edge(int side, uint next, uint previous, (double U, double V) start, (double U, double V) end,
            (double U, double V)? midpoint = null)
        {
            Pair(faceHandle);
            Pair(next);
            Pair(previous);
            writer.Write(midpoint.HasValue ? 1u : 0u);
            if (midpoint is { } point) Point(point);
            Point(start);
            Point(end);
            writer.Write((byte)6);

            void Pair(uint value)
            {
                writer.Write(side == 0 ? value : 0u);
                writer.Write(side == 1 ? value : 0u);
            }

            void Point((double U, double V) point)
            {
                writer.Write(side == 0 ? point.U : double.NaN);
                writer.Write(side == 0 ? point.V : double.NaN);
                writer.Write(side == 1 ? point.U : double.NaN);
                writer.Write(side == 1 ? point.V : double.NaN);
            }
        }
    }

    // Revit 2027 stores the parameter of a spline node after its point and tangent, the earlier releases before them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceRevolutionReadsAHermiteProfileInEitherNodeLayout(bool parameterLast)
    {
        SchemaField parameter = Field("m_iParametr", 7), position = Field("m_iPoint", 7, 16, count: 3), tangent = Field("m_iTangent", 7, 16, count: 3);

        var built = ReadHermiteRevolution(parameterLast ? [position, tangent, parameter] : [parameter, position, tangent], parameterLast);

        var vertices = Assert.IsType<GRepData>(built).Faces.SelectMany(face => face.Vertices!).ToArray();
        // The profile is the line x = 2 from z = 0 to z = 10, so the surface is a quarter of a cylinder.
        Assert.Equal(0, vertices.Min(vertex => vertex[2]), 9);
        Assert.Equal(10, vertices.Max(vertex => vertex[2]), 9);
        Assert.Equal(2, vertices.Max(vertex => Math.Sqrt(vertex[0] * vertex[0] + vertex[1] * vertex[1])), 9);
    }

    [Fact]
    public void SourceRevolutionWithAnUnknownSplineNodeLayoutIsNotRead() =>
        Assert.Null(ReadHermiteRevolution([Field("m_iTangent", 7, 16, count: 3), Field("m_iPoint", 7, 16, count: 3), Field("m_iParametr", 7)],
            parameterLast: true));

    private static GRepData? ReadHermiteRevolution(SchemaField[] nodeFields, bool parameterLast)
    {
        SchemaField Vector(string name) => Field(name, 7, 16, count: 3);
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId", 0),
                Class(21, "Identifier", 0, Field("m_id64", 11)),
                Class(100, "GElement", 0, Field("m_subNodes", 14, 81)),
                Class(201, "GBRep", 0, Field("m_pFaces", 14, 81)),
                Class(202, "Geometry", 201, Field("m_pEdges", 14, 81)),
                Class(301, "GFace", 0, Field("m_pFirstLoop", 14, 1), Field("m_renderStyleId", 14, reference: 20)),
                Class(302, "Face", 301, Field("m_pSurf", 14, 1)),
                Class(401, "Envelope", 0, Field("m_corners", 13, 16, count: 2, args: [Field("", 7, 16, count: 2)])),
                Class(402, "Surface", 0, Field("m_Envelope", 14, reference: 401), Field("m_orientFlag", 1)),
                Class(403, "SurfRev", 402, Vector("m_center"), Vector("m_xVec"), Vector("m_yVec"), Vector("m_zVec"),
                    Field("m_pProfileCurve", 14, 1)),
                Class(450, "GCurve", 0, Field("m_endParams", 7, 16, count: 2)),
                Class(451, "GHermiteSpline", 450, Field("m_Periodic", 1), Field("m_NodeArray", 14, 80, reference: 452)),
                Class(452, "SplineNode", 0, nodeFields),
                Class(501, "GEdgeLoop", 0, Field("m_nextLoop", 14, 1), Field("m_pFace", 14, 3),
                    Field("m_next", 14, 3), Field("m_prev", 14, 3), Field("m_open", 1)),
                Class(502, "EdgeLoop", 501),
                Class(601, "EdgePnt", 0, Field("uv", 13, 16, count: 2, args: [Field("", 7, 16, count: 2)])),
                Class(602, "GEdge", 0, Field("m_pFace", 14, 19, count: 2), Field("m_next", 14, 19, count: 2),
                    Field("m_prev", 14, 19, count: 2), Field("m_interiorEdgePnts", 14, 80, reference: 601),
                    Field("m_firstAndLastEdgePnts", 14, 16, count: 2, reference: 601), Field("m_flags", 2)),
                Class(603, "Edge", 602),
            ],
        };
        const uint face = 30, loop = 50, firstEdge = 60;
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        void Pointer(uint handle, ushort type) { writer.Write(handle); writer.Write(type); }
        void Reals(params double[] values) { foreach (double value in values) writer.Write(value); }

        writer.Write((ushort)100);
        writer.Write(1u); Pointer(17, 202);
        writer.Write(1u); Pointer(face, 302);
        writer.Write(4u);
        for (uint edge = 0; edge < 4; edge++) Pointer(firstEdge + edge, 603);
        Pointer(loop, 502);
        writer.Write(-1L);
        Pointer(40, 403);
        double quarter = Math.PI / 2;
        double[][] corners = [[0, 0], [quarter, 0], [quarter, 10], [0, 10]];
        for (uint edge = 0; edge < 4; edge++)
        {
            foreach (uint handle in new[] { face, edge == 3 ? loop : firstEdge + edge + 1, edge == 0 ? loop : firstEdge + edge - 1 })
            {
                writer.Write(handle);
                writer.Write(0u);
            }
            writer.Write(0u);
            foreach (double[] corner in new[] { corners[edge], corners[(edge + 1) % 4] }) Reals(corner[0], corner[1], double.NaN, double.NaN);
            writer.Write((byte)6);
        }
        writer.Write(0u);
        writer.Write(face);
        writer.Write(firstEdge);
        writer.Write(firstEdge + 3);
        writer.Write((byte)0);
        Reals(0, 0, quarter, 10);
        writer.Write((byte)1);
        Reals(0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1);
        Pointer(41, 451);
        Reals(0, 10);
        writer.Write((byte)0);
        writer.Write(2u);
        foreach (double end in new double[] { 0, 10 })
        {
            if (!parameterLast) Reals(end);
            Reals(2, 0, end, 0, 0, 1);
            if (parameterLast) Reals(end);
        }

        byte[] stored = payload.ToArray();
        return new NativeGRepReader(schema, captureSceneGraph: true).ReadSceneGeometry(stored, 0, stored.Length, elementId: 19, id => (int)id);
    }

    private static SchemaClass Class(int id, string name, int parent, params SchemaField[] fields) =>
        new(id, name, parent, 0, [.. fields], []);

    private static SchemaField Field(string name, byte type, byte mods = 0, int? count = null,
        int? reference = null, List<SchemaField>? args = null) =>
        new(name, type, mods, 0, count, reference, null, args);

    // 0x4000 marks model geometry: a mesh node without it is not drawn.
    [Theory]
    [InlineData(0x00000000u, 0)]
    [InlineData(0x80000000u, 0)]
    [InlineData(0x00004000u, 1)]
    [InlineData(0x80004000u, 1)]
    public void SourceNodeInfoSurvivesTheHighBitOfItsFlags(uint flags, int faces)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId", 0),
                Class(21, "Identifier", 0, Field("m_id64", 11)),
                Class(100, "GElement", 0, Field("m_subNodes", 14, 81)),
                Class(150, "GInfo", 0, Field("m_flags", 5), Field("m_tag", 4), Field("m_controlCommand", 4),
                    Field("m_categoryId", 14, reference: 20)),
                Class(200, "GPolyMesh", 0, Field("m_GInfo", 14, reference: 150), Field("m_pFacetedTopology", 14, 1),
                    Field("m_materialID", 14, reference: 20)),
                Class(300, "FloatNormalsFacetedTopology", 0, Field("m_normalsFlag", 4), Field("m_commonNormal", 6, 16, count: 3),
                    Field("m_normalsArr", 13, 80, args: [Field("", 6, 16, count: 3)])),
                Class(301, "FloatFacetedTopology", 300, Field("m_pointsArr", 13, 80, args: [Field("", 6, 16, count: 3)])),
                Class(302, "FacetedTopology0", 301, Field("m_facetsArr", 13, 80, args: [Field("", 3, 16, count: 3)])),
                Class(303, "FacetedTopology8", 302, Field("m_edgeVisFlagsArr", 2, 80)),
            ],
        };
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)100);
            writer.Write(1u); writer.Write(17u); writer.Write((ushort)200);
            writer.Write(flags); writer.Write(55); writer.Write(0); writer.Write(-1L);
            writer.Write(18u); writer.Write((ushort)303);
            writer.Write(123L);
            writer.Write(0u); writer.Write(0f); writer.Write(0f); writer.Write(1f); writer.Write(0u);
            writer.Write(3u);
            foreach (float value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) writer.Write(value);
            writer.Write(1u); writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)2);
            writer.Write(1u); writer.Write((byte)7);
        }
        byte[] stored = payload.ToArray();

        var built = new NativeGRepReader(schema, captureSceneGraph: true)
            .ReadSceneGeometry(stored, 0, stored.Length, elementId: 19, id => (int)id);

        Assert.Equal(faces, built?.Faces.Count ?? 0);
    }

    [Fact]
    public void SourceWorkerKeepsDetailGeometriesWhenArchiveIsAvailable()
    {
        var geometry = new GRepData
        {
            Coarse = new GRepData { SymbolElemId = 20 },
            Medium = new GRepData { SymbolElemId = 21 },
        };
        BrowserSourceGeometry.Result? accepted = null;
        using var batch = new BrowserSourceGeometry.Batch(packet => SourceWorkerReply(
            BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, output, codec) =>
            {
                output.Write(1);
                output.Write(19);
                return BrowserSourceGeometry.WriteGeometryReply(output, codec, geometry);
            })), ids: null, (_, result) => accepted = result, archiveGeometry: true);

        batch.Add(new(19, [], 0, 0, null));
        batch.Flush();

        Assert.NotNull(accepted);
        var decoded = accepted.Value;
        // The detail levels travel with the encoded body and its rank, which names the alternatives it holds.
        Assert.Equal(GRepBlockStore.DetailAlternatives.Coarse | GRepBlockStore.DetailAlternatives.Medium,
            decoded.DeferredSceneRank!.Value.Alternatives);
        Assert.False(decoded.Encoding.IsEmpty);
        var replayed = new BrowserGRepWire(decoded.Encoding).ReadRecord(0, decoded.Encoding.Length);
        Assert.Equal(20, replayed.Coarse?.SymbolElemId);
        Assert.Equal(21, replayed.Medium?.SymbolElemId);
    }

    // A fill whose loop has no area in its stored UV is a line: it must not pass as a face the drawing shows, whatever the placement.
    [Theory]
    [InlineData(0.0, false)]
    [InlineData(1.0, true)]
    public void AFillWhoseLoopHasNoStoredAreaIsRefused(double thirdV, bool drawn)
    {
        var plane = new NativeGRepReader.Plane([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 0, 2, 2, 0], 1);
        var corners = new[] { new NativeGRepReader.Uv(0, 0), new NativeGRepReader.Uv(2, 0), new NativeGRepReader.Uv(0, thirdV) };
        var edges = new List<NativeGRepReader.PlanarEdge>
        {
            new(1, 1, 0, [corners[0], corners[1]]),
            new(2, 1, 0, [corners[1], corners[2]]),
            new(3, 1, 0, [corners[2], corners[0]]),
        };
        var face = new NativeGRepReader.PlanarFace(10, 0, 20, null, null, plane, [new NativeGRepReader.PlanarLoop(20, edges)]);
        var read = new NativeGRepReader.Geometry(null, null, [], [], [face]);
        double[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];

        var faces = FamilyRecordReader.FilledFaces(read, 1, identity);

        if (drawn) Assert.Single(faces!);
        else Assert.Null(faces);
    }
}
