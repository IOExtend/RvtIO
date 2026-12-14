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

    private static RvtFamilyTypes Types(int count, long[] differing)
    {
        static RvtFamilyType Type(string name) => new(name, [new Parameter { Id = 1 }, new Parameter { Id = 2 }]);
        return new(0, new[] { Type("a"), Type("b") }.Take(count).ToArray())
        {
            StoredAlike = new long[] { 1, 2 }.Except(differing).ToHashSet(),
        };
    }

    private static FamilyRecords Records(long[] used, long[] followed)
    {
        var symbol = new FamilySymbolRecord(10, 20, [.. followed.Select(id => new FamilyAssociation(10, 30, id))],
            new Dictionary<int, FamilyLocalPlane>());
        return new([], [], [], [], [], [], [], [], new HashSet<long>(), [], Symbols: [symbol]) { UsedParameters = used.ToHashSet() };
    }

    // What takes a material changes no shape; a parameter that a record also gives something else is read.
    [Fact]
    public void AParameterThatGivesOnlyMaterialsIsNotReadForTheShape() =>
        Assert.Equal([1], FamilyRelationReader.MaterialsOnly(
        [
            new(10, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, 1),
            new(10, (long)BuiltIns.BuiltInParameter.MATERIAL_ID_PARAM, 2),
            new(10, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 2),
        ]));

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

    // The fixture has a curve no type computes, and types that differ only in what a schedule lists.
    [SkippableFact]
    public void TypesThatDifferInDataOnlyAreTheSavedShape()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/data-only-types.rfa"), new RvtReaderOptions { R22Layout = true });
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
        var document = RvtDocument.Open(TestFiles.FindRelative("families/alike-types-unsolved.rfa"), new RvtReaderOptions { R22Layout = true });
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
        var document = RvtDocument.Open(TestFiles.FindRelative("families/array-data-only-types.rfa"), new RvtReaderOptions { R22Layout = true });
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
        var document = RvtDocument.Open(TestFiles.FindRelative("families/array-data-only-types.rfa"), new RvtReaderOptions { R22Layout = true });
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
            var document = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true, FineCircularEdges = fine });
            return ElementMeshes.ComputeFamilyType(document, document.FamilyTypes!.CurrentIndex, smooth).Elements!
                .SelectMany(element => element.Meshes).Sum(mesh => mesh.Indices.Length / 3);
        }
    }

    // The fixture is a beam whose types store lengths of the instance that differ. The dimension labelled with it sets the
    // length each type stores; the body of this beam is not drawn to its planes, and every type computes.
    [SkippableFact]
    public void EachTypeOfABeamGivesTheLengthOfTheInstanceTheValueItStores()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/beam-instance-length.rfa"), new RvtReaderOptions { R22Layout = true });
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

    // Its types differ in a size that a dimension gives the family, whose curve is not computed.
    [SkippableFact]
    public void TypesThatDifferInASizeStayRefused()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/driven-curve-types.rfa"), new RvtReaderOptions { R22Layout = true });

        Assert.All(Enumerable.Range(0, document.RawData.Family!.Types!.Types.Count),
            index => Assert.Equal("unsupported-construct", ElementMeshes.ComputeFamilyType(document, index).Refusal?.Code));
    }
}
