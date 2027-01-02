using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family whose types differ in nothing that shapes it has the shape the file stores in every type.</summary>
public class FamilySavedShapeTests
{
    [Theory]
    [InlineData(2, new long[] { 1 }, new long[] { 2 }, new long[0], true)] // what differs is read by nothing
    [InlineData(2, new long[] { 1, 2 }, new long[] { 2 }, new long[0], false)]
    [InlineData(2, new long[0], new long[] { 2 }, new long[0], true)] // nothing differs
    [InlineData(1, new long[0], new long[0], new long[0], false)] // no other type to switch to
    [InlineData(2, new long[] { 1 }, new long[0], new long[] { 1 }, false)] // a loaded family follows what differs
    [InlineData(2, new long[] { 1 }, new long[0], new long[] { 2 }, true)]
    public void TypesShapeAlikeWhenNothingReadsWhatDiffers(int count, long[] differing, long[] used, long[] followed, bool alike) =>
        Assert.Equal(alike, ElementMeshes.ShapeAlike(Types(count, differing), Records(used, followed)));

    // A type is the shape the file stores when it has, as the saved one has it, every parameter that the family reads.
    [Theory]
    [InlineData(new long[] { 1 }, new long[] { 2 }, new long[0], true)] // what differs is read by nothing
    [InlineData(new long[] { 2 }, new long[] { 2 }, new long[0], false)]
    [InlineData(new long[] { 1 }, new long[0], new long[] { 1 }, false)] // a loaded family follows what differs
    public void ATypeIsShapedAsSavedWhenNothingReadsWhatItDiffersIn(long[] differing, long[] used, long[] followed, bool alike)
    {
        var types = Types(2, differing);
        var records = Records(used, followed);

        Assert.True(ElementMeshes.ShapedAsSaved(types, records, 0));
        Assert.Equal(alike, ElementMeshes.ShapedAsSaved(types, records, 1));
        // What the family reads is not known.
        Assert.False(ElementMeshes.ShapedAsSaved(types, records with { UsedParameters = null }, 0));
    }

    // A symbol that is not read may follow any parameter.
    [Theory]
    [InlineData(10, 10, true, true)] // the symbol is read
    [InlineData(11, 10, true, false)]
    [InlineData(10, 11, true, false)] // what its parameters are associated with is not
    [InlineData(11, 11, false, true)] // the instance draws nothing
    public void NoTypeTakesTheStoredShapeWhileASymbolOfADrawnInstanceIsNotRead(int symbol, int master, bool shown, bool alike)
    {
        var types = Types(2, []);
        var records = Records([], []) with
        {
            Instances = [new(80, symbol, master, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1, Shown: shown)],
        };

        Assert.Equal(alike, ElementMeshes.ShapeAlike(types, records));
        Assert.Equal(alike, ElementMeshes.ShapedAsSaved(types, records, 1));
    }

    // The saved type is the first one.
    private static RvtFamilyTypes Types(int count, long[] differing)
    {
        static RvtFamilyType Type(string name) => new(name, [new Parameter { Id = 1 }, new Parameter { Id = 2 }]);
        long[] all = [1, 2];
        return new(0, new[] { Type("a"), Type("b") }.Take(count).ToArray())
        {
            StoredAlike = all.Except(differing).ToHashSet(),
            AlikeSaved = [all.ToHashSet(), all.Except(differing).ToHashSet()],
        };
    }

    private static FamilyRecords Records(long[] used, long[] followed)
    {
        var symbol = new FamilySymbolRecord(10, 20, [.. followed.Select(id => new FamilyAssociation(10, 30, id))],
            new Dictionary<int, FamilyLocalPlane>());
        return new([], [], [], [], [], [], [], [], new HashSet<long>(), [], Symbols: [symbol]) { UsedParameters = used.ToHashSet() };
    }

    // What takes a material changes no shape, and neither does what shows a form; a parameter that a record also gives something
    // else is read, as is what shows an element that is not known to draw.
    [Theory]
    [InlineData(true, new long[] { 1, 2, 3 })]
    [InlineData(false, new long[] { 1 })]
    public void AParameterThatGivesOnlyMaterialsAndVisibilityIsNotReadForTheShape(bool draws, long[] drawnOnly) =>
        Assert.Equal(drawnOnly, FamilyRelationReader.DrawnOnly(
        [
            new(10, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, 1),
            new(10, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, 2),
            new(10, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 2),
            new(10, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 3),
            new(10, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, 4),
            new(10, 99, 4),
        ], draws).Order());

