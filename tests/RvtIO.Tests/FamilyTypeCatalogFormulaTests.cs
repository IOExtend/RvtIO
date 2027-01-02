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

    [Fact]
    public void TheFormulaStandsOverTheCellOfItsParameter()
    {
        var made = Calculated(",Width##LENGTH##MILLIMETERS,Twice##LENGTH##MILLIMETERS\nnew,25,60");

        Assert.Equal(50, Millimetres(made, Double), 9);
    }

    // A saved parameter whose definition was not read has no name to compare a column with: a column that names nothing may be
    // it. A family that reads such a parameter refuses the catalogue; once its name is read the row can set it.
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void AColumnThatMayBeAnUnreadParameterIsNotPassedOver(bool named, bool used, bool built)
    {
        const int hidden = 120;
        var declarations = new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, default) { Name = "Width" },
            [Note] = new(Note, StorageType.String, null, false, default) { Name = "Note" },
        };
        if (named) declarations[hidden] = new(hidden, StorageType.Double, null, false, default)
            { Name = "Input", SpecType = NumberSpec };
        var formulas = new FamilyFormulas(Walker, new WideBlockWalker.Walk(), declarations, []);
        List<Parameter> saved =
        [
            new() { Id = Width, StorageType = StorageType.Double, Value = 1.0 },
            new() { Id = Note, StorageType = StorageType.String, Value = "a" },
            new() { Id = hidden, StorageType = named ? StorageType.Double : StorageType.None, Value = named ? 1.0 : null },
        ];
        var (table, error) = FamilyTypeCatalog.Parse(",Input##OTHER##\nnew,3"u8.ToArray());
        Assert.Null(error);
        var made = FamilyTypeCatalog.Synthesize(table!, FamilyTypeCatalogTests.Types(new RvtFamilyType("saved", saved)), formulas, [],
            SyntheticFamily.Leaf() with { Associations = [], UsedParameters = used ? new HashSet<long> { hidden } : new HashSet<long>() },
            id => (int)id, key => key);

        Assert.Equal(built, made.Error == null);
        if (!built) Assert.Equal("catalog-column", Assert.Single(made.Rows).Refusal?.Code);
        else if (named) Assert.Equal(3.0, Given(made, hidden));
        else Assert.Null(Given(made, hidden));
    }

    // A column of no parameter, and one that differs from a name only in a space or a case: passed over where nothing it could
    // be shapes anything. -1001 is a built-in parameter the types store.
    [Theory]
    [InlineData("Other##OTHER##", "x", Width, true, true)]
    [InlineData("Other##OTHER##", "x", -1001, true, false)]
    [InlineData("Other##OTHER##", "x", -1001, false, true)]
    [InlineData(" Width##OTHER##", "x", Width, true, false)]
    [InlineData(" note##OTHER##", "a", Note, true, true)]
    [InlineData(" note##OTHER##", "b", Note, true, false)]
    [InlineData(" note##OTHER##", "a\nsecond,b", Note, true, false)]
    [InlineData("Other##LENGTH##METERS", "1", -1002, true, true)]
    [InlineData("Other##OTHER##", "x", -1002, true, false)]
    public void AColumnOfNoParameterIsPassedOverWhereItCanShapeNothing(string column, string cell, int read, bool stored, bool built)
    {
        var made = Passed($",{column}\nnew,{cell}", read, stored);

        Assert.Equal(built, made.Error == null);
    }

    [Fact]
    public void ARowHasNoValueForAParameterAColumnMayBeTakenFor()
    {
        var made = Passed(",note##OTHER##\nnew,b", Width, stored: false);

        Assert.Null(Assert.Single(made.Rows).Type!.Parameters.Single(item => item.Id == Note).Value);
    }

    [Fact]
    public void AnUnmatchedColumnLeavesAPossibleUnusedBuiltInValueUnknown()
    {
        const string catalogue = ",Other##OTHER##\nnew,7";
        var unused = Assert.Single(Passed(catalogue, Width, stored: true).Rows);

        Assert.Null(unused.Refusal);
        var ambiguous = Assert.Single(unused.Type!.Parameters, item => item.Id == -1001);
        Assert.Null(ambiguous.Value);
        Assert.False(ambiguous.HasRevitValue);
        Assert.Equal(1.0, Assert.Single(unused.Type.Parameters, item => item.Id == Width).Value);
        Assert.Equal("catalog-column", Assert.Single(Passed(catalogue, -1001, stored: true).Rows).Refusal?.Code);
    }

    // In an 8-bit text that may be in another code page a name outside ASCII is not said to name nothing. A Cyrillic column
    // shows the code page only where it is exactly a name or a caption.
    [Theory]
    [InlineData("Grцяe##OTHER##", false, true)]
    [InlineData("Grцяe##OTHER##", true, false)]
    [InlineData("Other##OTHER##", true, true)]
    [InlineData("Прочее##OTHER##", true, false)]
    [InlineData("Grцяe##OTHER##,Описание##OTHER##", true, true)]
    [InlineData("Grцяe##OTHER##,Прочее##OTHER##", true, false)]
    public void AColumnOutsideAsciiOfAnUnsureCodePageIsNotPassedOver(string columns, bool eightBit, bool built)
    {
        var made = Passed($",{columns}\nnew{string.Concat(columns.Split(',').Select(_ => ",x"))}", Width, stored: false, eightBit);

        Assert.Equal(built, made.Error == null);
    }

    // A text outside ASCII of such a file is not known: it refuses the row where the family may read it.
    [Theory]
    [InlineData("Maя", Note, "catalog-value")]
    [InlineData("Maя", Width, null)]
    [InlineData("plain", Note, null)]
    public void ATextOutsideAsciiOfAnUnsureCodePageIsNotTaken(string cell, int read, string? code)
    {
        var made = Passed($",Note##OTHER##\nnew,{cell}", read, stored: false, eightBit: true);

        var row = Assert.Single(made.Rows);
        Assert.Equal(code, row.Refusal?.Code);
        if (code != null) return;
        Assert.Equal(cell == "plain" ? cell : null, row.Type!.Parameters.Single(item => item.Id == Note).Value);
    }

    private const int Note = 103;

    private static FamilyTypeCatalog.Made Passed(string catalogue, int read, bool stored, bool eightBit = false)
    {
        var formulas = new FamilyFormulas(Walker, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, default) { Name = "Width" },
            [Note] = new(Note, StorageType.String, null, false, default) { Name = "Note" },
        }, []);
        List<Parameter> saved =
        [
            new() { Id = Width, StorageType = StorageType.Double, Value = 1.0 },
            new() { Id = Note, StorageType = StorageType.String, Value = "a" },
        ];
        if (stored) saved.Add(new() { Id = -1001, StorageType = StorageType.Double, Value = 1.0 });
        if (stored) saved.Add(new() { Id = -1002, StorageType = StorageType.ElementId, Value = -1 });
        var (table, error) = FamilyTypeCatalog.Parse(System.Text.Encoding.UTF8.GetBytes(catalogue));
        Assert.Null(error);
        return FamilyTypeCatalog.Synthesize(table! with { EightBit = eightBit }, FamilyTypeCatalogTests.Types(new RvtFamilyType("saved", saved)), formulas, [],
            SyntheticFamily.Leaf() with { Associations = [], UsedParameters = new HashSet<long> { read } }, id => (int)id, key => key);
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

    [Theory]
    [InlineData(5, null)]
    [InlineData(6, "parameter 104 is 5, stored 6")]
    public void AFormulaOnAReportingRowIsCheckedAgainstItsStoredValue(double stored, string? mismatch)
    {
        var (walk, root) = Tree(new Num(5));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Out] = new(Out, StorageType.Double, root, true, new(stored)),
        }, []);

        Assert.Equal(mismatch, formulas.CheckStored());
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
    [InlineData(1.0000000005, false, 3.0)]
    [InlineData(1.0000000005, true, 8.0)]
    public void AnOmittedFormulaInputIsThatOfTheCurrentType(double otherInput, bool listed, double expected)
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
        Assert.Null(made.Error);
        Assert.Equal(listed ? otherInput : 1, Given(made, In));
        Assert.Equal(expected, (double)Given(made, Out)!, 6);
    }

    // A table may list a size twice.
    [Fact]
    public void OfTheRowsThatHaveTheKeysTheFirstGivesTheValue()
    {
        var formula = Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In));
        var (made, _) = Formulated(formula, 1, 3, "5",
            tables: [new("sizes", ["Name", "Key", "Width"], [["one", 6.0, 9.0], ["two", 5.0, 4.0], ["three", 5.0, 7.0]])]);

        Assert.Null(made.Error);
        Assert.Equal(4.0, Given(made, Out));
    }

    // Keys that are close but not the same may be ordered either way by Revit: rows that disagree on the value are not read.
    [Theory]
    [InlineData(true, "underdetermined")]
    [InlineData(false, "underdetermined")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public void RowsWithNearKeysThatDisagreeAreNotOrderedByTheFirst(bool nearFirst, string? code)
    {
        var near = new object[] { "one", 1000000000.0, 4.0 };
        var exact = new object[] { "two", 1000000001.0, code == null ? 4.0 : 7.0 };
        var duplicate = new object[] { "three", 1000000000.0, 7.0 };
        IReadOnlyList<IReadOnlyList<object>> rows = nearFirst ? [near, duplicate, exact] : [exact, near, duplicate];
        var formula = Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In));
        var (made, _) = Formulated(formula, 1, 3, "1000000001", tables: [new("sizes", ["Name", "Key", "Width"], rows)]);

        Assert.Equal(code, Assert.Single(made.Rows).Refusal?.Code);
        if (code == null) Assert.Equal(4.0, Given(made, Out));
    }

    [Theory]
    [InlineData(40.00000000000002, false, true, null)]
    [InlineData(40.00000000000002, true, true, null)]
    [InlineData(40.00000000000003, false, true, "underdetermined")]
    [InlineData(40.00000000000003, true, true, "underdetermined")]
    [InlineData(40.000000000000036, false, false, "underdetermined")]
    public void SizeLookupDistinguishesStoredKeysThatConvertToTheSameNumber(double second, bool reversed, bool sameConverted, string? code)
    {
        const double first = 40.00000000000002;
        var tableWalk = new WideBlockWalker.Walk();
        tableWalk.Queue.Add(1);
        void Field(string key, long count = 0, string? value = null) => tableWalk.Captures.Add(new(key,
            value == null ? WideBlockWalker.CaptureKind.Integer : WideBlockWalker.CaptureKind.Text, count, 0, value, false, 0, "x", key));
        Field("size-tables#", 1);
        Field("size-table-name", value: "sizes");
        Field("size-table-rows#", 2);
        void Row(string name, double key, double width)
        {
            Field("all:size-table-row#", 3);
            for (int column = 0; column < 3; column++)
            {
                int slot = tableWalk.Queue.Count;
                tableWalk.Queue.Add(2);
                tableWalk.Captures.Add(new("all:size-table-row@" + column, WideBlockWalker.CaptureKind.PointerClass,
                    2, 0, null, false, 0, "x", "cell", QueuePosition: slot));
                tableWalk.Captures.Add(column == 0
                    ? new("StringParameterValue.m_value", WideBlockWalker.CaptureKind.Text, 0, 0, name, false, slot, "x", "m_value")
                    : new("DoubleParameterValue.m_value", WideBlockWalker.CaptureKind.Real, 0, column == 1 ? key : width,
                        null, false, slot, "x", "m_value"));
            }
        }
        if (reversed) Row("two", second, 7);
        Row("one", first, 4);
        if (!reversed) Row("two", second, 7);
        Field("size-table-columns#", 3);
        foreach (string name in new[] { "Name", "Key", "Width" })
        {
            Field("size-table-column-name", value: name);
            Field("size-table-column-unit", value: name == "Key" ? LengthSpec : "");
            Field("size-table-column-unit", value: name == "Key" ? "autodesk.unit.unit:millimeters-1.0.1" : "");
        }

        var table = Assert.Single(FamilyFormulas.ReadTables(tableWalk));
        Assert.Equal(sameConverted, Equals(table.Rows[0][1], table.Rows[1][1]));
        var formula = Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In));
        var (made, _) = Formulated(formula, 1, 3, "40", column: "In##LENGTH##MILLIMETERS", spec: LengthSpec, tables: [table]);

        Assert.Null(made.Error);
        Assert.Equal(code, Assert.Single(made.Rows).Refusal?.Code);
        if (code == null) Assert.Equal(reversed ? 7.0 : 4.0, Given(made, Out));
    }

    [Theory]
    [InlineData(4, true, true)]
    [InlineData(4, false, true)]
    [InlineData(4, true, false)]
    [InlineData(5, true, true)]
    [InlineData(5, false, true)]
    public void SizeLookupComparesCaseOnlyAfterIgnoringShadowedRows(double otherCase, bool otherCaseFirst, bool duplicateExactCase)
    {
        IReadOnlyList<object> exact = ["one", "foo", 4.0], different = ["two", "FOO", otherCase];
        IReadOnlyList<IReadOnlyList<object>> rows = otherCaseFirst ? [different, exact] : [exact, different];
        var table = new FamilyFormulas.SizeTable("sizes", ["Name", "Key", "Width"],
            [.. rows, ["three", duplicateExactCase ? "foo" : "FOO", 7.0]]);
        var (walk, root) = Tree(Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Str("foo")));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Out] = new(Out, StorageType.Double, root, false, new(4)),
        }, [table]);

        var (values, refusal) = formulas.Evaluate(_ => null);

        if (otherCase == 4)
        {
            Assert.Null(refusal);
            Assert.Equal(4.0, values![Out]);
        }
        else
        {
            Assert.Null(values);
            Assert.Equal(("unsupported-construct", "size_lookup text of another case"), (refusal?.Code, refusal?.Detail));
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

    // What a formula gives carries that roundoff too: a row the formula gives the saved number but for the last bit holds the saved
    // one, so that what is held as saved is not taken to move.
    [Fact]
    public void AFormulaResultThatDiffersFromTheSavedValueByRoundoffOnlyKeepsTheSavedValue()
    {
        var (made, type) = Formulated(new Binary(Multiply, new Num(2), new Ref(In)), 1, Math.BitIncrement(2.0), "1");

        Assert.Same(type.Parameters[1], Assert.Single(made.Rows).Type!.Parameters[1]);
    }

    [Fact]
    public void AFormulaResultThatDiffersFromTheSavedValueByMoreThanRoundoffIsTheValueOfTheRow()
    {
        var (made, type) = Formulated(new Binary(Multiply, new Num(2), new Ref(In)), 1, 2 * (1 + 1e-14), "1");

        Assert.NotEqual(type.Parameters[1].Value, Assert.Single(made.Rows).Type!.Parameters[1].Value);
    }

    // A unitless input that the row changes is a real change: its formula result is not snapped to the saved one, however
    // little it differs. The exact input keeps the saved result.
    [Fact]
    public void AUnitlessInputChangedByOneBitIsNotSnappedAwayByItsFormulaResult()
    {
        var (made, _) = Formulated(new Binary(Multiply, new Num(2), new Ref(In)), 1, 2, "1.0000000000000002",
            column: "In##NUMBER##GENERAL");

        Assert.Equal(Math.BitIncrement(1.0), Given(made, In));
        Assert.Equal(Math.BitIncrement(2.0), Given(made, Out));
    }

    [Fact]
    public void AnExactUnitlessInputKeepsTheSavedFormulaResult()
    {
        var (made, type) = Formulated(new Binary(Multiply, new Num(2), new Ref(In)), 1, 2, "1",
            column: "In##NUMBER##GENERAL");

        Assert.Same(type.Parameters[0], Assert.Single(made.Rows).Type!.Parameters[0]);
        Assert.Same(type.Parameters[1], Assert.Single(made.Rows).Type!.Parameters[1]);
    }

    [Fact]
    public void AnUnchangedConvertedInputKeepsTheSavedFormulaResultWithinItsRoundoff()
    {
        double factor = FamilyTypeCatalog.Factor("MILLIMETERS")!.Value;
        double converted = 10 * factor;
        var (made, type) = Formulated(new Binary(Add, new Ref(In), new Num(0)), Math.BitIncrement(converted),
            Math.BitIncrement(converted), "10", column: "In##LENGTH##MILLIMETERS", spec: LengthSpec);

        Assert.Same(type.Parameters[0], Assert.Single(made.Rows).Type!.Parameters[0]);
        Assert.Same(type.Parameters[1], Assert.Single(made.Rows).Type!.Parameters[1]);
    }

    [Fact]
    public void AChangedConvertedInputDoesNotSnapItsFormulaResultToTheSavedValue()
    {
        double factor = FamilyTypeCatalog.Factor("MILLIMETERS")!.Value;
        double changed = 10.0000001 * factor;
        var (made, _) = Formulated(new Binary(Add, new Ref(In), new Num(0)), 10 * factor,
            Math.BitIncrement(changed), "10.0000001", column: "In##LENGTH##MILLIMETERS", spec: LengthSpec);
        Assert.Equal(changed, Given(made, In));
        Assert.Equal(changed, Given(made, Out));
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

    [Theory]
    [InlineData(null, 4)]
    [InlineData("a", 4)]
    [InlineData("b", 2)]
    public void ANestedLookupKeepsTheStoredWidthUntilItsCaptionChanges(string? caption, double expected)
    {
        const int instance = 20, symbol = 10, family = 999;
        const long hostCaption = 301, hostWidth = 302;
        var (walk, root) = Tree(Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In)));
        var shape = new NestedShape
        {
            Link = new(family, 1, 5, new Dictionary<long, long> { [In] = In, [Out] = Out }),
            Model = new FamilyModel([], [], []),
            Formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
            {
                [In] = new(In, StorageType.String, null, false, new(Text: "b")),
                [Out] = new(Out, StorageType.Double, root, false, new(2)),
            }, [new("sizes", ["Name", "Key", "Width"], [["one", "a", 1.0], ["two", "b", 2.0]])]),
            TypeValues = new Dictionary<long, double> { [Out] = 2 },
        };
        var host = SyntheticFamily.Leaf() with
        {
            Symbols = [new(symbol, family, [], new Dictionary<int, FamilyLocalPlane>())
            {
                Texts = new Dictionary<long, string> { [In] = "a" },
                Values = new Dictionary<long, double> { [Out] = 4 },
            }],
            Associations = caption == null ? [new(instance, Out, hostWidth)] : [new(instance, Out, hostWidth), new(instance, In, hostCaption)],
            HostTexts = new Dictionary<long, IReadOnlyList<string>> { [hostCaption] = ["a", "b"] },
        };
        var placement = new FamilyPlacement(instance, symbol, symbol, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);

        var (values, refusal) = FamilyNested.Values(shape, placement, host,
            new Dictionary<long, double> { [hostWidth] = 4, [hostCaption] = caption == "b" ? 1 : 0 });

        Assert.Null(refusal);
        Assert.Equal(expected, values![Out]);
    }

    [Theory]
    [InlineData(true, "é", null)]
    [InlineData(false, "é", 7.0)]
    [InlineData(false, "plain", 9.0)]
    public void ATextLookupCellNeedsAKnownEncodingEvenIfItLooksLikeTheSavedText(bool legacy, string cell, double? expected)
    {
        var (walk, root) = Tree(Call(21, new Str("sizes"), new Str("Width"), new Num(3), new Ref(In)));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [In] = new(In, StorageType.String, null, false, new(Text: "й")) { Name = "Caption" },
            [Out] = new(Out, StorageType.Double, root, false, new(4)) { Name = "Width" },
        }, [new("sizes", ["Name", "Key", "Width"], [["one", "й", 4.0], ["two", "é", 7.0], ["three", "plain", 9.0]])]);
        var saved = new RvtFamilyType("saved",
        [
            new() { Id = In, StorageType = StorageType.String, Value = "й" },
            new() { Id = Out, StorageType = StorageType.Double, Value = 4.0 },
        ]);
        var encoding = legacy ? System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1252)! : System.Text.Encoding.UTF8;
        var (table, error) = FamilyTypeCatalog.Parse(encoding.GetBytes($",Caption##OTHER##\nnew, {cell} \t"));
        Assert.Null(error);
        Assert.Equal(legacy, table!.EightBit);
        Assert.Equal(legacy ? " й \t" : $" {cell} \t", Assert.Single(table.Rows).Cells[0]);

        var made = FamilyTypeCatalog.Synthesize(table, FamilyTypeCatalogTests.Types(saved), formulas, [], null, id => (int)id, key => key);

        Assert.Null(made.Error);
        var row = Assert.Single(made.Rows);
        if (expected is double width)
        {
            Assert.Null(row.Refusal);
            Assert.Equal(cell, Given(made, In));
            Assert.Equal(width, Given(made, Out));
        }
        else
        {
            Assert.Equal("catalog-value", row.Refusal?.Code);
            Assert.Contains("code page", row.Refusal!.Detail);
            Assert.Null(row.Type);
            Assert.Empty(made.Added);
        }
    }

    [Theory]
    [InlineData("Key", "catalog-value")]
    [InlineData("Ключ", null)]
    public void AColumnNameInCyrillicShowsTheCodePageOfAnEightBitText(string column, string? refused)
    {
        var (walk, root) = Tree(Looked("word"));
        var formulas = new FamilyFormulas(Walker, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [1] = new(1, StorageType.String, root, false, default) { Name = "Word" },
            [9] = new(9, StorageType.String, null, false, new(Text: "нет")) { Name = column },
        }, [new("sizes", ["", "type", "word"], [["1", "a", "first"]])]);
        static Parameter Text(int id, string value) => new() { Id = id, StorageType = StorageType.String, Value = value };
        var types = FamilyTypeCatalogTests.Types(new RvtFamilyType("saved", [Text(1, "none"), Text(9, "нет")]));
        var (table, _) = FamilyTypeCatalog.Parse(System.Text.Encoding.UTF8.GetBytes($",{column}##OTHER##\nnew,нет"));

        var made = FamilyTypeCatalog.Synthesize(table! with { EightBit = true }, types, formulas, [], null, id => (int)id, key => key);

        Assert.Equal(refused, Assert.Single(made.Rows).Refusal?.Code);
    }
}
