using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The scan for wall widths in a file read by its own schema: a record of the file is passed as a whole, and a wall that names
/// its type in its own fields is no wall type.</summary>
public class OwnSchemaWallScanTests
{
    private const ushort OwnHeader = 0x0A40;
    private const uint Wall = 11, OtherWall = 12, RecordOwner = 99;
    private const int WallType = 10, OtherType = 20;

    private static TfBlockDeserializer.NativeParams WallFields(int type)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.DoubleFields["m_keyRefOffset"] = 0.5;
        foreach (var (name, value) in new[] { ("m_WallAttributesId", type), ("m_upToLevelId", -1), ("m_analyticalProjectionSurfaceId", -1),
            ("m_analyticalTopPlane", -1), ("m_analyticalBottomPlane", -1), ("m_contFootingId", -1) })
            native.Fields[name] = value;
        return native;
    }

    /// <summary>[owner][hash][size:4][class word][size bytes]; the class word is the one the instance scan takes a wall block by.</summary>
    private static byte[] WallBlock(uint owner, uint classWord = 0xFFFF0163u, double? gridAt24 = null)
    {
        byte[] block = new byte[16 + 64];
        BitConverter.TryWriteBytes(block.AsSpan(0), owner);
        BitConverter.TryWriteBytes(block.AsSpan(8), 64u);
        BitConverter.TryWriteBytes(block.AsSpan(12), classWord);
        if (gridAt24 is double grid) BitConverter.TryWriteBytes(block.AsSpan(16 + 24), grid);
        return block;
    }

    /// <summary>A record of the file; the bytes of its body hold what looks like the block of another wall.</summary>
    [Theory]
    [InlineData(true, OwnHeader)]
    [InlineData(false, (ushort)0x053C)]
    public void ARecordIsPassedWithTheBlocksItsBodyLooksToHold(bool ownLayout, ushort tag)
    {
        byte[] record = OwnSchemaRecordHeaderTests.Record(tag, RecordOwner, 120, true);
        WallBlock(OtherWall).CopyTo(record, 12);
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        foreach (uint wall in new[] { Wall, OtherWall }) state.Records[wall] = new ElementRecord { ElemId = wall, CategoryId = -2000011 };
        state.NativeParams[Wall] = WallFields(WallType);
        state.NativeParams[OtherWall] = WallFields(OtherType);
        state.NonRecordChunks = [[.. record, .. WallBlock(Wall)]];

        using (ownLayout ? TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementHeader, OwnHeader)), null) : null)
            WallWidthExtractor.Extract(state);

        Assert.Equal(1.0, state.WallTypeWidths[WallType]);
        Assert.False(state.WallTypeWidths.ContainsKey(OtherType));
    }

    /// <summary>The block of a wall type and the block of a wall have the same grid of layer boundaries; a file with its own schema
    /// tells them apart by the field a wall names its type in.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWallThatNamesItsTypeIsNoWallTypeInTheGridScan(bool ownSchema)
    {
        const uint type = 30, instance = 31;
        var state = new ParsingState { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        foreach (uint wall in new[] { type, instance }) state.Records[wall] = new ElementRecord { ElemId = wall, CategoryId = -2000011 };
        state.NativeParams[instance] = WallFields((int)type);
        state.NonRecordChunks = [[.. WallBlock(type, 0, 0.5), .. WallBlock(instance, 0, 0.5)]];

        WallWidthExtractor.Extract(state);

        Assert.Equal(0.5, state.WallTypeWidths[type]);
        // without a schema of the file nothing says the second wall is an instance: it takes the grid as the first does
        Assert.Equal(!ownSchema, state.WallTypeWidths.ContainsKey(instance));
    }
}
