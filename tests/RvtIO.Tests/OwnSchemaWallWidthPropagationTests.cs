using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Where a wall or a wall type of a file with its own schema gets its width from, and the order of the sources.</summary>
public class OwnSchemaWallWidthPropagationTests
{
    private const uint WallType = 10, Wall = 11;
    private const int WidthId = -1001000;

    private static ParsingState State(bool own)
    {
        var state = new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.Records[WallType] = new ElementRecord { ElemId = WallType, CategoryId = -2000011 };
        state.Records[Wall] = new ElementRecord { ElemId = Wall, CategoryId = -2000011 };
        return state;
    }

    private static void LinkWall(ParsingState state, int typeId)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["m_WallAttributesId"] = typeId;
        state.NativeParams[Wall] = native;
    }

    private static double? WidthOf(ParsingState state, uint id) =>
        state.ElemBipDoubles.TryGetValue(id, out var values) && values.TryGetValue(WidthId, out double width) ? width : null;

    [Fact]
    public void TheWidthAWallGaveBeatsTheStructureOfItsType()
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.WallTypeWidths[WallType] = 0.5;
        state.WallTypeWidthsFromWalls.Add(WallType);
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.5, WidthOf(state, Wall));
    }

    [Fact]
    public void TheStructureOfTheTypeBeatsItsLayerListAndTheScan()
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.WallTypeWidths[WallType] = 0.5;
        state.CompoundLayers[WallType] = [new() { ThicknessFt = 0.4 }];
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.9, WidthOf(state, Wall));
    }

    [Fact]
    public void TheLayerListOfTheTypeBeatsTheScanWhenTheStructureGivesNone()
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.WallTypeWidths[WallType] = 0.625;
        state.CompoundLayers[WallType] = [new() { ThicknessFt = 0.4 }, new() { ThicknessFt = 0.1 }];

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.5, WidthOf(state, Wall));
    }

    [Fact]
    public void ALayerListThatSumsToNothingFallsBackToTheScan()
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.WallTypeWidths[WallType] = 0.625;
        state.CompoundLayers[WallType] = [new() { ThicknessFt = 0 }];

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.625, WidthOf(state, Wall));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    public void ATypeThicknessThatIsNotPositiveIsNoWidth(double thickness)
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.BasicWallTypeThicknessFeet[WallType] = thickness;

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Null(WidthOf(state, Wall));
        Assert.Null(WidthOf(state, WallType));
    }

    [Fact]
    public void AWallTypeWithoutAScannedWidthTakesTheWidthOfItsOwnStructure()
    {
        var state = State(own: true);
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.9, WidthOf(state, WallType));
    }

    [Fact]
    public void AWallWithoutATypeLinkTakesTheWidthOfAReferencedWallType()
    {
        var state = State(own: true);
        state.WallTypeWidths[WallType] = 0.625;
        state.Records[Wall].EditFields().References.AddRange([WallType]);

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.625, WidthOf(state, Wall));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ATypeLinkThatNamesNoElementLeavesTheWidthToTheReferences(int link)
    {
        var state = State(own: true);
        LinkWall(state, link);
        state.WallTypeWidths[WallType] = 0.625;
        state.Records[Wall].EditFields().References.AddRange([WallType]);
        state.WallTypeWidths[unchecked((uint)link)] = 0.1; // the id a stray link would name

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.625, WidthOf(state, Wall));
    }

    [Fact]
    public void ALinkedTypeWithoutAnyWidthLeavesTheWidthToTheReferences()
    {
        var state = State(own: true);
        LinkWall(state, 999);
        state.WallTypeWidths[WallType] = 0.625;
        state.Records[Wall].EditFields().References.AddRange([WallType]);

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.625, WidthOf(state, Wall));
    }

    [Fact]
    public void TheWidthOfTheLinkedTypeIsNotReplacedByAReferencedOne()
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;
        state.WallTypeWidths[WallType] = 0.625;
        state.Records[Wall].EditFields().References.AddRange([WallType]);

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.9, WidthOf(state, Wall));
    }

    [Fact]
    public void AWidthAWallStoresIsNotTouched()
    {
        var state = State(own: true);
        LinkWall(state, (int)WallType);
        state.ElemBipDoubles[Wall] = new() { [WidthId] = 0.3 };
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.3, WidthOf(state, Wall));
    }

    [Fact]
    public void AScannedWidthAWallGaveIsNotReplacedByTheStructure()
    {
        var state = State(own: true);
        state.WallTypeWidths[WallType] = 0.625;
        state.ElemBipDoubles[WallType] = new() { [WidthId] = 0.625 };
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;
        state.WallTypeWidthsFromWalls.Add(WallType); // a wall gave this one: it stands

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.625, WidthOf(state, WallType));
    }

    [Fact]
    public void FileOfRevit2022_TakesTheWidthOfAReferencedTypeOnly()
    {
        var state = State(own: false);
        LinkWall(state, (int)WallType);
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;
        state.CompoundLayers[WallType] = [new() { ThicknessFt = 0.4 }];
        state.WallTypeWidths[WallType] = 0.625;
        state.Records[Wall].EditFields().References.AddRange([WallType]);

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Equal(0.625, WidthOf(state, Wall));
        Assert.Null(WidthOf(state, WallType));
    }

    [Fact]
    public void FileOfRevit2022_DoesNotUseTheWallTypeLinkOrTheStructure()
    {
        var state = State(own: false);
        LinkWall(state, (int)WallType);
        state.BasicWallTypeThicknessFeet[WallType] = 0.9;

        RvtFileReader.PropagateWallWidths(state, null);

        Assert.Null(WidthOf(state, Wall));
        Assert.Null(WidthOf(state, WallType));
    }
}
