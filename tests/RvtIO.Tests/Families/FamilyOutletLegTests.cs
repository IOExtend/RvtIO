using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A sketch of two lines: a leg and a short stub that starts where the leg does. The start is where two planes cross, the
/// stub is held at a slope to one of them and at a length, and the leg is as long as a label says and turns about its start by a
/// label that is its angle to the stub. A pipe swept along the leg turns with it, and a cuff on the cap at the start of the pipe
/// goes with the start and turns about the normal of the plane of the leg by the change of the label; a type that moves that plane
/// under a cuff is refused.</summary>
public class FamilyOutletLegTests
{
    private const int Leg = 61, Stub = 64, Across = 7, StartX = 2, Instance = 95, HostPlane = 96, Symbol = 97, CapTag = 12;
    private const int LockStartX = 40, LockStartZ = 41, LegLength = 42, Turning = 43, Holding = 44;
    private const long Length = 140, Angle = 141, Width = SyntheticSweep.Width;
    private const double Saved = 1.0, Reach = 1.2, StubReach = 0.05, Slope = Math.PI / 18, Radius = 0.1;

    // The stub points down and away from the start, 10 degrees below the plane across z.
    private static readonly double[] StubRun = [-Math.Cos(Slope), -Math.Sin(Slope)];

    /// <summary>The direction in the plane of the leg (x, z) that the stub turns to by <paramref name="angle"/>, from z towards x.</summary>
    private static double[] Run(double angle)
    {
        double along = -Math.Sin(Slope), across = -Math.Cos(Slope);
        return [across * Math.Cos(angle) + along * Math.Sin(angle), along * Math.Cos(angle) - across * Math.Sin(angle)];
    }

    internal static FamilyRecords Records(Func<FamilyRecords, FamilyRecords>? change = null, double angle = Saved, bool cuff = false)
    {
        double[] run = Run(angle), start = [-1, 0, 0];
        double[] far = [start[0] + Reach * run[0], 0, start[2] + Reach * run[1]];
        double[] tip = [start[0] + StubReach * StubRun[0], 0, start[2] + StubReach * StubRun[1]];
        double[] direction = [run[0], 0, run[1]], side = [run[1], 0, -run[0]];
        var round = FamilyProfileOnRoundedLegTests.Circle(SyntheticSweep.Round(), Leg, start, direction, side, 0);
        var sweep = round.Sweeps![0];
        // Rotating the stub by the angle gives the leg: the drawing stores the two outer ends as the rays of the angle.
        var records = round with
        {
            Lines =
            [
                .. round.Lines.Where(line => line.SketchId != 60),
                new(Leg, 60, true, start, far), new(Stub, 60, true, start, tip),
            ],
            Joints = [.. round.Joints.Where(joint => joint.LineId < 0), new(Leg, 0, Stub, 0), new(Stub, 0, Leg, 0)],
            Constraints = [new(60, "VarSketchPPConstrObj"), new(60, "VarSketchDistConstrObj", Stub, Distance: StubReach), new(70, "VarSketchPPConstrObj")],
            Dimensions =
            [
                .. round.Dimensions.Where(dimension => dimension.Id is not (>= 30 and <= 34)),
                SyntheticFamily.Alignment(LockStartX, 0, (Leg, 0, 0), (StartX, 0, -1)) with { SegmentFlags = [FamilyRules.LockedSegmentFlag] },
                SyntheticFamily.Alignment(LockStartZ, 2, (Leg, 0, 0), (Across, 0, -1)) with { SegmentFlags = [FamilyRules.LockedSegmentFlag] },
                SyntheticFamily.Linear(LegLength, 0, 12, [(Leg, 0, 0), (Leg, 0, 1)], [0], [Length], [Reach]),
            ],
            AngularDimensions =
            [
                new(Turning, [new(Stub, 0, -1), new(Leg, 0, -1)], Angle, angle, 12, FamilyRules.UnlockedSegmentFlag, false) { Rays = [tip, far] },
                new(Holding, [new(Stub, 0, -1), new(Across, 0, -1)], -1, Slope, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            Referrers =
            [
                .. round.Referrers.Where(referrer => referrer.RecordId is not (Leg or 62 or 63) && !(referrer is { RecordId: 60, Field: "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId" })),
                new(LockStartX, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg), new(LockStartZ, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg),
                new(LegLength, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg),
                new(Turning, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Leg), new(Turning, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Stub),
                new(Holding, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Stub),
                new(Leg, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Stub),
                new(60, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Leg),
                new(60, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Stub),
            ],
            Sweeps =
            [
                sweep with
                {
                    Path = [new(Leg, false)],
                    SideFaces = new Dictionary<int, FamilySideFace> { [10] = new(-1, Leg), [11] = new(-2, Leg) },
                    EndFaces = new Dictionary<int, bool> { [CapTag] = false, [CapTag + 1] = true },
                },
            ],
        };
        if (cuff)
        {
            // The cuff stands on the cap at the start: its third axis along the leg, its second against the normal of the plane.
            double[][] basis = [[-run[1], 0, run[0]], [0, -1, 0], direction];
            records = records with
            {
                Instances = [new(Instance, Symbol, Symbol, start, basis, HostPlane, new(sweep.Id, CapTag, -1), [-direction[0], 0, -direction[2]], Shown: true)],
                SketchPlanes = new Dictionary<int, FamilySketchPlane> { [HostPlane] = new([-direction[0], 0, -direction[2]], new(sweep.Id, CapTag, -1)) },
                Symbols = [new FamilySymbolRecord(Symbol, 999, [], new Dictionary<int, FamilyLocalPlane>())],
            };
        }
        return change == null ? records : change(records);
    }

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return model!;
    }

    private static Dictionary<long, double> Type(double angle, double length = Reach, double width = 2) =>
        new() { [SyntheticSweep.Width] = width, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Angle] = angle, [Length] = length };

