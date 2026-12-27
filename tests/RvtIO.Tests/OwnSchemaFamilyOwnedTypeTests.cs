using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class OwnSchemaFamilyOwnedTypeTests
{
    private const int Family = 10;
    private const int Id = 20;

    /// <summary>A text, label or arrowhead type that a family brought with it has the name of that family.</summary>
    [Theory]
    [InlineData("TextNoteAttributes")]
    [InlineData("TagNoteAttributes")]
    [InlineData("LeaderStyle")]
    public void FamilyOwnedType_HasTheFamilyName(string rootClass)
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        var record = new TfBlockDeserializer.NativeParams();
        record.Fields["m_famId"] = Family;
        state.NativeParams[Id] = record;
        state.NativeRootClassNames[Id] = rootClass;
        var element = new Element { Id = Id, NativeRootClassName = rootClass };

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [new() { Id = Family, Name = "Owner" }, element] }, state);

        Assert.Equal("Owner", element.FamilyName);
    }
}
