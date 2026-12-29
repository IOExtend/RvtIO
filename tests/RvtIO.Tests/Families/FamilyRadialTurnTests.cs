using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>An arc of a segmented path with no angle of its own: two radius lines measure it.</summary>
public class FamilyRadialTurnTests
{
    // The turned arc of SyntheticSweep (centre (-0.5, 0, 0), radius 0.5, held end at (-1, 0, 0)) without its end-angle constraint
    // and its own angle, but for two radius lines with an angle between them, and the centre on the level.
    internal static FamilyRecords Radial(double angle, double segment = 1.2, bool backwards = false)
    {
        var records = SyntheticSweep.Turned(angle, backwards);
        double far = Math.PI - angle;
        double[] centre = [-0.5, 0, 0], near = [-1, 0, 0], away = [-0.5 + 0.5 * Math.Cos(far), 0, 0.5 * Math.Sin(far)];
        int held = backwards ? 1 : 0;
        return records with
        {
            Lines = [.. records.Lines, new(167, 60, true, centre, held == 0 ? near : away), new(168, 60, true, centre, held == 0 ? away : near)],
            Joints = [.. records.Joints, new(167, 1, 65, 0), new(168, 1, 65, 1), new(167, 0, 168, 0)],
            ArcEndAngles = [],
            Constraints = [.. records.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj")],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(95, 2, (7, 0, -1), (65, 1, -1))],
            AngularDimensions = [new(93, [new(167, 0, -1), new(168, 0, -1)], SyntheticSweep.SweepAngle, angle, 12, 0, false)],
            Referrers = [.. records.Referrers.Where(referrer => referrer.RecordId != 93),
                new(93, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 167), new(93, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 60)],
            Sweeps = [records.Sweeps![0] with { MaxSegment = segment }],
        };
    }

    [Fact]
    public void Builds()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Radial(0.7));
        Assert.True(model != null, refusal?.Code + " " + refusal?.Detail);
    }

    private static List<double[]> Caps(FamilyRecords records, double angle, double radius = 0.5)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double>
            { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [SyntheticSweep.Bend] = radius, [SyntheticSweep.SweepAngle] = angle });
        if (solution.Refusal != null) return [];
        var sweep = Assert.Single(model!.Sweeps);
        Assert.True(FamilySweepBuilder.Holds(sweep, solution.Positions!, [.. model.Variables.Select(v => v.Stored)]));
        return [.. FamilySweepBuilder.Faces(sweep, solution.Positions!, 48).Where(face => face.OuterVertices!.Count == 48)
            .Select(face => (double[])[.. Enumerable.Range(0, 3).Select(axis => face.OuterVertices!.Average(vertex => vertex[axis]))])];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypesMoveTheFarEnd(bool backwards)
    {
        foreach (double angle in new[] { 0.4, 0.7, 1.1 })
        {
            var caps = Caps(Radial(0.7, 1.2, backwards), angle);
            double[] stop = [-0.5 - 0.5 * Math.Cos(angle), 0, 0.5 * Math.Sin(angle)];
            Assert.Equal(2, caps.Count);
            Assert.Contains(caps, cap => cap.Zip([-1.0, 0, 0], (a, b) => Math.Abs(a - b)).All(d => d < 1e-9));
            Assert.Contains(caps, cap => cap.Zip(stop, (a, b) => Math.Abs(a - b)).All(d => d < 1e-9));
        }
    }

    private (FamilyModel? Model, RvtFamilyRefusal? Refusal) With(Func<FamilyRecords, FamilyRecords> change, double angle = 0.7)
    {
        var (model, refusal) = FamilyModelBuilder.Build(change(Radial(angle)));
        return (model, refusal);
    }

    // A second angle on a radius line, to the level, with a label of its own.
    [Theory]
    [InlineData(167)]
    [InlineData(168)]
    public void AnAngleToThePlaneOnARadiusLine(int line)
    {
        var (model, refusal) = With(records => records with
        {
            AngularDimensions = [.. records.AngularDimensions!, new(97, [new(line, 0, -1), new(7, 0, -1)], 120, line == 167 ? 0 : 0.7, 12, 0, false)],
            Referrers = [.. records.Referrers, new(97, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", line), new(97, "AngularDim", "SketchMembership.GroupMembership.m_groupId", 60)],
        });
        Assert.True(refusal != null, "built");
    }

    [Theory]
    [InlineData(65, 1)]
    [InlineData(168, 1)]
    [InlineData(168, 0)]
    [InlineData(167, 1)]
    public void SomethingStandingOnAnEndOfTheTurn(int line, int end)
    {
        var (model, refusal) = With(records => records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 12, [-0.5, 0, 0], [1, 0, 0])],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(98, 0, (9, 0, -1), (line, 0, end))],
        });
        Assert.True(refusal != null, $"built with something on {line} end {end}");
    }

    [Theory]
    [InlineData(167)]
    [InlineData(168)]
    public void ALengthOnARadiusLineWithALabelOfItsOwn(int line)
    {
        var (model, refusal) = With(records => records with
        {
            Dimensions = [.. records.Dimensions, SyntheticFamily.Linear(99, 0, 12, [(line, 0, 0), (line, 0, 1)], [1], [130], [0.5])],
        });
        if (model == null) return;
        foreach (double other in new[] { 0.5, 0.8 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double>
                { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [SyntheticSweep.Bend] = 0.5, [SyntheticSweep.SweepAngle] = 0.7, [130] = other });
            Assert.True(other == 0.5 || solution.Refusal != null, $"{line} with {other}: solved");
        }
    }

    // The same turn drawn downwards (the plane of the path mirrored in the level).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMirroredTurn(bool backwards)
    {
        var records = Radial(0.7, 1.2, backwards);
        double[] Mirror(double[] point) => [point[0], point[1], -point[2]];
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line with { Start = Mirror(line.Start), End = Mirror(line.End),
                Arc = line.Arc is { } arc ? arc with { YAxis = Mirror(arc.YAxis) } : null })],
            Sweeps = [.. records.Sweeps!.Select(sweep => sweep with { ProfileNormal = Mirror(sweep.ProfileNormal) })],
        };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model != null, refusal?.Code + " " + refusal?.Detail);
        foreach (double angle in new[] { 0.4, 0.7, 1.1 })
        {
            var caps = Caps(records, angle);
            double[] stop = [-0.5 - 0.5 * Math.Cos(angle), 0, -0.5 * Math.Sin(angle)];
            Assert.Contains(caps, cap => cap.Zip([-1.0, 0, 0], (a, b) => Math.Abs(a - b)).All(d => d < 1e-9));
            Assert.Contains(caps, cap => cap.Zip(stop, (a, b) => Math.Abs(a - b)).All(d => d < 1e-9));
        }
    }

    public static IEnumerable<object[]> Others()
    {
        yield return ["pi"];
        yield return ["elbow"];
        yield return ["bent"];
        yield return ["bentTangent"];
        yield return ["round"];
        yield return ["folded"];
    }

    [Theory]
    [MemberData(nameof(Others))]
    public void ASegmentedPathThatIsNotOneArcIsRefused(string which)
    {
        var records = which switch
        {
            "pi" => SyntheticSweep.Pi(),
            "elbow" => SyntheticSweep.Elbow(),
            "bent" => SyntheticSweep.Bent(),
            "bentTangent" => SyntheticSweep.Bent(tangents: true),
            _ => SyntheticSweep.Round(),
        };
        records = records with { Sweeps = [records.Sweeps![0] with { MaxSegment = 0.7 }] };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(model);
    }

    [Fact]
    public void ASegmentedTurnWithMiddleProfileIsNotComputed()
    {
        var records = SyntheticSweep.Middle(0.7);
        records = records with { Sweeps = [records.Sweeps![0] with { MaxSegment = 1.2 }] };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        if (model == null) return;
        foreach (double angle in new[] { 0.4, 0.7 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double>
                { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [SyntheticSweep.Bend] = 0.5, [SyntheticSweep.SweepAngle] = angle });
            Assert.Null(solution.Refusal);
            Assert.False(FamilySweepBuilder.Holds(Assert.Single(model.Sweeps), solution.Positions!, [.. model.Variables.Select(v => v.Stored)]));
        }
    }

    [Fact]
    public void ATurnWithAHeldEndAndOwnAngleMoreThanTheLargest()
    {
        var records = SyntheticSweep.Turned(1.5);
        records = records with { Sweeps = [records.Sweeps![0] with { MaxSegment = 1.2 }] };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.NotNull(model);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double>
            { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [SyntheticSweep.Bend] = 0.5, [SyntheticSweep.SweepAngle] = 1.0 });
        Assert.Null(solution.Refusal);
        Assert.True(FamilySweepBuilder.Holds(Assert.Single(model!.Sweeps), solution.Positions!, [.. model.Variables.Select(v => v.Stored)]));
    }

    // The radius lines drawn from the arc to the centre, the dimension naming them the other way round.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RadiusLinesDrawnTheOtherWayRound(bool reversedLines, bool swappedDimension)
    {
        var records = Radial(0.7);
        if (reversedLines)
            records = records with
            {
                Lines = [.. records.Lines.Select(line => line.Id is 167 or 168 ? line with { Start = line.End, End = line.Start } : line)],
                Joints = [.. records.Joints.Where(joint => joint.LineId is not (167 or 168)), new(167, 0, 65, 0), new(168, 0, 65, 1), new(167, 1, 168, 1)],
            };
        if (swappedDimension)
            records = records with { AngularDimensions = [new(93, [new(168, 0, -1), new(167, 0, -1)], SyntheticSweep.SweepAngle, 0.7, 12, 0, false)] };
        foreach (double angle in new[] { 0.4, 0.7, 1.1 })
        {
            var caps = Caps(records, angle);
            double[] stop = [-0.5 - 0.5 * Math.Cos(angle), 0, 0.5 * Math.Sin(angle)];
            Assert.Contains(caps, cap => cap.Zip([-1.0, 0, 0], (a, b) => Math.Abs(a - b)).All(d => d < 1e-9));
            Assert.Contains(caps, cap => cap.Zip(stop, (a, b) => Math.Abs(a - b)).All(d => d < 1e-9));
        }
    }

    // A parameter bound to the largest angle or the flag holds the value the file has, and a type that gives another is refused.
    [Theory]
    [InlineData(-1001819, 1.2, 1.2, true)]
    [InlineData(-1001819, 1.2, 0.8, false)]
    [InlineData(-1001819, 1.2, 1.5, false)]
    [InlineData(-1001820, 1, 1, true)]
    [InlineData(-1001820, 1, 0, false)]
    public void ASegmentationParameterHoldsItsStoredValue(long property, double stored, double given, bool computed)
    {
        var records = Radial(0.7) with { Associations = [.. Radial(0.7).Associations, new FamilyAssociation(50, property, 130)] };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        var solution = FamilySolver.Solve(model!, new Dictionary<long, double>
            { [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [SyntheticSweep.Bend] = 0.5, [SyntheticSweep.SweepAngle] = 0.7, [130] = given });
        Assert.Equal(computed, solution.Refusal == null);
    }

    // The two lines meet where the angle between them is the angle of the arc, which is not the centre: they say nothing of the arc.
    [Fact]
    public void RadiusLinesThatMeetOffTheCentreAreNotTheTurn()
    {
        var records = Radial(0.7);
        double[] meet = [-0.6062066210571513, 0, 0.31520204282742836];
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line.Id is 167 or 168 ? line with { Start = meet } : line)],
        };
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model == null, "built");
    }
}
