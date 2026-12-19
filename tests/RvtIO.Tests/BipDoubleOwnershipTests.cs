using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class BipDoubleOwnershipTests
{
    private const uint View = 100, SecondView = 101, Wall = 200, WallType = 300;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoredDoublesStayOnTheirOwnElementInAnyRecordOrder(bool reversed)
    {
        var state = new ParsingState();
        var records = new (uint Id, int Category, uint[] References)[]
        {
            (SecondView, -2000279, [View]),
            (View, -2000279, [Wall]),
            (Wall, -2000011, [WallType]),
            (WallType, -2000011, []),
        };
        if (reversed) Array.Reverse(records);
        foreach (var (id, category, references) in records)
            state.Records[id] = new ElementRecord { ElemId = id, CategoryId = category, References = [.. references] };
        // Both views name the height in their own bodies, one with the parameter's name resolved and one without,
        // and neither stores a value for it.
        state.Records[View].EditFields().BipParams = [new(-1001105, "WALL_USER_HEIGHT_PARAM", 4, -1)];
        state.Records[SecondView].EditFields().BipParams = [new(-1001105, null, 4, -1)];
        state.ElemBipDoubles[Wall] = new() { [-1001105] = 10, [-1007102] = 3 };
        state.WallTypeWidths[WallType] = 0.5;

        RvtFileReader.PropagateWallWidths(state, null);
        var info = new RevitFileInfo();
        var scratch = new HashSet<int>();
        foreach (uint id in new[] { View, SecondView, Wall })
            ElementBuilder.BuildElemTableElement(id, 0, state, info, scratch);

        foreach (var view in info.Elements.Take(2))
            Assert.DoesNotContain(view.Parameters, p => p.Value is double);
        var wall = info.Elements[2].Parameters;
        Assert.Equal(10.0, Assert.Single(wall, p => p.Id == -1001105).Value);
        Assert.Equal(3.0, Assert.Single(wall, p => p.Id == -1007102).Value);
        Assert.Equal(0.5, Assert.Single(wall, p => p.Id == -1001000).Value);
    }
}
