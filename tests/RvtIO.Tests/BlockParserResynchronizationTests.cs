using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class BlockParserResynchronizationTests
{
    [SkippableFact]
    public void Revit2021AdvancedSample_FallbackDecodesTheRoutedWallRoot()
    {
        string path = TestFiles.FindRelative("2021/rac_advanced_sample_project.rvt");
        const uint wall = 143858;
        var (_, source) = new RvtFileReader(new RvtReaderOptions { R22Layout = true }).ReadWithState(path);
        // The production reader now normally reads this file by its framing. Use that framing
        // to identify the current root, then exercise the fallback on its original chunk.
        Assert.True(source.StaleCopiesRemoved);
        var (frame, root) = Assert.Single(from partition in source.FramedPartitions!.OfType<PartitionFraming.Framed>()
            from item in partition.Items where item.Channel == 102 && item.Owner == wall select (partition, item));
        var (bytes, start, copied) = frame.Bytes(root);
        Assert.False(copied);
        Assert.Equal(19_962, root.Length);

        var fallback = new ParsingState { AllKnownIds = new(source.ElemTable.Keys) };
        fallback.AllKnownIds.UnionWith(source.Records.Keys);
        fallback.Records[wall] = new ElementRecord { CategoryId = -2000011 };
        var exact = new Dictionary<uint, List<CurveDriverData>>();
        BlockParser.ExtractCurveDriverFromBlock(bytes, start + 16, start + root.Length, wall, exact, fallback.Records);
        var expected = Assert.Single(exact[wall]);

        BlockParser.ParseChunk(bytes, fallback, deferred: []);

        Assert.True(fallback.CurveDriverCandidates.TryGetValue(wall, out var candidates));
        var actual = Assert.Single(candidates);
        Assert.Equal(expected.IsArc, actual.IsArc);
        Assert.Equal(expected.OriginPoint, actual.OriginPoint);
        Assert.Equal(expected.DirectionVector, actual.DirectionVector);
        Assert.Equal(expected.EndParams, actual.EndParams);
    }

    // Public Autodesk sample files, with one representative recovered frame per
    // affected sample. Offsets refer to the inflated segment, not the RVT file.
    [SkippableTheory]
    [InlineData("2020/BIM_Projekt_Golden_Nugget-Architektur_und_Ingenieurbau.rvt", 65, 38, 56951, 56983)]
    [InlineData("2020/BIM_Projekt_Golden_Nugget-Gebaeudetechnik.rvt", 107, 767, 76534, 76548)]
    [InlineData("2020/rac_basic_sample_family.rfa", 65, 2, 15, 595)]
    [InlineData("2020/rst_advanced_sample_family.rfa", 163, 2, 15, 623)]
    [InlineData("2020/rst_advanced_sample_project.rvt", 6, 161, 75533, 75590)]
    [InlineData("2021/rac_basic_sample_family.rfa", 66, 7, 22, 828)]
    [InlineData("2021/rst_advanced_sample_family.rfa", 164, 9, 22, 954)]
    [InlineData("2021/rst_advanced_sample_project.rvt", 7, 162, 35074, 35131)]
    [InlineData("2021/サンプル構造.rvt", 11, 533, 18762, 18828)]
    [InlineData("2022/rac_basic_sample_family.rfa", 67, 7, 4, 810)]
    [InlineData("2022/rst_advanced_sample_family.rfa", 165, 9, 4, 936)]
    [InlineData("2022/rst_advanced_sample_project.rvt", 8, 166, 35660, 35717)]
    [InlineData("2022/サンプル意匠.rvt", 62, 704, 61049, 61081)]
    [InlineData("2022/サンプル構造.rvt", 14, 756, 7215, 7281)]
    [InlineData("2023/Arch Link Model.rvt", 9, 367, 148, 4482)]
    [InlineData("2023/rac_advanced_sample_project.rvt", 10, 396, 29560, 29880)]
    [InlineData("2023/rac_basic_sample_family.rfa", 69, 7, 4, 810)]
    [InlineData("2023/rst_advanced_sample_family.rfa", 167, 9, 4, 936)]
    [InlineData("2023/rst_advanced_sample_project.rvt", 9, 160, 35974, 36031)]
    [InlineData("2023/サンプル意匠.rvt", 76, 689, 126373, 126434)]
    [InlineData("2023/サンプル構造.rvt", 21, 691, 46570, 46639)]
    public void PublicSample_FallbackReadsAFrameAfterAnUnlistedOverrun(
        string relative, int partition, int segment, int overrun, int start)
    {
        using var file = RootStorage.OpenRead(TestFiles.FindRelative(relative));
        var elements = ElemTableReader.Read(file);
        new RvtFileReader().DecompressPartitions(file, null, out _, out _, out var frames, out _, out _, collectWallParts: false);
        var frame = Assert.Single(frames.OfType<PartitionFraming.Framed>(), f => f.Partition == partition);
        long streamOffset = frame.Segments.Take(segment).Sum(bytes => (long)bytes.Length) + start;
        var expected = Assert.Single(frame.Items, item => item.Offset == streamOffset && item.Channel is 102 or 103);
        var chunk = frame.Segments[segment];
        uint id = checked((uint)expected.Owner);
        uint unlisted = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(overrun));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(overrun + 8));
        Assert.DoesNotContain(unlisted, elements.Keys);
        Assert.InRange(size, (uint)(chunk.Length - overrun - 15), BlockParser.MaxBlockSize);
        ushort cls = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(start + 12));
        Assert.Contains(id, elements.Keys);

        // Isolate this occurrence: a different copy of the same owner cannot pass.
        var state = new ParsingState { AllKnownIds = [id] };
        byte[] throughFrame = chunk.AsSpan(overrun, start - overrun + expected.Length).ToArray();
        BlockParser.ParseChunk(throughFrame, state, collectBlockOnlyIds: true, deferred: []);

        Assert.True(state.BlockClassInventory.TryGetValue(cls, out var hits));
        Assert.Contains(id, hits.SampleElemIds);
        Assert.Empty(state.BlockOnlyIds);
    }

    [Fact]
    public void UnlistedOverrunDoesNotHideAnUnalignedFramedBlock()
    {
        const uint unlisted = 713, real = 724, decoy = 735;
        const uint oversize = 400, realSize = 0x88, imageSymbol = 0x089A;
        const int decoyStart = 21, realStart = 177;
        var chunk = new byte[realStart + 16 + (int)realSize];
        WriteHeader(chunk, 0, unlisted, oversize, imageSymbol);
        // A listed owner and a plausible class are not enough when unaligned.
        WriteHeader(chunk, decoyStart, decoy, realSize, imageSymbol);
        WriteWord(chunk, decoyStart + 16 + 0x80, 1024);
        WriteWord(chunk, decoyStart + 16 + 0x84, 768);
        WriteHeader(chunk, realStart, real, realSize, imageSymbol);
        WriteWord(chunk, realStart + 16 + 0x80, 512);
        WriteWord(chunk, realStart + 16 + 0x84, realSize);
        var state = new ParsingState { AllKnownIds = [real, decoy] };

        BlockParser.ParseChunk(chunk, state, collectBlockOnlyIds: true);

        Assert.Equal((512, (int)realSize), Assert.Single(state.ImageSizes).Value);
        Assert.True(state.ImageSizes.ContainsKey(real));
        Assert.Empty(state.BlockOnlyIds);
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 4, false)]
    [InlineData(true, 4, false)]
    [InlineData(false, 0, true)]
    [InlineData(true, 4, true)]
    public void RecoveryDiscoversBlockOnlyOwnerAtTheNextFrame(bool scratch, int padding, bool unknownClass)
    {
        const uint listed = 724, blockOnly = 735, decoy = 746;
        const int size = 0x8C, frameLength = 16 + size, first = 23;
        const int unknownLength = 24;
        int next = first + 2 * frameLength + padding;
        var chunk = new byte[next + (unknownClass ? unknownLength : 0) + frameLength];
        WriteHeader(chunk, 0, 713, 600, 0x089A);
        WriteImage(first, decoy, 256); // Footer alone does not establish alignment.
        WriteImage(first + frameLength, listed, 512);
        if (unknownClass)
        {
            WriteHeader(chunk, next, 757, unknownLength - 16, 0xFFFE);
            WriteWord(chunk, next + unknownLength - 4, unknownLength - 16);
            next += unknownLength;
        }
        WriteImage(next, blockOnly, 1024);

        using var temporary = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(temporary) : null);
        chunks.Add(chunk);
        var state = new ParsingState
        {
            Chunks = chunks, PartitionChunkCount = 1, StaleCopiesRemoved = true,
            AllKnownIds = [listed], ElemTable = new() { [listed] = 0 },
        };
        RvtFileReader.ClassifyAndParseRecords(chunks, state, null);
        Assert.Empty(state.Records);
        RvtFileReader.ParseBlocks(state, null);
        Assert.Equal((512, 768), state.ImageSizes[listed]);
        Assert.Equal((1024, 768), state.ImageSizes[blockOnly]);

        var info = new RevitFileInfo();
        foreach (uint id in state.BlockOnlyIds) ElementBuilder.BuildBlockOnlyElement(id, state, info);
        // A complete frame of a class without a schema is a block owner too: the footer carries the alignment and the owner is read.
        Assert.Equal(unknownClass ? [(int)blockOnly, 757] : [(int)blockOnly], info.Elements.Select(e => e.Id).Order());
        Assert.All(info.Elements, row => Assert.True(row.IsBlockOnly));

        void WriteImage(int position, uint owner, uint width)
        {
            WriteHeader(chunk, position, owner, size, 0x089A);
            WriteWord(chunk, position + 16 + 0x80, width);
            WriteWord(chunk, position + 16 + 0x84, 768);
            WriteWord(chunk, position + frameLength - 4, size);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryKeepsTheCategoryOfAListedOwnerWhoseClassHasNoSchema(bool scratch)
    {
        // 0x1100 maps to a category but has no shipped schema: the frame is read as the main loop reads it.
        const uint listed = 724, levelOwner = 768, decoy = 746;
        const ushort noSchemaClass = 0x1100;
        const int size = 0x8C, frameLength = 16 + size, first = 23, smallSize = 8;
        Assert.False(TfBlockDeserializer.HasClass(noSchemaClass));
        int next = first + 2 * frameLength;
        var chunk = new byte[next + 16 + smallSize];
        WriteHeader(chunk, 0, 713, 600, 0x089A);
        WriteImage(first, decoy, 256); // Footer alone does not establish alignment.
        WriteImage(first + frameLength, listed, 512);
        WriteHeader(chunk, next, levelOwner, smallSize, noSchemaClass);
        WriteWord(chunk, next + 16 + smallSize - 4, smallSize);

        using var temporary = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(temporary) : null);
        chunks.Add(chunk);
        var state = new ParsingState
        {
            Chunks = chunks, PartitionChunkCount = 1, StaleCopiesRemoved = true,
            AllKnownIds = [listed, levelOwner], ElemTable = new() { [listed] = 0, [levelOwner] = 0 },
        };
        RvtFileReader.ClassifyAndParseRecords(chunks, state, null);
        state.Records[levelOwner] = new ElementRecord();
        RvtFileReader.ParseBlocks(state, null);

        Assert.Equal((512, 768), state.ImageSizes[listed]);
        Assert.Equal(TfClassRegistry.R22TfClassIdToCategory[noSchemaClass], state.Records[levelOwner].CategoryId);

        void WriteImage(int position, uint owner, uint width)
        {
            WriteHeader(chunk, position, owner, size, 0x089A);
            WriteWord(chunk, position + 16 + 0x80, width);
            WriteWord(chunk, position + 16 + 0x84, 768);
            WriteWord(chunk, position + frameLength - 4, size);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RecoveryDoesNotReadBlocksInsideIndexedRecords(bool scratch, bool r25)
    {
        const uint wall = 724, wallClass = 0x0DC4, floorClass = 0x0779, blockSize = 8;
        const int recordStart = 23, recordBodySize = 64, blockLength = 16 + (int)blockSize;
        int recordEnd = recordStart + recordBodySize + (r25 ? 20 : 12);
        int lookalikeStart = recordEnd + 5;
        int wallStart = lookalikeStart + 16;
        var chunk = new byte[wallStart + blockLength];
        WriteHeader(chunk, 0, 713, 400, wallClass);
        WriteWord(chunk, recordStart, wall);
        if (r25)
        {
            WriteWord(chunk, recordStart + 12, recordBodySize);
            WriteWord(chunk, recordEnd - 4, recordBodySize);
        }
        else
        {
            WriteWord(chunk, recordStart + 4, recordBodySize);
            WriteWord(chunk, recordStart + 8, 0x053C);
        }
        WriteHeader(chunk, recordStart + 20, wall, blockSize, floorClass);
        WriteWord(chunk, recordStart + 20 + blockLength - 4, blockSize);

        // This unlisted R22-looking header claims the rest of the chunk. Unlike
        // the indexed record, its declared extent must not hide the actual wall.
        WriteWord(chunk, lookalikeStart, 746);
        WriteWord(chunk, lookalikeStart + 4, (uint)(chunk.Length - lookalikeStart - 12));
        WriteWord(chunk, lookalikeStart + 8, 0x053C);
        WriteHeader(chunk, wallStart, wall, blockSize, wallClass);
        WriteWord(chunk, wallStart + blockLength - 4, blockSize);

        using var temporary = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(temporary) : null);
        chunks.Add(chunk);
        var state = new ParsingState
        {
            Chunks = chunks, PartitionChunkCount = 1, StaleCopiesRemoved = true,
            AllKnownIds = [wall], ElemTable = new() { [wall] = 0 },
        };
        RvtFileReader.ClassifyAndParseRecords(chunks, state, null);
        Assert.Equal(wall, Assert.Single(state.Records).Key);
        Assert.Null(state.Records[wall].CategoryId);
        RvtFileReader.ParseBlocks(state, null);

        var row = ElementBuilder.CreateElemTableElement(wall, state.ElemTable[wall], state, []);
        Assert.Equal("OST_Walls", row.Category);
    }

    [Theory]
    [InlineData(false, -16)]
    [InlineData(true, -16)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 24)]
    [InlineData(true, 24)]
    public void RecoveryReadsBothBlocksDespiteAnIndexedRecordLookalike(bool scratch, int pastWallEnd)
    {
        const uint wall = 724, secondWall = 735, size = 64, secondSize = 8;
        const int wallStart = 23, recordStart = wallStart + 16 + 4;
        const int wallEnd = wallStart + 16 + (int)size;
        const int realRecordStart = wallEnd + 16 + (int)secondSize, realRecordSize = 48;
        var chunk = new byte[realRecordStart + 12 + realRecordSize];
        WriteHeader(chunk, 0, 713, 400, 0x0200);
        WriteHeader(chunk, wallStart, wall, size, 0x0200);
        WriteWord(chunk, recordStart, wall);
        WriteWord(chunk, recordStart + 4, (uint)(wallEnd + pastWallEnd - recordStart - 12));
        WriteWord(chunk, recordStart + 8, 0x053C);
        WriteWord(chunk, wallEnd - 4, size);
        WriteHeader(chunk, wallEnd, secondWall, secondSize, 0x0200);
        WriteWord(chunk, realRecordStart - 4, secondSize);

        // A real record directly after the longest lookalike must still exclude its payload.
        WriteWord(chunk, realRecordStart, wall);
        WriteWord(chunk, realRecordStart + 4, realRecordSize);
        WriteWord(chunk, realRecordStart + 8, 0x053C);
        const int nested = realRecordStart + 12 + 5;
        WriteHeader(chunk, nested, wall, secondSize, 0x077B);
        WriteWord(chunk, nested + 12 + (int)secondSize, secondSize);

        using var temporary = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(temporary) : null);
        chunks.Add(chunk);
        var state = new ParsingState
        {
            Chunks = chunks, PartitionChunkCount = 1, StaleCopiesRemoved = true,
            AllKnownIds = [wall, secondWall], ElemTable = new() { [wall] = 0, [secondWall] = 0 },
        };
        RvtFileReader.ClassifyAndParseRecords(chunks, state, null);
        Assert.Null(state.Records[wall].CategoryId);

        RvtFileReader.ParseBlocks(state, null);

        var row = ElementBuilder.CreateElemTableElement(wall, state.ElemTable[wall], state, []);
        Assert.Equal("OST_Walls", row.Category);
        Assert.Equal(new[] { wall, secondWall }, state.BlockClassInventory[0x0200].SampleElemIds);
        Assert.False(state.BlockClassInventory.ContainsKey(0x077B));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RecoveryStopsAtASplitListedBlock(bool scratch, bool leadingFrame)
    {
        const uint listed = 724, split = 735, wall = 746, size = 8;
        const int first = 23, length = 16 + (int)size;
        int splitStart = leadingFrame ? first + length : first;
        int decoy = splitStart + 16 + 5;
        var chunk = new byte[decoy + length];
        WriteHeader(chunk, 0, 713, 400, 0x089A);
        if (leadingFrame)
        {
            WriteHeader(chunk, first, listed, size, 0x089A);
            WriteWord(chunk, first + length - 4, size);
        }
        WriteHeader(chunk, splitStart, split, length + 5 + 4, 0x089A);
        WriteHeader(chunk, decoy, wall, size, 0x077B);
        WriteWord(chunk, decoy + length - 4, size);

        var next = new byte[4 + length];
        // Four continuation bytes precede the wall; use a zero wall hash so the
        // ordinary chunk walk recognizes the continuation bytes as padding.
        WriteHeader(next, 4, wall, size, 0x0200);
        WriteWord(next, 8, 0);
        WriteWord(next, next.Length - 4, size);
        using var temporary = new MemoryStream();
        var chunks = new PartitionChunks(scratch ? new PartitionChunks.Backing(temporary) : null);
        chunks.Add(chunk);
        chunks.Add(next);
        var state = new ParsingState
        {
            Chunks = chunks, NonRecordChunks = chunks, PartitionChunkCount = 2, StaleCopiesRemoved = true,
            AllKnownIds = [listed, split, wall], ElemTable = new() { [listed] = 0, [split] = 0, [wall] = 0 },
            Records = new() { [wall] = new ElementRecord { ElemId = wall } },
        };

        RvtFileReader.ParseBlocks(state, null);

        var row = ElementBuilder.CreateElemTableElement(wall, state.ElemTable[wall], state, []);
        Assert.Equal("OST_Walls", row.Category);
        Assert.Equal(leadingFrame, state.BlockClassInventory.ContainsKey(0x089A));
        Assert.False(state.BlockClassInventory.ContainsKey(0x077B));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void RecoveryDoesNotScanSplitKnownBlocksOrNonPartitionStreams(bool listed, bool partition)
    {
        const uint first = 713, nested = 724, imageSymbol = 0x089A;
        const uint nestedSize = 0x88;
        const int nestedStart = 23;
        var chunk = new byte[nestedStart + 16 + (int)nestedSize];
        WriteHeader(chunk, 0, first, 400, imageSymbol);
        WriteHeader(chunk, nestedStart, nested, nestedSize, imageSymbol);
        WriteWord(chunk, nestedStart + 16 + 0x80, 512);
        WriteWord(chunk, nestedStart + 16 + 0x84, nestedSize);
        var state = new ParsingState { AllKnownIds = [nested] };
        if (listed) state.AllKnownIds.Add(first);

        Assert.False(BlockParser.ParseChunk(chunk, state, recoverPartitionBlocks: partition));
        Assert.Empty(state.ImageSizes);
    }

    private static void WriteHeader(byte[] bytes, int start, uint owner, uint size, uint cls)
    {
        WriteWord(bytes, start, owner);
        WriteWord(bytes, start + 4, 0xEBABCDD5);
        WriteWord(bytes, start + 8, size);
        WriteWord(bytes, start + 12, cls);
    }

    private static void WriteWord(byte[] bytes, int start, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(start), value);
}
