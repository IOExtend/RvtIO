using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The width of a wall type in a file read by its own schema is the one its own structure gives, not the one a byte scan of the
/// type's block matched.</summary>
public class OwnSchemaWallTypeWidthTests
{
    private const uint WallType = 10, Wall = 11;
    private const int WidthId = -1001000;

    private static ParsingState State(bool own, double? scanned, double? structure)
    {
        var state = new ParsingState { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.Records[WallType] = new ElementRecord { ElemId = WallType, CategoryId = -2000011 };
        state.Records[Wall] = new ElementRecord { ElemId = Wall, CategoryId = -2000011 };
        if (scanned is double width)
        {
            state.WallTypeWidths[WallType] = width;
            state.ElemBipDoubles[WallType] = new() { [WidthId] = width };
        }
        if (structure is double own2) state.BasicWallTypeThicknessFeet[WallType] = own2;
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["m_WallAttributesId"] = (int)WallType;
        state.NativeParams[Wall] = native;
        return state;
    }

    [Fact]
    public void ScannedWidth_GivesWayToTheWidthOfTheStructure()
    {
        var state = State(own: true, scanned: 0.625, structure: 0.9514);
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(0.9514, state.ElemBipDoubles[WallType][WidthId]);
        Assert.Equal(0.9514, state.WallTypeWidths[WallType]);
        Assert.Equal(0.9514, state.ElemBipDoubles[Wall][WidthId]);
    }

    [Fact]
    public void ScannedWidth_StaysWhenTheStructureGivesNone()
    {
        var state = State(own: true, scanned: 0.625, structure: null);
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(0.625, state.ElemBipDoubles[WallType][WidthId]);
    }

    [Fact]
    public void StoredWidth_IsNotReplaced()
    {
        var state = State(own: true, scanned: 0.625, structure: 0.9514);
        state.ElemBipDoubles[WallType][WidthId] = 0.5; // a value that is not the scan's
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(0.5, state.ElemBipDoubles[WallType][WidthId]);
    }

    /// <summary>A wall gives its type twice the offset of its key reference, when its block starts like those the 2022 read takes.</summary>
    [Theory]
    [InlineData(0xFFFF0163u, 0.5, -1, 1.0)]
    [InlineData(0x00000163u, 0.5, -1, null)]
    [InlineData(0xFFFF0163u, -0.5, -1, null)]
    [InlineData(0xFFFF0163u, 0.5, 77, null)]
    public void AWallGivesTheWidthOfItsType(uint classWord, double offset, int footing, double? expected)
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        state.Records[Wall] = new ElementRecord { ElemId = Wall, CategoryId = -2000011 };
        var native = new TfBlockDeserializer.NativeParams();
        native.DoubleFields["m_keyRefOffset"] = offset;
        foreach (var (name, value) in new[] { ("m_WallAttributesId", (int)WallType), ("m_upToLevelId", -1), ("m_analyticalProjectionSurfaceId", -1),
            ("m_analyticalTopPlane", -1), ("m_analyticalBottomPlane", -1), ("m_contFootingId", footing) })
            native.Fields[name] = value;
        state.NativeParams[Wall] = native;
        byte[] block = new byte[16 + 64];
        BitConverter.TryWriteBytes(block.AsSpan(0), Wall);
        BitConverter.TryWriteBytes(block.AsSpan(8), 64u);
        BitConverter.TryWriteBytes(block.AsSpan(12), classWord);
        state.NonRecordChunks = [block];
        WallWidthExtractor.Extract(state);
        Assert.Equal(expected, state.WallTypeWidths.TryGetValue(WallType, out double width) ? width : null);
        Assert.Equal(expected.HasValue, state.WallTypeWidthsFromWalls.Contains(WallType));
    }

    /// <summary>A boundary of the grid left of the origin counts for the thickness; the width is what a wall gave, else the grid from the origin.</summary>
    [Theory]
    [InlineData(1.0, true, 1.0)]
    [InlineData(0.5, true, 0.5)]
    [InlineData(0.5, false, 0.75)]
    public void GridLeftOfTheOrigin_CountsForTheThicknessOnly(double scanned, bool fromWall, double expectedWidth)
    {
        var state = State(own: true, scanned, structure: 1.0);
        if (fromWall) state.WallTypeWidthsFromWalls.Add(WallType);
        state.WallTypeLayerGridWidthFeet[WallType] = 0.75;
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(expectedWidth, state.ElemBipDoubles[WallType][WidthId]);
        Assert.Equal(expectedWidth, state.ElemBipDoubles[Wall][WidthId]);
        Assert.Equal(1.0, state.BasicWallTypeThicknessFeet[WallType]);
    }

    [Fact]
    public void WallWithoutTypeWidth_TakesTheFirstReferencedTypeThatHasOne()
    {
        const uint Curtain = 12, CurtainType = 13;
        var state = State(own: true, scanned: 0.625, structure: null);
        state.Records[Curtain] = new ElementRecord { ElemId = Curtain, CategoryId = -2000011 };
        state.Records[Curtain].EditFields().References.AddRange([CurtainType, WallType]);
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["m_WallAttributesId"] = (int)CurtainType;
        state.NativeParams[Curtain] = native;
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(0.625, state.ElemBipDoubles[Curtain][WidthId]);
    }

    /// <summary>The symbol of an in-place wall family has the category of walls and is no wall type.</summary>
    [Theory]
    [InlineData(true, "FamilySymbol", null)]
    [InlineData(true, "BasicWallType", 0.625)]
    [InlineData(false, "FamilySymbol", 0.625)]
    public void SymbolOfAWallFamily_HasNoWidth(bool own, string rootClass, double? expected)
    {
        var state = State(own, scanned: 0.625, structure: null);
        state.NativeRootClassNames[WallType] = rootClass;
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(expected, state.ElemBipDoubles[WallType].TryGetValue(WidthId, out double width) ? width : null);
    }

    [Fact]
    public void FileOfRevit2022_KeepsTheScannedWidth()
    {
        var state = State(own: false, scanned: 0.625, structure: 0.9514);
        RvtFileReader.PropagateWallWidths(state, null);
        Assert.Equal(0.625, state.ElemBipDoubles[WallType][WidthId]);
        Assert.Equal(0.625, state.WallTypeWidths[WallType]);
    }
}
