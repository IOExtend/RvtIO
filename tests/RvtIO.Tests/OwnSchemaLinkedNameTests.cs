using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>In a file read by its own schema a binding is named by the parameter it stores and a dimension style by its stored
/// name.</summary>
public class OwnSchemaLinkedNameTests
{
    private static ParsingState State(bool ownSchema) =>
        new() { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };

    private static ParsingState BindingState(bool ownSchema)
    {
        var state = State(ownSchema);
        state.NativeRootClassNames[20] = "ParamBinding";
        var binding = new TfBlockDeserializer.NativeParams();
        binding.Fields["m_paramId"] = 19;
        state.NativeParams[20] = binding;
        state.WideNames[19] = "Embodied Energy";
        // a string found near the id of the binding is that of a sibling
        state.NativeElementNames[20] = "Notch";
        return state;
    }

    [Fact]
    public void ResolveElementName_OfAParamBinding_IsTheCaptionOfItsParameter()
    {
        Assert.Equal("Embodied Energy", ElementBuilder.ResolveElementName(20, BindingState(true)));
        // the layout of Revit 2022 keeps its order
        Assert.Equal("Notch", ElementBuilder.ResolveElementName(20, BindingState(false)));
    }

    [Fact]
    public void ResolveElementName_OfAParamBindingWithoutAStoredParameter_FallsThrough()
    {
        var state = BindingState(true);
        state.WideNames.Remove(19);
        Assert.Equal("Notch", ElementBuilder.ResolveElementName(20, state));
    }

    [Fact]
    public void ResolveElementName_OfADimensionStyle_IsTheNameItStores()
    {
        var state = State(true);
        state.NativeRootClassNames[30] = "DimensionStyle";
        var style = new TfBlockDeserializer.NativeParams();
        style.StringFields["3905:m_name"] = "Linear - 3/32\" Arial";
        state.NativeParams[30] = style;
        state.ElemStrings[30] = ["Arial"];
        Assert.Equal("Linear - 3/32\" Arial", ElementBuilder.ResolveElementName(30, state));

        var layout2022 = State(false);
        layout2022.NativeRootClassNames[30] = "DimensionStyle";
        layout2022.NativeParams[30] = style;
        layout2022.ElemStrings[30] = ["Arial"];
        Assert.NotEqual("Linear - 3/32\" Arial", ElementBuilder.ResolveElementName(30, layout2022));
    }

    [Theory]
    [InlineData(true, false, false, "Plans")]     // a sheet set linked to a drawing keeps the name it stores
    [InlineData(true, true, false, "First Floor")] // the name of a type is the name of its instance
    [InlineData(true, true, true, "Plans")]       // a view stores its own name whatever its type is
    [InlineData(false, false, false, "First Floor")]
    public void PostProcess_AStoredNameStandsOverTheNameOfALinkedElementThatIsNoType(bool ownSchema, bool linkedIsType, bool view, string expected)
    {
        var state = State(ownSchema);
        state.WideNames[40] = "Plans";
        var named = new Element { Id = 40, TypeId = 41, Name = "Plans", NativeRootClassChain = view ? ["DBViewPlan", "DBView"] : ["ViewSheetSet"] };
        var linked = new Element { Id = 41, Name = "First Floor", NativeIsSymbol = linkedIsType };

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [named, linked] }, state);

        Assert.Equal(expected, named.Name);
    }
}
