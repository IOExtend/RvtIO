using IOScene;
using RvtIO.Internal;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

public class EarlyGeometryPreviewTests
{
    [SkippableTheory]
    [InlineData("RVTIO_PREVIEW_TEST_R22")]
    [InlineData("RVTIO_PREVIEW_TEST_R26")]
    public void PreviewOfSavedGeometryPreservesFinalScene(string variable)
    {
        string path = TestFiles.FileFromEnvironment(variable);
        var previews = new List<SceneDocument>();
        using var input = File.OpenRead(path);
        using var controlTriangles = Scratch();
        using var previewTriangles = Scratch();
        var control = RvtSceneReader.ReadStream(input, Options(null), controlTriangles);
        var result = RvtSceneReader.ReadStream(input, Options(previews.Add), previewTriangles);

        var preview = Assert.Single(previews);
        Assert.NotEmpty(preview.Instances);
        var drawn = result.Document.Instances.Select(instance => instance.ElementId).ToHashSet();
        Assert.All(preview.Elements, element => Assert.Contains(element.Id, drawn));
        Assert.Equal(control.Diagnostics, result.Diagnostics);
        Assert.Equal(SceneJson.Write(control.Document), SceneJson.Write(result.Document));

        static RvtSceneOptions Options(Action<SceneDocument>? preview) => new()
        {
            ModelKey = "test.rvt",
            ReadSourceSceneGeometry = true,
            CreatePartitionScratch = Scratch,
            EarlyGeometryPreview = preview,
        };

        static FileStream Scratch() => new(TestFiles.Scratch(Guid.NewGuid().ToString("N")), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, bufferSize: 64 * 1024, FileOptions.DeleteOnClose);
    }

    [Fact]
    public void PreviewReferencesDoNotChangeDocumentKeys()
    {
        const long originalOwner = 6_000_000_000;
        const long previewReference = 7_000_000_000;
        const long documentReference = 8_000_000_000;
        var document = new ElementIdMap([new(originalOwner, originalOwner, 0, 0, 0)]);
        var preview = document.Copy();

        Assert.Equal(document.Key(originalOwner), preview.Key(originalOwner));
        int next = preview.Key(previewReference);

        Assert.False(document.TryGetKey(previewReference, out _));
        Assert.Equal(next, document.Key(documentReference));
    }

    [Fact]
    public void SourceGeometryPreviewIsBoundedAndReportedOnce()
    {
        var previews = new List<SceneDocument>();
        var options = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), new RvtSceneOptions
        {
            ModelKey = "test.rvt",
            ReadSourceSceneGeometry = true,
            EarlyGeometryPreview = previews.Add,
        });
        var face = new GRepFace
        {
            Origin = [0, 0, 0],
            XVector = [0, 0, 1],
            Vertices = [[0, 0, 0], [2, 0, 0], [0, 2, 0]],
        };
        var block = new GRepData { IsOpenSurface = true, Faces = [face] };
        var append = Assert.IsType<Func<int, int, GRepData, bool>>(options.PreviewOwnGeometry);
        for (int element = 1; element < 24; element++)
            Assert.True(append(element, -2000032, block));
        Assert.False(append(24, -2000032, block));
        Assert.False(append(25, -2000032, block));

        var preview = Assert.Single(previews);
        Assert.Equal(24, preview.Elements.Count);
        Assert.Equal(24, preview.Instances.Count);
        Assert.All(preview.Geometries, geometry => Assert.Equal(3, geometry.Indices.Count()));
        Assert.Equal("test.rvt", preview.Models[0].Key);
    }
}
