using OpenMcdf;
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
    public void ARadiusThatNoRowOfTheTableHasIsRefusedNotApproximated()
    {
        var (formulas, root) = Open(Din2633Owner, Din2633Block);
        using (root)
        {
            var (values, refusal) = formulas.Evaluate(id => id == Din2633Radius ? 41 * FeetPerMillimetre : null);

            Assert.Null(values);
            Assert.Equal("underdetermined", refusal!.Code);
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
}
