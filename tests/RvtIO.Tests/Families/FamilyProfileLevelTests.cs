using RvtIO.Families;
using Xunit;
using static RvtIO.Tests.Families.SyntheticSweep;

namespace RvtIO.Tests.Families;

/// <summary>The sweep of <see cref="Round(int?)"/> along a path of a leg up, a leg that leans from its top to the plane 9, and a leg
/// down, with the circle standing on the leaning leg, square to it: its planes lie across no axis (see FamilyProfileLevel).
/// The shape is checked against a closed form that does not read the sweep: the circle, cut into 720 facets, times the length of the
/// path of its centre, which is on the path.</summary>
public class FamilyProfileLevelTests
{
    private const long Rise = 120;
    private const double Rho = 0.1;

    // The leaning leg runs from (-1, 2) to (1, 2 + rise) in x and z; it stands square to the profile on the unit vector
    // (run along x, run along z): the profile plane contains the Y axis and the unit vector square to the run in the plane of the path.
    private static (double[] Run, double[] Side) Frame(double rise)
    {
        double length = Math.Sqrt(4 + rise * rise);
        return ([2 / length, 0, rise / length], [rise / length, 0, -2 / length]);
    }

    private static FamilyRecords Records(double rise = 0.5, bool reversed = false, bool flipped = false, double aside = 0)
    {
        var records = Round();
        var (run, side) = Frame(rise);
        double[] stand = [-1, 0, 2], centre = [-1 + aside * side[0], 0, 2 + aside * side[2]];
        FamilyArc Half(double from) => new(centre, side, [0, 1, 0], Rho, from, from + Math.PI);
        double[] East = [centre[0] + Rho * side[0], 0, centre[2] + Rho * side[2]], West = [centre[0] - Rho * side[0], 0, centre[2] - Rho * side[2]];
        var sweep = records.Sweeps![0];
        var lines = records.Lines.Where(line => line.Id is > 0 and < 70).Select(line => line.Id switch
        {
            62 => reversed ? line with { Start = [1, 0, 2 + rise], End = [-1, 0, 2] } : line with { Start = [-1, 0, 2], End = [1, 0, 2 + rise] },
            61 => line with { End = [-1, 0, 2] },
            63 => line with { Start = [1, 0, 2 + rise] },
            _ => line,
        }).ToList();
        return records with
        {
            Planes = [.. records.Planes, new(9, "RefPlane", 8, [0, 0, 2 + rise], [0, 0, 1])],
            Lines = [.. lines,
                new(77, 70, false, East, East, Half(0) with { EndAngle = 0 }),
                new(-1, 70, false, East, West, Half(0), 77), new(-2, 70, false, West, East, Half(Math.PI), 77)],
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (32 or 84 or 86)),
                SyntheticFamily.Alignment(32, 2, (8, 0, -1), (62, 0, reversed ? 1 : 0)),
                SyntheticFamily.Linear(35, 2, 8, [(8, 0, -1), (9, 0, -1)], [0], [Rise], [rise]),
                SyntheticFamily.Alignment(36, 2, (9, 0, -1), (62, 0, reversed ? 0 : 1)),
                SyntheticFamily.Alignment(84, 1, (81, 0, -1), (77, 1, -1)),
                aside == 0 ? SyntheticFamily.Alignment(86, 0, (82, 0, -1), (77, 1, -1)) with { Axis = side }
                    : SyntheticFamily.Linear(86, 0, 12, [(82, 0, -1), (77, 1, -1)], [FamilyRules.LockedSegmentFlag], [-1], [aside]) with { Axis = side },
            ],
            Joints = reversed
                ? [.. records.Joints.Where(joint => joint.LineId != 62 && joint.OtherLineId != 62), new(61, 1, 62, 1), new(62, 0, 63, 0)]
                : records.Joints,
            Referrers = [.. records.Referrers.Select(referrer => referrer is { RecordId: 80, Field: "ProfileRefPlane.m_curveElemId" }
                ? referrer with { TargetId = 62 } : referrer)],
            Sweeps = [sweep with
            {
                ProfileOrigin = stand, ProfileNormal = flipped ? [-run[0], 0, -run[2]] : run, ProfileLine = 62,
                Path = [.. sweep.Path.Select(curve => curve.LineId == 62 ? new FamilyProfileCurve(62, reversed) : curve)],
                ProfilePlanes = [new(80, "ProfileRefPlane", 12, stand, run), new(81, "ProfileRefPlane", 12, stand, [0, 1, 0]),
                    new(82, "ProfileRefPlane", 12, stand, side)],
            }],
        };
    }

    // The path of the centre: the leg up to the corner, the leaning leg and the leg down to the level.
    private static double Expected(double height, double width, double rise) =>
        360 * Rho * Rho * Math.Sin(2 * Math.PI / 720) * (height + Math.Sqrt(width * width + rise * rise) + height + rise);

    // The corners of the leaning leg are held by the planes 8 and 9 and by the legs at the planes 2 and 3; the types change its slope.
    [Theory]
    [InlineData(2, 2, 0.5, false, false)]
    [InlineData(3, 2, 0.5, false, false)]
    [InlineData(2, 2, 0.3, false, false)]
    [InlineData(2, 3, 0.5, false, false)]
    [InlineData(2.5, 3.5, 0.2, false, false)]
    [InlineData(2, 3, 0.5, true, false)]
    [InlineData(2, 3, 0.5, true, true)]
    [InlineData(2, 3, 0.5, false, true)]
    public void ACircleSquareToALeaningLegIsSweptAsTheClosedFormSays(double height, double width, double rise, bool reversed, bool flipped)
    {
        var faces = Faces(Records(0.5, reversed, flipped), 720, (Width, width), (Height, height), (Depth, 2 * Rho), (Rise, rise));

        Assert.Equal(Expected(height, width, rise), Volume(faces), 1e-9);
    }

    // The path of the centre of a profile 0.1 to the right of the path (the side of (dz, -dx) of each leg), each corner at the meeting
    // of the two moved legs, and the ends moved square to their legs.
    private static double AsideLength(double height, double width, double rise, double aside)
    {
        double[][] points = [[-width / 2, 0], [-width / 2, height], [width / 2, height + rise], [width / 2, 0]];
        double[] Run(int leg) => [points[leg + 1][0] - points[leg][0], points[leg + 1][1] - points[leg][1]];
        double[] Moved(int leg)
        {
            var run = Run(leg);
            double length = Math.Sqrt(run[0] * run[0] + run[1] * run[1]);
            return [points[leg][0] + aside * run[1] / length, points[leg][1] - aside * run[0] / length];
        }
        double[] Meet(int before, int after)
        {
            var (p, d, q, e) = (Moved(before), Run(before), Moved(after), Run(after));
            double t = ((q[0] - p[0]) * e[1] - (q[1] - p[1]) * e[0]) / (d[0] * e[1] - d[1] * e[0]);
            return [p[0] + t * d[0], p[1] + t * d[1]];
        }
        double[][] corners = [Moved(0), Meet(0, 1), Meet(1, 2), [Moved(2)[0] + Run(2)[0], Moved(2)[1] + Run(2)[1]]];
        return Enumerable.Range(0, 3).Sum(i => Math.Sqrt(Math.Pow(corners[i + 1][0] - corners[i][0], 2) + Math.Pow(corners[i + 1][1] - corners[i][1], 2)));
    }

    // A profile beside the path goes to the side of the leaning leg it is drawn from, as it does on every other leg.
    [Theory]
    [InlineData(2, 3, 0.5, 0.3, false)]
    [InlineData(2, 3, 0.5, -0.3, false)]
    [InlineData(2.5, 3.5, 0.2, 0.3, false)]
    [InlineData(2, 3, 0.5, 0.3, true)]
    public void ACircleBesideTheLeaningLegIsSweptToTheSameSideOfEveryLeg(double height, double width, double rise, double aside, bool reversed)
    {
        // The end legs are swept square to their ends: the ends of the path are not mitres, so the legs run to the corners moved aside.
        var faces = Faces(Records(0.5, reversed, false, aside), 720, (Width, width), (Height, height), (Depth, 2 * Rho), (Rise, rise));

        Assert.Equal(360 * Rho * Rho * Math.Sin(2 * Math.PI / 720) * AsideLength(height, width, rise, aside), Volume(faces), 1e-9);
    }

    // What is measured to the profile and to something else would go with the slope of the leg, which no model follows.
    [Fact]
    public void ADimensionBetweenTheProfileAndSomethingElseIsRefused() =>
        AssertRefused(Records().Add(SyntheticFamily.Linear(37, 0, 12, [(82, 0, -1), (2, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0.4])),
            "unsupported-construct", "profile of 50 measured by 37");

    // A leg whose two runs differ by one step of the last place is turned along the axis that the builder reads it along, though
    // the unit vector of the leg may have equal components.
    [Fact]
    public void ALegOfNearlyEqualRunsIsTurnedAlongTheAxisTheBuilderReadsIt()
    {
        double across = Math.BitIncrement(7.0);
        var records = Records();
        var run = new[] { across / Math.Sqrt(7 * 7 + across * across), 0, 7 / Math.Sqrt(7 * 7 + across * across) };
        Assert.Equal(run[0], run[2]);
        var tilted = records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == 62 ? line with { Start = [0, 0, 0], End = [across, 0, 7] } : line)],
            Sweeps = [records.Sweeps![0] with { ProfileNormal = run }],
        };

        var leveled = FamilyProfileLevel.Apply(tilted, out var unsupported);

        Assert.Null(unsupported);
        Assert.True(leveled.Sweeps![0].Leveled);
        // The leg runs most along x here (the first axis the plane of the path leaves), so the profile is turned square to x.
        Assert.Equal(1, Math.Abs(leveled.Sweeps[0].ProfileNormal[0]), 6);
    }
}
