using System.Runtime.CompilerServices;
using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Gltf;
using RvtIO.Ifc;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The public triangle meshes (<see cref="ElementMeshes"/>) on synthetic geometry: triangulation, materials, hidden
/// nodes, the decision between a symbol placement and the element's own triangles, and winding.</summary>
public class ElementMeshesTests
{
    private const int Phase = 7;
    private const int SymbolId = 2;
    private const int InstanceId = 1;
    private static readonly double[] Identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];

    // ---- synthetic model ----

    /// <summary>An element the drawable rules keep: a generic model that names its project phase.</summary>
    private static Element Product(int id, GeometryData? geometry) => new()
    {
        Id = id,
        CategoryId = -2000151,
        Category = "OST_GenericModel",
        Geometry = geometry,
        Parameters = [new Parameter { Id = -1012100, Value = Phase }],
        SerializedCreatedPhaseId = Phase,
    };

    private static RvtDocument Document(params Element[] elements) => RvtDocument.FromInfo(new RevitFileInfo { Elements = [.. elements] });

    private static GeoFace Face(double[][] ring, double[] normal, int node = 1) =>
        new() { OuterVertices = [.. ring], Normal = normal, GeometryNode = node };

    /// <summary>The six faces of the box [min, max], counter-clockwise seen from outside, normals outward.</summary>
    private static List<(double[][] Ring, double[] Normal)> BoxFaces(double[] min, double[] max)
    {
        double[] C(int x, int y, int z) => [x == 0 ? min[0] : max[0], y == 0 ? min[1] : max[1], z == 0 ? min[2] : max[2]];
        return
        [
            ([C(0, 0, 0), C(0, 1, 0), C(1, 1, 0), C(1, 0, 0)], [0, 0, -1]),
            ([C(0, 0, 1), C(1, 0, 1), C(1, 1, 1), C(0, 1, 1)], [0, 0, 1]),
            ([C(0, 0, 0), C(1, 0, 0), C(1, 0, 1), C(0, 0, 1)], [0, -1, 0]),
            ([C(0, 1, 0), C(0, 1, 1), C(1, 1, 1), C(1, 1, 0)], [0, 1, 0]),
            ([C(0, 0, 0), C(0, 0, 1), C(0, 1, 1), C(0, 1, 0)], [-1, 0, 0]),
            ([C(1, 0, 0), C(1, 1, 0), C(1, 1, 1), C(1, 0, 1)], [1, 0, 0]),
        ];
    }

    private static GRepData BoxBlock(double[] min, double[] max, int? material = null) => new()
    {
        BoundingBox = [.. min, .. max],
        Faces = BoxFaces(min, max).Select(face => new GRepFace
        {
            Vertices = [.. face.Ring],
            Origin = face.Ring[0],
            XVector = face.Normal,   // the decoder keeps the polygon normal there
            GeometryNode = 1,
            RenderStyleId = material,
        }).ToList(),
    };

    /// <summary>A family symbol (a box) and an instance that places it, built by the reader's own element builder; the instance
    /// is then made a drawable product.</summary>
    private static RvtDocument PlacedSymbol(double[] transform, double[]? instanceBox, GRepData? ownFaces = null)
    {
        var state = new ParsingState();
        state.GrepBlocks[SymbolId] = BoxBlock([0, 0, 0], [1, 2, 3]);
        var instance = ownFaces ?? new GRepData();
        instance.BoundingBox = instanceBox;
        instance.Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = transform }];
        state.GrepBlocks[InstanceId] = instance;
        return Built(state, SymbolId);
    }

    /// <summary>The symbols <paramref name="symbolIds"/> and then the instance, built from the blocks of <paramref name="state"/> by the
    /// reader's own element builder; the instance is then made a drawable product.</summary>
    private static RvtDocument Built(ParsingState state, params uint[] symbolIds)
    {
        var info = new RevitFileInfo();
        foreach (uint symbolId in symbolIds) ElementBuilder.BuildBlockOnlyElement(symbolId, state, info);
        ElementBuilder.BuildBlockOnlyElement(InstanceId, state, info);
        MakeProduct(info.Elements.Single(candidate => candidate.Id == InstanceId));
        return RvtDocument.FromInfo(info);
    }

    /// <summary>Makes a built element a drawable product: a generic model that names its project phase.</summary>
    private static void MakeProduct(Element element)
    {
        element.IsBlockOnly = false;
        element.CategoryId = -2000151;
        element.Category = "OST_GenericModel";
        element.Parameters.Add(new Parameter { Id = -1012100, Value = Phase });
        element.SerializedCreatedPhaseId = Phase;
    }

    /// <summary>A symbol block of one triangle at <paramref name="x"/> that places the symbols <paramref name="nested"/> where it
    /// stands.</summary>
    private static GRepData TriangleBlock(double x, params int[] nested) => new()
    {
        Faces = [new GRepFace { Vertices = [[x, 0, 0], [x + 1, 0, 0], [x, 1, 0]], Origin = [x, 0, 0], XVector = [0, 0, 1], GeometryNode = 1 }],
        Instances = nested.Select(id => new GRepInstance { SymbolElemId = id, Transform = Identity }).ToList(),
    };

    // ---- geometry checks ----

    private static IEnumerable<(double[] A, double[] B, double[] C, double[] Normal)> Triangles(TriangleMesh mesh)
    {
        double[] P(double[] values, int vertex) => [values[3 * vertex], values[3 * vertex + 1], values[3 * vertex + 2]];
        for (int index = 0; index < mesh.Indices.Length; index += 3)
            yield return (P(mesh.Positions, mesh.Indices[index]), P(mesh.Positions, mesh.Indices[index + 1]),
                P(mesh.Positions, mesh.Indices[index + 2]), P(mesh.Normals, mesh.Indices[index]));
    }

    private static double[] Cross(double[] a, double[] b, double[] c)
    {
        double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
        return [uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx];
    }

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double Area(IEnumerable<TriangleMesh> meshes) =>
        meshes.SelectMany(Triangles).Sum(t => Math.Sqrt(Dot(Cross(t.A, t.B, t.C), Cross(t.A, t.B, t.C))) / 2);

    /// <summary>Every triangle is counter-clockwise around its (flat) vertex normal.</summary>
    private static void AssertWindingFollowsNormals(IEnumerable<TriangleMesh> meshes)
    {
        foreach (var (a, b, c, normal) in meshes.SelectMany(Triangles))
            Assert.True(Dot(Cross(a, b, c), normal) > 0);
    }

    // ---- faces of an earlier state of a solid ----

    // The GInfo flags of a Face of the solid as it is, and of one a cut left behind: it lacks the bit of a live face.
    private const uint LiveFlags = 0x00088204, RetiredFlags = 0x00008204, HiddenFlags = 0x000882E4;

    // All three visibility bits (0xE0) hide a face; one of them alone does not.
    [Theory]
    [InlineData(RetiredFlags, 1)]
    [InlineData(HiddenFlags, 1)]
    [InlineData(LiveFlags | 0x20u, 10)]
    [InlineData(LiveFlags | 0x60u, 10)]
    public void AFaceOfAnEarlierStateOfTheSolidOrAHiddenOneIsNotDrawn(uint flags, double area)
    {
        var live = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 0, 1]);
        var other = Face([[0, 0, 1], [3, 0, 1], [3, 3, 1], [0, 3, 1]], [0, 0, 1]);
        (live.GInfoFlags, other.GInfoFlags) = (LiveFlags, flags);

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, new GeometryData { Faces = [live, other] }))).Elements);

        Assert.Equal(area, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AVisibleUnfilledFaceOutranksItsHiddenFilledCopy(bool hiddenFirst)
    {
        var visible = QuadAt(0, 1, 0x00088004);
        var hidden = QuadAt(0, 1, HiddenFlags);
        var block = new GRepData
        {
            IsOpenSurface = true,
            Faces = [hiddenFirst ? hidden : visible, hiddenFirst ? visible : hidden, QuadAt(1, 1, LiveFlags)],
        };
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, ElementBuilder.BuildGeometryData(block)))).Elements);

        Assert.Equal(2, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    [Fact]
    public void LosingOnlyHiddenDuplicatesDoesNotKeepTheUntakenMesh()
    {
        var block = new GRepData
        {
            IsOpenSurface = true,
            Faces = [.. Enumerable.Range(0, 4).Select(z => QuadAt(z, 1, HiddenFlags)),
                .. Enumerable.Range(0, 5).Select(z => QuadAt(z, 2, LiveFlags)), QuadAt(100, -3, LiveFlags)],
        };
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, ElementBuilder.BuildGeometryData(block)))).Elements);

        Assert.Equal(4, element.Meshes.SelectMany(mesh => mesh.Positions.Where((_, i) => i % 3 == 2)).Max());
        Assert.Equal(5, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    // Hidden faces of node 1 that a copy of another node draws keep node 1 covered, so its later faces are not missing.
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public void ANodeWhoseHiddenFacesACopyDrawsIsNotMissing(int copyNode, bool ownFirst)
    {
        static IEnumerable<GRepFace> Quads(int node, uint flags) => Enumerable.Range(0, 4).Select(z => QuadAt(z, node, flags));
        var copies = Quads(copyNode, LiveFlags);
        var own = Quads(1, LiveFlags);
        var block = new GRepData
        {
            IsOpenSurface = true,
            Faces = [.. Quads(1, HiddenFlags), .. ownFirst ? own : copies, .. ownFirst ? copies : own, QuadAt(100, -3, LiveFlags)],
        };
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, ElementBuilder.BuildGeometryData(block)))).Elements);

        Assert.Equal(3, element.Meshes.SelectMany(mesh => mesh.Positions.Where((_, i) => i % 3 == 2)).Max());
        Assert.Equal(4, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    [Theory]
    [InlineData(4, LiveFlags, 50, 5)]
    [InlineData(4, HiddenFlags, 3, 4)]
    [InlineData(3, HiddenFlags, 2, 3)]
    public void HidingARetainedFaceDoesNotRevealTheUntakenMesh(int duplicates, uint flags, int lastZ, int area)
    {
        IEnumerable<GRepFace> Quads(int node) => Enumerable.Range(0, duplicates).Select(z => QuadAt(z, node, LiveFlags));
        var block = new GRepData
        {
            IsOpenSurface = true,
            Faces = [QuadAt(50, 1, flags), .. Quads(2), .. Quads(1), QuadAt(100, -3, LiveFlags)],
        };
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, ElementBuilder.BuildGeometryData(block)))).Elements);

        Assert.Equal(lastZ, element.Meshes.SelectMany(mesh => mesh.Positions.Where((_, i) => i % 3 == 2)).Max());
        Assert.Equal(area, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    // What a cut retired is not missing geometry: the unfilled box a curtain wall keeps of its body repeats those faces.
    [Fact]
    public void ARetiredFaceKeepsItsNodeFromBeingMissing()
    {
        static IEnumerable<GRepFace> Quads(uint flags) => Enumerable.Range(0, 4).Select(z => QuadAt(z, 1, flags));
        var block = new GRepData
        {
            IsOpenSurface = true,
            Faces = [.. Quads(RetiredFlags), .. Quads(0x00088004), QuadAt(50, 1, LiveFlags), QuadAt(100, -3, LiveFlags)],
        };
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, ElementBuilder.BuildGeometryData(block)))).Elements);

        Assert.Equal(50, element.Meshes.SelectMany(mesh => mesh.Positions.Where((_, i) => i % 3 == 2)).Max());
        Assert.Equal(1, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    private static GRepFace QuadAt(int z, int node, uint flags) => new()
    {
        Origin = [0, 0, z], XVector = [0, 0, 1], Vertices = [[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]],
        GeometryNode = node, SourceFace = (uint)(z + 1), GInfoFlags = flags,
    };

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void AVisibleUntakenCopyDoesNotRemoveTheIfcCap(IfcSchema schema)
    {
        var box = BoxBlock([0, 0, 0], [1, 1, 1]);
        foreach (var face in box.Faces) face.GInfoFlags = LiveFlags;
        box.Faces[1].GInfoFlags = HiddenFlags;
        box.Solids = [new GRepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }];
        string path = TestFiles.Scratch($"taken-cap-{schema}.ifc");
        var exporter = new IfcExporter { Profile = IfcProfile.Current, Schema = schema, Timestamp = DateTimeOffset.UnixEpoch };
        string Export()
        {
            var element = Product(1, ElementBuilder.BuildGeometryData(box));
            exporter.Export(new RevitFileInfo { Elements = [element] }, path);
            return File.ReadAllText(path);
        }

        string control = Export();
        Assert.Contains("=IFCEXTRUDEDAREASOLID(", control);

        box.Faces.Add(box.Faces[1] with { GeometryNode = -3, GInfoFlags = LiveFlags });
        Assert.Equal(control, Export());
    }

    // The body of a curtain wall is nothing but such faces: its panels are what is drawn.
    [Fact]
    public void ABodyOfNothingButEarlierFacesIsDrawnAsNothingAndIsNotMissing()
    {
        var retired = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 0, 1]);
        retired.GInfoFlags = RetiredFlags;

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, new GeometryData { Faces = [retired] }))).Elements);

        Assert.Empty(element.Meshes);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    // The same body once its faces are in scratch storage: the state of each face comes back from the archive.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnArchivedBodyOfNothingButEarlierFacesIsDrawnAsNothingAndIsNotMissing(bool placedFromRetired)
    {
        var earlier = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 0, 1]);
        if (placedFromRetired) earlier.PlacedFromRetired = true;
        else earlier.GInfoFlags = RetiredFlags;
        var product = Product(1, new GeometryData { Faces = [earlier] });
        using var scratch = new MemoryStream();
        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(product);
        Assert.NotSame(earlier, Assert.Single(product.Geometry!.ReadFaces));

        var element = Assert.Single(ElementMeshes.Extract(Document(product)).Elements);

        Assert.Empty(element.Meshes);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }
    [Theory]
    [InlineData(true, RetiredFlags)]
    [InlineData(false, RetiredFlags)]
    [InlineData(true, HiddenFlags)]
    [InlineData(false, HiddenFlags)]
    public void AnEarlierOrHiddenFaceOfAPlacedSymbolIsNotDrawn(bool useSymbolPlacements, uint flags)
    {
        var state = new ParsingState();
        var symbol = BoxBlock([0, 0, 0], [1, 2, 3]);
        foreach (var face in symbol.Faces) face.GInfoFlags = LiveFlags;
        symbol.Faces.Add(new GRepFace
        {
            Vertices = [[0, 0, 3], [1, 0, 3], [1, 1, 3], [0, 1, 3]], Origin = [0, 0, 3], XVector = [0, 0, 1],
            GeometryNode = 1, GInfoFlags = flags,
        });
        state.GrepBlocks[SymbolId] = symbol;
        state.GrepBlocks[InstanceId] = new GRepData
        {
            BoundingBox = [10, 0, 0, 11, 2, 3],
            Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0] }],
        };

        var document = Built(state, SymbolId);
        var set = ElementMeshes.Extract(document, new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements });
        var element = set.Elements.Single(item => item.ElementId == InstanceId);

        var meshes = element.Placements.Count > 0 ? set.Symbols[SymbolId] : element.Meshes;
        Assert.Equal(useSymbolPlacements, element.Placements.Count > 0);
        Assert.Equal(22, Area(meshes), 9);
    }

    // ---- void forms ----

    // The GInfo flags of a face of a void form, and of a face the void leaves in the solid it cuts: both have the style of voids.
    [Theory]
    [InlineData(0x00088004u, -4000010, 1.0)]
    [InlineData(0x00088604u, -4000010, 10.0)]
    [InlineData(0x00088004u, -4000009, 10.0)]
    [InlineData(null, -4000010, 10.0)]
    public void OnlyTheUnfilledFacesOfAVoidFormAreLeftOut(uint? flags, int style, double area)
    {
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData { Faces = [Square(1, 0, LiveFlags), Square(3, 1, flags, style)] };

        var element = Assert.Single(ElementMeshes.Extract(Built(state)).Elements);

        Assert.Equal(area, Area(element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    private static GRepFace Square(double side, double z, uint? flags, int? style = null, int node = 1) => new()
    {
        Vertices = [[0, 0, z], [side, 0, z], [side, side, z], [0, side, z]], Origin = [0, 0, z], XVector = [0, 0, 1],
        GeometryNode = node, GInfoFlags = flags, RenderStyleId = style,
    };

    // Of faces with the same outline the first is kept: a void at the bottom of a pocket then stands for the floor of the solid.
    [Theory]
    [InlineData(false, LiveFlags, 5.0)]
    [InlineData(true, LiveFlags, 5.0)]
    [InlineData(false, RetiredFlags, 4.0)]
    [InlineData(true, RetiredFlags, 4.0)]
    [InlineData(false, HiddenFlags, 4.0)]
    [InlineData(true, HiddenFlags, 4.0)]
    public void AVoidFormWithTheOutlineOfAFaceOfTheSolidStandsForIt(bool placed, uint solidFlags, double area)
    {
        const uint OtherSymbolId = 77;
        var state = new ParsingState();
        GRepFace hole = Square(1, 0, 0x00088004, -4000010), floor = Square(1, 0, solidFlags), top = Square(2, 1, LiveFlags);
        if (placed)
        {
            state.GrepBlocks[SymbolId] = new GRepData { Faces = [hole] };
            state.GrepBlocks[OtherSymbolId] = new GRepData { Faces = [floor, top] };
            state.GrepBlocks[InstanceId] = new GRepData
            {
                Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity },
                    new GRepInstance { SymbolElemId = (int)OtherSymbolId, Transform = Identity }],
            };
        }
        else state.GrepBlocks[InstanceId] = new GRepData { Faces = [hole, floor, top] };

        var document = placed ? Built(state, SymbolId, OtherSymbolId) : Built(state);
        var set = ElementMeshes.Extract(document, new ElementMeshOptions { UseSymbolPlacements = false });

        Assert.Equal(area, Area(set.Elements.Single(item => item.ElementId == InstanceId).Meshes), 9);
    }

    // A void does not take the place of the drawn copy that stands for a hidden face with the same outline.
    [Theory]
    [InlineData(false, false, 4.0)]
    [InlineData(true, false, 4.0)]
    [InlineData(false, true, 5.0)]
    [InlineData(true, true, 5.0)]
    public void AVoidFormDoesNotDrawAHiddenFaceNorKeepItsDrawnCopyOut(bool placed, bool drawnCopy, double area)
    {
        const uint OtherSymbolId = 77;
        var state = new ParsingState();
        GRepFace hidden = Square(1, 0, HiddenFlags), hole = Square(1, 0, 0x00088004, -4000010);
        List<GRepFace> others = [hole, Square(2, 1, LiveFlags)];
        if (drawnCopy) others.Add(Square(1, 0, LiveFlags));
        if (placed)
        {
            state.GrepBlocks[SymbolId] = new GRepData { Faces = [hidden] };
            state.GrepBlocks[OtherSymbolId] = new GRepData { Faces = others };
            state.GrepBlocks[InstanceId] = new GRepData
            {
                Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity },
                    new GRepInstance { SymbolElemId = (int)OtherSymbolId, Transform = Identity }],
            };
        }
        else state.GrepBlocks[InstanceId] = new GRepData { Faces = [hidden, .. others] };

        var document = placed ? Built(state, SymbolId, OtherSymbolId) : Built(state);
        var set = ElementMeshes.Extract(document, new ElementMeshOptions { UseSymbolPlacements = false });

        Assert.Equal(area, Area(set.Elements.Single(item => item.ElementId == InstanceId).Meshes), 9);
    }

    [Fact]
    public void AVoidFormDoesNotTakeThePlaceOfTheOutlineThatDrawsAHiddenSuccessorOfARetiredFace()
    {
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData
        {
            Faces = [Square(1, 0, RetiredFlags), Square(1, 0, 0x00088004, -4000010), Square(1, 0, 0x00088004), Square(1, 0, HiddenFlags),
                Square(2, 1, LiveFlags)],
        };

        Assert.Equal(5, Area(Assert.Single(ElementMeshes.Extract(Built(state)).Elements).Meshes), 9);
    }

    // A duplicate that the mesh leaves out with its untaken node does not stand for the void face it matches.
    [Theory]
    [InlineData(false, -1, 9.0)]
    [InlineData(false, 1, 10.0)]
    [InlineData(true, -1, 9.0)]
    [InlineData(true, 1, 10.0)]
    public void ADuplicateOnAnUntakenNodeDoesNotDrawAVoidFaceOfATakenNode(bool placed, int duplicateNode, double area)
    {
        const uint OtherSymbolId = 77;
        var state = new ParsingState();
        var hole = Square(1, 0, 0x00088004, -4000010);
        var duplicate = Square(1, 0, LiveFlags, node: duplicateNode);
        var solid = Square(3, 1, LiveFlags);
        if (placed)
        {
            state.GrepBlocks[SymbolId] = new GRepData { Faces = [hole] };
            state.GrepBlocks[OtherSymbolId] = new GRepData { Faces = [duplicate, solid] };
            state.GrepBlocks[InstanceId] = new GRepData
            {
                Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity },
                    new GRepInstance { SymbolElemId = (int)OtherSymbolId, Transform = Identity }],
            };
        }
        else state.GrepBlocks[InstanceId] = new GRepData { Faces = [hole, duplicate, solid] };

        var document = placed ? Built(state, SymbolId, OtherSymbolId) : Built(state);
        var set = ElementMeshes.Extract(document, new ElementMeshOptions { UseSymbolPlacements = false });

        Assert.Equal(area, Area(set.Elements.Single(item => item.ElementId == InstanceId).Meshes), 9);
    }

    // Four repeated faces of another node leave it without faces. That ghost node keeps the faces of untaken nodes in the symbol,
    // and with them the floor the void face stands for. A placement of it drops them, as an element without a ghost node does.
    private static List<GRepFace> VoidBesideRepeats(bool repeats)
    {
        List<GRepFace> faces = [Square(1, 0, 0x00088004, -4000010), Square(1, 0, LiveFlags, node: -1), Square(3, 1, LiveFlags)];
        faces.AddRange(Enumerable.Range(2, 4).Select(z => Square(1, z, LiveFlags)));
        if (repeats) faces.AddRange(Enumerable.Range(2, 4).Select(z => Square(1, z, LiveFlags, node: 2)));
        for (int index = 0; index < faces.Count; index++) faces[index].SourceFace = (uint)index + 1;
        return faces;
    }

    [Theory]
    [InlineData(false, false, 13.0)]
    [InlineData(true, false, 14.0)]
    [InlineData(true, true, 14.0)]
    public void AGhostNodeOfRepeatedFacesKeepsTheVoidFaceThatStandsForAnUntakenOne(bool repeats, bool archive, double area)
    {
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData { Faces = VoidBesideRepeats(repeats), IsOpenSurface = true };
        var document = Built(state);
        using var scratch = new MemoryStream();
        if (archive) new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(document.GetElement(InstanceId)!);

        var element = Assert.Single(ElementMeshes.Extract(document).Elements);

        Assert.Equal(area, Area(element.Meshes), 9);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APlacedSymbolDrawsAVoidFaceByTheNodesOfTheElement(bool useSymbolPlacements)
    {
        var state = new ParsingState();
        state.GrepBlocks[SymbolId] = new GRepData { Faces = VoidBesideRepeats(repeats: true), IsOpenSurface = true };
        state.GrepBlocks[InstanceId] = new GRepData
        {
            Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }],
        };

        var set = ElementMeshes.Extract(Built(state, SymbolId), new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements });

        // The element has no ghost node, so it drops the untaken floor and does not share the mesh of the symbol, which keeps it.
        var element = set.Elements.Single(item => item.ElementId == InstanceId);
        Assert.Empty(element.Placements);
        Assert.Equal(13, Area(element.Meshes), 9);
    }

    [Fact]
    public void ARepeatedVoidFaceOfAPlacedSymbolHandsOnTheUntakenFaceItStandsFor()
    {
        const uint OtherSymbolId = 77;
        var state = new ParsingState();
        var hole = Square(1, 0, 0x00088004, -4000010);
        state.GrepBlocks[SymbolId] = new GRepData { Faces = [hole] };
        state.GrepBlocks[OtherSymbolId] = new GRepData
        {
            Faces = [hole, Square(1, 0, LiveFlags, node: -1), Square(3, 1, LiveFlags)],
        };
        // The display-only node makes the element draw its untaken faces.
        state.GrepBlocks[InstanceId] = new GRepData
        {
            Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity },
                new GRepInstance { SymbolElemId = (int)OtherSymbolId, Transform = Identity }],
            DisplayOnlyNodes = [(5, 0, 0)],
        };

        var set = ElementMeshes.Extract(Built(state, SymbolId, OtherSymbolId),
            new ElementMeshOptions { UseSymbolPlacements = false });

        Assert.Equal(10, Area(set.Elements.Single(item => item.ElementId == InstanceId).Meshes), 9);
    }

    // The placed copy of a face has neither the flags nor the style of its own.
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void AVoidFormOfAPlacedSymbolIsNotDrawn(bool useSymbolPlacements, bool clipped, bool archive)
    {
        var state = new ParsingState();
        var symbol = BoxBlock([0, 0, 0], [1, 2, 3]);
        foreach (var face in symbol.Faces) face.GInfoFlags = LiveFlags;
        symbol.Faces.Add(new GRepFace
        {
            Vertices = [[0, 0, 3], [1, 0, 3], [1, 1, 3], [0, 1, 3]], Origin = [0, 0, 3], XVector = [0, 0, 1],
            GeometryNode = 1, GInfoFlags = 0x00088004, RenderStyleId = -4000010,
        });
        state.GrepBlocks[SymbolId] = symbol;
        state.GrepBlocks[InstanceId] = new GRepData
        {
            BoundingBox = clipped ? [10, 0, 1, 11, 2, 3] : [10, 0, 0, 11, 2, 3],
            Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0] }],
        };
        var document = Built(state, SymbolId);
        var placed = document.GetElement(InstanceId)!;
        Assert.Equal(clipped, placed.Geometry!.PlacedSymbolClipped);
        using var scratch = new MemoryStream();
        if (archive) new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(placed);

        var set = ElementMeshes.Extract(document, new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements });

        var element = set.Elements.Single(item => item.ElementId == InstanceId);
        Assert.Equal(useSymbolPlacements, element.Placements.Count > 0);
        // The box, or without its bottom the part of it above the cut.
        Assert.Equal(clipped ? 14 : 22, Area(useSymbolPlacements ? set.Symbols[SymbolId] : element.Meshes), 9);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    [Fact]
    public void ABodyOfNothingButAVoidIsDrawnAsNothingAndIsNotMissing()
    {
        var face = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], [0, 0, 1]);
        face.VoidForm = true;

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, new GeometryData { Faces = [face] }))).Elements);

        Assert.Empty(element.Meshes);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
    }

    // ---- multistory stairs ----

    private static Element Level(int id, double? feet) => new()
    {
        Id = id, CategoryId = (int)BuiltInCategory.OST_Levels, Category = "OST_Levels",
        Parameters = feet is double elevation ? [Stored(BuiltInParameter.LEVEL_ELEV, StorageType.Double, elevation)] : [],
    };

    private static Parameter Stored(BuiltInParameter id, StorageType storage, object value) =>
        new() { Id = (int)id, Definition = new Definition { Id = (int)id }, StorageType = storage, Value = value };

    /// <summary>A stair (1) of a run (2) with triangles of its own, one of which cannot be drawn, and a landing (3) that places a symbol
    /// (5), a railing (4) on it, and the levels 10 (base, at 10 ft), 11 (at 22.5 ft), 12 (at 35 ft) and 13 (no elevation).</summary>
    private static RvtDocument MultistoryStair(int? baseLevel, params int[] copyLevels)
    {
        static List<GeoFace> Box() => BoxFaces([0, 0, 10], [1, 1, 11]).Select(face => Face(face.Ring, face.Normal)).ToList();
        var stair = Product(1, new GeometryData
        {
            Faces = [.. Box(), .. Box()],
            ExactMappedInstances = [new() { SymbolId = 2, Transform = Identity }, new() { SymbolId = 3, Transform = Identity }],
        });
        stair.CategoryId = (int)BuiltInCategory.OST_Stairs;
        stair.SerializedStairCore = [new(2, 3708), new(3, 3686)];
        stair.SerializedStairCopyLevelIds = copyLevels;
        if (baseLevel is int level)
            stair.Parameters.Add(Stored(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, StorageType.ElementId, level));
        var run = Product(2, new GeometryData { Faces = [.. Box(), new GeoFace { GeometryNode = 1 }] });
        var landing = Product(3, new GeometryData
        {
            Faces = Box(), ExactMappedInstances = [new() { SymbolId = 5, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 7, 0, 0] }],
        });
        return Document(stair, run, landing, Product(4, new GeometryData { Faces = Box() }),
            new Element { Id = 5, Geometry = new GeometryData { Faces = Box() } },
            Level(10, 10), Level(11, 22.5), Level(12, 35), Level(13, null));
    }

    private static double[] Bottoms(ElementMesh element) =>
        element.Meshes.Select(mesh => mesh.Positions.Where((_, index) => index % 3 == 2).Min()).ToArray();

    [Fact]
    public void ARepeatedStairIsDrawnOnEveryLevelWithoutItsRailing()
    {
        var elements = ElementMeshes.Extract(MultistoryStair(10, 11, 12)).Elements.ToDictionary(element => element.ElementId);

        Assert.Equal([2, 3, 4], elements.Keys.Order());
        Assert.Equal([10, 22.5, 35], Bottoms(elements[2]));
        Assert.Equal(3 * 6, Area(elements[2].Meshes), 9);
        AssertWindingFollowsNormals(elements[2].Meshes);
        Assert.Equal(3, elements[2].UntriangulatedFaces);
        Assert.Equal([new(7, 0, 0), new(7, 0, 12.5), new(7, 0, 25)],
            elements[3].Placements.Select(placement => placement.Transform.Origin));
        Assert.All(elements[3].Placements, placement => Assert.Equal((5, 1.0), (placement.SymbolId, placement.Transform.Determinant)));
        Assert.Equal([10], Bottoms(elements[4]));
    }

    [Theory]
    [InlineData(2, false)] // only the run is mapped (twice); the verified landing is missing
    [InlineData(3, true)]
    [InlineData(4, false)] // a drawable railing owned by the stair is not a component
    [InlineData(5, false)] // the stair also places a symbol that is not drawn separately
    public void ASceneListsAStairAsTheGroupOfItsParts(int secondPart, bool grouped)
    {
        var document = MultistoryStair(10);
        var stair = document.RawData.Elements[0];
        var railing = document.GetElement(4)!;
        railing.CategoryId = (int)BuiltInCategory.OST_StairsRailing;
        railing.SerializedOwningElementId = 1;
        stair.SerializedOwnElementClassId = 3681;
        stair.Geometry!.ExactMappedInstances = [new() { SymbolId = 2, Transform = Identity }, new() { SymbolId = secondPart, Transform = Identity }];

        var output = RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "m" }).Document;
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(output));

        var parents = scene.Elements.ToDictionary(element => element.Id, element => element.ParentId);
        Assert.Null(parents[4]);
        Assert.Equal(grouped ? 1 : null, parents[2]);
        Assert.Equal(grouped ? 1 : null, parents[3]);
        // Neither a group nor a rejected mapping draws the separately drawn parts again.
        Assert.Equal(secondPart != 5, scene.Instances.All(instance => instance.ElementId != 1));
        Assert.Equal(secondPart is 3 or 5, parents.ContainsKey(1));
        Assert.Equal(secondPart == 5, ElementMeshes.Extract(document).Elements.Any(element => element.ElementId == 1));
    }

    [Fact]
    public void AStairWithAnUndrawableSupportIsListedAsTheGroupOfItsDrawableParts()
    {
        var document = MultistoryStair(10);
        var stair = document.RawData.Elements[0];
        var railing = document.GetElement(4)!;
        railing.CategoryId = (int)BuiltInCategory.OST_StairsRailing;
        railing.SerializedOwningElementId = 1;
        stair.SerializedOwnElementClassId = 3681;
        // The support 6 has no geometry: it is neither mapped nor drawable, yet it is a component of the stair.
        stair.SerializedStairCore = [new(2, 3708), new(3, 3686), new(6, 3686)];
        stair.Geometry!.ExactMappedInstances = [new() { SymbolId = 2, Transform = Identity }, new() { SymbolId = 3, Transform = Identity }];

        var output = RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "m" }).Document;
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(output));

        var parents = scene.Elements.ToDictionary(element => element.Id, element => element.ParentId);
        Assert.Null(parents[4]);
        Assert.Equal(1, parents[2]);
        Assert.Equal(1, parents[3]);
        Assert.True(parents.ContainsKey(1));
    }

    [Fact]
    public void NestedStairGroupsKeepTheirParents()
    {
        var document = MultistoryStair(10);
        var meshes = new MeshSet
        {
            Elements =
            [
                new() { ElementId = 1, ComponentIds = [2] },
                new() { ElementId = 2, ComponentIds = [3] },
                new() { ElementId = 3, Meshes = [new TriangleMesh
                {
                    Positions = [0, 0, 0, 1, 0, 0, 0, 1, 0], Indices = [0, 1, 2], Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1],
                }] },
            ],
        };
        var output = RvtSceneReader.Read(document, meshes, new RvtSceneOptions { ModelKey = "m" }).Document;
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(output));
        var parents = scene.Elements.ToDictionary(element => element.Id, element => element.ParentId);

        Assert.Null(parents[1]);
        Assert.Equal(1, parents[2]);
        Assert.Equal(2, parents[3]);
        Assert.Equal(3, Assert.Single(scene.Instances).ElementId);
    }

    [Fact]
    public void StairsThatNameEachOtherHaveNoParent()
    {
        var document = MultistoryStair(10);
        // A caller can supply cyclic groups even though extraction requires verified stair components.
        var meshes = new MeshSet
        {
            Elements =
            [
                new() { ElementId = 1, ComponentIds = [2, 3] },
                new() { ElementId = 2, ComponentIds = [1] },
                new() { ElementId = 3 },
            ],
        };
        var parents = RvtSceneReader.Read(document, meshes, new RvtSceneOptions { ModelKey = "m" }).Document.Elements
            .ToDictionary(element => element.Id, element => element.ParentId);

        Assert.Null(parents[1]);
        Assert.Null(parents[2]);
        Assert.NotNull(parents[3]);
    }

    [Theory]
    [InlineData(10, 13)]   // a level without an elevation
    [InlineData(10, 99)]   // no element
    [InlineData(10, 5)]    // no level
    [InlineData(10, 10)]   // the base level itself
    [InlineData(13, 11)]
    [InlineData(null, 11)]
    public void AStairIsNotRepeatedOnALevelOfUnknownHeight(int? baseLevel, int copyLevel)
    {
        var elements = ElementMeshes.Extract(MultistoryStair(baseLevel, copyLevel)).Elements.ToDictionary(element => element.ElementId);

        Assert.Equal([10], Bottoms(elements[2]));
        Assert.Equal(1, elements[2].UntriangulatedFaces);
        Assert.Single(elements[3].Placements);
    }

    [Theory]
    [InlineData(11, 1e30, false)]   // a finite but unset destination sentinel
    [InlineData(11, 22.5, true)]   // an unavailable destination elevation
    [InlineData(10, 10.0, true)]   // an unavailable base elevation
    [InlineData(1, null, true)]    // an unavailable base-level reference
    public void AStairIsNotRepeatedUsingAnUnavailableRevitValue(int ownerId, double? feet, bool unavailable)
    {
        var document = MultistoryStair(10, 11);
        var parameter = document.GetElement(ownerId)!.LookupParameter(feet == null
            ? BuiltInParameter.STAIRS_BASE_LEVEL_PARAM : BuiltInParameter.LEVEL_ELEV)!;
        if (feet is double elevation) parameter.Value = elevation;
        parameter.HasNoRevitValue = unavailable;
        Assert.False(parameter.HasRevitValue);

        var elements = ElementMeshes.Extract(document).Elements.ToDictionary(element => element.ElementId);

        Assert.Equal([10], Bottoms(elements[2]));
        Assert.Equal(1, elements[2].UntriangulatedFaces);
        Assert.Equal(new MeshVector(7, 0, 0), Assert.Single(elements[3].Placements).Transform.Origin);
    }

    /// <summary>The stair of <see cref="MultistoryStair"/> on the levels 10 and 11, where one wall based on level 11 starts at each
    /// of <paramref name="bottoms"/>. The base offset of the walls is <paramref name="offset"/>, or not read when it is null;
    /// <paramref name="unavailable"/> marks a slot the file has no value for. Level 11 has no stored elevation unless
    /// <paramref name="stored"/> keeps its 22.5 ft.</summary>
    private static RvtDocument WallLevelledStair(double? offset, bool unavailable, bool stored, params double[] bottoms)
    {
        var document = MultistoryStair(10, 11);
        var info = document.RawData;
        if (!stored) info.Elements.Single(element => element.Id == 11).Parameters.Clear();
        for (int i = 0; i < bottoms.Length; i++)
        {
            var wallParameters = new List<Parameter> { new() { Id = -1001107, Value = 11 } };
            if (offset is double value)
                wallParameters.Add(new Parameter { Id = -1001108, StorageType = StorageType.Double, Value = value, HasNoRevitValue = unavailable });
            info.Elements.Add(new Element
            {
                Id = 6 + i, CategoryId = -2000011, Category = "OST_Walls",
                Geometry = new GeometryData { BoundingBox = [0, 0, bottoms[i], 1, 1, bottoms[i] + 10] },
                Parameters = wallParameters,
            });
        }
        ElementBuilder.ApplyComputedHeights(info, null);
        return document;
    }

    // The mesh bottom of a wall can be away from its base offset (an attached base, an edited profile), and two walls can share
    // the cause, so a level known only from its walls places no copy.
    [Theory]
    [InlineData(null, false, 42.0, null)]   // one wall, its offset not read
    [InlineData(19.5, false, 42.0, null)]   // one wall, its offset read
    [InlineData(19.5, false, 42.0, 42.0)]   // two walls that agree
    [InlineData(19.5, false, 50.0, 50.0)]   // two walls attached to one surface agree on a level that is not there
    [InlineData(19.5, false, 42.0, 65.0)]   // two walls that disagree
    [InlineData(0.0, false, 22.5, 22.5)]    // two walls with a stored zero offset
    [InlineData(0.0, true, 42.0, 42.0)]     // a zero the file has no value for
    public void AStairIsNotRepeatedOnALevelKnownOnlyFromItsWalls(double? offset, bool unavailable, double first, double? second)
    {
        var document = WallLevelledStair(offset, unavailable, stored: false, second is double other ? [first, other] : [first]);
        var elements = ElementMeshes.Extract(document).Elements.ToDictionary(element => element.ElementId);

        // The level still reports the median elevation the walls give.
        double elevation = (second ?? first) - (offset ?? 0);
        Assert.Equal(elevation, document.GetElement(11)!.LookupParameter(BuiltInParameter.LEVEL_ELEV)!.Value);
        Assert.Equal([10], Bottoms(elements[2]));
        Assert.Single(elements[3].Placements);
    }

    // A level that a wall of another level names first takes the elevation of that wall's level. The value is kept for the level
    // it reports, but it is not the level's own, so no stair copy is placed on it. Where the level's own record comes after the
    // fallback, its stored elevation is the one that places the copies.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStairIsRepeatedOnALevelNamedFirstByAWallOnlyAtItsOwnElevation(bool ownRecord)
    {
        var document = MultistoryStair(10, 11);
        var info = document.RawData;
        var level = info.Elements.Single(element => element.Id == 11);
        level.Parameters.Clear();
        level.Parameters.Add(new Parameter { Id = -1012107, Value = (int)BuiltInCategory.OST_Levels });
        var wall = new Element { Id = 6, CategoryId = -2000011, Category = "OST_Walls", Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, StorageType.Double, 35.0)] };
        wall.SetReferences([11, 12], editable: true);
        info.Elements.Add(wall);
        ElementBuilder.PostProcess(info);
        // PostProcess clears the stair's reader-derived fields when it has no reader state. They are set again so that only the
        // elevation of the level is under test.
        var stair = document.GetElement(1)!;
        stair.SerializedStairCore = [new(2, 3708), new(3, 3686)];
        stair.SerializedStairCopyLevelIds = [11];
        if (ownRecord)
        {
            var state = new ParsingState();
            var native = state.NativeParams[11] = new TfBlockDeserializer.NativeParams();
            native.Fields["__isLevel"] = 1;
            native.DoubleFields["__levelElevation"] = 22.5;
            ElementBuilder.ApplyNativeParams(info, state);
        }
        var elements = ElementMeshes.Extract(document).Elements.ToDictionary(element => element.ElementId);

        if (ownRecord)
        {
            Assert.Equal(22.5, document.GetElement(11)!.LookupParameter(BuiltInParameter.LEVEL_ELEV)!.Value);
            Assert.Equal([10, 22.5], Bottoms(elements[2]));
            Assert.Equal(2, elements[3].Placements.Count);
        }
        else
        {
            Assert.Equal(35.0, document.GetElement(11)!.LookupParameter(BuiltInParameter.LEVEL_ELEV)!.Value);
            Assert.Equal([10], Bottoms(elements[2]));
            Assert.Single(elements[3].Placements);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StoredLevelElevationsReplaceCrossReferenceGuessesBeforeWallVotes(bool serial)
    {
        const int groupSize = 512;
        const int crossReferenceOnly = 2 * groupSize + 1;
        var state = new ParsingState { ArchiveSceneParameters = serial ? _ => { } : null };
        for (int id = 1; id <= groupSize; id++)
        {
            var native = state.NativeParams[(uint)id] = new TfBlockDeserializer.NativeParams();
            native.Fields["__isLevel"] = 1;
            native.DoubleFields["__levelElevation"] = 22.5;
        }

        // Give parallel ranges repeated chances to clear inferred marks at the same time.
        int trials = serial ? 1 : 20;
        for (int trial = 0; trial < trials; trial++)
        {
            var info = new RevitFileInfo();
            for (int id = 1; id <= crossReferenceOnly; id++)
            {
                info.Elements.Add(new Element
                {
                    Id = id, CategoryId = (int)BuiltInCategory.OST_Levels,
                    Parameters = [new Parameter { Id = -1012107, Value = (int)BuiltInCategory.OST_Levels }],
                });
                var wall = new Element { Id = crossReferenceOnly + id, CategoryId = (int)BuiltInCategory.OST_Walls };
                if (id <= groupSize || id == crossReferenceOnly)
                {
                    wall.Parameters.Add(Stored(BuiltInParameter.LEVEL_ELEV, StorageType.Double, 35.0));
                    wall.SetReferences([id], editable: true);
                }
                else
                {
                    wall.Parameters.Add(Stored(BuiltInParameter.WALL_BASE_CONSTRAINT, StorageType.ElementId, id));
                    wall.Geometry = new GeometryData { BoundingBox = [0, 0, 50, 1, 1, 60] };
                }
                info.Elements.Add(wall);
            }

            ElementBuilder.PostProcess(info, state);

            Assert.Equal(Enumerable.Range(groupSize + 1, groupSize + 1), info.InferredLevelElevationIds.Order());
            for (int id = 1; id <= crossReferenceOnly; id++)
            {
                double expected = id <= groupSize ? 22.5 : id == crossReferenceOnly ? 35.0 : 50.0;
                Assert.Equal(expected, info.Elements[(id - 1) * 2].LookupParameter(BuiltInParameter.LEVEL_ELEV)!.Value);
                Assert.Equal(id > groupSize, info.InferredLevelElevationIds.Contains(id));
            }
        }
    }

    [Fact]
    public void AStairIsRepeatedOnAStoredLevelWhateverItsWallsGive()
    {
        var document = WallLevelledStair(19.5, unavailable: false, stored: true, 50, 50);
        var elements = ElementMeshes.Extract(document).Elements.ToDictionary(element => element.ElementId);

        Assert.Equal([10, 22.5], Bottoms(elements[2]));
        Assert.Equal(2, elements[3].Placements.Count);
    }

    [Fact]
    public void DeferredPlacedFacesSelectTheSameNodesAsResidentFaces()
    {
        const int untakenSymbolId = 3;
        RvtDocument Build(bool onDemand)
        {
            var state = new ParsingState { PlacedFaces = onDemand ? new() : null };
            state.GrepBlocks[SymbolId] = new GRepData { Faces = [QuadAt(0, 0, HiddenFlags), QuadAt(0, 1, LiveFlags)] };
            state.GrepBlocks[untakenSymbolId] = new GRepData { Faces = [QuadAt(100, -3, LiveFlags)] };
            state.GrepBlocks[InstanceId] = new GRepData
            {
                Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity },
                    new GRepInstance { SymbolElemId = untakenSymbolId, Transform = Identity }],
            };
            var document = Built(state, SymbolId, untakenSymbolId);
            state.PlacedFaces?.Detach(state);
            state.ReleaseDecodedGeometry();
            return document;
        }

        var deferred = Build(onDemand: true);
        var geometry = deferred.GetElement(InstanceId)!.Geometry!;
        Assert.NotNull(geometry.FacesOnDemand);

        var options = new RvtSceneOptions { ModelKey = "model" };
        var cold = RvtSceneReader.Read(deferred, options).Document;
        _ = geometry.Faces;
        var warm = RvtSceneReader.Read(deferred, options).Document;
        var resident = RvtSceneReader.Read(Build(onDemand: false), options).Document;

        var quad = Assert.Single(cold.Geometries);
        Assert.Equal(4, quad.Vertices.Count);
        Assert.All(quad.Vertices, vertex => Assert.Equal(0, vertex.Z));
        Assert.Equal(IOScene.SceneJson.Write(resident), IOScene.SceneJson.Write(warm));
        Assert.Equal(IOScene.SceneJson.Write(resident), IOScene.SceneJson.Write(cold));
    }

    // ---- triangulation ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleRingPreservesProfileTriangleOrderAndWinding(bool reverse)
    {
        // Concavity, a repeated vertex and a closing edge of zero length.
        double[][] ring = [[0, 0, 0], [4, 0, 0], [4, 3, 0], [4, 3, 0], [2, 1, 0], [0, 3, 0], [0, 0, 0]];
        if (reverse) Array.Reverse(ring);
        var face = Face(ring, [0, 0, 1]);
        face.InnerVertices = [[[1, 0, 0], [2, 0, 0]]];
        var mesh = new ElementMeshes.MeshBuilder(1);
        mesh.AddVertex([0, 0, 1], 0, 0, 1);

        Assert.True(ElementMeshes.AppendFace(face, mesh));

        // For the +Z normal the in-plane axes are -Y and +X.
        var points = ring.Select(p => (X: -p[1], Y: p[0])).ToArray();
        var loop = Enumerable.Range(0, points.Length).ToArray();
        var expected = new List<int>();
        foreach (var (a, b, c) in Geometry.Meshing.GeTess.TriangulateProfile(points, [loop], [true]))
        {
            var (p, q, r) = (points[a], points[b], points[c]);
            double cross = (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
            expected.Add(1 + a);
            expected.Add(1 + (cross < 0 ? c : b));
            expected.Add(1 + (cross < 0 ? b : c));
        }
        Assert.NotEmpty(expected);
        Assert.Equal(expected, mesh.Indices);
        Assert.Equal(1 + ring.Length, mesh.VertexCount);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, -1)]
    [InlineData(true, 1)]
    [InlineData(true, -1)]
    public void SmallFacesKeepContourOrderAndIndexBase(bool reverse, int normal)
    {
        double[][][] rings =
        [
            [[0, 0, 0], [2, 0, 0], [1, 1, 0]],
            [[0, 0, 0], [2, 0, 0], [2, 1, 0], [0, 1, 0]],
            [[0, 0, 0], [2, 0, 0], [0.25, 0.25, 0], [0, 1, 0]],
            [[0, 0, 0], [2, 0, 0], [2, 0, 0], [0, 1, 0]],
            [[0, 0, 0], [1e-10, 0, 0], [1, 1, 0], [0, 1, 0]],
        ];
        var mesh = new ElementMeshes.MeshBuilder(0);
        var expected = new List<int>();
        int first = 0;
        foreach (var ring in rings)
        {
            if (reverse) Array.Reverse(ring);
            var face = Face(ring, [0, 0, normal]);
            face.InnerVertices = [[[0, 0, 0], [1, 0, 0]]];
            Assert.True(ElementMeshes.AppendFace(face, mesh));

            var points = ring.Select(p => (X: normal * (ring[0][1] - p[1]), Y: p[0] - ring[0][0])).ToArray();
            var loop = Enumerable.Range(0, ring.Length).ToArray();
            foreach (var piece in GeTess.ConvexPieces(points, [loop]))
                for (int i = 1; i + 1 < piece.Length; i++)
                {
                    int a = piece[0], b = piece[i], c = piece[i + 1];
                    var (p, q, r) = (points[a], points[b], points[c]);
                    if ((q.X - p.X) * (r.Y - p.Y) < (q.Y - p.Y) * (r.X - p.X)) (b, c) = (c, b);
                    expected.AddRange([first + a, first + b, first + c]);
                }
            first += ring.Length;
        }
        Assert.Equal(expected, mesh.Indices);
        Assert.Equal(first, mesh.VertexCount);
    }

    [Fact]
    public void SimpleFansRequireAnUnchangedContour()
    {
        const double limit = -GeTess.RendererTolerance;
        Assert.True(GeTess.TrySimpleFan([(0, 0), (Math.BitIncrement(limit), 0), (1, 1), (0, 1)], out _));
        Assert.False(GeTess.TrySimpleFan([(0, 0), (limit, 0), (1, 1), (0, 1)], out _));
        Assert.False(GeTess.TrySimpleFan([(0, 0), (2, 0), (0.25, 0.25), (0, 1)], out _));
        Assert.False(GeTess.TrySimpleFan([(0, 0), (2, 0), (1, 0)], out _));
        Assert.False(GeTess.TrySimpleFan([(0, 0), (2, 0), (double.NaN, 1)], out _));
    }

    [Fact]
    public void SmallCurvedFaceKeepsIndividualNormals()
    {
        var surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2)!;
        var face = Face([[2, 0, 0], [0, 2, 0], [0, 2, 1], [2, 0, 1]], [-1, -1, 0]);
        var builder = new ElementMeshes.MeshBuilder(0);
        Assert.True(ElementMeshes.AppendFace(face, builder, surface));
        Assert.Equal([-1, 0, 0, 0, -1, 0, 0, -1, 0, -1, 0, 0], builder.ToMesh().Normals);
    }

    [Fact]
    public void PlanarFaceWithHole_CoversTheRingAndLeavesTheHoleOpen()
    {
        var face = Face([[0, 0, 5], [4, 0, 5], [4, 4, 5], [0, 4, 5]], [0, 0, 1]);
        face.InnerVertices = [[[1, 1, 5], [1, 3, 5], [3, 3, 5], [3, 1, 5]]];

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.Equal(0, failed);
        var mesh = Assert.Single(meshes);
        Assert.Equal(12, Area(meshes), 9);
        Assert.All(Triangles(mesh), t =>
        {
            double cx = (t.A[0] + t.B[0] + t.C[0]) / 3, cy = (t.A[1] + t.B[1] + t.C[1]) / 3;
            Assert.False(cx > 1 && cx < 3 && cy > 1 && cy < 3, "a triangle lies in the hole");
            Assert.Equal([0, 0, 1], t.Normal);
        });
        AssertWindingFollowsNormals(meshes);
    }

    /// <summary>A hole may run along the outline: whether its points on that edge count as inside is rounding noise, so the face
    /// says which rings are holes. Each edge of the outline, either turn and side of the rings, and every start point.</summary>
    [Theory]
    [InlineData(4, 0, 6, 2)]
    [InlineData(8, 4, 10, 6)]
    [InlineData(4, 8, 6, 10)]
    [InlineData(0, 4, 2, 6)]
    [InlineData(4, 1, 6, 3)]
    public void HoleAlongTheOutline_StaysOpen(double left, double bottom, double right, double top)
    {
        double[][] outline = [[0, 0, 5], [10, 0, 5], [10, 10, 5], [0, 10, 5]];
        double[][] hole = [[left, bottom, 5], [left, top, 5], [right, top, 5], [right, bottom, 5]];
        for (int variant = 0; variant < 128; variant++)
        {
            double[][] outer = [.. outline.Skip(variant & 3), .. outline.Take(variant & 3)];
            double[][] inner = [.. hole.Skip(variant >> 2 & 3), .. hole.Take(variant >> 2 & 3)];
            if ((variant & 16) != 0) Array.Reverse(outer);
            if ((variant & 32) != 0) Array.Reverse(inner);
            var face = Face(outer, [0, 0, (variant & 64) != 0 ? -1 : 1]);
            face.InnerVertices = [[.. inner]];

            var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

            Assert.True(failed == 0 && Math.Abs(Area(meshes) - 96) < 1e-9, $"variant {variant}: {failed} failed, area {Area(meshes)}");
            Assert.All(meshes.SelectMany(Triangles), t =>
            {
                double x = (t.A[0] + t.B[0] + t.C[0]) / 3, y = (t.A[1] + t.B[1] + t.C[1]) / 3;
                Assert.False(x > left && x < right && y > bottom && y < top, $"variant {variant}: a triangle lies in the hole");
            });
            AssertWindingFollowsNormals(meshes);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TiltedNotch_StaysOpenForEveryOutlineStart(bool splitSharedEdge)
    {
        static double[] P(double x, double y) => [7 * x + 3 * y, 11 * x + 4 * y, 13 * x + 5 * y];
        double[][] outline = splitSharedEdge
            ? [P(0, 0), P(5, 0), P(10, 0), P(10, 10), P(0, 10)]
            : [P(0, 0), P(10, 0), P(10, 10), P(0, 10)];
        double[] normal = [3, 4, -5], inNotch = P(5, 1);
        for (int start = 0; start < outline.Length; start++)
        {
            var face = Face([.. outline.Skip(start), .. outline.Take(start)], normal);
            face.InnerVertices = [[P(4, 0), P(4, 2), P(6, 2), P(6, 0)]];

            var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

            Assert.True(failed == 0 && Math.Abs(Area(meshes) - 96 * Math.Sqrt(50)) < 1e-9,
                $"start {start}: {failed} failed, area {Area(meshes)}");
            Assert.DoesNotContain(meshes.SelectMany(Triangles), t => Dot(Cross(t.A, t.B, inNotch), normal) >= 0
                && Dot(Cross(t.B, t.C, inNotch), normal) >= 0 && Dot(Cross(t.C, t.A, inNotch), normal) >= 0);
            AssertWindingFollowsNormals(meshes);
        }
    }

    [Fact]
    public void ThinRingCrossingTheOutline_DoesNotExportOutsideTheFace()
    {
        var face = Face([[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0]], [0, 0, 1]);
        face.InnerVertices = [[[9, 4, 0], [9, 4.00001, 0], [11, 4.00001, 0], [11, 4, 0]]];

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.All(meshes, mesh => Assert.All(mesh.Indices, index => Assert.InRange(mesh.Positions[3 * index], 0, 10)));
        Assert.Equal(100, Area(meshes), 9);
        Assert.Equal(1, failed);
    }

    [Theory]
    [InlineData(100000, 0)]
    [InlineData(10000, 0)]
    [InlineData(100000, -0.000001)]
    public void WideTiltedNotch_DistinguishesBoundaryContactFromCrossing(double width, double bottom)
    {
        static double[] P(double x, double y) => [7 * x + 3 * y, 11 * x + 4 * y, 13 * x + 5 * y];
        var face = Face([P(0, 10), P(0, 0), P(width, 0), P(width, 10)], [3, 4, -5]);
        face.InnerVertices = [[P(.49 * width, bottom), P(.49 * width, 2), P(.51 * width, 2), P(.51 * width, bottom)]];

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        double expected = (bottom == 0 ? 9.96 : 10) * width;
        double area = Area(meshes) / Math.Sqrt(50);
        Assert.True(failed == (bottom == 0 ? 0 : 1) && Math.Abs(area - expected) < 1e-4,
            $"{failed} failed, area {area}, expected {expected}");
        AssertWindingFollowsNormals(meshes);
    }

    [Theory]
    [InlineData(1e9, 10, -3e-7, 2, 1, 1e10)]
    [InlineData(1e9, 10, 0, 2, 0, 9.6e9)]
    [InlineData(1e3, 10, -3e-7, 2, 1, 1e4)]
    [InlineData(1e9, 1e-5, 3e-7, 9.7e-6, 0, 8120)]
    public void WideFace_PreservesPerpendicularTrimSeparation(double width, double height, double bottom,
        double top, int expectedFailures, double expectedArea)
    {
        var face = Face([[0, 0, 0], [width, 0, 0], [width, height, 0], [0, height, 0]], [0, 0, 1]);
        double left = .4 * width, right = .6 * width;
        face.InnerVertices = [[[left, bottom, 0], [left, top, 0], [right, top, 0], [right, bottom, 0]]];

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.Equal(expectedFailures, failed);
        Assert.InRange(Area(meshes), expectedArea - 1e-4, expectedArea + 1e-4);
        Assert.All(meshes.SelectMany(Triangles), t =>
        {
            foreach (var p in new[] { t.A, t.B, t.C }) Assert.InRange(p[1], 0, height);
        });
    }

    [Fact]
    public void InteriorTrimVertices_DoNotHideAnEdgeCrossingAConcavity()
    {
        var face = Face([[0, 0, 0], [10, 0, 0], [10, 10, 0], [3, 10, 0], [3, 4, 0],
            [2, 4, 0], [2, 10, 0], [0, 10, 0]], [0, 0, 1]);
        // All four corners and edge midpoints lie inside, but both horizontal edges cross the notch.
        face.InnerVertices = [[[1, 5, 0], [1, 6, 0], [8, 6, 0], [8, 5, 0]]];

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.Equal(1, failed);
        Assert.Equal(94, Area(meshes), 9);
    }

    [Fact]
    public void RingAgainstItsNormal_IsWoundAroundTheNormal()
    {
        // A mirrored placement keeps the order of the corners and maps the normal: the ring runs clockwise around it.
        var face = Face([[0, 0, 0], [0, 1, 0], [1, 1, 0], [1, 0, 0]], [0, 0, 1]);

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.Equal(0, failed);
        Assert.Equal(1, Area(meshes), 12);
        AssertWindingFollowsNormals(meshes);
        Assert.All(meshes[0].Normals.Chunk(3), normal => Assert.Equal([0, 0, 1], normal));
    }

    [Theory]
    [InlineData(true, false, false, 64)]
    [InlineData(true, true, false, 64)]
    [InlineData(false, false, false, 68)]
    [InlineData(true, false, true, 62)]
    public void StripAcrossNotchedFace_PreservesBothRegions(bool through, bool stripFirst, bool interiorHoles, double expected)
    {
        var face = Face([[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0]], [0, 0, 1]);
        static List<double[]> Rect(double left, double bottom, double right, double top) =>
            [[left, bottom, 0], [left, top, 0], [right, top, 0], [right, bottom, 0]];
        var notch = Rect(6, 4, 10, 8);
        var strip = Rect(2, through ? 0 : 1, 4, through ? 10 : 9);
        face.InnerVertices = stripFirst ? [strip, notch] : [notch, strip];
        if (interiorHoles)
            face.InnerVertices.InsertRange(0, [Rect(.5, 2, 1.5, 3), Rect(7, 1, 8, 2)]);

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        double area = Area(meshes);
        Assert.True(failed == 0 && Math.Abs(area - expected) < 1e-9, $"{failed} failed, area {area}, expected {expected}");
        if (through)
            Assert.All(meshes.SelectMany(Triangles), t =>
                Assert.True(Math.Max(t.A[0], Math.Max(t.B[0], t.C[0])) <= 2 || Math.Min(t.A[0], Math.Min(t.B[0], t.C[0])) >= 4));
        AssertWindingFollowsNormals(meshes);
    }

    [Fact]
    public void FaceWithoutAPolygon_IsCountedAsUntriangulated()
    {
        var (meshes, failed) = ElementMeshes.Triangulate([new GeoFace { Normal = [0, 0, 1] }], _ => 0);

        Assert.Empty(meshes);
        Assert.Equal(1, failed);
    }

    [Fact]
    public void FilledHole_IsCountedAsUntriangulated()
    {
        // A hole that crosses the outline cannot be cut out of it.
        var face = Face([[0, 0, 0], [4, 0, 0], [4, 4, 0], [0, 4, 0]], [0, 0, 1]);
        face.InnerVertices = [[[3, 1, 0], [3, 3, 0], [6, 3, 0], [6, 1, 0]]];

        var (_, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.Equal(1, failed);
    }

    [Fact]
    public void LargeCoordinates_KeepTheirPrecision()
    {
        const double far = 1e6;
        var face = Face([[far, far, 0], [far + 0.001, far, 0], [far + 0.001, far + 0.001, 0], [far, far + 0.001, 0]], [0, 0, 1]);

        var (meshes, failed) = ElementMeshes.Triangulate([face], _ => 0);

        Assert.Equal(0, failed);
        Assert.Equal(1e-6, Area(meshes), 10);
        Assert.Equal(far + 0.001, meshes[0].Positions.Where((_, index) => index % 3 == 0).Max());
    }

    [Fact]
    public void UntakenNodes_AreDroppedOnlyBesideTakenNodes()
    {
        var taken = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1], node: 1);
        var untaken = Face([[0, 0, 1], [2, 0, 1], [2, 2, 1]], [0, 0, 1], node: -2);
        var unnumbered = Face([[0, 0, 2], [3, 0, 2], [3, 3, 2]], [0, 0, 1], node: 0);

        Assert.Equal(0.5 + 4.5, Area(ElementMeshes.Triangulate([taken, untaken, unnumbered], _ => 0).Meshes), 12);
        // Without a taken node the untaken one is all the element has.
        Assert.Equal(2, Area(ElementMeshes.Triangulate([untaken], _ => 0).Meshes), 12);
        // Beside a ghost node (exported, with no polygon here) the IFC export keeps the untaken nodes too.
        Assert.Equal(0.5 + 2 + 4.5, Area(ElementMeshes.Triangulate([taken, untaken, unnumbered], _ => 0, hasGhostNodes: true).Meshes), 12);
    }

    [Fact]
    public void ElementWithGhostNodes_KeepsItsUntakenNodesAndIsPartial()
    {
        var geometry = new GeometryData
        {
            Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1], node: 1), Face([[0, 0, 5], [2, 0, 5], [2, 2, 5]], [0, 0, 1], node: -2)],
            GhostNodes = [(3, 0, 0)],
        };

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry))).Elements);

        Assert.Equal(0.5 + 2, Area(element.Meshes), 12);
        Assert.Equal(MeshCoverage.Partial, element.Coverage);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(4, true)]
    public void OnlyDrawnMissingPatchesCountTowardAGhostNode(int drawnPatches, bool ghost)
    {
        static GRepFace Patch(int x, int z, int node, uint handle, bool hidden = false) => new()
        {
            Vertices = [[x, 0, z], [x + 1, 0, z], [x, 1, z]], XVector = [0, 0, 1],
            GeometryNode = node, SourceFace = handle, GInfoFlags = hidden ? 0x000882E4u : 0x00088204u,
        };
        var primary = Enumerable.Range(0, 4).Select(i => Patch(i, 0, 2, (uint)i + 10)).ToArray();
        var duplicates = Enumerable.Range(0, 4).Select(i => Patch(i, 0, 1, (uint)i + 1, i >= drawnPatches));
        var geometry = ElementBuilder.BuildGeometryData(new GRepData
        {
            BoundingBox = [0, 0, 0, 4, 1, 100],
            Faces = [.. primary.Take(ghost ? 4 : 1), .. duplicates, .. primary.Skip(ghost ? 4 : 1),
                Patch(0, 4, 2, 14), Patch(0, 100, -3, 15)],
        })!;
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry))).Elements);

        Assert.Equal(ghost ? MeshCoverage.Partial : MeshCoverage.Complete, element.Coverage);
        Assert.Equal(ghost ? 100 : 4, element.Meshes.SelectMany(mesh => mesh.Positions.Where((_, i) => i % 3 == 2)).Max());
        Assert.Equal(ghost ? 3 : 2.5, Area(element.Meshes), 12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SymbolPlacedInAnElementWithGhostNodes_IsNotShared(bool archive)
    {
        // The symbol alone drops its untaken node; the element, which has a ghost node, keeps it.
        List<GeoFace> faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1], node: 1), Face([[0, 0, 5], [2, 0, 5], [2, 2, 5]], [0, 0, 1], node: -2)];
        var geometry = new GeometryData
        {
            Faces = faces,
            ExactMappedInstances = [new GeoInstance { SymbolId = 5, Transform = Identity }],
            GhostNodes = [(3, 0, 0)],
        };
        var symbol = new Element { Id = 5, Geometry = new GeometryData { Faces = faces } };
        var occurrence = Product(1, geometry);
        using var scratch = new MemoryStream();
        if (archive)
        {
            var faceStore = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
            faceStore.Archive(occurrence);
            faceStore.Archive(symbol);
        }

        var element = Assert.Single(ElementMeshes.Extract(Document(occurrence, symbol)).Elements);

        Assert.Empty(element.Placements);
        Assert.Equal(0.5 + 2, Area(element.Meshes), 12);
        Assert.Equal(MeshCoverage.Partial, element.Coverage);
    }

    [Fact]
    public void SceneScratchPreservesExactFamilySurface()
    {
        using var scratch = new MemoryStream();
        var surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2)!;
        var face = Face([[2, 0, 0], [0, 2, 0], [0, 2, 1]], [1, 1, 0]);
        face.Surface = surface;
        var geometry = new GeometryData { Faces = [face] };

        new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(new Element { Geometry = geometry });

        var restored = Assert.Single(geometry.ReadFaces);
        Assert.NotSame(face, restored);
        Assert.Same(surface, restored.Surface);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0u, true)]
    [InlineData(ProductRules.FaceFillFlag, false)]
    public void ArchivedFaceFacts_DoNotReadFaces(uint? flags, bool onlyUnfilled)
    {
        var geometry = new GeometryData
        {
            Faces =
            [
                new GeoFace { GeometryNode = 1, GInfoFlags = 0, OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]] },
                new GeoFace { GeometryNode = -2, GInfoFlags = flags },
            ],
        };
        var element = Product(1, geometry);
        geometry.ArchiveFaces(faces => new UnreadableFaces(faces.Count));

        Assert.Equal(1, geometry.BoundaryFaceCount);
        Assert.True(geometry.HasTakenFaceNode);
        Assert.True(geometry.HasUntakenFaceNode);
        Assert.Equal(onlyUnfilled, ProductRules.HasOnlyUnfilledFaces(element));

        geometry.Faces = [new GeoFace { GeometryNode = -2, GInfoFlags = ProductRules.FaceFillFlag }];
        Assert.Equal(0, geometry.BoundaryFaceCount);
        Assert.False(geometry.HasTakenFaceNode);
        Assert.True(geometry.HasUntakenFaceNode);
        Assert.False(ProductRules.HasOnlyUnfilledFaces(element));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(0, true, false)]
    [InlineData(0, false, true)]
    [InlineData(0, true, true)]
    [InlineData(2, false, true)]
    public void ADrawnCopyDoesNotLoseTheTakenNode(int copyNode, bool archive, bool smooth)
    {
        using var scratch = new MemoryStream();
        var faces = new List<GRepFace>
        {
            new() { Vertices = [[2, 0, 0], [0, 2, 0], [0, 2, 1], [2, 0, 1]], XVector = [1, 1, 0],
                GeometryNode = 1, GInfoFlags = 0x000882E4u },
        };
        faces.Add(faces[0] with
        {
            GeometryNode = copyNode, GInfoFlags = 0x00088204u,
            Surface = smooth ? ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2) : null,
        });

        byte[] Glb(bool extraFace)
        {
            var body = ElementBuilder.BuildGeometryData(new GRepData
            {
                Faces = extraFace ? [.. faces, new GRepFace { Vertices = [[0, 0, 100], [1, 0, 100], [1, 1, 100], [0, 1, 100]],
                    XVector = [0, 0, 1], GeometryNode = -3, GInfoFlags = 0x00088204u }] : faces,
            })!;
            var element = Product(1, body);
            if (archive) new GeometryFaceStore(new PartitionChunks.Backing(scratch)).Archive(element);
            var info = new RevitFileInfo { Elements = [element] };
            if (smooth) info.Family = new RvtIO.Families.FamilyData
            {
                Elements = [new RvtIO.Families.FamilyElementFacts(1, "Extrusion", true, true, false, true, false)],
            };
            var document = RvtDocument.FromInfo(info);
            var meshes = ElementMeshes.Extract(document, new ElementMeshOptions { SmoothFamilySurfaces = smooth });
            var mesh = Assert.Single(Assert.Single(meshes.Elements).Meshes);
            if (!extraFace)
            {
                if (smooth) Assert.True(mesh.Indices.Length > 6);
                else Assert.Equal(6, mesh.Indices.Length);
            }
            return GlbExporter.ExportToBytes(document, meshes);
        }

        Assert.Equal(Glb(extraFace: false), Glb(extraFace: true));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AnUnfilledCopyDrawsOnlyOnceThereIsAnActiveBoundary(bool visibleFirst, bool hasSuccessor)
    {
        static GRepFace Quad(int x, uint flags) => new()
        {
            Vertices = [[x, 0, 0], [x + 1, 0, 0], [x + 1, 1, 0], [x, 1, 0]],
            XVector = [0, 0, 1], GeometryNode = 1, GInfoFlags = flags,
        };
        var retired = Quad(0, 0x00008004u);
        var visible = Quad(0, 0x00088004u);
        var hidden = Quad(0, 0x000882E4u);
        var other = Quad(2, 0x00088204u);

        byte[] Glb(List<GRepFace> faces)
        {
            var body = ElementBuilder.BuildGeometryData(new GRepData { Faces = faces })!;
            var document = Document(Product(1, body));
            return GlbExporter.ExportToBytes(document);
        }

        var actual = Glb(!hasSuccessor ? [retired, visible, other]
            : visibleFirst ? [retired, visible, hidden, other] : [retired, hidden, visible, other]);
        Assert.Equal(Glb(hasSuccessor ? [visible, other] : [other]), actual);
    }

    private sealed class UnreadableFaces(int count) : IReadOnlyList<GeoFace>
    {
        public int Count => count;
        public GeoFace this[int index] => throw new InvalidOperationException("The test archive must not be decoded.");
        public IEnumerator<GeoFace> GetEnumerator() => throw new InvalidOperationException("The test archive must not be decoded.");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // ---- materials ----

    [Fact]
    public void ExtractKeepsMaterialsAndIndicesSeparateAcrossEmptyAndFailedElements()
    {
        static GeoFace At(double z, int material)
        {
            var face = Face([[0, 0, z], [1, 0, z], [0, 1, z]], [0, 0, 1]);
            face.RenderStyleId = material;
            return face;
        }
        var document = Document(
            Product(10, new() { Faces = [At(0, 901), At(1, 902), At(2, 901)] }),
            Product(11, new() { Faces = [] }),
            Product(12, new() { Faces = [new GeoFace()] }),
            Product(13, new() { Faces = [At(3, 902)] }),
            new Element { Id = 901, CategoryId = -2000700 },
            new Element { Id = 902, CategoryId = -2000700 });

        var elements = ElementMeshes.Extract(document).Elements.ToDictionary(e => e.ElementId);

        Assert.Equal([901, 902], elements[10].Meshes.Select(m => m.MaterialId));
        Assert.Equal([0, 1, 2, 3, 4, 5], elements[10].Meshes[0].Indices);
        Assert.Equal(2, elements[10].Meshes[0].Positions[^1]);
        Assert.Empty(elements[11].Meshes);
        Assert.Empty(elements[12].Meshes);
        Assert.Equal(1, elements[12].UntriangulatedFaces);
        var last = Assert.Single(elements[13].Meshes);
        Assert.Equal(902, last.MaterialId);
        Assert.Equal([0, 1, 2], last.Indices);
        Assert.Equal([0, 0, 3, 1, 0, 3, 0, 1, 3], last.Positions);
    }

    [Fact]
    public void FaceMaterial_FollowsOwnThenNestedThenGraphicsStyle_OneMeshPerMaterial()
    {
        static GeoFace At(double z) => Face([[0, 0, z], [1, 0, z], [1, 1, z], [0, 1, z]], [0, 0, 1]);
        var own = At(0); own.RenderStyleId = 901; own.NestedRenderStyleId = 902;
        var nested = At(1); nested.NestedRenderStyleId = 902;
        var notAMaterial = At(2); notAMaterial.RenderStyleId = 800; notAMaterial.NestedRenderStyleId = 902;
        var styled = At(3); styled.GeometryStyle = 50;
        var styledWithoutMaterial = At(4); styledWithoutMaterial.GeometryStyle = 51;
        var none = At(5);
        var styledInvalid = At(6); styledInvalid.RenderStyleId = 800;
        var info = new RevitFileInfo
        {
            Elements =
            [
                Product(10, new GeometryData { Faces = [own, nested, notAMaterial, styled, styledWithoutMaterial, none, styledInvalid] }),
                new Element { Id = 901, CategoryId = -2000700 },
                new Element { Id = 902, CategoryId = -2000700 },
                new Element { Id = 903, CategoryId = -2000700 },
                new Element { Id = 800, CategoryId = -2000151 },
            ],
            GraphicsStyles = new Dictionary<int, (int Material, int Category)> { [50] = (903, -2000151), [51] = (-1, -2000151) },
        };

        var element = Assert.Single(ElementMeshes.Extract(RvtDocument.FromInfo(info)).Elements);

        Assert.Equal([901, 902, 903, 0], element.Meshes.Select(mesh => mesh.MaterialId));
        Assert.Equal([1.0, 2.0, 1.0, 3.0], element.Meshes.Select(mesh => Area([mesh])).Select(area => Math.Round(area, 9)));
    }

    // ---- placements ----

    [Fact]
    public void InstanceThatIsItsSymbolPlaced_IsAPlacement()
    {
        double[] rotated = [0, -1, 0, 1, 0, 0, 0, 0, 1, 10, 20, 30];
        var document = PlacedSymbol(rotated, [8, 20, 30, 10, 21, 33]);

        var set = ElementMeshes.Extract(document);

        var element = Assert.Single(set.Elements);
        Assert.Equal(InstanceId, element.ElementId);
        Assert.Empty(element.Meshes);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
        var placement = Assert.Single(element.Placements);
        Assert.Equal(SymbolId, placement.SymbolId);
        Assert.Equal(new MeshTransform(new(10, 20, 30), new(0, 1, 0), new(-1, 0, 0), new(0, 0, 1)), placement.Transform);
        // The symbol mesh is in the frame of the family, wound around its own normals.
        var symbol = set.Symbols[SymbolId];
        Assert.Equal(2 * (1 * 2 + 2 * 3 + 1 * 3), Area(symbol), 9);
        Assert.All(symbol.SelectMany(mesh => mesh.Positions), value => Assert.InRange(value, 0, 3));
        AssertWindingFollowsNormals(symbol);
        // Placed, it is the instance's own geometry.
        var own = ElementMeshes.Triangulate(document.GetElement(InstanceId)!.Geometry!.Faces, _ => 0).Meshes;
        Assert.Equal(Area(own), Area(symbol), 9);
    }

    [Fact]
    public void ClippedInstance_KeepsItsOwnShape()
    {
        // The tight box of the occurrence is lower than the symbol: the reader cuts the placed symbol to it.
        var document = PlacedSymbol(Identity, [0, 0, 0, 1, 2, 1.5]);
        Assert.True(document.GetElement(InstanceId)!.Geometry!.PlacedSymbolClipped);
        Assert.NotNull(document.GetElement(InstanceId)!.Geometry!.ExactMappedInstances);   // the IFC mapping flag alone would allow it

        var set = ElementMeshes.Extract(document);

        var element = Assert.Single(set.Elements);
        Assert.Empty(element.Placements);
        Assert.Empty(set.Symbols);
        Assert.Equal(1.5, element.Meshes.SelectMany(mesh => mesh.Positions).Where((_, index) => index % 3 == 2).Max());
        // The bottom and the four sides cut at the box; the cut leaves no top.
        Assert.Equal(1 * 2 + 2 * (1 * 1.5) + 2 * (2 * 1.5), Area(element.Meshes), 9);
    }

    [Fact]
    public void InstanceWithFacesOfItsOwn_KeepsItsOwnShape()
    {
        var own = new GRepData
        {
            Faces = [new GRepFace { Vertices = [[5, 5, 0], [6, 5, 0], [6, 6, 0]], Origin = [5, 5, 0], XVector = [0, 0, 1], GeometryNode = 1 }],
        };
        var document = PlacedSymbol(Identity, null, own);

        var element = Assert.Single(ElementMeshes.Extract(document).Elements);

        Assert.Empty(element.Placements);
        Assert.Equal(22 + 0.5, Area(element.Meshes), 9);
    }

    [Fact]
    public void ScaledInstance_KeepsItsOwnShape()
    {
        double[] scaled = [2, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0];
        var document = PlacedSymbol(scaled, null);

        var set = ElementMeshes.Extract(document);

        var element = Assert.Single(set.Elements);
        Assert.Empty(element.Placements);
        Assert.Empty(set.Symbols);
        Assert.Equal(4 * 22, Area(element.Meshes), 9);
    }

    [Fact]
    public void BoxSubstitute_IsReportedAndNeverPlaced()
    {
        // The reader replaces a large component at a rescaled placement by its box and says so.
        var state = new ParsingState();
        state.GrepBlocks[1] = new GRepData { Instances = [new GRepInstance { SymbolElemId = 2, Transform = [0.5, 0, 0, 0, 0.5, 0, 0, 0, 0.5, 0, 0, 0] }] };
        state.GrepBlocks[2] = BoxBlock([0, 0, 0], [4, 2, 2]);
        var placedBox = new StrongBox<bool>();
        Assert.NotNull(ElementBuilder.BuildPlacedSymbolGeometry(1, Identity, state, [], scaledComponentFaceBudget: 5, placedBox: placedBox));
        Assert.True(placedBox.Value);

        var geometry = new GeometryData
        {
            Faces = BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal)).ToList(),
            ExactMappedInstances = [new GeoInstance { SymbolId = 5, Transform = Identity }],
            PlacedSymbolBox = true,
        };
        var symbol = new Element { Id = 5, Geometry = new GeometryData { Faces = BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal)).ToList() } };

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry), symbol)).Elements);

        Assert.Equal(MeshCoverage.BoxSubstitute, element.Coverage);
        Assert.Empty(element.Placements);
        Assert.Equal(6, Area(element.Meshes), 9);
    }

    [Fact]
    public void MirroredPlacement_CarriesTheMirrorAndKeepsTheSymbolWinding()
    {
        double[] mirrored = [-1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 0, 0];
        var document = PlacedSymbol(mirrored, [4, 0, 0, 5, 2, 3]);

        var set = ElementMeshes.Extract(document);

        var placement = Assert.Single(Assert.Single(set.Elements).Placements);
        Assert.Equal(-1, placement.Transform.Determinant, 12);
        // The shared triangles are those of the family, wound around the family's outward normals; the mirror is left to the
        // consumer, who reverses the winding for a negative determinant.
        var symbol = set.Symbols[SymbolId];
        AssertWindingFollowsNormals(symbol);
        Assert.All(symbol.SelectMany(Triangles), t =>
        {
            double[] centre = [0.5, 1, 1.5];
            double[] centroid = [(t.A[0] + t.B[0] + t.C[0]) / 3, (t.A[1] + t.B[1] + t.C[1]) / 3, (t.A[2] + t.B[2] + t.C[2]) / 3];
            Assert.True(Dot(t.Normal, [centroid[0] - centre[0], centroid[1] - centre[1], centroid[2] - centre[2]]) > 0);
        });
    }

    [Fact]
    public void MirroredInstanceWithItsOwnTriangles_IsWoundAroundTheMirroredNormals()
    {
        // The reader places the faces of a mirrored instance without changing the order of the corners, so its rings run
        // against the mapped normals; the own triangles follow the normals, which point out of the mirrored box.
        double[] mirrored = [-1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 0, 0];
        var document = PlacedSymbol(mirrored, [4, 0, 0, 5, 2, 2]);   // clipped: the instance keeps its own shape

        var element = Assert.Single(ElementMeshes.Extract(document).Elements);

        Assert.Empty(element.Placements);
        AssertWindingFollowsNormals(element.Meshes);
        double[] centre = [4.5, 1, 1];
        Assert.All(element.Meshes.SelectMany(Triangles), t =>
        {
            double[] centroid = [(t.A[0] + t.B[0] + t.C[0]) / 3, (t.A[1] + t.B[1] + t.C[1]) / 3, (t.A[2] + t.B[2] + t.C[2]) / 3];
            Assert.True(Dot(t.Normal, [centroid[0] - centre[0], centroid[1] - centre[1], centroid[2] - centre[2]]) > 0);
        });
    }

    [Fact]
    public void SymbolPlacementsOff_GivesEveryElementItsOwnTriangles()
    {
        var document = PlacedSymbol(Identity, null);

        var set = ElementMeshes.Extract(document, new ElementMeshOptions { UseSymbolPlacements = false });

        var element = Assert.Single(set.Elements);
        Assert.Empty(element.Placements);
        Assert.Empty(set.Symbols);
        Assert.Equal(22, Area(element.Meshes), 9);
    }

    [Fact]
    public void SymbolWhoseOwnNestedSymbolWasClipped_IsNotShared()
    {
        var geometry = new GeometryData
        {
            Faces = BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal)).ToList(),
            ExactMappedInstances = [new GeoInstance { SymbolId = 5, Transform = Identity }],
        };
        var symbol = new Element
        {
            Id = 5,
            Geometry = new GeometryData
            {
                Faces = BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal)).ToList(),
                PlacedSymbolClipped = true,
            },
        };

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry), symbol)).Elements);

        Assert.Empty(element.Placements);
        Assert.Equal(6, Area(element.Meshes), 9);
    }

    [Fact]
    public void SymbolOfUntakenNodesBesideTakenOnes_IsNotShared()
    {
        // Alone, the symbol keeps its untaken nodes; in the element beside taken ones they are dropped.
        var hidden = BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal, node: -1)).ToList();
        var geometry = new GeometryData
        {
            Faces = [.. hidden, Face([[5, 5, 5], [6, 5, 5], [6, 6, 5]], [0, 0, 1], node: 2)],
            ExactMappedInstances = [new GeoInstance { SymbolId = 5, Transform = Identity }, new GeoInstance { SymbolId = 6, Transform = Identity }],
        };
        var symbolA = new Element { Id = 5, Geometry = new GeometryData { Faces = hidden } };
        var symbolB = new Element { Id = 6, Geometry = new GeometryData { Faces = [Face([[5, 5, 5], [6, 5, 5], [6, 6, 5]], [0, 0, 1], node: 1)] } };

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry), symbolA, symbolB)).Elements);

        Assert.Empty(element.Placements);
        Assert.Equal(0.5, Area(element.Meshes), 12);
    }

    // ---- coverage and selection ----

    [Fact]
    public void UnresolvedSymbol_IsPartial()
    {
        var geometry = new GeometryData { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])], UnresolvedSymbol = true };

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry))).Elements);

        Assert.Equal(MeshCoverage.Partial, element.Coverage);
        Assert.Equal(0, element.UntriangulatedFaces);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SymbolNestedInThePlacedSymbolWithoutGeometry_IsPartial(bool useSymbolPlacements)
    {
        // The placed symbol draws its triangle; the symbol it places in turn has no geometry block.
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData { Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }] };
        state.GrepBlocks[SymbolId] = TriangleBlock(0, 999);

        var element = Assert.Single(ElementMeshes.Extract(Built(state, SymbolId),
            new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements }).Elements);

        Assert.Equal(MeshCoverage.Partial, element.Coverage);
        Assert.Equal(useSymbolPlacements ? 1 : 0, element.Placements.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SymbolTwoLevelsDownWithoutGeometry_IsPartial(bool useSymbolPlacements)
    {
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData { Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }] };
        state.GrepBlocks[SymbolId] = TriangleBlock(0, 3);
        state.GrepBlocks[3] = TriangleBlock(2, 999);

        var element = Assert.Single(ElementMeshes.Extract(Built(state, 3, SymbolId),
            new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements }).Elements);

        Assert.Equal(MeshCoverage.Partial, element.Coverage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NestedSymbolsThatAllHaveGeometry_AreComplete(bool useSymbolPlacements)
    {
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData { Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }] };
        state.GrepBlocks[SymbolId] = TriangleBlock(0, 3);
        state.GrepBlocks[3] = TriangleBlock(2);

        var set = ElementMeshes.Extract(Built(state, 3, SymbolId), new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements });

        var element = Assert.Single(set.Elements);
        Assert.Equal(MeshCoverage.Complete, element.Coverage);
        Assert.Equal(1, Area(useSymbolPlacements ? set.Symbols[SymbolId] : element.Meshes), 12);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TransformOnlyInstanceOfASymbolWithANestedSymbolWithoutGeometry_IsPartial(bool useSymbolPlacements)
    {
        // A family instance record with a placement and no geometry block of its own: its geometry is its symbol placed.
        var state = new ParsingState();
        state.GrepBlocks[SymbolId] = TriangleBlock(0, 999);
        state.Records[InstanceId] = new ElementRecord { ElemId = InstanceId };
        state.FamilyInstanceTransforms[InstanceId] = new FamilyInstanceData { SymbolId = SymbolId, Trf = Identity };
        var info = new RevitFileInfo();
        ElementBuilder.BuildBlockOnlyElement(SymbolId, state, info);
        ElementBuilder.BuildDiscoveredElement(InstanceId, state, info);
        MakeProduct(info.Elements.Single(candidate => candidate.Id == InstanceId));

        var element = Assert.Single(ElementMeshes.Extract(RvtDocument.FromInfo(info),
            new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements }).Elements);

        Assert.Equal(MeshCoverage.Partial, element.Coverage);
        Assert.Equal(useSymbolPlacements ? 1 : 0, element.Placements.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FaceLeftOutOfItsTrimTriangulation_IsPartial(bool useSymbolPlacements)
    {
        // The reader counts on the block a face whose trim triangulation ran out of its work budget: it has no polygon.
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData { Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }] };
        var symbol = TriangleBlock(0);
        symbol.UntriangulatedFaces = 1;
        state.GrepBlocks[SymbolId] = symbol;

        var set = ElementMeshes.Extract(Built(state, SymbolId), new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements });

        var element = Assert.Single(set.Elements);
        Assert.Equal(MeshCoverage.Partial, element.Coverage);
        Assert.Equal(1, element.UntriangulatedFaces);
        Assert.Equal(useSymbolPlacements ? 1 : 0, element.Placements.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InstanceFaceLeftOutOfItsTrimTriangulation_IsPartial(bool useSymbolPlacements)
    {
        // The instance places a symbol, but an own face of the instance itself was left out of trim triangulation.
        var state = new ParsingState();
        state.GrepBlocks[InstanceId] = new GRepData
        {
            Instances = [new GRepInstance { SymbolElemId = SymbolId, Transform = Identity }],
            UntriangulatedFaces = 1,
        };
        state.GrepBlocks[SymbolId] = TriangleBlock(0);

        var set = ElementMeshes.Extract(Built(state, SymbolId), new ElementMeshOptions { UseSymbolPlacements = useSymbolPlacements });

        var element = Assert.Single(set.Elements);
        Assert.Equal(MeshCoverage.Partial, element.Coverage);
        Assert.Equal(1, element.UntriangulatedFaces);
        Assert.Equal(useSymbolPlacements ? 1 : 0, element.Placements.Count);
    }

    [Fact]
    public void UntriangulatedFace_IsPartial()
    {
        var geometry = new GeometryData { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1]), new GeoFace()] };

        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, geometry))).Elements);

        Assert.Equal(MeshCoverage.Partial, element.Coverage);
        Assert.Equal(1, element.UntriangulatedFaces);
    }

    [Fact]
    public void GeometryRecordWithoutFaces_IsNoGeometry()
    {
        var element = Assert.Single(ElementMeshes.Extract(Document(Product(1, new GeometryData { BoundingBox = [0, 0, 0, 1, 1, 1] }))).Elements);

        Assert.Equal(MeshCoverage.NoGeometry, element.Coverage);
        Assert.Empty(element.Meshes);
    }

    [Fact]
    public void UndecodedDocument_ListsItsElementsAsUndecoded()
    {
        var info = new RevitFileInfo
        {
            WideLayoutNotRewritten = true,
            Elements = [Product(1, null), Product(2, null)],
        };
        info.Elements[0].BoundingBox = [0, 0, 0, 1, 1, 1];

        var set = ElementMeshes.Extract(RvtDocument.FromInfo(info));

        Assert.True(set.GeometryUndecoded);
        var element = Assert.Single(set.Elements);   // the other one has no box either
        Assert.Equal(1, element.ElementId);
        Assert.Equal(MeshCoverage.Undecoded, element.Coverage);
        Assert.Empty(element.Meshes);
    }

    [Fact]
    public void DefinitionsAndContainers_AreNotListed()
    {
        static GeometryData Triangle() => new() { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])] };
        var blockOnly = Product(2, Triangle()); blockOnly.IsBlockOnly = true;
        var template = Product(3, Triangle()); template.IsGroupTemplate = true;
        var withoutPhase = Product(4, Triangle()); withoutPhase.SerializedCreatedPhaseId = null;
        var room = Product(5, Triangle()); room.Category = "OST_Rooms"; room.CategoryId = -2000160;
        var run = Product(6, Triangle());
        var stair = Product(7, new GeometryData
        {
            Faces = Triangle().Faces,
            ExactMappedInstances = [new GeoInstance { SymbolId = 6, Transform = Identity }],
        });

        var set = ElementMeshes.Extract(Document(Product(1, Triangle()), blockOnly, template, withoutPhase, room, run, stair));

        Assert.Equal([1, 6], set.Elements.Select(element => element.ElementId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnphasedBody_IsDrawableOnlyInAStandaloneFamily(bool isStandalone)
    {
        static Element Body(int id)
        {
            var element = Product(id, new GeometryData
            {
                Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])],
            });
            element.Parameters.Clear();
            element.SerializedCreatedPhaseId = null;
            return element;
        }

        var body = Body(1);
        var type = Body(2);
        body.Parameters.Add(new Parameter { Id = -1002050, Value = type.Id });
        var voidHelper = Body(3);
        voidHelper.Geometry!.Faces[0].GInfoFlags = 0;
        var info = new RevitFileInfo { IsStandaloneFamily = isStandalone, Elements = [body, type, voidHelper] };

        var drawable = ElementMeshes.DrawableElements(info);

        if (isStandalone) Assert.Same(body, Assert.Single(drawable).Element);
        else Assert.Empty(drawable);
    }

    [Fact]
    public void StandaloneFamilyGeometry_ContainsOnlyBodiesOfTheDocumentOwner()
    {
        static Element OwnedBody(int id, int owner)
        {
            var body = Product(id, new GeometryData
            {
                Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])],
            });
            body.Parameters.Clear();
            body.SerializedCreatedPhaseId = null;
            body.SerializedFamilyId = owner;
            return body;
        }
        var owned = OwnedBody(1, 17);
        var nestedDefinition = OwnedBody(2, 18);
        var info = new RevitFileInfo
        {
            IsStandaloneFamily = true,
            FamilyOwnerId = 17,
            Elements = [owned, nestedDefinition],
        };

        Assert.Same(owned, Assert.Single(ElementMeshes.DrawableElements(info)).Element);

        info.FamilyOwnerId = null;
        Assert.Empty(ElementMeshes.DrawableElements(info));
    }

    [Fact]
    public void GroupDefinitionTopography_IsExcludedFromSceneMeshes()
    {
        static GeometryData Triangle() => new() { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])] };
        var placed = Product(1, Triangle());
        placed.CategoryId = (int)BuiltInCategory.OST_Topography;
        var groupTerrain = Product(2, Triangle());
        groupTerrain.CategoryId = placed.CategoryId;
        groupTerrain.References = [4];
        var groupMember = Product(3, Triangle());
        groupMember.References = [4];
        var groupType = new Element { Id = 4, CategoryId = (int)BuiltInCategory.OST_IOSModelGroups };

        var set = ElementMeshes.Extract(Document(placed, groupTerrain, groupMember, groupType));

        Assert.Equal([1, 3], set.Elements.Select(element => element.ElementId));
    }

    [Theory]
    [InlineData("AllPlanTopologies")]
    [InlineData("KeynotingSystem")]
    public void RecordOfTheDocument_IsNotDrawn(string recordClass)
    {
        static GeometryData Triangle() => new() { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])] };
        var record = Product(4, Triangle());
        record.NativeRootClassName = recordClass;
        record.NativeRootClassChain = [recordClass];

        Assert.Equal([1], ElementMeshes.Extract(Document(record, Product(1, Triangle()))).Elements.Select(element => element.ElementId));
    }

    [Theory]
    [InlineData("Text3dElem", true)]
    [InlineData("FamilyInstance", false)]
    public void FacesWithoutTheFillBit_AreDrawnOnlyForModelText(string recordClass, bool drawn)
    {
        var face = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1]);
        face.GInfoFlags = 0x88004;
        var element = Product(1, new GeometryData { Faces = [face] });
        element.NativeRootClassName = recordClass;
        element.NativeRootClassChain = [recordClass];

        Assert.Equal(drawn ? 1 : 0, ElementMeshes.Extract(Document(element)).Elements.Sum(item => item.Meshes.Sum(mesh => mesh.Indices.Length / 3)));
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_StairsRuns, false)]
    [InlineData((int)BuiltInCategory.OST_StairsLandings, false)]
    // an element of its own
    [InlineData((int)BuiltInCategory.OST_StairsRailing, true)]
    public void PartOfADemolishedStair_IsNotDrawn(int category, bool drawn)
    {
        const int gone = Phase + 1;
        static GeometryData Triangle() => new() { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])] };
        var stair = Product(1, Triangle());
        stair.SerializedDemolishedPhaseId = gone;
        var part = Product(2, Triangle());
        part.CategoryId = category;
        part.SerializedDemolishedPhaseId = -1;
        part.SerializedOwningElementId = stair.Id;
        var info = new RevitFileInfo { Elements = [stair, part], SerializedProjectPhaseIds = [Phase, gone] };
        info.Elements.Add(new Element { Id = Phase, CategoryId = (int)BuiltInCategory.OST_Phases });
        info.Elements.Add(new Element { Id = gone, CategoryId = (int)BuiltInCategory.OST_Phases });
        // a part of the part
        var nested = Product(3, Triangle());
        nested.CategoryId = (int)BuiltInCategory.OST_StairsSupports;
        nested.SerializedDemolishedPhaseId = -1;
        nested.SerializedOwningElementId = part.Id;
        info.Elements.Add(nested);

        Assert.Equal(drawn ? [2, 3] : [], ElementMeshes.Extract(RvtDocument.FromInfo(info)).Elements.Select(element => element.ElementId));
    }

    // A scene read of the source records keeps no references: the owner of the definition tells it from a placed copy.
    [Fact]
    public void TopographyOwnedByAGroupType_IsExcludedWithoutReferences()
    {
        static Element Terrain(int id, int owner)
        {
            var terrain = Product(id, new GeometryData { Faces = [Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1])] });
            terrain.CategoryId = (int)BuiltInCategory.OST_Topography;
            terrain.SerializedOwningElementId = owner;
            return terrain;
        }
        static Element Group(int id, string rootClass) => new()
        {
            Id = id, CategoryId = (int)BuiltInCategory.OST_IOSModelGroups, NativeRootClassName = rootClass, NativeRootClassChain = [rootClass],
        };

        var set = ElementMeshes.Extract(Document(Terrain(1, -1), Terrain(2, 4), Terrain(3, 5),
            Group(4, "ElementGroupType"), Group(5, "ElementGroup")));

        Assert.Equal([1, 3], set.Elements.Select(element => element.ElementId));
    }

    [Fact]
    public void PlacementOfADrawableElement_IsLeftToThatElement()
    {
        static List<GeoFace> Box() => BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal)).ToList();
        var member = Product(6, new GeometryData { Faces = Box() });
        var symbol = new Element { Id = 5, Geometry = new GeometryData { Faces = Box() } };
        var container = Product(7, new GeometryData
        {
            Faces = [.. Box(), .. Box()],
            ExactMappedInstances = [new GeoInstance { SymbolId = 6, Transform = Identity }, new GeoInstance { SymbolId = 5, Transform = Identity }],
        });

        var set = ElementMeshes.Extract(Document(member, symbol, container));

        Assert.Equal([6, 7], set.Elements.Select(element => element.ElementId));
        Assert.Equal([5], set.Elements[1].Placements.Select(placement => placement.SymbolId));
        Assert.Equal([5], set.Symbols.Keys);
    }

    // Cutting a family's surfaces fine drops a face left with fewer than three corners. When that face is the only one of a
    // taken Geometry node, the faces of the other nodes are still drawn.
    [Fact]
    public void SmoothFamilySurfaces_KeepUntakenNodesWhenTheTakenFaceHasNoArea()
    {
        var empty = new GeoFace([2, 0, 0], [1, 0, 0])
        {
            OuterVertices = [[2, 0, 0], [2, 0, 0], [0, 2, 0]], GeometryNode = 1,
            Surface = RvtIO.Internal.ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2),
        };
        var drawn = Face([[0, 0, 0], [1, 0, 0], [1, 1, 0]], [0, 0, 1]);
        drawn.GeometryNode = -2;
        var info = new RevitFileInfo
        {
            Family = new RvtIO.Families.FamilyData
            {
                Elements = [new RvtIO.Families.FamilyElementFacts(1, "Extrusion", true, true, false, true, false)],
            },
            Elements = [new Element { Id = 1, NativeRootClassName = "Extrusion", Geometry = new GeometryData { Faces = [empty, drawn] } }],
        };

        var set = ElementMeshes.Extract(RvtDocument.FromInfo(info), new ElementMeshOptions { SmoothFamilySurfaces = true });

        Assert.Equal(1, Assert.Single(Assert.Single(set.Elements).Meshes).Indices.Length / 3);
    }

    [Fact]
    public void Extract_RejectsANullDocument()
    {
        Assert.Throws<ArgumentNullException>(() => ElementMeshes.Extract(null!));
    }

    // ---- reader flags ----

    [Fact]
    public void ClipGeometryToBounds_ReportsWhetherItChangedTheFaces()
    {
        var source = new GeometryData { Faces = BoxFaces([0, 0, 0], [1, 1, 1]).Select(face => Face(face.Ring, face.Normal)).ToList() };

        Assert.NotNull(ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 1], out bool inside));
        Assert.False(inside);
        Assert.NotNull(ElementBuilder.ClipGeometryToBounds(source, [0, 0, 0, 1, 1, 0.5], out bool cut));
        Assert.True(cut);
        Assert.Null(ElementBuilder.ClipGeometryToBounds(source, [5, 5, 5, 6, 6, 6], out bool away));
        Assert.True(away);
        Assert.Same(source, ElementBuilder.ClipGeometryToBounds(source, null, out bool noBox));
        Assert.False(noBox);
    }

    // ---- public types ----

    [Fact]
    public void MeshTransform_ReadsTheRowMajorInstanceTransform()
    {
        double[] t = [0, -1, 0, 1, 0, 0, 0, 0, 1, 10, 20, 30];
        var transform = MeshTransform.FromRowMajor(t);
        double[] p = [1, 2, 3];

        Assert.Equal(new MeshVector(
            t[9] + p[0] * t[0] + p[1] * t[1] + p[2] * t[2],
            t[10] + p[0] * t[3] + p[1] * t[4] + p[2] * t[5],
            t[11] + p[0] * t[6] + p[1] * t[7] + p[2] * t[8]), transform.Apply(new MeshVector(1, 2, 3)));
        Assert.Equal(1, transform.Determinant, 12);
        Assert.Equal(-1, MeshTransform.FromRowMajor([-1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]).Determinant, 12);
        Assert.Throws<ArgumentException>(() => MeshTransform.FromRowMajor([1, 0, 0]));
    }

    [Fact]
    public void MeshSet_CanBeBuiltByAConsumer()
    {
        var mesh = new TriangleMesh { Positions = [0, 0, 0, 1, 0, 0, 0, 1, 0], Indices = [0, 1, 2], Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1], MaterialId = 3 };
        var set = new MeshSet
        {
            Elements =
            [
                new ElementMesh { ElementId = 1, Meshes = [mesh], Coverage = MeshCoverage.Complete },
                new ElementMesh { ElementId = 2, Placements = [new SymbolPlacement(9, MeshTransform.FromRowMajor(Identity))] },
            ],
            Symbols = new Dictionary<int, IReadOnlyList<TriangleMesh>> { [9] = [mesh] },
        };

        Assert.Equal(2, set.Elements.Count);
        Assert.False(set.GeometryUndecoded);
        Assert.Same(mesh, set.Symbols[9][0]);
    }
}
