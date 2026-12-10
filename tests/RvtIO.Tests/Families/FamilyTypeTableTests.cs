using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public sealed class FamilyTypeTableTests
{
    private const int ParameterId = 71;

    private static RvtDocument Open(Func<StandaloneFamilyParameterTests, string> create)
    {
        using var source = new StandaloneFamilyParameterTests();
        return RvtDocument.Open(create(source));
    }

    private static Parameter Of(RvtFamilyType type, int id) => Assert.Single(type.Parameters, p => p.Id == id);

    [Fact]
    public void TypesComeInStoredOrderWithTheCurrentOne()
    {
        var types = Open(s => s.CreateSource()).FamilyTypes!;

        Assert.Equal(["A", "B"], types.Types.Select(t => t.Name));
        Assert.Equal(1, types.CurrentIndex); // the fixture stores B as the current type
    }

    [Fact]
    public void EachTypeHasItsOwnValues()
    {
        var document = Open(s => s.CreateSource());

        var values = document.FamilyTypes!.Types.Select(t => Of(t, ParameterId)).ToArray();
        Assert.Equal(["Original A", "Original B"], values.Select(p => p.Value));
        Assert.All(values, p => Assert.Equal(StorageType.String, p.StorageType));
        Assert.All(values, p => Assert.Equal("Proof", p.Definition.Name));
        Assert.Null(document.FamilyTypesError);
    }

    [Fact]
    public void ABuiltInRowHasItsBuiltInNameAndAVerifiedStorage()
    {
        var types = Open(s => s.CreateSource(comments: ("First", "Second"))).FamilyTypes!;

        var comments = types.Types.Select(t => Of(t, (int)BuiltInParameter.ALL_MODEL_TYPE_COMMENTS)).ToArray();
        Assert.Equal(["First", "Second"], comments.Select(p => p.Value));
        Assert.All(comments, p => Assert.Equal("ALL_MODEL_TYPE_COMMENTS", p.Definition.BuiltInParameter));
        Assert.All(comments, p => Assert.Equal(StorageType.String, p.StorageType));
    }

    // The forms of the fixture take the structural material of the type.
    [SkippableFact]
    public void TheStructuralMaterialOfATypeIsAnElement()
    {
        var types = RvtDocument.Open(TestFiles.FindRelative("families/void-blend.rfa"), new RvtReaderOptions { R22Layout = true })
            .FamilyTypes!;

        Assert.All(types.Types, type =>
        {
            var material = Of(type, (int)BuiltInParameter.STRUCTURAL_MATERIAL_PARAM);
            Assert.Equal(StorageType.ElementId, material.StorageType);
            Assert.IsType<int>(material.Value);
        });
    }

    [Theory]
    [InlineData(2022, "autodesk.spec.aec:length-2.0.0")]
    [InlineData(2020, "autodesk.spec.aec:length")]
    public void ALengthHasItsSpecAndUnit(int release, string spec)
    {
        var number = StandaloneFamilyParameterTests.BuiltInNumber.CustomLength;
        var types = Open(s => s.CreateSource(release: release, number: number)).FamilyTypes!;

        var lengths = types.Types.Select(t => Of(t, ParameterId)).ToArray();
        Assert.Equal([number.A, number.B], lengths.Select(p => (double)p.Value!));
        Assert.All(lengths, p => Assert.Equal(StorageType.Double, p.StorageType));
        Assert.All(lengths, p => Assert.Equal(spec, p.SpecType));
        Assert.All(lengths, p => Assert.Equal("mm", p.UnitSymbol));
        Assert.All(lengths, p => Assert.Equal(304.8, p.ConversionFactor));
    }

    [Theory]
    [InlineData(BuiltInParameter.FAMILY_THICKNESS_PARAM)]
    [InlineData(BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM)]
    [InlineData(BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM)]
    [InlineData(BuiltInParameter.INSTANCE_LENGTH_PARAM)] // the length of a beam
    [InlineData(BuiltInParameter.FAMILY_LINE_LENGTH_PARAM)] // the length of a line-based family
    public void ThicknessRoughSizesAndInstanceLengthsAreLengthsOfEachType(BuiltInParameter builtIn)
    {
        var number = StandaloneFamilyParameterTests.BuiltInNumber.Elevation with { Id = (int)builtIn };
        var types = Open(s => s.CreateSource(number: number)).FamilyTypes!;

        var sizes = types.Types.Select(t => Of(t, (int)builtIn)).ToArray();
        Assert.All(sizes, p => Assert.Equal(StorageType.Double, p.StorageType));
        Assert.Equal([number.A, number.B], sizes.Select(p => (double)p.Value!));
        Assert.All(sizes, p => Assert.Equal("mm", p.UnitSymbol));
    }

    [Fact]
    public void WideIdsAreTheElementKeys()
    {
        var document = Open(s => s.CreateSource(release: 2024));

        var parameter = Assert.Single(document.FamilyTypes!.Types[0].Parameters);
        Assert.Equal("Original A", parameter.Value);
        Assert.Equal("Proof", parameter.Definition.Name);
        Assert.Contains(document.RawData.Elements, e => e.Id == parameter.Id);
    }

    [Theory]
    [InlineData(1, "A")] // two types with one name
    [InlineData(2, "B")] // the current index is past the last type
    public void ABrokenTableIsAnErrorNotAnException(int current, string second)
    {
        var document = Open(s => s.CreateSource(typeTable: (current, second)));

        Assert.Null(document.FamilyTypes);
        Assert.NotNull(document.FamilyTypesError);
    }

    [Fact]
    public void AFamilyThatStoresNoTypesHasNoListAndNoError()
    {
        var document = Open(s => s.CreateSource(typeTable: (-1, null)));

        Assert.Null(document.FamilyTypes);
        Assert.Null(document.FamilyTypesError);
    }

    [Fact]
    public void TheWriterStillRefusesAFamilyThatStoresNoTypes()
    {
        using var source = new StandaloneFamilyParameterTests();
        string path = source.CreateSource(typeTable: (-1, null));

        var error = Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SetFamilyParameters(path, path + ".out.rfa",
            [new("A", ParameterId, "Changed")]));

        Assert.Equal("The family type names or current type could not be verified.", error.Message);
        Assert.False(File.Exists(path + ".out.rfa"));
    }

    [Fact]
    public void AProjectHasNoFamilyTypes()
    {
        var project = RvtDocument.FromInfo(new RevitFileInfo());

        Assert.Null(project.FamilyTypes);
        Assert.Null(project.FamilyTypesError);
    }
}
