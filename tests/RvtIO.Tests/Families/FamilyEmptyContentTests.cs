using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family can hold nothing that is drawn in any type (parts that only exist for schedules):
/// its instances are no part of the shape, and what only places them moves nothing.</summary>
public class FamilyEmptyContentTests
{
    private const int Instance = 60, Symbol = 61, Choice = 90;
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    // The family 999 of Symbol, and the family 998 of the symbol 66.
    private static readonly FamilySymbolRecord[] Symbols =
    [
        new(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>
        {
            [1] = new([0, 0, 0], [1, 0, 0]), [3] = new([0, 0, 0], [0, 1, 0]), [4] = new([0, 0, 0], [0, 0, 1]),
        }),
        new(66, 998, [], new Dictionary<int, FamilyLocalPlane>()),
    ];

    private static FamilyData Document(FamilyElementFacts[]? facts = null, FamilyRecords? records = null, bool read = true,
        RvtFamilyTypes? types = null) =>
        new() { Elements = facts ?? [], ElementRecordsRead = read, Records = records, Types = types };

    private static FamilyDocumentTree Tree(FamilyData data, params (long Family, FamilyData Data)[] loaded) =>
        new(data, family => loaded.Where(item => item.Family == family).Select(item => Tree(item.Data)).FirstOrDefault());

    private static FamilyElementFacts Nested(int id, bool geometry = false) =>
        new(id, "FamilyInstance", true, geometry, false, true, false);

    private static FamilyInstanceRecord Placed(int id, int symbol = Symbol, int host = -1, FamilyReference? follows = null,
        double[]? normal = null) =>
        new(id, symbol, symbol, [0, 0, 0], Identity, host, follows, normal);

    private static FamilyRecords Instances(params FamilyInstanceRecord[] instances) =>
        SyntheticFamily.Leaf() with { Instances = instances, Symbols = Symbols };

    private static FamilyData Part() => Document();

    private static FamilyData Solid() => Document([new(1, "ExtrusionElem", true, true, false, true, false)]);

    [Fact]
    public void AFamilyWithoutContentDrawsNothing() => Assert.True(FamilyEmptyContent.DrawsNothing(Tree(Document())));

    [Fact]
    public void AFamilyWhoseElementsWereNotReadIsNotKnownToDrawNothing() =>
        Assert.False(FamilyEmptyContent.DrawsNothing(Tree(Document(read: false))));

