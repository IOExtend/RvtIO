using System.Runtime.CompilerServices;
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
    public void SharedMultiNodeGeometryReplaysFromKeptBytesAfterCollection()
    {
        var firstFaces = LargeNodeFaces(41);
        var secondFaces = LargeNodeFaces(42);
        var first = TwoNodePlacement(0, firstFaces, secondFaces);
        var second = TwoNodePlacement(20, firstFaces, secondFaces);
        using var scratch = new CountingReadStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
        store.ArchiveForExport(new Element { Geometry = first });
        store.ArchiveForExport(new Element { Geometry = second });
        // Each node record is below the 128 KiB buffer size and well above the exact-size cache threshold.
        Assert.InRange(scratch.Length, 2 * 100_000, 2 * 131_072 + 1024);
        Assert.Equal(0, scratch.BytesRead);

        ReadNodesAndRelease(first);
        Collect();
        Assert.True(scratch.BytesRead > 0);
        for (int replay = 0; replay < 10; replay++)
        {
            long before = scratch.BytesRead;
            ReadNodesAndRelease(replay % 2 == 0 ? first : second);
            Collect();
            Assert.Equal(before, scratch.BytesRead);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadNodesAndRelease(GeometryData geometry)
    {
        var nodes = geometry.MeshNodes!;
        Assert.Equal(2, nodes.Count);
        Assert.Equal((5, 41), (nodes[0].Node, Assert.Single(nodes[0].Faces).Marker));
        Assert.Equal((6, 42), (nodes[1].Node, Assert.Single(nodes[1].Faces).Marker));
        foreach (var node in nodes)
        {
            var face = Assert.Single(node.Faces);
            var loop = Assert.Single(face.Loops);
            Assert.Equal(540, loop.Coedges.Count);
            Assert.Equal(0, loop.Coedges[0].EdgeMarker);
            Assert.Equal(0, loop.Coedges[0].Start[0]);
            Assert.Equal(3, loop.Coedges[0].Samples!.Length);
        }
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static GeometryData TwoNodePlacement(double offset, IReadOnlyList<BrFace> first, IReadOnlyList<BrFace> second) => new()
    {
        Faces =
        [
            new GeoFace
            {
                OuterVertices = [[offset, 0, 0], [offset + 1, 0, 0], [offset, 1, 0]],
                GeometryNode = 5,
                SourceFace = 31,
            },
        ],
        MeshNodes =
        [
            new GeometryNode(5, 7, first, 2.5, [1, 0, 0, 0, 1, 0, 0, 0, 1, offset, 0, 0])
                { SourceMeasures = (6, 7), Style = 2 },
            new GeometryNode(6, 8, second, 3.5, [1, 0, 0, 0, 1, 0, 0, 0, 1, offset, 0, 0])
                { SourceMeasures = (8, 9), Style = 3 },
        ],
    };

    private static List<BrFace> LargeNodeFaces(int marker)
    {
        var coedges = new List<MeshCoedge>(540);
        for (int i = 0; i < 540; i++)
        {
            double x = i * 0.5;
            coedges.Add(new MeshCoedge
            {
                EdgeMarker = i,
                OrientToLoop = (i & 1) == 0,
                Start = [x, 0, 0],
                End = [x + 1, 0, 0],
                Samples = [[x, 0, 0], [x + 0.25, 0.25, 0], [x + 1, 0, 0]],
            });
        }
        return
        [
            new BrFace
            {
                Marker = marker,
                SurfaceKind = SurfaceKind.Plane,
                Plane = new PlaneSurface { Origin = [0, 0, 0], U = [1, 0, 0], V = [0, 1, 0] },
                Loops = [new Loop { Coedges = coedges }],
            },
        ];
    }

    private sealed class CountingReadStream : MemoryStream
    {
        internal long BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int read = base.Read(buffer);
            BytesRead += read;
            return read;
        }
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
