using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The formulas and the size tables of a family document are read from its record and calculated: the flange families
/// loaded into the sample valve (the documents of blocks 8 and 10) give their sizes by a table that a nominal diameter picks a
/// row of.</summary>
public class FamilyFormulaTests
{
    private const double FeetPerMillimetre = 1 / 304.8;
    // The ids of the two documents are those of the elements in the file; the host reads them from its families (see
    // NestedFamilyLinkTests).
    private const long Din2633Owner = 9999520, Din2633Radius = 10000091, Din2633Outer = 10000090;
    private const int Din2633Block = 8;

    private static (FamilyFormulas Formulas, RootStorage Root) Open(long owner, int block)
    {
        var root = RootStorage.OpenRead(TestFiles.FindRelative("families/gate-valve.rfa"));
        var (formulas, error) = FamilyFormulas.Read(root, owner, null, null, block);
        return (formulas ?? throw new Xunit.Sdk.XunitException("not read: " + error), root);
    }

    // Every formula of the family reproduces the value the file stores for it: the table is read and the formulas are calculated
    // the way Revit does, or this is not shown.
    [SkippableTheory]
    [InlineData(Din2633Owner, Din2633Block)]
    [InlineData(10161440L, 10)]
    public void EveryFormulaReproducesItsStoredValue(long owner, int block)
    {
        var (formulas, root) = Open(owner, block);
        using (root)
        {
            Assert.NotEmpty(formulas.Driven);
            Assert.Null(formulas.CheckStored());
        }
    }

    [SkippableFact]
    public void ARadiusPicksTheRowsOfTheSizeTableForTheSizesOfTheFlange()
    {
        var (formulas, root) = Open(Din2633Owner, Din2633Block);
        using (root)
        {
            // DN 80: the outer diameter of the flange is 200 mm.
            var (values, refusal) = formulas.Evaluate(id => id == Din2633Radius ? 40 * FeetPerMillimetre : null);

            Assert.Null(refusal);
            Assert.Equal(200 * FeetPerMillimetre, values![Din2633Outer], 12);
        }
    }

    [SkippableFact]
    public void ARadiusThatNoRowOfTheTableHasGetsTheDefaultOfTheFormula()
    {
        var (formulas, root) = Open(Din2633Owner, Din2633Block);
        using (root)
        {
            var (values, refusal) = formulas.Evaluate(id => id == Din2633Radius ? 41 * FeetPerMillimetre : null);

            // The formula gives the diameter of the flange as its default, which is what a size no row has takes.
            Assert.Null(refusal);
            Assert.Equal(82 * FeetPerMillimetre, values![Din2633Outer], 12);
        }
    }

    [SkippableFact]
    public void TheTableHasARowForEveryNominalDiameterOfTheValve()
    {
        var (formulas, root) = Open(Din2633Owner, Din2633Block);
        using (root)
        {
            var table = Assert.Single(formulas.Tables);

            Assert.Equal("ГеометрияФланца DIN 2633 PN16", table.Name);
            Assert.Equal(24, table.Rows.Count);
            foreach (int diameter in new[] { 50, 65, 80, 100, 125, 150, 200, 250, 300, 350, 400, 450, 500, 600 })
                Assert.Contains(table.Rows, row => Math.Abs((double)row[1] - diameter * FeetPerMillimetre) < 1e-9);
            Assert.Equal(["", "DN", "D", "k", "d4", "b", "Massa", "n", "d2", "f"], table.Columns);
        }
    }

    // A file made to nest its formulas deeper than the limit must not use up the stack: the type is refused with the reason.
    [SkippableFact]
    public void FormulasNestedDeeperThanTheLimitAreRefused()
    {
        var (formulas, root) = Open(Din2633Owner, Din2633Block);
        using (root)
        {
            var (values, refusal) = formulas.Evaluate(id => id == Din2633Radius ? 40 * FeetPerMillimetre : null, maxDepth: 2);

            Assert.Null(values);
            Assert.Equal("unsupported-construct", refusal!.Code);
            Assert.Contains("nested deeper than 2", refusal.Detail);
        }
    }

