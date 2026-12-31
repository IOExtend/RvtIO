using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

// An end of an arc that a tangent join holds to a straight side kept along its axis (see FamilyModelBuilder.FindTangentHeldEnds),
// asked for the cases that could give the arc another shape instead of a refusal.
public class FamilyTangentHoldTests
{
    private const long Width = 100, Height = 101, Radius = 103;

    private static (FamilyModel Model, double[] Positions) Solve(FamilyRecords records, params (long Parameter, double Value)[] changes)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.25 };
        foreach (var (parameter, value) in changes) values[parameter] = value;
        var solution = FamilySolver.Solve(model!, values);
        Assert.Null(solution.Refusal);
        return (model!, solution.Positions!);
    }

    // The corners of the one loop of the extrusion, rounded, whichever curve each belongs to.
    private static List<(double, double)> Corners(FamilyModel model, double[] positions) =>
        [.. model.Extrusions[0].Loops[0].Select(vertex => (Math.Round(positions[vertex.X], 9), Math.Round(positions[vertex.Y], 9)))
            .OrderBy(corner => corner.Item1).ThenBy(corner => corner.Item2)];

    private static FamilyRecords Tangent(FamilyRecords leaf, FamilyTangentJoin join) => leaf with
    {
        ArcEndAngles = [.. leaf.ArcEndAngles!.Where(held => !(held.ArcLineId == 45 && held.End == 1))],
        Constraints = [.. leaf.Constraints, new(40, "VarSketchTangentJoinConstrObj", Tangent: join)],
    };

    /// <summary>The rounded leaf whose corner arc 45 is written against the normal of the sketch plane: it runs from the end at the
    /// right side 42 to the end at the bottom 41, so that the profile runs along it from its end. Its end at 41 is held by an
    /// angle (the sketch counts ends in its own sense, so that is end 0 there), its end at 42 by <paramref name="join"/>.</summary>
    private static FamilyRecords Against(FamilyTangentJoin join)
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var arc = SyntheticArcs.Arc(45, 40, [1.25, -0.25, 0], 0.25, 0, Math.PI / 2, flipped: true);
        var extrusion = leaf.Extrusions[0];
        var curves = extrusion.ProfileCurves.ToDictionary(pair => pair.Key, pair => pair.Key == 1 ? new FamilyProfileCurve(45, true) : pair.Value);
        var turned = leaf with
        {
            Lines = [.. leaf.Lines.Select(line => line.Id == 45 ? arc : line)],
            Joints = [.. leaf.Joints.Select(joint => joint switch
            {
                { LineId: 41, OtherLineId: 45 } => new FamilySketchJoint(41, 1, 45, 1),
                { LineId: 45, OtherLineId: 42 } => new FamilySketchJoint(45, 0, 42, 0),
                _ => joint,
            })],
            ArcEndAngles = [.. leaf.ArcEndAngles!.Where(held => held.ArcLineId != 45), new(40, 45, 0)],
            Extrusions = [extrusion with { ProfileCurves = curves }],
        };
        return turned with { Constraints = [.. turned.Constraints, new(40, "VarSketchTangentJoinConstrObj", Tangent: join)] };
    }

    // The arc written the other way round is the same corner: the held end is the one that meets the side.
    [Theory]
    [InlineData(4, 0.4)]
    [InlineData(3, 0.1)]
    [InlineData(5, 0.3)]
    public void AnArcWrittenAgainstTheNormalIsHeldAtTheSameEnd(double width, double radius)
    {
        var (model, positions) = Solve(Tangent(SyntheticArcs.RoundedLeaf(), new(45, 1, 42, 0)), (Width, width), (Radius, radius));
        var (flipped, flippedPositions) = Solve(Against(new(45, 0, 42, 0)), (Width, width), (Radius, radius));

        Assert.Equal(Corners(model, positions), Corners(flipped, flippedPositions));
    }

    // The join names the end of its curve the way the sketch counts them, which for an arc written against the normal is the other
    // end: the end that meets the side is then not the one the join names, and the type is not taken for a held one.
    [Fact]
    public void AnArcWrittenAgainstTheNormalWhoseJoinNamesTheOtherEndIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Against(new(45, 1, 42, 0)));

        Assert.Null(model);
        Assert.Contains("VarSketchTangentJoinConstrObj", refusal!.Detail);
    }

    // A radius that turns the side back on itself (the right side of 1 has two corners of 0.6) is refused with the join as with the angle.
    [Fact]
    public void ARadiusThatTurnsATangentSideBackIsDegenerate()
    {
        var (model, positions) = Solve(Tangent(SyntheticArcs.RoundedLeaf(), new(45, 1, 42, 0)), (Radius, 0.6));

        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(model, positions,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.6 })?.Code);
    }

    // A side the sketch does not lock to its plane may move across its axis, so a join to it holds no end of the arc.
    [Fact]
    public void ATangentJoinToASideThatIsNotLockedToItsPlaneHoldsNothing()
    {
        var leaf = Tangent(SyntheticArcs.RoundedLeaf(), new(45, 1, 42, 0));
        var loose = leaf with
        {
            Dimensions = [.. leaf.Dimensions.Select(dimension => dimension.Id == 31 ? dimension with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : dimension)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(loose);

        Assert.True(model == null && refusal != null, "a side that may move across its axis must not hold the end of the arc");
    }

    // The leaning side of a profile cut into two sides on one line, which a tangent join holds; only the lower one has the angle.
    private static FamilyRecords SplitSide(FamilyTangentJoin? join, double[]? far = null)
    {
        var leaning = SyntheticLoadedProfile.Leaning(-1).Records;
        double[] middle = [0.1, 0.15, 0], top = far ?? [0.05, 0.3, 0];
        return Extruded(leaning with
        {
            Lines =
            [
                .. leaning.Lines.Select(line => line.Id switch
                {
                    42 => line with { End = middle },
                    43 => line with { Start = top },
                    _ => line,
                }),
                new(45, 40, true, middle, top),
            ],
            Joints = [new(41, 1, 42, 0), new(42, 1, 45, 0), new(45, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)],
            Constraints = join == null ? leaning.Constraints : [.. leaning.Constraints, new(40, "VarSketchTangentJoinConstrObj", Tangent: join)],
            Dimensions = [.. leaning.Dimensions, SyntheticFamily.Linear(39, 1, 12, [(4, 0, -1), (42, 0, 1)], [1], [-1], [0.15])],
        }, 41, 42, 45, 43, 44);
    }

    private static FamilyRecords Extruded(FamilyRecords records, params int[] loop) => records with
    {
        LinesAreShape = true,
        Extrusions =
        [
            new(40, 40, 0, 1, [0, 0, 0], [0, 0, 1], null, [[.. Enumerable.Range(0, loop.Length)]],
                loop.Select((line, key) => (line, key)).ToDictionary(item => item.key, item => new FamilyProfileCurve(item.line, false)),
                new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>()),
        ],
    };

    private static (double X, double Y)[] Drawn(FamilyRecords records, params (long Parameter, double Value)[] changes)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records, loaded: true);
        Assert.Null(refusal);
        var values = new Dictionary<long, double>
        {
            [SyntheticLoadedProfile.Inside] = 0.15, [SyntheticLoadedProfile.Thickness] = 0.3,
        };
        foreach (var (parameter, value) in changes) values[parameter] = value;
        var solution = FamilySolver.Solve(model!, values);
        Assert.Null(solution.Refusal);
        return [.. model!.Extrusions[0].Loops[0].Select(vertex => (solution.Positions![vertex.X], solution.Positions[vertex.Y]))];
    }

    // The upper side keeps the slope of the lower one: its top follows the thickness along the one line.
    [Theory]
    [InlineData(0.3, 0.15)]
    [InlineData(0.36, 0.18)]
    public void ASideThatATangentJoinRunsOnKeepsTheSlopeOfTheOther(double thickness, double inside)
    {
        // The sides of the two are also aligned, which moves nothing for two halves of one side.
        var split = SplitSide(new(42, 1, 45, 0)).Add(new FamilyReferrer(42, "CurveElem",
            "CurveElemDriver.std::pair< ElementId, SideAlignment >.first", 45));

        var corners = Drawn(split, (SyntheticLoadedProfile.Thickness, thickness),
            (SyntheticLoadedProfile.Inside, inside));

        // The line 3x + y = 3 * inside of the bottom corner holds both the cut and the top.
        foreach (double y in new[] { 0.15, thickness })
            Assert.Contains(corners, corner => Math.Abs(corner.Y - y) < 1e-9 && Math.Abs(3 * corner.X + corner.Y - 3 * inside) < 1e-9);
    }

    // A side that turns back on the other is no side that runs on, and nothing else says what it keeps.
    [Fact]
    public void ATangentJoinOfSidesThatDoNotRunOnIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(SplitSide(new(42, 1, 45, 0), [0.15, 0.3, 0]), loaded: true);

        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    // A side that has an angle of its own is not given the slope of the other: the join then holds nothing that is known.
    [Fact]
    public void ATangentJoinToASideThatHasAnAngleOfItsOwnIsRefused()
    {
        var split = SplitSide(new(42, 1, 45, 0));

        var (model, refusal) = FamilyModelBuilder.Build(split with
        {
            AngularDimensions =
            [
                .. split.AngularDimensions!,
                new(46, [new(45, 0, -1), new(4, 0, -1)], -1, Math.Atan(3), 12, FamilyRules.LockedSegmentFlag, false),
            ],
            Referrers = [.. split.Referrers, new(46, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 45)],
        }, loaded: true);

        Assert.Null(model);
        Assert.Contains("VarSketchTangentJoinConstrObj", refusal!.Detail);
    }

    // The leaning side and the top rounded by an arc of the radius 0.03 that a tangent join holds at each of them.
    private static FamilyRecords RoundedCorner(long label)
    {
        var leaning = SyntheticLoadedProfile.Leaning(label).Records;
        const double r = 0.03;
        double[] centre = [(0.45 - (0.3 - r) - r * Math.Sqrt(10)) / 3, 0.3 - r, 0];
        double[] side = [centre[0] + 3 * r / Math.Sqrt(10), centre[1] + r / Math.Sqrt(10), 0], top = [centre[0], 0.3, 0];
        var arc = new FamilyArc(centre, [1, 0, 0], [0, 1, 0], r, Math.Atan(1.0 / 3), Math.PI / 2);
        return Extruded(leaning with
        {
            Lines =
            [
                .. leaning.Lines.Select(line => line.Id switch
                {
                    42 => line with { End = side },
                    43 => line with { Start = top },
                    _ => line,
                }),
                new(45, 40, false, side, top, arc),
            ],
            Joints = [new(41, 1, 42, 0), new(42, 1, 45, 0), new(45, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)],
            Constraints =
            [
                .. leaning.Constraints,
                new(40, "VarSketchTangentJoinConstrObj", Tangent: new(45, 0, 42, 1)),
                new(40, "VarSketchTangentJoinConstrObj", Tangent: new(45, 1, 43, 0)),
            ],
            RadialDimensions = [new(38, new(45, 0, -1), -1, r, 12, 1, false, 0)],
        }, 41, 42, 45, 43, 44);
    }

    [Theory]
    [InlineData(0.3, 0.15)]
    [InlineData(0.36, 0.18)]
    public void AnArcTangentToASideThatKeepsItsSlopeStaysTangent(double thickness, double inside)
    {
        var corners = Drawn(RoundedCorner(-1), (SyntheticLoadedProfile.Thickness, thickness), (SyntheticLoadedProfile.Inside, inside));

        const double r = 0.03;
        double x = (3 * inside - (thickness - r) - r * Math.Sqrt(10)) / 3;
        Assert.Contains(corners, corner => Math.Abs(corner.X - x - 3 * r / Math.Sqrt(10)) < 1e-9
            && Math.Abs(corner.Y - (thickness - r) - r / Math.Sqrt(10)) < 1e-9);
    }

    // A label turns the side in each type, and the arc would have to turn with it.
    [Fact]
    public void AnArcTangentToASideThatALabelTurnsIsRefused()
    {
        var (model, refusal) = FamilyModelBuilder.Build(RoundedCorner(203), loaded: true);

        Assert.Null(model);
        Assert.Contains("VarSketchTangentJoinConstrObj", refusal!.Detail);
    }
}
