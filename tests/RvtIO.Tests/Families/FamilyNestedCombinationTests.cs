using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

// A family loaded into another whose forms are a solid cut by a void of its own (a combination): the instance is the cut of the
// loaded family at the values the host gives it, drawn in the one material the file stores for the instance.
public class FamilyNestedCombinationTests
{
    private const int Instance = 80, SymbolId = 81, Concrete = 30, Steel = 31;
    private const int Solid = 150, Void = 152, Combination = 160;
    private const long Width = 100, Height = 101, Radius = 110, RadiusOfInstance = 555;
    private static readonly double[] Origin = [1.5, 0.25, 2];
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    [Fact]
    public void ACutOfTheLoadedFamilyIsComputedForTheWidthTheHostGives()
    {
        var document = Host(Type(3), Type(5), Type(4));

        foreach (var (type, width) in new[] { (0, 3.0), (1, 5.0), (2, 4.0) })
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
            var meshes = Assert.Single(computed.Elements!, element => element.ElementId == Instance).Meshes;
            var corners = meshes.SelectMany(mesh => mesh.Positions.Chunk(3)).ToList();
            Assert.Equal(width, corners.Max(corner => corner[0]) - corners.Min(corner => corner[0]), 9);
            // The void is the quarter of the box from the centre to its right and back sides, from the height 1 up: its floor
            // reaches the right side of the box, wherever that is.
            Assert.Contains(corners, corner => Math.Abs(corner[2] - (Origin[2] + 1)) < 1e-9 && Math.Abs(corner[0] - (Origin[0] + width / 2)) < 1e-9);
            Assert.DoesNotContain(corners, corner => corner[0] > Origin[0] + width / 2 + 1e-9);
            Assert.All(meshes, mesh => Assert.Equal(Concrete, mesh.MaterialId));
        }
    }

    // A void the combination of the loaded family says does not cut the solid takes nothing off it.
    [Fact]
    public void AVoidThatSparesTheSolidOfTheLoadedFamilyLeavesItWhole()
    {
        var computed = ElementMeshes.ComputeFamilyType(Host(true, Type(3), Type(5)), 1);

        Assert.True(computed.Refusal == null, computed.Refusal?.Detail);
        var meshes = Assert.Single(computed.Elements!, element => element.ElementId == Instance).Meshes;
        // The whole box, 5 by 1 by 2.
        Assert.Equal(10, meshes.Sum(mesh => FamilyTypeProgramTests.DrawnVolume(mesh.Positions, mesh.Indices)), 9);
    }

    // The shape the file stores for the instance is what the loaded family builds at the saved type: faces of the box that the
    // void was to cut are not.
    [Fact]
    public void AnInstanceThatTheFileStoresUncutIsNotComputed()
    {
        var document = Host(Type(3), Type(5));
        var stored = document.GetElement(Instance)!.Geometry!.Faces;
        stored.Clear();
        stored.AddRange(Placed(CutterBox(3, 2)));

        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    // The planes of curved faces are not compared, so where the file has them it is their corners and the drawn cut that tell: a
    // corner of the file off the cut, and a part of the cut that the file does not have.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnInstanceWhoseCurvedFacesAreNotThoseOfTheDrawnCutIsNotComputed(bool more)
    {
        var document = Host(Type(3), Type(5));
        var stored = document.GetElement(Instance)!.Geometry!.Faces;
        foreach (var face in stored) face.CurvedSurface = true;
        Assert.Null(ElementMeshes.ComputeFamilyType(document, 1).Refusal);

        document = Host(Type(3), Type(5));
        stored = document.GetElement(Instance)!.Geometry!.Faces;
        if (!more)
        {
            stored.Clear();
            // The part below the void: its corners are all on the cut.
            stored.AddRange(Placed(CutterBox(3, 1)));
        }
        else stored.AddRange(Placed([new([0, 0, 3], [0, 0, 1]) { OuterVertices = [[0, 0, 3], [0.1, 0, 3], [0, 0.1, 3]] }]));
        foreach (var face in stored) face.CurvedSurface = true;

        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    // One material for the whole shape: a combination is stored as one shape, and its faces are not told apart.
    [Fact]
    public void AnInstanceWhoseFacesTakeTwoMaterialsIsNotComputed()
    {
        var document = Host(Type(3), Type(5));
        document.GetElement(Instance)!.Geometry!.Faces[0].RenderStyleId = Steel;

        Assert.Equal("saved-state-mismatch", ElementMeshes.ComputeFamilyType(document, 1).Refusal?.Code);
    }

    // A revolution cut by a sweep: forms of any kind are joined, the solids of one combination shown and given a material by one
    // parameter each, and a form that no combination holds is drawn as it is.
    [Fact]
    public void ARevolutionCutByASweepIsJoined()
    {
        var (model, records) = Forms();

        Assert.Null(FamilyNested.JoinedOnly(model, records));
        var joining = Assert.Single(FamilyNested.Joining(Solution(model)));
        Assert.Equal([Rotor, Cutter], joining.Members);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ASolidThatAParameterShowsOrGivesAMaterialIsJoined(bool shows, bool finished)
    {
        var (model, records) = Forms(solid: form => form with
            { VisibilityParameterId = shows ? 301 : null, MaterialParameterId = finished ? 302 : null });

        Assert.Null(FamilyNested.JoinedOnly(model, records));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AVoidThatAParameterShowsOrGivesAMaterialIsNotJoined(bool shows, bool finished)
    {
        var (model, records) = Forms(hole: form => form with
            { VisibilityParameterId = shows ? 301 : null, MaterialParameterId = finished ? 302 : null });

        Assert.Equal("its combinations", FamilyNested.JoinedOnly(model, records));
    }

    // Two solids of one combination that no one parameter shows are shown apart, which the join does not tell.
    [Fact]
    public void SolidsOfOneCombinationThatDifferInTheirParametersAreNotJoined()
    {
        var (model, records) = Forms(solid: form => form with { VisibilityParameterId = 301 }, second: true);

        Assert.Equal("its combinations", FamilyNested.JoinedOnly(model, records));
    }

    [Fact]
    public void AFormBesideTheCombinationIsDrawnAsItIs()
    {
        var (model, records) = Forms(beside: true);

        Assert.Null(FamilyNested.JoinedOnly(model, records));
        var joining = Assert.Single(FamilyNested.Joining(Solution(model)));
        Assert.DoesNotContain(Beside, joining.Members);
    }

    // A combination of solids only is joined as one shape too.
    [Fact]
    public void ACombinationWithoutVoidsIsJoined()
    {
        var (model, records) = Forms(voidless: true);

        Assert.Null(FamilyNested.JoinedOnly(model, records));
        Assert.Single(FamilyNested.Joining(Solution(model)));
    }

    // A form that no type draws is a member the types cannot show, which the join does not read.
    [Fact]
    public void AFormNoTypeDrawsIsNotJoined()
    {
        var (model, records) = Forms();

        Assert.Equal("its combinations", FamilyNested.JoinedOnly(
            model with { UnseenRevolutions = [model.Revolutions[0] with { ElementId = 400 }] }, records));
    }

    // Which faces take a material, or a paint, is not read of a loaded family; whether a void cuts is: the instance is solved for the
    // values of its type, which leave out a void that does not cut (ElementMeshes.ShownModel).
    [Fact]
    public void ACombinationWhoseMaterialsAParameterGivesIsNotJoined()
    {
        var (model, records) = Forms();

        Assert.Null(FamilyNested.JoinedOnly(
            model with { VoidCutParameters = new Dictionary<int, long> { [Cutter] = 301 } }, records));
        Assert.Equal("its combinations", FamilyNested.JoinedOnly(model with { FaceMaterialParameters = [301] }, records));
        Assert.Equal("its combinations", FamilyNested.JoinedOnly(model, records with { HasPaint = true }));
    }

    private const int Rotor = 90, Cutter = 95, Beside = 96, Other = 97, Union = 99;

    private static NestedSolution Solution(FamilyModel model) => new(new NestedShape
    {
        Link = new(999, 1, 5, new Dictionary<long, long>()), Model = model,
        Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []), TypeValues = new Dictionary<long, double>(),
    }, [], [0, 0, 0]) { Shown = model };

    /// <summary>The cylinder (a revolution) cut by the sweep, as the forms of a loaded family; the sweep is a void unless
    /// <paramref name="voidless"/>, and a second solid joins the cylinder when <paramref name="second"/>.</summary>
    private static (FamilyModel Model, FamilyRecords Records) Forms(Func<FamilyRevolution, FamilyRevolution>? solid = null,
        Func<FamilySweep, FamilySweep>? hole = null, bool beside = false, bool voidless = false, bool second = false)
    {
        var records = FamilyNestedFormTests.Cylinder();
        var rotor = FamilyModelBuilder.Build(records).Model!.Revolutions[0] with { ElementId = Rotor };
        var sweep = FamilyModelBuilder.Build(FamilyNestedFormTests.Sweep()).Model!.Sweeps[0] with { ElementId = Cutter };
        var revolutions = new List<FamilyRevolution> { solid?.Invoke(rotor) ?? rotor };
        if (beside) revolutions.Add(rotor with { ElementId = Beside });
        if (second) revolutions.Add(rotor with { ElementId = Other });
        var members = new List<int> { Rotor, Cutter };
        if (second) members.Add(Other);
        var model = new FamilyModel([], [], [])
        {
            Revolutions = revolutions, Sweeps = [hole?.Invoke(sweep) ?? sweep],
            Combinations = [new FamilyCombination(Union, voidless ? [Rotor] : members) { Voids = voidless ? [] : [Cutter] }],
        };
        return (model, records);
    }

    private static Parameter Number(long id, double value) => new() { Id = (int)id, StorageType = StorageType.Double, Value = value };

    internal static RvtFamilyType Type(double radius) =>
        new($"{radius}", [Number(Width, 3), Number(Height, 2), Number(Radius, radius)]);

    // The box of the loaded family cut by nothing: 1 deep, centred on the origin.
    private static List<GeoFace> CutterBox(double width, double height) =>
        CutterWorld.Box(-width / 2, -0.5, 0, width / 2, 0.5, height);

    private static List<GeoFace> Placed(IEnumerable<GeoFace> faces) => [.. faces.Select(face =>
    {
        List<double[]> Moved(List<double[]> ring) => [.. ring.Select(point => point.Zip(Origin, (p, o) => p + o).ToArray())];
        var outer = Moved(face.OuterVertices!);
        return new GeoFace(outer[0], face.Normal) { OuterVertices = outer, RenderStyleId = Concrete };
    })];

    /// <summary>The loaded family: the cut of CutRecords, its forms numbered apart from those of the host.</summary>
    internal static FamilyRecords Loaded(bool spared = false)
    {
        var cut = FamilyCombinationTests.CutRecords(constrainedVoid: true, savedHidden: false);
        int Map(int id) => id switch { SyntheticFamily.Extrusion => Solid, 52 => Void, 60 => Combination, _ => id };
        return cut with
        {
            Extrusions = [.. cut.Extrusions.Select(form => form with { Id = Map(form.Id) })],
            Dimensions = [.. cut.Dimensions.Select(dimension => dimension with
            {
                References = [.. dimension.References.Select(reference => reference with { ElementId = Map(reference.ElementId) })],
            })],
            Referrers = [.. cut.Referrers.Select(referrer => referrer with { RecordId = Map(referrer.RecordId), TargetId = Map(referrer.TargetId) })],
            Combinations = [new(Combination, [Solid, Void], Voids: [Void], Spared: spared ? [(Solid, Void)] : [])],
            Associations = [],
        };
    }

    /// <summary>The host of the box with an instance of the loaded family, whose width the type gives; the file stores the first type.</summary>
    internal static RvtDocument Host(params RvtFamilyType[] types) => Host(false, types);

    internal static RvtDocument Host(bool spared, params RvtFamilyType[] types)
    {
        var loaded = Loaded(spared);
        var (nestedModel, refusal) = FamilyModelBuilder.Build(loaded);
        Assert.Null(refusal);
        var leaf = SyntheticFamily.Leaf();
        var host = leaf with
        {
            Instances = [new FamilyInstanceRecord(Instance, SymbolId, SymbolId, Origin, Identity, -1, Shown: true)],
            Symbols = [new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            Associations = [.. leaf.Associations, new(Instance, RadiusOfInstance, Radius)],
        };
        var (model, hostRefusal) = FamilyModelBuilder.Build(host);
        Assert.Null(hostRefusal);
        var positions = model!.Variables.Select(variable => variable.Stored).ToArray();
        var extrusion = Assert.Single(model.Extrusions);

        var nestedPositions = nestedModel!.Variables.Select(variable => variable.Stored).ToArray();
        var cutting = nestedModel.Combinations.Single();
        var joined = FamilyCombine.Join(
            [.. cutting.Members.Except(cutting.Voids).Select(id => FamilyExtrusionBuilder.Faces(
                nestedModel.Extrusions.Single(form => form.ElementId == id), nestedPositions, _ => 0, allOut: true))],
            [.. cutting.Voids.Select(id => FamilyCombine.Shape(nestedModel, id, nestedPositions, 0))], _ => 0, spared ? [(0, 0)] : [])!;

        var info = new RevitFileInfo { FamilyOwnerId = 1, IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = Concrete, Name = "Concrete", CategoryId = (int)BuiltInCategory.OST_Materials });
        info.Elements.Add(new Element { Id = Steel, Name = "Steel", CategoryId = (int)BuiltInCategory.OST_Materials });
        void Hold(int id, List<GeoFace> faces)
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(faces);
            info.Elements.Add(new Element { Id = id, UniqueId = "x" + id, Geometry = geometry });
        }
        Hold(extrusion.ElementId, FamilyExtrusionBuilder.Faces(extrusion, positions, _ => 0));
        Hold(Instance, Placed(joined));
        foreach (var form in nestedModel.Extrusions)
            Hold(form.ElementId, FamilyExtrusionBuilder.Faces(form, nestedPositions, _ => 0));
        Hold(Combination, [.. joined.Select(face => new GeoFace(face.OuterVertices![0], face.Normal) { OuterVertices = face.OuterVertices })]);

        var rows = new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, false, new(3)),
            [Height] = new(Height, StorageType.Double, null, false, new(2)),
        };
        var nested = new NestedFamilyData(
            new LoadedFamily(999, 1, 5, new Dictionary<long, long> { [RadiusOfInstance] = Width }),
            new FamilyData
            {
                Elements =
                [
                    new(Solid, "ExtrusionElem", true, true, false, true, false, CombinationMember: true),
                    new(Void, "ExtrusionElem", true, true, true, true, false, CombinationMember: true),
                    new(Combination, "FamilyGeomCombination", true, true, false, true, false, Members: [Solid, Void]),
                ],
                ElementRecordsRead = true,
                Types = new(0, [new("loaded", [Number(Width, 3), Number(Height, 2)])]),
                Records = loaded,
            },
            new FamilyFormulas(null!, null!, rows, []));
        info.Family = new FamilyData
        {
            Elements =
            [
                new(extrusion.ElementId, "ExtrusionElem", true, true, false, true, false),
                new(Instance, "FamilyInstance", true, true, false, true, false),
            ],
            Types = new(0, types), Records = host, Nested = [nested],
        };
        return RvtDocument.FromInfo(info);
    }
}
