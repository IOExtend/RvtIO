using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class WallWidthExtractorTests
{
    [Theory]
    [InlineData(false, true, true, false, false, false)]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(false, false, true, false, false, true)]
    [InlineData(false, true, false, false, false, true)]
    [InlineData(false, true, true, true, false, true)]
    [InlineData(false, true, true, false, true, true)]
    public void OnlyWideSceneRecordsWithoutBlockConsumersSkipInheritedDoubles(bool provenance, bool source,
        bool wide, bool r22, bool overlap, bool inherited)
    {
        var state = new ParsingState
        {
            KeepExportProvenance = provenance,
            ReadSourceSceneGeometry = source,
            WideSchema = wide ? new FileSchema(new SchemaDocument()) : null,
            R22View = r22,
        };
        state.ElemBipDoubles[10] = new() { [-1001105] = 8 };
        state.WallTypeWidths[12] = 0.75;
        state.Records[20] = new ElementRecord { References = [10, 12], CategoryId = -2000011 };
        state.Records[21] = new ElementRecord { References = [20] };
        state.ElemBipDoubles[30] = new() { [-1001000] = 0.5 };
        state.BlockOnlyIds.Add(30);
        if (overlap) state.BlockOnlyIds.Add(21);

        RvtFileReader.PrePropagateBipDoubles(state, null);

        Assert.Equal(inherited, state.ElemBipDoubles.ContainsKey(20));
        Assert.Equal(inherited, state.ElemBipDoubles.ContainsKey(21));
        if (inherited)
        {
            Assert.Equal(0.75, state.ElemBipDoubles[20][-1001000]);
            Assert.Equal(8.0, state.ElemBipDoubles[21][-1001105]);
        }
        var file = new Model.RevitFileInfo();
        ElementBuilder.BuildBlockOnlyElement(30, state, file);
        var parameter = Assert.Single(Assert.Single(file.Elements).Parameters, p => p.Id == -1001000);
        Assert.Equal(0.5, parameter.Value);
    }

    [Fact]
    public void InheritedDoublesShareTheFilteredSnapshotAndKeepWallWidthsLocal()
    {
        var state = new ParsingState();
        state.ElemBipDoubles[10] = new() { [20] = 42, [-1001105] = 8 };
        state.ElemBipDoubles[11] = new() { [-1001105] = 9, [-1001001] = 6 };
        state.WallTypeWidths[12] = 0.75;
        state.Records[20] = new ElementRecord { References = [10, 12], CategoryId = -2000011 };
        state.Records[21] = new ElementRecord { References = [20] };
        state.Records[22] = new ElementRecord { References = [10] };
        state.Records[23] = new ElementRecord { References = [10, 11] };

        RvtFileReader.PrePropagateBipDoubles(state, null);

        var inherited = state.ElemBipDoubles[21];
        Assert.Single(inherited);
        Assert.Equal(8.0, inherited[-1001105]);
        Assert.Same(inherited, state.ElemBipDoubles[22]);
        Assert.Equal(0.75, state.ElemBipDoubles[20][-1001000]);
        Assert.Equal(8.0, state.ElemBipDoubles[23][-1001105]);
        Assert.Equal(6.0, state.ElemBipDoubles[23][-1001001]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Extract_KeepsFirstOrderedBlockGridBeforeRecordFallback(bool storeInScratch)
    {
        using var stream = new CountingReadStream();
        var scratch = storeInScratch ? new PartitionChunks.Backing(stream) : null;
        var state = new ParsingState();
        state.Records[420] = new ElementRecord { CategoryId = -2000011, Body = Grid(1.5) };
        state.Records[421] = new ElementRecord { CategoryId = -2000011, Body = Grid(2) };
        state.Records[422] = new ElementRecord { CategoryId = -2000011, Body = Grid(3) };
        state.ElemBipDoubles[422] = new() { [-1001105] = 9 };
        var nonRecord = new PartitionChunks(scratch);
        nonRecord.Add(Block(420, 0.5));
        nonRecord.Add(Block(422, 1.75));
        var record = new PartitionChunks(scratch);
        record.Add(Block(420, 1));
        state.NonRecordChunks = nonRecord;
        state.RecordChunks = record;

        WallWidthExtractor.Extract(state);

        Assert.Equal(0.5, state.WallTypeWidths[420]);
        Assert.Equal(0.5, state.ElemBipDoubles[420][-1001000]);
        Assert.Equal(2.0, state.WallTypeWidths[421]);
        Assert.False(state.WallTypeWidths.ContainsKey(422));
        if (storeInScratch)
        {
            Assert.Equal(3, stream.ReadCount);
            Assert.Equal(64, nonRecord[0].Length);
            Assert.Equal(4, stream.ReadCount);
        }
    }

    [Fact]
    public void Extract_DoesNotReadBlocksWithoutWallOwners()
    {
        using var stream = new CountingReadStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(stream));
        chunks.Add(Block(420, 0.5));
        var state = new ParsingState { NonRecordChunks = chunks, RecordChunks = chunks };
        state.Records[420] = new ElementRecord { CategoryId = -2000032 };
        state.WallTypeWidths[421] = 0.75;

        WallWidthExtractor.Extract(state);

        Assert.Equal(0, stream.ReadCount);
        Assert.False(state.WallTypeWidths.ContainsKey(420));
        Assert.Equal(0.75, state.ElemBipDoubles[421][-1001000]);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(81)]
    public void Extract_FindsAnUnalignedGridBlockAfterOversizedHeaders(int offset)
    {
        const uint owner = 0x7FCCCCCC;
        const int bodyLength = 65_584;
        byte[] chunk = new byte[offset + 16 + bodyLength];
        Array.Fill(chunk, (byte)0xFF);
        BitConverter.GetBytes(owner).CopyTo(chunk, offset);
        BitConverter.GetBytes(bodyLength).CopyTo(chunk, offset + 8);
        Grid(0.75).CopyTo(chunk, offset + 16);
        var state = new ParsingState { NonRecordChunks = [chunk] };
        state.Records[owner] = new ElementRecord { CategoryId = -2000011 };

        WallWidthExtractor.Extract(state);

        Assert.Equal(0.75, state.WallTypeWidths[owner]);
        Assert.Equal(0.75, state.ElemBipDoubles[owner][-1001000]);
    }

    [Fact]
    public void Extract_FollowsZeroOwnersAndSkipsThePayloadOfARecord()
    {
        const int zeros = 128;
        const uint owner = 420;
        byte[] disguisedBlock = Block(owner, 3);
        byte[] actualBlock = Block(owner, 1.25);
        byte[] chunk = new byte[zeros + 12 + disguisedBlock.Length + actualBlock.Length];
        BitConverter.GetBytes(12u).CopyTo(chunk, zeros);
        BitConverter.GetBytes(disguisedBlock.Length).CopyTo(chunk, zeros + 4);
        BitConverter.GetBytes(0xFFFF053Cu).CopyTo(chunk, zeros + 8);
        disguisedBlock.CopyTo(chunk, zeros + 12);
        actualBlock.CopyTo(chunk, zeros + 12 + disguisedBlock.Length);
        var state = new ParsingState { NonRecordChunks = [chunk] };
        state.Records[owner] = new ElementRecord { CategoryId = -2000011 };

        WallWidthExtractor.Extract(state);

        Assert.Equal(1.25, state.WallTypeWidths[owner]);
    }

    [Fact]
    public void Extract_FindsTheNearestEligiblePreviewWithoutReadingTheChunkTwice()
    {
        const uint firstType = 420, secondType = 421, firstPreview = 201, secondPreview = 202;
        var bytes = new byte[520];
        Array.Fill(bytes, (byte)0xff);
        BitConverter.GetBytes(firstPreview).CopyTo(bytes, 101);
        BitConverter.GetBytes(secondPreview).CopyTo(bytes, 111);
        BitConverter.GetBytes(firstPreview).CopyTo(bytes, 125); // Less than 300 bytes before the grid.
        Grid(0.75).CopyTo(bytes, 420);
        var chunks = new CountingChunks(bytes);
        var state = new ParsingState { Chunks = chunks, NonRecordChunks = [Block(secondType, 1.25)] };
        state.ElemTable[firstType] = state.ElemTable[secondType] = 521;
        state.ElemTable[firstPreview] = state.ElemTable[secondPreview] = 520;
        state.Records[firstType] = new ElementRecord { CategoryId = -2000011, References = [firstPreview] };
        state.Records[secondType] = new ElementRecord { CategoryId = -2000011, References = [secondPreview] };

        WallWidthExtractor.Extract(state);

        Assert.Equal(1, chunks.Reads);
        Assert.Equal(0.75, state.WallTypeWidths[secondType]);
        Assert.Equal(0.75, state.ElemBipDoubles[secondType][-1001000]);
        Assert.False(state.WallTypeWidths.ContainsKey(firstType));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public void Extract_WallWidthAnchorMustBeAlignedAndFirstAlignedAnchorWins(int firstOffset, bool found)
    {
        const uint owner = 420;
        const int type = 430;
        var bytes = new byte[16 + 104];
        BitConverter.GetBytes(owner).CopyTo(bytes, 0);
        BitConverter.GetBytes(bytes.Length - 16).CopyTo(bytes, 8);
        BitConverter.GetBytes(0xFFFF0000u).CopyTo(bytes, 12);
        WriteAnchor(firstOffset);
        BitConverter.GetBytes(0.5).CopyTo(bytes, 16 + 48);
        WriteAnchor(64);
        var state = new ParsingState { NonRecordChunks = [bytes] };
        state.Records[owner] = new ElementRecord { CategoryId = -2000011 };

        WallWidthExtractor.Extract(state);

        Assert.Equal(found, state.WallTypeWidths.TryGetValue(type, out double width));
        if (found)
        {
            Assert.Equal(1.0, width);
            Assert.Equal(1.0, state.ElemBipDoubles[owner][-1001000]);
        }

        void WriteAnchor(int start)
        {
            int[] values = [type, 17, -9, -9, -9, -1];
            for (int i = 0; i < values.Length; i++)
                BitConverter.GetBytes(values[i]).CopyTo(bytes, 16 + start + i * sizeof(int));
        }
    }

    [Fact]
    public void FindPreviews_MatchesEveryAlignmentAndTheLastPossibleStartInOrder()
    {
        var bytes = new byte[103];
        new Random(5871).NextBytes(bytes);
        const uint low = 0x80001130, high = 0xfedcba97;
        var previews = new Dictionary<uint, uint> { [low] = 501, [high] = 502 };
        int[] offsets = [0, 5, 14, 23, 56, 81, bytes.Length - 4];
        for (int i = 0; i < offsets.Length; i++)
            BitConverter.GetBytes(i % 2 == 0 ? low : high).CopyTo(bytes, offsets[i]);
        var expected = new List<(int Offset, uint WallType)>();
        for (int offset = 0; offset <= bytes.Length - sizeof(uint); offset++)
            if (previews.TryGetValue(BitConverter.ToUInt32(bytes, offset), out uint wallType))
                expected.Add((offset, wallType));
        var actual = new List<(int Offset, uint WallType)>();

        WallWidthExtractor.FindPreviews(bytes, previews, low, high, actual);

        Assert.Equal(expected, actual);
        Assert.All(offsets, offset => Assert.Contains(actual, match => match.Offset == offset));
    }

    [Fact]
    public void TryScanGrid_PreservesTheStartBoundaryAndTheTrailingRowsOfABlock()
    {
        const int offset = 21;
        var bytes = new byte[180];
        Array.Fill(bytes, (byte)0xff);
        Grid(0.5).CopyTo(bytes, offset);
        BitConverter.GetBytes(0.75).CopyTo(bytes, offset + 48);
        Grid(4.5).CopyTo(bytes, 101);
        int next = 0;
        Assert.False(WallWidthExtractor.TryScanGrid(bytes, offset + 47, ref next, out _));
        next = 0;
        Assert.True(WallWidthExtractor.TryScanGrid(bytes, offset + 48, ref next, out var first));
        Assert.Equal((offset, 0.75, 3), first);
        Assert.Equal(offset + 72, next);
        Assert.True(WallWidthExtractor.TryScanGrid(bytes, bytes.Length, ref next, out var second));
        Assert.Equal((101, 4.5, 2), second);
        Assert.False(WallWidthExtractor.TryScanGrid(bytes, bytes.Length, ref next, out _));
    }

    private sealed class CountingChunks(byte[] bytes) : IReadOnlyList<byte[]>
    {
        internal int Reads { get; private set; }
        public int Count => 1;
        public byte[] this[int index]
        {
            get
            {
                Assert.Equal(0, index);
                Reads++;
                return bytes;
            }
        }

        public IEnumerator<byte[]> GetEnumerator() { yield return this[0]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CountingReadStream : MemoryStream
    {
        public int ReadCount { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            ReadCount++;
            return base.Read(buffer);
        }
    }

    private static byte[] Grid(double width)
    {
        var grid = new byte[48];
        BitConverter.GetBytes(width).CopyTo(grid, 24);
        return grid;
    }

    private static byte[] Block(uint id, double width)
    {
        var block = new byte[64];
        BitConverter.GetBytes(id).CopyTo(block, 0);
        BitConverter.GetBytes(48u).CopyTo(block, 8);
        Grid(width).CopyTo(block, 16);
        return block;
    }
}
