using System.Buffers.Binary;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Some tests below hold one decode until another one runs, which needs a second thread of the pool at once; a pool busy with the tests of
/// another class could start it later than the wait of the test allows.</summary>
[CollectionDefinition("GRepBlockDecode", DisableParallelization = true)]
public sealed class GRepBlockDecodeCollection;

/// <summary>Decoding the GRep blocks of a parse pass and applying the results: the apply order and thread, the browser path and the
/// first-wins rules of the apply steps.</summary>
[Collection("GRepBlockDecode")]
public class GRepBlockDecodeTests
{
    /// <summary>A hang guard: the longest a decode waits for another one, so that a regression fails instead of hanging.</summary>
    private static readonly TimeSpan DecodeWait = TimeSpan.FromSeconds(20);

    private static GRepData?[] SyntheticBlocks(int count) =>
        Enumerable.Range(0, count).Select(i => i % 3 == 0 ? null : new GRepData()).ToArray();

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void BrowserGeometryAppliesWorkerResultsInOrderAndReplaysOnlyMissingResults(bool duplicate, bool buffered)
    {
        var jobs = new BlockParser.PendingGRep[]
        {
            new(new byte[16], 10, 0, 0, false),
            new(new byte[16], 11, 0, 0, false),
            new(new byte[16], 12, 0, 0, false),
        };
        using var encoded = new MemoryStream();
        using var geometryWriter = new BinaryWriter(encoded);
        Assert.True(new BrowserGRepWire(writer: geometryWriter).TryWrite(new GRepData { GStyleElemId = 99 }));
        int size = checked((int)encoded.Length) + 1;
        using var reply = new MemoryStream();
        using var replyWriter = new BinaryWriter(reply);
        replyWriter.Write(16 + size);
        replyWriter.Write(2);
        replyWriter.Write(size);
        replyWriter.Write(false);
        replyWriter.Write(encoded.ToArray());
        replyWriter.Write(duplicate ? 2 : 0);
        replyWriter.Write(0);
        for (int i = 0; i < 3; i++) replyWriter.Write(0);

        var replays = new List<uint>();
        var applied = new List<(int Index, int? Style)>();
        byte[] Dispatch(byte[] packet)
        {
            Assert.Equal(72, packet.Length);
            return reply.ToArray();
        }

        using var queue = buffered ? new BufferedGeometryQueue(Dispatch) : null;
        BrowserPendingGeometry.Decode(jobs, buffered ? null : Dispatch, _ => false, job =>
        {
            replays.Add(job.Eid);
            return new GRepData { GStyleElemId = (int)job.Eid };
        }, (index, geometry, _) => applied.Add((index, geometry?.GStyleElemId)), queue);

        if (duplicate)
        {
            Assert.Equal(new uint[] { 10, 11, 12 }, replays);
            Assert.Equal(new (int, int?)[] { (0, 10), (1, 11), (2, 12) }, applied);
        }
        else
        {
            Assert.Equal(new uint[] { 11 }, replays);
            Assert.Equal(new (int, int?)[] { (0, null), (1, 11), (2, 99) }, applied);
        }
    }

    [Fact]
    public void BrowserGeometryRestoresTheDeferredQuantityViewOfAWorkerResult()
    {
        BlockParser.PendingGRep[] jobs = [new(new byte[16], 10, 0, 0, false), new(new byte[16], 11, 0, 0, false)];
        using var reply = new MemoryStream();
        using var replyWriter = new BinaryWriter(reply);
        var geometry = new List<byte[]>();
        foreach (var deferred in new[] { true, false })
        {
            using var encoded = new MemoryStream();
            using var encodedWriter = new BinaryWriter(encoded);
            Assert.True(new BrowserGRepWire(writer: encodedWriter).TryWrite(new GRepData { GStyleElemId = 99 }));
            encodedWriter.Flush();
            geometry.Add([(byte)(deferred ? 1 : 0), .. encoded.ToArray()]);
        }
        replyWriter.Write(16 + geometry.Sum(item => item.Length));
        for (int index = 0; index < geometry.Count; index++)
        {
            replyWriter.Write(index);
            replyWriter.Write(geometry[index].Length);
            replyWriter.Write(geometry[index]);
        }
        for (int i = 0; i < 3; i++) replyWriter.Write(0);
        var applied = new List<bool?>();

        BrowserPendingGeometry.Decode(jobs, _ => reply.ToArray(), _ => false,
            _ => throw new InvalidOperationException("The worker results must not be replayed."),
            (_, data, _) => applied.Add(data!.CoarseQuantityAvailability));

        Assert.Equal(new bool?[] { null, false }, applied);
    }
    private sealed class BufferedGeometryQueue(Func<byte[], byte[]> dispatch) : BrowserSourceGeometry.IQueue
    {
        private readonly byte[] buffer = new byte[512];
        private int length;

        public int Capacity => 1;

        public int Submit(Span<byte> packet)
        {
            byte[] reply = dispatch(packet.ToArray());
            reply.CopyTo(buffer, 5);
            length = reply.Length;
            return 0;
        }