    // Parameter 1 shows and hides one element, which the file has shown or hidden as the saved type says. Element 10 combines
    // 14; 11 combines 15 and takes another parameter; 13 has no faces in the file; 99 is nothing that draws.
    [Theory]
    [InlineData(12, 1, false, new[] { 12 })]
    [InlineData(12, 0, true, new[] { 12 })]
    [InlineData(12, 0, false, null)] // the file does not have it as the saved type says
    [InlineData(13, 0, true, null)] // another type would show it without its faces
    [InlineData(14, 1, false, new[] { 10 })] // its combination is shown and hidden with it
    [InlineData(15, 1, false, null)] // its combination is not
    [InlineData(99, 1, false, new int[0])]
    public void AnElementIsShownAsTheTypeSaysWhereThatIsAllTheParameterDoes(int element, int saved, bool hiddenInFile,
        int[]? switched)
    {
        const long shows = 1;
        static Parameter YesNo(int id, int value) => new() { Id = id, StorageType = StorageType.Integer, Value = value };
        var types = new RvtFamilyTypes(0, [new("a", [YesNo((int)shows, saved), YesNo(2, 1)])]);
        FamilyElementFacts[] facts =
        [
            new(10, "FamilyGeomCombination", true, true, false, true, false, Members: [14]),
            new(11, "FamilyGeomCombination", true, true, false, true, false, Members: [15]),
            new(12, "ExtrusionElem", true, true, false, true, hiddenInFile),
            new(13, "ExtrusionElem", true, false, false, true, hiddenInFile),
            new(14, "ExtrusionElem", true, true, false, true, false, CombinationMember: true),
            new(15, "ExtrusionElem", true, true, false, true, false, CombinationMember: true),
        ];
        FamilyAssociation Shows(int id, long parameter) => new(id, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, parameter);
        var associations = new List<FamilyAssociation> { Shows(element, shows) };
        if (element == 14) associations.Add(Shows(10, shows));
        if (element == 15) associations.Add(Shows(11, 2));
        var records = Records([], []) with { Associations = associations };
        int[] listed = [10, 11, 12, 13];

        var switches = ElementMeshes.Switches(records, types, facts, listed.ToHashSet(),
            new HashSet<int>(hiddenInFile ? [element] : []));

        if (switched == null) Assert.Null(switches);
        else Assert.Equal(switched, switches!.Keys.Order());
    }

    // The saved type has material 7, which the faces of element 10 have; 9 is what they have without one.
    [Theory]
    [InlineData(7, 5, 10, false, true)]
    [InlineData(8, 5, 10, false, false)] // the faces do not have what the parameter gives the saved type
    [InlineData(7, 0, 10, false, false)] // the faces would not have the same without a material
    [InlineData(7, 5, 11, false, false)] // what takes the material is not drawn
    [InlineData(7, 5, 10, true, false)] // paint in the family stays whatever the parameter gives
    public void AnElementTakesTheMaterialOfTheTypeWhereThatIsWhatGivesItsFacesOne(int saved, int secondStyle, int element,
        bool painted, bool taken)
    {
        const long finish = 1;
        static int MaterialOf(GeoFace face) => face.RenderStyleId is 7 or 8 ? face.RenderStyleId.Value : face.GeometryStyle == 5 ? 9 : 0;
        static GeoFace Face(int style) => new([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7, GeometryStyle = style };
        var types = new RvtFamilyTypes(0, [new("a", [new Parameter { Id = (int)finish, StorageType = StorageType.ElementId, Value = saved }])]);
        var records = Records([], []) with
        {
            Associations = [new(element, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, finish)],
            HasPaint = painted,
        };

        var finishes = ElementMeshes.Finishes(records, types, [],
            new Dictionary<int, IReadOnlyList<GeoFace>> { [10] = [Face(5), Face(secondStyle)] }, MaterialOf);

        if (taken) Assert.Equal(finish, Assert.Single(finishes!).Value);
        else Assert.Null(finishes);
    }

    // Element 10 combines 11, which is not drawn by itself; 12 is no member of it.
    [Theory]
    [InlineData(11, 1, true)]
    [InlineData(11, 2, false)] // the combination takes its material from another parameter
    [InlineData(12, 1, false)] // no combination draws it
    public void AMemberOfACombinationIsDrawnWithTheMaterialOfTheCombination(int member, long memberParameter, bool taken)
    {
        static GeoFace Face() => new([0, 0, 0], [0, 0, 1]) { RenderStyleId = 7 };
        static Parameter Material(int id) => new() { Id = id, StorageType = StorageType.ElementId, Value = 7 };
        var types = new RvtFamilyTypes(0, [new("a", [Material(1), Material(2)])]);
        var records = Records([], []) with
        {
            Associations = [new(10, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, 1),
                new(member, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, memberParameter)],
        };
        FamilyElementFacts[] facts =
        [
            new(10, "FamilyGeomCombination", true, true, false, true, false, Members: [11]),
            new(11, "ExtrusionElem", true, true, false, true, false, CombinationMember: true),
            new(12, "ExtrusionElem", true, true, false, true, false),
        ];

        var finishes = ElementMeshes.Finishes(records, types, facts,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [10] = [Face()] }, face => face.RenderStyleId ?? 0);

        if (taken) Assert.Equal((10, 1L), Assert.Single(finishes!.Select(pair => (pair.Key, pair.Value))));
        else Assert.Null(finishes);
    }

