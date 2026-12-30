using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyNestedStyleTests
{
    private const int Stored = 1, Other = 2, Undrawn = 3, OtherCategory = 4, WithParameter = 5;

    private static FamilySweep Sweep(int id, long? material = null) =>
        new(id, 2, [], [], false, 0, [], material, null);

    private static GeoFace Face(int geometryStyle) =>
        new([0, 0, 0], [0, 0, 1]) { GeometryStyle = geometryStyle, NestedRenderStyleId = -1 };

    private static NestedPlacementState State(params (int Id, long? Material)[] sweeps) => new(
        new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()),
            Model = new FamilyModel([], [], []) { Sweeps = [.. sweeps.Select(item => Sweep(item.Id, item.Material))] },
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
        },
        new Dictionary<(int, FamilyFaceKey), GeoFace> { [(Stored, FamilySweepBuilder.SideKey)] = Face(77) });

    private static FamilyRecords Records(params (int Form, string Field, int Target)[] referrers) =>
        SyntheticFamily.Leaf() with { Referrers = [.. referrers.Select(item => new FamilyReferrer(item.Form, "SweepElem", item.Field, item.Target))] };

    // The faces of a sweep that the saved type does not draw are of the style the stored sweep of the same category has.
    [Fact]
    public void ASweepOfTheCategoryOfAStoredSweepTakesItsStyle()
    {
        var records = Records((Stored, "GenSweep.m_categoryId", 9), (Undrawn, "GenSweep.m_categoryId", 9),
            (OtherCategory, "GenSweep.m_categoryId", 8), (Other, "GenSweep.m_categoryId", 9), (Other, "GenSweep.m_materialId", 6));

        var state = FamilyNested.WithStyleOfCategory(State((Stored, null), (Undrawn, null), (OtherCategory, null), (Other, null)), records, null);

        Assert.Equal(77, state.Stored[(Undrawn, FamilySweepBuilder.SideKey)].GeometryStyle);
        // Another category, or the same one with a material the stored sweep does not have, is not known.
        Assert.DoesNotContain((OtherCategory, FamilySweepBuilder.SideKey), state.Stored.Keys);
        Assert.DoesNotContain((Other, FamilySweepBuilder.SideKey), state.Stored.Keys);
    }

    // A material that a parameter gives is the parameter of the form: forms with another one do not share a style.
    [Fact]
    public void ASweepWithAnotherMaterialParameterTakesNoStyle()
    {
        var records = Records((Stored, "GenSweep.m_categoryId", 9), (WithParameter, "GenSweep.m_categoryId", 9));

        var state = FamilyNested.WithStyleOfCategory(State((Stored, null), (WithParameter, 100L)), records, null);

        Assert.DoesNotContain((WithParameter, FamilySweepBuilder.SideKey), state.Stored.Keys);
    }

    [Theory]
    [InlineData(-1L, 3_000_000_001L, -1L, 3_000_000_002L, false)]
    [InlineData(-1L, 3_000_000_001L, -1L, 3_000_000_001L, true)]
    [InlineData(3_000_000_001L, -1L, 3_000_000_002L, -1L, false)]
    [InlineData(3_000_000_001L, -1L, 3_000_000_001L, -1L, true)]
    [InlineData(-1L, -1L, -1L, -1L, true)]
    [InlineData(-1L, null, -1L, null, false)]
    [InlineData(null, -1L, null, -1L, false)]
    public void SweepStyleUsesSourceIdsRatherThanUnresolvedKeys(long? storedCategory, long? storedMaterial,
        long? undrawnCategory, long? undrawnMaterial, bool matches)
    {
        static FamilySweepRecord SweepRecord(int form, long? category, long? material) =>
            new(form, 0, [], [], null, [], false, 0, [], [], [], 0, [], new Dictionary<int, FamilySideFace>())
            { CategoryId = category, MaterialId = material };

        (int Form, string Field, int Target)[] references = [
            .. new[] { (Stored, storedCategory, storedMaterial), (Undrawn, undrawnCategory, undrawnMaterial) }
                .SelectMany(sweep => new[] { (sweep.Item1, "GenSweep.m_categoryId", sweep.Item2), (sweep.Item1, "GenSweep.m_materialId", sweep.Item3) })
                .Where(reference => reference.Item3 != -1).Select(reference => (reference.Item1, reference.Item2, int.MinValue)),
        ];
        var records = Records(references) with
        {
            Sweeps = [SweepRecord(Stored, storedCategory, storedMaterial), SweepRecord(Undrawn, undrawnCategory, undrawnMaterial)],
        };
        var state = FamilyNested.WithStyleOfCategory(State((Stored, null), (Undrawn, null)), records, null);

        if (matches) Assert.Equal(77, state.Stored[(Undrawn, FamilySweepBuilder.SideKey)].GeometryStyle);
        else Assert.DoesNotContain((Undrawn, FamilySweepBuilder.SideKey), state.Stored.Keys);
    }

    // Stored sweeps of one category that disagree leave the style of the others unknown.
    [Fact]
    public void StoredSweepsOfOneCategoryThatDisagreeGiveNoStyle()
    {
        var records = Records((Stored, "GenSweep.m_categoryId", 9), (Other, "GenSweep.m_categoryId", 9), (Undrawn, "GenSweep.m_categoryId", 9));
        var state = State((Stored, null), (Other, null), (Undrawn, null));
        state = state with { Stored = new Dictionary<(int, FamilyFaceKey), GeoFace>(state.Stored) { [(Other, FamilySweepBuilder.SideKey)] = Face(78) } };

        Assert.DoesNotContain((Undrawn, FamilySweepBuilder.SideKey), FamilyNested.WithStyleOfCategory(state, records, null).Stored.Keys);
    }

    private const long Glass = 100, Frame = 101;
    private const int Builtin = -2000031;

    private static FamilyExtrusion Extrusion(int id, long? material) => new(id, [], 2, 0, 1, new Dictionary<FamilyFaceKey, int>(), material, null);

    private static FamilyExtrusionRecord ExtrusionRecord(int id, long category) =>
        new(id, 0, 0, 1, [0, 0, 0], [0, 0, 1], null, [], new Dictionary<int, FamilyProfileCurve>(), new Dictionary<int, int[]>(),
            new Dictionary<int, int[]>(), new Dictionary<int, int>())
        { CategoryId = category, MaterialId = -1 };

    private static NestedPlacementState Extrusions(IReadOnlySet<long> given, params (int Id, long? Material)[] forms) => new(
        new NestedShape
        {
            Link = new(999, 1, 5, new Dictionary<long, long>()),
            Model = new FamilyModel([], [], [.. forms.Select(item => Extrusion(item.Id, item.Material))]),
            Formulas = new FamilyFormulas(null!, null!, new Dictionary<long, FamilyFormulas.Row>(), []),
            TypeValues = new Dictionary<long, double>(),
            Matched = [.. forms.Select(item => (item.Id, FamilySweepBuilder.SideKey, Face(55)))],
        },
        new Dictionary<(int, FamilyFaceKey), GeoFace> { [(Stored, FamilySweepBuilder.SideKey)] = Face(77) })
    { Given = given };

    // An extrusion that the saved type does not draw takes the style of a stored one of its category and material parameter.
    [Fact]
    public void AnExtrusionLikeAStoredOneTakesItsStyle()
    {
        var records = SyntheticFamily.Leaf() with { Extrusions = [ExtrusionRecord(Stored, 9), ExtrusionRecord(Undrawn, 9), ExtrusionRecord(Other, 9)] };

        var state = FamilyNested.WithStyleOfCategory(Extrusions(new HashSet<long>(), (Stored, Glass), (Undrawn, Glass), (Other, Frame)), records, null);

        Assert.Equal(77, state.Stored[(Undrawn, FamilySweepBuilder.SideKey)].GeometryStyle);
        Assert.DoesNotContain((Other, FamilySweepBuilder.SideKey), state.Stored.Keys);
    }

    // A form the saved type draws keeps the face stored for it, whatever a sibling alike stores.
    [Fact]
    public void AStoredExtrusionKeepsItsOwnFace()
    {
        var records = SyntheticFamily.Leaf() with { Extrusions = [ExtrusionRecord(Stored, 9), ExtrusionRecord(Other, 9)] };
        var state = Extrusions(new HashSet<long>(), (Stored, Glass), (Other, Glass));
        var own = Face(77);
        state = state with { Stored = new Dictionary<(int, FamilyFaceKey), GeoFace>(state.Stored) { [(Other, FamilySweepBuilder.SideKey)] = own } };

        Assert.Same(own, FamilyNested.WithStyleOfCategory(state, records, null).Stored[(Other, FamilySweepBuilder.SideKey)]);
    }

    // With no such sibling the face of the loaded document serves for a built-in category that the host's style is of, and a
    // material that the host gives.
    [Theory]
    [InlineData(Builtin, Builtin, true, true)]
    [InlineData(Builtin, -2000025, true, false)]
    [InlineData(Builtin, Builtin, false, false)]
    [InlineData(9, 9, true, false)]
    [InlineData(-1, -1, true, false)]
    public void AnExtrusionOfABuiltInCategoryTakesTheDocumentsFace(int category, int styled, bool given, bool taken)
    {
        var records = SyntheticFamily.Leaf() with { Extrusions = [ExtrusionRecord(Stored, 8), ExtrusionRecord(Undrawn, category)] };
        var styles = new Dictionary<int, (int Material, int Category)> { [55] = (-1, styled) };

        var state = FamilyNested.WithStyleOfCategory(
            Extrusions(given ? new HashSet<long> { Glass } : [], (Stored, null), (Undrawn, Glass)), records, styles);

        Assert.Equal(taken, state.Stored.ContainsKey((Undrawn, FamilySweepBuilder.SideKey)));
    }

    // Paint is a material of its faces alone, in the document that stores it: a painted form neither takes a style nor gives one.
    [Theory]
    [InlineData(Undrawn)]
    [InlineData(Stored)]
    public void APaintedExtrusionNeitherTakesNorGivesAStyle(int painted)
    {
        var records = SyntheticFamily.Leaf() with
        {
            Extrusions = [.. new[] { Stored, Undrawn }.Select(id => ExtrusionRecord(id, 9) with
                { PaintedFaces = id == painted ? new Dictionary<int, int> { [1] = 5 } : null })],
        };

        var state = FamilyNested.WithStyleOfCategory(Extrusions(new HashSet<long>(), (Stored, Glass), (Undrawn, Glass)), records, null);

        Assert.DoesNotContain((Undrawn, FamilySweepBuilder.SideKey), state.Stored.Keys);
    }

    // Stored forms alike that disagree leave the style unknown: the document's face does not settle it.
    [Fact]
    public void StoredExtrusionsThatDisagreeGiveNoStyle()
    {
        var records = SyntheticFamily.Leaf() with
        {
            Extrusions = [ExtrusionRecord(Stored, Builtin), ExtrusionRecord(Other, Builtin), ExtrusionRecord(Undrawn, Builtin)],
        };
        var state = Extrusions(new HashSet<long> { Glass }, (Stored, Glass), (Other, Glass), (Undrawn, Glass));
        state = state with { Stored = new Dictionary<(int, FamilyFaceKey), GeoFace>(state.Stored) { [(Other, FamilySweepBuilder.SideKey)] = Face(78) } };
        var styles = new Dictionary<int, (int Material, int Category)> { [55] = (-1, Builtin) };

        Assert.DoesNotContain((Undrawn, FamilySweepBuilder.SideKey), FamilyNested.WithStyleOfCategory(state, records, styles).Stored.Keys);
    }
}
