using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A combination of forms joins solid forms into one shape. The family draws it as that shape, or as the faces of its
/// members, whole, where the join gives none; the faces Revit stores for the joined shape are trimmed where the members overlap, and are not
/// compared one by one.</summary>
public class FamilyCombinationTests
{
    private const int Combination = 60, Extrusion = SyntheticFamily.Extrusion, Material = 40;

    private static FamilyRecords Leaf(params FamilyCombinationRecord[] combinations) =>
        SyntheticFamily.Leaf() with { Combinations = combinations };

    private static FamilyCombinationRecord Of(params int[] members) => new(Combination, members);

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    [Fact]
    public void ACombinationOfTheFormsOfTheModelIsCarriedWithItsMembers()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Leaf(Of(Extrusion)));

        Assert.Null(refusal);
        var combination = Assert.Single(model!.Combinations);
        Assert.Equal(Combination, combination.ElementId);
        Assert.Equal([Extrusion], combination.Members);
    }

    [Fact]
    public void AFamilyWithoutCombinationsHasNone() =>
        Assert.Empty(FamilyModelBuilder.Build(SyntheticFamily.Leaf()).Model!.Combinations);

    [Fact]
    public void AMemberThatIsNoSolidFormOfTheModelIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion, 99)), "unrecognized-reference", "member 99 of 60");

    [Fact]
    public void ACombinationOfNothingIsRefused() => AssertRefused(Leaf(Of()), "unsupported-construct", "combination 60");

    [Fact]
    public void AFormThatTwoCombinationsHoldIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion), new(61, [Extrusion])), "unsupported-construct", "member 50 of 61");

    private const int SecondSolid = 53, SharedVoid = 52;

    // A second solid and a void, each on the sketch of the first form.
    private static FamilyRecords WithAVoid(params FamilyCombinationRecord[] combinations)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Extrusions = [.. leaf.Extrusions, leaf.Extrusions[0] with { Id = SecondSolid }, leaf.Extrusions[0] with { Id = SharedVoid }],
            Referrers = [.. leaf.Referrers,
                new(SecondSolid, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 40),
                new(SharedVoid, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 40)],
            Combinations = combinations,
        };
    }

    private static FamilyCombinationRecord[] TwoCuts() =>
        [new(Combination, [Extrusion, SharedVoid], Voids: [SharedVoid]), new(61, [SecondSolid, SharedVoid], Voids: [SharedVoid])];

    // One void can cut the solid of each of several combinations: it belongs to each of them, a solid to one.
    [Fact]
    public void AVoidThatTwoCombinationsHoldCutsTheSolidOfEach()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithAVoid(TwoCuts()));

        Assert.Null(refusal?.Detail);
        Assert.Equal([[Extrusion, SharedVoid], [SecondSolid, SharedVoid]], model!.Combinations.Select(combination => combination.Members));
        Assert.Equal([[SharedVoid], [SharedVoid]], model.Combinations.Select(combination => combination.Voids));
    }

    [Fact]
    public void AVoidThatTwoCombinationsHoldIsJoinedIntoTheFirstOfThem()
    {
        var model = FamilyModelBuilder.Build(WithAVoid(TwoCuts())).Model!;

        Assert.Equal(new Dictionary<int, int> { [Extrusion] = Combination, [SharedVoid] = Combination, [SecondSolid] = 61 },
            ElementMeshes.CombinationOf(model));
    }

    // Whether a form cuts is the same wherever it is held.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFormThatCutsInOneCombinationAndJoinsInAnotherIsRefused(bool cutsInTheFirst) => AssertRefused(WithAVoid(
        new(Combination, [Extrusion, SharedVoid], Voids: cutsInTheFirst ? [SharedVoid] : null),
        new(61, [SecondSolid, SharedVoid], Voids: cutsInTheFirst ? null : [SharedVoid])), "unsupported-construct", "member 52 of 61");

    private static FamilyRecordReader.ElementRecord Piece(bool cutting, params long[] members) => new(
        members.Length > 0 ? "FamilyGeomCombination" : "ExtrusionElem", true, members.Length > 0, true, 1, cutting, null, false, null,
        false, false, false, members);

    // A form whose own record names the combination it belongs to.
    private static FamilyRecordReader.ElementRecord Named(bool cutting, long group) => new("ExtrusionElem", true, false, true, 1, cutting,
        null, false, group, true, false, false, []);

    private static List<(int Member, int Combination)> Memberships(Dictionary<int, FamilyRecordReader.ElementRecord> own) =>
        [.. FamilyRecordReader.Memberships(own, null).Order()];

    // The void names the first of them too, which says nothing more than the list; a list that holds it twice holds it once.
    [Fact]
    public void AVoidThatTwoCombinationsListBelongsToBothAndASolidToTheFirstOnly()
    {
        var own = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = Piece(false, 10, 12, 12), [2] = Piece(false, 11, 12, 10),
            [10] = Piece(false), [11] = Piece(false), [12] = Named(true, 1),
        };

        Assert.Equal<(int, int)>([(10, 1), (11, 2), (12, 1), (12, 2)], Memberships(own));
    }

    // A combination that does not list a void is not cut by it, whatever the void says it belongs to.
    [Fact]
    public void AVoidBelongsToTheCombinationsThatListItAndNotToOneItOnlyNames()
    {
        var own = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = Piece(false, 10, 12), [2] = Piece(false, 11), [10] = Piece(false), [11] = Piece(false), [12] = Named(true, 2),
        };

        Assert.Equal<(int, int)>([(10, 1), (11, 2), (12, 1)], Memberships(own));
    }

    // The map is captured flat: a solid, then the voids of its set, one after another; other values may lie between.
    [Fact]
    public void TheVoidsOfASolidAreThoseTheMapNamesUpToTheNextSolid()
    {
        static WideBlockWalker.Capture Value(string key, long id) => new(key, WideBlockWalker.CaptureKind.Integer, id, 0, null, true, 0, "", "");
        static WideBlockWalker.Capture Solid(long id) => Value(FamilyRecordReader.SolidOfPair, id);
        static WideBlockWalker.Capture Void(long id, int item) => Value(FamilyRecordReader.VoidOfPair + item, id);

        var voids = FamilyRecordReader.VoidsOfSolids(
            [Void(9, 0), Solid(10), Void(12, 0), Value("Element.m_id", 99), Void(13, 1), Solid(11), Solid(14), Void(13, 0),
            Solid(10), Void(15, 0)]);

        Assert.Equal([10, 11, 14], voids.Keys.Order());
        Assert.Equal([12, 13, 15], voids[10]);
        Assert.Empty(voids[11]);
        Assert.Equal([13], voids[14]);
        Assert.Empty(FamilyRecordReader.VoidsOfSolids([]));
    }

    // The combination names the voids of each solid; those it does not name for a solid do not cut it.
    [Fact]
    public void ASolidIsSparedByTheVoidsItsCombinationDoesNotNameForIt()
    {
        var own = new Dictionary<int, FamilyRecordReader.ElementRecord> { [10] = Piece(false), [11] = Piece(false), [12] = Piece(true), [13] = Piece(true) };
        List<(int, int)>? Spared(Dictionary<long, long[]>? voids, params int[] members) =>
            FamilyRecordReader.Spared(Piece(false, 10) with { VoidsOfSolids = voids }, [.. members], own, null);

        Assert.Equal<(int, int)>([(11, 12)], Spared(new() { [10] = [12, 13], [11] = [13] }, 10, 11, 12, 13)!);
        Assert.Equal<(int, int)>([], Spared(new() { [10] = [12], [11] = [12] }, 10, 11, 12)!);
        // Without voids there is nothing to say; with some, a solid it says nothing of is not known to be cut.
        Assert.Equal<(int, int)>([], Spared(null, 10, 11)!);
        Assert.Null(Spared(null, 10, 12));
        Assert.Null(Spared(new() { [10] = [12] }, 10, 11, 12));
    }

    // Two boxes on one another with a void through both, stored cut in the lower one only.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStoredShapeIsComparedWithTheCutOfTheSolidsTheVoidIsTakenOff(bool named)
    {
        const int Low = 50, High = 51, Hole = 52;
        double[] positions = [0, 4, 1, 2, -1, 3];
        FamilyExtrusion Box(int id, int from, int to, int start, int end) => new(id,
            [[new(from, from, -1), new(to, from, -1), new(to, to, -1), new(from, to, -1)]], 2, start, end, new Dictionary<FamilyFaceKey, int>(), null, null);
        var model = new FamilyModel([.. positions.Select(at => new FamilyVariable(at, true))], [],
            [Box(Low, 0, 1, 0, 2), Box(High, 0, 1, 2, 3), Box(Hole, 2, 3, 4, 5)])
        {
            Combinations = [new(Combination, [Low, High, Hole]) { Voids = [Hole], Spared = named ? [(High, Hole)] : [] }],
        };
        var stored = model.Extrusions.ToDictionary(form => form.ElementId,
            form => (IReadOnlyList<GeoFace>)FamilyCombine.Shape(model, form.ElementId, positions, 0));
        stored[Combination] = FamilyCombine.Join([stored[Low], stored[High]], [stored[Hole]], _ => 0, [(1, 0)])!;

        var refusal = FamilySavedState.Match(model, new Dictionary<long, double>(), (_, _) => 0, stored).Refusal;

        Assert.Equal(named ? null : "saved-state-mismatch", refusal?.Code);
    }

    // A record that names its combination while the combination lists none of the voids that name it is read as before.
    [Fact]
    public void AVoidThatNoCombinationListsBelongsToTheOneItNames()
    {
        var own = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = Piece(false, 10), [10] = Piece(false), [12] = Named(true, 1),
        };

        Assert.Equal<(int, int)>([(10, 1), (12, 1)], Memberships(own));
    }

    [Fact]
    public void AnotherCombinationMayReferToTheVoidItHoldsAndToNoOtherFormOfTheModel()
    {
        static FamilyReferrer Lists(int combination, int form) => new(combination, "GeomCombination", "ElementIdSetWrapper.m_set", form);

        // Both list the void they cut with.
        Assert.Null(FamilyModelBuilder.Build(WithAVoid(TwoCuts()).Add(Lists(Combination, SharedVoid)).Add(Lists(61, SharedVoid))).Refusal);
        // The second holds no void: its reference to one is a reference to a form that takes no part in it.
        AssertRefused(WithAVoid(new(Combination, [Extrusion, SharedVoid], Voids: [SharedVoid]), new(61, [SecondSolid]))
            .Add(Lists(61, SharedVoid)), "unrecognized-reference", "GeomCombination 61");
    }

    [Fact]
    public void AParameterThatShowsBothCombinationsAndTheirSharedVoidIsCarriedByEveryForm()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithAVoid(TwoCuts()) with
        {
            Associations = [.. new[] { Extrusion, SecondSolid, SharedVoid, Combination, 61 }.Select(id => new FamilyAssociation(id, -1006205, 201))],
        });

        Assert.Null(refusal?.Detail);
        Assert.All(model!.Extrusions, extrusion => Assert.Equal(201, extrusion.VisibilityParameterId));
    }

    // Whether a form that a parameter can hide is part of the joined shape is not recorded: the shape of another type is not
    // known.
    [Fact]
    public void AMemberWhoseVisibilityAParameterDrivesIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1006205, 201)] }, "unsupported-construct",
            "visibility of member 50");

    [Fact]
    public void AMemberWhoseMaterialAParameterGivesIsCarried()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1002107, 200)] });

        Assert.Null(refusal);
        Assert.Equal(200, Assert.Single(model!.Extrusions).MaterialParameterId);
    }

    // Whichever of the two gives a face its material, it is the same.
    [Fact]
    public void AMaterialOfTheCombinationThatItsMembersTakeTooIsCarried() => Assert.Null(FamilyModelBuilder
        .Build(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1002107, 200), new(Combination, -1002107, 200)] }).Refusal);

    [Theory]
    [InlineData(null)]
    [InlineData(201L)]
    public void AMaterialOfTheCombinationThatAMemberDoesNotTakeIsRefused(long? member) => AssertRefused(
        Leaf(Of(Extrusion)) with
        {
            Associations = [new(Combination, -1002107, 200), .. member is long own ? [new FamilyAssociation(Extrusion, -1002107, own)] : Array.Empty<FamilyAssociation>()],
        }, "unrecognized-reference", "element 60");

    // A void shows nothing of its own: the faces it cuts take the material of the solid they are of, and are hidden with it.
    [Theory]
    [InlineData(-1002107)] // material
    [InlineData(-1006205)] // visibility
    public void APropertyOfTheCombinationThatOnlyItsVoidsDoNotTakeIsCarried(long property)
    {
        const int Void = 52;
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Extrusions = [.. leaf.Extrusions, leaf.Extrusions[0] with { Id = Void }],
            Referrers = [.. leaf.Referrers, new(Void, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 40)],
            Combinations = [new(Combination, [Extrusion, Void], Voids: [Void])],
            Associations = [new(Extrusion, property, 200), new(Combination, property, 200)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal?.Detail);
        var solid = model!.Extrusions.Single(extrusion => extrusion.ElementId == Extrusion);
        Assert.Equal(200, property == -1002107 ? solid.MaterialParameterId : solid.VisibilityParameterId);
        AssertRefused(records with { Associations = [new(Combination, property, 200)] }, "unrecognized-reference",
            $"association {property} of element {Combination}");
    }

    [Fact]
    public void AParameterThatDrivesTheCombinationItselfIsRefused() =>
        AssertRefused(Leaf(Of(Extrusion)) with { Associations = [new(Combination, -1006205, 201)] }, "unrecognized-reference",
            "element 60");

    // The combination and every form it joins follow the parameter: none of them is ever shown without the others.
    [Fact]
    public void AParameterThatShowsTheCombinationAndEveryMemberIsCarriedByTheMembers()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with
        {
            Associations = [new(Extrusion, -1006205, 201), new(Combination, -1006205, 201)],
        });

        Assert.Null(refusal);
        Assert.Equal(201, Assert.Single(model!.Extrusions).VisibilityParameterId);
    }

    [Fact]
    public void ACombinationAndAMemberThatDifferentParametersShowAreRefused() =>
        AssertRefused(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1006205, 202), new(Combination, -1006205, 201)] },
            "unsupported-construct", "visibility of member 50");

    // The pairs of a record follow each other, the family parameter first.
    [Fact]
    public void TheParameterPairedWithVisibleIsReadFromTheRecord()
    {
        static WideBlockWalker.Capture Read(string key, long value) =>
            new(key, WideBlockWalker.CaptureKind.Integer, value, 0, null, true, -1, "", "");
        static WideBlockWalker.Capture Family(long id) => Read("ParamIdPair.m_famParamId", id);
        static WideBlockWalker.Capture Property(long id) => Read("ParamIdPair.m_elemPropId", id);

        Assert.Equal(201,
            FamilyRecordReader.VisibilityParameter([Family(200), Property(-1002107), Family(201), Property(-1006205)]));
        Assert.Null(FamilyRecordReader.VisibilityParameter([Family(200), Property(-1002107)]));
        // A property without a parameter of its own does not take that of the pair before it.
        Assert.Null(FamilyRecordReader.VisibilityParameter([Family(200), Property(-1002107), Property(-1006205)]));
    }

    // What the saved type shows of a combination: 1 is the combination, the others are the forms it joins. Each is given the
    // parameter that shows it (0: none); each form is checked "Visible" or not.
    [Theory]
    [InlineData(0, 0, 0, true, true, true, false)]
    [InlineData(0, 7, 7, true, true, true, false)]
    [InlineData(7, 7, 7, true, true, true, false)]
    [InlineData(7, 7, 7, false, false, true, true)]
    // The forms are hidden and the combination does not follow them, or it follows a parameter that not every form follows.
    [InlineData(0, 7, 7, false, false, null, null)]
    [InlineData(7, 7, 8, false, false, null, null)]
    [InlineData(7, 0, 0, true, true, null, null)]
    [InlineData(7, 7, 8, true, true, null, null)]
    // One form is shown and the other is not, whichever comes first.
    [InlineData(7, 7, 7, false, true, null, null)]
    [InlineData(7, 7, 7, true, false, null, null)]
    public void WhatTheSavedTypeShowsOfACombinationFollowsItsForms(int own, int first, int second, bool firstVisible,
        bool secondVisible, bool? shown, bool? hidden)
    {
        var records = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = JoinRecord(own), [2] = FormRecord(first), [3] = FormRecord(second),
        };
        var elements = new Dictionary<int, Element> { [2] = Form(2, first, firstVisible), [3] = Form(3, second, secondVisible) };

        Assert.Equal((shown, hidden),
            FamilyRecordReader.Combined(1, records, new[] { 2, 3 }.ToLookup(_ => 1), elements, []));
    }

    // Revit places no combination whose solid forms are all off at the Fine detail level, in any type: compared with the
    // types of families exported from it. 1 is the combination, 2 and 3 its solid forms, 4 a void that is shown.
    [Theory]
    [InlineData(0, false, false, false, false)]
    [InlineData(7, false, false, false, false)]
    // One form is shown at Fine and the other is not: what the combination then shows is not established.
    [InlineData(0, true, false, null, null)]
    [InlineData(0, false, true, null, null)]
    public void ACombinationWhoseSolidFormsAreAllOffAtFineIsNotShown(int parameter, bool firstFine, bool secondFine,
        bool? shown, bool? hidden)
    {
        var records = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = JoinRecord(parameter), [2] = FormRecord(parameter, firstFine), [3] = FormRecord(parameter, secondFine),
            [4] = FormRecord(0) with { Cutting = true },
        };
        var elements = new Dictionary<int, Element> { [2] = Form(2, parameter, true), [3] = Form(3, parameter, true) };

        Assert.Equal((shown, hidden),
            FamilyRecordReader.Combined(1, records, new[] { 2, 3, 4 }.ToLookup(_ => 1), elements, []));
    }

    // 1 joins the combination 2 with the form 4; 2 joins the form 3.
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, null, null)]
    [InlineData(true, false, null, null)]
    public void ACombinationOfACombinationThatIsOffAtFineFollowsItsForms(bool innerFine, bool outerFine, bool? shown, bool? hidden)
    {
        var records = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = JoinRecord(0), [2] = JoinRecord(0), [3] = FormRecord(0, innerFine), [4] = FormRecord(0, outerFine),
        };
        var membersOf = new[] { (Holder: 1, Member: 2), (Holder: 1, Member: 4), (Holder: 2, Member: 3) }
            .ToLookup(pair => pair.Holder, pair => pair.Member);
        var elements = new Dictionary<int, Element> { [3] = Form(3, 0, true), [4] = Form(4, 0, true) };

        Assert.Equal((shown, hidden), FamilyRecordReader.Combined(1, records, membersOf, elements, []));
    }

    // A solid unchecked as visible with no parameter to check it is shown in no type, as one off at Fine: a combination of
    // such solids only is not shown. Where a parameter drives the checkbox, or shows the combination that holds them, what a type
    // shows is not established.
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, null, null)]
    [InlineData(false, true, null, null)]
    public void ACombinationOfUncheckedSolidsIsNotShown(bool driven, bool combinationDriven, bool? shown, bool? hidden)
    {
        var records = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = JoinRecord(0) with { VisibilityParameter = combinationDriven ? 7 : null },
            [2] = FormRecord(0, true) with { VisibilityDriven = driven },
        };
        var elements = new Dictionary<int, Element> { [2] = Form(2, 0, false) };
        elements[2].Parameters[0].Value = 0;

        Assert.Equal((shown, hidden), FamilyRecordReader.Combined(1, records, new[] { 2 }.ToLookup(_ => 1), elements, []));
        // As a member of another combination it tells the same.
        records[3] = records[1];
        records[1] = JoinRecord(0) with { VisibilityParameter = records[3].VisibilityParameter };
        records[3] = records[3] with { VisibilityParameter = null };
        Assert.Equal((shown, hidden), FamilyRecordReader.Combined(1, records, new[] { (1, 3), (3, 2) }.ToLookup(x => x.Item1, x => x.Item2), elements, []));
    }

    // A combination that no type draws is not read: that it refers to its forms moves none of them. One that is drawn and is
    // not read is content the model does not have.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACombinationThatIsNotReadMayReferToFormsWhenNoTypeDrawsIt(bool undrawn)
    {
        const int Other = 61;
        var records = (SyntheticFamily.Leaf() with { UndrawnForms = undrawn ? new HashSet<int> { Other } : [] })
            .Add(new FamilyReferrer(Other, "FamilyGeomCombination", "AddGeomToCombinationGStep.m_memberId", Extrusion));

        var (model, refusal) = FamilyModelBuilder.Build(records);

        if (undrawn) Assert.Null(refusal);
        else
        {
            Assert.Null(model);
            Assert.Equal("unrecognized-reference", refusal!.Code);
        }
    }

    // The fixture joins a form that is off at the Fine detail level with a void: nothing of that combination is in an instance
    // Revit places, so every type is computed without it and without its forms.
    [SkippableFact]
    public void ACombinationOffAtFineLeavesEveryTypeComputedWithoutIt()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/combination-off-at-fine.rfa"),
            new RvtReaderOptions());
        var family = document.RawData.Family!;
        var combination = Assert.Single(family.Elements, fact => fact.Members != null && fact.ShownInFine == false);

        Assert.All(Enumerable.Range(0, family.Types!.Types.Count), index =>
        {
            var computed = ElementMeshes.ComputeFamilyType(document, index);
            Assert.True(computed.Elements != null, $"type {index}: {computed.Refusal?.Code} {computed.Refusal?.Detail}");
            Assert.NotEmpty(computed.Elements!);
            Assert.DoesNotContain(computed.Elements!,
                mesh => mesh.ElementId == combination.ElementId || combination.Members!.Contains(mesh.ElementId));
        });
    }

    [Theory]
    [InlineData(7, true, true)]
    [InlineData(0, null, null)]
    public void ACombinationOfAHiddenCombinationFollowsTheSameParameter(int outer, bool? shown, bool? hidden)
    {
        var records = new Dictionary<int, FamilyRecordReader.ElementRecord>
        {
            [1] = JoinRecord(outer), [2] = JoinRecord(7), [3] = FormRecord(7),
        };
        var membersOf = new[] { (Holder: 1, Member: 2), (Holder: 2, Member: 3) }.ToLookup(pair => pair.Holder, pair => pair.Member);

        Assert.Equal((shown, hidden),
            FamilyRecordReader.Combined(1, records, membersOf, new() { [3] = Form(3, 7, false) }, []));
    }

    private static FamilyRecordReader.ElementRecord JoinRecord(int parameter) => new("FamilyGeomCombination", true, true, true, 1,
        false, null, parameter != 0, null, false, false, false, [], parameter == 0 ? null : parameter);

    private static FamilyRecordReader.ElementRecord FormRecord(int parameter, bool fine = true) => new("SweepElem", true, false,
        true, 1, false, fine ? FamilyRules.ShownInFineFlag : 0, parameter != 0, null, true, false, false, [],
        parameter == 0 ? null : parameter);

    // A form without a parameter is hidden by its own checkbox only, which then does not count as hidden by the type.
    private static Element Form(int id, int parameter, bool visible) => new()
    {
        Id = id, UniqueId = "f" + id,
        Parameters =
        [
            new Parameter(new Definition { Id = -1006205 }) { Id = -1006205, StorageType = StorageType.Integer, Value = visible || parameter == 0 ? 1 : 0 },
        ],
    };

    [Fact]
    public void ACombinationMayReferToItsMembersAndToNothingElseInTheModel()
    {
        var members = new FamilyReferrer(Combination, "GeomCombination", "AddGeomToCombinationGStep.m_memberId", Extrusion);
        var back = new FamilyReferrer(Extrusion, "ExtrusionElem", "GroupMembership.m_groupId", Combination);
        Assert.Null(FamilyModelBuilder.Build(Leaf(Of(Extrusion)).Add(members).Add(back)).Refusal);

        // The sketch of the extrusion, a plane: the combination moves none of them.
        AssertRefused(Leaf(Of(Extrusion)).Add(members).Add(new FamilyReferrer(Combination, "GeomCombination", "X.m_id", 40)),
            "unrecognized-reference", "GeomCombination 60");
        // A record that is no combination of the model and refers to a member.
        AssertRefused(Leaf(Of(Extrusion)).Add(new FamilyReferrer(99, "GeomCombination", "X.m_id", Extrusion)),
            "unrecognized-reference", "GeomCombination 99");
    }

    private const int Splitter = 71, SplitterSketch = 70, SplitterLine = 72;

    // A face splitter: a sketch of one straight line on a face of the combination, the ends of which stick to its faces.
    private static FamilyRecords Split(string? unknown = null) => Leaf(Of(Extrusion)) is var leaf ? leaf with
    {
        Lines = [.. leaf.Lines, new(SplitterLine, SplitterSketch, true, [-1.5, -0.5, 1], [1.5, -0.5, 1])],
        Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(35, 2, (8, 0, -1), (Splitter, 0, -1))],
        Referrers =
        [
            .. leaf.Referrers,
            new(Splitter, "FaceSplitter", "FaceSplitter.m_sketchId", SplitterSketch),
            new(Splitter, "FaceSplitter", "Pick.ElemPick.m_elemId", Combination),
            new(Combination, "FamilyGeomCombination", "FaceSplittingGStep.FaceSplittingGStep.m_faceSplitterId", Splitter),
            new(SplitterLine, "CurveElem", "SketchStickToEndRefCurveData.GeomRef.m_elemId", Combination),
            new(SplitterLine, "CurveElem", "SketchMembership.GroupMembership.m_groupId", SplitterSketch),
            new(SplitterSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", SplitterLine),
            .. unknown == null ? [] : new[] { new FamilyReferrer(Splitter, "FaceSplitter", unknown, Extrusion) },
        ],
    } : throw new InvalidOperationException();

    // A dimension to a face splitter holds the line of its sketch: the splitter is that line, and cuts what its pick names.
    [Fact]
    public void ADimensionToAFaceSplitterHoldsTheLineOfItsSketch()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Split());

        Assert.Null(refusal?.Detail);
        Assert.Contains(model!.Equations, equation => equation.SourceElementId == 35);
    }

    [Fact]
    public void ASplitterLineHeldByAnEdgeOfTheExtrusionIsRefused()
    {
        var split = Split();
        AssertRefused(split with
        {
            Referrers = [.. split.Referrers, new(SplitterLine, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", Extrusion)],
        }, "unrecognized-reference", $"CurveElem {SplitterLine}");
    }

    // A splitter makes regions of a face: where the file holds a mark that paints a face, one of the regions may be what it paints,
    // so the family is refused unless the marks are read as those of its pieces.
    [Fact]
    public void AFaceSplitterInAFileThatPaintsFacesIsRefused()
    {
        AssertRefused(Split() with { HasPaint = true }, "unsupported-construct", "paint of the faces of a split combination");
        // Marks that name no face of their element paint nothing, so the regions stay the colour of their face.
        Assert.Null(FamilyModelBuilder.Build(Split() with { HasPaint = true, PaintIsDead = true }).Refusal);
        // Paint with no splitter is read as before.
        Assert.Null(FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with { HasPaint = true }).Refusal);
    }

    // A splitter on the end cap of the extrusion (face 10 of the combination), its line held across by a label; the length without a
    // label from each end to a side (faces 13 and 15) says where the end sticks.
    private static FamilyRecords SplitPaint(bool sticks = true, int face = 10) => Split() is var split ? split with
    {
        HasPaint = true, PaintIsSplit = true,
        Combinations = [new(Combination, [Extrusion], new Dictionary<int, FamilyFaceOrigin> { [10] = new(Extrusion, 0), [11] = new(Extrusion, 1), [13] = new(Extrusion, 3), [15] = new(Extrusion, 5) })
            { SplitMarks = [new(8, face, [Splitter])] }],
        Lines = [.. split.Lines.Where(line => line.Id != SplitterLine), new(SplitterLine, SplitterSketch, true, [1.5, 0.25, 2], [-1.5, 0.25, 2])],
        SketchPlanes = new Dictionary<int, FamilySketchPlane>(split.SketchPlanes) { [SplitterSketch] = new([0, 0, 1], new(7, 0, -1)) },
        Dimensions =
        [
            .. split.Dimensions.Where(dimension => dimension.Id != 35),
            SyntheticFamily.Linear(35, 1, 8, [(4, 0, -1), (Splitter, 0, -1)], [0], [300], [0.25]),
            .. sticks ? new[]
            {
                SyntheticFamily.Linear(36, 0, 12, [(SplitterLine, 0, 0), (Combination, 13, -1)], [0], [-1], [0]),
                SyntheticFamily.Linear(37, 0, 12, [(Combination, 15, -1), (SplitterLine, 0, 1)], [0], [-1], [0]),
            } : [],
        ],
    } : throw new InvalidOperationException();

    [Fact]
    public void ThePaintedPieceIsBoundedByTheLineOnTheFaceItParts()
    {
        var (model, refusal) = FamilyModelBuilder.Build(SplitPaint());

        Assert.Null(refusal?.Detail);
        var paint = Assert.Single(Assert.Single(model!.Combinations).Paint);
        Assert.Equal(2, paint.Axis);
        Assert.Equal((8, 0), (Assert.Single(paint.Marks).Material, Assert.Single(paint.Marks[0].Lines)));
        var line = Assert.Single(paint.Lines);
        Assert.Equal((0, -1), (line.Along, line.Way));
        // The line goes with the end cap, across by its label, and its ends with the sides.
        var at = FamilySolver.Solve(model, new Dictionary<long, double> { [SyntheticFamily.Width] = 5, [SyntheticFamily.Height] = 3, [300] = 0.4 }).Positions!;
        Assert.Equal([2.5, 0.4, 3, -2.5, 0.4, 3], new[] { line.Start.X, line.Start.Y, line.Start.Z, line.End.X, line.End.Y, line.End.Z }.Select(variable => at[variable]), Near);
    }

    private static bool Near(double first, double second) => Math.Abs(first - second) <= 1e-9;

    [Fact]
    public void APaintedPieceBesideALineThatIsNotPlacedIsRefused()
    {
        // Nothing says where the ends are.
        var (model, _) = FamilyModelBuilder.Build(SplitPaint(sticks: false));
        Assert.Equal("underdetermined", FamilySolver.Solve(model!, new Dictionary<long, double>
            { [SyntheticFamily.Width] = 5, [SyntheticFamily.Height] = 3, [300] = 0.4 }).Refusal!.Code);
        const string code = "unsupported-construct", detail = "paint of the faces of a split combination";
        // The line is on another face, the bottom, than the one the marks name; it is slanted; its sketch has no plane; the splitter has no line.
        AssertRefused(SplitPaint(face: 11), code, detail);
        var split = SplitPaint();
        AssertRefused(split with { Lines = [.. split.Lines.Where(line => line.Id != SplitterLine), new(SplitterLine, SplitterSketch, true, [1.5, 0.25, 2], [-1.5, 0.3, 2])] }, code, detail);
        AssertRefused(split with { SketchPlanes = new Dictionary<int, FamilySketchPlane>() }, code, detail);
        AssertRefused(split with { Combinations = [split.Combinations[0] with { SplitMarks = [new(8, 10, [Splitter, 99])] }] }, code, detail);
        AssertRefused(split with { PaintIsSplit = false }, code, detail);
        // A splitter no mark names adds nothing to the model.
        Assert.Empty(FamilyModelBuilder.Build(split with { Combinations = [split.Combinations[0] with { SplitMarks = [] }] }).Model!.Combinations[0].Paint);
    }

    // A mark paints the face its tag is in the face history of; a history that is not there says nothing about it.
    [Fact]
    public void APaintMarkPaintsNothingOnlyWhereItsTagIsNotInTheFaceHistory()
    {
        var faces = new HashSet<long> { 0, 5, 405 };

        Assert.True(FamilyRelationReader.PaintsNothing("FamilyGeomCombination", [187, 236], faces));
        Assert.False(FamilyRelationReader.PaintsNothing("FamilyGeomCombination", [187, 405], faces));
        Assert.False(FamilyRelationReader.PaintsNothing("FamilyGeomCombination", [187], new HashSet<long>()));
        // The history of another element need not name its faces.
        Assert.False(FamilyRelationReader.PaintsNothing("FamilyInstance", [187], faces));
    }

    // A parameter that gives a face of a form its material (a property no built-in names) is carried, for the types that store a
    // material for it to be refused; on an element that is no form it is still not read.
    [Fact]
    public void AParameterThatGivesTheFacesOfACombinationTheirMaterialIsCarried()
    {
        var model = FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with { Associations = [new(Combination, -1, 300)] }).Model!;

        Assert.Equal([300L], model.FaceMaterialParameters);
        var extruded = FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with { Associations = [new(Extrusion, -1, 300)] }).Model!;
        Assert.Equal([300L], extruded.FaceMaterialParameters);
        // Whether a face that gets none takes the material of the whole form is not known: a type that gives that is refused too.
        var both = FamilyModelBuilder.Build(Leaf(Of(Extrusion)) with
        {
            Associations = [new(Extrusion, -1, 300), new(Extrusion, (long)BuiltInParameter.MATERIAL_ID_PARAM, 301)],
        }).Model!;
        Assert.Equal([300L, 301L], both.FaceMaterialParameters);
    }

    // The parameter that lets a void cut ("Cuts Geometry") is carried by the void a combination holds; two parameters on one void, or
    // the property on a solid or on a void no combination holds, are not read.
    [Fact]
    public void TheParameterThatLetsAVoidCutIsCarriedByTheVoid()
    {
        const long CutsProperty = -1155218;
        FamilyRecords With(params FamilyAssociation[] associations) => WithAVoid(TwoCuts()) with { Associations = associations };

        var model = FamilyModelBuilder.Build(With(new FamilyAssociation(SharedVoid, CutsProperty, 300))).Model!;

        Assert.Equal(new Dictionary<int, long> { [SharedVoid] = 300 }, model.VoidCutParameters);
        // The same parameter given twice is one; a second one is not read.
        Assert.Single(FamilyModelBuilder.Build(With(new FamilyAssociation(SharedVoid, CutsProperty, 300), new FamilyAssociation(SharedVoid, CutsProperty, 300))).Model!.VoidCutParameters);
        AssertRefused(With(new FamilyAssociation(SharedVoid, CutsProperty, 300), new FamilyAssociation(SharedVoid, CutsProperty, 301)), "unsupported-construct",
            $"cuts of void {SharedVoid}");
        AssertRefused(With(new FamilyAssociation(SecondSolid, CutsProperty, 300)), "unrecognized-reference", $"association {CutsProperty} of element {SecondSolid}");
    }

    // What a splitter refers to beyond its sketch and the combination it cuts is not read.
    [Fact]
    public void AFaceSplitterThatRefersToAnotherFormOfTheModelIsRefused() =>
        AssertRefused(Split("FaceSplitter.m_other"), "unrecognized-reference", "FaceSplitter 71");

    private static FamilyModel Joined()
    {
        var model = FamilyModelBuilder.Build(Leaf(Of(Extrusion))).Model!;
        Assert.Single(model.Combinations);
        return model;
    }

    private static List<GeoFace> Built(FamilyModel model) => FamilyExtrusionBuilder.Faces(
        model.Extrusions[0], model.Variables.Select(v => v.Stored).ToArray(), _ => Material);

    private static Dictionary<int, IReadOnlyList<GeoFace>> Stored(IReadOnlyList<GeoFace> member, IReadOnlyList<GeoFace>? joined) =>
        joined == null ? new() { [Extrusion] = member } : new() { [Extrusion] = member, [Combination] = joined };

    private static (Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>? Faces, RvtFamilyRefusal? Refusal, FamilyModel Model)
        Match(FamilyModel model, IReadOnlyList<GeoFace> member, IReadOnlyList<GeoFace>? joined) =>
        FamilySavedState.Match(model, new Dictionary<long, double> { [100] = 3, [101] = 2 }, (_, _) => Material,
            Stored(member, joined));

    [Fact]
    public void TheStoredStateOfACombinationMatchesWhenItsMembersDoAndTheJoinedShapeHasTheirBox()
    {
        var model = Joined();

        var matched = Match(model, Built(model), Built(model));

        Assert.Null(matched.Refusal);
        // Each face of a member is the stored face of the member: the combination adds no face of its own.
        Assert.NotEmpty(matched.Faces!);
        Assert.All(matched.Faces!.Keys, key => Assert.Equal(Extrusion, key.ElementId));
    }

    // A face a form gives no material is drawn with the one its graphics style gives, which the file may store on the face too.
    [Fact]
    public void AFaceWithNoMaterialIsStoredWithTheMaterialItsStyleGives()
    {
        var model = Joined();
        var stored = Stored(Built(model), Built(model));
        var values = new Dictionary<long, double> { [100] = 3, [101] = 2 };

        Assert.Null(FamilySavedState.Match(model, values, (_, _) => 0, stored, _ => Material).Refusal);
        Assert.Equal("saved-state-mismatch", FamilySavedState.Match(model, values, (_, _) => 0, stored, _ => Material + 1).Refusal!.Code);
        Assert.Equal("saved-state-mismatch", FamilySavedState.Match(model, values, (_, _) => 0, stored).Refusal!.Code);
    }

    [Fact]
    public void AJoinedShapeThatIsSmallerThanItsMembersIsAMismatch()
    {
        var model = Joined();
        var joined = Built(model);
        foreach (var face in joined)
            foreach (var corner in face.OuterVertices!)
                corner[0] *= 0.5;

        var matched = Match(model, Built(model), joined);

        Assert.Equal("saved-state-mismatch", matched.Refusal!.Code);
        Assert.Contains("element 60", matched.Refusal.Detail);
    }

    [Fact]
    public void AJoinedShapeThatReachesBeyondItsMembersIsAMismatch()
    {
        var model = Joined();
        var joined = Built(model);
        joined.SelectMany(face => face.OuterVertices!).MaxBy(corner => corner[2])![2] += 1e-3;

        Assert.Contains("element 60", Match(model, Built(model), joined).Refusal!.Detail);
    }

    [Fact]
    public void ACombinationWithoutStoredFacesIsAMismatch()
    {
        var model = Joined();

        Assert.Contains("element 60", Match(model, Built(model), null).Refusal!.Detail);
        Assert.Contains("element 60", Match(model, Built(model), []).Refusal!.Detail);
    }

    [Fact]
    public void AMemberThatDiffersFromItsStoredFacesIsAMismatchOfTheMember()
    {
        var model = Joined();
        var member = Built(model);
        member[2].OuterVertices![1][0] += 2e-6;

        Assert.Contains("element 50", Match(model, member, Built(model)).Refusal!.Detail);
    }

    // The sample family of the Revit MEP extension (seven extrusions, seven types), with two of its forms joined into a combination
    // that the document did not have: the body of the combination holds the stored faces of its two members.
    private const int FirstForm = 2507, SecondForm = 2553, JoinedForm = 99999;

    private static RvtDocument WithACombination(bool storedShapeIsTheFirstMemberOnly = false)
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/rme_advanced_sample_family.rfa"),
            new RvtReaderOptions());
        var family = document.RawData.Family!;
        var members = document.RawData.Elements.Where(element => element.Id is FirstForm or SecondForm).OrderBy(element => element.Id).ToList();
        var stored = members.Take(storedShapeIsTheFirstMemberOnly ? 1 : 2).SelectMany(member =>
            (member.SerializedComputedSymbolGeometry ?? member.Geometry)!.Faces).ToList();
        var joined = members[0].ShallowCopy();
        joined.Id = JoinedForm;
        joined.SerializedComputedSymbolGeometry = null;
        joined.Geometry = new GeometryData { Faces = stored };
        document.RawData.Elements.Add(joined);
        document.RawData.Family = new FamilyData
        {
            Elements = [.. family.Elements.Select(facts => facts.ElementId is FirstForm or SecondForm ? facts with { CombinationMember = true } : facts),
                new FamilyElementFacts(JoinedForm, "FamilyGeomCombination", true, true, false, true, false, Members: [FirstForm, SecondForm])],
            Types = family.Types, TypesError = family.TypesError,
            Records = family.Records! with { Combinations = [new FamilyCombinationRecord(JoinedForm, [FirstForm, SecondForm])] },
        };
        return document;
    }

    private static HashSet<string> Corners(ElementMesh mesh) =>
        [.. mesh.Meshes.SelectMany(part => part.Positions.Chunk(3)).Select(corner => string.Join(' ', corner.Select(value => value.ToString("F6"))))];

    [SkippableFact]
    public void ACombinationOfAFamilyIsDrawnAsTheFacesItsMembersDrawAloneInEveryType()
    {
        var plain = RvtDocument.Open(TestFiles.FindRelative("families/rme_advanced_sample_family.rfa"), new RvtReaderOptions());
        var document = WithACombination();

        Assert.Equal(7, document.FamilyTypes!.Types.Count);
        for (int type = 0; type < 7; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);
            Assert.True(computed.Elements != null, $"type {type}: {computed.Refusal?.Code} {computed.Refusal?.Detail}");

            var alone = ElementMeshes.ComputeFamilyType(plain, type).Elements!;
            // The members are no elements of their own: the combination holds them.
            Assert.Equal(alone.Select(mesh => mesh.ElementId).Where(id => id is not (FirstForm or SecondForm)).Append(JoinedForm).Order(),
                computed.Elements!.Select(mesh => mesh.ElementId).Order());
            var joined = Assert.Single(computed.Elements!, mesh => mesh.ElementId == JoinedForm);
            Assert.Equal(MeshCoverage.Complete, joined.Coverage);
            var expected = alone.Where(mesh => mesh.ElementId is FirstForm or SecondForm).SelectMany(Corners).ToHashSet();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, Corners(joined));
            // The forms that are not joined are drawn as before.
            foreach (var other in computed.Elements!.Where(mesh => mesh.ElementId != JoinedForm))
                Assert.Equal(Corners(alone.Single(mesh => mesh.ElementId == other.ElementId)), Corners(other));
        }
    }

    // The same joined shape with a yes/no parameter that shows the combination and both its forms: on in the saved type or not,
    // and the other way round in every other type.
    private static RvtDocument WithAHideableCombination(bool shownInSavedType)
    {
        const long Joint = 900001;
        var document = WithACombination();
        var family = document.RawData.Family!;
        var types = family.Types!;
        var shown = types.Types.Select((_, index) => (index == types.CurrentIndex) == shownInSavedType).ToList();
        document.RawData.Family = new FamilyData
        {
            Elements = [.. family.Elements.Select(facts => facts.ElementId == JoinedForm ? facts with { HiddenBySavedType = !shownInSavedType } : facts)],
            Types = types with
            {
                Types = [.. types.Types.Select((type, index) => new RvtFamilyType(type.Name, [.. type.Parameters,
                    new Parameter(new Definition { Id = (int)Joint, Name = "Joint" })
                    {
                        Id = (int)Joint, StorageType = StorageType.Integer, Value = shown[index] ? 1 : 0,
                    }]))],
            },
            Records = family.Records! with
            {
                Associations = [.. family.Records!.Associations,
                    .. new[] { FirstForm, SecondForm, JoinedForm }.Select(id => new FamilyAssociation(id, -1006205, Joint))],
            },
        };
        return document;
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACombinationThatAParameterShowsIsDrawnWholeOrNotAtAll(bool shownInSavedType)
    {
        var document = WithAHideableCombination(shownInSavedType);
        var types = document.FamilyTypes!;
        // The plain combination, shown in every type.
        var joined = WithACombination();

        for (int type = 0; type < types.Types.Count; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);

            Assert.True(computed.Elements != null, $"type {type}: {computed.Refusal?.Code} {computed.Refusal?.Detail}");
            var mesh = Assert.Single(computed.Elements!, element => element.ElementId == JoinedForm);
            Assert.Equal(MeshCoverage.Complete, mesh.Coverage);
            if ((type == types.CurrentIndex) == shownInSavedType)
                Assert.Equal(Corners(ElementMeshes.ComputeFamilyType(joined, type).Elements!.Single(element => element.ElementId == JoinedForm)),
                    Corners(mesh));
            else
                Assert.Empty(mesh.Meshes);
        }
    }

    // A combination of the box and a cut constrained to its planes, which follows its height: the cut is from Z=1 to the
    // top of the box. The visibility parameter is on the solid and the combination, not on the void.
    private const int CutVoid = 52;
    private const long WidthParameter = 100, HeightParameter = 101, VisibleParameter = 201;

    private static Parameter TypeValue(int id, StorageType storage, object value) =>
        new(new Definition { Id = id, Name = "p" + id }) { Id = id, StorageType = storage, Value = value };

    private static RvtFamilyType CutType(string name, double height, int visible) => new(name,
    [
        TypeValue((int)WidthParameter, StorageType.Double, 3.0), TypeValue((int)HeightParameter, StorageType.Double, height),
        TypeValue((int)VisibleParameter, StorageType.Integer, visible),
    ]);

    private static RvtFamilyTypes CutTypes(double otherHeight, int savedVisible, int otherVisible) =>
        CutTypes(savedVisible, (otherHeight, otherVisible));

    // The saved type, at the height 2, and the types after it at the heights and with the visibility given.
    internal static RvtFamilyTypes CutTypes(int savedVisible, params (double Height, int Visible)[] others)
    {
        var storedAlike = new HashSet<long> { WidthParameter };
        if (others.All(other => other.Visible == savedVisible)) storedAlike.Add(VisibleParameter);
        if (others.All(other => other.Height == 2)) storedAlike.Add(HeightParameter);
        var alikeSaved = new List<IReadOnlySet<long>> { new HashSet<long> { WidthParameter, HeightParameter, VisibleParameter } };
        foreach (var (height, visible) in others)
        {
            var alike = new HashSet<long> { WidthParameter };
            if (height == 2) alike.Add(HeightParameter);
            if (visible == savedVisible) alike.Add(VisibleParameter);
            alikeSaved.Add(alike);
        }
        return new RvtFamilyTypes(0, [CutType("saved", 2, savedVisible), .. others.Select((other, index) => CutType("other" + index, other.Height, other.Visible))])
        {
            StoredAlike = storedAlike,
            AlikeSaved = alikeSaved,
        };
    }

    internal const long FinishParameter = 200;

    internal const long CutsParameter = 210;

    // The records of a cut whose void is let cut by a parameter, "Cuts Geometry" (-1155218).
    internal static FamilyRecords CutWithCutsParameter()
    {
        var cut = CutRecords(constrainedVoid: true, savedHidden: false);
        return cut with
        {
            Associations = [.. cut.Associations, new FamilyAssociation(CutVoid, -1155218, CutsParameter)],
            UsedParameters = new HashSet<long> { WidthParameter, HeightParameter, CutsParameter },
        };
    }

    // The painted cut of PaintedCutRecords whose void is let cut by a parameter.
    internal static FamilyRecords PaintedCutWithCutsParameter(int paint)
    {
        var cut = PaintedCutRecords(paint);
        return cut with
        {
            Associations = [.. cut.Associations, new FamilyAssociation(CutVoid, -1155218, CutsParameter)],
            UsedParameters = new HashSet<long> { WidthParameter, HeightParameter, FinishParameter, CutsParameter },
        };
    }

    // The saved type, at the height 2 with the material and the cut setting given, and the types after it; every one shows the cut.
    internal static RvtFamilyTypes CutTypesWithFinishAndCuts(int savedFinish, int savedCuts, params (double Height, int Finish, int Cuts)[] others)
    {
        RvtFamilyType Type(string name, double height, int finish, int cuts) => new(name,
        [
            TypeValue((int)WidthParameter, StorageType.Double, 3.0), TypeValue((int)HeightParameter, StorageType.Double, height),
            TypeValue((int)VisibleParameter, StorageType.Integer, 1), TypeValue((int)FinishParameter, StorageType.ElementId, finish),
            TypeValue((int)CutsParameter, StorageType.Integer, cuts),
        ]);
        var storedAlike = new HashSet<long> { WidthParameter, VisibleParameter };
        if (others.All(other => other.Height == 2)) storedAlike.Add(HeightParameter);
        if (others.All(other => other.Finish == savedFinish)) storedAlike.Add(FinishParameter);
        if (others.All(other => other.Cuts == savedCuts)) storedAlike.Add(CutsParameter);
        var alikeSaved = new List<IReadOnlySet<long>> { new HashSet<long> { WidthParameter, HeightParameter, VisibleParameter, FinishParameter, CutsParameter } };
        foreach (var (height, finish, cuts) in others)
        {
            var alike = new HashSet<long> { WidthParameter, VisibleParameter };
            if (height == 2) alike.Add(HeightParameter);
            if (finish == savedFinish) alike.Add(FinishParameter);
            if (cuts == savedCuts) alike.Add(CutsParameter);
            alikeSaved.Add(alike);
        }
        return new RvtFamilyTypes(0, [Type("saved", 2, savedFinish, savedCuts),
            .. others.Select((other, index) => Type("other" + index, other.Height, other.Finish, other.Cuts))])
        {
            StoredAlike = storedAlike,
            AlikeSaved = alikeSaved,
        };
    }

    // The saved type, at the height 2 and the cut setting given, and the types after it at the heights and settings given; every
    // one shows the cut.
    internal static RvtFamilyTypes CutTypesWithCuts(int savedCuts, params (double Height, int Cuts)[] others)
    {
        RvtFamilyType Type(string name, double height, int cuts) => new(name,
        [
            TypeValue((int)WidthParameter, StorageType.Double, 3.0), TypeValue((int)HeightParameter, StorageType.Double, height),
            TypeValue((int)VisibleParameter, StorageType.Integer, 1), TypeValue((int)CutsParameter, StorageType.Integer, cuts),
        ]);
        var storedAlike = new HashSet<long> { WidthParameter, VisibleParameter };
        if (others.All(other => other.Height == 2)) storedAlike.Add(HeightParameter);
        if (others.All(other => other.Cuts == savedCuts)) storedAlike.Add(CutsParameter);
        var alikeSaved = new List<IReadOnlySet<long>> { new HashSet<long> { WidthParameter, HeightParameter, VisibleParameter, CutsParameter } };
        foreach (var (height, cuts) in others)
        {
            var alike = new HashSet<long> { WidthParameter, VisibleParameter };
            if (height == 2) alike.Add(HeightParameter);
            if (cuts == savedCuts) alike.Add(CutsParameter);
            alikeSaved.Add(alike);
        }
        return new RvtFamilyTypes(0, [Type("saved", 2, savedCuts), .. others.Select((other, index) => Type("other" + index, other.Height, other.Cuts))])
        {
            StoredAlike = storedAlike,
            AlikeSaved = alikeSaved,
        };
    }

    // The saved type, at the height 2 and the material given, and the types after it at the heights and with the materials given;
    // every one shows the cut.
    internal static RvtFamilyTypes CutTypesWithFinish(int savedFinish, params (double Height, int Finish)[] others)
    {
        RvtFamilyType Type(string name, double height, int finish) => new(name,
        [
            TypeValue((int)WidthParameter, StorageType.Double, 3.0), TypeValue((int)HeightParameter, StorageType.Double, height),
            TypeValue((int)VisibleParameter, StorageType.Integer, 1), TypeValue((int)FinishParameter, StorageType.ElementId, finish),
        ]);
        var storedAlike = new HashSet<long> { WidthParameter, VisibleParameter };
        if (others.All(other => other.Height == 2)) storedAlike.Add(HeightParameter);
        if (others.All(other => other.Finish == savedFinish)) storedAlike.Add(FinishParameter);
        var alikeSaved = new List<IReadOnlySet<long>> { new HashSet<long> { WidthParameter, HeightParameter, VisibleParameter, FinishParameter } };
        foreach (var (height, finish) in others)
        {
            var alike = new HashSet<long> { WidthParameter, VisibleParameter };
            if (height == 2) alike.Add(HeightParameter);
            if (finish == savedFinish) alike.Add(FinishParameter);
            alikeSaved.Add(alike);
        }
        return new RvtFamilyTypes(0, [Type("saved", 2, savedFinish), .. others.Select((other, index) => Type("other" + index, other.Height, other.Finish))])
        {
            StoredAlike = storedAlike,
            AlikeSaved = alikeSaved,
        };
    }

    internal const int Lower = 51;

    // The box the void cuts takes its material from a parameter, as does a second box under it that the void does not reach, whose
    // face at the start (its bottom) is painted. Both are solids of the combination, and the void is cut from the whole.
    internal static FamilyRecords PaintedCutRecords(int paint)
    {
        var cut = CutRecords(constrainedVoid: true, savedHidden: false);
        var upper = cut.Extrusions.Single(form => form.Id == Extrusion);
        FamilySketchLine[] lines =
        [
            new(81, 80, true, [-1.5, -0.5, 0], [1.5, -0.5, 0]), new(82, 80, true, [1.5, -0.5, 0], [1.5, 0.5, 0]),
            new(83, 80, true, [1.5, 0.5, 0], [-1.5, 0.5, 0]), new(84, 80, true, [-1.5, 0.5, 0], [-1.5, -0.5, 0]),
        ];
        var lower = new FamilyExtrusionRecord(Lower, 80, -1, 0, [0, 0, 0], [0, 0, 1], new(7, 0, -1), [[0, 1, 2, 3]],
            new Dictionary<int, FamilyProfileCurve> { [0] = new(81, false), [1] = new(82, false), [2] = new(83, false), [3] = new(84, false) },
            upper.FaceHistory, upper.EdgeHistory, upper.FaceMaterials, null)
        {
            PaintedFaces = new Dictionary<int, int> { [1] = paint },
        };
        return cut with
        {
            HasPaint = true,
            Lines = [.. cut.Lines, .. lines],
            Joints = [.. cut.Joints, new(81, 1, 82, 0), new(82, 1, 83, 0), new(83, 1, 84, 0), new(84, 1, 81, 0)],
            // The sides of its outline are aligned with the planes the outline of the box is.
            Dimensions = [.. cut.Dimensions, SyntheticFamily.Alignment(90, 1, (5, 0, -1), (81, 0, -1)),
                SyntheticFamily.Alignment(91, 0, (3, 0, -1), (82, 0, -1)), SyntheticFamily.Alignment(92, 1, (6, 0, -1), (83, 0, -1)),
                SyntheticFamily.Alignment(93, 0, (2, 0, -1), (84, 0, -1))],
            Extrusions = [.. cut.Extrusions, lower],
            Referrers = [.. cut.Referrers, new(Lower, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 80)],
            Combinations = [new(Combination, [Lower, Extrusion, CutVoid], Voids: [CutVoid])],
            // -1002107 is the material of an element, -1006205 whether it is shown.
            Associations = [.. cut.Associations, new FamilyAssociation(Lower, -1006205, VisibleParameter),
                new FamilyAssociation(Extrusion, -1002107, FinishParameter), new FamilyAssociation(Lower, -1002107, FinishParameter)],
            UsedParameters = new HashSet<long> { WidthParameter, HeightParameter, FinishParameter },
        };
    }

    // The visibility parameter is also on the void where voidBound is set.
    internal static FamilyRecords CutRecords(bool constrainedVoid, bool savedHidden, bool voidBound = false)
    {
        var leaf = SyntheticFamily.Leaf();
        // A rectangle in x 0..1.5 and y 0..0.5, extruded from Z=1 to the top plane of the box.
        FamilySketchLine[] lines = constrainedVoid
            ? [
                new(71, 70, true, [0, 0, 0], [1.5, 0, 0]), new(72, 70, true, [1.5, 0, 0], [1.5, 0.5, 0]),
                new(73, 70, true, [1.5, 0.5, 0], [0, 0.5, 0]), new(74, 70, true, [0, 0.5, 0], [0, 0, 0]),
            ]
            : [
                new(71, 70, true, [-0.5, -0.25, 0], [0.5, -0.25, 0]), new(72, 70, true, [0.5, -0.25, 0], [0.5, 0.25, 0]),
                new(73, 70, true, [0.5, 0.25, 0], [-0.5, 0.25, 0]), new(74, 70, true, [-0.5, 0.25, 0], [-0.5, -0.25, 0]),
            ];
        var voidExtrusion = new FamilyExtrusionRecord(CutVoid, 70, 1, 2, [0, 0, 0], [0, 0, 1],
            constrainedVoid ? new(7, 0, -1) : null, [[0, 1, 2, 3]],
            new Dictionary<int, FamilyProfileCurve> { [0] = new(71, false), [1] = new(72, false), [2] = new(73, false), [3] = new(74, false) },
            leaf.Extrusions[0].FaceHistory, leaf.Extrusions[0].EdgeHistory, leaf.Extrusions[0].FaceMaterials, null);
        var alignments = constrainedVoid
            ? new[]
            {
                SyntheticFamily.Alignment(80, 1, (4, 0, -1), (71, 0, -1)), SyntheticFamily.Alignment(81, 0, (3, 0, -1), (72, 0, -1)),
                SyntheticFamily.Alignment(82, 1, (6, 0, -1), (73, 0, -1)), SyntheticFamily.Alignment(83, 0, (1, 0, -1), (74, 0, -1)),
                SyntheticFamily.Alignment(84, 2, (8, 0, -1), (CutVoid, 0, -1)),
            }
            : [];
        var records = leaf with
        {
            Lines = [.. leaf.Lines, .. lines],
            Joints = [.. leaf.Joints, new(71, 1, 72, 0), new(72, 1, 73, 0), new(73, 1, 74, 0), new(74, 1, 71, 0)],
            Dimensions = [.. leaf.Dimensions, .. alignments],
            Extrusions = [.. leaf.Extrusions, voidExtrusion],
            Referrers = [.. leaf.Referrers, new(CutVoid, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 70)],
            Combinations = [new(Combination, [Extrusion, CutVoid], Voids: [CutVoid])],
            Associations = [new(Extrusion, -1006205, VisibleParameter), new(Combination, -1006205, VisibleParameter),
                .. voidBound ? [new FamilyAssociation(CutVoid, -1006205, VisibleParameter)] : Array.Empty<FamilyAssociation>()],
        };
        return records with { UsedParameters = new HashSet<long> { WidthParameter, HeightParameter } };
    }

    internal static FamilyRecords TangentCut() => RoundCut(-1.48, 0.02,
        SyntheticFamily.Linear(80, 0, 12, [(2, 0, -1), (71, 1, -1)], [1], [-1], [0.02]));

    internal static FamilyRecords RoundNotchWithCutsParameter(bool withCorner = false)
    {
        var cut = RoundCut(-1.5, 0.25, SyntheticFamily.Alignment(80, 0, (2, 0, -1), (71, 1, -1)));
        if (withCorner)
        {
            const int Corner = 62, Sketch = 90;
            var rectangular = CutRecords(constrainedVoid: true, savedHidden: false);
            var form = rectangular.Extrusions.Single(extrusion => extrusion.Id == CutVoid);
            cut = cut with
            {
                Extrusions = [.. cut.Extrusions, form with { Id = Corner, SketchId = Sketch,
                    ProfileCurves = form.ProfileCurves.ToDictionary(pair => pair.Key, pair => new FamilyProfileCurve(pair.Value.LineId + 20, false)) }],
                Lines = [.. cut.Lines, .. rectangular.Lines.Where(line => line.SketchId == 70)
                    .Select(line => line with { Id = line.Id + 20, SketchId = Sketch })],
                Joints = [.. cut.Joints, .. rectangular.Joints.Where(joint => joint.LineId is >= 71 and <= 74)
                    .Select(joint => joint with { LineId = joint.LineId + 20, OtherLineId = joint.OtherLineId + 20 })],
                Dimensions = [.. cut.Dimensions,
                    SyntheticFamily.Alignment(100, 1, (4, 0, -1), (91, 0, -1)), SyntheticFamily.Alignment(101, 0, (3, 0, -1), (92, 0, -1)),
                    SyntheticFamily.Alignment(102, 1, (6, 0, -1), (93, 0, -1)), SyntheticFamily.Alignment(103, 0, (1, 0, -1), (94, 0, -1)),
                    SyntheticFamily.Alignment(104, 2, (8, 0, -1), (Corner, 0, -1))],
                Referrers = [.. cut.Referrers, new(Corner, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", Sketch)],
                Combinations = [new(Combination, [Extrusion, CutVoid, Corner], Voids: [CutVoid, Corner])],
            };
        }
        return cut with
        {
            Associations = [.. cut.Associations, new FamilyAssociation(CutVoid, -1155218, CutsParameter)],
            UsedParameters = new HashSet<long> { WidthParameter, HeightParameter, CutsParameter },
        };
    }

    internal static FamilyRecords CylinderWithDisabledVoid()
    {
        var disc = SyntheticArcs.Disc(parameter: WidthParameter);
        var cut = CutRecords(constrainedVoid: false, savedHidden: false);
        return disc with
        {
            Extrusions = [.. disc.Extrusions, cut.Extrusions.Single(form => form.Id == CutVoid)],
            Lines = [.. disc.Lines, .. cut.Lines.Where(line => line.SketchId == 70)],
            Joints = [.. disc.Joints, .. cut.Joints.Where(joint => joint.LineId is >= 71 and <= 74)],
            Referrers = [.. disc.Referrers, .. cut.Referrers.Where(referrer => referrer.RecordId == CutVoid)],
            Combinations = cut.Combinations,
            Associations = [new(CutVoid, -1155218, CutsParameter)],
            UsedParameters = new HashSet<long> { WidthParameter, HeightParameter, CutsParameter },
        };
    }

    private static FamilyRecords RoundCut(double x, double radius, FamilyDimensionRecord centreX)
    {
        var leaf = SyntheticFamily.Leaf();
        var cut = CutRecords(constrainedVoid: true, savedHidden: false);
        double[] centre = [x, 0, 0];
        var hole = SyntheticArcs.Disc().Extrusions[0] with
        {
            Id = CutVoid, SketchId = 70,
            ProfileCurves = new Dictionary<int, FamilyProfileCurve> { [0] = new(71, false), [1] = new(72, false) },
            FaceFacets = new Dictionary<int, int> { [2] = 6, [3] = 6 },
        };
        return cut with
        {
            Extrusions = [.. leaf.Extrusions, hole],
            Lines = [.. leaf.Lines, SyntheticArcs.Arc(71, 70, centre, radius, 0, Math.PI),
                SyntheticArcs.Arc(72, 70, centre, radius, Math.PI, 2 * Math.PI)],
            Joints = [.. leaf.Joints, new(71, 1, 72, 0), new(72, 1, 71, 0)],
            ArcEndAngles = [new(70, 71, 0), new(70, 71, 1), new(70, 72, 0), new(70, 72, 1)],
            RadialDimensions = [new(85, new(71, 0, -1), -1, radius, 12, 1, false, 0)],
            Dimensions = [.. leaf.Dimensions, centreX,
                SyntheticFamily.Alignment(81, 1, (4, 0, -1), (71, 1, -1)),
                SyntheticFamily.Alignment(84, 2, (8, 0, -1), (CutVoid, 0, -1))],
        };
    }

    // With <paramref name="savedValues"/> the faces of the solid are stored with the material its parameter or its paint gives each of
    // them at the saved type, and the cut joined from them takes those; the <paramref name="materials"/> are elements of the document.
    internal static RvtDocument CutDocument(FamilyRecords records, RvtFamilyTypes types, bool savedHidden, int? floorPaint = null,
        IReadOnlyDictionary<long, double>? savedValues = null, IEnumerable<int>? materials = null, bool voidCuts = true)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model != null, refusal?.ToString());
        var positions = model!.Variables.Select(variable => variable.Stored).ToArray();
        var info = new RevitFileInfo { FamilyOwnerId = 5, IsStandaloneFamily = true };
        var facts = new List<FamilyElementFacts>();
        var materialIn = savedValues == null ? null : ElementMeshes.MaterialIn(savedValues);
        int Stored(FamilyExtrusion form, FamilyFaceKey key) => materialIn?.Invoke(form, key) ?? 0;
        foreach (int material in materials ?? [])
            info.Elements.Add(new Element { Id = material, UniqueId = "material" + material, CategoryId = -2000700 });
        foreach (var extrusion in model.Extrusions)
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(FamilyExtrusionBuilder.Faces(extrusion, positions, key => Stored(extrusion, key)));
            info.Elements.Add(new Element { Id = extrusion.ElementId, UniqueId = "x" + extrusion.ElementId, Geometry = geometry });
            facts.Add(extrusion.ElementId is Extrusion or Lower
                ? new FamilyElementFacts(extrusion.ElementId, "ExtrusionElem", true, true, false, true, savedHidden, CombinationMember: true)
                : new FamilyElementFacts(extrusion.ElementId, "ExtrusionElem", true, true, true, true, false, CombinationMember: true));
        }
        List<GeoFace> Member(int form) => FamilyCombine.Shape(model, form, positions, 0);
        var cut = model.Combinations.Single();
        var joined = FamilyCombine.Join([.. cut.Members.Except(cut.Voids).Select(id =>
            {
                var solid = model.Extrusions.Single(form => form.ElementId == id);
                return FamilyExtrusionBuilder.Faces(solid, positions, key => Stored(solid, key), allOut: true);
            })], [.. cut.Voids.Where(id => id != CutVoid || voidCuts).Select(Member)], face => Math.Max(face.RenderStyleId ?? 0, 0))!;
        if (floorPaint is int paint)
        {
            info.Elements.Add(new Element { Id = paint, UniqueId = "paint", CategoryId = -2000700 });
            joined.Single(face => face.OuterVertices!.All(point => point[2] == 1)).RenderStyleId = paint;
        }
        var combinationGeometry = new GeometryData();
        combinationGeometry.Faces.AddRange(joined);
        info.Elements.Add(new Element { Id = Combination, UniqueId = "combination", Geometry = combinationGeometry });
        facts.Add(new FamilyElementFacts(Combination, "FamilyGeomCombination", true, true, false, true, savedHidden,
            Members: [.. cut.Members]));
        info.Family = new FamilyData { Elements = facts, ElementRecordsRead = true, Types = types, Records = records };
        return RvtDocument.FromInfo(info);
    }

    internal static double Highest(ElementMesh mesh) =>
        mesh.Meshes.SelectMany(part => part.Positions.Chunk(3)).Max(corner => corner[2]);

    // A visible or hidden cut of the saved type follows its solid in the types that change its size, whether the saved
    // combination is hidden or visible.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACutOfTheSavedTypeIsComputedInEverySize(bool savedHidden)
    {
        var records = CutRecords(constrainedVoid: true, savedHidden);
        var types = CutTypes(otherHeight: 3, savedVisible: savedHidden ? 0 : 1, otherVisible: 1);
        var document = CutDocument(records, types, savedHidden);

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var resized = ElementMeshes.ComputeFamilyType(document, 1);

        Assert.True(saved.Refusal == null, saved.Refusal?.Detail);
        Assert.True(resized.Refusal == null, resized.Refusal?.Detail);
        var savedMesh = Assert.Single(saved.Elements!);
        var resizedMesh = Assert.Single(resized.Elements!);
        if (savedHidden) Assert.Empty(savedMesh.Meshes);
        else
        {
            Assert.NotEmpty(savedMesh.Meshes);
            Assert.Equal(2, Highest(savedMesh), 9);
        }
        Assert.NotEmpty(resizedMesh.Meshes);
        Assert.Equal(3, Highest(resizedMesh), 9);
    }

    // A void that no relation names stays as the file draws it: no relation of it is broken by a type that changes the size of
    // the solid, so the cut is computed in every type.
    [Fact]
    public void AVoidNoRelationNamesStaysAsDrawnInEveryType()
    {
        var records = CutRecords(constrainedVoid: false, savedHidden: false);
        var types = CutTypes(otherHeight: 3, savedVisible: 1, otherVisible: 1);
        var document = CutDocument(records, types, savedHidden: false);

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var resized = ElementMeshes.ComputeFamilyType(document, 1);

        Assert.True(saved.Refusal == null, saved.Refusal?.Detail);
        var savedMesh = Assert.Single(saved.Elements!);
        Assert.NotEmpty(savedMesh.Meshes);
        Assert.Equal(2, Highest(savedMesh), 9);
        Assert.Equal(5.5, ClosedSolid.Volume(savedMesh.Meshes, 1e-8), 8);
        Assert.True(resized.Refusal == null, resized.Refusal?.Detail);
        var resizedMesh = Assert.Single(resized.Elements!);
        Assert.Equal(3, Highest(resizedMesh), 9);
        // The box grows by one foot; its stored 1 x 0.5 x 1 void is still subtracted.
        Assert.Equal(8.5, ClosedSolid.Volume(resizedMesh.Meshes, 1e-8), 8);
    }

    // The saved type hides a cut whose void the sketch does not hold, so that the model computes it without the void: a type
    // that only shows the cut is the shape the file stores, as the saved type has it, where the model cannot solve the void.
    [Fact]
    public void ATypeThatOnlyShowsTheHiddenSavedCutIsTheShapeTheFileStores()
    {
        var records = CutRecords(constrainedVoid: false, savedHidden: true);
        var document = CutDocument(records, CutTypes(0, (2, 1)), savedHidden: true);

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var shown = ElementMeshes.ComputeFamilyType(document, 1);

        Assert.True(saved.Refusal == null, saved.Refusal?.Detail);
        Assert.Empty(Assert.Single(saved.Elements!).Meshes);
        Assert.True(shown.Refusal == null, shown.Refusal?.Detail);
        var mesh = Assert.Single(shown.Elements!);
        Assert.NotEmpty(mesh.Meshes);
        Assert.Equal(2, Highest(mesh), 9);
    }

    // A type that differs in shape from the saved type is computed by the model: it is empty where it hides the cut, and where it
    // shows the cut its void, which no relation names, stays as drawn.
    [Fact]
    public void ATypeThatDiffersInShapeIsComputedWhereNoRelationNamesTheVoid()
    {
        var records = CutRecords(constrainedVoid: false, savedHidden: false, voidBound: true);
        var document = CutDocument(records, CutTypes(1, (3, 0), (3, 1)), savedHidden: false);

        var saved = ElementMeshes.ComputeFamilyType(document, 0);
        var hidden = ElementMeshes.ComputeFamilyType(document, 1);
        var shown = ElementMeshes.ComputeFamilyType(document, 2);

        Assert.True(saved.Refusal == null, saved.Refusal?.Detail);
        Assert.Equal(2, Highest(Assert.Single(saved.Elements!)), 9);
        Assert.True(hidden.Refusal == null, hidden.Refusal?.Detail);
        Assert.Empty(Assert.Single(hidden.Elements!).Meshes);
        Assert.True(shown.Refusal == null, shown.Refusal?.Detail);
        var shownMesh = Assert.Single(shown.Elements!);
        Assert.Equal(3, Highest(shownMesh), 9);
        Assert.Equal(8.5, ClosedSolid.Volume(shownMesh.Meshes, 1e-8), 8);
    }

    // What the file stores for the joined shape is held against its members by its box: a joined shape that is not that of the
    // two members is no combination of them, and the family is not computed.
    [SkippableFact]
    public void ACombinationWhoseStoredShapeHasNotTheBoxOfItsMembersIsRefused()
    {
        var computed = ElementMeshes.ComputeFamilyType(WithACombination(storedShapeIsTheFirstMemberOnly: true), 0);

        Assert.Null(computed.Elements);
        Assert.Equal("saved-state-mismatch", computed.Refusal!.Code);
        Assert.Equal("element 99999", computed.Refusal.Detail);
    }

    private const int Unread = 90, UnreadSketch = 91, UnreadLine = 92, ShowDimension = 95;
    private const string UnreadMessage = "curve of blend 90";

    // A void of the combination that the reader could not read: drawn in a sketch of its own on the level, shown only by a dimension to
    // a plane that moves. The file stores nothing else about it.
    private static FamilyRecords WithUnreadVoid(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Linear(ShowDimension, 0, 28, [(2, 0, -1), (3, 0, -1)], [0], [-1], [1])],
            Referrers = [.. leaf.Referrers,
                new(Unread, "BlendElem", "Element.m_id", Unread), new(Unread, "BlendElem", "Element.m_famId", 1),
                new(Unread, "BlendElem", "BlendElem.m_sketchIds", UnreadSketch),
                new(UnreadSketch, "VarSketch", "SketchBase.m_userId", Unread),
                new(UnreadSketch, "VarSketch", "std::pair< ElementId, int >.first", ShowDimension),
                new(UnreadLine, "CurveElem", "SketchMembership.GroupMembership.m_groupId", UnreadSketch),
                new(Combination, "FamilyGeomCombination", "FamilyGeomCombination.m_members", Unread),
                new(ShowDimension, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", UnreadLine)],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [UnreadSketch] = new([0, 0, 1], new(7, -1, -1)) },
            Combinations = [new(Combination, [Extrusion, Unread], Voids: [Unread])],
            UnreadMembers = new Dictionary<int, string> { [Unread] = UnreadMessage },
            UnsupportedContent = [UnreadMessage],
        };
        return change == null ? records : change(records);
    }

    [Fact]
    public void AVoidNoRelationMovesIsTakenAsTheFileStoresIt()
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithUnreadVoid());

        Assert.Null(refusal);
        Assert.Equal([Unread], model!.Frozen.Keys);
        Assert.Equal([Extrusion, Unread], Assert.Single(model.Combinations).Members);
    }

    [Fact]
    public void AMemberThatIsNoCombinationMemberStaysRefused() =>
        AssertRefused(WithUnreadVoid(records => records with { Combinations = [], }), "unsupported-construct", UnreadMessage);

    [Theory]
    [InlineData("alignment")]
    [InlineData("label")]
    [InlineData("moving plane")]
    [InlineData("parameter")]
    [InlineData("pattern")]
    [InlineData("unnamed field")]
    [InlineData("no sketch")]
    [InlineData("foreign sketch")]
    [InlineData("picked edge")]
    [InlineData("joined curve")]
    [InlineData("paired curve")]
    public void AMemberSomethingMayMoveStaysRefused(string what) => AssertRefused(WithUnreadVoid(records => what switch
    {
        // An equality to a form that moves.
        "alignment" => records with { Referrers = [.. records.Referrers, new(30, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", UnreadLine)] },
        // A dimension that a label drives.
        "label" => records with
        {
            Dimensions = [.. records.Dimensions.Where(d => d.Id != ShowDimension),
                SyntheticFamily.Linear(ShowDimension, 0, 8, [(2, 0, -1), (3, 0, -1)], [0], [SyntheticFamily.Width], [1])],
        },
        // A sketch on a plane that a label can move.
        "moving plane" => records with { SketchPlanes = new Dictionary<int, FamilySketchPlane> { [UnreadSketch] = new([0, 0, 1], new(8, -1, -1)) } },
        // A label that gives the member a visibility or a material.
        "parameter" => records with { Associations = [.. records.Associations, new(Unread, 1, SyntheticFamily.Width)] },
        "pattern" => records with { Referrers = [.. records.Referrers, new(70, "Pattern", "Pattern.m_elemId", Unread)] },
        "unnamed field" => records with { Referrers = [.. records.Referrers, new(Unread, "BlendElem", "BlendElem.m_path", 41)] },
        "no sketch" => records with { Referrers = [.. records.Referrers.Where(r => r.Field != "BlendElem.m_sketchIds")] },
        // A curve of the sketch that goes with another form or with a curve of another sketch.
        "picked edge" => records with { Referrers = [.. records.Referrers, new(UnreadLine, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", Extrusion)] },
        "joined curve" => records with { Referrers = [.. records.Referrers, new(UnreadLine, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 41)] },
        // A pair of a sketch may name one of its dimensions, and nothing else.
        "paired curve" => records with { Referrers = [.. records.Referrers, new(UnreadSketch, "VarSketch", "std::pair< ElementId, int >.first", 41)] },
        _ => records with { Referrers = [.. records.Referrers, new(77, "VarSketch", "SketchBase.m_userId", Unread)] },
    }), "unsupported-construct", UnreadMessage);
}
