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

        var state = FamilyNested.WithStyleOfCategory(State((Stored, null), (Undrawn, null), (OtherCategory, null), (Other, null)), records);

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

        var state = FamilyNested.WithStyleOfCategory(State((Stored, null), (WithParameter, 100L)), records);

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
        var state = FamilyNested.WithStyleOfCategory(State((Stored, null), (Undrawn, null)), records);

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

        Assert.DoesNotContain((Undrawn, FamilySweepBuilder.SideKey), FamilyNested.WithStyleOfCategory(state, records).Stored.Keys);
    }
}