    // 16 is a shared part of the instance 12. Whether Revit hides it with the instance is not established.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)] // the same parameter shows and hides both
    public void AnInstanceWithASharedPartIsSwitchedOnlyWithIt(bool partTakesIt, bool switched)
    {
        var types = new RvtFamilyTypes(0, [new("a", [new Parameter { Id = 1, StorageType = StorageType.Integer, Value = 1 }])]);
        FamilyElementFacts[] facts =
        [
            new(12, "FamilyInstance", true, true, false, true, false),
            new(16, "FamilyInstance", true, true, false, true, false),
        ];
        var records = Records([], []) with
        {
            Associations = [.. (partTakesIt ? new[] { 12, 16 } : [12])
                .Select(id => new FamilyAssociation(id, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 1))],
            Referrers = [new(16, "FamilyInstance", FamilyRules.SuperInstanceField, 12)],
        };

        var switches = ElementMeshes.Switches(records, types, facts, new HashSet<int> { 12, 16 }, new HashSet<int>());

        Assert.Equal(switched, switches != null);
    }

    // A box that the model refuses is the shape the file stores, in the rows of a catalogue too. A row that gives what that
    // shape cannot follow, a finish where the family holds paint or the showing of an element whose faces are not whole, is
    // refused alone: the first row of a repeated name is such a row where it differs from the saved type.
    [Theory]
    [InlineData("Finish", "Steel", "Brass")]
    [InlineData("Shown", "0", "1")]
    public void ARowTheStoredShapeCannotFollowDoesNotTakeItFromTheOthers(string column, string saved, string other)
    {
        var (document, refused) = Catalogued($",{column}##OTHER##\nunchanged,{saved}\nduplicate,{other}\nduplicate,{saved}",
            painted: true, untriangulated: 1, hiddenStyle: SavedMaterial);

        var rows = Enumerable.Range(0, 3).Select(row => ElementMeshes.ComputeCatalogType(document, row)).ToList();

        Assert.Null(rows[0].Refusal);
        Assert.Equal(12, Triangles(rows[0]));
        Assert.Equal(refused.Code, rows[1].Refusal?.Code);
        Assert.Equal("catalog-value", rows[2].Refusal?.Code);
        Assert.NotNull(ElementMeshes.BuildCatalogTypeProgram(document, [0], 1).Data);
    }

    [Fact]
    public void ARowThatChangesTheWidthDoesNotTakeTheStoredShapeFromTheOthers()
    {
        var (document, refused) = Catalogued(",Shown##OTHER##,Cap##OTHER##,Width##LENGTH##FEET\nwider,1,Steel,4\nrepainted,0,Brass,3",
            painted: false, untriangulated: 0, hiddenStyle: OtherMaterial);

        var rows = Enumerable.Range(0, 2).Select(row => ElementMeshes.ComputeCatalogType(document, row)).ToList();

        Assert.Null(rows[1].Refusal);
        Assert.Equal(12, Triangles(rows[1]));
        Assert.Equal(refused.Code, rows[0].Refusal?.Code);
    }

    internal const int SavedMaterial = 401, OtherMaterial = 402;

