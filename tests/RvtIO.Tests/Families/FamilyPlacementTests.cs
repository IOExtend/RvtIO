using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family and placed in it stands at a point of the frame of the family, and what a dimension or
/// an alignment measures to one of its reference planes (a plane of its symbol, through the point it stands at) is that point.
/// The model gives it a variable for each coordinate of the point.</summary>
public class FamilyPlacementTests
{
    private const int Instance = 60, Symbol = 61, Host = 52;
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static FamilySymbolRecord Planes() => new(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>
    {
        [1] = new([0, 0, 0], [1, 0, 0]), [2] = new([0.5, 0, 0], [1, 0, 0]), [3] = new([0, 0, 0], [0, 1, 0]),
        [4] = new([0, 0, 0], [0, 0, 1]),
    });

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

    // A plane at a distance from the origin stands where the family it is of puts it, and that depends on its parameters.
    [Fact]
    public void APlaneAtADistanceFromTheOriginIsRefused()
    {
        AssertRefused(WithInstance(SyntheticFamily.Leaf(), SyntheticFamily.Alignment(62, 0, (3, 0, -1), (Instance, 2, -1))),
            "unsupported-construct", "62");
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
