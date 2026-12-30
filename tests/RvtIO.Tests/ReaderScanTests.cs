using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ReaderScanTests
{
    [Fact]
    public void TransformScanPrefersTheLastValidReferencedCandidateAtTheRecordAlignment()
    {
        const int start = 3;
        byte[] chunk = new byte[start + 201];
        double[] matrix = [0, 1, 0, -1, 0, 0, 0, 0, 1, -1e6, 1e6, 9];
        var state = new ParsingState();
        state.Records[42] = new ElementRecord { ElemId = 42, References = [70_001, 70_002] };
        Write(start, 70_001);
        Write(start + 100, 70_002);
        Assert.Equal(70_002, Scan(chunk.Length)!.SymbolId);
        Write(start + 100, 70_003);
        Assert.Equal(70_001, Scan(chunk.Length)!.SymbolId);
        Assert.Null(Scan(start + 99));
        Assert.Equal(matrix, Scan(start + 100)!.Trf);

        for (int i = 0; i < matrix.Length; i++)
        {
            Write(start + 100, 70_002);
            BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(start + 100 + i * 8), double.NaN);
            Assert.Equal(70_001, Scan(chunk.Length)!.SymbolId);
        }

        void Write(int offset, int symbol)
        {
            for (int i = 0; i < matrix.Length; i++)
                BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(offset + i * 8), matrix[i]);
            BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(offset + 96), symbol);
        }

        FamilyInstanceData? Scan(int end)
        {
            state.FamilyInstanceTransforms.Clear();
            BlockParser.ExtractFamilyInstanceTransform(chunk, start, end, 42, state.FamilyInstanceTransforms, state.Records);
            return state.FamilyInstanceTransforms.GetValueOrDefault(42u);
        }
    }

    [Fact]
    public void TransformScanPrefersTheCompleteFourRowLayoutWhenBothSymbolOffsetsArePositive()
    {
        double[] matrix = [1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 1, 3, BitConverter.Int64BitsToDouble(70_002), 0, 0, 1];
        byte[] chunk = new byte[132];
        for (int i = 0; i < matrix.Length; i++)
            BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(i * 8), matrix[i]);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(128), 70_001);
        var transforms = new Dictionary<uint, FamilyInstanceData>();

        BlockParser.ExtractFamilyInstanceTransform(chunk, 0, chunk.Length, 42, transforms);
        BlockParser.ExtractFamilyInstanceTransform(chunk, 0, 100, 43, transforms);

        Assert.Equal(70_001, transforms[42].SymbolId);
        Assert.Equal([1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 3], transforms[42].Trf);
        Assert.Equal(70_002, transforms[43].SymbolId);
        Assert.Equal(matrix[..12], transforms[43].Trf);
    }

    [Fact]
    public void FramedSceneScansReadEachStoredChunkOnceDuringClassification()
    {
        using var storage = new CountingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(storage));
        // More chunks than fit in the backing cache, with no framed blocks to visit later.
        for (int i = 0; i < 32; i++) chunks.Add(new byte[256]);
        var state = new ParsingState
        {
            Chunks = chunks,
            CollectPrintGraphics = false,
            PartitionChunkCount = chunks.Count,
            FramedPartitions = [new PartitionFraming.Framed(chunks, [], 4)],
        };

        var (_, _, scanned) = RvtFileReader.ClassifyAndParseRecords(chunks, state, null);
        RvtFileReader.ParseBlocks(state, null, scannedBlocks: scanned);

        bool reuse = Environment.GetEnvironmentVariable("RVTIO_REUSE_RECORD_READ_BUFFER") == "1";
        Assert.Equal(!reuse, scanned);
        Assert.Equal(chunks.Count * (reuse ? 2 : 1), storage.Reads);
    }

    [Fact]
    public void ClassifyingStoredSceneChunksKeepsAlreadyCachedRecords()
    {
        using var storage = new CountingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(storage));
        for (int i = 0; i < 32; i++) chunks.Add(new byte[257]);
        var state = new ParsingState { Chunks = chunks, CollectPrintGraphics = false };
        var first = chunks[0];

        RvtFileReader.ClassifyAndParseRecords(chunks, state, null);

        // Scanning the following chunks must not fill the random-access cache.
        Assert.Same(first, chunks[0]);
        Assert.Equal(chunks.Count, storage.Reads);
    }

    [Fact]
    public void TextNoteScanRespectsTheBorrowedRangeAndKeepsOnlyDecodedValues()
    {
        var state = new ParsingState();
        byte[] first = Note(42, "First");
        byte[] second = Note(43, "Second");
        byte[] buffer = [.. first, .. second];

        BlockParser.CollectTextNotes(buffer.AsSpan(0, first.Length - 1), state);
        Assert.Empty(state.TextNotes);
        BlockParser.CollectTextNotes(buffer.AsSpan(0, first.Length), state);
        Assert.Equal("First", Assert.Single(state.TextNotes).Value.Text);
        BlockParser.CollectTextNotes(buffer.AsSpan(first.Length), state);
        Array.Clear(buffer);
        Assert.Equal("First", state.TextNotes[42].Text);
        Assert.Equal("Second", state.TextNotes[43].Text);

        static byte[] Note(uint id, string text)
        {
            var rtf = System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi " + text + "}");
            var data = new byte[16 + 18 + rtf.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(data, id);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), data.Length - 16);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 0x0F83);
            data[16] = 0x71;
            data[17] = 0x02;
            rtf.CopyTo(data, 34);
            return data;
        }
    }

    private sealed class CountingScratch(int capacity = 0) : MemoryStream(capacity)
    {
        internal int Reads { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(0, int.MaxValue)]
    [InlineData(2, int.MaxValue)]
    [InlineData(4, int.MaxValue)]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    public void ScratchSceneScansKeepChunkPriorityAndWaitForAllRecordOwners(int earlyChunks, int? workerReplies = null)
    {
        using var storage = new CountingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(storage));
        chunks.Add(Table(102, 31, withRecord: true));
        chunks.Add(Table(102, 42, withRecord: false));
        chunks.Add(Table(103, 53, withRecord: false));
        byte[] owner = new byte[16];
        WriteRecord(owner, 102);
        chunks.Add(owner);
        var state = new ParsingState { Chunks = chunks, CollectPrintGraphics = false, AllKnownIds = [101] };

        var scan = new RvtFileReader.RecordScan(chunks, state, null);
        for (int i = 0; i < earlyChunks; i++) Assert.True(scan.Advance());
        if (earlyChunks == chunks.Count) Assert.False(scan.Advance());
        Assert.Empty(state.HvacScheduleRefs);
        RecordQueue? queue = null;
        var (_, isOther, scanned) = scan.Finish(null, workerReplies is { } replies ? index => queue = new(index, replies) : null);
        // Workers that refuse a chunk or stop answering cost no second read of it.
        Assert.Equal(chunks.Count, storage.Reads);
        Assert.Equal(workerReplies == null || earlyChunks == chunks.Count, queue == null);
        Assert.NotEqual(false, queue?.Closed);
        Assert.False(scan.Advance());
        Assert.Equal(new[] { false, true, true, false }, isOther);
        Assert.DoesNotContain(102u, state.AllKnownIds);
        Assert.Contains(102u, state.Records.Keys);
        RvtFileReader.ParseBlocks(state, null, scannedBlocks: scanned);

        // The earlier record chunk loses to a non-record chunk. A late owner is
        // accepted, an absent one rejected, and repeated shading votes count once each.
        Assert.Equal(102u, Assert.Single(state.HvacSpaceTypeParams).Key);
        Assert.Equal((42, 2, 3), Assert.Single(state.HvacScheduleRefs).Value);
        Assert.Equal(2, Assert.Single(state.ShadingEntries[102]).Value);
        Assert.Equal("B", state.ElementNameTable[102]);
        Assert.Equal(-2_000_042, state.NameEntryCategory[102]);
        Assert.False(state.NameEntryParentHolder.ContainsKey(102));
        Assert.Equal(102u, state.NameHolderTarget[31]);
        Assert.Equal(102u, state.NameHolderTarget[42]);

        static byte[] Table(uint id, int schedule, bool withRecord)
        {
            byte[] chunk = new byte[352];
            if (withRecord) WriteRecord(chunk, 101);
            var table = chunk.AsSpan(16);
            BinaryPrimitives.WriteUInt32LittleEndian(table[0x24..], id);
            BinaryPrimitives.WriteDoubleLittleEndian(table[0x57..], 298);
            BinaryPrimitives.WriteDoubleLittleEndian(table[0xAF..], 290);
            BinaryPrimitives.WriteInt32LittleEndian(table[0xC3..], schedule);
            BinaryPrimitives.WriteInt32LittleEndian(table[0xC7..], 2);
            BinaryPrimitives.WriteInt32LittleEndian(table[0xCB..], 3);

            var shade = chunk.AsSpan(224);
            shade[..4].Fill(0xFF);
            shade[8] = 10;
            BinaryPrimitives.WriteUInt32LittleEndian(shade[16..], id);
            shade[20..24].Fill(0xFF);

            var name = chunk.AsSpan(256);
            name[0] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(name[4..], schedule);
            name[8..36].Fill(0xFF);
            name[40] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(name[44..], id);
            name[48] = 1;
            name[52] = withRecord ? (byte)'A' : (byte)'B';
            BinaryPrimitives.WriteInt32LittleEndian(name[54..], -2_000_000 - schedule);
            if (withRecord) name[58] = 7;
            return chunk;
        }

        static void WriteRecord(byte[] chunk, uint id)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), 4);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(8), 0x053C);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlockScansCollectViewPlanesAndImageSizesOnlyForPrintGraphics(bool scratch)
    {
        const int header = 16;
        const int viewSize = 104;
        const int imageSize = 0x88;
        int imageStart = header + viewSize;
        var chunk = new byte[imageStart + header + imageSize];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, 101);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(8), viewSize);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), 0x03F8);
        BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(header + 8), 5);
        BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(header + 32), 0.01);
        BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(header + 56), 1);
        BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(header + 64), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(imageStart), 102);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(imageStart + 8), imageSize);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(imageStart + 12), 0x089A);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(imageStart + header + 0x80), 640);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(imageStart + header + 0x84), 480);

        using var storage = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(storage) : null);
        chunks.Add(chunk);

        var printing = Scan(collectPrintGraphics: true);
        Assert.Equal(new double[] { 5, 0, 0 }, printing.ViewPlanes[101].Origin);
        Assert.Equal((640, 480), printing.ImageSizes[102]);

        var scene = Scan(collectPrintGraphics: false);
        Assert.Empty(scene.ViewPlanes);
        Assert.Empty(scene.ImageSizes);

        ParsingState Scan(bool collectPrintGraphics)
        {
            var state = new ParsingState
            {
                Chunks = chunks,
                NonRecordChunks = chunks,
                CollectPrintGraphics = collectPrintGraphics,
            };
            RvtFileReader.ParseBlocks(state, null);
            return state;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrowserNamePacketPreservesTheScannerOrderAndRejectsTruncation(bool namesAndCaptionsOnly)
    {
        const uint id = 70001;
        byte[] chunk = new byte[160];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), id);
        WriteName(16, "First name");
        WriteName(64, "&Ширина");
        WriteName(100, "Last name");
        HashSet<uint> ids = [id];
        var expected = new Dictionary<uint, List<string>>();
        StringScanner.ScanChunk(chunk, ids, expected, namesAndCaptionsOnly);

        var worker = new BrowserNameScan.Worker(ids, namesAndCaptionsOnly);
        byte[] packet = worker.Scan(chunk);

        Assert.True(BrowserNameScan.TryRead(packet, out var result));
        Assert.Equal(expected.Keys, result!.Keys);
        Assert.Equal(expected[id], result[id]);
        Assert.False(BrowserNameScan.TryRead(packet[..^1], out _));
        Assert.True(BrowserNameScan.TryRead(worker.Scan([]), out var empty));
        Assert.Null(empty);

        void WriteName(int offset, string name)
        {
            BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(offset), name.Length);
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(chunk, offset + sizeof(int));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordClassificationCollectsTheFirstCaptionAndDefersOwnerLookup(bool workers)
    {
        using var scratch = new CountingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var guid = new Guid("08070605-0a09-0c0b-0d0e-0f1011121314");
        chunks.Add(Caption("&First"));
        chunks.Add(new byte[64]);
        chunks.Add(Caption("&Other"));
        chunks.Add(Caption("&     "));
        var state = new ParsingState { Chunks = chunks, CollectPrintGraphics = false };
        var early = new RvtFileReader.EarlyCaptions(chunks.Count);
        var scan = new RvtFileReader.RecordScan(chunks, state, null, early);
        Assert.True(scan.Advance());
        scan.Finish(null, workers ? index => new RecordQueue(index, int.MaxValue) : null);

        Assert.Equal("First", early.Captions[guid]);
        Assert.Equal(new[] { true, false, true, true }, early.HasLayout);
        Assert.Empty(state.ParamDefGuids);

        byte[] Caption(string name)
        {
            var bytes = new byte[64];
            bytes.AsSpan(0, 4).Fill(0xff);
            guid.TryWriteBytes(bytes.AsSpan(4));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), name.Length);
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(bytes, 26);
            return bytes;
        }
    }

    /// <summary>Workers that answer like the browser pool: after the given number of replies the pool is gone.</summary>
    private sealed class RecordQueue(byte[] index, int replies, int capacity = 2) : BrowserNameScan.IQueue
    {
        private readonly BrowserRecordScan.Worker worker = new(index);
        private readonly List<byte[]> answers = [];
        internal bool Closed { get; private set; }

        public int Capacity => capacity;

        public int Submit(ReadOnlySpan<byte> chunk)
        {
            if (replies <= 0) return -1;
            answers.Add(worker.Scan(chunk));
            return answers.Count - 1;
        }

        public byte[] Collect(int ticket) => replies-- > 0 ? answers[ticket] : [];
        public void Dispose() => Closed = true;
    }

    [Fact]
    public void RecordWorkersLeaveLargeChunksToTheReaderAndTakeEmptyOnes()
    {
        const int limit = BrowserNameScan.InputLimit;
        byte[][] data = [new byte[limit + 1], [], new byte[limit], new byte[16], new byte[limit + 1]];
        var chunks = new PartitionChunks();
        foreach (byte[] chunk in data) chunks.Add(chunk);
        using var queue = new RecordQueue(BrowserNameScan.PackIndex([101], []), int.MaxValue);
        using var pipeline = new BrowserRecordScan.Pipeline(chunks, 0, queue);

        for (int index = 0; index < data.Length; index++)
            Assert.Equal(data[index].Length > limit ? null : BrowserRecordScan.Findings.Of(data[index], new HashSet<uint> { 101 }),
                pipeline.Take(index));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordWorkersReadEachScratchChunkOnceWhenTheyFindItsRecord(bool workers)
    {
        using var scratch = new CountingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var known = new HashSet<uint>();
        for (uint id = 500; id < 516; id++)
        {
            known.Add(id);
            byte[] chunk = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), 4);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(8), 0x053C);
            chunks.Add(chunk);
        }
        var state = new ParsingState { Chunks = chunks, CollectPrintGraphics = false, AllKnownIds = known };
        var scan = new RvtFileReader.RecordScan(chunks, state, null);

        scan.Finish(null, workers ? index => new RecordQueue(index, int.MaxValue) : null);

        Assert.Equal(chunks.Count, scratch.Reads);
        Assert.Equal(known.Order(), state.Records.Keys.Order());
    }

    /// <summary>The workers know the class numbers of Revit 2022 alone. The records of a file that numbers its classes otherwise are found all
    /// the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordsOfAnOwnLayoutAreFoundWithWorkers(bool workers)
    {
        const ushort headerTag = 0x0A40;
        using var scratch = new CountingScratch();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var known = new HashSet<uint> { 500, 501 };
        foreach (uint id in known)
        {
            // [id][size][header tag][subclass][body][size]
            byte[] chunk = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(8), headerTag);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(16), 8);
            chunks.Add(chunk);
        }
        var state = new ParsingState { Chunks = chunks, CollectPrintGraphics = false, AllKnownIds = known };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(4, (OwnLayoutScaffold.ElementHeader, headerTag)), null))
            new RvtFileReader.RecordScan(chunks, state, null).Finish(null, workers ? OtherProcess : null);

        Assert.Equal(known.Order(), state.Records.Keys.Order());

        // A worker of the browser has none of the reader's context.
        static BrowserNameScan.IQueue OtherProcess(byte[] index) => new IsolatedQueue(new RecordQueue(index, int.MaxValue));
    }

    private sealed class IsolatedQueue(BrowserNameScan.IQueue inner) : BrowserNameScan.IQueue
    {
        public int Capacity => inner.Capacity;

        public int Submit(ReadOnlySpan<byte> chunk)
        {
            byte[] bytes = chunk.ToArray();
            int ticket = -1;
            using (ExecutionContext.SuppressFlow())
            {
                var worker = new Thread(() => ticket = inner.Submit(bytes));
                worker.Start();
                worker.Join();
            }
            return ticket;
        }

        public byte[] Collect(int ticket) => inner.Collect(ticket);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void StoppedRecordWorkersDoNotReadAheadIntoLargerChunks()
    {
        const int capacity = 24;
        const int smallSize = 4 * 1024, largeSize = 1024 * 1024;
        using var scratch = new CountingScratch(capacity * (smallSize + 4 * largeSize));
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var known = new HashSet<uint>();
        byte[] small = new byte[smallSize], large = new byte[largeSize];
        for (int index = 0; index < capacity * 5; index++)
        {
            uint id = (uint)(500 + index);
            known.Add(id);
            byte[] chunk = index < capacity ? small : large;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), 4);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(8), 0x053C);
            chunks.Add(chunk);
        }
        var state = new ParsingState { Chunks = chunks, CollectPrintGraphics = false, AllKnownIds = known };
        var scan = new RvtFileReader.RecordScan(chunks, state, null);
        using var queue = new RecordQueue(BrowserNameScan.PackIndex(known, []), replies: 1, capacity);
        using var pipeline = new BrowserRecordScan.Pipeline(chunks, 0, queue);

        for (int index = 0; index < chunks.Count; index++)
        {
            var found = pipeline.Take(index);
            if (index == 0)
            {
                Assert.Equal(capacity, scratch.Reads);
                Assert.NotNull(found);
            }
            // The first collection stops the pool. At most the first large chunk has already been read for it.
            Assert.InRange(scratch.Reads, 0, Math.Max(capacity + 1, index + 1));
            scan.Advance(found, pipeline.Bytes(index));
            pipeline.Release(index);
        }
        scan.Finish(null);

        Assert.Equal(chunks.Count, scratch.Reads);
        Assert.Equal(known.Order(), state.Records.Keys.Order());
    }

    // The scan skips by the last padding byte that is not zero, wherever it is.
    [Fact]
    public void AnchoredR25RecordIsFoundAfterEveryPadding()
    {
        const int bodySize = 44;
        for (int before = 0; before < 40; before++)
            for (int set = 0; set < 16; set++)
            {
                var chunk = new byte[before + 20 + bodySize];
                chunk.AsSpan(0, before).Fill(0x7F);
                for (int index = 0; index < Math.Min(4, before); index++)
                    chunk[before - 1 - index] = (byte)((set >> index & 1) * 0x7F);
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(before), 101);
                BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(before + 12), bodySize);
                BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(before + 16 + bodySize), bodySize);

                Assert.Equal(before, RecordParser.FindAnchoredR25Record(chunk, new HashSet<uint> { 101 }));
                Assert.Equal(before, RecordParser.FindAnchoredR25Record(chunk, new HashSet<uint> { 101 }, byVectors: false));
            }
    }

    [Fact]
    public void RecordWorkerRepliesKeepEveryFindingAndRejectDamage()
    {
        var captions = new Dictionary<Guid, string> { [Guid.NewGuid()] = "Name", [Guid.NewGuid()] = "half \ud83d", [Guid.Empty] = "" };
        var findings = new BrowserRecordScan.Findings(7, true, BrowserRecordScan.Tables.Hvac | BrowserRecordScan.Tables.TextNotes, true, captions);
        byte[] reply = findings.Write();

        var read = BrowserRecordScan.Findings.TryRead(reply, 8);
        Assert.NotNull(read);
        Assert.Equal(captions, read.Captions);
        Assert.Equal(findings, read with { Captions = captions });
        Assert.Null(BrowserRecordScan.Findings.TryRead(reply, 7));
        Assert.Null(BrowserRecordScan.Findings.TryRead([.. reply, 0], 8));
        for (int length = 0; length < reply.Length; length++)
            Assert.Null(BrowserRecordScan.Findings.TryRead(reply[..length], 8));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NameWorkerMapsKnownRecordGuidsInChunkOrderAndHandlesLocalFallback(bool namesOnly)
    {
        var key = new Guid("12345678-2222-3333-4444-555555555555");
        var other = new Guid("43215678-2222-3333-4444-555555555555");
        var captions = new Dictionary<Guid, string> { [key] = "Name" };
        HashSet<uint> ids = [99, 101, 102, 103, uint.MaxValue - 1];
        var worker = BrowserNameScan.Worker.FromIndex(BrowserNameScan.PackIndex(ids, captions), namesOnly);
        var matches = new BrowserNameScan.CaptionMatches(captions, new(ids), [false, false, true, false, false]);
        var chunk = new byte[144];
        Write(0, key, 101);
        Write(22, key, 102);
        Write(44, other, 103);
        Write(66, key, 104);
        Write(88, key, 99);
        Write(111, key, 103);

        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add(Array.Empty<byte>());
        chunks.Add(chunk);
        chunks.Add(chunk);
        var oversized = new byte[BrowserNameScan.InputLimit + 1];
        chunk.CopyTo(oversized, 0);
        chunks.Add(oversized);
        Write(0, key, uint.MaxValue - 1);
        chunks.Add(chunk[..20]);
        using var queue = new CaptionQueue(worker);
        var results = new Dictionary<uint, List<string>>?[4];
        var pipeline = new BrowserNameScan.Pipeline(chunks, 1, queue, captions: matches);
        Assert.True(pipeline.TryScan(2, results, matches.ScanLocally));
        Assert.True(pipeline.TryScan(2, results, matches.ScanLocally));
        Assert.Null(matches.ByChunk[0]);
        Assert.Equal(102u, Assert.Single(matches.ByChunk[1]!).Value);
        Assert.Null(matches.ByChunk[2]);
        Assert.Equal(102u, Assert.Single(matches.ByChunk[3]!).Value);
        Assert.Equal(uint.MaxValue - 1, Assert.Single(matches.ByChunk[4]!).Value);
        matches.ScanLocally(1, []);
        Assert.Null(matches.ByChunk[1]);

        void Write(int offset, Guid guid, uint owner)
        {
            guid.TryWriteBytes(chunk.AsSpan(offset, 16));
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset + 16), owner);
        }
    }

    [Fact]
    public void AFailedNameReplyLeavesThePreviousBatchIntactAndAllowsLocalReplay()
    {
        Guid key = new("12345678-2222-3333-4444-555555555555");
        var captions = new Dictionary<Guid, string> { [key] = "Name" };
        HashSet<uint> ids = [101, 102, 103, 104];
        var worker = BrowserNameScan.Worker.FromIndex(BrowserNameScan.PackIndex(ids, captions), true);
        using var queue = new CaptionQueue(worker, corruptTicket: 2);
        var chunks = new PartitionChunks();
        for (uint id = 101; id <= 104; id++)
        {
            var chunk = new byte[20];
            key.TryWriteBytes(chunk);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(16), id);
            chunks.Add(chunk);
        }
        var matches = new BrowserNameScan.CaptionMatches(captions, new(ids), new bool[chunks.Count]);
        var pipeline = new BrowserNameScan.Pipeline(chunks, 0, queue, captions: matches);
        var results = new Dictionary<uint, List<string>>?[2];

        Assert.True(pipeline.TryScan(1, results, matches.ScanLocally));
        Assert.False(pipeline.TryScan(2, results, matches.ScanLocally));
        Assert.Equal(101u, matches.ByChunk[0]![key]);
        Assert.Equal(102u, matches.ByChunk[1]![key]);
        Assert.Null(matches.ByChunk[2]);
        PartitionChunks.ScanReadOnly(chunks, 1, chunks.Count, matches.ScanLocally);
        Assert.Equal(new uint[] { 101, 102, 103, 104 }, matches.ByChunk.Select(hit => hit![key]));
    }

    private sealed class CaptionQueue(BrowserNameScan.Worker worker, int corruptTicket = -1) : BrowserNameScan.IQueue
    {
        private readonly List<byte[]> replies = [];
        public int Capacity => 2;
        public int Submit(ReadOnlySpan<byte> chunk)
        {
            replies.Add(worker.Scan(chunk));
            return replies.Count - 1;
        }
        public byte[] Collect(int ticket) => ticket == corruptTicket ? replies[ticket][..^1] : replies[ticket];
        public void Dispose() { }
    }

    [Fact]
    public void IndexedNamePacketsRejectTruncatedOrUnknownGuidMappings()
    {
        var guid = new Guid("12345678-2222-3333-4444-555555555555");
        var captions = new Dictionary<Guid, string> { [guid] = "Name" };
        HashSet<uint> ids = [101];
        byte[] packed = BrowserNameScan.PackIndex(ids, captions);
        Assert.Throws<InvalidDataException>(() => BrowserNameScan.Worker.FromIndex(packed[..^1], true));
        Assert.Throws<InvalidDataException>(() => BrowserNameScan.Worker.FromIndex([], true));
        byte[] badCount = (byte[])packed.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(badCount, int.MaxValue);
        Assert.Throws<InvalidDataException>(() => BrowserNameScan.Worker.FromIndex(badCount, true));
        byte[] duplicates = [.. packed, .. packed[^16..]];
        BinaryPrimitives.WriteInt32LittleEndian(duplicates.AsSpan(4), 2);
        Assert.Throws<InvalidDataException>(() => BrowserNameScan.Worker.FromIndex(duplicates, true));
        var worker = BrowserNameScan.Worker.FromIndex(packed, true);
        var matches = new BrowserNameScan.CaptionMatches(captions, new(ids), [false]);
        var chunk = new byte[20];
        guid.TryWriteBytes(chunk);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(16), 101);
        var packet = worker.Scan(chunk);
        Assert.False(BrowserNameScan.TryRead(packet[..^1], out _, matches));
        Assert.False(BrowserNameScan.TryRead(packet[..^24], out _, matches));
        packet[^5] ^= 1;
        Assert.False(BrowserNameScan.TryRead(packet, out _, matches));
        packet[^5] ^= 1;
        packet[^1] ^= 1;
        Assert.False(BrowserNameScan.TryRead(packet, out _, matches));
        Assert.Null(matches.ByChunk[0]);
        var plain = BrowserNameScan.Worker.FromIndex(BrowserNameScan.PackIndex(ids, null), true);
        Assert.True(BrowserNameScan.TryRead(plain.Scan(chunk), out _));
    }

    [Theory]
    [InlineData(0, -1, false)]
    [InlineData(3, -1, true)]
    [InlineData(3, 1, false)]
    [InlineData(3, 16, true)]
    [InlineData(21, -1, false)]
    public void GeometryWaitAndNameWorkersShareOneOrderedScan(int prefix, int corrupt, bool namesOnly) =>
        VerifyOrderedScan(prefix, 0, corrupt, namesOnly);

    [Theory]
    [InlineData(3, 4, 1, true)]
    [InlineData(21, 4, -1, false)]
    public void WallWorkersContinueAnOrderedNameScan(int prefix, int walls, int corrupt, bool namesOnly) =>
        VerifyOrderedScan(prefix, walls, corrupt, namesOnly);

    private static void VerifyOrderedScan(int prefix, int walls, int corrupt, bool namesOnly)
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        HashSet<uint> ids = [70001, 70002];
        var guid = new Guid("12345678-2222-3333-4444-555555555555");
        var captions = new Dictionary<Guid, string> { [guid] = "Caption" };
        var expected = new Dictionary<uint, List<string>>();
        var partial = new Dictionary<uint, List<string>>?[21];
        for (int i = 0; i < partial.Length; i++)
        {
            var bytes = new byte[160];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 70001);
            string name = "Name " + i % 5;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), name.Length);
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(bytes, 20);
            string caption = "&Caption " + i % 4;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(64), caption.Length);
            System.Text.Encoding.Unicode.GetBytes(caption).CopyTo(bytes, 68);
            guid.TryWriteBytes(bytes.AsSpan(128));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(144), 70001u + (uint)(i % 2));
            chunks.Add(bytes);
            partial[i] = new();
            StringScanner.ScanChunk(bytes, ids, partial[i]!, namesOnly);
        }
        RvtFileReader.MergeElemScanStringsInChunkOrder(partial, expected, namesOnly);
        var matches = new BrowserNameScan.CaptionMatches(captions, new(ids), new bool[chunks.Count]);
        var actual = new Dictionary<uint, List<string>>();
        var visits = new int[chunks.Count];
        var scan = new BrowserNameScan.OrderedScan(chunks, new(ids), actual, namesOnly, true,
            (i, _) => Interlocked.Increment(ref visits[i]), matches);
        var workers = new PendingReplies(prefix);
        using (var queue = new BrowserPendingGeometry.RecoveryQueue(workers, scan.Advance))
        {
            Assert.Equal(1, queue.Capacity);
            Assert.Equal(7, queue.Submit([4]));
            Assert.Equal(7, Assert.Single(queue.CollectBuffered(7).ToArray()));
        }
        Assert.True(workers.Disposed);
        Assert.Equal(prefix, scan.Completed);
        if (walls > 0)
        {
            var wallWorkers = new PendingReplies(walls);
            using (var queue = new BrowserPendingGeometry.RecoveryQueue(wallWorkers, scan.Advance))
                Assert.Equal(8, Assert.Single(queue.CollectBuffered(8).ToArray()));
            Assert.True(wallWorkers.Disposed);
            prefix = Math.Min(prefix + walls, chunks.Count);
            Assert.Equal(prefix, scan.Completed);
        }
        var names = new CaptionQueue(new(ids, namesOnly, captions), corrupt);
        scan.Finish(names, null);

        Assert.Equal(chunks.Count, scan.Completed);
        Assert.Equal(expected.Keys, actual.Keys);
        Assert.Equal(expected[70001], actual[70001]);
        Assert.Equal("Name 0", actual[70001][0]);
        Assert.Contains("&Caption 3", actual[70001]);
        for (int i = 0; i < chunks.Count; i++)
        {
            Assert.Equal(70001u + (uint)(i % 2), matches.ByChunk[i]![guid]);
            if (i < prefix || corrupt < 0) Assert.Equal(1, visits[i]);
            else Assert.InRange(visits[i], 1, 2);
        }
    }

    [Fact]
    public void GeometryWaitStopsPollingAtAnOversizeNameChunk()
    {
        var chunks = new PartitionChunks { new byte[BrowserNameScan.InputLimit + 1], new byte[32] };
        var scan = new BrowserNameScan.OrderedScan(chunks, new([]), new(), true, true, null, null);
        var workers = new PendingReplies(4);
        using var queue = new BrowserPendingGeometry.RecoveryQueue(workers, scan.Advance);
        queue.CollectBuffered(7);
        queue.CollectBuffered(8);
        Assert.Equal(1, workers.Polls);
        Assert.Equal(0, scan.Completed);
        scan.Finish(null, null);
        Assert.Equal(2, scan.Completed);
    }

    private sealed class PendingReplies(int pending) : BrowserSourceGeometry.IQueue
    {
        internal int Polls { get; private set; }
        internal bool Disposed { get; private set; }
        public int Capacity => 1;
        public int Submit(Span<byte> packet) => 7;
        public bool IsPending(int ticket) => Polls++ < pending;
        public byte[] Collect(int ticket) => throw new InvalidOperationException("Expected buffered collection.");
        public ReadOnlyMemory<byte> CollectBuffered(int ticket) => new byte[] { (byte)ticket };
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void BrowserNameScanSharesChunksWithTheCoordinatorAndKeepsOversizeChunksLocal()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add([21]);
        chunks.Add(new byte[BrowserNameScan.InputLimit + 1]);
        chunks.Add([23]);
        var results = new Dictionary<uint, List<string>>?[chunks.Count];
        using var queue = new EmptyNameQueue();
        var shared = new List<(int Index, byte Value)>();

        var pipeline = new BrowserNameScan.Pipeline(chunks, 0, queue, (index, bytes) =>
        {
            Assert.True(queue.Submitted.Count > queue.Collected);
            Assert.Equal(queue.Submitted[^1], bytes[0]);
            shared.Add((index, bytes[0]));
        });
        Assert.True(pipeline.TryScan(chunks.Count, results, (index, bytes) =>
        {
            Assert.Equal(1, index);
            Assert.Equal(BrowserNameScan.InputLimit + 1, bytes.Length);
            results[index] = new() { [42] = ["Local name"] };
        }));

        Assert.Equal(new byte[] { 21, 23 }, queue.Submitted);
        Assert.Equal(new (int, byte)[] { (0, 21), (2, 23) }, shared);
        Assert.Null(results[0]);
        Assert.Equal("Local name", Assert.Single(results[1]![42]));
        Assert.Null(results[2]);
    }

    [Fact]
    public void BrowserNameScanRefillsAWorkerBeforeCollectingTheNextReply()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        for (byte value = 11; value <= 16; value++) chunks.Add([value]);
        var results = new Dictionary<uint, List<string>>?[5];
        using var queue = new EmptyNameQueue();

        var pipeline = new BrowserNameScan.Pipeline(chunks, 1, queue);
        Assert.True(pipeline.TryScan(2, results, (_, _) => Assert.Fail("Expected the worker to accept the chunk")));
        Assert.Equal([12, 13, -12, 14, -13], queue.Events);
        Assert.True(pipeline.TryScan(3, results, (_, _) => Assert.Fail("Expected the worker to accept the chunk")));
        Assert.Equal([12, 13, -12, 14, -13, 15, -14, 16, -15, -16], queue.Events);
        Assert.All(results, result => Assert.Null(result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BrowserNameScanLeavesTheChunksToTheReaderWhenTheQueueTakesNone(int capacity)
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        chunks.Add([21]);
        using var queue = new EmptyNameQueue { Capacity = capacity };
        var pipeline = new BrowserNameScan.Pipeline(chunks, 0, queue);

        Assert.False(pipeline.TryScan(chunks.Count, new Dictionary<uint, List<string>>?[1],
            (_, _) => Assert.Fail("The caller scans the batch")));
        Assert.Empty(queue.Submitted);
    }

    private sealed class EmptyNameQueue : BrowserNameScan.IQueue
    {
        public int Capacity { get; init; } = 2;
        internal List<byte> Submitted { get; } = [];
        internal List<int> Events { get; } = [];
        internal int Collected { get; private set; }

        public int Submit(ReadOnlySpan<byte> chunk)
        {
            Submitted.Add(chunk[0]);
            Events.Add(chunk[0]);
            return Submitted.Count - 1;
        }

        public byte[] Collect(int ticket)
        {
            Collected++;
            Events.Add(-Submitted[ticket]);
            return [0, 0, 0, 0];
        }
        public void Dispose() { }
    }

    [Fact]
    public void ReadOnlyChunkScanVisitsOnlyTheRequestedBytesFromStorageAndMemory()
    {
        using var scratch = new MemoryStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        byte[] stored = Enumerable.Range(0, 517).Select(i => (byte)i).ToArray();
        byte[] shortStored = [17, 42, 255];
        byte[] resident = [13, 37];
        chunks.Add([99]);
        chunks.Add(stored);
        chunks.Add(new PartitionChunks.Chunk(resident.Length, resident, 0));
        chunks.Add(shortStored);
        chunks.Add(Array.Empty<byte>());
        chunks.Add([101]);

        // Populate the ordinary chunk cache for one of the two stored inputs.
        var cached = chunks[1];
        var observed = new byte[]?[chunks.Count];
        PartitionChunks.ScanReadOnly(chunks, 1, 5, (index, bytes) => observed[index] = bytes.ToArray());

        Assert.Null(observed[0]);
        Assert.Equal(stored, observed[1]);
        Assert.Equal(resident, observed[2]);
        Assert.Equal(shortStored, observed[3]);
        Assert.Empty(Assert.IsType<byte[]>(observed[4]));
        Assert.Null(observed[5]);
        Assert.Same(cached, chunks[1]);
    }

    [Fact]
    public void BlockParameterDefinitionsUsePartitionOrderAfterRetriesAndRespectExistingValues()
    {
        var state = new ParsingState { AllKnownIds = [11, 12, 13] };
        var first = new Guid("01122334-4556-6778-8990-aabbccddeeff");
        var later = new Guid("11223344-5566-7788-9900-aabbccddeeff");
        var byChunk = new List<(uint Id, Guid Guid, string Name)>?[3];
        byte[] tail = [.. Definition(11, later, "&Height"), .. Definition(12, later, "Ignored")];
        byChunk[2] = RvtFileReader.ScanBlockParameterGuids(tail, state.AllKnownIds);
        byChunk[0] = RvtFileReader.ScanBlockParameterGuids(
            [.. Definition(11, first, "  &  "), .. Definition(13, later, "…Width")], state.AllKnownIds);
        byChunk[2] = RvtFileReader.ScanBlockParameterGuids(tail, state.AllKnownIds);
        Assert.Empty(state.ParamDefGuids);
        Assert.Empty(state.ForgeParamDefs);

        state.ForgeParamDefs[11] = ("height", null);
        state.ForgeParamDefs[12] = ("depth", "Depth");
        state.ParamDefGuids[12] = first;
        Assert.Equal(2, RvtFileReader.ApplyBlockParameterGuids(state, byChunk));
        Assert.Equal(0, RvtFileReader.ApplyBlockParameterGuids(state, byChunk));
        Assert.Equal(first, state.ParamDefGuids[11]);
        Assert.Equal(first, state.ParamDefGuids[12]);
        Assert.Equal(later, state.ParamDefGuids[13]);
        Assert.Equal(("height", "Height"), state.ForgeParamDefs[11]);
        Assert.Equal(("depth", "Depth"), state.ForgeParamDefs[12]);
        Assert.Equal(("", "Width"), state.ForgeParamDefs[13]);

        byte[] valid = Definition(11, first, "&Name");
        Assert.Null(RvtFileReader.ScanBlockParameterGuids(valid.AsSpan(0, valid.Length - 1), state.AllKnownIds));
        Assert.Null(RvtFileReader.ScanBlockParameterGuids(valid, []));
        Assert.Null(RvtFileReader.ScanBlockParameterGuids(Definition(11, Guid.Empty, "Name"), state.AllKnownIds));
        BinaryPrimitives.WriteUInt32LittleEndian(valid.AsSpan(38), uint.MaxValue);
        Assert.Null(RvtFileReader.ScanBlockParameterGuids(valid, state.AllKnownIds));
        BinaryPrimitives.WriteInt32LittleEndian(valid.AsSpan(8), -1);
        Assert.Null(RvtFileReader.ScanBlockParameterGuids(valid, state.AllKnownIds));

        static byte[] Definition(uint id, Guid guid, string name)
        {
            byte[] bytes = new byte[64];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, id);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), bytes.Length - 16);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 0xFFFF0B39);
            bytes.AsSpan(16, 4).Fill(0xFF);
            guid.TryWriteBytes(bytes.AsSpan(20));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(38), name.Length);
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(bytes, 42);
            return bytes;
        }
    }

    [Fact]
    public void RawCaptionScanKeepsFirstLayoutAndStillFindsMarkedOwnerLayout()
    {
        const uint owner = 280001;
        byte[] chunk = new byte[64];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(16), owner);
        chunk.AsSpan(20, 4).Fill(0xFF);
        for (int i = 0; i < 16; i++) chunk[24 + i] = (byte)(i + 1);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(42), 3);
        System.Text.Encoding.Unicode.GetBytes("AZ\0").CopyTo(chunk, 46);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(52), 4);
        System.Text.Encoding.Unicode.GetBytes("&BIM").CopyTo(chunk, 56);
        var state = new ParsingState();
        state.AllKnownIds.Add(owner);
        state.OwnedElementClassRoots[owner] = new(1, 2870);

        var captions = RvtFileReader.ScanRawParameterCaptions(chunk, state, out var matches);

        Assert.Equal(new KeyValuePair<Guid, string>(new Guid(chunk.AsSpan(24, 16)), "AZ\0"), Assert.Single(captions!));
        Assert.Equal(new KeyValuePair<uint, (Guid, string)>(owner, (new Guid(chunk.AsSpan(34, 16)), "BIM")), Assert.Single(matches!));
        Assert.Empty(state.ParamDefGuids);

        var truncated = RvtFileReader.ScanRawParameterCaptions(chunk[..62], state, out var partialMatches);
        Assert.Equal(Assert.Single(captions!), Assert.Single(truncated!));
        Assert.Null(partialMatches);

        RvtFileReader.ScanRawParameterCaptions(chunk, null, out var recordChunkMatches);
        Assert.Null(recordChunkMatches);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(200)]
    [InlineData(201)]
    public void CaptionLengthPrefilterPreservesEveryGuidLayoutAndAlignment(int length)
    {
        var guid = new Guid("08070605-0a09-0c0b-0d0e-0f1011121314");
        string name = new('A', length);
        for (int header = 4; header <= 14; header += 2)
        for (int sentinel = 0; sentinel < 26; sentinel++)
        {
            int guidStart = sentinel + header;
            int textStart = guidStart + 22;
            byte[] chunk = new byte[Math.Max(65, textStart + length * 2)];
            chunk.AsSpan(sentinel, 4).Fill(0xFF);
            Assert.True(guid.TryWriteBytes(chunk.AsSpan(guidStart, 16)));
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(textStart - 4), (uint)length);
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(chunk, textStart);

            var captions = RvtFileReader.ScanRawParameterCaptions(chunk, null, out _);
            if (length is 3 or 200)
                Assert.Equal(new KeyValuePair<Guid, string>(guid, name), Assert.Single(captions!));
            else
                Assert.Null(captions);
        }
    }

    [Theory]
    [InlineData(3, 10, true)]
    [InlineData(4, 10, false)]
    [InlineData(3, 11, false)]
    public void CaptionGuidByteCountsHaveTheSameLimitsAtEveryAlignment(int ones, int zeros, bool accepted)
    {
        for (int at = 0; at < 16; at++)
        {
            byte[] chunk = new byte[at + 64];
            chunk.AsSpan(at, 4).Fill(0xFF);
            Span<byte> id = chunk.AsSpan(at + 14, 16);
            id.Fill(7);
            id[1..(1 + zeros)].Clear();
            id[^ones..].Fill(0xFF);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(at + 32), 4);
            System.Text.Encoding.Unicode.GetBytes("&BIM", chunk.AsSpan(at + 36));

            var found = RvtFileReader.ScanRawParameterCaptions(chunk, null, out _);

            if (accepted)
                Assert.Equal("BIM", found![new Guid(id)]);
            else
                Assert.False(found?.ContainsKey(new Guid(id)) ?? false);
        }
    }

    [Fact]
    public void RawCaptionScanPreservesOverlappingSentinelsAndTheFinalCandidate()
    {
        var guid = new Guid("08070605-0a09-0c0b-0d0e-0f1011121314");
        for (int offset = 0; offset < 26; offset++)
        {
            int sentinel = 39 + offset;
            var chunk = new byte[sentinel + 40];
            // Dense FF data ends at the intended marker, which crosses each possible SIMD boundary.
            chunk.AsSpan(0, sentinel + 4).Fill(0xFF);
            Assert.True(guid.TryWriteBytes(chunk.AsSpan(sentinel + 4, 16)));
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(sentinel + 22), 7);
            System.Text.Encoding.Unicode.GetBytes("&Тест  ").CopyTo(chunk, sentinel + 26);

            var captions = RvtFileReader.ScanRawParameterCaptions(chunk, null, out _);
            Assert.NotNull(captions);
            Assert.Equal("Тест", captions[guid]);
            var truncated = RvtFileReader.ScanRawParameterCaptions(chunk.AsSpan(0, chunk.Length - 1), null, out _);
            Assert.False(truncated?.ContainsKey(guid) ?? false);
        }
    }

    [Fact]
    public void NameTableKeepsBothMarkersAndTheFirstNameForEachElement()
    {
        byte[] chunk = new byte[388];
        WriteEntry(12, 301, 201, "Longer name", masked: false);
        WriteEntry(123, 302, 202, "Short", masked: true);
        WriteEntry(239, 303, 201, "Later name", masked: true);
        var state = new ParsingState();

        NameTableScanner.Scan(chunk, state);

        Assert.Equal(2, state.ElementNameTable.Count);
        Assert.Equal("Longer name", state.ElementNameTable[201]);
        Assert.Equal("Short", state.ElementNameTable[202]);
        Assert.Equal(201u, state.NameHolderTarget[303]);

        void WriteEntry(int start, uint holder, uint element, string name, bool masked)
        {
            chunk[start] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(start + 4), holder);
            chunk.AsSpan(start + 8, 28).Fill(0xFF);
            int marker = start + 38;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(marker), masked ? 0xFFFFFF04u : 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(marker + 4), element);
            uint length = (uint)name.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(marker + 8), masked ? 0xFFFFFF00u | length : length);
            for (int index = 0; index < name.Length; index++)
            {
                chunk[marker + 12 + 2 * index] = (byte)name[index];
                chunk[marker + 13 + 2 * index] = masked ? (byte)0xFF : (byte)0;
            }
            BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(marker + 12 + 2 * name.Length), -2000011);
        }
    }

    [Fact]
    public void KeyedStringsKeepUnalignedBoundaryIdsAndTheLastPossibleEntry()
    {
        byte[] chunk = new byte[16 + 35];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, 42);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8), 35);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12 + 35), 35); // the copy of the size that closes the block
        WriteString(17, -1_200_000, 'A');
        WriteString(27, -1_200_001, 'B');
        WriteString(37, -1_000_000, 'C');
        var state = new ParsingState();

        BlockParser.CollectBipStrings(chunk, state);

        Assert.Equal(new[] { (-1_200_000, "A"), (-1_000_000, "C") },
            state.BipKeyedStrings[42].Select(pair => (pair.Key, pair.Value)));

        void WriteString(int offset, int id, char value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(offset), id);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset + 4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(offset + 8), value);
        }
    }

    [Fact]
    public void CombinedLevelAndBipScanKeepsTheirDistinctOwnershipRules()
    {
        const int bip = -1_010_000;
        var ignored = Item(58, 99, 'X', closed: true);
        var legacy = new byte[12 + ignored.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(legacy, 59);
        BinaryPrimitives.WriteUInt32LittleEndian(legacy.AsSpan(4), (uint)ignored.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(legacy.AsSpan(8), 0x04F8);
        ignored.CopyTo(legacy.AsSpan(12));
        byte[] chunk =
        [
            .. legacy,
            .. Item(42, 12, 'X', closed: false),
            .. Item(42, 25, 'A', closed: true),
            .. Item(42, 50, 'B', closed: true),
            .. Item(84, -24, 'C', closed: true),
            .. Item(100, 8, 'Y', closed: true).AsSpan(0, 30),
        ];
        var state = new ParsingState();

        BlockParser.CollectLevelElevationsAndBipStrings(chunk, state);

        Assert.Collection(state.LevelElevCandidates,
            first => Assert.Equal(new KeyValuePair<uint, double>(42, 12), first),
            second => Assert.Equal(new KeyValuePair<uint, double>(84, -24), second));
        Assert.Equal("A", Assert.Single(state.BipKeyedStrings[42]).Value);
        Assert.Equal("C", Assert.Single(state.BipKeyedStrings[84]).Value);
        Assert.Equal(2, state.BipKeyedStrings.Count);

        static byte[] Item(uint id, double elevation, char value, bool closed)
        {
            const uint size = 52;
            var item = new byte[16 + size];
            BinaryPrimitives.WriteUInt32LittleEndian(item, id);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(8), size);
            BinaryPrimitives.WriteDoubleLittleEndian(item.AsSpan(16), elevation);
            BinaryPrimitives.WriteInt64LittleEndian(item.AsSpan(24), long.MinValue); // -0.0
            BinaryPrimitives.WriteDoubleLittleEndian(item.AsSpan(32), -1);
            BinaryPrimitives.WriteInt32LittleEndian(item.AsSpan(45), bip);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(49), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(item.AsSpan(53), value);
            if (closed) BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(64), size);
            return item;
        }
    }

    [Fact]
    public void BlockStringsKeepTheFirstTwentyDistinctTrimmedValues()
    {
        byte[] chunk = new byte[28 * 12];
        for (int index = 0; index < 28; index++)
        {
            int offset = index * 12;
            string value = $" {Math.Max(0, index - 1):D3}";
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), (uint)value.Length);
            System.Text.Encoding.Unicode.GetBytes(value, chunk.AsSpan(offset + 4, 8));
        }
        var strings = new Dictionary<uint, List<string>>();
        BlockParser.ExtractBlockStrings(chunk, 0, chunk.Length, 42, strings);
        BlockParser.ExtractBlockStrings(chunk, 26 * 12, chunk.Length, 42, strings);

        Assert.Equal(Enumerable.Range(0, 20).Select(value => value.ToString("D3")), strings[42]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BytesOfNumbersAreNoTextInAFileReadByItsOwnSchema(bool ownSchema)
    {
        // A count of 4 before the double 1/3 reads as the text "WXUU"; the text after it is a real one.
        byte[] chunk = [4, 0, 0, 0, 0x57, 0x08, 0x58, 0x55, 0x55, 0x55, 0x55, 0x55, 0xFF, 0xFF, 0xFF, 0xFF,
            4, 0, 0, 0, .. System.Text.Encoding.Unicode.GetBytes("Ось1"), 0xFF, 0xFF, 0xFF, 0xFF];
        var strings = new Dictionary<uint, List<string>>();
        using (ownSchema ? OwnLayoutTestSupport.UseFile(OwnLayoutTestSupport.Shipped(), 8) : null)
            BlockParser.ExtractBlockStrings(chunk, 0, chunk.Length, 42, strings);
        Assert.Contains("Ось1", strings[42]);
        Assert.Equal(!ownSchema, strings[42].Contains("WXUU"));
    }

    [Theory]
    [InlineData(31, 2, 0)]
    [InlineData(15, 255, 0)]
    [InlineData(16, 256, 0)]
    [InlineData(7, 500, 40)]
    public void BlockStringsReadUnalignedLengthsAtBothEndsOfTheScan(int offset, int length, int trailingBytes)
    {
        byte[] data = new byte[offset + 4 + 2 * length + trailingBytes];
        Array.Fill(data, byte.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), (uint)length);
        string value = new('Д', length);
        System.Text.Encoding.Unicode.GetBytes(value, data.AsSpan(offset + 4));
        var strings = new Dictionary<uint, List<string>>();

        BlockParser.ExtractBlockStrings(data, 0, data.Length, 42, strings);

        Assert.Equal(value, Assert.Single(strings[42]));
    }

    // A runtime without vector instructions, such as the browser's, looks for the lengths eight bytes at a time.
    [Fact]
    public void BlockStringsReadByWordsMatchTheVectorScan()
    {
        var random = new Random(4127);
        byte[] palette = [0, 0, 0, 0, 1, 2, 3, 4, 0x20, 0x41, 0x42, 0xF4, 0xF5, 0xFF];
        int found = 0;
        for (int round = 0; round < 2_000; round++)
        {
            var data = new byte[random.Next(8, 300)];
            for (int index = 0; index < data.Length; index++) data[index] = palette[random.Next(palette.Length)];
            for (int text = random.Next(3); text > 0; text--)
            {
                string value = new((char)random.Next('A', 'Z'), random.Next(2, 9));
                int at = random.Next(data.Length);
                if (at + 4 + 2 * value.Length > data.Length) continue;
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value.Length);
                System.Text.Encoding.Unicode.GetBytes(value, data.AsSpan(at + 4));
            }
            int start = random.Next(data.Length / 2), end = random.Next(start, data.Length + 1);
            Dictionary<uint, List<string>> vectors = [], words = [];

            BlockParser.ExtractBlockStrings(data, start, end, 42, vectors, byWords: false);
            BlockParser.ExtractBlockStrings(data, start, end, 42, words, byWords: true);

            Assert.Equal(vectors, words);
            found += vectors.Count;
        }
        Assert.True(found > 200);
    }

    [Fact]
    public void BlockStringsRejectOversizedAndTruncatedValuesWithinASlice()
    {
        const int origin = 5;
        byte[] data = new byte[1200];
        Array.Fill(data, byte.MaxValue);
        int start = Write(0, "Before");
        int next = Write(start + 15, new string('Д', 501));
        int end = Write(Write(next, "Keep"), "Truncated");
        var strings = new Dictionary<uint, List<string>>();

        BlockParser.ExtractBlockStrings(data.AsSpan(origin), start, end - 1, 42, strings);

        Assert.Equal(["Keep"], strings[42]);

        int Write(int offset, string value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(origin + offset), (uint)value.Length);
            return offset + 4 + System.Text.Encoding.Unicode.GetBytes(value, data.AsSpan(origin + offset + 4));
        }
    }

    [Fact]
    public void NameOnlyScanKeepsFirstStringsAndCaptionsAcrossOverlappingWindows()
    {
        byte[] chunk = new byte[2_400];
        chunk.AsSpan().Fill(0xFF);
        WriteId(51, 70_001); // inclusive lower bound for the first name
        WriteId(750, 70_002); // inclusive upper bound
        WriteId(755, 70_003);
        WriteId(760, 70_002);
        WriteName(650, "First name");
        WriteName(690, "Second name");
        WriteName(820, "&Caption");
        WriteName(850, "&Caption");
        WriteName(900, "Length - Width");
        WriteId(1_500, 70_003);
        WriteId(1_504, 70_004);
        WriteName(2_000, "Distant name");
        WriteName(2_050, "&Last");
        var strings = new Dictionary<uint, List<string>>();

        StringScanner.ScanChunk(chunk, [70_001, 70_002, 70_003, 70_004], strings, namesAndCaptionsOnly: true);

        Assert.Equal(new uint[] { 70_001, 70_002, 70_003, 70_004 }, strings.Keys);
        Assert.Equal(["First name"], strings[70_001]);
        Assert.Equal(["First name", "&Caption", "Length - Width"], strings[70_002]);
        Assert.Equal(["Second name", "&Caption", "Length - Width", "&Last"], strings[70_003]);
        Assert.Equal(["Distant name", "&Last"], strings[70_004]);

        void WriteId(int offset, uint id) => BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), id);

        void WriteName(int offset, string value)
        {
            WriteId(offset, (uint)value.Length);
            System.Text.Encoding.Unicode.GetBytes(value, chunk.AsSpan(offset + 4));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NearbyCaptionsKeepEncounterOrderAcrossTheDeduplicationThreshold(bool namesAndCaptionsOnly)
    {
        const uint id = 70_042;
        byte[] chunk = new byte[600];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8), id);
        string[] names = Enumerable.Range(0, 15).Select(i => $"&Name{i}").ToArray();
        int offset = 20;
        foreach (string value in names.Append(names[0]).Append(names[12]).Append("&Last"))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), (uint)value.Length);
            System.Text.Encoding.Unicode.GetBytes(value, chunk.AsSpan(offset + 4));
            offset += 28;
        }

        var strings = new Dictionary<uint, List<string>>();
        StringScanner.ScanChunk(chunk, [id], strings, namesAndCaptionsOnly);

        Assert.Equal(names.Append("&Last"), strings[id]);
    }

    [Fact]
    public void NearbyNameWindowsKeepExactBoundariesAndStringOrder()
    {
        byte[] chunk = new byte[2_400];
        WriteName(650, "First name");
        WriteName(690, "Second name");
        WriteName(2_000, "Distant name");
        WriteId(50, 70_000); // outside the first window
        WriteId(55, 70_001);
        WriteId(745, 70_002);
        WriteId(751, 70_003);
        WriteId(1_403, 70_002); // the same owner is encountered again in a disjoint window
        var strings = new Dictionary<uint, List<string>>();

        StringScanner.ScanChunk(chunk, [70_000, 70_001, 70_002, 70_003], strings);

        Assert.False(strings.ContainsKey(70_000));
        Assert.Equal(["First name"], strings[70_001]);
        Assert.Equal(["First name", "Second name", "Distant name"], strings[70_002]);
        Assert.Equal(["Second name"], strings[70_003]);

        void WriteId(int offset, uint id) => BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), id);

        void WriteName(int offset, string value)
        {
            WriteId(offset, (uint)value.Length);
            System.Text.Encoding.Unicode.GetBytes(value, chunk.AsSpan(offset + 4));
        }
    }

    [Theory]
    [InlineData(63u, 8, 5)]
    [InlineData(uint.MaxValue, 4, 4)]
    public void ElementIdIndexTestsExactMembershipAcrossByteAndRangeBoundaries(uint largest, int packedBytes, int packedCount)
    {
        HashSet<uint> ids = [1, 7, 8, 31, largest];
        var index = new StringScanner.ElementIdIndex(ids);

        Assert.Equal(packedBytes, index.PackedBytes);
        Assert.Equal(packedCount, index.PackedCount);
        for (uint id = 0; id <= 64; id++)
            Assert.Equal(ids.Contains(id), index.Contains(id));
        ids.Clear();
        Assert.Equal(5, index.Count);
        Assert.True(index.Contains(largest));
        Assert.False(index.Contains(uint.MaxValue - 1));
    }

    [Fact]
    public void ElementIdIndexKeepsAHighOnlyRangeSparse()
    {
        var index = new StringScanner.ElementIdIndex([uint.MaxValue - 1, uint.MaxValue]);

        Assert.Equal(0, index.PackedBytes);
        Assert.True(index.Contains(uint.MaxValue - 1));
        Assert.True(index.Contains(uint.MaxValue));
        Assert.False(index.Contains(1));
    }

    [Fact]
    public void ElementIdIndexChecksSparseKeysOutsideThePackedPrefix()
    {
        const uint denseEnd = 65_535;
        var ids = new HashSet<uint> { 0x0107_0000, 0x0108_0001, uint.MaxValue };
        for (uint i = 0; i <= denseEnd; i++) ids.Add(i);
        var index = new StringScanner.ElementIdIndex(ids);
        ids.Clear();

        Assert.Equal(65_536, index.PackedCount);
        Assert.True(index.Contains(denseEnd));
        Assert.False(index.Contains(denseEnd + 1));
        Assert.True(index.Contains(0x0107_0000));
        Assert.False(index.Contains(0x0107_0001));
        Assert.True(index.Contains(0x0108_0001));
        Assert.False(index.Contains(0x0109_0001));
        Assert.True(index.Contains(uint.MaxValue));
        Assert.False(index.Contains(uint.MaxValue - 1));
    }

    [Fact]
    public void ElementIdIndexPacksDenseHighPagesAndKeepsSparseMembershipExact()
    {
        const uint denseStart = 0xFEDC_0000, lastPage = 0xFFFF_0000;
        var ids = new HashSet<uint> { 0, 1, 7, uint.MaxValue };
        for (uint page = 1_000; page < 65_536; page++) ids.Add((page << 16) | 7);
        for (uint i = 0; i < 2_048; i++)
        {
            ids.Add(denseStart + i * 2);
            ids.Add(lastPage + i * 2);
        }

        var index = new StringScanner.ElementIdIndex(ids);

        Assert.Equal(2 * 8_192 + 1, index.PackedBytes);
        Assert.Equal(2 * 2_049 + 4, index.PackedCount);
        foreach (uint id in ids) Assert.True(index.Contains(id));
        for (uint value = 0; value < 65_536; value++)
        {
            Assert.Equal(ids.Contains(denseStart + value), index.Contains(denseStart + value));
            Assert.Equal(ids.Contains(lastPage + value), index.Contains(lastPage + value));
        }
        Assert.False(index.Contains(0x10000)); // absent page
        Assert.False(index.Contains(0x04000008)); // absent key on a sparse page
        ids.Clear();
        Assert.True(index.Contains(uint.MaxValue));
        Assert.True(index.Contains(0x04000007));
    }

    [Fact]
    public void NameImmediatelyAfterThreeZeroBytesIsStillFound()
    {
        const uint id = 70_042;
        byte[] chunk = new byte[100];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(10), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(14), 6);
        System.Text.Encoding.Unicode.GetBytes("A name", chunk.AsSpan(18));
        var strings = new Dictionary<uint, List<string>>();

        StringScanner.ScanChunk(chunk, [id], strings);

        Assert.Equal("A name", Assert.Single(strings[id]));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(26)]
    [InlineData(39)]
    public void NamePrefixAtVectorBoundaryAndEndOfChunkIsFound(int offset)
    {
        const uint id = 70_042;
        const string name = "A name";
        var chunk = new byte[offset + sizeof(uint) + name.Length * sizeof(char)];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), (uint)name.Length);
        System.Text.Encoding.Unicode.GetBytes(name, chunk.AsSpan(offset + sizeof(uint)));
        var strings = new Dictionary<uint, List<string>>();

        StringScanner.ScanChunk(chunk, [id], strings);

        Assert.Equal(name, Assert.Single(strings[id]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void NearbyNameScanFindsNamesRightAfterRunsOfZeros(int gap)
    {
        // The scan skips runs of zeros. Names packed back to back with gaps of zeros, and one that ends
        // exactly at the end of the chunk, must still be found.
        const uint id = 70_000;
        string[] names = ["Wall length", "Abc", "Height", "Room name"];
        int size = 8 + names.Sum(n => gap + 4 + 2 * n.Length);
        byte[] chunk = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
        int offset = 8;
        foreach (string name in names)
        {
            offset += gap;
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), (uint)name.Length);
            System.Text.Encoding.Unicode.GetBytes(name, chunk.AsSpan(offset + 4));
            offset += 4 + 2 * name.Length;
        }
        var strings = new Dictionary<uint, List<string>>();

        StringScanner.ScanChunk(chunk, [id], strings);

        Assert.Equal(names, strings[id]);
    }

    [Theory]
    [InlineData("Ширина", true)]
    [InlineData("abc123def", true)]
    [InlineData("abcd123def", false)]
    [InlineData("12. Дверь 1", false)]
    [InlineData("folder\\name", false)]
    [InlineData("(X,Y)", false)]
    public void ParameterNamesKeepTheOriginalFilters(string name, bool expected)
        => Assert.Equal(expected, StringScanner.IsValidParamName(name));

    [Theory]
    [InlineData("\u00adautodesk.spec")]
    [InlineData("\0autodesk.spec")]
    [InlineData("auto\u007fdesk.spec")]
    public void ParameterNamesUseTheCurrentCultureForTheMetadataPrefix(string name)
    {
        Assert.Equal(!name.StartsWith("autodesk.", StringComparison.CurrentCulture), StringScanner.IsValidParamName(name));
    }

    [Theory]
    [InlineData("auto\u007fdesk.spec", (byte)0xF7)]
    [InlineData("auto\u007fdesk.spec", (byte)0x1B)]
    [InlineData("-autodesk.spec", (byte)0)]
    public void NearbyNameScanUsesTheCurrentCultureForTheMetadataPrefix(string metadata, byte highByte)
    {
        const uint id = 70_000;
        const string caption = "Wall length";
        byte[] chunk = new byte[100];
        chunk.AsSpan().Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk, id);
        WriteName(9, metadata);
        if (highByte != 0)
            chunk[9 + 4 + 2 * metadata.IndexOf('\u007f') + 1] = highByte;
        WriteName(60, caption);
        var strings = new Dictionary<uint, List<string>>();

        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("mi");
            StringScanner.ScanChunk(chunk, [id], strings);
            bool isMetadata = metadata.StartsWith("autodesk.", StringComparison.CurrentCulture);
            Assert.Equal(!isMetadata, StringScanner.IsValidParamName(metadata));
            string[] expected = isMetadata ? [caption] : [metadata, caption];
            Assert.Equal(expected, strings[id]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        void WriteName(int offset, string name)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), (uint)name.Length);
            System.Text.Encoding.Unicode.GetBytes(name, chunk.AsSpan(offset + 4));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void RecordSearchRejectsOffsetsOutsideTheChunk(int offset)
    {
        var chunk = new byte[64];
        var known = new HashSet<uint>();
        Assert.Equal(-1, RecordParser.FindAnchoredR22Record(chunk, known, offset));
        Assert.Equal(-1, RecordParser.FindAnchoredR25Record(chunk, known, offset));
    }

    [Theory]
    [InlineData(0x053C)]
    [InlineData(0x04F8)]
    public void R22ScanFindsTheLastPossibleUnalignedRecord(ushort marker)
    {
        byte[] chunk = new byte[19];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(6), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(10), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(14), marker);

        Assert.Equal(6, RecordParser.FindAnchoredR22Record(chunk, new HashSet<uint> { 42 }));
        Assert.Equal(-1, RecordParser.FindAnchoredR22Record(chunk, new HashSet<uint>()));
        Assert.Equal(-1, RecordParser.FindAnchoredR22Record(chunk[..^1], new HashSet<uint> { 42 }));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(127)]
    public void R25ScanReturnsTheFirstValidatedRecordAcrossVectorBoundaries(int start)
    {
        const int recordSize = 24;
        byte[] chunk = new byte[start + 2 * recordSize + 32];
        WriteRecord(start, 41);
        WriteRecord(start + recordSize, 42);
        var known = new HashSet<uint>();

        // Two adjacent headers can anchor unknown IDs. The first footer must still match.
        Assert.Equal(start, RecordParser.FindAnchoredR25Record(chunk, known));
        chunk[start + 20] = 3;
        Assert.Equal(-1, RecordParser.FindAnchoredR25Record(chunk, known));
        known.Add(42);
        Assert.Equal(start + recordSize, RecordParser.FindAnchoredR25Record(chunk, known));
        Assert.Equal(-1, RecordParser.FindAnchoredR25Record(chunk[..(start + 2 * recordSize - 1)], known));

        var state = new ParsingState();
        state.AllKnownIds.Add(42);
        RecordParser.ParseChunkR25(chunk, state, firstRecord: start + recordSize);
        Assert.Equal(42u, Assert.Single(state.Records).Key);

        void WriteRecord(int offset, uint id)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), id);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset + 12), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset + 20), 4);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordBodiesShareTheChunkAndExcludeHeadersAndFooters(bool r25)
    {
        const int start = 1;
        int headerSize = r25 ? 16 : 12;
        int footerSize = r25 ? 4 : 0;
        // "AB" fits inside the first body. "CD" would require bytes past its end.
        byte[] first = new byte['D'];
        byte[] prefix = [0xEF, 0x01, 2, 0, 0, 0, (byte)'A', 0, (byte)'B', 0];
        prefix.CopyTo(first, 0);
        first[^6] = 2;
        first[^2] = (byte)'C';
        byte[] second = [0xEF, 0x01, 0, 0];
        int secondStart = start + headerSize + first.Length + footerSize;
        var chunk = new byte[secondStart + headerSize + second.Length + footerSize];
        WriteRecord(start, 42, first);
        WriteRecord(secondStart, 'D', second);
        var state = new ParsingState();
        state.AllKnownIds.Add(42);

        if (r25)
            RecordParser.ParseChunkR25(chunk, state);
        else
            RecordParser.ParseChunk(chunk, state);

        AssertBody(42, start + headerSize, first);
        AssertBody('D', secondStart + headerSize, second);
        // "D" starts the next header in R22 and the footer's size field in R25.
        Assert.Equal(["AB"], state.ElemStrings[42]);

        void WriteRecord(int offset, uint id, byte[] body)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(offset), id);
            BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(offset + (r25 ? 12 : 4)), body.Length);
            if (r25)
                BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(offset + headerSize + body.Length), body.Length);
            else
                BinaryPrimitives.WriteUInt16LittleEndian(chunk.AsSpan(offset + 8), 0x053C);
            body.CopyTo(chunk, offset + headerSize);
        }

        void AssertBody(uint id, int offset, byte[] expected)
        {
            var body = state.Records[id].Body;
            Assert.True(MemoryMarshal.TryGetArray(body, out var slice));
            Assert.Same(chunk, slice.Array);
            Assert.Equal(offset, slice.Offset);
            Assert.Equal(expected, body.ToArray());
        }
    }

    [Fact]
    public void HvacScanFindsAnUnalignedTableAtTheEndOfTheChunk()
    {
        const int start = 5;
        var state = new ParsingState();
        var chunk = new byte[start + 0xCF];
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(start + 0x24), 42);
        BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(start + 0x57), 251);
        BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(start + 0xAF), 329);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(start + 0xC3), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(start + 0xC7), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(start + 0xCB), 3);
        var ids = new HashSet<uint> { 42 };

        BlockParser.CollectHvacTables(chunk.AsSpan(0, chunk.Length - 1), ids, state.HvacSpaceTypeParams, state.HvacScheduleRefs);
        Assert.Empty(state.HvacSpaceTypeParams);
        BlockParser.CollectHvacTables(chunk, ids, state.HvacSpaceTypeParams, state.HvacScheduleRefs);

        var parameters = Assert.Contains(42u, state.HvacSpaceTypeParams);
        Assert.Equal(251, parameters[-1114709]);
        Assert.Equal(329, parameters[-1114708]);
        Assert.Equal((1, 2, 3), state.HvacScheduleRefs[42]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedTransformKeepsTheWinningAnglesFirstMatrixByAlignment(bool storeInScratch)
    {
        const double angle = -0.5, laterAlignmentAngle = -0.5000001;
        var chunk = new byte[9 * 80];
        for (int index = 0; index < 8; index++)
        {
            int start = index * 80 + (index == 0 ? 1 : 0);
            var (s, c) = Math.SinCos(index == 0 ? laterAlignmentAngle : angle);
            double[] matrix = [c, s, 0, -s, c, 0, 0, 0, 1];
            for (int entry = 0; entry < matrix.Length; entry++)
                BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(start + entry * sizeof(double)), matrix[entry]);
        }

        using var scratch = new MemoryStream();
        IReadOnlyList<byte[]> chunks = [chunk];
        if (storeInScratch)
        {
            var stored = new PartitionChunks(new PartitionChunks.Backing(scratch));
            stored.Add([]);
            stored.Add(chunk);
            stored.Add([]);
            chunks = stored;
        }
        var transform = RvtFileReader.FindSharedTransform(chunks,
            new Dictionary<uint, (double[], double[])>(), new Dictionary<uint, ElementRecord>(), null);

        Assert.NotNull(transform);
        var (sin, cos) = Math.SinCos(angle);
        Assert.Equal(cos, transform[0]);
        Assert.Equal(sin, transform[1]);
    }

    [Theory]
    [InlineData(0.9999999995)]
    [InlineData(1.0000000005)]
    [InlineData(double.NaN)]
    public void SharedTransformCountsUnalignedVotesThroughTheEndOfTheChunk(double axis)
    {
        var (sin, cos) = Math.SinCos(0.25);
        double[] matrix = [cos, sin, 0, -sin, cos, 0, 0, 0, axis];
        const int stride = 80, start = 5, copies = 8;
        var chunk = new byte[(copies - 1) * stride + start + matrix.Length * sizeof(double)];
        for (int i = 0; i < copies; i++)
        {
            for (int entry = 0; entry < matrix.Length; entry++)
            {
                int offset = start + i * stride + entry * sizeof(double);
                BinaryPrimitives.WriteDoubleLittleEndian(chunk.AsSpan(offset), matrix[entry]);
            }
        }

        var transform = RvtFileReader.FindSharedTransform([chunk],
            new Dictionary<uint, (double[], double[])>(), new Dictionary<uint, ElementRecord>(), null);

        Assert.NotNull(transform);
        Assert.Equal(cos, transform[0]);
        Assert.Equal(sin, transform[1]);
    }

    [Fact]
    public void SecondBlockPassSkipsOnlyASoleIdenticalFirstGeometryCandidate()
    {
        byte[] chunk = new byte[80];
        var same = new BlockParser.PendingGRep(chunk, 1, 0, 16, false);
        var later = same with { Start = 16 };
        var different = same with { Eid = 2 };
        var competing = same with { Eid = 3 };
        var another = competing with { Start = 32 };
        var familyCut = same with { Eid = 4, IsFamilyCut = true };
        List<BlockParser.PendingGRep> second = [same, later, different with { Start = 32 }, different, competing, familyCut];

        BlockParser.SkipRepeatedFirstGReps([same, different, competing, another, familyCut], second);

        Assert.Equal([later, different with { Start = 32 }, different, competing, familyCut], second);
    }
}
