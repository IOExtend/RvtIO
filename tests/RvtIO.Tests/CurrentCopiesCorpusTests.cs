using System.Globalization;
using System.Text.Json;
using RvtIO.Ifc;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Checks chosen values of shared-work files saved in several increments against their reference IFC. The files are private, so a local
/// manifest named by RVTIO_CURRENT_COPIES_CORPUS lists them (see docs/test-fixtures.md).</summary>
public class CurrentCopiesCorpusTests
{
    private const string Variable = "RVTIO_CURRENT_COPIES_CORPUS";

    /// <summary>One value of the reference: the GlobalId of the product and the fact ("class", "name", "type", "container", "host",
    /// "fills" or "q:" and the name of a base quantity).</summary>
    private sealed record Pin(string Id, string Fact);

    /// <summary>Restored: values the default read lost while --keep-all-copies held them. Gained: values only the default read gets right.</summary>
    private sealed record Entry(string Path, string Reference, Pin[] Restored, Pin[] Gained);

    [SkippableFact]
    public void TheDefaultReadAgreesWithTheReferenceOnThePinnedValues()
    {
        string manifest = TestFiles.FileFromEnvironment(Variable);
        string folder = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        var entries = JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(manifest), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var failures = new List<string>();
        int spaces = 0, hosts = 0, values = 0, gains = 0;
        for (int index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var reference = Facts(Path.Combine(folder, entry.Reference));
            var byDefault = Export(Path.Combine(folder, entry.Path), resolve: true);
            var orphans = byDefault.Where(pair => pair.Value["class"] == "IFCOPENINGELEMENT" && !pair.Value.ContainsKey("host")).ToList();
            if (orphans.Count > 0) failures.Add($"file {index}: {orphans.Count} openings without IfcRelVoidsElement");
            foreach (var pin in entry.Restored.Concat(entry.Gained))
            {
                string? expected = Value(reference, pin);
                if (expected == null) failures.Add($"file {index}: the reference has no {pin}");
                else if (!Same(expected, Value(byDefault, pin))) failures.Add($"file {index}: {pin} is {Value(byDefault, pin) ?? "missing"}, not {expected}");
            }
            foreach (var pin in entry.Restored)
                if (reference.GetValueOrDefault(pin.Id)?["class"] == "IFCSPACE") spaces++;
                else if (pin.Fact == "host") hosts++;
                else values++;
            if (entry.Gained.Length == 0) continue;
            var keepAll = Export(Path.Combine(folder, entry.Path), resolve: false);
            foreach (var pin in entry.Gained)
                if (Value(reference, pin) is { } expected && Same(expected, Value(keepAll, pin)))
                    failures.Add($"file {index}: {pin} is right with every copy kept, so it is no gain");
                else gains++;
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(spaces > 0 && hosts > 0 && values > 0 && gains > 0,
            $"the manifest must pin a space, the host of an opening, another value and a gain; it has {spaces}, {hosts}, {values} and {gains}");
    }

    private static string? Value(Dictionary<string, Dictionary<string, string>> facts, Pin pin) =>
        facts.GetValueOrDefault(pin.Id) is not { } product ? null : product.GetValueOrDefault(pin.Fact);

    private static bool Same(string expected, string? actual) => actual != null && (expected == actual
        || double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
        && double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double b)
        && Math.Abs(a - b) <= 1e-6 * Math.Max(1, Math.Abs(a)));

    private static Dictionary<string, Dictionary<string, string>> Export(string path, bool resolve)
    {
        string output = TestFiles.Scratch($"current-copies-{Guid.NewGuid():N}.ifc");
        try
        {
            var info = new RvtFileReader(new RvtReaderOptions
            {
                R22Layout = true, SeparateFacesWithDistinctOpenings = true, SystemFamilyNameLocale = "ENU", ResolveCurrentCopies = resolve,
            }).Read(path);
            new IfcExporter(TextWriter.Null).Export(info, output);
            return Facts(output);
        }
        finally { File.Delete(output); }
    }

    /// <summary>The facts of every product of an IFC2X3 file, by its GlobalId.</summary>
    private static Dictionary<string, Dictionary<string, string>> Facts(string path)
    {
        var entities = new Dictionary<string, (string Type, string[] Args)>();
        foreach (string line in File.ReadLines(path))
        {
            int equals = line.IndexOf('='), open = line.IndexOf('(');
            if (equals < 2 || line[0] != '#' || open < equals || !line.EndsWith(");", StringComparison.Ordinal)) continue;
            string type = line[(equals + 1)..open].Trim();
            // The products and the relations between them; geometry and property sets are left out.
            if (type.StartsWith("IFCREL", StringComparison.Ordinal) || type is "IFCELEMENTQUANTITY" or "IFCQUANTITYLENGTH" or "IFCQUANTITYAREA" or "IFCQUANTITYVOLUME"
                || line.AsSpan(open + 1).StartsWith("'") && line.IndexOf('\'', open + 2) == open + 24)
                entities[line[..equals].Trim()] = (type, IfcExporter.SplitStepArguments(line[(open + 1)..^2]));
        }
        static string Text(string value) => value.Trim('\'');
        var facts = new Dictionary<string, Dictionary<string, string>>();
        foreach (var (type, args) in entities.Values)
            if (!type.StartsWith("IFCREL", StringComparison.Ordinal) && args.Length > 2 && Text(args[0]).Length == 22)
                facts.TryAdd(Text(args[0]), new() { ["class"] = type, ["name"] = Text(args[2]) });
        string? Id(string reference) => entities.TryGetValue(reference.Trim(), out var entity) ? Text(entity.Args[0]) : null;
        void Set(string product, string fact, string? value)
        {
            if (value != null && Id(product) is { } id && facts.TryGetValue(id, out var own)) own[fact] = value;
        }
        static string[] List(string value) => value.Trim('(', ')').Split(',');
        foreach (var (type, args) in entities.Values)
            switch (type)
            {
                case "IFCRELVOIDSELEMENT": Set(args[5], "host", Id(args[4])); break;
                case "IFCRELFILLSELEMENT": Set(args[5], "fills", Id(args[4])); break;
                case "IFCRELCONTAINEDINSPATIALSTRUCTURE": foreach (string product in List(args[4])) Set(product, "container", Id(args[5])); break;
                case "IFCRELDEFINESBYTYPE": foreach (string product in List(args[4])) Set(product, "type", Id(args[5])); break;
                case "IFCRELDEFINESBYPROPERTIES" when entities.TryGetValue(args[5].Trim(), out var set) && set.Type == "IFCELEMENTQUANTITY":
                    foreach (string quantity in List(set.Args[5]))
                        if (entities.TryGetValue(quantity.Trim(), out var measure))
                            foreach (string product in List(args[4])) Set(product, "q:" + Text(measure.Args[0]), measure.Args[3]);
                    break;
            }
        return facts;
    }
}
