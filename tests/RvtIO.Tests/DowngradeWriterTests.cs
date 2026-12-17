using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Cli;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class DowngradeWriterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rvtio-downgrade-write-" + Guid.NewGuid().ToString("N"));

    public DowngradeWriterTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string P(string name) => Path.Combine(_folder, name);

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [SkippableTheory]
    [InlineData(2020)]
    [InlineData(2021)]
    public void LegacyProjectWriteRequiresUnitDataFromTheProfile(int release)
    {
        string source = TestFiles.Find("rstbasic22.rvt");
        string projectProfile = TestFiles.Find($"rstbasic{release - 2000}.rvt");
        string classTableProfile = P("class-table.rvt");
        using (var project = RootStorage.OpenRead(projectProfile))
        using (var stripped = RootStorage.Create(classTableProfile, OpenMcdf.Version.V3))
        {
            using var basicInfo = project.OpenStream("BasicFileInfo");
            using var targetInfo = stripped.CreateStream("BasicFileInfo");
            basicInfo.CopyTo(targetInfo);
            using var formats = project.OpenStorage("Formats").OpenStream("Latest");
            using var targetFormats = stripped.CreateStorage("Formats").CreateStream("Latest");
            formats.CopyTo(targetFormats);
        }

        string output = P("output.rvt");
        Assert.Equal(release, DowngradePlanner.Plan(source, classTableProfile, GuidRule.Exact).TargetRelease);
        var refused = Assert.Throws<DowngradeRefusedException>(() =>
            DowngradeWriter.Write(source, classTableProfile, output, GuidRule.Exact, allowLoss: true));
        Assert.Equal("profile-missing-unit-data", refused.Kind);
        Assert.False(File.Exists(output));
        Assert.Equal(release, DowngradeWriter.Write(source, projectProfile, output, GuidRule.Exact, allowLoss: true).TargetRelease);
    }

    [SkippableFact]
    public void RestoresMissingInternalElectricalProjectionStyleWithoutDuplicatingAnExistingStyle()
    {
        using var root = RootStorage.OpenRead(TestFiles.Find("rstbasic20.rvt"));
        var doc = TfSchemaReader.Read(root)!;
        var schema = new FormatsSchema(doc);
        var parts = root.OpenStorage("Partitions").EnumerateEntries().Where(e => e.Type == EntryType.Stream)
            .Select(e => "Partitions/" + e.Name).ToHashSet();
        var global = root.OpenStorage("Global");
        var streams = new Dictionary<string, byte[]>();
        foreach (var name in new[] { "Latest", "ElemTable", "DocumentIncrementTable" })
        {
            using var stream = global.OpenStream(name);
            var stored = new byte[stream.Length];
            stream.ReadExactly(stored);
            streams["Global/" + name] = stored;
        }
        Assert.Null(LegacyElectricalStyle.Restore(doc, streams, parts));

        var latest = PagedGzipStream.Decompress(streams["Global/Latest"])!;
        var walker = new WideBlockWalker(doc, (_, _) => null, []);
        walker.UseEntitySchemas(EntitySchemaReader.Read(root, doc), passUnknown: true);
        var walk = walker.Run(latest, 0, latest.Length, BitConverter.ToUInt16(latest));
        int trackingId = schema.IdOf("CategoryTracking")!.Value;
        int slot = walk.Queue.IndexOf(trackingId);
        var styles = PayloadSpan.Find(latest, walk.QueueStart[slot], walk.QueueStart[slot + 1],
            doc, trackingId, "m_gstyleData")!.Value;
        int count = BitConverter.ToInt32(latest, styles.Start);
        const int entrySize = 3 * sizeof(int);
        int item = Assert.Single(Enumerable.Range(0, count).Select(i => styles.Start + sizeof(int) + i * entrySize)
            .Where(at => BitConverter.ToInt32(latest, at) == (int)BuiltInCategory.OST_ElectricalInternalCircuits
                && BitConverter.ToInt32(latest, at + sizeof(int)) == 1));
        byte[] missing = [.. latest.AsSpan(0, item), .. latest.AsSpan(item + entrySize)];
        BitConverter.GetBytes(count - 1).CopyTo(missing, styles.Start);
        streams["Global/Latest"] = PagedStreamCodec.Reencode(streams["Global/Latest"], missing);
        var originalRows = ElemTableLayout.TryParse(PagedGzipStream.Decompress(streams["Global/ElemTable"])!, schema)!;
        var originalIncrements = DocumentIncrementTable.TryParse(
            PagedGzipStream.Decompress(streams["Global/DocumentIncrementTable"])!, schema, out _)!;

        var addition = Assert.IsType<LegacyElectricalStyle.Addition>(LegacyElectricalStyle.Restore(doc, streams, parts));
        var rows = ElemTableLayout.TryParse(PagedGzipStream.Decompress(streams["Global/ElemTable"])!, schema)!;
        var increments = DocumentIncrementTable.TryParse(
            PagedGzipStream.Decompress(streams["Global/DocumentIncrementTable"])!, schema, out _)!;
        Assert.Contains(addition.PartitionPath, parts);
        Assert.Equal(3, addition.Payloads.Length);
        Assert.Equal(originalRows.Count + 1, rows.Count);
        Assert.Equal((long)addition.Owner, rows[^1].Id);
        Assert.Equal(increments.Local[^1].Greatest, rows[^1].LastModificationDate!.Value);
        Assert.Equal(originalIncrements.Local[^1].TotalElements + 1, increments.Local[^1].TotalElements);
        Assert.Null(LegacyElectricalStyle.Restore(doc, streams, parts));
    }

    [SkippableFact]
    public void RegistersMissingLegacyProjectDefaultsFromStandaloneProfile()
    {
        var source = TestFiles.FileFromEnvironment("RVTIO_DEFAULTS_SOURCE");
        var profile = TestFiles.FileFromEnvironment("RVTIO_DEFAULTS_PROFILE");
        string output = P("legacy-defaults.rvt");
        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        AssertRegisteredSettings(output, new Dictionary<int, string>
        {
            [6] = "AnalyticalSupportTracker",
            [12] = "AnalyticalSetTracker",
            [13] = "AnalyticalAutofixTracker",
            [14] = "AnalyticalOctreeTracker",
            [55] = "RbsWireSizesElem",
            [76] = "LynxTracker",
        });
    }

    [SkippableFact]
    public void RegistersAnalyticalAndForgeProjectDefaultsFor2023()
    {
        var source = TestFiles.FileFromEnvironment("RVTIO_DEFAULTS_2023_SOURCE");
        var profile = TestFiles.FileFromEnvironment("RVTIO_DEFAULTS_2023_PROFILE");
        string output = P("legacy-defaults-2023.rvt");
        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        AssertRegisteredSettings(output, new Dictionary<int, string>
        {
            [6] = "AnalyticalSupportTracker",
            [12] = "AnalyticalSetTracker",
            [13] = "AnalyticalAutofixTracker",
            [14] = "AnalyticalOctreeTracker",
            [55] = "RbsWireSizesElem",
            [80] = "ForgeConnectionTracker",
        });
    }

    [SkippableTheory]
    [InlineData(2021)]
    [InlineData(2022)]
    public void RegistersAnalyticalAndForgeProjectDefaultsForLegacyTarget(int release)
    {
        var source = TestFiles.FileFromEnvironment($"RVTIO_DEFAULTS_{release}_SOURCE");
        var profile = TestFiles.FileFromEnvironment($"RVTIO_DEFAULTS_{release}_PROFILE");
        string output = P($"legacy-defaults-{release}.rvt");
        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        AssertRegisteredSettings(output, new Dictionary<int, string>
        {
            [6] = "AnalyticalSupportTracker",
            [12] = "AnalyticalSetTracker",
            [13] = "AnalyticalAutofixTracker",
            [14] = "AnalyticalOctreeTracker",
            [80] = "ForgeConnectionTracker",
        });
    }

    [SkippableFact]
    public void DirectDowngradeFromOriginalProjectPreservesRequiredUniqueIds()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_DIRECT_IDENTITY_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_DIRECT_IDENTITY_PROFILE");
        string identities = TestFiles.FileFromEnvironment("RVTIO_DIRECT_IDENTITY_EXPECTED");
        var expected = File.ReadLines(identities).Select(line => line.Split('|'))
            .ToDictionary(fields => long.Parse(fields[0], System.Globalization.CultureInfo.InvariantCulture),
                fields => fields[1]);
        Assert.NotEmpty(expected);
        string inputHash = Hash(source);
        string output = P("direct-downgrade.rvt");

        var result = DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        Assert.Equal(2021, result.TargetRelease);
        Assert.Equal(inputHash, Hash(source));
        AssertIdentities(source);
        AssertIdentities(output);

        void AssertIdentities(string path)
        {
            using var root = RootStorage.OpenRead(path);
            var doc = TfSchemaReader.Read(root)!;
            var rows = ElemTableLayout.TryParse(PagedGzipStream.Read(root, "Global", "ElemTable")!,
                new FormatsSchema(doc))!.ToDictionary(row => row.Id);
            var history = PagedGzipStream.Read(root, "Global", "History")!;
            var episodes = RvtFileReader.ParseEpisodeGuids([history], null, new FileSchema(doc));
            Assert.Equal<uint?>((uint)episodes.Guids.Count, episodes.X);
            foreach (var (id, uniqueId) in expected)
            {
                Assert.True(rows.TryGetValue(id, out var row), $"Missing element {id}.");
                uint originalId = unchecked((uint)row.OriginalId);
                var elementHistory = new ElemRecHistory(originalId, row.CreationDate);
                var episode = ElementExportIds.EpisodeGuid(elementHistory, episodes.Guids, episodes.X);
                Assert.True(episode.HasValue, $"Missing creation episode for element {id}.");
                Assert.Equal(uniqueId, ElementExportIds.UniqueId(episode.Value, originalId));
            }
        }
    }

    [SkippableFact]
    public void RestoresWireTypeReferencesFromTheProjectsLegacyCatalog()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_LEGACY_WIRE_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_LEGACY_WIRE_PROFILE");
        string legacy = TestFiles.FileFromEnvironment("RVTIO_LEGACY_WIRE_REFERENCE");
        string output = P("legacy-wire-references.rvt");
        var expected = ReadWireReferences(legacy);
        var original = ReadWireReferences(source);
        Assert.NotEmpty(expected);
        Assert.Contains(expected, pair => original.TryGetValue(pair.Key, out var ids) && !ids.SequenceEqual(pair.Value));

        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        var actual = ReadWireReferences(output);
        foreach (var (id, references) in expected)
        {
            Assert.True(actual.TryGetValue(id, out var written), $"Missing wire type {id}.");
            Assert.All(references, reference => Assert.True(reference > 0));
            Assert.Equal(references, written);
        }

        static Dictionary<ulong, long[]> ReadWireReferences(string path)
        {
            using var root = RootStorage.OpenRead(path);
            var doc = TfSchemaReader.Read(root)!;
            var schema = new FormatsSchema(doc);
            var wireTag = schema.IdOf("RbsWireType")!.Value;
            string[] fields = ["m_idMaterial", "m_idTempratureRating", "m_idInsulation"];
            var walker = new WideBlockWalker(doc, (c, f) =>
                c.Name == "RbsWireType" && fields.Contains(f.Name) ? f.Name : null, []);
            var result = new Dictionary<ulong, long[]>();
            var partitions = root.OpenStorage("Partitions");
            foreach (var entry in partitions.EnumerateEntries().Where(e => e.Type == EntryType.Stream && int.TryParse(e.Name, out _)))
            {
                using var stream = partitions.OpenStream(entry.Name);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                Assert.True(PartitionFraming.Walk(bytes, PartitionFraming.TagsOf(schema)!.Value,
                    ElemTableLayout.IdWidth(schema)!.Value, record =>
                    {
                        if (record.Block != 0 || record.Channel != 102 || record.Body.Length < sizeof(ushort) ||
                            BitConverter.ToUInt16(record.Body.Span) != wireTag) return;
                        var body = record.Body.ToArray();
                        var walk = walker.Run(body, 0, body.Length, wireTag);
                        Assert.True(walk.Exact, walk.Error);
                        result[record.Owner] = fields.Select(f => Assert.Single(walk.Captures, c =>
                            c.AtRoot && c.IsElementId && c.Field == f).Integer).ToArray();
                    }, out var failure, out _), failure);
            }
            return result;
        }
    }

    [SkippableFact]
    public void WritesTaggedOpeningSupportsFor2023AndKeepsTheirElementIds()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_OPENING_SUPPORTS_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_OPENING_SUPPORTS_PROFILE");
        string output = P("opening-supports.rvt");
        var before = ReadPicks(source);
        Assert.Contains(before.Picks, pair => pair.Value.Kind == 0);

        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);
        var after = ReadPicks(output);
        Assert.Equal(before.Picks.Keys.Order(), after.Picks.Keys.Order());
        foreach (var (owner, pick) in before.Picks)
        {
            var written = after.Picks[owner];
            if (pick.Kind == 0)
            {
                Assert.Equal(1, written.Kind);
                Assert.True(written.Tag >= 0);
                Assert.Equal(pick.Host, after.Openings[written.Host]);
            }
            else Assert.Equal(pick, written);
        }

        static (Dictionary<ulong, (long Kind, long Host, long Tag)> Picks, Dictionary<long, long> Openings)
            ReadPicks(string path)
        {
            using var root = RootStorage.OpenRead(path);
            var doc = TfSchemaReader.Read(root)!;
            var schema = new FormatsSchema(doc);
            var walker = new WideBlockWalker(doc, (c, f) => WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name, []);
            var picks = new Dictionary<ulong, (long Kind, long Host, long Tag)>();
            var openings = new Dictionary<long, long>();
            var storage = root.OpenStorage("Partitions");
            var entry = Assert.Single(storage.EnumerateEntries().Where(e => e.Type == EntryType.Stream));
            using var stream = storage.OpenStream(entry.Name);
            byte[] partition = new byte[stream.Length];
            stream.ReadExactly(partition);
            Assert.True(PartitionFraming.Walk(partition, PartitionFraming.TagsOf(schema)!.Value,
                ElemTableLayout.IdWidth(schema)!.Value, record =>
                {
                    if (record.Block != 0 || record.Channel != 102 || record.Body.Length < sizeof(ushort)) return;
                    int tag = BitConverter.ToUInt16(record.Body.Span);
                    string? name = walker.Class(tag)?.Name;
                    if (name is not ("AnalyticalOpening" or "BoundaryConditions")) return;
                    var body = record.Body.ToArray();
                    var walk = walker.Run(body, 0, body.Length, tag);
                    Assert.True(walk.Exact, walk.Error);
                    long Value(string field) => walk.Captures.Where(c => c.Key == WideBlockWalker.AllItemsKeyPrefix + field)
                        .Select(c => c.Integer).SingleOrDefault(-1);
                    if (name == "AnalyticalOpening")
                        openings.Add((long)record.Owner, Value("AnalyticalOpening.m_panelId"));
                    else if (Value("BoundaryConditions.m_type") == 1)
                        picks.Add(record.Owner, (Value("ElemPick.m_type"), Value("ElemPick.m_elemId"), Value("ElemPick.m_tags@0")));
                }, out var error, out _), error);
            return (picks, openings);
        }
    }

    [SkippableFact]
    public void RegistersLegacyWireSizesInAnEightByteIntermediateRelease()
    {
        var source = TestFiles.FileFromEnvironment("RVTIO_WIRE_DEFAULTS_SOURCE");
        var profile = TestFiles.FileFromEnvironment("RVTIO_WIRE_DEFAULTS_PROFILE");
        string output = P("wire-defaults.rvt");
        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);
        AssertRegisteredSettings(output, new Dictionary<int, string> { [55] = "RbsWireSizesElem" }, sizeof(long));
    }

    private static void AssertRegisteredSettings(string output, IReadOnlyDictionary<int, string> settings,
        int expectedWidth = sizeof(int))
    {
        using var root = RootStorage.OpenRead(output);
        var doc = TfSchemaReader.Read(root)!;
        var schema = new FormatsSchema(doc);
        var latest = PagedGzipStream.Read(root, "Global", "Latest")!;
        var registry = LegacyElectricalStyle.QueuedField(latest, doc, "UniqueElementsTracking", "m_elemIds", readEntities: true)!.Value;
        var rows = ElemTableLayout.TryParse(PagedGzipStream.Read(root, "Global", "ElemTable")!, schema)!;
        int idWidth = ElemTableLayout.IdWidth(schema)!.Value;
        Assert.Equal(expectedWidth, idWidth);
        var expected = settings.ToDictionary(setting => IdAt(setting.Key), setting => setting.Value);
        var channels = expected.Keys.ToDictionary(id => id, _ => new HashSet<int>());
        var storage = root.OpenStorage("Partitions");
        foreach (var part in storage.EnumerateEntries().Where(entry => entry.Type == EntryType.Stream))
        {
            using var stored = storage.OpenStream(part.Name);
            byte[] partition = new byte[stored.Length];
            stored.ReadExactly(partition);
            Assert.True(PartitionFraming.Walk(partition, PartitionFraming.TagsOf(schema)!.Value, idWidth, record =>
            {
                if (record.Block != 0 || !expected.TryGetValue(record.Owner, out string? type))
                    return;
                Assert.True(channels[record.Owner].Add(record.Channel));
                if (record.Channel == 102)
                    Assert.Equal(type, doc.ById[BitConverter.ToUInt16(record.Body.Span)].Name);
            }, out var failure, out _), failure);
        }
        foreach (ulong id in expected.Keys)
        {
            Assert.Contains(rows, row => row.Id == (long)id);
            Assert.Equal(new[] { 101, 102, 103 }, channels[id].Order());
        }

        ulong IdAt(int slot)
        {
            int at = registry.Start + sizeof(int) + idWidth * slot;
            return idWidth == sizeof(long) ? BitConverter.ToUInt64(latest, at) : BitConverter.ToUInt32(latest, at);
        }
    }

    private string Synthetic(int release, string name, bool includeElemTable = false)
    {
        string path = P(name);
        RvtWriterTests.CreateSyntheticRevitFile(path, new RvtWriterTests.SyntheticFileOptions
        {
            FileName = name,
            Kind = RvtFileKind.Project,
            SchemaRelease = release,
            SavedRelease = release,
            IncludeElemTable = includeElemTable,
        });
        return path;
    }

    [Fact]
    public void BasicFileInfoPatcher_RewritesReleaseFields_KeepingLength()
    {
        byte[] data = RvtWriterTests.BuildBasicFileInfoBytes(2026);
        byte[] patched = BasicFileInfoPatcher.Patch(data, 2026, 2025);

        Assert.Equal(data.Length, patched.Length);
        var info = BasicFileInfoReader.Parse(patched);
        Assert.Equal("2025", info["RevitVersion"]);
        Assert.DoesNotContain(Encoding.Unicode.GetBytes("2026"), patched);
    }

    [Fact]
    public void BasicFileInfoPatcher_PreservesModelPathsThatContainTheReleaseYear()
    {
        const string central = @"C:\Models\2026\Central.rvt";
        const string local = @"D:\Copies\Hospital-2026.rvt";
        byte[] data = RvtWriterTests.BuildBasicFileInfoBytes(2026, worksharing: "File-Based Central",
            centralPath: central, lastSavePath: local);

        byte[] patched = BasicFileInfoPatcher.Patch(data, 2026, 2024);

        var info = BasicFileInfoReader.Parse(patched);
        Assert.Equal("2024", info["RevitVersion"]);
        Assert.Equal(central, info["Central Model Path"]);
        Assert.Equal(local, info["LastSavePath"]);
    }

    [Fact]
    public void Write_SameWidth_LowersBasicFileInfo_AndReplanningGivesNoEdits()
    {
        string source = Synthetic(2026, "source2026.rvt");
        string profile = Synthetic(2025, "profile2025.rvt");
        string sourceHash = Hash(source), profileHash = Hash(profile);
        string output = P("downgraded.rvt");

        var result = DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        Assert.Equal(2026, result.SourceRelease);
        Assert.Equal(2025, result.TargetRelease);
        Assert.True(File.Exists(output));
        Assert.Equal(sourceHash, Hash(source));
        Assert.Equal(profileHash, Hash(profile));

        using (var root = RootStorage.OpenRead(output))
        {
            var bfi = BasicFileInfoReader.Read(root);
            Assert.Equal("2025", bfi["RevitVersion"]);
        }

        byte[] outputSchemaBytes, profileSchemaBytes;
        using (var outRoot = RootStorage.OpenRead(output))
            outputSchemaBytes = PagedGzipStream.Read(outRoot, "Formats", "Latest")!;
        using (var profRoot = RootStorage.OpenRead(profile))
            profileSchemaBytes = PagedGzipStream.Read(profRoot, "Formats", "Latest")!;
        var replan = DowngradePlanner.Compute(
            TfSchemaReader.TryParse(outputSchemaBytes)!,
            TfSchemaReader.TryParse(profileSchemaBytes)!,
            GuidRule.Exact);
        Assert.Empty(replan.Edits);
        Assert.Empty(replan.HigherVersions);
    }

    [Fact]
    public void Write_SevenAdjacentDowngrades_UseThePreviousOutput()
    {
        string input = Synthetic(2027, "chain-2027.rvt", includeElemTable: true);
        for (int year = 2026; year >= 2020; year--)
        {
            string profile = Synthetic(year, $"profile-{year}.rvt");
            string output = P($"chain-{year}.rvt");
            var result = DowngradeWriter.Write(input, profile, output, GuidRule.Exact, allowLoss: true);
            Assert.Equal((year + 1, year), (result.SourceRelease, result.TargetRelease));

            var caps = RvtWriter.InspectCapabilities(output);
            Assert.Equal(year, caps.SavedRelease);
            Assert.Equal(year, caps.SchemaRelease);
            Assert.Equal(year >= 2024 ? 8 : 4, caps.ElementIdWidth);
            var coverage = CoverageCensus.Read(output);
            Assert.Null(coverage.RecordsFailure);
            Assert.Equal(0, coverage.Totals.ChecksumMismatches);
            Assert.Equal("ok", Assert.Single(coverage.Streams, s => s.Path == "Partitions/1").Framing);
            var ids = RvtDocument.Open(output).Elements.Select(e => e.Id).ToArray();
            Assert.Contains(101, ids);
            Assert.DoesNotContain(202, ids);
            input = output;
        }
    }

    [Theory]
    // The family fits in the last project batch. With the larger project a bad reply
    // switches to local conversion before the writer reaches the block boundary.
    [InlineData(false, 6000, 3)]
    [InlineData(true, 6000, 2)]
    [InlineData(true, 8400, 2)]
    public void RecordQueuePreservesChainsAndProjectEditsWithOrWithoutAValidReply(
        bool corruptReply, int ownerCount, int expectedSubmissions)
    {
        using var source = RootStorage.OpenRead(Synthetic(2026, "queued-source.rvt"));
        using var profile = RootStorage.OpenRead(Synthetic(2023, "queued-profile.rvt"));
        byte[] sourceSchema = PagedGzipStream.Read(source, "Formats", "Latest")!;
        byte[] targetSchema = PagedGzipStream.Read(profile, "Formats", "Latest")!;
        var sourceDoc = TfSchemaReader.Parse(sourceSchema);
        var targetDoc = TfSchemaReader.Parse(targetSchema);
        var sourceTags = PartitionFraming.TagsOf(new FormatsSchema(sourceDoc))!.Value;
        var targetTags = PartitionFraming.TagsOf(new FormatsSchema(targetDoc))!.Value;
        ushort sourceTag = (ushort)sourceDoc.Classes.Single(c => c.Name == "SyntheticItem").Id;
        ushort targetTag = (ushort)targetDoc.Classes.Single(c => c.Name == "SyntheticItem").Id;
        var elements = Enumerable.Range(1, ownerCount)
            .Select(i => ((ulong)i, sourceTag, BitConverter.GetBytes(i))).ToArray();
        var project = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, elements);
        project = project with
        {
            Chains = project.Chains.SelectMany(chain => chain.Records.Chunk(1200)
                .Select((records, index) => chain with { Records = records, Opaque = (uint)index + 7 })).ToArray(),
        };
        var family = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: true, [elements[0]]);
        byte[] stored = PartitionStreamEditorTests.BuildPartitionStream(8, sourceTags, project, family);
        var replacement = PartitionStreamEditorTests.TaggedBody(targetTag, BitConverter.GetBytes(-123));
        var edits = new DowngradePartitionRewriter.ProjectEdits([new(9001, [replacement, replacement, replacement])],
            new Dictionary<(ulong, int), byte[]> { [(1, 102)] = replacement });
        var queue = new TestRecordQueue(corruptReply);
        Assert.True(queue.Configure(sourceSchema, targetSchema, [], [], 8, 2023));

        Assert.Equal(Rewrite(null), Rewrite(queue));
        Assert.Equal(expectedSubmissions, queue.Submissions);
        Assert.Equal(queue.Submissions, queue.Collections);

        var inspectors = new TestRecordQueue(corruptReply);
        Assert.True(inspectors.Configure(sourceSchema, targetSchema, [], [], 8, 2023));
        var serialEvidence = new DowngradePartitionRewriter.InspectionResults(new R22Transcoder.DropReferenceLog(20_000), 20_000);
        var workerEvidence = new DowngradePartitionRewriter.InspectionResults(new R22Transcoder.DropReferenceLog(20_000), 20_000);
        var first = Scan(null, serialEvidence);
        var parallel = Scan(inspectors, workerEvidence);
        Assert.Equal(first.Drops, parallel.Drops);
        Assert.Equal(first.Observed, parallel.Observed);
        Assert.Equal(serialEvidence.Count, workerEvidence.Count);
        Assert.True(workerEvidence.Count > 0);
        Assert.True(inspectors.Submissions >= 2);
        Assert.Equal(inspectors.Submissions, inspectors.Collections);

        var dropped = new HashSet<ulong> { 1, 3000 };
        Assert.True(inspectors.SetDropped(dropped.ToArray()));
        first = Scan(null, serialEvidence, dropped);
        parallel = Scan(inspectors, workerEvidence, dropped);
        Assert.Equal(first.Drops, parallel.Drops);
        Assert.Equal(first.Kept, parallel.Kept);
        Assert.Equal(first.Observed, parallel.Observed);

        byte[] Rewrite(DowngradeRecordBatch.IQueue? workers)
        {
            using var input = new MemoryStream(stored);
            using var output = new MemoryStream();
            using var scratch = new MemoryStream();
            var transcoder = new R22Transcoder(sourceDoc, targetDoc, 8, downgradeRelease: 2023);
            var written = DowngradePartitionRewriter.Rewrite(input, output, scratch, sourceTags, 8, targetTags, 4,
                transcoder, new HashSet<ulong>(), new Dictionary<int, uint>(), tagFixer: null, edits,
                releaseSourceBuffer: true, recordQueue: workers, verifyOutputOnWrite: false);
            byte[] bytes = output.ToArray();
            using var readback = new MemoryStream(bytes);
            string digest = DowngradePartitionRewriter.VerifyOutputAndHash(readback, targetTags, 4);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), digest);
            Assert.Equal(written.Sha256, digest);
            bytes[5] ^= 1;
            Assert.Throws<InvalidDataException>(() => DowngradePartitionRewriter.VerifyOutputAndHash(readback, targetTags, 4));
            bytes[5] ^= 1;
            return bytes;
        }

        (ulong[] Drops, uint[] Kept, long[] Observed) Scan(DowngradeRecordBatch.IQueue? workers,
            DowngradePartitionRewriter.InspectionResults evidence, HashSet<ulong>? alreadyDropped = null)
        {
            using var input = new MemoryStream(stored);
            using var scratch = new MemoryStream();
            var transcoder = new R22Transcoder(sourceDoc, targetDoc, 8, downgradeRelease: 2023);
            if (alreadyDropped != null) transcoder.SetDroppedElementIds(alreadyDropped);
            var kept = new Dictionary<int, uint>();
            var observed = new List<long>();
            var omissions = DowngradePartitionRewriter.Inspect(input, sourceTags, 8, transcoder, scratch,
                alreadyDropped, kept, observe: record => observed.Add(record.Offset), previousInspection: evidence, recordQueue: workers);
            return (omissions.Order().ToArray(), kept.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray(), observed.ToArray());
        }
    }

    public enum PayloadSource { Inline, Queue, Cache }

    [Theory]
    [InlineData("data", PayloadSource.Inline)]
    [InlineData("data", PayloadSource.Queue)]
    [InlineData("data", PayloadSource.Cache)]
    [InlineData("class", PayloadSource.Inline)]
    [InlineData("class", PayloadSource.Queue)]
    [InlineData("class", PayloadSource.Cache)]
    [InlineData("geometry", PayloadSource.Inline)]
    [InlineData("geometry", PayloadSource.Queue)]
    [InlineData("geometry", PayloadSource.Cache)]
    public void RewriteRefusesARecordThatShouldHaveLeftItsOwnerOut(string failing, PayloadSource payloads)
    {
        var setup = UnwritableRecordSetup(failing);
        // Planning leaves the owner out; the writer below is given no omissions, as a disagreeing queue or cache would.
        Assert.Equal(new ulong[] { 2 }, setup.Plan());

        var refusal = Assert.Throws<DowngradeRefusedException>(() => setup.Rewrite(payloads));
        Assert.Equal("partition-transcode-failed", refusal.Kind);
    }

    [Theory]
    [InlineData(PayloadSource.Inline)]
    [InlineData(PayloadSource.Queue)]
    [InlineData(PayloadSource.Cache)]
    public void RewriteKeepsUntranslatedHeaderAndUnknownGeometryRecordsBehindTheUnknownTag(PayloadSource payloads)
    {
        var setup = UnwritableRecordSetup("header");
        Assert.Empty(setup.Plan());

        byte[] written = setup.Rewrite(payloads);
        Assert.Equal(setup.Rewrite(PayloadSource.Inline), written);
        var unknown = new List<(int Channel, ulong Owner)>();
        Assert.True(PartitionFraming.Walk(written, setup.TargetTags, 4, record =>
        {
            if (record.Body.Length >= 2 && BitConverter.ToUInt16(record.Body.Span) == R22Transcoder.UnknownTag)
                unknown.Add((record.Channel, record.Owner));
        }, out string? failure, out _), failure);
        Assert.Contains((101, 2ul), unknown);
        Assert.Equal(3, unknown.Count(record => record.Channel == 103));
        Assert.DoesNotContain(unknown, record => record.Channel == 102);
    }

    private sealed record UnwritableRecords(
        Func<ulong[]> Plan, Func<PayloadSource, byte[]> Rewrite, PartitionFraming.Tags TargetTags);

    /// <summary>Three owners of one project block; owner 2 has a record of the named kind that cannot be rewritten.</summary>
    private UnwritableRecords UnwritableRecordSetup(string failing)
    {
        using var source = RootStorage.OpenRead(Synthetic(2026, $"unwritable-{failing}-source.rvt"));
        using var profile = RootStorage.OpenRead(Synthetic(2023, $"unwritable-{failing}-profile.rvt"));
        byte[] sourceSchema = PagedGzipStream.Read(source, "Formats", "Latest")!;
        byte[] targetSchema = PagedGzipStream.Read(profile, "Formats", "Latest")!;
        var sourceDoc = TfSchemaReader.Parse(sourceSchema);
        var targetDoc = TfSchemaReader.Parse(targetSchema);
        var sourceTags = PartitionFraming.TagsOf(new FormatsSchema(sourceDoc))!.Value;
        var targetTags = PartitionFraming.TagsOf(new FormatsSchema(targetDoc))!.Value;
        ushort item = (ushort)sourceDoc.Classes.Single(c => c.Name == "SyntheticItem").Id;
        const ushort undeclared = 5;
        Assert.DoesNotContain(sourceDoc.Classes, c => c.Id == undeclared);
        // A trailing byte after the object: the class is known, but the body cannot be rewritten.
        byte[] trailing = PartitionStreamEditorTests.TaggedBody(item, [1, 0, 0, 0, 9]);

        var owners = new ulong[] { 1, 2, 3 };
        PartitionStreamEditorTests.SpecRecord[] Chain(Func<ulong, byte[]> body) =>
            [.. owners.Select(owner => new PartitionStreamEditorTests.SpecRecord(owner, body(owner))),
                new PartitionStreamEditorTests.SpecRecord(ulong.MaxValue, [])];
        var block = new PartitionStreamEditorTests.SpecBlock(false,
        [
            new(101, Chain(owner => owner == 2 && failing == "header" ? trailing : PartitionStreamEditorTests.TaggedBody(1, [(byte)owner]))),
            new(102, Chain(owner => owner != 2 ? PartitionStreamEditorTests.TaggedBody(item, BitConverter.GetBytes((int)owner)) : failing switch
            {
                "data" => trailing,
                "class" => PartitionStreamEditorTests.TaggedBody(undeclared, [2, 0, 0, 0]),
                _ => PartitionStreamEditorTests.TaggedBody(item, [2, 0, 0, 0]),
            })),
            // Geometry of an undeclared class is copied through behind the unknown tag.
            new(103, Chain(owner => owner == 2 && failing == "geometry" ? trailing : PartitionStreamEditorTests.TaggedBody(3, [9, 8, 7]))),
        ]);
        byte[] stored = PartitionStreamEditorTests.BuildPartitionStream(8, sourceTags, block);

        return new(Plan, Rewrite, targetTags);

        R22Transcoder NewTranscoder() => new(sourceDoc, targetDoc, 8, downgradeRelease: 2023);

        ulong[] Plan()
        {
            using var input = new MemoryStream(stored);
            using var scratch = new MemoryStream();
            return [.. DowngradePartitionRewriter.Inspect(input, sourceTags, 8, NewTranscoder(), scratch).Order()];
        }

        byte[] Rewrite(PayloadSource payloads)
        {
            var transcoder = NewTranscoder();
            TestRecordQueue? queue = null;
            if (payloads == PayloadSource.Queue)
            {
                queue = new TestRecordQueue(corruptReply: false);
                Assert.True(queue.Configure(sourceSchema, targetSchema, [], [], 8, 2023));
            }
            using var cache = payloads == PayloadSource.Cache ? new DowngradePayloadCache(new MemoryStream(), 1 << 20) : null;
            List<DowngradePayloadCache.Entry>? reusable = null;
            if (cache != null)
            {
                var evidence = new DowngradePartitionRewriter.InspectionResults(new R22Transcoder.DropReferenceLog(1000), 1000, cache);
                using var planned = new MemoryStream(stored);
                using var planScratch = new MemoryStream();
                DowngradePartitionRewriter.Inspect(planned, sourceTags, 8, transcoder, planScratch, previousInspection: evidence);
                reusable = evidence.KeepUnaffectedPayloads(new HashSet<ulong>());
                Assert.NotNull(reusable);
            }
            using var input = new MemoryStream(stored);
            using var output = new MemoryStream();
            using var scratch = new MemoryStream();
            DowngradePartitionRewriter.Rewrite(input, output, scratch, sourceTags, 8, targetTags, 4, transcoder,
                new HashSet<ulong>(), new Dictionary<int, uint>(), tagFixer: null, projectEdits: null,
                releaseSourceBuffer: true, cache: cache, reusable: reusable, recordQueue: queue);
            if (queue != null) Assert.True(queue.Collections > 0);
            if (cache != null) Assert.True(cache.Hits > 0);
            return output.ToArray();
        }
    }

    private sealed class TestRecordQueue(bool corruptReply) : DowngradeRecordBatch.IQueue
    {
        private DowngradeRecordBatch.Converter? _converter;
        private readonly Dictionary<int, byte[]> _replies = [];
        public int Capacity => 2;
        internal int Submissions { get; private set; }
        internal int Collections { get; private set; }

        public bool Configure(byte[] source, byte[] target, byte[] latest, ulong[] dropped, int sourceWidth, int release)
        {
            _converter = new(source, target, latest, dropped, sourceWidth, release);
            return true;
        }

        public bool SetDropped(ulong[] dropped)
        {
            Assert.Empty(_replies);
            _converter!.SetDropped(dropped);
            return true;
        }

        public int Submit(ReadOnlySpan<byte> input, DowngradeRecordBatch.Operation mode)
        {
            Assert.True(_replies.Count < Capacity);
            var bytes = input.ToArray();
            var reply = mode switch
            {
                DowngradeRecordBatch.Operation.Rewrite => _converter!.Rewrite(bytes),
                DowngradeRecordBatch.Operation.Inspect => _converter!.Inspect(bytes, includeReferences: false),
                DowngradeRecordBatch.Operation.InspectWithReferences => _converter!.Inspect(bytes, includeReferences: true),
                _ => throw new InvalidDataException(),
            };
            if (corruptReply && Submissions == 0) reply[0] = 0xFF;
            _replies.Add(Submissions, reply);
            return Submissions++;
        }

        public int Collect(int ticket, Span<byte> output)
        {
            Assert.True(_replies.Remove(ticket, out var reply));
            reply.AsSpan().CopyTo(output);
            Collections++;
            return reply.Length;
        }
    }

    [Fact]
    public void Write_MinimalRule_DoesNotAddProfileGuidsToSharedClasses()
    {
        string source = Synthetic(2026, "minimal-source.rvt");
        string profileBase = Synthetic(2025, "minimal-profile-base.rvt");
        string profile = P("minimal-profile.rvt");
        const string existing = "00112233445566778899aabbccddeeff";
        const string added = "ffeeddccbbaa99887766554433221100";
        byte[] edited;
        using (var root = RootStorage.OpenRead(profileBase))
        {
            byte[] schema = PagedGzipStream.Read(root, "Formats", "Latest")!;
            edited = SchemaStreamEditor.Apply(schema, [new SchemaEdit("SyntheticItem", Guids: [existing, added])]);
        }
        ContainerRewriter.Rewrite(profileBase, profile, new Dictionary<string, byte[]>
        {
            ["Formats/Latest"] = PagedStreamCodec.Encode([], edited),
        });

        string output = P("minimal-output.rvt");
        DowngradeWriter.Write(source, profile, output, GuidRule.Minimal, allowLoss: true);

        using var written = RootStorage.OpenRead(output);
        var schemaClass = TfSchemaReader.Read(written)!.Classes.Single(c => c.Name == "SyntheticItem");
        Assert.Equal([existing], schemaClass.Guids);
        Assert.Equal(2025, RvtWriter.InspectCapabilities(output).SchemaRelease);
    }

    [Fact]
    public void Write_CrossWidth_TranscodesPartitions_AndValidates()
    {
        string source = Synthetic(2027, "source2027x.rvt", includeElemTable: true);
        string profile = Synthetic(2020, "profile2020x.rvt");
        string output = P("cross_out.rvt");

        var result = DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        Assert.Equal((2027, 2020), (result.SourceRelease, result.TargetRelease));
        Assert.True(File.Exists(output));

        using (var root = RootStorage.OpenRead(output))
        {
            Assert.Equal("2020", BasicFileInfoReader.Read(root)["RevitVersion"]);
        }

        // Schema is the profile's: replan is empty, release reads as target.
        byte[] outputSchemaBytes, profileSchemaBytes;
        using (var outRoot = RootStorage.OpenRead(output))
            outputSchemaBytes = PagedGzipStream.Read(outRoot, "Formats", "Latest")!;
        using (var profRoot = RootStorage.OpenRead(profile))
            profileSchemaBytes = PagedGzipStream.Read(profRoot, "Formats", "Latest")!;
        var replan = DowngradePlanner.Compute(
            TfSchemaReader.TryParse(outputSchemaBytes)!,
            TfSchemaReader.TryParse(profileSchemaBytes)!,
            GuidRule.Exact);
        Assert.Empty(replan.Edits);

        var caps = RvtWriter.InspectCapabilities(output);
        Assert.Equal(2020, caps.SavedRelease);
        Assert.Equal(2020, caps.SchemaRelease);
        Assert.Equal(2020, caps.EffectiveRelease);
        Assert.Equal(4, caps.ElementIdWidth);
        Assert.True(caps.Supports(RvtWriteOperation.SaveAs));

        var doc = RvtDocument.Open(output);
        Assert.NotNull(doc.RawData);
        var census = CoverageCensus.Read(output);
        Assert.Null(census.RecordsFailure);
        Assert.Equal(0, census.Totals.ChecksumMismatches);
        Assert.Equal("ok", census.Streams.Single(s => s.Path == "Partitions/1").Framing);

        // Content check: owners narrowed to 4-byte, SyntheticItem tag remapped by name,
        // m_code payload preserved; the unknown-class owner is left out of the block.
        SchemaDocument targetDoc;
        using (var profRoot = RootStorage.OpenRead(profile))
            targetDoc = TfSchemaReader.Read(profRoot)!;
        var targetTags = PartitionFraming.TagsOf(new FormatsSchema(targetDoc))!.Value;
        ushort syntheticTarget = (ushort)targetDoc.Classes.Single(c => c.Name == "SyntheticItem").Id;
        var recs = new List<PartitionFraming.Record>();
        byte[] outStored;
        using (var outRoot = RootStorage.OpenRead(output))
        using (var ps = outRoot.OpenStorage("Partitions").OpenStream("1"))
        {
            outStored = new byte[ps.Length];
            ps.ReadExactly(outStored);
        }
        Assert.True(PartitionFraming.Walk(outStored, targetTags, 4,
            r => recs.Add(r with { Body = r.Body.ToArray(), Item = r.Item.ToArray() }),
            out string? walkFailure, out int walkBlocks), walkFailure);
        var ch102 = recs.Where(r => r.Block == 0 && r.Channel == 102 && r.Owner != uint.MaxValue).ToList();
        Assert.Equal([101UL], ch102.Select(r => r.Owner).OrderBy(o => o).ToArray());
        var item101 = ch102.Single(r => r.Owner == 101UL);
        Assert.Equal(syntheticTarget, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(item101.Body.Span));
        Assert.Equal(100, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(item101.Body.Span[2..]));
        Assert.DoesNotContain(recs, r => r.Block == 0 && r.Channel == 102 && r.Owner == 202UL);

        // Element-table parity: the 2020-layout table decodes with the target schema and
        // carries the histories of the surviving source elements (the row of the dropped
        // unknown-class owner goes with it).
        List<ElemTableLayout.Row> outRows, srcRows;
        using (var outRoot = RootStorage.OpenRead(output))
            outRows = ElemTableLayout.TryParse(PagedGzipStream.Read(outRoot, "Global", "ElemTable")!, new FormatsSchema(targetDoc))!;
        SchemaDocument sourceDoc;
        using (var srcRoot = RootStorage.OpenRead(source))
            sourceDoc = TfSchemaReader.Read(srcRoot)!;
        using (var srcRoot = RootStorage.OpenRead(source))
            srcRows = ElemTableLayout.TryParse(PagedGzipStream.Read(srcRoot, "Global", "ElemTable")!, new FormatsSchema(sourceDoc))!;
        Assert.NotNull(outRows);
        Assert.NotNull(srcRows);
        var sourceIds = RvtDocument.Open(source).Elements.Select(e => e.Id).ToHashSet();
        var outputIds = doc.Elements.Select(e => e.Id).ToHashSet();
        Assert.Contains(101, outputIds);
        Assert.DoesNotContain(202, outputIds);
        var surviving = srcRows.Where(r => outputIds.Contains((int)r.Id)).ToList();
        Assert.Equal(srcRows.Count(r => r.Id != 202), surviving.Count);
        Assert.Equal(surviving.Count, outRows.Count);
        Assert.Equal(
            surviving.Select(r => (r.Id, r.OriginalId, r.CreationDate, r.PartitionId, r.OwningId)).ToArray(),
            outRows.Select(r => (r.Id, r.OriginalId, r.CreationDate, r.PartitionId, r.OwningId)).ToArray());
        Assert.DoesNotContain(outRows, r => r.Id == 202);

        // Element decode parity: every element known to the source ElemTable and kept by
        // the rewrite decodes in the downgraded file with the same id. (Block-only heuristic
        // discoveries on the synthetic payloads may differ by scan chance and are not compared.)
        foreach (var r in surviving)
        {
            Assert.Contains((int)r.Id, sourceIds);
            Assert.Contains((int)r.Id, outputIds);
        }
    }

    [Fact]
    public void Write_ReportsOmittedOwnersByTheirLastNumberedProjectRecord()
    {
        string source = Synthetic(2026, "omissions-source.rvt");
        string profile = Synthetic(2025, "omissions-profile.rvt");
        using (var root = RootStorage.Open(source, FileMode.Open))
        {
            var schema = TfSchemaReader.Read(root)!;
            var tags = PartitionFraming.TagsOf(new FormatsSchema(schema))!.Value;
            ushort item = (ushort)schema.Classes.Single(c => c.Name == "SyntheticItem").Id;
            var parts = root.OpenStorage("Partitions");
            var lastProject = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, [(202UL, item, new byte[4])]);
            var family = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: true, [(202UL, 65002, new byte[4])]);
            using (var tenth = parts.CreateStream("10"))
                tenth.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, lastProject, family));
            var earlier = PartitionStreamEditorTests.MakeStandardBlock(8, keyed: false, [(202UL, 65001, new byte[4])]);
            using var second = parts.CreateStream("2");
            second.Write(PartitionStreamEditorTests.BuildPartitionStream(8, tags, earlier));
        }

        var plan = DowngradePlanner.Plan(source, profile, GuidRule.Exact, countElements: false);
        var result = DowngradeWriter.Write(source, profile, P("omissions-output.rvt"), plan, allowLoss: true);

        Assert.Equal([202UL], result.OmittedRecordOwners);
        Assert.Equal(new KeyValuePair<string, int>("SyntheticItem", 1), Assert.Single(result.OmittedProjectElements!));
    }

    [Fact]
    public void Write_DowngradedFile_StillOpens_InRvtIO()
    {
        string source = Synthetic(2026, "openable2026.rvt");
        string profile = Synthetic(2025, "openable2025.rvt");
        string output = P("openable_out.rvt");

        DowngradeWriter.Write(source, profile, output, GuidRule.Exact, allowLoss: true);

        var doc = RvtDocument.Open(output);
        Assert.NotNull(doc.RawData);
        var census = CoverageCensus.Read(output);
        Assert.Equal(0, census.Totals.ChecksumMismatches);
    }

    [Fact]
    public void Cli_Output_WritesFile_AndReportHoldsOutput()
    {
        string source = Synthetic(2026, "cli_source.rvt");
        string profile = Synthetic(2025, "cli_profile.rvt");
        string output = P("cli_out.rvt");
        string report = P("cli_report.json");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss", "--report", report], stdout, stderr);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(output));
        Assert.True(File.Exists(report));
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal("rvtio-downgrade/1", json.RootElement.GetProperty("schema").GetString());
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("cli_out.rvt", json.RootElement.GetProperty("output").GetProperty("file").GetString());
        Assert.Contains("Downgraded:", stdout.ToString());
    }

    [Fact]
    public void Plan_2027Source_2020Profile_IsAllowed_ForCheck_AndWriteSucceeds()
    {
        string source = Synthetic(2027, "plan2027.rvt");
        string profile = Synthetic(2020, "plan2020.rvt");

        var plan = DowngradePlanner.Plan(source, profile, GuidRule.Exact, countElements: false);
        Assert.Equal((2027, 2020), (plan.SourceRelease, plan.TargetRelease));

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int checkExit = DowngradeCommand.Run([source, "--target-profile", profile, "--check"], stdout, stderr);
        Assert.Equal(0, checkExit);
        Assert.Contains("release 2027", stdout.ToString());
        Assert.Contains("release 2020", stdout.ToString());
    }

    [Fact]
    public void Cli_Output_CrossWidth_WritesFile_WithExit0()
    {
        string source = Synthetic(2027, "cli_src27.rvt");
        string profile = Synthetic(2020, "cli_prof20.rvt");
        string output = P("cli_cross.rvt");
        string report = P("cli_cross_report.json");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int refusal = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--report", report], stdout, stderr);
        Assert.Equal(DowngradeCommand.Refused, refusal);
        Assert.False(File.Exists(output));
        Assert.Contains("loss-not-allowed", File.ReadAllText(report));

        int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss", "--report", report], stdout, stderr);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(output));
        Assert.Contains("Downgraded:", stdout.ToString());
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Contains("202", json.RootElement.GetProperty("omittedRecordOwners").EnumerateArray().Select(owner => owner.GetString()));
        Assert.Equal("cli_cross.rvt", json.RootElement.GetProperty("output").GetProperty("file").GetString());
        Assert.Equal(2020, json.RootElement.GetProperty("output").GetProperty("release").GetInt32());

        var caps = RvtWriter.InspectCapabilities(output);
        Assert.Equal(2020, caps.EffectiveRelease);
        var doc = RvtDocument.Open(output);
        Assert.NotNull(doc.RawData);
    }

    [Fact]
    public void Cli_WriteReusesTheCensusAndMatchesTheCheckReport()
    {
        string source = Synthetic(2026, "source.rvt");
        string profile = Synthetic(2025, "profile.rvt");
        string output = P("output.rvt");
        string checkReport = P("check.json");
        string writeReport = P("write.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(0, DowngradeCommand.Run([source, "--target-profile", profile, "--check", "--report", checkReport], stdout, stderr));
        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss", "--report", writeReport], stdout, stderr));
        Assert.Contains("; elements in them:", stdout.ToString());
        Assert.True(File.Exists(output));

        using var check = JsonDocument.Parse(File.ReadAllText(checkReport));
        using var write = JsonDocument.Parse(File.ReadAllText(writeReport));
        foreach (string key in new[] { "classesOnlyInSource", "elementsInClassesOnlyInSource" })
            Assert.Equal(check.RootElement.GetProperty(key).GetRawText(), write.RootElement.GetProperty(key).GetRawText());
        Assert.Equal("202", Assert.Single(write.RootElement.GetProperty("omittedRecordOwners").EnumerateArray()).GetString());
        Assert.False(write.RootElement.TryGetProperty("elementCountFailure", out _));
    }

    [Fact]
    public void Cli_WriteReportsInvalidCensusFramingAsInputDamage()
    {
        string source = Synthetic(2026, "source.rvt");
        string profile = Synthetic(2025, "profile.rvt");
        string output = P("output.rvt");
        string report = P("report.json");
        using (var root = RootStorage.Open(source, FileMode.Open))
        using (var partition = root.OpenStorage("Partitions").OpenStream("1"))
        {
            partition.SetLength(0);
            partition.Write(new byte[8]);
        }
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(2, DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--report", report], stdout, stderr));
        Assert.False(File.Exists(output));
        Assert.Empty(stdout.ToString());
        Assert.Contains("Partition stream 1 is damaged", stderr.ToString());
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal("truncated-or-damaged", json.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public void Cli_LossReportFailure_LeavesNoOutput_AndCanBeRetried()
    {
        string source = Synthetic(2027, "source.rvt");
        string profile = Synthetic(2020, "profile.rvt");
        string output = P("output.rvt");
        string reportDirectory = P("missing-dir");
        string report = Path.Combine(reportDirectory, "loss.json");
        string[] args = [source, "--target-profile", profile, "--output", output, "--allow-loss", "--report", report];
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(1, DowngradeCommand.Run(args, stdout, stderr));
        Assert.Contains("the report cannot be written", stderr.ToString());
        Assert.False(File.Exists(output));
        Assert.DoesNotContain("Downgraded:", stdout.ToString());
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(_folder).Count());

        Directory.CreateDirectory(reportDirectory);
        Assert.Equal(0, DowngradeCommand.Run(args, stdout, stderr));
        Assert.True(File.Exists(output));
        Assert.Contains("Downgraded:", stdout.ToString());
        using var doc = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("output.rvt", doc.RootElement.GetProperty("output").GetProperty("file").GetString());
        Assert.Contains("202", doc.RootElement.GetProperty("omittedRecordOwners").EnumerateArray().Select(owner => owner.GetString()));
    }
}