    private static (double[] Start, double[] End) Placed(FamilyModel model, Dictionary<long, double> type)
    {
        var solution = FamilySolver.Solve(model, type);
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        var path = model.Sweeps[0].Path;
        double[] At(FamilyVertex vertex) => [solution.Positions![vertex.X], solution.Positions[vertex.Y], solution.Positions[vertex.Z]];
        return (At(path[0]), At(path[1]));
    }

    // The leg runs from where the planes cross along the stub turned by the label, as long as the other label says: a type may put
    // it along an axis, or move the plane the start is on.
    [Theory]
    [InlineData(1.0, 1.2, 2)]
    [InlineData(0.6, 1.2, 2)]
    [InlineData(1.4, 0.8, 2)]
    [InlineData(1.3, 1.5, 3)]
    [InlineData(1.7453292519943295, 1.0, 2)]
    [InlineData(2.6, 1.2, 2)]
    public void TheLegTurnsAboutItsStartByTheLabel(double angle, double length, double width)
    {
        var (start, end) = Placed(Built(Records()), Type(angle, length, width));
        double[] run = Run(angle);

        Assert.Equal(-width / 2, start[0], 9);
        Assert.Equal(0, start[2], 9);
        Assert.Equal(start[0] + length * run[0], end[0], 9);
        Assert.Equal(start[2] + length * run[1], end[2], 9);
    }

    [Fact]
    public void TheLockedAngleCanNameTheDatumFirst()
    {
        var records = Records(r => Turned(r, Holding, angle => angle with { References = [angle.References[1], angle.References[0]] }));
        var (start, end) = Placed(Built(records), Type(1.4));
        Assert.Equal(start[0] + Reach * Run(1.4)[0], end[0], 9);
        Assert.Equal(start[2] + Reach * Run(1.4)[1], end[2], 9);
    }

    [Theory]
    [InlineData(Leg)]
    [InlineData(Stub)]
    public void OneDirectionOfTheStartJoinIsEnough(int from)
    {
        var model = Built(Records(r => r with { Joints = [.. r.Joints.Where(joint => joint.LineId < 0 || joint.LineId == from)] }));
        var (start, end) = Placed(model, Type(1.4));
        Assert.Equal(start[0] + Reach * Run(1.4)[0], end[0], 9);
        Assert.Equal(start[2] + Reach * Run(1.4)[1], end[2], 9);
    }

