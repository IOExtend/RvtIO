using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

/// <summary>A sweep along a path the file picked from the edges of a cap of an extrusion: the lines of the path are those of the
/// profile of the extrusion, moved to the cap, and follow both.</summary>
public class FamilyCapEdgeTests
{
    // The lines of the profile of the extrusion, as the sweep of Pi has its path: up the left side, along the top, down the right.
    private static readonly double[][] Start = [[-1, 0, 0], [-1, 0, 2], [1, 0, 2]], End = [[-1, 0, 2], [1, 0, 2], [1, 0, 0]];

    private static double[] At(double[] point, double y) => [point[0], y, point[2]];

    [Theory]
    [InlineData(true, false, 0.5, 0.9)]
    [InlineData(false, false, 0.2, 0.4)]
    [InlineData(true, true, 0.1, -0.2)]
    [InlineData(false, true, 0.5, 0.8)]
    public void ThePathFollowsTheCapOfTheExtrusionItIsPickedFrom(bool endCap, bool startBeyondEnd, double saved, double other)
    {
        var records = SyntheticCapPath.Records(endCap, startBeyondEnd, saved);

        foreach (double depth in new[] { saved, other })
        {
            var faces = Faces(records, (Width, 3), (Height, 4), (Depth, 0.3), (SyntheticCapPath.Distance, depth));

            // The profile lies on the side of the path across it that Pi has it: a quarter of a foot of it.
            Assert.Equal(10, faces.Count);
            var all = faces.SelectMany(face => face.OuterVertices!).ToList();
            Assert.Equal(depth, all.Min(corner => corner[1]), 1e-9);
            Assert.Equal(depth + 0.25, all.Max(corner => corner[1]), 1e-9);
            Assert.Equal(depth + 0.25, Assert.Single(faces, face => face.Normal[1] > 0.5).OuterVertices![0][1], 1e-9);
            Assert.Equal(0.4 * 0.25 * (2 * 4 + 3 - 4 * 0.1), Volume(faces), 1e-9);
        }
    }

