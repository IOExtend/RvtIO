using OpenMcdf;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The formulas and the size tables of a family document are read from its record and calculated: the flange families
/// loaded into the AquaFix valve (the documents of blocks 8 and 10) give their sizes by a table that a nominal diameter picks a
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
        var root = RootStorage.OpenRead(TestFiles.FindRelative("families/aquafix-valve.rfa"));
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
}
