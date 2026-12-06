using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The solid of the Light Source subcategory of a lighting fixture family: its Geometry node carries bit 0x40000000 in
/// the GInfo of its faces, which keeps it out of the body, but Revit's exporter writes it as part of the body. The bit stays
/// evidence against a face everywhere else (space boundaries, other categories), so the parser keeps such faces apart and the
/// graphics style of their node, known when the file is read, tells whether they are the light source.</summary>
public class LightSourceGeometryTests
{
    private static uint handle = 5000;

    /// <summary>The four faces of a tetrahedron at x = start of one node.</summary>
    private static List<GRepFace> Tetrahedron(double start, int node, int style)
    {
        double[][] p = [[start, 0, 0], [start + 1, 0, 0], [start, 1, 0], [start, 0, 1]];
        int[][] faces = [[0, 2, 1], [0, 1, 3], [1, 2, 3], [0, 3, 2]];
        return faces.Select(corner => new GRepFace
        {
            Vertices = corner.Select(index => p[index]).ToList(),
            Origin = p[corner[0]],
            XVector = [0, 0, 1],
            GeometryNode = node,
            GeometryStyle = style,
            GInfoFlags = 0x4008A004u,
            SourceFace = ++handle,
        }).ToList();
    }

    private static GRepData Block(int lightStyle, bool withLightSource = true)
    {
        var body = Tetrahedron(0, 1, -1);
        foreach (var face in body) face.GInfoFlags = 0x00088204u;
        var light = Tetrahedron(10, 2, lightStyle);
        return new GRepData
        {
            BoundingBox = [0, 0, 0, 1, 1, 1],
            Faces = body,
            Solids = [new GRepSolid { FaceIndices = [0, 1, 2, 3], IsClosed = true }],
            LightSourceFaces = withLightSource ? light : null,
            LightSourceSolids = withLightSource ? [new GRepSolid { FaceIndices = [0, 1, 2, 3], IsClosed = true }] : null,
        };
    }

    private static ParsingState StateWith(int style, int category)
    {
        var state = new ParsingState();
        state.GraphicsStyles[(uint)style] = (1, 9001, category);
        return state;
    }

    private static int Light => ElementBuilder.LightSourceCategoryId;

    [Fact]
    public void ClosedShellsOfLightSourceFaces_AreTheOnlyContentOfTheLightGeometry()
    {
        var block = Block(lightStyle: 77);
        var geometry = ElementBuilder.BuildLightSourceGeometry(block, StateWith(77, Light));

        Assert.NotNull(geometry);
        Assert.Equal(4, geometry!.Faces.Count);
        var solid = Assert.Single(geometry.BrepSolids!);
        Assert.True(solid.IsClosed);
        Assert.Equal(4, solid.FaceIndices.Count);
        Assert.Equal(11, geometry.BoundingBox![3]);
        Assert.Equal(10, geometry.BoundingBox[0]);
        // the block itself keeps its body: the legacy profile exports it
        Assert.Equal(4, block.Faces.Count);
        Assert.Equal(-2001121, ElementBuilder.LightSourceCategoryId);
    }

