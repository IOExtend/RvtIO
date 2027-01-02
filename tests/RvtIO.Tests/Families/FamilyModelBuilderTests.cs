using RvtIO.BuiltIns;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyModelBuilderTests
{
    private const long Width = 100, Height = 101;

    private static Dictionary<long, double> Values(double width = 3, double height = 2) =>
        new() { [Width] = width, [Height] = height };

    private static FamilyModel Model(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static FamilySolution Solve(FamilyRecords records, double width = 3, double height = 2) =>
        FamilySolver.Solve(Model(records), Values(width, height));

    /// <summary>The corners of the first loop of the only extrusion, and its two ends.</summary>
    private static (List<(double X, double Y)> Corners, double Start, double End) Shape(FamilyRecords records,
        double width = 3, double height = 2)
    {
        var model = Model(records);
        var solution = FamilySolver.Solve(model, Values(width, height));
        Assert.Null(solution.Refusal);
        var positions = solution.Positions!;
        var extrusion = Assert.Single(model.Extrusions);
        Assert.Equal(2, extrusion.Axis);
        return (extrusion.Loops[0].Select(v => (Math.Round(positions[v.X], 9), Math.Round(positions[v.Y], 9))).ToList(),
            positions[extrusion.Start], positions[extrusion.End]);
    }

    [Fact]
    public void TheLeafBuildsAndSolvesToANewWidth()
    {
        var (corners, start, end) = Shape(SyntheticFamily.Leaf(), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    // The width moves the bottom of the blend; its top stays on the planes that hold it, and its end face looks as stored.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlendHasItsTopProfileAtItsEnd(bool topInward)
    {
        var model = Model(SyntheticFamily.Blend(topInward));
        var solution = FamilySolver.Solve(model, Values(4, 3));
        Assert.Null(solution.Refusal);
        var positions = solution.Positions!;
        var blend = Assert.Single(model.Extrusions);
        List<(double, double)> Corners(IReadOnlyList<FamilyVertex> loop) =>
            [.. loop.Select(v => (Math.Round(positions[v.X], 9), Math.Round(positions[v.Y], 9)))];

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], Corners(Assert.Single(blend.Loops)));
        Assert.Equal([(-1, -0.5), (1, -0.5), (1, 0.5), (-1, 0.5)], Corners(blend.Blend!.Loop));
        Assert.Equal((0, 3), (positions[blend.Start], positions[blend.End]));
        Assert.Equal((false, topInward), (blend.Blend.StartInward, blend.Blend.EndInward));
    }

    // A side of a blend leans: a dimension to it measures nothing the model keeps.
    [Fact]
    public void ADimensionToASideOfABlendIsRefused()
    {
        var blend = SyntheticFamily.Blend().Add(SyntheticFamily.Alignment(74, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 3, -1)));

        var (model, refusal) = FamilyModelBuilder.Build(blend);

        Assert.Null(model);
        Assert.Equal(("unrecognized-reference", "reference of 74 to tag 3 of element 50"), (refusal!.Code, refusal.Detail));
    }

    // The right plane of the profile at a cap of the blend (the bottom is 3 wide, the top 2 wide), aligned to the edge of the right side
    // on that cap: the history numbers the top profile 0 and the bottom one 1, whichever offset is the larger.
    private static readonly FamilyBlendStep[] Pairs =
        [new(false, 0, 0), new(true, 0, 1), new(false, 1, 1), new(true, 1, 2), new(false, 2, 2), new(true, 2, 3), new(false, 3, 3), new(true, 3, 0)];

    private static FamilyRecords BlendEdge(double planeX, int[] edge, int axis = 0, int sub = -1, int start = 0, int end = 2, int held = 10,
        FamilyBlendStep[]? pairs = null)
    {
        var blend = SyntheticFamily.Blend().WithExtrusion(e => e with
        {
            Start = start, End = end, EdgeHistory = new Dictionary<int, int[]> { [7] = edge },
            Blend = e.Blend! with { Steps = pairs },
        });
        // The top plane of the leaf is held to the end cap, which a swapped pair of offsets would move.
        if (start > end) blend = blend.Without(34);
        double[] origin = [axis == 0 ? planeX : 0, 0, axis == 2 ? planeX : 0], normal = [axis == 0 ? 1 : 0, 0, axis == 2 ? 1 : 0];
        return (blend with { Planes = [.. blend.Planes, new(11, "RefPlane", 12, origin, normal)] })
            .Add(SyntheticFamily.Alignment(75, axis, (11, 0, -1), (SyntheticFamily.Extrusion, 7, sub)))
            // And to the plane that holds the right side of the cap the edge is meant to be on: the top one is 10, the bottom one 3.
            .Add(SyntheticFamily.Alignment(76, axis, (11, 0, -1), (held, 0, -1)));
    }

    [Theory]
    [InlineData(0, 1, 0, 2)]
    [InlineData(1, 1.5, 0, 2)]
    [InlineData(0, 1, 3, 1)]
    [InlineData(1, 1.5, 3, 1)]
    public void TheEdgeOfASideOfABlendOnACapIsTheEdgeOfTheProfileCurveThere(int cap, double planeX, int start, int end)
    {
        var records = BlendEdge(planeX, [13, 1, cap], start: start, end: end, held: cap == 0 ? 10 : 3);

        // The plane follows the right side of its profile: the bottom one moves with the width, the top one is held by planes.
        Assert.Null(Solve(records).Refusal);
        Assert.Null(Solve(records, 4).Refusal);

        // On the other cap the side is elsewhere, and what holds the plane there does not hold the edge.
        var other = BlendEdge(planeX, [13, 1, 1 - cap], start: start, end: end, held: cap == 0 ? 10 : 3);
        Assert.NotNull(Solve(other, 4).Refusal);
    }

    // The faces of a blend joined by pairs are not each a segment and the segment it is joined to: the edge of a side on a cap is
    // a corner there, not the edge of a profile curve.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheEdgeOfASideOfABlendJoinedByPairsIsRefused(int cap) =>
        AssertRefused(BlendEdge(1, [13, 1, cap], pairs: Pairs), "unrecognized-reference", "tag 7");

    // The model has the faces in the order the start of the blend gives them: a blend whose end is below its start runs the other way.
    [Theory]
    [InlineData(0, 2, false)]
    [InlineData(3, 1, true)]
    public void ABlendJoinedByPairsKeepsItsFacesWhereTheStartIs(int start, int end, bool swapped)
    {
        var records = SyntheticFamily.Blend().WithExtrusion(e => e with { Start = start, End = end, Blend = e.Blend! with { Steps = Pairs } });
        if (swapped) records = records.Without(34);

        // A material of the side on the second segment of the bottom goes with that segment.
        int side = records.Extrusions[0].FaceHistory.Single(face => face.Value is [3, 1]).Key;
        records = records.WithExtrusion(e => e with { FaceMaterials = new Dictionary<int, int> { [side] = 7 } });

        var model = Model(records);
        var extrusion = Assert.Single(model.Extrusions);

        Assert.Equal(Pairs.Select(step => step with { OnStart = step.OnStart != swapped }), extrusion.Blend!.Steps);
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var painted = FamilyExtrusionBuilder.Faces(extrusion, positions, key => extrusion.Materials.GetValueOrDefault(key), allOut: true)
            .Where(face => face.RenderStyleId == 7).ToList();
        // One triangle, two of whose corners are at the bottom of the blend.
        var corners = Assert.Single(painted).OuterVertices!;
        Assert.Equal(2, corners.Count(corner => Math.Abs(corner[2] - start) < 1e-9));
    }

    // What of a blend edge is not read is refused: the end of an edge, an edge along the blend, along its axis, and the edges between sides.
    [Theory]
    [InlineData(new[] { 13, 1, 0 }, 0, 0)] // an end of the edge
    [InlineData(new[] { 13, 1, 0 }, 2, -1)] // along the blend
    [InlineData(new[] { 13, 9, 0 }, 0, -1)] // a curve the blend has no side for
    [InlineData(new[] { 13, 1, 2 }, 0, -1)] // no cap
    [InlineData(new[] { 14, 1, 1 }, 0, -1)] // an edge where two sides meet
    public void ABlendEdgeThatIsNotAnEdgeOfASideOnACapAcrossTheAxisIsRefused(int[] edge, int axis, int sub) =>
        AssertRefused(BlendEdge(1, edge, axis, sub), "unrecognized-reference", "tag 7");

    [Fact]
    public void TheStoredValuesGiveTheStoredShape()
    {
        var (corners, start, end) = Shape(SyntheticFamily.Leaf());

        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.5)], corners);
        Assert.Equal((0, 2), (start, end));
    }

    // With the alignment to the top plane the end follows it; without it the end keeps its stored offset.
    [Fact]
    public void ACapWithoutAStrongRelationKeepsItsOffset()
    {
        var leaf = SyntheticFamily.Leaf();
        var (_, _, end) = Shape(leaf.Without(34), 3, 5);

        Assert.Equal(2, end, 1e-12);
    }

    [Fact]
    public void AnUnlockedDimensionDoesNotMoveACap()
    {
        var leaf = SyntheticFamily.Leaf().Without(34);
        var unlocked = SyntheticFamily.Linear(35, 2, 28, [(8, 0, -1), (SyntheticFamily.Extrusion, 0, -1)], [0], [-1], [0]);
        var (_, _, end) = Shape(leaf with { Dimensions = [.. leaf.Dimensions, unlocked] }, 3, 5);

        Assert.Equal(2, end, 1e-12);
    }

    [Fact]
    public void AParameterBoundEndFollowsTheParameter()
    {
        var leaf = SyntheticFamily.Leaf().Without(34);
        var bound = leaf with { Associations = [new(SyntheticFamily.Extrusion, -1001801, Height)] };

        var (_, start, end) = Shape(bound, 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    // The parameter of an extrusion end is an offset from the sketch plane: zero or below is a valid place for it, while a
    // labelled dimension is no length below zero.
    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    public void AParameterBoundStartMayBeAtOrBelowTheSketchPlane(double offset)
    {
        const long Offset = 102;
        var leaf = SyntheticFamily.Leaf().Without(34);
        var model = Model(leaf with { Associations = [new(SyntheticFamily.Extrusion, -1001800, Offset)] });
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Offset] = offset };

        var solution = FamilySolver.Solve(model, values);

        Assert.Null(solution.Refusal);
        Assert.Null(FamilyContourChecks.Check(model, solution.Positions!, values));
        Assert.Equal(offset, solution.Positions![model.Extrusions[0].Start], 1e-12);
    }

    // A dimension runs along its axis from each reference to the next: the only thing that tells which way a segment the
    // file saves without a length grows.
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ASegmentSavedWithoutALengthRunsTheWayOfItsDimension(int way)
    {
        const long Apron = 102;
        var model = Model(SyntheticFamily.Apron(Apron, way));

        foreach (var (apron, code) in new (double, string?)[] { (0.5, null), (0, null), (-0.5, "degenerate-geometry") })
        {
            var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Apron] = apron };
            var solution = FamilySolver.Solve(model, values);

            Assert.Null(solution.Refusal);
            Assert.Equal(apron * way, solution.Positions![model.Extrusions[0].Start], 1e-12);
            Assert.Equal(code, FamilyContourChecks.Check(model, solution.Positions!, values)?.Code);
        }
    }

    // Revit saves labelled dimensions of no length, so a type may give one none where the file has one; what that collapses
    // is refused by the forms, and a length below zero is none Revit takes.
    [Fact]
    public void ASegmentSavedWithALengthMayHaveNoneInAType()
    {
        const long Apron = 102;
        var model = Model(SyntheticFamily.RaisedApron(Apron));

        // The label refuses a length below zero; the extrusion refuses an end that meets its start.
        foreach (var (value, refused) in new (double, long?)[] { (0.5, null), (0, null), (-0.5, Apron), (2, SyntheticFamily.Extrusion) })
        {
            var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Apron] = value };
            var solution = FamilySolver.Solve(model, values);

            Assert.Null(solution.Refusal);
            Assert.Equal(value, solution.Positions![model.Extrusions[0].Start], 1e-12);
            var refusal = FamilyContourChecks.Check(model, solution.Positions!, values);
            Assert.Equal(refused is { } id ? FormattableString.Invariant($"degenerate-geometry {id}") : null,
                refusal is null ? null : $"{refusal.Code} {refusal.Detail}");
        }
    }

    [Fact]
    public void ADownwardSketchPlaneSwapsTheCapsOfTheModel()
    {
        var leaf = SyntheticFamily.Leaf().Without(34);
        var (_, start, end) = Shape(leaf.WithExtrusion(e => e with { PlaneNormal = [0, 0, -1] }));

        Assert.Equal((-2, 0), (start, end));
    }

    // Edge 6 is the edge of the first profile curve on the cap j: 0 the end cap, 1 the start cap. The right side plane
    // aligned to the end of that edge holds only when that end is read as the right one; the left one contradicts the width.
    // The profile curve runs to the right either way, also when the sketch line is drawn the other way.
    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(1, 0, true)]
    public void AnEdgeEndFollowsItsProfileCurve(int cap, int sub, bool reversed)
    {
        var leaf = SyntheticFamily.Leaf();
        if (reversed) leaf = leaf.WithFirstCurveReversed();
        var aligned = leaf.WithExtrusion(e => e with { EdgeHistory = new Dictionary<int, int[]> { [6] = [1, 0, cap] } })
            .Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 6, sub)));

        Assert.Null(Solve(aligned).Refusal);
        Assert.Null(Solve(aligned, 4).Refusal);
    }

    // The history numbers the caps by their offsets, the larger one 0; which cap the number names was not read from the file for a
    // dimension where the start is not below the end, so a reference that depends on the number is not read there, but for the end of
    // a curve that the point the dimension keeps for it tells (below). The edge of a curve across the axis of the dimension is where
    // the curve is on either cap.
    [Theory]
    [InlineData(3, 2)] // the start above the end
    [InlineData(2, 2)] // no depth
    public void AnEdgeOfAnExtrusionWhoseStartIsNotBelowItsEndIsOnlyReadAcrossTheDimension(double start, double end)
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with
        {
            Start = start, End = end, EdgeHistory = new Dictionary<int, int[]> { [6] = [1, 0, 0] },
        });

        // Along the extrusion, and along the curve at its end.
        AssertRefused(leaf.Add(SyntheticFamily.Alignment(35, 2, (8, 0, -1), (SyntheticFamily.Extrusion, 6, -1))),
            "unrecognized-reference", "tag 6");
        AssertRefused(leaf.Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 6, 1))),
            "unrecognized-reference", "tag 6");
        // Across the curve, which the line of the profile places whichever cap the edge is on.
        Assert.Null(Solve(leaf.Add(SyntheticFamily.Alignment(35, 1, (5, 0, -1), (SyntheticFamily.Extrusion, 6, -1)))).Refusal);
    }

    [Fact]
    public void AnEdgeOfAnExtrusionWhoseStartIsBelowItsEndIsReadAlongTheExtrusionToo()
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with { EdgeHistory = new Dictionary<int, int[]> { [6] = [1, 0, 0] } });

        Assert.Null(Solve(leaf.Add(SyntheticFamily.Alignment(35, 2, (8, 0, -1), (SyntheticFamily.Extrusion, 6, -1)))).Refusal);
    }

    // Where the start is above the end, the right plane is aligned to the right end of the edge of the front curve on the cap with
    // the larger offset (the start cap, number 0), as the point the dimension keeps for the edge says: it is the end of the line of
    // that curve on that cap, whichever end the number of the end of the edge names.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AnEdgeEndOfAnExtrusionWhoseStartIsAboveItsEndIsTheOneThePointOfTheDimensionLiesAt(int sub)
    {
        var leaf = SyntheticFamily.Leaf().Without(31).WithExtrusion(e => e with
        {
            Start = 3, End = 2, EdgeHistory = new Dictionary<int, int[]> { [6] = [1, 0, 0] },
        });
        FamilyRecords Aligned(double[] point) => leaf.Add(SyntheticFamily.Alignment(31, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 6, sub))
            with { RefPoints = [[1.5, 0, 0], point] });

        // The right end of the front curve, on the plane of the start cap: the width moves it and the caps stay (the model has the
        // lower one first).
        var (corners, low, high) = Shape(Aligned([1.5, -0.5, 3]), 4);
        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(2, low, 1e-12);
        Assert.Equal(3, high, 1e-12);

        // The left end is another place: the right plane would be held to it, and the width could not move it.
        Assert.NotNull(Solve(Aligned([-1.5, -0.5, 3]), 4).Refusal);
        // A point that is at neither end of the line on that cap (on the other cap, between the ends, off the curve), a point with
        // no coordinates for the axes and a dimension that keeps no points name no end.
        foreach (double[] point in new double[][] { [1.5, -0.5, 2], [0, -0.5, 3], [1.5, 0.5, 3], [1.5, -0.5] })
            AssertRefused(Aligned(point), "unrecognized-reference", "tag 6");
        AssertRefused(leaf.Add(SyntheticFamily.Alignment(31, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 6, sub))), "unrecognized-reference", "tag 6");
        // The same reference twice in one dimension has two points, and none is taken.
        AssertRefused(leaf.Add(SyntheticFamily.Alignment(31, 0, (SyntheticFamily.Extrusion, 6, sub), (SyntheticFamily.Extrusion, 6, sub))
            with { RefPoints = [[1.5, -0.5, 3], [1.5, -0.5, 3]] }), "unrecognized-reference", "tag 6");
    }

    [Fact]
    public void AWholeCapEdgeAlongTheExtrusionIsItsCap()
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with
        {
            EdgeHistory = new Dictionary<int, int[]> { [6] = [1, 0, 0], [7] = [1, 0, 1] },
        });
        // The labelled height now runs from the edge on the start cap to the edge on the end cap, and the level holds the
        // lower one.
        var labelled = leaf.Without(24).Without(34)
            .Add(SyntheticFamily.Linear(24, 2, 8,
                [(SyntheticFamily.Extrusion, 7, -1), (SyntheticFamily.Extrusion, 6, -1)], [0], [Height], [2]))
            .Add(SyntheticFamily.Alignment(36, 2, (7, 0, -1), (SyntheticFamily.Extrusion, 7, -1)));

        var (_, start, end) = Shape(labelled, 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    [Fact]
    public void ASideEdgeTakesTheCurveAcrossTheAxis()
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with
        {
            EdgeHistory = new Dictionary<int, int[]> { [8] = [2, 0, 1] },
        });
        var aligned = leaf.Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 8, -1)));

        Assert.Null(Solve(aligned, 4).Refusal);
    }

    [Fact]
    public void AnArcInTheProfileIsUnsupported() =>
        AssertRefused(SyntheticFamily.Leaf().WithLine(41, line => line with { IsStraight = false }),
            "unsupported-construct", "41");

    [Fact]
    public void ASlantedSideFollowsWhatHoldsItsEnds()
    {
        var (corners, _, _) = Shape(Trapezoid(), 4, 2);

        Assert.Equal([(-2, -0.5), (2, -0.5), (1.5, 0.5), (-2, 0.5)], corners);
    }

    [Fact]
    public void ASlantedSideNothingHoldsAtAnEndLeavesTheShapeUnderdetermined() =>
        Assert.Equal("underdetermined", Solve(Trapezoid().Without(36), 4).Refusal?.Code);

    // A right angle, or a horizontal or vertical constraint that does not name a line along an axis, would hold the slanted
    // side in a way the model does not keep.
    [Theory]
    [InlineData("VarSketchLSegPerpToLSegConstrObj", null)]
    [InlineData("VarSketchHorVerConstrObj", null)]
    [InlineData("VarSketchHorVerConstrObj", 42)]
    public void AConstraintThatMayHoldASlantedSideIsRefused(string name, int? curve)
    {
        var records = Trapezoid();

        AssertRefused(records with { Constraints = [.. records.Constraints, new(40, name, curve)] },
            "unrecognized-reference", $"{name} of sketch 40");
    }

    // The leaf as a triangle: its front is the base, held at its ends by the left and right planes, and its two other sides rise to
    // the apex at a right angle, which is the only thing that places the apex.
    internal static FamilyRecords RightAngleRoof(bool rightAngle = true)
    {
        var leaf = SyntheticFamily.Leaf().Without(31).Without(32).Without(33);
        var extrusion = leaf.Extrusions[0];
        return leaf.Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (41, 0, 1))).Add(SyntheticFamily.Alignment(36, 0, (2, 0, -1), (41, 0, 0))) with
        {
            Lines = [.. leaf.Lines.Where(line => line.Id != 44).Select(line => line.Id == 42 ? line with { End = [0, 1, 0] }
                : line.Id == 43 ? line with { Start = [0, 1, 0], End = [-1.5, -0.5, 0] } : line)],
            Joints = [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 41, 0)],
            Extrusions = [extrusion with
            {
                Loops = [[0, 1, 2]],
                ProfileCurves = extrusion.ProfileCurves.Where(pair => pair.Key < 3).ToDictionary(pair => pair.Key, pair => pair.Value),
                FaceHistory = extrusion.FaceHistory.Where(pair => pair.Key < 5).ToDictionary(pair => pair.Key, pair => pair.Value),
            }],
            Constraints =
            [
                new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj", 41),
                .. rightAngle ? new FamilySketchConstraint[] { new(40, "VarSketchLSegPerpToLSegConstrObj", 42, 43) } : [],
            ],
        };
    }

    // The roof whose base is a locked length from the right plane: the width moves the whole of it.
    internal static FamilyRecords RigidRoof() => RightAngleRoof().Without(36)
        .Add(SyntheticFamily.Linear(36, 0, 12, [(41, 0, 0), (41, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1], [3]));

    // Each side of a right angle between two slanted sides keeps the direction it is drawn at, so they move as they are with the base.
    [Theory]
    [InlineData(3, 0)]
    [InlineData(4, 0.5)]
    [InlineData(1, -1)]
    public void ARightAngleBetweenSlantedSidesHoldsTheDirectionOfEach(double width, double moved)
    {
        var (corners, _, _) = Shape(RigidRoof(), width, 2);

        Assert.Equal([(-1.5 + moved, -0.5), (1.5 + moved, -0.5), (moved, 1)], corners);
    }

    // A wider base leaves the two sides more ways to stay at a right angle than one, and none is known to be the one Revit takes.
    [Theory]
    [InlineData(3, null)]
    [InlineData(4, "unverified-anchor")]
    [InlineData(1, "unverified-anchor")]
    public void ARightAngleBetweenSlantedSidesOfOtherLengthsIsRefused(double width, string? code) =>
        Assert.Equal(code, Solve(RightAngleRoof(), width).Refusal?.Code);

    // A side whose slope a label gives turns with it, and the right angle would turn the other side too, which no relation of the model
    // does: the family is refused, though a locked angle holds the other side as well.
    [Fact]
    public void ARightAngleOfASideThatALabelTurnsIsRefused()
    {
        var roof = RightAngleRoof();
        roof = roof with
        {
            Lines = [.. roof.Lines.Select(line => line.Id == 42 ? line with { End = [0.9, 0.7, 0] } : line.Id == 43 ? line with { Start = [0.9, 0.7, 0] } : line)],
            AngularDimensions =
            [
                new(37, [new(43, 0, -1), new(5, 0, -1)], AngleParameter, Math.Atan(0.5), 12, FamilyRules.LockedSegmentFlag, false),
                new(38, [new(42, 0, -1), new(5, 0, -1)], -1, Math.Atan(2), 12, FamilyRules.LockedSegmentFlag, false),
            ],
            Referrers =
            [
                .. roof.Referrers, new(37, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 43), new(38, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42),
            ],
        };

        AssertRefused(roof, "unrecognized-reference", "VarSketchLSegPerpToLSegConstrObj of sketch 40");
        // Without the right angle the two angles place the apex.
        Assert.Null(FamilyModelBuilder.Build(roof with { Constraints = [.. roof.Constraints.Where(c => c.OtherCurveId == null)] }).Refusal);
    }

    [Fact]
    public void ASlantedApexNothingHoldsButARightAngleIsUnderdetermined() =>
        Assert.Equal("underdetermined", Solve(RightAngleRoof(rightAngle: false)).Refusal?.Code);

    [Fact]
    public void ALineThatLeavesThePlaneOfTheSketchIsUnsupported() =>
        AssertRefused(SyntheticFamily.Leaf().WithLine(42, line => line with { End = [1.5, 0.5, 0.2] }),
            "unsupported-construct", "42");

    // The leaf with its back side shorter at the right: the end of the lower side stays on the right plane, and the end of the
    // upper side is half a foot from it, so the side between them is slanted.
    internal static FamilyRecords Trapezoid(double upper = 1.0) => SyntheticFamily.Leaf().Without(31)
        .WithLine(42, line => line with { End = [upper, 0.5, 0] }).WithLine(43, line => line with { Start = [upper, 0.5, 0] })
        .Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (41, 0, 1)))
        .Add(SyntheticFamily.Linear(36, 0, 12, [(43, 0, 0), (3, 0, -1)], [1], [-1], [0.5])) with
        {
            Constraints = [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj", 41)],
        };

    private const long Depth = 102, AngleParameter = 103;

    /// <summary>The <see cref="Trapezoid"/> with a labelled depth, whose slanted side an angle to <paramref name="plane"/> holds
    /// in place of the length from the right plane to its upper end (or as well as it, with <paramref name="length"/>). The
    /// side runs half a foot to the left for each foot to the back: the file draws it at atan 2 from the front plane and the
    /// front side, and at atan 0.5 from the right plane and the left side. A <paramref name="second"/> angle to another of
    /// them holds it as well; <paramref name="reversed"/> draws the side from its upper end; with <paramref name="upper"/> of 2
    /// it leans to the right (half a foot) instead.</summary>
    internal static FamilyRecords SlopedTrapezoid(long depth, long segmentFlags, int plane = 5, double? value = null,
        bool length = false, long parameter = -1, int? second = null, bool reversed = false, long? secondFlags = null,
        double upper = 1.0)
    {
        var records = (length ? Trapezoid(upper) : Trapezoid(upper).Without(36)).Without(23)
            .Add(SyntheticFamily.Linear(23, 1, 8, [(5, 0, -1), (6, 0, -1)], [0], [depth], [1]));
        if (reversed) records = Reversed(records, 42);
        FamilyAngularDimension Angle(int id, int other, double? angle, long flags) =>
            new(id, [new(42, 0, -1), new(other, 0, -1)], parameter, angle ?? DrawnAngle(other), 12, flags, false);
        return records with
        {
            AngularDimensions = second is int other
                ? [Angle(37, plane, value, segmentFlags), Angle(38, other, null, secondFlags ?? segmentFlags)]
                : [Angle(37, plane, value, segmentFlags)],
            Referrers =
            [
                .. records.Referrers, new(37, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42),
                .. second is null ? [] : new FamilyReferrer[] { new(38, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42) },
            ],
        };
    }

    private static double DrawnAngle(int other) => other is 3 or 44 ? Math.Atan(0.5) : Math.Atan(2);

    // The same family with a line drawn the other way: the joints and the profile name its other ends.
    private static FamilyRecords Reversed(FamilyRecords records, int id) =>
        records.WithLine(id, line => line with { Start = line.End, End = line.Start }) with
        {
            Joints = [.. records.Joints.Select(joint => joint with
            {
                End = joint.LineId == id ? 1 - joint.End : joint.End,
                OtherEnd = joint.OtherLineId == id ? 1 - joint.OtherEnd : joint.OtherEnd,
            })],
            Extrusions = [.. records.Extrusions.Select(extrusion => extrusion with
            {
                ProfileCurves = extrusion.ProfileCurves.ToDictionary(pair => pair.Key,
                    pair => pair.Value.LineId == id ? pair.Value with { Reversed = !pair.Value.Reversed } : pair.Value),
            })],
        };

    private static List<(double X, double Y)> Corners(FamilyRecords records, double width, double depth)
    {
        var model = Model(records);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = width, [Height] = 2, [Depth] = depth });
        Assert.Null(solution.Refusal);
        return [.. Assert.Single(model.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 9), Math.Round(solution.Positions[v.Y], 9)))];
    }

    // An unlabelled angle keeps the slope the file draws the side at, measured from either plane or from a side along an axis,
    // from either side of it, and whichever way the side is drawn; unlocked, it holds the upper end that nothing else holds.
    // Twice as deep, the side goes twice as far to the left.
    [Theory]
    [InlineData(5, false, FamilyRules.LockedSegmentFlag, false)]
    [InlineData(5, true, FamilyRules.LockedSegmentFlag, false)]
    [InlineData(3, false, FamilyRules.LockedSegmentFlag, false)]
    [InlineData(3, true, FamilyRules.LockedSegmentFlag, false)]
    [InlineData(5, false, FamilyRules.UnlockedSegmentFlag, false)]
    [InlineData(41, false, FamilyRules.LockedSegmentFlag, false)]
    [InlineData(44, true, FamilyRules.LockedSegmentFlag, false)]
    [InlineData(5, false, FamilyRules.LockedSegmentFlag, true)]
    [InlineData(3, false, FamilyRules.UnlockedSegmentFlag, true)]
    public void AnAngleOfASlantedSideKeepsItsSlope(int plane, bool otherSide, long segmentFlags, bool reversed)
    {
        double angle = DrawnAngle(plane);
        var records = SlopedTrapezoid(Depth, segmentFlags, plane, otherSide ? Math.PI - angle : angle, reversed: reversed);

        Assert.Equal([(-2, -1), (2, -1), (1, 1), (-2, 1)], Corners(records, 4, 2));
        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1, 0.5), (-1.5, 0.5)], Corners(records, 3, 1));
    }

    // Two angles of the side hold the one slope it is drawn at: neither the rounding of either slope nor holding it twice
    // flattens the side.
    [Theory]
    [InlineData(3, FamilyRules.LockedSegmentFlag)]
    [InlineData(3, FamilyRules.UnlockedSegmentFlag)]
    [InlineData(44, FamilyRules.LockedSegmentFlag)]
    [InlineData(41, FamilyRules.UnlockedSegmentFlag)]
    public void TwoAnglesOfASlantedSideKeepItsSlope(int second, long segmentFlags)
    {
        var records = SlopedTrapezoid(Depth, segmentFlags, second: second);

        Assert.Equal([(-2, -1), (2, -1), (1, 1), (-2, 1)], Corners(records, 4, 2));
        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1, 0.5), (-1.5, 0.5)], Corners(records, 3, 1));
    }

    // An unlocked angle holds only what the length from the right plane leaves free, so the side leans less; a locked one
    // holds the slope too, which no box deeper than the saved one can keep with that length.
    [Fact]
    public void AnUnlockedAngleOfASlantedSideYieldsToALength() =>
        Assert.Equal([(-2, -1), (2, -1), (1.5, 1), (-2, 1)],
            Corners(SlopedTrapezoid(Depth, FamilyRules.UnlockedSegmentFlag, length: true), 4, 2));

    // So does an unlocked angle beside a locked one, whichever comes first.
    [Theory]
    [InlineData(FamilyRules.LockedSegmentFlag, null)]
    [InlineData(FamilyRules.UnlockedSegmentFlag, FamilyRules.LockedSegmentFlag)]
    public void ALockedAngleOfASlantedSideAndALengthToItsEndContradict(long segmentFlags, long? secondFlags)
    {
        var model = Model(SlopedTrapezoid(Depth, segmentFlags, length: true, second: secondFlags == null ? null : 3,
            secondFlags: secondFlags));

        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Depth] = 1 }).Refusal);
        Assert.Equal("inconsistent",
            FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Depth] = 2 }).Refusal?.Code);
    }

    // A label on an angle to the front plane turns the side by the value of a type: the depth puts both its ends across the
    // plane (a foot apart at the saved depth), so the angle puts the end that nothing else puts, along the plane; the side leans
    // the way the file draws it.
    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(2.0, 1.0)]
    [InlineData(1.0, 3.0)]
    public void ALabelledAngleOfASlantedSideTurnsItFromThePlane(double depth, double tangent)
    {
        var records = SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5, parameter: AngleParameter);
        double angle = Math.Atan(tangent);

        var model = Model(records);
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = depth, [AngleParameter] = angle });
        Assert.Null(solution.Refusal);
        var corners = Assert.Single(model.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 9), Math.Round(solution.Positions[v.Y], 9))).ToList();
        // The side runs from the right front corner back: depth along y, a depth over the tangent along x, to the left.
        Assert.Equal((Math.Round(1.5 - depth / tangent, 9), Math.Round(depth / 2, 9)), corners[2]);
        Assert.Equal((1.5, -Math.Round(depth / 2, 9)), corners[1]);
    }

    // From the right plane the side runs the other way round: a depth along the plane puts the end across it by the tangent.
    [Theory]
    [InlineData(1.0, 0.5)]
    [InlineData(2.0, 0.25)]
    [InlineData(1.0, 2.0)]
    public void ALabelledAngleToAPlaneAlongTheDepthPutsTheEndAcrossIt(double depth, double tangent)
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 3, parameter: AngleParameter));
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = depth, [AngleParameter] = Math.Atan(tangent) });

        Assert.Null(solution.Refusal);
        var corner = Assert.Single(model.Extrusions).Loops[0][2];
        Assert.Equal((Math.Round(1.5 - depth * tangent, 9), Math.Round(depth / 2, 9)),
            (Math.Round(solution.Positions![corner.X], 9), Math.Round(solution.Positions[corner.Y], 9)));
    }

    // The side leans the way the file draws it, to the left or to the right, whichever end it is drawn from, and from either
    // plane: the sign of its two runs in the file is the way each type turns it.
    [Theory]
    [InlineData(5, false, false)]
    [InlineData(5, true, false)]
    [InlineData(5, false, true)]
    [InlineData(5, true, true)]
    [InlineData(3, false, false)]
    [InlineData(3, true, false)]
    [InlineData(3, false, true)]
    [InlineData(3, true, true)]
    public void ALabelledAngleOfASlantedSideLeansTheWayTheFileDrawsIt(int plane, bool right, bool reversed)
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane, parameter: AngleParameter, reversed: reversed,
            upper: right ? 2.0 : 1.0));
        // Twice as deep as saved, and the angle turned so that the side runs one along for each across (from the front plane) or
        // each along for one across (from the right plane).
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = 2, [AngleParameter] = Math.PI / 4 });

        Assert.Null(solution.Refusal);
        var corner = Assert.Single(model.Extrusions).Loops[0][2];
        double lean = right ? 1 : -1;
        Assert.Equal((Math.Round(1.5 + lean * 2, 9), 1.0),
            (Math.Round(solution.Positions![corner.X], 9), Math.Round(solution.Positions[corner.Y], 9)));
    }

    // A right angle runs the side across the plane with no run along it. Where the relations put the run along and one end across,
    // no end across is where the angle puts it; where they put both ends across and one end along, the side would run no way along
    // whatever the ends across are, which the angle then does not hold: both are refused. A hair off a right angle is no right
    // angle (the tangent is large, and the type is computed or not by its shape).
    [Theory]
    [InlineData(3, Math.PI / 2, "inconsistent")]
    [InlineData(3, -Math.PI / 2, "inconsistent")]
    [InlineData(3, double.NaN, "inconsistent")]
    [InlineData(3, Math.PI / 2 + 1e-12, "inconsistent")]
    [InlineData(5, Math.PI / 2, "inconsistent")]
    [InlineData(5, Math.PI / 2 + 1e-12, "inconsistent")]
    [InlineData(5, Math.PI / 2 - 1e-6, null)]
    public void ALabelledRightAngleOfASlantedSideIsRefused(int plane, double angle, string? code)
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane, parameter: AngleParameter));
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = 1, [AngleParameter] = angle });

        Assert.Equal(code, solution.Refusal?.Code);
    }

    // With the ends across the plane level there is no run across for a right angle to tell apart from one along it: the side
    // would have no length, and the right angle is refused as it is with them apart.
    [Theory]
    [InlineData(5)]
    [InlineData(3)]
    public void ALabelledRightAngleOfALevelSideIsRefused(int plane)
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane, parameter: AngleParameter));

        var refusal = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = 0, [AngleParameter] = Math.PI / 2 }).Refusal;

        Assert.Equal("inconsistent", refusal?.Code);
    }

    // An angle of none is no slope Revit was shown to give the side: refused, with the ends across the plane apart or level.
    [Theory]
    [InlineData(1.0, "inconsistent")]
    [InlineData(0.0, "inconsistent")]
    public void ALabelledAngleOfNoneOfASlantedSideLeavesNoWayAlong(double depth, string code)
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5, parameter: AngleParameter));

        var refusal = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = depth, [AngleParameter] = 0 }).Refusal;

        Assert.Equal(code, refusal?.Code);
        Assert.Equal("37", refusal!.Detail);
    }

    // What the relations determine does not depend on the values: the check of the structure gives every label the value 0, an
    // angle that turns the side along the plane and so puts nothing from it, and still finds the model determined.
    [Theory]
    [InlineData(5)]
    [InlineData(3)]
    public void TheStructureOfALabelledAngleOfASlantedSideDoesNotDependOnItsValue(int plane)
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane, parameter: AngleParameter));
        var zero = model.Equations.Select(equation => equation.ParameterId).OfType<long>().Distinct().ToDictionary(id => id, _ => 0.0);

        Assert.NotEqual("underdetermined", FamilySolver.Solve(model, zero, structureOnly: true).Refusal?.Code);
    }

    // The upper end of the side stays where the angle puts it only if the relations leave it free: with its length from the
    // right plane held as well, the angle has to agree with that length (a type that turns the side otherwise contradicts it).
    [Fact]
    public void ALabelledAngleOfASlantedSideHeldByALengthToItsEndHasToAgreeWithIt()
    {
        var model = Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5, length: true, parameter: AngleParameter));
        var values = new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Depth] = 1, [AngleParameter] = Math.Atan(2) };

        Assert.Null(FamilySolver.Solve(model, values).Refusal);
        values[AngleParameter] = Math.Atan(1);
        Assert.Equal("inconsistent", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // An angle the file does not draw the side at measures something else, labelled or not; the level the sketch is drawn on is no
    // plane the side leans from.
    [Theory]
    [InlineData(5, 1.0, -1L)]
    [InlineData(5, 1.0, AngleParameter)]
    [InlineData(3, 1.0, -1L)]
    [InlineData(7, null, -1L)]
    [InlineData(7, null, AngleParameter)]
    public void AnyOtherAngleOfASlantedSideIsRefused(int plane, double? value, long parameter) =>
        AssertRefused(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane, value, parameter: parameter),
            "unrecognized-reference", "AngularDim 37");

    private static List<(double X, double Y)> LabelledCorners(FamilyRecords records, double width, double depth, double angle)
    {
        var model = Model(records);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double>
            { [Width] = width, [Height] = 2, [Depth] = depth, [AngleParameter] = angle });
        Assert.Null(solution.Refusal);
        return [.. Assert.Single(model.Extrusions).Loops[0]
            .Select(v => (Math.Round(solution.Positions![v.X], 9), Math.Round(solution.Positions[v.Y], 9)))];
    }

    /// <summary>The <see cref="SlopedTrapezoid"/> whose angle to the front plane is labelled, saved on the acute side of a right
    /// angle or on the obtuse one.</summary>
    private static FamilyRecords Labelled(bool obtuse) => SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag,
        value: obtuse ? Math.PI - DrawnAngle(5) : DrawnAngle(5), parameter: AngleParameter);

    // The label of an angle turns the side by the value a type gives it, leaning the way the file draws it: the side runs as far
    // along the plane as its depth over the tangent of the label, with the label on the side of a right angle that it was saved on.
    [Theory]
    [InlineData(4, 2, 2.0, false, 1.0)]
    [InlineData(4, 2, 4.0, false, 1.5)]
    [InlineData(4, 2, 4.0, true, 1.5)]
    [InlineData(3, 1, 0.5, false, -0.5)]
    [InlineData(3, 1, 0.5, true, -0.5)]
    public void TheLabelOfAnAngleOfASlantedSideGivesItsSlopeInEachType(double width, double depth, double tangent, bool obtuse,
        double upperRight)
    {
        double angle = Math.Atan(tangent);

        Assert.Equal([(-width / 2, -depth / 2), (width / 2, -depth / 2), (upperRight, depth / 2), (-width / 2, depth / 2)],
            LabelledCorners(Labelled(obtuse), width, depth, obtuse ? Math.PI - angle : angle));
    }

    // A label the file never saw the side at is no slope Revit was shown to give it: the other side of a right angle than the one
    // the label was saved on, no angle at all (negative, none, a half turn or more) and the right angle itself refuse the type.
    [Theory]
    [InlineData(false, 2.0)]
    [InlineData(false, Math.PI - 0.5)]
    [InlineData(false, -0.5)]
    [InlineData(false, -2.0)]
    [InlineData(false, 0.0)]
    [InlineData(false, Math.PI)]
    [InlineData(false, 4.0)]
    [InlineData(true, 1.0)]
    [InlineData(true, 0.5)]
    [InlineData(true, -2.0)]
    [InlineData(true, 0.0)]
    [InlineData(true, Math.PI)]
    [InlineData(true, 4.0)]
    public void ALabelBeyondTheRangeItWasSavedInRefusesTheType(bool obtuse, double angle)
    {
        var values = new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Depth] = 2, [AngleParameter] = angle };

        var refusal = FamilySolver.Solve(Model(Labelled(obtuse)), values).Refusal;

        Assert.Equal(("inconsistent", "37"), (refusal?.Code, refusal?.Detail));
    }

    // The angle of a side that the file draws at 45 degrees to a plane is the angle to the plane across the other axis as well, so
    // what the file saves proves nothing of which of them the label measures: refused. Unlabelled, one slope is all it keeps.
    [Theory]
    [InlineData(5, AngleParameter, false)]
    [InlineData(3, AngleParameter, false)]
    [InlineData(5, -1L, true)]
    [InlineData(3, -1L, true)]
    public void AnAngleOfASideDrawnAt45DegreesIsReadOnlyWithoutALabel(int plane, long parameter, bool read)
    {
        var records = SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, plane, Math.PI / 4, parameter: parameter)
            .WithLine(42, line => line with { End = [0.5, 0.5, 0] }).WithLine(43, line => line with { Start = [0.5, 0.5, 0] });

        if (read) Assert.Null(FamilyModelBuilder.Build(records).Refusal);
        else AssertRefused(records, "unrecognized-reference", "AngularDim 37");
    }

    // The label sets the angle the side keeps from the plane the angle is measured to: to the plane across the other axis the side
    // runs along the depth by the tangent, not the other way round.
    [Fact]
    public void TheLabelOfAnAngleToAnotherPlaneGivesItsSlopeFromThatPlane() =>
        Assert.Equal([(-2, -1), (2, -1), (1.5, 1), (-2, 1)],
            LabelledCorners(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 3, parameter: AngleParameter), 4, 2, Math.Atan(0.25)));

    // A side straight up has no slope to run along the plane, and a label that is no angle none either; a type that gives no label
    // leaves it open.
    [Theory]
    [InlineData(Math.PI / 2, "inconsistent", "37")]
    [InlineData(double.NaN, "inconsistent", "37")]
    [InlineData(null, "underdetermined", "103")]
    public void ALabelThatGivesASlantedSideNoSlopeRefusesTheType(double? angle, string code, string detail)
    {
        var values = new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Depth] = 2 };
        if (angle is double given) values[AngleParameter] = given;

        var refusal = FamilySolver.Solve(Model(SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, parameter: AngleParameter)),
            values).Refusal;

        Assert.Equal((code, detail), (refusal?.Code, refusal?.Detail));
    }

    // The slope of the saved type is the tangent of the label it saves, not the slope the file draws: a label that gives another
    // slope, or none, does not reproduce the stored state, however well the drawing agrees with itself.
    [Theory]
    [InlineData(false, 0.0, true)]
    [InlineData(false, 1e-9, true)]
    [InlineData(false, 1e-3, false)]
    [InlineData(false, -0.3, false)]
    [InlineData(true, 0.0, true)]
    [InlineData(true, 1e-3, false)]
    public void TheSavedStateHoldsTheSlopeItsLabelGives(bool obtuse, double off, bool reproduced)
    {
        var model = Model(Labelled(obtuse));
        double drawn = obtuse ? Math.PI - DrawnAngle(5) : DrawnAngle(5);
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [model.Extrusions[0].ElementId] = FamilyExtrusionBuilder.Faces(model.Extrusions[0],
                [.. model.Variables.Select(variable => variable.Stored)], _ => 40),
        };
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = 1, [AngleParameter] = drawn + off };

        var refusal = FamilySavedState.Check(model, values, (_, _) => 40, stored);

        (string?, string?) expected = reproduced ? (null, null) : ("saved-state-mismatch", "relation of 37");
        Assert.Equal(expected, (refusal?.Code, refusal?.Detail));
    }

    // A label saved on the other side of a right angle than the drawing leans, or no angle at all, is no slope the saved type has.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void TheSavedStateRefusesALabelOnTheOtherSideOfARightAngle(bool obtuse, bool otherSide)
    {
        var model = Model(Labelled(obtuse));
        double drawn = obtuse ? Math.PI - DrawnAngle(5) : DrawnAngle(5);
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [model.Extrusions[0].ElementId] = FamilyExtrusionBuilder.Faces(model.Extrusions[0],
                [.. model.Variables.Select(variable => variable.Stored)], _ => 40),
        };
        foreach (double label in new[] { otherSide ? Math.PI - drawn : drawn + 1, double.NaN, Math.PI / 2 })
        {
            var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = 1, [AngleParameter] = label };

            var refusal = FamilySavedState.Check(model, values, (_, _) => 40, stored);

            Assert.Equal(("saved-state-mismatch", "relation of 37"), (refusal?.Code, refusal?.Detail));
        }
    }

    // A side whose slope a label gives may be the oldest element of a group nothing else holds (here the depth of the box, which no
    // plane holds any more): the group stays where the file has it, but a side that turns cannot stay. Which of its runs, or its
    // length, Revit then keeps was not established, so a type that turns the side is refused; the saved slope is computed.
    [Fact]
    public void ASideWhoseSlopeALabelGivesIsNoElementThatHoldsAGroupWhereItTurns()
    {
        var records = SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, 5, parameter: AngleParameter).Without(30).Without(32).Without(23);
        // The side was drawn before the other sides, after the planes.
        records = records with { SourceIds = new Dictionary<int, long> { [42] = 10 } };
        var model = Model(records);
        Dictionary<long, double> Type(double tangent) =>
            new() { [Width] = 3, [Height] = 2, [Depth] = 1, [AngleParameter] = Math.Atan(tangent) };

        Assert.Null(FamilySolver.Solve(model, Type(2)).Refusal);
        var turned = FamilySolver.Solve(model, Type(1)).Refusal;
        Assert.Equal(("unverified-anchor", "42"), (turned?.Code, turned?.Detail));
    }

    // A second angle of the side holds it only as the same relation: the same label to a plane across the same axis. An unlabelled
    // one, or another label, would hold the slope the file draws, which the label turns.
    [Theory]
    [InlineData(3, AngleParameter)]
    [InlineData(3, -1L)]
    [InlineData(3, 104L)]
    [InlineData(41, -1L)]
    [InlineData(41, 104L)]
    [InlineData(5, -1L)]
    [InlineData(5, 104L)]
    public void AnotherAngleOfASideWhoseLabelGivesItsSlopeIsRefusedUnlessItIsTheSameRelation(int second, long parameter)
    {
        var records = SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, parameter: AngleParameter, second: second);
        records = records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == 38 ? angle with { ParameterId = parameter } : angle)],
        };

        AssertRefused(records, "unrecognized-reference", "AngularDim 38");
    }

    // The same label to the plane or to the side along the same axis is the relation it holds. A label holds one value, so a second
    // angle saved on the other side of a right angle than the first is no relation of it.
    [Theory]
    [InlineData(5, false)]
    [InlineData(41, false)]
    [InlineData(5, true)]
    [InlineData(41, true)]
    public void AnotherAngleToAPlaneAcrossTheSameAxisHoldsTheSameLabelledSlopeOnTheSameSideOnly(int second, bool otherSide)
    {
        var records = SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, parameter: AngleParameter, second: second);
        records = records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == 38 && otherSide
                ? angle with { Value = Math.PI - angle.Value } : angle)],
        };

        if (otherSide) AssertRefused(records, "unrecognized-reference", "AngularDim 38");
        else Assert.Equal([(-2, -1), (2, -1), (1.5, 1), (-2, 1)], LabelledCorners(records, 4, 2, Math.Atan(4)));
    }

    // An unlabelled angle of the side that comes first holds the slope the file draws, which a label after it would turn: refused
    // as it is when the label comes first (AnotherAngleOfASideWhoseLabelGivesItsSlopeIsRefusedUnlessItIsTheSameRelation), also
    // where it is the same plane.
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(41)]
    public void AnUnlabelledAngleOfASideBeforeALabelledOneIsRefusedAsAfterIt(int first)
    {
        var records = SlopedTrapezoid(Depth, FamilyRules.LockedSegmentFlag, first, second: 5);
        records = records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == 38
                ? angle with { ParameterId = AngleParameter } : angle)],
        };

        AssertRefused(records, "unrecognized-reference", "AngularDim 38");
    }

    [Fact]
    public void ASlantedDimensionIsUnsupported()
    {
        var leaf = SyntheticFamily.Leaf();
        AssertRefused(leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 21 ? d with { Axis = [0.6, 0.8, 0] } : d).ToList(),
        }, "unsupported-construct", "21");
    }

    [Theory]
    [InlineData(Width)]
    [InlineData(Height)]
    public void AFormulaOnADrivingParameterTakesTheValueTheTypeStores(long parameter)
    {
        var leaf = SyntheticFamily.Leaf();
        var (corners, start, end) = Shape(leaf, 4, 3);

        var (formulaCorners, formulaStart, formulaEnd) =
            Shape(leaf with { FormulaParameterIds = new HashSet<long> { parameter } }, 4, 3);

        Assert.Equal(corners, formulaCorners);
        Assert.Equal((start, end), (formulaStart, formulaEnd));
    }

    [Fact]
    public void VisibleUnsupportedContentRefuses() =>
        AssertRefused(SyntheticFamily.Leaf() with { UnsupportedContent = ["FamilyInstance 70"] },
            "unsupported-construct", "FamilyInstance 70");

    [Theory]
    [InlineData(false, 2)]
    [InlineData(false, 14)]
    [InlineData(true, 8)]
    public void UnknownDimensionFlagsRefuse(bool alignment, long flags)
    {
        var leaf = SyntheticFamily.Leaf();
        int id = alignment ? 30 : 21;
        AssertRefused(leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == id ? d with { Flags = flags } : d).ToList(),
        }, "unrecognized-reference", id.ToString());
    }

    // The flags 4 of a length and the flags 6 of an alignment are read, and hold what the dimension holds with the flags it has.
    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 6)]
    public void TheFlags4OfALengthAndTheFlags6OfAnAlignmentAreRead(bool alignment, long flags)
    {
        var leaf = SyntheticFamily.Leaf();
        int id = alignment ? 30 : 21;

        var (corners, start, end) = Shape(leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == id ? d with { Flags = flags, SegmentFlags = [FamilyRules.LockedSegmentFlag] } : d).ToList(),
        });

        var (savedCorners, savedStart, savedEnd) = Shape(leaf);
        Assert.Equal(savedCorners, corners);
        Assert.Equal((savedStart, savedEnd), (start, end));

        // Only a locked one was seen, so an unlocked one, or an angle with such flags, stays unknown.
        AssertRefused(leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == id ? d with { Flags = flags, SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : d).ToList(),
        }, "unrecognized-reference", $"{id}");
        Assert.False(FamilyRules.IsKnownDimensionFlags(alignment, flags));
    }

    // Revit marks an unlocked alignment as not locked, and what it holds is not known: both its sides stay where the file has
    // them. The alignment 30 is of the front, which the locked depth holds and no width moves.
    [Fact]
    public void AnUnlockedAlignmentWhoseSidesNoTypeMovesIsRead()
    {
        var (corners, _, _) = Shape(Unlocked(30), width: 4);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
    }

    // The alignment 31 is of the right side, on the plane the width moves: a type that moves either side is refused.
    [Fact]
    public void ATypeThatMovesASideOfAnUnlockedAlignmentIsRefused()
    {
        var records = Unlocked(31);

        Assert.Null(Solve(records).Refusal);
        var refusal = Solve(records, width: 4).Refusal;
        Assert.Equal(("unverified-anchor", "31"), (refusal?.Code, refusal?.Detail));
    }

    // Where other relations place both sides, nothing is left for the unlocked alignment to hold: the right side and its plane are
    // each the width from the left plane, so a type moves them together.
    [Fact]
    public void AnUnlockedAlignmentWhoseSidesOtherRelationsPlaceIsRead()
    {
        var records = Unlocked(31).Add(SyntheticFamily.Linear(35, 0, 8, [(2, 0, -1), (42, 0, -1)], [0], [Width], [3]))
            .Add(new FamilyReferrer(35, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42));

        var (corners, _, _) = Shape(records, width: 4);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
    }

    // A side an equality only ties to another free plane is related but not placed: the alignment still leaves it where it is.
    [Fact]
    public void AnUnlockedAlignmentWhoseSideIsRelatedButNotPlacedStillHoldsIt()
    {
        var leaf = Unlocked(31);
        var records = (leaf with { Planes = [.. leaf.Planes, new(100, "RefPlane", 12, [-1.5, 0, 0], [1, 0, 0])] })
            .Add(SyntheticFamily.Linear(35, 0, 136, [(100, 0, -1), (1, 0, -1), (42, 0, -1)], [2, 2], [-1, -1], [1.5, 1.5]))
            .Add(new FamilyReferrer(35, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 42));

        Assert.Contains(Model(records).Stays, stay => stay.ElementId == 31);
    }

    private const int RegionSketch = 90, RegionLine = 91, RegionDimension = 95;

    /// <summary>The leaf with a filled region (the sketch 90 of a FilledRegion, a line of it) and a locked alignment of that line to
    /// <paramref name="other"/> along the first axis; <paramref name="labelled"/> adds a length that names the line too.</summary>
    private static FamilyRecords WithRegionAlignedTo(int other, bool labelled = false)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Planes = other < 100 ? leaf.Planes : [.. leaf.Planes, new(other, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0])],
            Lines = [.. leaf.Lines, new(RegionLine, RegionSketch, true, [1.5, -3, 0], [1.5, -2, 0])],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(RegionDimension, 0, (other, 0, -1), (RegionLine, 0, -1))],
            Referrers =
            [
                .. leaf.Referrers,
                new(RegionDimension, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", other),
                new(RegionDimension, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", RegionLine),
                new(RegionSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", RegionLine),
                new(99, "FilledRegion", "SketchedRegion.m_sketchId", RegionSketch),
            ],
        };
        return labelled
            ? records.Add(SyntheticFamily.Linear(96, 0, 12, [(1, 0, -1), (RegionLine, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [1.5]))
                .Add(new FamilyReferrer(96, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", RegionLine))
            : records;
    }

    // A filled region is a drawing of one view that no solid depends on: a locked alignment of its line to an older plane drags the
    // region after the plane and holds nothing of the shape.
    [Fact]
    public void ALockedAlignmentThatOnlyDragsAFilledRegionAfterAnOlderPlaneHoldsNothing()
    {
        var model = Model(WithRegionAlignedTo(3));

        Assert.DoesNotContain(model.Equations, equation => equation.SourceElementId == RegionDimension);
    }

    // Where the plane is younger than the region line, the alignment moves the plane (the older stays), which is not read; and a
    // length that names the line as well holds the region by itself: the alignment is read as any other then, and is not dropped.
    [Theory]
    [InlineData(120, false)]
    [InlineData(3, true)]
    public void AnAlignmentToAFilledRegionThatIsNotJustDraggedIsNotDropped(int other, bool labelled)
    {
        var (model, refusal) = FamilyModelBuilder.Build(WithRegionAlignedTo(other, labelled));

        Assert.True(refusal != null || model!.Equations.Any(equation => equation.SourceElementId == RegionDimension),
            "the alignment of the region line is neither read nor refused");
    }

    // A right side that nothing keeps along its axis, whose place a locked length gives and an unlocked length to the right plane
    // asks to follow that plane: Revit may turn the side to meet it, which the model does not follow, so the width that moves the
    // plane is refused. With the side kept by a lock to the plane the unlocked length is implied and moves nothing.
    [Fact]
    public void AnUnlockedLengthToAnEndOfALineNothingKeepsAlongItsAxisHasToHold()
    {
        var records = SyntheticFamily.Leaf().Without(31)
            .Add(SyntheticFamily.Linear(36, 0, 8, [(1, 0, -1), (42, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1], [1.5]))
            .Add(SyntheticFamily.Linear(37, 0, 8, [(3, 0, -1), (42, 0, 1)], [FamilyRules.UnlockedSegmentFlag], [-1], [0]));

        Assert.Null(Solve(records).Refusal);
        Assert.Equal("inconsistent", Solve(records, width: 4).Refusal?.Code);
    }

    // Pairs of planes, each locked to one shared plane and aligned, unlocked, to each other. Where a locked length places the
    // shared plane, it places every side; they are found together, not by solving the relations once for each alignment.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnlockedAlignmentsThatHangFromOnePlaneAreTestedTogether(bool placed)
    {
        const int pairs = 120, shared = 900, first = 400000;
        var leaf = SyntheticFamily.Leaf();
        var planes = leaf.Planes.ToList();
        var dimensions = leaf.Dimensions.ToList();
        void Plane(int id, double x) => planes.Add(new(id, "RefPlane", 12, [x, 0, 0], [1, 0, 0]));
        void Lock(int id, int from, int to, double length) => dimensions.Add(SyntheticFamily.Linear(id, 0, 12,
            [(from, 0, -1), (to, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [length]));
        Plane(shared, 4);
        if (placed) Lock(901, 1, shared, 4);
        for (int i = 0; i < pairs; i++)
        {
            int a = 1000 + 2 * i, b = a + 1;
            double x = 5 + 0.01 * i;
            Plane(a, x);
            Plane(b, x);
            Lock(2000 + i, shared, a, x - 4);
            Lock(3000 + i, shared, b, x - 4);
            dimensions.Add(SyntheticFamily.Alignment(first + i, 0, (a, 0, -1), (b, 0, -1))
                with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] });
        }
        var records = leaf with { Planes = planes, Dimensions = dimensions };
        Model(records);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var model = Model(records);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(placed ? 0 : pairs, model.Stays.Count(stay => stay.ElementId >= first));
        Assert.True(allocated < 20_000_000, $"allocated {allocated}");
    }

    [Fact]
    public void A_single_unlocked_alignment_does_not_solve_unrelated_pairs_locked_to_the_same_fixed_plane()
    {
        const int pairs = 2000, first = 400000;
        var leaf = SyntheticFamily.Leaf();
        var planes = leaf.Planes.ToList();
        var dimensions = leaf.Dimensions.ToList();
        for (int i = 0; i < 2 * pairs; i++)
        {
            int id = 1000 + i;
            double x = 5 + (i / 2) * 0.01;
            planes.Add(new(id, "RefPlane", 12, [x, 0, 0], [1, 0, 0]));
            dimensions.Add(SyntheticFamily.Linear(10000 + i, 0, 12,
                [(1, 0, -1), (id, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [x]));
        }
        var control = leaf with { Planes = planes, Dimensions = dimensions };
        var alignment = SyntheticFamily.Alignment(first, 0, (1000, 0, -1), (1001, 0, -1))
            with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] };
        var aligned = control.Add(alignment);
        Model(control);
        Model(aligned);

        long Measure(FamilyRecords records)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var model = Model(records);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.DoesNotContain(model.Stays, stay => stay.ElementId == first);
            return allocated;
        }

        long extra = Measure(aligned) - Measure(control);
        Assert.True(extra < 2_000_000, $"the one unlocked alignment allocated {extra} extra bytes");
    }

    private static FamilyRecords Unlocked(int alignment)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == alignment ? d with { SegmentFlags = [0] } : d).ToList(),
        };
    }

    // An equality whose segments are all locked at one length holds each at it, whether the padlock locks the chain or each of its
    // segments: either way no type moves a segment, and a label that asks it to is a contradiction. With the right half locked
    // elsewhere the equality alone tells the left one: held strongly, it contradicts the width; held as a weak length it would
    // yield. Without it the equality relation alone would let both halves grow together, which the locked lengths do not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEqualityLockedAtOneLengthHoldsItsSegments(bool rightLocked)
    {
        var locked = SyntheticFamily.LockedEquality(rightLocked);

        var (corners, _, _) = Shape(locked, 3, 2);

        Assert.Equal([(-1.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-1.5, 0.5)], corners);
        Assert.Equal("inconsistent", FamilySolver.Solve(Model(locked), Values(4, 2)).Refusal?.Code);
    }

    // Only segments that are all locked, at one length, say what the padlock holds.
    [Theory]
    [InlineData(2, 3, 1.5, 1.5)]
    [InlineData(3, 3, 1.5, 1.0)]
    public void AnEqualityLockedInPartOrAtDifferentLengthsRefuses(long first, long second, double firstValue, double secondValue)
    {
        var leaf = SyntheticFamily.Leaf();
        AssertRefused(leaf with
        {
            Dimensions = [.. leaf.Dimensions.Select(d => d.Id == 20
                ? d with { SegmentFlags = [first, second], SegmentValues = [firstValue, secondValue] } : d)],
        }, "unrecognized-reference", "20");
    }

    // One segment has nothing to be equal to, and nothing shows what the padlock of one locks.
    [Fact]
    public void AnEqualityOfOneLockedSegmentRefuses()
    {
        var leaf = SyntheticFamily.Leaf();
        AssertRefused(leaf with
        {
            Dimensions = [.. leaf.Dimensions.Select(d => d.Id == 21
                ? d with { Flags = 140, SegmentFlags = [3], ParameterIds = [-1] } : d)],
        }, "unrecognized-reference", "21");
    }

    [Fact]
    public void AnUnknownReferrerRefuses() =>
        AssertRefused(SyntheticFamily.Leaf().Add(new FamilyReferrer(60, "AngularDimString",
            "GeomSegInPlaneRef.GeomRef.m_elemId", 2)), "unrecognized-reference", "AngularDimString");

    [Fact]
    public void ReferrersOfNoEffectAreAccepted() =>
        Model(SyntheticFamily.Leaf()
            .Add(new FamilyReferrer(60, "DBViewPlan", "PlanViewRange2.PlanViewRange2.m_levelIds", 7))
            .Add(new FamilyReferrer(61, "ConnectorElem", "GeomOnPlaneRef.GeomRef.m_elemId", SyntheticFamily.Extrusion))
            .Add(new FamilyReferrer(62, "FamilyInstance", "Element.m_assocLevelId", 7))
            .Add(new FamilyReferrer(63, "RadialDim", "ArcRef.GeomRef.m_elemId", 999))
            .Add(new FamilyReferrer(64, "FilledRegion", "SketchedRegion.m_sketchId", 40)));

    // A line that follows a form edge is placed by that edge, which nothing here models.
    [Fact]
    public void AProfileLineThatFollowsAnEdgeRefuses() =>
        AssertRefused(SyntheticFamily.Leaf().Add(new FamilyReferrer(41, "CurveElem",
            "EdgeRefCurveData.GeomRef.m_elemId", SyntheticFamily.Extrusion)), "unrecognized-reference", "CurveElem");

    // A line that the end of another lies on records that join on its side; the other records it as the join of its end.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASideJoinNeedsTheJoinOfTheOtherEnd(bool recorded)
    {
        var leaf = SyntheticFamily.Leaf();
        var sided = (leaf with
        {
            Joints = [.. leaf.Joints, .. recorded ? [new FamilySketchJoint(42, 0, 41, -1)] : Array.Empty<FamilySketchJoint>()],
        }).Add(new FamilyReferrer(41, "CurveElem", "CDJoinInfo.EndInfo.m_elemId", 42));

        if (recorded) Model(sided);
        else AssertRefused(sided, "unrecognized-reference", "CurveElem 41");
    }

    // Two lines of one side that meet at an end and keep their axis are collinear already: the alignment of their sides moves
    // nothing. Joined lines of two axes, or lines of one axis that do not meet, are another matter.
    [Theory]
    [InlineData(42)] // joined to 41 at its end, along the other axis
    [InlineData(43)] // along the same axis as 41, joined to nothing of it
    public void ASideAlignmentOfLinesThatAreNotCollinearHalvesOfOneSideRefuses(int other) =>
        AssertRefused(SyntheticFamily.Leaf().Add(new FamilyReferrer(41, "CurveElem",
            "CurveElemDriver.std::pair< ElementId, SideAlignment >.first", other)), "unrecognized-reference", "CurveElem 41");

    // A reference plane drawn in the sketch of a form is a member of that sketch. One that stands across the plane of the sketch
    // stays where it is when that plane moves along its normal, so its membership moves nothing: the dimensions to it place it as
    // any other. One that lies along the plane of the sketch would follow it, which is not read; nor is one in the sketch of the
    // profile of a sweep, whose frame also slides along the path.
    [Theory]
    [InlineData("leaf", 40, 1, 0, 0, true)]
    [InlineData("leaf", 40, 0, -1, 0, true)]
    [InlineData("leaf", 40, 0, 0, 1, false)]
    [InlineData("leaf", 40, 0, 0, -1, false)]
    [InlineData("blend", SyntheticFamily.TopSketch, 1, 0, 0, true)]
    [InlineData("blend", SyntheticFamily.TopSketch, 0, 0, 1, false)]
    [InlineData("revolution", 40, 1, 0, 0, true)]
    [InlineData("revolution", 40, 0, 1, 0, false)]
    [InlineData("sweep", 60, 1, 0, 0, true)]
    [InlineData("sweep", 60, 0, 1, 0, false)]
    [InlineData("sweep", 70, 1, 0, 0, false)]
    public void AReferencePlaneInTheSketchOfAFormMovesNothingWhereItStandsAcrossTheSketchPlane(string form, int sketch, double x,
        double y, double z, bool read)
    {
        var records = form switch
        {
            "blend" => SyntheticFamily.Blend(),
            "revolution" => SyntheticRevolution.Cylinder(),
            "sweep" => SyntheticSweep.Pi(),
            _ => SyntheticFamily.Leaf(),
        };
        var drawn = (records with { Planes = [.. records.Planes, new(19, "RefPlane", 14, [0.5, 0.2, 1], [x, y, z])] })
            .Add(new FamilyReferrer(19, "RefPlane", "SketchMembership.GroupMembership.m_groupId", sketch));

        if (read) Model(drawn);
        else AssertRefused(drawn, "unrecognized-reference", "RefPlane 19");
    }

    // The profile of a sweep slides along its path and across it, both in the plane of the path: a plane drawn in its sketch as the
    // normal of that plane moves only with it, so it moves nothing where that is a pinned plane or a level.
    [Theory]
    [InlineData(true, 0, 1, 0, true)]
    [InlineData(true, 0, -1, 0, true)]
    [InlineData(true, 1, 0, 0, false)]
    [InlineData(true, 0, 0, 1, false)]
    [InlineData(false, 0, 1, 0, false)]
    public void AReferencePlaneInTheProfileOfASweepMovesNothingAlongAPathPlaneThatStays(bool pinned, double x, double y, double z, bool read)
    {
        var sweep = SyntheticSweep.Pi();
        var drawn = (sweep with
        {
            Planes = [.. sweep.Planes.Select(plane => plane.ElementId == 4 ? plane with { Pinned = pinned } : plane),
                new(19, "RefPlane", 14, [0.5, 0.2, 1], [x, y, z])],
        }).Add(new FamilyReferrer(19, "RefPlane", "SketchMembership.GroupMembership.m_groupId", 70));

        if (read) Model(drawn);
        else AssertRefused(drawn, "unrecognized-reference", "RefPlane 19");
    }

    [Fact]
    public void AnotherReferenceOfAReferencePlaneThatStandsAcrossTheSketchPlaneRefuses()
    {
        var leaf = SyntheticFamily.Leaf();
        AssertRefused((leaf with { Planes = [.. leaf.Planes, new(19, "RefPlane", 14, [0.5, 0.2, 1], [1, 0, 0])] })
            .Add(new FamilyReferrer(19, "RefPlane", "RefPlane.m_hostId", 40)), "unrecognized-reference", "RefPlane 19");
    }

    [Fact]
    public void AnUnknownAssociationRefuses() =>
        AssertRefused(SyntheticFamily.Leaf() with { Associations = [new(SyntheticFamily.Extrusion, -1234, Width)] },
            "unrecognized-reference", "-1234");

    // A line of a sketch is never part of the shape, so a parameter that shows or hides it changes nothing of the forms.
    [Fact]
    public void AParameterThatShowsALineOfASketchChangesNothing()
    {
        var records = SyntheticFamily.Leaf() with
        {
            Associations = [new(41, (long)BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 201)],
        };

        var (corners, start, end) = Shape(records, 5, 4);

        Assert.Equal(Shape(SyntheticFamily.Leaf(), 5, 4).Corners, corners);
        Assert.Equal((0, 4), (start, end));
    }

    [Fact]
    public void AnyOtherAssociationOfALineRefuses() =>
        AssertRefused(SyntheticFamily.Leaf() with { Associations = [new(41, -1234, Width)] },
            "unrecognized-reference", "association -1234 of element 41");

    [Fact]
    public void AnUnknownSketchConstraintRefuses() =>
        AssertRefused(SyntheticFamily.Leaf() with { Constraints = [new(40, "VarSketchEqualRadiusConstrObj")] },
            "unrecognized-reference", "VarSketchEqualRadiusConstrObj");

    // A helper sketch no extrusion uses holds the end of one line on another; the join says where.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APointOnLineConstraintNeedsItsJoin(bool joined)
    {
        var leaf = SyntheticFamily.Leaf();
        var helper = leaf with
        {
            Lines = [.. leaf.Lines, new(61, 60, true, [-1.5, 0, 0], [1.5, 0, 0]),
                new(62, 60, true, [1.5, -1, 0], [1.5, 1, 0])],
            Joints = [.. leaf.Joints, .. joined ? [new FamilySketchJoint(61, 1, 62, -1)] : Array.Empty<FamilySketchJoint>()],
            Constraints = [.. leaf.Constraints, new(60, "VarSketchPtOnLSegConstrObj")],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(35, 0, (3, 0, -1), (62, 0, -1))],
        };

        if (joined) Assert.Null(Solve(helper, 4).Refusal);
        else AssertRefused(helper, "unrecognized-reference", "VarSketchPtOnLSegConstrObj");
    }

    // The same in the path sketch of a sweep, where a line that starts on the path is a form's: the join merges what the
    // constraint holds only of lines that keep an axis, so a slanted one, or no join, leaves it unread.
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "line")] // the line that starts on the path is slanted
    [InlineData(true, "path")] // the line it starts on is slanted
    [InlineData(true, "second")] // one of two such joins is of a slanted line
    public void APointOnLineConstraintInTheSketchOfAFormNeedsItsJoinAndLinesAlongAxes(bool joined, string slanted) =>
        AssertRefused(OnThePath(joined, slanted), "unrecognized-reference", "VarSketchPtOnLSegConstrObj");

    // Where it is read the line starts where the path is: a label that puts its start at a height other than the path's
    // contradicts it. Only the join says so, as the constraint itself holds nothing.
    [Theory]
    [InlineData(2, null)]
    [InlineData(1, "inconsistent")]
    public void ALineThatStartsOnThePathFollowsItAcrossThePath(double drop, string? refusal)
    {
        var drawn = OnThePath(true, "");
        drawn = drawn with { Dimensions = [.. drawn.Dimensions, SyntheticFamily.Linear(36, 2, 8, [(7, 0, -1), (65, 0, 0)], [0], [Drop], [2])] };

        var solution = FamilySolver.Solve(Model(drawn), new Dictionary<long, double>
        {
            [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Drop] = drop,
        });

        Assert.Equal(refusal, solution.Refusal?.Code);
    }

    private const long Drop = 107;

    // The sweep of a path whose top line has a line that starts on it, the line (65) held across the centre plane, and what
    // the arguments say of its join and of lines that run along no axis.
    private static FamilyRecords OnThePath(bool joined, string slanted)
    {
        var pi = SyntheticSweep.Pi();
        bool second = slanted == "second";
        return pi with
        {
            Lines =
            [
                .. pi.Lines, new(65, 60, true, [0, 0, 2], slanted == "line" ? [0.3, 0, 1] : [0, 0, 1]),
                .. slanted == "path" ? [new FamilySketchLine(66, 60, true, [-0.5, 0, 1.5], [0.5, 0, 2.5])] : Array.Empty<FamilySketchLine>(),
                .. second ? [new FamilySketchLine(67, 60, true, [0.5, 0, 2], [0.8, 0, 1])] : Array.Empty<FamilySketchLine>(),
            ],
            Joints =
            [
                .. pi.Joints, .. joined ? [new FamilySketchJoint(65, 0, slanted == "path" ? 66 : 62, -1)] : Array.Empty<FamilySketchJoint>(),
                .. second ? [new FamilySketchJoint(67, 0, 62, -1)] : Array.Empty<FamilySketchJoint>(),
            ],
            Constraints = [.. pi.Constraints, .. Enumerable.Repeat(new FamilySketchConstraint(60, "VarSketchPtOnLSegConstrObj"), second ? 2 : 1)],
            Dimensions = [.. pi.Dimensions, SyntheticFamily.Alignment(35, 0, (1, 0, -1), (65, 0, 0))],
        };
    }

    // Beside no form such a line is not read at all, so it may run any way.
    [Fact]
    public void ASlantedLineThatStartsOnALineOfAHelperSketchIsNotRead()
    {
        var leaf = SyntheticFamily.Leaf();
        var helper = leaf with
        {
            Lines = [.. leaf.Lines, new(61, 60, true, [-1.5, 0, 0], [1.5, 0, 0]), new(62, 60, true, [0.5, 0, 0], [1, -1, 0])],
            Joints = [.. leaf.Joints, new FamilySketchJoint(62, 0, 61, -1)],
            Constraints = [.. leaf.Constraints, new(60, "VarSketchPtOnLSegConstrObj")],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(35, 0, (3, 0, -1), (62, 0, 0))],
        };

        Assert.Null(Solve(helper, 4).Refusal);
    }

    // The X group is held by the centre plane, the oldest in it; without that setting that plane still holds it as the oldest.
    private static FamilyRecords Unanchored()
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with { Planes = leaf.Planes.Select(p => p.ElementId == 1 ? p with { ReferenceName = 12 } : p).ToList() };
    }

    // A type that leaves the stored places of the group as its relations want them: whichever element holds it, it stays.
    [Fact]
    public void AGroupWithoutAVerifiedAnchorStaysWhereATypeLeavesIt()
    {
        var (corners, start, end) = Shape(Unanchored(), 3, 5);
        var (anchoredCorners, anchoredStart, anchoredEnd) = Shape(SyntheticFamily.Leaf(), 3, 5);

        Assert.Equal(anchoredCorners, corners);
        Assert.Equal((anchoredStart, anchoredEnd), (start, end));
    }

    // A type that moves the group: the oldest element of the group holds it where it is stored. Revit did so in the files it was
    // compared with, for an ordinary reference plane whatever its "Is Reference" setting says, so the centre goes on holding
    // the left and right sides equally far from it.
    [Fact]
    public void TheOldestPlaneOfAGroupHoldsItWhateverItsSetting()
    {
        var (corners, start, end) = Shape(Unanchored(), 4);
        var (anchoredCorners, anchoredStart, anchoredEnd) = Shape(SyntheticFamily.Leaf(), 4);

        Assert.Equal(anchoredCorners, corners);
        Assert.Equal((anchoredStart, anchoredEnd), (start, end));
    }

    [Fact]
    public void WideElementIdsKeepTheCentrePlaneAsTheOldest()
    {
        var leaf = Unanchored();
        // Allocate descending keys for the sketch lines, then the three planes in source order.
        var wide = RemapToWideElementIds(leaf, 41, 42, 43, 44, 1, 2, 3);

        Assert.Equal(Shape(leaf, 4).Corners, Shape(wide, 4).Corners);
    }

    [Theory]
    [InlineData(39)]
    [InlineData(Connector)]
    public void WideElementIdsKeepSketchLineConnectorCreationOrder(int connectorId)
    {
        const int measuredLine = 42;
        var leaf = OnLine(SyntheticFamily.Alignment(37, 0, (measuredLine, 0, -1), (connectorId, 1, -1)));
        leaf = leaf with
        {
            Connectors = new Dictionary<int, FamilyConnectorRecord> { [connectorId] = leaf.Connectors![Connector] },
        };
        var wide = RemapToWideElementIds(leaf, Math.Min(connectorId, measuredLine), Math.Max(connectorId, measuredLine));
        if (connectorId < measuredLine)
        {
            Assert.Equal("unrecognized-reference", FamilyModelBuilder.Build(leaf).Refusal?.Code);
            Assert.Equal("unrecognized-reference", FamilyModelBuilder.Build(wide).Refusal?.Code);
        }
        else
        {
            var (corners, start, end) = Shape(wide, 4, 3);
            Assert.Equal(Shape(leaf, 4, 3).Corners, corners);
            Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
            Assert.Equal(0, start, 1e-12);
            Assert.Equal(3, end, 1e-12);
        }
    }

    private static FamilyRecords RemapToWideElementIds(FamilyRecords leaf, params int[] elementIds)
    {
        var ids = new Parsing.ElementIdMap([]);
        var keys = elementIds.ToDictionary(id => id, id => ids.Key((long)int.MaxValue + id));
        int Key(int id) => keys.GetValueOrDefault(id, id);
        var form = Assert.Single(leaf.Extrusions);
        return leaf with
        {
            SourceIds = keys.Values.ToDictionary(key => key, ids.SourceId),
            Planes = [.. leaf.Planes.Select(p => p with { ElementId = Key(p.ElementId) })],
            Dimensions = [.. leaf.Dimensions.Select(d => d with
            {
                References = [.. d.References.Select(r => r with { ElementId = Key(r.ElementId) })],
            })],
            Lines = [.. leaf.Lines.Select(l => l with { Id = Key(l.Id) })],
            Joints = [.. leaf.Joints.Select(j => j with { LineId = Key(j.LineId), OtherLineId = Key(j.OtherLineId) })],
            Extrusions = [form with { ProfileCurves = form.ProfileCurves.ToDictionary(p => p.Key,
                p => p.Value with { LineId = Key(p.Value.LineId) }) }],
            Referrers = [.. leaf.Referrers.Select(r => r with { RecordId = Key(r.RecordId), TargetId = Key(r.TargetId) })],
            Connectors = leaf.Connectors?.ToDictionary(pair => Key(pair.Key), pair => pair.Value with { Host = Key(pair.Value.Host) }),
        };
    }

    // The oldest element is a line of a sketch that holds no form (a model line), aligned with the right side: it holds the
    // group in Revit as well, so a wider type moves the centre and the left side and leaves the line and the right side.
    [Fact]
    public void AModelLineThatIsTheOldestHoldsItsGroup()
    {
        var (corners, _, _) = Shape(SyntheticFamily.HeldByModelLine(), 4);

        Assert.Equal([(-2.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-2.5, 0.5)], corners);
    }

    // A line of the profile of a form that is older than everything else holds nothing established: a type that moves the
    // group is refused.
    [Fact]
    public void ALineOfAProfileThatIsTheOldestDoesNotHoldItsGroup()
    {
        const int line = -5;
        var records = Unanchored();
        records = records with
        {
            Lines = [.. records.Lines, new(line, 40, true, [0, 0, 0], [1.5, 0, 0])],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(35, 0, (3, 0, -1), (line, 0, 1))],
        };

        Assert.Null(Solve(records).Refusal);
        var refusal = Solve(records, 4).Refusal;

        Assert.Equal(("unverified-anchor", $"{line}"), (refusal?.Code, refusal?.Detail));
    }

    // The line of the model line family is one of the sketch of a sweep no type draws (80, which is not read): Revit was not
    // seen to hold a group by such a line, so a type that moves the group is refused. The sketch names the sweep as its user,
    // or names the path 61 of the sweep, which names the sweep.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALineOfTheSketchOfAFormNoTypeDrawsDoesNotHoldItsGroup(bool throughPath)
    {
        var records = SyntheticFamily.HeldByModelLine();
        records = records with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Referrers =
            [
                .. records.Referrers,
                .. throughPath
                    ? [new(60, "VarSketch", "SketchBase.m_userId", 61), new FamilyReferrer(61, "Path3d", "SketchBase.m_userId", 80)]
                    : new[] { new FamilyReferrer(60, "VarSketch", "SketchBase.m_userId", 80) },
            ],
        };

        Assert.Null(Solve(records).Refusal);
        var refusal = Solve(records, 4).Refusal;

        Assert.Equal(("unverified-anchor", "-5"), (refusal?.Code, refusal?.Detail));
    }

    // The path 61 names its sweep, or the sweep or swept blend names its path: either makes it the path of the form.
    private static FamilyReferrer PathOfForm(string field) => field == "SketchBase.m_userId"
        ? new(61, "Path3d", field, 80)
        : new(80, field[..field.IndexOf('.')], field, 61);

    // The path of the sweep was picked from the line: its member 62 names the line, and no sketch names the sweep.
    [Theory]
    [InlineData("SketchBase.m_userId")]
    [InlineData("SweepElem.m_path3dId")]
    [InlineData("SweptBlendElem.m_path3dId")]
    public void ALinePickedForThePathOfASweepNoTypeDrawsDoesNotHoldItsGroup(string link)
    {
        var records = SyntheticFamily.HeldByModelLine();
        records = records with
        {
            UndrawnForms = new HashSet<int> { 80 },
            PathPicks = new Dictionary<int, IReadOnlySet<int>> { [61] = new HashSet<int> { -5 } },
            Referrers =
            [
                .. records.Referrers,
                PathOfForm(link),
                new(62, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 61),
                new(62, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", -5),
            ],
        };

        Assert.Null(Solve(records).Refusal);
        var refusal = Solve(records, 4).Refusal;

        Assert.Equal(("unverified-anchor", "-5"), (refusal?.Code, refusal?.Detail));
    }

    // The line of the model line family is one of a sketch that no sketch names a form for, but the form no type draws names the
    // sketch itself: its lines hold no group, so a type that moves the group is refused.
    [Theory]
    [InlineData("SweepElem", "ProfileData.m_profileSketchId")]
    [InlineData("SweepElem", "SweepElem.m_pathSketchId")]
    [InlineData("RevolutionElem", "RevolutionElem.m_sketchId")]
    [InlineData("ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId")]
    [InlineData("BlendElem", "BlendElem.m_sketchIds")]
    public void ALineOfASketchNamedOnlyByAFormNoTypeDrawsDoesNotHoldItsGroup(string form, string field)
    {
        var records = SyntheticFamily.HeldByModelLine();
        records = records with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Referrers = [.. records.Referrers, new(80, form, field, 60)],
        };

        Assert.Null(Solve(records).Refusal);
        var refusal = Solve(records, 4).Refusal;

        Assert.Equal(("unverified-anchor", "-5"), (refusal?.Code, refusal?.Detail));
    }

    // The path of the sweep was picked from another line of the sketch: the model line is still a line of a sketch of its own
    // and holds its group.
    [Theory]
    [InlineData("SketchBase.m_userId")]
    [InlineData("SweepElem.m_path3dId")]
    [InlineData("SweptBlendElem.m_path3dId")]
    public void ASiblingOfALinePickedForThePathOfASweepNoTypeDrawsHoldsItsGroup(string link)
    {
        var records = SyntheticFamily.HeldByModelLine();
        records = records with
        {
            UndrawnForms = new HashSet<int> { 80 },
            PathPicks = new Dictionary<int, IReadOnlySet<int>> { [61] = new HashSet<int> { -6 } },
            Lines = [.. records.Lines, new(-6, 60, true, [0, 1, 0], [1.5, 1, 0])],
            Referrers =
            [
                .. records.Referrers,
                PathOfForm(link),
                new(62, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 61),
                new(62, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", -6),
            ],
        };

        Assert.Null(Solve(records).Refusal);
        var (corners, _, _) = Shape(records, 4);

        Assert.Equal([(-2.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-2.5, 0.5)], corners);
    }

    // Two ids that no element has are both read as int.MinValue (FamilyCapEdgeReaderTests): the sketch the sweep names by one
    // is not the user an unrelated path names by the other, so the line picked for that path still holds its group.
    [Fact]
    public void UnresolvedReferencesDoNotJoinAPathToASweepNoTypeDraws()
    {
        var records = SyntheticFamily.HeldByModelLine();
        records = records with
        {
            UndrawnForms = new HashSet<int> { 80 },
            PathPicks = new Dictionary<int, IReadOnlySet<int>> { [61] = new HashSet<int> { -5 } },
            Referrers =
            [
                .. records.Referrers,
                new(80, "SweepElem", "ProfileData.m_profileSketchId", int.MinValue),
                new(61, "Path3d", "SketchBase.m_userId", int.MinValue),
                new(62, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 61),
                new(62, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", -5),
            ],
        };

        Assert.Null(Solve(records).Refusal);
        var (corners, _, _) = Shape(records, 4);

        Assert.Equal([(-2.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-2.5, 0.5)], corners);
    }

    // Picking the line that holds the group still takes it out of the lines of its own sketch.
    [Fact]
    public void APickedLineWithAnUnpickedSiblingInItsSketchDoesNotHoldItsGroup()
    {
        var records = SyntheticFamily.HeldByModelLine();
        records = records with
        {
            UndrawnForms = new HashSet<int> { 80 },
            PathPicks = new Dictionary<int, IReadOnlySet<int>> { [61] = new HashSet<int> { -5 } },
            Lines = [.. records.Lines, new(-6, 60, true, [0, 1, 0], [1.5, 1, 0])],
            Referrers =
            [
                .. records.Referrers,
                new(61, "Path3d", "SketchBase.m_userId", 80),
                new(62, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", 61),
                new(62, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", -5),
            ],
        };

        Assert.Null(Solve(records).Refusal);
        var refusal = Solve(records, 4).Refusal;

        Assert.Equal(("unverified-anchor", "-5"), (refusal?.Code, refusal?.Detail));
    }

    [Fact]
    public void APinnedPlaneAnchorsAGroupWithOlderElements()
    {
        var leaf = SyntheticFamily.Leaf();
        var pinned = leaf with
        {
            Planes = leaf.Planes.Select(p => p.ElementId switch
            {
                1 => p with { ReferenceName = 12 },
                3 => p with { Pinned = true },
                _ => p,
            }).ToList(),
        };

        var (corners, _, _) = Shape(pinned, 4);

        // The right side stays; the centre and the left side move.
        Assert.Equal([(-2.5, -0.5), (1.5, -0.5), (1.5, 0.5), (-2.5, 0.5)], corners);
    }

    [Fact]
    public void AnUnlockedSegmentHoldsUnlessDriven()
    {
        var leaf = SyntheticFamily.Leaf().Without(22);
        var unlocked = SyntheticFamily.Linear(35, 1, 28, [(4, 0, -1), (5, 0, -1)], [0], [-1], [0.5]);

        var (corners, _, _) = Shape(leaf.Add(unlocked));
        Assert.Equal((-1.5, -0.5), corners[0]);

        Assert.Contains(Model(leaf.Add(unlocked)).Equations, equation => equation.SourceElementId == 35);
        var driven = leaf.Add(unlocked with { DrivenSegments = new HashSet<int> { 0 } });
        Assert.DoesNotContain(Model(driven).Equations, equation => equation.SourceElementId == 35);
    }

    // A joint is what makes two curves share a corner: equal coordinates alone do not.
    [Fact]
    public void AMissingJointLeavesTheShapeUnderdetermined()
    {
        var leaf = SyntheticFamily.Leaf();
        var solution = Solve(leaf with { Joints = leaf.Joints.Where(j => j.LineId != 41).ToList() }, 4);

        Assert.Equal("underdetermined", solution.Refusal!.Code);
    }

    // At the saved values, joined ends that are apart show that the records are not read right.
    [Fact]
    public void AJointBetweenEndsThatAreApartIsInconsistent() =>
        AssertRefused(SyntheticFamily.Leaf().WithLine(42, line => line with { Start = [1.5, -0.6, 0] }),
            "inconsistent", "41");

    [Fact]
    public void AReferenceToAnUnknownElementRefuses() =>
        AssertRefused(SyntheticFamily.Leaf().Add(SyntheticFamily.Alignment(35, 0, (3, 0, -1), (999, 0, -1))),
            "unrecognized-reference", "999");

    [Fact]
    public void AHostFaceTakesItsPlaceFromAnAlignment()
    {
        var leaf = SyntheticFamily.Leaf();
        // The level goes; the host, older than the top plane, holds the Z group instead.
        var hosted = leaf with
        {
            Planes = [.. leaf.Planes.Where(p => p.ElementId != 7), new(7, "SWall", 0, [], [])],
            Dimensions = [.. leaf.Dimensions, SyntheticFamily.Alignment(35, 2, (7, 3, -1), (SyntheticFamily.Extrusion, 1, -1))],
        };
        var bottom = hosted.WithExtrusion(e => e with { PlaneHost = null });
        var records = bottom with
        {
            Dimensions = bottom.Dimensions.Select(d => d.Id == 24
                ? d with { References = [new(7, 3, -1), new(8, 0, -1)] } : d).ToList(),
        };

        var (_, start, end) = Shape(records, 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    // Revit 2022 writes the flags of an equality on some locked labelled lengths of one segment, and drives them as any
    // other: there is nothing to keep equal in one segment.
    [Theory]
    [InlineData(136)]
    [InlineData(137)]
    public void ALockedLabelledLengthWithTheEqualityBitHoldsItsLength(long flags)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with { Dimensions = leaf.Dimensions.Select(d => d.Id == 24 ? d with { Flags = flags, SegmentFlags = [1] } : d).ToList() };

        var (_, start, end) = Shape(records, 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    [Theory]
    [InlineData(0, Height)]
    [InlineData(1, -1)]
    [InlineData(0, -1)]
    public void AnyOtherLengthWithTheFlags137Refuses(long segment, long parameter)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24
                ? d with { Flags = 137, SegmentFlags = [segment], ParameterIds = [parameter] } : d).ToList(),
        };

        AssertRefused(records, "unrecognized-reference", "flags 137 of dimension 24");
    }

    // Revit 2022 writes the flags 13 on some unlocked lengths without a label, which it shows as it does those of flags 12: such a
    // length yields to a label.
    [Fact]
    public void AnUnlockedUnlabelledLengthWithTheFlags13YieldsToALabel()
    {
        var records = SyntheticFamily.Leaf().Add(SyntheticFamily.Linear(36, 2, 13, [(7, 0, -1), (8, 0, -1)], [0], [-1], [2]));

        var (_, start, end) = Shape(records, 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    [Theory]
    [InlineData(0, Height)]
    [InlineData(1, Height)]
    [InlineData(1, -1)]
    public void ALabelledOrLockedLengthWithTheFlags13Refuses(long segment, long parameter) =>
        AssertRefused(SyntheticFamily.Leaf().Add(SyntheticFamily.Linear(36, 2, 13, [(7, 0, -1), (8, 0, -1)], [segment], [parameter], [2])),
            "unrecognized-reference", "flags 13 of dimension 36");

    // Revit 2022 writes the flags 140 on some unlocked labelled lengths of one segment too: no equality either.
    [Fact]
    public void AnUnlockedLabelledLengthWithTheFlags140HoldsItsLength()
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with { Dimensions = leaf.Dimensions.Select(d => d.Id == 24 ? d with { Flags = 140, SegmentFlags = [0] } : d).ToList() };

        var (_, start, end) = Shape(records, 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    // Revit 2022 writes the flags of an array's spacing (76) on one locked unlabelled length too, which holds a reference plane at a
    // face of the host (the frame of a window): it holds its length as any locked one, in every type.
    [Fact]
    public void ALockedUnlabelledLengthWithTheFlags76HoldsItsLength()
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24 ? d with { Flags = 76, SegmentFlags = [1], ParameterIds = [-1] } : d).ToList(),
        };

        var (_, start, end) = Shape(records, 3, 5);

        Assert.Equal((0, 2), (start, end));
    }

    // Any other length with them is not recognised, as one that no array lists always was.
    [Theory]
    [InlineData(0, -1)] // unlocked
    [InlineData(1, Height)] // labelled
    public void AnyOtherLengthWithTheFlags76Refuses(long segment, long parameter)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24
                ? d with { Flags = 76, SegmentFlags = [segment], ParameterIds = [parameter] } : d).ToList(),
        };

        AssertRefused(records, "unrecognized-reference", "flags 76 of dimension 24");
    }

    // The length of a beam or of a line-based family is the length of its instance: Revit labels the dimension that sets it with
    // that built-in parameter and adds the bit 0x20 to its flags. Each type stores a value for it, as for any label.
    [Theory]
    [InlineData(40, -1001375)] // INSTANCE_LENGTH_PARAM
    [InlineData(44, -1001306)] // FAMILY_LINE_LENGTH_PARAM
    public void ALengthLabelledWithTheLengthOfTheInstanceTakesItFromTheType(long flags, long parameter)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24 ? d with { Flags = flags, SegmentFlags = [0], ParameterIds = [parameter] } : d).ToList(),
        };
        var model = Model(records);

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [parameter] = 4 });

        Assert.Null(solution.Refusal);
        var extrusion = Assert.Single(model.Extrusions);
        Assert.Equal((0, 4), (solution.Positions![extrusion.Start], solution.Positions[extrusion.End]));
    }

    [Theory]
    [InlineData(40, Height)] // labelled with a parameter of the family
    [InlineData(40, -1)] // not labelled
    [InlineData(36, -1001375)] // the bit with flags that are not known without it
    [InlineData(168, -1001375)] // the bit with the equality bit
    [InlineData(56, -1001375)] // the bit with flags no file showed it with
    [InlineData(60, -1001306)]
    public void AnyOtherDimensionWithTheBit0x20Refuses(long flags, long parameter)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24 ? d with { Flags = flags, SegmentFlags = [0], ParameterIds = [parameter] } : d).ToList(),
        };

        AssertRefused(records, "unrecognized-reference", $"flags {flags} of dimension 24");
    }

    // Only one segment is the length of the instance: another segment of the same dimension is not held with it.
    [Theory]
    [InlineData(-1001375, Height)]
    [InlineData(Height, -1001375)]
    [InlineData(-1001375, -1001375)]
    public void ADimensionOfTwoSegmentsWithTheBit0x20IsNotTheLengthOfTheInstance(long first, long second)
    {
        var dimension = SyntheticFamily.Linear(24, 2, 40, [(7, 0, -1), (8, 0, -1), (9, 0, -1)], [0, 0], [first, second], [2, 1]);

        Assert.False(dimension.HasKnownFlags);
    }

    [Fact]
    public void AnAlignmentWithTheFlagsOfTheLengthOfTheInstanceIsNotIt() =>
        Assert.False((SyntheticFamily.Alignment(35, 2, (7, 0, -1), (8, 0, -1)) with { Flags = 40, ParameterIds = [-1001375] }).HasKnownFlags);

    // One segment has nothing to be equal to: unlocked and unlabelled, the flags 140 make a length as the flags 12 do.
    [Fact]
    public void AnUnlockedUnlabelledLengthWithTheFlags140IsALength()
    {
        var leaf = SyntheticFamily.Leaf();
        FamilyRecords With(long flags) => leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24 ? d with { Flags = flags, SegmentFlags = [0], ParameterIds = [-1] } : d).ToList(),
        };

        var (corners, start, end) = Shape(With(140), 3, 5);
        var (lengthCorners, lengthStart, lengthEnd) = Shape(With(12), 3, 5);

        Assert.Equal(lengthCorners, corners);
        Assert.Equal((lengthStart, lengthEnd), (start, end));
    }

    // The flags 141 (140 with the bit 0x1) of one unlocked unlabelled segment are read as the flags 140 are; no other 141 is known.
    [Theory]
    [InlineData(0, -1, false, true)]
    [InlineData(0, Height, false, false)]
    [InlineData(1, -1, false, false)]
    [InlineData(0, -1, true, false)]
    public void TheFlags141OfOneUnlabelledSegmentAreALengthAndNoOtherIs(long segmentFlags, long parameter, bool driven, bool known)
    {
        var leaf = SyntheticFamily.Leaf();
        var dimension = leaf.Dimensions.Single(d => d.Id == 24) with
        {
            Flags = 141, SegmentFlags = [segmentFlags], ParameterIds = [parameter], DrivenSegments = driven ? new HashSet<int> { 0 } : new HashSet<int>(),
        };

        Assert.Equal(known, dimension.HasKnownFlags);
        Assert.False(dimension.IsEquality && known);
    }

    // Flags 136 on one unlocked labelled length of two references that nothing computes: a length as any other, as Revit 2022 placed it.
    [Fact]
    public void AnUnlockedLabelledLengthWithTheEqualityBitIsALength()
    {
        var dimension = SyntheticFamily.Leaf().Dimensions.Single(d => d.Id == 24) with
        {
            Flags = 136, SegmentFlags = [0], ParameterIds = [Height], DrivenSegments = new HashSet<int>(),
        };

        Assert.True(dimension.HasKnownFlags);
        Assert.False(dimension.IsEquality);
    }

    [Theory]
    [InlineData(140, 1, Height, false)]
    [InlineData(140, 0, Height, true)]
    [InlineData(136, 0, Height, true)]
    public void AnyOtherLengthWithTheEqualityBitRefuses(long flags, long segment, long parameter, bool driven)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24
                ? d with { Flags = flags, SegmentFlags = [segment], ParameterIds = [parameter], DrivenSegments = new HashSet<int>(driven ? [0] : []) }
                : d).ToList(),
        };

        AssertRefused(records, "unrecognized-reference", "segments of dimension 24");
    }

    /// <summary>The box with its height measured from a face of a host, element 60, newer than the top plane: nothing but
    /// the length tells where the face is. <paramref name="faces"/> are the stored faces of the host across the height, by
    /// their tags from 1; the one measured from has the tag 1.</summary>
    private static FamilyRecords Hosted(bool hostFirst, params double[] faces)
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with { PlaneHost = null });
        var host = new FamilyPlaneRecord(60, "SWall", 0, [], [],
            Faces: [.. faces.Select((at, i) => new FamilyHostFace(i + 1, [0, 0, at], [0, 0, 1]))]);
        FamilyReference face = new(60, 1, -1), top = new(8, 0, -1);
        return leaf with
        {
            Planes = [.. leaf.Planes.Where(p => p.ElementId != 7), host],
            Referrers = [.. leaf.Referrers.Where(r => r.TargetId != 7)],
            Dimensions = leaf.Dimensions.Select(d => d.Id == 24
                ? d with { Axis = [0, 0, hostFirst ? 1 : -1], References = hostFirst ? [face, top] : [top, face] } : d).ToList(),
        };
    }

    // The file stores no plane for a face of a host. The saved length and the way of its dimension say where the face is,
    // and the host stays there in every type.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHostFaceTakesItsPlaceFromASavedLength(bool hostFirst)
    {
        var (_, start, end) = Shape(Hosted(hostFirst, 0, 10), 3, 5);

        Assert.Equal((0, 5), (start, end));
    }

    [Fact]
    public void AChainToAnUndrawnProfilePlaneDoesNotPlaceAHostFace()
    {
        var hosted = Hosted(true, 0, 10);
        var records = (hosted with
        {
            UndrawnForms = new HashSet<int> { 80 },
            Dimensions = [.. hosted.Dimensions.Where(d => d.Id != 24),
                SyntheticFamily.Linear(24, 2, 8, [(60, 1, -1), (8, 0, -1), (82, 0, -1)], [0, 0], [-1, -1], [2, 1])
                    with { DrivenSegments = new HashSet<int> { 1 } }],
        }).Add(new FamilyReferrer(80, "SweepElem", "ProfileData.m_thirdRefPlaneId", 82));

        AssertRefused(records, "unrecognized-reference", "host face measured by 24");
    }

    // The face referred to must be stored there, and be the first or the last along the axis: one inside the host can be
    // a side of an opening, which goes with the family.
    [Theory]
    [InlineData()]
    [InlineData(-1.0, 10.0)]
    [InlineData(0.0, -1.0, 10.0)]
    [InlineData(10.0, 0.0)]
    public void AHostFaceWithoutItsOuterStoredFaceThereRefuses(params double[] faces) =>
        AssertRefused(Hosted(true, faces), "unrecognized-reference", "host face measured by 24");

    [Fact]
    public void AHostReferenceToAPartOfAFaceIsNotPlacedByALength()
    {
        var hosted = Hosted(true, 0, 10);
        var records = hosted with
        {
            Dimensions = hosted.Dimensions.Select(d => d.Id == 24 ? d with { References = [new(60, 1, 0), new(8, 0, -1)] } : d).ToList(),
        };

        AssertRefused(records, "unrecognized-reference", "host face measured by 24");
    }

    // The host stays, but a centre plane that holds its group stays too: a type that changes what is between them is not
    // computed, as nothing shows which of the two Revit moves.
    [Fact]
    public void ASavedLengthToAHostFaceDoesNotLoosenACentrePlane()
    {
        var hosted = Hosted(true, -1, 10);
        var records = hosted with
        {
            Planes = [.. hosted.Planes, new(7, "RefPlane", 7, [0, 0, 0], [0, 0, 1])],
            Dimensions = [.. hosted.Dimensions.Select(d => d.Id == 24 ? d with { SegmentValues = [3] } : d),
                SyntheticFamily.Linear(25, 2, 12, [(7, 0, -1), (8, 0, -1)], [1], [-1], [2])],
        };

        var (_, start, end) = Shape(records, 3, 3);
        Assert.Equal((0, 2), (start, end));
        Assert.Equal("inconsistent", Solve(records, 3, 5).Refusal!.Code);
    }

    // A node the element does not take its shape from, a curved face and a face without a tag are no faces of a host that
    // a length can be read from.
    [Fact]
    public void TheFacesOfAHostAreItsTaggedPlanarOnes()
    {
        static GeoFace Face(int tag, bool planar = true, uint? flags = 0, int node = 1) => new()
        {
            Origin = [0, 0, tag], Normal = [0, 0, 1], GInfoTag = tag, GInfoFlags = flags, PlaneSurface = planar, GeometryNode = node,
        };

        var faces = FamilyRelationReader.HostFaces([Face(1), Face(2, planar: false), Face(3, flags: null), Face(4, node: -1)]);

        Assert.Equal([1], faces.Select(face => face.Tag));
    }

    [Fact]
    public void AMaterialOfAFaceIsKeptForItsSide()
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with
        {
            FaceMaterials = new Dictionary<int, int> { [0] = 11, [1] = 12, [3] = 13 },
        });
        var materials = Assert.Single(Model(leaf).Extrusions).Materials;

        Assert.Equal(12, materials[new(FamilyFaceKind.StartCap, 0)]);
        Assert.Equal(11, materials[new(FamilyFaceKind.EndCap, 0)]);
        Assert.Equal(13, materials[new(FamilyFaceKind.Side, 0, 1)]);
    }

    // Paint lies over whatever material an element has, so a material parameter does not take it off a face.
    [Fact]
    public void APaintedFaceUnderAMaterialParameterKeepsItsPaint()
    {
        var leaf = SyntheticFamily.Leaf().WithExtrusion(e => e with
        {
            PaintedFaces = new Dictionary<int, int> { [3] = 13, [99] = 14 },
        });

        var bound = Assert.Single(Model(leaf with { Associations = [new(SyntheticFamily.Extrusion, -1002107, 200)] }).Extrusions);

        // Tag 99 is of no face of the form.
        var (face, paint) = Assert.Single(bound.Paint!);
        Assert.Equal((new FamilyFaceKey(FamilyFaceKind.Side, 0, 1), 13), (face, paint));
        // Without a parameter the stored materials already say what each face has.
        Assert.Null(Assert.Single(Model(leaf).Extrusions).Paint);
    }

    // Separate loops have an end face each and one key for them all, so paint on one cannot be told from the others.
    [Fact]
    public void PaintOnOneOfTheFacesOfAnEndIsRefused()
    {
        var leaf = SyntheticFamily.Leaf() with { Associations = [new(SyntheticFamily.Extrusion, -1002107, 200)] };

        AssertRefused(leaf.WithExtrusion(e => e with
        {
            FaceHistory = new Dictionary<int, int[]>(e.FaceHistory) { [50] = e.FaceHistory[0] },
            FaceMaterials = new Dictionary<int, int> { [0] = 13, [50] = 13 },
            PaintedFaces = new Dictionary<int, int> { [0] = 13 },
        }), "unsupported-construct", "paint");
    }

    [Fact]
    public void MaterialAndVisibilityParametersAreCarried()
    {
        var model = Model(SyntheticFamily.Leaf() with
        {
            Associations = [new(SyntheticFamily.Extrusion, -1002107, 200), new(SyntheticFamily.Extrusion, -1006205, 201)],
        });

        Assert.Equal((200L, 201L), (model.Extrusions[0].MaterialParameterId, model.Extrusions[0].VisibilityParameterId));
    }

    // A model text no type shows stands on its work plane (here the level, normal along z) and moves nothing else. What places it
    // along an axis of that plane, alone, holds nothing of the shape.
    private const int Text = 60;

    // A model text is read only on a work plane across an axis, and for the property that shows it: what else a parameter drives of
    // it (its words, its size) is not known.
    private static FamilyRecords WithModelText(double[] normal, params FamilyAssociation[] associations) =>
        SyntheticFamily.Leaf() with
        {
            Texts = [new FamilyInstanceRecord(Text, -1, -1, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], -1, null, normal)],
            Associations = [.. SyntheticFamily.Leaf().Associations, .. associations],
        };

    [Fact]
    public void AModelTextOnAWorkPlaneAcrossNoAxisIsUnsupported() =>
        AssertRefused(WithModelText([1, 1, 0]), "unsupported-construct", $"work plane of model text {Text}");

    [Fact]
    public void AModelTextWhoseWordsAParameterDrivesIsUnrecognized() =>
        AssertRefused(WithModelText([0, 0, 1], new FamilyAssociation(Text, 123, 200)), "unrecognized-reference", $"association 123 of element {Text}");

    // Each of the two would be asked for its place by the other, without end.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AModelTextAlignedToAnotherOrToAnImportedDrawingIsRefused(bool import)
    {
        const int Other = Text + 1;
        var records = WithModelText([0, 0, 1]).Add(SyntheticFamily.Alignment(37, 0, (Other, 9, -1), (Text, 9, -1)));
        records = import ? records with { Imports = new HashSet<int> { Other } }
            : records with { Texts = [records.Texts![0], records.Texts[0] with { Id = Other }] };

        AssertRefused(records, "unrecognized-reference", "reference of 37 to tag 9 of element");
    }

    private static FamilyRecords WithHiddenText(params FamilyDimensionRecord[] dimensions) => WithHiddenText(false, dimensions);

    private static FamilyRecords WithHiddenText(bool pinned, params FamilyDimensionRecord[] dimensions) =>
        dimensions.Aggregate(SyntheticFamily.Leaf() with
        {
            HiddenTexts = new Dictionary<int, FamilyTextRecord> { [Text] = new([0, 0, 1], pinned) },
        }, (records, dimension) => records.Add(dimension));

    [Fact]
    public void AlignmentsThatOnlyPlaceAHiddenModelTextChangeNothing()
    {
        var (corners, start, end) = Shape(WithHiddenText(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Text, 92, -1)),
            SyntheticFamily.Alignment(38, 1, (Text, 73, -1), (5, 0, -1))), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    [Theory]
    // Two along one axis hold the planes they measure from a distance apart.
    [InlineData("two along one axis")]
    // Along the normal of its work plane it is where that plane is.
    [InlineData("along the normal")]
    // A label sets a parameter.
    [InlineData("labelled")]
    // A text that is not listed may be shown.
    [InlineData("not listed")]
    // A pinned text holds what is aligned to it.
    [InlineData("pinned")]
    // What a line end is locked to places that end.
    [InlineData("to a line")]
    public void ADimensionThatDoesMoreThanPlaceAHiddenModelTextIsUnrecognized(string placing) =>
        AssertRefused(placing switch
        {
            "two along one axis" => WithHiddenText(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Text, 92, -1)),
                SyntheticFamily.Alignment(38, 0, (Text, 92, -1), (3, 0, -1))),
            "along the normal" => WithHiddenText(SyntheticFamily.Alignment(37, 2, (8, 0, -1), (Text, 92, -1))),
            "labelled" => WithHiddenText(SyntheticFamily.Linear(37, 0, 8, [(2, 0, -1), (Text, 92, -1)], [0], [Width], [3])),
            "pinned" => WithHiddenText(true, SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Text, 92, -1))),
            "to a line" => WithHiddenText(SyntheticFamily.Alignment(37, 0, (41, 0, 0), (Text, 92, -1))),
            _ => SyntheticFamily.Leaf().Add(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Text, 92, -1))),
        }, "unrecognized-reference", $"element {Text}");

    // An instance of a loaded family that draws nothing in any type, unshown, unpinned and standing on nothing, moves freely: what
    // only places it holds nothing of the shape, as for a hidden text.
    private const int Free = 63;

    private static FamilyRecords WithInstance(FamilyInstanceRecord instance, params FamilyDimensionRecord[] dimensions) =>
        dimensions.Aggregate(SyntheticFamily.Leaf() with { Instances = [instance], Symbols = [new(70, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            // A parameter reaches it, so a dimension that places it is not left out as one of an instance no type changes.
            Associations = [new(Free, 100, Width)] },
            (records, dimension) => records.Add(dimension));

    private static FamilyInstanceRecord Instance(int host = -1) =>
        new(Free, 70, 70, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], host, HostNormal: host > 0 ? [0, 0, 1] : null) { DrawsNothing = true };

    [Fact]
    public void ADimensionThatOnlyPlacesAFreeInstanceChangesNothing()
    {
        var (corners, start, end) = Shape(WithInstance(Instance(), SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Free, 9, -1)),
            SyntheticFamily.Alignment(38, 1, (Free, 9, -1), (5, 0, -1))), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    // Where one level stands at a height, a parameter gives the height of an instance above it; no level is known of two.
    [Fact]
    public void TheHeightOfAnInstanceAboveItsLevelIsReadOnlyWhereTheLevelIsKnown()
    {
        const long offset = (long)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM;
        var instance = Instance();
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Planes = [.. leaf.Planes.Where(plane => plane.ClassName != "Level"), new(90, "Level", 0, [0, 0, 2], [0, 0, 1])],
            Associations = [new(Free, offset, Width)],
        };

        Assert.True(records.OffsetFromLevel(instance, out long parameter, out double level));
        Assert.Equal((Width, 2.0), (parameter, level));
        Assert.False(records.OffsetFromLevel(Instance(host: 8), out _, out _));
        Assert.False(records.OffsetFromLevel(instance with { Pinned = true }, out _, out _));
        Assert.False((records with { Planes = [.. records.Planes, new(91, "Level", 0, [0, 0, 5], [0, 0, 1])] })
            .OffsetFromLevel(instance, out _, out _));
    }

    [Fact]
    public void LevelOffsetsReadThePlanesOnceAndOnlyWhenNeeded()
    {
        const long offset = (long)BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM;
        var planes = new CountedPlanes([new(90, "Level", 0, [0, 0, 2], [0, 0, 1])]);
        var instance = Instance();
        var records = SyntheticFamily.Leaf() with
        {
            Planes = planes,
            Associations = [new(Free, offset, Width), new(Free + 1, offset, Height), new(Free + 2, offset, Width), new(Free + 2, offset, Height)],
        };

        Assert.False(records.OffsetFromLevel(Instance(host: 8), out _, out _));
        Assert.False(records.OffsetFromLevel(instance with { Pinned = true }, out _, out _));
        Assert.False(records.OffsetFromLevel(instance with { Id = Free + 2 }, out _, out _));
        Assert.False(records.OffsetFromLevel(instance with { Id = Free + 3 }, out _, out _));
        Assert.Equal(0, planes.Reads);

        Assert.True(records.OffsetFromLevel(instance, out long first, out double firstLevel));
        Assert.True(records.OffsetFromLevel(instance with { Id = Free + 1 }, out long second, out double secondLevel));
        Assert.Equal((Width, 2.0), (first, firstLevel));
        Assert.Equal((Height, 2.0), (second, secondLevel));
        Assert.Equal(1, planes.Reads);
    }

    private sealed class CountedPlanes(FamilyPlaneRecord[] planes) : IReadOnlyList<FamilyPlaneRecord>
    {
        public int Reads { get; private set; }
        public int Count => planes.Length;
        public FamilyPlaneRecord this[int index]
        {
            get { Reads++; return planes[index]; }
        }

        public IEnumerator<FamilyPlaneRecord> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // What stands on a plane of the instance goes with it: the dimension that places the instance places that too.
    [Fact]
    public void AnInstanceThatStandsOnAFreeInstanceFollowsIt()
    {
        var records = WithInstance(Instance() with { Origin = [1.5, 0, 0] }, SyntheticFamily.Alignment(37, 0, (3, 0, -1), (Free, 9, -1)));
        records = records with
        {
            Instances = [.. records.Instances!, new(64, 70, 70, [1.5, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], 77,
                new FamilyReference(Free, 9, -1), [1, 0, 0]) { Shown = true }],
            Symbols = [new(70, 999, [], new Dictionary<int, FamilyLocalPlane> { [9] = new([0, 0, 0], [1, 0, 0]) })],
            Associations = [.. records.Associations, new(64, 100, Width)],
        };
        var model = FamilyModelBuilder.Build(records).Model!;

        var positions = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 5, [Height] = 2 }).Positions!;

        Assert.Equal(2.5, positions[Assert.Single(model.Placements!).Origin[0]], 1e-9);
    }

    // The symbol stores no face of a form its type hides: the locked alignment says where it is, and the instance goes with it.
    private static FamilyRecords WithHiddenFace(FamilyDimensionRecord alignment, int tag = 9) =>
        WithInstance(Instance() with { Origin = [1, 0, 0], Shown = true }, alignment) with
        {
            Symbols = [new(70, 999, [], new Dictionary<int, FamilyLocalPlane>())
                { FormParts = new Dictionary<int, FamilyFormPart> { [tag] = new(1200, 5, false) } }],
        };

    [Fact]
    public void TheHistoryOfASymbolNamesTheFacesAndEdgesOfForms()
    {
        var parts = FamilyRelationReader.FormParts([(4, false, [5, 3, 1200]), (5, true, [3, 7, 1200]),
            // A reference plane, keys that are of neither, and a tag given two parts.
            (6, false, [5, 0, 1300]), (7, false, [3, 1, 1200]), (8, true, [5, 1, 1200]), (9, false, [5, 1, 1200]),
            (9, true, [3, 1, 1200]), (4, false, [5, 3, 1200])]);

        Assert.Equal([4, 5], parts.Keys.Order());
        Assert.Equal(new FamilyFormPart(1200, 3, false), parts[4]);
        Assert.Equal(new FamilyFormPart(1200, 7, true), parts[5]);
    }

    [Fact]
    public void AnInstanceFollowsAFaceThatItsTypeHides()
    {
        var model = FamilyModelBuilder.Build(WithHiddenFace(SyntheticFamily.Alignment(37, 0, (3, 0, -1), (Free, 9, -1)))).Model!;

        var positions = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 5, [Height] = 2 }).Positions!;

        Assert.Equal(2, positions[Assert.Single(model.Placements!).Origin[0]], 1e-9);
    }

    [Theory]
    // No history of the symbol names the tag.
    [InlineData("unknown")]
    // An unlocked alignment or one with a gap does not say where the face is.
    [InlineData("unlocked")]
    [InlineData("apart")]
    public void AHiddenFaceThatNoLockedAlignmentPlacesIsUnrecognized(string placing)
    {
        var alignment = SyntheticFamily.Alignment(37, 0, (3, 0, -1), (Free, 9, -1));
        var records = WithHiddenFace(placing switch
        {
            "unlocked" => alignment with { SegmentFlags = [0] },
            "apart" => alignment with { SegmentValues = [0.5] },
            _ => alignment,
        }, placing == "unknown" ? 8 : 9);

        AssertRefused(records, "unrecognized-reference", "reference of 37 to tag 9 of element 63");
    }

    // A partner that asks an alignment for its own place would ask for this one in turn; a face of the host has no saved place.
    [Theory]
    [InlineData("another instance", "unrecognized-reference")]
    [InlineData("model text", "unrecognized-reference")]
    [InlineData("imported drawing", "unrecognized-reference")]
    [InlineData("host face", "unsupported-construct")]
    public void AHiddenFaceWhosePartnerNamesNoPlaceIsRefused(string partner, string reason)
    {
        int other = partner switch { "another instance" => Free + 1, "model text" => Text, "imported drawing" => 61, _ => 60 };
        var records = WithHiddenFace(SyntheticFamily.Alignment(37, 0, (other, 9, -1), (Free, 9, -1)));
        records = partner switch
        {
            "another instance" => records with { Instances = [.. records.Instances!, records.Instances![0] with { Id = other }] },
            "model text" => records with { Texts = [records.Instances![0] with { Id = other, SymbolId = -1, MasterSymbolId = -1, Host = null, HostNormal = [0, 0, 1] }] },
            "imported drawing" => records with { Imports = new HashSet<int> { other } },
            _ => records with { Planes = [.. records.Planes, new FamilyPlaneRecord(other, "SWall", 0, [], [])] },
        };

        AssertRefused(records, reason, partner == "host face" ? "form part 9 of instance 63" : "reference of 37 to tag 9 of element");
    }

    [Fact]
    public void ADimensionToAFreeInstanceThatASketchPlaneStandsOnIsNotDropped() =>
        AssertRefused(WithInstance(Instance(), SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Free, 9, -1)))
            .Add(new FamilyReferrer(77, "SketchPlane", "SketchPlane.m_hostId", Free)), "unrecognized-reference", $"{Free}");

    [Theory]
    // The family may draw something, or cut: it is not known to draw nothing.
    [InlineData("draws")]
    [InlineData("shown")]
    [InlineData("pinned")]
    [InlineData("hosted")]
    // Two along one axis hold the planes they measure from a distance apart.
    [InlineData("two along one axis")]
    // A label sets a parameter.
    [InlineData("labelled")]
    public void ADimensionThatDoesMoreThanPlaceAFreeInstanceIsUnrecognized(string placing)
    {
        var instance = placing switch
        {
            "draws" => Instance() with { DrawsNothing = false },
            "shown" => Instance() with { Shown = true },
            "pinned" => Instance() with { Pinned = true },
            "hosted" => Instance(host: 8),
            _ => Instance(),
        };
        FamilyDimensionRecord[] dimensions = placing switch
        {
            "two along one axis" => [SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Free, 9, -1)),
                SyntheticFamily.Alignment(38, 0, (Free, 9, -1), (3, 0, -1))],
            "labelled" => [SyntheticFamily.Linear(37, 0, 8, [(2, 0, -1), (Free, 9, -1)], [0], [Width], [3])],
            _ => [SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Free, 9, -1))],
        };

        AssertRefused(WithInstance(instance, dimensions), "unrecognized-reference", $"{Free}");
    }

    // Two unlocked segments none of which is equal to the other are two lengths of the flags 140: the weak ones a plane that
    // another length holds does not keep. A segment marked equal makes a real equality, which this does not know.
    private static FamilyRecords WithChain(long[] segments)
    {
        var leaf = SyntheticFamily.Leaf();
        return (leaf with { Planes = [.. leaf.Planes, new(9, "RefPlane", 12, [0, 0, 1], [0, 0, 1])] })
            .Add(SyntheticFamily.Linear(25, 2, 140, [(7, 0, -1), (9, 0, -1), (8, 0, -1)], segments, [-1, -1], [1, 1]));
    }

    [Fact]
    public void ALengthChainOfUnlockedSegmentsWithTheFlags140IsOrdinaryLengths() =>
        Assert.Null(Solve(WithChain([0, 0]), 3, 2).Refusal);

    [Theory]
    [InlineData(0L, 2L)]
    [InlineData(1L, 0L)]
    public void ALengthChainWithTheFlags140WhoseSegmentsAreNotAllUnlockedRefuses(long first, long second) =>
        AssertRefused(WithChain([first, second]), "unrecognized-reference", "segments of dimension 25");

    // A connector on the top plane (normal along z) with its own planes 1 and 2 through its centre, facing x and y. Free in the
    // plane it stands on, it follows what it is locked to there and moves nothing else.
    private const int Connector = 62;

    private static FamilyRecords WithConnector(params FamilyDimensionRecord[] dimensions) =>
        WithConnector(new FamilyConnectorRecord(8, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, -1, 0] }, false), dimensions);

    private static FamilyRecords WithConnector(FamilyConnectorRecord connector, params FamilyDimensionRecord[] dimensions) =>
        dimensions.Aggregate(SyntheticFamily.Leaf() with
        {
            Connectors = new Dictionary<int, FamilyConnectorRecord> { [Connector] = connector },
        }, (records, dimension) => records.Add(dimension));

    [Fact]
    public void DimensionsThatOnlyPlaceAConnectorChangeNothing()
    {
        var (corners, start, end) = Shape(WithConnector(
            SyntheticFamily.Linear(37, 0, 12, [(Connector, 1, -1), (2, 0, -1)], [1], [-1], [0]),
            SyntheticFamily.Alignment(38, 1, (5, 0, -1), (Connector, 2, -1))), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    [Theory]
    // Two along one axis hold the planes they measure from a distance apart.
    [InlineData("two along one axis")]
    // A label sets a parameter.
    [InlineData("labelled")]
    // A pinned connector holds what is locked to it.
    [InlineData("pinned")]
    // Off the plane it stands on it does not move.
    [InlineData("across its host")]
    // Its plane that faces y is no place along x.
    [InlineData("by a plane it does not face")]
    // Another reference to it may be a place on a face or an edge.
    [InlineData("by another reference")]
    // A part of its plane is no plane.
    [InlineData("by a part of its plane")]
    // A connector that is not listed may be bound to a loop of edges or stand on a face.
    [InlineData("not listed")]
    // What a line end is locked to places that end.
    [InlineData("to the end of a line")]
    // Another reference of a line names no place of it.
    [InlineData("to another reference of a line")]
    // A line is no place along its own way.
    [InlineData("along a line")]
    // A plane is a place only along its normal.
    [InlineData("to a plane across the axis")]
    // A face of a host is no plane the file stores.
    [InlineData("to a face of a host")]
    public void ADimensionThatDoesMoreThanPlaceAConnectorIsUnrecognized(string placing) =>
        AssertRefused(placing switch
        {
            "two along one axis" => WithConnector(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 1, -1)),
                SyntheticFamily.Alignment(38, 0, (Connector, 1, -1), (3, 0, -1))),
            "labelled" => WithConnector(SyntheticFamily.Linear(37, 0, 8, [(2, 0, -1), (Connector, 1, -1)], [0], [Width], [3])),
            "pinned" => WithConnector(new FamilyConnectorRecord(8, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, 1, 0] }, true),
                SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 1, -1))),
            "across its host" => WithConnector(new FamilyConnectorRecord(2, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, 1, 0] }, false),
                SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 1, -1))),
            "by a plane it does not face" => WithConnector(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 2, -1))),
            "by another reference" => WithConnector(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 0, -1))),
            "by a part of its plane" => WithConnector(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 1, 0))),
            "to the end of a line" => WithConnector(SyntheticFamily.Alignment(37, 0, (Connector, 1, -1), (42, 0, 0))),
            "to another reference of a line" => WithConnector(SyntheticFamily.Alignment(37, 0, (Connector, 1, -1), (42, 1, -1))),
            "along a line" => WithConnector(SyntheticFamily.Alignment(37, 0, (Connector, 1, -1), (41, 0, -1))),
            "to a plane across the axis" => WithConnector(SyntheticFamily.Alignment(37, 0, (Connector, 1, -1), (5, 0, -1))),
            "to a face of a host" => OnHost(WithConnector(SyntheticFamily.Alignment(37, 0, (Connector, 1, -1), (60, 1, -1)))),
            _ => SyntheticFamily.Leaf().Add(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 1, -1))),
        }, "unrecognized-reference", $"element {Connector}");

    // A whole line across the axis is a place as a plane is: the right side of the box, here.
    [Fact]
    public void ADimensionThatOnlyPlacesAConnectorAtALineChangesNothing()
    {
        var (corners, start, end) = Shape(WithConnector(SyntheticFamily.Alignment(37, 0, (42, 0, -1), (Connector, 1, -1))), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    // A connector that stands on a straight line slides along that line only: line 41 runs along x.
    private static FamilyRecords OnLine(params FamilyDimensionRecord[] dimensions) => WithConnector(
        new FamilyConnectorRecord(41, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, -1, 0] }, false), dimensions);

    [Fact]
    public void ADimensionThatOnlyPlacesAConnectorAlongTheLineItStandsOnChangesNothing()
    {
        var (corners, start, end) = Shape(OnLine(SyntheticFamily.Alignment(37, 0, (3, 0, -1), (Connector, 1, -1))), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    // Across its line it does not move, so a dimension across it holds what it stands on.
    [Fact]
    public void ADimensionThatPlacesAConnectorAcrossTheLineItStandsOnIsUnrecognized() =>
        AssertRefused(OnLine(SyntheticFamily.Alignment(37, 1, (5, 0, -1), (Connector, 2, -1))), "unrecognized-reference",
            $"element {Connector}");

    private static FamilyRecords OnHost(FamilyRecords records) => records with
    {
        Planes = [.. records.Planes, new FamilyPlaneRecord(60, "SWall", 0, [], [], Faces: [new FamilyHostFace(1, [1.5, 0, 0], [1, 0, 0])])],
    };

    // A line is younger than the plane it is drawn on, and so is what is younger than the line: that cannot hold the place of
    // the line. An element older than the line might, along the normal of its sketch too, where the model does not follow it.
    [Fact]
    public void AConnectorOlderThanTheLineItIsPlacedAtIsUnrecognized()
    {
        const int older = 40;
        var records = SyntheticFamily.Leaf() with
        {
            Connectors = new Dictionary<int, FamilyConnectorRecord>
            {
                [older] = new(8, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, 1, 0] }, false),
            },
        };

        AssertRefused(records.Add(SyntheticFamily.Alignment(37, 0, (older, 1, -1), (42, 0, -1))), "unrecognized-reference",
            $"element {older}");
    }

    // A centre plane holds its group only against younger elements: a connector older than it would hold the plane it is
    // locked to, which is not computed, in a type that moves the group.
    [Fact]
    public void AConnectorOlderThanTheCentrePlaneOfWhatItPlacesIsRefused()
    {
        const int older = -62;
        var records = SyntheticFamily.Leaf() with
        {
            Connectors = new Dictionary<int, FamilyConnectorRecord>
            {
                [older] = new(8, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, 1, 0] }, false),
            },
        };

        var refusal = Solve(records.Add(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (older, 1, -1))), 4).Refusal;

        Assert.Equal(("unverified-anchor", $"{older}"), (refusal?.Code, refusal?.Detail));
    }

    // An equality keeps a connector on a face of a form no type draws (80) midway between the sides of the box, which the width
    // and the centre plane place: the connector gives way, and the box is as without it.
    private static FamilyRecords Centred(FamilyRecords records, long flags = 136, long parameter = -1, bool pinned = false, bool onLoop = true,
        bool drawn = false, int middleTag = 1, int connector = LoopConnector) => (records with
        {
            UndrawnForms = drawn ? new HashSet<int>() : new HashSet<int> { 80 },
            Connectors = new Dictionary<int, FamilyConnectorRecord>
            {
                [connector] = new(80, new Dictionary<int, double[]> { [1] = [1, 0, 0], [2] = [0, 1, 0] }, pinned, onLoop),
            },
        }).Add(SyntheticFamily.Linear(37, 0, flags, [(2, 0, -1), (connector, middleTag, -1), (3, 0, -1)], [2, 2], [parameter, -1], [1.5, 1.5]));

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void AnEqualityThatCentresAConnectorOfAnUndrawnFormHoldsNothing(double width)
    {
        var (corners, start, end) = Shape(Centred(SyntheticFamily.Leaf()), width, 3);

        Assert.Equal([(-width / 2, -0.5), (width / 2, -0.5), (width / 2, 0.5), (-width / 2, 0.5)], corners);
        Assert.Equal((0, 3), (Math.Round(start, 12), Math.Round(end, 12)));
    }

    [Theory]
    [InlineData("labelled")]
    [InlineData("pinned")]
    [InlineData("on a plane")]
    // The form is drawn, so where its face is matters.
    [InlineData("of a drawn form")]
    [InlineData("by a plane it does not face")]
    // The older element stays, which would be the connector.
    [InlineData("older than the planes")]
    [InlineData("measured twice")]
    // The sides stand where the file has them for want of anything that holds them, so the dimension may be what does.
    [InlineData("planes that only stay")]
    // Nothing else holds one of the planes.
    [InlineData("plane held by nothing else")]
    public void AnEqualityThatDoesMoreThanCentreAConnectorIsUnrecognized(string change)
    {
        var leaf = SyntheticFamily.Leaf();
        const int older = -62;
        AssertRefused(change switch
        {
            "labelled" => Centred(leaf, parameter: 500),
            "pinned" => Centred(leaf, pinned: true),
            "on a plane" => Centred(leaf, onLoop: false),
            "of a drawn form" => Centred(leaf, drawn: true),
            "by a plane it does not face" => Centred(leaf, middleTag: 2),
            "older than the planes" => Centred(leaf, connector: older),
            "measured twice" => Centred(leaf).Add(SyntheticFamily.Alignment(39, 1, (4, 0, -1), (LoopConnector, 2, -1))),
            "planes that only stay" => Centred(SyntheticFamily.HeldByModelLine()),
            "plane held by nothing else" => Centred(leaf.Without(20).Without(21).Without(31)
                .Add(SyntheticFamily.Linear(21, 0, 12, [(2, 0, -1), (1, 0, -1)], [1], [-1], [1.5]))),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        }, "unrecognized-reference", change switch
        {
            "labelled" => "dimension 37", "older than the planes" => $"element {older}", _ => $"element {LoopConnector}",
        });
    }

    // A connector bound to the loop of edges of the face it stands on (the end of the box, here) is placed by that face. Line 70
    // is a reference line of a sketch of its own that runs along x across z, drawn after the connector: what a dimension along y
    // to it drags after the connector, as nothing else of the family places it along y. Like any line of a family, it names the
    // family that owns it, the level it is listed at and the sketch plane it is drawn on, which is the plane its sketch stands on.
    private const int LoopConnector = 38, FreeLine = 70, FreeSketch = 71, FreePlane = 73, Owner = 9;

    private static FamilyRecords WithLoopConnector(FamilyDimensionRecord dimension, int line = FreeLine, bool pinned = false,
        double[]? sketchNormal = null, bool sketchPlane = true, params FamilyDimensionRecord[] others)
    {
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Connectors = new Dictionary<int, FamilyConnectorRecord>
            {
                [LoopConnector] = new(SyntheticFamily.Extrusion, new Dictionary<int, double[]> { [1] = [0, 1, 0], [2] = [0, 0, 1] }, pinned, true),
            },
            Lines = [.. leaf.Lines, new(line, FreeSketch, true, [0, 0, 0], [1, 0, 0])],
            SketchPlanes = sketchPlane
                ? new Dictionary<int, FamilySketchPlane> { [FreeSketch] = new(sketchNormal ?? [0, 0, 1], null) }
                : new Dictionary<int, FamilySketchPlane>(),
            Constraints = [.. leaf.Constraints, new(FreeSketch, "VarSketchHorVerConstrObj", line)],
            Referrers =
            [
                .. leaf.Referrers, new(FreeSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", line),
                new(dimension.Id, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", line),
                new(line, "CurveElem", "Element.m_famId", Owner), new(line, "CurveElem", "Element.m_assocLevelId", 7),
                new(line, "CurveElem", "SketchMembership.GroupMembership.m_groupId", FreeSketch),
                new(line, "CurveElem", "CurveElem.m_sketchPlaneId", FreePlane),
                new(FreeSketch, "VarSketch", "Sketch.m_sketchPlaneId", FreePlane),
            ],
        };
        return others.Prepend(dimension).Aggregate(records, (all, next) => all.Add(next));
    }

    private static FamilyRecords OfLine(FamilySketchLine line) =>
        WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1))) with
        {
            Lines = [.. SyntheticFamily.Leaf().Lines, line],
        };

    // The line is drawn on a work plane other than the one its sketch stands on.
    private static FamilyRecords OnAnotherWorkPlane(FamilyRecords records) => records with
    {
        Referrers = [.. records.Referrers.Select(referrer => referrer.Field == "CurveElem.m_sketchPlaneId"
            ? referrer with { TargetId = FreePlane + 1 } : referrer)],
    };

    [Fact]
    public void ADimensionThatOnlyDragsALineAfterAConnectorOnALoopChangesNothing()
    {
        var (corners, start, end) = Shape(WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1))), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    // A line style is no place the line is held at: a line that names one is dragged as any other.
    [Fact]
    public void ALineThatNamesALineStyleIsStillOnlyDraggedAfterAConnectorOnALoop()
    {
        var records = WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)));
        var (corners, start, end) = Shape(records.Add(new FamilyReferrer(FreeLine, "CurveElem", "CurveElem.m_categoryId", 834))
            .Add(new FamilyReferrer(FreeLine, "CurveElem", "GLine.GInfo.m_categoryId", 834)), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        Assert.Equal(0, start, 1e-12);
        Assert.Equal(3, end, 1e-12);
    }

    [Theory]
    // The line stays and the connector would have to move off the face that places it.
    [InlineData("older line")]
    // Its own plane places a line along the normal of its sketch.
    [InlineData("along the normal of its sketch")]
    // Another dimension along the axis places the line.
    [InlineData("line placed otherwise")]
    // A line of a profile is placed by the form.
    [InlineData("line of a form")]
    // Another line may be joined to it.
    [InlineData("two lines in the sketch")]
    // Something other than a dimension may stand on it.
    [InlineData("something stands on the line")]
    // The plane of the sketch is not read.
    [InlineData("unread sketch plane")]
    // A pinned connector holds what is locked to it.
    [InlineData("pinned")]
    // Its plane that faces z is no place along y.
    [InlineData("by a plane it does not face")]
    // An end of a line names no whole line.
    [InlineData("to the end of a line")]
    // A plane is placed by what the face is.
    [InlineData("to a plane")]
    // The same, though the connector stands on a plane that would let it slide along y.
    [InlineData("to a plane of a connector on a plane")]
    // Only the centre of the connector, and only a whole line, are places.
    [InlineData("by the end of the connector")]
    [InlineData("to a line by another tag")]
    // The line has to run across the axis, in a direction the model knows.
    [InlineData("line along the axis")]
    [InlineData("slanted line")]
    // The line is the one that has to move, so a pinned one holds.
    [InlineData("pinned line")]
    // An angle holds the line, and so does a slanted dimension, and a second one places the connector.
    [InlineData("angle on the line")]
    [InlineData("slanted dimension to the line")]
    [InlineData("second dimension to the connector")]
    // A line of a face splitter is what a dimension to the splitter holds.
    [InlineData("splitter line")]
    // The line records a side alignment to a line that nothing else of the family holds.
    [InlineData("side alignment of the line")]
    // The sketch plane it names has to be the one its sketch stands on.
    [InlineData("line on another work plane")]
    public void ADimensionThatDoesMoreThanDragALineAfterAConnectorOnALoopIsUnrecognized(string placing) =>
        AssertRefused(placing switch
        {
            "older line" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (36, 0, -1)), line: 36),
            "along the normal of its sketch" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)),
                sketchNormal: [0, 1, 0]),
            "line placed otherwise" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)),
                others: SyntheticFamily.Alignment(80, 1, (5, 0, -1), (FreeLine, 0, -1))),
            "line of a form" => (SyntheticFamily.Leaf() with
            {
                Connectors = new Dictionary<int, FamilyConnectorRecord>
                {
                    [LoopConnector] = new(SyntheticFamily.Extrusion, new Dictionary<int, double[]> { [1] = [0, 1, 0], [2] = [0, 0, 1] }, false, true),
                },
            }).Add(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (41, 0, -1))),
            "two lines in the sketch" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1))) with
            {
                Lines = [.. SyntheticFamily.Leaf().Lines, new(FreeLine, FreeSketch, true, [0, 0, 0], [1, 0, 0]),
                    new(72, FreeSketch, true, [1, 0, 0], [1, 1, 0])],
            },
            "something stands on the line" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1))) with
            {
                Referrers = [.. WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1))).Referrers,
                    new(90, "SweepElem", "SweepElem.m_pathLineId", FreeLine)],
            },
            "unread sketch plane" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)),
                sketchPlane: false),
            "pinned" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)), pinned: true),
            "by a plane it does not face" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 2, -1), (FreeLine, 0, -1))),
            "to the end of a line" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, 0))),
            "to a plane" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (5, 0, -1))),
            "to a plane of a connector on a plane" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (5, 0, -1))) with
            {
                Connectors = new Dictionary<int, FamilyConnectorRecord>
                {
                    [LoopConnector] = new(7, new Dictionary<int, double[]> { [1] = [0, 1, 0], [2] = [0, 0, 1] }, false, true),
                },
            },
            "by the end of the connector" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, 0), (FreeLine, 0, -1))),
            "to a line by another tag" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 1, -1))),
            "line along the axis" => OfLine(new(FreeLine, FreeSketch, true, [0, 0, 0], [0, 1, 0])),
            "slanted line" => OfLine(new(FreeLine, FreeSketch, true, [0, 0, 0], [1, 1, 0])),
            "pinned line" => OfLine(new(FreeLine, FreeSketch, true, [0, 0, 0], [1, 0, 0], Pinned: true)),
            "angle on the line" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1))) with
            {
                AngularDimensions = [new(80, [new(FreeLine, 0, -1), new(5, 0, -1)], -1, 0, 0, 0, false)],
            },
            "slanted dimension to the line" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)),
                others: SyntheticFamily.Alignment(80, 1, (5, 0, -1), (FreeLine, 0, -1)) with { Axis = [0.6, 0.8, 0] }),
            "second dimension to the connector" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)),
                others: SyntheticFamily.Alignment(80, 1, (LoopConnector, 1, -1), (5, 0, -1))),
            "splitter line" => WithLoopConnector(SyntheticFamily.Alignment(37, 2, (LoopConnector, 2, -1), (FreeLine, 0, -1)),
                sketchNormal: [0, 1, 0], others: SyntheticFamily.Alignment(80, 2, (8, 0, -1), (90, 0, -1)))
                .Add(new FamilyReferrer(90, "FaceSplitter", "FaceSplitter.m_sketchId", FreeSketch)) with
            {
                Planes = [.. SyntheticFamily.Leaf().Planes.Select(plane => plane.ElementId == 8
                    ? plane with { Origin = [0, 0, 1], Pinned = true } : plane)],
            },
            "side alignment of the line" => WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)))
                .Add(new FamilyReferrer(FreeLine, "CurveElem", "CurveElemDriver.std::pair< ElementId, SideAlignment >.first", 36)),
            "line on another work plane" => OnAnotherWorkPlane(WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)))),
            _ => throw new ArgumentOutOfRangeException(nameof(placing)),
        }, "unrecognized-reference", $"element {LoopConnector}");

    // The flags of the alignment say how its segment is held; one this does not read refuses the dimension rather than drop it.
    [Fact]
    public void ADimensionWhoDoesNotHoldItsOneSegmentAsReadIsRefused()
    {
        var records = WithLoopConnector(SyntheticFamily.Alignment(37, 1, (LoopConnector, 1, -1), (FreeLine, 0, -1)) with
        {
            SegmentFlags = [FamilyRules.EqualSegmentFlag],
        });

        AssertRefused(records, "unrecognized-reference", "segments of dimension 37");
    }

    [SkippableFact]
    public void EveryPrivateFamilyBuildsOrRefuses()
    {
        foreach (string path in FamilyFiles.All())
        {
            var document = RvtDocument.Open(path);
            if (document.RawData.Family is not { Types.Types.Count: > 0 } family) continue;
            Assert.True(family.Records is not null, $"{path}: the records of a family with types");
            var records = family.Records!;
            var (model, refusal) = FamilyModelBuilder.Build(records);
            Assert.True(model != null ^ refusal != null, $"{path}: a model or a refusal");
            if (refusal != null)
                Assert.Contains(refusal.Code, new[] { "unsupported-construct", "unrecognized-reference",
                    "unverified-anchor", "inconsistent", "underdetermined" });
        }
    }

    // A dimension that only shows a distance holds nothing, whatever it names of a connector.
    [Fact]
    public void ADimensionThatOnlyShowsAConnectorHoldsNothing()
    {
        var (corners, _, _) = Shape(WithConnector(SyntheticFamily.Alignment(37, 0, (2, 0, -1), (Connector, 1, -1)),
            SyntheticFamily.Linear(38, 0, 12, [(Connector, 1, -1), (3, 0, -1)], [0], [-1], [3])), 4, 3);

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)], corners);
        // Alone, it does not have to be what places the connector.
        Assert.Null(Solve(WithConnector(SyntheticFamily.Linear(38, 0, 12, [(Connector, 1, -1), (3, 0, -1)], [0], [-1], [3])), 4).Refusal);
    }

    // The end of a reference line across the axis is where the line is; the end of a line of a form is not taken.
    [Fact]
    public void AnEndOfAReferenceLineAcrossTheAxisPlacesAConnectorAsTheLineDoes()
    {
        var leaf = WithConnector(SyntheticFamily.Alignment(37, 0, (Connector, 1, -1), (45, 0, 0)));

        Assert.Null(Solve(leaf with { Lines = [.. leaf.Lines, new(45, 91, true, [1, 2, 0], [1, 3, 0])] }, 4).Refusal);
    }

    // Two groups of one instance each that no type shows, spaced by an unlabelled equality.
    [Fact]
    public void ADimensionBetweenTheMembersOfAnArrayNoTypeShowsPlacesNothing()
    {
        var leaf = SyntheticFamily.Leaf();
        // Each member stands on a moving plane of its own, so that the dimension is not left out as one of parts that move freely.
        FamilyInstanceRecord Hidden(int id, int plane) => new(id, 500, 500, [0, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], plane,
            new FamilyReference(plane, 1, -1), [1, 0, 0], Shown: false);
        var records = (leaf with
        {
            Instances = [Hidden(910, 2), Hidden(911, 3)],
            Symbols = [new(500, 999, [], new Dictionary<int, FamilyLocalPlane> { [1] = new([0, 0, 0], [1, 0, 0]) })],
            Arrays = [new FamilyArrayRecord(95, null, [900, 901], [37], false)],
            Referrers =
            [
                .. leaf.Referrers, new(900, "ElementGroup", FamilyEmptyContent.GroupMemberField, 910),
                new(901, "ElementGroup", FamilyEmptyContent.GroupMemberField, 911),
            ],
        }).Add(SyntheticFamily.Linear(37, 0, 76, [(900, 1, -1), (901, 1, -1)], [2], [-1], [1]));

        Assert.Null(Solve(records, 4).Refusal);
        // What refers to a member's group is not asked about either, as nothing read names the group.
        Assert.Null(Solve(records with
        {
            Referrers = [.. records.Referrers, new(910, "FamilyInstance", "ElementGroupMembership.GroupMembership.m_groupId", 900)],
        }, 4).Refusal);
        // Nor what a group names, where another relation names the member.
        Assert.Null(Solve(records.Add(SyntheticFamily.Alignment(39, 0, (910, 1, -1), (1, 0, -1))), 4).Refusal);
        // A labelled one gives the label a meaning that is not read.
        AssertRefused(records.Add(SyntheticFamily.Linear(38, 0, 8, [(900, 1, -1), (901, 1, -1)], [0], [Width], [1])),
            "unrecognized-reference", "element 900");
    }

    // The top face (tag 6) of a form no type draws (80), and a locked alignment of a reference line to it.
    private static FamilyRecords FollowsHidden(int line)
    {
        var leaf = SyntheticFamily.Leaf();
        return (leaf with { UndrawnForms = new HashSet<int> { 80 }, Lines = [.. leaf.Lines, new(line, 91, true, [0, 0, 5], [1, 0, 5])] })
            .Add(SyntheticFamily.Alignment(37, 2, (line, 0, -1), (80, 6, -1)));
    }

    [Fact]
    public void AYoungerReferenceLineAlignedToAFaceOfAnUndrawnFormFollowsIt() => Assert.Null(Solve(FollowsHidden(90), 4).Refusal);

    // Anything else that holds the line, or a length in place of the alignment, would carry it to the form.
    [Theory]
    [InlineData("a length")]
    [InlineData("placed along the axis too")]
    [InlineData("joined")]
    [InlineData("bound to a parameter")]
    [InlineData("named by another element")]
    public void AReferenceLineThatSomethingElseHoldsDoesNotOnlyFollowAnUndrawnForm(string change)
    {
        var records = FollowsHidden(90);
        AssertRefused(change switch
        {
            "a length" => records with { Dimensions = [.. records.Dimensions.Select(d => d.Id == 37
                ? SyntheticFamily.Linear(37, 2, 12, [(90, 0, -1), (80, 6, -1)], [1], [-1], [5]) : d)] },
            "placed along the axis too" => records.Add(SyntheticFamily.Alignment(38, 2, (8, 0, -1), (90, 0, -1))),
            "joined" => records with { Joints = [.. records.Joints, new(90, 0, 43, 0)] },
            "bound to a parameter" => records with { Associations = [.. records.Associations, new(90, Width, 1)] },
            _ => records with { Referrers = [.. records.Referrers, new(93, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 90)] },
        }, "unrecognized-reference", "element 80");
    }

    // The older line stays, and would hold the form.
    [Fact]
    public void AnOlderReferenceLineAlignedToAFaceOfAnUndrawnFormIsUnrecognized() =>
        AssertRefused(FollowsHidden(79), "unrecognized-reference", "element 80");

    // The front curve of the bottom of the blend runs along x: the right end of its edge is read where the point of the
    // dimension lies.
    [Theory]
    [InlineData(1.5, true)]
    [InlineData(0, false)]
    public void AnEdgeEndOfABlendAlongTheAxisIsTheOneThePointOfTheDimensionLiesAt(double x, bool read)
    {
        var records = SyntheticFamily.Blend().WithExtrusion(e => e with { EdgeHistory = new Dictionary<int, int[]> { [6] = [13, 0, 1] } })
            .Add(SyntheticFamily.Alignment(37, 0, (3, 0, -1), (SyntheticFamily.Extrusion, 6, 1))
                with { RefPoints = [[1.5, 0, 0], [x, -0.5, 9]] });

        if (read) Assert.Null(Solve(records, 4).Refusal);
        else AssertRefused(records, "unrecognized-reference", "tag 6");
    }

    // A plane drawn in a reference sketch on the level stays when that sketch moves along its normal.
    [Fact]
    public void AReferencePlaneDrawnInAReferenceSketchAcrossItIsRead()
    {
        var held = SyntheticFamily.HeldByModelLine();
        var records = held with
        {
            Planes = [.. held.Planes, new(92, "RefPlane", 12, [1, 0, 0], [1, 0, 0])],
            Referrers = [.. held.Referrers, new(92, "RefPlane", "SketchMembership.GroupMembership.m_groupId", 60)],
        };

        AssertRefused(records, "unrecognized-reference", "RefPlane 92");
        Assert.Null(FamilyModelBuilder.Build(records with
        {
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [60] = new([0, 0, 1], new(7, -1, -1)) },
        }).Refusal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2 * Math.PI)]
    public void AClosedProfileArcKeepsItsCentreWhenItsDiameterChanges(double endAngle)
    {
        var disc = SyntheticArcs.ClosedDisc();
        var whole = disc.Lines[0];
        var records = disc with
        {
            Lines = [whole with { Arc = whole.Arc! with { EndAngle = endAngle } }, .. disc.Lines.Skip(1)],
            Dimensions = [.. disc.Dimensions.Where(dimension => dimension.Id is not (30 or 31))],
            Referrers = [.. disc.Referrers.Where(referrer => referrer.RecordId != 30)],
        };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        foreach (double diameter in new[] { 2.0, 3.0 })
        {
            var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [Height] = 2, [102] = diameter });
            Assert.Null(solution.Refusal);
            var segment = Assert.IsType<FamilyArcSegment>(model!.Extrusions[0].Arcs![0][0]);
            Assert.Equal(0, solution.Positions![segment.CenterU], 9);
            Assert.Equal(0, solution.Positions[segment.CenterV], 9);
            Assert.Equal(diameter / 2, solution.Positions[segment.Radius], 9);
        }
    }

    // A blend between two circles, each drawn as its halves: the edge along the side ends where a circle is split, a radius
    // from the centre along x, and a reference line aligned there follows.
    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void AnEdgeEndAtTheSplitOfACircleIsARadiusFromItsCentre(double x, bool read)
    {
        var disc = SyntheticArcs.ClosedDisc();
        const int top = 160;
        var circle = disc.Lines[0];
        var records = (disc with
        {
            Lines =
            [
                .. disc.Lines, new(45, 91, true, [1, 2, 0], [1, 3, 0]),
                circle with { Id = 61, SketchId = top },
                disc.Lines[1] with { Id = -3, SketchId = top, CircleId = 61 },
                disc.Lines[2] with { Id = -4, SketchId = top, CircleId = 61 },
            ],
            Joints = [.. disc.Joints, new(-3, 1, -4, 0), new(-4, 1, -3, 0)],
            Constraints = [.. disc.Constraints, new(top, "VarSketchPPConstrObj")],
            Extrusions = [disc.Extrusions[0] with
            {
                Loops = [[0, 1], [~0, ~1]],
                ProfileCurves = new Dictionary<int, FamilyProfileCurve>(disc.Extrusions[0].ProfileCurves)
                    { [~0] = new(-3, false), [~1] = new(-4, false) },
                EdgeHistory = new Dictionary<int, int[]> { [6] = [13, 0, 1] },
                Blend = new(top, false, false),
            }],
            Referrers =
            [
                .. disc.Referrers.Where(referrer => referrer.ClassName != "ExtrusionElem"),
                new(SyntheticFamily.Extrusion, "BlendElem", "BlendElem.m_sketchIds", 40),
                new(SyntheticFamily.Extrusion, "BlendElem", "BlendElem.m_sketchIds", top),
            ],
        }).Add(SyntheticFamily.Alignment(37, 0, (45, 0, -1), (SyntheticFamily.Extrusion, 6, 0))
            with { RefPoints = [[1, 2, 0], [x, 0, 9]] });

        var (model, refusal) = FamilyModelBuilder.Build(records);
        // The circle is 2 across (parameter 102), as the file draws it.
        if (read)
        {
            var solution = FamilySolver.Solve(model!, new Dictionary<long, double> { [Height] = 2, [102] = 2 });
            Assert.Null(solution.Refusal);
            Assert.Equal(1, solution.Positions![model!.Places[(45, 0)]], 1e-9);
            // Another diameter: the circle stays by its centre, and the split moves the line.
            var wider = FamilySolver.Solve(model, new Dictionary<long, double> { [Height] = 2, [102] = 4 });
            Assert.Null(wider.Refusal);
            Assert.Equal(2, wider.Positions![model.Places[(45, 0)]], 1e-9);
        }
        else Assert.Equal(("unrecognized-reference", true), (refusal?.Code, refusal?.Detail?.Contains("tag 6")));
    }

    // A is the centre plane, B and C are free. The reporting M = B - A is given as saved, P = C - B drives. M holds nothing,
    // so the older of B and C stays: a new P moves B where C is the older one, and M with it.
    [Theory]
    [InlineData(3, 2, false)]
    [InlineData(2, 3, true)]
    public void TheDimensionOfAMeasuredParameterGivenAsSavedHoldsNothingAndWhatItMeasuresIsChecked(int b, int c, bool unmoved)
    {
        const int measured = 200;
        var leaf = SyntheticFamily.Leaf();
        var records = leaf with
        {
            Dimensions =
            [
                .. leaf.Dimensions.Where(d => d.Id is not (20 or 21)),
                SyntheticFamily.Linear(60, 0, 8, [(1, 0, -1), (b, 0, -1)], [0], [measured], [1.5]),
                SyntheticFamily.Linear(61, 0, 8, [(b, 0, -1), (c, 0, -1)], [0], [Width], [3]),
            ],
            Referrers = [.. leaf.Referrers.Where(referrer => referrer.RecordId != 20)],
            AssumedMeasured = new HashSet<int> { measured },
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(refusal);
        Assert.DoesNotContain(model!.Equations, equation => equation.ParameterId == measured);
        var places = Assert.Single(model.Measured);
        Assert.Equal("underdetermined", places.Why.Code);
        bool Unmoved(double width)
        {
            var solution = FamilySolver.Solve(model, Values(width), keepStored: true);
            Assert.Null(solution.Refusal);
            return places.Variables.All(place => Math.Abs(solution.Positions![place] - model.Variables[place].Stored) < 1e-9);
        }
        Assert.True(Unmoved(3));
        Assert.Equal(unmoved, Unmoved(4));
    }

    // Nothing says where the measured places are without the dimension, and another relation that takes the parameter would
    // hold its places to the saved value.
    [Fact]
    public void AMeasuredParameterWithoutADimensionOfItsOwnRefusesTheModel()
    {
        AssertRefused(SyntheticFamily.Leaf() with { AssumedMeasured = new HashSet<int> { 200 } },
            "underdetermined", "measured parameter 200");
        var disc = SyntheticArcs.ClosedDisc();
        AssertRefused(disc.Add(SyntheticFamily.Linear(70, 2, 8, [(7, 0, -1), (8, 0, -1)], [0], [102], [2]))
            with { AssumedMeasured = new HashSet<int> { 102 } }, "underdetermined", "measured parameter 102");
    }

    // The family read for the rows of a catalogue says which parameters are given as saved, and its model checks them.
    [Theory]
    [InlineData((int)Width, null)]
    [InlineData(200, "underdetermined")]
    public void TheModelOfAFamilyChecksTheMeasuredParametersItIsGiven(int parameter, string? code)
    {
        var records = SyntheticFamily.Leaf();
        var model = FamilyModelBuilder.Build(records).Model!;
        var positions = model.Variables.Select(variable => variable.Stored).ToArray();
        var info = new RevitFileInfo { Elements = [] };
        var facts = new List<FamilyElementFacts>();
        foreach (var form in model.Extrusions)
        {
            var geometry = new GeometryData();
            geometry.Faces.AddRange(FamilyExtrusionBuilder.Faces(form, positions, _ => 0));
            info.Elements.Add(new Element { Id = form.ElementId, UniqueId = "x", Geometry = geometry });
            facts.Add(new(form.ElementId, "ExtrusionElem", true, true, false, true, false));
        }
        var types = new RvtFamilyTypes(0, [new("Saved",
            [.. new[] { (Width, 3.0), (Height, 2.0) }.Select(value =>
                new Parameter { Id = (int)value.Item1, StorageType = StorageType.Double, Value = value.Item2 })])]);
        var family = new FamilyData { Elements = facts, ElementRecordsRead = true, Types = types, Records = records, Nested = [] };
        var made = new FamilyTypeCatalog.Made([], null, [], []) { Measured = new HashSet<int> { parameter } };

        var catalog = FamilyTypeCatalog.Handed(made, family);
        var prepared = ElementMeshes.Modelled(info, _ => 0, catalog.Data!, types);

        Assert.Equal(code, prepared.Refusal?.Code);
        if (code == null) Assert.NotEmpty(Assert.Single(prepared.Model!.Measured).Variables);
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }
}