    // The cells of a size table are found without searching the whole record for each one: that took hours for a family of a few
    // megabytes. Searching would take this table about a minute; reading it once takes well under a second.
    [Fact]
    public void ASizeTableOfThousandsOfRowsIsReadWithoutSearchingTheRecordForEachCell()
    {
        const int rows = 5000, columns = 10;
        var walk = new WideBlockWalker.Walk();
        walk.Queue.Add(1);
        var cells = new List<WideBlockWalker.Capture>();
        void Field(string key, long integer = 0, string? text = null) => walk.Captures.Add(new(key,
            text == null ? WideBlockWalker.CaptureKind.Integer : WideBlockWalker.CaptureKind.Text, integer, 0, text, false, 0, "x", key));

        Field("size-tables#", 1);
        Field("size-table-name", text: "sizes");
        Field("size-table-rows#", rows);
        for (int row = 0; row < rows; row++)
        {
            Field("all:size-table-row#", columns);
            for (int column = 0; column < columns; column++)
            {
                int cell = walk.Queue.Count;
                walk.Queue.Add(2);
                walk.Captures.Add(new("all:size-table-row@" + column, WideBlockWalker.CaptureKind.PointerClass, 2, 0, null, false, 0,
                    "x", "cell", QueuePosition: cell));
                cells.Add(new("DoubleParameterValue.m_value", WideBlockWalker.CaptureKind.Real, 0, row * columns + column, null, false,
                    cell, "DoubleParameterValue", "m_value"));
            }
        }
        Field("size-table-columns#", columns);
        for (int column = 0; column < columns; column++)
        {
            Field("size-table-column-name", text: "c" + column);
            Field("size-table-column-unit", text: "");
            Field("size-table-column-unit", text: "");
        }
        walk.Captures.AddRange(cells);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var table = Assert.Single(FamilyFormulas.ReadTables(walk));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
        Assert.Equal(rows, table.Rows.Count);
        Assert.Equal((double)(rows * columns - 1), table.Rows[^1][^1]);
        Assert.Equal((double)(columns + 2), table.Rows[1][2]);
    }

    // Sums, differences, products and quotients (1 to 4) of a parameter do not break off anywhere they are tried; a power, a
    // comparison or a function of it, an absolute value (14) among them, may bend. A function of a number (the sine, 1) is a number.
    [Theory]
    [InlineData("BinaryOperatorExpression.m_binaryOperator", 1, true, false)]
    [InlineData("BinaryOperatorExpression.m_binaryOperator", 4, true, false)]
    [InlineData("BinaryOperatorExpression.m_binaryOperator", 5, true, true)]
    [InlineData("BinaryOperatorExpression.m_binaryOperator", 8, true, true)]
    [InlineData("FunctionExpression.m_function", 14, true, true)]
    [InlineData("FunctionExpression.m_function", 10, true, true)]
    [InlineData("FunctionExpression.m_function", 1, false, false)]
    public void AFormulaWithAFunctionOrAComparisonOfAParameterMayBend(string key, long value, bool ofParameter, bool bends)
    {
        // The expression 1 is of the expression 2 in parentheses, which is the expression 3: a parameter or a number.
        var walk = new WideBlockWalker.Walk();
        void Capture(string name, long integer, int slot, int child = -1) =>
            walk.Captures.Add(new(name, WideBlockWalker.CaptureKind.Integer, integer, 0, null, false, slot, "x", name, QueuePosition: child));
        Capture(key, value, 1);
        Capture("child", 0, 1, 2);
        Capture("ParenExpression.m_pSubexpression", 0, 2, 3);
        Capture(ofParameter ? "formula-reference" : "NumberConstantExpression.m_value", 5, 3);

        Assert.Equal(bends, new FamilyFormulas(null!, walk, [], []).Bends);
    }

    // The family and each type of it keep a copy of the parameters with their formulas: a two-type family stores one parameter
    // list in the family and one inline in each pair of the type table, and what a formula calculates from a parameter is found
    // across all of them.
    [Theory]
    [InlineData(false, new long[0])]
    [InlineData(true, new long[] { 75 })]
    public void WhatFormulasCalculateFromAParameterIsFoundInATwoTypeFamily(bool formula, long[] calculated)
    {
        using var source = new StandaloneFamilyParameterTests();
        string path = source.CreateSource(shape: formula
            ? new StandaloneFamilyParameterTests.FamilyShape(BuiltInCategory.OST_GenericModel, Formula: true) : null);
        using var root = RootStorage.OpenRead(path);
        var (formulas, error) = FamilyFormulas.Read(root, 70, null, null, 0);

        Assert.Null(error);
        Assert.NotNull(formulas);
        // 75 is the formula-driven parameter of the fixture, calculated from 71 in every parameter list.
        Assert.Equal(calculated, formulas!.CalculatedFrom(71)?.Order());
        Assert.Empty(formulas.CalculatedFrom(75)!);
    }

