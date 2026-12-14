using RvtIO.Cli;
using RvtIO.Sheets;
using Xunit;

namespace RvtIO.Tests;

public class SheetsCsvFormulaTests
{
    [Fact]
    public void SheetsCsv_GuardsFieldsThatStartLikeASpreadsheetFormula()
    {
        var sheet = new SheetRecord(10, "-101", "=HYPERLINK(\"x\")", null, 100, "@me", null, null, null, [], [],
            new Dictionary<string, string> { ["Zone"] = " +1, 2" });

        string[] lines = SheetsCommand.ToCsv(SheetCatalog.FromFiltered([sheet], [])).Split(Environment.NewLine);

        Assert.Equal("ElementId,Number,Name,IssueDate,Scale,DrawnBy,DesignedBy,CheckedBy,ApprovedBy,Zone,SourceElementId", lines[0]);
        Assert.Equal("10,'-101,\"'=HYPERLINK(\"\"x\"\")\",,100,'@me,,,,\"' +1, 2\",", lines[1]);
    }
}
