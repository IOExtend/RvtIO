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
    [Fact]
    public void AnInstanceOnAWorkPlaneFollowsWhatThePlaneFollows()
    {
        var onTop = new FamilyInstanceRecord(Instance, Symbol, Symbol, [1.5, 0.25, 2.5], Identity, Host, new(8, 0, -1), [0, 0, 1],
            Shown: true);
        var model = Built(WithInstance(SyntheticFamily.Leaf(), instance: onTop));

        var placement = Assert.Single(model.Placements);
        Assert.Equal(7.5, Solved(model, height: 7)[placement.Origin[2]], 1e-9);
        Assert.Equal(0.25, Solved(model, height: 7)[placement.Origin[1]], 1e-9);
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
        Assert.Equal(Instance, held.InstanceId);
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

    // Unlike a reference plane through the origin, which is the origin in any type, a face through it is where the shape of the
    // saved type has it: another type of the family it is of can move it.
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

    // A plane through the origin is the origin in any type: it holds nothing.
    [Fact]
    public void APlaneThroughTheOriginHoldsNothing()
    {
        var model = Built(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 1, -1))));

        Assert.Empty(model.HeldPlanes);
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
}
