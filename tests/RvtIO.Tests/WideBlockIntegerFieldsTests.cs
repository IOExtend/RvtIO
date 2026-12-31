using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Facts a block gives through identifiers that are eight bytes wide in a file of 64-bit identifiers: the pixel size of an image,
/// the integer built-in parameters of a wall and the base fields of an element. Blocks of a file with no layout of its own read as ever.</summary>
public class WideBlockIntegerFieldsTests
{
    // the class of an image symbol in the Revit 2022 table, and the tag this file gives it
    private const int ImageClass = 0x089A;
    private const ushort OwnImageTag = 0x0B9A;

    private static byte[] Bytes(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    private static byte[] U32(uint value) => BitConverter.GetBytes(value);

    private static byte[] Owner(int width, long value) => width == 8 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((uint)value);

    private static byte[] Wide(params long[] words) => Bytes([.. words.Select(BitConverter.GetBytes)]);

    /// <summary>[owner][hash][size][class word][size bytes][size], with the size of the image where the layout puts it and another one
    /// where the Revit 2022 layout puts it.</summary>
    private static byte[] ImageBlock(ushort tag, int shift)
    {
        int size = 0x88 + 52 + 8;
        var block = new byte[16 + size + 4];
        BitConverter.TryWriteBytes(block.AsSpan(0), 90u);
        BitConverter.TryWriteBytes(block.AsSpan(8), (uint)size);
        BitConverter.TryWriteBytes(block.AsSpan(12), (uint)tag);
        BitConverter.TryWriteBytes(block.AsSpan(16 + 0x80), 111);
        BitConverter.TryWriteBytes(block.AsSpan(16 + 0x84), 222);
        BitConverter.TryWriteBytes(block.AsSpan(16 + 0x80 + shift), 640);
        BitConverter.TryWriteBytes(block.AsSpan(16 + 0x84 + shift), 480);
        BitConverter.TryWriteBytes(block.AsSpan(16 + size), (uint)size);
        return block;
    }

    /// <summary>The 13 identifiers ahead of the size of an image are 4 bytes wider each in a file of 64-bit identifiers.</summary>
    [Theory]
    [InlineData(8, 52, 640, 480)]
    [InlineData(4, 0, 640, 480)]
    [InlineData(0, 0, 640, 480)]
    public void TheSizeOfAnImageIsReadBehindTheIdentifiersOfTheFile(int width, int shift, int expectedWidth, int expectedHeight)
    {
        // the block is a block of the file: its class tag is the file's own number; 2022 files carry the 2022 number
        var layout = width == 0 ? null : OwnLayoutScaffold.Layout(width, (ImageClass, OwnImageTag));
        byte[] block = ImageBlock(layout == null ? (ushort)ImageClass : OwnImageTag, shift);
        var viaBlock = new ParsingState();
        var viaPlanes = new ParsingState();
        using (layout == null ? null : TfBlockDeserializer.UseFile(layout, null))
        {
            Assert.True(BlockParser.ParseBlock(block, 0, 90, (uint)(block.Length - 20), false, viaBlock, false, []));
            BlockParser.CollectViewPlanes(block, viaPlanes, includeImages: true);
        }
        Assert.Equal((expectedWidth, expectedHeight), viaBlock.ImageSizes[90]);
        Assert.Equal((expectedWidth, expectedHeight), viaPlanes.ImageSizes[90]);
    }

    /// <summary>A block too short for the size behind the wider identifiers has no image size.</summary>
    [Fact]
    public void ABlockTooShortForTheWideLayoutGivesNoImageSize()
    {
        int size = 0x88 + 8;
        var block = new byte[16 + size + 4];
        BitConverter.TryWriteBytes(block.AsSpan(0), 90u);
        BitConverter.TryWriteBytes(block.AsSpan(8), (uint)size);
        BitConverter.TryWriteBytes(block.AsSpan(12), (uint)OwnImageTag);
        BitConverter.TryWriteBytes(block.AsSpan(16 + 0x80), 111);
        BitConverter.TryWriteBytes(block.AsSpan(16 + 0x84), 222);
        BitConverter.TryWriteBytes(block.AsSpan(16 + size), (uint)size);
        var state = new ParsingState();
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (ImageClass, OwnImageTag)), null))
        {
            BlockParser.ParseBlock(block, 0, 90, (uint)size, false, state, false, []);
            BlockParser.CollectViewPlanes(block, state, includeImages: true);
        }
        Assert.Empty(state.ImageSizes);
    }

    /// <summary>The integers behind the six identifiers of the anchor of a wall: an identifier is as wide as the file's.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void TheIntegerParametersOfAWallAreReadBehindTheAnchorOfTheFile(int width)
    {
        // [wall type][up to level][analytical surface][top plane][bottom plane][continuous footing], a word, then
        // version, sub wall grid, structural usage, key reference, cross section and the two flags
        byte[] block = Bytes(Owner(width, 500), Owner(width, 11), Owner(width, -9), Owner(width, -12), Owner(width, -12), Owner(width, -1),
            U32(0), U32(3), U32(0), U32(4), U32(2), U32(1), [0, 1], new byte[16]);
        var state = new ParsingState();
        state.Records[40] = new ElementRecord { ElemId = 40, CategoryId = -2000011 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(width), null))
            BlockParser.ExtractWallIntBipsFromBlock(block, 0, block.Length, 40, state.ElemBipInts, state.Records);
        var read = state.ElemBipInts[40];
        Assert.Equal((4, 2, 1, 1), (read[-1001119], read[-1001122], read[-1019100], read[-1001596]));
    }

    /// <summary>A wall of an older release has no cross section: the two flags follow the key reference, and no cross section is
    /// given a value.</summary>
    [Fact]
    public void TheIntegerParametersOfAWallWithoutACrossSectionAreReadWithoutIt()
    {
        const ushort wallTag = 0x0A62;
        byte[] block = Bytes(Owner(8, 500), Owner(8, 11), Owner(8, -9), Owner(8, -12), Owner(8, -12), Owner(8, -1),
            U32(0), U32(3), U32(0), U32(4), U32(2), [0, 1], new byte[24]);
        var state = new ParsingState();
        state.Records[40] = new ElementRecord { ElemId = 40, CategoryId = -2000011 };
        // the wall class of this file lists no m_wallCrossSection
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (362, wallTag)), null))
            BlockParser.ExtractWallIntBipsFromBlock(block, 0, block.Length, 40, state.ElemBipInts, state.Records);
        var read = state.ElemBipInts[40];
        Assert.Equal((4, 2, 1), (read[-1001119], read[-1001122], read[-1001596]));
        Assert.DoesNotContain(-1019100, read.Keys);
    }
    /// <summary>The Revit 2022 read: the six identifiers are 4 bytes each and nothing needs a layout of the file.</summary>
    [Fact]
    public void TheIntegerParametersOfAWallOfRevit2022AreReadWithoutALayout()
    {
        byte[] block = Bytes(Owner(4, 500), Owner(4, 11), Owner(4, -9), Owner(4, -12), Owner(4, -12), Owner(4, -1),
            U32(0), U32(3), U32(0), U32(4), U32(2), U32(1), [0, 1], new byte[16]);
        var state = new ParsingState();
        state.Records[40] = new ElementRecord { ElemId = 40, CategoryId = -2000011 };
        BlockParser.ExtractWallIntBipsFromBlock(block, 0, block.Length, 40, state.ElemBipInts, state.Records);
        Assert.Equal((4, 2, 1, 1), (state.ElemBipInts[40][-1001119], state.ElemBipInts[40][-1001122], state.ElemBipInts[40][-1019100],
            state.ElemBipInts[40][-1001596]));
    }

    /// <summary>The first eight bytes of an identifier are the id of the element; a candidate whose upper half is set is another
    /// element's, and its fields are not the element's own.</summary>
    [Fact]
    public void ABaseFieldAnchorOfAWideFileNeedsTheUpperHalfOfTheIdToBeZero()
    {
        // an element with the same low half but a larger identifier, then the element itself
        var block = Wide(0x1_0000_1267L, 12, 33, -1, -1, 14, -1, -1,
            4711, 15, 34, -1, -1, 16, -1, -4);
        var fields = new Dictionary<uint, BaseElementFields>();
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(8), null))
            BlockParser.ExtractBaseFieldsFromBlock(block, 0, block.Length, 4711, fields);
        var found = Assert.Single(fields).Value;
        Assert.Equal((15, 34, 16, -4), (found.AssocLevelId, found.FamId, found.CreatedPhaseId, found.BaseDesignOptionId));
    }

    /// <summary>An identifier above 32 bits has the local key of the file's identifier map, in every field behind the element's id.</summary>
    [Fact]
    public void AWideIdentifierOfABaseFieldIsGivenItsKeyOfTheDocument()
    {
        const long wideFamily = 0x1_0000_0005L;
        var ids = new ElementIdMap([new ElemTableLayout.Row(wideFamily, wideFamily, 0, 0, 0)]);
        int key = ids.Key(wideFamily);
        Assert.NotEqual(5, key);
        var block = Wide(4711, -1, wideFamily, -1, -1, 12, -1, -4);
        var fields = new Dictionary<uint, BaseElementFields>();
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(8), ids))
            BlockParser.ExtractBaseFieldsFromBlock(block, 0, block.Length, 4711, fields);
        Assert.Equal(key, Assert.Single(fields).Value.FamId);
    }
}
