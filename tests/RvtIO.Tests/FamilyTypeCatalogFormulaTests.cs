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

    [Fact]
    public void AFormulaDoesNotRoundAnElementIdToAnotherMaterial()
    {
        const long first = 9007199254740992, unrepresentable = first + 1, next = first + 2;
        var (walk, root) = Tree(new Ref(Width));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.ElementId, null, false, new(first)) { Name = "Finish" },
            [Double] = new(Double, StorageType.ElementId, root, false, new(first)),
        }, []);
        static Parameter Named(int id) => new() { Id = id, StorageType = StorageType.ElementId, Value = 201, NativeElementId = first };
        var saved = new RvtFamilyType("saved", [Named(Width), Named(Double)]);
        const int materials = (int)RvtIO.BuiltIns.BuiltInCategory.OST_Materials;
        Element[] elements =
        [
            new() { Id = 201, Name = "First", CategoryId = materials },
            new() { Id = 202, Name = "Second", CategoryId = materials },
            new() { Id = 203, Name = "Third", CategoryId = materials },
        ];
        var (table, error) = FamilyTypeCatalog.Parse(",Finish##OTHER##\na,First\nb,Second\nc,Third"u8.ToArray());
        Assert.Null(error);

        var made = FamilyTypeCatalog.Synthesize(table!, FamilyTypeCatalogTests.Types(saved), formulas, elements, null,
            id => id is >= first and <= next ? 201 + (int)(id - first) : (int)id,
            key => key is >= 201 and <= 203 ? first + (key - 201) : key);

        Assert.Null(made.Error);
        Assert.Equal(first, made.Rows[0].Type!.Parameters[1].AsElementId64());
        Assert.Null(made.Rows[1].Type);
        Assert.Equal("unsupported-construct", made.Rows[1].Refusal?.Code);
        Assert.Contains(unrepresentable.ToString(System.Globalization.CultureInfo.InvariantCulture), made.Rows[1].Refusal!.Detail);
        Assert.Equal(next, made.Rows[2].Type!.Parameters[1].AsElementId64());
    }

    private const int In = 103, Out = 104;

    // "Out" is what the formula gives for the number "In"; the saved type holds the two as they are given here.
    private static (FamilyTypeCatalog.Made Made, RvtFamilyType Saved) Formulated(Node formula, double savedIn, double savedOut, string cell,
        StorageType storage = StorageType.Double, string column = "In##OTHER##", string spec = NumberSpec,
        FamilyFormulas.SizeTable[]? tables = null)
    {
        var (walk, root) = Tree(formula);
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [In] = new(In, storage, null, false, new(savedIn)) { Name = "In", SpecType = spec },
            [Out] = new(Out, storage, root, false, new(savedOut)) { Name = "Out", SpecType = spec },
        }, tables ?? []);
        Parameter Stored(int id, double value) =>
            new() { Id = id, StorageType = storage, Value = storage == StorageType.Integer ? (object)(int)value : value };
        var saved = new RvtFamilyType("saved", [Stored(In, savedIn), Stored(Out, savedOut)]);
        var (table, error) = FamilyTypeCatalog.Parse(System.Text.Encoding.UTF8.GetBytes($",{column}\nnew,{cell}"));
        Assert.Null(error);
        return (FamilyTypeCatalog.Synthesize(table!, FamilyTypeCatalogTests.Types(saved), formulas, [], null, id => (int)id, key => key),
            saved);
    }

    private static object? Given(FamilyTypeCatalog.Made made, int parameter) =>
        Assert.Single(made.Rows).Type!.Parameters.Single(item => item.Id == parameter).Value;

    [Theory]
    [InlineData(1.0000000005, false, null)]
    [InlineData(1.0000000005, true, 8.0)]
    [InlineData(1.0, false, 3.0)]
    public void AnOmittedFormulaInputMustBeIdenticalAcrossStoredTypes(double otherInput, bool listed, double? expected)
    {
        const int count = 105;
        var (walk, root) = Tree(new Binary(Add, new Num(3),
            new Binary(Multiply, new Binary(Subtract, new Ref(In), new Num(1)), new Num(1e10))));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [In] = new(In, StorageType.Double, null, false, new(1)) { Name = "In", SpecType = NumberSpec },
            [Out] = new(Out, StorageType.Double, root, false, new(3)),
            [count] = new(count, StorageType.Integer, null, false, new(2)) { Name = "Count" },
        }, []);
        RvtFamilyType Base(string name, double input) => new(name,
        [
            new() { Id = In, StorageType = StorageType.Double, Value = input },
            new() { Id = Out, StorageType = StorageType.Double, Value = 3 + (input - 1) * 1e10 },
            new() { Id = count, StorageType = StorageType.Integer, Value = 2 },
        ]);
        // The reader's general-purpose comparison treats these nearby inputs as alike.
        var types = new RvtFamilyTypes(0, [Base("saved", 1), Base("other", otherInput)])
        {
            StoredAlike = new HashSet<long> { In, count },
        };
        var (table, error) = FamilyTypeCatalog.Parse(listed
            ? ",Count##OTHER##,In##NUMBER##GENERAL\nnew,4,1.0000000005"u8.ToArray()
            : ",Count##OTHER##\nnew,4"u8.ToArray());
        Assert.Null(error);

        var made = FamilyTypeCatalog.Synthesize(table!, types, formulas, [], null, id => (int)id, key => key);
        if (expected is double output)
        {
            Assert.Null(made.Error);
            Assert.Equal(listed ? otherInput : 1, Given(made, In));
            Assert.Equal(output, (double)Given(made, Out)!, 6);
        }
        else
        {
            var row = Assert.Single(made.Rows);
            Assert.Equal("catalog-base", row.Refusal?.Code);
            Assert.Null(row.Type);
            Assert.Empty(made.Added);
        }
    }

    // A key that is huge is compared as a number too: only the row of its own size is that size.
    [Theory]
    [InlineData("9e307", 3.0)]
    [InlineData("-1e308", 3.0)]
    [InlineData("1e308", 4.0)]
    public void ALookupOfAHugeKeyMatchesOnlyItsOwnSize(string cell, double expected)
    {
        var formula = Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In));
        var (made, _) = Formulated(formula, 1e308, 4, cell, tables: [new("sizes", ["Name", "Key", "Width"], [["one", 1e308, 4.0]])]);

        Assert.Null(made.Error);
        Assert.Equal(expected, (double)Given(made, Out)!);
    }

    // A whole number of a formula is what the formula gives, not a number within the rounding of it: a row that lists one
    // off from the formula is refused.
    [Theory]
    [InlineData("1000000001,1000000001", "catalog-conflict")]
    [InlineData("1000000001,1000000002", null)]
    public void AWholeNumberCellIsComparedExactlyWithWhatItsFormulaGives(string cells, string? code)
    {
        var (walk, root) = Tree(new Binary(Add, new Ref(In), new Num(1)));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [In] = new(In, StorageType.Integer, null, false, new(1000000000)) { Name = "In", SpecType = NumberSpec },
            [Out] = new(Out, StorageType.Integer, root, false, new(1000000001)) { Name = "Out", SpecType = NumberSpec },
        }, []);
        Parameter Stored(int id, int value) => new() { Id = id, StorageType = StorageType.Integer, Value = value };
        var saved = new RvtFamilyType("saved", [Stored(In, 1000000000), Stored(Out, 1000000001)]);
        var (table, error) = FamilyTypeCatalog.Parse(System.Text.Encoding.UTF8.GetBytes($",In##OTHER##,Out##OTHER##\nnew,{cells}"));
        Assert.Null(error);
        var made = FamilyTypeCatalog.Synthesize(table!, FamilyTypeCatalogTests.Types(saved), formulas, [], null, id => (int)id, key => key);

        Assert.Equal(code, Assert.Single(made.Rows).Refusal?.Code);
    }

    // A cell is the value of its parameter however little it differs from the saved one: a formula may magnify the difference.
    [Theory]
    [InlineData("0", 3)]
    [InlineData("5e-10", 8)]
    [InlineData("2e-9", 23)]
    public void ACellCloseToTheSavedValueIsStillWhatTheFormulaIsGiven(string cell, double expected)
    {
        var (made, _) = Formulated(new Binary(Add, new Num(3), new Binary(Multiply, new Num(1e10), new Ref(In))), 0, 3, cell);

        Assert.Equal(expected, (double)Given(made, Out)!, 9);
    }

    [Theory]
    [InlineData("1", 3)]
    [InlineData("1.0000000000000009", 4)]
    [InlineData("1.0000000000000018", 5)]
    public void AUnitlessCellKeepsItsExactInput(string cell, double expected)
    {
        var formula = new Binary(Add, new Num(3),
            new Binary(Multiply, new Binary(Subtract, new Ref(In), new Num(1)), new Num(1125899906842624)));
        var (made, _) = Formulated(formula, 1, 3, cell, column: "In##NUMBER##GENERAL");

        Assert.Equal(expected, Given(made, Out));
        Assert.Equal(double.Parse(cell, System.Globalization.CultureInfo.InvariantCulture), Given(made, In));
    }

    // A file may keep millimetres as feet divided by 304.8, which differs in the last bit from the cell times the unit: the row
    // that names the saved value is the saved one, so a formula comparing it with that value still sees the two as equal.
    [Fact]
    public void ACellThatDiffersFromTheSavedValueByItsConversionOnlyKeepsTheSavedValue()
    {
        double saved = 13 / 304.8;
        Assert.NotEqual(saved, 13 * FamilyTypeCatalog.Factor("MILLIMETERS")!.Value);

        var (made, type) = Formulated(new Binary(Greater, new Ref(In), new Num(saved, LengthSpec)), saved, 0, "13",
            column: "In##LENGTH##MILLIMETERS", spec: LengthSpec);

        Assert.Same(type.Parameters[0], Assert.Single(made.Rows).Type!.Parameters[0]);
        Assert.Equal(0.0, Given(made, Out));
    }

    // However few digits it is written with, a cell that says another number than the saved one is that number: they are more
    // than the roundoff of a conversion apart.
    [Theory]
    [InlineData("10", 20.0)]
    [InlineData("10.0", 20.0)]
    [InlineData("0", 0.0)]
    [InlineData("0e309", 0.0)]
    [InlineData("10.4", 20.8)]
    public void ACoarselyWrittenCellDoesNotTakeTheSavedValue(string cell, double expected)
    {
        var (made, _) = Formulated(new Binary(Multiply, new Num(2), new Ref(In)), 10.4 / 304.8, 20.8 / 304.8, cell,
            column: "In##LENGTH##MILLIMETERS", spec: LengthSpec);

        Assert.Equal(expected, (double)Given(made, Out)! / Millimetre, 9);
    }

    // A zero with a huge exponent has no last digit that a number holds: it does not agree with what a formula gives as a
    // zero written plainly may.
    [Theory]
    [InlineData("0", null)]
    [InlineData("0e309", "catalog-conflict")]
    [InlineData("0e9999999999", "catalog-conflict")]
    public void AZeroOfAHugeExponentHasNoRoundingToAgreeWithin(string cell, string? code)
    {
        var made = Calculated($",Width##LENGTH##MILLIMETERS,Twice##LENGTH##MILLIMETERS\nnew,0.2,{cell}");

        Assert.Equal(code, Assert.Single(made.Rows).Refusal?.Code);
    }

    // The smallest numbers are not zero: one is only within rounding of the row of zero, as any other noise is.
    [Theory]
    [InlineData("0", null)]
    [InlineData("5e-324", "size_lookup keys within rounding of a row")]
    [InlineData("-5e-324", "size_lookup keys within rounding of a row")]
    [InlineData("1e-323", "size_lookup keys within rounding of a row")]
    public void ALookupOfTheSmallestNumberIsNotThatOfZero(string cell, string? refusal)
    {
        var formula = Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In));
        var (made, _) = Formulated(formula, 0, 4, cell, tables: [new("sizes", ["Name", "Key", "Width"], [["one", 0.0, 4.0]])]);

        var row = Assert.Single(made.Rows);
        Assert.Equal(refusal, row.Refusal?.Detail);
        if (refusal == null) Assert.Equal(4.0, Given(made, Out));
    }

    // A product past every number is on no side of a comparison: which branch of the formula it takes is not established.
    [Theory]
    [InlineData(Greater, false, 3, "1e-300", 3.0)]
    [InlineData(Greater, false, 3, "2e-300", 4.0)]
    [InlineData(Greater, false, 3, "1e10", null)]
    [InlineData(Greater, false, 3, "-1e10", null)]
    [InlineData(Less, false, 4, "1e10", null)]
    [InlineData(Less, true, 3, "1e10", null)]
    [InlineData(Equal, false, 3, "1e10", null)]
    public void AComparisonOfANumberPastEveryNumberRefusesTheRow(long comparison, bool mirrored, double savedOut, string cell,
        double? expected)
    {
        var product = new Binary(Multiply, new Num(1e300), new Ref(In));
        var limit = new Num(1.5);
        var condition = mirrored ? new Binary(comparison, limit, product) : new Binary(comparison, product, limit);
        var (made, _) = Formulated(Call(If, condition, new Num(4), new Num(3)), 1e-300, savedOut, cell);

        Assert.Null(made.Error);
        if (expected is double branch) Assert.Equal(branch, Given(made, Out));
        else
        {
            Assert.Equal("unsupported-construct", Assert.Single(made.Rows).Refusal?.Code);
            Assert.Empty(made.Added);
        }
    }

    [Theory]
    [InlineData("1073741823", 2147483646)]
    [InlineData("-1073741824", int.MinValue)]
    [InlineData("1073741824", null)]
    [InlineData("-1073741825", null)]
    public void AFormulaThatGivesAWholeNumberPastWhatIsStoredRefusesTheRow(string cell, int? expected)
    {
        var (made, _) = Formulated(new Binary(Multiply, new Num(2), new Ref(In)), 1, 2, cell, StorageType.Integer);

        if (expected is int whole) Assert.Equal(whole, Given(made, Out));
        else
        {
            var refusal = Assert.Single(made.Rows).Refusal!;
            Assert.Equal(("catalog-value", "the formula of Out gives a number the parameter cannot hold"), (refusal.Code, refusal.Detail));
            Assert.Empty(made.Added);
        }
    }

    [Theory]
    [InlineData("1e10")]
    [InlineData("-1e10")]
    public void AFormulaThatGivesNoFiniteNumberRefusesTheRow(string cell)
    {
        var (made, _) = Formulated(new Binary(Multiply, new Num(1e300), new Ref(In)), 1, 1e300, cell);

        Assert.Equal("unsupported-construct", Assert.Single(made.Rows).Refusal?.Code);
        Assert.Empty(made.Added);
    }

    [Theory]
    [InlineData("1e8", 100.0)]
    [InlineData("-1e8", -100.0)]
    [InlineData("1e10", null)]
    [InlineData("-1e10", null)]
    public void AFormulaRefusesAnOverflowThatDivisionWouldHide(string cell, double? expected)
    {
        var formula = new Binary(Multiply, new Num(1e10),
            new Binary(Divide, new Num(1e300), new Binary(Multiply, new Num(1e300), new Ref(In))));
        var (made, _) = Formulated(formula, 1e8, 100, cell);

        Assert.Null(made.Error);
        if (expected is double output) Assert.Equal(output, (double)Given(made, Out)!, 10);
        else
        {
            var row = Assert.Single(made.Rows);
            Assert.Equal("unsupported-construct", row.Refusal?.Code);
            Assert.Null(row.Type);
            Assert.Empty(made.Added);
        }
    }

    [Theory]
    [InlineData("1e-300", 4.0)]
    [InlineData("2e-300", 3.0)]
    [InlineData("1e10", null)]
    [InlineData("-1e10", null)]
    public void ALookupRefusesNonFiniteKeys(string cell, double? expected)
    {
        var formula = Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Binary(Multiply, new Num(1e300), new Ref(In)));
        var (made, _) = Formulated(formula, 1e-300, 4, cell, tables: [new("sizes", ["Name", "Key", "Width"], [["one", 1.0, 4.0]])]);

        Assert.Null(made.Error);
        if (expected is double width) Assert.Equal(width, Given(made, Out));
        else
        {
            Assert.Equal("unsupported-construct", Assert.Single(made.Rows).Refusal?.Code);
            Assert.Empty(made.Added);
        }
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
