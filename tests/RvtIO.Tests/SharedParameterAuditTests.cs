using System.Text;
using RvtIO.Cli;
using RvtIO.Diagnostics;
using Xunit;

namespace RvtIO.Tests;

public sealed class SharedParameterAuditTests
{
    private const string Header = "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION";
    private static readonly Guid A = new("10000000-0000-0000-0000-000000000001");
    private static readonly Guid B = new("10000000-0000-0000-0000-000000000002");
    private static readonly Guid C = new("10000000-0000-0000-0000-000000000003");
    private static readonly Guid D = new("10000000-0000-0000-0000-000000000004");
    private static readonly Guid E = new("10000000-0000-0000-0000-000000000005");

    [Fact]
    public void PairsByGuidAndRetainsTheRowsBehindEachCollision()
    {
        var report = SharedParameterAudit.Compare(new([
            Model(10, A, "Original", "LENGTH", description: "Stored"), Model(20, B, "Shared Name", "TEXT"),
            Model(30, C, "Duplicate", "TEXT"), Model(31, C, "Duplicate", "TEXT"),
            Model(40, E, "Family", "FAMILYTYPE", category: -2000011),
        ], []), Parse(
            Row(A, "New name", "AREA", description: ""), Row(C, "Duplicate"), Row(C, "Duplicate", "INTEGER"),
            Row(D, "shared name"), Row(E, "Family", "FAMILYTYPE", "-2000014")));

        Assert.Equal(new[] { "name-mismatch", "description-mismatch", "incompatible-type" }, report.Parameters[0].Findings);
        Assert.Equal("model-only", Assert.Single(report.Parameters[1].Findings));
        Assert.Equal(new[] { "duplicate-model-guid", "duplicate-fop-guid" }, report.Parameters[2].Findings);
        Assert.Equal(new long[] { 30, 31 }, report.Parameters[2].Model.Select(item => item.ElementId));
        Assert.Equal(new[] { 3, 4 }, report.Parameters[2].Fop.Select(item => item.Line));
        Assert.Equal("fop-only", Assert.Single(report.Parameters[3].Findings));
        Assert.Equal("incompatible-type", Assert.Single(report.Parameters[4].Findings));
        var collision = Assert.Single(report.NameCollisions);
        Assert.Equal("Shared Name", collision.Name);
        Assert.Equal(new[] { B, D }, collision.Guids);
    }

    [Fact]
    public void MarksUnknownFieldsAndDoesNotAssertAbsenceFromAPartialInventory()
    {
        var report = SharedParameterAudit.Compare(new([
            Model(10, A, "Unknown", null), Model(20, B, "Family", "FAMILYTYPE"),
            Model(30, C, "Verified", "TEXT", description: ""),
        ], [new(90, "unreadable-definition")]), Parse(
            Row(A, "Unknown", "TEXT", description: ""), Row(B, "Family", "FAMILYTYPE", "-2000014"),
            Row(C, "Verified", "text", description: ""), Row(D, "Unknown model GUID")));

        Assert.Equal(new[] { "description-unverified", "type-unverified" }, report.Parameters[0].Findings);
        Assert.Equal("type-unverified", Assert.Single(report.Parameters[1].Findings));
        Assert.Empty(report.Parameters[2].Findings);
        Assert.Equal("not-confirmed-in-model", Assert.Single(report.Parameters[3].Findings));
        Assert.Equal(90, Assert.Single(report.UnreadableDefinitions).ElementId);
    }

    [Theory]
    [InlineData("PARAM\tbroken\tName\tTEXT\t\t1\t1", "GUID")]
    [InlineData("PARAM\t10000000-0000-0000-0000-000000000001\tName\tFAMILYTYPE\t\t1\t1", "DATACATEGORY")]
    [InlineData("PARAM 10000000-0000-0000-0000-000000000001 bad columns", "tab-delimited")]
    public void RejectsInvalidRowsBeforeWritingAReport(string row, string message)
    {
        string fop = TestFiles.Scratch(Guid.NewGuid() + ".txt");
        string report = fop + ".json";
        File.WriteAllText(fop, Header + "\n" + row, Encoding.Unicode);
        try
        {
            using var error = new StringWriter();
            int result = SharedParameterAuditCommand.Run([fop + ".rvt", fop, "--report", report], TextWriter.Null, error);
            Assert.Equal(RvtExitCodes.InputError, result);
            Assert.Contains("line 2", error.ToString());
            Assert.Contains(message, error.ToString());
            Assert.False(File.Exists(report));
        }
        finally
        {
            File.Delete(fop);
        }
    }

    [Fact]
    public void RejectsAnOutputPathThatNamesEitherInput()
    {
        string model = TestFiles.Scratch("audit-source.rvt");
        string fop = TestFiles.Scratch("audit-source.txt");
        foreach (string input in new[] { model, fop })
        {
            using var error = new StringWriter();
            Assert.Equal(RvtExitCodes.Usage,
                SharedParameterAuditCommand.Run([model, fop, "--report", input], TextWriter.Null, error));
            Assert.Contains("distinct from both inputs", error.ToString());
        }
    }

    private static List<SharedParameterAudit.FopParameter> Parse(params string[] rows) =>
        SharedParameterAudit.ParseFop(new StringReader(Header + "\n" + string.Join('\n', rows)));

    private static string Row(Guid guid, string name, string type = "TEXT", string category = "", string? description = null)
    {
        string row = $"PARAM\t{guid}\t{name}\t{type}\t{category}\t1\t1";
        return description == null ? row : row + "\t" + description;
    }

    private static SharedParameterInventory.Definition Model(long id, Guid guid, string name, string? type, long? category = null,
        string? description = null) => new(id, guid, name, description, type, category, "TestDefinition", null);
}
