using System.Text.Json;
using OpenMcdf;
using RvtIO.Cli;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class DowngradeAnalyticsTests
{
    [Fact]
    public void Contours_MatchCyclicStartAndRejectDifferentArcsAndDirection()
    {
        var semicircle = new LegacyAnalyticalMembers.CircularArc([0, 0, 0], [1, 0, 0], [0, 1, 0], 1, Math.PI);
        var arc = new LegacyAnalyticalMembers.DirectedEdge([1, 0, 0], [-1, 0, 0], semicircle);
        var chord = new LegacyAnalyticalMembers.DirectedEdge([-1, 0, 0], [1, 0, 0]);
        Assert.True(LegacyAnalyticalMembers.LoopsAgree([arc, chord], [chord, arc]));
        Assert.Equal(1, arc.At(0.5)[1], 12);
        Assert.False(LegacyAnalyticalMembers.LoopsAgree([arc, chord],
            [chord, arc with { Arc = semicircle with { Tangent = [0, -1, 0] } }]));
        Assert.False(LegacyAnalyticalMembers.LoopsAgree([arc, chord],
            [chord, arc with { Arc = semicircle with { Sweep = 2 * Math.PI } }]));
        Assert.False(LegacyAnalyticalMembers.LoopsAgree([arc, chord],
            [chord, arc with { Arc = null }]));
        Assert.False(LegacyAnalyticalMembers.LoopsAgree([arc, chord],
            [arc with { Start = arc.End, End = arc.Start }, chord with { Start = chord.End, End = chord.Start }]));
    }

    [SkippableFact]
    public void LegacyRestoration_ClosesAGroupWithCurvedMembersAndRoundColumns()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_ROUND_COLUMNS_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_ROUND_COLUMNS_PROFILE");
        string output = TestFiles.Scratch("restored-round-columns.rvt");
        try
        {
            var original = ReadRows(source);
            var result = DowngradeWriter.Write(source, profile, output, GuidRule.Exact, restoreLegacyAnalytics: true, allowLoss: true);
            var written = ReadRows(output);
            var points = result.RestoredPointSupports!;
            Assert.NotEmpty(points);
            Assert.False(result.OmittedProjectElements!.ContainsKey("BoundaryConditions"));
            foreach (long point in points)
            {
                var marker = Assert.Single(original.Values, row => row.OwningId == point);
                Assert.Equal(original[point].CreationDate, written[point].CreationDate);
                Assert.Equal(marker.OriginalId, written[marker.Id].OriginalId);
                Assert.Equal(marker.CreationDate, written[marker.Id].CreationDate);
                Assert.Equal(point, written[marker.Id].OwningId);
            }
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void HalfTurnMatchesCircularButNotOffCenterSections()
    {
        var arc = new LegacyAnalyticalMembers.CircularArc([0, 0, 0], [0, 1, 0], [0, 0, 1], 1, Math.PI);
        var opposite = arc with { Radial = [0, -1, 0], Tangent = [0, 0, -1] };
        LegacyAnalyticalMembers.DirectedEdge Edge(LegacyAnalyticalMembers.CircularArc curve) =>
            new(curve.At(0), curve.At(1), curve);

        Assert.True(LegacyAnalyticalMembers.IsHalfTurnSymmetric([Edge(arc), Edge(opposite)]));
        Assert.False(LegacyAnalyticalMembers.IsHalfTurnSymmetric([Edge(arc), Edge(opposite with { Center = [0, .5, 0] })]));
    }

    [SkippableFact]
    public void LegacyRestoration_PreservesMatchedLineLoadsAndSupportInstances()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_LINE_LOADS_SOURCE");
        string profile22 = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_LINE_LOADS_PROFILE");
        string profile21 = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_LINE_LOADS_PROFILE_2021");
        string stage = TestFiles.Scratch("restored-line-loads-2022.rvt");
        string output = TestFiles.Scratch("restored-line-loads-2021.rvt");
        try
        {
            var result = DowngradeWriter.Write(source, profile22, stage, GuidRule.Exact, restoreLegacyAnalytics: true, allowLoss: true);
            DowngradeWriter.Write(stage, profile21, output, GuidRule.Exact, allowLoss: true);

            Assert.NotEmpty(result.RestoredLineLoads!);
            Assert.NotEmpty(result.RestoredPointSupports!);
            Assert.NotEmpty(result.RestoredLineSupports!);
            var originals = ReadRows(source);
            var written = ReadRows(output);
            foreach (long id in result.RestoredLineLoads!.Concat(result.RestoredPointSupports!).Concat(result.RestoredLineSupports!))
            {
                Assert.Equal(originals[id].OriginalId, written[id].OriginalId);
                Assert.Equal(originals[id].CreationDate, written[id].CreationDate);
                foreach (var symbol in originals.Values.Where(row => row.OwningId == id))
                {
                    Assert.Equal(symbol.OriginalId, written[symbol.Id].OriginalId);
                    Assert.Equal(symbol.CreationDate, written[symbol.Id].CreationDate);
                    Assert.Equal(id, written[symbol.Id].OwningId);
                }
            }
        }
        finally
        {
            File.Delete(stage);
            File.Delete(output);
        }
    }

    [SkippableFact]
    public void LegacyRestoration_ReconstructsANewSlabAndItsSupports()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_NEW_PANEL_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_CONTOURS_PROFILE");
        string output = TestFiles.Scratch("new-panel.rvt");
        string report = TestFiles.Scratch("new-panel.json");
        try
        {
            using var errors = new StringWriter();
            int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss",
                "--report", report, "--restore-legacy-analytics"], TextWriter.Null, errors);
            Assert.True(exit == 0, errors.ToString());
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            var result = json.RootElement;
            var restoredPanels = result.GetProperty("restoredAnalyticalPanels").EnumerateArray().ToArray();
            Assert.Equal(15, restoredPanels.Length);
            var newPanel = Assert.Single(restoredPanels, panel =>
                panel.GetProperty("sourceElementId").GetInt64() == panel.GetProperty("outputElementId").GetInt64());
            long id = newPanel.GetProperty("outputElementId").GetInt64();
            long owner = newPanel.GetProperty("physicalElementId").GetInt64();
            Assert.Equal(2, result.GetProperty("restoredAnalyticalOpenings").EnumerateArray()
                .Count(opening => opening.GetProperty("outputPanelElementId").GetInt64() == id));
            var archived = ReadRows(profile);
            Assert.DoesNotContain(id, archived.Keys);
            Assert.DoesNotContain(owner, archived.Keys);
            var written = ReadRows(output);
            Assert.Equal(owner, written[id].OwningId);
            var supports = result.GetProperty("restoredLineSupports").EnumerateArray().Select(s => s.GetInt64()).ToArray();
            Assert.Equal(8, supports.Length);
            var newSupports = supports.Where(support => !archived.ContainsKey(support)).ToArray();
            Assert.Equal(3, newSupports.Length);
            Assert.All(newSupports, support => Assert.Single(written.Values, row => row.OwningId == support));
            Assert.Equal(0, CoverageCensus.Read(output).Totals.ChecksumMismatches);
        }
        finally
        {
            File.Delete(output);
            File.Delete(report);
        }
    }

    [Fact]
    public void SlabPlacement_RequiresTheSameTransformForAllContours()
    {
        var arc = new LegacyAnalyticalMembers.CircularArc([0, 0, 0], [1, 0, 0], [0, 1, 0], 4, Math.PI);
        var exterior = new LegacyAnalyticalMembers.DirectedEdge[] { new(arc.At(0), arc.At(1), arc), new(arc.At(1), arc.At(0)) };
        var a = new double[] { 0, 1, 0 };
        var b = new double[] { 1, 1, 0 };
        var c = new double[] { 0, 2, 0 };
        var hole = new LegacyAnalyticalMembers.DirectedEdge[] { new(a, b), new(b, c), new(c, a) };
        var move = new LegacyAnalyticalMembers.SlabPlacement(1.25, [10, 12, 4]);
        var movedExterior = exterior.Select(move.Edge).ToArray();
        var movedHole = hole.Select(move.Edge).ToArray();
        Assert.NotNull(LegacyAnalyticalMembers.FindSlabPlacement([exterior, hole], [movedExterior, movedHole]));
        Assert.Null(LegacyAnalyticalMembers.FindSlabPlacement([exterior, hole], [movedExterior,
            hole.Select(new LegacyAnalyticalMembers.SlabPlacement(1.25, [10, 12.5, 4]).Edge).ToArray()]));
    }

    [SkippableFact]
    public void LegacyRestoration_WritesNewLineSupportsUsingCurrentElementRows()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_MODERN_SUPPORTS_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_CONTOURS_PROFILE");
        string output = TestFiles.Scratch("new-edge-supports.rvt");
        string report = TestFiles.Scratch("new-edge-supports.json");
        try
        {
            using var errors = new StringWriter();
            int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss",
                "--report", report, "--restore-legacy-analytics"], TextWriter.Null, errors);
            Assert.True(exit == 0, errors.ToString());
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            var root = json.RootElement;
            var archived = ReadRows(profile);
            var input = ReadRows(source);
            var written = ReadRows(output);
            var supports = root.GetProperty("restoredLineSupports").EnumerateArray().Select(s => s.GetInt64()).ToArray();
            Assert.Equal(9, supports.Length);
            var added = supports.Where(id => !archived.ContainsKey(id)).ToArray();
            Assert.Equal(4, added.Length);
            Assert.All(added, id =>
            {
                Assert.Equal(input[id], written[id]);
                var marker = Assert.Single(input.Values, row => row.OwningId == id);
                Assert.DoesNotContain(marker.Id, archived.Keys);
                Assert.Equal(marker, written[marker.Id]);
            });
            Assert.False(root.GetProperty("omittedProjectElements").TryGetProperty("BoundaryConditions", out _));
            Assert.Equal(0, CoverageCensus.Read(output).Totals.ChecksumMismatches);
        }
        finally
        {
            File.Delete(output);
            File.Delete(report);
        }

    }

    private static Dictionary<long, ElemTableLayout.Row> ReadRows(string path)
    {
        using var file = RootStorage.OpenRead(path);
        var schema = new FormatsSchema(TfSchemaReader.Read(file)!);
        return ElemTableLayout.TryParse(PagedGzipStream.Read(file, "Global", "ElemTable")!, schema)!
            .ToDictionary(row => row.Id);
    }

    [SkippableFact]
    public void LegacyRestoration_WritesLineSupportsOnArcsAndOpeningEdges()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_SUPPORTS_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_SUPPORTS_PROFILE");
        string output = TestFiles.Scratch("restored-edge-supports.rvt");
        string report = TestFiles.Scratch("restored-edge-supports.json");
        try
        {
            using var errors = new StringWriter();
            int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss",
                "--report", report, "--restore-legacy-analytics"], TextWriter.Null, errors);
            Assert.True(exit == 0, errors.ToString());
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            var root = json.RootElement;
            var supports = root.GetProperty("restoredLineSupports").EnumerateArray()
                .Select(support => support.GetInt64()).ToArray();
            Assert.Equal(10, supports.Distinct().Count());
            Assert.Equal(14, root.GetProperty("restoredAnalyticalPanels").GetArrayLength());
            Assert.Equal(3, root.GetProperty("restoredAnalyticalOpenings").GetArrayLength());
            Assert.False(root.GetProperty("omittedProjectElements").TryGetProperty("BoundaryConditions", out _));

            using var rvt = RootStorage.OpenRead(output);
            var schema = new FormatsSchema(TfSchemaReader.Read(rvt)!);
            var rows = ElemTableLayout.TryParse(PagedGzipStream.Read(rvt, "Global", "ElemTable")!, schema)!;
            Assert.All(supports, id =>
            {
                Assert.Contains(rows, row => row.Id == id);
                Assert.Single(rows, row => row.OwningId == id);
            });
            Assert.Equal(0, CoverageCensus.Read(output).Totals.ChecksumMismatches);
        }
        finally
        {
            File.Delete(output);
            File.Delete(report);
        }
    }

    [SkippableFact]
    public void LegacyRestoration_RegistersOpeningsAsContoursOfTheirPanels()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_CONTOURS_SOURCE");
        string profile = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_CONTOURS_PROFILE");
        string output = TestFiles.Scratch("restored-contours.rvt");
        string report = TestFiles.Scratch("restored-contours.json");
        try
        {
            using var errors = new StringWriter();
            int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss",
                "--report", report, "--restore-legacy-analytics"], TextWriter.Null, errors);
            Assert.True(exit == 0, errors.ToString());
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            var root = json.RootElement;
            var openings = root.GetProperty("restoredAnalyticalOpenings").EnumerateArray().ToArray();
            Assert.Equal(3, openings.Select(o => o.GetProperty("sourceElementId").GetInt64()).Distinct().Count());
            var panelIds = root.GetProperty("restoredAnalyticalPanels").EnumerateArray()
                .Select(panel => panel.GetProperty("outputElementId").GetInt64()).ToHashSet();
            Assert.All(openings, opening => Assert.Contains(opening.GetProperty("outputPanelElementId").GetInt64(), panelIds));
            Assert.Equal(new[] { 1, 2 }, openings.GroupBy(o => o.GetProperty("outputPanelElementId").GetInt64())
                .Select(group => group.Count()).Order());
            Assert.False(root.GetProperty("omittedProjectElements").TryGetProperty("AnalyticalOpening", out _));
            Assert.Equal(0, CoverageCensus.Read(output).Totals.ChecksumMismatches);
        }
        finally
        {
            File.Delete(output);
            File.Delete(report);
        }
    }

    [Fact]
    public void LegacyRestoration_RequiresAWrite()
    {
        using var errors = new StringWriter();
        int exit = DowngradeCommand.Run(["new.rvt", "--target-profile", "old.rvt", "--check", "--restore-legacy-analytics"],
            TextWriter.Null, errors);
        Assert.Equal(1, exit);
        Assert.Contains("--restore-legacy-analytics requires --output", errors.ToString());
    }

    [SkippableFact]
    public void LegacyRestoration_WritesMembersPanelsSupportsAndAttachments()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_SOURCE");
        string profile = TestFiles.Find("rstbasic22.rvt");
        string output = TestFiles.Scratch("restored-analytics.rvt");
        string report = TestFiles.Scratch("restored-analytics.json");
        try
        {
            using var errors = new StringWriter();
            int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss",
                "--restore-legacy-analytics", "--report", report], TextWriter.Null, errors);
            Assert.True(exit == 0, errors.ToString());
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            var result = json.RootElement;
            var members = result.GetProperty("restoredAnalyticalMembers").EnumerateArray().ToArray();
            var panels = result.GetProperty("restoredAnalyticalPanels").EnumerateArray().ToArray();
            var points = result.GetProperty("restoredPointSupports").EnumerateArray().Select(e => e.GetInt64()).ToArray();
            var lines = result.GetProperty("restoredLineSupports").EnumerateArray().Select(e => e.GetInt64()).ToArray();
            Assert.Equal(90, members.Length);
            Assert.Equal(12, panels.Length);
            Assert.Equal(15, points.Length);
            Assert.Equal(5, lines.Length);
            Assert.Equal(0, result.GetProperty("omittedContextualAnalyticalMembers").GetInt32());
            var omissions = result.GetProperty("omittedProjectElements");
            Assert.False(omissions.TryGetProperty("AnalyticalPanel", out _));
            Assert.False(omissions.TryGetProperty("BoundaryConditions", out _));

            using var rvt = RootStorage.OpenRead(output);
            var schema = new FormatsSchema(TfSchemaReader.Read(rvt)!);
            var rows = ElemTableLayout.TryParse(PagedGzipStream.Read(rvt, "Global", "ElemTable")!, schema)!
                .ToDictionary(row => row.Id);
            var restored = members.Concat(panels).ToArray();
            Assert.All(restored, item =>
            {
                Assert.Equal(item.GetProperty("physicalElementId").GetInt64(),
                    rows[item.GetProperty("outputElementId").GetInt64()].OwningId);
            });
            Assert.All(points.Concat(lines), id => Assert.Contains(id, rows.Keys));
            var panelIds = panels.Select(x => x.GetProperty("outputElementId").GetInt64()).ToHashSet();
            var memberIds = members.Select(x => x.GetProperty("outputElementId").GetInt64()).ToHashSet();
            var attachments = result.GetProperty("restoredAttachedNodes").EnumerateArray().ToArray();
            Assert.Equal(17, attachments.Count(a => panelIds.Contains(a.GetProperty("hostElementId").GetInt64())));
            Assert.Single(attachments, a => memberIds.Contains(a.GetProperty("hostElementId").GetInt64()));
            Assert.All(attachments, a => Assert.Contains(a.GetProperty("elementId").GetInt64(), rows.Keys));
            Assert.Equal(0, CoverageCensus.Read(output).Totals.ChecksumMismatches);
        }
        finally
        {
            File.Delete(output);
            File.Delete(report);
        }
    }

    [Fact]
    public void Associations_OnlyIncludesExplicitLocalElementPairs()
    {
        var relations = DowngradeAnalytics.Associations(
            [
                ("a", """{"ReferenceId":1,"ExternalId":"9","LocalId":"10","IsLocalGroup":false,"IsExternalGroup":false}"""),
                ("b", """{"ReferenceId":2,"ExternalId":"9","LocalId":"20","IsLocalGroup":false,"IsExternalGroup":false}"""),
                ("c", """{"ReferenceId":1,"ExternalId":9,"LocalId":30,"IsLocalGroup":true,"IsExternalGroup":false}"""),
                ("d", """{"ReferenceId":1,"ExternalId":9,"LocalId":40,"IsLocalGroup":false,"IsExternalGroup":true}"""),
                ("e", """{"ReferenceId":1,"ExternalId":"9","LocalId":"10","IsLocalGroup":false,"IsExternalGroup":false}"""),
                ("f", """{"ReferenceId":1,"ExternalId":"0","LocalId":"50","IsLocalGroup":false,"IsExternalGroup":false}"""),
            ],
            [(".", """{"Id":1}"""), ("linked.rvt", """{"Id":2}""")]);

        Assert.Equal(9, Assert.Single(relations).Key);
        Assert.Equal(10, Assert.Single(relations[9]));
    }

    [Fact]
    public void Associations_RejectsMalformedLocalReference()
    {
        Assert.Throws<InvalidDataException>(() => DowngradeAnalytics.Associations([], [(".", "{")]));
    }

    [SkippableFact]
    public void WriteReport_ContainsOmittedAnalyticsAndDependentInstanceRecords()
    {
        string source = TestFiles.FileFromEnvironment("RVTIO_ANALYTICS_SOURCE");
        string profile = TestFiles.Find("rstbasic22.rvt");
        string output = TestFiles.Scratch("legacy-analytics.rvt");
        string report = TestFiles.Scratch("legacy-analytics.json");
        try
        {
            using var errors = new StringWriter();
            int exit = DowngradeCommand.Run([source, "--target-profile", profile, "--output", output, "--allow-loss", "--report", report],
                TextWriter.Null, errors);
            Assert.True(exit == 0, errors.ToString());
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            var root = json.RootElement;
            var omissions = root.GetProperty("omittedProjectElements");
            var analytics = root.GetProperty("omittedAnalyticalData").EnumerateArray().ToArray();
            foreach (var (className, geometry) in new[]
            {
                ("AnalyticalMember", "curves"), ("AnalyticalPanel", "contours"), ("BoundaryConditions", null),
            })
            {
                var elements = analytics.Where(element => element.GetProperty("class").GetString() == className).ToArray();
                Assert.NotEmpty(elements);
                Assert.Equal(omissions.GetProperty(className).GetInt32(), elements.Length);
                Assert.All(elements, element =>
                {
                    Assert.NotEmpty(element.GetProperty("physicalElementIds").EnumerateArray());
                    if (geometry is not null) Assert.NotEmpty(element.GetProperty(geometry).EnumerateArray());
                    Assert.NotEmpty(element.GetProperty("sourceRecords").GetProperty("102").GetBytesFromBase64());
                    Assert.False(element.TryGetProperty("decodeError", out _));
                    if (className == "BoundaryConditions")
                    {
                        Assert.Single(element.GetProperty("analyticalHostIds").EnumerateArray());
                        Assert.NotEmpty(element.GetProperty("dependentInstanceRecords").GetProperty("102").GetBytesFromBase64());
                        int type = element.GetProperty("fields").GetProperty("BoundaryConditions.m_type")[0].GetInt32();
                        if (type == 0) Assert.Equal(3, element.GetProperty("pointFeet").GetArrayLength());
                        if (type == 1) Assert.Single(element.GetProperty("curves").EnumerateArray());
                    }
                });
            }
        }
        finally
        {
            File.Delete(output);
            File.Delete(report);
        }
    }
}