    [Fact]
    public void ThePathFollowsTheLinesOfTheProfileInEveryType()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);

        // The sides of the profile are held to the planes the width and the height set apart, and the path is as wide and as high.
        var faces = Faces(records, (Width, 5), (Height, 3), (Depth, 0.3), (SyntheticCapPath.Distance, 0.7));
        var all = faces.SelectMany(face => face.OuterVertices!).ToList();
        Assert.Equal(-2.6, all.Min(corner => corner[0]), 1e-9);
        Assert.Equal(2.6, all.Max(corner => corner[0]), 1e-9);
        Assert.Equal(3.1, all.Max(corner => corner[2]), 1e-9);
        Assert.Equal(0.4 * 0.25 * (2 * 3 + 5 - 4 * 0.1), Volume(faces), 1e-9);
    }

    [Theory]
    [InlineData(true, false, 0.5)]
    [InlineData(false, false, 0.2)]
    [InlineData(true, true, 0.1)]
    [InlineData(false, true, 0.5)]
    public void TheCapAPathIsOnIsTheOneItsCurvesLieOnWhateverTheOrderOfTheCaps(bool endCap, bool startBeyondEnd, double saved)
    {
        var records = SyntheticCapPath.Records(endCap, startBeyondEnd, saved);
        var extrusion = Assert.Single(records.Extrusions!);

        // The copies lie at one of the two offsets of the extrusion, and the cap they are the edges of is the one at that offset.
        Assert.NotEqual(extrusion.Start, extrusion.End);
        foreach (var (id, copy) in records.EdgeCopies)
        {
            double at = records.Lines.Single(line => line.Id == id).Start[1];
            Assert.Contains(at, new[] { extrusion.Start, extrusion.End });
            Assert.Equal(at == extrusion.End, copy.EndCap);
            Assert.Equal(endCap, copy.EndCap);
        }
    }

    // A type that swaps the start and the end of the extrusion has the edge the file names on the other cap, where the path is not.
    // Whether the extrusion is drawn does not matter: the sweep refuses the type on its own.
    [Theory]
    [InlineData(true, false, 0.5, -0.2)] // the end below the start
    [InlineData(true, false, 0.5, 0)] // no depth
    [InlineData(false, false, 0.2, 0.7)] // the start above the end
    [InlineData(false, true, 0.5, -0.1)] // the start below the end, which it was above
    [InlineData(true, true, 0.1, 0.7)] // the end above the start, which it was below
    public void ATypeThatSwapsTheCapsOfTheExtrusionIsRefused(bool endCap, bool startBeyondEnd, double saved, double swapped)
    {
        var records = SyntheticCapPath.Records(endCap, startBeyondEnd, saved);
        (long, double)[] Type(double distance) => [(Width, 3), (Height, 4), (Depth, 0.3), (SyntheticCapPath.Distance, distance)];

        Assert.Equal("degenerate-geometry", Compute(records, Type(swapped)).Refusal!.Code);
        Assert.Null(Compute(records, Type(saved)).Refusal);

        // The extrusion is not drawn: nothing but the sweep looks at the order of its caps.
        var model = Built(records) with { Extrusions = [] };
        var refusal = Check(model, Type(swapped));
        Assert.Equal("degenerate-geometry", refusal!.Code);
        Assert.Equal("50", refusal.Detail);
        Assert.Null(Check(model, Type(saved)));
    }

    private static RvtFamilyRefusal? Check(FamilyModel model, (long Id, double Value)[] type)
    {
        var values = type.ToDictionary(item => item.Id, item => item.Value);
        var solution = FamilySolver.Solve(model, values);
        Assert.Null(solution.Refusal);
        return FamilyContourChecks.Check(model, solution.Positions!, values);
    }

    [Fact]
    public void TheCapsOfOnlyAPathOnTheEdgesOfACapAreHeldInOrder()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        Assert.NotNull(Assert.Single(Built(records).Sweeps).CapEdgeCaps);
        Assert.Null(Assert.Single(Built(SyntheticSweep.Pi()).Sweeps).CapEdgeCaps);
    }

    [Fact]
    public void ACopyIsNumberedBelowTheHalvesOfAnyCircle()
    {
        // The id of a circle is that of any line, and the halves of one are made when the profile that holds it is read.
        int[] lines = [1, 5, 120, 70000, -7];
        int first = FamilyCapEdge.CopyIdBelow(lines, [], 3)!.Value;
        var halves = lines.SelectMany(circle => new[] { FamilySketchLine.HalfId(circle, 0), FamilySketchLine.HalfId(circle, 1) }).ToList();

        // The copies are first - 1 and below.
        Assert.All(halves, half => Assert.True(half >= first, $"{half} is below {first}"));
        Assert.Equal(halves.Count, halves.Distinct().Count());
        // Another sweep goes below the copies of the one before.
        Assert.True(FamilyCapEdge.CopyIdBelow(lines, [first - 3, first - 2, first - 1], 3) <= first - 3);
        // A wide key leaves room below the ids it actually has, and no copy takes it or a half of it.
        int wide = FamilyCapEdge.CopyIdBelow([int.MaxValue], [], 1)!.Value;
        Assert.NotEqual(int.MaxValue, wide);
        Assert.NotEqual(FamilySketchLine.HalfId(int.MaxValue, 0), wide);
        Assert.NotEqual(FamilySketchLine.HalfId(int.MaxValue, 1), wide);
        Assert.NotNull(FamilyCapEdge.CopyIdBelow([int.MaxValue / 2 + 10], [], 1));
        Assert.NotNull(FamilyCapEdge.CopyIdBelow([int.MaxValue / 2 - 10], [], 1));
    }

    // A reference to an id that no element has is read as int.MinValue: no copy takes it, whatever keys the other lines have, or
    // that reference would name the copy. The keys here have halves that reach down to the ids next to it.
    [Theory]
    [InlineData(1073741822)]
    [InlineData(1073741821)]
    [InlineData(1073741820)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue + 1)]
    public void ACopyNeverTakesTheIdAReferenceToNothingIsReadAs(int wide)
    {
        int[] lines = [61, 62, 63, 161, wide];
        // As the reader makes them: one at a time, each clear of the lines and of the copies before it.
        var made = new List<int>();
        for (int i = 0; i < 3; i++) made.Add(FamilyCapEdge.CopyIdBelow(lines, made, 1)!.Value);

        var taken = lines.SelectMany(line => new[] { line, FamilySketchLine.HalfId(line, 0), FamilySketchLine.HalfId(line, 1) }).ToList();
        Assert.DoesNotContain(int.MinValue, made);
        Assert.Equal(3, made.Distinct().Count());
        Assert.All(made, id => Assert.True(id < 0));
        Assert.All(made, id => Assert.DoesNotContain(id, taken));
    }

    [Fact]
    public void ACopyDoesNotTakeTheIdOfAWitnessThatNamesNothingOrThatNamesACopy()
    {
        var plain = SyntheticCapPath.Records(true, false, 0.5);
        // An unrelated straight line whose key and its halves leave one id above int.MinValue and no more below: of three copies
        // the second would take int.MinValue.
        var wide = new FamilySketchLine(1073741822, 62, true, [3, 0, 0], [4, 0, 0]);
        var made = new List<int>();
        int[] others = [.. plain.Lines.Where(line => !plain.EdgeCopies.ContainsKey(line.Id)).Select(line => line.Id), wide.Id];
        for (int i = 0; i < 3; i++) made.Add(FamilyCapEdge.CopyIdBelow(others, made, 1)!.Value);
        var records = SyntheticCapPath.Records(true, false, 0.5, made);
        records = records with { Lines = [.. records.Lines, wide] };
        Assert.Equal(made.Order(), records.EdgeCopies.Keys.Order());
        Assert.NotNull(Built(records));

        // A locked alignment of the top of the profile to what the reader gives an id no element has: it names nothing, and not the
        // copy of the top edge (the second) either.
        AssertRefused(records with { Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(134, 2, (int.MinValue, 0, -1), (162, 0, -1))] },
            "unrecognized-reference", $"reference of 134 to element {int.MinValue}");
        // Nor does a witness name a copy by its id, whichever id that is: a copy has the id of no element.
        foreach (int copy in made)
            AssertRefused(records with { Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(134, 2, (copy, 0, -1), (162, 0, -1))] },
                "unrecognized-reference", $"reference of 134 to element {copy}");
        // The plain copies -1 to -3, which an id the file has stored for nothing may be.
        var small = SyntheticCapPath.Records(true, false, 0.5);
        foreach (int copy in small.EdgeCopies.Keys)
            AssertRefused(small with { Dimensions = [.. small.Dimensions, SyntheticFamily.Alignment(134, 2, (copy, 0, -1), (162, 0, -1))] },
                "unrecognized-reference", $"reference of 134 to element {copy}");
    }

    [Fact]
    public void APathOnEdgesOfSeveralCapsIsRefused()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var copies = records.EdgeCopies.ToDictionary(pair => pair.Key, pair => pair.Value);
        int first = copies.Keys.Order().Last();
        copies[first] = copies[first] with { EndCap = false };

        AssertRefused(records with { EdgeCopies = copies }, "unrecognized-reference", "path of 50 on edges");
        Assert.Equal("edges of several caps", Why(copies.Values));
    }

    [Fact]
    public void APathOfEdgesAndLinesIsRefused()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var copies = records.EdgeCopies.Where(pair => pair.Key != records.Sweeps![0].Path[0].LineId).ToDictionary(pair => pair.Key, pair => pair.Value);

        AssertRefused(records with { EdgeCopies = copies }, "unrecognized-reference", "path of 50 on edges");
    }

    [Fact]
    public void ACopyOfALineThatIsNoCurveOfTheExtrusionIsRefused()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var (line, copy) = records.EdgeCopies.First();

        AssertRefused(records with { EdgeCopies = new Dictionary<int, FamilyEdgeCopy>(records.EdgeCopies) { [line] = copy with { SourceLine = 71 } } },
            "unrecognized-reference", "path of 50 on edges");
    }

    [Fact]
    public void APathOnEdgesOfAnExtrusionThatIsNotReadOrLiesAcrossAnotherAxisIsRefused()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var other = records.EdgeCopies.ToDictionary(pair => pair.Key, pair => pair.Value with { ExtrusionId = 51 });

        AssertRefused(records with { EdgeCopies = other }, "unrecognized-reference", "path of 50 on edges");
        AssertRefused(records with { Sweeps = [records.Sweeps![0] with { PathNormal = [0, 0, 1] }] }, "unrecognized-reference", "path of 50 on edges");
    }

    [Fact]
    public void TwoCopiesOfOneEdgeAreRefused()
    {
        var copies = SyntheticCapPath.Records(true, false, 0.5).EdgeCopies.Values.ToList();
        copies[1] = copies[1] with { SourceLine = copies[0].SourceLine };

        Assert.Equal("an edge picked twice", Why(copies));
        Assert.Equal("edges of several caps", Why([copies[0], copies[2] with { ExtrusionId = 51 }]));
    }

    [Fact]
    public void WhereTheRecordOfThePathHoldsAPlaneOfTheProfileItIsKnownButNothingElseIsRead()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        Assert.NotNull(Built(records));

        // A plane of the profile that stands on the record of the path through any other field is some other thing.
        AssertRefused(records with
        {
            Referrers = [.. records.Referrers, new(80, "ProfileRefPlane", "ProfileRefPlane.m_otherId", SyntheticCapPath.Record)],
        }, "unrecognized-reference", "ProfileRefPlane 80");

        // Only the plane the profile of that sweep stands on belongs to the record, as a plane of any sketch does to its sketch.
        AssertRefused(records with
        {
            Referrers = [.. records.Referrers, new(99, "ProfileRefPlane", "Path3dMembership.GroupMembership.m_groupId", SyntheticCapPath.Record)],
        }, "unrecognized-reference", "ProfileRefPlane 99");
    }

    // Where a path of picked edges lies is told by the file by the curves of the path, which lie on a plane of a cap.
    [Theory]
    // Start before end, then beyond it: the end cap is the one the end offset is from the plane of the sketch, and the history
    // numbers the cap with the larger offset 0.
    [InlineData(0, 0.5, 0.5, true, 0)]
    [InlineData(0, 0.5, 0, false, 1)]
    [InlineData(0.5, 0, 0, true, 1)]
    [InlineData(0.5, 0, 0.5, false, 0)]
    public void ThePlaneTheCurvesLieOnTellsTheCap(double start, double end, double at, bool atEnd, int cap)
    {
        var extrusion = SyntheticCapPath.Extrusion(start, end, cap);
        var lines = SyntheticCapPath.Profile;

        var (line, copy) = FamilyCapEdge.Pick(extrusion, 20, lines, -1, 59, 157, At(Start[0], at), At(End[0], at), out string? why)!.Value;

        Assert.Null(why);
        Assert.Equal(atEnd, copy.EndCap);
        Assert.Equal(161, copy.SourceLine);
        Assert.Equal(extrusion.Id, copy.ExtrusionId);
        Assert.Equal(157, line.Member);
        Assert.Equal(-1, line.Id);
        // The line is the line of the profile where the cap is, and no other line has its place.
        Assert.Equal(new[] { -1.0, at, 0 }, line.Start);
        Assert.Equal(new[] { -1.0, at, 2 }, line.End);
    }

    [Fact]
    public void TheCapsAreOnTheSideTheNormalOfTheExtrusionPointsTo()
    {
        var extrusion = SyntheticCapPath.Extrusion(0, 0.5, 0) with { PlaneNormal = [0, -1, 0] };

        var (_, copy) = FamilyCapEdge.Pick(extrusion, 20, SyntheticCapPath.Profile, -1, 59, 157, At(Start[0], -0.5), At(End[0], -0.5), out _)!.Value;
        Assert.True(copy.EndCap);
        Assert.Equal(new[] { 0.0, -0.5, 0 }, FamilyCapEdge.CapOrigin(extrusion, true));
        Assert.Equal(new[] { 0.0, 0, 0 }, FamilyCapEdge.CapOrigin(extrusion, false));
    }

    [Theory]
    [InlineData(0.25, 0.25, "neither cap")] // between the caps
    [InlineData(0, 0.5, "neither cap")] // one end on a cap, the other across the extrusion
    [InlineData(2, 2, "neither cap")]
    public void ACurveOnNeitherCapIsRefused(double from, double to, string why)
    {
        var extrusion = SyntheticCapPath.Extrusion(0, 0.5, 0);

        Assert.Null(FamilyCapEdge.Pick(extrusion, 20, SyntheticCapPath.Profile, -1, 59, 157, At(Start[0], from), At(End[0], to), out string? refused));
        Assert.Contains(why, refused);
    }

    // The caps of the history: the number 0 is the cap with the larger offset, whichever of them is the start. A curve whose edge
    // says the other is not where the file says it is.
    [Theory]
    [InlineData(0, 0.5, 0.5, 1)]
    [InlineData(0, 0.5, 0, 0)]
    [InlineData(0.5, 0, 0, 0)]
    [InlineData(0.5, 0, 0.5, 1)]
    public void ACurveWhoseEdgeNumbersTheOtherCapIsRefused(double start, double end, double at, int cap)
    {
        var extrusion = SyntheticCapPath.Extrusion(start, end, cap);

        Assert.Null(FamilyCapEdge.Pick(extrusion, 20, SyntheticCapPath.Profile, -1, 59, 157, At(Start[0], at), At(End[0], at), out string? why));
        Assert.Contains("which the history numbers", why);
    }

    [Fact]
    public void ACurveOnBothCapsOfAnExtrusionWithoutDepthIsRefused()
    {
        var extrusion = SyntheticCapPath.Extrusion(0.5, 0.5, 0);

        Assert.Null(FamilyCapEdge.Pick(extrusion, 20, SyntheticCapPath.Profile, -1, 59, 157, At(Start[0], 0.5), At(End[0], 0.5), out string? why));
        Assert.Contains("both caps", why);
    }

    [Fact]
    public void AnEdgeThatIsNotAnEdgeOfAStraightProfileCurveOnACapIsRefused()
    {
        var extrusion = SyntheticCapPath.Extrusion(0, 0.5, 0);
        var curve = At(Start[0], 0.5);
        var other = At(End[0], 0.5);
        string? Refused(FamilyExtrusionRecord record, int edge, IReadOnlyList<FamilySketchLine>? lines = null)
        {
            Assert.Null(FamilyCapEdge.Pick(record, edge, lines ?? SyntheticCapPath.Profile, -1, 59, 157, curve, other, out string? why));
            return why;
        }

        // An edge the history does not have, a side edge, an edge of another kind and a curve the extrusion does not have.
        Assert.Contains("no edge of a profile curve on a cap", Refused(extrusion, 99));
        Assert.Contains("no edge of a profile curve on a cap", Refused(extrusion with { EdgeHistory = new Dictionary<int, int[]> { [20] = [2, 0, 1] } }, 20));
        Assert.Contains("no edge of a profile curve on a cap", Refused(extrusion with { EdgeHistory = new Dictionary<int, int[]> { [20] = [1, 0, 2] } }, 20));
        Assert.Contains("no edge of a profile curve on a cap", Refused(extrusion with { EdgeHistory = new Dictionary<int, int[]> { [20] = [1, 9, 0] } }, 20));
        Assert.Contains("no edge of a profile curve on a cap", Refused(extrusion with { Blend = new(160, false, false) }, 20));
        // A curve that is no line and no arc is no curve to move, and neither is one that says it is a line and has an arc.
        var arc = new FamilyArc([-1, 0, 1], [0, 0, 1], [1, 0, 0], 1, 0, Math.PI);
        var ellipse = new FamilyEllipse([-1, 0, 1], [0, 0, 1], [1, 0, 0], 1, 2, 0, Math.PI);
        Assert.Contains("no line or arc", Refused(extrusion, 20, [.. SyntheticCapPath.Profile.Select(line => line.Id == 161 ? line with { Ellipse = ellipse, IsStraight = false } : line)]));
        Assert.Contains("no line or arc", Refused(extrusion, 20, [.. SyntheticCapPath.Profile.Select(line => line.Id == 161 ? line with { Arc = arc } : line)]));
        Assert.Contains("no line or arc", Refused(extrusion, 20, [.. SyntheticCapPath.Profile.Where(line => line.Id != 161)]));
        // An extrusion along no axis has no cap that a coordinate tells.
        Assert.Contains("not along an axis", Refused(extrusion with { PlaneNormal = [0, 0.6, 0.8] }, 20));
    }

    [Fact]
    public void AnArcOfTheProfileIsPickedAsAnArcMovedToTheCap()
    {
        var extrusion = SyntheticCapPath.Extrusion(0, 0.5, 0);
        var arc = new FamilyArc([-1, 0, 1], [0, 0, 1], [1, 0, 0], 1, 0, Math.PI);
        var lines = SyntheticCapPath.Profile.Select(line => line.Id == 161 ? line with { Arc = arc, IsStraight = false } : line).ToList();

        var (copy, edge) = FamilyCapEdge.Pick(extrusion, 20, lines, -1, 59, 157, At(Start[0], 0.5), At(End[0], 0.5), out _)!.Value;

        Assert.NotNull(copy.Arc);
        Assert.False(copy.IsStraight);
        Assert.Equal(161, edge.SourceLine);
        // The centre is on the cap with the ends.
        Assert.Equal(copy.Start[1], copy.Arc!.Center[1], 1e-9);
    }

    [Fact]
    public void ThePathJoinsWhereTheLinesItIsPickedFromDo()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var path = records.Sweeps![0].Path;

        var joins = FamilyCapEdge.Joins(path, false, records.EdgeCopies, SyntheticCapPath.ProfileJoints, out string? why)!;

        Assert.Null(why);
        Assert.Equal(new[] { new FamilySketchJoint(path[0].LineId, 1, path[1].LineId, 0), new FamilySketchJoint(path[1].LineId, 1, path[2].LineId, 0) }, joins);
    }

    [Fact]
    public void ACurveOfThePathThatIsRunBackwardsJoinsAtItsOtherEnd()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var path = records.Sweeps![0].Path;
        // The path runs the second line from its end to its start: the lines meet where the file joins their other ends.
        FamilyProfileCurve[] backwards = [path[0], path[1] with { Reversed = true }];
        FamilySketchJoint[] joints = [new(161, 1, 162, 1)];

        var joins = FamilyCapEdge.Joins(backwards, false, records.EdgeCopies, joints, out _)!;

        Assert.Equal(new[] { new FamilySketchJoint(path[0].LineId, 1, path[1].LineId, 1) }, joins);
    }

    [Fact]
    public void ALineThatTheFileDoesNotJoinToTheNextIsRefused()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var path = records.Sweeps![0].Path;

        // Two lines that meet and are not joined, a join that lies on the line, and a join of other ends.
        foreach (var joints in new FamilySketchJoint[][]
        {
            [], [new(161, 1, 162, -1)], [new(161, 0, 162, 0)], [new(161, 1, 163, 0)],
        })
        {
            Assert.Null(FamilyCapEdge.Joins([.. path.Take(2)], false, records.EdgeCopies, joints, out string? why));
            Assert.Contains("are not joined", why);
        }
    }

    [Fact]
    public void AClosedPathJoinsItsLastLineToItsFirst()
    {
        var records = SyntheticCapPath.Records(true, false, 0.5);
        var path = records.Sweeps![0].Path;
        var copies = new Dictionary<int, FamilyEdgeCopy>(records.EdgeCopies);
        copies.Add(-4, new(SyntheticCapPath.ExtrusionId, true, 164));
        FamilyProfileCurve[] closed = [.. path, new(-4, false)];

        var joints = SyntheticCapPath.ProfileJoints;
        var joins = FamilyCapEdge.Joins(closed, true, copies, joints, out _)!;
        Assert.Equal(4, joins.Count);
        Assert.Equal(new FamilySketchJoint(-4, 1, path[0].LineId, 0), joins[^1]);
        Assert.Null(FamilyCapEdge.Joins(closed, true, copies, [.. joints.Where(joint => joint.LineId != 164)], out _));
    }

    // The path goes round a side face: up the edge of the start cap, along a side edge, down the edge of the end cap and back.
    [Theory]
    [InlineData(-1, 1, 2)]
    [InlineData(-2, 3, 4)]
    [InlineData(-0.5, 0.75, 1.5)]
    public void APathRoundASideFaceFollowsTheCapsAndTheProfile(double start, double end, double height)
    {
        var faces = Faces(SyntheticFacePath.Records(), (Width, 2), (Height, height), (Depth, 0.3),
            (SyntheticFacePath.From, start), (SyntheticFacePath.To, end));

        var all = faces.SelectMany(face => face.OuterVertices!).ToList();
        Assert.Equal(start - 0.1, all.Min(corner => corner[0]), 1e-9);
        Assert.Equal(end + 0.1, all.Max(corner => corner[0]), 1e-9);
        Assert.Equal(-0.1, all.Min(corner => corner[2]), 1e-9);
        Assert.Equal(height + 0.1, all.Max(corner => corner[2]), 1e-9);
        Assert.Equal(0.25, all.Max(corner => corner[1]) - all.Min(corner => corner[1]), 1e-9);
        Assert.Equal(0.4 * 0.25 * 2 * (end - start - 0.2 + height - 0.2), Volume(faces), 1e-9);
    }

    [Fact]
    public void ATypeThatSwapsTheCapsUnderASidePathIsRefused()
    {
        var records = SyntheticFacePath.Records();

        (long, double)[] swapped = [(Width, 2), (Height, 2), (Depth, 0.3), (SyntheticFacePath.From, 1), (SyntheticFacePath.To, -1)];

        Assert.Equal("degenerate-geometry", Compute(records, swapped).Refusal!.Code);
        // Not only the extrusion refuses it: the sweep does when the extrusion is not drawn, whichever edge its path starts with.
        foreach (var sweeping in new[] { records, SyntheticFacePath.Records(2) })
            Assert.Equal("degenerate-geometry", Check(Built(sweeping) with { Extrusions = [] }, swapped)!.Code);
    }

    // With one side of the rectangle left out, the ends of the path are those of side edges or of cap edges, which alone place them.
    [Theory]
    [InlineData(2, -2.1, 3)] // ends in two side edges, at the end cap left out
    [InlineData(3, -2.1, 3.1)] // ends in two cap edges, at the bottom side left out
    public void AnOpenPathRoundASideFaceRunsFromCapToCap(int leftOut, double low, double high)
    {
        var faces = Faces(SyntheticFacePath.Records(leftOut), (Width, 2), (Height, 4), (Depth, 0.3),
            (SyntheticFacePath.From, -2), (SyntheticFacePath.To, 3));

        var all = faces.SelectMany(face => face.OuterVertices!).ToList();
        Assert.Equal(low, all.Min(corner => corner[0]), 1e-9);
        Assert.Equal(high, all.Max(corner => corner[0]), 1e-9);
        Assert.Equal(4.1, all.Max(corner => corner[2]), 1e-9);
    }

    [Fact]
    public void SideEdgesOfAnExtrusionThatIsNotReadOrAcrossThePathAreRefused()
    {
        var records = SyntheticFacePath.Records();

        AssertRefused(records with { SideEdges = records.SideEdges.ToDictionary(pair => pair.Key, pair => pair.Value with { ExtrusionId = 51 }) },
            "unrecognized-reference", "path of 50 on side edges");
        // A path across the axis of the extrusion lies on no side face of it.
        AssertRefused(records with { Sweeps = [records.Sweeps![0] with { PathNormal = [1, 0, 0] }] },
            "unrecognized-reference", "path of 50 on side edges");
    }

    [Theory]
    [InlineData(0, 0, -1, 1, null)]
    [InlineData(0, 0, 1, -1, null)] // run from the end cap
    [InlineData(0, 1, -1, 1, "not at the corner")]
    [InlineData(-1, 0, -1, 1, "not at the corner")] // the other side of the profile
    [InlineData(0, 0, -1, 0.5, "from cap to cap")]
    [InlineData(0, 0, 1, 1, "from cap to cap")]
    public void ASideEdgeIsAtTheCornerOfItsSidesFromCapToCap(double y, double z, double from, double to, string? why)
    {
        var picked = FamilyCapEdge.PickSide(SyntheticFacePath.Extrusion, 30, SyntheticFacePath.Profile, SyntheticFacePath.ProfileJoints,
            -1, 59, 157, [from, y, z], [to, y, z], out string? refused);

        if (why == null) Assert.Equal(new FamilySideEdge(150, 164, 1, from > to), picked!.Value.Edge);
        else Assert.Contains(why, refused);
    }

    [Fact]
    public void SidesThatAreNotJoinedOrNotStraightHaveNoEdge()
    {
        Assert.Null(FamilyCapEdge.PickSide(SyntheticFacePath.Extrusion, 30, SyntheticFacePath.Profile, [],
            -1, 59, 157, [-1, 0, 0], [1, 0, 0], out _));
        // An edge the history gives to a cap, and sides of which one is an arc.
        Assert.Null(FamilyCapEdge.PickSide(SyntheticFacePath.Extrusion, 20, SyntheticFacePath.Profile, SyntheticFacePath.ProfileJoints,
            -1, 59, 157, [-1, 0, 0], [1, 0, 0], out _));
        List<FamilySketchLine> bent = [.. SyntheticFacePath.Profile];
        bent[3] = bent[3] with { IsStraight = false };
        Assert.Null(FamilyCapEdge.PickSide(SyntheticFacePath.Extrusion, 30, bent, SyntheticFacePath.ProfileJoints,
            -1, 59, 157, [-1, 0, 0], [1, 0, 0], out _));
    }

    [Fact]
    public void EdgesThatDoNotShareACornerGoRoundNoFace()
    {
        var records = SyntheticFacePath.Records();
        var path = records.Sweeps![0].Path;

        Assert.True(FamilyCapEdge.FaceCorners(path, true, records.EdgeCopies, records.SideEdges, SyntheticFacePath.ProfileJoints));
        var (id, side) = records.SideEdges.First();
        Assert.False(FamilyCapEdge.FaceCorners(path, true, records.EdgeCopies,
            new Dictionary<int, FamilySideEdge>(records.SideEdges) { [id] = side with { Backward = !side.Backward } }, SyntheticFacePath.ProfileJoints));
    }

    private static string? Why(IEnumerable<FamilyEdgeCopy> copies)
    {
        Assert.Null(FamilyCapEdge.OneCap(copies, out string? why));
        return why;
    }
}

