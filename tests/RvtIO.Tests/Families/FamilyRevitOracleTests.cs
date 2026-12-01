using System.Globalization;
using RvtIO.Meshes;
using Xunit;
using Xunit.Abstractions;

namespace RvtIO.Tests.Families;

/// <summary>The computed types of private families against what Revit builds for them. An oracle is a file
/// "families/*.revit.tsv" of a fixture folder. Its first line, "file TAB path", names the family; then for each type either
/// "type TAB refused", or "type TAB applied" and a line "type TAB element id TAB x TAB y TAB z" per vertex, in
/// millimetres, of each form Revit shows.</summary>
public sealed class FamilyRevitOracleTests(ITestOutputHelper output)
{
    private const double Tolerance = 0.01, MillimetresPerFoot = 304.8;

    private sealed record Oracle(string Name, string Family,
        Dictionary<string, Dictionary<int, List<double[]>>> Applied, List<string> Refused);

    private static List<Oracle> Oracles()
    {
        foreach (string root in TestFiles.Roots())
        {
            string folder = Path.Combine(root, "families");
            if (Directory.Exists(folder) && Directory.GetFiles(folder, "*.revit.tsv") is { Length: > 0 } files)
                return files.Order(StringComparer.Ordinal).Select(Read).ToList();
        }
        throw TestFiles.Missing("families/*.revit.tsv");
    }

    private static Oracle Read(string path)
    {
        string[] lines = File.ReadAllLines(path);
        string[] head = lines[0].Split('\t');
        Assert.Equal("file", head[0]);
        var applied = new Dictionary<string, Dictionary<int, List<double[]>>>(StringComparer.Ordinal);
        var refused = new List<string>();
        foreach (string[] cells in lines.Skip(1).Select(line => line.Split('\t')))
        {
            if (cells is [var rejected, "refused"]) refused.Add(rejected);
            else if (cells is [var accepted, "applied"]) applied.Add(accepted, []);
            else
            {
                Assert.Equal(5, cells.Length);
                int element = int.Parse(cells[1], CultureInfo.InvariantCulture);
                if (!applied[cells[0]].TryGetValue(element, out var vertices)) applied[cells[0]][element] = vertices = [];
                vertices.Add(cells.Skip(2).Select(cell => double.Parse(cell, CultureInfo.InvariantCulture)).ToArray());
            }
        }
        return new(Path.GetFileName(path), head[1], applied, refused);
    }

    /// <summary>The document and its type indices by name, the name cleaned as the oracle writes it.</summary>
    private static (RvtDocument Document, Dictionary<string, int> Types) Open(Oracle oracle)
    {
        var document = RvtDocument.Open(oracle.Family, new RvtReaderOptions { R22Layout = true });
        var types = document.FamilyTypes!.Types
            .Select((type, index) => (Name: type.Name.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '), index))
            .ToDictionary(type => type.Name, type => type.index, StringComparer.Ordinal);
        return (document, types);
    }

    private static List<int> Differences(Dictionary<int, List<double[]>> expected, IReadOnlyList<ElementMesh> shown)
    {
        var ours = shown.Where(element => element.Meshes.Count > 0).ToDictionary(element => element.ElementId,
            element => element.Meshes.SelectMany(mesh => Enumerable.Range(0, mesh.Positions.Length / 3).Select(vertex =>
                Enumerable.Range(0, 3).Select(axis => mesh.Positions[3 * vertex + axis] * MillimetresPerFoot).ToArray())).ToList());
        return expected.Keys.Union(ours.Keys).Where(id => !expected.TryGetValue(id, out var there)
            || !ours.TryGetValue(id, out var here) || !Covered(there, here) || !Covered(here, there)).ToList();

        static bool Covered(List<double[]> points, List<double[]> by) => points.All(point =>
            by.Any(other => Math.Sqrt(Enumerable.Range(0, 3).Sum(axis => Math.Pow(point[axis] - other[axis], 2))) <= Tolerance));
    }

    [SkippableFact]
    public void NoShownTypeDiffersFromRevit()
    {
        var wrong = new List<string>();
        int compared = 0;
        foreach (var oracle in Oracles())
        {
            var (document, types) = Open(oracle);
            int shown = 0;
            var refusals = new List<string>();
            foreach (var (name, expected) in oracle.Applied)
            {
                var computed = ElementMeshes.ComputeFamilyType(document, types[name]);
                if (computed.Elements is not { } elements)
                {
                    refusals.Add($"{name}: {computed.Refusal!.Code} {computed.Refusal.Detail}");
                    continue;
                }
                shown++;
                if (Differences(expected, elements) is { Count: > 0 } ids)
                    wrong.Add($"{oracle.Name} '{name}': elements {string.Join(",", ids)}");
            }
            // A type that is shown without Revit's answer for it is not verified.
            foreach (var (name, index) in types)
                if (!oracle.Applied.ContainsKey(name) && !oracle.Refused.Contains(name)
                    && ElementMeshes.ComputeFamilyType(document, index).Elements != null)
                    wrong.Add($"{oracle.Name} '{name}': not in the oracle");
            output.WriteLine($"{oracle.Name}: Revit applied {oracle.Applied.Count} types, shown {shown}; "
                + $"not shown: {string.Join("; ", refusals)}");
            compared += shown;
        }
        Assert.Empty(wrong);
        Assert.True(compared > 0, "No type was compared.");
    }

    [SkippableFact]
    public void ATypeRevitRefusesIsRefused()
    {
        foreach (var oracle in Oracles().Where(oracle => oracle.Refused.Count > 0))
        {
            var (document, types) = Open(oracle);
            foreach (string name in oracle.Refused)
            {
                var computed = ElementMeshes.ComputeFamilyType(document, types[name]);
                output.WriteLine($"{oracle.Name} '{name}': {computed.Refusal?.Code}");
                Assert.True(computed.Elements == null, $"{oracle.Name} '{name}' is shown");
            }
        }
    }

    [SkippableFact]
    public void TheComparisonIsSensitive()
    {
        foreach (var oracle in Oracles())
        {
            var (document, types) = Open(oracle);
            foreach (var (name, expected) in oracle.Applied.Where(type => type.Value.Count > 0))
            {
                if (ElementMeshes.ComputeFamilyType(document, types[name]).Elements is not { } elements) continue;
                var (element, vertices) = expected.First();
                var moved = new Dictionary<int, List<double[]>>(expected)
                {
                    [element] = [[vertices[0][0] + 0.05, vertices[0][1], vertices[0][2]], .. vertices.Skip(1)],
                };

                Assert.Equal([element], Differences(moved, elements));
                return;
            }
        }
        Assert.Fail("No oracle has a type that is shown.");
    }
}