/// <summary>A box 3 wide, 1 deep and 2 high, made as a family template makes one: sides held by reference planes, equally
/// far from centre planes, a labelled width, a locked depth, and a labelled height from the level to a top plane that the
/// end of the extrusion is aligned to.</summary>
internal static class SyntheticFamily
{
    public const int Extrusion = 50;
    internal const long Width = 100, Height = 101;

    /// <summary>The leaf whose equality of the two halves of the width is locked in both. With <paramref name="rightLocked"/> the
    /// right half is locked once more by a dimension of its own, so that the equality alone tells the left one.</summary>
    public static FamilyRecords LockedEquality(bool rightLocked = false)
    {
        var leaf = Leaf();
        return leaf with
        {
            Dimensions = [.. leaf.Dimensions.Select(d => d.Id == 20 ? d with { SegmentFlags = [3, 3] } : d),
                .. rightLocked ? new[] { Linear(25, 0, 12, [(1, 0, -1), (3, 0, -1)], [1], [-1], [1.5]) } : []],
        };
    }

    /// <summary>The leaf whose first plane is an ordinary one (no centre plane holds the width), with a model line (-5, a sketch of
    /// its own, older than every plane) from the middle to the right side, aligned with that side: the line holds the group.</summary>
    public static FamilyRecords HeldByModelLine()
    {
        const int line = -5, sketch = 60;
        var leaf = Leaf();
        return leaf with
        {
            Planes = [.. leaf.Planes.Select(plane => plane.ElementId == 1 ? plane with { ReferenceName = 12 } : plane)],
            Lines = [.. leaf.Lines, new(line, sketch, true, [0, 0, 0], [1.5, 0, 0])],
            Dimensions = [.. leaf.Dimensions, Alignment(35, 0, (3, 0, -1), (line, 0, 1))],
        };
    }