    // The hidden box's stored faces are Brass even though the saved parameter says Steel. A row that only shows the box can
    // use those faces; a change to its finish in a different row must not take them away.
    [Theory]
    [InlineData("repainted,0,Brass,3\nshown,1,Steel,3\nshown,0,Steel,3", 12, 24, "catalog-value")]
    [InlineData("shown,1,Steel,3\nrepainted,0,Brass,3\nshown,0,Steel,3", 24, 12, "catalog-value")]
    [InlineData("repainted,0,Brass,3\nshown,1,Steel,3\nchanged,1,Brass,3", 12, 24, "unrecognized-reference")]
    [InlineData("repainted,0,Brass,3\nshown,1,Steel,3\nchanged,1,Steel,4", 12, 24, "unrecognized-reference")]
    public void CatalogueRowsUseTheirOwnVisibilityAndFinish(string lines, int first, int second, string refusal)
    {
        var (document, _) = Catalogued(",Shown##OTHER##,Cap##OTHER##,Width##LENGTH##FEET\n" + lines,
            painted: false, untriangulated: 0, hiddenStyle: OtherMaterial);
        var rows = Enumerable.Range(0, 3).Select(row => ElementMeshes.ComputeCatalogType(document, row)).ToList();
        Assert.Equal(refusal, rows[2].Refusal?.Code);
        Assert.All(rows.Take(2), row => Assert.Null(row.Refusal));
        Assert.Equal(first, Triangles(rows[0]));
        Assert.Equal(second, Triangles(rows[1]));
        var shown = rows[first == 24 ? 0 : 1];
        Assert.Equal(12, shown.Elements!.SelectMany(element => element.Meshes)
            .Where(mesh => mesh.MaterialId == OtherMaterial).Sum(mesh => mesh.Indices.Length / 3));
    }

    private static int Triangles(RvtFamilyTypeMeshes shape) =>
        shape.Elements!.SelectMany(element => element.Meshes).Sum(mesh => mesh.Indices.Length / 3);

