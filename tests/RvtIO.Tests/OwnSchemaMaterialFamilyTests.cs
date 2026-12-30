using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class OwnSchemaMaterialFamilyTests
{
    private const int Id = 20;

    private static Element Read(Element element, int famId)
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields["m_famId"] = famId;
        state.NativeParams[Id] = record;
        state.NativeRootClassNames[Id] = "MaterialElem";
        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [element] }, state);
        return element;
    }

    /// <summary>A material stores that it has no family, so its appearance link is not reported as one.</summary>
    [Fact]
    public void Material_ReportsNoFamily()
    {
        var material = new Element { Id = Id, NativeRootClassName = "MaterialElem" };
        material.Parameters.Add(BipHelpers.MakeBipParam(-1002051, "ELEM_FAMILY_PARAM", StorageType.ElementId, 5000));

        Assert.Equal(-1, Read(material, -1).ParameterById(-1002051)?.Value);
    }

    [Fact]
    public void Material_WithoutTheParameter_GetsNone()
        => Assert.Null(Read(new Element { Id = Id, NativeRootClassName = "MaterialElem" }, -1).ParameterById(-1002051));
}
