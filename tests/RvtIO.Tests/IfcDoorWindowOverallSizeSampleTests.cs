using System.Globalization;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class IfcDoorWindowOverallSizeSampleTests
{
    [SkippableFact]
    public void Architecture_UnlinkedAuthoredWallCutsAgreeWithTheReference()
    {
        string model = TestFiles.FileFromEnvironment("RVTIO_DOOR_WINDOW_ARCH25_RVT");
        var reference = ReadSizes(TestFiles.FileFromEnvironment("RVTIO_DOOR_WINDOW_ARCH25_IFC"));
        var (elements, export) = Export(model);
        var measured = export.Values.Where(row => !row.Linked && elements.TryGetValue(row.Tag, out var element)
            && element.OwnSingleFamilyCutout is { } cut && cut.HostId == element.SerializedHostId
            && elements.GetValueOrDefault(cut.HostId)?.Location is { CurveType: "Line", ArcRadius: null }).ToArray();

        Assert.NotEmpty(measured);
        foreach (var row in measured)
        {
            Assert.True(reference.TryGetValue(row.Tag, out var expected), $"Missing reference for tag {row.Tag}.");
            Assert.Equal(expected.Height, row.Height, 6);
            Assert.Equal(expected.Width, row.Width, 6);
        }
    }

    [SkippableFact]
    public void DACH_UndecodedFilledWallCutsKeepTheParameterFirstFallback()
    {
        var (elements, export) = Export(TestFiles.FileFromEnvironment("RVTIO_DOOR_WINDOW_DACH24_RVT"));
        // This fixture uses metres. With a stored cut count but no readable profile, a parameter is still safer than a bounding box.
        var unmeasured = export.Values.Where(row => row.Linked && elements.TryGetValue(row.Tag, out var element)
            && element.OwnSingleFamilyCutout == null
            && IfcExporter.LinkedFamilyType(element, elements)?.SerializedCutLoopCount is > 0
            && !IfcExporter.LinkedFamilyCutTypes(element, elements).Any(type => type.FamilyCutLoops is { Count: > 0 })).ToArray();

        Assert.NotEmpty(unmeasured);
        foreach (var row in unmeasured)
        {
            var element = elements[row.Tag];
            var type = elements.GetValueOrDefault(element.FamilyTypeId);
            Assert.Equal(IfcExporter.GetDoorWindowHeight(element, type) / 1000, row.Height, 6);
            Assert.Equal(IfcExporter.GetDoorWindowWidth(element, type) / 1000, row.Width, 6);
        }
    }

    private static (Dictionary<int, Element> Elements, Dictionary<int, Size> Sizes) Export(string path)
    {
        var reader = new RvtFileReader(new RvtReaderOptions
            { R22Layout = true, SeparateFacesWithDistinctOpenings = true, SystemFamilyNameLocale = "ENU" });
        var info = reader.Read(path);
        string output = TestFiles.Scratch($"overall-size-{Guid.NewGuid():N}.ifc");
        try
        {
            new IfcExporter(TextWriter.Null).Export(info, output);
            return (info.Elements.ToDictionary(element => element.Id), ReadSizes(output));
        }
        finally { File.Delete(output); }
    }

    private readonly record struct Size(int Tag, double Height, double Width, bool Linked);

    private static Dictionary<int, Size> ReadSizes(string path)
    {
        var sizes = new Dictionary<int, (int Tag, double Height, double Width)>();
        var linked = new HashSet<int>();
        foreach (string line in File.ReadLines(path))
        {
            int equals = line.IndexOf('=');
            if (equals < 2 || line[0] != '#' || !line.EndsWith(");", StringComparison.Ordinal)) continue;
            var entity = line.AsSpan(equals + 1);
            bool isFill = entity.StartsWith("IFCRELFILLSELEMENT(", StringComparison.Ordinal);
            if (!isFill && !entity.StartsWith("IFCDOOR(", StringComparison.Ordinal)
                && !entity.StartsWith("IFCWINDOW(", StringComparison.Ordinal)) continue;
            var args = IfcExporter.SplitStepArguments(entity[(entity.IndexOf('(') + 1)..^2].ToString());
            if (isFill)
            {
                if (int.TryParse(args[5].AsSpan(1), out int filler)) linked.Add(filler);
            }
            else if (int.TryParse(args[7].Trim('\''), out int tag)
                && double.TryParse(args[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double height)
                && double.TryParse(args[9], NumberStyles.Float, CultureInfo.InvariantCulture, out double width))
            {
                int id = int.Parse(line.AsSpan(1, equals - 1), CultureInfo.InvariantCulture);
                sizes.Add(id, (tag, height, width));
            }
        }
        return sizes.ToDictionary(pair => pair.Value.Tag,
            pair => new Size(pair.Value.Tag, pair.Value.Height, pair.Value.Width, linked.Contains(pair.Key)));
    }
}
