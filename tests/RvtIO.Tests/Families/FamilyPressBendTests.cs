using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The path of <see cref="FamilyTurnedBendTests"/> whose arc no constraint holds at an end (the sketch places the start of the
/// arc by two locked alignments to planes), with the leg locked in line with a reference line of another sketch. That line starts
/// at a corner two pinned planes hold and leans from the plane across the upright leg by the label that turns the arc. The end of the
/// arc is on that line in a type only where the arc is tangent to the upright leg, which the relations of the end say with one
/// more equation than they have unknowns; a type that breaks it is refused. What the sketch of the line holds is read by nothing.</summary>
public class FamilyPressBendTests
{
    private const int Sketch = 161, PlaneCorner = 114;
    internal const int Reference = 190;
    private const int PressAlign = 157, CornerAlongX = 158, CornerAlongZ = 159, ReferenceAngle = 156;
    private const long AngleLabel = 132, Bend = SyntheticSweep.Bend;
    internal const long LengthLabel = 133;
    // The distance from the start of the arc to the corner of the two lines it joins, which no type moves.
    private const double Corner = 0.3, Run = 1;
    private const int Upright = 62, Arc = 65, Slant = 66, PlaneX = 11;

    // The radius at which an arc turned by the angle is tangent to the upright leg and to the line, where the corner is a fixed distance on.
    internal static double RadiusOf(double angle) => Corner / Math.Tan(angle / 2);

    private static double[] Point(double x, double z) => [x, 0, z];

    internal static FamilyRecords Records(double angle = 0.6)
    {
        var plain = FamilyTurnedBendTests.Records(angle, 1, RadiusOf(angle));
        // The corner of the two lines, and the line from it that the leg lies on.
        double top = 1 + Corner;
        var line = new FamilySketchLine(Reference, Sketch, true, Point(0, top), Point(1.5 * Math.Sin(angle), top + 1.5 * Math.Cos(angle)));
        return plain with
        {
            Planes = [.. plain.Planes, new(PlaneCorner, "RefPlane", 12, [0, 0, top], [0, 0, 1], Pinned: true)],
            Lines = [.. plain.Lines, line],
            ArcEndAngles = [],
            Constraints = [.. plain.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj")],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>(plain.SketchPlanes) { [Sketch] = new([0, 1, 0], null) },
            Dimensions =
            [
                .. plain.Dimensions,
                SyntheticFamily.Alignment(PressAlign, 0, (Slant, 0, -1), (Reference, 0, -1)),
                SyntheticFamily.Alignment(CornerAlongX, 0, (PlaneX, 0, -1), (Reference, 0, 0)),
                SyntheticFamily.Alignment(CornerAlongZ, 2, (PlaneCorner, 0, -1), (Reference, 0, 0)),
            ],
            AngularDimensions =
            [
                .. plain.AngularDimensions!,
                new(ReferenceAngle, [new(Reference, 0, -1), new(PlaneX, 0, -1)], AngleLabel, angle, 12, FamilyRules.UnlockedSegmentFlag, false),
            ],
            Referrers =
            [
                .. plain.Referrers,
                new(PressAlign, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant), new(PressAlign, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference),
                new(CornerAlongX, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference),
                new(CornerAlongZ, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference),
                new(ReferenceAngle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference),
            ],
        };
    }

    private static List<GeoFace> Faces(FamilyRecords records, double angle, double length, double radius) =>
        SyntheticSweep.Faces(records, 720, (SyntheticSweep.Width, 2), (SyntheticSweep.Height, 2), (SyntheticSweep.Depth, 0.2), (Bend, radius),
            (AngleLabel, angle), (LengthLabel, length));

    private static double Expected(double angle, double length, double radius)
    {
        double section = 720 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 720);
        int divisions = FamilySweepBuilder.Divisions(angle);
        return section * (1 + length + divisions * Math.Sin(angle / divisions) * radius);
    }

    // The end of the arc is on the line in every type that is tangent, so the leg turns with the label and keeps its length: also at
    // a right angle, where the leg runs along the other axis.
    [Theory]
    [InlineData(0.6, 1)]
    [InlineData(0.9, 1)]
    [InlineData(0.3, 1.5)]
    [InlineData(1.2, 0.7)]
    [InlineData(Math.PI / 2, 1)]
    public void TheLegTurnsWithTheLabelAlongTheLine(double angle, double length) =>
        Assert.Equal(Expected(angle, length, RadiusOf(angle)), SyntheticSweep.Volume(Faces(Records(), angle, length, RadiusOf(angle))), 1e-9);

    // A radius that makes the arc tangent to the upright leg only: its end is off the line, and the relations say so twice.
    [Fact]
    public void ATypeWhoseArcDoesNotMeetTheLineIsRefused()
    {
        var model = FamilyModelBuilder.Build(Records()).Model!;
        var solution = FamilySolver.Solve(model, new Dictionary<long, double>
        {
            [SyntheticSweep.Width] = 2, [SyntheticSweep.Height] = 2, [SyntheticSweep.Depth] = 0.2, [Bend] = RadiusOf(0.6) * 1.1, [AngleLabel] = 0.6, [LengthLabel] = Run,
        });

        Assert.Equal("inconsistent", solution.Refusal?.Code);
    }

    // Where no line holds the leg, the arc is read as turned by the label where locks put its end level with its centre across the
    // upright leg, whose plane is the one the leg ends at: the end is then a radius from the centre, as the sketch would hold it.
    private static FamilyRecords Level(bool locked = true, int plane = 13, bool withGuide = false) => Records() with
    {
        Dimensions =
        [
            .. Records().Dimensions.Where(dimension => withGuide || dimension.Id is not (PressAlign or CornerAlongX or CornerAlongZ)),
            SyntheticFamily.Alignment(170, 2, (plane, 0, -1), (Arc, 0, 0)) with { SegmentFlags = [locked ? FamilyRules.LockedSegmentFlag : FamilyRules.UnlockedSegmentFlag] },
            SyntheticFamily.Alignment(171, 2, (plane, 0, -1), (Arc, 1, -1)) with { SegmentFlags = [locked ? FamilyRules.LockedSegmentFlag : FamilyRules.UnlockedSegmentFlag] },
        ],
    };

    [Fact]
    public void AnEndLockedLevelWithTheCentreReadsTheBendWithoutALine()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Level());

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }

    [Fact]
    public void AnEndLevelWithTheCentreByUnlockedAlignmentsIsRefused() =>
        AssertRefused(Level(locked: false), $"curve {Slant} lies on no line");

    [Theory]
    [InlineData(0.6)]
    [InlineData(0.9)]
    public void AnEndLockedLevelWithTheCentreStillFollowsItsPressGuide(double angle) =>
        Assert.Equal(Expected(angle, Run, RadiusOf(angle)), SyntheticSweep.Volume(Faces(Level(withGuide: true), angle, Run, RadiusOf(angle))), 1e-9);

    private static void AssertRefused(FamilyRecords records, string detail) => SyntheticSweep.AssertRefused(records, "unsupported-construct", detail);

    // The corner of the line is held by planes that stay: a plane that a label can move is no corner.
    [Fact]
    public void ACornerThatAPlaneThatMovesHoldsIsRefused()
    {
        var records = Records();

        AssertRefused(records with { Planes = [.. records.Planes.Select(plane => plane.ElementId == PlaneCorner ? plane with { Pinned = false } : plane)] },
            $"curve {Arc}");
    }

    // The line leans by the label that turns the arc, from a plane that stays: another label gives the leg another line.
    [Fact]
    public void ALineThatAnotherLabelLeansIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == ReferenceAngle ? angle with { ParameterId = LengthLabel } : angle)],
        }, $"curve {Arc}");
    }

    // The leg is aligned to the line as a whole and locked: an unlocked alignment leaves the leg where the sketch puts it.
    [Fact]
    public void AnAlignmentThatIsNotLockedIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == PressAlign ? dimension with { SegmentFlags = [FamilyRules.UnlockedSegmentFlag] } : dimension)],
        }, $"curve {Slant} lies on no line");
    }

    // A relation that names one element twice says nothing of another: the family is refused, not failed on.
    [Fact]
    public void AnAlignmentOfTheLegToItselfIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == PressAlign
                ? dimension with { References = [new(Slant, 0, -1), new(Slant, 0, -1)] } : dimension)],
        }, $"curve {Slant} lies on no line");
    }

    [Fact]
    public void AnAngleFromTheLineToItselfIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == ReferenceAngle
                ? angle with { References = [new(Reference, 0, -1), new(Reference, 0, -1)] } : angle)],
        }, $"curve {Arc}");
    }

    // The sketch of the line draws it and names nothing but planes that are older: a line of it aligned to something younger holds that.
    [Fact]
    public void ASketchThatNamesAYoungerElementIsRefused()
    {
        var records = Records();
        const int younger = 195;

        AssertRefused(records with
        {
            Planes = [.. records.Planes, new(younger, "RefPlane", 12, [0, 0, 5], [0, 0, 1], Pinned: true)],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(160, 2, (younger, 0, -1), (Reference, 0, 1))],
            Referrers = [.. records.Referrers, new(160, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Reference)],
        }, $"curve {Slant} lies on no line");
    }

    // A parameter that shows or hides the line moves what stands by it: the sketch is not one that places nothing.
    [Fact]
    public void ALineAParameterShowsIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            Associations = [.. records.Associations, new(Reference, (long)RvtIO.BuiltIns.BuiltInParameter.IS_VISIBLE_PARAM, 140)],
        }, $"curve {Slant} lies on no line");
    }

    // A second sweep along the same path, whose profile planes are its own.
    internal static FamilyRecords Twin(FamilyRecords records)
    {
        var sweep = records.Sweeps![0];
        var twin = sweep with
        {
            Id = sweep.Id + 1000,
            ProfilePlanes = [.. sweep.ProfilePlanes.Select(plane => plane with { ElementId = plane.ElementId + 1000 })],
        };
        return records with { Sweeps = [sweep, twin] };
    }

    // A bend that two sweeps run along is read once, as the first sweep reads it.
    [Fact]
    public void TwoSweepsAlongOneBendReadItOnce()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Twin(Records()));

        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }
}
