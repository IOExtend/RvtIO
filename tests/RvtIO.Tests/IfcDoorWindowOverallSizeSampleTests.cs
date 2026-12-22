using System.Globalization;
using RvtIO.Ifc;
using Xunit;

namespace RvtIO.Tests;

/// <summary>OverallHeight, OverallWidth and the Height quantity of every door and window of two local Autodesk samples
/// against a reference IFC2X3 export of the same model (see docs/test-fixtures.md).</summary>
public class IfcDoorWindowOverallSizeSampleTests
{
    [SkippableFact]
    public void Architecture_DoorAndWindowSizesAgreeWithTheReference() =>
        Compare("ARCH25", heightExceptions: [], widthExceptions: []);

    // The values of the DACH sample that still differ: four sliding doors whose reference size is taken along another
    // axis (1128390, 1342877, 1358066, 1358165), the width of nine doors of a curtain wall, whose cell is not decoded,
    // and one insert the reference writes as zero (1407060).
    [SkippableFact]
    public void DACH_DoorAndWindowSizesAgreeWithTheReference() =>
        Compare("DACH24", heightExceptions: [1128390, 1342877, 1358066, 1358165, 1407060],
            widthExceptions:
            [
                1128390, 1342877, 1358066, 1358165, 1407060,
                1323860, 1323923, 1349593, 1356772, 1356926, 1391291, 3865852, 3865895, 3865899,
            ]);

    private static void Compare(string sample, int[] heightExceptions, int[] widthExceptions)
    {
        string model = TestFiles.FileFromEnvironment($"RVTIO_DOOR_WINDOW_{sample}_RVT");
        var reference = ReadSizes(TestFiles.FileFromEnvironment($"RVTIO_DOOR_WINDOW_{sample}_IFC"));
        var export = Export(model);

        Assert.NotEmpty(reference);
        Assert.Equal(reference.Keys.Order(), export.Keys.Order());
        var differences = new List<string>();
        foreach (var (tag, expected) in reference)
        {
            var actual = export[tag];
            Check("OverallHeight", expected.Height, actual.Height, heightExceptions);
            Check("OverallWidth", expected.Width, actual.Width, widthExceptions);
            // (the reference gives some inserts no Height quantity)
            if (expected.HeightQuantity is { } quantity) Check("Height quantity", quantity, actual.HeightQuantity, []);

            void Check(string name, double wanted, double? written, int[] exceptions)
            {
                if (!exceptions.Contains(tag) && !(written is { } value && Math.Abs(value - wanted) <= 1e-6))
                    differences.Add($"{tag} {name}: {written?.ToString(CultureInfo.InvariantCulture) ?? "none"}, reference {wanted.ToString(CultureInfo.InvariantCulture)}");
            }
        }
        Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences.Order(StringComparer.Ordinal)));
    }

    private static Dictionary<int, Size> Export(string path)
    {
        var reader = new RvtFileReader(new RvtReaderOptions
            { R22Layout = true, SeparateFacesWithDistinctOpenings = true, SystemFamilyNameLocale = "ENU" });
        var info = reader.Read(path);
        string output = TestFiles.Scratch($"overall-size-{Guid.NewGuid():N}.ifc");
        try
        {
            new IfcExporter(TextWriter.Null).Export(info, output);
            return ReadSizes(output);
        }
        finally { File.Delete(output); }
    }

    private readonly record struct Size(double Height, double Width, double? HeightQuantity);

    /// <summary>The sizes of the doors and windows of an IFC2X3 file, by tag, in its own length unit.</summary>
    private static Dictionary<int, Size> ReadSizes(string path)
    {
        var records = new Dictionary<string, (string Class, string[] Args)>();
        foreach (string line in File.ReadLines(path))
        {
            int equals = line.IndexOf('='), open = line.IndexOf('(');
            if (equals < 2 || open < equals || line[0] != '#' || !line.EndsWith(");", StringComparison.Ordinal)) continue;
            string type = line[(equals + 1)..open].Trim();
            if (type is "IFCDOOR" or "IFCWINDOW" or "IFCRELDEFINESBYPROPERTIES" or "IFCELEMENTQUANTITY" or "IFCQUANTITYLENGTH")
                records.Add(line[..equals].Trim(), (type, IfcExporter.SplitStepArguments(line[(open + 1)..^2])));
        }

        static double Real(string token) => double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        static string[] List(string token) => token.Trim().Trim('(', ')').Split(',', StringSplitOptions.TrimEntries);
        var heights = new Dictionary<string, double>();
        foreach (var (_, relation) in records.Values.Where(record => record.Class == "IFCRELDEFINESBYPROPERTIES"))
        {
            if (!records.TryGetValue(relation[5], out var set) || set.Class != "IFCELEMENTQUANTITY"
                || set.Args[2] != "'BaseQuantities'")
                continue;
            foreach (string id in List(set.Args[5]))
                if (records.TryGetValue(id, out var quantity) && quantity.Args[0] == "'Height'")
                    foreach (string product in List(relation[4]))
                        heights[product] = Real(quantity.Args[3]);
        }

        return records.Where(record => record.Value.Class is "IFCDOOR" or "IFCWINDOW").ToDictionary(
            record => int.Parse(record.Value.Args[7].Trim('\''), CultureInfo.InvariantCulture),
            record => new Size(Real(record.Value.Args[8]), Real(record.Value.Args[9]),
                heights.TryGetValue(record.Key, out double height) ? height : null));
    }
}
