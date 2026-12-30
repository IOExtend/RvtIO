using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class TfStreamWalkerStreamingTests
{
    [Fact]
    public void TargetedScanKeepsClassPriorityAndStreamOrderAcrossChunks()
    {
        byte[] Chunk(params (uint Id, ushort Class, uint Size)[] specs)
        {
            var bytes = new byte[48 * specs.Length];
            for (int index = 0; index < specs.Length; index++)
            {
                var (id, cls, size) = specs[index];
                int start = index * 48;
                BitConverter.GetBytes(id).CopyTo(bytes, start);
                BitConverter.GetBytes(size).CopyTo(bytes, start + 8);
                BitConverter.GetBytes(cls).CopyTo(bytes, start + 12);
            }
            return bytes;
        }
        byte[] bytes = Chunk((10, 0x0346, 20), (11, 0x07D6, 20), (12, 0x07D7, 20),
            (13, 0x07D7, 20), (14, 0x07D7, 20), (15, 0x07D7, 19), (16, 0x0346, 100));
        var visited = new List<(uint, ushort)>();

        TfStreamWalker.ScanBlocks([bytes[..108], [], bytes[108..]], [10, 11, 12, 13, 15, 16],
            (_, _, _, cls, id) => visited.Add((id, cls)));

        Assert.Equal([(12u, (ushort)0x07D7), (13u, (ushort)0x07D7),
            (11u, (ushort)0x07D6), (10u, (ushort)0x0346)], visited);
    }

    [Fact]
    public void DeferredBlocksReuseContainingChunksAndCopyOnlyBytesAcrossBoundaries()
    {
        byte[] bytes = Blocks([101, 102]);
        int boundary = 1_000_000;
        byte[] first = bytes[..boundary], second = bytes[boundary..];
        var sources = new TfStreamWalker.SegmentSources();
        var retained = new List<(byte[] Data, int Start)>();

        TfStreamWalker.Walk([first, [], second], [], (segment, start, size, _, _) =>
            retained.Add(sources.Retain(segment, start, (int)size + 16)), sources: sources);

        Assert.Equal(2, retained.Count);
        Assert.Same(first, retained[0].Data);
        Assert.Equal(0, retained[0].Start);
        Assert.NotSame(first, retained[1].Data);
        Assert.NotSame(second, retained[1].Data);
        Assert.Equal(0, retained[1].Start);
        Assert.Equal(bytes[800_016..], retained[1].Data);

        sources.SetSegment([second], 0, 1, boundary);
        var carried = sources.Retain(bytes, boundary - 3, 6);
        Assert.Equal(bytes[(boundary - 3)..(boundary + 3)], carried.Data);
    }

    [Theory]
    [InlineData(3_700_000, 516_019)]
    [InlineData(12_000_000, 700_001)]
    public void BoundedWalkMatchesStitchedWalkAndRetainsDeferredBlocks(int segmentSize, int windowSize)
    {
        byte[] blocks = Blocks([0, 102, 103, 104, 102, 106, 107]);
        const int leading = 516_013, stride = 629_013;
        byte[] stream = new byte[leading + blocks.Length + 950_000];
        blocks.CopyTo(stream, leading);
        int record = leading + blocks.Length;
        BitConverter.GetBytes(123u).CopyTo(stream, record);
        BitConverter.GetBytes((ushort)0x053C).CopyTo(stream, record + 8);
        // A following record anchors the first record after a logical boundary.
        BitConverter.GetBytes(124u).CopyTo(stream, record + 12);
        BitConverter.GetBytes((ushort)0x053C).CopyTo(stream, record + 20);
        byte[][] chunks = [[], ..Enumerable.Range(0, (stream.Length + stride - 1) / stride)
            .Select(i => stream[(i * stride)..Math.Min((i + 1) * stride, stream.Length)]), []];

        var expected = new List<(uint Owner, byte[] Bytes)>();
        var actual = new List<(uint Owner, byte[] Data, int Start, int Length)>();
        var sources = new TfStreamWalker.SegmentSources();
        TfStreamWalker.Walk(chunks, [123, 124], (data, start, size, _, id) =>
            expected.Add((id, data.AsSpan(start, (int)size + 16).ToArray())),
            (data, start, id) => expected.Add((id, data.AsSpan(start, 12).ToArray())), segTarget: segmentSize);
        TfStreamWalker.WalkBounded(chunks, [123, 124], (data, start, size, _, id) =>
        {
            Assert.InRange(data.Length, 1, windowSize + 2_200_000);
            int length = (int)size + 16;
            var retained = sources.Retain(data, start, length);
            actual.Add((id, retained.Data, retained.Start, length));
        }, (data, start, id) =>
        {
            var retained = sources.Retain(data, start, 12);
            actual.Add((id, retained.Data, retained.Start, 12));
        }, sources, segmentSize, windowSize);

        Assert.Contains(expected, item => item.Owner == 123);
        Assert.Equal(expected.Select(item => item.Owner), actual.Select(item => item.Owner));
        for (int i = 0; i < expected.Count; i++)
            Assert.Equal(expected[i].Bytes, actual[i].Data.AsSpan(actual[i].Start, actual[i].Length).ToArray());
    }

    [Theory]
    [InlineData(12_000_000)]
    [InlineData(9_500_000)]
    public void TargetedSlicesMatchStitchedScanAcrossPhysicalAndLogicalBoundaries(int segmentTarget)
    {
        const int chunkSize = 4_000_000, size = 32;
        byte[] bytes = new byte[chunkSize * 4];
        Write(28, 101, 0x0346);
        Write(chunkSize - 13, 102, 0x07D7); // the two marker bytes straddle a chunk
        Write(chunkSize + 45, 103, 0x07D6);
        Write(2 * chunkSize - 22, 104, 0x0346); // the header fits and the payload straddles
        Write(2 * chunkSize + 54, 102, 0x07D7);
        Write(3 * chunkSize - 7, 105, 0x07D7); // the size field straddles a chunk
        Write(3 * chunkSize + 57, 106, 0x0346);
        Write(bytes.Length - 17, 107, 0x07D7); // truncated at the end
        byte[][] chunks = [[], bytes[..chunkSize], [], bytes[chunkSize..(2 * chunkSize)],
            bytes[(2 * chunkSize)..(3 * chunkSize)], [], bytes[(3 * chunkSize)..], []];
        HashSet<uint> ids = [101, 102, 103, 104, 105, 106, 107];
        var expected = new List<(uint, ushort, string)>();
        var actual = new List<(uint, ushort, string)>();

        TfStreamWalker.ScanBlocks(chunks, ids, (data, start, count, cls, id) =>
            expected.Add((id, cls, Convert.ToHexString(data.AsSpan(start, (int)count + 16)))), segmentTarget: segmentTarget);
        TfStreamWalker.ScanBlockSlices(chunks, ids, (data, start, count, cls, id) =>
        {
            if (id == 101) Assert.Same(chunks[1], data);
            if (id is 104 or 105) Assert.Equal(size + 16, data.Length);
            actual.Add((id, cls, Convert.ToHexString(data.AsSpan(start, (int)count + 16))));
        }, segmentTarget);

        Assert.Equal(7, expected.Count);
        Assert.Equal(expected, actual);

        void Write(int offset, uint id, ushort cls)
        {
            BitConverter.GetBytes(id).CopyTo(bytes, offset);
            BitConverter.GetBytes((uint)size).CopyTo(bytes, offset + 8);
            BitConverter.GetBytes(cls).CopyTo(bytes, offset + 12);
        }
    }

    [Fact]
    public void OverlappingCrossChunkBlocksRetainTheirOwnBytesAfterTheScan()
    {
        byte[] bytes = new byte[768];
        (int Start, uint Owner, uint Size)[] blocks = [(32, 1, 240), (60, 2, 20), (97, 3, 300), (500, 4, 80)];
        foreach (var (start, owner, size) in blocks)
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, start);
            BitConverter.GetBytes(size).CopyTo(bytes, start + 8);
            BitConverter.GetBytes((ushort)0x07D7).CopyTo(bytes, start + 12);
        }
        byte[][] chunks = bytes.Chunk(128).ToArray();
        var retained = new List<(byte[] Data, int Start)>();
        TfStreamWalker.ScanBlockSlices(chunks, [1, 2, 3, 4], (data, start, size, _, owner) =>
        {
            Assert.Equal((blocks[retained.Count].Owner, blocks[retained.Count].Size), (owner, size));
            retained.Add((data, start));
        });
        Assert.Equal(blocks.Length, retained.Count);
        Assert.Same(retained[0].Data, retained[2].Data);
        Assert.Same(chunks[0], retained[1].Data);
        for (int i = 0; i < blocks.Length; i++)
        {
            int length = (int)blocks[i].Size + 16;
            Assert.True(bytes.AsSpan(blocks[i].Start, length).SequenceEqual(retained[i].Data.AsSpan(retained[i].Start, length)));
        }
    }

    [Theory]
    [InlineData(97_003, 3_400_000)] [InlineData(300_011, 3_700_000)]
    [InlineData(4_000_000, 3_400_000)] [InlineData(400_001, 1_400_000_000)]
    public void ContinuousStreamRetainsCrossingBlocksAndDuplicates(int chunkSize, int segmentTarget)
    {
        uint[] ids = [101, 102, 101, 104, 105, 106, 107];
        byte[] bytes = Blocks(ids);
        var visits = new List<uint>();
        int enumerations = 0; bool disposed = false;
        TfStreamWalker.WalkStreaming(Chunks(), [], (segment, start, size, cls, id) =>
        {
            Assert.Equal(3524, cls);
            Assert.Equal(800_000u, size);
            Assert.Equal(size, BitConverter.ToUInt32(segment, start + 12 + (int)size));
            visits.Add(id);
        }, segmentTarget);
        Assert.Equal(ids, visits);
        Assert.Equal(1, enumerations);
        Assert.True(disposed);
        IEnumerable<byte[]> Chunks()
        {
            Assert.Equal(1, ++enumerations);
            try
            {
                for (int start = 0; start < bytes.Length; start += chunkSize)
                    yield return bytes[start..Math.Min(bytes.Length, start + chunkSize)];
            }
            finally { disposed = true; }
        }
    }

    [Fact]
    public void VisitorFailurePropagatesAndDisposesInput()
    {
        bool disposed = false;
        Assert.Throws<InvalidDataException>(() => TfStreamWalker.WalkStreaming(Chunks(), [],
            (_, _, _, _, _) => throw new InvalidDataException("test visitor")));
        Assert.True(disposed);
        IEnumerable<byte[]> Chunks()
        {
            try { yield return Blocks([101, 102]); }
            finally { disposed = true; }
        }
    }

    [Fact]
    public void BackedWindowsPreserveAnchorsRecordsAndTargetedVisitOrder()
    {
        uint[] ids = Enumerable.Range(101, 68).Select(id => (uint)id).ToArray();
        byte[] bytes = Blocks(ids);
        // Cross several 16 MiB boundaries with different targeted classes and keep their visit order.
        const int length = 800_016;
        ushort[] markers = [0x07D6, 0x07D7, 0x0346];
        for (int i = 0; i < ids.Length; i++)
            BitConverter.GetBytes(markers[i % markers.Length]).CopyTo(bytes, i * length + 12);
        byte[][] chunks = bytes.Chunk(189_911).ToArray();
        using var scratch = new TargetReadCountingStream();
        var backed = new PartitionChunks(new PartitionChunks.Backing(scratch));
        foreach (var chunk in chunks) backed.Add(chunk);

        Assert.Equal(Visits(chunks, false), Visits(backed, false));
        Assert.Equal(Visits(chunks, true), Visits(backed, true));
        Assert.Equal(ids.Length, Visits(backed, true).Count);

        var anchored = new List<PartitionChunks.Block>();
        var windows = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        var scanned = new List<PartitionChunks.Block>();
        long before = scratch.PartitionBytesRead(bytes.LongLength);
        TfStreamWalker.WalkLocated(backed, [], (data, offset, _, _, owner, block) =>
        {
            windows.Add(data);
            Assert.True(data.AsSpan(offset, length).SequenceEqual(bytes.AsSpan(Array.IndexOf(ids, owner) * length, length)));
            anchored.Add(block);
        });
        Assert.Equal(bytes.LongLength, scratch.PartitionBytesRead(bytes.LongLength) - before);
        TfStreamWalker.ScanLocated(backed, ids.ToHashSet(), (_, _, _, _, _, block) => scanned.Add(block));
        Assert.Equal(bytes.Length, scratch.Length);
        Assert.Equal(3, windows.Count); // first, reusable full window, and final partial window
        Assert.Equal(ids, anchored.Select(CheckBlock));
        Assert.Equal(Visits(chunks, true).Select(visit => visit.Owner), scanned.Select(CheckBlock));
        foreach (int limit in new[] { 0, ids.Length - 1, ids.Length })
        {
            var buffered = new List<(uint Owner, uint Size, ushort Class)>();
            TfStreamWalker.ScanTargetLocations(backed, ids.ToHashSet(), (size, cls, owner, block) =>
            {
                Assert.Equal(owner, CheckBlock(block));
                buffered.Add((owner, size, cls));
            }, limit);
            Assert.Equal(Visits(chunks, true), buffered);
        }

        uint CheckBlock(PartitionChunks.Block block)
        {
            var (source, start) = block.Read();
            uint owner = BitConverter.ToUInt32(source, start);
            int index = Array.IndexOf(ids, owner);
            Assert.True(index >= 0 && bytes.AsSpan(index * length, length).SequenceEqual(source.AsSpan(start, length)));
            return owner;
        }

        List<(uint Owner, uint Size, ushort Class)> Visits(IReadOnlyList<byte[]> source, bool targeted)
        {
            var result = new List<(uint, uint, ushort)>();
            void Visit(byte[] data, int start, uint size, ushort kind, uint owner)
            {
                Assert.Equal(size, BitConverter.ToUInt32(data, start + 12 + (int)size));
                result.Add((owner, size, kind));
            }
            if (targeted) TfStreamWalker.ScanBlocks(source, ids.ToHashSet(), Visit);
            else TfStreamWalker.Walk(source, [], Visit);
            return result;
        }
    }

    [Fact]
    public void BufferedTargetsMatchOnlyExactMarkerPairsAtEveryVectorOffset()
    {
        const int blockCount = 32, payloadSize = 20;
        ushort[] classes = [0x07D7, 0x07D6, 0x0346];
        var bytes = new byte[65 * blockCount + 5];
        var targets = new HashSet<uint>();
        var expected = new List<(uint Owner, ushort Class)>();
        for (int index = 0; index < blockCount; index++)
        {
            int start = 65 * index;
            uint owner = (uint)index + 1_001;
            ushort cls = classes[index % classes.Length];
            Write(start, owner, cls);
            Write(start + 36, owner, (ushort)(cls ^ 0x0100));
            targets.Add(owner);
            expected.Add((owner, cls));
        }
        using var scratch = new MemoryStream();
        var backed = new PartitionChunks(new PartitionChunks.Backing(scratch));
        foreach (var chunk in bytes.Chunk(113)) backed.Add(chunk);
        var actual = new List<(uint Owner, ushort Class)>();
        TfStreamWalker.ScanTargetLocations(backed, targets, (size, cls, owner, _) =>
        {
            Assert.Equal((uint)payloadSize, size);
            actual.Add((owner, cls));
        });

        Assert.Equal(expected.OrderBy(item => Array.IndexOf(classes, item.Class)), actual);

        void Write(int offset, uint owner, ushort cls)
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, offset);
            BitConverter.GetBytes((uint)payloadSize).CopyTo(bytes, offset + 8);
            BitConverter.GetBytes(cls).CopyTo(bytes, offset + 12);
        }
    }

    [Fact]
    public void TargetLocationIndexReplaysLaterTargetsWithoutReadingThePartitions()
    {
        const int chunkSize = 2_000_000, segmentSize = 11_000_000;
        var bytes = new byte[6 * chunkSize + 200];
        Write(32, 101, 0x0346);
        Write(chunkSize - 13, 102, 0x07D7); // marker crosses a physical chunk
        Write(2 * chunkSize + 57, 103, 0x07D6);
        Write(5 * chunkSize + 32, 104, 0x07D7);
        Write(6 * chunkSize + 100, 105, 0x0346);
        byte[][] chunks = bytes.Chunk(chunkSize).ToArray();
        using var scratch = new TargetReadCountingStream();
        var backed = new PartitionChunks(new PartitionChunks.Backing(scratch));
        foreach (var chunk in chunks) backed.Add(chunk);

        HashSet<uint> initial = [101, 104];
        HashSet<uint> later = [101, 102, 103, 104, 105];
        var first = new List<(uint Owner, ushort Class)>();
        var index = TfStreamWalker.ScanTargetLocations(backed, initial,
            (_, cls, id, _) => first.Add((id, cls)), maxBufferedHits: 0, maxIndexedHits: 5, segmentTarget: segmentSize);
        Assert.NotNull(index);
        Assert.Equal(5, index.Count);
        Assert.Equal(Expected(initial), first);

        int readsBeforeReplay = scratch.ReadOffsets.Count();
        var replayed = new List<(uint Owner, ushort Class)>();
        index.Visit(later, (_, cls, id, _) => replayed.Add((id, cls)));
        var replayReads = scratch.ReadOffsets.Skip(readsBeforeReplay).ToArray();
        Assert.NotEmpty(replayReads);
        Assert.All(replayReads, offset => Assert.True(offset >= bytes.LongLength));
        Assert.Equal(Expected(later), replayed);

        // The anchored walk and target scan split these same chunks into different
        // logical segments. Building both at once must keep the target class order.
        long bytesBefore = scratch.PartitionBytesRead(bytes.LongLength);
        TfStreamWalker.WalkLocated(backed, [], (_, _, _, _, _, _) => { }, segTarget: segmentSize);
        long walkBytes = scratch.PartitionBytesRead(bytes.LongLength) - bytesBefore;
        Assert.Equal(bytes.LongLength, walkBytes);
        var combined = TfStreamWalker.WalkLocated(backed, [], (_, _, _, _, _, _) => { },
            segTarget: segmentSize, maxIndexedHits: 5);
        Assert.NotNull(combined);
        replayed.Clear();
        combined.Visit(later, (_, cls, id, _) => replayed.Add((id, cls)));
        Assert.Equal(Expected(later), replayed);
        Assert.Equal(bytesBefore + 2 * walkBytes, scratch.PartitionBytesRead(bytes.LongLength));
        Assert.Null(TfStreamWalker.WalkLocated(backed, [], (_, _, _, _, _, _) => { },
            segTarget: segmentSize, maxIndexedHits: 4));

        var fallback = new List<(uint Owner, ushort Class)>();
        Assert.Null(TfStreamWalker.ScanTargetLocations(backed, initial,
            (_, cls, id, _) => fallback.Add((id, cls)), maxIndexedHits: 4, segmentTarget: segmentSize));
        Assert.Equal(first, fallback);

        fallback.Clear();
        scratch.RejectWritesAtOrAfter = scratch.Length + 3 * 16;
        using var diagnostic = new StringWriter();
        using var scope = DiagnosticSink.Use(diagnostic);
        Assert.Null(TfStreamWalker.ScanTargetLocations(backed, initial,
            (_, cls, id, _) => fallback.Add((id, cls)), maxIndexedHits: 5, segmentTarget: segmentSize));
        Assert.Equal(first, fallback);
        Assert.Contains("Could not append the geometry target index", diagnostic.ToString());
        Assert.Null(TfStreamWalker.WalkLocated(backed, [], (_, _, _, _, _, _) => { },
            segTarget: segmentSize, maxIndexedHits: 5));

        List<(uint Owner, ushort Class)> Expected(HashSet<uint> targets)
        {
            var result = new List<(uint Owner, ushort Class)>();
            TfStreamWalker.ScanBlocks(chunks, targets, (_, _, _, cls, id) => result.Add((id, cls)), segmentTarget: segmentSize);
            return result;
        }

        void Write(int offset, uint owner, ushort cls)
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, offset);
            BitConverter.GetBytes(20u).CopyTo(bytes, offset + 8);
            BitConverter.GetBytes(cls).CopyTo(bytes, offset + 12);
        }
    }

    [Fact]
    public void TargetLocationIndexPreservesMarkerPriorityAcrossFullPages()
    {
        const int entriesPerClass = TfStreamWalker.TargetLocationIndex.LocationsPerPage + 5;
        ushort[] classes = [0x07D7, 0x07D6, 0x0346];
        var bytes = new byte[entriesPerClass * classes.Length * 41];
        var all = new HashSet<uint>();
        for (int i = 0; i < bytes.Length / 41; i++)
        {
            uint owner = (uint)i + 100_000;
            int start = i * 41;
            BitConverter.GetBytes(owner).CopyTo(bytes, start);
            BitConverter.GetBytes(20u).CopyTo(bytes, start + 8);
            BitConverter.GetBytes(classes[i % classes.Length]).CopyTo(bytes, start + 12);
            all.Add(owner);
        }

        var expected = new List<(uint Owner, ushort Class)>();
        TfStreamWalker.ScanBlocks([bytes], all, (_, _, _, cls, id) => expected.Add((id, cls)));
        Assert.Equal(all.Count, expected.Count);
        using var scratch = new TargetReadCountingStream();
        var backed = new PartitionChunks(new PartitionChunks.Backing(scratch));
        backed.Add(bytes);
        var first = new List<(uint Owner, ushort Class)>();
        var index = TfStreamWalker.ScanTargetLocations(backed, [100_000u],
            (_, cls, id, _) => first.Add((id, cls)), maxIndexedHits: all.Count);

        Assert.NotNull(index);
        Assert.Equal(all.Count, index.Count);
        Assert.Equal((100_000u, classes[0]), Assert.Single(first));
        var replayed = new List<(uint Owner, ushort Class)>();
        index.Visit(all, (_, cls, id, _) => replayed.Add((id, cls)));
        Assert.Equal(expected, replayed);
        Assert.Equal(bytes.LongLength + all.Count * 16L, scratch.Length);
    }

    [Fact]
    public void WalkIndexesUnanchoredHeadersOnceAcrossItsLookahead()
    {
        const int windowEnd = 16 * 1024 * 1024 + 2 * 1_100_000;
        var bytes = new byte[windowEnd + 512];
        Write(windowEnd - 64, 101, 0x0346);
        Write(windowEnd - 13, 102, 0x07D7);
        Write(windowEnd + 85, 103, 0x07D6);
        Write(bytes.Length - 16, 104, 0x07D7); // truncated body
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch)) { bytes };
        var index = TfStreamWalker.WalkLocated(chunks, [], (_, _, _, _, _, _) => { }, maxIndexedHits: 3);
        Assert.NotNull(index);
        var found = new List<uint>();
        index.Visit([101, 102, 103, 104], (size, cls, owner, block) =>
        {
            var (data, start) = block.Read();
            Assert.Equal(owner, BitConverter.ToUInt32(data, start));
            Assert.Equal(cls, BitConverter.ToUInt16(data, start + 12));
            Assert.Equal(20u, size);
            found.Add(owner);
        });
        Assert.Equal([102u, 103u, 101u], found);

        void Write(int start, uint owner, ushort marker)
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, start);
            BitConverter.GetBytes(20u).CopyTo(bytes, start + 8);
            BitConverter.GetBytes(marker).CopyTo(bytes, start + 12);
        }
    }

    [Fact]
    public void TargetScanReadsOnlyHeaderLookaheadAndDefersABodyCrossingTheWindow()
    {
        const int step = 16 * 1024 * 1024, start = step - 6, payloadSize = 4_000;
        var bytes = new byte[step + 8_192];
        Write(start, 101);
        bytes[start + 16 + payloadSize - 1] = 83;
        Write(bytes.Length - 64, 102); // type and size fit, but the body does not
        using var scratch = new TargetReadCountingStream();
        var backed = new PartitionChunks(new PartitionChunks.Backing(scratch));
        backed.Add(bytes);
        var found = new List<(uint Size, ushort Class, uint Owner, PartitionChunks.Block Block)>();
        var index = TfStreamWalker.ScanTargetLocations(backed, [101, 102],
            (size, cls, owner, block) => found.Add((size, cls, owner, block)), maxIndexedHits: 2);

        Assert.NotNull(index);
        Assert.Equal(1, index.Count);
        Assert.Equal(bytes.LongLength + 16, scratch.PartitionBytesRead(bytes.LongLength));
        var match = Assert.Single(found);
        Assert.Equal(((uint)payloadSize, (ushort)0x07D7, 101u), (match.Size, match.Class, match.Owner));
        var (body, offset) = match.Block.Read();
        Assert.True(bytes.AsSpan(start, payloadSize + 16).SequenceEqual(body.AsSpan(offset, payloadSize + 16)));

        void Write(int position, uint owner)
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, position);
            BitConverter.GetBytes((uint)payloadSize).CopyTo(bytes, position + 8);
            BitConverter.GetBytes((ushort)0x07D7).CopyTo(bytes, position + 12);
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public void TargetScanReadsCurveBlockUntilBothResultsExist(bool sketch, bool geometry, bool readsBlock)
    {
        const uint owner = 101;
        const int offset = 32;
        var bytes = new byte[128];
        BitConverter.GetBytes(owner).CopyTo(bytes, offset);
        BitConverter.GetBytes(40u).CopyTo(bytes, offset + 8);
        BitConverter.GetBytes((ushort)0x0346).CopyTo(bytes, offset + 12);
        using var scratch = new TargetReadCountingStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add(bytes);
        var state = new ParsingState { Chunks = chunks, AllKnownIds = [owner] };
        if (sketch) state.SketchCurves[owner] = new();
        if (geometry) state.CurveGeometry[owner] = default;

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(readsBlock, scratch.ReadOffsets.Contains((long)offset));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void OverlappingCurveTargetsReadOnlyTheSuffixAndFindASplitFlag(int split)
    {
        const int first = 32, second = 70, seam = 212, end = 284;
        byte[] bytes = new byte[320];
        Header(first, seam, 101);
        Header(second, end, 102);
        Header(104, seam - 24, 103);
        int line = seam - split - 12;
        BitConverter.GetBytes(41).CopyTo(bytes, line + 8);
        BitConverter.GetBytes(0x01080004u).CopyTo(bytes, line + 12);
        BitConverter.GetBytes(3.0).CopyTo(bytes, line + 24);
        BitConverter.GetBytes(1.0).CopyTo(bytes, line + 56);
        using var scratch = new TargetReadCountingStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch)) { bytes };
        var state = new ParsingState { Chunks = chunks, AllKnownIds = [101, 102, 103] };

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(3.0, state.SketchCurves[102].Length);
        Assert.Equal(41, state.DetailCurveStyles[102]);
        Assert.False(state.SketchCurves.ContainsKey(101));
        Assert.False(state.SketchCurves.ContainsKey(103));
        if (!TfBlockDeserializer.CaptureAllFields)
        {
            Assert.Contains((long)seam, scratch.ReadOffsets);
            Assert.DoesNotContain((long)second, scratch.ReadOffsets);
            Assert.DoesNotContain(104L, scratch.ReadOffsets);
        }

        void Header(int start, int until, uint owner)
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, start);
            BitConverter.GetBytes(until - start - 16).CopyTo(bytes, start + 8);
            BitConverter.GetBytes((ushort)0x0346).CopyTo(bytes, start + 12);
        }
    }

    [Fact]
    public void CurveWindowResetsAtNewSourcesBackwardsReadsAndGrowth()
    {
        byte[] bytes = new byte[512];
        BitConverter.GetBytes(0x01080004u).CopyTo(bytes, 300);
        var first = new PartitionChunks.WindowSource(new PartitionChunks { bytes });
        var second = new PartitionChunks.WindowSource(new PartitionChunks { new byte[512] });
        var window = new BlockParser.CurveWindow();
        Assert.False(window.Read(first, 40, 180).MayHaveSketch);
        var larger = window.Read(first, 80, 300);
        Assert.True(larger.MayHaveSketch);
        Assert.True(larger.Data.AsSpan(larger.Offset, 300).SequenceEqual(bytes.AsSpan(80, 300)));
        Assert.False(window.Read(second, 80, 300).MayHaveSketch);
        Assert.True(window.Read(first, 80, 300).MayHaveSketch);
        Assert.False(window.Read(first, 0, 12).MayHaveSketch);
        Assert.Throws<ArgumentOutOfRangeException>(() => window.Read(first, 0, PartitionChunks.Backing.CacheLimit + 1));
    }

    [Fact]
    public void TargetCurveScanBoundsEachSketchToItsOwnStoredBlock()
    {
        // The shorter block ends before the previous line. Its owner gets a valid line later.
        static byte[] Curve(uint owner, int length, int style = 0, double end = 0)
        {
            var bytes = new byte[length];
            BitConverter.GetBytes(owner).CopyTo(bytes, 0);
            BitConverter.GetBytes(length - 16).CopyTo(bytes, 8);
            BitConverter.GetBytes((ushort)0x0346).CopyTo(bytes, 12);
            if (style != 0)
            {
                const int line = 79;
                BitConverter.GetBytes(style).CopyTo(bytes, line + 8);
                BitConverter.GetBytes(0x01080004u).CopyTo(bytes, line + 12);
                BitConverter.GetBytes(end).CopyTo(bytes, line + 24);
                BitConverter.GetBytes(1.0).CopyTo(bytes, line + 56);
            }
            return bytes;
        }

        var first = Curve(101, 180, 41, 3.0);
        var last = Curve(102, 300, 42, 5.0);
        using var scratch = new TargetReadCountingStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch))
        {
            new byte[32], first[..95], Array.Empty<byte>(), first[95..], Curve(102, 56), Curve(103, 56), last[..12], last[12..],
        };
        var state = new ParsingState { Chunks = chunks, AllKnownIds = [101, 102, 103] };
        state.CurveGeometry[101] = default;

        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(3.0, state.SketchCurves[101].Length);
        Assert.Equal(41, state.DetailCurveStyles[101]);
        Assert.Equal(5.0, state.SketchCurves[102].Length);
        Assert.Equal(42, state.DetailCurveStyles[102]);
        Assert.False(state.SketchCurves.ContainsKey(103));
        Assert.False(state.DetailCurveStyles.ContainsKey(103));
        Assert.False(state.CurveGeometry.ContainsKey(103));
        Assert.Contains(32L, scratch.ReadOffsets);
        Assert.Contains(32L + first.Length, scratch.ReadOffsets);
    }

    private sealed class TargetReadCountingStream : MemoryStream
    {
        private readonly List<(long Offset, int Count)> reads = [];
        internal IEnumerable<long> ReadOffsets => reads.Select(read => read.Offset);
        internal long? RejectWritesAtOrAfter { get; set; }
        internal long PartitionBytesRead(long partitionEnd)
            => reads.Where(read => read.Offset < partitionEnd).Sum(read => (long)read.Count);

        public override int Read(Span<byte> buffer)
        {
            long offset = Position;
            int count = base.Read(buffer);
            reads.Add((offset, count));
            return count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Position >= RejectWritesAtOrAfter) throw new IOException("Simulated scratch write failure.");
            base.Write(buffer);
        }
    }

    [Fact]
    public void LocatedBlocksUseLongOffsetsInTheConcatenatedChunks()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        // Only the final chunk is read. The virtual length of the preceding chunks tests
        // the address without allocating a multi-gigabyte array.
        const int largeChunk = 1_000_000_000;
        for (int i = 0; i < 10; i++) chunks.Add(new PartitionChunks.Chunk(largeChunk, null, 0));
        byte[] payload = [1, 2, 3, 4, 5, 6];
        chunks.Add(payload[..3]);
        chunks.Add(payload[3..]);
        var range = new PartitionChunks.Block(new PartitionChunks.WindowSource(chunks), 10L * largeChunk + 1, 4);

        var (data, start) = range.Read();

        Assert.Equal(0, start);
        Assert.Equal(payload[1..5], data);
    }

    [Fact]
    public void DirectContextRecoverySharesOnlyProvenEmptyRangesOfOneSource()
    {
        using var scratch = new TrackingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        const int length = 96 * 1024;
        var bytes = new byte[length + 100];
        BitConverter.GetBytes((ushort)2006).CopyTo(bytes, 12);
        chunks.Add(bytes);
        var source = new PartitionChunks.WindowSource(chunks);
        var recovery = new GRepParserV2.DirectContextRecovery();
        var block = new PartitionChunks.Block(source, 0, length);

        Assert.False(recovery.CanSkip(2007, block));
        Assert.False(recovery.CanSkip(2006, new(bytes, 0, length, null)));
        Assert.Equal(0, scratch.ReadBytes);
        Assert.True(recovery.CanSkip(2006, block));
        Assert.Null(GRepParserV2.Parse(bytes, 0, length - 16));
        int read = scratch.ReadBytes;
        Assert.True(recovery.CanSkip(2006, new(source, 30, length - 30)));
        Assert.Equal(read, scratch.ReadBytes);
        Assert.True(recovery.CanSkip(2006, new(source, 20, length)));
        Assert.Equal(read + 20 + 15, scratch.ReadBytes);

        // A different window can have an anchor at the same offset.
        BitConverter.GetBytes(-1).CopyTo(bytes, 8);
        BitConverter.GetBytes(0x80004).CopyTo(bytes, 12);
        var other = new PartitionChunks();
        other.Add(bytes);
        Assert.False(recovery.CanSkip(2006, new(new PartitionChunks.WindowSource(other), 0, length)));
    }

    [Theory]
    [InlineData(0x80004)]
    [InlineData(0x88004)]
    [InlineData(0x88204)]
    [InlineData(0x1080004)]
    [InlineData(0x1088004)]
    public void DirectContextRecoveryKeepsAnchorsAcrossReadAndCandidateBoundaries(int flags)
    {
        const int seam = 64 * 1024;
        for (int split = 1; split < 16; split++)
        {
            byte[] bytes = new byte[seam - split + 16];
            BitConverter.GetBytes(0xFFFFF).CopyTo(bytes, seam - split);
            BitConverter.GetBytes(1).CopyTo(bytes, seam - split + 8);
            BitConverter.GetBytes(flags).CopyTo(bytes, seam - split + 12);
            var chunks = new PartitionChunks();
            chunks.Add(bytes[..seam]);
            chunks.Add(bytes[seam..]);
            var source = new PartitionChunks.WindowSource(chunks);
            var recovery = new GRepParserV2.DirectContextRecovery();
            Assert.True(recovery.CanSkip(2006, new(source, 0, seam)));
            Assert.False(recovery.CanSkip(2006, new(source, split, bytes.Length - split)));
            Assert.False(new GRepParserV2.DirectContextRecovery().CanSkip(2006, new(source, 0, bytes.Length)));
        }
    }

    [Fact]
    public void ScratchBlockReadsFetchOnlyTheirRangeOutsideTheChunkCache()
    {
        using var scratch = new TrackingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var first = new byte[256 * 1024];
        var second = new byte[256 * 1024];
        first[^2] = 1;
        first[^1] = 2;
        second[0] = 3;
        second[1] = 4;
        chunks.Add(first);
        chunks.Add(second);
        var record = chunks.StoredBlock(0, first.Length - 2, 2)!.Value;
        var acrossChunks = new PartitionChunks.Block(new PartitionChunks.WindowSource(chunks), first.Length - 2, 4);

        Assert.Equal(new byte[] { 1, 2 }, record.Read().Data);
        Assert.Equal(2, scratch.ReadBytes);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, acrossChunks.Read().Data);
        Assert.Equal(6, scratch.ReadBytes);

        _ = chunks[0];
        Assert.Equal(new byte[] { 1, 2 }, record.Read().Data);
        Assert.Equal(first.Length + 6, scratch.ReadBytes);

        chunks.Clear();
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, acrossChunks.Read().Data);
    }

    [Fact]
    public void EmptyAndEmptyChunkStreamsHaveNoVisits()
    {
        TfStreamWalker.WalkStreaming([], [], (_, _, _, _, _) => Assert.Fail("Unexpected visit"));
        TfStreamWalker.WalkStreaming([[], []], [], (_, _, _, _, _) => Assert.Fail("Unexpected visit"));
    }

    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(1_100_000)] [InlineData(3_300_000)]
    public void SegmentCannotBeSmallerThanRequiredOverlap(int target)
        => Assert.Throws<ArgumentOutOfRangeException>(() => TfStreamWalker.WalkStreaming([], [],
            (_, _, _, _, _) => { }, target));

    [Fact]
    public void BlockShapedBytesOfAKnownIdWithoutTheFooterEchoAreNotABlock()
    {
        // A header with a known id whose size spans the first real block exactly: the next item parses,
        // so only the missing footer echo tells it from a block.
        byte[] real = Blocks([102, 103]);
        byte[] bytes = new byte[16 + real.Length];
        BitConverter.GetBytes(101u).CopyTo(bytes, 0);
        BitConverter.GetBytes(real.Length / 2).CopyTo(bytes, 8);
        BitConverter.GetBytes((ushort)3524).CopyTo(bytes, 12);
        real.CopyTo(bytes, 16);
        var visits = new List<uint>();
        TfStreamWalker.WalkStreaming([bytes], [101], (_, _, _, _, id) => visits.Add(id));
        Assert.Equal([102u, 103u], visits);
    }

    [Theory]
    [InlineData(0x053C)]
    [InlineData(0x04F8)]
    public void ResyncFindsARecordAtTheLastLaneOfTheLastVector(int magic)
    {
        // The failed parse at zero starts the 16 candidate positions at offset 1.
        byte[] bytes = new byte[16 + 12];
        Array.Fill(bytes, (byte)0xFF, 0, 16);
        BitConverter.GetBytes((ushort)magic).CopyTo(bytes, 24);
        bytes[26] = bytes[27] = 0xFF;
        var records = new List<uint>();
        foreach (uint owner in new[] { 0x80000000u, 0x7FFFFFFFu })
        {
            BitConverter.GetBytes(owner).CopyTo(bytes, 16);
            TfStreamWalker.Walk([bytes], [owner], (_, _, _, _, _) => Assert.Fail("Unexpected block"),
                (_, _, id) => records.Add(id));
        }

        Assert.Equal([0x7FFFFFFFu], records);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(256)]
    [InlineData(65536)]
    public void ResyncKeepsEachNonzeroSizeByteAtTheWindowBoundary(int size)
    {
        byte[] bytes = new byte[16 + 16 + size];
        Array.Fill(bytes, (byte)0xFF, 0, 16);
        BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 16);
        BitConverter.GetBytes(size).CopyTo(bytes, 24);
        // For one byte of data the size echo also supplies the high byte of class 256.
        BitConverter.GetBytes((ushort)(size == 1 ? 256 : 3524)).CopyTo(bytes, 28);
        BitConverter.GetBytes(size).CopyTo(bytes, 28 + size);
        var visits = new List<(uint Owner, uint Size)>();

        TfStreamWalker.WalkBounded([bytes], [int.MaxValue], (_, _, count, _, owner) => visits.Add((owner, count)),
            null, new TfStreamWalker.SegmentSources(), windowSize: 17);

        Assert.Equal([((uint)int.MaxValue, (uint)size)], visits);
    }

    [Fact]
    public void ZeroPaddingStillFindsAnAnchorWhoseOwnerIsZero()
    {
        const int padding = 100_003;
        byte[] blocks = Blocks([0, 102]);
        byte[] stream = new byte[padding + blocks.Length];
        blocks.CopyTo(stream, padding);
        var visits = new List<(int Offset, uint Owner)>();

        TfStreamWalker.Walk([stream], [], (_, offset, _, _, owner) => visits.Add((offset, owner)));

        Assert.Equal([(padding, 0u), (padding + 800_016, 102u)], visits);
    }

    /// <summary>The windowed walk reports the bytes walked: zero first, the total last, never less than before, and at least
    /// once a window, also for the windows a run without items lets it pass.</summary>
    [Fact]
    public void BoundedWalk_ReportsTheBytesWalked_FromZeroToTheTotalWithoutGoingBack()
    {
        const int leading = 300_000, stride = 629_013, window = 400_000;
        byte[] blocks = Blocks([101, 102, 103, 104]);
        byte[] stream = new byte[leading + blocks.Length + 2_500_000];
        blocks.CopyTo(stream, leading);
        byte[][] chunks = [.. Enumerable.Range(0, (stream.Length + stride - 1) / stride)
            .Select(i => stream[(i * stride)..Math.Min((i + 1) * stride, stream.Length)])];
        var expected = new List<uint>();
        var visited = new List<uint>();
        var reports = new List<(long Completed, long Total)>();

        // the walk that reports each position, as a read with an observer walked before
        TfStreamWalker.Walk(chunks, [101, 102, 103, 104], (_, _, _, _, id) => expected.Add(id), null, (_, _) => { },
            segTarget: 3_700_000);
        TfStreamWalker.WalkBounded(chunks, [101, 102, 103, 104], (_, _, _, _, id) => visited.Add(id), null,
            new TfStreamWalker.SegmentSources(), segmentTarget: 3_700_000, windowSize: window,
            progress: (completed, total) => reports.Add((completed, total)));

        Assert.Contains(101u, expected);
        Assert.Equal(expected, visited);
        Assert.Equal((0L, (long)stream.Length), reports[0]);
        Assert.Equal(((long)stream.Length, (long)stream.Length), reports[^1]);
        Assert.Equal(reports.Select(report => report.Completed).Order(), reports.Select(report => report.Completed));
        Assert.True(reports.Count > stream.Length / window);
    }

    private static byte[] Blocks(uint[] ids)
    {
        const int size = 800_000, length = size + 16;
        byte[] result = new byte[ids.Length * length];
        for (int index = 0; index < ids.Length; index++)
        {
            int start = index * length;
            BitConverter.GetBytes(ids[index]).CopyTo(result, start);
            BitConverter.GetBytes(size).CopyTo(result, start + 8);
            BitConverter.GetBytes((ushort)3524).CopyTo(result, start + 12);
            BitConverter.GetBytes(size).CopyTo(result, start + length - 4);
        }
        return result;
    }

    // The two scans skip a position only when no header can start there, so they agree with the plain test of each position.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WideAndNarrowItemScansSkipOnlyPositionsThatCannotStartAnItem(bool zeroClass)
    {
        var random = new Random(8123);
        // Few distinct bytes make the marker bytes, small sizes and zero runs common.
        byte[] palette = [0, 0, 0, 1, 4, 5, 0x3C, 0xF8, 0x10, 0x0F, 0x80, 0xFF, 0x7F, 0x40, 0x0A];
        using var scope = TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(4, (OwnLayoutScaffold.ElementHeader, 0x0A40)), null);
        for (int round = 0; round < 400; round++)
        {
            var data = new byte[random.Next(20, 400)];
            for (int i = 0; i < data.Length; i++) data[i] = palette[random.Next(palette.Length)];
            int start = random.Next(0, Math.Max(1, data.Length / 2));
            int stop = random.Next(start, data.Length + 1);
            int vectorLimit = Math.Min(stop, data.Length - 11);

            int wide = TfStreamWalker.NextPossibleItem(data, data.Length, start, stop, zeroClass, wide: true);
            int narrow = TfStreamWalker.NextPossibleItem(data, data.Length, start, stop, zeroClass, wide: false);

            Assert.True(start <= wide && start <= narrow);
            int words = TfStreamWalker.NextPossibleItemByWords(data, start, vectorLimit, zeroClass, ownMagic: 0x0A40);
            for (int p = start; p < words; p++) Assert.False(CanStart(p));
            Assert.True(words > vectorLimit - 8 || CanStart(words));
            if (zeroClass) continue;
            int firstCandidate = -1;
            for (int p = start; p < vectorLimit; p++)
                if (CanStart(p)) { firstCandidate = p; break; }
            // The scan after a run of zeros starts later by design; a start inside one is not compared.
            bool zeroStart = start + 16 <= data.Length && data.AsSpan(start, 16).IndexOfAnyExcept((byte)0) < 0;
            if (zeroStart || firstCandidate < 0) continue;
            Assert.True(wide <= firstCandidate && narrow <= firstCandidate);
            if (firstCandidate <= vectorLimit - 32)
                Assert.Equal((firstCandidate, firstCandidate), (wide, narrow));

            bool CanStart(int p)
            {
                bool block = data[p + 10] < 16 && data[p + 11] == 0
                    && (zeroClass || (data[p + 8] | data[p + 9] | data[p + 10]) != 0);
                bool r22 = data[p + 8] == 0x3C && data[p + 9] == 0x05, r20 = data[p + 8] == 0xF8 && data[p + 9] == 0x04;
                bool own = data[p + 8] == 0x40 && data[p + 9] == 0x0A;
                return (block || r22 || r20 || own) && data[p + 3] < 0x80;
            }
        }
    }
    private sealed class TrackingScratch : MemoryStream
    {
        internal int ReadBytes { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int count = base.Read(buffer);
            ReadBytes += count;
            return count;
        }
    }
}