        public ReadOnlyMemory<byte> CollectBuffered(int ticket) => buffer.AsMemory(5, length);
        public byte[] Collect(int ticket) => throw new InvalidOperationException("Expected a buffered geometry reply.");
        public void Dispose() { }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void SceneWorkerOnlyLendsBodiesWithSharedVerticesAndIndependentPlacements(bool shared, bool detail, bool familyCut)
    {
        var geometry = new GRepData
        {
            GStyleElemId = 99,
            Coarse = detail ? new GRepData() : null,
            Faces = [new GRepFace { SourceFace = 3 }, new GRepFace { SourceFace = 3 }],
        };
        var job = new BlockParser.PendingGRep(new byte[16], 7, 0, 0, familyCut);
        byte[]? packet = null;
        bool called = false;
        BrowserPendingGeometry.Decode([job], request =>
        {
            var frame = BrowserPendingGeometry.EncodeWorkerBatch(request, (_, _, writer, wire) =>
            {
                writer.Write(shared ? (byte)3 : (byte)1);
                return wire.TryWrite(geometry);
            });
            packet = new byte[16 + frame.Length];
            BinaryPrimitives.WriteInt32LittleEndian(packet, frame.Length);
            frame.CopyTo(packet, 4);
            return packet;
        }, _ => false, _ => throw new InvalidOperationException("Unexpected local replay."),
        (_, decoded, body) =>
        {
            called = true;
            Assert.NotNull(decoded);
            Assert.Null(decoded.CoarseQuantityAvailability);
            Assert.Equal(shared && !detail && !familyCut, !body.Bytes.IsEmpty);
            if (body.Bytes.IsEmpty) return;

            using var scratch = new MemoryStream();
            var backing = new PartitionChunks.Backing(scratch);
            var state = new ParsingState
            {
                Chunks = new PartitionChunks(backing), CollectPrintGraphics = false,
                GrepBlocks = new GRepBlockStore(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true)),
            };
            var block = new PartitionChunks.Block(job.Chunk, 0, 16, backing);
            Assert.True(RvtFileReader.StoreFirstDecodableGRep(state, 7, decoded, block, encoded: body));
            BlockParser.ApplyPendingGRep(state, job with { Eid = 8 }, decoded, encoded: body);
            Array.Clear(packet!);
            Assert.Equal(0, body.Bytes.Span[0]);
            foreach (uint id in new uint[] { 7, 8 })
            {
                var restored = state.GrepBlocks[id];
                Assert.Equal(99, restored.GStyleElemId);
                Assert.Equal(2, restored.Faces.Count);
                Assert.Null(restored.CoarseQuantityAvailability);
            }
        }, sceneMeshFactsOnly: true);
        Assert.True(called);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void PendingSceneHeaderPreservesRankAndProjectReferences(bool defer, bool detail, bool familyCut)
    {
        var original = new GRepData
        {
            GStyleElemId = 99, SymbolElemId = 13, Instances = [new() { SymbolElemId = 13 }],
            BoundingBox = [1, 2, 3, 4, 5, 6], Medium = detail ? new GRepData() : null,
            Faces =
            [
                new() { XVector = [1, -1, 0], Vertices = [[1, 2, 3]], RenderStyleId = 22, GeometryStyle = 33 },
                new() { RenderStyleId = 22, GeometryStyle = 33 },
                new() { RenderStyleId = 11, GeometryStyle = 44 },
                new() { RenderStyleId = -1, GeometryStyle = 0 },
            ],
        };
        original.SetCoarseQuantityFactory(() => null);
        var job = new BlockParser.PendingGRep(new byte[16], 7, 0, 0, familyCut);
        bool deferred = defer && !detail && !familyCut;
        bool prepared = false;
        byte[]? reply = null;
        BrowserPendingGeometry.Decode([job], packet =>
        {
            var frame = BrowserPendingGeometry.EncodeWorkerBatch(packet,
                (_, _, writer, wire) => BrowserPendingGeometry.WriteWorkerGeometry(writer, wire, original));
            reply = new byte[16 + frame.Length];
            BinaryPrimitives.WriteInt32LittleEndian(reply, frame.Length);
            frame.CopyTo(reply, 4);
            return reply;
        }, _ => false, _ => throw new InvalidOperationException("Unexpected local replay."),
        (_, decoded, body) =>
        {
            Assert.NotNull(decoded);
            Assert.Equal(deferred, body.DeferredRank.HasValue);
            Assert.Null(decoded.CoarseQuantityAvailability);
            if (!deferred)
            {
                Assert.Equal(original.Faces.Count, decoded.Faces.Count);
                Assert.Equal(detail || familyCut, body.Bytes.IsEmpty);
                return;
            }

            Assert.Empty(decoded.Faces);
            Assert.Equal(original.BoundingBox, decoded.BoundingBox);
            using var scratch = new MemoryStream();
            var backing = new PartitionChunks.Backing(scratch);
            var state = new ParsingState
            {
                Chunks = new PartitionChunks(backing), CollectPrintGraphics = false,
                GrepBlocks = new GRepBlockStore(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true))
                    { RecordProjectReferences = true },
            };
            var block = new PartitionChunks.Block(job.Chunk, 0, 16, backing);
            Assert.True(RvtFileReader.StoreFirstDecodableGRep(state, 7, decoded, block, encoded: body));
            BlockParser.ApplyPendingGRep(state, job with { Eid = 8 }, decoded, encoded: body);
            Array.Clear(reply!);
            foreach (uint id in new uint[] { 7, 8 })
            {
                Assert.True(state.GrepBlocks.TryGetRank(id, out var rank));
                Assert.Equal(GRepBlockStore.Rank.From(original), rank);
                List<long> elements = [];
                List<uint> styles = [];
                state.GrepBlocks.VisitProjectReferences(id, elements.Add, styles.Add);
                Assert.Equal(new long[] { 13, 13, 22, 11 }, elements);
                Assert.Equal(new uint[] { 33, 44 }, styles);
                var restored = state.GrepBlocks[id];
                Assert.Equal(99, restored.GStyleElemId);
                Assert.Equal(original.Faces.Count, restored.Faces.Count);
                Assert.Null(restored.CoarseQuantityAvailability);
            }
        }, prepareWorkerGeometry: (_, _, _) => prepared = true, sceneMeshFactsOnly: true, canDefer: _ => defer);
        Assert.Equal(!deferred, prepared);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void FirstDecodableRecoveryReusesValidatedDetailBodies(bool familyCut, bool truncated)
    {
        var detail = new GRepData
        {
            SymbolElemId = 17, Instances = [new() { SymbolElemId = 17 }],
            Faces = [new() { RenderStyleId = 22, GeometryStyle = 33 }],
        };
        var original = new GRepData
        {
            Instances = detail.Instances, Faces = [new() { RenderStyleId = 11 }],
            Coarse = detail, Medium = detail with { },
        };
        original.SetCoarseQuantityFactory(() => null);
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var state = new ParsingState
        {
            Chunks = new PartitionChunks(backing), ShareEqualVertices = true,
            GrepBlocks = new GRepBlockStore(new GeometryReplayArchive(backing, sceneMeshFactsOnly: true))
                { RecordProjectReferences = true },
        };
        var block = new PartitionChunks.Block(new byte[16], 0, 16, backing);
        var job = new BlockParser.PendingGRep([], 7, 0, 0, familyCut) { Stored = block };
        var local = new GRepData();
        bool applied = false;
        byte[]? reply = null;
        BrowserPendingGeometry.Decode([job], packet =>
        {
            var frame = BrowserPendingGeometry.EncodeWorkerBatch(packet,
                (_, _, writer, wire) => BrowserPendingGeometry.WriteWorkerGeometry(writer, wire, original));
            if (truncated)
            {
                // Keep the packet framing valid so the geometry reader sees the short body.
                frame = frame[..^1];
                BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), frame.Length - BrowserPendingGeometry.FrameHeaderSize);
            }
            reply = new byte[16 + frame.Length];
            BinaryPrimitives.WriteInt32LittleEndian(reply, frame.Length);
            frame.CopyTo(reply, 4);
            return reply;
        }, _ => false, _ => local, (_, geometry, body) =>
        {
            applied = true;
            Assert.NotNull(geometry);
            Assert.Equal(truncated, ReferenceEquals(local, geometry));
            Assert.Equal(familyCut || truncated, body.Bytes.IsEmpty);
            Assert.Null(body.DeferredRank);
            if (!body.Bytes.IsEmpty)
                Assert.True(RvtFileReader.StoreFirstDecodableGRep(state, job.Eid, geometry, block, encoded: body));
        }, prepareWorkerGeometry: (pending, geometry, shared) =>
            BlockParser.PrepareWorkerGeometry(state, pending, geometry, collected: false, shared),
            sceneMeshFactsOnly: true, canDefer: _ => true, firstDecodable: true);

