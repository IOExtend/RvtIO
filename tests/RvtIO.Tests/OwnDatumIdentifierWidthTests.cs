using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnLayoutTestSupport;

namespace RvtIO.Tests;

/// <summary>The datum readers (the head of a level or grid type, the extents a view keeps for its datums) read the element identifiers
/// of the file with the width the file stores them in, and find the block by the class tag of the file.</summary>
public class OwnDatumIdentifierWidthTests
{
    private const int Owner = 100, View = 200, Datum = 300, Symbol = 102, LineCategory = 101;

    // the part of an identifier above the key: a reader that takes four bytes of it reads another value
    private const long High = 1L << 33;

    private static byte[] LevelHead(int width, int shift)
    {
        using var buffer = new MemoryStream();
        var writer = BeginElementBlock(buffer, width, Owner | High);
        writer.Write(0); // symbol info pointer
        writer.Write(Id(width, -1)); // render style
        writer.Write(Id(width, -1)); // preview element
        writer.Write(Id(width, 103 | High)); // font of the inline line and text attributes
        writer.Write(Id(width, LineCategory | High));
        writer.Write(new byte[7]);
        writer.Write(0.0);
        writer.Write(Id(width, 104)); // leader category
        writer.Write(0); // base elevation
        writer.Write(Id(width, Symbol | High));
        writer.Write(false);
        return EndElementBlock(buffer, writer, Owner, (ushort)(2301 + shift));
    }

    private static byte[] ExtentWithOneDatum(int width, int shift)
    {
        using var buffer = new MemoryStream();
        var writer = BeginElementBlock(buffer, width, Owner | High);
        foreach (double value in new double[] { 0, 0, -1 }) writer.Write(value);
        writer.Write(Id(width, View | High));
        writer.Write(1); // one extent
        writer.Write(Id(width, Datum | High));
        writer.Write(uint.MaxValue);
        writer.Write((ushort)(1054 + shift));
        // free and bubble ends, their 3D copies, the two end segment lengths
        foreach (double value in new double[] { 1, 2, 3, 4, 54.5, 65 }) writer.Write(value);
        writer.Write(Id(width, View | High));
        writer.Write((byte)1);
        writer.Write(0); // no bubble leader
        writer.Write(0); // no free end leader
        return EndElementBlock(buffer, writer, Owner, (ushort)(1471 + shift));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(8, 0)]
    [InlineData(8, 5000)]
    public void TheHeadOfALevelTypeHasTheIdentifierWidthAndClassTagOfTheFile(int width, int shift)
    {
        var shipped = Shipped();
        byte[] block = LevelHead(width, shift);
        uint size = BitConverter.ToUInt32(block, 8);

        TfBlockDeserializer.DatumHead? head;
        using (UseFile(shift == 0 ? shipped : Renumbered(shipped, shift), width, shipped))
            head = TfBlockDeserializer.ExtractDatumHead(block, 0, size, 2301);

        Assert.NotNull(head);
        Assert.Equal((Symbol, LineCategory), (head.SymbolId, head.LevelLineCategory));
    }

    [Fact]
    public void TheHeadOfALevelTypeOfAWideFileIsNoHeadForAReaderOfFourByteIdentifiers()
    {
        byte[] block = LevelHead(8, 0);
        // read as Revit 2022 stores a block, the bytes do not fit the fields
        Assert.Null(TfBlockDeserializer.ExtractDatumHead(block, 0, BitConverter.ToUInt32(block, 8), 2301));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(8, 0)]
    [InlineData(8, 5000)]
    public void TheExtentsOfAViewKeepTheDatumByTheIdentifierOfTheFile(int width, int shift)
    {
        var shipped = Shipped();
        byte[] block = ExtentWithOneDatum(width, shift);
        uint size = BitConverter.ToUInt32(block, 8);

        TfBlockDeserializer.ViewDatumExtents? extents;
        using (UseFile(shift == 0 ? shipped : Renumbered(shipped, shift), width, shipped))
            extents = TfBlockDeserializer.ExtractViewDatumExtents(block, 0, size, 1471);

        Assert.NotNull(extents);
        Assert.Equal(View, extents.ViewId);
        var datum = Assert.Single(extents.Datums);
        Assert.Equal(Datum, datum.Key);
        Assert.Equal((54.5, 65d), datum.Value.EndSegmentLengths);
        Assert.Equal(1, datum.Value.Overrides);
    }
}
