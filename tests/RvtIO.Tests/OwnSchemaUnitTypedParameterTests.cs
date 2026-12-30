using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A file whose number definitions store a unit type instead of a spec still reads their values as numbers.</summary>
public class OwnSchemaUnitTypedParameterTests
{
    private static ParsingState State(params string[] definitionFields)
    {
        var document = new SchemaDocument();
        document.Classes.Add(new SchemaClass(612, "ParamDefValue", 0, 1,
            definitionFields.Select(n => new SchemaField(n, 0, 0, 0, null, null, null, null)).ToList(), []));
        return new ParsingState { WideSchema = new FileSchema(document), R22View = true };
    }

    [Fact]
    public void NumbersByUnitType_OfADefinitionWithAUnitTypeAndNoSpec_IsTrue()
        => Assert.True(UserParameterCatalog.NumbersByUnitType(State("m_unitType")));

    [Fact]
    public void NumbersByUnitType_OfADefinitionWithASpec_IsFalse()
        => Assert.False(UserParameterCatalog.NumbersByUnitType(State("m_specTypeId")));

    [Fact]
    public void NumbersByUnitType_OfTheRevit2022Layout_IsFalse()
        => Assert.False(UserParameterCatalog.NumbersByUnitType(new ParsingState()));

    [Fact]
    public void Storage_OfANumberDefinitionByUnitType_IsDouble()
    {
        Assert.Equal(StorageType.None, UserParameterDefinition.StorageOf(612, false));
        Assert.Equal(StorageType.Double, UserParameterDefinition.StorageOf(612, true));
    }
}