    [Theory]
    [InlineData(-2000151)]   // another category
    [InlineData(-2001120)]   // the lighting fixtures themselves
    [InlineData(0)]
    public void FacesOfAnotherCategory_WithTheBitStayOutOfTheBody(int category) =>
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), StateWith(77, category)));

    [Fact]
    public void FacesWhoseStyleIsUnknown_StayOutOfTheBody() =>
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 78), StateWith(77, Light)));

    [Fact]
    public void AStyleOfTheLightCategoryThatIsNotTheOnlyBlockOfItsCategory_StaysOut()
    {
        var state = StateWith(77, Light);
        state.GraphicsStyles[77] = (2, null, Light);
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), state));
        state.GraphicsStyles[77] = (0, null, Light);
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), state));
        state.GraphicsStyles[77] = (1, null, Light);
        Assert.NotNull(ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), state));
    }

    [Fact]
    public void ABlockWithoutKeptFaces_HasNoLightSourceGeometry() =>
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77, withLightSource: false), StateWith(77, Light)));

    [Fact]
    public void OpenShellsFacesInNoShellAndSmallGroups_StayOut()
    {
        var state = StateWith(77, Light);
        var open = Block(lightStyle: 77);
        open.LightSourceSolids![0].IsClosed = false;
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(open, state));

        var loose = Block(lightStyle: 77);
        loose.LightSourceSolids = [];
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(loose, state));
        loose.LightSourceSolids = null;
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(loose, state));

        var small = Block(lightStyle: 77);
        small.LightSourceSolids = [new GRepSolid { FaceIndices = [0, 1, 2], IsClosed = true }];
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(small, state));
    }

    [Fact]
    public void AShellWithAFaceOfAnotherStyle_StaysOutWhole()
    {
        var block = Block(lightStyle: 77);
        block.LightSourceFaces![3].GeometryStyle = 99;
        var state = StateWith(77, Light);
        state.GraphicsStyles[99] = (1, null, -2000151);
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(block, state));
    }

    [Fact]
    public void AClosedShellOfFacesWithoutTakenNode_StaysOut()
    {
        var block = Block(lightStyle: 77);
        block.LightSourceFaces![0].GeometryNode = -2;
        Assert.Null(ElementBuilder.BuildLightSourceGeometry(block, StateWith(77, Light)));
    }

    [Fact]
    public void TheShellsThatQualify_AreKeptBesideOnesThatDoNot()
    {
        var first = Tetrahedron(10, 2, 77);
        var second = Tetrahedron(20, 3, 78);
        var block = new GRepData
        {
            BoundingBox = [0, 0, 0, 1, 1, 1],
            LightSourceFaces = [.. first, .. second],
            LightSourceSolids =
            [
                new GRepSolid { FaceIndices = [0, 1, 2, 3], IsClosed = true },
                new GRepSolid { FaceIndices = [4, 5, 6, 7], IsClosed = true },
            ],
        };
        var geometry = ElementBuilder.BuildLightSourceGeometry(block, StateWith(77, Light));

        Assert.Equal(4, geometry!.Faces.Count);
        Assert.Single(geometry.BrepSolids!);
        Assert.Equal(11, geometry.BoundingBox![3]);
    }

    [Fact]
    public void ABlockWhoseBodyComesFromAMeshOrSymbols_KeepsTheLightSourceCandidatesOfItsWalk()
    {
        var candidates = Tetrahedron(10, 2, 77);
        var shells = new List<GRepSolid> { new() { FaceIndices = [0, 1, 2, 3], IsClosed = true } };
        // the block the mesh (or the instance) fallback returns has no face of the walk: it carries the candidates and shells
        var mesh = new GRepData { Faces = [], BoundingBox = [0, 0, 0, 1, 1, 1] };
        var kept = GRepParserV2.WithLightSourceCandidates(mesh, candidates, _ => shells);

        Assert.Same(mesh, kept);
        Assert.Same(candidates, kept!.LightSourceFaces);
        Assert.Same(shells, kept.LightSourceSolids);
        var light = ElementBuilder.BuildLightSourceGeometry(kept, StateWith(77, Light));
        Assert.Equal(4, light!.Faces.Count);
        Assert.Empty(kept.Faces);
        // nothing to keep, or no block: unchanged
        Assert.Null(GRepParserV2.WithLightSourceCandidates(null, candidates, _ => shells));
        var bare = new GRepData();
        Assert.Null(GRepParserV2.WithLightSourceCandidates(bare, null, _ => shells)!.LightSourceFaces);
        Assert.Null(GRepParserV2.WithLightSourceCandidates(bare, [], _ => shells)!.LightSourceSolids);
    }

    [Fact]
    public void TheLightSolids_ComeAfterTheFullGeometryOfTheElement_WithItsNestedPartsAndFlags()
    {
        var light = ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), StateWith(77, Light))!;
        var lightNodes = light.Faces.Select(face => face.GeometryNode).ToList();
        var own = ElementBuilder.BuildGeometryData(Block(lightStyle: 77, withLightSource: false))!;
        // a nested symbol placed into the geometry: its faces carry a node beyond those of the block
        var nested = own.Faces[0].Copy();
        nested.GeometryNode = 5;
        own.Faces.Add(nested);
        own.Instances = [new GeoInstance { SymbolId = 9 }];
        own.PlacedSymbolClipped = true;
        own.UnresolvedSymbol = true;
        own.PlacedSymbolBox = true;
        own.ExactMappedInstances = [new GeoInstance { SymbolId = 9 }];
        int ownFaces = own.Faces.Count;

        var combined = RvtIO.Ifc.IfcExporter.WithLightSource(own, light);

        Assert.Equal(ownFaces + 4, combined.Faces.Count);
        Assert.Contains(nested, combined.Faces);
        Assert.Same(own.Instances, combined.Instances);
        Assert.NotNull(combined.ExactMappedInstances);
        Assert.True(combined.PlacedSymbolClipped && combined.UnresolvedSymbol && combined.PlacedSymbolBox);
        Assert.Equal(2, combined.BrepSolids!.Count);
        Assert.Equal(Enumerable.Range(ownFaces, 4), combined.BrepSolids[1].FaceIndices);
        // the nodes of the light follow every node of the geometry, and neither argument changed
        Assert.All(combined.Faces.Skip(ownFaces), face => Assert.True(face.GeometryNode > 5));
        Assert.Equal(ownFaces, own.Faces.Count);
        Assert.Equal(lightNodes, light.Faces.Select(face => face.GeometryNode));
        Assert.Single(own.BrepSolids!);
        Assert.Equal(11, combined.BoundingBox![3]);
    }

    [Fact]
    public void TheSwapOfTheCurrentProfile_AddsTheLightToAFullCopyAndIsUndoneAfterTheExport()
    {
        var body = ElementBuilder.BuildGeometryData(Block(lightStyle: 77, withLightSource: false))!;
        body.Instances = [new GeoInstance { SymbolId = 9 }];
        var light = ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), StateWith(77, Light))!;
        var element = new Element { Geometry = body, LightSourceGeometry = light };
        var computed = new Element { Geometry = body, LightSourceGeometry = light, SerializedComputedSymbolGeometry = new GeometryData() };
        var swapped = RvtIO.Ifc.IfcExporter.UseLightSourceGeometryCurrent([element, computed]);

        Assert.NotSame(body, element.Geometry);
        Assert.Equal(8, element.Geometry!.Faces.Count);
        Assert.Same(body.Instances, element.Geometry.Instances);
        Assert.Same(body, computed.Geometry);
        Assert.Single(swapped);
        foreach (var (swappedElement, original) in swapped) swappedElement.Geometry = original;
        Assert.Same(body, element.Geometry);
        Assert.Equal(4, body.Faces.Count);
        // the bit itself still excludes a face from the body everywhere else
        Assert.False(GRepParserV2.IsPhysicalBodySurface(0x4008A004u));
    }

    private sealed class ThrowingWriter : StringWriter
    {
        public override void Write(char value) => throw new IOException("the export failed");
        public override void Write(string? value) => throw new IOException("the export failed");
        public override void WriteLine(string? value) => throw new IOException("the export failed");
    }

    [Fact]
    public void AnExportThatThrows_PutsTheGeometryBack()
    {
        var body = ElementBuilder.BuildGeometryData(Block(lightStyle: 77, withLightSource: false))!;
        var light = ElementBuilder.BuildLightSourceGeometry(Block(lightStyle: 77), StateWith(77, Light))!;
        var info = new RevitFileInfo();
        var element = new Element { Id = 12, Geometry = body, LightSourceGeometry = light, Category = "OST_LightingFixtures", CategoryId = -2001120 };
        info.Elements.Add(element);

        Assert.ThrowsAny<Exception>(() => new RvtIO.Ifc.IfcExporter { Profile = RvtIO.Ifc.IfcProfile.Current }.Export(info, new ThrowingWriter()));

        Assert.Same(body, element.Geometry);
        Assert.Same(element, Assert.Single(info.Elements));
    }
}
