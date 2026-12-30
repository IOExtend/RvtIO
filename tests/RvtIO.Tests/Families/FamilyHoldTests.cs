using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// The ends of a beam are spaced equally about its centre and nothing gives its length. A dimension from one end to a plane inside it
// grows in another type: Revit kept the oldest of the two where it was and moved the other. Only a type that is refused for lacking
// a place is looked at again, and only where the oldest place is of a kind Revit was seen to hold.
public class FamilyHoldTests
{
    private const long Inner = 100;
    private static Dictionary<long, double> Values(double inner) => new() { [Inner] = inner };

    // 0 the centre plane (anchored), 1 the left end, 2 the right end, 7 a plane inside the left end, 0.5 from it as stored. The
    // form runs from that plane to the right end.
    private static FamilyModel Beam(params FamilyHold[] order)
    {
        var model = FamilySolverTests.Model(moreVariables: [new(-1, false)]);
        var form = model.Extrusions[0] with
        {
            Loops = [[new(7, 3, -1), new(2, 3, -1), new(2, 4, -1), new(7, 4, -1)]],
        };
        return model with
        {
            Equations = [model.Equations[0], new([new(7, 1), new(1, -1)], Inner, 1, 0, 12)],
            Extrusions = [form],
            HoldOrder = order,
        };
    }

    private static readonly FamilyHold OldEnd = new(1, true), RightEnd = new(2, true), Plane = new(7, true);

    [Fact]
    public void TheOldestPlaneStaysAndTheRestMove()
    {
        var model = Beam(OldEnd, RightEnd, Plane);

        Assert.Equal("underdetermined", FamilySolver.Solve(model, Values(0.8)).Refusal?.Code);
        var solution = FamilySolver.Solve(model, Values(0.8), keepStored: true);

        Assert.Null(solution.Refusal);
        // The end stays and the plane moves with the dimension; the other end is where the equal spacing puts it.
        Assert.Equal(new[] { 0, -1.5, 1.5 }, solution.Positions!.Take(3).ToArray());
        Assert.Equal(-0.7, solution.Positions![7], 9);
    }

    [Fact]
    public void WhichPlaneIsOldestDecidesWhichOneMoves()
    {
        var solution = FamilySolver.Solve(Beam(Plane, OldEnd, RightEnd), Values(0.8), keepStored: true);

        Assert.Null(solution.Refusal);
        Assert.Equal(-1, solution.Positions![7], 9);
        Assert.Equal(-1.8, solution.Positions[1], 9);
        Assert.Equal(1.8, solution.Positions[2], 9);
    }

    [Fact]
    public void AnOlderFreeCoordinateOutsideTheFormsDoesNotBlockAConnectedHold()
    {
        var beam = Beam(OldEnd, RightEnd, Plane);
        int unrelated = beam.Variables.Count;
        var model = beam with { Variables = [.. beam.Variables, new(9, false)], HoldOrder = [new(unrelated, false), .. beam.HoldOrder] };

        var solution = FamilySolver.Solve(model, Values(0.8), keepStored: true);
        Assert.Null(solution.Refusal);
        Assert.Equal(-0.7, solution.Positions![7], 9);
        Assert.Equal([OldEnd], FamilySolver.Holds(model));
    }

    [Fact]
    public void AFreeKeptFormDoesNotBlockAnUnrelatedHold()
    {
        var beam = Beam(OldEnd, RightEnd, Plane);
        int kept = beam.Variables.Count;
        var model = beam with
        {
            Variables = [.. beam.Variables, new(9, false)],
            Stored = new Dictionary<int, FamilyStoredPlaces> { [99] = new([kept], new("unsupported-construct", "form 99")) },
        };
        var relations = model with { Extrusions = [] };

        Assert.Equal([0], FamilySolver.Determined(relations, Values(0.8), [0, kept]));
        Assert.Equal([OldEnd], FamilySolver.Holds(model));
        var solution = FamilySolver.Solve(model, Values(0.8), keepStored: true);
        Assert.Null(solution.Refusal);
        Assert.Equal(-0.7, solution.Positions![7], 9);
        Assert.Equal(9, solution.Positions[kept]);
    }