    public static FamilyRecords Leaf()
    {
        // Planes: 1 centre left/right, 2 left, 3 right, 4 centre front/back, 5 front, 6 back, 7 level, 8 top.
        FamilyPlaneRecord[] planes =
        [
            new(1, "RefPlane", 1, [0, 0, 0], [1, 0, 0]), new(2, "RefPlane", 12, [-1.5, 0, 0], [1, 0, 0]),
            new(3, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0]), new(4, "RefPlane", 4, [0, 0, 0], [0, 1, 0]),
            new(5, "RefPlane", 3, [0, -0.5, 0], [0, 1, 0]), new(6, "RefPlane", 5, [0, 0.5, 0], [0, 1, 0]),
            new(7, "Level", 0, [0, 0, 0], [0, 0, 1]), new(8, "RefPlane", 8, [0, 0, 2], [0, 0, 1]),
        ];
        FamilyDimensionRecord[] dimensions =
        [
            Linear(20, 0, 136, [(2, 0, -1), (1, 0, -1), (3, 0, -1)], [2, 2], [-1, -1], [1.5, 1.5]),
            Linear(21, 0, 8, [(2, 0, -1), (3, 0, -1)], [0], [Width], [3]),
            Linear(22, 1, 140, [(5, 0, -1), (4, 0, -1), (6, 0, -1)], [2, 2], [-1, -1], [0.5, 0.5]),
            Linear(23, 1, 12, [(5, 0, -1), (6, 0, -1)], [1], [-1], [1]),
            Linear(24, 2, 8, [(7, 0, -1), (8, 0, -1)], [0], [Height], [2]),
            Alignment(30, 1, (5, 0, -1), (41, 0, -1)), Alignment(31, 0, (3, 0, -1), (42, 0, -1)),
            Alignment(32, 1, (6, 0, -1), (43, 0, -1)), Alignment(33, 0, (2, 0, -1), (44, 0, -1)),
            Alignment(34, 2, (8, 0, -1), (Extrusion, 0, -1)),
        ];
        // Lines 41-44: front, right, back and left, drawn counter-clockwise on the level.
        FamilySketchLine[] lines =
        [
            new(41, 40, true, [-1.5, -0.5, 0], [1.5, -0.5, 0]), new(42, 40, true, [1.5, -0.5, 0], [1.5, 0.5, 0]),
            new(43, 40, true, [1.5, 0.5, 0], [-1.5, 0.5, 0]), new(44, 40, true, [-1.5, 0.5, 0], [-1.5, -0.5, 0]),
        ];
        FamilySketchJoint[] joints = [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)];
        var extrusion = new FamilyExtrusionRecord(Extrusion, 40, 0, 2, [0, 0, 0], [0, 0, 1], new(7, 0, -1), [[0, 1, 2, 3]],
            new Dictionary<int, FamilyProfileCurve>
            {
                [0] = new(41, false), [1] = new(42, false), [2] = new(43, false), [3] = new(44, false),
            },
            new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1], [4] = [3, 2], [5] = [3, 3] },
            new Dictionary<int, int[]>(), new Dictionary<int, int>());
        return new FamilyRecords(dimensions, lines, joints,
            [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj")], planes, [extrusion],
            [
                new(20, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 2),
                new(30, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", 41),
                new(51, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 7),
                new(Extrusion, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 40),
                new(41, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 42),
                new(40, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 41),
            ], [], new HashSet<long>(), []);
    }

    public const int TopSketch = 60;

    /// <summary>The leaf as a blend whose top (lines 61-64, in a sketch of its own on the level) is 2 wide: planes 9 and 10 hold
    /// it, equally apart from the centre. Its first side joins the front of the bottom to the front of the top.</summary>
    public static FamilyRecords Blend(bool topInward = false)
    {
        var leaf = Leaf();
        FamilySketchLine[] top =
        [
            new(61, TopSketch, true, [-1, -0.5, 0], [1, -0.5, 0]), new(62, TopSketch, true, [1, -0.5, 0], [1, 0.5, 0]),
            new(63, TopSketch, true, [1, 0.5, 0], [-1, 0.5, 0]), new(64, TopSketch, true, [-1, 0.5, 0], [-1, -0.5, 0]),
        ];
        var curves = new Dictionary<int, FamilyProfileCurve>(leaf.Extrusions[0].ProfileCurves)
        {
            [~0] = new(61, false), [~1] = new(62, false), [~2] = new(63, false), [~3] = new(64, false),
        };
        return leaf with
        {
            Planes = [.. leaf.Planes, new(9, "RefPlane", 12, [-1, 0, 0], [1, 0, 0]), new(10, "RefPlane", 12, [1, 0, 0], [1, 0, 0])],
            Dimensions =
            [
                .. leaf.Dimensions,
                Linear(25, 0, 136, [(9, 0, -1), (1, 0, -1), (10, 0, -1)], [2, 2], [-1, -1], [1, 1]),
                Linear(26, 0, 12, [(9, 0, -1), (10, 0, -1)], [1], [-1], [2]),
                Alignment(70, 1, (5, 0, -1), (61, 0, -1)), Alignment(71, 0, (10, 0, -1), (62, 0, -1)),
                Alignment(72, 1, (6, 0, -1), (63, 0, -1)), Alignment(73, 0, (9, 0, -1), (64, 0, -1)),
            ],
            Lines = [.. leaf.Lines, .. top],
            Joints = [.. leaf.Joints, new(61, 1, 62, 0), new(62, 1, 63, 0), new(63, 1, 64, 0), new(64, 1, 61, 0)],
            Constraints = [.. leaf.Constraints, new(TopSketch, "VarSketchPPConstrObj"), new(TopSketch, "VarSketchHorVerConstrObj")],
            Extrusions = [leaf.Extrusions[0] with
            {
                Loops = [[0, 1, 2, 3], [~0, ~1, ~2, ~3]], ProfileCurves = curves,
                Blend = new(TopSketch, false, topInward),
            }],
            Referrers =
            [
                .. leaf.Referrers.Where(referrer => referrer.ClassName != "ExtrusionElem"),
                new(Extrusion, "BlendElem", "BlendElem.m_sketchIds", 40), new(Extrusion, "BlendElem", "BlendElem.m_sketchIds", TopSketch),
                new(61, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 62),
                new(TopSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 61),
            ],
        };
    }

    public static FamilyDimensionRecord Linear(int id, int axis, long flags, (int, int, int)[] references,
        long[] segmentFlags, long[] parameters, double[] values) =>
        new(id, false, Axis(axis), flags, segmentFlags, References(references), parameters, values, new HashSet<int>());

    public static FamilyDimensionRecord Alignment(int id, int axis, params (int, int, int)[] references) =>
        new(id, true, Axis(axis), 14, [1], References(references), [-1], [0], new HashSet<int>());

    private static double[] Axis(int axis) => [axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0];

    private static FamilyReference[] References((int Element, int Tag, int Sub)[] references) =>
        references.Select(r => new FamilyReference(r.Element, r.Tag, r.Sub)).ToArray();

    /// <summary>The box with the start of its extrusion on a plane at the level, which a dimension along
    /// <paramref name="way"/>, labelled and saved without a length, holds to the level.</summary>
    public static FamilyRecords Apron(long parameter, int way)
    {
        var leaf = Leaf();
        return (leaf with { Planes = [.. leaf.Planes, new(9, "RefPlane", 12, [0, 0, 0], [0, 0, 1])] })
            .Add(Linear(35, 2, 8, [(7, 0, -1), (9, 0, -1)], [0], [parameter], [0]) with { Axis = [0, 0, way] })
            .Add(Alignment(36, 2, (9, 0, -1), (Extrusion, 1, -1)));
    }

    /// <summary>The <see cref="Apron"/> saved half a foot above the level.</summary>
    public static FamilyRecords RaisedApron(long parameter)
    {
        var apron = Apron(parameter, 1);
        return (apron with
        {
            Planes = [.. apron.Planes.Select(plane => plane.ElementId == 9 ? plane with { Origin = [0, 0, 0.5] } : plane)],
            Dimensions = [.. apron.Dimensions.Select(d => d.Id == 35 ? d with { SegmentValues = [0.5] } : d)],
        }).WithExtrusion(extrusion => extrusion with { Start = 0.5 });
    }

    public static FamilyRecords Without(this FamilyRecords records, int dimension) =>
        records with { Dimensions = records.Dimensions.Where(d => d.Id != dimension).ToList() };

    public static FamilyRecords Add(this FamilyRecords records, FamilyDimensionRecord dimension) =>
        records with { Dimensions = [.. records.Dimensions, dimension] };

    public static FamilyRecords Add(this FamilyRecords records, FamilyReferrer referrer) =>
        records with { Referrers = [.. records.Referrers, referrer] };

    public static FamilyRecords WithExtrusion(this FamilyRecords records,
        Func<FamilyExtrusionRecord, FamilyExtrusionRecord> change) =>
        records with { Extrusions = [change(records.Extrusions[0])] };

    public static FamilyRecords WithLine(this FamilyRecords records, int id,
        Func<FamilySketchLine, FamilySketchLine> change) =>
        records with { Lines = records.Lines.Select(line => line.Id == id ? change(line) : line).ToList() };

    /// <summary>Line 41 drawn from right to left, so that its profile curve runs against it.</summary>
    public static FamilyRecords WithFirstCurveReversed(this FamilyRecords records) =>
        records.WithLine(41, line => line with { Start = line.End, End = line.Start }) with
        {
            Joints = [new(41, 0, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 1)],
            Extrusions = [records.Extrusions[0] with
            {
                ProfileCurves = new Dictionary<int, FamilyProfileCurve>(records.Extrusions[0].ProfileCurves)
                {
                    [0] = new(41, true),
                },
            }],
        };
}
