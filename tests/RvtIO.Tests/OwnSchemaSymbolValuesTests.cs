using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A file read by its own schema has no raw symbol block: the numbers of a family symbol come from its stored parameter list,
/// and only for parameters whose stored definition is a number.</summary>
public class OwnSchemaSymbolValuesTests
{
    private static TfBlockDeserializer.NativeParams Definition(int paramClass, string? measuredSpec)
    {
        var definition = new TfBlockDeserializer.NativeParams();
        definition.Fields["2870:m_pParamDef.class"] = paramClass;
        if (measuredSpec != null) definition.StringFields[TfClassNames.Key("ParamDefValue", "m_specTypeId")] = measuredSpec;
        return definition;
    }

    [Fact]
    public void StoredSymbolDoubles_TakesTheNumbersOfTheSymbolAndLeavesAYesNoParameterOut()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        state.NativeParams[5] = Definition(612, "autodesk.spec.aec:length-1.0.0");
        state.NativeParams[6] = Definition(2866, null);
        state.ElemClassIdx[100] = 1829;
        var symbol = new TfBlockDeserializer.NativeParams();
        symbol.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(5, null, 2.5, 0, 0, true, false));
        symbol.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(6, null, 1.0, 0, 1, true, false));
        state.NativeParams[100] = symbol;

        var bySymbol = ElementBuilder.StoredSymbolDoubles(state);

        var values = Assert.Single(bySymbol).Value;
        Assert.Equal(2.5, Assert.Single(values).Value);
        Assert.Equal(5u, Assert.Single(values).Key);
    }

    [Fact]
    public void StoredSymbolDoubles_IgnoresAnElementThatIsNotAFamilySymbol()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        state.NativeParams[5] = Definition(612, "autodesk.spec.aec:length-1.0.0");
        state.ElemClassIdx[100] = 3;
        var other = new TfBlockDeserializer.NativeParams();
        other.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(5, null, 2.5, 0, 0, true, false));
        state.NativeParams[100] = other;

        Assert.Empty(ElementBuilder.StoredSymbolDoubles(state));
    }
}