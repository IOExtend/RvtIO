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

    // An element index of a sketch constraint follows four objects of the sketch and its absorbed curves, and counts only
    // the filled places among the curves: a curve removed from a sketch leaves its place empty.
    [Theory]
    [InlineData(11, 20)]
    [InlineData(14, 23)]
    [InlineData(16, 25)]
    [InlineData(10, null)]
    [InlineData(17, null)]
    public void AConstraintIndexPassesTheEmptyPlacesOfTheCurves(long element, int? curve) =>
        Assert.Equal(curve, FamilyRelationReader.ConstrainedCurve(element, 7, [20, 21, 22, null, null, 23, 24, 25]));

    [Theory]
    [InlineData(3, 9, 15)]
    [InlineData(5, 11, 15)]
    [InlineData(5, 8, null)]
    [InlineData(2, 5, null)]
    public void AConstraintIndexFollowsTheAbsorbedCurvesHoweverManyTheCurvesAre(long absorbed, long element, int? curve) =>
        Assert.Equal(curve, FamilyRelationReader.ConstrainedCurve(element, absorbed, [13, 14, 15]));
}
