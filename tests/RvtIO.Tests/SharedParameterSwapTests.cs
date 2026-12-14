using System.Security.Cryptography;
using System.Xml.Linq;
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
    [InlineData("Control\u0007Character", "invalid-parameter-value")]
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
        var swaps = SharedParameterSwapCommand.ReadMap($"# old new\r\n{A} {B} # width\r\n\r\n  {C}  \r\n", guid => rows[guid]);

        Assert.Equal([new(A, B, "Width", "Clear width", "LENGTH", null), new RvtSharedParameterSwap(C, C, "Kept", null, "TEXT", null)], swaps);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("20000000-0000-0000-0000-000000000001 20000000-0000-0000-0000-000000000002 extra")]
    [InlineData("# only a comment")]
    public void ReadMap_RefusesALineItCannotRead_AndAnEmptyMap(string text) =>
        Assert.Throws<InvalidDataException>(() => SharedParameterSwapCommand.ReadMap(text, _ => throw new InvalidOperationException()));

    [Fact]
    public void ReplaceHex_TradesTwoGuidsInOnePass_InBothCases()
    {
        Guid x = new("aaaaaaaa-0000-0000-0000-000000000001"), y = new("bbbbbbbb-0000-0000-0000-000000000002");
        string text = $"revit.local.shared:{x:N}-1.0.0 {y:N} {x.ToString("N").ToUpperInvariant()}";

        Assert.Equal($"revit.local.shared:{y:N}-1.0.0 {x:N} {y.ToString("N").ToUpperInvariant()}",
            SharedParameterSwapWriter.ReplaceHex(text, [(x, y), (y, x)]));
        // A GUID of digits only has one spelling; the new GUID keeps the lower case of a type identifier.
        Assert.Equal($"{x:N}", SharedParameterSwapWriter.ReplaceHex($"{A:N}", [(A, x)]));
    }

    private static XDocument ParameterList(string entries) => XDocument.Parse(
        $"<entry xmlns=\"http://www.w3.org/2005/Atom\"><group>{entries}</group></entry>", LoadOptions.PreserveWhitespace);

    private static string Entries(XDocument document) => string.Concat(document.Root!.Elements().Elements()
        .Select(e => $"{e.Name.LocalName} {string.Join(' ', e.Attributes().Select(a => $"{a.Name}={a.Value}"))}: {e.Value}|"));

    [Fact]
    public void ReviseParameterList_WritesTheNewGuidAndName_AndKeepsTheValue()
    {
        var document = ParameterList(
            $"<Width type=\"shared\" id=\"{A}\" typeOfParameter=\"Text\">Width</Width>"
            + $"<Fire_rating displayName=\"Fire rating\" type=\"shared\" id=\"{B}\">A</Fire_rating>"
            + $"<Other type=\"shared\" id=\"{C}\">Other</Other>");

        Assert.True(SharedParameterSwapWriter.ReviseParameterList(document,
            [new(A, B, "Width", "Clear width"), new(B, A, "Fire rating", "Rating")]));

        // The names trade GUIDs; displayName is written only where the element name cannot hold the name as it is.
        Assert.Equal($"Clear_width displayName=Clear width type=shared id={B} typeOfParameter=Text: Width|"
            + $"Rating type=shared id={A}: A|Other type=shared id={C}: Other|", Entries(document));
    }

    [Fact]
    public void ReviseParameterList_LeavesAListWithoutTheParameterAsItWas()
    {
        var document = ParameterList($"<Other type=\"shared\" id=\"{C}\">Other</Other>");

        Assert.False(SharedParameterSwapWriter.ReviseParameterList(document, [new(A, B, "Width", "Clear width")]));
    }

    [Theory]
    [InlineData("<Note type=\"system\">{0}</Note>")]
    [InlineData("<Width type=\"custom\" id=\"{0}\">1</Width>")]
    public void ReviseParameterList_RefusesAnOldGuidOutsideAParameterEntry(string entry)
    {
        var document = ParameterList(string.Format(entry, A));

        Assert.Equal("unverified-parameter-storage", Assert.Throws<RvtWriteRefusedException>(() =>
            SharedParameterSwapWriter.ReviseParameterList(document, [new(A, B, "Width", "Width")])).Kind);
    }

    [Fact]
    public void ReviseParameterList_RefusesAnEntryThatNamesTheParameterDifferently()
    {
        var document = ParameterList($"<Height type=\"shared\" id=\"{A}\">1</Height>");

        Assert.Equal("unverified-parameter-storage", Assert.Throws<RvtWriteRefusedException>(() =>
            SharedParameterSwapWriter.ReviseParameterList(document, [new(A, B, "Width", "Clear width")])).Kind);
    }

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
    public void Swap_NeverRewritesAValueThatReadsAsTheParameterName()
    {
        string source = Local("rac_basic_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions;
        var names = definitions.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        var model = new RvtFileReader().Read(source);
        // A shared text parameter with a value that could also be its name.
        var (definition, value) = definitions.Where(d => d.DataType == "TEXT")
            .SelectMany(d => model.Elements.SelectMany(e => e.Parameters)
                .Where(p => p.Guid == d.Guid && p.Value is string { Length: > 0 }).Select(p => (Definition: d, Value: (string)p.Value!)))
            .FirstOrDefault(x => x.Value == x.Value.Trim() && !names.Contains(x.Value)
                && x.Value.IndexOfAny(SharedParameterSwapWriter.ProhibitedNameCharacters.ToCharArray()) < 0);
        if (definition is null) throw new SkipException("The sample has no shared text parameter with a value that could be its name.");

        static string[] Values(string path, Guid guid) => new RvtFileReader().Read(path).Elements
            .SelectMany(e => e.Parameters.Where(p => p.Guid == guid).Select(p => $"{e.Id} {p.Value}")).Order().ToArray();

        // First the parameter is named as the value reads, then renamed again: the value stays both times.
        string first = Path.Combine(_folder, "named-as-value.rvt"), second = Path.Combine(_folder, "renamed.rvt");
        RvtWriter.SwapSharedParameters(source, first, [new(definition.Guid, definition.Guid, value)]);
        RvtWriter.SwapSharedParameters(first, second, [new(definition.Guid, definition.Guid, "Swapped " + value)]);

        Assert.Equal(Values(source, definition.Guid), Values(second, definition.Guid));
    }

    [SkippableFact]
    public void Swap_RefusesTheNameOfAnotherParameterOfALoadedFamily()
    {
        string source = Local("rac_basic_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions;
        var (shared, familyParameter) = SharedAndFamilyParameterOfOneFamily(source, definitions);
        string output = Path.Combine(_folder, "clash.rvt");

        Assert.Equal("parameter-name-collision", Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SwapSharedParameters(source,
            output, [new(shared.Guid, shared.Guid, familyParameter)])).Kind);
        Assert.False(File.Exists(output));
    }

    // A loaded family whose saved parameter list holds both a shared parameter and a family parameter under another name.
    private static (SharedParameterInventory.Definition Shared, string FamilyParameter) SharedAndFamilyParameterOfOneFamily(
        string path, IReadOnlyList<SharedParameterInventory.Definition> definitions)
    {
        var shared = definitions.ToDictionary(d => d.ElementId);
        var taken = definitions.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        var own = RvtWriter.ReadSharedParameterNameCopies(path)
            .Where(c => c.Class == "ParamDef" && !shared.ContainsKey(c.ParameterId) && c.Text.Length > 0 && !taken.Contains(c.Text)
                && c.Text.IndexOfAny(SharedParameterSwapWriter.ProhibitedNameCharacters.ToCharArray()) < 0)
            .GroupBy(c => c.ParameterId).ToDictionary(g => g.Key, g => g.First().Text);
        using var root = RootStorage.OpenRead(path);
        var document = TfSchemaReader.Read(root)!;
        var tags = PartitionFraming.TagsOf(new FormatsSchema(document))!.Value;
        int idWidth = document.Classes.First(c => c.Name == "Identifier").Fields[0].Type == 4 ? 4 : 8;
        var walker = new WideBlockWalker(document, LoadedFamilyParameterWriter.CaptureKey, ["ForgeTypeId"]);
        (SharedParameterInventory.Definition, string)? found = null;
        ParameterWriter.ScanPartitions(root, tags, idWidth, (_, record) =>
        {
            if (found is not null || record.Block != 0 || record.Channel != 102 || record.Body.Length < 2) return;
            byte[] body = record.Body.ToArray();
            int tag = BitConverter.ToUInt16(body);
            if (!walker.IsA(tag, "FamilyBase")) return;
            var walk = walker.Run(body, 0, body.Length, tag);
            if (!walk.Exact) return;
            var listed = walk.Captures.Where(c => c.DeclaringClass == "NamedParam" && c.Field == "m_paramId").Select(c => c.Integer).ToArray();
            if (listed.Where(shared.ContainsKey).Take(1).ToArray() is [var sharedId] && listed.Where(own.ContainsKey).Take(1).ToArray() is [var ownId])
                found = (shared[sharedId], own[ownId]);
        }, new ParameterWriter.Pending());
        return found ?? throw new SkipException("The sample has no readable family with a shared and a family parameter.");
    }

    [SkippableFact]
    public void Swap_TradesTheGuidsOfTwoParameters_AndPassesOneOnToAThird()
    {
        string source = Local("rst_advanced_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions;
        var moments = definitions.Where(d => d.DataType == "MOMENT").Take(2).ToArray();
        if (moments.Length < 2) throw new SkipException("The sample has fewer than two moment shared parameters.");
        var (first, second) = (moments[0], moments[1]);
        static Guid GuidOf(string path, long elementId) =>
            SharedParameterInventory.Read(path).Definitions.Single(d => d.ElementId == elementId).Guid;

        string traded = Path.Combine(_folder, "traded.rvt"), back = Path.Combine(_folder, "traded-back.rvt");
        RvtWriter.SwapSharedParameters(source, traded,
            [new(first.Guid, second.Guid, first.Name), new(second.Guid, first.Guid, second.Name)]);
        Assert.Equal((second.Guid, first.Guid), (GuidOf(traded, first.ElementId), GuidOf(traded, second.ElementId)));
        // The first GUID now belongs to the second element, so the way back names each by its holder.
        RvtWriter.SwapSharedParameters(traded, back,
            [new(first.Guid, second.Guid, second.Name), new(second.Guid, first.Guid, first.Name)]);
        Assert.Equal(definitions, SharedParameterInventory.Read(back).Definitions);

        var third = Guid.NewGuid();
        string chained = Path.Combine(_folder, "chained.rvt");
        RvtWriter.SwapSharedParameters(source, chained, [new(first.Guid, second.Guid, first.Name), new(second.Guid, third, second.Name)]);
        Assert.Equal((second.Guid, third), (GuidOf(chained, first.ElementId), GuidOf(chained, second.ElementId)));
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

    // Some models hold a shared parameter element whose GUID is empty. The sample holds none, so one of its parameters is made one.
    [SkippableFact]
    public void Swap_IsNotStoppedByAParameterWithAnEmptyGuid_AndStillCountsItsName()
    {
        string source = Local("rst_basic_sample_project.rvt");
        var definitions = SharedParameterInventory.Read(source).Definitions;
        var named = definitions.Where(d => d.DataType is not null && definitions.Count(o => o.Name == d.Name) == 1).Take(2).ToArray();
        var (empty, target) = (named[0], named[1]);
        string model = WithEmptyGuid(source, empty);
        var before = SharedParameterInventory.Read(model);
        Assert.Contains(new SharedParameterInventory.Issue(empty.ElementId, "unreadable-definition"), before.Issues);

        string output = Path.Combine(_folder, "swapped.rvt");
        var newGuid = Guid.NewGuid();
        RvtWriter.SwapSharedParameters(model, output, [new(target.Guid, newGuid, target.Name + " New")]);

        var after = SharedParameterInventory.Read(output);
        Assert.Equal(target with { Guid = newGuid, Name = target.Name + " New" }, Assert.Single(after.Definitions, d => d.Guid == newGuid));
        Assert.Equal(before.Definitions.Where(d => d.ElementId != target.ElementId), after.Definitions.Where(d => d.ElementId != target.ElementId));
        Assert.Equal(before.Issues, after.Issues);
        Assert.Equal("parameter-name-collision", Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SwapSharedParameters(model,
            Path.Combine(_folder, "clash.rvt"), [new(target.Guid, target.Guid, empty.Name)])).Kind);
    }

    // The Japanese MEP sample of Revit keeps extensible storage entities on some of its shared parameters.
    [SkippableFact]
    public void Swap_ReadsAndRevisesAParameterThatCarriesAnExtensibleStorageEntity()
    {
        string source = Local("サンプル設備.rvt");
        var inventory = SharedParameterInventory.Read(source);
        Assert.Empty(inventory.Issues);
        var carrying = ParameterElementsWithEntities(source);
        var target = inventory.Definitions.First(d => d.DataType is not null && carrying.Contains(d.ElementId)
            && inventory.Definitions.Count(o => o.Name == d.Name) == 1);

        string output = Path.Combine(_folder, "swapped.rvt");
        var newGuid = Guid.NewGuid();
        RvtWriter.SwapSharedParameters(source, output, [new(target.Guid, newGuid, target.Name + " New")]);

        var after = SharedParameterInventory.Read(output);
        Assert.Empty(after.Issues);
        Assert.Equal(target with { Guid = newGuid, Name = target.Name + " New" }, Assert.Single(after.Definitions, d => d.Guid == newGuid));
        Assert.Equal(inventory.Definitions.Where(d => d.ElementId != target.ElementId), after.Definitions.Where(d => d.ElementId != target.ElementId));
        Assert.Equal(carrying, ParameterElementsWithEntities(output));
    }

    // A copy of the model in which the external key of the parameter element is the empty GUID.
    private string WithEmptyGuid(string source, SharedParameterInventory.Definition definition)
    {
        var edits = new List<RvtPartitionRecordEdit>();
        ScanRecords(source, (partition, record, _) =>
        {
            if (record.Owner != (ulong)definition.ElementId) return;
            byte[] body = record.Body.ToArray();
            int at = body.AsSpan().IndexOf(definition.Guid.ToByteArray());
            Assert.True(at >= 0);
            body.AsSpan(at, 16).Clear();
            edits.Add(new(partition, record.Channel, record.Owner, body));
        });
        Assert.Single(edits);
        string copy = Path.Combine(_folder, "empty-guid.rvt");
        RvtWriter.Rewrite(source, copy, new RvtWriteRequest { PartitionRecordEdits = edits });
        return copy;
    }

    private static long[] ParameterElementsWithEntities(string path)
    {
        var found = new List<long>();
        WideBlockWalker? walker = null;
        ScanRecords(path, (_, record, document) =>
        {
            walker ??= new WideBlockWalker(document, (_, _) => null, ["ForgeTypeId"]);
            byte[] body = record.Body.ToArray();
            int tag = BitConverter.ToUInt16(body);
            if (walker.IsA(tag, "ParamElemExternal") && walker.Run(body, 0, body.Length, tag).Queue.Any(id => walker.Class(id)?.Name == "ESEntityCell"))
                found.Add((long)record.Owner);
        });
        return [.. found.Order()];
    }

    // The element records of the document itself.
    private static void ScanRecords(string path, Action<int, PartitionFraming.Record, SchemaDocument> visit)
    {
        using var root = RootStorage.OpenRead(path);
        var document = TfSchemaReader.Read(root)!;
        var schema = new FormatsSchema(document);
        ParameterWriter.ScanPartitions(root, PartitionFraming.TagsOf(schema)!.Value, ElemTableLayout.IdWidth(schema)!.Value, (partition, record) =>
        {
            if (record.Block == 0 && record.Channel == 102 && record.Body.Length >= 2) visit(partition, record, document);
        }, new ParameterWriter.Pending());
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
