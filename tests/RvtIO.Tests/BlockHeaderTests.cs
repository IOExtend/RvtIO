using System.Buffers.Binary;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The offsets of a partition block for an element identifier of 4 and of 8 bytes (<see cref="BlockHeader"/>).</summary>
public class BlockHeaderTests
{
    // [owner:W][adler:4][size:4][class:2][fields][size:4]
    private static byte[] Block(int width, ushort classId, int fieldBytes, uint? footer = null)
    {
        uint size = (uint)(2 + fieldBytes);
        var data = new byte[width + 8 + (int)size + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0xABCD);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(width + 4), size);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(width + 8), classId);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(data.Length - 4), footer ?? size);
        return data;
    }

    [Theory]
    [InlineData(4, 8, 12, 14, 16)]
    [InlineData(8, 12, 16, 18, 20)]
    public void OffsetsFollowTheIdWidth(int width, int size, int cls, int fields, int minimum)
    {
        var header = BlockHeader.ForWidth(width)!.Value;
        Assert.Equal(size, header.SizeOffset);
        Assert.Equal(cls, header.ClassOffset);
        Assert.Equal(fields, header.FieldsOffset);
        Assert.Equal(minimum, header.MinimumLength);
        Assert.Equal(minimum + 10L, header.Length(10));
    }

    [Fact]
    public void OnlyWidthsOfFourAndEightHaveAHeader()
    {
        Assert.Null(BlockHeader.ForWidth(0));
        Assert.Null(BlockHeader.ForWidth(6));
        Assert.Equal(4, BlockHeader.Narrow.Width);
        Assert.Equal(8, BlockHeader.Wide.Width);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void AWellFormedBlockIsRecognisedAtAnyStart(int width)
    {
        var header = BlockHeader.ForWidth(width)!.Value;
        var block = Block(width, 1794, 6);
        var data = new byte[7 + block.Length + 3];
        block.CopyTo(data, 7);
        Assert.True(header.IsBlock(data, 7, 8, 1794, out int fieldsEnd));
        Assert.Equal(7 + width + 8 + 8, fieldsEnd);
        Assert.Equal(7 + block.Length, header.End(7, 8));
        Assert.Equal(1794, header.ClassTag(data, 7));
        Assert.Equal(8u, header.Size(data, 7));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ABlockWithAnotherClassSizeOrFooterIsRefused(int width)
    {
        var header = BlockHeader.ForWidth(width)!.Value;
        var block = Block(width, 1794, 6);
        Assert.False(header.IsBlock(block, 0, 8, 1795, out _));
        Assert.False(header.IsBlock(block, 0, 9, 1794, out _));
        Assert.False(header.IsBlock(Block(width, 1794, 6, footer: 9), 0, 8, 1794, out _));
        Assert.False(header.IsBlock(block, -1, 8, 1794, out _));
        Assert.False(header.IsBlock(block, block.Length - 3, 8, 1794, out _));
        Assert.False(header.IsBlock(block[..^1], 0, 8, 1794, out _));
        Assert.False(header.IsBlock(block, 0, 3, 1794, out _));
        Assert.False(header.IsBlock(block, 0, uint.MaxValue, 1794, out _));
    }

    [Fact]
    public void ABlockOfOneWidthIsNotABlockOfTheOther()
    {
        var block = Block(8, 1794, 6);
        Assert.False(BlockHeader.Narrow.IsBlock(block, 0, 8, 1794, out _));
    }
}