/// <summary>The sweep of <see cref="SyntheticSweep.Pi"/> along the edges of one cap of an extrusion whose profile is the three sides
/// of its path and a fourth: its sides are held to the planes the width and the height set apart, and its cap is where the parameter
/// <see cref="Distance"/> puts it.</summary>
internal static class SyntheticCapPath
{
    public const int ExtrusionId = 150, Sketch = 160, Record = 59, FirstMember = 157;
    public const long Distance = 200;

    private static readonly double[][] Starts = [[-1, 0, 0], [-1, 0, 2], [1, 0, 2], [1, 0, 0]];
    private static readonly double[][] Ends = [[-1, 0, 2], [1, 0, 2], [1, 0, 0], [-1, 0, 0]];

    /// <summary>The four lines of the profile of the extrusion, a rectangle up the left side, along the top, down the right side and
    /// back along the bottom, in the plane the sketch is on.</summary>
    public static IReadOnlyList<FamilySketchLine> Profile { get; } =
        [.. Enumerable.Range(0, 4).Select(i => new FamilySketchLine(161 + i, Sketch, true, Starts[i], Ends[i]))];

    public static IReadOnlyList<FamilySketchJoint> ProfileJoints { get; } =
        [new(161, 1, 162, 0), new(162, 1, 163, 0), new(163, 1, 164, 0), new(164, 1, 161, 0)];

