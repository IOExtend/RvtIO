using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ExportMeshNodeArchiveTests
{
    private static GeometryData WithNode(out GeometryNode node, out BrFace face)
    {
        var fixture = MeshFixtures.LoadPlanar().First(c => c.Loops.GetArrayLength() > 1);
        var built = MeshFixtures.BuildFace(fixture, (_, _, _) => null);
        face = new BrFace { Marker = 31, SurfaceKind = built.SurfaceKind, Flipped = built.Flipped, Plane = built.Plane, Loops = built.Loops };
        node = new GeometryNode(5, 7, [face], 2.5, [1, 0, 0, 0, 1, 0, 0, 0, 1, 3, 4, 5])
            { SourceMeasures = (6, 7), Ghost = false, Style = 2, RenderStyleId = 9 };
        return new GeometryData
        {
            Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], GeometryNode = 5, SourceFace = 31 }],
            MeshNodes = [node],
        };
    }

    [Fact]
    public void ExportedMeshNodesComeBackFromTheScratchAndMeshAsBefore()
    {
        var geometry = WithNode(out var original, out var face);
        Assert.True(FaceMesher.TryMesh(face, 0.2, original.Diagonal, out var before));
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });

        var nodes = geometry.MeshNodes!;
        var node = Assert.Single(nodes);
        Assert.NotSame(original, node);
        Assert.Equal((original.Node, original.NodeOrder, original.Diagonal), (node.Node, node.NodeOrder, node.Diagonal));
        Assert.Equal(original.Placement, node.Placement);
        Assert.Equal(original.SourceMeasures, node.SourceMeasures);
        Assert.Equal((original.Ghost, original.Style, original.RenderStyleId), (node.Ghost, node.Style, node.RenderStyleId));
        var restored = Assert.Single(node.Faces);
        Assert.Equal(31, restored.Marker);
        Assert.Equal(face.Loops.Count, restored.Loops.Count);
        Assert.True(FaceMesher.TryMesh(restored, 0.2, node.Diagonal, out var after));
        Assert.Equal(before.Vertices, after.Vertices);
        Assert.Equal(before.Triangles, after.Triangles);
        // While the list is held, a second read gives the same list.
        Assert.Same(nodes, geometry.MeshNodes);
        Assert.Equal(1, geometry.MeshNodeCount);
    }

    [Fact]
    public void SettingTheNodesReplacesTheArchivedOnes()
    {
        var geometry = WithNode(out _, out _);
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });
        var replacement = new List<GeometryNode>();
        geometry.MeshNodes = replacement;
        Assert.Same(replacement, geometry.MeshNodes);
        geometry.MeshNodes = null;
        Assert.Null(geometry.MeshNodes);
    }

    [Fact]
    public void NodesStayWhenTheFacesDoNotGoToTheScratch()
    {
        var geometry = WithNode(out _, out _);
        geometry.Faces = [];
        var nodes = geometry.MeshNodes;
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).ArchiveForExport(new Element { Geometry = geometry });
        Assert.Same(nodes, geometry.MeshNodes);
        Assert.Equal(0, scratch.Length);
    }
}
