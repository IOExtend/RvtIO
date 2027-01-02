using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

// A form the file stores cut by instances of loaded families is read whole, with the instances that cut it, when each of them can
// be told from the others and from an instance that draws.
public class FamilyCutFormTests
{
    private const int Plate = CutterWorld.Plate, Cutter = 60;

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal == null, refusal?.Detail);
        return model!;
    }

    [Fact]
    public void TheModelHoldsAFormCutByInstancesWholeWithTheirPlacements()
    {
        var model = Built(CutterWorld.Host(new CutterOptions()));

        Assert.Equal(Plate, Assert.Single(model.Extrusions).ElementId);
        var cutters = Assert.Single(model.CutForms);
        Assert.Equal(Plate, cutters.Key);
        Assert.Equal([Cutter], cutters.Value);
        Assert.Equal(Cutter, Assert.Single(model.Placements).ElementId);
    }

    [Fact]
    public void AnElementThatCutsAndIsNoShownInstanceIsRefused()
    {
        var records = CutterWorld.Host(new CutterOptions()) with
        {
            CutForms = new Dictionary<int, IReadOnlyList<int>> { [Plate] = [999] },
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal?.Code);
        Assert.Equal($"cutter 999 of element {Plate}", refusal?.Detail);
    }

    [Fact]
    public void AnInstanceThatIsHiddenInTheSavedTypeIsNoCutter()
    {
        var records = CutterWorld.Host(new CutterOptions());
        var hidden = records with { Instances = [records.Instances![0] with { Shown = false }] };

        var (model, refusal) = FamilyModelBuilder.Build(hidden);

        Assert.Null(model);
        Assert.Equal($"cutter {Cutter} of element {Plate}", refusal?.Detail);
    }

    [Fact]
    public void TheMembersOfAnArrayOfCuttersAreCuttersAndThoseOfAnotherArrayAreNot()
    {
        var options = new CutterOptions { Xs = [-1.2, -0.6, 0], Size = 0.4 };

        var cutting = Built(CutterWorld.Host(options));
        var plain = Built(CutterWorld.Host(options) with { CutForms = new Dictionary<int, IReadOnlyList<int>>() });

        Assert.All(cutting.Placements, placement => Assert.True(placement.Array!.Cutter));
        Assert.All(plain.Placements, placement => Assert.False(placement.Array!.Cutter));
    }

    // An array whose members are not all cutters of one form has no count that adds or takes members the way the file has them.
    [Fact]
    public void AnArrayOfCuttersAndOtherInstancesIsRefused()
    {
        var records = CutterWorld.Host(new CutterOptions { Xs = [-1.2, -0.6, 0], Size = 0.4 });
        var mixed = records with
        {
            CutForms = new Dictionary<int, IReadOnlyList<int>> { [Plate] = [CutterWorld.Members[0], CutterWorld.Members[1]] },
        };

        var (model, refusal) = FamilyModelBuilder.Build(mixed);

        Assert.Null(model);
        Assert.Equal($"array {CutterWorld.ArrayId} of cutters and other instances", refusal?.Detail);
    }

    // A count beyond the stored members is taken up to a bound, for an array that holds its second member, cutters or not; never
    // fewer than two or a fraction.
    [Theory]
    [InlineData(false, false, 1, false)]
    [InlineData(false, false, 2, true)]
    [InlineData(false, false, 3, true)]
    [InlineData(false, false, 4, true)]
    [InlineData(false, false, FamilyArrayPlace.MaxExtendedMembers + 1, false)]
    [InlineData(false, true, 4, false)]
    [InlineData(true, false, 4, true)]
    [InlineData(true, false, FamilyArrayPlace.MaxExtendedMembers, true)]
    [InlineData(true, false, FamilyArrayPlace.MaxExtendedMembers + 1, false)]
    [InlineData(true, true, 3, true)]
    [InlineData(true, true, 4, false)]
    [InlineData(true, false, 2.5, false)]
    public void ACountBeyondTheStoredMembersIsTakenForArraysThatHoldTheirSecondMember(bool cutter, bool lastHeld, double count,
        bool taken)
    {
        var place = new FamilyArrayPlace(CutterWorld.ArrayId, CutterWorld.Count, 0, 3, lastHeld) { Cutter = cutter };

        var refusal = place.Refusal(new Dictionary<long, double> { [CutterWorld.Count] = count });

        Assert.Equal(taken, refusal == null);
    }

    // Only the spacings of an array name its members, so a type that hides all of them shows nothing of where they would be.
    [Theory]
    [InlineData(3, 0, true)]
    [InlineData(3, 1, false)]
    [InlineData(4, 0, true)]
    [InlineData(1, 0, false)]
    public void ACountBetweenTheFirstAndTheLastIsTakenWhereTheTypeHidesTheWholeArray(int count, int shown, bool taken)
    {
        const long visibility = CutterWorld.Shows;
        var members = Enumerable.Range(0, 4).Select(index => new FamilyPlacement(Cutter + index, 61, 61, [0, 1, 2], [], visibility)
        {
            Array = new FamilyArrayPlace(CutterWorld.ArrayId, CutterWorld.Count, index, 4, true),
        });
        var family = new FamilyPreparation(new FamilyModel([], [], []) { Placements = [.. members] },
            new Dictionary<(int ElementId, FamilyFaceKey Face), GeoFace>(), [], null);

        var refusal = family.UnstoredCount(new Dictionary<long, double> { [CutterWorld.Count] = count, [visibility] = shown });

        Assert.Equal(taken, refusal == null);
    }

    private static FamilyElementFacts Fact(int id, bool cutting = false, bool drawsNothing = false, bool onlyCuts = false,
        IReadOnlyList<int>? cutBy = null, bool shown = true) =>
        new(id, "ExtrusionElem", true, true, cutting, shown, false, DrawsNothing: drawsNothing, CutBy: cutBy, OnlyCuts: onlyCuts);

    [Fact]
    public void WhatOnlyCutsOrOnlyStandsInIsNoPartOfTheShape()
    {
        Assert.Equal(FamilyContentKind.Excluded, FamilyContent.Classify(Fact(1, drawsNothing: true, cutBy: [2])).Kind);
        Assert.Equal(FamilyContentKind.Excluded, FamilyContent.Classify(new FamilyElementFacts(1, "FamilyInstance", true, true, false, true,
            false, OnlyCuts: true)).Kind);
        // The form a cut leaves whole is a shape, and its faces carry no cut of their own to leave a gap.
        Assert.Equal((FamilyContentKind.Shown, null), FamilyContent.Classify(Fact(1, cutBy: [2])));
    }

    private static FamilyData CutterFamily(Func<IReadOnlyList<FamilyElementFacts>, IReadOnlyList<FamilyElementFacts>>? facts = null,
        int? standIn = CutterWorld.StandIn, bool read = true, FamilyRecords? records = null) => new()
    {
        Elements = (facts ?? (items => items))([Fact(CutterWorld.StandIn, drawsNothing: true, cutBy: [CutterWorld.Void]),
            Fact(CutterWorld.Void, cutting: true)]),
        ElementRecordsRead = read, HostStandIn = standIn, Records = records ?? SyntheticFamily.Leaf(),
    };

    // A loaded family that only cuts what it is placed on: the stand-in, voids, and nothing drawn or placed.
    [Fact]
    public void ALoadedFamilyOfAStandInAndVoidsOnlyIsACutterFamily() => Assert.True(FamilyRecordReader.IsCutterFamily(CutterFamily()));

    [Fact]
    public void ALoadedFamilyThatDrawsOrPlacesOrIsNotReadWholeIsNoCutterFamily()
    {
        Assert.False(FamilyRecordReader.IsCutterFamily(CutterFamily(standIn: null)));
        Assert.False(FamilyRecordReader.IsCutterFamily(CutterFamily(read: false)));
        Assert.False(FamilyRecordReader.IsCutterFamily(CutterFamily(items => [.. items, Fact(5)])));
        Assert.False(FamilyRecordReader.IsCutterFamily(CutterFamily(items => [items[0], Fact(CutterWorld.Void)])));
        Assert.False(FamilyRecordReader.IsCutterFamily(CutterFamily(items => [Fact(CutterWorld.StandIn, cutBy: [CutterWorld.Void]), items[1]])));
        Assert.False(FamilyRecordReader.IsCutterFamily(CutterFamily(records: CutterWorld.Host(new CutterOptions()))));
    }

    // An annotation symbol that only a view draws adds no solid and cuts nothing: it does not stop a family from being a cutter.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AnInstanceOnlyAViewDrawsLeavesACutterFamilyOne(bool viewsOnly, bool cutter)
    {
        const int symbol = 9, instance = 8;
        var records = SyntheticFamily.Leaf() with
        {
            Instances = [new FamilyInstanceRecord(instance, symbol, symbol, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1, Shown: false)],
        };

        var family = CutterFamily(items => [.. items, new FamilyElementFacts(instance, "FamilyInstance", true, false, false, true, false,
            DrawnInViewsOnly: viewsOnly)], records: records);

        Assert.Equal(cutter, FamilyRecordReader.IsCutterFamily(family));
    }

    // Records that were not read say nothing of its instances: a family without them is not taken to have none.
    [Fact]
    public void AFamilyWhoseRecordsAreNotReadIsNoCutterFamily()
    {
        var read = CutterFamily();

        Assert.True(FamilyRecordReader.IsCutterFamily(read));
        Assert.False(FamilyRecordReader.IsCutterFamily(new FamilyData
        {
            Elements = read.Elements, ElementRecordsRead = true, HostStandIn = CutterWorld.StandIn, Records = null,
        }));
    }

    private const int Voider = 2, Other = 3;

    private static FamilyRecordReader.ElementRecord Record(string className, bool byOwnStep = false, bool cutting = false,
        bool member = false, long[]? cutters = null) =>
        new(className, true, false, true, 1, cutting, null, false, null, member, false, byOwnStep, [], Cutters: cutters,
            CutSteps: cutters?.Length ?? 0);

    // What cuts a form, by the element key of each cutter, in a document of the block given, and whether the form stands in for a face.
    private static (int[]? CutBy, bool StandsIn) CutOutBy(FamilyRecordReader.ElementRecord form, FamilyRecordReader.ElementRecord cutter,
        bool member = false, int? standIn = null, int block = 0, int steps = 1)
    {
        var own = new Dictionary<int, FamilyRecordReader.ElementRecord> { [1] = form, [Voider] = cutter };
        return FamilyRecordReader.CutOutBy(form with { CutSteps = steps }, 1, own, null, member, standIn, block);
    }

    private static readonly FamilyRecordReader.ElementRecord Instance = Record("FamilyInstance");

    [Theory]
    [InlineData("ExtrusionElem")]
    [InlineData("BlendElem")]
    [InlineData("SweepElem")]
    public void AnExtrusionABlendOrASweepThatInstancesCutIsReadWholeWithThem(string className)
    {
        var (cutBy, standsIn) = CutOutBy(Record(className, byOwnStep: true, cutters: [Voider]), Instance);

        Assert.NotNull(cutBy);
        Assert.Equal([Voider], cutBy);
        Assert.False(standsIn);
    }

    // Any other element keeps the cut gap it has: its faces are stored cut, and nothing here cuts a revolution or an instance.
    [Theory]
    [InlineData("RevolutionElem")]
    [InlineData("FamilyInstance")]
    public void AnElementThatIsNoExtrusionBlendOrSweepKeepsItsCutGap(string className)
    {
        var form = Record(className, byOwnStep: true, cutters: [Voider]);

        Assert.Equal((null, false), CutOutBy(form, Instance));
        // Nor does it stand in for a face in the document of a loaded family.
        Assert.Equal((null, false), CutOutBy(form, Record("ExtrusionElem", cutting: true), standIn: 1, block: 2));
    }

    // A form that is joined to others is cut as they are, and a cut that was joined must never be left out of the join.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AFormThatIsAMemberOfACombinationKeepsItsCutGap(bool recordIsMember, bool inCombination)
    {
        var form = Record("ExtrusionElem", byOwnStep: true, cutters: [Voider], member: recordIsMember);

        Assert.Equal((null, false), CutOutBy(form, Instance, member: inCombination));
        Assert.Equal((null, false), CutOutBy(form, Record("ExtrusionElem", cutting: true), member: inCombination, standIn: 1, block: 2));
    }

    [Fact]
    public void AFormThatCutsItselfOrWhoseCuttersAreNotAllInstancesKeepsItsCutGap()
    {
        Assert.Equal((null, false), CutOutBy(Record("ExtrusionElem", byOwnStep: true, cutting: true, cutters: [Voider]), Instance));
        Assert.Equal((null, false), CutOutBy(Record("ExtrusionElem", byOwnStep: true, cutters: [Voider]), Record("ExtrusionElem", cutting: true)));
        // One of its two cut-out steps names an element that is not read.
        Assert.Equal((null, false), CutOutBy(Record("ExtrusionElem", byOwnStep: true, cutters: [Voider, Other]), Instance, steps: 2));
        Assert.Equal((null, false), CutOutBy(Record("ExtrusionElem", byOwnStep: true, cutters: [Voider]), Instance, steps: 2));
        Assert.Equal((null, false), CutOutBy(Record("ExtrusionElem", cutters: [Voider]), Instance));
    }

    // The form that stands for the face of a loaded family is cut by its voids in the document of that family, and only there: the
    // document of the family itself draws that form, and its cut is the cut of an instance of another family.
    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]
    public void TheStandInIsCutByItsVoidsOnlyInTheDocumentOfALoadedFamily(int block, bool standsIn)
    {
        var (cutBy, stands) = CutOutBy(Record("ExtrusionElem", byOwnStep: true, cutters: [Voider]), Record("ExtrusionElem", cutting: true),
            standIn: 1, block: block);

        Assert.Equal(standsIn ? new[] { Voider } : null, cutBy);
        Assert.Equal(standsIn, stands);
    }
}