    // The profile goes with the leg: every corner of the pipe is a radius from its axis.
    [Theory]
    [InlineData(1.0, 1.2)]
    [InlineData(0.5, 0.9)]
    [InlineData(2.6, 1.2)]
    public void ThePipeIsRoundTheLeg(double angle, double length)
    {
        var model = Built(Records());
        var solution = FamilySolver.Solve(model, Type(angle, length));
        var (start, end) = Placed(model, Type(angle, length));
        double[] run = [end[0] - start[0], end[2] - start[2]];
        double size = Math.Sqrt(run[0] * run[0] + run[1] * run[1]);

        foreach (var face in FamilySweepBuilder.Faces(model.Sweeps[0], solution.Positions!, 720))
            foreach (var vertex in face.OuterVertices)
            {
                double[] from = [vertex[0] - start[0], vertex[1], vertex[2] - start[2]];
                double along = (from[0] * run[0] + from[2] * run[1]) / size;
                double off = Math.Sqrt(Math.Max(0, from[0] * from[0] + from[1] * from[1] + from[2] * from[2] - along * along));
                Assert.Equal(Radius, off, 6);
            }
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePageComputesTheLegAsCSharpDoes(bool cuff)
    {
        // The cuff is a face its family stores, stood where the model stands it, turned with the leg.
        var face = new RvtIO.Model.GeoFace([0, 0, 0], [0, 0, 1])
        {
            OuterVertices = [[0, 0, 0], [0.1, 0, 0], [0, 0.2, 0.3]],
        };
        var prepared = FamilyTypeProgramTests.Prepared(Built(Records(cuff: cuff))) with
        {
            Carried = cuff ? new Dictionary<int, CarriedInstance>
            {
                [Instance] = new([face], new Dictionary<long, double?>(), new("unsupported-construct", "cuff")),
            } : null,
        };
        var codes = FamilyTypeProgramTests.AssertSame(prepared,
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 1.0), (Length, 1.2)],
            [(SyntheticSweep.Width, 3), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 0.6), (Length, 0.8)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 1.7453292519943295), (Length, 1.0)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 2.5), (Length, 1.2)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 2.6), (Length, 1.2)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 3.5), (Length, 1.0)],
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 1.0), (Length, -1.0)]);

        Assert.Equal(["", "", "", "", "", "unsupported-construct", "unsupported-construct"], codes);
    }

    // Two legs may turn by one label, each as long as a label of its own says: each length is looked at.
    [SkippableFact]
    public void ThePageLooksAtTheLengthOfEveryLegThatOneLabelTurns()
    {
        var model = Built(Records()) with { TurnedLegs = [(Angle, SyntheticSweep.Width), (Angle, Length)] };

        Assert.Equal(["", "unsupported-construct"], FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model),
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 1.0), (Length, 1.2)],
            [(SyntheticSweep.Width, -1), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Angle, 1.0), (Length, 1.2)]));
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(3.5, 1.0)]
    [InlineData(1.0, 0)]
    [InlineData(1.0, -1.0)]
    public void ATypeThatGivesNoSuchLegIsRefused(double angle, double length)
    {
        var solution = FamilySolver.Solve(Built(Records()), Type(angle, length));

        Assert.Equal("unsupported-construct", solution.Refusal?.Code);
    }

    // The cuff stands at the start, and its axes turn about the normal of the plane of the leg with the leg.
    [Theory]
    [InlineData(1.0, 2)]
    [InlineData(0.6, 3)]
    [InlineData(1.7453292519943295, 2)]
    [InlineData(2.6, 2)]
    public void TheCuffGoesWithTheStartAndTurnsWithTheLeg(double angle, double width)
    {
        var model = Built(Records(cuff: true));
        var placement = Assert.Single(model.Placements);
        var solution = FamilySolver.Solve(model, Type(angle, Reach, width));
        Assert.True(solution.Refusal is null, $"{solution.Refusal?.Code}: {solution.Refusal?.Detail}");
        var (basis, refusal) = placement.Spin!.Turned(placement.Basis, Type(angle, Reach, width));
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        double[] run = Run(angle);

        Assert.Equal(-width / 2, solution.Positions![placement.Origin[0]], 9);
        Assert.Equal(0, solution.Positions[placement.Origin[2]], 9);
        Assert.Equal(run[0], basis![2][0], 9);
        Assert.Equal(run[1], basis[2][2], 9);
        Assert.Equal(-run[1], basis[0][0], 9);
        Assert.Equal(run[0], basis[0][2], 9);
        Assert.Equal(-1, basis[1][1], 9);
    }

    // Whether the cuff goes with a plane of the leg that moves along its normal was not shown.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATypeThatMovesThePlaneOfTheLegMovesThePipeAndIsRefusedWithACuff(bool cuff)
    {
        const int plane = 9;
        const long shift = 150;
        var model = Built(Records(r => r with
        {
            Planes = [.. r.Planes, new(plane, "RefPlane", 12, [0, 0, 0], [0, 1, 0])],
            Dimensions = [.. r.Dimensions, SyntheticFamily.Linear(45, 1, 12, [(4, 0, -1), (plane, 0, -1)], [0], [shift], [0])],
            Sweeps = [r.Sweeps![0] with { PathHost = new(plane, -1, -1) }],
            Referrers = [.. r.Referrers, new(45, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", plane)],
        }, cuff: cuff));
        FamilySolution Shifted(double by) => FamilySolver.Solve(model, new Dictionary<long, double>(Type(Saved)) { [shift] = by });

        Assert.Null(Shifted(0).Refusal);
        var moved = Shifted(0.7);
        if (cuff) Assert.Equal("unverified-anchor", moved.Refusal?.Code);
        else Assert.All(model.Sweeps[0].Path, vertex => Assert.Equal(0.7, moved.Positions![vertex.Y], 9));
    }

    // What the file does not say outright is no leg: the sketch and the pipe are left to the rules that refuse them.
    public static TheoryData<string> Unproven => new()
    {
        "a length no label gives", "no locked angle to a plane", "a stub held otherwise", "a stub of another length", "a start not locked",
        "a start on one plane only", "a start off its plane", "rays that are not the angle", "an angle beyond a half turn", "an angle of no size",
        "another angle on the stub", "an angle measured as driven", "a third line in the sketch", "the length measured to the stub", "the leg joined elsewhere",
        "a lock with a gap", "a lock of unknown flags", "a lock at the far end", "two locks across one axis", "a length not as drawn",
        "a length of unknown flags", "a stub not at its angle", "a held angle that is labelled", "an angle of unknown flags", "an angle not as drawn",
        "no rays", "a stub that starts elsewhere", "a path run from the far end", "a line the edge of which another copies", "a text on the pipe",
        "a sketch on the pipe", "a connector on the pipe", "a stub that is an axis of revolution", "a third constraint", "a leg joined to a third line",
        "a stub that starts beside the leg", "a stub out of the plane of the sketch", "a start locked to the plane of the sketch", "an angle of three sides",
        "a held angle measured as driven", "a held angle of unknown flags", "a held angle to the stub as a point", "a held angle to a point of the plane",
        "a held angle to the plane of the sketch", "another angle on the plane", "an angle a turn more than drawn", "three rays",
        "an angle that only its cosine shows", "an angle that only its sine shows", "rays too short to show a side", "a leg along the stub",
        "a copy of the leg as an edge", "a leg drawn along an axis", "a pipe turned with its sketch", "a profile a loaded family draws",
        "a lock between the joined endpoints", "a length segment of unknown flags", "two distinct start joins",
        "a held angle naming the stub twice",
    };

    private static FamilyRecords Dimension(FamilyRecords records, int id, Func<FamilyDimensionRecord, FamilyDimensionRecord> change) =>
        records with { Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == id ? change(dimension) : dimension)] };

    private static FamilyRecords Turned(FamilyRecords records, int id, Func<FamilyAngularDimension, FamilyAngularDimension> change) =>
        records with { AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == id ? change(angle) : angle)] };

    // The stub drawn exactly along the leg, a sixteenth of its length: the leg is on no side of it, whatever small angle the label says.
    private static FamilyRecords AlongTheStub(FamilyRecords records)
    {
        double[] start = [-1, 0, 0], drawn = records.Lines.Single(line => line.Id == Leg).End;
        double[] tip = [.. start.Select((c, axis) => c + (drawn[axis] - c) / 24)];
        double[] far = [.. start.Select((c, axis) => c + 16 * (tip[axis] - c))];
        double length = Math.Sqrt(far.Zip(start, (a, b) => (a - b) * (a - b)).Sum());
        records = records.WithLine(Leg, line => line with { End = far }).WithLine(Stub, line => line with { End = tip }) with
        {
            Constraints = [.. records.Constraints.Select(c => c.ClassName == "VarSketchDistConstrObj" ? c with { Distance = length / 16 } : c)],
        };
        records = Dimension(records, LegLength, dimension => dimension with { SegmentValues = [length] });
        records = Turned(records, Holding, angle => angle with { Value = Math.Asin(Math.Abs(far[2]) / length) });
        return Turned(records, Turning, angle => angle with { Value = 1.5e-6, Rays = [tip, far] });
    }

    [Theory]
    [MemberData(nameof(Unproven))]
    public void AnythingNotProvenIsNotTakenAsALeg(string what)
    {
        var records = Records(r => what switch
        {
            "a length no label gives" => r with { Dimensions = [.. r.Dimensions.Select(d => d.Id == LegLength ? d with { ParameterIds = [-1] } : d)] },
            "no locked angle to a plane" => r with { AngularDimensions = [.. r.AngularDimensions!.Where(angle => angle.Id != Holding)] },
            "a stub held otherwise" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Holding ? angle with { SegmentFlags = FamilyRules.UnlockedSegmentFlag } : angle)],
            },
            "a stub of another length" => r with
            {
                Constraints = [.. r.Constraints.Select(c => c.ClassName == "VarSketchDistConstrObj" ? c with { Distance = StubReach * 2 } : c)],
            },
            "a start not locked" => r with
            {
                Dimensions = [.. r.Dimensions.Select(d => d.Id == LockStartX ? d with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : d)],
            },
            "a start on one plane only" => r with { Dimensions = [.. r.Dimensions.Where(d => d.Id != LockStartZ)] },
            "a start off its plane" => r with
            {
                Planes = [.. r.Planes.Select(plane => plane.ElementId == Across ? plane with { Origin = [0, 0, 0.1] } : plane)],
            },
            "rays that are not the angle" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Turning ? angle with { Rays = [[0, 0, 1], [1, 0, 0]] } : angle)],
            },
            "an angle beyond a half turn" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Turning ? angle with { Value = 4.0 } : angle)],
            },
            "an angle of no size" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Turning ? angle with { Value = 0 } : angle)],
            },
            "another angle on the stub" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!, new(Holding + 1, [new(Stub, 0, -1), new(StartX, 0, -1)], -1, Math.PI / 2, 12, FamilyRules.LockedSegmentFlag, false)],
            },
            "an angle measured as driven" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!.Select(angle => angle.Id == Turning ? angle with { Driven = true } : angle)],
            },
            "a third line in the sketch" => r with { Lines = [.. r.Lines, new(Stub + 1, 60, true, [-1, 0, 0], [-1, 0, 0.5])] },
            "a lock with a gap" => Dimension(r, LockStartX, d => d with { SegmentValues = [0.1] }),
            "a lock of unknown flags" => Dimension(r, LockStartX, d => d with { Flags = 1 << 20 }),
            "a lock at the far end" => Dimension(r, LockStartX, d => d with { References = [new(Leg, 0, 1), new(StartX, 0, -1)] }),
            "two locks across one axis" => Dimension(r, LockStartZ, d => d with { Axis = [1, 0, 0], References = [new(Leg, 0, 0), new(StartX, 0, -1)] }),
            "a length not as drawn" => Dimension(r, LegLength, d => d with { SegmentValues = [Reach + 0.1] }),
            "a length of unknown flags" => Dimension(r, LegLength, d => d with { Flags = 1 << 20 }),
            "a length segment of unknown flags" => Dimension(r, LegLength, d => d with { SegmentFlags = [1 << 20] }),
            "a lock between the joined endpoints" => r with
            {
                Dimensions = [.. r.Dimensions, SyntheticFamily.Alignment(45, 0, (Leg, 0, 0), (Stub, 0, 0))
                    with { SegmentFlags = [FamilyRules.LockedSegmentFlag] }],
            },
            "two distinct start joins" => r with
            {
                Joints = [.. r.Joints.Where(joint => joint.LineId != Stub), new(Stub, 1, Leg, 0)],
            },
            "a stub not at its angle" => Turned(r, Holding, angle => angle with { Value = 2 * Slope }),
            "a held angle that is labelled" => Turned(r, Holding, angle => angle with { ParameterId = 150 }),
            "an angle of unknown flags" => Turned(r, Turning, angle => angle with { Flags = 1 << 20 }),
            "an angle not as drawn" => Turned(r, Turning, angle => angle with { Value = Saved + 0.01 }),
            "no rays" => Turned(r, Turning, angle => angle with { Rays = null }),
            "a stub that starts elsewhere" => r.WithLine(Stub, line => line with { Start = [-1, 0, 0.2], End = [line.End[0], 0, line.End[2] + 0.2] }),
            "a path run from the far end" => r with { Sweeps = [r.Sweeps![0] with { Path = [new(Leg, true)] }] },
            "a line the edge of which another copies" => r with { SweepEdges = new Dictionary<int, FamilySweepEdge> { [999] = new(r.Sweeps![0].Id, 0, 0, 1, false, false) } },
            "a text on the pipe" => r with
            {
                Texts = [new(90, -1, -1, [-1, 0, 0], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], HostPlane, new(r.Sweeps![0].Id, CapTag, -1), [0, 0, 1], Shown: true)],
            },
            "a sketch on the pipe" => r with
            {
                SketchPlanes = new Dictionary<int, FamilySketchPlane> { [HostPlane] = new([0, 0, 1], new(r.Sweeps![0].Id, CapTag, -1)) },
            },
            "a connector on the pipe" => r with
            {
                Connectors = new Dictionary<int, FamilyConnectorRecord> { [90] = new(r.Sweeps![0].Id, new Dictionary<int, double[]>(), false) },
            },
            "the length measured to the stub" => r with
            {
                Dimensions = [.. r.Dimensions.Select(d => d.Id == LegLength ? d with { References = [new(Stub, 0, 0), new(Stub, 0, 1)] } : d)],
            },
            "a stub that is an axis of revolution" => r.WithLine(Stub, line => line with { IsRevolutionAxis = true }),
            "a third constraint" => r with { Constraints = [.. r.Constraints, new(60, "VarSketchHVConstrObj", Stub)] },
            "a leg joined to a third line" => r with { Joints = [.. r.Joints, new(Leg, 1, 999, 0)] },
            "a stub that starts beside the leg" => r.WithLine(Stub, line => line with { Start = [line.Start[0] + 0.01, 0, line.Start[2]] }),
            "a stub out of the plane of the sketch" => Turned(r.WithLine(Stub, line => line with { End = [line.End[0], 1e-5, line.End[2]] }),
                Turning, angle => angle with { Rays = [[angle.Rays![0][0], 1e-5, angle.Rays[0][2]], angle.Rays[1]] }),
            "a start locked to the plane of the sketch" => Dimension(r, LockStartZ, d => d with { Axis = [0, 1, 0], References = [new(Leg, 0, 0), new(4, 0, -1)] }),
            "an angle of three sides" => Turned(r, Turning, angle => angle with { References = [.. angle.References, new(StartX, 0, -1)] }),
            "a held angle measured as driven" => Turned(r, Holding, angle => angle with { Driven = true }),
            "a held angle of unknown flags" => Turned(r, Holding, angle => angle with { Flags = 1 << 20 }),
            "a held angle to the stub as a point" => Turned(r, Holding, angle => angle with { References = [new(Stub, 0, 0), new(Across, 0, -1)] }),
            "a held angle to a point of the plane" => Turned(r, Holding, angle => angle with { References = [new(Stub, 0, -1), new(Across, 0, 0)] }),
            "a held angle naming the stub twice" => Turned(r, Holding, angle => angle with { References = [new(Stub, 0, -1), new(Stub, 0, -1)] }),
            "a held angle to the plane of the sketch" => Turned(r, Holding, angle => angle with { Value = 0, References = [new(Stub, 0, -1), new(4, 0, -1)] }),
            "another angle on the plane" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!, new(Holding + 1, [new(Across, 0, -1), new(StartX, 0, -1)], -1, Math.PI / 2, 12, FamilyRules.LockedSegmentFlag, false)],
            },
            "an angle a turn more than drawn" => Turned(r, Turning, angle => angle with { Value = Saved + 2 * Math.PI }),
            "three rays" => Turned(r, Turning, angle => angle with { Rays = [.. angle.Rays!, angle.Rays![1]] }),
            "an angle that only its cosine shows" => Turned(r, Turning, angle => angle with { Value = Math.PI - Saved }),
            "an angle that only its sine shows" => Turned(Records(angle: 1e-4), Turning, angle => angle with { Value = 5e-4 }),
            "rays too short to show a side" => Turned(r, Turning, angle => angle with
            {
                Rays = [.. new[] { StubRun, Run(Saved) }.Select(side => new[] { -1 + 5e-7 * side[0], 0, 5e-7 * side[1] })],
            }),
            "a leg along the stub" => AlongTheStub(r),
            "a copy of the leg as an edge" => r with { EdgeCopies = new Dictionary<int, FamilyEdgeCopy> { [999] = new(0, false, Leg) } },
            "a leg drawn along an axis" => Records(angle: Slope + Math.PI / 2),
            "a pipe turned with its sketch" => r with { Turned = new(0.1, new HashSet<int>(), new HashSet<int> { r.Sweeps![0].Id }, new HashSet<int>(), new HashSet<int>(), new HashSet<int>()) },
            "a profile a loaded family draws" => r with
            {
                Lines = [.. r.Lines.Where(line => line.SketchId != 70)],
                Joints = [.. r.Joints.Where(joint => joint.LineId is Leg or Stub)],
                Constraints = [.. r.Constraints.Where(constraint => constraint.SketchId != 70)],
                Dimensions = [.. r.Dimensions.Where(dimension => dimension.Id is not (84 or 86))],
                RadialDimensions = [],
                Referrers = [.. r.Referrers.Where(referrer => referrer.RecordId is not (81 or 82 or 90 or 91) && referrer.TargetId != 70)],
                Sweeps = [r.Sweeps![0] with
                {
                    ProfileSketchId = 0, Loops = [], SideFaces = new Dictionary<int, FamilySideFace>(), Leveled = true,
                    ProfileNormal = [0, 0, 1], ProfilePlanes = [r.Sweeps[0].ProfilePlanes[0] with { Normal = [0, 0, 1] }],
                    Loaded = SyntheticLoadedProfile.Circle() with { Origin = r.Sweeps[0].ProfileOrigin },
                }],
            },
            _ => r with { Joints = [.. r.Joints.Where(joint => joint.LineId < 0), new(Leg, 1, Stub, 0)] },
        });

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    // A cuff that does not stand on the start cap, square to the leg, at the start, is refused with the leg it would turn with.
    public static TheoryData<string> Cuffs => new()
    {
        "on the cap at the far end", "not on the start", "turned off the leg", "turned about another axis", "also on the side", "measured to", "hidden",
        "turned round", "on a plane that is not square to the leg", "held at an angle", "on a point of the cap", "a member of an array",
        "beside a hidden one on the leg",
    };

    [Theory]
    [MemberData(nameof(Cuffs))]
    public void ACuffThatDoesNotStandOnTheStartCapIsRefused(string what)
    {
        var records = Records(r => what switch
        {
            "on the cap at the far end" => r with
            {
                Instances = [r.Instances![0] with { Host = new(r.Sweeps![0].Id, CapTag + 1, -1) }],
            },
            "not on the start" => r with { Instances = [r.Instances![0] with { Origin = [-1, 0, 0.1] }] },
            "turned off the leg" => r with
            {
                Instances = [r.Instances![0] with { Basis = [r.Instances[0].Basis[0], r.Instances[0].Basis[1], [0, 0, 1]] }],
            },
            "turned about another axis" => r with
            {
                Instances = [r.Instances![0] with { Basis = [r.Instances[0].Basis[1], r.Instances[0].Basis[0], r.Instances[0].Basis[2]] }],
            },
            "beside a hidden one on the leg" => r with { Instances = [.. r.Instances!, r.Instances![0] with { Id = Instance + 1, Host = new(Leg, -1, -1), Shown = false }] },
            "a member of an array" => r with
            {
                Instances = [.. r.Instances!, r.Instances![0] with { Id = Instance + 1 }],
                Arrays = [new(500, null, [501, 502], [], false)],
                Referrers =
                [
                    .. r.Referrers, new(501, "ElementGroup", FamilyEmptyContent.GroupMemberField, Instance),
                    new(502, "ElementGroup", FamilyEmptyContent.GroupMemberField, Instance + 1),
                ],
            },
            "on a point of the cap" => r with { Instances = [r.Instances![0] with { Host = new(r.Sweeps![0].Id, CapTag, 0) }] },
            "hidden" => r with { Instances = [r.Instances![0] with { Shown = false }] },
            "turned round" => r with
            {
                Instances = [r.Instances![0] with { Basis = [[.. r.Instances[0].Basis[0].Select(c => -c)], r.Instances[0].Basis[1], [.. r.Instances[0].Basis[2].Select(c => -c)]] }],
            },
            "on a plane that is not square to the leg" => r with { Instances = [r.Instances![0] with { HostNormal = [0, 0, 1] }] },
            "held at an angle" => r with
            {
                AngularDimensions = [.. r.AngularDimensions!, new(Holding + 1, [new(Instance, 0, -1), new(StartX, 0, -1)], -1, 1, 12, FamilyRules.LockedSegmentFlag, false)],
            },
            "measured to" => r with { Dimensions = [.. r.Dimensions, SyntheticFamily.Alignment(45, 0, (StartX, 0, -1), (Instance, 0, -1))] },
            _ => r with
            {
                Instances = [.. r.Instances!, r.Instances![0] with { Id = Instance + 1, Host = new(r.Sweeps![0].Id, CapTag + 1, -1) }],
            },
        }, cuff: true);

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    // The same two lines in a sketch of their own, which no form stands on, on the planes of the pipe's path.
    private static FamilyRecords Referenced(Func<FamilyRecords, FamilyRecords>? change = null)
    {
        const int sketch = 65, leg = 66, stub = 67;
        double[] start = [-1, 0, 0], run = Run(Saved);
        double[] far = [start[0] + Reach * run[0], 0, start[2] + Reach * run[1]];
        double[] tip = [start[0] + StubReach * StubRun[0], 0, start[2] + StubReach * StubRun[1]];
        var round = SyntheticSweep.Round();
        var records = round with
        {
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [sketch] = new([0, 1, 0], null) },
            Lines = [.. round.Lines, new(leg, sketch, true, start, far), new(stub, sketch, true, start, tip)],
            Joints = [.. round.Joints, new(leg, 0, stub, 0), new(stub, 0, leg, 0)],
            Constraints = [.. round.Constraints, new(sketch, "VarSketchPPConstrObj"), new(sketch, "VarSketchDistConstrObj", stub, Distance: StubReach)],
            Dimensions =
            [
                .. round.Dimensions,
                SyntheticFamily.Alignment(LockStartX, 0, (leg, 0, 0), (StartX, 0, -1)) with { SegmentFlags = [FamilyRules.LockedSegmentFlag] },
                SyntheticFamily.Alignment(LockStartZ, 2, (leg, 0, 0), (Across, 0, -1)) with { SegmentFlags = [FamilyRules.LockedSegmentFlag] },
                SyntheticFamily.Linear(LegLength, 0, 12, [(leg, 0, 0), (leg, 0, 1)], [0], [Length], [Reach]),
            ],
            AngularDimensions =
            [
                new(Turning, [new(stub, 0, -1), new(leg, 0, -1)], Angle, Saved, 12, FamilyRules.UnlockedSegmentFlag, false) { Rays = [tip, far] },
                new(Holding, [new(stub, 0, -1), new(Across, 0, -1)], -1, Slope, 12, FamilyRules.LockedSegmentFlag, false),
            ],
        };
        return change == null ? records : change(records);
    }

    [Fact]
    public void ALegNoFormStandsOnPlacesNothing()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Referenced());

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.DoesNotContain(model!.Equations, equation => equation.SourceElementId is LegLength or Turning or Holding);
    }

    [Theory]
    [InlineData("something else names a line")]
    [InlineData("a form is drawn on the sketch")]
    [InlineData("a stub held otherwise")]
    [InlineData("a stub that starts beside the leg")]
    [InlineData("a sketch plane names a line while something stands on its sketch")]
    public void ALegSomethingMayFollowIsNotSetAside(string what)
    {
        var records = Referenced(r => what switch
        {
            "something else names a line" => r with { Referrers = [.. r.Referrers, new(999, "Dimension", "GeomRef.m_elemId", 66)] },
            "a form is drawn on the sketch" => r with
            {
                SketchPlanes = new Dictionary<int, FamilySketchPlane>(r.SketchPlanes) { [HostPlane] = new([0, 1, 0], new(66, -1, -1)) },
                Referrers = [.. r.Referrers, new(HostPlane, "SketchPlane", "GeomRef.m_elemId", 66)],
            },
            "a stub that starts beside the leg" => r.WithLine(67, line => line with { Start = [line.Start[0] + 0.01, 0, line.Start[2]] }),
            "a sketch plane names a line while something stands on its sketch" => r with
            {
                SketchPlanes = new Dictionary<int, FamilySketchPlane>(r.SketchPlanes) { [HostPlane] = new([0, 1, 0], new(65, -1, -1)) },
                Referrers = [.. r.Referrers, new(HostPlane, "SketchPlane", "GeomRef.m_elemId", 66)],
            },
            _ => r with { AngularDimensions = [r.AngularDimensions![0]] },
        });

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.NotNull(refusal);
    }
}
