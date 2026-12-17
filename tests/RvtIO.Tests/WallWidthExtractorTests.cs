using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class WallWidthExtractorTests
{
    [Fact]
    public void Extract_KeepsFirstOrderedBlockGridBeforeRecordFallback()
    {
        var state = new ParsingState();
        state.Records[420] = new ElementRecord { CategoryId = -2000011, Body = Grid(1.5) };
        state.Records[421] = new ElementRecord { CategoryId = -2000011, Body = Grid(2) };
        state.Records[422] = new ElementRecord { CategoryId = -2000011, Body = Grid(3) };
        state.ElemBipDoubles[422] = new() { [-1001105] = 9 };
        state.NonRecordChunks.Add(Block(420, 0.5));
        state.RecordChunks.Add(Block(420, 1));

        WallWidthExtractor.Extract(state);

        Assert.Equal(0.5, state.WallTypeWidths[420]);
        Assert.Equal(0.5, state.ElemBipDoubles[420][-1001000]);
        Assert.Equal(2.0, state.WallTypeWidths[421]);
        Assert.False(state.WallTypeWidths.ContainsKey(422));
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