    /// <summary>The extrusion with the given offsets of its start and of its end, from the plane at the centre. The history of its
    /// edges has an edge (20 to 23) for each line of the profile, on the cap of the number <paramref name="cap"/> (0 for the one with
    /// the larger offset).</summary>
    public static FamilyExtrusionRecord Extrusion(double start, double end, int cap) => new(ExtrusionId, Sketch, start, end, [0, 0, 0], [0, 1, 0],
        new(4, -1, -1), [[0, 1, 2, 3]],
        new Dictionary<int, FamilyProfileCurve> { [0] = new(161, false), [1] = new(162, false), [2] = new(163, false), [3] = new(164, false) },
        new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1], [4] = [3, 2], [5] = [3, 3] },
        new Dictionary<int, int[]> { [20] = [1, 0, cap], [21] = [1, 1, cap], [22] = [1, 2, cap], [23] = [1, 3, cap] },
        new Dictionary<int, int>());

    private static double[] Raised(double[] point, double by) => [point[0], point[1] + by, point[2]];

    /// <summary>The sweep of Pi with its path picked from the edges of the first three lines of the profile on the end cap
    /// (<paramref name="endCap"/>) or the start cap. The offset of that cap is the parameter <see cref="Distance"/>, which has
    /// <paramref name="value"/> in the type the family is saved at. The other cap is at 0.5 from the plane or at it: by default the
    /// start is at the plane and the end 0.5 from it; with <paramref name="startBeyondEnd"/> the start is 0.5 from it and the end at it.
    /// The three copies have the ids -1, -2 and -3, or <paramref name="copyIds"/>.</summary>
    public static FamilyRecords Records(bool endCap, bool startBeyondEnd, double value, IReadOnlyList<int>? copyIds = null)
    {
        double start = startBeyondEnd ? 0.5 : 0, end = startBeyondEnd ? 0 : 0.5;
        if (endCap) end = value;
        else start = value;
        // The history numbers the cap with the larger offset 0.
        var extrusion = Extrusion(start, end, (endCap ? end > start : start > end) ? 0 : 1);
        var pi = SyntheticSweep.Pi();
        var sweep = pi.Sweeps![0];
        double cap = endCap ? end : start;

        // What the file keeps of the path: a curve for each of the first three lines, as the lines are where the cap is.
        var copies = new Dictionary<int, FamilyEdgeCopy>();
        var lines = new List<FamilySketchLine>();
        for (int i = 0; i < 3; i++)
        {
            var (line, copy) = FamilyCapEdge.Pick(extrusion, 20 + i, Profile, copyIds?[i] ?? -1 - i, Record, FirstMember + i,
                [Starts[i][0], cap, Starts[i][2]], [Ends[i][0], cap, Ends[i][2]], out string? why)!.Value;
            Assert.Null(why);
            lines.Add(line);
            copies.Add(line.Id, copy);
            Assert.Equal(endCap, copy.EndCap);
        }
        FamilyProfileCurve[] path = [.. lines.Select(line => new FamilyProfileCurve(line.Id, false))];
        int Copy(int original) => lines[original - 61].Id;
        var joints = FamilyCapEdge.Joins(path, false, copies, ProfileJoints, out string? apart)!;
        Assert.Null(apart);

        return pi with
        {
            // The profile stands on the path: the file stores where it is, in the plane of the cap.
            Lines = [.. pi.Lines.Where(line => line.SketchId != 60).Select(line => line with { Start = Raised(line.Start, cap), End = Raised(line.End, cap) }),
                .. Profile, .. lines],
            Joints = [.. pi.Joints.Where(joint => joint.LineId > 70), .. ProfileJoints, .. joints],
            Constraints = [.. pi.Constraints.Where(constraint => constraint.SketchId != 60), new(Sketch, "VarSketchPPConstrObj"),
                new(Sketch, "VarSketchHorVerConstrObj")],
            Dimensions =
            [
                // The sides of the profile are held to the planes the path of Pi is aligned to.
                .. pi.Dimensions.Where(dimension => dimension.Id is not (>= 30 and <= 34)),
                SyntheticFamily.Alignment(130, 0, (2, 0, -1), (161, 0, -1)), SyntheticFamily.Alignment(131, 0, (3, 0, -1), (163, 0, -1)),
                SyntheticFamily.Alignment(132, 2, (8, 0, -1), (162, 0, -1)), SyntheticFamily.Alignment(133, 2, (7, 0, -1), (164, 0, -1)),
            ],
            Extrusions = [extrusion],
            Associations = [new(ExtrusionId, (long)(endCap ? BuiltInParameter.EXTRUSION_END_PARAM : BuiltInParameter.EXTRUSION_START_PARAM), Distance)],
            Referrers =
            [
                .. pi.Referrers.Where(referrer => referrer.Field is not ("SweepElem.m_pathSketchId" or "ProfileRefPlane.m_curveElemId")
                    && referrer.RecordId is not (60 or 61) && referrer.TargetId != 60),
                new(ExtrusionId, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", Sketch),
                new(161, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 162), new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 161),
                // The record of the path holds the plane the profile stands on and the members, which name the extrusion their edges
                // are of; the plane of the profile stands on the first member and belongs to the record, as to a sketch.
                new(Sweep, "SweepElem", "SweepElem.m_path3dId", Record), new(Record, "Path3d", "SketchBase.m_userId", Sweep),
                new(Record, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 80),
                new(FirstMember, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", ExtrusionId),
                new(FirstMember, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", Record),
                new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", FirstMember),
                new(80, "ProfileRefPlane", "Path3dMembership.GroupMembership.m_groupId", Record),
            ],
            EdgeCopies = copies,
            Sweeps = [sweep with
            {
                PathSketchId = Record, PathOrigin = [0, cap, 0], PathHost = null, Path = path, ProfileLine = lines[0].Id,
                ProfileOrigin = Raised(sweep.ProfileOrigin, cap),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { Origin = Raised(plane.Origin, cap) })],
                SideFaces = sweep.SideFaces.ToDictionary(side => side.Key, side => side.Value with { PathLine = Copy(side.Value.PathLine) }),
            }],
        };
    }
}

