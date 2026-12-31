using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public sealed class ViewOwnedWeakDimensionTests
{
    [Theory]
    [InlineData(-2000261, 10, "Dimension", true, true)]
    [InlineData(-2000261, -1, "Dimension", true, false)]
    [InlineData(-2000260, 10, "Dimension", true, false)]
    [InlineData(-2000261, 10, "Element", true, false)]
    [InlineData(-2000261, 10, "Dimension", false, false)]
    public void OnlyAViewOwnedWeakDimensionOfAnOwnSchemaFileCounts(
        int category, int view, string root, bool ownSchema, bool expected)
    {
        var state = new ParsingState
        {
            WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true,
        };
        state.NativeParams[100] = new TfBlockDeserializer.NativeParams { Fields = { ["m_ownerDBViewId"] = view } };
        var element = new Element { Id = 100, NativeRootClassName = root, NativeRootClassChain = [root] };

        Assert.Equal(expected, ElementBuilder.IsViewOwnedWeakDimension(element, category, state));
    }
}
