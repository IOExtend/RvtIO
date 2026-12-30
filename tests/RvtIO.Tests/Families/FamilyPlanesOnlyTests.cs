using RvtIO.Families;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyPlanesOnlyTests
{
    private const long Loaded = 999, Width = SyntheticFamily.Width, Height = SyntheticFamily.Height, BuiltIn = -1001300;

    private static FamilyFormulas Formulas(bool reporting = false, bool read = false)
    {
        var walk = new WideBlockWalker.Walk();
        if (read) walk.Captures.Add(new("formula-reference", default, Width, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        return new(null!, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [Width] = new(Width, StorageType.Double, null, reporting, new(3)),
            [Height] = new(Height, StorageType.Double, null, false, new(2)),
        }, []);
    }

    private static FamilyRecords Pinned(FamilyRecords records) =>
        records with { Planes = [.. records.Planes.Select(plane => plane.ElementId is 1 or 4 or 7 ? plane with { Pinned = true } : plane)] };

    private static NestedFamilyData Nested(double width, Func<FamilyRecords, FamilyRecords>? change = null)
    {
        static Parameter Number(long id, double value) => new() { Id = (int)id, StorageType = StorageType.Double, Value = value };
        var data = new FamilyData
        {
            Elements = [], Records = (change ?? (records => records))(Pinned(SyntheticFamily.Leaf())),
            Types = new(0, [new RvtFamilyType("t", [Number(Width, width), Number(Height, 2), Number(BuiltIn, 7)])]),
        };
        return new NestedFamilyData(new LoadedFamily(Loaded, 1, 5, new Dictionary<long, long>()), data, Formulas());
    }

    // The forms and lines of the family are left out, and a built-in parameter is paired with itself.
    [Fact]
    public void ThePlanesOfAFamilyAreSolvedByTheRelationsAmongThemAlone()
    {
        var shape = FamilyNested.PreparePlanes(Nested(3));

        Assert.True(shape!.PlanesOnly);
        Assert.Empty(shape.Model.Extrusions);
        Assert.Equal(BuiltIn, shape.Link.HostToNested[BuiltIn]);
    }

    [Fact]
    public void PlanesThatTheSavedTypeDoesNotPutWhereTheyAreStoredAreNotTaken() =>
        Assert.Null(FamilyNested.PreparePlanes(Nested(4)));

    // Which of two planes that nothing holds stays is a guess without the other relations of the family.
    [Fact]
    public void PlanesAnAnchorWouldHaveToBeChosenForAreNotTaken() =>
        Assert.Null(FamilyNested.PreparePlanes(Nested(3, records => records with
        {
            Planes = [.. records.Planes, new(80, "RefPlane", 12, [4, 0, 0], [1, 0, 0]), new(81, "RefPlane", 12, [5, 0, 0], [1, 0, 0])],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(90, 0, (80, 0, -1), (81, 0, -1)) with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] }],
        })));

    // A centre plane that nothing pins may be moved by a relation that was left out: its name does not anchor it here.
    [Fact]
    public void PlanesMeasuredFromAnAnchorThatIsNotPinnedAreNotTaken() =>
        Assert.Null(FamilyNested.PreparePlanes(Nested(3, records => records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == 1 ? plane with { Pinned = false } : plane)],
        })));

    // An unlocked dimension yields to the relations of lines, which are left out: what it alone places is left open.
    [Fact]
    public void APlaneThatOnlyAnUnlockedDimensionPlacesIsNotTaken() =>
        Assert.Null(FamilyNested.PreparePlanes(Nested(3, records => records with
        {
            Planes = [.. records.Planes, new(80, "RefPlane", 12, [4, 0, 0], [1, 0, 0])],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Linear(90, 0, 8, [(3, 0, -1), (80, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [2.5])],
        })));

    // As for the whole family: a formula is calculated with the text of the current type.
    [Theory]
    [InlineData("a", true)]
    [InlineData("b", false)]
    public void ATextAFormulaReadsMayNotDifferBetweenTheTypes(string other, bool taken)
    {
        var nested = Nested(3);
        var saved = nested.Data.Types!.Types[0];
        RvtFamilyType Named(string name, string text) =>
            new(name, [.. saved.Parameters, new() { Id = 70, StorageType = StorageType.String, Value = text }]);
        var walk = new WideBlockWalker.Walk();
        walk.Captures.Add(new("formula-reference", default, 70, 0, null, false, 0, "ParameterExpression", "formula-reference"));
        nested = new NestedFamilyData(nested.Link,
            new FamilyData { Elements = [], Records = nested.Data.Records, Types = new(0, [Named("t", "a"), Named("u", other)]) },
            new FamilyFormulas(null!, walk, new Dictionary<long, FamilyFormulas.Row>(), []));

        Assert.Equal(taken, FamilyNested.PreparePlanes(nested) != null);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    // not a reporting parameter, one a formula reads, one an element is associated with
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void ADimensionLabelledWithAReportingParameterHoldsNothing(bool reporting, bool read, bool given, bool dropped)
    {
        var records = SyntheticFamily.Leaf() with { Associations = given ? [new(50, -1002107, Width)] : [] };

        var kept = FamilyRelationReader.WithoutMeasuring(records, Formulas(reporting, read));

        Assert.Equal(dropped, !kept.Dimensions.Any(dimension => dimension.Id == 21));
        Assert.Equal(records.Dimensions.Count - (dropped ? 1 : 0), kept.Dimensions.Count);
    }

    [Fact]
    public void ALockedDimensionIsKeptWhateverItsLabel()
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = [.. leaf.Dimensions.Select(d => d.Id == 21 ? d with { SegmentFlags = [FamilyRules.LockedSegmentFlag] } : d)],
        };

        Assert.Contains(FamilyRelationReader.WithoutMeasuring(records, Formulas(reporting: true)).Dimensions, d => d.Id == 21);
    }

    // In the document of a loaded family a face whose parameter holds no material may store the one the host gives.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AFaceOfALoadedFamilyWithoutAMaterialMayStoreAny(bool loaded, bool reproduced)
    {
        var (built, _) = FamilyModelBuilder.Build(SyntheticFamily.Leaf());
        var model = built! with { Extrusions = [built.Extrusions[0] with { MaterialParameterId = 200 }] };
        var faces = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 7);
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>> { [SyntheticFamily.Extrusion] = faces };
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [200] = -1 };

        var refusal = FamilySavedState.Match(model, values, (_, _) => -1, stored, loaded: loaded).Refusal;

        Assert.Equal(reproduced, refusal == null);
    }
}
