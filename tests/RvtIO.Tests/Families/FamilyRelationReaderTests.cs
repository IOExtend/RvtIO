using RvtIO.Families;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyRelationReaderTests
{
    private static SchemaDocument Schema(string name, params string[] fields)
    {
        var schema = new SchemaDocument();
        schema.Classes.Add(new(1, name, 0, 1,
            [.. fields.Select(field => new SchemaField(field, 0, 0, 0, null, null, null, null))], []));
        return schema;
    }

    // A field another version names otherwise would not be read, and nothing would say so: no association is read, say.
    [Fact]
    public void AClassWithoutAFieldTheReaderNeedsIsNotRead() =>
        Assert.Equal("ParamIdPair.m_elemPropId",
            FamilyRelationReader.MissingField(Schema("ParamIdPair", "m_famParamId", "m_renamed")));

    [Theory]
    [InlineData("m_int")]
    [InlineData("m_int64")]
    public void EitherNameOfThePairNumberIsEnough(string number) =>
        Assert.Null(FamilyRelationReader.MissingField(Schema("ElementIdIntPair", "m_elementId", number)));

    [Fact]
    public void AClassTheSchemaLacksIsNotMissed() => Assert.Null(FamilyRelationReader.MissingField(Schema("Other", "m_a")));
}
