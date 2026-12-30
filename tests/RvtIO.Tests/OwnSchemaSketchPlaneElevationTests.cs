using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A sketch plane of a file read by its own schema reports its elevation from the transform it stores.</summary>
public class OwnSchemaSketchPlaneElevationTests
{
    [SkippableTheory]
    [InlineData(2023)]
    [InlineData(2025)]
    [InlineData(2026)]
    public void Read_OfAProjectOfAnotherRelease_ReportsSketchPlaneElevationsAsNumbers(int release)
    {
        foreach (string candidate in PageCodecSampleTests.ProjectFiles())
        {
            using (var root = OpenMcdf.RootStorage.OpenRead(candidate))
                if (TfSchemaReader.Read(root) is not { } document || SchemaRelease.FromSchema(new FormatsSchema(document)) != release)
                    continue;
            var elevations = new RvtFileReader(new RvtReaderOptions()).Read(candidate).Elements
                .Where(e => e is { ReadByOwnSchema: true, NativeRootClassName: "SketchPlane" })
                .SelectMany(e => e.Parameters.Where(p => p.Id == (int)BuiltInParameter.LEVEL_ELEV)).ToList();
            if (elevations.Count == 0) continue;
            Assert.All(elevations, p => Assert.True(p.Value is double value && double.IsFinite(value) && (value == 0 || Math.Abs(value) > 1e-200)));
            return;
        }
        throw TestFiles.Missing($"a project of release {release} with sketch planes");
    }
}
