using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The regeneration history of an element header names parameters without an element, which lists them as -1. In a file read by
/// its own schema such a marker gives way to the value the file has.</summary>
public class OwnSchemaHistoryMarkerTests
{
    private const int ZRotationFixed = -1140529, ElevationAtTop = -1001598, ElevationAtBottom = -1001561, DesignOption = -1013201;

    private static ParsingState State(bool own) =>
        new() { WideSchema = own ? new FileSchema(new SchemaDocument()) : null, R22View = true };

    private static Element WithMarkers(int category, params int[] ids)
    {
        var element = new Element { Id = 10, CategoryId = category, BoundingBox = [0, 0, 1.5, 4, 5, 2.25] };
        foreach (int id in ids) element.Parameters.Add(BipHelpers.MakeBipParam(id, ((BuiltInParameter)id).ToString(), StorageType.Integer, -1));
        return element;
    }

    private static object? Value(Element element, int id) => element.Parameters.Single(p => p.Id == id).Value;

    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 7, -1)] // no flag
    [InlineData(false, 1, -1)]
    public void AFlagTheElementStoresReplacesTheMarker(bool own, int stored, int expected)
    {
        const int flag = ZRotationFixed;
        var element = WithMarkers(-2000032, flag);
        var state = State(own);
        state.NativeParams[10] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[10].NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(flag, null, 0, 0, stored, false, false));

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal(expected, Value(element, flag));
    }

    [Theory]
    [InlineData(true, 2.25, 1.5)]
    [InlineData(false, -1, -1)]
    public void TheElevationsOfAFloorReplaceTheirMarkers(bool own, object top, object bottom)
    {
        var floor = WithMarkers(-2000032, ElevationAtTop, ElevationAtBottom);

        ElementBuilder.ApplyComputedHeights(new RevitFileInfo { Elements = [floor] }, State(own), sceneOnly: false);

        Assert.Equal(top, Value(floor, ElevationAtTop));
        Assert.Equal(bottom, Value(floor, ElevationAtBottom));
    }

    [Theory]
    [InlineData(true, 77, -1)] // no element of the file
    [InlineData(true, 100, 100)]
    [InlineData(false, 77, 77)]
    public void ADesignOptionThatIsNoElementIsTheMainModel(bool own, int option, int expected)
    {
        var state = State(own);
        state.ElemTable[100] = default!;
        state.ElemBaseFields[10] = new() { AssocLevelId = -1, BaseDesignOptionId = option };
        var info = new RevitFileInfo();

        ElementBuilder.BuildElemTableElement(10, 0, state, info, []);

        Assert.Equal(expected, Value(info.Elements[0], DesignOption));
    }
}
