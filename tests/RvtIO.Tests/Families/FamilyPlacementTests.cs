using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family and placed in it stands at a point of the frame of the family, and what a dimension or
/// an alignment measures to one of its reference planes (a plane of its symbol, through the point it stands at) is that point.
/// The model gives it a variable for each coordinate of the point.</summary>
public class FamilyPlacementTests
{
    private const int Instance = 60, Symbol = 61, Host = 52;
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    // The reference planes of the symbol, the planar faces of the shape the file stores for it (tags 11 to 16) and its reference
    // lines (16 and 21 to 23).
    private static FamilySymbolRecord Planes() => new(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>
    {
        [1] = new([0, 0, 0], [1, 0, 0]), [2] = new([0.5, 0, 0], [1, 0, 0]), [3] = new([0, 0, 0], [0, 1, 0]),
        [4] = new([0, 0, 0], [0, 0, 1]), [5] = new([0, 0.5, 0], [0, 1, 0]),
    })
    {
        Faces = new Dictionary<int, FamilyLocalPlane>
        {
            [11] = new([0, 0.2, 0.3], [1, 0, 0]), [12] = new([0.5, 0.2, 0.3], [1, 0, 0]), [13] = new([0, 0, 0], [0, 1, 0]),
            [15] = new([0.1, 0.5, 0.3], [0, 1, 0]), [16] = new([0.5, 0, 0], [1, 0, 0]),
        },
        Lines = new Dictionary<int, FamilyLocalLine>
        {
            [16] = new([0.2, 0, 0], [0, 1, 0]), [21] = new([0.5, 0.2, 0], [0, 1, 0]), [22] = new([0.3, 0.5, 0], [0, 0, 1]),
            [23] = new([0, 0, 0], [1, 0, 0]),
        },
    };

    // The stands an instance may have, each row the image of an axis of its symbol.
    private static double[][] Stand(string name) => name switch
    {
        "identity" => Identity,
        "half turn" => [[-1, 0, 0], [0, -1, 0], [0, 0, 1]],
        "quarter turn" => [[0, 1, 0], [-1, 0, 0], [0, 0, 1]],
        "quarter turn back" => [[0, -1, 0], [1, 0, 0], [0, 0, 1]],
        "quarter turn mirrored" => [[0, 1, 0], [-1, 0, 0], [0, 0, -1]],
        _ => throw new ArgumentException(name),
    };