    [Fact]
    public void AnOldestPlaneNoCheckedKindHoldsLeavesTheTypeRefused()
    {
        var model = Beam(OldEnd with { Verified = false }, RightEnd, Plane);

        Assert.Equal("underdetermined", FamilySolver.Solve(model, Values(0.8), keepStored: true).Refusal?.Code);
    }

    [Fact]
    public void ATypeThatKeepsEveryRelationWhereItIsStoredIsComputedAsBefore()
    {
        var plain = FamilySolver.Solve(Beam(), Values(0.5), keepStored: true);
        var held = FamilySolver.Solve(Beam(OldEnd, RightEnd, Plane), Values(0.5), keepStored: true);

        Assert.Null(plain.Refusal);
        Assert.Equal(plain.Positions, held.Positions);
    }

    [Fact]
    public void WithoutAnOrderAndWithoutKeepingStoredTheTypeIsRefusedAsBefore()
    {
        Assert.Equal("underdetermined", FamilySolver.Solve(Beam(), Values(0.8), keepStored: true).Refusal?.Code);
        Assert.Equal("underdetermined", FamilySolver.Solve(Beam(OldEnd, RightEnd, Plane), Values(0.8)).Refusal?.Code);
    }

    [Fact]
    public void AnOrderThatDoesNotPlaceTheFormsHoldsNothing()
    {
        // Only the right end could be held: it leaves the left end and the plane free along the dimension.
        Assert.Equal("underdetermined", FamilySolver.Solve(Beam(new FamilyHold(0, true)), Values(0.8), keepStored: true).Refusal?.Code);
        Assert.Empty(FamilySolver.Holds(Beam(new FamilyHold(0, true))));
    }

    // Whichever order the places are in, with any of them unchecked, the page refuses and computes what C# does.
    [Fact]
    public void ThePageFollowsEveryOrderOfThePlaces()
    {
        FamilyHold[] places = [OldEnd, RightEnd, Plane];
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        foreach (var order in orders)
            foreach (int unchecked_ in new[] { -1, 0, 1, 2 })
            {
                var model = Beam([.. order.Select(i => places[i] with { Verified = i != unchecked_ })]);
                var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model),
                    [(Inner, 0.5)], [(Inner, 0.8)], [(Inner, 1.2)], [(Inner, -0.3)], [(Inner, double.NaN)]);
                Assert.Equal(5, codes.Length);
            }
    }

    // A form a type hides is not placed in it: the places it needs are not held for it, in C# or on the page.
    [Fact]
    public void ThePageFollowsATypeThatHidesAFormThatNeedsAPlace()
    {
        const long Shown = 200;
        FamilyHold[] places = [OldEnd, RightEnd, Plane];
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        foreach (var order in orders)
        {
            var model = Beam([.. order.Select(i => places[i])]);
            // A second form runs from the left end to the centre; the first one stays where it is.
            var other = model.Extrusions[0] with
            {
                ElementId = model.Extrusions[0].ElementId + 1000, VisibilityParameterId = Shown,
                Loops = [[new(1, 3, -1), new(0, 3, -1), new(0, 4, -1), new(1, 4, -1)]],
            };
            model = model with { Extrusions = [model.Extrusions[0], other] };
            var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model),
                [(Inner, 0.5), (Shown, 1)], [(Inner, 0.8), (Shown, 1)], [(Inner, 0.8), (Shown, 0)], [(Inner, 1.2), (Shown, 0)]);
            Assert.Equal(4, codes.Length);
        }
    }

    // Revit was seen to keep a reference plane where it is; the places of a line (a profile, a path) are not held on that evidence.
    [Fact]
    public void OnlyAPlaneIsTakenForTheOldestPlaceToHold()
    {
        var (model, refusal) = FamilyModelBuilder.Build(FamilySweptBlendStayTests.Swept());

        Assert.Null(refusal);
        Assert.Equal(7, model!.HoldOrder.Count(hold => hold.Verified));
        Assert.Contains(model.HoldOrder, hold => !hold.Verified);
    }

    [Fact]
    public void ThePageHoldsTheSamePlace()
    {
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Beam(OldEnd, RightEnd, Plane)),
            [(Inner, 0.5)], [(Inner, 0.8)], [(Inner, 1.2)]);

        Assert.Equal(["", "", ""], codes);
    }
}
