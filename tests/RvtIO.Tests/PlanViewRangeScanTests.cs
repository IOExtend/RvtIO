using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The view range of a plan view sits in the deferred tail of the view's block, after a class the
/// structured walk cannot decode, so it is found by scanning for five doubles and five level ids.</summary>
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
