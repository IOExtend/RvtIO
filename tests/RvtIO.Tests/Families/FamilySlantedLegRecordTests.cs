using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A sweep whose path runs up a leg, along a second one, round an arc and out along a leg that runs along no axis,
/// read from records: the slanted leg lies on a reference line of a sketch of its own that pinned planes hold, the arc is
/// tangent to it and to the leg before, the dimension from the reference line to the centre of the arc is its radius, and a
/// plane holds the free end of the leg. What the file does not say outright is refused.</summary>
public class FamilySlantedLegRecordTests
{
    private const int Arc = 65, Slant = 66, Guide = 67, GuideSketch = 90, Before = 62;
    private const long Width = SyntheticSweep.Width, Height = SyntheticSweep.Height, Depth = SyntheticSweep.Depth, Bend = SyntheticSweep.Bend;
    private const double Radius = 0.4, Quarter = Math.PI / 4;

    // The line the slanted leg lies on is x + z = Reach: where the arc turns the path 45 degrees off the second leg at z = 2.
    private static readonly double Reach = 2 + Radius * Math.Tan(Quarter / 2);
    private static readonly double Diagonal = Math.Sqrt(0.5);

    /// <summary>The path of <see cref="SyntheticSweep.Round(int?)"/> as the legs 61 (up) and 62 (to the right), the arc 65 that
    /// turns it a quarter of a quarter turn down, and the leg 66 along the line 67, which ends at the right plane.</summary>
    internal static FamilyRecords Records()
    {
        var round = SyntheticSweep.Round();
        var sweep = round.Sweeps![0];
        var arc = new FamilyArc([0, 0, 2 - Radius], [1, 0, 0], [0, 0, 1], Radius, Math.PI / 2, Math.PI / 4);
        double[] foot = [Radius * Diagonal, 0, 2 - Radius + Radius * Diagonal];
        int[] path = [61, Before, Arc, Slant];
        return round with
        {
            Planes =
            [
                .. round.Planes,
                new(9, "RefPlane", 12, [0, 0, Reach], [0, 0, 1], Pinned: true), new(10, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0], Pinned: true),
                new(11, "RefPlane", 12, [0, 0, Reach - 1.5], [0, 0, 1], Pinned: true),
            ],
            Lines =
            [
                .. round.Lines.Where(line => line.Id is not 63).Select(line => line.Id == Before ? line with { End = [0, 0, 2] } : line),
                new(Arc, 60, false, [0, 0, 2], foot, arc), new(Slant, 60, true, foot, [1, 0, Reach - 1]),
                new(Guide, GuideSketch, true, [0, 0, Reach], [1.5, 0, Reach - 1.5]),
            ],
            Joints =
            [
                .. round.Joints.Where(joint => joint is not { LineId: 62, OtherLineId: 63 }), new(Before, 1, Arc, 0), new(Arc, 1, Slant, 0),
            ],
            Constraints =
            [
                .. round.Constraints, new(60, "VarSketchTangentJoinConstrObj"), new(60, "VarSketchTangentJoinConstrObj"),
                new(GuideSketch, "VarSketchPPConstrObj"),
            ],
            Dimensions =
            [
                .. round.Dimensions.Where(dimension => dimension.Id is not (31 or 34)),
                // The guide line is held by the planes at its ends, the leg lies on it, and a plane holds the end of the leg.
                SyntheticFamily.Alignment(35, 0, (1, 0, -1), (Guide, 0, 0)), SyntheticFamily.Alignment(36, 2, (9, 0, -1), (Guide, 0, 0)),
                SyntheticFamily.Alignment(37, 0, (10, 0, -1), (Guide, 0, 1)), SyntheticFamily.Alignment(38, 2, (11, 0, -1), (Guide, 0, 1)),
                SyntheticFamily.Alignment(40, 0, (Slant, 0, -1), (Guide, 0, -1)) with { Axis = [Diagonal, 0, -Diagonal] },
                SyntheticFamily.Alignment(41, 0, (3, 0, -1), (Slant, 0, 1)),
                // The radius of the arc: the distance from the guide line to its centre.
                SyntheticFamily.Linear(42, 0, 12, [(Guide, 0, -1), (Arc, 1, -1)], [FamilyRules.LockedSegmentFlag], [Bend], [Radius])
                    with { Axis = [Diagonal, 0, Diagonal] },
            ],
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [GuideSketch] = new([0, 1, 0], new(4, -1, -1)) },
            Referrers =
            [
                .. round.Referrers, new(Before, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Arc), new(Arc, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", Slant),
                new(35, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide), new(36, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide),
                new(37, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide), new(38, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide),
                new(40, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide), new(40, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant),
                new(41, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant),
                new(42, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide), new(42, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Arc),
                new(GuideSketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Guide),
            ],
            Sweeps = [sweep with
            {
                Path = [.. path.Select(id => new FamilyProfileCurve(id, false))],
                SideFaces = Enumerable.Range(0, 8).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i / 4, path[i % 4])),
            }],
        };
    }

    private static FamilyModel Built(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        return model!;
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail) => SyntheticSweep.AssertRefused(records, code, detail);

    private static double VolumeOf(double width, double bend) =>
        SyntheticSweep.Volume(SyntheticSweep.Faces(Records(), 720, (Width, width), (Height, 2), (Depth, 0.2), (Bend, bend)));

    // The left plane is as far left of the centre as the right one is right of it: the first leg is at x = -width / 2 too.
    // The circle on the path, cut into 720 facets, times the legs less the setbacks of the arc, and the arc as the facets it is cut
    // into: the corner of the legs 62 and 66 is where the line meets the level of 62, and the end of 66 is where the line meets
    // the plane that holds it.
    private static double Expected(double width, double bend)
    {
        double corner = Reach - 2, end = width / 2;
        double legs = 2 + (corner + end) + Math.Sqrt(2) * (end - corner);
        int divisions = FamilySweepBuilder.Divisions(Quarter);
        double section = 720 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 720);
        return section * (legs - 2 * bend * Math.Tan(Quarter / 2) + divisions * Math.Sin(Quarter / divisions) * bend);
    }

    // The free end follows the plane that holds it and the arc the radius, in every type.
    [Theory]
    [InlineData(2, 0.4)]
    [InlineData(3, 0.4)]
    [InlineData(2, 0.25)]
    [InlineData(3.5, 0.15)]
    public void TheEndOfTheSlantedLegFollowsItsPlaneAndTheArcItsRadius(double width, double bend) =>
        Assert.Equal(Expected(width, bend), VolumeOf(width, bend), 1e-9);

    [Fact]
    public void ATypeWhoseRadiusLeavesTheSlantedLegNoLengthIsRefused()
    {
        var faces = SyntheticSweep.Compute(Records(), (Width, 2), (Height, 2), (Depth, 0.2), (Bend, 3));

        Assert.Equal("degenerate-geometry", faces.Refusal?.Code);
    }

    // Nothing says where the leg stops but the plane its end is aligned to: not the saved place, and not the end of the line.
    [Fact]
    public void AnEndOfTheSlantedLegThatNothingHoldsIsRefused() =>
        AssertRefused(Records().Without(41), "unsupported-construct", $"end of curve {Slant}");

    [Fact]
    public void AnEndOfTheSlantedLegThatOnlyADrivenDimensionMeasuresIsRefused()
    {
        var driven = SyntheticFamily.Linear(41, 0, 12, [(3, 0, -1), (Slant, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1], [0.1])
            with { DrivenSegments = new HashSet<int> { 0 } };

        AssertRefused(Records().Without(41).Add(driven), "unsupported-construct", $"end of curve {Slant}");
    }

    [Fact]
    public void ALegThatTheLineIsNotLockedToIsRefused()
    {
        var records = Records();
        AssertRefused(records with { Dimensions = [.. records.Dimensions.Select(d => d.Id == 40 ? d with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : d)] },
            "unsupported-construct", $"curve {Slant} lies on no line");
        AssertRefused(records.Without(40), "unsupported-construct", $"curve {Slant} lies on no line");
    }

    [Fact]
    public void AnArcWhoseRadiusNothingGivesIsRefused() =>
        AssertRefused(Records().Without(42), "unsupported-construct", $"radius of curve {Arc}");

    // The centre of the arc is not a radius from the line, whatever the dimension says: it cuts the line instead of touching it.
    [Fact]
    public void AnArcThatIsNotTangentToTheLineIsRefused()
    {
        const double radius = 0.5;
        // Where the circle of the centre (0, 2 - radius) meets the line x + z = Reach, nearer the top.
        double middle = Reach - (2 - radius), root = Math.Sqrt(2 * radius * radius - middle * middle);
        double x = (middle - root) / 2;
        double[] meet = [x, 0, Reach - x];
        var records = Records();
        var arc = new FamilyArc([0, 0, 2 - radius], [1, 0, 0], [0, 0, 1], radius, Math.PI / 2, Math.Atan2(meet[2] - (2 - radius), x));
        records = records with
        {
            Lines = [.. records.Lines.Select(line => line.Id switch
            {
                Arc => line with { End = meet, Arc = arc },
                Slant => line with { Start = meet },
                _ => line,
            })],
            Dimensions = [.. records.Dimensions.Select(d => d.Id == 42 ? d with { SegmentValues = [radius] } : d)],
        };

        AssertRefused(records, "unsupported-construct", $"curve {Arc} is not tangent to curve {Slant}");
    }

    // A face of the slanted leg is across no axis, whichever axis the alignment names: nothing places one.
    [Theory]
    [InlineData(10, 0)]
    [InlineData(9, 2)]
    public void AReferenceToAFaceOfTheSlantedLegIsRefused(int plane, int axis)
    {
        var records = Records();
        int side = records.Sweeps![0].SideFaces.First(face => face.Value.PathLine == Slant).Key;
        AssertRefused(records.Add(SyntheticFamily.Alignment(55, axis, (plane, 0, -1), (SyntheticSweep.Sweep, side, -1))),
            "unrecognized-reference", $"reference of 55 to tag {side} of element {SyntheticSweep.Sweep}");
        AssertRefused(records with
        {
            Sweeps = [records.Sweeps[0] with { EndFaces = new Dictionary<int, bool> { [SyntheticSweep.StartCap] = false, [SyntheticSweep.EndCap] = true } }],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(55, axis, (plane, 0, -1), (SyntheticSweep.Sweep, SyntheticSweep.EndCap, -1))],
        }, "unrecognized-reference", $"reference of 55 to tag {SyntheticSweep.EndCap} of element {SyntheticSweep.Sweep}");
    }

    // Nothing else may measure the leg or turn it.
    [Fact]
    public void ADimensionOrAnAngleMeasuredToTheSlantedLegIsRefused()
    {
        var records = Records();
        AssertRefused(records.Add(SyntheticFamily.Linear(56, 0, 12, [(1, 0, -1), (Slant, 0, 0)], [FamilyRules.LockedSegmentFlag], [-1], [0.3])),
            "unsupported-construct", $"measured to curve {Slant}");
        AssertRefused(records with
        {
            AngularDimensions = [new(51, [new(Slant, 0, -1), new(2, 0, -1)], -1, Math.PI / 4, 12, FamilyRules.LockedSegmentFlag, false)],
        }, "unsupported-construct", $"angle measured to curve {Slant}");
    }

    // The legs and the radius say where the arc touches them, which no variable of the model has: a relation that holds that place,
    // or that places something else by it, would not be kept in a type that changes the radius.
    [Theory]
    [InlineData(1, -1, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 1, 2)]
    public void ARelationThatHoldsWhereTheArcTouchesItsLegsIsRefused(int tag, int end, int axis)
    {
        var records = Records();
        var arc = records.Lines.Single(line => line.Id == Arc);
        double at = (tag == 1 ? arc.Arc!.Center : end == 0 ? arc.Start : arc.End)[axis];
        double[] normal = axis == 0 ? [1, 0, 0] : [0, 0, 1];
        foreach (bool pinned in new[] { true, false })
            foreach (long segmentFlag in new[] { FamilyRules.LockedSegmentFlag, FamilyRules.UnlockedSegmentFlag })
                AssertRefused(records with
                {
                    Planes = [.. records.Planes, new(13, "RefPlane", 12, [axis == 0 ? at : 0, 0, axis == 2 ? at : 0], normal, Pinned: true),
                        new(14, "RefPlane", 12, [axis == 0 ? at : 0, 0, axis == 2 ? at : 0], normal)],
                    Dimensions = [.. records.Dimensions,
                        SyntheticFamily.Alignment(57, axis, (pinned ? 13 : 14, 0, -1), (Arc, tag, end)) with { SegmentFlags = [segmentFlag] },
                        .. pinned ? Array.Empty<FamilyDimensionRecord>() : [SyntheticFamily.Linear(58, axis, 12, [(13, 0, -1), (14, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0])]],
                    Referrers = [.. records.Referrers, new(57, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Arc)],
                }, "unsupported-construct", $"place of curve {Arc}");
    }

    // The relations of the tangent bend are read here, not by Relate: their flags and segments are checked as those of any dimension.
    [Theory]
    [InlineData(40, 14)]
    [InlineData(42, 12)]
    public void ADimensionOfTheTangentBendWithUnknownFlagsIsRefused(int id, long known)
    {
        var records = Records();
        long flags = known | (1L << 20);

        AssertRefused(records with { Dimensions = [.. records.Dimensions.Select(d => d.Id == id ? d with { Flags = flags } : d)] },
            "unrecognized-reference", $"flags {flags} of dimension {id}");
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(40, false)]
    [InlineData(42, true)]
    [InlineData(42, false)]
    public void ADimensionOfTheTangentBendWithoutParameterOrValueOfEachSegmentIsRefused(int id, bool parameters)
    {
        var records = Records();

        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(d => d.Id == id
                ? parameters ? d with { ParameterIds = [] } : d with { SegmentValues = [] } : d)],
        }, "unrecognized-reference", $"segments of dimension {id}");
    }

    // Without an arc a leg along no axis meets the one before at a mitre, which only a leg of corners of its own may (see
    // FamilyOwnLegTests): this one lies on a reference line, which has no place there.
    [Fact]
    public void ALegOnAReferenceLineWithoutAnArcIsRefused()
    {
        var records = Records();
        double[] corner = [Reach - 2, 0, 2];
        int[] path = [61, Before, Slant];
        AssertRefused(records with
        {
            Lines = [.. records.Lines.Where(line => line.Id != Arc).Select(line => line.Id switch
            {
                Before => line with { End = corner },
                Slant => line with { Start = corner },
                _ => line,
            })],
            Joints = [.. records.Joints.Where(joint => joint.LineId != Arc && joint.OtherLineId != Arc), new(Before, 1, Slant, 0)],
            Constraints = [.. records.Constraints.Where(c => c.ClassName != "VarSketchTangentJoinConstrObj")],
            Dimensions = [.. records.Dimensions.Where(d => d.Id != 42)],
            Sweeps = [records.Sweeps![0] with
            {
                Path = [.. path.Select(id => new FamilyProfileCurve(id, false))],
                SideFaces = Enumerable.Range(0, 6).ToDictionary(i => 10 + i, i => new FamilySideFace(-1 - i / 3, path[i % 3])),
            }],
        }, "unsupported-construct", "slanted dimension 40");
    }

    [Fact]
    public void ALegAlongNoAxisAfterAMitreIsReadWithItsArcAndItsFreeEnd()
    {
        var sweep = Assert.Single(Built(Records()).Sweeps);

        Assert.Equal(3, sweep.Slants.Count);
        Assert.Null(sweep.Slants[0]);
        Assert.Null(sweep.Slants[1]);
        Assert.NotNull(sweep.Slants[2]);
    }

    // An arc rounds the slanted leg of this path, so no leg of it is a leg of its own (FamilyOwnLegTests): what main knew of such
    // a path stays known, the right angle of the legs along the axes and a horizontal/vertical constraint that names no line.
    [Fact]
    public void ARightAngleOfTheLegsAlongTheAxesOfAPathWhoseSlantedLegAnArcRoundsIsKnown()
    {
        var records = Records();

        Built(records with { Constraints = [.. records.Constraints, new(60, "VarSketchLSegPerpToLSegConstrObj", 61, 62)] });
    }

    [Fact]
    public void AHorizontalOrVerticalConstraintNamingNoLineOfAPathWhoseSlantedLegAnArcRoundsIsKnown()
    {
        var records = Records();

        Built(records with { Constraints = [.. records.Constraints, new(60, "VarSketchHorVerConstrObj")] });
    }
}
