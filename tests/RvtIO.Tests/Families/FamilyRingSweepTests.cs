using RvtIO.Families;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

// A profile swept once round a circle, in a plane across an axis of the circle's plane that holds the axis, is the revolution of
// that profile about the axis.
public class FamilyRingSweepTests
{
    private const double Section = 0.3 * 0.25;

    /// <summary>The sweep of <see cref="Pi"/> along the closed circle 61 about the origin, in the plane across y: its diameter is
    /// the parameter <see cref="Width"/>, and the profile (lines 71 to 74) stands at the point of the circle on the negative x
    /// side, drawn from three planes through that point, so it is 0.1 outside that point and 0.2 inside it.</summary>
    internal static FamilyRecords Ring(Func<FamilySketchLine, FamilySketchLine>? circle = null)
    {
        var records = Pi();
        var sweep = records.Sweeps![0];
        double[] west = [-1, 0, 0];
        var path = new FamilySketchLine(61, 60, false, west, west, new FamilyArc([0, 0, 0], [1, 0, 0], [0, 0, 1], 1, Math.PI, Math.PI));
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id > 69), circle?.Invoke(path) ?? path],
            Joints = [.. records.Joints.Where(joint => joint.LineId > 69)],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id > 80),
                SyntheticFamily.Alignment(34, 0, (1, 0, -1), (61, 1, -1)), SyntheticFamily.Alignment(35, 2, (7, 0, -1), (61, 1, -1)),
            ],
            RadialDimensions = [new(91, new(61, 0, -1), Width, 2, 12, 0, false, 9)],
            Referrers = [.. records.Referrers.Where(referrer => referrer.RecordId != 61), new(91, "RadialDim", "ArcRef.GeomRef.m_elemId", 61)],
            Sweeps = [sweep with { Path = [new(61, false)], Closed = true, SideFaces = new Dictionary<int, FamilySideFace>() }],
        };
    }

    /// <summary>The ring with its circle drawn as two half arcs: 61 from the west to the east, 62 back.</summary>
    private static FamilyRecords Halves(int? circleId)
    {
        var records = Ring();
        double[] west = [-1, 0, 0], east = [1, 0, 0];
        FamilySketchLine Half(int id, double[] from, double[] to, double start) => new(id, 60, false, from, to,
            new FamilyArc([0, 0, 0], [1, 0, 0], [0, 0, 1], 1, start, start + Math.PI), circleId);
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id != 61), Half(61, west, east, Math.PI), Half(62, east, west, 0)],
            Joints = [.. records.Joints, new(61, 1, 62, 0), new(62, 1, 61, 0)],
            Sweeps = [records.Sweeps![0] with { Path = [new(61, false), new(62, false)] }],
        };
    }

    private static FamilyRecords WithSweep(Func<FamilySweepRecord, FamilySweepRecord> change)
    {
        var records = Ring();
        return records with { Sweeps = [change(records.Sweeps![0])] };
    }

    private static FamilyRecords Changed(FamilyRecords records, int dimension, Func<FamilyDimensionRecord, FamilyDimensionRecord> change) =>
        records with { Dimensions = [.. records.Dimensions.Select(d => d.Id == dimension ? change(d) : d)] };

    private static double Turned(FamilyRecords records, double width)
    {
        var model = Built(records);
        Assert.Empty(model.Sweeps);
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = width, [Depth] = 0.2 });
        Assert.Null(solution.Refusal);
        var faces = FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), solution.Positions!, _ => 0, 720);
        return Math.Abs(Volume(faces));
    }

    [Fact]
    public void ASweepRoundACircleIsTheRevolutionOfItsProfile()
    {
        // Pappus: the section times the way its middle goes round, which is 0.95 from the axis.
        Assert.Equal(Section * 2 * Math.PI * 0.95, Turned(Ring(), 2), 1e-3);
    }

    [Fact]
    public void TheProfileGoesWithTheRadiusOfTheCircleInEveryType()
    {
        // The point the profile stands at is a radius from the centre: 1.5 from the axis, so the middle of the section 1.45.
        Assert.Equal(Section * 2 * Math.PI * 1.45, Turned(Ring(), 3), 2e-3);
    }

    [Fact]
    public void AProfileOnTheOtherSideOfTheAxisIsRefused()
    {
        var records = Ring();
        // The profile planes through the point at the middle of the circle: the profile would stand across the axis.
        records = records with
        {
            Sweeps = [records.Sweeps![0] with { ProfileOrigin = [0, 0, 0], ProfilePlanes = [.. records.Sweeps![0].ProfilePlanes.Select(plane => plane with { Origin = [0, 0, 0] })] }],
        };
        Assert.NotNull(FamilyModelBuilder.Build(records).Refusal);
    }

    // Two arcs drawn one by one have a centre and a radius each: what a dimension gives the one the other does not take, so only
    // the halves of one circle are a ring.
    [Fact]
    public void TwoArcsAreARingOnlyAsHalvesOfOneCircle()
    {
        Assert.Contains("path of", FamilyModelBuilder.Build(Halves(null)).Refusal?.Detail);
        Assert.Equal(Turned(Ring(), 3), Turned(Halves(61), 3), 9);
    }

    [Fact]
    public void HalvesThatTurnOppositeWaysAreNoRing()
    {
        var records = Halves(61);
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == 62 ? line with { Arc = line.Arc! with { YAxis = [0, 0, -1] } } : line)],
        };
        Assert.Contains("path of", FamilyModelBuilder.Build(records).Refusal?.Detail);
    }

    // Halves of one circle by their number that have two radii, or that the file does not join at both ends, run round no circle.
    [Theory]
    [InlineData(1.5, 2)]
    [InlineData(1, 1)]
    [InlineData(1, 0)]
    public void HalvesThatDoNotMeetInOneCircleAreNoRing(double radius, int joined)
    {
        var records = Halves(61);
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == 62 ? line with { Arc = line.Arc! with { Radius = radius } } : line)],
            Joints = [.. records.Joints.Where(joint => joint.LineId > 69), .. records.Joints.Where(joint => joint.LineId is 61 or 62).Take(joined)],
        };
        Assert.Contains("path of", FamilyModelBuilder.Build(records).Refusal?.Detail);
    }

    // A circle one half of which is a copy of an edge and the other is drawn lies on no one cap.
    [Fact]
    public void ARingPartlyPickedFromEdgesIsRefused()
    {
        var records = OnCap();
        records = records with { EdgeCopies = records.EdgeCopies.Take(1).ToDictionary() };
        Assert.Contains("on edges", FamilyModelBuilder.Build(records).Refusal?.Detail);
    }

    // The plane the profile is drawn in holds the axis of the circle.
    [Fact]
    public void AProfilePlaneBesideTheAxisIsRefused() =>
        Assert.Contains("profile plane of", FamilyModelBuilder.Build(WithSweep(sweep => sweep with { ProfileOrigin = [-1, 0, 0.1] })).Refusal?.Detail);

    // The planes the profile is drawn from say where it stands: a radius from the centre, in the plane of the circle and in one that
    // holds the axis.
    [Theory]
    [InlineData(80)]
    [InlineData(81)]
    [InlineData(82)]
    public void AProfilePlaneOffThePointOfTheCircleIsRefused(int plane)
    {
        var records = WithSweep(sweep => sweep with
        {
            ProfilePlanes = [.. sweep.ProfilePlanes.Select(p => p.ElementId == plane
                ? p with { Origin = [.. p.Origin.Zip(p.Normal, (at, n) => at + n * 0.1)] } : p)],
        });
        Assert.Contains("profile planes of", FamilyModelBuilder.Build(records).Refusal?.Detail);
    }

    // The profile crosses the axis where one of its lines is past it.
    [Fact]
    public void AProfileThatReachesTheAxisIsRefused()
    {
        var records = Ring();
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line with
            {
                Start = line.SketchId == 70 && line.Start[0] == -0.8 ? [0.1, .. line.Start.Skip(1)] : line.Start,
                End = line.SketchId == 70 && line.End[0] == -0.8 ? [0.1, .. line.End.Skip(1)] : line.End,
            })],
        };
        Assert.Contains("profile of", FamilyModelBuilder.Build(records).Refusal?.Detail);
    }

    // An arc of a profile reaches as far as its circle does, whatever its ends are.
    [Fact]
    public void AnArcOfAProfileWhoseCircleReachesTheAxisIsRefused()
    {
        var records = Ring();
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == 72
                ? line with { IsStraight = false, Arc = new FamilyArc([-0.8, 0.125, 0], [1, 0, 0], [0, 1, 0], 0.9, 0, 1) } : line)],
        };
        Assert.Contains("profile of", FamilyModelBuilder.Build(records).Refusal?.Detail);
    }

    [Fact]
    public void AProfileThatIsNoClosedLoopIsRefused()
    {
        var records = Ring();
        var open = records with { Joints = [.. records.Joints.Skip(1)] };
        Assert.Contains("profile of", FamilyModelBuilder.Build(open).Refusal?.Detail);
        Assert.Contains("profile of", FamilyModelBuilder.Build(WithSweep(sweep => sweep with { Loops = [] })).Refusal?.Detail);
    }

    // The ring whose plane is the plane 9, Offset from the plane 4 behind it, and whose profile is held along the axis by
    // <paramref name="relation"/> of its lower line to the plane through its point.
    private static FamilyRecords Raised(FamilyDimensionRecord relation)
    {
        var records = Ring();
        return (records with
        {
            Planes = [.. records.Planes.Select(plane => plane.ElementId == 4 ? plane with { Origin = [0, -1, 0] } : plane),
                new(9, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Sweeps = [records.Sweeps![0] with { PathHost = new(9, -1, -1) }],
        }).Without(84).Add(SyntheticFamily.Linear(40, 1, 8, [(4, 0, -1), (9, 0, -1)], [0], [Offset], [1])).Add(relation);
    }

    // An unlocked alignment of the profile with a plane through its point, or an unlocked length of zero, keeps it on the plane: the
    // profile goes with the ring. Of a length that is not zero, which only shows, that is not known: a type that moves the plane
    // is refused.
    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, true)]
    [InlineData(false, 0.25, false)]
    public void AProfileOnThePlaneThroughItsPointGoesWithTheRing(bool alignment, double length, bool known)
    {
        int line = length == 0 ? 71 : 73;
        var records = Raised(alignment ? SyntheticFamily.Alignment(84, 1, (81, 0, -1), (line, 0, -1)) with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] }
            : SyntheticFamily.Linear(84, 1, 12, [(81, 0, -1), (line, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [length]));
        // The section is a locked length of its own, from its lower line to its upper one.
        records = records.Without(85).Add(SyntheticFamily.Linear(85, 1, 12, [(71, 0, -1), (73, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0.25]));
        var model = Built(records);
        FamilySolution Solved(double offset) =>
            FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 2, [Depth] = 0.2, [Offset] = offset });

        Assert.Null(Solved(1).Refusal);
        var moved = Solved(3);
        Assert.Equal(known ? null : "unverified-anchor", moved.Refusal?.Code);
        if (!known) return;
        var heights = FamilyRevolutionBuilder.Faces(model.Revolutions[0], moved.Positions!, _ => 0, 24).SelectMany(face => face.OuterVertices!).Select(corner => corner[1]).ToList();
        Assert.Equal((2, 2.25), (Math.Round(heights.Min(), 9), Math.Round(heights.Max(), 9)));
    }

    // A round profile whose centre two unlocked lengths of zero keep on the planes through its point goes round with it, though no
    // relation holds the radius of its circle, which stays as saved.
    [Fact]
    public void ARoundProfileKeptAtItsPointGoesWithTheRing()
    {
        const int circle = 71;
        const double radius = 0.1;
        double[] east = [-1 + radius, 0, 0], west = [-1 - radius, 0, 0];
        FamilySketchLine Half(int id, double[] from, double[] to, double start) => new(id, 70, false, from, to,
            new FamilyArc([-1, 0, 0], [1, 0, 0], [0, 1, 0], radius, start, start + Math.PI), circle);
        var ring = Ring().Without(84).Without(85).Without(86).Without(87);
        ring = ring with
        {
            Lines = [ring.Lines.Single(line => line.Id == 61), Half(circle, east, east, 0) with { CircleId = null },
                Half(-1, east, west, 0), Half(-2, west, east, Math.PI)],
            Joints = [new(-1, 1, -2, 0), new(-2, 1, -1, 0)],
            Constraints = [.. ring.Constraints.Where(constraint => constraint.SketchId != 70), new(70, "VarSketchPPConstrObj")],
            Referrers = [.. ring.Referrers.Where(referrer => referrer.RecordId is not (> 70 and < 80))],
            Sweeps = [ring.Sweeps![0] with { Loops = [[new(-1, false), new(-2, false)]] }],
        };
        ring = ring.Add(SyntheticFamily.Linear(84, 1, 28, [(81, 0, -1), (circle, 1, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [0]))
            .Add(SyntheticFamily.Linear(86, 0, 28, [(82, 0, -1), (circle, 1, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [0]));

        Assert.Equal(Math.PI * radius * radius * 2 * Math.PI, Turned(ring, 2), 1e-3);
        Assert.Equal(Math.PI * radius * radius * 2 * Math.PI * 1.5, Turned(ring, 3), 1e-3);
    }

    // A hole of the profile that nothing ties to it along the radius: nothing shows that it goes out with the ring, so a type that
    // gives the ring another radius is refused.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHoleOfTheProfileThatNothingTiesToTheRingIsRefusedWhereTheRadiusChanges(bool tied)
    {
        const int circle = 75;
        double[] east = [-0.9, 0.1, 0], west = [-1, 0.1, 0];
        FamilySketchLine Half(int id, double[] from, double[] to, double start) => new(id, 70, false, from, to,
            new FamilyArc([-0.95, 0.1, 0], [1, 0, 0], [0, 1, 0], 0.05, start, start + Math.PI), circle);
        var ring = Ring();
        ring = (ring with
        {
            Lines = [.. ring.Lines, Half(circle, east, east, 0) with { CircleId = null }, Half(-1, east, west, 0), Half(-2, west, east, Math.PI)],
            Joints = [.. ring.Joints, new(-1, 1, -2, 0), new(-2, 1, -1, 0)],
            Constraints = [.. ring.Constraints, new(70, "VarSketchPPConstrObj")],
            Sweeps = [ring.Sweeps![0] with { Loops = [.. ring.Sweeps[0].Loops, [new(-1, false), new(-2, false)]] }],
        }).Add(SyntheticFamily.Linear(88, 1, 28, [(81, 0, -1), (circle, 1, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0.1]));
        if (tied) ring = ring.Add(SyntheticFamily.Linear(89, 0, 28, [(82, 0, -1), (circle, 1, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0.05]));
        var model = Built(ring);
        string? Refusal(double width) =>
            FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = width, [Depth] = 0.2 }).Refusal?.Code;

        Assert.Null(Refusal(2));
        Assert.Equal(tied ? null : "unverified-anchor", Refusal(3));
    }

    // The profile is carried with its ring: an unlocked length to it from a plane that stays holds nothing.
    [Fact]
    public void AnUnlockedLengthToTheProfileFromElsewhereDoesNotHoldIt()
    {
        var shown = Ring().Add(SyntheticFamily.Linear(88, 0, 12, [(1, 0, -1), (74, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [1.1]));

        Assert.Equal(Turned(Ring(), 3), Turned(shown, 3), 9);
        // Nor does it place a side of the profile that nothing else does.
        Assert.NotNull(FamilySolver.Solve(Built(shown.Without(86)), new Dictionary<long, double> { [Width] = 3, [Depth] = 0.2 }).Refusal);
    }

    // Nothing holds the profile to the planes across the outward axis: it stands where the file has it, and a type that moves the
    // point is refused.
    [Fact]
    public void AProfileThatNothingCarriesIsRefusedWhereItsPointMoves()
    {
        var records = Ring().Without(86).Without(87)
            .Add(SyntheticFamily.Linear(88, 0, 12, [(1, 0, -1), (74, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [1.1]))
            .Add(SyntheticFamily.Linear(89, 0, 8, [(74, 0, -1), (72, 0, -1)], [0], [Depth], [0.3]));
        var model = Built(records);
        RvtFamilyRefusal? Refused(double width) =>
            FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = width, [Depth] = 0.3 }).Refusal;

        Assert.Null(Refused(2));
        Assert.Equal("unverified-anchor", Refused(3)?.Code);
    }

    // The profile on the positive side of the axis: the same ring seen from behind.
    [Fact]
    public void AProfileOnThePositiveSideOfTheAxisIsTheSameRing()
    {
        static double[] Mirrored(double[] at) => at.Length == 3 ? [-at[0], at[1], at[2]] : at;
        var records = Ring();
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line with
            {
                Start = Mirrored(line.Start), End = Mirrored(line.End),
                Arc = line.Arc is { } arc ? arc with { StartAngle = 0, EndAngle = 0 } : null,
            })],
            Planes = [.. records.Planes.Select(plane => plane with { Origin = Mirrored(plane.Origin) })],
            Dimensions = [.. records.Dimensions.Select(d => d.Axis[0] == 0 ? d : d with { Axis = Mirrored(d.Axis) })],
            Sweeps = [records.Sweeps![0] with
            {
                ProfileOrigin = Mirrored(records.Sweeps[0].ProfileOrigin),
                ProfilePlanes = [.. records.Sweeps[0].ProfilePlanes.Select(plane => plane with { Origin = Mirrored(plane.Origin) })],
            }],
        };

        Assert.Equal(Turned(Ring(), 3), Turned(records, 3), 9);
    }

    /// <summary>The ring with its path picked from the edges of the end cap of a disc of the same circle (161, in halves), whose end
    /// is <see cref="SyntheticCapPath.Distance"/>, 0.5 as saved. With <paramref name="open"/> only one half is picked.</summary>
    private static FamilyRecords OnCap(bool open = false)
    {
        const int circle = 161;
        var (cap, ring) = (SyntheticCapPath.Records(true, false, 0.5), Ring());
        double[] west = [-1, 0, 0], east = [1, 0, 0];
        FamilySketchLine Half(int half, double[] from, double[] to, double start) => new(FamilySketchLine.HalfId(circle, half), SyntheticCapPath.Sketch,
            false, from, to, new FamilyArc([0, 0, 0], [1, 0, 0], [0, 0, 1], 1, start, start + Math.PI), circle);
        FamilySketchLine[] halves = [Half(0, west, east, Math.PI), Half(1, east, west, 0)];
        var extrusion = cap.Extrusions[0] with
        {
            Loops = [[0, 1]], ProfileCurves = new Dictionary<int, FamilyProfileCurve> { [0] = new(halves[0].Id, false), [1] = new(halves[1].Id, false) },
            FaceHistory = new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1] },
            EdgeHistory = new Dictionary<int, int[]> { [20] = [1, 0, 0], [21] = [1, 1, 0] },
        };
        var copies = new Dictionary<int, FamilyEdgeCopy>();
        var lines = new List<FamilySketchLine>();
        for (int i = 0; i < (open ? 1 : 2); i++)
        {
            var (line, copy) = FamilyCapEdge.Pick(extrusion, 20 + i, halves, -1 - i, SyntheticCapPath.Record, SyntheticCapPath.FirstMember + i,
                [halves[i].Start[0], 0.5, 0], [halves[i].End[0], 0.5, 0], out _)!.Value;
            lines.Add(line);
            copies.Add(line.Id, copy);
        }
        FamilySketchJoint[] joints = [new(halves[0].Id, 1, halves[1].Id, 0), new(halves[1].Id, 1, halves[0].Id, 0)];
        FamilyProfileCurve[] path = [.. lines.Select(line => new FamilyProfileCurve(line.Id, false))];
        return cap with
        {
            Lines = [.. cap.Lines.Where(line => line.SketchId == 70), ring.Lines.Single(line => line.Id == 61) with { Id = circle, SketchId = SyntheticCapPath.Sketch },
                .. halves, .. lines],
            Joints = [.. cap.Joints.Where(joint => joint.LineId is > 70 and < 80), .. joints, .. FamilyCapEdge.Joins(path, !open, copies, joints, out _)!],
            Constraints = [.. cap.Constraints.Where(c => c.SketchId != SyntheticCapPath.Sketch || c.ClassName != "VarSketchHorVerConstrObj")],
            Dimensions = [.. cap.Dimensions.Where(d => d.Id < 130), SyntheticFamily.Alignment(130, 0, (1, 0, -1), (circle, 1, -1)),
                SyntheticFamily.Alignment(131, 2, (7, 0, -1), (circle, 1, -1))],
            RadialDimensions = [new(91, new(circle, 0, -1), Width, 2, 12, 0, false, 9)],
            Referrers = [.. cap.Referrers.Where(r => r.RecordId != 161), new(91, "RadialDim", "ArcRef.GeomRef.m_elemId", circle)],
            Extrusions = [extrusion], EdgeCopies = copies,
            Sweeps = [cap.Sweeps![0] with { Path = path, Closed = !open, SideFaces = new Dictionary<int, FamilySideFace>() }],
        };
    }

    // The ring goes with the cap its path is on, and its radius with the circle the edges of that cap are copies of.
    [Fact]
    public void ARingPickedFromTheEdgesOfACapGoesWithTheCapAndItsCircle()
    {
        var model = Built(OnCap());
        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Depth] = 0.2, [SyntheticCapPath.Distance] = 0.8 });

        Assert.Null(solution.Refusal);
        var faces = FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), solution.Positions!, _ => 0, 720);
        Assert.Equal(Section * 2 * Math.PI * 1.45, Math.Abs(Volume(faces)), 2e-3);
        var heights = faces.SelectMany(face => face.OuterVertices!).Select(corner => corner[1]).ToList();
        Assert.Equal((0.8, 1.05), (Math.Round(heights.Min(), 9), Math.Round(heights.Max(), 9)));
    }

    // An arc picked alone is a leg of an open path, whose shape is not built: the sweep is kept as the file stores it, with the places
    // of the curve it copies.
    [Fact]
    public void AnArcPickedFromTheEdgeOfACapIsNoPathByItself()
    {
        var model = FamilyModelBuilder.Build(OnCap(open: true)).Model!;

        Assert.Empty(model.Sweeps);
        Assert.Equal(new RvtFamilyRefusal("unsupported-construct", "curve -1"), Assert.Single(model.Stored).Value.Why);
    }

    [Fact]
    public void AnArcOfTheCircleIsNoRing()
    {
        // A quarter of the circle does not close the path.
        var records = Ring(path => path with { End = [0, 0, 1], Arc = path.Arc! with { StartAngle = Math.PI, EndAngle = 1.5 * Math.PI } });
        var refusal = FamilyModelBuilder.Build(records).Refusal;
        Assert.NotNull(refusal);
        Assert.Contains("path of", refusal!.Detail);
    }
}
