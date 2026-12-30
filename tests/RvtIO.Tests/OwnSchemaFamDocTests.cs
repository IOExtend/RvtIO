using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Values a file read by its own schema stores in the places a byte scan used to find them.</summary>
public class OwnSchemaFamDocTests
{
    private static TfBlockDeserializer.NativeParams Definition()
    {
        var definition = new TfBlockDeserializer.NativeParams();
        definition.Fields["2870:m_pParamDef.class"] = 612;
        definition.StringFields[TfClassNames.Key("ParamDefValue", "m_specTypeId")] = "autodesk.spec.aec:length-1.0.0";
        return definition;
    }

    [Fact]
    public void StoredSymbolDoubles_TakesAParameterOfANestedComponentStoredInlineInTheSymbol()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        state.NativeParams[5] = Definition();
        state.NativeParams[7] = Definition();
        state.ElemClassIdx[100] = 1829;
        var symbol = new TfBlockDeserializer.NativeParams();
        symbol.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(5, null, 2.5, 0, 0, true, false));
        symbol.InlineNamedParams.Add(new TfBlockDeserializer.NamedParamRecord(7, null, 0.9, 0, 0, true, false));
        state.NativeParams[100] = symbol;

        var values = Assert.Single(ElementBuilder.StoredSymbolDoubles(state)).Value;

        Assert.Equal(2.5, values[5]);
        Assert.Equal(0.9, values[7]);
    }

    [Fact]
    public void StoredSymbolDoubles_KeepsTheFirstValueWhenAnInlineParameterRepeatsAStoredOne()
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        state.NativeParams[5] = Definition();
        state.ElemClassIdx[100] = 1829;
        var symbol = new TfBlockDeserializer.NativeParams();
        symbol.NamedParams.Add(new TfBlockDeserializer.NamedParamRecord(5, null, 2.5, 0, 0, true, false));
        symbol.InlineNamedParams.Add(new TfBlockDeserializer.NamedParamRecord(5, null, 9.0, 0, 0, true, false));
        state.NativeParams[100] = symbol;

        Assert.Equal(2.5, Assert.Single(Assert.Single(ElementBuilder.StoredSymbolDoubles(state)).Value).Value);
    }

    private static Element Floor(List<List<double[]>> loops) => new()
    {
        Id = 1,
        CategoryId = -2000032,
        SketchLoops = loops,
    };

    [Fact]
    public void HasSketchHostArea_IsTrueForAFloorWhoseSketchEnclosesAnArea()
    {
        var square = new List<double[]> { new[] { 0.0, 0 }, new[] { 10.0, 0 }, new[] { 10.0, 10 }, new[] { 0.0, 10 } };
        var floor = Floor([square]);

        Assert.True(ElementBuilder.HasSketchHostArea(floor, new(), new Dictionary<int, Element> { [1] = floor }));
    }

    [Fact]
    public void HasSketchHostArea_IsFalseWithoutALoopAndForAnotherCategory()
    {
        var floor = Floor([]);
        var wall = new Element { Id = 2, CategoryId = -2000011, SketchLoops = floor.SketchLoops };
        var byId = new Dictionary<int, Element> { [1] = floor, [2] = wall };

        Assert.False(ElementBuilder.HasSketchHostArea(floor, new(), byId));
        Assert.False(ElementBuilder.HasSketchHostArea(wall, new(), byId));
    }
}