/// <summary>The sweep of <see cref="SyntheticSweep.Frame"/> round the side face at y = 0 of an extrusion along X: two sides of its
/// path are edges of the caps, at <see cref="From"/> and <see cref="To"/>, and two are edges between sides.</summary>
internal static class SyntheticFacePath
{
    public const long From = 201, To = 202;
    private const int ExtrusionId = 150, ProfileSketch = 160, Record = 59, FirstMember = 157;

    private static readonly double[][] Corners = [[0, 0, 0], [0, 0, 2], [0, -1, 2], [0, -1, 0]];

    public static IReadOnlyList<FamilySketchLine> Profile { get; } =
        [.. Enumerable.Range(0, 4).Select(i => new FamilySketchLine(161 + i, ProfileSketch, true, Corners[i], Corners[(i + 1) % 4]))];

    public static IReadOnlyList<FamilySketchJoint> ProfileJoints { get; } =
        [new(161, 1, 162, 0), new(162, 1, 163, 0), new(163, 1, 164, 0), new(164, 1, 161, 0)];

    // Edges 20 and 21 are those of the first line on the end and the start cap, 30 and 31 the side edges at its two ends.
    public static FamilyExtrusionRecord Extrusion { get; } = new(ExtrusionId, ProfileSketch, -1, 1, [0, 0, 0], [1, 0, 0],
        new(1, -1, -1), [[0, 1, 2, 3]],
        new Dictionary<int, FamilyProfileCurve> { [0] = new(161, false), [1] = new(162, false), [2] = new(163, false), [3] = new(164, false) },
        new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1], [4] = [3, 2], [5] = [3, 3] },
        new Dictionary<int, int[]> { [20] = [1, 0, 0], [21] = [1, 0, 1], [30] = [2, 3, 0], [31] = [2, 0, 1] },
        new Dictionary<int, int>());

    public static FamilyRecords Records(int? leftOut = null)
    {
        var frame = SyntheticSweep.Frame();
        var sweep = frame.Sweeps![0];
        var copies = new Dictionary<int, FamilyEdgeCopy>();
        var sides = new Dictionary<int, FamilySideEdge>();
        var lines = new List<FamilySketchLine>();
        // The four lines of the path of the frame, in their order.
        foreach (var (edge, drawn) in new[] { 21, 31, 20, 30 }.Zip(frame.Lines.Where(line => line.SketchId == 60).OrderBy(line => line.Id)))
        {
            int id = -1 - lines.Count, member = FirstMember + lines.Count;
            string? why;
            if (edge < 30)
            {
                var (line, copy) = FamilyCapEdge.Pick(Extrusion, edge, Profile, id, Record, member, drawn.Start, drawn.End, out why)!.Value;
                lines.Add(line);
                copies.Add(id, copy);
            }
            else
            {
                var (line, side) = FamilyCapEdge.PickSide(Extrusion, edge, Profile, ProfileJoints, id, Record, member, drawn.Start, drawn.End, out why)!.Value;
                lines.Add(line);
                sides.Add(id, side);
            }
            Assert.Null(why);
        }
        // A copy of a cap edge runs as its line of the profile does, which the edge of the end cap runs against.
        FamilyProfileCurve[] path = [.. lines.Select((line, i) => new FamilyProfileCurve(line.Id, i == 2))];

        var sideFaces = sweep.SideFaces.ToDictionary(face => face.Key,
            face => face.Value with { PathLine = lines[face.Value.PathLine - 61].Id });
        bool open = leftOut != null;
        if (leftOut is int gone)
        {
            // The path starts after the line left out, and keeps the profile on a line of it.
            int id = lines[gone].Id;
            sideFaces = sideFaces.Where(face => face.Value.PathLine != id).ToDictionary();
            copies.Remove(id);
            sides.Remove(id);
            lines.RemoveAt(gone);
            path = [.. path.Skip(gone + 1), .. path.Take(gone)];
        }

        return frame with
        {
            Lines = [.. frame.Lines.Where(line => line.SketchId != 60), .. Profile, .. lines],
            Joints = [.. frame.Joints.Where(joint => joint.LineId > 70), .. ProfileJoints, .. FamilyPickedPath.Joins(path, !open)],
            Constraints = [.. frame.Constraints.Where(constraint => constraint.SketchId != 60), new(ProfileSketch, "VarSketchPPConstrObj"),
                new(ProfileSketch, "VarSketchHorVerConstrObj")],
            Dimensions =
            [
                .. frame.Dimensions.Where(dimension => dimension.Id is not (>= 30 and <= 33)),
                SyntheticFamily.Alignment(130, 1, (4, 0, -1), (161, 0, -1)),
                SyntheticFamily.Linear(131, 1, 12, [(163, 0, -1), (4, 0, -1)], [1], [-1], [1]),
                SyntheticFamily.Alignment(132, 2, (8, 0, -1), (162, 0, -1)), SyntheticFamily.Alignment(133, 2, (7, 0, -1), (164, 0, -1)),
            ],
            Extrusions = [Extrusion],
            Associations = [new(ExtrusionId, (long)BuiltInParameter.EXTRUSION_START_PARAM, From),
                new(ExtrusionId, (long)BuiltInParameter.EXTRUSION_END_PARAM, To)],
            Referrers =
            [
                .. frame.Referrers.Where(referrer => referrer.Field is not ("SweepElem.m_pathSketchId" or "ProfileRefPlane.m_curveElemId")
                    && referrer.RecordId is not (60 or 61) && referrer.TargetId != 60),
                new(ExtrusionId, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", ProfileSketch),
                new(161, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 162),
                new(ProfileSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 161),
                new(Sweep, "SweepElem", "SweepElem.m_path3dId", Record), new(Record, "Path3d", "SketchBase.m_userId", Sweep),
                new(Record, "Path3d", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 80),
                new(FirstMember, "CurveElem", "EdgeRefCurveData.GeomRef.m_elemId", ExtrusionId),
                new(FirstMember, "CurveElem", "Path3dMembership.GroupMembership.m_groupId", Record),
                new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", FirstMember),
                new(80, "ProfileRefPlane", "Path3dMembership.GroupMembership.m_groupId", Record),
            ],
            EdgeCopies = copies,
            SideEdges = sides,
            Sweeps = [sweep with
            {
                PathSketchId = Record, PathHost = null, Path = path, Closed = !open, ProfileLine = lines[0].Id,
                SideFaces = sideFaces,
            }],
        };
    }
}
