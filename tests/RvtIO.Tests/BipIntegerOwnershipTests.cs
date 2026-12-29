using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class BipIntegerOwnershipTests
{
    private const uint Pipe = 100, Fitting = 101, SecondFitting = 102, Wall = 200, SecondWall = 201;
    private const int TypeParam = -1002050, FamilyAndTypeParam = -1002052, WallUsage = -1001119;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoredIntegersStayOnTheirOwnElementInAnyRecordOrder(bool reversed)
    {
        var state = new ParsingState();
        var records = new (uint Id, int Category, uint[] References)[]
        {
            // The pipe names two fittings of another category and the second wall names the first one; none of them
            // says the value is inherited.
            (Pipe, -2008044, reversed ? [SecondFitting, Fitting] : [Fitting, SecondFitting]),
            (Fitting, -2008049, []),
            (SecondFitting, -2008049, []),
            (Wall, -2000011, []),
            (SecondWall, -2000011, [Wall]),
        };
        if (reversed) Array.Reverse(records);
        foreach (var (id, category, references) in records)
            state.Records[id] = new ElementRecord { ElemId = id, CategoryId = category, References = [.. references] };
        // Each body names the parameters and none of them stores a value there.
        foreach (uint id in new[] { Pipe, Fitting, SecondFitting })
            state.Records[id].EditFields().BipParams = [new(TypeParam, "ELEM_TYPE_PARAM", 4, -1), new(FamilyAndTypeParam, "ELEM_FAMILY_AND_TYPE_PARAM", 4, -1)];
        foreach (uint id in new[] { Wall, SecondWall })
            state.Records[id].EditFields().BipParams = [new(WallUsage, "WALL_STRUCTURAL_USAGE_PARAM", 4, -1)];
        state.ElemBipInts[Fitting] = new() { [TypeParam] = 70000, [FamilyAndTypeParam] = 70000 };
        state.ElemBipInts[SecondFitting] = new() { [TypeParam] = 80000, [FamilyAndTypeParam] = 80000 };
        state.ElemBipInts[Wall] = new() { [WallUsage] = 3 };

        var info = new RevitFileInfo();
        var scratch = new HashSet<int>();
        foreach (uint id in new[] { Pipe, Fitting, SecondFitting, Wall, SecondWall })
            ElementBuilder.BuildElemTableElement(id, 0, state, info, scratch);

        var pipe = info.Elements[0].Parameters.Where(p => p.Id is TypeParam or FamilyAndTypeParam).ToList();
        Assert.Equal(2, pipe.Count);
        Assert.DoesNotContain(info.Elements[0].Parameters, p => p.Value is 70000 or 80000);
        Assert.All(pipe, p => Assert.True(p.HasNoRevitValue));
        Assert.Equal(70000, Assert.Single(info.Elements[1].Parameters, p => p.Id == TypeParam).Value);
        Assert.Equal(80000, Assert.Single(info.Elements[2].Parameters, p => p.Id == FamilyAndTypeParam).Value);
        Assert.Equal(3, Assert.Single(info.Elements[3].Parameters, p => p.Id == WallUsage).Value);
        Assert.Equal(-1, Assert.Single(info.Elements[4].Parameters, p => p.Id == WallUsage).Value);
    }
}
