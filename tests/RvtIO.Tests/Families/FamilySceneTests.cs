using System.Text.Json;
using IOScene;
using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests.Families;

public sealed class FamilySceneTests
{
    private const int Owner = 5, Form = 100, LevelElement = 10, GridElement = 20;

    private static RevitFileInfo Info(int? owner) => new()
    {
        FamilyOwnerId = owner,
        IsStandaloneFamily = owner != null,
        Elements =
        [
            new Element { Id = Form, UniqueId = "form" },
            new Element
            {
                Id = LevelElement, Name = "Level", CategoryId = (int)BuiltInCategory.OST_Levels,
                IsNativeLevel = true, SerializedFamilyId = -1, SerializedUnplacedOwnerId = -1, SerializedOwnerDbViewId = -1,
                Parameters =
                [
                    new Parameter { Id = (int)BuiltInParameter.LEVEL_ELEV, StorageType = StorageType.Double, Value = 0.0 },
                    new Parameter { Id = (int)BuiltInParameter.LEVEL_IS_BUILDING_STORY, StorageType = StorageType.Integer, Value = 1 },
                ],
            },
            new Element
            {
                Id = GridElement, Name = "A", CategoryId = (int)BuiltInCategory.OST_Grids,
                Location = new LocationCurve { StartPoint = [0, 0, 0], EndPoint = [1, 0, 0] },
            },
        ],
    };