    // The box of SyntheticFamily with an instance of a symbol at (1.5, 0.25, 2), where its right side and top stand.
    private static FamilyRecords WithInstance(FamilyRecords records, FamilyDimensionRecord? alignment = null,
        FamilyInstanceRecord? instance = null, params FamilyReferrer[] referrers) =>
        records with
        {
            Instances = [instance ?? new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], Identity, -1, Shown: true)],
            Symbols = [Planes()],
            Dimensions = alignment == null ? records.Dimensions : [.. records.Dimensions, alignment],
            Referrers = [.. records.Referrers, .. referrers],
        };

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static double[] Solved(FamilyModel model, double width = 3, double height = 2)
    {
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = width, [101] = height });
        Assert.Null(solution.Refusal);
        return solution.Positions!;
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    // The plane of the symbol with tag 1 stands at the origin of the instance: aligned to the right side of the box, the origin
    // goes where that side goes, which is half the width from the centre plane.
    [Fact]
    public void AnInstanceAlignedToAPlaneStandsWhereThePlaneGoes()
    {
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1))));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(Instance, placement.ElementId);
        Assert.Equal(Symbol, placement.SymbolId);
        Assert.Equal(Identity, placement.Basis);
        Assert.Equal(1.5, Solved(model, width: 3)[placement.Origin[0]], 1e-9);
        Assert.Equal(4, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
    }

    // What nothing holds keeps the place the file gave it, in any type.
    [Fact]
    public void WhatNothingHoldsOfTheOriginStaysWhereTheFileLeftIt()
    {
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1))));

        var placement = Assert.Single(model.Placements);
        var positions = Solved(model, width: 8, height: 5);
        Assert.Equal(0.25, positions[placement.Origin[1]], 1e-9);
        Assert.Equal(2, positions[placement.Origin[2]], 1e-9);
    }

    // An instance on a work plane stands as far from what the plane follows as it stood.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInstanceOnAWorkPlaneFollowsWhatThePlaneFollows(bool measured)
    {
        var onTop = new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2.5], Identity, Host, new(8, 0, -1), [0, 0, 1],
            Shown: true);
        var dimension = SyntheticFamily.Linear(62, 2, 8, [(7, 0, -1), (Instance, 4, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [2.5]);
        var model = Built(WithInstance(SyntheticFamily.Leaf(), measured ? dimension : null, onTop));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(7.5, Solved(model, height: 7)[placement.Origin[2]], 1e-9);
        Assert.Equal(0.25, Solved(model, height: 7)[placement.Origin[1]], 1e-9);
    }

    // An alignment along the normal of its work plane moves an instance off the offset it has from that plane: here the work
    // plane follows the centre plane, which stays, and the instance goes with the right side of the box.
    [Fact]
    public void AnAlignmentMovesAnInstanceOffTheOffsetFromItsWorkPlane()
    {
        var onCentre = new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], Identity, Host, new(1, 0, -1), [1, 0, 0],
            Shown: true);
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1)), onCentre));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(1.5, Solved(model, width: 3)[placement.Origin[0]], 1e-9);
        Assert.Equal(4, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
    }

    // So does one whose work plane follows nothing: without the alignment it keeps its place.
    [Theory]
    [InlineData(true, false, 4.0)]
    [InlineData(false, false, 1.5)]
    [InlineData(true, true, 1.5)]
    public void AnAlignmentMovesAnInstanceOffAWorkPlaneThatFollowsNothing(bool aligned, bool pinned, double wide)
    {
        var onPlane = new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], Identity, Host, HostNormal: [1, 0, 0],
            Shown: true) { Pinned = pinned };
        var model = Built(WithInstance(SyntheticFamily.Leaf(),
            aligned ? SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1)) : null, onPlane));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(wide, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
    }

    // An instance that is not shown in any type is no part of the shape: what places it places nothing.
    [Fact]
    public void AnInstanceNoTypeShowsIsNotPlaced()
    {
        var hidden = new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], Identity, -1);
        var model = Built(WithInstance(SyntheticFamily.Leaf(), instance: hidden));

        Assert.Empty(model.Placements);
    }

    [Fact]
    public void ATagTheSymbolHasNoPlaneForIsRefused()
    {
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 9, -1))),
            "unrecognized-reference", "62");
    }

    // A plane at a distance from the origin stands where the family it is of puts it, which is where the saved type has it as
    // long as the instance is given what the saved type gives it: the parameters of the host its own follow (here 103 through
    // the instance and 104 through the symbol), not what shows it (105). The plane of tag 2 is half a foot from the origin, so
    // the origin stands that much inside the right side it is aligned to; turned half round, that much outside. The plane of tag
    // 5 is half a foot from the origin along the second axis of the symbol, which a quarter turn lays along the first of the
    // family, the way it turns; a mirror across the level does not change that.
    [Theory]
    [InlineData("identity", 2, 1.0, 3.5)]
    [InlineData("half turn", 2, 2.0, 4.5)]
    [InlineData("quarter turn", 5, 2.0, 4.5)]
    [InlineData("quarter turn back", 5, 1.0, 3.5)]
    [InlineData("quarter turn mirrored", 5, 2.0, 4.5)]
    public void APlaneAtADistanceFromTheOriginStandsAsFarFromItAsSaved(string stand, int tag, double stored, double wide)
    {
        var model = Built(Held(stand, tag, stored));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(stored, Solved(model, width: 3)[placement.Origin[0]], 1e-9);
        Assert.Equal(wide, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
        var held = Assert.Single(model.HeldPlanes);
        Assert.Equal(Instance, held.ElementId);
        Assert.Equal([103L, 104L], held.Inputs);
        Assert.Equal($"plane {tag} of instance 60 measured by 62", held.Detail);
    }

    // The box with the instance standing so that its plane of tag <paramref name="tag"/> is on the right side, and parameters
    // of the host its own follow: 103 through the instance and 104 through the symbol, and 105 that shows it.
    private static FamilyRecords Held(string stand = "identity", int tag = 2, double stored = 1)
    {
        var records = WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, tag, -1)),
            new FamilyInstanceRecord(Instance, Symbol, Symbol, [stored, 0.25, 2], Stand(stand), -1, Shown: true));
        return records with
        {
            Associations = [.. records.Associations, new(Instance, 555, 103),
                new(Instance, (long)RvtIO.BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 105)],
            Symbols = [Planes() with { Associations = [new(Symbol, 556, 104)] }],
        };
    }

    private static RvtFamilyType Type(string name, params (long Id, StorageType Storage, object? Value)[] values) =>
        new(name, [.. values.Select(value => new Parameter { Id = (int)value.Id, StorageType = value.Storage, Value = value.Value })]);

    // The types are told apart by their numbers. An input of a held plane that a type gives no number, such as one whose
    // definition is not read, could give the instance another value unseen: the family is refused, unless every type stores
    // the same for it or gives it the same text.
    [Theory]
    [InlineData(StorageType.Double, false, true)]
    [InlineData(StorageType.None, false, false)]
    [InlineData(StorageType.None, true, true)]
    [InlineData(StorageType.String, false, true)]
    public void AnInputOfAHeldPlaneThatNoNumberTellsApartRefusesTheFamily(StorageType storage, bool alike, bool computed)
    {
        var model = Built(Held());
        object? Given(int type) => storage switch { StorageType.Double => (double)type, StorageType.String => "the same", _ => null };
        var types = new RvtFamilyTypes(0, [.. Enumerable.Range(1, 2)
            .Select(i => Type($"type {i}", (103, storage, Given(i)), (104, StorageType.Double, 1.0)))])
        {
            StoredAlike = alike ? new HashSet<long> { 103 } : new HashSet<long>(),
        };

        var refusal = RvtIO.Meshes.ElementMeshes.UntoldHeldPlane(model, types);

        Assert.Equal(computed ? "" : "unsupported-construct plane 2 of instance 60 measured by 62",
            refusal == null ? "" : $"{refusal.Code} {refusal.Detail}");
    }

    // A text that every type gives tells the types apart too: a type that gives the text the saved type does is the saved shape,
    // any other type is refused (ElementMeshes.MovedTexts), as one that gives another number is. A type that gives the parameter no
    // text leaves the family refused: it could give the instance another value unseen.
    [Fact]
    public void AnInputOfAHeldPlaneThatEveryTypeGivesATextIsToldApartByIt()
    {
        var records = Held();
        var model = Built(records);
        RvtFamilyTypes Texts(int saved, params string?[] texts) => new(saved, [.. texts.Select((text, i) => text == null
            ? Type($"type {i}", (104, StorageType.Double, 1.0))
            : Type($"type {i}", (103, StorageType.String, text), (104, StorageType.Double, 1.0)))]);
        static string Show(RvtFamilyRefusal? refusal) => refusal == null ? "" : $"{refusal.Code} {refusal.Detail}";

        Assert.Null(RvtIO.Meshes.ElementMeshes.UntoldHeldPlane(model, Texts(1, "size A", "size A", "size B")));
        Assert.NotNull(RvtIO.Meshes.ElementMeshes.UntoldHeldPlane(model, Texts(0, "size A", null)));
        Assert.Equal(["", "", "unsupported-construct plane 2 of instance 60 measured by 62"],
            RvtIO.Meshes.ElementMeshes.MovedTexts(model, Texts(1, "size A", "size A", "size B"), records, false).Select(Show));
        Assert.Equal(["unsupported-construct plane 2 of instance 60 measured by 62", "", ""],
            RvtIO.Meshes.ElementMeshes.MovedTexts(model, Texts(2, "size A", "size B", "size B"), records, false).Select(Show));
        Assert.Equal(["", ""], RvtIO.Meshes.ElementMeshes.MovedTexts(model, Texts(0, "size A", "size A"), records, false).Select(Show));
    }

    // A type that stores no text for the input is the text it was saved with: the same as the empty text of the saved type, where
    // the numbers are what the plane is held by.
    [Fact]
    public void AMissingTextIsTheEmptyTextForTheTypesThatMoveIt()
    {
        var records = Held();
        var model = Built(records);
        var types = new RvtFamilyTypes(0, [Type("saved", (103, StorageType.String, null), (104, StorageType.Double, 1.0)),
            Type("same", (103, StorageType.String, ""), (104, StorageType.Double, 1.0)),
            Type("other", (103, StorageType.String, "x"), (104, StorageType.Double, 1.0))]);

        var moved = RvtIO.Meshes.ElementMeshes.MovedTexts(model, types, records, false);

        Assert.Equal([false, false, true], moved.Select(refusal => refusal != null));
    }

    // A planar face of the shape the file stores for the symbol, or a reference line of the symbol, is where the saved type of the
    // family it is of has it, like a reference plane at a distance from the origin (above): the face of tag 12 and the line of
    // tag 21, across the first axis of the symbol half a foot from the origin, and the face of tag 15 and the line of tag 22,
    // across the first axis of the family once a quarter turn lays the second axis of the symbol along it.
    [Theory]
    [InlineData("identity", 12, 1.0, 3.5, "face")]
    [InlineData("half turn", 12, 2.0, 4.5, "face")]
    [InlineData("quarter turn", 15, 2.0, 4.5, "face")]
    [InlineData("quarter turn mirrored", 15, 2.0, 4.5, "face")]
    [InlineData("identity", 21, 1.0, 3.5, "line")]
    [InlineData("half turn", 21, 2.0, 4.5, "line")]
    [InlineData("quarter turn", 22, 2.0, 4.5, "line")]
    [InlineData("quarter turn back", 22, 1.0, 3.5, "line")]
    public void AFaceOrAReferenceLineOfTheSymbolStandsAsFarFromTheOriginAsSaved(string stand, int tag, double stored, double wide,
        string kind)
    {
        var model = Built(Held(stand, tag, stored));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(stored, Solved(model, width: 3)[placement.Origin[0]], 1e-9);
        Assert.Equal(wide, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
        var held = Assert.Single(model.HeldPlanes);
        Assert.Equal([103L, 104L], held.Inputs);
        Assert.Equal($"{kind} {tag} of instance 60 measured by 62", held.Detail);
    }

    // A face through the saved origin can move in another type.
    [Fact]
    public void AFaceThroughTheOriginIsHeldToo()
    {
        var model = Built(Held("identity", 11, 1.5));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(4, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
        Assert.Equal("face 11 of instance 60 measured by 62", Assert.Single(model.HeldPlanes).Detail);
    }

    // A face that does not face the axis of the dimension, or a line that runs along it, gives no place along that axis.
    [Theory]
    [InlineData(13, "face 13 of instance 60 measured by 62")]
    [InlineData(23, "line 23 of instance 60 measured by 62")]
    public void AFaceOrALineThatDoesNotStandAcrossTheAxisOfTheDimensionIsRefused(int tag, string detail)
    {
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, tag, -1))),
            "unsupported-construct", detail);
    }

    // A tag that a face and a line of the symbol both have does not say which of them is measured.
    [Fact]
    public void ATagAFaceAndALineOfTheSymbolShareIsRefused()
    {
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 16, -1))),
            "unrecognized-reference", "reference of 62 to tag 16 of element 60");
    }

    [Fact]
    public void APlaneThroughTheSavedOriginIsHeldAtZero()
    {
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1))));

        Assert.Equal(0, Assert.Single(Assert.Single(model.HeldPlanes).Offsets).Offset);
    }

    [Fact]
    public void APlaneThatDoesNotFaceTheAxisOfTheDimensionIsRefused()
    {
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 3, -1))),
            "unsupported-construct", "62");
    }

    // The stand of the instance turns the planes of its symbol: a half turn about the vertical axis keeps the plane of tag 1 square to x.
    [Fact]
    public void ATurnedInstanceStandsAtItsOriginToo()
    {
        double[][] turned = [[-1, 0, 0], [0, -1, 0], [0, 0, 1]];
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1)),
            new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], turned, -1, Shown: true)));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(turned, placement.Basis);
        Assert.Equal(4, Solved(model, width: 8)[placement.Origin[0]], 1e-9);
    }

    [Fact]
    public void AStandThatIsNoRotationOrReflectionIsRefused()
    {
        double[][] sheared = [[1, 0, 0], [1, 1, 0], [0, 0, 1]];
        AssertRefused(WithInstance(SyntheticFamily.Leaf(),
            instance: new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], sheared, -1, Shown: true)),
            "unsupported-construct", Instance.ToString());
    }

    // A work plane that is no plane of an axis cannot tie the origin to anything.
    [Fact]
    public void AWorkPlaneThatIsSlantedIsRefused()
    {
        var slanted = new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2], Identity, Host, new(8, 0, -1),
            [0, 0.6, 0.8], Shown: true);
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), instance: slanted), "unsupported-construct", Instance.ToString());
    }

    // A record of the instance that refers to a form of the family and is none of what is read could move it.
    [Fact]
    public void ARecordOfTheInstanceThatRefersToTheFamilyInAnUnknownWayIsRefused()
    {
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1)),
            referrers: new FamilyReferrer(Instance, "FamilyInstance", "Unknown.m_elemId", 3)),
            "unrecognized-reference", "FamilyInstance 60");
    }

    [Fact]
    public void TheLevelAnInstanceIsListedAtMovesNothing()
    {
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1)),
            referrers: new FamilyReferrer(Instance, "FamilyInstance", "FamilyInstance.m_scheduleOnlyLevelId", 7)));

        Assert.Single(model.Placements);
    }

    private const int Array = 80;
    private static readonly int[] Members = [Instance, 63, 64], Groups = [70, 71, 72];

    // An array (80) of three groups, each of one instance of the symbol, at x 0, 1.5 and 3 (or as given), whose dimensions
    // 81 to 83 keep them equally spaced along each axis; the alignments are added to the box.
    private static FamilyRecords Arrayed(double[] xs, bool lastHeld, params FamilyDimensionRecord[] alignments)
    {
        FamilyDimensionRecord Spacing(int id, int axis) => SyntheticFamily.Linear(id, axis, FamilyRules.ArraySpacingFlags,
            [.. Groups.Select(group => (group, axis, -1))], [2, 2], [-1, -1], [axis == 0 ? xs[1] - xs[0] : 0, axis == 0 ? xs[2] - xs[1] : 0])
            with { SpacesArray = true };
        var records = SyntheticFamily.Leaf();
        return records with
        {
            Instances = [.. Members.Select((id, index) => new FamilyInstanceRecord(id, Symbol, Symbol, [xs[index], 0.25, 2], Identity, -1,
                Shown: true))],
            Symbols = [Planes()],
            Dimensions = [.. records.Dimensions, .. alignments, Spacing(81, 0), Spacing(82, 1), Spacing(83, 2)],
            Referrers =
            [
                .. records.Referrers,
                .. Groups.Zip(Members, (group, member) => new FamilyReferrer(group, "ElementGroup", FamilyEmptyContent.GroupMemberField, member)),
                .. Groups.Zip(Members, (group, member) =>
                    new FamilyReferrer(member, "FamilyInstance", "ElementGroupMembership.GroupMembership.m_groupId", group)),
                new FamilyReferrer(90, "ElementGroupType", "ElementGroupType.m_definingGroupInstId", Groups[0]),
                new FamilyReferrer(Array, "Pattern", "Pattern.m_origIds", Groups[0]),
            ],
            Arrays = [new FamilyArrayRecord(Array, 102, Groups, [81, 82, 83], lastHeld)],
        };
    }

    // The first member stands on the centre plane and the second on the right side: the third goes as far beyond the second as
    // the second is from the first, and each placement knows its place in the array.
    [Fact]
    public void TheMembersOfAnArrayStandAsItsDimensionsSpaceThem()
    {
        var model = Built(Arrayed([0, 1.5, 3], false, SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)),
            SyntheticFamily.Alignment(65, 0, (3, 0, -1), (63, 1, -1))));

        var positions = Solved(model, width: 8);
        var placements = Members.Select(id => model.Placements.Single(placement => placement.ElementId == id)).ToList();
        Assert.Equal(new double[] { 0, 4, 8 }, placements.Select(placement => Math.Round(positions[placement.Origin[0]], 9)));
        Assert.All(placements, placement => Assert.Equal((0.25, 2.0),
            (Math.Round(positions[placement.Origin[1]], 9), Math.Round(positions[placement.Origin[2]], 9))));
        Assert.Equal(new FamilyArrayPlace?[] { new(Array, 102, 0, 3, false), new(Array, 102, 1, 3, false), new(Array, 102, 2, 3, false) },
            placements.Select(placement => placement.Array));
    }

    // The first and the last member are aligned: they space the array between them, which holds nothing else.
    [Fact]
    public void TwoAlignedMembersSpaceTheArrayAlone()
    {
        var model = Built(Arrayed([0, 0.75, 1.5], false, SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)),
            SyntheticFamily.Alignment(65, 0, (3, 0, -1), (64, 1, -1))));

        var positions = Solved(model, width: 8);
        Assert.Equal(new double[] { 0, 2, 4 },
            Members.Select(id => Math.Round(positions[model.Placements.Single(placement => placement.ElementId == id).Origin[0]], 9)));
    }

    // Only the first member is aligned: the second, which the array holds, stands where the file left it. Which of its place and
    // the spacing Revit keeps when the first moves is not known, so a type that moves the members along that axis is refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatOnlyTheSpacingHoldsOfTheHeldMemberStaysWhereTheFileLeftIt(bool lastHeld)
    {
        var model = Built(Arrayed([1.5, 2, 2.5], lastHeld, SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1))));

        var placements = Members.Select(id => model.Placements.Single(placement => placement.ElementId == id)).ToList();
        Assert.Equal(new[] { 1.5, 2, 2.5 }, placements.Select(placement => Math.Round(Solved(model, width: 3)[placement.Origin[0]], 9)));
        var moved = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 8, [101] = 2 });
        Assert.Equal("unverified-anchor", moved.Refusal?.Code);
    }

    // The same for members on a work plane that follows nothing: that each would rather stay places none of them, so a type that
    // moves the aligned one is refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MembersOnAWorkPlaneThatFollowsNothingAreNotSpreadByATypeThatMovesOne(bool lastHeld)
    {
        var records = Arrayed([1.5, 2, 2.5], lastHeld, SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1)));
        var model = Built(records with
        {
            Instances = [.. records.Instances!.Select(member => member with { HostId = Host, HostNormal = [1, 0, 0] })],
        });

        Assert.Equal(new[] { 1.5, 2, 2.5 }, Members.Select(id =>
            Math.Round(Solved(model, width: 3)[model.Placements.Single(placement => placement.ElementId == id).Origin[0]], 9)));
        var moved = FamilySolver.Solve(model, new Dictionary<long, double> { [100] = 8, [101] = 2 });
        Assert.True(moved.Refusal != null, string.Join(' ', Members.Select(id =>
            moved.Positions?[model.Placements.Single(placement => placement.ElementId == id).Origin[0]])));
    }

    // In an array that holds its last member, another count moves the members between: a type that hides them all may give one
    // only while no relation reads where such a member stands.
    [Theory]
    [InlineData(true, 64, true)]
    [InlineData(true, 63, false)]
    [InlineData(false, 63, true)]
    public void AHiddenArrayTakesAnotherCountOnlyWhereNothingReadsAMemberThatWouldMove(bool lastHeld, int aligned, bool taken)
    {
        const int Shows = 105;
        var records = Arrayed([0, 1.5, 3], lastHeld, SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)),
            SyntheticFamily.Alignment(65, 0, (3, 0, -1), (aligned, 1, -1)));
        var model = Built(records with
        {
            Associations =
                [.. records.Associations, .. Members.Select(id => new FamilyAssociation(id, (long)BuiltInParameter.IS_VISIBLE_PARAM, Shows))],
        });
        var family = new FamilyPreparation(model, new Dictionary<(int ElementId, FamilyFaceKey Face), RvtIO.Model.GeoFace>(), [], null);

        var refusal = family.UnstoredCount(new Dictionary<long, double> { [102] = lastHeld ? 2 : 5, [Shows] = 0 });

        Assert.Equal(taken, refusal == null);
    }

    // No array of Revit has one member, which spaces nothing: such a record is refused, not read past its members.
    [Fact]
    public void AnArrayOfOneGroupIsRefused()
    {
        var records = Arrayed([0, 1.5, 3], false);
        int[] others = [63, 64, Groups[1], Groups[2]];
        AssertRefused(records with
        {
            Instances = [records.Instances![0]],
            Dimensions = [.. records.Dimensions.Where(dimension => !dimension.SpacesArray)],
            Referrers = [.. records.Referrers.Where(r => !others.Contains(r.RecordId) && !others.Contains(r.TargetId))],
            Arrays = [new FamilyArrayRecord(Array, 102, [Groups[0]], [], false)],
        }, "unsupported-construct", "array 80");
    }

    [Fact]
    public void AGroupOfAnArrayThatIsNotOneShownInstanceIsRefused()
    {
        var records = Arrayed([0, 1.5, 3], false, SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)));
        AssertRefused(records with
        {
            Referrers = [.. records.Referrers, new FamilyReferrer(Groups[1], "ElementGroup", FamilyEmptyContent.GroupMemberField, Instance)],
        }, "unsupported-construct", "group 71 of array 80");
    }

    // Measured from the last group to the first, a dimension spaces them as well: the equal spacing is the same relation.
    [Fact]
    public void ADimensionOfAnArrayThatSpacesItsGroupsInReverseIsRead()
    {
        var aligned = new[] { SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)),
            SyntheticFamily.Alignment(65, 0, (3, 0, -1), (63, 1, -1)) };
        var records = Arrayed([0, 1.5, 3], false, aligned);
        var reversed = records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 81
                ? dimension with { References = [.. dimension.References.Reverse()] } : dimension)],
        };

        var model = Built(reversed);

        var positions = Solved(model, width: 8);
        Assert.Equal(new double[] { 0, 4, 8 },
            Members.Select(id => Math.Round(positions[model.Placements.Single(placement => placement.ElementId == id).Origin[0]], 9)));
    }

    [Fact]
    public void ADimensionOfAnArrayThatDoesNotSpaceItsGroupsInOrderIsRefused()
    {
        var records = Arrayed([0, 1.5, 3], false, SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)));
        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 82
                ? dimension with { References = [dimension.References[0], dimension.References[2], dimension.References[1]] } : dimension)],
        }, "unrecognized-reference", "dimensions of array 80");
    }

    [Fact]
    public void ARecordThatRefersToAGroupOfAnArrayInAnUnknownWayIsRefused()
    {
        var records = Arrayed([0, 1.5, 3], false, SyntheticFamily.Alignment(62, 0, (1, 0, -1), (Instance, 1, -1)));
        AssertRefused(records with { Referrers = [.. records.Referrers, new FamilyReferrer(91, "ElementGroup", "Unknown.m_elemId", Groups[2])] },
            "unrecognized-reference", "ElementGroup 91");
    }

    // An end of a reference line of the symbol away from the origin of the symbol, which the saved type has on the plane through
    // that point, is there only as long as the instance is given what the saved type gives it: another input may move the end.
    [Fact]
    public void AnEndOfALineAwayFromTheOriginIsHeldAsSaved()
    {
        const int Leaning = 24;
        var records = Held(tag: 1, stored: 1.5) with
        {
            Symbols = [Planes() with
            {
                Associations = [new(Symbol, 556, 104)],
                Lines = new Dictionary<int, FamilyLocalLine> { [Leaning] = new([0.5, 0.2, 0], [-1, 0, 0], 0, 0.5) },
            }],
        };
        records = records with
        {
            Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 62), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, Leaning, 1))],
        };

        var model = Built(records);

        Assert.Equal(2.5, Solved(model, width: 5)[Assert.Single(model.Placements).Origin[0]], 1e-9);
        var held = Assert.Single(model.HeldPlanes);
        Assert.Equal([103L, 104L], held.Inputs);
        Assert.Equal($"end of line {Leaning} of instance 60 measured by 62", held.Detail);
        // It is the end that is held, which is not taken for the place of the whole line.
        Assert.Equal((Leaning, 0, 0.0, 1), Assert.Single(held.Offsets) is var offset ? (offset.Tag, offset.Axis, offset.Offset, offset.End) : default);
        var prepared = new FamilyPreparation(model, null, [], null) { SavedValues = new Dictionary<long, double> { [103] = 1, [104] = 2 } };
        Assert.Null(prepared.MovedPlane(new Dictionary<long, double> { [103] = 1, [104] = 2 }));
        Assert.Equal(held.Detail, prepared.MovedPlane(new Dictionary<long, double> { [103] = 1.5, [104] = 2 })?.Detail);
    }
}
