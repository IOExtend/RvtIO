using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The read that takes the elements from the source records alone keeps the 64-bit owners in the framed streams; the quantities
/// measured on the stored solids are the ones of the full read.</summary>
public class SourceReadSolidQuantityTests
{
    [SkippableFact]
    public void HostVolumes_OfTheSourceRead_AreThoseOfTheFullRead()
    {
        foreach (string candidate in PageCodecSampleTests.ProjectFiles())
        {
            using (var root = OpenMcdf.RootStorage.OpenRead(candidate))
                if (TfSchemaReader.Read(root) is not { } document || SchemaRelease.FromSchema(new FormatsSchema(document)) != 2027) continue;
            var full = Volumes(candidate, source: false);
            if (full.Count == 0) continue;
            var source = Volumes(candidate, source: true);
            var both = full.Keys.Intersect(source.Keys).ToList();
            Assert.NotEmpty(both);
            Assert.All(both, id => Assert.Equal(full[id], source[id], Math.Abs(full[id]) * 1e-9));
            return;
        }
        throw TestFiles.Missing("a project of release 2027 with measured volumes");
    }

    // The volumes both reads can only take from the solids.
    private static Dictionary<int, double> Volumes(string path, bool source) =>
        new RvtFileReader(new RvtReaderOptions { ReadSourceSceneGeometry = source }).Read(path).Elements
            .Select(e => (e.Id, Volume: e.Parameters.FirstOrDefault(p => p.Id == (int)BuiltInParameter.HOST_VOLUME_COMPUTED && p.FromNativeFields)))
            .Where(e => e.Volume?.Value is double)
            .ToDictionary(e => e.Id, e => (double)e.Volume!.Value!);
}
