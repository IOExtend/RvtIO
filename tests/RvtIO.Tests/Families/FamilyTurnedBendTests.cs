using RvtIO.Model;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A path in the plane XZ that runs up a leg along the Z axis and round an arc into a leg that leans: the sketch holds
/// the arc at its end on the upright leg by an angle and joins its other end to the leaning leg by a point only, and the one angle
/// between the two ends of the arc is a label. The label then turns the leaning leg, which stays tangent to the arc, in every
/// type. A leg is either as long as a label says, or lies between two such arcs. What the file does not say outright is refused.</summary>
public class FamilyTurnedBendTests
{
    private const int Upright = 62, Arc = 65, Slant = 66, Arc2 = 67, Top = 68, PlaneX = 11, PlaneZ0 = 12, PlaneZ1 = 13, PlaneZ2 = 14;
    private const int AlignX = 40, AlignZ0 = 41, AlignZ1 = 42, AlignZ2 = 43, AlignTop = 44, Turn = 50, Turn2 = 51, Lean = 52, Radial = 53, Radial2 = 54, Length = 55;
    private const long AngleLabel = 132, LengthLabel = 133, Bend2 = 134, Bend = SyntheticSweep.Bend;
    private const double Saved = 0.6, Radius = 0.4, Run = 1, Second = 0.3, Rho = 0.1;

    private static double[] Point(double x, double z) => [x, 0, z];

    // An arc in the plane XZ. The frame with the Z axis first has the normal of the plane of the path; the other one has the
    // opposite normal, and the sketch then counts the ends of the arc the other way round.
    private static FamilyArc Round(double[] centre, double radius, double from, double to, bool along = true) =>
        along ? new(centre, [0, 0, 1], [1, 0, 0], radius, from, to) : new(centre, [1, 0, 0], [0, 0, 1], radius, from, to);