    [Theory]
    // void, shown in Fine, hidden by the saved type, draws nothing
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(false, false, false, true)]
    // A void can cut what the family is placed in.
    [InlineData(true, true, false, false)]
    public void AFormCounts(bool cutting, bool shown, bool hidden, bool nothing) =>
        Assert.Equal(nothing, FamilyEmptyContent.DrawsNothing(Tree(Document([new(1, "ExtrusionElem", true, true, cutting, shown, hidden)]))));

    [Fact]
    public void AFamilyOfInstancesOfFamiliesThatDrawNothingDrawsNothing()
    {
        var family = Document([Nested(Instance)], Instances(Placed(Instance)));

        Assert.True(FamilyEmptyContent.DrawsNothing(Tree(family, (999, Part()))));
        Assert.False(FamilyEmptyContent.DrawsNothing(Tree(family)));
        Assert.False(FamilyEmptyContent.DrawsNothing(Tree(family, (999, Solid()))));
        Assert.False(FamilyEmptyContent.DrawsNothing(Tree(Document([Nested(Instance, geometry: true)], Instances(Placed(Instance))), (999, Part()))));
        // Without records the families the instances are of are not known.
        Assert.False(FamilyEmptyContent.DrawsNothing(Tree(Document([Nested(Instance)]), (999, Part()))));
    }

    [Theory]
    // the symbol one of the types gives the parameter that chooses the type of the instance, draws nothing
    [InlineData(Symbol, true)]
    [InlineData(66, false)]
    [InlineData(null, false)]
    public void AParameterThatChoosesTheTypeCanOnlyChooseWhatDrawsNothing(int? second, bool nothing)
    {
        RvtFamilyType Type(string name, int? symbol) => new(name,
            [new Parameter(new Definition { Id = Choice }) { Id = Choice, StorageType = StorageType.ElementId, Value = symbol }]);
        var records = Instances(Placed(Instance)) with { Associations = [new(Instance, -1, Choice)] };
        var family = Document([Nested(Instance)], records, types: new RvtFamilyTypes(0, [Type("a", Symbol), Type("b", second)]));

        Assert.Equal(nothing, FamilyEmptyContent.InstanceDrawsNothing(Tree(family, (999, Part()), (998, Solid())), Instance));
    }

    // In a loaded family the holding family can give a parameter that chooses a type one that its own types do not list.
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void AnInstanceThatDrawsNothingIsEmptyInALoadedFamilyOnlyWithAFixedType(bool chosen, bool root, bool empty)
    {
        var records = Instances(Placed(Instance) with { Shown = true }) with { Associations = chosen ? [new(Instance, -1, Choice)] : [] };
        var types = new RvtFamilyTypes(0, [new("", [new Parameter { Id = Choice, StorageType = StorageType.ElementId, Value = Symbol }])]);
        var family = Document([Nested(Instance)], records, types: types);

        Assert.Equal(empty, FamilyRecordReader.EmptyInstances(Tree(family, (999, Part())), loaded: !root).Contains(Instance));
    }

    [Theory]
    [InlineData(false, 66, false)]
    [InlineData(true, 66, false)]
    [InlineData(false, 67, false)]
    [InlineData(true, 67, false)]
    [InlineData(false, Symbol, true)]
    [InlineData(true, Symbol, true)]
    public void ASelectorOnEitherSymbolParticipatesInTheEmptinessProof(bool master, int choice, bool empty)
    {
        const int Master = 62;
        var association = new FamilyAssociation(master ? Master : Symbol, -1, Choice);
        var records = Instances(Placed(Instance) with { MasterSymbolId = Master }) with
        {
            Symbols = [Symbols[0] with { Associations = master ? [] : [association] },
                Symbols[0] with { Id = Master, Associations = master ? [association] : [] }, Symbols[1]],
        };
        RvtFamilyType Type(int symbol) => new("", [new Parameter { Id = Choice, StorageType = StorageType.ElementId, Value = symbol }]);
        var types = new RvtFamilyTypes(0, [Type(Symbol), Type(choice)]);
        var family = Document([Nested(Instance)], records, types: types);
        Assert.Equal(empty, FamilyEmptyContent.DrawsNothing(Tree(family, (999, Part()), (998, Solid()))));
    }

    // A loaded family that chooses the type of an instance of its own by a parameter can be given one that draws.
    [Theory]
    // a parameter the instance takes; one its symbol takes; only what shows the instance
    [InlineData(500, false, false)]
    [InlineData(null, true, false)]
    [InlineData((int)BuiltInParameter.IS_VISIBLE_PARAM, false, true)]
    public void AnInstanceThatHandsAParameterToAFamilyThatChoosesTypesIsNotKnownToDrawNothing(int? taken, bool ofTheSymbol,
        bool nothing)
    {
        var chooses = Document(records: SyntheticFamily.Leaf() with { Associations = [new(70, -1, 91)] });
        var records = Instances(Placed(Instance)) with
        {
            Associations = taken is int property ? [new(Instance, property, Choice)] : [],
            Symbols = ofTheSymbol ? [Symbols[0] with { Associations = [new(Symbol, 500, Choice)] }, Symbols[1]] : Symbols,
        };

        Assert.Equal(nothing, FamilyEmptyContent.InstanceDrawsNothing(
            Tree(Document([Nested(Instance)], records), (999, chooses)), Instance));
    }

    // A family of a group of drawings, whose records the model does not read: a group of something unknown.
    internal static RvtDocument Drawing(bool read = true, params FamilyElementFacts[] besides)
    {
        var records = Group(SyntheticFamily.Leaf(), 500, 501);
        var info = new RevitFileInfo();
        info.Family = new FamilyData
        {
            Elements = [new(500, "ElementGroup", false, false, false, null, null), new(501, "CurveElem", false, false, false, null, null), .. besides],
            ElementRecordsRead = read, Records = records,
            Types = new RvtFamilyTypes(0, [new("a", []), new("b", [])]),
        };
        return RvtDocument.FromInfo(info);
    }

    [Fact]
    public void EveryTypeOfAFamilyThatDrawsNothingIsEmptyWhateverItsRecordsSay()
    {
        var document = Drawing();

        for (int type = 0; type < 2; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);
            Assert.Null(computed.Refusal);
            Assert.Empty(computed.Elements!);
        }
    }

    [Theory]
    // a void, an instance that only cuts, a form that the saved type hides, an element whose geometry is not known
    [InlineData("void")]
    [InlineData("cuts")]
    [InlineData("hidden")]
    [InlineData("unknown")]
    [InlineData("unread")]
    public void AFamilyThatCanDrawSomethingIsStillRefusedForItsRecords(string content)
    {
        FamilyElementFacts[] besides = content switch
        {
            "void" => [new(1, "ExtrusionElem", true, true, true, true, false)],
            "cuts" => [new(1, "FamilyInstance", true, false, false, true, false, OnlyCuts: true)],
            "hidden" => [new(1, "ExtrusionElem", true, true, false, true, true)],
            "unknown" => [new(1, "SomeElem", false, true, false, null, null)],
            _ => [],
        };

        Assert.NotNull(ElementMeshes.ComputeFamilyType(Drawing(content != "unread", besides), 1).Refusal);
    }

    private static FamilyRecords With(FamilyInstanceRecord[] instances, params FamilyDimensionRecord[] dimensions) =>
        Instances(instances) with { Dimensions = [.. SyntheticFamily.Leaf().Dimensions, .. dimensions] };

    private static FamilyRecords Group(FamilyRecords records, int group, int member) =>
        records.Add(new FamilyReferrer(group, "ElementGroup", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", member))
            .Add(new FamilyReferrer(member, "FamilyInstance", "ElementGroupMembership.GroupMembership.m_groupId", group));

    private static void AssertBuilt(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal);
        Assert.Empty(model!.Placements);
        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 5, [101] = 4 }).Refusal);
    }

    private static void AssertRefused(FamilyRecords records, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Contains(detail, refusal!.Detail);
    }

    // A parameter of the family changes the loaded one in the instance.
    private static FamilyRecords Changed(FamilyRecords records, int instance = Instance) =>
        records with { Associations = [.. records.Associations, new(instance, 500, 100)] };

    // The centre plane and the level never move, so a lock to them holds only the instance, whatever it is locked by.
    [Fact]
    public void ALockOfAnInstanceNoTypeShowsToPlanesThatStayMovesNothing() => AssertBuilt(Changed(With([Placed(Instance)],
        SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 9, 0)), SyntheticFamily.Alignment(63, 2, (7, 0, -1), (Instance, 9, 0)))));

    // An instance nothing changes goes with the one plane it is locked to along an axis.
    [Fact]
    public void ALockToOnePlaneThatMovesPlacesOnlyAnInstanceNothingChanges()
    {
        var records = With([Placed(Instance)], SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 9, 0)));

        AssertBuilt(records);
        // Whether the plane would go where a changed loaded family puts that part of the instance is not known.
        AssertRefused(Changed(records), "62");
        AssertRefused(records with { Symbols = [Symbols[0] with { Associations = [new(Symbol, 500, 100)] }, Symbols[1]] }, "62");
    }

    // The planes 9, pinned, and 10, with the records given.
    private static FamilyRecords Between(FamilyRecords records) => records with
    {
        Planes = [.. records.Planes, new(9, "RefPlane", 12, [-3, 0, 0], [1, 0, 0], Pinned: true), new(10, "RefPlane", 12, [3, 0, 0], [1, 0, 0])],
    };

    // A pinned plane holds what a dimension ties to it, so the centre plane moves from it.
    [Fact]
    public void ACentrePlaneHeldFromAPinnedPlaneDoesNotStay() => AssertRefused(Between(Changed(With([Placed(Instance)],
        SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 9, 0)),
        SyntheticFamily.Linear(63, 0, 136, [(9, 0, -1), (1, 0, -1), (10, 0, -1)], [2, 2], [-1, -1], [3, 3])))), "62");

    // A plane that a length or a lock holds from one that stays goes where that says, so a lock of an instance to it places
    // only the instance, whatever the instance is and whatever the part of it the lock names.
    [Theory]
    // a labelled length; a locked one; a length the family computes from others holds nothing
    [InlineData(100, 0, false, true)]
    [InlineData(-1, 1, false, true)]
    [InlineData(100, 0, true, false)]
    public void ALockToAPlaneHeldFromOneThatStaysPlacesOnlyTheInstance(int parameter, int segment, bool driven, bool built)
    {
        var length = SyntheticFamily.Linear(63, 0, 8, [(9, 0, -1), (10, 0, -1)], [segment], [parameter], [6]);
        if (driven) length = length with { DrivenSegments = new HashSet<int> { 0 } };
        var records = Between(Changed(With([Placed(Instance)],
            SyntheticFamily.Alignment(62, 0, (10, 0, -1), (Instance, 9, 0)), length)));

        if (built) AssertBuilt(records);
        else AssertRefused(records, "62");
    }

    [Fact]
    public void LocksToTwoPlanesAlongAnAxisAreStillRead() => AssertRefused(With([Placed(Instance)],
        SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 9, 0)), SyntheticFamily.Alignment(63, 0, (1, 0, -1), (Instance, 9, 0))), "62");

    // An array holds its copies by a dimension between their groups.
    [Fact]
    public void WhatHoldsEmptyInstancesAmongThemselvesMovesNothing()
    {
        var array = new FamilyDimensionRecord(72, false, [1, 0, 0], 76, [0], [new(70, 0, -1), new(71, 0, -1)], [-1], [0], new HashSet<int>());
        var records = With([Placed(Instance), Placed(63)], array,
            SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 9, 0)), SyntheticFamily.Alignment(64, 0, (1, 0, -1), (63, 9, 0)));

        AssertBuilt(Group(Group(records, 70, Instance), 71, 63));
        // Held together, they could carry a plane that moves with one of them to the other.
        AssertRefused(Group(Group(records.Add(SyntheticFamily.Alignment(65, 0, (3, 0, -1), (63, 1, -1))), 70, Instance), 71, 63), "72");
    }

    // An instance with a width of its own, 2 where the symbol it was made from has 4, locked by both sides to the two planes
    // the width of the family moves.
    private static FamilyRecords Stretched(double width = 2, FamilyInstanceRecord[]? others = null, int to = 2,
        params FamilyDimensionRecord[] more)
    {
        FamilySymbolRecord Sides(int id, double half) => new(id, 999, [], new Dictionary<int, FamilyLocalPlane>
        {
            [1] = new([-half, 0, 0], [1, 0, 0]), [2] = new([half, 0, 0], [1, 0, 0]),
        });
        var records = With([Placed(Instance) with { SymbolId = 67 }, .. others ?? []],
            [SyntheticFamily.Alignment(62, 0, (to, 0, -1), (Instance, 1, -1)),
                SyntheticFamily.Alignment(63, 0, (3, 0, -1), (Instance, 2, -1)), .. more]);
        return records with
        {
            Symbols = [Sides(Symbol, 2), Sides(67, width / 2)],
            // A plane that nothing places: a parameter does not hold it where it is.
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [-1, 0, 0], [1, 0, 0])],
        };
    }

    [Fact]
    public void AnInstanceNoTypeShowsThatStretchesWithThePlanesItIsLockedToMovesNothing() => AssertBuilt(Stretched());

    [Fact]
    public void HiddenInstancesDoNotRescanUnrelatedDimensions()
    {
        const int Count = 512;
        var records = Stretched();
        var references = new CountedWitnesses([new(1, 0, -1), new(2, 0, -1)]);
        FamilyDimensionRecord[] dimensions = [.. records.Dimensions, .. Enumerable.Range(0, Count)
            .Select(i => SyntheticFamily.Linear(2000 + i, 0, 8, [(1, 0, -1), (2, 0, -1)], [0], [-1], [1])
                with { References = references })];
        var pruned = FamilyEmptyContent.Prune(records with
        {
            Instances = [.. records.Instances!, .. Enumerable.Range(0, Count).Select(i => Placed(1000 + i))],
            Dimensions = dimensions,
        });

        Assert.Equal(dimensions.Where(dimension => dimension.Id is not (62 or 63)), pruned.Dimensions);
        Assert.True(references.Reads < 32 * Count, $"Pruning read {references.Reads} unrelated witnesses.");
    }

    // Many stretched instances, each named by its own locks, beside many referrers that name none of them: each is pruned as one
    // instance is, and the referrers of a dropped dimension go with it. An instance another element refers to keeps its locks.
    [Fact]
    public void ManyStretchedInstancesAmongUnrelatedReferrersArePrunedAsOne()
    {
        const int Count = 1000;
        var records = Stretched();
        var copies = Enumerable.Range(0, Count).Select(i => 1000 + i).ToArray();
        FamilyDimensionRecord[] locks = [.. copies.SelectMany((id, i) =>
            new[] { SyntheticFamily.Alignment(3000 + 2 * i, 0, (2, 0, -1), (id, 1, -1)), SyntheticFamily.Alignment(3001 + 2 * i, 0, (3, 0, -1), (id, 2, -1)) })];
        var unrelated = Enumerable.Range(0, 8 * Count).Select(i => new FamilyReferrer(5000 + i, "Other", "Other.m_field", 6000 + i)).ToArray();
        var keeper = new FamilyReferrer(7777, "Other", "Other.m_field", copies[0]);
        // A row of a lock that is dropped (the second copy's first lock) goes with it.
        var named = new FamilyReferrer(3002, "Dimension", "Dimension.m_ref", 1);
        var pruned = FamilyEmptyContent.Prune(records with
        {
            Instances = [.. records.Instances!, .. copies.Select(id => Placed(id) with { SymbolId = 67 })],
            Dimensions = [.. records.Dimensions, .. locks],
            Referrers = [.. records.Referrers, .. unrelated, keeper, named],
        });

        // The first copy stays with its locks, the others lose theirs as the one instance does.
        var kept = locks.Take(2).Select(d => d.Id);
        Assert.Equal(records.Dimensions.Where(d => d.Id is not (62 or 63)).Select(d => d.Id).Concat(kept),
            pruned.Dimensions.Select(d => d.Id));
        Assert.Equal(records.Referrers.Count + unrelated.Length + 1, pruned.Referrers.Count);
        Assert.Contains(keeper, pruned.Referrers);
        Assert.DoesNotContain(named, pruned.Referrers);
    }

    private sealed class CountedWitnesses(IReadOnlyList<FamilyReference> source) : IReadOnlyList<FamilyReference>
    {
        public int Reads { get; private set; }
        public int Count => source.Count;
        public FamilyReference this[int index] { get { Reads++; return source[index]; } }
        public IEnumerator<FamilyReference> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void AssertHeld(FamilyRecords records)
    {
        var (model, _) = FamilyModelBuilder.Build(records);

        Assert.True(model == null || FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 5, [101] = 4 }).Refusal != null);
    }

    // Each of these keeps the locks: a width that is that of the symbol it was made from, so nothing says it stretches;
    // another relation that names it; something standing on it.
    [Theory]
    [InlineData("width")]
    [InlineData("relation")]
    [InlineData("standing")]
    public void ALockedInstanceThatMayNotStretchStillHoldsItsPlanes(string guard) => AssertHeld(guard switch
    {
        "width" => Stretched(width: 4),
        "relation" => Stretched(more: SyntheticFamily.Linear(64, 0, 8, [(1, 0, -1), (Instance, 1, -1)], [0], [100], [1])),
        _ => Stretched(others: [Placed(63, host: Instance)]),
    });

    // A parameter binding other than its visibility can change the geometry of the instance, and a work plane that hosts it
    // can move its origin: the width the instance has in the saved type is not one it stretches with its locks.
    [Theory]
    [InlineData("binding")]
    [InlineData("symbol-binding")]
    [InlineData("hosted")]
    public void ALockedStretchedInstanceThatIsBoundOrHostedKeepsItsLocks(string guard) => AssertHeld(guard switch
    {
        "binding" => Changed(Stretched()),
        "symbol-binding" => Stretched() with { Symbols = [Stretched().Symbols![0] with { Associations = [new(Symbol, 500, 100)] }, Stretched().Symbols![1]] },
        _ => Stretched() with { Instances = [Stretched().Instances![0] with { HostId = 52, HostNormal = [0, 0, 1] }] },
    });

    // A work plane that follows a reference plane moves the instance along the normal of that plane only, which the locks
    // along another axis do not measure. One square to the axis of the locks, one an angle turns, or one that is no reference
    // plane of the family square to that axis keeps them.
    [Theory]
    [InlineData(1, false, "square", true)]
    [InlineData(0, false, "square", false)]
    [InlineData(1, true, "square", false)]
    [InlineData(1, false, "none", false)]
    [InlineData(1, false, "another way", false)]
    public void ALockedStretchedInstanceOnAPlaneThatMovesItAcrossItsLocksMovesNothing(int axis, bool turned, string plane, bool left)
    {
        var records = Stretched();
        double[] normal = axis == 0 ? [1, 0, 0] : [0, 1, 0];
        records = records with
        {
            Planes = plane == "none" ? records.Planes
                : [.. records.Planes, new(50, "DatumPlane", 0, [0, 0, 0], plane == "square" ? normal : [0, 0, 1])],
            Instances = [records.Instances![0] with { HostId = 52, Host = new(50, -1, -1), HostNormal = normal }],
            AngularDimensions = turned ? [new(70, [new(50, -1, -1), new(1, -1, -1)], -1, 0, 0, 0, false)] : null,
        };

        Assert.Equal(!left, FamilyEmptyContent.Prune(records).Dimensions.Any(dimension => dimension.Id == 62));
    }

    // A binding that moves no plane of the loaded family leaves the instance free to stretch.
    [Fact]
    public void ALockedStretchedInstanceWithAShapelessBindingMovesNothing() =>
        AssertBuilt(Changed(Stretched()) with { ShapelessBindings = new HashSet<(int, long)> { (Instance, 500) } });

    // What only shows or hides the instance changes none of its geometry.
    [Fact]
    public void ALockedStretchedInstanceBoundOnlyToItsVisibilityMovesNothing() =>
        AssertBuilt(Stretched() with { Associations = [new(Instance, (long)BuiltInParameter.IS_VISIBLE_PARAM, 90)] });

    // Revit may carry with the instance a plane that nothing else drives: the locks of a plane that only an unlocked
    // length measures, or no length at all, are kept; a locked length drives it.
    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void TheLocksOfAStretchedInstanceAreLeftOutOnlyWherePlanesAreDrivenWithoutThem(int? length, bool left)
    {
        var records = Stretched(to: 9, more: length is int flags
            ? [SyntheticFamily.Linear(64, 0, 8, [(1, 0, -1), (9, 0, -1)], [flags], [-1], [1])] : []);

        Assert.Equal(!left, FamilyEmptyContent.Prune(records).Dimensions.Any(dimension => dimension.Id == 62));
    }

    [Fact]
    public void ALabelledDimensionToAnEmptyInstanceIsStillRead() => AssertRefused(
        With([Placed(Instance)], SyntheticFamily.Linear(62, 0, 8, [(1, 0, -1), (Instance, 9, 0)], [0], [100], [1])), "62");

    [Fact]
    public void ADimensionThatOnlyShowsTheDistanceToAnEmptyInstanceMovesNothing() => AssertBuilt(
        With([Placed(Instance)], SyntheticFamily.Linear(62, 0, 8, [(3, 0, -1), (Instance, 9, 0)], [0], [-1], [1])));

    // A shared part of a part is an instance of the family too.
    [Fact]
    public void APartNoTypeShowsOfAnInstanceMovesNothingWithIt()
    {
        var records = Changed(With([Placed(Instance), Placed(63)], SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1))));

        AssertBuilt(records.Add(new FamilyReferrer(63, "FamilyInstance", "FamilyInstance.m_superInstanceId", Instance)));
    }

    // A form no type draws, 80, with a sketch of its own, 81: a plane of the sketch 82, a line 83 of it and a dimension 84 of
    // the sketch between the two, which names a plane nothing reads.
    private static FamilyRecords Undrawn(params FamilyDimensionRecord[] dimensions)
    {
        var leaf = SyntheticFamily.Leaf();
        FamilyReferrer Member(int member, string className, string by) => new(member, className, by + "Membership.GroupMembership.m_groupId", 81);
        return leaf with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Lines = [.. leaf.Lines, new(83, 81, true, [0, 0, 0], [0, 1, 0])],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Linear(84, 0, 8, [(82, 0, -1), (83, 0, -1)], [1], [-1], [1]), .. dimensions],
            Referrers = [.. leaf.Referrers, new(81, "VarSketch", "SketchBase.m_userId", 80), Member(82, "ProfileRefPlane", "Sketch"),
                Member(83, "CurveElem", "Sketch"), Member(84, "LinearDimString", "Sketch"), new(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82),
                new(87, "SketchPlane", "SketchPlane.m_userId", 81), new(81, "VarSketch", "Sketch.m_sketchPlaneId", 87)],
        };
    }

    // A locked dimension between the profile plane and the line of the profile sketch of a sweep no type draws places nothing that
    // is drawn, unless something ties that sketch to the rest of the family.
    [Theory]
    [InlineData("")]
    [InlineData("alignment")]
    [InlineData("angle")]
    [InlineData("arc alignment")]
    [InlineData("a work plane on its line")]
    [InlineData("a drawn sweep of the same profile")]
    [InlineData("another undrawn profile")]
    public void ADimensionInsideTheProfileOfAnUndrawnSweepIsLeftOutUnlessTheSketchIsTied(string tie)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Lines = [.. leaf.Lines, new(83, 81, true, [0, 0, 0], [0, 1, 0])],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Linear(84, 0, 8, [(82, 0, -1), (83, 0, -1)], [1], [-1], [1])],
            Referrers = [.. leaf.Referrers, new(80, "SweepElem", "ProfileData.m_profileSketchId", 81),
                new(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82)],
        };

        if (tie == "")
        {
            AssertBuilt(records);
            return;
        }
        var (model, refusal) = FamilyModelBuilder.Build(tie switch
        {
            "alignment" => records.Add(SyntheticFamily.Alignment(86, 0, (3, 0, -1), (83, 0, -1))),
            "angle" => records with { AngularDimensions = [new(86, [new(83, 0, -1), new(3, 0, -1)], -1, 0, 12, FamilyRules.LockedSegmentFlag, false)] },
            "arc alignment" => records with { ArcAlignments = [new(86, new(83, 0, -1), new(3, 0, -1), 0)] },
            "a work plane on its line" => records with
            {
                SketchPlanes = new Dictionary<int, FamilySketchPlane>(records.SketchPlanes) { [88] = new([1, 0, 0], new(83, 0, -1)) },
            },
            "another undrawn profile" => (records with
            {
                UndrawnForms = new HashSet<int> { 80, 90 },
                Lines = [.. records.Lines, new(93, 91, true, [0, 0, 0], [0, 1, 0])],
            }).Add(SyntheticFamily.Linear(94, 0, 8, [(83, 0, -1), (93, 0, -1)], [1], [-1], [1]))
                .Add(new FamilyReferrer(90, "SweepElem", "ProfileData.m_profileSketchId", 91)),
            _ => records.Add(new FamilyReferrer(89, "SweepElem", "ProfileData.m_profileSketchId", 81)),
        });

        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    // A form no type draws, 80, whose face holds the plane of the path of the drawn sweep: the plane follows the form, so the form
    // is computed with it, and without that host it is dropped as any other.
    [Fact]
    public void AFormNoTypeDrawsThatHoldsThePlaneOfADrawnFormStays()
    {
        var pi = SyntheticSweep.Pi();
        var host = SyntheticFamily.Leaf().Extrusions[0] with { Id = 80 };
        var records = pi with
        {
            Extrusions = [.. pi.Extrusions, host],
            UndrawnForms = new HashSet<int> { 80 },
            Sweeps = [pi.Sweeps![0] with { PathHost = new FamilyReference(80, 0, -1) }],
        };

        Assert.Contains(FamilyEmptyContent.Prune(records).Extrusions, form => form.Id == 80);
        Assert.DoesNotContain(FamilyEmptyContent.Prune(records with { Sweeps = pi.Sweeps }).Extrusions, form => form.Id == 80);
    }

    // A void that cuts the stand-in of a family is the shape of that family: no dimension need name it for it to stay.
    [Fact]
    public void AVoidThatCutsAStandInStaysWithoutADimensionThatNamesIt()
    {
        var pi = SyntheticSweep.Pi();
        var host = SyntheticFamily.Leaf().Extrusions[0] with { Id = 80 };
        var records = pi with { Extrusions = [.. pi.Extrusions, host], UndrawnForms = new HashSet<int> { 80 } };

        Assert.DoesNotContain(FamilyEmptyContent.Prune(records).Extrusions, form => form.Id == 80);
        Assert.Contains(FamilyEmptyContent.Prune(records with { StandInVoids = new HashSet<int> { 80 } }).Extrusions, form => form.Id == 80);
    }

    [Fact]
    public void ASketchOfAFormNoTypeDrawsMovesNothing() => AssertBuilt(Undrawn(
        // A lock of what is in it to a plane that stays moves nothing either.
        SyntheticFamily.Alignment(85, 0, (1, 0, -1), (83, 0, -1))));

    // The dimension manager computes this distance from other constraints, whatever the sketch is tied to.
    [Fact]
    public void ADrivenLengthToThePlaneOfAnUndrawnProfileMovesNothing()
    {
        var records = Undrawn(SyntheticFamily.Alignment(85, 0, (3, 0, -1), (83, 0, -1)));
        records = records with
        {
            Dimensions = [.. records.Dimensions.Where(d => d.Id != 84),
                SyntheticFamily.Linear(84, 0, 8, [(82, 0, -1), (83, 0, -1)], [0], [-1], [1])
                    with { DrivenSegments = new HashSet<int> { 0 } }],
        };

        AssertBuilt(records);
        // Drawn, the form is not read, and the length to its plane is.
        AssertRefused(records with { UndrawnForms = new HashSet<int>() }, "84");
    }

    // The circle 83 of the profile sketch of the undrawn form, and an unlocked, unlabelled distance 84 from its centre to the
    // plane 82 the profile stands on, which the dimension manager does not compute from others.
    private static FamilyRecords UndrawnCircle()
    {
        // The centre is held along another axis to a plane that moves, so that the sketch reaches out of the form.
        var records = Undrawn(SyntheticFamily.Alignment(85, 1, (6, 0, -1), (83, 1, -1)))
            .Add(new FamilyReferrer(80, "SweepElem", "ProfileData.m_profileSketchId", 81));
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id != 83),
                new(83, 81, false, [1, 0, 0], [1, 0, 0], new FamilyArc([0, 0, 0], [1, 0, 0], [0, 1, 0], 1, 0, 2 * Math.PI))],
            Dimensions = [.. records.Dimensions.Where(d => d.Id != 84), CentreToPlane(84, 0)],
        };
    }

    private static FamilyDimensionRecord CentreToPlane(int id, int axis) =>
        SyntheticFamily.Linear(id, axis, 28, [(82, 0, -1), (83, 1, -1)], [0], [-1], [0]);

    [Fact]
    public void AnUnlockedDistanceFromTheCentreOfACircleOfAnUndrawnProfileToItsPlaneMovesNothing()
    {
        var records = UndrawnCircle();

        AssertBuilt(records);
        // Drawn, the form is read, and the distance to its plane with it.
        AssertRefused(records with { UndrawnForms = new HashSet<int>() }, "84");
    }

    [Theory]
    // another distance along the axis holds the centre; one across it does not
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void ADistanceFromTheCentreOfACircleIsLeftOutOnlyWhenNothingElseHoldsTheCentreAlongTheAxis(int axis, bool left)
    {
        var records = UndrawnCircle();
        records = records with { Dimensions = [.. records.Dimensions,
            SyntheticFamily.Linear(86, axis, 28, [(axis == 0 ? 3 : 5, 0, -1), (83, 1, -1)], [0], [-1], [0])] };

        if (left) AssertBuilt(records);
        else AssertRefused(records, "84");
    }

    [Fact]
    public void ADistanceFromTheCentreOfACircleOfAnotherSketchIsRead()
    {
        var records = UndrawnCircle();
        records = records with { Lines = [.. records.Lines.Select(line => line.Id == 83 ? line with { SketchId = 90 } : line)] };

        AssertRefused(records, "84");
    }

    // A locked or a labelled distance holds the centre.
    [Theory]
    [InlineData(1, -1)]
    [InlineData(0, 100)]
    public void ALockedOrLabelledDistanceFromTheCentreOfACircleIsRead(long segmentFlag, long parameter)
    {
        var records = UndrawnCircle();
        records = records with { Dimensions = [.. records.Dimensions.Where(d => d.Id != 84),
            SyntheticFamily.Linear(84, 0, 28, [(82, 0, -1), (83, 1, -1)], [segmentFlag], [parameter], [0])] };

        AssertRefused(records, "84");
    }

    // A distance that is read anyway is no candidate to leave out, and the family needs no look at its other records for it:
    // refusing it costs about what it does with the form drawn, however many other distances the family holds.
    [Fact]
    public void ADistanceThatIsReadAnywayIndexesNoDimensionOfTheFamily()
    {
        var records = UndrawnCircle();
        records = records with
        {
            Dimensions = [.. records.Dimensions.Where(d => d.Id != 84),
                SyntheticFamily.Linear(84, 0, 28, [(82, 0, -1), (83, 1, -1)], [1], [-1], [0]),
                .. Enumerable.Range(1000, 10_000).Select(id => SyntheticFamily.Linear(id, 0, 8, [(2, 0, -1), (3, 0, -1)], [0], [-1], [3]))],
        };

        long Allocated(FamilyRecords family)
        {
            FamilyModelBuilder.Build(family);
            long before = GC.GetAllocatedBytesForCurrentThread();
            var (model, refusal) = FamilyModelBuilder.Build(family);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Null(model);
            Assert.Contains("84", refusal!.Detail);
            return allocated;
        }

        long drawn = Allocated(records with { UndrawnForms = new HashSet<int>() });
        long undrawn = Allocated(records);

        Assert.True(undrawn < drawn * 1.25, $"{undrawn} bytes with the form undrawn, {drawn} with it drawn");
    }

    // The records are indexed once for all the distances that get that far, not once for each.
    [Fact]
    public void ManyDistancesFromCirclesOfAnUndrawnProfileIndexTheDimensionsOfTheFamilyOnce()
    {
        const int Circles = 500;
        var records = UndrawnCircle();
        records = records with
        {
            Lines = [.. records.Lines, .. Enumerable.Range(0, Circles).Select(i =>
                new FamilySketchLine(3000 + i, 81, false, [1, 0, 0], [1, 0, 0], new FamilyArc([0, 0, 0], [1, 0, 0], [0, 1, 0], 1, 0, 2 * Math.PI)))],
            Dimensions = [.. records.Dimensions,
                .. Enumerable.Range(0, Circles).Select(i => SyntheticFamily.Linear(2000 + i, 0, 28, [(82, 0, -1), (3000 + i, 1, -1)], [0], [-1], [0])),
                .. Enumerable.Range(10_000, 5_000).Select(id => SyntheticFamily.Linear(id, 0, 8, [(2, 0, -1), (3, 0, -1)], [0], [-1], [3]))],
        };

        FamilyModelBuilder.Build(records);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var (model, refusal) = FamilyModelBuilder.Build(records);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Null(refusal);
        Assert.NotNull(model);
        Assert.True(allocated < 50_000_000, $"{allocated} bytes");
    }

    // Each of these would tie the centre of the circle to something besides the plane, so the distance is read with it.
    public static TheoryData<string> WhatElseHoldsTheCentre() =>
        ["chain", "line", "end", "alignment", "slanted", "angle", "arc", "arc-second", "joint", "joint-other", "constraint", "sweep"];

    [Theory]
    [MemberData(nameof(WhatElseHoldsTheCentre))]
    public void ADistanceFromTheCentreOfACircleIsReadWhenSomethingElseHoldsTheCircle(string holder)
    {
        var records = UndrawnCircle();
        FamilyDimensionRecord Centre(params (int, int, int)[] references) => SyntheticFamily.Linear(84, 0, 28, references,
            [.. references.Skip(1).Select(_ => 0L)], [.. references.Skip(1).Select(_ => -1L)], [.. references.Skip(1).Select(_ => 0.0)]);
        records = holder switch
        {
            "chain" => Swap(records, Centre((82, 0, -1), (83, 1, -1), (3, 0, -1))),
            "line" => Swap(records, Centre((82, 0, -1), (83, 0, -1))),
            "end" => Swap(records, Centre((82, 0, -1), (83, 1, 0))),
            "alignment" => records with { Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(86, 0, (3, 0, -1), (83, 1, -1))] },
            "slanted" => records with { Dimensions = [.. records.Dimensions,
                SyntheticFamily.Linear(86, 0, 28, [(3, 0, -1), (83, 1, -1)], [0], [-1], [0]) with { Axis = [0.6, 0.8, 0] }] },
            "angle" => records with { AngularDimensions = [new(86, [new(83, 0, -1), new(3, 0, -1)], -1, 0, 0, 0, false)] },
            "arc" => records with { ArcAlignments = [new(86, new(83, 0, -1), new(3, 0, -1), 14)] },
            "arc-second" => records with { ArcAlignments = [new(86, new(3, 0, -1), new(83, 0, -1), 14)] },
            "joint" => records with { Joints = [new(83, 0, 90, 0)] },
            "joint-other" => records with { Joints = [new(90, 0, 83, 0)] },
            "constraint" => records with { Constraints = [new(81, "HorVer")] },
            "sweep" => records.Add(new FamilyReferrer(89, "SweepElem", "ProfileData.m_profileRefPlaneId", 82)),
            _ => throw new ArgumentException(holder),
        };

        AssertRefused(records, "84");
    }

    private static FamilyRecords Swap(FamilyRecords records, FamilyDimensionRecord dimension) =>
        records with { Dimensions = [.. records.Dimensions.Where(d => d.Id != dimension.Id), dimension] };

    // Which end of the dimension the plane is at does not matter.
    [Fact]
    public void ADistanceFromTheCentreOfACircleToThePlaneIsLeftOutWhicheverEndTheCentreIsAt()
    {
        var records = Swap(UndrawnCircle(), SyntheticFamily.Linear(84, 0, 28, [(83, 1, -1), (82, 0, -1)], [0], [-1], [0]));

        AssertBuilt(records);
    }

    // A dimension of no segment measures nothing to leave out.
    [Fact]
    public void ADimensionOfNoSegmentToAnUndrawnProfilePlaneIsRead()
    {
        var records = Swap(UndrawnCircle(), SyntheticFamily.Linear(84, 0, 28, [(82, 0, -1)], [], [], []));

        AssertRefused(records, "84");
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.5)]
    public void AnUnlockedChainKeepsTheDepthOfTheDrawnForm(double frontOffset)
    {
        const long FrontOffset = 102;
        var leaf = SyntheticFamily.Leaf();
        var records = (leaf with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Dimensions = [.. leaf.Dimensions.Where(d => d.Id is not (22 or 23)),
                SyntheticFamily.Linear(85, 1, 8, [(5, 0, -1), (4, 0, -1)], [0], [FrontOffset], [0.5]),
                SyntheticFamily.Linear(86, 1, 8, [(5, 0, -1), (6, 0, -1), (82, 0, -1)], [0, 0], [-1, -1], [1, 1])
                    with { DrivenSegments = new HashSet<int> { 1 } }],
        }).Add(new FamilyReferrer(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82));

        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [100] = 3, [101] = 2, [FrontOffset] = frontOffset });
        Assert.Null(solution.Refusal);
        var corners = Assert.Single(Assert.Single(model!.Extrusions).Loops).Select(v => solution.Positions![v.Y]).ToArray();
        Assert.Equal(-frontOffset, corners.Min(), 1e-9);
        Assert.Equal(1, corners.Max() - corners.Min(), 1e-9);

        // A driven neighbor does not make the segment to the unread plane safe to drop.
        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(d => d.Id == 86 ? d with { DrivenSegments = new HashSet<int> { 0 } } : d)],
        }, "reference of 86 to element 82");
    }

    [Fact]
    public void AnUnreadProfilePlaneCannotSilentlyDropTheDepthOfTheDrawnForm()
    {
        const long FrontOffset = 102;
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Dimensions = [.. leaf.Dimensions.Where(d => d.Id is not (22 or 23)),
                SyntheticFamily.Linear(85, 1, 8, [(5, 0, -1), (4, 0, -1)], [0], [FrontOffset], [0.5])],
            Referrers = [.. leaf.Referrers, new(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82),
                new(80, "SweepElem", "ProfileData.m_profileRefPlaneId", 81), new(80, "SweepElem", "SweepElem.m_path3dId", 90),
                new(82, "ProfileRefPlane", "ProfileRefPlane.m_masterPlaneId", 81),
                new(81, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", 91),
                new(91, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", 41)],
        };
        // The sweep picks the front line. Measuring directly from it moves the back with the front.
        var depth = SyntheticFamily.Linear(86, 1, 8, [(41, 0, -1), (6, 0, -1)], [0], [-1], [1]);
        void AssertDepth(FamilyModel model)
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 3, [101] = 2, [FrontOffset] = 1.5 });
            Assert.Null(solution.Refusal);
            var corners = Assert.Single(Assert.Single(model.Extrusions).Loops).Select(v => solution.Positions![v.Y]).ToArray();
            Assert.Equal(-1.5, corners.Min(), 1e-9);
            Assert.Equal(1, corners.Max() - corners.Min(), 1e-9);
        }
        var (model, refusal) = FamilyModelBuilder.Build(records.Add(depth));
        Assert.Null(refusal);
        AssertDepth(model!);

        // The same distance through the unread profile must either hold the depth or refuse the solve.
        var (viaPlane, why) = FamilyModelBuilder.Build(records.Add(depth with { References = [new(82, 0, -1), depth.References[1]] }));
        if (viaPlane is not null) AssertDepth(viaPlane);
        else Assert.Equal("reference of 86 to element 82", why?.Detail);
    }

    // Only the planes the profile of a sweep stands on are of a form that nothing draws: another record that names the plane, or
    // the same record by another field, may hold what the length shows.
    [Theory]
    [InlineData("SweepElem", "ProfileData.m_profileRefPlaneId", true)]
    [InlineData("SweepElem", "ProfileData.m_thirdRefPlaneId", true)]
    [InlineData("SweepElem", "ProfileData.m_fourthRefPlaneId", true)]
    [InlineData("SweepElem", "ProfileData.m_pathRefPlaneId", false)]
    [InlineData("ExtrusionElem", "ProfileData.m_thirdRefPlaneId", false)]
    public void ADrivenLengthToAPlaneIsLeftOutOnlyWhenTheProfileOfAnUndrawnSweepStandsOnIt(string className, string field, bool left)
    {
        var records = Undrawn(SyntheticFamily.Alignment(85, 0, (3, 0, -1), (83, 0, -1)));
        records = records with
        {
            Dimensions = [.. records.Dimensions.Where(d => d.Id != 84),
                SyntheticFamily.Linear(84, 0, 8, [(82, 0, -1), (83, 0, -1)], [0], [-1], [1])
                    with { DrivenSegments = new HashSet<int> { 0 } }],
            Referrers = [.. records.Referrers.Where(r => r.RecordId != 80), new FamilyReferrer(80, className, field, 82)],
        };

        if (left) AssertBuilt(records);
        else AssertRefused(records, "84");
    }

    [Fact]
    public void UnresolvedReferencesDoNotIdentifyAnUndrawnSweepsProfilePlane()
    {
        // Different unmapped source IDs reach the builder with the same unresolved key.
        const int Unresolved = int.MinValue;
        var records = SyntheticFamily.Leaf() with { UndrawnForms = new HashSet<int> { 80 } };
        var distance = SyntheticFamily.Linear(85, 0, 8, [(2, 0, -1), (82, 0, -1)], [0], [-1], [1])
            with { DrivenSegments = new HashSet<int> { 0 } };
        AssertBuilt(records.Add(new FamilyReferrer(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82)).Add(distance));

        var (model, refusal) = FamilyModelBuilder.Build(records
            .Add(new FamilyReferrer(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", Unresolved))
            .Add(distance with { References = [distance.References[0], new(Unresolved, 0, -1)] }));
        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal?.Code);
        Assert.Equal($"reference of 85 to element {Unresolved}", refusal?.Detail);
    }

    [Fact]
    public void ASketchOfADrawnFormIsRead() => AssertRefused(Undrawn() with { UndrawnForms = new HashSet<int>() }, "84");

    // What reaches out of the sketch could carry what is in it to the rest of the family.
    [Fact]
    public void ASketchTiedToAPlaneThatMovesIsRead() =>
        AssertRefused(Undrawn(SyntheticFamily.Alignment(85, 0, (3, 0, -1), (83, 0, -1))), "84");

    [Fact]
    public void ASketchWithADimensionBetweenPlanesThatMoveIsRead() => AssertRefused(Undrawn(
            SyntheticFamily.Alignment(85, 0, (3, 0, -1), (2, 0, -1)))
        .Add(new FamilyReferrer(85, "Alignment", "SketchMembership.GroupMembership.m_groupId", 81)), "84");

    [Theory]
    // another record stands on what is in the sketch; the sketch plane of the sketch is that of another sketch too
    [InlineData(90, "ExtrusionElem", "ElementPlaneRef.m_elemId", 82)]
    [InlineData(87, "SketchPlane", "SketchPlane.m_userId", 91)]
    public void ASketchThatSomethingElseRefersToIsRead(int record, string className, string field, int target)
    {
        var records = Undrawn().Add(new FamilyReferrer(record, className, field, target));
        // The shared sketch plane follows the plane of the sketch.
        AssertRefused(records.Add(new FamilyReferrer(87, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 82)), "84");
    }

    // A group 70 of a drawing of the views and of an instance: a sketch 81 of no form, its lines 83 and 85, its sketch plane
    // 87 and a dimension 84 between the lines, and a dimension 62 with a label from a plane to the line 83.
    private static FamilyRecords Grouped(int plane = 9, bool shown = false)
    {
        var records = Between(With([Placed(Instance) with { Shown = shown }],
            SyntheticFamily.Linear(62, 0, 8, [(plane, 0, -1), (83, 0, -1)], [0], [100], [3]),
            SyntheticFamily.Linear(84, 0, 8, [(83, 0, -1), (85, 0, -1)], [0], [-1], [1])));
        FamilyReferrer Held(int member, string className) => new(member, className, "ElementGroupMembership.GroupMembership.m_groupId", 70);
        records = records with
        {
            Lines = [.. records.Lines, new(83, 81, true, [0, 0, 0], [0, 1, 0]), new(85, 81, true, [1, 0, 0], [1, 1, 0])],
            Referrers = [.. records.Referrers, new(87, "SketchPlane", "SketchPlane.m_userId", 81),
                new(81, "VarSketch", "Sketch.m_sketchPlaneId", 87), new(62, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 83),
                Held(Instance, "FamilyInstance"), Held(81, "VarSketch"), Held(83, "CurveElem"), Held(84, "LinearDimString"),
                Held(85, "CurveElem"), Held(87, "SketchPlane"), new(75, "ElementGroupType", "ElementGroupType.m_definingGroupInstId", 70)],
        };
        return new[] { Instance, 81, 83, 84, 85, 87 }.Aggregate(records, (all, member) =>
            all.Add(new FamilyReferrer(70, "ElementGroup", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", member)));
    }

    // What the group holds together goes with its line, and no type draws any of it: a pinned plane is not carried along.
    [Fact]
    public void ADimensionFromAPinnedPlaneToAGroupOfDrawingsMovesNothing() => AssertBuilt(Grouped());

    // The group could carry a plane that nothing else holds. A centre plane that is not pinned does not hold against all.
    [Theory]
    [InlineData(10)]
    [InlineData(1)]
    public void AGroupMeasuredToAPlaneThatCanMoveIsStillRefused(int plane) => AssertRefused(Grouped(plane), "ElementGroup 70");

    [Fact]
    public void AGroupThatHoldsAShownInstanceIsStillRefused() => AssertRefused(Grouped(shown: true), "ElementGroup 70");

    // A group cannot stretch as far as two ties along one axis may ask.
    [Fact]
    public void AGroupTiedTwiceAlongAnAxisIsStillRefused() => AssertRefused(Grouped()
        .Add(SyntheticFamily.Linear(63, 0, 8, [(9, 0, -1), (85, 0, -1)], [0], [101], [4]))
        .Add(new FamilyReferrer(63, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 85)), "ElementGroup 70");

    [Theory]
    // the group holds a form as well; a form stands on a line of it; its sketch is that of a form; its sketch plane is that of
    // another sketch too; another group holds it, which can hold what the family shows; a dimension measures the group
    [InlineData(70, "ElementGroup", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", SyntheticFamily.Extrusion)]
    [InlineData(50, "ExtrusionElem", "ElementPlaneRef.m_elemId", 83)]
    [InlineData(81, "VarSketch", "SketchBase.m_userId", 80)]
    [InlineData(87, "SketchPlane", "SketchPlane.m_userId", 40)]
    [InlineData(71, "ElementGroup", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 70)]
    [InlineData(90, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 70)]
    public void AGroupThatTouchesTheShapeIsStillRefused(int record, string className, string field, int target) =>
        AssertRefused(Grouped().Add(new FamilyReferrer(record, className, field, target)), "ElementGroup 70");

    // The instance goes where the plane it stands on goes, and so would what it is locked to.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWorkPlaneHoldsWhatStandsOnItAlongItsNormal(bool moves) => AssertRefused(
        With([Placed(Instance, host: 52, follows: moves ? new(8, 0, -1) : null, normal: [0, 0, 1])],
            SyntheticFamily.Alignment(62, 2, (moves ? 7 : 8, 0, -1), (Instance, 9, 0))), "62");
}