        Assert.True(applied);
        Assert.NotNull(reply);
        if (familyCut || truncated) return;
        Array.Clear(reply);
        Assert.True(GRepBlockStore.Kept.TryGet(state.GrepBlocks, job.Eid, keepSourceBytes: false, out var kept));
        var held = GRepBlockStore.Kept.Hold([new(job.Eid, kept)]);
        scratch.SetLength(0);
        Assert.True(held.HasDetailAlternative(job.Eid, GRepBlockStore.DetailAlternatives.Coarse, []));
        Assert.True(held.HasDetailAlternative(job.Eid, GRepBlockStore.DetailAlternatives.Medium, []));
        List<long> elements = [];
        List<uint> styles = [];
        held.VisitProjectReferences(job.Eid, elements.Add, styles.Add);
        Assert.Contains(17L, elements);
        Assert.Contains(22L, elements);
        Assert.Equal(33u, Assert.Single(styles));
        var restored = held[job.Eid];
        Assert.Null(restored.CoarseQuantityAvailability);
        Assert.Equal(17, Assert.Single(restored.Instances).SymbolElemId);
        Assert.NotNull(restored.Coarse);
        Assert.Equal(22, Assert.Single(restored.Coarse.Faces).RenderStyleId);
        Assert.Same(restored.Coarse.Instances, restored.Medium!.Instances);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DamagedPendingSummaryOrBodyIsReplayedBeforeStorage(bool summary)
    {
        var job = new BlockParser.PendingGRep(new byte[16], 7, 0, 0, false);
        var local = new GRepData();
        bool applied = false;
        BrowserPendingGeometry.Decode([job], packet =>
        {
            var frame = BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, writer, wire) =>
                BrowserPendingGeometry.WriteWorkerGeometry(writer, wire, new GRepData { Faces = [new()] }));
            frame[summary ? BrowserPendingGeometry.FrameHeaderSize + 1 : frame.Length - sizeof(uint) - 1] ^= 1;
            var reply = new byte[16 + frame.Length];
            BinaryPrimitives.WriteInt32LittleEndian(reply, frame.Length);
            frame.CopyTo(reply, 4);
            return reply;
        }, _ => false, _ => local, (_, geometry, body) =>
        {
            Assert.Same(local, geometry);
            Assert.True(body.Bytes.IsEmpty);
            applied = true;
        }, sceneMeshFactsOnly: true, canDefer: _ => true);
        Assert.True(applied);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    [InlineData(true, 6)]
    [InlineData(true, 8)]
    public void UnexpectedWorkerFlagsReplayLocally(bool scene, byte flags)
    {
        var job = new BlockParser.PendingGRep(new byte[16], 7, 0, 0, false);
        var local = new GRepData();
        BrowserPendingGeometry.Decode([job], packet =>
        {
            var frame = BrowserPendingGeometry.EncodeWorkerBatch(packet, (_, _, writer, codec) =>
            {
                writer.Write(flags);
                return codec.TryWrite(new GRepData());
            });
            using var reply = new MemoryStream();
            using var output = new BinaryWriter(reply);
            output.Write(frame.Length);
            output.Write(frame);
            output.Write(new byte[12]);
            return reply.ToArray();
        }, _ => false, _ => local, (_, geometry, _) => Assert.Same(local, geometry),
            sceneMeshFactsOnly: scene);
    }

    [Fact]
    public void BrowserWorkerDecodesEachGeometryBlockAsAnIsolatedScratchRead()
    {
        static byte[] Frame(int index, ReadOnlySpan<byte> block)
        {
            var frame = new byte[BrowserPendingGeometry.FrameHeaderSize + block.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, index);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), block.Length - BrowserPendingGeometry.BlockHeaderSize);
            block.CopyTo(frame.AsSpan(BrowserPendingGeometry.FrameHeaderSize));
            return frame;
        }

        var block = ScaledInstanceComponentTests.SymbolBlock();
        var partial = Frame(0, block.AsSpan(0, block.Length / 2));
        var complete = Frame(1, block);
        var empty = Frame(2, new byte[BrowserPendingGeometry.BlockHeaderSize]);
        var first = BrowserPendingGeometry.DecodeWorkerBatch(partial);
        var second = BrowserPendingGeometry.DecodeWorkerBatch(complete);
        var third = BrowserPendingGeometry.DecodeWorkerBatch(empty);
        Assert.True(BinaryPrimitives.ReadInt32LittleEndian(second.AsSpan(4)) > 0);
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(third.AsSpan(4)));

        var combined = BrowserPendingGeometry.DecodeWorkerBatch([.. partial, .. complete, .. empty]);
        Assert.Equal(first.Concat(second).Concat(third).ToArray(), combined);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BrowserScenePacketCarriesTheModeOnEveryShardAndAcceptsFullReplies(bool scene, bool legacy)
    {
        var data = ScaledInstanceComponentTests.SymbolBlock();
        var jobs = new[] { 10u, 11u, 12u }.Select(id =>
            new BlockParser.PendingGRep(data, id, 0, (uint)(data.Length - BrowserPendingGeometry.BlockHeaderSize), false)).ToArray();
        int committed = 0;
        BrowserPendingGeometry.Decode(jobs, Dispatch, _ => false,
            _ => throw new InvalidOperationException("Unexpected local replay."),
            (index, geometry, _) =>
            {
                Assert.Equal(committed++, index);
                Assert.NotNull(geometry);
            }, prepareWorkerGeometry: (_, _, shared) => Assert.Equal(scene && !legacy, shared),
            sceneMeshFactsOnly: scene);
        Assert.Equal(jobs.Length, committed);

        byte[] Dispatch(byte[] packet)
        {
            using var reply = new MemoryStream();
            using var output = new BinaryWriter(reply);
            int length = data.Length + BrowserPendingGeometry.FrameHeaderSize;
            for (int i = 2; i >= 0; i--)
            {
                var shard = packet.AsSpan(i * length, length).ToArray();
                int index = BinaryPrimitives.ReadInt32LittleEndian(shard);
                Assert.Equal(scene ? i | int.MinValue : i, index);
                // An older decoder reads a plain index and echoes the incoming word.
                if (legacy) BinaryPrimitives.WriteInt32LittleEndian(shard, i);
                byte[] encoded = BrowserPendingGeometry.DecodeWorkerBatch(shard);
                if (legacy) BinaryPrimitives.WriteInt32LittleEndian(encoded, index);
                output.Write(encoded.Length);
                output.Write(encoded);
            }
            output.Write(0);
            return reply.ToArray();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlySceneFramesOmitAnalyticMeshDetails(bool scene)
    {
        var face = new Geometry.Meshing.BrFace
        {
            Marker = 5, SurfaceKind = Geometry.Meshing.SurfaceKind.Cylinder,
            Envelope = [0, 1, 0, Math.PI], Loops = [],
        };
        var geometry = new GRepData { MeshNodes = [new(7, 0, [face], 1)] };
        var frame = new byte[BrowserPendingGeometry.FrameHeaderSize + BrowserPendingGeometry.BlockHeaderSize];
        if (scene) BinaryPrimitives.WriteInt32LittleEndian(frame, int.MinValue);
        var reply = BrowserPendingGeometry.EncodeWorkerBatch(frame, (_, _, _, codec) => codec.TryWrite(geometry));
        int length = BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(sizeof(int)));
        var decoded = new BrowserGRepWire(reply).ReadRecord(BrowserPendingGeometry.FrameHeaderSize, length);
        var saved = Assert.Single(Assert.Single(decoded.MeshNodes!).Faces);
        Assert.Equal(face.Marker, saved.Marker);
        Assert.Equal(face.SurfaceKind, saved.SurfaceKind);
        if (scene) Assert.Null(saved.Envelope);
        else Assert.Equal(face.Envelope, saved.Envelope);
    }

    [Fact]
    public void MixedGeometryModesAndUnexpectedReplyFlagsAreRejected()
    {
        var mixed = new byte[48];
        BinaryPrimitives.WriteInt32LittleEndian(mixed.AsSpan(24), int.MinValue | 1);
        Assert.Throws<InvalidDataException>(() => BrowserPendingGeometry.DecodeWorkerBatch(mixed));
        var reply = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(reply, 8);
        Assert.Null(BrowserPendingGeometry.ReadReply(reply, 1, sceneMeshFactsOnly: true));
        BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(4), int.MinValue);
        Assert.Null(BrowserPendingGeometry.ReadReply(reply, 1));
        Assert.NotNull(BrowserPendingGeometry.ReadReply(reply, 1, sceneMeshFactsOnly: true));
    }

    [Fact]
    public void BrowserWorkerRejectsATruncatedGeometryPacket()
    {
        Assert.Throws<InvalidDataException>(() => BrowserPendingGeometry.DecodeWorkerBatch(new byte[23]));
    }

    [Fact]
    public void BrowserGeometryLeavesOversizedRecordsWithTheLocalDecoder()
    {
        var job = new BlockParser.PendingGRep([], 10, 0, uint.MaxValue, false);
        var decoded = new GRepData();
        var applied = new List<GRepData?>();

        BrowserPendingGeometry.Decode([job], _ => throw new InvalidOperationException("Unexpected worker dispatch."),
            _ => false, local =>
            {
                Assert.Equal(job, local);
                return decoded;
            }, (_, geometry, _) => applied.Add(geometry));

        Assert.Same(decoded, Assert.Single(applied));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BrowserGeometryPacketsCopyTheRequestedPrefixFromScratch(int storageKind)
    {
        const int payloadBytes = 20;
        const int prefixBytes = 7;
        const int blockBytes = BrowserPendingGeometry.BlockHeaderSize + payloadBytes;
        byte[] data = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        using var scratch = new MemoryStream();
        var backing = new PartitionChunks.Backing(scratch);
        var chunks = new PartitionChunks(backing);
        chunks.Add(data[..16]);
        chunks.Add(data[16..]);
        var stored = storageKind switch
        {
            0 => new PartitionChunks.Block(data, prefixBytes, blockBytes + 1, backing),
            1 => new PartitionChunks.Block(backing, backing.Add(data), prefixBytes, blockBytes + 1),
            _ => new PartitionChunks.Block(new PartitionChunks.WindowSource(chunks), prefixBytes, blockBytes + 1),
        };

        var job = new BlockParser.PendingGRep([], 21, 0, payloadBytes, false) { Stored = stored };
        byte[]? captured = null;
        BrowserPendingGeometry.Decode([job], packet =>
        {
            captured = packet;
            return [];
        }, _ => false, _ => null, (_, _, _) => { });

        Assert.NotNull(captured);
        Assert.Equal(BrowserPendingGeometry.FrameHeaderSize + blockBytes, captured.Length);
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(captured));
        Assert.Equal(payloadBytes, BinaryPrimitives.ReadInt32LittleEndian(captured.AsSpan(4)));
        Assert.Equal(data.AsSpan(prefixBytes, blockBytes).ToArray(), captured[BrowserPendingGeometry.FrameHeaderSize..]);
    }

    [Fact]
    public void ScratchRejectionMatchesOnlyExactSingleChunkRangesAcrossWindows()
    {
        using var stream = new MemoryStream();
        var backing = new PartitionChunks.Backing(stream);
        var chunks = new PartitionChunks(backing);
        chunks.Add(new byte[8]);
        chunks.Add(Array.Empty<byte>());
        chunks.Add(Array.Empty<byte>());
        chunks.Add(new byte[32]);
        chunks.Add(new byte[32]);
        var window = new PartitionChunks.WindowSource(chunks);
        var rejected = new BlockParser.RejectedStoredGReps();
        rejected.Add(chunks.StoredBlock(3, 0, 24)!.Value, 8);
        Assert.True(rejected.Contains(new(window, 8, 24), 8));
        Assert.False(rejected.Contains(new(window, 9, 24), 8));
        Assert.False(rejected.Contains(new(window, 8, 24), 7));
        Assert.False(rejected.Contains(new(window, 8, 23), 7));
        Assert.False(rejected.Contains(new(window, 8, 25), 8));
        Assert.False(rejected.Contains(new(window, 40, 24), 8));
        Assert.False(rejected.Contains(new(new byte[24], 0, 24, null), 8));
        var crossing = new PartitionChunks.Block(window, 32, 24);
        rejected.Add(crossing, 8);
        Assert.False(rejected.Contains(crossing, 8));

        var replacement = backing.Overwrite(chunks.Reference(3).Offset, new byte[32], 32);
        Assert.False(rejected.Contains(new(backing, replacement, 0, 24), 8));
    }

    [Fact]
    public void BrowserGeometryCollectsQueuedPacketsInOrderAndRechecksResolvedOwners()
    {
        const uint size = 600_000;
        var bytes = new byte[size + BrowserPendingGeometry.BlockHeaderSize];
        BlockParser.PendingGRep[] jobs =
        [
            new(bytes, 10, 0, size, false),
            new(bytes, 10, 0, size, false),
            new(bytes, 11, 0, size, false),
        ];
        var events = new List<string>();
        var queue = new PendingGeometryQueue(events);
        var resolved = new HashSet<uint>();
        BrowserPendingGeometry.Decode(jobs, null, job => resolved.Contains(job.Eid), job =>
        {
            events.Add($"local {job.Eid}");
            return new GRepData();
        }, (index, geometry, _) =>
        {
            events.Add($"apply {index}");
            if (geometry != null) resolved.Add(jobs[index].Eid);
        }, queue);

        Assert.Equal(["submit 0", "submit 1", "collect 0", "local 10", "apply 0",
            "submit 2", "collect 1", "apply 1", "collect 2", "local 11", "apply 2"], events);
        Assert.Equal(new uint[] { 10, 11 }, resolved.OrderBy(id => id));
    }

    [Fact]
    public void SceneSlotAlwaysReservesSpaceToDeclineRemainingFrames()
    {
        int header = BrowserPendingGeometry.FrameHeaderSize;
        var packet = new byte[2 * (header + BrowserPendingGeometry.BlockHeaderSize)];
        BinaryPrimitives.WriteInt32LittleEndian(packet, int.MinValue);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(packet.Length / 2), int.MinValue | 1);
        byte[] reply = BrowserPendingGeometry.EncodeWorkerBatch(packet, (start, _, writer, _) =>
        {
            if (start == header)
                writer.Write(new byte[BrowserPendingGeometry.SingleResultBytes - header]);
            else writer.Write((byte)1);
            return true;
        }, boundOutput: true);
        Assert.Equal(BrowserPendingGeometry.SingleResultBytes + header, reply.Length);
        Assert.Equal(BrowserPendingGeometry.SingleResultBytes - header, BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(4)));
        Assert.Equal(int.MinValue | 1, BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(reply.Length - header)));
        Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(reply.Length - sizeof(int))));
    }

    [Fact]
    public void SceneBlocksCanShareTheReplySlotAfterASkippedJob()
    {
        const int size = BrowserPendingGeometry.MaxPacketBytes;
        var jobs = new BlockParser.PendingGRep[]
        {
            new([], 1, 0, 0, false),
            new(new byte[16], 2, 0, 0, false),
            new(new byte[16], 3, 0, 0, false),
        };
        var applied = new List<int>();
        using var queue = new LargeSceneQueue();
        BrowserPendingGeometry.Decode(jobs, null, job => job.Eid == 1,
            _ => throw new InvalidOperationException("Unexpected local replay."),
            (index, geometry, _) =>
            {
                applied.Add(index);
                if (index == 0) Assert.Null(geometry);
                else Assert.Equal(index == 1 ? size : 1, geometry!.BoundingBox!.Length);
            }, queue, sceneMeshFactsOnly: true);
        Assert.Equal([0, 1, 2], applied);
    }

    private sealed class LargeSceneQueue : BrowserSourceGeometry.IQueue
    {
        public int Capacity => 1;
        private byte[]? reply;
        public int Submit(Span<byte> packet)
        {
            var frame = BrowserPendingGeometry.EncodeWorkerBatch(packet.ToArray(), (start, _, writer, codec) =>
            {
                writer.Write((byte)2);
                int count = start == BrowserPendingGeometry.FrameHeaderSize ? BrowserPendingGeometry.MaxPacketBytes : 1;
                return codec.TryWrite(new GRepData { BoundingBox = new double[count] });
            }, boundOutput: true);
            reply = new byte[16 + frame.Length];
            BinaryPrimitives.WriteInt32LittleEndian(reply, frame.Length);
            frame.CopyTo(reply, 4);
            return 0;
        }
        public byte[] Collect(int ticket) => reply!;
        public void Dispose() { }
    }

    [Fact]
    public void BrowserGeometrySendsARecordAbovePacketSizeAloneToTheQueueUpToTheSingleLimit()
    {
        const uint small = 300_000, large = 2_000_000, tooLarge = BrowserPendingGeometry.MaxSinglePacketBytes;
        BlockParser.PendingGRep Job(uint eid, uint size) => new(new byte[size + BrowserPendingGeometry.BlockHeaderSize], eid, 0, size, false);
        BlockParser.PendingGRep[] jobs = [Job(10, small), Job(11, large), Job(12, small), Job(13, tooLarge)];
        var events = new List<string>();
        var queue = new PendingGeometryQueue(events);

        BrowserPendingGeometry.Decode(jobs, null, _ => false, job =>
        {
            events.Add($"local {job.Eid}");
            return null;
        }, (_, _, _) => { }, queue);

        Assert.Equal(["submit 0", "submit 1", "collect 0", "local 10", "submit 2", "collect 1", "local 11",
            "collect 2", "local 12", "local 13"], events);
        Assert.Equal(new[] { small, large, small }.Select(size => (int)size + BrowserPendingGeometry.BlockHeaderSize + BrowserPendingGeometry.FrameHeaderSize),
            queue.PacketLengths);
    }
    private sealed class PendingGeometryQueue(List<string> events) : BrowserSourceGeometry.IQueue
    {
        private int nextTicket;
        public int Capacity => 2;
        public List<int> PacketLengths { get; } = [];
        public int Submit(Span<byte> packet)
        {
            int ticket = nextTicket++;
            events.Add($"submit {ticket}");
            PacketLengths.Add(packet.Length);
            return ticket;
        }

        public byte[] Collect(int ticket)
        {
            events.Add($"collect {ticket}");
            return [];
        }

        public void Dispose() { }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(300)]
    public void DecodeGRepBlocks_AppliesEachBlockOnceOnTheCallingThreadInIndexOrder(int count)
    {
        var blocks = SyntheticBlocks(count);
        var applied = new List<int>();
        int caller = Environment.CurrentManagedThreadId;
        // Block 0 is held until every other block is decoded, so it completes last: a result applied when its decode
        // completes instead of in index order is caught without relying on timing. One processor cannot decode two
        // blocks at once, so the hold is skipped there.
        bool holdFirst = count > 1 && Environment.ProcessorCount > 1;
        using var othersDecoded = new CountdownEvent(Math.Max(count - 1, 0));

        BlockParser.DecodeGRepBlocksInOrder(count,
            index =>
            {
                if (index != 0) { othersDecoded.Signal(); return blocks[index]; }
                if (holdFirst)
                {
                    Assert.True(othersDecoded.Wait(DecodeWait), "The other blocks were not decoded while block 0 was held.");
                    // Lets a regression that applies on completion apply the last decoded block before block 0 is released.
                    Thread.Sleep(50);
                }
                return blocks[index];
            },
            (index, geometry) =>
            {
                Assert.Equal(caller, Environment.CurrentManagedThreadId);
                Assert.Same(blocks[index], geometry);
                applied.Add(index);
            });

        Assert.Equal(Enumerable.Range(0, count), applied);
    }

    [Fact]
    public void GeometryDecodesAllocateWideReferencesInBlockOrder()
    {
        const int count = 16;
        const long first = 0x1_0000_0001L;
        var ids = new ElementIdMap([]);
        var schema = new SchemaDocument();
        using var scope = TfBlockDeserializer.UseFile(new FileLayout(schema, schema, 8), ids);
        using var laterBlockDecoded = new ManualResetEventSlim();

        BlockParser.DecodeGRepBlocksInOrder(count, index =>
        {
            if (index == 0 && Environment.ProcessorCount > 1) laterBlockDecoded.Wait(TimeSpan.FromMilliseconds(500));
            TfBlockDeserializer.ReadIdAt(BitConverter.GetBytes(first + index), 0);
            if (index != 0) laterBlockDecoded.Set();
            return null;
        }, (_, _) => { });

        Assert.Equal(Enumerable.Range(0, count).Select(index => first + index),
            Enumerable.Range(0, count).Select(index => ids.SourceId(int.MaxValue - index)));
    }

    [SkippableFact]
    public void DecodeGRepBlocks_DecodesBlocksInParallelOutsideABrowser()
    {
        if (Environment.ProcessorCount < 2) throw new SkipException("Decoding two blocks at once needs two processors.");
        // The first two decodes wait for each other, so they pass only when two blocks are decoded at the same time.
        using var meeting = new Barrier(2);
        int arrived = 0;

        BlockParser.DecodeGRepBlocksInOrder(16,
            index =>
            {
                if (Interlocked.Increment(ref arrived) <= 2)
                    Assert.True(meeting.SignalAndWait(DecodeWait), "No second block was decoded at the same time.");
                return null;
            },
            (index, geometry) => { });
    }

    [Fact]
    public void DecodeGRepBlocks_InABrowserDecodesAndAppliesOneBlockAtATime()
    {
        const int count = 300;
        var blocks = SyntheticBlocks(count);
        var applied = new List<int>();
        int caller = Environment.CurrentManagedThreadId;
        int retained = 0;
        var updates = new List<int>();

        BlockParser.DecodeGRepBlocksInOrder(count,
            index =>
            {
                Assert.Equal(caller, Environment.CurrentManagedThreadId);
                Assert.Equal(0, retained);
                retained++;
                return blocks[index];
            },
            (index, geometry) =>
            {
                Assert.Same(blocks[index], geometry);
                retained--;
                applied.Add(index);
            },
            sequential: true,
            progress: (completed, total) =>
            {
                Assert.Equal(caller, Environment.CurrentManagedThreadId);
                Assert.Equal(count, total);
                Assert.Equal(applied.Count, completed);
                updates.Add(completed);
            });

        Assert.Equal(0, retained);
        Assert.Equal(Enumerable.Range(0, count), applied);
        Assert.Equal(0, updates[0]);
        Assert.Equal(count, updates[^1]);
        Assert.Equal(updates.Distinct().Order(), updates);
    }

    [Fact]
    public void DecodeGRepBlocks_AFailedDecodeOutsideABrowserAppliesNothingAndStaysAMalformedInputFailure()
    {
        var applied = new List<int>();

        var failure = Assert.ThrowsAny<AggregateException>(() => BlockParser.DecodeGRepBlocksInOrder(50,
            index => index == 5 ? throw new InvalidDataException("bad block") : new GRepData(),
            (index, geometry) => applied.Add(index)));

        Assert.IsType<InvalidDataException>(Assert.Single(failure.InnerExceptions));
        Assert.True(MalformedInput.Is(failure));
        Assert.Empty(applied);
    }

    [Fact]
    public void DecodeGRepBlocks_AFailedDecodeInABrowserPassesThroughAfterTheEarlierBlocksWereApplied()
    {
        var applied = new List<int>();

        var failure = Assert.Throws<InvalidDataException>(() => BlockParser.DecodeGRepBlocksInOrder(50,
            index => index == 5 ? throw new InvalidDataException("bad block") : new GRepData(),
            (index, geometry) => applied.Add(index),
            sequential: true));

        Assert.True(MalformedInput.Is(failure));
        Assert.Equal(Enumerable.Range(0, 5), applied);
    }

    private static GRepData AuthoredFamilyCutter() => new()
    {
        IsFamilyComplexCut = true,
        Faces = [new GRepFace()],
        Solids = [new GRepSolid { IsClosed = true, FaceIndices = [0] }],
    };

    [Fact]
    public void ApplyPendingGReps_ReportsStartAndCompletionOfItsPass()
    {
        var state = new ParsingState();
        var updates = new List<(int Completed, int Total)>();
        var pending = new List<BlockParser.PendingGRep>
        {
            new(new byte[16], 7, 0, 0, IsFamilyCut: false),
            new(new byte[16], 8, 0, 0, IsFamilyCut: false),
        };

        BlockParser.ApplyPendingGReps(state, pending, progress: (completed, total) => updates.Add((completed, total)));

        Assert.Equal((0, 2), updates[0]);
        Assert.Equal((2, 2), updates[^1]);
        Assert.All(updates, update => Assert.Equal(2, update.Total));
        Assert.Empty(state.GrepBlocks);
    }

    [Fact]
    public void ApplyPendingGRep_KeepsTheGraphicsOfABlockThatHasNoGeometry()
    {
        var state = new ParsingState();
        var job = new BlockParser.PendingGRep(new byte[16], 9, 0, 0, IsFamilyCut: false);
        var fixtures = new PlanFixtureGraphics([], []);
        var details = new DetailGraphics([], null);

        BlockParser.ApplyPendingGRep(state, job, null, fixtures, details);

        Assert.Same(fixtures, state.PlanFixtureGraphicsBySymbol[9]);
        Assert.Same(details, state.DetailGraphicsByElement[9]);
        Assert.Empty(state.GrepBlocks);
    }

    [Fact]
    public void ApplyPendingGRep_KeepsTheFirstAuthoredFamilyCutterOfAnElement()
    {
        var state = new ParsingState();
        var job = new BlockParser.PendingGRep([], 7, 0, 0, IsFamilyCut: true);
        var first = AuthoredFamilyCutter();

        BlockParser.ApplyPendingGRep(state, job, null);
        BlockParser.ApplyPendingGRep(state, job, new GRepData());
        Assert.Empty(state.FamilyCutGreps);

        BlockParser.ApplyPendingGRep(state, job, first);
        BlockParser.ApplyPendingGRep(state, job, AuthoredFamilyCutter());

        Assert.Same(first, state.FamilyCutGreps[7]);
        Assert.Empty(state.GrepBlocks);
    }

    [Fact]
    public void ApplyPendingGRep_MergesABlockIntoTheGeometryOfItsElementInArrivalOrder()
    {
        var state = new ParsingState();
        var job = new BlockParser.PendingGRep([], 9, 0, 0, IsFamilyCut: false);
        var empty = new GRepData();
        var withFace = new GRepData { Faces = [new GRepFace()] };

        BlockParser.ApplyPendingGRep(state, job, null);
        Assert.Empty(state.GrepBlocks);

        BlockParser.ApplyPendingGRep(state, job, empty);
        Assert.Same(empty, state.GrepBlocks[9]);

        // A block with faces replaces one without; a later block without faces does not replace it.
        BlockParser.ApplyPendingGRep(state, job, withFace);
        BlockParser.ApplyPendingGRep(state, job, new GRepData());
        Assert.Same(withFace, state.GrepBlocks[9]);
        Assert.Empty(state.FamilyCutGreps);
    }

    [Fact]
    public void SequentialRecoverySkipsAlreadyResolvedOwnersAndTriesAfterAFailure()
    {
        var parsing = new ParsingState();
        parsing.GrepBlocks[9] = new GRepData();
        RvtFileReader.RecoveryJob[] jobs = [new(default, 1, 9), new(default, 2, 3),
            new(default, 3, 4), new(default, 4, 3), new(default, 5, 3), new(default, 6, 4)];
        var decoded = new List<uint>();
        var updates = new List<(int Completed, int Total)>();
        var winner = new GRepData();

        var counts = RvtFileReader.ApplyFirstDecodableGRepsInOrder(parsing, jobs, job =>
        {
            decoded.Add(job.Size);
            return job.Size == 2 ? null : job.Size == 4 ? winner : new GRepData();
        }, progress: (done, total) => updates.Add((done, total)));

        Assert.Equal((2, 3), counts);
        Assert.Equal(new uint[] { 2, 3, 4 }, decoded);
        Assert.Same(winner, parsing.GrepBlocks[3]);
        Assert.Equal((6, 6), updates[^1]);
    }

    [Fact]
    public void StoreFirstDecodableGRep_StoresTheFirstDecodableBlockOfAnElement()
    {
        var state = new ParsingState();
        var first = new GRepData();

        Assert.False(RvtFileReader.StoreFirstDecodableGRep(state, 3, null));
        Assert.Empty(state.GrepBlocks);

        Assert.True(RvtFileReader.StoreFirstDecodableGRep(state, 3, first));
        Assert.False(RvtFileReader.StoreFirstDecodableGRep(state, 3, new GRepData()));
        Assert.Same(first, state.GrepBlocks[3]);

        Assert.True(RvtFileReader.StoreFirstDecodableGRep(state, 4, new GRepData()));
        Assert.Equal(2, state.GrepBlocks.Count);
    }
}