    // The sweep of a round profile whose path starts at the origin, on the upright leg; the lines, joints and constraints of the
    // path are those of the caller.
    private static FamilyRecords Along(FamilySketchLine[] path, FamilySketchJoint[] joints, FamilyArcEndAngle[] held, FamilyPlaneRecord[] planes,
        FamilyDimensionRecord[] dimensions, FamilyAngularDimension[] angles, FamilyRadialDimension[] radii, FamilyReferrer[] referrers, FamilyProfileCurve[] curves)
    {
        var round = SyntheticSweep.Round();
        var sweep = round.Sweeps![0];
        // The profile stands where the path starts, which is the origin.
        double[] At(double[] point) => [point[0] + 1, point[1], point[2]];
        return round with
        {
            Planes = [.. round.Planes, .. planes],
            Lines =
            [
                .. path,
                .. round.Lines.Where(line => line.SketchId == 70).Select(line => line with
                {
                    Start = At(line.Start), End = At(line.End), Arc = line.Arc is { } own ? own with { Center = At(own.Center) } : null,
                }),
            ],
            Joints = [.. joints, .. round.Joints.Where(joint => joint.LineId < 0)],
            Constraints = [.. Enumerable.Repeat(new FamilySketchConstraint(60, "VarSketchPPConstrObj"), curves.Length - 1),
                .. held.Select(_ => new FamilySketchConstraint(60, "VarSketchArcEndAngleConstrObj")), new(70, "VarSketchPPConstrObj")],
            ArcEndAngles = held,
            Dimensions = [.. round.Dimensions.Where(dimension => dimension.Id is 84 or 86 or 24), .. dimensions],
            AngularDimensions = angles,
            RadialDimensions = [round.RadialDimensions![0], .. radii],
            Referrers =
            [
                .. round.Referrers.Where(r => r.Field is not ("ProfileRefPlane.m_curveElemId" or "CurveElemDriver.EndInfo.m_elemId")),
                new(80, "ProfileRefPlane", "ProfileRefPlane.m_curveElemId", Upright),
                .. referrers,
            ],
            Sweeps = [sweep with
            {
                Path = curves, ProfileLine = Upright, ProfileOrigin = At([-1, 0, 0]),
                ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { Origin = At(plane.Origin) })],
                SideFaces = Enumerable.Range(0, 2 * curves.Length).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i / curves.Length, curves[i % curves.Length].LineId)),
            }],
        };
    }

    private static FamilyReferrer Aligned(int alignment, int line) => new(alignment, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", line);

    private static FamilyReferrer Driver(int line, int next) => new(line, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", next);

    private static FamilyReferrer Measured(int dimension, string kind, int element) => new(dimension, kind, "GeomSegInPlaneRef.GeomRef.m_elemId", element);

    /// <summary>The upright leg, an arc turned by the angle <paramref name="angle"/> to the right, and a leg that leans along it for
    /// <see cref="Run"/>, whose length is a label and whose slope the angle gives.</summary>
    internal static FamilyRecords Records(double angle = Saved, int side = 1, double radius = Radius)
    {
        // A side of -1 is the same path mirrored across the plane of the upright leg: the arc turns to the left, in the frame whose
        // normal is the opposite one, and the sketch then counts its ends the other way round.
        double sin = Math.Sin(angle) * side, cos = Math.Cos(angle);
        var (centre, end) = (Point(radius * side, 1), Point(side * radius - radius * side * cos, 1 + radius * Math.Abs(sin)));
        var stop = Point(end[0] + Run * sin, end[2] + Run * cos);
        FamilyPlaneRecord[] planes =
        [
            new(PlaneX, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: true), new(PlaneZ0, "RefPlane", 12, [0, 0, 0], [0, 0, 1], Pinned: true),
            new(PlaneZ1, "RefPlane", 12, [0, 0, 1], [0, 0, 1], Pinned: true),
        ];
        return Along(
            [new(Upright, 60, true, Point(0, 0), Point(0, 1)), new(Arc, 60, false, Point(0, 1), end, side > 0 ? Round(centre, radius, -Math.PI / 2, angle - Math.PI / 2) : Round(centre, radius, 0, angle, along: false)),
                new(Slant, 60, true, end, stop)],
            [new(Upright, 1, Arc, 0), new(Arc, 1, Slant, 0)], [new(60, Arc, side > 0 ? 0 : 1)], planes,
            [
                SyntheticFamily.Alignment(AlignX, 0, (PlaneX, 0, -1), (Upright, 0, -1)),
                SyntheticFamily.Alignment(AlignZ0, 2, (PlaneZ0, 0, -1), (Upright, 0, 0)),
                SyntheticFamily.Alignment(AlignZ1, 2, (PlaneZ1, 0, -1), (Upright, 0, 1)),
                SyntheticFamily.Linear(Length, 0, 12, [(Slant, 0, 0), (Slant, 0, 1)], [0], [LengthLabel], [Run]) with { Axis = [sin, 0, cos] },
            ],
            [
                new(Turn, [new(Arc, 0, 0), new(Arc, 0, 1)], AngleLabel, angle, 12, FamilyRules.UnlockedSegmentFlag, false),
                // The file tells the slope of the leg a second time, from the plane across the axis of the upright leg.
                new(Lean, [new(Slant, 0, -1), new(PlaneX, 0, -1)], AngleLabel, angle, 12, FamilyRules.UnlockedSegmentFlag, false),
            ],
            [new(Radial, new(Arc, 0, -1), Bend, radius, 12, 0, false, 0)],
            [
                Driver(Upright, Arc), Driver(Arc, Slant), Measured(Radial, "RadialDim", Arc), Aligned(AlignX, Upright), Aligned(AlignZ0, Upright),
                Aligned(AlignZ1, Upright), Measured(Length, "LinearDimString", Slant), Measured(Turn, "AngularDim", Arc),
                Measured(Lean, "AngularDim", Slant), Measured(Lean, "AngularDim", PlaneX),
            ],
            [new(Upright, false), new(Arc, false), new(Slant, false)]);
    }

    private static double Section => 720 * 0.5 * Rho * Rho * Math.Sin(2 * Math.PI / 720);

    // The legs to the corner of their lines, less the setback of the arc at each end, and the arc as the facets it is cut into.
    private static double Expected(double angle, double length, double radius)
    {
        int divisions = FamilySweepBuilder.Divisions(angle);
        return Section * (1 + length + divisions * Math.Sin(angle / divisions) * radius);
    }

    private static List<GeoFace> Faces(FamilyRecords records, double angle, double length, double radius) =>
        SyntheticSweep.Faces(records, 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Bend, radius),
            (AngleLabel, angle), (LengthLabel, length));

    [Theory]
    [InlineData(0.6, 1, 0.4)]
    [InlineData(0.9, 1, 0.4)]
    [InlineData(0.3, 1.5, 0.25)]
    [InlineData(1.2, 0.7, 0.5)]
    // A right angle: the leg runs along the other axis, and its end has both its coordinates from the relations.
    [InlineData(Math.PI / 2, 1, 0.4)]
    public void TheLegTurnsWithTheLabelAndKeepsItsLength(double angle, double length, double radius) =>
        Assert.Equal(Expected(angle, length, radius), SyntheticSweep.Volume(Faces(Records(), angle, length, radius)), 1e-9);

    // The same path mirrored (the arc turns to the left, in the frame of the opposite normal) turns the same way with the label.
    [Theory]
    [InlineData(0.6, 1, 0.4)]
    [InlineData(0.9, 1, 0.4)]
    [InlineData(0.3, 1.5, 0.25)]
    public void TheLegOfAPathMirroredTurnsWithTheLabelToo(double angle, double length, double radius) =>
        Assert.Equal(Expected(angle, length, radius), SyntheticSweep.Volume(Faces(Records(Saved, -1), angle, length, radius)), 1e-9);

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return model!;
    }

    private static void AssertRefused(FamilyRecords records, string detail) => SyntheticSweep.AssertRefused(records, "unsupported-construct", detail);

    // A label that is no angle between zero and a right angle (itself included) gives the leg no slope: the type is refused.
    [Theory]
    [InlineData(0)]
    [InlineData(-0.2)]
    [InlineData(Math.PI / 2 + 1e-6)]
    [InlineData(2)]
    public void ALabelBeyondARightAngleIsRefused(double angle)
    {
        var solution = FamilySolver.Solve(Built(Records()), new Dictionary<long, double>
        {
            [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Bend] = Radius, [AngleLabel] = angle, [LengthLabel] = Run,
        });

        Assert.Equal("inconsistent", solution.Refusal?.Code);
    }

    [Fact]
    public void AnAngleThatALockHoldsIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(a => a.Id == Turn ? a with { SegmentFlags = FamilyRules.LockedSegmentFlag } : a)] },
            $"curve {Arc}");
    }

    [Fact]
    public void AnAngleWithoutALabelIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(a => a.Id == Turn ? a with { ParameterId = -1 } : a)] },
            $"curve {Arc}");
    }

    // The angle between the ends is the one the arc is drawn with: any other is no turn of this arc.
    [Fact]
    public void AnAngleAwayFromTheOneTheArcIsDrawnWithIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(a => a.Id == Turn ? a with { Value = Saved + 0.2 } : a)] },
            $"curve {Arc}");
    }

    // A second angle names the arc: it may hold what the label does not.
    [Fact]
    public void ASecondAngleOnTheArcIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!, new(56, [new(Arc, 0, 0), new(Arc, 0, 1)], -1, Saved, 12, FamilyRules.LockedSegmentFlag, false)],
        }, $"curve {Arc}");
    }

    // A tangent join on an end of the arc would hold it the other way.
    [Fact]
    public void ATangentJoinOnTheArcIsRefused()
    {
        var records = Records();

        AssertRefused(records with { Constraints = [.. records.Constraints, new(60, "VarSketchTangentJoinConstrObj")] }, $"curve {Arc}");
    }

    // The tangent join of the free end (named by its ends) holds the leg another way than the label does.
    [Fact]
    public void ATangentJoinOfTheFreeEndIsRefused()
    {
        var records = Records();

        AssertRefused(records with { Constraints = [.. records.Constraints, new(60, "VarSketchTangentJoinConstrObj", Tangent: new(Arc, 1, Slant, 0))] },
            $"curve {Arc}");
    }

    // The label turns the arc only when it measures the angle between its own two ends.
    [Fact]
    public void AnAngleThatDoesNotMeasureBetweenTheEndsOfTheArcIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(a => a.Id == Turn ? a with { References = [new(Arc, 0, 0), new(Slant, 0, 1)] } : a)] },
            $"curve {Arc}");
    }

    // Neither end held at an angle: nothing says where the arc starts to turn.
    [Fact]
    public void AnArcWithNoEndHeldIsRefused() => AssertRefused(Records() with { ArcEndAngles = [] }, $"curve {Slant} lies on no line");

    [Fact]
    public void ALengthThatIsNotTheOneTheLegHasIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(d => d.Id == Length ? d with { SegmentValues = [Run + 0.1] } : d)],
        }, $"dimension {Length} measured to curve {Slant}");
    }

    [Fact]
    public void ALengthThatHoldsNothingOfTheLegIsRefused()
    {
        var records = Records();

        // A length with no label is no length the angle may turn.
        AssertRefused(records with { Dimensions = [.. records.Dimensions.Select(d => d.Id == Length ? d with { ParameterIds = [-1] } : d)] },
            $"dimension {Length} measured to curve {Slant}");
    }

    // Two lengths between the ends of the leg would hold it twice.
    [Fact]
    public void ASecondLengthOfTheLegIsRefused()
    {
        var records = Records();

        AssertRefused(records.Add(SyntheticFamily.Linear(57, 0, 12, [(Slant, 0, 0), (Slant, 0, 1)], [0], [LengthLabel], [Run]) with { Axis = records.Dimensions.Single(d => d.Id == Length).Axis }),
            $"dimension {Length} measured to curve {Slant}");
    }

    // ---- An arc at each end of the leaning leg ----

    private const double Top2 = 1.8;

    /// <summary>The upright leg, an arc to the right by the angle, a leg that leans and a second arc that turns it back up: the
    /// leg has no length of its own, but runs from one arc to the other, and a plane holds where the second arc ends. The second
    /// arc is stored against the normal of the plane of the path, so that the sketch counts its ends the other way round.</summary>
    internal static FamilyRecords SBend(double angle = Saved)
    {
        double sin = Math.Sin(angle), cos = Math.Cos(angle);
        var (centre, end) = (Point(Radius, 1), Point(Radius - Radius * cos, 1 + Radius * sin));
        // The leg runs until the second arc ends level with the plane.
        double run = (Top2 - Second * sin - end[2]) / cos;
        var stop = Point(end[0] + run * sin, end[2] + run * cos);
        var centre2 = Point(stop[0] - Second * cos, stop[2] + Second * sin);
        var finish = Point(centre2[0] + Second, centre2[2]);
        FamilyPlaneRecord[] planes =
        [
            new(PlaneX, "RefPlane", 12, [0, 0, 0], [1, 0, 0], Pinned: true), new(PlaneZ0, "RefPlane", 12, [0, 0, 0], [0, 0, 1], Pinned: true),
            new(PlaneZ1, "RefPlane", 12, [0, 0, 1], [0, 0, 1], Pinned: true), new(PlaneZ2, "RefPlane", 12, [0, 0, centre2[2]], [0, 0, 1], Pinned: true),
        ];
        return Along(
            [
                new(Upright, 60, true, Point(0, 0), Point(0, 1)), new(Arc, 60, false, Point(0, 1), end, Round(centre, Radius, -Math.PI / 2, angle - Math.PI / 2)),
                new(Slant, 60, true, end, stop),
                new(Arc2, 60, false, stop, finish, Round(centre2, Second, -angle, 0, along: false)), new(Top, 60, true, finish, Point(finish[0], Top2 + 0.2)),
            ],
            [new(Upright, 1, Arc, 0), new(Arc, 1, Slant, 0), new(Slant, 1, Arc2, 0), new(Arc2, 1, Top, 0)], [new(60, Arc, 0), new(60, Arc2, 0)], planes,
            [
                SyntheticFamily.Alignment(AlignX, 0, (PlaneX, 0, -1), (Upright, 0, -1)),
                SyntheticFamily.Alignment(AlignZ0, 2, (PlaneZ0, 0, -1), (Upright, 0, 0)),
                SyntheticFamily.Alignment(AlignZ1, 2, (PlaneZ1, 0, -1), (Upright, 0, 1)),
                SyntheticFamily.Alignment(AlignZ2, 2, (PlaneZ2, 0, -1), (Top, 0, 0)),
                SyntheticFamily.Alignment(AlignTop, 2, (8, 0, -1), (Top, 0, 1)),
            ],
            [
                new(Turn, [new(Arc, 0, 0), new(Arc, 0, 1)], AngleLabel, angle, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(Turn2, [new(Arc2, 0, 0), new(Arc2, 0, 1)], AngleLabel, angle, 12, FamilyRules.UnlockedSegmentFlag, false),
                new(Lean, [new(Slant, 0, -1), new(PlaneX, 0, -1)], AngleLabel, angle, 12, FamilyRules.UnlockedSegmentFlag, false),
            ],
            [new(Radial, new(Arc, 0, -1), Bend, Radius, 12, 0, false, 0), new(Radial2, new(Arc2, 0, -1), Bend2, Second, 12, 0, false, 0)],
            [
                Driver(Upright, Arc), Driver(Arc, Slant), Driver(Slant, Arc2), Driver(Arc2, Top), Measured(Radial, "RadialDim", Arc), Measured(Radial2, "RadialDim", Arc2),
                Aligned(AlignX, Upright), Aligned(AlignZ0, Upright), Aligned(AlignZ1, Upright), Aligned(AlignZ2, Top), Aligned(AlignTop, Top),
                Measured(Turn, "AngularDim", Arc), Measured(Turn2, "AngularDim", Arc2), Measured(Lean, "AngularDim", Slant), Measured(Lean, "AngularDim", PlaneX),
            ],
            [new(Upright, false), new(Arc, false), new(Slant, false), new(Arc2, false), new(Top, false)]);
    }

    private static List<GeoFace> SBendFaces(FamilyRecords records, double angle) =>
        SyntheticSweep.Faces(records, 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, Top2 + 0.2), (SyntheticSweep.Depth, 0.2), (Bend, Radius), (Bend2, Second),
            (AngleLabel, angle));

    // The legs to the corners of their lines, less the setbacks of the arcs, and the two arcs as the facets they are cut into.
    private static double SBendExpected(double angle)
    {
        double sin = Math.Sin(angle), cos = Math.Cos(angle);
        double firstX = Radius - Radius * cos, firstZ = 1 + Radius * sin, run = (Top2 - Second * sin - firstZ) / cos;
        double finishX = firstX + run * sin + Second * (1 - cos);
        // Along the leg, from the first end: the corner with the upright line, and the corner with the line the top leg is on.
        double back = -firstX / sin, forth = (finishX - firstX) / sin;
        double cornerZ = firstZ + forth * cos, length = (1 + Radius * Math.Tan(angle / 2)) + (forth - back) + (Top2 + 0.2 - cornerZ);
        int divisions = FamilySweepBuilder.Divisions(angle);
        return Section * (length - 2 * (Radius + Second) * Math.Tan(angle / 2) + divisions * Math.Sin(angle / divisions) * (Radius + Second));
    }

    [Theory]
    [InlineData(0.6)]
    [InlineData(0.5)]
    [InlineData(0.7)]
    public void ALegBetweenTwoArcsTurnedByOneLabelRunsFromArcToArc(double angle) =>
        Assert.Equal(SBendExpected(angle), SyntheticSweep.Volume(SBendFaces(SBend(), angle)), 1e-9);

    // Two labels would turn the arcs apart, and the leg tangent to both would have to give way.
    [Fact]
    public void ALegThatTwoLabelsTurnIsRefused()
    {
        var records = SBend();

        // Each arc has the second angle of its own label with the leg, so that each is read: only the legs' labels differ.
        AssertRefused(records with
        {
            AngularDimensions =
            [
                .. records.AngularDimensions!.Select(a => a.Id == Turn2 ? a with { ParameterId = AngleLabel + 5 } : a),
                new(57, [new(Slant, 0, -1), new(PlaneX, 0, -1)], AngleLabel + 5, Saved, 12, FamilyRules.UnlockedSegmentFlag, false),
            ],
            Referrers = [.. records.Referrers, Measured(57, "AngularDim", Slant), Measured(57, "AngularDim", PlaneX)],
        }, $"curve {Slant}");
    }

    // An arc at the other end that no label turns leaves the leg held two ways.
    [Fact]
    public void ALegThatOnlyOneArcTurnsIsRefused()
    {
        var records = SBend();

        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(a => a.Id == Turn2 ? a with { ParameterId = -1 } : a)] },
            $"curve {Arc2}");
    }

    // Nothing but the label's tangent would hold the slope of a leg that no second angle tells: the file does not say it.
    [Fact]
    public void ALegWhoseSlopeNoAngleOfTheFileTellsIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Where(a => a.Id != Lean)],
            Referrers = [.. records.Referrers.Where(r => !(r.RecordId == Lean || r.TargetId == Lean))],
        }, $"curve {Arc}");
    }

    [Fact]
    public void AnAngleFromTheLeaningLegToItselfIsRefused()
    {
        var records = Records();
        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(a => a.Id == Lean
                ? a with { References = [new(Slant, 0, -1), new(Slant, 0, -1)] } : a)],
        }, $"curve {Arc}");
    }

    // The same family in the other two planes (every axis carried to the next): the legs lie along other axes and the arc is counted
    // the other way round against the coordinates, and the leg still turns with the label.
    [Theory]
    [InlineData(1, 0.6, 1, 0.4)]
    [InlineData(1, 0.9, 1.5, 0.25)]
    [InlineData(2, 0.6, 1, 0.4)]
    [InlineData(2, 0.9, 1.5, 0.25)]
    public void TheLegTurnsWithTheLabelInEveryPlane(int shift, double angle, double length, double radius) =>
        Assert.Equal(Expected(angle, length, radius), SyntheticSweep.Volume(Faces(SyntheticSweep.Permuted(Records(), shift), angle, length, radius)), 1e-9);

    [Theory]
    [InlineData(1, 0.6)]
    [InlineData(1, 0.9)]
    [InlineData(2, 0.6)]
    [InlineData(2, 0.9)]
    public void TheLegOfAMirroredPathTurnsWithTheLabelInEveryPlane(int shift, double angle) =>
        Assert.Equal(Expected(angle, 1, 0.4), SyntheticSweep.Volume(Faces(SyntheticSweep.Permuted(Records(Saved, -1), shift), angle, 1, 0.4)), 1e-9);

    [Theory]
    [InlineData(1, 0.5)]
    [InlineData(2, 0.7)]
    public void ALegBetweenTwoArcsRunsFromArcToArcInEveryPlane(int shift, double angle) =>
        Assert.Equal(SBendExpected(angle), SyntheticSweep.Volume(SBendFaces(SyntheticSweep.Permuted(SBend(), shift), angle)), 1e-9);

    // ---- A label of a right angle ----

    // The path run from the other end: the leg is the first of the path, and its end is where the path starts.
    private static FamilyRecords Backwards(FamilyRecords records)
    {
        var sweep = records.Sweeps![0];
        return records with { Sweeps = [sweep with { Path = [.. sweep.Path.Reverse().Select(curve => curve with { Reversed = !curve.Reversed })] }] };
    }

    // The leg ends where the label puts it, which is along an axis at a right angle: the end is placed in both coordinates and no
    // axis holds it, so it may run along the one the saved type has it running least along.
    [Theory]
    [InlineData(Math.PI / 4)]
    [InlineData(89.999 * Math.PI / 180)]
    [InlineData(Math.PI / 2)]
    [InlineData(Math.PI / 2 + 1e-10)]
    public void TheLegRunsAlongAnAxisAtARightAngle(double angle)
    {
        foreach (int shift in new[] { 0, 1, 2 })
            foreach (int side in new[] { 1, -1 })
            {
                var records = SyntheticSweep.Permuted(Records(Saved, side), shift);
                Assert.Equal(Expected(angle, 1.3, 0.35), SyntheticSweep.Volume(Faces(records, angle, 1.3, 0.35)), 1e-9);
            }
    }

    [Fact]
    public void TheLegRunsAlongAnAxisAtARightAngleWherePathIsRunFromItsEnd()
    {
        double angle = Math.PI / 2;
        foreach (int shift in new[] { 0, 1, 2 })
            Assert.Equal(Expected(angle, 1.3, 0.35), SyntheticSweep.Volume(Faces(Backwards(SyntheticSweep.Permuted(Records(), shift)), angle, 1.3, 0.35)), 1e-9);
    }

    // The leg of a right angle lies along the axis across the upright leg: it ends its length past the end of the arc there, level
    // with it (the profile stands at the corner of the path, so the end face is at the end of the path).
    [Fact]
    public void TheEndOfTheLegAtARightAngleIsAtTheEndOfTheArcPlusItsLength()
    {
        var corners = Faces(Records(), Math.PI / 2, 1.3, 0.35).SelectMany(face => face.OuterVertices!).ToList();

        Assert.Equal(0.35 + 1.3, corners.Max(corner => corner[0]), 1e-9);
        Assert.Equal(1.35 + 0.1, corners.Where(corner => corner[0] > 0.5).Max(corner => corner[2]), 1e-9);
        Assert.Equal(1.35 - 0.1, corners.Where(corner => corner[0] > 0.5).Min(corner => corner[2]), 1e-9);
    }

    // A leg between two arcs has no length to run along the cosine and the sine: its slope is the tangent of the label, which a
    // right angle has none of.
    [Fact]
    public void ALegBetweenTwoArcsAtARightAngleIsRefused()
    {
        var solution = FamilySolver.Solve(Built(SBend()), new Dictionary<long, double>
        {
            [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Bend] = Radius, [Bend2] = Second, [AngleLabel] = Math.PI / 2,
        });

        Assert.Equal("inconsistent", solution.Refusal?.Code);
    }
}
