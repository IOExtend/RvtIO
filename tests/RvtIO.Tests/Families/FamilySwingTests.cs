using RvtIO.Families;
using RvtIO.Model;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

/// <summary>A labelled angle between a plane and the one straight leg of a sweep path swings the leg about its start.</summary>
public class FamilySwingTests
{
    private const long Tilt = 200, Length = 201;
    private const int Angle = 40, Leg = 61;

    // The leg of the path of Pi runs up from its start (-1, 0, 0) along z, the way the plane across x (2, at x = -1) has its trace.
    // The point the angle is drawn through lies from the middle of the leg towards +z and -x: the leg swings towards -x.
    internal static FamilyRecords Swinging(double saved = 0, long parameter = Tilt, double[]? point = null, double[]? centre = null,
        bool sector = true, int alignedEnd = 0, bool another = false)
    {
        var records = Pi().Without(30).Without(31).Without(32).Without(34)
            .Add(SyntheticFamily.Alignment(30, 0, (2, 0, -1), (Leg, 0, 0)))
            .Add(SyntheticFamily.Alignment(34, 2, (8, 0, -1), (Leg, 0, alignedEnd)))
            .Add(SyntheticFamily.Linear(35, 2, 8, [(Leg, 0, 0), (Leg, 0, 1)], [0], [Length], [2]));
        if (alignedEnd == 0) records = records.Without(34);
        var angle = new FamilyAngularDimension(Angle, [new(2, 0, -1), new(Leg, 0, -1)], parameter, saved, 12, FamilyRules.UnlockedSegmentFlag, false)
        {
            Sector = sector ? new(point ?? [-1.3, 0, 1.4], centre ?? [-1, 0, 1], 0.5, [0, -1, 0]) : null,
        };
        var twin = new FamilyAngularDimension(Angle + 1, [new(7, 0, -1), new(Leg, 0, -1)], Tilt + 5, 1.5, 12, FamilyRules.UnlockedSegmentFlag, false);
        var sweep = records.Sweeps![0];
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.Id is not (62 or 63))],
            Joints = [.. records.Joints.Where(joint => joint.LineId is not (61 or 62))],
            AngularDimensions = another ? [angle, twin] : [angle],
            Referrers =
            [
                .. records.Referrers, new(Angle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg),
                new(Angle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 2),
                .. another ? new[] { new FamilyReferrer(Angle + 1, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg) } : [],
            ],
            Sweeps =
            [
                sweep with
                {
                    Path = [new(Leg, false)],
                    SideFaces = new[] { 71, 72, 73, 74 }.ToDictionary(profile => SideTag(profile, Leg), profile => new FamilySideFace(profile, Leg)),
                },
            ],
        };
    }

    private static FamilyRecords WithDimension(FamilyDimensionRecord dimension)
    {
        var records = Swinging();
        return records with { Dimensions = [.. records.Dimensions, dimension] };
    }

    // The plane the angle is read against is at x = -0.5, the leg at x = -1: the leg is parallel to it, not in it.
    private static FamilyRecords OffPlane()
    {
        var records = Swinging();
        return records with { Planes = [.. records.Planes.Select(plane => plane.ElementId == 2 ? plane with { Origin = [-0.5, 0, 0] } : plane)] };
    }

    private static Dictionary<long, double> Values(double tilt, double length) => new()
    {
        [Tilt] = tilt, [Length] = length, [Tilt + 5] = 1.5, [Width] = 2, [Height] = 2, [Depth] = 0.3,
    };

    private static List<GeoFace> Build(FamilyRecords records, double tilt, double length = 2.5)
    {
        var model = Built(records);
        Assert.NotNull(Assert.Single(model.Sweeps).Swing);
        return Faces(records, (Tilt, tilt), (Length, length), (Width, 2), (Height, 2), (Depth, 0.3));
    }

    [Fact]
    public void ALeggedSweepIsTurnedAboutItsStartByTheAngleItsLabelGives()
    {
        var records = Swinging();

        var straight = Build(records, 0);
        var swung = Build(records, Math.PI / 2);

        // The whole sweep turns about the start of the path: the start cap now faces +x on the plane x = -1, and the end cap, 2.5 from
        // the start along the leg, is 2.5 from it towards -x.
        var start = Assert.Single(swung, face => face.Normal[0] > 0.5);
        Assert.All(start.OuterVertices!, corner => Assert.Equal(-1, corner[0], 1e-9));
        var end = Assert.Single(swung, face => face.Normal[0] < -0.5);
        Assert.All(end.OuterVertices!, corner => Assert.Equal(-3.5, corner[0], 1e-9));
        Assert.Equal(Volume(straight), Volume(swung), 1e-9);
        Assert.All(swung.SelectMany(face => face.OuterVertices!), corner => Assert.True(corner[0] <= -1 + 1e-9 && corner[2] >= -0.1 - 1e-9));
        // Half a quarter is half the turn: the end cap stands 2.5 from the start along its normal, which is 45 degrees from the leg.
        var half = Build(records, Math.PI / 4);
        var cap = Assert.Single(half, face => Math.Abs(face.Normal[0] + Math.Sqrt(0.5)) < 1e-9 && Math.Abs(face.Normal[2] - Math.Sqrt(0.5)) < 1e-9);
        Assert.All(cap.OuterVertices!, corner => Assert.Equal(2.5,
            (corner[0] + 1) * cap.Normal[0] + corner[1] * cap.Normal[1] + corner[2] * cap.Normal[2], 1e-9));
    }

    // The same family drawn the other way round: the point lies on the +x side of the plane, so the leg turns towards +x.
    [Fact]
    public void ThePointOnTheOtherSideOfThePlaneTurnsTheLegTheOtherWay()
    {
        var swung = Build(Swinging(point: [-0.7, 0, 1.4]), Math.PI / 2);

        var end = Assert.Single(swung, face => face.Normal[0] > 0.5 && face.OuterVertices!.All(corner => corner[0] > 0));
        Assert.All(end.OuterVertices!, corner => Assert.Equal(1.5, corner[0], 1e-9));
    }

    // The path runs down the line from its end (z = 2), which the level plane above holds, and the point lies below the middle of it.
    private static FamilyRecords Descending()
    {
        var records = Swinging();
        return records with
        {
            Dimensions = [.. records.Dimensions.Where(d => d.Id is not (30 or 33)),
                SyntheticFamily.Alignment(30, 0, (2, 0, -1), (Leg, 0, 1)), SyntheticFamily.Alignment(33, 2, (8, 0, -1), (Leg, 0, 1))],
            Sweeps = [records.Sweeps![0] with { Path = [new(Leg, true)] }],
            AngularDimensions = [records.AngularDimensions![0] with { Sector = new([-1.3, 0, 0.6], [-1, 0, 1], 0.5, [0, -1, 0]) }],
        };
    }

    // The leg turns about the start of the path, which is the end of its line here, and not about the start of the line.
    [Fact]
    public void ALegThatRunsDownIsTurnedAboutTheEndOfItsLine()
    {
        var swung = Build(Descending(), Math.PI / 2);

        var end = Assert.Single(swung, face => face.Normal[0] < -0.5);
        Assert.All(end.OuterVertices!, corner => Assert.Equal(-3.5, corner[0], 1e-9));
        Assert.All(swung.SelectMany(face => face.OuterVertices!), corner => Assert.InRange(corner[2], 1.7 - 1e-9, 2.1 + 1e-9));
    }

    [Fact]
    public void ANoTurnLeavesTheSweepAsTheFileDrawsIt()
    {
        var records = Swinging();
        var model = Built(records);
        var sweep = Assert.Single(model.Sweeps);
        var solution = FamilySolver.Solve(model, Values(0, 2.5));
        Assert.Null(solution.Refusal);

        var turned = FamilySweepBuilder.Faces(sweep, solution.Positions!);
        var plain = FamilySweepBuilder.Faces(sweep with { Swing = null }, solution.Positions!);

        Assert.Equal(plain.Count, turned.Count);
        Assert.All(plain.Zip(turned), pair => Assert.Equal(pair.First.OuterVertices!.SelectMany(corner => corner),
            pair.Second.OuterVertices!.SelectMany(corner => corner)));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.6)]
    [InlineData(Math.PI)]
    public void AnAngleOutsideTheQuarterRefusesTheType(double tilt)
    {
        var model = Built(Swinging());
        var values = Values(tilt, 2.5);
        var solution = FamilySolver.Solve(model, values);
        Assert.Null(solution.Refusal);

        Assert.NotNull(FamilyContourChecks.Check(model, solution.Positions!, values));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.7)]
    [InlineData(Math.PI / 2)]
    public void AnAngleInTheQuarterIsKept(double tilt)
    {
        var model = Built(Swinging());
        var values = Values(tilt, 2.5);
        var solution = FamilySolver.Solve(model, values);

        Assert.Null(solution.Refusal);
        Assert.Null(FamilyContourChecks.Check(model, solution.Positions!, values));
    }

    // Each of these leaves the angle held at what the file has, as any angle between planes and lines of the model is: no sweep
    // swings, and a type that gives another angle does not agree with the file.
    public static TheoryData<string> Unswung() => new()
    {
        "far end held", "point on the other side of the trace", "point out of the plane", "point off the arc", "no sector", "unlabelled",
        "angle as saved not 0", "another angle on the leg", "point on the trace", "start the other way round",
        "centre off the plane", "centre off the sketch", "point without a number", "angle without a number", "leg off the plane",
        "profile plane measured from outside", "profile line measured from outside", "leg kept along its axis",
    };

    [Theory]
    [MemberData(nameof(Unswung))]
    public void AnythingBeyondWhatIsReadHoldsTheAngle(string what)
    {
        var records = what switch
        {
            "far end held" => Swinging(alignedEnd: 1),
            "point on the other side of the trace" => Swinging(point: [-1.3, 0, 0.6]),
            "point out of the plane" => Swinging(point: [-1.3, 0.1, 1.4], centre: [-1, 0, 1]),
            "point off the arc" => Swinging(point: [-1.6, 0, 1.8]),
            "no sector" => Swinging(sector: false),
            "unlabelled" => Swinging(parameter: -1),
            "angle as saved not 0" => Swinging(saved: 0.3),
            "another angle on the leg" => Swinging(another: true),
            "point on the trace" => Swinging(point: [-1, 0, 1.5], centre: [-1, 0, 1]),
            // The point lies on the +x side of the plane x = -1, though it is -x of its centre: the centre, which is no point of the
            // plane, would turn the leg the wrong way.
            "centre off the plane" => Swinging(point: [-0.5, 0, 1.4], centre: [-0.2, 0, 1]),
            "centre off the sketch" => Swinging(point: [-1.3, 0.2, 1.4], centre: [-1, 0.2, 1]),
            "point without a number" => Swinging(point: [-1.3, double.NaN, 1.4]),
            "angle without a number" => Swinging(saved: double.NaN),
            "leg off the plane" => OffPlane(),
            // The profile turns with the leg: a plane or a line of it placed from outside would be left behind.
            "profile plane measured from outside" => WithDimension(SyntheticFamily.Linear(90, 0, 8, [(3, 0, -1), (82, 0, -1)], [0], [300], [2])),
            "profile line measured from outside" => WithDimension(SyntheticFamily.Linear(90, 0, 8, [(1, 0, -1), (74, 0, -1)], [0], [300], [1.1])),
            "leg kept along its axis" => Swinging() with { Constraints = [.. Swinging().Constraints, new(60, "VarSketchHorVerConstrObj", Leg)] },
            _ => Swinging(point: [-1.3, 0, 1.4]) with { Sweeps = [Swinging().Sweeps![0] with { Path = [new(Leg, true)] }] },
        };

        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal != null || Assert.Single(model!.Sweeps).Swing == null, what);
        // Without a label every type has the angle the file draws.
        if (model == null || what == "unlabelled") return;
        var solution = FamilySolver.Solve(model, Values(Math.PI / 2, 2.5));
        Assert.True(solution.Refusal != null || FamilyContourChecks.Check(model, solution.Positions!,
            Values(Math.PI / 2, 2.5)) != null, what);
    }

    [SkippableFact]
    public void ASwungLegIsComputedAsInCSharp()
    {
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Built(Swinging())),
            [(Tilt, 0), (Length, 2.5), (Width, 2), (Height, 2), (Depth, 0.3)], [(Tilt, Math.PI / 2), (Length, 2.5), (Width, 2), (Height, 2), (Depth, 0.3)], [(Tilt, 0.7), (Length, 3), (Width, 2), (Height, 2), (Depth, 0.3)], [(Tilt, 1.8), (Length, 2.5), (Width, 2), (Height, 2), (Depth, 0.3)],
            [(Tilt, -0.2), (Length, 2.5), (Width, 2), (Height, 2), (Depth, 0.3)]);

        FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(Built(Descending())),
            [(Tilt, Math.PI / 2), (Length, 2.5), (Width, 2), (Height, 2), (Depth, 0.3)], [(Tilt, 0.7), (Length, 3), (Width, 2), (Height, 2), (Depth, 0.3)]);

        Assert.Equal(["", "", ""], codes[..3]);
        Assert.All(codes[3..], code => Assert.NotEqual("", code));
    }
}
