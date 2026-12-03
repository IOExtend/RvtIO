using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests.Families;

public sealed class FineCircularEdgesTests
{
    private static int Faces(string path, bool fine) =>
        RvtDocument.Open(path, new() { R22Layout = true, FineCircularEdges = fine })
            .RawData.Elements.Sum(element => element.Geometry?.Faces.Count ?? 0);

    [SkippableFact]
    public void TheStoredPointsOfACircularEdgeGiveMoreFacesThanTheLowDetailSampling()
    {
        int plain = 0, fine = 0;
        foreach (string path in FamilyFiles.All())
        {
            int withOption = Faces(path, true);
            // A circle is never given fewer points than the low detail level takes.
            Assert.True(withOption >= Faces(path, false), path);
            fine += withOption;
            plain += Faces(path, false);
        }
        Assert.True(fine > plain);
    }

    [SkippableFact]
    public void TheOptionIsOffByDefault()
    {
        Assert.False(new RvtReaderOptions().FineCircularEdges);
        Assert.False(new RvtSceneOptions().FineCircularEdges);
    }

    private static int Triangles(string path, RvtSceneOptions? options) =>
        RvtSceneReader.Read(path, options).Document.Geometries.Sum(geometry => geometry.Indices.Count() / 3);

    [SkippableFact]
    public void ASceneReadWithTheOptionDrawsMoreTrianglesAndWithoutItTheSameAsBefore()
    {
        int plain = 0, fine = 0;
        foreach (string path in FamilyFiles.All())
        {
            int none = Triangles(path, null);
            // The option off is the default: the scene is the one of a read without options.
            Assert.Equal(none, Triangles(path, new RvtSceneOptions { FineCircularEdges = false }));
            int withOption = Triangles(path, new RvtSceneOptions { FineCircularEdges = true });
            Assert.True(withOption >= none, path);
            plain += none;
            fine += withOption;
        }
        Assert.True(fine > plain);
    }

    // The option also shows the other round faces of a family round: they are cut finer on the surfaces the file gives them.
    [SkippableFact]
    public void ASceneWithTheOptionCutsTheCurvedFacesOfAFamilyOnTheirSurfaces()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/cast-iron-bend.rfa"),
            new RvtReaderOptions { R22Layout = true, FineCircularEdges = true });

        int Of(bool fine) => RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "bend", FineCircularEdges = fine })
            .Document.Geometries.Sum(geometry => geometry.Indices.Count() / 3);

        int stored = Of(false), cut = Of(true);
        Assert.True(cut > 2 * stored, $"{stored} triangles became {cut}");
    }
}
