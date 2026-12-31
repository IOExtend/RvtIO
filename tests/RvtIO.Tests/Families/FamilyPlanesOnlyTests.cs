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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnrelatedCutsAndUnlockedAlignmentsDoNotPreventSolvingPlanes(bool cut)
    {
        var shape = FamilyNested.PreparePlanes(Nested(3, records => cut ? records with
        {
            Instances = [new(80, 81, 81, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1, Shown: true)],
            CutForms = new Dictionary<int, IReadOnlyList<int>> { [SyntheticFamily.Extrusion] = [80] },
        } : records with
        {
            Planes = [.. records.Planes, records.Planes.Single(p => p.ElementId == 1) with { ElementId = 80 }],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(90, 0, (1, 0, -1), (80, 0, -1))
                with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] }],
        }));

        Assert.NotNull(shape);
        var positions = FamilySolver.Solve(shape.Model, new Dictionary<long, double> { [Width] = 5, [Height] = 2 },
            asked: [.. shape.Model.Places.Values]).Positions;
        Assert.NotNull(positions);
        Assert.Equal(5, positions[shape.Model.Places[(3, 0)]] - positions[shape.Model.Places[(2, 0)]], 9);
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

    // The formula references are source ids, while the labels hold document-local keys: a reporting source id must be matched
    // through its local key, whatever its width.
    [Theory]
    [InlineData(8589934592L, true)]
    [InlineData(7L, false)]
    public void AWideSourceIdReportingParameterMeasuresItsLocalKey(long source, bool mapped)
    {
        var walk = new WideBlockWalker.Walk();
        var formulas = new FamilyFormulas(null!, walk, new Dictionary<long, FamilyFormulas.Row>
        {
            [source] = new(source, StorageType.Double, null, true, new(3)),
        }, []);
        var records = SyntheticFamily.Leaf() with
        {
            Dimensions = [.. SyntheticFamily.Leaf().Dimensions.Select(d => d.Id == 21 ? d with { ParameterIds = [Width] } : d)],
        };

        // Only a source id that maps to the label's local key measures it.
        var kept = FamilyRelationReader.WithoutMeasuring(records, formulas, id => id == source && mapped ? Width : id);

        Assert.Equal(!mapped, kept.Dimensions.Any(dimension => dimension.Id == 21));
    }


    [Fact]
    public void AReportingParameterWithoutALocalKeyHoldsNothingToDrop()
    {
        var formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [8589934592L] = new(8589934592L, StorageType.Double, null, true, new(3)),
        }, []);
        var records = SyntheticFamily.Leaf();

        var kept = FamilyRelationReader.WithoutMeasuring(records, formulas, _ => null);

        Assert.Equal(records.Dimensions.Count, kept.Dimensions.Count);
    }

    [Theory]
    [InlineData(FamilyRules.UnlockedSegmentFlag, true)]
    [InlineData(FamilyRules.LockedSegmentFlag, false)]
    public void AnUnlockedRadiusLabelledWithAReportingParameterHoldsNothing(long segmentFlags, bool dropped)
    {
        var records = SyntheticFamily.Leaf() with
        {
            RadialDimensions = [new(60, new(166, 0, 0), Width, 1.25, 0, segmentFlags, false, -1)],
        };

        var kept = FamilyRelationReader.WithoutMeasuring(records, Formulas(reporting: true));

        Assert.Equal(dropped, kept.RadialDimensions!.Count == 0);
    }

    [Fact]
    public void AnUnlockedRadiusLabelledWithAReadParameterIsKept()
    {
        var records = SyntheticFamily.Leaf() with
        {
            RadialDimensions = [new(60, new(166, 0, 0), Width, 1.25, 0, FamilyRules.UnlockedSegmentFlag, false, -1)],
        };

        var kept = FamilyRelationReader.WithoutMeasuring(records, Formulas(reporting: true, read: true));

        Assert.Single(kept.RadialDimensions!);
    }

    [Fact]
    public void AnAngularDimensionOfSeveralSegmentsIsDroppedOnlyWhenAllItsSegmentsHoldNothing()
    {
        var refs = new[] { new FamilyReference(166, 0, 0), new FamilyReference(166, 0, 1) };
        var records = SyntheticFamily.Leaf() with
        {
            AngularDimensions =
            [
                new(193, refs, Width, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(193, refs, Width, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(194, refs, Width, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(194, refs, -1, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false),
            ],
        };

        var kept = FamilyRelationReader.WithoutMeasuring(records, Formulas(reporting: true));

        Assert.Equal(new[] { 194, 194 }, kept.AngularDimensions!.Select(angular => angular.Id).ToArray());
    }

    // What a dropped dimension refers to is no relation either: the sketch builds and solves as if it were not drawn, whether
    // or not the dimension is drawn in that sketch.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMeasuringAngleLeavesNothingTheBuilderRefuses(bool inSketch)
    {
        const long Angle = 103;
        const string Witness = "GeomSegInPlaneRef.GeomRef.m_elemId";
        var formulas = new FamilyFormulas(null!, new WideBlockWalker.Walk(), new Dictionary<long, FamilyFormulas.Row>
        {
            [Angle] = new(Angle, StorageType.Double, null, true, new(Math.PI / 2)),
        }, []);
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            AngularDimensions = [new(60, [new(41, 0, -1), new(42, 0, -1)], Angle, Math.PI / 2, 12, FamilyRules.UnlockedSegmentFlag, false)],
            Referrers =
            [
                .. leaf.Referrers, new(60, "AngularDim", Witness, 41), new(60, "AngularDim", Witness, 42),
                .. inSketch ? new[] { new FamilyReferrer(60, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 40) } : [],
            ],
        };

        var (model, refusal) = FamilyModelBuilder.Build(FamilyRelationReader.WithoutMeasuring(records, formulas));

        Assert.True(refusal is null, refusal?.Detail);
        Assert.Null(FamilySolver.Solve(model!, new Dictionary<long, double> { [Width] = 5, [Height] = 2 }).Refusal);
    }

    // A dropped dimension of any kind keeps only its family, by which a group tells what its member is.
    [Fact]
    public void ADroppedDimensionKeepsOnlyTheReferenceToItsFamily()
    {
        const string Witness = "GeomSegInPlaneRef.GeomRef.m_elemId", Family = "Element.m_famId";
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            RadialDimensions = [new(60, new(166, 0, 0), Width, 1.25, 0, FamilyRules.UnlockedSegmentFlag, false, -1)],
            Referrers =
            [
                .. leaf.Referrers, new(21, "LinearDimString", Witness, 2), new(21, "LinearDimString", Family, 900),
                new(60, "RadialDim", Witness, 166), new(60, "RadialDim", Family, 900),
            ],
        };

        var kept = FamilyRelationReader.WithoutMeasuring(records, Formulas(reporting: true));

        Assert.Equal(Family, Assert.Single(kept.Referrers, referrer => referrer.RecordId == 21).Field);
        Assert.Equal(Family, Assert.Single(kept.Referrers, referrer => referrer.RecordId == 60).Field);
        Assert.Equal(records.Referrers.Count - 2, kept.Referrers.Count);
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
