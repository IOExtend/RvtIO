using RvtIO.Families;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Tests.Families;
using Xunit;

namespace RvtIO.Tests;

// The rows of a type catalogue against the formulas of their family; the expressions are those the tests above calculate.
public sealed partial class ParameterFormulaEvaluatorTests
{
    private const int Width = 101, Double = 102;
    private const double Millimetre = 1 / 304.8;

    // "Twice" is the formula 2 * "Width".
    private static FamilyTypeCatalog.Made Calculated(string catalogue, double savedTwice = 20, FamilyRecords? records = null)
    {
        var (walk, root) = Tree(new Binary(Multiply, new Num(2), new Ref(Width)));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, new(10 * Millimetre)) { Name = "Width", SpecType = LengthSpec },
            [Double] = new(Double, StorageType.Double, root, false, new(savedTwice * Millimetre)) { Name = "Twice", SpecType = LengthSpec },
        }, []);
        static Parameter Length(int id, double millimetres) =>
            new() { Id = id, StorageType = StorageType.Double, Value = millimetres * Millimetre };
        var types = FamilyTypeCatalogTests.Types(new RvtFamilyType("saved", [Length(Width, 10), Length(Double, savedTwice)]));
        var (table, error) = FamilyTypeCatalog.Parse(System.Text.Encoding.UTF8.GetBytes(catalogue));
        Assert.Null(error);
        return FamilyTypeCatalog.Synthesize(table!, types, formulas, [], records, id => (int)id, key => key);
    }

    private static double Millimetres(FamilyTypeCatalog.Made made, int parameter) =>
        (double)Assert.Single(made.Rows).Type!.Parameters.Single(item => item.Id == parameter).Value! / Millimetre;

    [Fact]
    public void TheFormulaGivesTheValueOfARow()
    {
        var made = Calculated(",Width##LENGTH##MILLIMETERS\nnew,25");

        Assert.Null(made.Error);
        Assert.Equal(50, Millimetres(made, Double), 9);
    }

    // The cell is within half of its last digit of what the formula gives.
    [Fact]
    public void ACellRoundedFromWhatTheFormulaGivesAgreesWithIt()
    {
        var made = Calculated(",Width##LENGTH##MILLIMETERS,Twice##LENGTH##MILLIMETERS\nnew,25.02,50.0");

        Assert.Equal(50.04, Millimetres(made, Double), 9);
    }

    [Fact]
    public void ACellThatOpposesTheFormulaOfAShapingParameterRefusesTheRow()
    {
        var made = Calculated(",Width##LENGTH##MILLIMETERS,Twice##LENGTH##MILLIMETERS\nnew,25,60");

        Assert.Equal("catalog-conflict", Assert.Single(made.Rows).Refusal!.Code);
    }

    [Fact]
    public void TheFormulaStandsOverTheCellOfAParameterTheGeometryDoesNotRead()
    {
        var made = Calculated(",Width##LENGTH##MILLIMETERS,Twice##LENGTH##MILLIMETERS\nnew,25,60",
            records: SyntheticFamily.Leaf() with { Associations = [], UsedParameters = new HashSet<long> { Width } });

        Assert.Equal(50, Millimetres(made, Double), 9);
    }

    [Fact]
    public void FormulasThatDoNotGiveTheSavedTypeRefuseEveryRow()
    {
        var made = Calculated(",Width##LENGTH##MILLIMETERS\nnew,25", savedTwice: 21);

        Assert.StartsWith("saved-state-mismatch", made.Error);
        Assert.Equal("saved-state-mismatch", Assert.Single(made.Rows).Refusal!.Code);
        Assert.Empty(made.Added);
    }

    [Fact]
    public void AFormulaThatNamesAnElementTheFileDoesNotHoldRefusesTheRow()
    {
        var (walk, root) = Tree(new Ref(Width));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.ElementId, null, false, new(500)),
            [Double] = new(Double, StorageType.ElementId, root, false, new(500)),
        }, []);
        static Parameter Named(int id) => new() { Id = id, StorageType = StorageType.ElementId, Value = 7, NativeElementId = 500 };
        var (table, _) = FamilyTypeCatalog.Parse(",Count##OTHER##\nnew,3"u8.ToArray());

        var made = FamilyTypeCatalog.Synthesize(table! with { Columns = [], Rows = [new("new", [])] },
            FamilyTypeCatalogTests.Types(new RvtFamilyType("saved", [Named(Width), Named(Double)])), formulas, [], null,
            id => id == 500 ? null : (int)id, _ => 500);

        Assert.Contains("names no element", Assert.Single(made.Rows).Refusal!.Detail);
    }

    [Theory]
    [InlineData("none", null)]
    [InlineData("нет", "unsupported-construct")]
    public void ATextKeyOutsideAsciiThatNoRowHasIsNotGivenTheDefaultOfAnEightBitText(string key, string? refused)
    {
        var formulas = Looking(StorageType.String, Looked("word"), key);

        var (_, refusal) = formulas.Evaluate(_ => null, writtenText: (_, _) => { }, asciiKeys: true);

        Assert.Equal(refused, refusal?.Code);
    }
}
