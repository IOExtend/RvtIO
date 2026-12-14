using System.Security.Cryptography;
using OpenMcdf;
using RvtIO.Cli;
using RvtIO.Diagnostics;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Replacing the GUID, name and description of shared parameters a model already holds (docs/shared-parameter-swap.md).
/// The model tests run on the Autodesk sample projects of the private fixture folder and are skipped without them.</summary>
public sealed class SharedParameterSwapTests : IDisposable
{
    private static readonly Guid A = new("20000000-0000-0000-0000-000000000001");
    private static readonly Guid B = new("20000000-0000-0000-0000-000000000002");
    private static readonly Guid C = new("20000000-0000-0000-0000-000000000003");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvtio-swap-" + Guid.NewGuid().ToString("N"));

    public SharedParameterSwapTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static SharedParameterSwapWriter.Swap Swap(Guid from, Guid to, string name = "Name") => new(from, to, name, null, null, null);

    [Theory]
    [InlineData("", "invalid-parameter-value")]
    [InlineData("Bad:Name", "invalid-parameter-value")]
    [InlineData("Line\nBreak", "invalid-parameter-value")]
    public void Validate_RefusesNamesRevitDoesNotAccept(string name, string kind)
    {
        var ex = Assert.Throws<RvtWriteRefusedException>(() => SharedParameterSwapWriter.Validate([Swap(A, B, name)]));
        Assert.Equal(kind, ex.Kind);
    }

    [Fact]
    public void Validate_RefusesAnEmptyGuid_AListedParameterTwice_AndTwoParametersUnderOneGuid()
    {
        Assert.Equal("invalid-parameter-value",
            Assert.Throws<RvtWriteRefusedException>(() => SharedParameterSwapWriter.Validate([Swap(Guid.Empty, B)])).Kind);
        Assert.Equal("invalid-parameter-value",
            Assert.Throws<RvtWriteRefusedException>(() => SharedParameterSwapWriter.Validate([Swap(A, B), Swap(A, C, "Other")])).Kind);
        Assert.Equal("parameter-merge",
            Assert.Throws<RvtWriteRefusedException>(() => SharedParameterSwapWriter.Validate([Swap(A, C), Swap(B, C, "Other")])).Kind);
        SharedParameterSwapWriter.Validate([Swap(A, B), Swap(B, A, "Other")]); // two parameters may trade GUIDs
    }

