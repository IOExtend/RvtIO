using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Tests the view range's position in the deferred queue and the fallback scan for its two arrays.</summary>
public class PlanViewRangeScanTests
{
    private static readonly double[] Offsets = { 0.9843, 1.9685, -3.937, -5.9055, 0 };

    [Fact]
    public void Scan_FindsARecordWhoseLevelIdsComeInPairs()
    {
        // Level 2 of rst_basic: cut and top measured from one level, bottom and depth from another.
        byte[] block = Block(Offsets, new[] { 245423, 245423, 311, 311, -1 });

        Assert.True(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out var offsets, out var levelIds));

        Assert.Equal(Offsets, offsets);
        Assert.Equal(new[] { 245423, 245423, 311, 311, -1 }, levelIds);
    }

    [Fact]
    public void Scan_FindsARecordWithThreeEqualLevelIds()
    {
        byte[] block = Block(Offsets, new[] { 311, 311, 311, 515270, -1 });

        Assert.True(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out var offsets, out var levelIds));

        Assert.Equal(Offsets, offsets);
        Assert.Equal(new[] { 311, 311, 311, 515270, -1 }, levelIds);
    }

    [Fact]
    public void Scan_PrefersTheThreeEqualRecordOverAnEarlierPairRecord()
    {
        // The pair rule matches more byte patterns than the three-equal rule, so it only runs when that finds nothing.
        double[] later = { 3.937, 7.546, 0, 0, 0 };
        byte[] block = Block(Offsets, new[] { 245423, 245423, 311, 311, -1 }, later, new[] { 311, 311, 311, 311, -1 });

        Assert.True(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out var offsets, out var levelIds));

        Assert.Equal(later, offsets);
        Assert.Equal(new[] { 311, 311, 311, 311, -1 }, levelIds);
    }

    [Fact]
    public void Scan_SkipsAnEarlierPairOfNoneAndFlagLikeValues()
    {
        // rst_basic's views carry a flag block ahead of the record: zero doubles and [-1, -1, 0x01000000, 0x01000000, -1].
        double[] zeros = { 0, 0, 0, 0, 0 };
        byte[] block = Block(zeros, new[] { -1, -1, 16777216, 16777216, -1 },
            Offsets, new[] { 245423, 245423, 311, 311, -1 });

        Assert.True(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out var offsets, out var levelIds));

        Assert.Equal(Offsets, offsets);
        Assert.Equal(new[] { 245423, 245423, 311, 311, -1 }, levelIds);
    }

    /// <summary>A level whose identifier is above 32 bits is known by its local key; one the file does not name is no level.</summary>
    [Theory]
    [InlineData(4_294_967_419L, true)]
    [InlineData(4_294_967_420L, false)]
    public void Scan_FindsALevelWithAnIdentifierAbove32Bits(long level, bool found)
    {
        byte[] ids = [.. new[] { level, level, level, 311, -1 }.SelectMany(BitConverter.GetBytes)];
        byte[] block = Block(Offsets, Enumerable.Range(0, 10).Select(i => BitConverter.ToInt32(ids, 4 * i)).ToArray());
        var map = new ElementIdMap([new(4_294_967_419L, 4_294_967_419L, 0, 0, -1, 0)]);
        using var scope = TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(8), map);

        Assert.Equal(found, TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out _, out var levelIds));

        Assert.Equal(found ? [int.MaxValue, int.MaxValue, int.MaxValue, 311, -1] : [], levelIds);
    }

    [Theory]
    [InlineData(5, 6, 7, 8, 9)]            // plausible ids with no structure
    [InlineData(-1, -1, 7, 7, -1)]         // a pair of "none" is no level to measure from
    [InlineData(5, 5, 7, 8, -1)]           // one pair only
    [InlineData(5, 5, 7, 7, 9)]            // two pairs but the last id is not "none"
    [InlineData(5, 6, 6, 7, -1)]           // pairs at the wrong positions
    [InlineData(0, 0, 7, 7, -1)]           // zero is no element id
    public void Scan_RejectsLevelIdsThatAreNotARange(int a, int b, int c, int d, int e)
    {
        byte[] block = Block(Offsets, new[] { a, b, c, d, e });

        Assert.False(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out _, out _));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e9)]
    public void Scan_RejectsAPairRecordWithImplausibleOffsets(double bad)
    {
        double[] offsets = { 0.9843, bad, -3.937, -5.9055, 0 };
        byte[] block = Block(offsets, new[] { 245423, 245423, 311, 311, -1 });

        Assert.False(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block), out _, out _));
    }

    [Fact]
    public void Scan_RejectsABlockShorterThanItsHeaderClaims()
    {
        byte[] block = Block(Offsets, new[] { 245423, 245423, 311, 311, -1 });

        Assert.False(TfBlockDeserializer.TryScanPlanViewRange(block, 0, Size(block) + 64, out _, out _));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void StructuredViewWalkReadsTheRangeAfterLineworkOverrides(int rowCount, bool expected)
    {
        byte[] block = StructuredViewBlock(rowCount);

        var result = TfBlockDeserializer.ExtractParams(block, 0, Size(block), 1005);
        Assert.NotNull(result);
        if (expected)
        {
            Assert.Equal(Offsets, result.PlanViewRangeOffsets!);
            Assert.Equal(StructuredViewLevels, result.PlanViewRangeLevelIds!);
        }
        else Assert.Null(result.PlanViewRangeOffsets);
    }

    [Fact]
    public void ABrowserWorkerLeavesAPlanViewToTheReader()
    {
        byte[] block = StructuredViewBlock(0);

        byte[] answer = RvtFileReader.DecodeBrowserParameterBatch(BrowserBatch.Of(group: 3, block));

        // The answer has no place for a view range: it only names the owner for the reader to decode.
        Assert.Equal(BitConverter.GetBytes(~3), BrowserBatch.Records(answer));
    }

    private static readonly int[] StructuredViewLevels = [501, 501, 501, -1, -1];

    private static byte[] StructuredViewBlock(int rowCount)
    {
        const ushort viewClass = 1005;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(401);
        writer.Write(0);
        writer.Write(0);
        writer.Write(viewClass);
        foreach (var field in TfBlockDeserializer.SerializationFields(viewClass)!)
        {
            if (field is { Declaring: 108, Name: "m_pRetouchTable" }) Pointer(3435);
            else if (field is { Declaring: viewClass, Name: "m_pPlanViewRange2" }) Pointer(2974);
            else if (field is { Declaring: 37, Name: "m_id" }) writer.Write(401);
            else
            {
                int bytes = field.Mods is 80 or 81 or 96 ? 4 : (field.Cnt ?? 1) * (field.Type switch
                {
                    1 or 2 or 3 => 1,
                    7 or 10 or 13 => 8,
                    9 => 16,
                    _ => 4,
                });
                writer.Write(new byte[bytes]);
            }
        }
        writer.Write(rowCount);
        if (rowCount > 0)
        {
            writer.Write(1u);  // Pick: one ElemPick with one geometry tag.
            writer.Write(1u);
            writer.Write(14);
            writer.Write(400);
            writer.Write(1);
            writer.Write(-1);
            Pointer(970);
            writer.Write(-1);  // Pick owner.
            writer.Write(0);   // RetouchTableKey part.
            writer.Write(74);  // RetouchTableRec style.
            writer.Write(0u);  // Empty nested table.
        }
        writer.Write(73);
        writer.Write(75);
        writer.Write(true);
        foreach (double offset in Offsets) writer.Write(offset);
        foreach (int id in StructuredViewLevels) writer.Write(id);
        if (rowCount > 0) writer.Write(-1); // Deferred LinearSubPick.
        writer.Write(0);
        byte[] block = stream.ToArray();
        uint size = (uint)block.Length - 16;
        byte[] header = BitConverter.GetBytes(size);
        header.CopyTo(block, 8);
        header.CopyTo(block, block.Length - 4);
        return block;

        void Pointer(ushort tag)
        {
            writer.Write(uint.MaxValue);
            writer.Write(tag);
        }
    }

    private static uint Size(byte[] block) => BitConverter.ToUInt32(block, 8);

    /// <summary>A block: 14 header bytes (size at 8, class at 12), zero filler, each record as five doubles then five
    /// int32 ids, and the 8-byte tail Revit writes after the ids; the data size repeats in the last four bytes.</summary>
    private static byte[] Block(params object[] records)
    {
        var body = new List<byte>();
        body.AddRange(new byte[16]);
        for (int i = 0; i < records.Length; i += 2)
        {
            foreach (double value in (double[])records[i]) body.AddRange(BitConverter.GetBytes(value));
            foreach (int id in (int[])records[i + 1]) body.AddRange(BitConverter.GetBytes(id));
            body.AddRange(new byte[] { 4, 0, 0, 0, 0x0A, 2, 1, 1 });
        }
        uint dataSize = (uint)(14 + body.Count + 4 - 16);
        var block = new byte[16 + dataSize];
        BitConverter.GetBytes(dataSize).CopyTo(block, 8);
        BitConverter.GetBytes((ushort)1005).CopyTo(block, 12);
        body.CopyTo(block, 14);
        BitConverter.GetBytes(dataSize).CopyTo(block, block.Length - 4);
        return block;
    }
}
