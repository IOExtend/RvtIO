using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A profile drawn on a leg along no axis, which an arc rounds, stands where the leg starts (<see cref="FamilySweep.ProfileAt"/>):
/// the sweep is the one of the same profile drawn on the upright leg.</summary>
public class FamilyProfileOnRoundedLegTests
{
    internal const int Upright = 62, Slant = 66, FixedSlant = 61;
    private const long Angle = 132, Length = 133;

    /// <summary>The family with the profile replaced by a circle of radius 0.1 square to the leg <paramref name="leg"/> at
    /// <paramref name="stand"/>, <paramref name="aside"/> from the path along <paramref name="side"/>.</summary>
    internal static FamilyRecords Circle(FamilyRecords records, int leg, double[] stand, double[] run, double[] side, double aside)
    {
        double[] centre = [stand[0] + aside * side[0], 0, stand[2] + aside * side[2]];
        FamilyArc Half(double from) => new(centre, side, [0, 1, 0], 0.1, from, from + Math.PI);
        double[] east = [centre[0] + 0.1 * side[0], 0, centre[2] + 0.1 * side[2]], west = [centre[0] - 0.1 * side[0], 0, centre[2] - 0.1 * side[2]];
        return records with
        {
            Lines = [.. records.Lines.Where(line => line.SketchId != 70),
                new(77, 70, false, east, east, Half(0) with { EndAngle = 0 }),
                new(-1, 70, false, east, west, Half(0), 77), new(-2, 70, false, west, east, Half(Math.PI), 77)],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (84 or 86)),
                SyntheticFamily.Alignment(84, 1, (81, 0, -1), (77, 1, -1)),
                SyntheticFamily.Linear(86, 0, 12, [(82, 0, -1), (77, 1, -1)], [FamilyRules.LockedSegmentFlag], [-1], [aside]) with { Axis = side },
            ],
            Referrers = [.. records.Referrers.Select(referrer => referrer is { RecordId: 80, Field: "ProfileRefPlane.m_curveElemId" }
                ? referrer with { TargetId = leg } : referrer)],
            Sweeps = [records.Sweeps![0] with
            {
                ProfileOrigin = stand, ProfileNormal = run, ProfileLine = leg,
                ProfilePlanes = [new(80, "ProfileRefPlane", 12, stand, run), new(81, "ProfileRefPlane", 12, stand, [0, 1, 0]), new(82, "ProfileRefPlane", 12, stand, side)],
            }],
        };
    }

    /// <summary>The turned bend with that circle on its leaning leg, where the arc ends.</summary>
    internal static FamilyRecords OnTurnedLeg(double aside)
    {
        const double saved = 0.6, radius = 0.4;
        double sin = Math.Sin(saved), cos = Math.Cos(saved);
        return Circle(FamilyTurnedBendTests.Records(), Slant, [radius - radius * cos, 0, 1 + radius * sin], [sin, 0, cos], [cos, 0, -sin], aside);
    }

    private static double Volume(FamilyRecords records, bool leaning, params (long, double)[] type)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(model != null, $"{refusal?.Code} {refusal?.Detail}");
        Assert.Equal(leaning, model.Sweeps[0].ProfileAt >= 0);
        var solution = FamilySolver.Solve(model, type.ToDictionary(item => item.Item1, item => item.Item2));
        Assert.True(solution.Refusal == null, $"{solution.Refusal?.Code} {solution.Refusal?.Detail}");
        return SyntheticSweep.Volume(FamilySweepBuilder.Faces(model.Sweeps[0], solution.Positions!, 720));
    }

    [Theory]
    [InlineData(0.6, 1, 0.4, 0)]
    [InlineData(0.6, 1, 0.4, 0.3)]
    [InlineData(0.9, 1.3, 0.5, 0.3)]
    [InlineData(0.3, 1.5, 0.45, -0.2)]
    public void OnTheLegOfABendThatALabelTurns(double angle, double length, double radius, double aside)
    {
        (long, double)[] type = [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (SyntheticSweep.Bend, radius), (Angle, angle), (Length, length)];
        var upright = Circle(FamilyTurnedBendTests.Records(), Upright, [0, 0, 0], [0, 0, 1], [1, 0, 0], aside);

        Assert.Equal(Volume(upright, false, type), Volume(OnTurnedLeg(aside), true, type), 1e-9);
    }

    [Theory]
    [InlineData(2, 0.15)]
    [InlineData(3, -0.1)]
    public void OnTheLegOfABendThatKeepsItsPlace(double height, double aside)
    {
        double d = Math.Sqrt(0.5);
        (long, double)[] type = [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, height), (SyntheticSweep.Depth, 0.2)];
        var upright = Circle(FamilyFixedBendTests.Records(), Upright, [0, 0, 1], [0, 0, 1], [1, 0, 0], aside);
        var leaning = Circle(FamilyFixedBendTests.Records(), FixedSlant, [-0.4 + 0.4 * d - 0.6, 0, 1 - 0.4 * d - 0.6], [d, 0, d], [d, 0, -d], aside);

        Assert.Equal(Volume(upright, false, type), Volume(leaning, true, type), 1e-9);
    }
}

public partial class FamilyTypeProgramTests
{
    // The page draws a profile that stands where a rounded leg starts as C# does, from records through the model.
    [SkippableFact]
    public void AProfileOnTheLegOfATurnedBendIsDrawnAsInCSharp()
    {
        var (model, refusal) = FamilyModelBuilder.Build(FamilyProfileOnRoundedLegTests.OnTurnedLeg(0.15));
        Assert.True(model != null, $"{refusal?.Code} {refusal?.Detail}");
        (long, double)[] Type(double angle, double length, double radius) =>
            [(SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (SyntheticSweep.Bend, radius), (132, angle), (133, length)];

        Assert.Equal(["", "", ""], AssertSame(Prepared(model), Type(0.6, 1, 0.4), Type(0.9, 1.3, 0.5), Type(0.3, 1.5, 0.45)));
    }
}