    [Fact]
    public void SwapSharedParameters_RefusesAnOutputOfAnotherKindBeforeReadingTheSource()
    {
        string missing = Path.Combine(_folder, "missing.rvt");
        var swap = new RvtSharedParameterSwap(A, B, "Name");
        Assert.Equal("unsupported-parameter-file",
            Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SwapSharedParameters(missing, Path.Combine(_folder, "out.rfa"), [swap])).Kind);
        Assert.Equal("unsupported-parameter-file",
            Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SwapSharedParameters(Path.Combine(_folder, "in.ifc"), Path.Combine(_folder, "out.ifc"), [swap])).Kind);
    }

    [Fact]
    public void ReadMap_TakesTheNameDescriptionAndTypeFromTheRowOfTheNewGuid()
    {
        var rows = new Dictionary<Guid, SharedParameterAudit.FopParameter>
        {
            [B] = new(7, B, "Width", "length", null, "Clear width"),
            [C] = new(8, C, "Kept", "TEXT", null, null),
        };
        var swaps = SharedParameterSwapCommand.ReadMap($"# old new\r\n{A} {B}\r\n\r\n  {C}  \r\n", guid => rows[guid]);

        Assert.Equal([new(A, B, "Width", "Clear width", "LENGTH", null), new RvtSharedParameterSwap(C, C, "Kept", null, "TEXT", null)], swaps);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("20000000-0000-0000-0000-000000000001 20000000-0000-0000-0000-000000000002 extra")]
    [InlineData("# only a comment")]
    public void ReadMap_RefusesALineItCannotRead_AndAnEmptyMap(string text) =>
        Assert.Throws<InvalidDataException>(() => SharedParameterSwapCommand.ReadMap(text, _ => throw new InvalidOperationException()));

    [Fact]
    public void Cli_PrintsUsageForAWrongArgumentCount()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(RvtExitCodes.Usage, SharedParameterSwapCommand.Run(["one", "two"], output, error));
        Assert.Contains("swap-shared-parameters", error.ToString());
    }

    [SkippableFact]
    public void Swap_ReplacesGuidNameAndDescription_AndLeavesTheSourceAsItWas()
    {
        string source = Local("rst_basic_sample_project.rvt");
        string before = Sha256(source);
        var inventory = SharedParameterInventory.Read(source);
        var target = inventory.Definitions.First(d => d.DataType is not null && inventory.Definitions.Count(o => o.Name == d.Name) == 1);
        var newGuid = Guid.NewGuid();
        string output = Path.Combine(_folder, "swapped.rvt");

        var result = RvtWriter.SwapSharedParameters(source, output,
            [new RvtSharedParameterSwap(target.Guid, newGuid, target.Name + " New", "New tooltip", target.DataType, target.DataCategory)]);

        Assert.True(result.RewrittenRecordCount >= 1);
        Assert.Equal(before, Sha256(source));
        var after = SharedParameterInventory.Read(output);
        Assert.Equal(inventory.Definitions.Count, after.Definitions.Count);
        Assert.DoesNotContain(after.Definitions, d => d.Guid == target.Guid);
        var swapped = Assert.Single(after.Definitions, d => d.Guid == newGuid);
        Assert.Equal((target.ElementId, target.Name + " New", "New tooltip", target.DataType, target.DataCategory),
            (swapped.ElementId, swapped.Name, swapped.Description, swapped.DataType, swapped.DataCategory));
        Assert.Equal(inventory.Definitions.Where(d => d.ElementId != target.ElementId),
            after.Definitions.Where(d => d.ElementId != target.ElementId));

        // The document's GUID table no longer knows the old GUID, and the result swaps back to an equal inventory.
        using (var root = RootStorage.OpenRead(output))
        {
            byte[] latest = PagedGzipStream.Read(root, "Global", "Latest")!;
            Assert.DoesNotContain(SharedParameterSwapWriter.GuidNeedles(target.Guid), n => latest.AsSpan().IndexOf(n) >= 0);
            Assert.True(latest.AsSpan().IndexOf(newGuid.ToByteArray()) >= 0);
        }
        Assert.Equal("parameter-not-found", Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SwapSharedParameters(output,
            Path.Combine(_folder, "again.rvt"), [new RvtSharedParameterSwap(target.Guid, Guid.NewGuid(), target.Name)])).Kind);
        string back = Path.Combine(_folder, "back.rvt");
        RvtWriter.SwapSharedParameters(output, back,
            [new RvtSharedParameterSwap(newGuid, target.Guid, target.Name, target.Description ?? "", target.DataType, target.DataCategory)]);
        Assert.Equal(inventory.Definitions, SharedParameterInventory.Read(back).Definitions);
    }

    [SkippableFact]
    public void Swap_RenamesAScheduleHeadingThatStillShowsTheOldName_AndKeepsACustomisedOne()
    {
        string source = Local("rst_advanced_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions.Where(d => d.DataType is not null).ToDictionary(d => d.ElementId);
        var headings = RvtWriter.ReadSharedParameterNameCopies(source).Where(c => c.Class == "ScheduleField" && definitions.ContainsKey(c.ParameterId)).ToArray();
        var names = definitions.Values.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        // A heading the user customised: it differs from the parameter's name and is no other parameter's name.
        var (_, heading, parameterId) = headings.FirstOrDefault(h => h.Text.Length > 0 && !names.Contains(h.Text)
            && headings.Count(o => o.ParameterId == h.ParameterId) == 1);
        if (heading is null) throw new SkipException("The sample has no customised schedule heading of a shared parameter.");
        var definition = definitions[parameterId];
        var others = headings.Where(h => h.ParameterId != parameterId).ToArray();

        // Renaming the parameter to the heading's text leaves the customised heading alone.
        string first = Path.Combine(_folder, "first.rvt");
        RvtWriter.SwapSharedParameters(source, first, [new RvtSharedParameterSwap(definition.Guid, definition.Guid, heading, null, definition.DataType, definition.DataCategory)]);
        Assert.Contains(RvtWriter.ReadSharedParameterNameCopies(first), c => c.Class == "ScheduleField" && c.ParameterId == parameterId && c.Text == heading);

        // Now the heading shows the parameter's name, so the next swap renames it with the parameter.
        string second = Path.Combine(_folder, "second.rvt");
        string renamed = "Swapped " + heading;
        RvtWriter.SwapSharedParameters(first, second, [new RvtSharedParameterSwap(definition.Guid, Guid.NewGuid(), renamed, null, definition.DataType, definition.DataCategory)]);
        var copies = RvtWriter.ReadSharedParameterNameCopies(second);
        Assert.Contains(copies, c => c.Class == "ScheduleField" && c.ParameterId == parameterId && c.Text == renamed);
        Assert.Contains(copies, c => c.Class == "ParamDef" && c.ParameterId == parameterId && c.Text == renamed);
        Assert.Equal(others, copies.Where(c => c.Class == "ScheduleField" && definitions.ContainsKey(c.ParameterId) && c.ParameterId != parameterId));
    }

    [SkippableFact]
    public void Swap_RefusesAMissingParameter_AnotherDataType_AMerge_AndANameCollision_WithoutWritingAnOutput()
    {
        string source = Local("rst_advanced_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions.Where(d => d.DataType is not null).ToArray();
        var length = definitions.Where(d => d.DataType == "LENGTH").DistinctBy(d => d.Name).Take(2).ToArray();
        if (length.Length < 2) throw new SkipException("The sample has fewer than two length shared parameters with distinct names.");
        var (first, second) = (length[0], length[1]);
        string output = Path.Combine(_folder, "refused.rvt");

        void Refused(string kind, RvtSharedParameterSwap swap)
        {
            Assert.Equal(kind, Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SwapSharedParameters(source, output, [swap])).Kind);
            Assert.False(File.Exists(output));
        }

        Refused("parameter-not-found", new(A, B, "Missing"));
        Refused("parameter-type-mismatch", new(first.Guid, B, first.Name, null, "TEXT"));
        Refused("parameter-merge", new(first.Guid, second.Guid, first.Name));
        Refused("parameter-name-collision", new(first.Guid, B, second.Name));
    }

    [SkippableFact]
    public void Swap_KeepsANameTheModelAlreadyShares_WhenOnlyTheGuidChanges()
    {
        string source = Local("rst_basic_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions.Where(d => d.DataType is not null).ToArray();
        var shared = definitions.GroupBy(d => d.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1)?.First();
        if (shared is null) throw new SkipException("The sample has no two shared parameters with one name.");
        var newGuid = Guid.NewGuid();
        string output = Path.Combine(_folder, "guid-only.rvt");

        RvtWriter.SwapSharedParameters(source, output, [new RvtSharedParameterSwap(shared.Guid, newGuid, shared.Name, null, shared.DataType, shared.DataCategory)]);

        Assert.Equal(shared with { Guid = newGuid }, Assert.Single(SharedParameterInventory.Read(output).Definitions, d => d.Guid == newGuid));
    }

    [SkippableFact]
    public void Cli_SwapsFromASharedParameterFileAndAMap()
    {
        string source = Local("rst_basic_sample_project.rvt");
        var target = SharedParameterInventory.Read(source).Definitions.First(d => d.DataType is not null);
        var newGuid = Guid.NewGuid();
        string fop = Path.Combine(_folder, "shared.txt"), map = Path.Combine(_folder, "map.txt"), output = Path.Combine(_folder, "cli.rvt");
        File.WriteAllText(fop, "*META\tVERSION\tMINVERSION\nMETA\t2\t1\n*GROUP\tID\tNAME\nGROUP\t1\tTest\n"
            + "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\n"
            + $"PARAM\t{newGuid}\t{target.Name} CLI\t{target.DataType}\t{target.DataCategory}\t1\t1\tFrom the file\t1\t0\n");
        File.WriteAllText(map, $"{target.Guid} {newGuid}\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        Assert.Equal(RvtExitCodes.Success, SharedParameterSwapCommand.Run([source, output, fop, map], stdout, stderr));

        Assert.StartsWith("Saved: cli.rvt", stdout.ToString());
        var swapped = Assert.Single(SharedParameterInventory.Read(output).Definitions, d => d.Guid == newGuid);
        Assert.Equal((target.Name + " CLI", "From the file"), (swapped.Name, swapped.Description));
    }

    // Outputs are written beside their source: a model that links files by relative path cannot be saved to another folder.
    private string Local(string fixture)
    {
        string copy = Path.Combine(_folder, fixture);
        File.Copy(TestFiles.Find(fixture), copy);
        return copy;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
