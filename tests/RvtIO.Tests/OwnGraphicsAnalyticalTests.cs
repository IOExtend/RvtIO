using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnGraphicsLayouts;

namespace RvtIO.Tests;

/// <summary>The display segment of an analytical member read from a file with its own class schema: the style is the category of
/// the GInfo and the flags follow it, wherever and as wide as the file stores them.</summary>
public class OwnGraphicsAnalyticalTests
{
    private const long HighHalf = 0x1_0000_0000L;

    private static byte[] MemberBlock(int width, bool categoryFirst, bool wideElementType = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, categoryFirst);
        long high = width == 8 ? HighHalf : 0;
        Open(writer, 40);
        wire.Info(40, 0, -1L, 0x00088004u);
        writer.Write(1);
        wire.Pointer(3, 2009);
        wire.Doubles(12);
        if (wideElementType) writer.Write(0L);
        else writer.Write(0);
        writer.Write(0);

        wire.Info(-1, 0, -1L, 0x00088004u);
        writer.Write(2);
        wire.Pointer(4, 1736);
        wire.Pointer(5, 1736);
        Line(1, 71, 0x01088224u, 0, 4);
        Line(2, 72, 0x01088004u, 1, 3);
        return Close(stream, writer);

        void Line(int tag, int style, uint flags, double start, double end)
        {
            wire.Info(tag, 0, high | style, flags);
            foreach (double value in new[] { start, end, 0d, 2d, 0d, 1d, 0d, 0d }) writer.Write(value);
        }
    }

    [Theory]
    [InlineData(4, false, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, true)]
    [InlineData(8, false, true)]
    [InlineData(8, true, true)]
    public void TheColoredDisplaySegmentIsFoundByTheStyleAndFlagsWhereTheFileStoresThem(int width, bool categoryFirst, bool viewed)
    {
        byte[] bytes = MemberBlock(width, categoryFirst);
        var layout = categoryFirst ? Layout(width, 0, CategoryFirst) : Layout(width);
        using var scope = viewed ? TfBlockDeserializer.UseFile(layout, null) : null;

        var lines = GRepParserV2.ReadAnalyticalMemberGraphics(bytes, 0, BitConverter.ToUInt32(bytes, 8));

        var line = Assert.Single(lines!);
        Assert.Equal(72, line.StyleId);
        Assert.Equal(new double[] { 1, 2, 0 }, line.Start);
        Assert.Equal(new double[] { 3, 2, 0 }, line.End);
    }

    [Fact]
    public void AFieldRevit2022StoresInFourBytesAndTheFileInEightIsSkippedWhole()
    {
        byte[] bytes = MemberBlock(8, false, wideElementType: true);
        using var scope = TfBlockDeserializer.UseFile(Layout(8, 0, Replaces(2008, "m_gElemType", StoredField("m_gElemType64", 11))), null);

        var line = Assert.Single(GRepParserV2.ReadAnalyticalMemberGraphics(bytes, 0, BitConverter.ToUInt32(bytes, 8))!);
        Assert.Equal(72, line.StyleId);
    }

    [Fact]
    public void ATruncatedBlockOfAWideFileGivesNoSegment()
    {
        byte[] bytes = MemberBlock(8, false);
        using var scope = TfBlockDeserializer.UseFile(Layout(8), null);

        Assert.Null(GRepParserV2.ReadAnalyticalMemberGraphics(bytes[..^10], 0, BitConverter.ToUInt32(bytes, 8)));
    }
}
