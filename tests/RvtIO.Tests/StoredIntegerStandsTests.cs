using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The family symbol byte scans do not replace an integer the element itself stores in a file read by its own schema.</summary>
public class StoredIntegerStandsTests
{
    private static ParsingState State(bool ownSchema)
    {
        var state = new ParsingState { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        var element = new TfBlockDeserializer.NativeParams();
        element.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(500, null, 0, -1, 0, false, false));
        state.NativeParams[10] = element;
        return state;
    }

    private static Parameter Integer(int id, StorageType storage = StorageType.Integer) =>
        new() { Id = id, StorageType = storage, Value = 0 };

    [Fact]
    public void StoredIntegerStands_ForAnIntegerOfTheElementsOwnList()
    {
        Assert.True(ElementBuilder.StoredIntegerStands(10, Integer(500), State(true)));
    }

    [Theory]
    [InlineData(10, 501, StorageType.Integer)]
    [InlineData(11, 500, StorageType.Integer)]
    [InlineData(10, 500, StorageType.ElementId)]
    public void StoredIntegerStands_NotForOtherValues(int element, int parameter, StorageType storage)
    {
        Assert.False(ElementBuilder.StoredIntegerStands(element, Integer(parameter, storage), State(true)));
    }

    [Fact]
    public void StoredIntegerStands_NotInThe2022Layout()
    {
        Assert.False(ElementBuilder.StoredIntegerStands(10, Integer(500), State(false)));
    }
}