    // The columns of a size table are counted by the file: a count the record cannot hold, or a negative one, is not read, and no
    // array is made from it.
    [Theory]
    [InlineData(-1, 10)]
    [InlineData(11, 10)]
    [InlineData(long.MaxValue, 5)]
    [InlineData(1, 0)]
    public void ACountTheRecordCannotHoldIsNotRead(long count, long available)
    {
        Assert.Throws<RvtWriteRefusedException>(() => FamilyFormulas.Count(count, available));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 10)]
    [InlineData(10, 10)]
    public void ACountTheRecordCanHoldIsRead(long count, long available)
    {
        Assert.Equal((int)count, FamilyFormulas.Count(count, available));
    }

    // A table of sizes named by a text: the first column names the row, the others are what size_lookup matches its keys with, in
    // order, a text by a text and a number by a number.
    private static FamilyFormulas.SizeTable Sizes() => new("sizes", ["", "type", "outer", "wall"],
    [
        ["a", "20x2", 0.07, 0.007], ["b", "20x3", 0.07, 0.01], ["c", "32x2", 0.1, 0.007], ["d", "32x2", 0.1, 0.01],
    ]);

    [Fact]
    public void ATextKeyPicksTheRowsWhoseColumnIsThatText()
    {
        var table = Sizes();

        var rows = FamilyFormulas.RowsOf(table, [new(Text: "20x3")]);

        Assert.Equal("b", Assert.Single(rows!)[0]);
        Assert.Empty(FamilyFormulas.RowsOf(table, [new(Text: "20x4")])!);
        // A number is no text: no row is a key by its looks.
        Assert.Empty(FamilyFormulas.RowsOf(table, [new(20)])!);
    }

    [Fact]
    public void ATextKeyAndANumberKeyPickTheRowThatHasBoth()
    {
        var table = Sizes();

        var rows = FamilyFormulas.RowsOf(table, [new(Text: "32x2"), new(0.1)]);

        Assert.Equal(["c", "d"], rows!.Select(row => row[0]));
        Assert.Equal("c", Assert.Single(FamilyFormulas.RowsOf(table, [new(Text: "32x2"), new(0.1), new(0.007)])!)[0]);
    }

    // Whether Revit tells the case of a text apart is not known: a key that a row of another case would match too is not read.
    [Fact]
    public void ATextKeyThatARowOfAnotherCaseWouldMatchTooIsNotRead()
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "type", "outer"], [["a", "x", 1.0], ["b", "X", 2.0]]);

        Assert.Null(FamilyFormulas.RowsOf(table, [new(Text: "x")]));
        Assert.Null(FamilyFormulas.RowsOf(table, [new(Text: "X")]));
        Assert.Equal("a", Assert.Single(FamilyFormulas.RowsOf(table, [new(Text: "x"), new(1)])!)[0]);
    }

    // Rows of another case that give the asked column the same number as the exact row cannot change what the formula gives,
    // whichever way Revit tells the case apart; a different number, or no exact row, leaves the key unread.
    [Fact]
    public void ARowOfAnotherCaseThatGivesTheColumnTheSameNumberDoesNotMakeTheKeyUnread()
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "type", "outer"],
            [["a", "x", 1.0], ["b", "X", 1.0], ["c", "y", 1.0], ["d", "Y", 2.0], ["e", "Z", 3.0]]);

        Assert.Equal("a", Assert.Single(FamilyFormulas.RowsOf(table, [new(Text: "x")], 2)!)[0]);
        Assert.Null(FamilyFormulas.RowsOf(table, [new(Text: "y")], 2));
        Assert.Null(FamilyFormulas.RowsOf(table, [new(Text: "z")], 2));
    }

    // A size a table lists twice gives its value, whichever row is meant; rows that differ in the column asked for leave it unread.
    [Fact]
    public void RowsThatRepeatTheKeysGiveTheirValueWhereTheyAgreeOnTheColumn()
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "type", "outer", "wall"],
            [["a", "x", 1.0, 0.1], ["b", "x", 1.0, 0.2], ["c", "y", 2.0, 0.3]]);

        var rows = FamilyFormulas.RowsOf(table, [new(Text: "x")], 2)!;

        Assert.Equal(2, rows.Count);
        Assert.True(FamilyFormulas.Agree(rows, 2));
        Assert.False(FamilyFormulas.Agree(FamilyFormulas.RowsOf(table, [new(Text: "x")], 3)!, 3));
    }

    // A key that no row has gets the default of the formula only where the key could have been found: a column in a unit that is not
    // known has no numbers, and a text where the key is a number (or the other way) is no size to tell the key apart by.
    [Fact]
    public void AKeyNoRowHasGetsTheDefaultOnlyWhereTheColumnCouldHaveHadIt()
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "type", "outer", "cut"],
            [["a", "x", 1.0, double.NaN], ["b", "y", 2.0, double.NaN]]);

        Assert.True(FamilyFormulas.KeysFit(table, [new(Text: "z"), new(3)]));
        Assert.False(FamilyFormulas.KeysFit(table, [new(Text: "z"), new(3), new(4)]));
        Assert.False(FamilyFormulas.KeysFit(table, [new(5)]));
        Assert.False(FamilyFormulas.KeysFit(table, [new(Text: "z"), new(Text: "w")]));
    }

    // A separator row with empty cells is no size a key other than zero could have been.
    [Theory]
    [InlineData("", 3.0, true)]
    [InlineData("", 0.0, false)]
    [InlineData("-", 3.0, false)]
    public void AnEmptyCellOfANumberColumnIsNoRowOfAKey(string cell, double key, bool fits)
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "outer"], [["a", 1.0], ["", cell]]);

        Assert.Equal(fits, FamilyFormulas.KeysFit(table, [new(key)]));
    }

    // A blank cell stands for no number only in a column that is numbers in a known unit: beside text, beside a unit that is not
    // known, or in a column with nothing else, the blank is not taken as a row that lacks the key.
    [Theory]
    [InlineData("1.0", true)]
    [InlineData("text", false)]
    [InlineData("nan", false)]
    [InlineData("", false)]
    public void ABlankCellFitsANumberKeyOnlyInAKnownNumberColumn(string other, bool fits)
    {
        object sibling = other switch { "nan" => double.NaN, "" => "", "text" => "x", _ => double.Parse(other, System.Globalization.CultureInfo.InvariantCulture) };
        var table = new FamilyFormulas.SizeTable("sizes", ["", "outer"], [["a", sibling], ["b", ""]]);

        Assert.Equal(fits, FamilyFormulas.KeysFit(table, [new(3)]));
    }

    [Fact]
    public void ASingleBlankCellIsNoRowOfANumberKey()
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "outer"], [["a", ""]]);

        Assert.False(FamilyFormulas.KeysFit(table, [new(3)]));
    }

    // The tolerance of a lookup is relative, so a key of zero with the noise of a sum is close to no zero: the row is there all the
    // same, and the default of the formula is not what the size gets.
    [Fact]
    public void AKeyOfZeroWithRoundingNoiseIsNotTakenForASizeTheTableLacks()
    {
        var table = new FamilyFormulas.SizeTable("sizes", ["", "type", "outer"], [["a", "x", 0.0], ["b", "y", 1.0]]);
        double noise = 0.1 * 3 - 0.3;

        Assert.NotEqual(0, noise);
        Assert.Empty(FamilyFormulas.RowsOf(table, [new(Text: "x"), new(noise)])!);
        Assert.True(FamilyFormulas.HasNear(table, [new(Text: "x"), new(noise)]));
        Assert.False(FamilyFormulas.HasNear(table, [new(Text: "y"), new(noise)]));
        Assert.False(FamilyFormulas.HasNear(table, [new(Text: "x"), new(1e-6)]));
    }

    // A column of texts is told by what the file says of it, not by its cells: an empty cell of a column of numbers is kept as
    // an empty text, whether the unit of the column is known or not.
    [Fact]
    public void OnlyAColumnWithNeitherASpecificationNorAUnitIsOneOfTexts()
    {
        var walk = new WideBlockWalker.Walk();
        walk.Queue.Add(1);
        var cells = new List<WideBlockWalker.Capture>();
        void Field(string key, long integer = 0, string? text = null) => walk.Captures.Add(new(key,
            text == null ? WideBlockWalker.CaptureKind.Integer : WideBlockWalker.CaptureKind.Text, integer, 0, text, false, 0, "x", key));
        (string Name, string Spec, string Unit)[] columns =
        [
            ("", "", ""), ("word", "", ""),
            ("length", "autodesk.spec.aec:length-2.0.1", "autodesk.unit.unit:millimeters-1.0.1"),
            ("load", "autodesk.spec.aec.structural:linearForce-2.0.0", "autodesk.unit.unit:kilonewtonsPerMeter-1.0.1"),
            ("count", "autodesk.spec.aec:number-2.0.0", ""),
        ];
        Field("size-tables#", 1);
        Field("size-table-name", text: "sizes");
        Field("size-table-rows#", 1);
        Field("all:size-table-row#", columns.Length);
        for (int column = 0; column < columns.Length; column++)
        {
            int cell = walk.Queue.Count;
            walk.Queue.Add(2);
            walk.Captures.Add(new("all:size-table-row@" + column, WideBlockWalker.CaptureKind.PointerClass, 2, 0, null, false, 0,
                "x", "cell", QueuePosition: cell));
            cells.Add(new("StringParameterValue.m_value", WideBlockWalker.CaptureKind.Text, 0, 0, column < 2 ? "a" : "", false,
                cell, "StringParameterValue", "m_value"));
        }
        Field("size-table-columns#", columns.Length);
        foreach (var (name, spec, unit) in columns)
        {
            Field("size-table-column-name", text: name);
            Field("size-table-column-unit", text: spec);
            Field("size-table-column-unit", text: unit);
        }
        walk.Captures.AddRange(cells);

        var table = Assert.Single(FamilyFormulas.ReadTables(walk));

        Assert.Equal([0, 1], table.TextColumns.Order());
    }

    // The unit of a column nobody asks for need not be known: a force per metre is no length, but a table with such a column
    // still gives the sizes. Its numbers are none; a column in a unit that is known is read as ever.
    [Fact]
    public void AColumnInAUnitThatIsNotKnownIsReadAndHasNoNumbers()
    {
        var walk = new WideBlockWalker.Walk();
        walk.Queue.Add(1);
        var cells = new List<WideBlockWalker.Capture>();
        void Field(string key, long integer = 0, string? text = null) => walk.Captures.Add(new(key,
            text == null ? WideBlockWalker.CaptureKind.Integer : WideBlockWalker.CaptureKind.Text, integer, 0, text, false, 0, "x", key));
        Field("size-tables#", 1);
        Field("size-table-name", text: "sizes");
        Field("size-table-rows#", 1);
        Field("all:size-table-row#", 2);
        for (int column = 0; column < 2; column++)
        {
            int cell = walk.Queue.Count;
            walk.Queue.Add(2);
            walk.Captures.Add(new("all:size-table-row@" + column, WideBlockWalker.CaptureKind.PointerClass, 2, 0, null, false, 0,
                "x", "cell", QueuePosition: cell));
            cells.Add(new("DoubleParameterValue.m_value", WideBlockWalker.CaptureKind.Real, 0, 12 + column, null, false,
                cell, "DoubleParameterValue", "m_value"));
        }
        Field("size-table-columns#", 2);
        foreach (string unit in new[] { "autodesk.unit.unit:millimeters-1.0.1", "autodesk.unit.unit:kilonewtonsPerMeter-1.0.1" })
        {
            Field("size-table-column-name", text: unit.Contains("milli") ? "length" : "load");
            Field("size-table-column-unit", text: "");
            Field("size-table-column-unit", text: unit);
        }
        walk.Captures.AddRange(cells);

        var table = Assert.Single(FamilyFormulas.ReadTables(walk));

        Assert.Equal(["length", "load"], table.Columns);
        Assert.Equal(12 / 304.8, (double)table.Rows[0][0], 12);
        Assert.True(double.IsNaN((double)table.Rows[0][1]));
    }
}
