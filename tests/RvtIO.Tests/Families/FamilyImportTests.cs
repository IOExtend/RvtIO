using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A drawing imported into a family is geometry of its shape: it is placed whole where the file has it, and a type
/// only shows or hides it.</summary>
public class FamilyImportTests
{
    private const int Import = 900, Symbol = 899;
    private const long Shows = 300;

    // The leaf family with an imported drawing that a parameter shows, tied as the records of such a drawing tie it.
    private static FamilyRecords WithImport(params FamilyReferrer[] more)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Imports = new HashSet<int> { Import },
            Associations = [new(Import, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows)],
            Referrers =
            [
                .. leaf.Referrers,
                new(Import, "ImportInstance", "Element.m_id", Import),
                new(Import, "ImportInstance", "Element.m_assocLevelId", 7),
                new(Import, "ImportInstance", "Element.m_famId", 700),
                new(Import, "ImportInstance", "InstanceInfo.InstInfoBase.m_symbolId", Symbol),
                new(Import, "ImportInstance", "FamilyParametrizedElemParamsCell.ParamIdPair.m_famParamId", (int)Shows),
                .. more,
            ],
        };
    }

    [Fact]
    public void AnImportedDrawingStandsWhereTheFileHasIt()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithImport());

        Assert.Null(refusal);
        var placement = Assert.Single(model!.Placements);
        Assert.Equal((Import, (long?)Shows), (placement.ElementId, placement.VisibilityParameterId));
        var solved = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 5, [101] = 4, [Shows] = 1 }).Positions!;
        Assert.All(placement.Origin, variable => Assert.Equal(model.Variables[variable].Stored, solved[variable]));
    }

    // A work plane can follow a plane that a type moves.
    [Fact]
    public void AnImportedDrawingTiedToAPlaceIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(
            WithImport(new FamilyReferrer(Import, "ImportInstance", "InsertableInst.m_hostId", 8)));

        Assert.Null(model);
        Assert.Contains($"import {Import}", refusal!.Detail);
    }

    [Fact]
    public void AParameterThatDrivesMoreThanTheVisibilityOfAnImportedDrawingIsRefused()
    {
        var records = WithImport();

        var (model, refusal) = FamilyModelBuilder.Build(records with { Associations = [.. records.Associations, new(Import, 4000, 301)] });

        Assert.Null(model);
        Assert.Contains($"{Import}", refusal!.Detail);
    }

    [Fact]
    public void AnImportPlacedInOneViewIsDrawnThere()
    {
        Assert.True(FamilyRules.IsDrawnInViewsOnly("ImportInstance", null, 5));
        Assert.False(FamilyRules.IsDrawnInViewsOnly("ImportInstance", null, null));
    }

    // A file with an imported drawing the reader draws as its box: the symbol holds one face of a cylinder of radius 2.
    private static RevitFileInfo ImportedFile(double[] transform, bool symbolClipped = false)
    {
        var face = new GeoFace([2, 0, 0], [1, 0, 0])
        {
            OuterVertices = [[2, 0, 0], [0, 2, 0], [0, 2, 2], [2, 0, 2]], RenderStyleId = 5, GeometryNode = 1,
            Surface = ExactSurface.Cylinder([0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1], 2),
        };
        return new RevitFileInfo
        {
            Family = new FamilyData { Elements = [new FamilyElementFacts(Import, "ImportInstance", false, true, false, true, false)] },
            Elements =
            [
                new Element
                {
                    Id = Import, NativeRootClassName = "ImportInstance",
                    Geometry = new GeometryData
                    {
                        PlacedSymbolBox = true, ExactMappedInstances = [new GeoInstance { SymbolId = Symbol, Transform = transform }],
                    },
                },
                new Element { Id = Symbol, Geometry = new GeometryData { Faces = [face], PlacedSymbolClipped = symbolClipped } },
            ],
        };
    }

    private static GeometryData Body(RevitFileInfo info)
    {
        var (listed, _, gaps) = ElementMeshes.FamilyElements(info, info.Family!);
        Assert.Empty(gaps);
        return Assert.Single(listed).Body!;
    }

    [Fact]
    public void ALargeImportedDrawingIsPlacedWholeInPlaceOfItsBox()
    {
        var body = Body(ImportedFile([0.5, 0, 0, 0, 0.5, 0, 0, 0, 0.5, 10, 0, 0]));

        Assert.False(body.PlacedSymbolBox);
        var face = Assert.Single(body.Faces);
        Assert.Equal([[11, 0, 0], [10, 1, 0], [10, 1, 1], [11, 0, 1]], face.OuterVertices);
        Assert.Equal(5, face.NestedRenderStyleId);
        // The surface of the face is scaled with it: a point of the placed cylinder of radius 1 has its normal there.
        Assert.Equal(1, Math.Abs(face.Surface!.NormalAt([11, 0, 0.5])![0]), 12);
        Assert.True(face.Surface.TryLocate([11, 0, 0.5], out var nearest, out _, out _, out _));
        Assert.Equal(11, nearest[0], 12);
    }

    // A drawing is imported as fine as it is: showing the family smooth takes the normals of its surfaces and cuts nothing.
    [Fact]
    public void AnImportedDrawingShownSmoothIsNotCutFiner()
    {
        var info = ImportedFile([1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]);

        var drawn = Assert.Single(Assert.Single(ElementMeshes.Extract(RvtDocument.FromInfo(info),
            new ElementMeshOptions { SmoothFamilySurfaces = true }).Elements).Meshes);
        var carried = Assert.Single(ElementMeshes.CarriedMeshes(
            new CarriedInstance(Body(info).Faces, new Dictionary<long, double?>(), new("unsupported-construct", "x"), Cut: false),
            _ => 0, smooth: true).Meshes);

        Assert.All([drawn, carried], mesh =>
        {
            Assert.Equal(2, mesh.Indices.Length / 3);
            Assert.NotEqual(mesh.Normals[0], mesh.Normals[3]);
        });
    }

    // A drawing repeats a point once for every one of its small faces: one vertex serves where the normal is the same too.
    [Fact]
    public void TheFacesOfADrawingShareTheVerticesThatAreTheSame()
    {
        static GeoFace Floor(double x) => new() { Normal = [0, 0, 1], OuterVertices = [[x, 0, 0], [x + 1, 0, 0], [x + 1, 1, 0], [x, 1, 0]] };
        var wall = new GeoFace { Normal = [1, 0, 0], OuterVertices = [[1, 0, 0], [1, 1, 0], [1, 1, 1], [1, 0, 1]] };
        GeoFace[] faces = [Floor(0), Floor(1), wall];

        var apart = Assert.Single(ElementMeshes.Triangulate(faces, _ => 0).Meshes);
        var carried = Assert.Single(ElementMeshes.CarriedMeshes(
            new CarriedInstance(faces, new Dictionary<long, double?>(), new("unsupported-construct", "x"), Cut: false),
            _ => 0, smooth: false).Meshes);

        Assert.Equal(12, apart.Positions.Length / 3);
        // The two floors share the two points of their edge; the wall on it keeps its own, for its normal.
        Assert.Equal(10, carried.Positions.Length / 3);
        Assert.Equal(Corners(apart), Corners(carried));

        static IEnumerable<double> Corners(TriangleMesh mesh) => mesh.Indices.SelectMany(index =>
            mesh.Positions.Skip(index * 3).Take(3).Concat(mesh.Normals.Skip(index * 3).Take(3)));
    }

    [Fact]
    public void ASurfaceStretchedOneWayIsNotKept() =>
        Assert.Null(Assert.Single(Body(ImportedFile([0.5, 0, 0, 0, 1, 0, 0, 0, 0.5, 0, 0, 0])).Faces).Surface);

    [Fact]
    public void AnImportedDrawingWhoseSymbolIsNotWholeStaysABox() =>
        Assert.True(Body(ImportedFile([0.5, 0, 0, 0, 0.5, 0, 0, 0, 0.5, 0, 0, 0], symbolClipped: true)).PlacedSymbolBox);

    [Theory]
    [InlineData("GInstance InstanceInfo", "GGroup GFilter GArc GLine GEllipse GNurbSpline GPolyLine", true)]
    [InlineData("GInstance InstanceInfo", "GGroup GArc Geometry Face", false)]
    [InlineData("GInstance InstanceInfo", "GPolyMesh", false)]
    [InlineData("GInstance InstanceInfo", "GInstance InstanceInfo", false)]
    [InlineData("GInstance InstanceInfo GLine", "GLine", false)]
    public void Only_a_drawing_that_places_curves_alone_has_no_shape(string placement, string symbol, bool expected) =>
        Assert.Equal(expected, FamilyRules.IsLineDrawing(placement.Split(' '), symbol.Split(' ')));
}