    private static ElementMesh Mesh(MeshCoverage coverage = MeshCoverage.Complete, bool drawn = true) => new()
    {
        ElementId = Form,
        Coverage = coverage,
        Meshes = drawn ? [new TriangleMesh { Positions = [0, 0, 0, 1, 0, 0, 0, 1, 0], Indices = [0, 1, 2], Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1] }] : [],
    };

    private static RvtSceneResult Map(ElementMesh mesh, int? owner = Owner, string[]? gaps = null) =>
        RvtSceneReader.Read(RvtDocument.FromInfo(Info(owner)), new MeshSet { Elements = [mesh], FamilyGaps = gaps ?? [] },
            new RvtSceneOptions { ModelKey = "family.rfa" });

    [Fact]
    public void AFamilySceneHasNoLevelsOrGrids()
    {
        var project = Map(Mesh(), owner: null);
        // The same elements give a project a level and a grid.
        Assert.Single(project.Document.Levels);
        Assert.Single(project.Document.Grids);

        var family = Map(Mesh());
        Assert.Empty(family.Document.Levels);
        Assert.Empty(family.Document.Grids);
        Assert.Null(Assert.Single(family.Document.Elements).LevelId);
    }

    [Fact]
    public void AGapMarksTheFamilyIncomplete()
    {
        var mark = Assert.Single(Map(Mesh(), gaps: ["void", "visibility"]).Diagnostics, d => d.Code == "family-incomplete");

        Assert.Equal(SceneSeverity.Warning, mark.Severity);
        Assert.Contains("void, visibility", mark.Message);
    }

    [Fact]
    public void APartialElementMarksItToo()
    {
        var mark = Assert.Single(Map(Mesh(MeshCoverage.Partial)).Diagnostics, d => d.Code == "family-incomplete");

        Assert.Contains("partial-geometry", mark.Message);
    }

    [Fact]
    public void ACompleteFamilyIsNotMarked() =>
        Assert.DoesNotContain(Map(Mesh()).Diagnostics, d => d.Code == "family-incomplete");

    [Fact]
    public void AHiddenFormIsAnElementWithoutInstances()
    {
        var result = Map(Mesh(drawn: false));

        Assert.Single(result.Document.Elements);
        Assert.Empty(result.Document.Instances);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "family-incomplete");
    }

    private const int Material = 40, Other = 41;

    private static RvtSceneResult MapTypes(RvtFamilyTypes? types, string? error = null)
    {
        var info = Info(Owner);
        info.Elements.Add(new Element { Id = Material, Name = "Concrete", CategoryId = (int)BuiltInCategory.OST_Materials });
        info.Elements.Add(new Element { Id = Other, Name = "Something", CategoryId = (int)BuiltInCategory.OST_GenericModel });
        info.Family = new FamilyData { Elements = [], Types = types, TypesError = error };
        return RvtSceneReader.Read(RvtDocument.FromInfo(info), new MeshSet { Elements = [Mesh()] },
            new RvtSceneOptions { ModelKey = "family.rfa" });
    }

    private static RvtFamilyTypes Types(int saved, params string[] names) =>
        new(saved, names.Select(name => new RvtFamilyType(name, [])).ToArray());

    [Fact]
    public void TheSavedTypeIsTheSceneAndAFamilyWithoutRecordsComputesNothing()
    {
        var types = MapTypes(Types(1, "A", "B")).FamilyTypes!;

        Assert.Equal(1, types.SavedIndex);
        Assert.Equal(["A", "B"], types.Types.Select(t => t.Name));
        Assert.All(types.Types, t => Assert.Null(t.Instances));
        Assert.Equal("unrecognized-reference", types.Types[0].Refusal!.Code);
        Assert.Null(types.Types[1].Refusal);
        Assert.Empty(types.Geometries);
        Assert.Empty(types.Materials);
    }

    private const int Steel = 42, Extrusion = SyntheticFamily.Extrusion, Free = 80, Shown = 200, Finish = 201;

    /// <summary>A family whose saved type is the first one, with the forms of <paramref name="records"/> stored as the builder
    /// makes them at their stored positions, in concrete.</summary>
    private static RevitFileInfo Computed(RvtFamilyType[] types, FamilyRecords? records = null,
        IEnumerable<int>? hidden = null, Action<List<GeoFace>>? alter = null, params FamilyElementFacts[] others)
    {
        records = InConcrete(records ?? SyntheticFamily.Leaf());
        var model = FamilyModelBuilder.Build(records).Model!;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var info = new RevitFileInfo { FamilyOwnerId = Owner, IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = Material, Name = "Concrete", CategoryId = (int)BuiltInCategory.OST_Materials });
        info.Elements.Add(new Element { Id = Steel, Name = "Steel", CategoryId = (int)BuiltInCategory.OST_Materials });
        var facts = new List<FamilyElementFacts>();
        foreach (var extrusion in model.Extrusions)
        {
            var faces = FamilyExtrusionBuilder.Faces(extrusion, positions, _ => Material);
            alter?.Invoke(faces);
            var geometry = new GeometryData();
            geometry.Faces.AddRange(faces);
            info.Elements.Add(new Element { Id = extrusion.ElementId, UniqueId = "x" + extrusion.ElementId, Geometry = geometry });
            facts.Add(new(extrusion.ElementId, "ExtrusionElem", true, true, false, true,
                hidden?.Contains(extrusion.ElementId) == true));
        }
        foreach (var other in others)
        {
            info.Elements.Add(new Element { Id = other.ElementId, UniqueId = "o" + other.ElementId });
            facts.Add(other);
        }
        info.Family = new FamilyData { Elements = facts, Types = new(0, types), Records = records };
        return info;
    }

    private static FamilyRecords InConcrete(FamilyRecords records) => records with
    {
        Extrusions = [.. records.Extrusions.Select(extrusion => extrusion with
        {
            FaceMaterials = extrusion.FaceHistory.Keys.ToDictionary(tag => tag, _ => Material),
        })],
    };

    private static RvtFamilyType Type(string name, double width, params Parameter[] more) =>
        new(name, [Value(100, StorageType.Double, width), Value(101, StorageType.Double, 2.0), .. more]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnExplicitlyUnsetCombinationFaceMaterialAllowsComputation(bool unread)
    {
        const int combination = 60;
        Parameter FinishOf(int id) => Value(300, StorageType.ElementId, id);
        var finish = unread ? new Parameter { Id = 300, StorageType = StorageType.None } : FinishOf(7);
        var info = Computed([Type("saved", 3, FinishOf(-1)), Type("wide", 4, FinishOf(-1)), Type("other", 4, finish)],
            SyntheticFamily.Leaf() with { Combinations = [new(combination, [Extrusion])], Associations = [new(combination, -1, 300)] });
        var family = info.Family!;
        info.Elements.Add(new Element { Id = combination, Geometry = info.Elements.Single(e => e.Id == Extrusion).Geometry });
        info.Family = new FamilyData
        {
            Types = family.Types, Records = family.Records,
            Elements = [Assert.Single(family.Elements) with { CombinationMember = true },
                new(combination, "FamilyGeomCombination", true, true, false, true, false, Members: [Extrusion])],
        };
        var document = RvtDocument.FromInfo(info);
        var wide = ElementMeshes.ComputeFamilyType(document, 1);
        Assert.Null(wide.Refusal);
        var x = Assert.Single(wide.Elements!).Meshes.SelectMany(mesh => mesh.Positions.Chunk(3)).Select(point => point[0]).ToList();
        Assert.Equal(4, x.Max() - x.Min(), 1e-6);
        Assert.Null(ElementMeshes.ComputeFamilyType(document, 0).Refusal);
        Assert.Equal("unsupported-construct", ElementMeshes.ComputeFamilyType(document, 2).Refusal?.Code);

        var program = ElementMeshes.BuildFamilyTypeProgram(document, [2, 1, 0], 1);
        using var data = JsonDocument.Parse(program.Data!);
        var types = data.RootElement.GetProperty("types");
        Assert.Equal("unsupported-construct", types[0].GetProperty("refusal").GetProperty("code").GetString());
        Assert.False(types[1].TryGetProperty("refusal", out _));
        Assert.False(types[2].TryGetProperty("refusal", out _));
    }

    private static RvtSceneResult Scene(RevitFileInfo info)
    {
        var document = RvtDocument.FromInfo(info);
        return RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "family.rfa" });
    }

    /// <summary>The width of the instances of a type, in metres.</summary>
    private static double WidthOf(RvtSceneResult result, RvtSceneFamilyType type)
    {
        var geometries = result.Document.Geometries.Concat(result.FamilyTypes!.Geometries).ToDictionary(g => g.Id);
        var x = type.Instances!.SelectMany(i => geometries[i.GeometryId].Vertices.Select(v => i.Transform!.Value.Apply(v).X)).ToList();
        return x.Max() - x.Min();
    }

    private static FamilyAssociation Visibility(int element) =>
        new(element, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shown);

    private static Parameter YesNo(bool shown) => Value(Shown, StorageType.Integer, shown ? 1 : 0);

    /// <summary>The leaf and a second box no relation holds: lines 71-74 of sketch 70 and the extrusion
    /// <see cref="Free"/>.</summary>
    private static FamilyRecords WithAFreeForm()
    {
        var leaf = SyntheticFamily.Leaf();
        var box = leaf.Extrusions[0] with
        {
            Id = Free, SketchId = 70, PlaneHost = null,
            ProfileCurves = new Dictionary<int, FamilyProfileCurve>
            {
                [0] = new(71, false), [1] = new(72, false), [2] = new(73, false), [3] = new(74, false),
            },
        };
        return leaf with
        {
            Lines = [.. leaf.Lines, new(71, 70, true, [3, -0.5, 0], [4, -0.5, 0]), new(72, 70, true, [4, -0.5, 0], [4, 0.5, 0]),
                new(73, 70, true, [4, 0.5, 0], [3, 0.5, 0]), new(74, 70, true, [3, 0.5, 0], [3, -0.5, 0])],
            Joints = [.. leaf.Joints, new(71, 1, 72, 0), new(72, 1, 73, 0), new(73, 1, 74, 0), new(74, 1, 71, 0)],
            Extrusions = [.. leaf.Extrusions, box],
        };
    }

    [Fact]
    public void AComputedTypeHasItsOwnGeometry()
    {
        var result = Scene(Computed([Type("A", 3), Type("B", 4)]));

        var b = result.FamilyTypes!.Types[1];
        Assert.Null(b.Refusal);
        Assert.Equal(4 * 0.3048, WidthOf(result, b), 1e-9);
        Assert.All(b.Instances!, i => Assert.Equal(Extrusion, i.ElementId));
        Assert.All(b.Instances!, i => Assert.Equal(Material, i.MaterialId));
    }

    [Fact]
    public void SuppliedMeshesDefineTheSceneOfTheSavedType()
    {
        var document = RvtDocument.FromInfo(Computed([Type("A", 3), Type("B", 4)]));
        var supplied = new ElementMesh
        {
            ElementId = Extrusion,
            Coverage = MeshCoverage.Complete,
            Meshes = Mesh().Meshes,
        };

        var result = RvtSceneReader.Read(document, new MeshSet { Elements = [supplied] },
            new RvtSceneOptions { ModelKey = "family.rfa" });

        Assert.Single(result.Document.Instances);
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal([0, 1, 2], geometry.Indices);
        Assert.Equal(0.3048, geometry.Vertices.Max(vertex => vertex.X), 1e-9);
        var other = result.FamilyTypes!.Types[1];
        Assert.Null(other.Refusal);
        Assert.Equal(4 * 0.3048, WidthOf(result, other), 1e-9);
    }

    [Fact]
    public void ADegenerateTypeIsRefused()
    {
        var c = Scene(Computed([Type("A", 3), Type("C", 0)])).FamilyTypes!.Types[1];

        Assert.Equal("degenerate-geometry", c.Refusal!.Code);
        Assert.Null(c.Instances);
    }

    // The rows of a catalogue beside the stored type: the second is refused as it was read.
    private static RevitFileInfo Catalogued(params RvtFamilyType[] rows)
    {
        var info = Computed([Type("A", 3), Type("S", 7)]);
        var family = info.Family!;
        var types = FamilyTypeCatalog.Extended(family.Types!, rows);
        var refused = new RvtFamilyRefusal("catalog-value", "made up");
        info.FamilyCatalog = new(
            [.. rows.Select(row => new RvtCatalogType(row.Name, row, null)), new RvtCatalogType("bad", null, refused)], null,
            new FamilyData
            {
                Types = types, Records = family.Records, Elements = family.Elements, ElementRecordsRead = family.ElementRecordsRead,
            },
            [.. rows.Select((_, at) => at + 2), -1]);
        return info;
    }

    [Fact]
    public void TheTypesOfACatalogueAreListedApartFromTheStoredOnes()
    {
        var result = Scene(Catalogued(Type("B", 4), Type("C", 5)));

        Assert.Equal(2, result.FamilyTypes!.Types.Count);
        var stored = Assert.Single(result.FamilyTypes.Geometries);
        var catalog = result.CatalogTypes!;
        Assert.Equal(["B", "C", "bad"], catalog.Types.Select(type => type.Name));
        Assert.Equal(2, catalog.Geometries.Count);
        Assert.Equal(catalog.Geometries.Select(geometry => geometry.Id).Order(),
            Enumerable.Range((int)stored.Id + 1, 2));
        Assert.Null(catalog.Types[0].Refusal);
        Assert.NotEmpty(catalog.Types[0].Instances!);
        Assert.Equal("catalog-value", catalog.Types[2].Refusal!.Code);
        Assert.Null(catalog.Types[2].Instances);
        Assert.Empty(catalog.Types[2].Parameters);
    }

    [Fact]
    public void TheProgramOfACatalogueNumbersItsRows()
    {
        var document = RvtDocument.FromInfo(Catalogued(Type("B", 4)));

        var result = RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "family.rfa", FamilyTypeProgram = true });

        Assert.NotNull(result.CatalogTypes!.Program!.Data);
        Assert.Null(result.CatalogTypes.Types[0].Instances);
        Assert.Equal("catalog-value", result.CatalogTypes.Types[1].Refusal!.Code);

        // Without a row that was read there is nothing to compute.
        document.RawData.FamilyCatalog = document.RawData.FamilyCatalog! with { Data = null };
        var none = ElementMeshes.BuildCatalogTypeProgram(document, [1], 1);
        Assert.Null(none.Data);
        Assert.Equal("catalog-value", none.Refusal!.Code);
    }

    // The scene holds no element of the meshes it is read from: the row shows the extrusion, which the scene leaves out. The
    // row keeps it as an element of its own, and the scene does not gain it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACatalogueRowShowsAnElementTheSceneLeavesOut(bool program)
    {
        var document = RvtDocument.FromInfo(Catalogued(Type("B", 4)));

        var result = RvtSceneReader.Read(document, new MeshSet { Elements = [] },
            new RvtSceneOptions { ModelKey = "family.rfa", FamilyTypeProgram = program });

        var row = result.CatalogTypes!.Types[0];
        var element = Assert.Single(result.CatalogTypes.Elements);
        Assert.Equal(SyntheticFamily.Extrusion, element.Id);
        Assert.DoesNotContain(result.Document.Elements, scene => scene.Id == SyntheticFamily.Extrusion);
        Assert.DoesNotContain(result.Document.Instances, instance => instance.ElementId == SyntheticFamily.Extrusion);
        Assert.Null(row.Refusal);
        if (program)
        {
            Assert.NotNull(result.CatalogTypes.Program!.Data);
            Assert.Null(row.Instances);
        }
        else
        {
            Assert.All(row.Instances!, instance => Assert.Equal(SyntheticFamily.Extrusion, instance.ElementId));
            Assert.NotEmpty(row.Instances!);
        }
    }

    [Fact]
    public void EqualTypesShareGeometry()
    {
        var result = Scene(Computed([Type("A", 3), Type("B", 4), Type("D", 4), Type("E", 3)]));

        var types = result.FamilyTypes!.Types;
        Assert.Equal(types[1].Instances!.Select(i => i.GeometryId), types[2].Instances!.Select(i => i.GeometryId));
        Assert.Single(result.FamilyTypes.Geometries);
        // The shape of the saved type is the geometry the scene already holds.
        Assert.Equal(result.Document.Instances.Select(i => i.GeometryId), types[3].Instances!.Select(i => i.GeometryId));
    }

    [Fact]
    public void VisibilityFollowsTheType()
    {
        var records = SyntheticFamily.Leaf() with { Associations = [Visibility(Extrusion)] };

        var result = Scene(Computed([Type("A", 3, YesNo(false)), Type("B", 3, YesNo(true))], records, hidden: [Extrusion]));

        Assert.Single(result.Document.Elements);
        Assert.Empty(result.Document.Instances);
        var b = result.FamilyTypes!.Types[1];
        Assert.Null(b.Refusal);
        Assert.Equal(Extrusion, Assert.Single(b.Instances!).ElementId);
    }

    [Fact]
    public void AHiddenFormDoesNotBlockAType()
    {
        var records = WithAFreeForm() with { Associations = [Visibility(Free)] };

        var types = Scene(Computed([Type("A", 3, YesNo(true)), Type("B", 4, YesNo(false)), Type("C", 4, YesNo(true))],
            records)).FamilyTypes!.Types;

        Assert.Null(types[1].Refusal);
        Assert.Equal(Extrusion, Assert.Single(types[1].Instances!).ElementId);
        // The form no relation names stays as drawn when the type shows it.
        Assert.Null(types[2].Refusal);
        Assert.Equal(2, types[2].Instances!.Count);
    }

    // An instance of a loaded family that is not computed and that the file stores no faces for: a type that hides it draws
    // nothing of it, so only the types that show it are refused. One the saved type shows cannot be left out of any type.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstanceThatIsNotComputedRefusesOnlyTheTypesThatShowIt(bool shownWhenSaved)
    {
        const int Sign = 60, SignSymbol = 61;
        var records = SyntheticFamily.Leaf() with
        {
            Instances = [new FamilyInstanceRecord(Sign, SignSymbol, SignSymbol, [1.5, 0.25, 2], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                -1, Shown: true)],
            Symbols = [new FamilySymbolRecord(SignSymbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            Associations = [Visibility(Sign)],
        };
        var info = Computed([Type("A", 3, YesNo(shownWhenSaved)), Type("B", 4, YesNo(false)), Type("C", 4, YesNo(true))],
            records, others: new FamilyElementFacts(Sign, "FamilyInstance", true, true, false, true, !shownWhenSaved));
        // A loaded family whose records are not read is not computed.
        var loaded = new FamilyData { Elements = [], Types = Types(0, "a", "b") };
        info.Family = new FamilyData
        {
            Elements = info.Family!.Elements, Types = info.Family.Types, Records = info.Family.Records,
            Nested = [new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long>()), loaded,
                new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []))],
        };
        var document = RvtDocument.FromInfo(info);

        var hides = ElementMeshes.ComputeFamilyType(document, 1);
        var shows = ElementMeshes.ComputeFamilyType(document, 2);

        Assert.Equal("unrecognized-reference", shows.Refusal!.Code);
        Assert.Contains("records are not read", shows.Refusal.Detail);
        if (shownWhenSaved)
        {
            Assert.Equal(shows.Refusal, hides.Refusal);
            return;
        }
        Assert.True(hides.Refusal == null, hides.Refusal?.Detail);
        Assert.Empty(Assert.Single(hides.Elements!, element => element.ElementId == Sign).Meshes);
        Assert.NotEmpty(Assert.Single(hides.Elements!, element => element.ElementId == Extrusion).Meshes);
    }

    [Fact]
    public void MaterialFollowsTheType()
    {
        var records = SyntheticFamily.Leaf() with
        {
            Associations = [new(Extrusion, (long)BuiltInParameter.MATERIAL_ID_PARAM, Finish)],
        };

        var result = Scene(Computed([Type("A", 3, Value(Finish, StorageType.ElementId, Material)),
            Type("B", 3, Value(Finish, StorageType.ElementId, Steel))], records));

        Assert.All(result.FamilyTypes!.Types[1].Instances!, i => Assert.Equal(Steel, i.MaterialId));
        Assert.Equal(Steel, Assert.Single(result.FamilyTypes.Materials).Id);
    }

    [Fact]
    public void APaintedFaceKeepsItsPaintInEveryType()
    {
        var records = SyntheticFamily.Leaf().WithExtrusion(e => e with { PaintedFaces = new Dictionary<int, int> { [3] = Steel } }) with
        {
            Associations = [new(Extrusion, (long)BuiltInParameter.MATERIAL_ID_PARAM, Finish)],
        };
        var concrete = Value(Finish, StorageType.ElementId, Material);

        // The side of tag 3 faces along X, and the file stores it in steel while the parameter says concrete.
        var result = Scene(Computed([Type("A", 3, concrete), Type("B", 4, concrete)], records,
            alter: faces => faces.Single(face => face.Normal[0] > 0.5).RenderStyleId = Steel));

        var wider = result.FamilyTypes!.Types[1];
        Assert.True(wider.Refusal == null, wider.Refusal?.Detail);
        Assert.Contains(wider.Instances!, instance => instance.MaterialId == Steel);
        Assert.Contains(wider.Instances!, instance => instance.MaterialId == Material);
    }

    [Fact]
    public void TheSceneHoldsNothingOfOtherTypes()
    {
        var info = Computed([Type("A", 3), Type("B", 4)]);
        var with = Scene(info);
        Assert.NotEmpty(with.FamilyTypes!.Geometries);
        info.Family = new FamilyData { Elements = info.Family!.Elements };

        Assert.Equal(SceneJson.Write(Scene(info).Document), SceneJson.Write(with.Document));
    }

    [Theory]
    [InlineData("geometry")]
    [InlineData("visibility")]
    [InlineData("shown form")]
    public void ASavedStateMismatchRefusesEveryComputedType(string difference)
    {
        var records = difference == "visibility"
            ? SyntheticFamily.Leaf() with { Associations = [Visibility(Extrusion)] } : null;
        // The saved type hides the form by its parameter, but the form is shown; or a shown form is not in the model.
        var types = new[] { "A", "B", "E" }.Select((name, i) =>
            difference == "visibility" ? Type(name, i == 1 ? 4 : 3, YesNo(false)) : Type(name, i == 1 ? 4 : 3)).ToArray();
        FamilyElementFacts[] others = difference == "shown form"
            ? [new(90, "ExtrusionElem", true, true, false, true, false)] : [];
        Action<List<GeoFace>>? alter = difference == "geometry" ? faces => faces[0].OuterVertices![0][0] += 0.01 : null;

        var computed = Scene(Computed(types, records, alter: alter, others: others)).FamilyTypes!.Types.Skip(1).ToList();

        Assert.All(computed, t => Assert.Equal("saved-state-mismatch", t.Refusal!.Code));
        Assert.All(computed, t => Assert.Null(t.Instances));
    }

    [Fact]
    public void AnIncompleteFamilyComputesNothing()
    {
        // A shown form without stored geometry leaves the saved shape incomplete.
        var result = Scene(Computed([Type("A", 3), Type("B", 4)], others: new FamilyElementFacts(90, "SweepElem", true,
            false, false, true, false)));

        Assert.Contains(result.Diagnostics, d => d.Code == "family-incomplete");
        Assert.Equal("unsupported-construct", result.FamilyTypes!.Types[1].Refusal!.Code);
    }

    [Fact]
    public void ARefusalOfTheModelIsThatOfEveryComputedType()
    {
        var info = Computed([Type("A", 3), Type("B", 4)]);
        info.Family = new FamilyData
        {
            Elements = info.Family!.Elements, Types = info.Family.Types,
            Records = info.Family.Records! with { UnsupportedContent = ["FamilyInstance 9"] },
        };

        var refusal = Scene(info).FamilyTypes!.Types[1].Refusal!;

        Assert.Equal(("unsupported-construct", "FamilyInstance 9"), (refusal.Code, refusal.Detail));
    }

    // Meshes the caller gives the scene may leave out elements, and no instance may name an element the scene lacks.
    [Fact]
    public void ATypeWithAFormTheSceneLacksIsNotShown()
    {
        var document = RvtDocument.FromInfo(Computed([Type("A", 3), Type("B", 4)]));

        var result = RvtSceneReader.Read(document, new MeshSet { Elements = [] },
            new RvtSceneOptions { ModelKey = "family.rfa" });

        var b = result.FamilyTypes!.Types[1];
        Assert.Equal("not-computed", b.Refusal!.Code);
        Assert.Contains($"{Extrusion}", b.Refusal.Detail);
        Assert.Null(b.Instances);
    }

    private static RvtSceneResult ProgramScene(RevitFileInfo info, MeshSet? meshes = null)
    {
        var document = RvtDocument.FromInfo(info);
        return RvtSceneReader.Read(document, meshes ?? ElementMeshes.Extract(document),
            new RvtSceneOptions { ModelKey = "family.rfa", FamilyTypeProgram = true });
    }

    [Fact]
    public void AProgramStandsForTheInstancesOfTheOtherTypes()
    {
        // The type without a name is not listed, so the program numbers B as the second type.
        var result = ProgramScene(Computed([Type("A", 3), Type(" ", 5), Type("B", 4)]));

        var types = result.FamilyTypes!;
        Assert.Equal(["A", "B"], types.Types.Select(type => type.Name));
        Assert.All(types.Types, type => Assert.Null(type.Instances));
        Assert.All(types.Types, type => Assert.Null(type.Refusal));
        Assert.Empty(types.Geometries);
        using var data = JsonDocument.Parse(types.Program!.Data!);
        var computed = data.RootElement.GetProperty("types");
        Assert.Equal(2, computed.GetArrayLength());
        Assert.Equal(4, computed[1].GetProperty("values").GetProperty("100").GetDouble());
    }

    [Fact]
    public void TheMaterialsOfTheProgramAreGiven()
    {
        var records = SyntheticFamily.Leaf() with
        {
            Associations = [new(Extrusion, (long)BuiltInParameter.MATERIAL_ID_PARAM, Finish)],
        };

        var types = ProgramScene(Computed([Type("A", 3, Value(Finish, StorageType.ElementId, Material)),
            Type("B", 3, Value(Finish, StorageType.ElementId, Steel))], records)).FamilyTypes!;

        Assert.Equal(Steel, Assert.Single(types.Materials).Id);
    }

    [Fact]
    public void AFamilyOfOneTypeNeedsNoProgram() => Assert.Null(ProgramScene(Computed([Type("A", 3)])).FamilyTypes!.Program);

    [Fact]
    public void ARefusalOfTheModelLeavesNoProgram()
    {
        var info = Computed([Type("A", 3), Type("B", 4)]);
        info.Family = new FamilyData
        {
            Elements = info.Family!.Elements, Types = info.Family.Types,
            Records = info.Family.Records! with { UnsupportedContent = ["FamilyInstance 9"] },
        };

        var types = ProgramScene(info).FamilyTypes!;

        Assert.Null(types.Program);
        Assert.Equal("unsupported-construct", types.Types[1].Refusal!.Code);
    }

    [Fact]
    public void AProgramIsNotGivenForASceneThatLacksAForm()
    {
        var types = ProgramScene(Computed([Type("A", 3), Type("B", 4)]), new MeshSet { Elements = [] }).FamilyTypes!;

        Assert.Null(types.Program);
        Assert.Equal("not-computed", types.Types[1].Refusal!.Code);
        Assert.Contains($"{Extrusion}", types.Types[1].Refusal!.Detail);
    }

    [Fact]
    public void ATypeThatIsNotThereCannotBeComputed()
    {
        var document = RvtDocument.FromInfo(Computed([Type("A", 3)]));

        Assert.Throws<ArgumentOutOfRangeException>(() => ElementMeshes.ComputeFamilyType(document, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ElementMeshes.ComputeFamilyType(document, -1));
    }

    private static Parameter Value(int id, StorageType storage, object value, string? spec = null, long? source = null) =>
        new(new Definition { Id = id, Name = "p" + id }) { Id = id, StorageType = storage, Value = value, SpecType = spec, NativeElementId = source };

    [Fact]
    public void ValueText()
    {
        const string Length = "autodesk.spec.aec:length-2.0.0";
        const long Wide = 5_000_000_000;
        var exact = Value(1, StorageType.Double, 3.0, Length);
        (exact.UnitSymbol, exact.ConversionFactor) = ("mm", 304.8);
        Parameter[] parameters =
        [
            exact,
            Value(2, StorageType.Double, 3.0, Length),
            Value((int)BuiltInParameter.FAMILY_WIDTH_PARAM, StorageType.Double, 3.0),
            Value((int)BuiltInParameter.INSTANCE_LENGTH_PARAM, StorageType.Double, 3.0),
            Value((int)BuiltInParameter.FAMILY_LINE_LENGTH_PARAM, StorageType.Double, 3.0),
            Value((int)BuiltInParameter.ALL_MODEL_COST, StorageType.Double, 3.0),
            Value(3, StorageType.ElementId, Material),
            Value(4, StorageType.ElementId, Material, source: Wide),
            Value(5, StorageType.ElementId, Other, source: Wide),
            Value(6, StorageType.ElementId, Other),
            Value(7, StorageType.String, "Text"),
            new() { Id = 8, StorageType = StorageType.None, Definition = new Definition { Id = 8 } },
        ];

        var values = MapTypes(new(0, [new RvtFamilyType("A", parameters)])).FamilyTypes!.Types[0].Parameters;

        Assert.Equal(["914.4 mm", "914.4 mm", "914.4 mm", "914.4 mm", "914.4 mm", null, "Concrete", "Concrete", "5000000000", null, "Text", null],
            values.Select(v => v.Text));
        Assert.Equal("p1", values[0].Name);
        Assert.Equal("8", values[^1].Name); // a parameter whose definition was not read is listed by its id
    }

    [Theory]
    [InlineData(0, new[] { "A", " " }, new[] { "A" }, 0)]
    [InlineData(1, new[] { "A", " " }, new[] { "A", " " }, 1)]
    [InlineData(1, new[] { " ", "B" }, new[] { "B" }, 0)]
    public void ABlankNamedTypeIsLeftOutUnlessSaved(int saved, string[] stored, string[] listed, int savedListed)
    {
        var types = MapTypes(Types(saved, stored)).FamilyTypes!;

        Assert.Equal(listed, types.Types.Select(t => t.Name));
        Assert.Equal(savedListed, types.SavedIndex);
    }

    [Fact]
    public void AnUnreadableTableKeepsTheSceneAndSaysSo()
    {
        var result = MapTypes(null, "The type table is broken.");

        Assert.Null(result.FamilyTypes);
        Assert.Single(result.Document.Elements);
        var mark = Assert.Single(result.Diagnostics, d => d.Code == "family-types-unreadable");
        Assert.Equal(SceneSeverity.Warning, mark.Severity);
        Assert.Contains("The type table is broken.", mark.Message);
    }

    [Fact]
    public void TheSceneIsTheSameWithAndWithoutTheTypeList()
    {
        var parameters = new[] { Value(3, StorageType.ElementId, Material) };
        var with = MapTypes(new(0, [new RvtFamilyType("A", parameters), new RvtFamilyType("B", parameters)]));
        var without = MapTypes(null);

        Assert.Equal(SceneJson.Write(without.Document), SceneJson.Write(with.Document));
        Assert.Null(without.FamilyTypes);
    }

    [Fact]
    public void AProjectNeverGetsTheMark() =>
        Assert.DoesNotContain(Map(Mesh(MeshCoverage.Partial), owner: null).Diagnostics, d => d.Code == "family-incomplete");

    [Fact]
    public void AFamilyFileThatNamesNoOwnerFamilyIsMarkedIncomplete()
    {
        // Such a file is read as a project, which leaves out family content: the scene must not look complete.
        var document = RvtDocument.FromInfo(new RevitFileInfo { IsStandaloneFamily = true });
        var meshes = ElementMeshes.Extract(document);
        Assert.Equal(["owner"], meshes.FamilyGaps);

        var result = RvtSceneReader.Read(document, meshes, new RvtSceneOptions { ModelKey = "family.rfa" });
        var mark = Assert.Single(result.Diagnostics, d => d.Code == "family-incomplete");
        Assert.Contains("owner", mark.Message);
    }
}