    // A box with a finish, and a second one the saved type hides, whose showing and cap finish are parameters; the model refuses
    // the family for a constraint of the sketch. With the document comes that refusal.
    internal static (RvtDocument Document, RvtFamilyRefusal Refused) Catalogued(string catalogue, bool painted, int untriangulated,
        int hiddenStyle)
    {
        const int hiddenBox = 51;
        const long finish = 200, shown = 201, cap = 202;
        var leaf = SyntheticFamily.Leaf();
        var model = FamilyModelBuilder.Build(leaf).Model!;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        Element Box(int id, int style, int left)
        {
            var geometry = new GeometryData { UntriangulatedFaces = left };
            geometry.Faces.AddRange(FamilyExtrusionBuilder.Faces(Assert.Single(model.Extrusions), positions, _ => style));
            return new() { Id = id, UniqueId = "box" + id, Geometry = geometry };
        }
        static Element Material(int id, string name) =>
            new() { Id = id, UniqueId = name, Name = name, CategoryId = (int)BuiltIns.BuiltInCategory.OST_Materials };
        static Parameter Value(long id, StorageType storage, object value) =>
            new() { Id = (int)id, StorageType = storage, Value = value };
        static FamilyFormulas.Row Declared(long id, StorageType storage, string name, string? spec = null) =>
            new(id, storage, null, false, default) { Name = name, SpecType = spec };

        var records = leaf with
        {
            Constraints = [.. leaf.Constraints, new(40, "VarSketchUnknownConstrObj")],
            HasPaint = painted,
            Associations = [new(SyntheticFamily.Extrusion, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, finish),
                new(hiddenBox, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, shown),
                new(hiddenBox, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, cap)],
            UsedParameters = new HashSet<long> { SyntheticFamily.Width, SyntheticFamily.Height },
        };
        var types = FamilyTypeCatalogTests.Types(new RvtFamilyType("saved",
        [
            Value(SyntheticFamily.Width, StorageType.Double, 3.0), Value(SyntheticFamily.Height, StorageType.Double, 2.0),
            Value(finish, StorageType.ElementId, SavedMaterial), Value(shown, StorageType.Integer, 0),
            Value(cap, StorageType.ElementId, SavedMaterial),
        ]));
        FamilyElementFacts[] facts =
        [
            new(SyntheticFamily.Extrusion, "ExtrusionElem", true, true, false, true, false),
            new(hiddenBox, "ExtrusionElem", true, true, false, true, true),
        ];
        var info = new RevitFileInfo { FamilyOwnerId = 5, IsStandaloneFamily = true };
        info.Elements.AddRange([Box(SyntheticFamily.Extrusion, SavedMaterial, 0), Box(hiddenBox, hiddenStyle, untriangulated),
            Material(SavedMaterial, "Steel"), Material(OtherMaterial, "Brass")]);
        info.Family = new FamilyData { Elements = facts, ElementRecordsRead = true, Types = types, Records = records };
        var formulas = new FamilyFormulas(null!, new RvtIO.Parsing.WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [SyntheticFamily.Width] = Declared(SyntheticFamily.Width, StorageType.Double, "Width", "autodesk.spec.aec:length-2.0.0"),
            [finish] = Declared(finish, StorageType.ElementId, "Finish"),
            [shown] = Declared(shown, StorageType.Integer, "Shown"),
            [cap] = Declared(cap, StorageType.ElementId, "Cap"),
        }, []);
        var (table, _) = FamilyTypeCatalog.Parse(System.Text.Encoding.UTF8.GetBytes(catalogue));
        var made = FamilyTypeCatalog.Synthesize(table!, types, formulas, info.Elements, records, id => (int)id, key => key);
        var document = RvtDocument.FromInfo(info);
        document.RawData.FamilyCatalog = FamilyTypeCatalog.Handed(made, new FamilyData
        {
            Elements = facts, ElementRecordsRead = true, Types = FamilyTypeCatalog.Extended(types, made.Added), Records = records,
        });
        return (document, FamilyModelBuilder.Build(records).Refusal!);
    }

    // The fixture has a curve no type computes, and types that differ only in what a schedule lists.
    [SkippableFact]
    public void TypesThatDifferInDataOnlyAreTheSavedShape()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/data-only-types.rfa"), new RvtReaderOptions());
        var types = document.RawData.Family!.Types!;

        var shapes = Enumerable.Range(0, types.Types.Count)
            .Select(index => ElementMeshes.ComputeFamilyType(document, index)).ToList();

        Assert.True(types.Types.Count > 1);
        Assert.All(shapes, shape => Assert.Null(shape.Refusal));
        var saved = Points(shapes[types.CurrentIndex]);
        Assert.NotEmpty(saved);
        Assert.All(shapes, shape => Assert.Equal(saved, Points(shape)));
        var drawn = ElementMeshes.Extract(document).Elements.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).ToList();
        Assert.Equal((drawn.Min(), drawn.Max()), (saved.Min(), saved.Max()));

        static List<double> Points(RvtFamilyTypeMeshes shape) =>
            shape.Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).ToList();
    }

    // The fixture's types differ in nothing that shapes it, and its model, which is built, leaves an extrusion undetermined: it
    // does not compute even the saved type.
    [SkippableFact]
    public void TypesAlikeWhoseModelDoesNotComputeTheSavedTypeAreTheSavedShape()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/alike-types-unsolved.rfa"), new RvtReaderOptions());
        var family = document.RawData.Family!;

        var shapes = Enumerable.Range(0, family.Types!.Types.Count).Select(index => ElementMeshes.ComputeFamilyType(document, index)).ToList();

        Assert.NotNull(FamilyModelBuilder.Build(family.Records!).Model);
        Assert.True(shapes.Count > 1);
        Assert.All(shapes, shape => Assert.Null(shape.Refusal));
    }

    // The fixture has an array whose count a parameter gives, and types that differ only in what nothing in it reads. An array
    // takes its count from the parameter it is labelled with (BaseArray.m_labelId), which its records name: the file holds as
    // many groups in the array as that parameter gives in the saved type.
    [SkippableFact]
    public void TypesOfAFamilyWithAnArrayThatDifferInDataOnlyAreTheSavedShape()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/array-data-only-types.rfa"), new RvtReaderOptions());
        var family = document.RawData.Family!;
        var records = family.Records!;
        var types = family.Types!;

        var label = Assert.Single(records.Referrers, referrer => referrer.Field == "BaseArray.m_labelId");
        int members = records.Referrers.Count(referrer => referrer.ClassName == "ElementGroup" && referrer.TargetId == label.RecordId
            && referrer.Field.EndsWith("GroupMembership.m_groupId", StringComparison.Ordinal));
        var shapes = Enumerable.Range(0, types.Types.Count).Select(index => ElementMeshes.ComputeFamilyType(document, index)).ToList();

        Assert.Contains(label.TargetId, records.UsedParameters!);
        Assert.True(members > 1);
        Assert.Equal(members, ElementMeshes.ValuesOf(types.Types[types.CurrentIndex])[label.TargetId]);
        Assert.True(types.Types.Count > 1);
        Assert.All(shapes, shape => Assert.Null(shape.Refusal));
        var saved = Points(shapes[types.CurrentIndex]);
        Assert.NotEmpty(saved);
        Assert.All(shapes, shape => Assert.Equal(saved, Points(shape)));

        static List<double> Points(RvtFamilyTypeMeshes shape) =>
            shape.Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).ToList();
    }

    // The fixture's types differ in their type comments, which nothing in it names but the list of the parameters that the
    // family loaded into it counts as trivial (FamilyBase.m_trivialParamIds). That list is of the loaded family's parameters,
    // which the fixture gives values only through associations: it reads none of the fixture's own.
    [SkippableFact]
    public void TheTrivialParametersOfALoadedFamilyAreNotReadByTheHost()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/array-data-only-types.rfa"), new RvtReaderOptions());
        var family = document.RawData.Family!;
        const long comments = (long)BuiltIns.BuiltInParameter.ALL_MODEL_TYPE_COMMENTS;

        Assert.DoesNotContain(comments, family.Types!.StoredAlike);
        Assert.Contains(family.Types.Types, type => type.Parameters.Any(parameter => parameter.Id == comments));
        Assert.DoesNotContain(comments, family.Records!.UsedParameters!);
    }

    // Faces read without the stored points of their circles are not cut finer: the cut can open them.
    [SkippableFact]
    public void TheSavedShapeIsCutFinerOnlyWhereItsCirclesWereReadWhole()
    {
        string path = TestFiles.FindRelative("families/data-only-types.rfa");

        Assert.Equal(Triangles(false, false), Triangles(false, true));
        Assert.True(Triangles(true, true) > Triangles(true, false));

        int Triangles(bool fine, bool smooth)
        {
            var document = RvtDocument.Open(path, new RvtReaderOptions { FineCircularEdges = fine });
            return ElementMeshes.ComputeFamilyType(document, document.FamilyTypes!.CurrentIndex, smooth).Elements!
                .SelectMany(element => element.Meshes).Sum(mesh => mesh.Indices.Length / 3);
        }
    }

    // The fixture is a beam whose types store lengths of the instance that differ. The dimension labelled with it sets the
    // length each type stores; the body of this beam is not drawn to its planes, and every type computes.
    [SkippableFact]
    public void EachTypeOfABeamGivesTheLengthOfTheInstanceTheValueItStores()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/beam-instance-length.rfa"), new RvtReaderOptions());
        var family = document.RawData.Family!;
        var model = FamilyModelBuilder.Build(family.Records!).Model!;
        var length = Assert.Single(model.Equations, equation => equation.ParameterId == -1001375);

        var lengths = family.Types!.Types.Select(type => ElementMeshes.ValuesOf(type)[-1001375]).ToList();
        var measured = family.Types.Types.Select(type => FamilySolver.Solve(model, ElementMeshes.ValuesOf(type)).Positions!)
            .Select(positions => length.Sign * length.Terms.Sum(term => term.Coefficient * positions[term.Variable])).ToList();

        Assert.Equal(2, lengths.Distinct().Count());
        Assert.Equal(lengths.Select(value => Math.Round(value, 9)), measured.Select(value => Math.Round(value, 9)));
        Assert.All(Enumerable.Range(0, lengths.Count), index => Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal));
    }

    // Its types differ in a size that a dimension gives the family, whose curve is not computed: the saved type, and any that
    // has its sizes, is the shape the file stores, and the others stay refused.
    [SkippableFact]
    public void TypesThatDifferInASizeStayRefused()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/driven-curve-types.rfa"), new RvtReaderOptions());
        var family = document.RawData.Family!;
        var types = family.Types!;

        var shapes = Enumerable.Range(0, types.Types.Count).Select(index => ElementMeshes.ComputeFamilyType(document, index)).ToList();
        var asSaved = Enumerable.Range(0, types.Types.Count)
            .Where(index => ElementMeshes.ShapedAsSaved(types, family.Records!, index)).ToList();

        Assert.Contains(types.CurrentIndex, asSaved);
        Assert.True(asSaved.Count < types.Types.Count);
        Assert.All(Enumerable.Range(0, shapes.Count),
            index => Assert.Equal(asSaved.Contains(index) ? null : "unsupported-construct", shapes[index].Refusal?.Code));
        var saved = shapes[types.CurrentIndex].Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).ToList();
        var drawn = ElementMeshes.Extract(document).Elements.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).ToList();
        Assert.Equal((drawn.Min(), drawn.Max()), (saved.Min(), saved.Max()));
    }
}
