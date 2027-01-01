using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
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

    // A dimension or an alignment can drag a face of a free form, unlike a drawing, which nothing drags.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_free_form_stands_where_the_file_has_it_only_when_nothing_refers_to_it(bool referred, bool built)
    {
        var records = WithImport(referred ? [new FamilyReferrer(8, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Import)] : [])
            with { FreeForms = new HashSet<int> { Import } };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Equal(built, model != null);
        if (!built) Assert.Contains($"free form {Import}", refusal!.Detail);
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

    [Theory]
    [InlineData("GInstance InstanceInfo", "GGroup GArc Geometry Face EdgeLoop Edge Plane GFilling", true)]
    [InlineData("GInstance InstanceInfo", "Geometry Face CylSurf", false)]
    [InlineData("GInstance InstanceInfo", "Geometry Face GPolyMesh", false)]
    [InlineData("GInstance InstanceInfo GLine", "Geometry Face", false)]
    public void A_drawing_with_filled_faces_draws_nothing_but_curves_and_flat_faces(string placement, string symbol, bool expected) =>
        Assert.Equal(expected, FamilyRules.IsFilledDrawing(placement.Split(' '), symbol.Split(' ')));

    [Theory]
    [InlineData(0x8000, 1, false, true)]
    [InlineData(0x8000, 0, false, false)]
    [InlineData(0x8000, 0, true, false)]
    [InlineData(0, 1, false, false)]
    [InlineData(null, 1, false, false)]
    public void A_drawing_gives_its_faces_only_where_the_saved_type_shows_it(int? flags, int visible, bool driven, bool expected)
    {
        var drawing = new Element { Parameters = [new Parameter { Id = (int)BuiltInParameter.IS_VISIBLE_PARAM, Value = visible }] };
        long? visibility = flags == null ? null : flags == 0 ? 0 : FamilyRules.ShownInFineFlag;

        Assert.Equal(expected, FamilyRecordReader.ShowsFaces(drawing, visibility, driven));
    }

    // The leaf family with an imported drawing or a free form beside it, each with the faces of the extrusion, as the reader would
    // give it to the element meshes.
    private static (RevitFileInfo Info, FamilyData Family) Stored(bool freeForm)
    {
        var records = SyntheticFamily.Leaf() with
        {
            UsedParameters = new HashSet<long> { 100, 101 },
            Imports = new HashSet<int> { Import },
            FreeForms = freeForm ? new HashSet<int> { Import } : new HashSet<int>(),
        };
        var model = FamilyModelBuilder.Build(records).Model!;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var info = new RevitFileInfo { Elements = [], FineCircularEdges = true };
        var facts = new List<FamilyElementFacts>();
        void Add(int id, string className, IEnumerable<GeoFace> faces)
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(faces);
            info.Elements.Add(new Element { Id = id, UniqueId = "x" + id, Geometry = geometry });
            facts.Add(new(id, className, true, true, false, true, false));
        }
        foreach (var form in model.Extrusions) Add(form.ElementId, "ExtrusionElem", FamilyExtrusionBuilder.Faces(form, positions, _ => 0));
        Add(Import, freeForm ? FamilyRules.FreeFormClass : FamilyRules.ImportClass,
            FamilyExtrusionBuilder.Faces(model.Extrusions[0], positions, _ => 0));
        var types = new RvtFamilyTypes(0, [Type("Saved", 3)]);
        return (info, new FamilyData { Elements = facts, ElementRecordsRead = true, Types = types, Records = records, Nested = [] });
    }

    // A loaded family may hold no material for a parameter that its host gives one, and store its faces in any.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_loaded_family_stores_any_material_where_its_parameter_holds_none(bool loaded)
    {
        const int Material = 103;
        var records = SyntheticFamily.Leaf() with
        {
            UsedParameters = new HashSet<long> { 100, 101, Material },
            Associations = [new(SyntheticFamily.Extrusion, (long)BuiltInParameter.MATERIAL_ID_PARAM, Material)],
        };
        var model = FamilyModelBuilder.Build(records).Model!;
        var geometry = new GeometryData();
        geometry.Faces.AddRange(FamilyExtrusionBuilder.Faces(model.Extrusions[0],
            model.Variables.Select(variable => variable.Stored).ToArray(), _ => 0));
        foreach (var face in geometry.Faces) face.RenderStyleId = 7;
        var info = new RevitFileInfo { Elements = [new Element { Id = SyntheticFamily.Extrusion, UniqueId = "x", Geometry = geometry }] };
        var type = new RvtFamilyType("Saved", [.. Type("", 3).Parameters,
            new Parameter { Id = Material, StorageType = StorageType.ElementId, Value = -1 }]);
        var family = new FamilyData
        {
            Elements = [new(SyntheticFamily.Extrusion, "ExtrusionElem", true, true, false, true, false)], ElementRecordsRead = true,
            Types = new RvtFamilyTypes(0, [type]), Records = records, Nested = [],
        };

        var prepared = ElementMeshes.Modelled(info, face => face.RenderStyleId ?? 0, family, family.Types, loaded);

        Assert.Equal(loaded ? null : "saved-state-mismatch", prepared.Refusal?.Code);
    }

    private static RvtFamilyType Type(string name, double width, double unread = 0) => new(name,
        [.. new[] { (100, width), (101, 2.0), (102, unread) }.Select(value =>
            new Parameter { Id = value.Item1, StorageType = StorageType.Double, Value = value.Item2 })]);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_free_form_taken_as_stored_is_cut_finer(bool freeForm)
    {
        var (info, family) = Stored(freeForm);

        var prepared = ElementMeshes.Modelled(info, _ => 0, family, family.Types!);

        Assert.Null(prepared.Refusal);
        var carried = prepared.Carried![Import];
        Assert.Equal(freeForm, carried.Cut);
        Assert.Equal($"{(freeForm ? "free form" : "imported drawing")} {Import}", carried.Why.Detail);
    }

    // A loaded family with instances is read with what it takes from its own document: a free form goes along, a drawing does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_loaded_family_whose_stored_faces_can_go_along_is_prepared(bool freeForm)
    {
        var (info, family) = Stored(freeForm);
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()), family,
            new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []));
        var gate = new FamilyModel([], [], []);

        var (shape, refusal) = FamilyNested.PrepareInstances(nested, info, _ => 0, gate, family.Records!, family.Types!);

        Assert.Equal(freeForm, shape != null);
        if (!freeForm) Assert.Contains("instances of its own", refusal!.Detail);
    }

    // The model holds no face of a drawing the element reader has none of: only a type shaped as saved takes those, unless a
    // parameter shows, hides or paints the drawing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_filled_faces_of_a_drawing_are_those_of_the_types_shaped_as_saved(bool driven)
    {
        const int Drawing = 901;
        var (info, read) = Stored(freeForm: true);
        var face = info.Elements.Single(element => element.Id == Import).Geometry!.Faces[0];
        info.Elements.Add(new Element { Id = Drawing, UniqueId = "drawing" });
        var types = new RvtFamilyTypes(0, [Type("Saved", 3), Type("Alike", 3, unread: 1), Type("Wide", 4)])
        {
            StoredAlike = new HashSet<long> { 101 },
            AlikeSaved = [new HashSet<long> { 100, 101, 102 }, new HashSet<long> { 100, 101 }, new HashSet<long> { 101, 102 }],
        };
        var records = read.Records! with
        {
            Associations = driven ? [new(Drawing, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows)] : [],
        };
        info.Family = new FamilyData
        {
            Elements = read.Elements, Types = types, Records = records,
            DrawingFaces = new Dictionary<int, IReadOnlyList<GeoFace>> { [Drawing] = [face] },
        };
        var document = RvtDocument.FromInfo(info);

        var shapes = Enumerable.Range(0, 3).Select(index => ElementMeshes.ComputeFamilyType(document, index)).ToList();

        Assert.All(shapes.Skip(driven ? 0 : 2), shape => Assert.Equal("imported drawing with filled faces", shape.Refusal?.Detail));
        if (driven) return;
        Assert.All(shapes.Take(2), shape =>
        {
            Assert.Null(shape.Refusal);
            Assert.Contains(shape.Elements!, element => element.Meshes.Count > 0 && element.ElementId == Drawing);
        });
    }

    // A right triangle in the plane of the symbol, its edges following on as stored.
    private static NativeGRepReader.PlanarFace Filled(double closes = 0, int loops = 1, byte orientation = 1)
    {
        NativeGRepReader.PlanarEdge Edge(params (double U, double V)[] points) =>
            new(1, 0, 0, [.. points.Select(p => new NativeGRepReader.Uv(p.U, p.V))]);
        var loop = new NativeGRepReader.PlanarLoop(1, [Edge((0, 0), (2, 0)), Edge((2, 0), (0, 1)), Edge((0, 1), (closes, 0))]);
        return new(1, 0, 1, 0, -1, new([0, 0, 0], [1, 0, 0], [0, 1, 0], [], orientation), [.. Enumerable.Repeat(loop, loops)]);
    }

    [Fact]
    public void A_filled_face_of_a_drawing_is_placed_as_its_placement_says()
    {
        // The rows take a point of the symbol to (-y + 5, x + 7, z).
        var face = Assert.Single(FamilyRecordReader.FilledFaces(Read(Filled()), 1, [0, -1, 0, 1, 0, 0, 0, 0, 1, 5, 7, 0])!);

        Assert.Equal([[5, 7, 0], [5, 9, 0], [4, 7, 0]], face.OuterVertices!);
        Assert.Equal([0, 0, 1], face.Normal);
        Assert.Null(face.RenderStyleId);
    }

    [Theory]
    [InlineData(0.5, 1, 1)]
    [InlineData(0, 2, 1)]
    [InlineData(0, 1, 0)]
    public void A_filled_face_that_is_not_one_closed_loop_is_not_taken(double closes, int loops, byte orientation) =>
        Assert.Null(FamilyRecordReader.FilledFaces(Read(Filled(closes, loops, orientation)), 1, Unmoved));

    private static readonly double[] Unmoved = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0];

    [Theory]
    [InlineData(4e-10, 8192)]
    [InlineData(3.0 / (1 << 30), 4)]
    public void A_filled_face_keeps_its_corners_when_the_plane_and_placement_offsets_cancel(double width, double height)
    {
        const double offset = 4194304;
        var triangle = Triangle(width, height);
        var distant = triangle with { Surface = triangle.Surface with { Origin = [offset, 0, 0] } };
        var control = Assert.Single(FamilyRecordReader.FilledFaces(Read(triangle), 1, Unmoved)!);
        var placed = Assert.Single(FamilyRecordReader.FilledFaces(Read(distant), 1, [.. Unmoved[..9], -offset, 0, 0])!);

        Assert.Equal([[0, 0, 0], [width, 0, 0], [0, height, 0]], control.OuterVertices!);
        Assert.Equal(control.OuterVertices!, placed.OuterVertices!);
        Assert.Null(FamilyRecordReader.FilledFaces(Read(distant), 1, [.. Unmoved[..9], offset, 0, 0]));
    }

    // A closed triangle with the legs given, its edges following on as stored.
    private static NativeGRepReader.PlanarFace Triangle(double across, double up)
    {
        NativeGRepReader.PlanarEdge Edge(NativeGRepReader.Uv from, NativeGRepReader.Uv to) =>
            new(1, 0, 0, [from, to]);
        var (a, b, c) = (new NativeGRepReader.Uv(0, 0), new NativeGRepReader.Uv(across, 0), new NativeGRepReader.Uv(0, up));
        var loop = new NativeGRepReader.PlanarLoop(1, [Edge(a, b), Edge(b, c), Edge(c, a)]);
        return new(1, 0, 1, 0, -1, new([0, 0, 0], [1, 0, 0], [0, 1, 0], [], 1), [loop]);
    }

    // A fill whose placed X values round to one value draws nothing, so the drawing is not taken; the same fill at the origin is.
    [Fact]
    public void A_filled_face_that_collapses_in_placement_is_not_taken()
    {
        double[] scale = [0.001, 0, 0, 0, 0.001, 0, 0, 0, 0.001];
        Assert.Null(FamilyRecordReader.FilledFaces(Read(Triangle(4e-7, 4000)), 1, [.. scale, 4194304, 0, 0]));
        Assert.Single(FamilyRecordReader.FilledFaces(Read(Triangle(4e-7, 4000)), 1, [.. scale, 0, 0, 0])!);
        Assert.Null(FamilyRecordReader.FilledFaces(Read(Triangle(4000, 4e-7)), 1, [.. scale, 0, 4194304, 0]));
    }

    // Moving a fill far, square to its face or along its long side, rounds nothing that its area hangs on: it is taken.
    [Theory]
    [InlineData(0, 4194304)]
    [InlineData(4194304, 0)]
    public void A_filled_face_that_keeps_its_area_where_it_is_placed_is_taken(double y, double z)
    {
        const double scale = 1.0 / 1024;
        Assert.Single(FamilyRecordReader.FilledFaces(Read(Triangle(1.0 / 256, 4096)), 1,
            [scale, 0, 0, 0, scale, 0, 0, 0, scale, 0, y, z])!);
    }

    [Fact]
    public void An_exactly_placed_fill_is_kept_even_when_the_rounding_bound_exceeds_its_area()
    {
        const double offset = 4194304, width = 3.0 / (1 << 30);
        var face = Assert.Single(FamilyRecordReader.FilledFaces(Read(Triangle(width, 4)), 1, [.. Unmoved[..9], offset, 0, 0])!);
        Assert.Equal([[offset, 0, 0], [offset + width, 0, 0], [offset, 4, 0]], face.OuterVertices!);
    }

    // A drawing with filled faces is shown by the one saved type, as it is by two alike types.
    [Fact]
    public void A_drawing_with_filled_faces_is_shown_by_the_only_saved_type()
    {
        var shape = ElementMeshes.ComputeFamilyType(SavedDrawing(), 0);
        Assert.Null(shape.Refusal);
        Assert.Contains(shape.Elements!, element => element.Meshes.Count > 0 && element.ElementId == SavedDrawingId);
    }

    internal const int SavedDrawingId = 901;

    internal static RvtDocument SavedDrawing(double width = 2, double height = 1, double offset = 0, long style = -1)
    {
        var triangle = Triangle(width, height) with { RenderStyleId = style };
        triangle = triangle with { Surface = triangle.Surface with { Origin = [offset, 0, 0] } };
        var ids = new ElementIdMap([]);
        int material = ids.Key(style);
        var faces = FamilyRecordReader.FilledFaces(Read(triangle), 1, [.. Unmoved[..9], -offset, 0, 0], ids);
        Assert.NotNull(faces);
        var (info, read) = Stored(freeForm: true);
        info.Elements.Add(new Element { Id = SavedDrawingId, UniqueId = "drawing" });
        if (material > 0)
            info.Elements.Add(new Element { Id = material, CategoryId = (int)BuiltInCategory.OST_Materials });
        var types = new RvtFamilyTypes(0, [Type("Saved", 3)])
        {
            StoredAlike = new HashSet<long> { 100, 101, 102 },
            AlikeSaved = [new HashSet<long> { 100, 101, 102 }],
        };
        info.Family = new FamilyData
        {
            Elements = read.Elements, Types = types, Records = read.Records! with { Associations = [] },
            DrawingFaces = new Dictionary<int, IReadOnlyList<GeoFace>> { [SavedDrawingId] = faces },
        };
        return RvtDocument.FromInfo(info);
    }

    // Eligibility to be taken along does not depend on whether the faces are refined: only a drawing is kept out of it.
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void A_stored_instance_is_taken_along_unless_it_is_a_drawing(bool cut, bool drawing, bool expected) =>
        Assert.Equal(expected, FamilyNested.IsTakenAlong(new CarriedInstance([], new Dictionary<long, double?>(),
            new("unsupported-construct", "x"), Cut: cut, Drawing: drawing)));

    private static NativeGRepReader.Geometry Read(NativeGRepReader.PlanarFace face) => new(null, null, [], [], [face]);

    // A face that was not read, a mesh or another placement would be left out of the drawing.
    [Theory]
    [InlineData("face")]
    [InlineData("mesh")]
    [InlineData("instance")]
    public void A_drawing_with_anything_besides_the_faces_read_is_not_taken(string more)
    {
        var read = Read(Filled());
        if (more == "mesh") read = read with { Meshes = [new(null, null, null!)] };
        if (more == "instance") read = read with { Instances = [new(1, Unmoved, 0)] };

        Assert.Null(FamilyRecordReader.FilledFaces(read, more == "face" ? 2 : 1, Unmoved));
    }

    // Faces are those of the shape only where the saved type shows the drawing; curves alone have no shape to show.
    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, false)]
    [InlineData(1, true, true)]
    public void A_drawing_is_listed_only_with_the_faces_the_saved_type_shows(int faces, bool shown, bool taken) =>
        Assert.Equal(taken, FamilyRecordReader.TakesDrawing([.. Enumerable.Repeat(new GeoFace([0, 0, 0], [0, 0, 1]), faces)], shown));
}
