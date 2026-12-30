using System.Reflection;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>How the values this release stores replace what another rule guessed from the Revit 2022 layout: the type name, a built-in
/// parameter, and a quantity measured on the stored solids.</summary>
public class OwnSchemaApiValuesTests
{
    private const BuiltInParameter TypeName = BuiltInParameter.ALL_MODEL_TYPE_NAME, HostArea = BuiltInParameter.HOST_AREA_COMPUTED;

    private static object? Call(string method, params object?[] arguments) =>
        typeof(Revit2027ApiValues).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, arguments);

    private static Parameter Param(BuiltInParameter id, StorageType type, object value, bool native) =>
        new() { Id = (int)id, StorageType = type, Value = value, FromNativeFields = native };

    [Theory]
    [InlineData("", StorageType.String, true)]
    [InlineData("Alias", StorageType.String, true)]
    [InlineData("Stored name", StorageType.String, false)]
    // a record that stores no name leaves the element id sentinel -1 in the slot
    [InlineData(-1, StorageType.ElementId, true)]
    [InlineData(5, StorageType.ElementId, false)]
    public void SetTypeName_ReplacesAnEmptyNameTheAliasAndTheUnsetSentinelOnly(object current, StorageType storage, bool replaced)
    {
        var parameter = Param(TypeName, storage, current, native: false);
        if (current is -1) parameter.HasNoRevitValue = true;
        var element = new Element { ReadByOwnSchema = true, Parameters = [parameter] };

        Call("SetTypeName", element, "Wall type", "Alias");

        if (!replaced) Assert.Equal(current, parameter.Value);
        else
        {
            Assert.Equal("Wall type", parameter.Value);
            Assert.Equal(StorageType.String, parameter.StorageType);
            Assert.True(parameter.HasRevitValue);
            Assert.True(parameter.FromNativeFields);
        }
    }

    [Fact]
    public void SetParameter_ReplacesAValueAnotherRuleGuessed_AndKeepsOneTheFileStores()
    {
        var guessed = Param(HostArea, StorageType.Double, 1.0, native: false);
        var stored = Param(BuiltInParameter.HOST_VOLUME_COMPUTED, StorageType.Double, 2.0, native: true);
        var element = new Element { ReadByOwnSchema = true, Parameters = [guessed, stored] };

        Call("SetParameter", element, HostArea, StorageType.Double, 10.0);
        Call("SetParameter", element, BuiltInParameter.HOST_VOLUME_COMPUTED, StorageType.Double, 20.0);

        Assert.Equal(10.0, guessed.Value);
        Assert.True(guessed.FromNativeFields);
        Assert.Equal(2.0, stored.Value);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void HasValue_CountsOnlyAValueOfTheStoredFields(bool present, bool native, bool expected)
    {
        var element = new Element { ReadByOwnSchema = true, Parameters = present ? [Param(HostArea, StorageType.Double, 1.0, native)] : [] };

        Assert.Equal(expected, Call("HasValue", element, HostArea));
    }

    /// <summary>The scene read of the source records guesses nothing from another layout: what a rule has set stands there.</summary>
    [Fact]
    public void AnElementNotReadByItsOwnLayout_KeepsTheValueItHas()
    {
        var area = Param(HostArea, StorageType.Double, 1.0, native: false);
        var name = Param(TypeName, StorageType.ElementId, -1, native: false);
        var element = new Element { Parameters = [area, name] };

        Assert.Equal(true, Call("HasValue", element, HostArea));
        Call("SetQuantity", element, HostArea, 10.0);
        Call("SetTypeName", element, "Wall type", null);
        Call("SetQuantity", element, BuiltInParameter.HOST_VOLUME_COMPUTED, 5.0);

        Assert.Equal(1.0, area.Value);
        Assert.Equal(-1, name.Value);
        var volume = Assert.Single(element.Parameters, p => p.Id == (int)BuiltInParameter.HOST_VOLUME_COMPUTED);
        Assert.Equal(5.0, volume.Value);
        Assert.False(volume.IsMeasuredOnSolids);
    }

    [Fact]
    public void SetQuantity_MarksAValueNothingElseGaveAsMeasuredOnTheSolids()
    {
        var element = new Element { ReadByOwnSchema = true };

        Call("SetQuantity", element, HostArea, 12.5);

        var parameter = Assert.Single(element.Parameters);
        Assert.Equal(12.5, parameter.Value);
        Assert.True(parameter.IsMeasuredOnSolids);
        Assert.True(parameter.FromNativeFields);
    }

    [Fact]
    public void SetQuantity_ReplacingAGuessedValue_IsNoMeasurementOfItsOwn()
    {
        var guessed = Param(HostArea, StorageType.Double, 3.0, native: false);
        var element = new Element { ReadByOwnSchema = true, Parameters = [guessed] };

        Call("SetQuantity", element, HostArea, 12.5);

        Assert.Equal(12.5, guessed.Value);
        Assert.False(guessed.IsMeasuredOnSolids);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(null)]
    public void SetQuantity_IgnoresAValueThatIsNoPositiveFiniteNumber(double? value)
    {
        var element = new Element();

        Call("SetQuantity", element, HostArea, value);

        Assert.Empty(element.Parameters);
    }
}
