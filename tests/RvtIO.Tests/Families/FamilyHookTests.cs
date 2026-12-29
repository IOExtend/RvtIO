using RvtIO.BuiltIns;
using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The end of a path that runs up a leg, along a second one, round an arc and out along a leg that lies on no reference
/// line: a locked angle to a plane keeps the direction of the leg, a constraint holds the arc tangent to it, a label gives the
/// radius of the arc and another the length of the leg. The arc touches the leg a radius from its centre across the direction of
/// the leg, so the leg starts there and runs its length. What the file does not say outright is refused.</summary>
public class FamilyHookTests
{
    private const int Arc = 65, Slant = 66, Level = 9, Radius = 70, Angle = 51, Length = 43, Centre = 44, Touch = 45, Guide = 67, Span = 53, Held = 52, OnGuide = 54;
    private const long Off = 131, Hook = 130, Width = SyntheticSweep.Width, Height = SyntheticSweep.Height, Depth = SyntheticSweep.Depth, Bend = SyntheticSweep.Bend;
    private const double Saved = 0.4, Quarter = Math.PI / 4;
    private static readonly double Diagonal = Math.Sqrt(0.5);

    /// <summary>The slanted leg and the arc of <see cref="FamilySlantedLegRecordTests.Records"/>, but the leg is no part of a
    /// reference line: it keeps 45 degrees to the plane <see cref="Level"/>, and its length is a label.</summary>
    internal static FamilyRecords Records()
    {
        var records = FamilySlantedLegRecordTests.Records();
        double length = Math.Sqrt(2) * (1 - Saved * Diagonal), rise = 2 - Saved;
        return records with
        {
            // The centre plane is where the hook is drawn, whatever the width does.
            Planes = [.. records.Planes.Select(plane => plane.ElementId == 1 ? plane with { Pinned = true } : plane)],
            // The guide line runs across the leg through the centre of the arc, and so through the point where the leg starts.
            Lines = [.. records.Lines.Select(line => line.Id == Guide ? line with { Start = [0, 0, rise], End = [1.5, 0, rise + 1.5] } : line)],
            Dimensions =
            [
                .. records.Dimensions.Where(d => d.Id is not (36 or 38 or 40 or 41 or 42)),
                // The centre of the arc is on the centre plane, and so is the start of the guide line.
                SyntheticFamily.Alignment(Centre, 0, (1, 0, -1), (Arc, 1, -1)),
                // The centre and the start of the leg are on the guide line: that is where the leg touches the arc.
                SyntheticFamily.Alignment(OnGuide, 0, (Arc, 1, -1), (Guide, 0, -1)) with { Axis = [Diagonal, 0, -Diagonal] },
                SyntheticFamily.Alignment(Touch, 0, (Arc, 0, 1), (Guide, 0, -1)) with { Axis = [Diagonal, 0, -Diagonal] },
                // A length of the guide line, which is what makes the family read the line as one that leans.
                SyntheticFamily.Linear(Span, 0, 12, [(Guide, 0, 0), (Guide, 0, 1)], [0], [Off], [1.5 * Math.Sqrt(2)]) with { Axis = [Diagonal, 0, Diagonal] },
                SyntheticFamily.Linear(Length, 0, 12, [(Slant, 0, 0), (Slant, 0, 1)], [0], [Hook], [length]) with { Axis = [Diagonal, 0, -Diagonal] },
            ],
            RadialDimensions = [.. records.RadialDimensions!, new(Radius, new(Arc, 0, -1), Bend, Saved, 12, 0, false, 0)],
            AngularDimensions =
            [
                new(Angle, [new(Slant, 0, -1), new(Level, 0, -1)], -1, 3 * Quarter, 12, FamilyRules.LockedSegmentFlag, false),
                // The guide line keeps its slope too.
                new(Held, [new(Guide, 0, -1), new(Level, 0, -1)], -1, Quarter, 12, FamilyRules.LockedSegmentFlag, false),
            ],
            Referrers = [.. records.Referrers.Where(r => r.RecordId is not (36 or 38 or 40 or 41 or 42)),
                new(Radius, "RadialDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Arc),
                new(Angle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant), new(Angle, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Level),
                new(Length, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant),
                new(Span, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide),
                new(Held, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide), new(Held, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", Level),
                new(Centre, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Arc),
                new(OnGuide, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Arc), new(OnGuide, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide),
                new(Touch, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Arc), new(Touch, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide)],
        };
    }
    private static void AssertRefused(FamilyRecords records, string code, string detail) => SyntheticSweep.AssertRefused(records, code, detail);

    // The legs and the arc as the volume of the faces cuts them: the leg and the setback of the arc cancel, the end of the leg is
    // where its length puts it, and the arc is the facets it is cut into.
    private static double Expected(double width, double bend, double length)
    {
        int divisions = FamilySweepBuilder.Divisions(Quarter);
        double section = 720 * 0.5 * 0.1 * 0.1 * Math.Sin(2 * Math.PI / 720);
        return section * (2 + width / 2 + length + divisions * Math.Sin(Quarter / divisions) * bend);
    }

    [Theory]
    [InlineData(2, 0.4, 1.01)]
    [InlineData(2, 0.4, 1.6)]
    [InlineData(3, 0.25, 0.7)]
    [InlineData(3.5, 0.15, 2)]
    public void TheLegStartsAtTheArcAndRunsItsLengthWhateverTheRadius(double width, double bend, double length) =>
        Assert.Equal(Expected(width, bend, length),
            SyntheticSweep.Volume(SyntheticSweep.Faces(Records(), 720, (Width, width), (Height, 2), (Depth, 0.2), (Bend, bend), (Hook, length), (Off, 1.5 * Math.Sqrt(2)))), 1e-9);

    [Fact]
    public void ALegWithoutALockedAngleIsRefused()
    {
        var records = Records();

        AssertRefused(records with { AngularDimensions = [] }, "unsupported-construct", $"curve {Slant} lies on no line");
        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle with { SegmentFlags = FamilyRules.UnlockedSegmentFlag })] },
            "unsupported-construct", $"curve {Slant} lies on no line");
        AssertRefused(records with { AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle with { ParameterId = 12 })] },
            "unsupported-construct", $"curve {Slant} lies on no line");
    }

    // An angle that is not the one the leg is drawn at holds no direction of it, and nothing else reads it.
    [Fact]
    public void AnAngleAwayFromTheOneTheLegIsDrawnAtIsRefused()
    {
        var records = Records();

        AssertRefused(records with
        {
            AngularDimensions = [.. records.AngularDimensions!.Select(angle => angle.Id == Angle ? angle with { Value = 3 * Quarter + 0.2 } : angle)],
        }, "unrecognized-reference", $"AngularDim {Angle}");
    }
    // Nothing says where the leg stops but its length. The reason is the one of the first pass, which stops at the angle.
    [Fact]
    public void AnEndOfTheLegThatNoLengthHoldsIsRefused() =>
        AssertRefused(Records().Without(Length), "unrecognized-reference", $"AngularDim {Angle}");

    // A detail sketch of two legs and an arc held tangent, drawn after the planes and dimensioned from one of them by a label: it
    // follows the plane and holds nothing, which a drawing beside a hook is read as only where what it follows is held.
    private static FamilyRecords WithDrawing(FamilyRecords records, int outside, params FamilyDimensionRecord[] holders)
    {
        const int Sketch = 95, Low = 200, Round = 201, High = 202, Label = 210;
        var arc = new FamilyArc([1, 0, 5.5], [1, 0, 0], [0, 0, 1], 0.5, -Math.PI / 2, 0);
        return records with
        {
            Lines = [.. records.Lines, new(Low, Sketch, true, [0, 0, 5], [1, 0, 5]), new(Round, Sketch, false, [1, 0, 5], [1.5, 0, 5.5], arc),
                new(High, Sketch, true, [1.5, 0, 5.5], [1.5, 0, 6.5])],
            Joints = [.. records.Joints, new(Low, 1, Round, 0), new(Round, 1, High, 0)],
            Constraints = [.. records.Constraints, new(Sketch, "VarSketchTangentJoinConstrObj"), new(Sketch, "VarSketchTangentJoinConstrObj")],
            Dimensions = [.. records.Dimensions, .. holders, SyntheticFamily.Linear(Label, 2, 12, [(Low, 0, -1), (outside, 0, -1)], [0], [Width], [5 - Reach()]) with { Axis = [0, 0, 1] }],
            SketchPlanes = new Dictionary<int, FamilySketchPlane>(records.SketchPlanes) { [Sketch] = new([0, 1, 0], new(4, -1, -1)) },
            Referrers = [.. records.Referrers, new(Label, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", Low),
                new(Label, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", outside),
                new(Sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", Low)],
        };
    }
    private static double Reach() => 2 + 0.4 * Math.Tan(Quarter / 2);

    private static (FamilyModel? Model, RvtFamilyRefusal? Refusal) Built(FamilyRecords records) => FamilyModelBuilder.Build(records);

    [Fact]
    public void ADrawingOfTangentArcsBesideAHookFollowsAPlaneThatStays()
    {
        var (model, refusal) = Built(WithDrawing(Records(), 9));
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }

    // Nothing proves that the drawing may be set aside where no hook is: the reason of the constraint stays.
    [Fact]
    public void ADrawingOfTangentArcsWithoutAHookIsRefused()
    {
        var plain = WithDrawing(FamilySlantedLegRecordTests.Records(), 9);
        AssertRefused(plain, "unrecognized-reference", "VarSketchTangentJoinConstrObj of sketch 95");
    }

    // The same sketch with points held on an arc. A parameter that only shows or hides its
    // lines moves nothing (CheckAssociations reads it so); one that gives a line anything else is no drawing.
    private static FamilyRecords PointsOnAnArc(long? property)
    {
        var drawn = WithDrawing(Records(), 9);
        const string Tangent = "VarSketchTangentJoinConstrObj";
        return drawn with
        {
            Constraints = [.. drawn.Constraints.Select(c => c.SketchId == 95 && c.ClassName == Tangent ? c with { ClassName = "VarSketchPtOnArcConstrObj" } : c)],
            Associations = [.. drawn.Associations, .. property is long own ? new[] { new FamilyAssociation(200, own, 231) } : []],
        };
    }

    [Theory]
    [InlineData(null)]
    [InlineData((long)BuiltInParameter.IS_VISIBLE_PARAM)]
    public void ADrawingOfPointsOnAnArcIsSetAsideWhereAParameterOnlyShowsItsLines(long? property)
    {
        var (model, refusal) = Built(PointsOnAnArc(property));
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }

    [Fact]
    public void ADrawingOfPointsOnAnArcWhoseLineAParameterMovesIsRefused()
    {
        var (model, refusal) = Built(PointsOnAnArc((long)BuiltInParameter.MATERIAL_ID_PARAM));
        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    // A plane that is moved by nothing but a value that is only shown, or one that is reported, is not held: the label of the
    // drawing would move it, so the drawing is no drawing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADrawingIsNotSetAsideForAPlaneNothingHolds(bool reported)
    {
        var records = Records();
        records = records with { Planes = [.. records.Planes.Select(plane => plane.ElementId == 11 ? plane with { Pinned = false } : plane)] };
        var shown = SyntheticFamily.Linear(220, 2, 12, [(11, 0, -1), (9, 0, -1)], [0], [-1], [1.5]) with { Axis = [0, 0, 1] };
        if (reported) shown = shown with { DrivenSegments = new HashSet<int> { 0 } };
        var (model, refusal) = Built(WithDrawing(records, 11, shown));
        Assert.Null(model);
        Assert.NotNull(refusal);
    }

    // The same plane held by a locked alignment to one that stays is held.
    [Fact]
    public void ADrawingIsSetAsideForAPlaneALockedAlignmentHolds()
    {
        var records = Records();
        records = records with { Planes = [.. records.Planes.Select(plane => plane.ElementId == 11 ? plane with { Pinned = false } : plane)] };
        var (model, refusal) = Built(WithDrawing(records, 11, SyntheticFamily.Alignment(220, 2, (11, 0, -1), (9, 0, -1))));
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }

    // Aligned to a plane that nothing holds, the two move together: the label of the drawing could move both.
    [Fact]
    public void ADrawingIsNotSetAsideForAPlaneAlignedToOneThatNothingHolds()
    {
        var records = Records();
        var free = records.Planes.Single(plane => plane.ElementId == 11) with { Pinned = false };
        records = records with { Planes = [.. records.Planes.Where(plane => plane.ElementId != 11), free, free with { ElementId = 13 }] };
        AssertRefused(WithDrawing(records, 11, SyntheticFamily.Alignment(220, 2, (11, 0, -1), (13, 0, -1))),
            "unrecognized-reference", "");
    }

    // A reference line along no axis is placed by a point of it and the slope it keeps.
    [Fact]
    public void ADrawingIsSetAsideForALeaningLineTheRelationsPlace()
    {
        var records = WithDrawing(Records(), Guide);
        var (model, refusal) = Built(records with
        {
            Dimensions = [.. records.Dimensions.Select(d => d.Id == 210 ? d with { Axis = [Diagonal, 0, -Diagonal] } : d)],
        });
        Assert.True(refusal is null, $"{refusal?.Code}: {refusal?.Detail}");
        Assert.NotNull(model);
    }

    /// <summary>The hook as the file keeps it where no constraint holds the arc tangent to the leg: one holds the arc tangent to the
    /// leg before it, and the centre and the start of the leg are on the guide line, which stands square to the leg.</summary>
    private static FamilyRecords HeldByTheGuide()
    {
        var records = Records();
        return records with
        {
            Constraints = [.. records.Constraints.Where(c => c.ClassName != "VarSketchTangentJoinConstrObj"),
                new(60, "VarSketchTangentJoinConstrObj", Tangent: new(Before, 1, Arc, 0))],
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(55, 0, (Slant, 0, 0), (Guide, 0, -1)) with { Axis = [Diagonal, 0, -Diagonal] }],
            Referrers = [.. records.Referrers, new(55, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant), new(55, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Guide)],
        };
    }
    private const int Before = 62;

    [Theory]
    [InlineData(2, 0.4, 1.01)]
    [InlineData(3, 0.25, 0.7)]
    [InlineData(3.5, 0.15, 2)]
    public void AnEndHeldByTheGuideLineIsPlacedAsATangentOneIs(double width, double bend, double length) =>
        Assert.Equal(Expected(width, bend, length),
            SyntheticSweep.Volume(SyntheticSweep.Faces(HeldByTheGuide(), 720, (Width, width), (Height, 2), (Depth, 0.2), (Bend, bend), (Hook, length), (Off, 1.5 * Math.Sqrt(2)))), 1e-9);

    [Fact]
    public void AnEndNothingHoldsIsRefused()
    {
        var records = HeldByTheGuide();
        // The start of the leg is on no line: the end of the arc is held by nothing.
        AssertRefused(records with { Dimensions = [.. records.Dimensions.Where(d => d.Id != 55)] }, "unsupported-construct", $"curve {Slant} lies on no line");
        // The centre is on no line either.
        AssertRefused(records with { Dimensions = [.. records.Dimensions.Where(d => d.Id != OnGuide)] }, "unsupported-construct", $"curve {Slant} lies on no line");
    }

    // The line the centre and the start of the leg are on must be square to the leg, as saved: else it is not the diameter.
    [Fact]
    public void AGuideLineThatIsNotSquareToTheLegIsRefused()
    {
        var records = HeldByTheGuide();
        AssertRefused(records with { Lines = [.. records.Lines.Select(line => line.Id == Guide ? line with { End = [1.5, 0, 3.2] } : line)] },
            "unsupported-construct", $"curve {Slant} lies on no line");
    }

    // The arc must end where the leg is square to the radius, as saved: an end moved along the leg is not tangent to it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnArcThatEndsAlongTheLegFromWhereItTouchesTheCircleIsRefused(bool byTheGuide)
    {
        var records = byTheGuide ? HeldByTheGuide() : Records();
        double[] Moved(double[] point) => [point[0] + 0.03, 0, point[2] - 0.03];
        AssertRefused(records with
        {
            Lines = [.. records.Lines.Select(line => line.Id == Arc ? line with { End = Moved(line.End) }
                : line.Id == Slant ? line with { Start = Moved(line.Start) } : line)],
        }, "unrecognized-reference", "AngularDim");
    }

    // A constraint that names the ends it holds counts for those ends only: the end of an arc beside a leg on a reference line
    // that none holds is not held, whatever the number of constraints of the sketch is.
    [Fact]
    public void AnEndOfATangentArcThatNoNamedConstraintHoldsIsRefused()
    {
        var records = FamilySlantedLegRecordTests.Records();
        FamilyRecords With(params (int, int, int, int)[] joins) => records with
        {
            Constraints = [.. records.Constraints.Where(c => c.ClassName != "VarSketchTangentJoinConstrObj"),
                .. joins.Select(join => new FamilySketchConstraint(60, "VarSketchTangentJoinConstrObj", Tangent: new FamilyTangentJoin(join.Item1, join.Item2, join.Item3, join.Item4)))],
        };

        // Both ends named: as the file keeps them.
        Assert.Null(FamilyModelBuilder.Build(With((Before, 1, Arc, 0), (Arc, 1, Slant, 0))).Refusal);
        AssertRefused(With((Before, 1, Arc, 0)), "unsupported-construct", $"curve {Arc}");
        AssertRefused(With((Arc, 1, Slant, 0)), "unsupported-construct", $"curve {Arc}");
        AssertRefused(With((Before, 1, Arc, 0), (Before, 1, Arc, 0)), "unsupported-construct", $"curve {Arc}");
    }

    // The page computes the hook as C# does, the types it refuses among them, whichever of the two ways holds the end of the arc.
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHookIsComputedInThePageAsInCSharp(bool byTheGuide)
    {
        var records = byTheGuide ? HeldByTheGuide() : Records();
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        (long, double)[] Type(double width, double bend, double length, double off) =>
            [(Width, width), (Height, 2), (Depth, 0.2), (Bend, bend), (Hook, length), (Off, off)];
        double guide = 1.5 * Math.Sqrt(2);
        var codes = FamilyTypeProgramTests.AssertSame(FamilyTypeProgramTests.Prepared(model!),
            Type(2, 0.4, 1.01, guide), Type(3, 0.25, 0.7, guide), Type(3.5, 0.15, 2, guide), Type(2, 0.4, 0, guide), Type(2, -0.4, 1, guide), Type(2, 0.4, 1, 3));

        Assert.Equal(["", "", "", "degenerate-geometry", "degenerate-geometry", "inconsistent"], codes);
    }

    // Nothing else may measure or align the leg itself: a relation the model does not read would be left out of it.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ARelationToTheWholeLegIsRefused(int locked)
    {
        var records = Records();
        var measure = locked == 0
            ? SyntheticFamily.Linear(80, 0, 12, [(Slant, 0, -1), (10, 0, -1)], [FamilyRules.LockedSegmentFlag], [-1], [0.5]) with { Axis = [1, 0, 0] }
            : SyntheticFamily.Alignment(80, 0, (Slant, 0, -1), (10, 0, -1));
        AssertRefused(records with
        {
            Dimensions = [.. records.Dimensions, measure],
            Referrers = [.. records.Referrers, new(80, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", Slant), new(80, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", 10)],
        }, "unsupported-construct", $"line {Slant} measured by 80");
    }
}
