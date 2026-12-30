using RvtIO.Geometry;
using RvtIO.Ifc;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class NonVisibleQuantityGeometryTests
{
    [Fact]
    public void QuantityView_IsDecodedOnlyOnDemandAndCached()
    {
        int reads = 0;
        var block = new GRepData();
        var quantities = new GRepData();
        block.SetCoarseQuantityFactory(() => { reads++; return quantities; });

        Assert.Equal(0, reads);
        Assert.Same(quantities, block.CoarseQuantities);
        Assert.Same(quantities, block.CoarseQuantities);
        Assert.Equal(1, reads);
    }

    [Fact]
    public void QuantityView_KeepsTheBytesOfItsBlockAndNothingElseOfTheParse()
    {
        var source = new byte[32];
        var factory = GRepParserV2.CoarseQuantityFactory(source, 16, nativeWallBody: false);

        // What the deferred decode holds lives as long as the block: the parse context or the partition must not be among it.
        var held = factory.Target!.GetType().GetFields().Select(field => field.GetValue(factory.Target)).ToList();
        // The fourth is the way back into the file's layout the block was read by, which the later decode needs.
        Assert.Equal(4, held.Count);
        Assert.Contains(held, value => value is Func<IDisposable>);
        Assert.Contains(held, value => ReferenceEquals(value, source));
        Assert.Contains(held, value => value is uint and 16);
        Assert.Contains(held, value => value is false);
    }

    private static GRepFace Quad(double z) => new()
    {
        Vertices = [[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]],
        Origin = [0, 0, z], XVector = [0, 0, 1],
    };

    [Theory]
    [InlineData(0x000880e4u, true)]
    [InlineData(0x400880e4u, false)]
    [InlineData(0x00088004u, false)]
    public void QuantityView_IncludesHiddenBodiesButRejectsSuppressedAndIntermediateStates(uint flags, bool expected)
    {
        Assert.False(GRepParserV2.IsPhysicalBodyGeometry(flags));
        Assert.Equal(expected, GRepParserV2.IsPhysicalBodyGeometry(flags, includeNonVisible: true));
    }

    [Fact]
    public void QuantityView_ActivatesHiddenNodesWithoutChangingDefaultVisibility()
    {
        (ushort, int)[] queue = [(2092, 10), (1589, 11)];
        (int, string)[] links = [(-1, "m_subNodes"), (0, "m_pFaces")];
        var flags = new Dictionary<int, (int, int, int, uint)>
        {
            [10] = (-1, 0, -1, 0x880e4), [11] = (0, 0, -1, 0x88204),
        };
        Assert.Equal(-1, GRepParserV2.ResolveGeometryNodes(queue, links, flags)[11].Node);
        Assert.Equal(1, GRepParserV2.ResolveGeometryNodes(queue, links, flags, includeNonVisible: true)[11].Node);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoorArea_UsesQuantityViewForOwnOrNestedBodiesAndKeepsVisibleGeometry(bool nested)
    {
        var visible = new GRepData { Faces = [Quad(0)] };
        visible.Coarse = new GRepData { Faces = [Quad(0), Quad(1)] };
        visible.CoarseQuantities = new GRepData { IsOpenSurface = true, Faces = [Quad(0), Quad(1), Quad(2)] };
        var state = new ParsingState();
        state.GrepBlocks[20] = visible;
        state.GrepBlocks[10] = nested ? new GRepData
        {
            BoundingBox = [4, 5, 6, 5, 6, 6.5],
            Instances = [new GRepInstance { SymbolElemId = 20, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 4, 5, 6] }],
        } : visible;
        var body = ElementBuilder.BuildGeometryData(visible);
        var door = new Element { Id = 10, CategoryId = -2000023, Geometry = body };
        var info = new RevitFileInfo();
        info.Elements.Add(door);

        ElementBuilder.ApplyCoarseDoorWindowSurfaces(info, state);

        Assert.Equal(3, door.CoarseSurfaceArea!.Value, 12);
        Assert.Same(body, door.Geometry);
        Assert.Single(door.Geometry!.Faces);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinalizationOnlyResolvesDetachedQuantityGeometryWhenRequested(bool includeIfcQuantities)
    {
        int quantityReads = 0;
        var visible = new GRepData { Faces = [Quad(0)] };
        visible.SetCoarseQuantityFactory(() =>
        {
            quantityReads++;
            return new GRepData { IsOpenSurface = true, Faces = [Quad(1), Quad(2)] };
        });
        var state = new ParsingState { GrepBlocks = { [10] = visible } };
        var door = new Element { Id = 10, CategoryId = -2000023, Geometry = ElementBuilder.BuildGeometryData(visible) };
        var info = new RevitFileInfo { Elements = [door] };

        ElementBuilder.PostProcess(info, state, sceneOnly: !includeIfcQuantities);

        Assert.Equal(includeIfcQuantities ? 1 : 0, quantityReads);
        if (includeIfcQuantities) Assert.Equal(2d, door.CoarseSurfaceArea!.Value, 9);
        else Assert.Null(door.CoarseSurfaceArea);
        Assert.Single(door.Geometry!.Faces);
    }

    [Fact]
    public void ScratchDetailFlagsFollowNestedSymbolsWithoutReplayingGeometry()
    {
        using var stream = new MemoryStream();
        var backing = new PartitionChunks.Backing(stream);
        // Only the decoded summary is meaningful here; replaying the bytes would fail.
        var block = new PartitionChunks.Block([0], 0, 1, backing);
        var blocks = new GRepBlockStore();
        blocks.Set(10, new GRepData { Instances = [new GRepInstance { SymbolElemId = 20 }] }, block, 1);
        blocks.Set(20, new GRepData
        {
            Instances = [new GRepInstance { SymbolElemId = 10 }],
            CoarseQuantities = new GRepData(),
            Medium = new GRepData(),
        }, block, 1);

        Assert.True(blocks.HasDetailAlternative(10, GRepBlockStore.DetailAlternatives.CoarseQuantities, []));
        Assert.True(blocks.HasDetailAlternative(10, GRepBlockStore.DetailAlternatives.Medium, []));
        Assert.False(blocks.HasDetailAlternative(10, GRepBlockStore.DetailAlternatives.Coarse, []));
    }

    [Fact]
    public void ScratchDefersQuantityGeometryUntilRequested()
    {
        using var stream = new MemoryStream();
        var block = new PartitionChunks.Block([0], 0, 1, new PartitionChunks.Backing(stream));
        int reads = 0;
        var nested = new GRepData { Medium = new GRepData() };
        nested.SetCoarseQuantityFactory(() => { reads++; return null; });
        var blocks = new GRepBlockStore();

        blocks.Set(1, new GRepData { Instances = [new GRepInstance { SymbolElemId = 2 }] }, block, 1);
        blocks.Set(2, nested, block, 1);

        Assert.True(blocks.HasDetailAlternative(1, GRepBlockStore.DetailAlternatives.Medium, []));
        Assert.False(blocks.HasDetailAlternative(1, GRepBlockStore.DetailAlternatives.Coarse, []));
        Assert.Equal(0, reads);
        Assert.False(blocks.HasDetailAlternative(1, GRepBlockStore.DetailAlternatives.CoarseQuantities, []));
        Assert.False(blocks.HasDetailAlternative(1, GRepBlockStore.DetailAlternatives.CoarseQuantities, []));
        Assert.Equal(1, reads);
        GC.KeepAlive(nested);
    }

    [Fact]
    public void SurfaceArea_CountsSourceSurfaceOnceAcrossFacetsAndSeparatelyAcrossNodes()
    {
        var geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace { SourceFace = 7, GeometryNode = 1, QuadratureArea = 2, OuterVertices = Quad(0).Vertices },
                new GeoFace { SourceFace = 7, GeometryNode = 1, QuadratureArea = 2, OuterVertices = Quad(1).Vertices },
                new GeoFace { SourceFace = 7, GeometryNode = 2, QuadratureArea = 3, OuterVertices = Quad(2).Vertices },
                new GeoFace { OuterVertices = Quad(3).Vertices },
            ],
        };

        Assert.Equal(6, BrepMeasures.SurfaceAreaCurrent(geometry), 12);
    }
}
