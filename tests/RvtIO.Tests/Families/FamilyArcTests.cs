using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyArcTests
{
    private const long Width = 100, Height = 101, Diameter = 102, Radius = 103, Reach = 104, Front = 105;

    private static FamilyModel Model(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static (FamilyModel Model, double[] Positions) Solve(FamilyRecords records,
        params (long Parameter, double Value)[] changes)
    {
        var model = Model(records);
        var values = new Dictionary<long, double>
            { [Width] = 3, [Height] = 2, [Diameter] = 2, [Radius] = 0.25 };
        foreach (var (parameter, value) in changes) values[parameter] = value;
        var solution = FamilySolver.Solve(model, values);
        Assert.Null(solution.Refusal);
        return (model, solution.Positions!);
    }

    private static void AssertRefused(FamilyRecords records, string code, string detail)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal(code, refusal!.Code);
        Assert.Contains(detail, refusal.Detail);
    }

    private static (double U, double V) Corner(FamilyModel model, double[] positions, int loop, int i)
    {
        var vertex = model.Extrusions[0].Loops[loop][i];
        return (Math.Round(positions[vertex.X], 9), Math.Round(positions[vertex.Y], 9));
    }

    [Fact]
    public void ACircleOfTwoHalfArcsHasItsStoredShape()
    {
        var (model, positions) = Solve(SyntheticArcs.Disc());

        var extrusion = Assert.Single(model.Extrusions);
        Assert.Equal(2, extrusion.Loops[0].Count);
        Assert.Equal((1, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1, 0), Corner(model, positions, 0, 1));
        var arcs = extrusion.Arcs![0].Select(arc => arc!.Value).ToArray();
        Assert.All(arcs, arc =>
        {
            Assert.Equal(1, positions[arc.Radius], 1e-12);
            Assert.Equal((0, 0), (Math.Round(positions[arc.CenterU], 9), Math.Round(positions[arc.CenterV], 9)));
            Assert.Equal((1, 2), (arc.Way, arc.Quarters));
        });
        Assert.Equal([0, 2], arcs.Select(arc => arc.StartQuarter));
    }

    // A circle that is one closed arc of the sketch: the profile has its two halves, and what the sketch holds of the circle
    // (the radial dimension, the alignments of its centre) holds both.
    [Fact]
    public void ACircleOfOneClosedArcHasItsStoredShape()
    {
        var (model, positions) = Solve(SyntheticArcs.ClosedDisc());

        var extrusion = Assert.Single(model.Extrusions);
        Assert.Equal(2, extrusion.Loops[0].Count);
        Assert.Equal((1, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1, 0), Corner(model, positions, 0, 1));
        Assert.All(extrusion.Arcs![0], arc =>
        {
            Assert.Equal(1, positions[arc!.Value.Radius], 1e-12);
            Assert.Equal((0, 0), (Math.Round(positions[arc.Value.CenterU], 9), Math.Round(positions[arc.Value.CenterV], 9)));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAlignedQuarterArcSizesBothHalvesOfACircle(bool closed)
    {
        var disc = closed ? SyntheticArcs.ClosedDisc() : SyntheticArcs.Disc();
        var aligned = disc with
        {
            Lines = [.. disc.Lines, SyntheticArcs.Arc(166, 160, [0, 0, 0], 1, 0, Math.PI / 2)],
            Constraints = [.. disc.Constraints, new(160, "VarSketchArcEndAngleConstrObj")],
            ArcEndAngles = [.. disc.ArcEndAngles!, new(160, 166, 0)],
            AngularDimensions = [new(193, [new(166, 0, 0), new(166, 0, 1)], -1, Math.PI / 2, 12, 1, false)],
            ArcAlignments = [new(195, new(41, 0, -1), new(166, 0, -1), 14)],
            RadialDimensions = [],
            Referrers = [.. disc.Referrers.Where(r => r.RecordId != 25),
                new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 41), new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 166)],
            Dimensions = [.. disc.Dimensions, SyntheticFamily.Linear(194, 0, 12, [(1, 0, -1), (166, 0, 0)], [1], [Radius], [1])],
        };

        foreach (double radius in new[] { 1, 1.5 })
        {
            var (model, positions) = Solve(aligned, (Radius, radius));
            Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal(radius, positions[arc!.Value.Radius], 1e-12));
        }
    }

    // The only label is on the far arc of a chain: 41 of the disc, 166 aligned to it and 176 aligned to 166 alone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALabelAtTheEndOfAChainOfAlignedArcsSizesTheDisc(bool reversed)
    {
        var chain = Chain();
        if (reversed) chain = chain with { ArcAlignments = [.. chain.ArcAlignments.Reverse()] };

        foreach (double radius in new[] { 1, 1.5 })
        {
            var (model, positions) = Solve(chain, (Radius, radius));
            Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal(radius, positions[arc!.Value.Radius], 1e-12));
        }
    }

    // The alignment would join the planes of the two sketches, and with them what each of the two stands on.
    [Theory]
    [InlineData(8)]
    [InlineData(0)]
    public void AnAlignmentOfArcsWhoseSketchesStandApartIsRefused(int plane) =>
        AssertRefused(Chain() with
        {
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [160] = new([0, 0, 1], plane > 0 ? new(plane, -1, -1) : null) },
        }, "unsupported-construct", "sketch planes of 195");

    // What a sketch whose plane is not read stands on is unknown.
    [Fact]
    public void AnAlignmentOfAnArcWhoseSketchPlaneIsNotReadIsRefused() =>
        AssertRefused(Chain() with { SketchPlanes = new Dictionary<int, FamilySketchPlane>() },
            "unsupported-construct", "sketch plane of curve 166");

    // So is what a curve of no sketch stands on. Locks hold its end at its angle without an alignment, and it is computed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFollowedArcOfNoSketchIsRefusedOnlyWhereItIsAligned(bool aligned)
    {
        var disc = SyntheticArcs.Disc();
        var loose = disc with
        {
            Lines = [.. disc.Lines, SyntheticArcs.Arc(166, 0, [0, 0, 0], 1, 0, Math.PI / 2)],
            AngularDimensions = [new(193, [new(166, 0, 0), new(166, 0, 1)], -1, Math.PI / 2, 12, 1, false)],
            Dimensions = [.. disc.Dimensions,
                SyntheticFamily.Alignment(190, 1, (4, 0, -1), (166, 1, -1)), SyntheticFamily.Alignment(191, 1, (4, 0, -1), (166, 0, 0))],
            RadialDimensions = [.. disc.RadialDimensions!, new(196, new(166, 0, -1), Radius, 1, 12, 0, false, 0)],
            Referrers = [.. disc.Referrers, new(196, "RadialDim", "ArcRef.GeomRef.m_elemId", 166)],
        };

        if (!aligned) Model(loose);
        else AssertRefused(loose with { ArcAlignments = [new(195, new(41, 0, -1), new(166, 0, -1), 14)] },
            "unsupported-construct", "sketch plane of curve 166");
    }

    // A filled region is a drawing of one view: an unlocked alignment of its younger arc to the arc of a form, or a length to an
    // older plane that no parameter gives, makes the region follow and holds nothing of the form.
    [Fact]
    public void AnUnlockedAlignmentOfAnArcOfAFilledRegionHoldsNothing()
    {
        foreach (var (diameter, reach) in new[] { (2, 1), (3, 1), (2, 4) })
        {
            var (model, positions) = Solve(WithRegionArc(), (Diameter, diameter), (Reach, reach));
            Assert.DoesNotContain(model.Equations, equation => equation.SourceElementId == 195);
            Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal((diameter / 2.0, 0),
                (positions[arc!.Value.Radius], Math.Round(positions[arc.Value.CenterU], 9))));
        }
    }

    // Anything else is not shown to leave the form alone: a sketch that is no filled region, a region older than the form, flags
    // that are not known, and a region that a parameter or anything but such a relation holds.
    [Theory]
    [InlineData("no region")]
    [InlineData("older")]
    [InlineData("flags")]
    [InlineData("label")]
    [InlineData("driven")]
    [InlineData("angle")]
    public void AnUnlockedAlignmentOfArcsThatMayMoveTheFormIsRefused(string fault)
    {
        var region = WithRegionArc();
        AssertRefused(fault switch
        {
            "no region" => region with { Referrers = [.. region.Referrers.Where(r => r.ClassName != "FilledRegion")] },
            "older" => region with { SourceIds = new Dictionary<int, long> { [166] = 1 } },
            "flags" => region with { UnlockedArcAlignments = [region.UnlockedArcAlignments[0] with { Flags = 1 }] },
            "label" => region with { Dimensions = [.. region.Dimensions.Select(d => d.Id == 198 ? d with { ParameterIds = [Reach] } : d)] },
            "driven" => region with { Dimensions = [.. region.Dimensions.Select(d => d.Id == 198 ? d with { DrivenSegments = new HashSet<int> { 0 } } : d)] },
            _ => region with { Referrers = [.. region.Referrers, new(199, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 166)] },
        }, "unrecognized-reference", "ArcAlignment 195");
    }

    /// <summary>The disc with the quarter arc 166 of a filled region: an unlocked alignment ties it to the half 41 of the disc, and an
    /// unlocked length its centre to the plane 3, which the parameter 104 moves.</summary>
    private static FamilyRecords WithRegionArc()
    {
        var disc = SyntheticArcs.Disc();
        return disc with
        {
            Lines = [.. disc.Lines, SyntheticArcs.Arc(166, 160, [0, 0, 0], 1, 0, Math.PI / 2)],
            Planes = [.. disc.Planes, new(3, "RefPlane", 12, [1, 0, 0], [1, 0, 0])],
            Dimensions = [.. disc.Dimensions, SyntheticFamily.Linear(197, 0, 8, [(1, 0, -1), (3, 0, -1)], [0], [Reach], [1]),
                SyntheticFamily.Linear(198, 0, 28, [(3, 0, -1), (166, 1, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [1])],
            UnlockedArcAlignments = [new(195, new(166, 0, -1), new(41, 0, -1), 14)],
            Referrers = [.. disc.Referrers,
                new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 41), new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 166),
                new(198, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 166),
                new(99, "FilledRegion", "SketchedRegion.m_sketchId", 160)],
        };
    }

    /// <summary>The disc with the quarter arcs 166 and 176 of a sketch of their own, aligned in a row to its half 41; the only
    /// radius label is on 176.</summary>
    private static FamilyRecords Chain()
    {
        var disc = SyntheticArcs.Disc();
        int[] arcs = [166, 176];
        return disc with
        {
            Lines = [.. disc.Lines, .. arcs.Select(id => SyntheticArcs.Arc(id, 160, [0, 0, 0], 1, 0, Math.PI / 2))],
            Constraints = [.. disc.Constraints, new(160, "VarSketchArcEndAngleConstrObj")],
            ArcEndAngles = [.. disc.ArcEndAngles!, .. arcs.Select(id => new FamilyArcEndAngle(160, id, 0))],
            AngularDimensions = [.. arcs.Select((id, i) =>
                new FamilyAngularDimension(193 + i, [new(id, 0, 0), new(id, 0, 1)], -1, Math.PI / 2, 12, 1, false))],
            ArcAlignments = [new(195, new(41, 0, -1), new(166, 0, -1), 14), new(197, new(166, 0, -1), new(176, 0, -1), 14)],
            RadialDimensions = [new(196, new(176, 0, -1), Radius, 1, 12, 0, false, 0)],
            Referrers = [.. disc.Referrers.Where(r => r.RecordId != 25),
                new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 41), new(195, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 166),
                new(197, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 166), new(197, "ArcAlignment", "ArcRef.GeomRef.m_elemId", 176),
                new(196, "RadialDim", "ArcRef.GeomRef.m_elemId", 176)],
        };
    }

    [Fact]
    public void ADiameterOfAClosedArcSetsTheRadiusOfBothHalves()
    {
        var (model, positions) = Solve(SyntheticArcs.ClosedDisc(), (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1.5, 0), Corner(model, positions, 0, 1));
        Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal(1.5, positions[arc!.Value.Radius], 1e-12));
    }

    // Nothing holds the centre, so the circle stays by it as the oldest element; its quadrant points follow the diameter.
    [Fact]
    public void ALabelledCircleThatNothingHoldsStaysByItsCentre()
    {
        var disc = SyntheticArcs.ClosedDisc();
        var free = disc with { Dimensions = [.. disc.Dimensions.Where(dimension => dimension.Id is 24 or 34)] };

        var (model, positions) = Solve(free, (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1.5, 0), Corner(model, positions, 0, 1));
    }

    // The circle of a hole is drawn the other way round: its halves turn the other way from the closed arc of the sketch, about
    // the same centre and radius (the hole of the extrusion of the sample valve is stored so).
    [Fact]
    public void ACircleWhoseHalvesTurnTheOtherWayFromTheClosedArcIsTheSameCircle()
    {
        var (model, positions) = Solve(SyntheticArcs.ClosedDisc(halvesFlipped: true), (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1.5, 0), Corner(model, positions, 0, 1));
        Assert.All(model.Extrusions[0].Arcs![0], arc =>
        {
            Assert.Equal(-1, arc!.Value.Way);
            Assert.Equal(1.5, positions[arc.Value.Radius], 1e-12);
        });
    }

    // A half is of a circle only when the closed arc it names is that circle.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AHalfOfNoSuchCircleIsRefused(int fault)
    {
        var disc = SyntheticArcs.ClosedDisc();
        var halves = disc.Lines.Select(line => line.Id switch
        {
            -1 when fault == 0 => line with { CircleId = 999 },
            -1 when fault == 1 => line with { CircleId = 41, Arc = line.Arc! with { Radius = 1.5 } },
            41 when fault == 2 => line with { Arc = line.Arc! with { Center = [0.5, 0, 0] } },
            _ => line,
        }).ToList();

        AssertRefused(disc with { Lines = halves }, "unrecognized-reference", "curve -1");
    }

    // The sample family of the Revit MEP extension: its round forms are circles that are one closed arc of the sketch, each
    // split in two half arcs in the profile of its extrusion.
    [SkippableFact]
    public void EveryTypeOfAFamilyWithClosedCirclesComputes()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/rme_advanced_sample_family.rfa"),
            new RvtReaderOptions());

        var halves = document.RawData.Family!.Records!.Lines.Where(line => line.CircleId != null).ToList();
        Assert.Equal(6, halves.Count);
        Assert.Equal(7, document.FamilyTypes!.Types.Count);
        for (int type = 0; type < document.FamilyTypes.Types.Count; type++)
        {
            var computed = ElementMeshes.ComputeFamilyType(document, type);
            Assert.True(computed.Elements is { Count: > 0 }, $"type {type}: {computed.Refusal?.Code} {computed.Refusal?.Detail}");
        }
    }

    // The round side of an extrusion that a combination joins is named by the face of the combination: it is measured as the arc the side
    // is drawn from, as the arc itself is. A face that no member gives is no arc, and refuses.
    [Theory]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public void ADiameterToTheRoundSideOfAJoinedExtrusionIsThatOfItsArc(int tag, bool named)
    {
        var disc = SyntheticArcs.Disc();
        var records = disc with
        {
            Combinations = [new FamilyCombinationRecord(60, [SyntheticFamily.Extrusion],
                new Dictionary<int, FamilyFaceOrigin> { [50] = new(SyntheticFamily.Extrusion, 2) })],
            RadialDimensions = [disc.RadialDimensions![0] with { Arc = new(60, tag, -1) }],
            Referrers = [.. disc.Referrers.Where(r => r.ClassName != "RadialDim"), new(25, "RadialDim", "ArcRef.GeomRef.m_elemId", 60)],
        };

        if (named)
        {
            var (_, positions) = Solve(records, (Diameter, 3));
            Assert.Equal(1.5, positions[Model(records).Extrusions[0].Arcs![0][0]!.Value.Radius], 1e-12);
        }
        else AssertRefused(records, "unrecognized-reference", "60");
    }

    // The diameter of the radial dimension is twice the radius of both halves, which meet where the circle ends.
    [Fact]
    public void ADiameterSetsTheRadiusOfBothHalves()
    {
        var (model, positions) = Solve(SyntheticArcs.Disc(), (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1.5, 0), Corner(model, positions, 0, 1));
        Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal(1.5, positions[arc!.Value.Radius], 1e-12));
    }

    [Fact]
    public void ARadiusStyleSetsTheRadiusItself()
    {
        var disc = SyntheticArcs.Disc(style: 0, value: 1, parameter: Radius);

        var (model, positions) = Solve(disc, (Radius, 1.5));

        Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal(1.5, positions[arc!.Value.Radius], 1e-12));
    }

    [Fact]
    public void AnArcDrawnTheOtherWayRoundTurnsTheOtherWay()
    {
        var (model, _) = Solve(SyntheticArcs.Disc(flipped: true));

        Assert.All(model.Extrusions[0].Arcs![0], arc => Assert.Equal((-1, 2), (arc!.Value.Way, arc.Value.Quarters)));
    }

    [Fact]
    public void AProfileCurveThatRunsAgainstItsArcTurnsTheOtherWay()
    {
        var disc = SyntheticArcs.Disc().WithExtrusion(e => e with
        {
            ProfileCurves = new Dictionary<int, FamilyProfileCurve> { [0] = new(41, true), [1] = new(42, true) },
        });

        var (model, positions) = Solve(disc);

        // It leaves from the end of the line it copies, and turns the other way.
        Assert.Equal((-1, 0), Corner(model, positions, 0, 0));
        Assert.Equal((1, 0), Corner(model, positions, 0, 1));
        var arcs = model.Extrusions[0].Arcs![0].Select(arc => arc!.Value).ToArray();
        Assert.Equal([-1, -1], arcs.Select(arc => arc.Way));
        Assert.Equal([2, 0], arcs.Select(arc => arc.StartQuarter));
    }

    [Fact]
    public void TheFacetsOfTheStoredFacesAreKept()
    {
        var defaults = Assert.Single(Model(SyntheticArcs.Disc()).Extrusions).Arcs![0];
        var stored = Model(SyntheticArcs.Disc().WithExtrusion(e => e with
        {
            FaceFacets = new Dictionary<int, int> { [2] = 4, [3] = 5 },
        })).Extrusions[0].Arcs![0];

        // Three to a quarter turn when the file stores none.
        Assert.Equal([6, 6], defaults.Select(arc => arc!.Value.Facets));
        Assert.Equal([4, 5], stored.Select(arc => arc!.Value.Facets));
    }

    [Fact]
    public void ARoundedRectangleKeepsItsLinesBetweenItsArcs()
    {
        var (model, positions) = Solve(SyntheticArcs.RoundedLeaf(), (Width, 4), (Radius, 0.4));

        var corners = Enumerable.Range(0, 8).Select(i => Corner(model, positions, 0, i)).ToList();
        Assert.Equal([(-1.6, -0.5), (1.6, -0.5), (2, -0.1), (2, 0.1), (1.6, 0.5), (-1.6, 0.5), (-2, 0.1), (-2, -0.1)],
            corners);
        var arcs = model.Extrusions[0].Arcs![0];
        Assert.Equal([false, true, false, true, false, true, false, true], arcs.Select(arc => arc != null));
        Assert.All(arcs.OfType<FamilyArcSegment>(), arc =>
        {
            Assert.Equal(0.4, positions[arc.Radius], 1e-12);
            Assert.Equal((1, 1, 3), (arc.Way, arc.Quarters, arc.Facets));
        });
        Assert.Equal([3, 0, 1, 2], arcs.OfType<FamilyArcSegment>().Select(arc => arc.StartQuarter));
        Assert.Null(FamilyContourChecks.Check(model, positions,
            new Dictionary<long, double> { [Width] = 4, [Height] = 2, [Radius] = 0.4 }));
    }

    // The end of a corner arc that the sketch holds by a tangent join to a side it keeps along its axis is held at its angle: the
    // radius still gives the corner, and the shape is the one the angle constraint gives.
    [Fact]
    public void ATangentJoinToAStraightSideHoldsTheEndOfAnArc()
    {
        var (model, positions) = Solve(TangentCorner(new(45, 1, 42, 0)), (Width, 4), (Radius, 0.4));

        Assert.Equal((2, -0.1), Corner(model, positions, 0, 2));
        Assert.Equal(0.4, positions[model.Extrusions[0].Arcs![0].OfType<FamilyArcSegment>().First().Radius], 1e-12);
    }

    // Ends that do not meet, or a radius that is not square to the line, are no tangent join that holds an angle.
    [Theory]
    [InlineData(45, 1, 41, 0)]
    [InlineData(45, 0, 42, 0)]
    public void ATangentJoinWhereTheCurvesAreNotTangentHoldsNothing(int arc, int arcEnd, int line, int lineEnd) =>
        AssertRefused(TangentCorner(new(arc, arcEnd, line, lineEnd)), "unrecognized-reference", "VarSketchTangentJoinConstrObj");

    private static FamilyRecords TangentCorner(FamilyTangentJoin join)
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        return leaf with
        {
            ArcEndAngles = Without(leaf, (45, 1)),
            Constraints = [.. leaf.Constraints, new(40, "VarSketchTangentJoinConstrObj", Tangent: join)],
        };
    }

    // Two corners of 0.6 leave the right line of 1 high with a length of -0.2.
    [Fact]
    public void ARadiusThatTurnsALineBackIsDegenerate()
    {
        var (model, positions) = Solve(SyntheticArcs.RoundedLeaf(), (Radius, 0.6));

        var refusal = FamilyContourChecks.Check(model, positions,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.6 });

        Assert.Equal("degenerate-geometry", refusal?.Code);
    }

    [Fact]
    public void ARadiusOfZeroIsDegenerate()
    {
        var (model, positions) = Solve(SyntheticArcs.Disc(), (Diameter, 0));

        var refusal = FamilyContourChecks.Check(model, positions, new Dictionary<long, double> { [Height] = 2, [Diameter] = 0 });

        Assert.Equal("degenerate-geometry", refusal?.Code);
    }

    // An arc off the axes through its centre is one of any turn; this one is joined by the other half (42) to an end of that half
    // which is not where it starts.
    [Fact]
    public void AnArcOffTheAxesThroughItsCentreJoinedWhereItDoesNotStartIsInconsistent() =>
        AssertRefused(SyntheticArcs.Disc().WithLine(41, _ => SyntheticArcs.Arc(41, 40, [0, 0, 0], 1, 0.1, Math.PI)),
            "inconsistent", "42");

    // A frame of 1e10 puts the direction of an end at 1e10 along an axis: it is refused whatever the runtime does with a
    // double that no int holds (the .NET 8 cast gives int.MinValue, whose absolute value throws).
    [Fact]
    public void AnArcWithAnHugeFrameIsUnsupported() =>
        AssertRefused(SyntheticArcs.Disc().WithLine(41, line => line with
            { Arc = line.Arc! with { XAxis = [1e10, 0, 0], YAxis = [0, 1e10, 0] } }), "unsupported-construct", "41");

    [Fact]
    public void AnArcWhoseEndsAreNotHeldAtAnAngleRefuses()
    {
        var leaf = SyntheticArcs.RoundedLeaf();

        AssertRefused(leaf with { ArcEndAngles = Without(leaf, (45, 1)) }, "unsupported-construct", "45");
        AssertRefused(leaf with { ArcEndAngles = Without(leaf, (47, 0), (47, 1)) }, "unsupported-construct", "47");
        AssertRefused(leaf with { ArcEndAngles = null }, "unsupported-construct", "45");
    }

    private static List<FamilyArcEndAngle> Without(FamilyRecords records, params (int Arc, int End)[] ends) =>
        records.ArcEndAngles!.Where(a => !ends.Contains((a.ArcLineId, a.End))).ToList();

    // The circle tool holds three of the four ends of its two half arcs at an angle: the fourth end is where the other half
    // joins it, so the two halves are one circle.
    [Theory]
    [InlineData(42, 1)]
    [InlineData(42, 0)]
    [InlineData(41, 0)]
    public void ACircleWithOneEndOfOneHalfFreeIsStillACircle(int arc, int end)
    {
        var disc = SyntheticArcs.Disc();
        var circle = disc with { ArcEndAngles = Without(disc, (arc, end)) };

        var (model, positions) = Solve(circle, (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.All(model.Extrusions[0].Arcs![0], a => Assert.Equal(1.5, positions[a!.Value.Radius], 1e-12));
    }

    // Free ends of both halves, or of one half at both ends, leave a half that may be any arc through its two points.
    [Fact]
    public void ACircleWithMoreFreeEndsIsUnsupported()
    {
        var disc = SyntheticArcs.Disc();

        AssertRefused(disc with { ArcEndAngles = Without(disc, (41, 1), (42, 1)) }, "unsupported-construct", "41");
        AssertRefused(disc with { ArcEndAngles = Without(disc, (42, 0), (42, 1)) }, "unsupported-construct", "42");
        AssertRefused(disc with { ArcEndAngles = null }, "unsupported-construct", "41");
    }

    // Two arcs that join at both ends but turn no full circle between them leave the file drawing a joint apart: the end that no
    // angle holds is taken where the file draws it, and the join then disagrees with the other arc.
    [Fact]
    public void ATwoArcLoopThatTurnsNoFullCircleHasAJoinThatDisagrees()
    {
        var disc = SyntheticArcs.Disc().WithLine(42, line => SyntheticArcs.Arc(42, 40, [0, 0, 0], 1, Math.PI, 1.5 * Math.PI));

        AssertRefused(disc with { ArcEndAngles = Without(disc, (42, 1)) }, "inconsistent", "42");
    }

    // A round profile family draws its circle as four quarters and holds seven of their eight ends at an angle (more may be free:
    // see ACircleOfFourQuartersWhoseFreeEndsEachJoinAHeldEndIsStillACircle).
    [Theory]
    [InlineData(44, 1)]
    [InlineData(41, 0)]
    [InlineData(42, 1)]
    public void ACircleOfFourQuartersWithOneEndFreeIsStillACircle(int arc, int end)
    {
        var disc = SyntheticArcs.QuarterDisc();

        var (model, positions) = Solve(disc with { ArcEndAngles = Without(disc, (arc, end)) }, (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.Equal((0, 1.5), Corner(model, positions, 0, 1));
        Assert.All(model.Extrusions[0].Arcs![0], a => Assert.Equal(1.5, positions[a!.Value.Radius], 1e-12));
    }

    // A quarter whose two ends no angle holds, joined at both to ends that are held, with its own radius and centre held by a
    // label and by the planes: the neighbours put its ends, so the angle taken at them agrees with the sketch and puts nothing.
    [Fact]
    public void ACircleOfFourQuartersWithAllEndsOfTwoFreeIsStillACircle()
    {
        var (model, positions) = Solve(WithFreeQuarters(SyntheticArcs.QuarterDisc(), 42, 44), (Diameter, 3));

        Assert.Equal((1.5, 0), Corner(model, positions, 0, 0));
        Assert.Equal((-1.5, 0), Corner(model, positions, 0, 2));
        Assert.All(model.Extrusions[0].Arcs![0], a => Assert.Equal(1.5, positions[a!.Value.Radius], 1e-12));
    }

    // The same where neither the planes nor a label hold the centre and the radius of one of them: only the angle taken at its
    // ends would put its circle.
    [Fact]
    public void AQuarterWithFreeEndsAndNoCircleHeldIsNotWhatPutsTheCircle()
    {
        var quarters = WithFreeQuarters(SyntheticArcs.QuarterDisc(), 42, 44);

        AssertRefused(quarters with
        {
            Dimensions = [.. quarters.Dimensions.Where(d => d.Id is not (202 or 203))],
            RadialDimensions = [.. quarters.RadialDimensions!.Where(r => r.Arc.ElementId != 44)],
        }, "unsupported-construct", "curve");
    }

    // The arcs of the circle without any end held, each with a radial dimension and its centre aligned to both planes.
    private static FamilyRecords WithFreeQuarters(FamilyRecords disc, params int[] arcs) => disc with
    {
        ArcEndAngles = [.. disc.ArcEndAngles!.Where(held => !arcs.Contains(held.ArcLineId))],
        Dimensions =
        [
            .. disc.Dimensions,
            .. arcs.SelectMany((arc, i) => new[]
            {
                SyntheticFamily.Alignment(200 + 2 * i, 0, (1, 0, -1), (arc, 1, -1)),
                SyntheticFamily.Alignment(201 + 2 * i, 1, (4, 0, -1), (arc, 1, -1)),
            }),
        ],
        RadialDimensions =
        [
            .. disc.RadialDimensions!,
            .. arcs.Select((arc, i) => new FamilyRadialDimension(210 + i, new(arc, 0, -1), 102, 2, 12, 0, false, 9)),
        ],
        Referrers =
        [
            .. disc.Referrers,
            .. arcs.Select((arc, i) => new FamilyReferrer(210 + i, "RadialDim", "ArcRef.GeomRef.m_elemId", arc)),
        ],
    };

    // Two free ends of a circle of quarters leave the circle to the angles taken at them (unsupported); an arc that does not
    // meet its neighbours where the file draws it is a join that disagrees (inconsistent).
    [Fact]
    public void FourQuartersWithMoreFreeEndsAreUnsupportedAndOneOffTheCircleHasAJoinThatDisagrees()
    {
        var disc = SyntheticArcs.QuarterDisc();

        AssertRefused(disc with { ArcEndAngles = Without(disc, (42, 1), (44, 1)) }, "unsupported-construct", "42");
        var other = disc.WithLine(42, _ => SyntheticArcs.Arc(42, 40, [0, 0.5, 0], 0.5, Math.PI / 2, Math.PI));
        AssertRefused(other with { ArcEndAngles = Without(disc, (44, 1)) }, "inconsistent", "42");
    }

    // An end that no angle holds, of a corner that is no part of a circle, is taken at the angle the file draws it. That is no
    // guess where the relations put the end themselves (here a length from the front plane puts the start of the right side,
    // where the corner ends): the angle then only agrees with them, and a type that moves the end contradicts it. Without that
    // length the corner is refused: nothing but the angle would put its end (AnArcWhoseEndsAreNotHeldAtAnAngleRefuses).
    [Fact]
    public void ACornerWithAFreeEndThatTheOtherRelationsPutIsOnlyChecked()
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var free = leaf with { ArcEndAngles = Without(leaf, (45, 1)) };
        var held = free.Add(SyntheticFamily.Linear(70, 1, 12, [(5, 0, -1), (42, 0, 0)], [FamilyRules.LockedSegmentFlag], [-1], [0.25]));

        var (model, positions) = Solve(held);
        var corners = model.Extrusions[0].Loops[0].Select(v => (Math.Round(positions[v.X], 9), Math.Round(positions[v.Y], 9))).ToList();

        Assert.Equal((1.5, -0.25), corners[2]);
        // The radius moves the end that the length holds: nothing says the sketch then keeps the corner turned the way it is drawn.
        var moved = FamilySolver.Solve(Model(held), new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.4 });
        Assert.Equal("inconsistent", moved.Refusal?.Code);
        AssertRefused(free, "unsupported-construct", "45");
    }

    // The same corner whose free end only an unlocked length puts: the length is weak, and the angle taken at the end is a strong
    // relation that the solver holds first, so the length would yield to it unchecked and the angle put the end. The length is
    // checked instead: a type where it holds (the saved radius) puts the end where the length does, one where it would yield to
    // the angle (another radius) is refused.
    [Fact]
    public void ACornerWithAFreeEndThatOnlyAnUnlockedLengthPutsIsCheckedAgainstIt()
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var free = leaf with { ArcEndAngles = Without(leaf, (45, 1)) };
        var model = Model(free.Add(SyntheticFamily.Linear(70, 1, 12, [(5, 0, -1), (42, 0, 0)], [FamilyRules.UnlockedSegmentFlag],
            [-1], [0.25])));
        Dictionary<long, double> Type(double radius) => new() { [Width] = 3, [Height] = 2, [Radius] = radius };

        Assert.All(model.Equations.Where(equation => equation.IsWeak), equation => Assert.True(equation.MustHold));
        Assert.Null(FamilySolver.Solve(model, Type(0.25)).Refusal);
        var other = FamilySolver.Solve(model, Type(0.4)).Refusal;
        Assert.Equal(("inconsistent", "70"), (other?.Code, other?.Detail));
    }

    // A labelled length puts the free end, but only an unlocked radius holds the circle: end 0 is held at its angle and end 1 is
    // put, so the radius is free without the angle taken at end 1. That angle is strong and held first, so in a type it would put
    // the radius and the centre, and the unlocked radius would yield to it unchecked. The radius is checked instead: a type where
    // it holds (the saved length) is as saved, one where it would yield to the angle (another length) is refused.
    [Fact]
    public void ACornerWhoseCircleOnlyAnUnlockedRadiusHoldsIsCheckedAgainstIt()
    {
        var leaf = SyntheticArcs.RoundedLeaf();
        var free = leaf with
        {
            ArcEndAngles = Without(leaf, (45, 1)),
            RadialDimensions = [.. leaf.RadialDimensions!.Select(radial => radial.Id == 61
                ? radial with { ParameterId = -1, SegmentFlags = FamilyRules.UnlockedSegmentFlag } : radial)],
        };
        var model = Model(free.Add(SyntheticFamily.Linear(70, 1, 12, [(5, 0, -1), (42, 0, 0)], [FamilyRules.LockedSegmentFlag],
            [108], [0.25])));
        Dictionary<long, double> Type(double length) => new() { [Width] = 3, [Height] = 2, [Radius] = 0.25, [108] = length };

        Assert.All(model.Equations.Where(equation => equation.IsWeak), equation => Assert.True(equation.MustHold));
        Assert.Null(FamilySolver.Solve(model, Type(0.25)).Refusal);
        var other = FamilySolver.Solve(model, Type(0.2)).Refusal;
        Assert.Equal(("inconsistent", "61"), (other?.Code, other?.Detail));
    }

    // The sketch holds only the upper end of the left arc at its angle: its radius is that of the circle through its ends, and its
    // centre follows, once the weak relations have held what they can. A locked length from that centre (or from a plane) puts the
    // free end of a corner, so the strong relations put it, and the family computes whichever way the length is measured.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFreeEndPutByTheCentreOfAnArcWhoseRadiusItsEndsFindIsStillOnlyChecked(bool fromCentre)
    {
        var records = SyntheticArcs.ArcSidedRoundedLeaf(fromCentre);

        foreach (double width in new[] { 3.0, 4.0 })
        {
            var (model, positions) = Solve(records, (Width, width));
            var left = model.Extrusions[0].Arcs![0][6]!.Value;

            Assert.Equal(1, positions[left.Radius], 1e-8);
            Assert.Equal(-width / 2 + Math.Sqrt(1 - 0.0625), positions[left.CenterU], 1e-8);
            Assert.Equal(0, positions[left.CenterV], 1e-8);
            Assert.Equal((width / 2, -0.25), Corner(model, positions, 0, 2));
        }
    }

    // Which variables the relations determine is the same asked of all of them in one pass as asked of one at a time, also of
    // those that only the second placing of the ends of arcs puts: the radius and the centre of an arc that only the circle
    // through its ends gives, and the end of another arc that a length from the centre puts.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatTheRelationsDetermineIsTheSameAskedOfAllVariablesAtOnceAsOfOneAtATime(bool fromCentre)
    {
        var model = Model(SyntheticArcs.ArcSidedRoundedLeaf(fromCentre));
        var values = model.Equations.Select(equation => equation.ParameterId).OfType<long>().Distinct().ToDictionary(id => id, _ => 0.0);
        var variables = Enumerable.Range(0, model.Variables.Count).ToList();

        var together = FamilySolver.Determined(model, values, variables);

        foreach (int variable in variables)
        {
            bool alone = FamilySolver.Solve(model, values, structureOnly: true, [variable]).Refusal?.Code != "underdetermined";
            Assert.True(alone == together.Contains(variable), $"variable {variable}: alone {alone}");
        }
        // The arc whose circle the ends give has a radius and a centre only that way.
        var left = model.Extrusions[0].Arcs![0][6]!.Value;
        Assert.Contains(left.Radius, together);
        Assert.Contains(left.CenterU, together);
        Assert.Contains(left.CenterV, together);
    }

    [Fact]
    public void AQueryThatNeedsTheSlantedLinePassDoesNotDropAFirstPassDetermination()
    {
        const int corner = 7, onSlantedLine = 8, free = 12;
        FamilyVariable[] variables =
        [
            new(1, false), new(1, false), new(1.5, true), new(Math.Sqrt(0.5), true),
            new(1, true), new(2, true), new(0.5, false), new(0.75, false),
            new(1, false), new(1, false), new(0, true), new(Math.Sqrt(2), true), new(0, false),
            new(1.5, false),
        ];
        var model = new FamilyModel(variables,
        [
            new([new(0, 1), new(1, -1)], null, 1, 0, 70),
            new([new(0, 1)], null, 1, 2, 71, IsWeak: true),
            new([new(13, 1), new(6, -1)], null, 1, 1, 72),
            new([new(corner, 1), new(6, -1)], null, 1, 0.25, 73),
            new([new(onSlantedLine, 1), new(9, -1)], null, 1, 0, 74),
        ], [])
        {
            ArcEnds =
            [
                // On a retry the first end goes to its saved intersection (1, 1), not (2, 2) as the unlocked length gives it.
                new(0, 1, 2, 2, 3, null, 80),
                // The next arc takes its radius from (1, 2) and (2, 2), but cannot find it from (1, 2) and (1, 1).
                new(4, 5, 13, 5, 6, Math.PI, 81), new(0, 1, 13, 5, 6, null, 81),
                new(onSlantedLine, 9, 10, 10, 11, null, 82),
            ],
        };
        var values = new Dictionary<long, double>();

        Assert.Equal(0.75, FamilySolver.Solve(model, values, structureOnly: true, [corner]).Positions![corner], 1e-9);
        Assert.Equal(1, FamilySolver.Solve(model, values, structureOnly: true, [onSlantedLine]).Positions![onSlantedLine], 1e-9);
        Assert.Equal("underdetermined", FamilySolver.Solve(model, values, structureOnly: true, [free]).Refusal?.Code);
        Assert.True(FamilySolver.Determined(model, values, [corner, onSlantedLine, free]).SetEquals([corner, onSlantedLine]));
    }

    // A refusal that the values give (here a relation that holds at no value of its label but one) comes after the asking, and says
    // nothing of a variable that no relation determines: asked of it, in one pass or alone, it stays undetermined.
    [Fact]
    public void ValuesThatTheRelationsRefuseDoNotMakeAnUndeterminedVariableDetermined()
    {
        FamilyVariable[] variables = [new(0, false), new(0, false), new(0, false)];
        FamilyEquation[] equations = [new([new(1, 1)], null, 1, 1, 70), new([new(1, 1)], Width, 1, 0, 71)];
        var model = new FamilyModel(variables, equations, []);
        var values = new Dictionary<long, double> { [Width] = 0 };

        Assert.Equal("inconsistent", FamilySolver.Solve(model, values, structureOnly: true).Refusal?.Code);
        Assert.Equal(new HashSet<int> { 1 }, FamilySolver.Determined(model, values, [0, 1, 2]));
        foreach (int variable in new[] { 0, 1, 2 })
            Assert.Equal(variable == 1, FamilySolver.Solve(model, values, structureOnly: true, [variable]).Refusal?.Code != "underdetermined");
    }

    // Where the length is not there at all, nothing but the angle would put the end: refused.
    [Fact]
    public void ACornerWithAFreeEndThatNothingButTheAngleWouldPutIsUnsupported()
    {
        var leaf = SyntheticArcs.RoundedLeaf();

        AssertRefused(leaf with { ArcEndAngles = Without(leaf, (45, 1)) }, "unsupported-construct", "45");
    }

    // An end of an arc that only a slanted line holds is where the line meets the circle (ADR-108), which Revit was shown to do for
    // a line that keeps its slope. A line whose slope a label gives turns in the types, and where it then meets the circle was not
    // shown: refused, in every type. The same line held at its slope by an unlabelled angle puts the end.
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.05)]
    public void AnEndOfAnArcThatOnlyALineWhoseSlopeALabelGivesHoldsIsUnderdetermined(double turn)
    {
        var leaning = SyntheticArcs.LeaningFrontLeaf();
        var kept = leaning with { AngularDimensions = [leaning.AngularDimensions![0] with { ParameterId = -1 }] };
        var values = new Dictionary<long, double>
            { [Width] = 3, [Height] = 2, [Radius] = 1.7, [107] = leaning.AngularDimensions![0].Value + turn };

        var refusal = FamilySolver.Solve(Model(leaning), values).Refusal;

        Assert.Equal(("underdetermined", "42"), (refusal?.Code, refusal?.Detail));
        Assert.Null(FamilySolver.Solve(Model(kept), values).Refusal);
    }

    // Nor is an end that a line holds where the labelled side only puts that line: here the end of the arc is the end of the
    // labelled side plus a fixed offset (a second side at a locked angle and a locked run), so it moves along a line as the label
    // turns the side, and is no term of the labelled relation. Refused in every type too; unlabelled, the end is put.
    [Theory]
    [InlineData(-0.02)]
    [InlineData(0.0)]
    [InlineData(0.02)]
    public void AnEndOfAnArcAnOffsetFromASideWhoseSlopeALabelGivesIsUnderdetermined(double turn)
    {
        var offset = SyntheticArcs.OffsetFrontLeaf();
        var kept = offset with { AngularDimensions = [offset.AngularDimensions![0] with { ParameterId = -1 }, offset.AngularDimensions[1]] };
        var values = new Dictionary<long, double>
            { [Width] = 3, [Height] = 2, [Radius] = 1.6, [107] = offset.AngularDimensions[0].Value + turn };

        var refusal = FamilySolver.Solve(Model(offset), values).Refusal;

        Assert.Equal(("underdetermined", "42"), (refusal?.Code, refusal?.Detail));
        Assert.Null(FamilySolver.Solve(Model(kept), values).Refusal);
    }

    // The quarters of QuarterDisc with its centre on both centre planes, so that the angles at the ends are not what places it.
    private static FamilyRecords CentredQuarterDisc()
    {
        var disc = SyntheticArcs.QuarterDisc();
        return disc with
        {
            Dimensions = [.. disc.Dimensions, SyntheticFamily.Alignment(35, 0, (1, 0, -1), (41, 1, -1)),
                SyntheticFamily.Alignment(36, 1, (4, 0, -1), (41, 1, -1))],
        };
    }

    private static (int Arc, int End)[] Ends(string ends) =>
        [.. ends.Split(',').Select(end => (int.Parse(end[..2]), int.Parse(end[3..])))];

    // Every free end joins a held end of another quarter, which puts it where that end is: any number of them may be free.
    [Theory]
    [InlineData("41:0,41:1")]
    [InlineData("41:1,43:1")]
    [InlineData("41:0,42:1")]
    [InlineData("41:0,41:1,42:1")]
    public void ACircleOfFourQuartersWhoseFreeEndsEachJoinAHeldEndIsStillACircle(string free)
    {
        var disc = CentredQuarterDisc();

        // The label still drives the circle at other values than the one the check of the model tries.
        foreach (double diameter in new[] { 3.0, 5.0 })
        {
            var (model, positions) = Solve(disc with { ArcEndAngles = Without(disc, Ends(free)) }, (Diameter, diameter));

            Assert.Equal((diameter / 2, 0), Corner(model, positions, 0, 0));
            Assert.Equal((0, diameter / 2), Corner(model, positions, 0, 1));
            Assert.Equal((-diameter / 2, 0), Corner(model, positions, 0, 2));
            Assert.All(model.Extrusions[0].Arcs![0], a => Assert.Equal(diameter / 2, positions[a!.Value.Radius], 1e-12));
        }
    }

    // A free end that joins a free end has no held end to be put by.
    [Theory]
    [InlineData("41:1,42:0")]
    [InlineData("42:1,43:0,41:0")]
    public void AFreeEndJoinedToAFreeEndIsUnsupported(string free)
    {
        var disc = CentredQuarterDisc();

        AssertRefused(disc with { ArcEndAngles = Without(disc, Ends(free)) }, "unsupported-construct", "curve 4");
    }

    // A join whose stored end is neither 0 nor 1 names no held end to put a free end by, and is refused rather than indexed.
    [Fact]
    public void AJoinWhoseEndIsNotZeroOrOneDoesNotHoldAFreeEnd()
    {
        var disc = CentredQuarterDisc();
        var bad = disc with
        {
            Joints = [new FamilySketchJoint(44, 2, 41, 0), .. disc.Joints],
            ArcEndAngles = Without(disc, (41, 0)),
        };

        AssertRefused(bad, "unsupported-construct", "join of curve 44");
    }

    // With the centre named by nothing the angles at the ends put the circle: two free ends leave it to the angle assumed.
    [Theory]
    [InlineData("41:0,41:1")]
    [InlineData("41:1,43:1")]
    public void FreeEndsOfACircleWhoseCentreNothingPlacesAreUnsupported(string free)
    {
        var disc = SyntheticArcs.QuarterDisc();

        AssertRefused(disc with { ArcEndAngles = Without(disc, Ends(free)) }, "unsupported-construct", "curve 4");
    }

    // An unlocked distance that nothing labels, from the centre plane to the start of arc 41: 1 ft at the saved diameter.
    private static FamilyDimensionRecord WeakDistance() =>
        SyntheticFamily.Linear(60, 0, 8, [(1, 0, -1), (41, 0, 0)], [0], [-1], [1]);

    // Both systems are determined here, but not by the same relations: without the angles assumed at the free ends the weak
    // distance places the circle (1 ft from the plane, whichever diameter the label gives), while with them the diameter does
    // and the distance is dropped as redundant. That moves the circle at any diameter other than the saved one.
    [Theory]
    [InlineData("41:0,41:1")]
    [InlineData("41:1,43:1")]
    [InlineData("41:1,42:1")]
    public void FreeEndsWhoseAssumedAnglesWouldDisplaceAWeakDistanceAreUnsupported(string free)
    {
        var disc = SyntheticArcs.QuarterDisc();

        AssertRefused(disc with
        {
            ArcEndAngles = Without(disc, Ends(free)), Dimensions = [.. disc.Dimensions, WeakDistance()],
        }, "unsupported-construct", "curve 4");
    }

    // Where the other relations place the circle, the weak distance yields to them and the free ends change nothing: at a
    // diameter other than the saved one it is not met.
    [Fact]
    public void FreeEndsWhoseAssumedAnglesAreImpliedLeaveAWeakDistanceToYield()
    {
        var disc = CentredQuarterDisc();
        var near = disc with
        {
            ArcEndAngles = Without(disc, Ends("41:0,41:1")), Dimensions = [.. disc.Dimensions, WeakDistance()],
        };

        foreach (double diameter in new[] { 2.0, 3.0 })
        {
            var (model, positions) = Solve(near, (Diameter, diameter));

            Assert.Equal((diameter / 2, 0), Corner(model, positions, 0, 0));
            Assert.All(model.Extrusions[0].Arcs![0], a => Assert.Equal(diameter / 2, positions[a!.Value.Radius], 1e-12));
        }
    }

    // A circle of quarters with one arc end free, the joined end held by an unlocked zero-length dimension instead of an
    // alignment, and an unlocked height dimension beside the driving height label: the assumed angles displace the zero-length
    // dimension, not the height, so the unlocked height yields and both the saved and the 3-foot types compute.
    [Fact]
    public void AnUnlockedHeightBesideDrivingHeightYieldsWithAFreeEndOfACircle()
    {
        var free = SyntheticArcs.QuarterDiscWithUnlockedHeight();
        var model = Model(free);
        Assert.All(model.Equations.Where(equation => equation.SourceElementId == 30), equation => Assert.True(equation.MustHold));
        Assert.All(model.Equations.Where(equation => equation.SourceElementId == 61), equation => Assert.False(equation.MustHold));

        foreach (double height in new[] { 2.0, 3.0 })
        {
            var (solved, positions) = Solve(free, (Diameter, 3), (Height, height));
            Assert.Equal((1.5, 0), Corner(solved, positions, 0, 0));
            Assert.Equal(height, positions[solved.Extrusions[0].End], 1e-12);
        }
        var held = SyntheticArcs.QuarterDiscWithUnlockedHeight(held: true);
        foreach (double height in new[] { 2.0, 3.0 })
        {
            var (solved, positions) = Solve(held, (Diameter, 3), (Height, height));
            Assert.Equal(height, positions[solved.Extrusions[0].End], 1e-12);
        }
    }

    // Many four-quarter circles, each with one free end, share their datum planes: which ends the strong relations put is
    // found once per equation set, so preparing them does not solve the whole family again for each free end.
    [Fact]
    public void ManyCirclesEachWithAFreeEndPrepareInOnePass()
    {
        var records = ManyQuarterDiscs(96);

        FamilyModelBuilder.Build(records);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var (model, refusal) = FamilyModelBuilder.Build(records);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Null(refusal);
        Assert.NotNull(model);
        Assert.Equal(96, model!.Extrusions.Count);
        Assert.True(allocated < 50_000_000, $"{allocated} bytes");
    }

    private static FamilyRecords ManyQuarterDiscs(int count)
    {
        var one = SyntheticArcs.QuarterDisc();
        one = one with { ArcEndAngles = [.. one.ArcEndAngles!.Where(held => !(held.ArcLineId == 44 && held.End == 1))] };
        static bool Plane(int id) => id is 1 or 4 or 7 or 8;
        static int Id(int id, int offset) => Plane(id) ? id : id + offset;
        var dimensions = new List<FamilyDimensionRecord>();
        var lines = new List<FamilySketchLine>();
        var joints = new List<FamilySketchJoint>();
        var constraints = new List<FamilySketchConstraint>();
        var extrusions = new List<FamilyExtrusionRecord>();
        var referrers = new List<FamilyReferrer>();
        var radials = new List<FamilyRadialDimension>();
        var endAngles = new List<FamilyArcEndAngle>();
        for (int i = 0; i < count; i++)
        {
            int offset = 1000 * i;
            dimensions.AddRange(one.Dimensions.Select(dimension => dimension with
            {
                Id = dimension.Id + offset,
                References = [.. dimension.References.Select(reference => reference with { ElementId = Id(reference.ElementId, offset) })],
            }));
            lines.AddRange(one.Lines.Select(line => line with
            {
                Id = line.Id + offset, SketchId = line.SketchId + offset,
                CircleId = line.CircleId is int circle ? circle + offset : null,
            }));
            joints.AddRange(one.Joints.Select(joint => joint with { LineId = joint.LineId + offset, OtherLineId = joint.OtherLineId + offset }));
            constraints.AddRange(one.Constraints.Select(constraint => constraint with
            {
                SketchId = constraint.SketchId + offset, CurveId = constraint.CurveId is int curve ? curve + offset : null,
            }));
            extrusions.AddRange(one.Extrusions.Select(extrusion => extrusion with
            {
                Id = extrusion.Id + offset, SketchId = extrusion.SketchId + offset,
                PlaneHost = extrusion.PlaneHost is { } host ? host with { ElementId = Id(host.ElementId, offset) } : null,
                ProfileCurves = extrusion.ProfileCurves.ToDictionary(pair => pair.Key, pair => pair.Value with { LineId = pair.Value.LineId + offset }),
            }));
            referrers.AddRange(one.Referrers.Select(referrer => referrer with
            {
                RecordId = referrer.RecordId + offset, TargetId = Id(referrer.TargetId, offset),
            }));
            radials.AddRange(one.RadialDimensions!.Select(radial => radial with
            {
                Id = radial.Id + offset, Arc = radial.Arc with { ElementId = Id(radial.Arc.ElementId, offset) },
            }));
            endAngles.AddRange(one.ArcEndAngles!.Select(end => end with { SketchId = end.SketchId + offset, ArcLineId = end.ArcLineId + offset }));
        }
        return one with
        {
            Dimensions = dimensions, Lines = lines, Joints = joints, Constraints = constraints, Extrusions = extrusions,
            Referrers = referrers, RadialDimensions = radials, ArcEndAngles = endAngles,
        };
    }

    // Without a plane for one of the points where the quarters join, the angle assumed at the free end would be all that puts
    // the circle: Revit leaves that open.
    [Fact]
    public void AFreeEndIsNotWhatPutsTheCircle()
    {
        var disc = SyntheticArcs.QuarterDisc();
        var loose = disc with { Dimensions = [.. disc.Dimensions.Where(d => d.Id != 33)] };

        AssertRefused(loose with { ArcEndAngles = Without(disc, (44, 1)) }, "unsupported-construct", "44");
    }

    // That an assumed angle puts nothing is a question of what the relations determine, not of values: an arc of any turn of
    // another form, whose circle the cut lines miss at the values the check tries, does not answer it.
    [Fact]
    public void AFreeEndIsNotWhatPutsTheCircleBesideAnArcOfAnyTurn()
    {
        var disc = SyntheticArcs.QuarterDisc();
        var beside = Beside(SyntheticArcs.BulgedLeaf(), disc);
        Assert.NotNull(Model(beside));

        AssertRefused(Beside(SyntheticArcs.BulgedLeaf(), disc with
        {
            Dimensions = [.. disc.Dimensions.Where(d => d.Id != 33)], ArcEndAngles = Without(disc, (44, 1)),
        }), "unsupported-construct", "144");
    }

    // The forms of both, those of the second renumbered by 100 (its sketch, curves, extrusion and dimensions; not the planes
    // and the level dimension both have).
    private static FamilyRecords Beside(FamilyRecords first, FamilyRecords second)
    {
        static int Moved(int id) => id is >= 25 and <= 50 ? id + 100 : id;
        static FamilyReference At(FamilyReference reference) => reference with { ElementId = Moved(reference.ElementId) };
        var extrusion = second.Extrusions[0];
        return first with
        {
            Lines = [.. first.Lines, .. second.Lines.Select(line => line with { Id = Moved(line.Id), SketchId = Moved(line.SketchId) })],
            Joints = [.. first.Joints, .. second.Joints.Select(j => new FamilySketchJoint(Moved(j.LineId), j.End, Moved(j.OtherLineId), j.OtherEnd))],
            Constraints = [.. first.Constraints, .. second.Constraints.Select(c => c with { SketchId = Moved(c.SketchId) })],
            Dimensions = [.. first.Dimensions, .. second.Dimensions.Where(d => d.Id != 24)
                .Select(d => d with { Id = Moved(d.Id), References = [.. d.References.Select(At)] })],
            Extrusions = [.. first.Extrusions, extrusion with
            {
                Id = Moved(extrusion.Id), SketchId = Moved(extrusion.SketchId),
                ProfileCurves = extrusion.ProfileCurves.ToDictionary(p => p.Key, p => p.Value with { LineId = Moved(p.Value.LineId) }),
            }],
            Referrers = [.. first.Referrers, .. second.Referrers.Where(r => r.RecordId is not (24 or 51))
                .Select(r => r with { RecordId = Moved(r.RecordId), TargetId = Moved(r.TargetId) })],
            RadialDimensions = [.. first.RadialDimensions ?? [], .. (second.RadialDimensions ?? [])
                .Select(r => r with { Id = Moved(r.Id), Arc = At(r.Arc) })],
            ArcEndAngles = [.. first.ArcEndAngles ?? [], .. (second.ArcEndAngles ?? [])
                .Select(a => new FamilyArcEndAngle(Moved(a.SketchId), Moved(a.ArcLineId), a.End))],
        };
    }

    // A damaged file: the other curve of a two-arc loop is a line that was not read. It is a refusal, not an exception, whichever
    // curve of the loop is looked at first.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ALoopWhoseOtherCurveIsNoLineOfTheSketchIsRefusedAsUnrecognized(int missing)
    {
        var disc = SyntheticArcs.Disc();
        var damaged = disc.WithExtrusion(e => e with
        {
            ProfileCurves = new Dictionary<int, FamilyProfileCurve> { [0] = new(missing == 0 ? 99 : 41, false), [1] = new(missing == 1 ? 99 : 42, false) },
        });

        // The arc that is read first has a free end, so that the loop is looked at for the circle it may complete.
        AssertRefused(damaged with { ArcEndAngles = Without(disc, (missing == 0 ? 42 : 41, 1)) }, "unrecognized-reference",
            $"profile curve {missing} of");
    }

    [Fact]
    public void AnArcOfAFullTurnIsUnsupported() =>
        AssertRefused(SyntheticArcs.Disc().WithLine(41, _ => SyntheticArcs.Arc(41, 40, [0, 0, 0], 1, 0, 2 * Math.PI)),
            "unsupported-construct", "41");

    [Fact]
    public void ALoopOfTwoLinesIsUnsupported()
    {
        var leaf = SyntheticFamily.Leaf();
        AssertRefused(leaf.WithExtrusion(e => e with { Loops = [[0, 1]] }), "unsupported-construct", "profile of 50");
    }

    [Fact]
    public void AnUnknownKindOfRadialDimensionStyleRefuses()
    {
        var disc = SyntheticArcs.Disc();

        AssertRefused(disc with { RadialDimensions = [disc.RadialDimensions![0] with { StyleType = 5 }] },
            "unrecognized-reference", "25");
    }

    [Fact]
    public void ARadialDimensionOfAnUnknownArcRefuses()
    {
        var disc = SyntheticArcs.Disc();

        AssertRefused(disc with { RadialDimensions = [disc.RadialDimensions![0] with { Arc = new(999, 0, -1) }] },
            "unrecognized-reference", "25");
    }

    [Fact]
    public void ALinearDimensionToAWholeArcIsUnsupported() =>
        AssertRefused(SyntheticArcs.Disc().Add(SyntheticFamily.Alignment(32, 0, (1, 0, -1), (41, 0, -1))),
            "unsupported-construct", "41");

    [Fact]
    public void ALinearDimensionToAnArcEndIsRead()
    {
        var withEnd = SyntheticArcs.Disc().Add(SyntheticFamily.Alignment(32, 1, (4, 0, -1), (41, 0, 0)));

        Assert.Null(FamilyModelBuilder.Build(withEnd).Refusal);
    }

    [Fact]
    public void ADimensionToTheCentreAlongTheExtrusionIsUnsupported() =>
        AssertRefused(SyntheticArcs.Disc().Add(SyntheticFamily.Alignment(32, 2, (7, 0, -1), (41, 1, -1))),
            "unsupported-construct", "centre of arc 41");

    // An arc of a sketch that makes no form of the shown extrusions: a dimension to its centre or its ends is one more relation
    // about a place of its own, which leaves the other forms where they are.
    private static FamilyRecords WithHiddenArc(params FamilyDimensionRecord[] dimensions)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Lines = [.. leaf.Lines, SyntheticArcs.Arc(60, 90, [0.3, 0.2, 0], 0.1, 0, Math.PI / 2)],
            Dimensions = [.. leaf.Dimensions, .. dimensions],
            Referrers = [.. leaf.Referrers, .. dimensions.Select(d =>
                new FamilyReferrer(d.Id, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 60))],
        };
    }

    [Theory]
    [InlineData(1, -1)]
    [InlineData(0, 1)]
    public void ADimensionToTheCentreOrAnEndOfAnArcOutsideTheProfileIsRead(int tag, int sub)
    {
        var records = WithHiddenArc(SyntheticFamily.Linear(36, 0, 12, [(2, 0, -1), (60, tag, sub)], [0], [-1], [1.8]));

        var (model, positions) = Solve(records, (Width, 4));

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)],
            Enumerable.Range(0, 4).Select(i => Corner(model, positions, 0, i)));
    }

    [Fact]
    public void ADimensionToAWholeArcOutsideTheProfileIsUnsupported() =>
        AssertRefused(WithHiddenArc(SyntheticFamily.Linear(36, 0, 12, [(2, 0, -1), (60, 0, -1)], [0], [-1], [1.8])),
            "unsupported-construct", "60");

    // A straight line of such a sketch that runs along no axis is a place of its own at each end likewise.
    private static FamilyRecords WithHiddenSlant(FamilyDimensionRecord dimension)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Lines = [.. leaf.Lines, new FamilySketchLine(61, 90, true, [0.3, 0.2, 0], [0.9, 0.7, 0])],
            Dimensions = [.. leaf.Dimensions, dimension],
            Referrers = [.. leaf.Referrers,
                new FamilyReferrer(dimension.Id, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 61)],
        };
    }

    [Theory]
    [InlineData(0, 1.8)]
    [InlineData(1, 2.4)]
    public void ADimensionToAnEndOfASlantedLineOutsideTheProfileIsRead(int end, double distance)
    {
        var records = WithHiddenSlant(SyntheticFamily.Linear(36, 0, 12, [(2, 0, -1), (61, 0, end)], [0], [-1], [distance]));

        var (model, positions) = Solve(records, (Width, 4));

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)],
            Enumerable.Range(0, 4).Select(i => Corner(model, positions, 0, i)));
    }

    [Fact]
    public void ADimensionToAWholeSlantedLineIsUnsupported() =>
        AssertRefused(WithHiddenSlant(SyntheticFamily.Linear(36, 0, 12, [(2, 0, -1), (61, 0, -1)], [0], [-1], [1.8])),
            "unsupported-construct", "61");

    // A control icon is the arrow that flips an element: it has no place the family keeps. A dimension to it that holds nothing
    // changes nothing; one that holds something is a relation to a place this does not know.
    private static FamilyRecords WithIconDimension(long segmentFlags, long parameter, bool listed)
    {
        var leaf = SyntheticFamily.Leaf();
        var dimension = SyntheticFamily.Linear(36, 0, 12, [(2, 0, -1), (99, 0, -1)], [segmentFlags], [parameter], [0.5]);
        return leaf with
        {
            Dimensions = [.. leaf.Dimensions, dimension],
            ControlIconIds = listed ? new HashSet<int> { 99 } : null,
        };
    }

    [Fact]
    public void AnUnlabelledUnlockedDimensionToAControlIconChangesNothing()
    {
        var (model, positions) = Solve(WithIconDimension(0, -1, listed: true), (Width, 4));

        Assert.Equal([(-2, -0.5), (2, -0.5), (2, 0.5), (-2, 0.5)],
            Enumerable.Range(0, 4).Select(i => Corner(model, positions, 0, i)));
    }

    [Theory]
    [InlineData(1, -1, true)]
    [InlineData(0, 100, true)]
    [InlineData(0, -1, false)]
    public void AnyOtherDimensionToAControlIconIsARelationToAnUnknownPlace(long segmentFlags, long parameter, bool listed) =>
        AssertRefused(WithIconDimension(segmentFlags, parameter, listed), "unrecognized-reference", "99");

    [Fact]
    public void AFormulaOnTheParameterOfARadialDimensionTakesTheValueTheTypeStores()
    {
        var (_, positions) = Solve(SyntheticArcs.Disc(), (Diameter, 3));

        var (_, formulaPositions) = Solve(
            SyntheticArcs.Disc() with { FormulaParameterIds = new HashSet<long> { Diameter } }, (Diameter, 3));

        Assert.Equal(positions, formulaPositions);
    }

    // The circle faces: two ends of the outline made of the facets, and a row of flat sides for each half.
    [Fact]
    public void ACircleExtrudesToAFacetedCylinder()
    {
        var (model, positions) = Solve(SyntheticArcs.Disc());
        var keys = new List<FamilyFaceKey>();

        var faces = FamilyExtrusionBuilder.Faces(model.Extrusions[0], positions, key =>
        {
            keys.Add(key);
            return 0;
        });

        Assert.Equal(2 + 12, faces.Count);
        Assert.Equal(6, keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.Side, 0, 0)));
        Assert.Equal(6, keys.Count(key => key == new FamilyFaceKey(FamilyFaceKind.Side, 0, 1)));
        var caps = faces.Where(face => face.OuterVertices!.Count == 12).ToList();
        Assert.Equal(2, caps.Count);
        Assert.All(faces.SelectMany(face => face.OuterVertices!),
            point => Assert.Equal(1, Math.Sqrt(point[0] * point[0] + point[1] * point[1]), 1e-9));
        // Every face looks out of the solid, the caps as the sides, and the corners of each face wind round its normal.
        foreach (var face in faces)
        {
            double outward = Enumerable.Range(0, 3).Sum(i => face.Normal[i] * (face.OuterVertices![0][i] - (i == 2 ? 1 : 0)));
            Assert.True(outward > 0);
            var corners = face.OuterVertices!;
            var wound = new double[3];
            for (int i = 0; i < corners.Count; i++)
            {
                var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
                wound[0] += a[1] * b[2] - a[2] * b[1];
                wound[1] += a[2] * b[0] - a[0] * b[2];
                wound[2] += a[0] * b[1] - a[1] * b[0];
            }
            Assert.True(Enumerable.Range(0, 3).Sum(i => face.Normal[i] * wound[i]) > 0);
        }
        // What is drawn is closed, and its volume is that of the prism the facets cut the cylinder into.
        double height = Math.Abs(caps[1].OuterVertices![0][2] - caps[0].OuterVertices![0][2]);
        Assert.Equal(XyArea(caps[0].OuterVertices!) * height, ClosedSolid.Volume(faces), 9);
    }

    // The area a ring encloses seen along z.
    private static double XyArea(List<double[]> ring) => Math.Abs(Enumerable.Range(0, ring.Count)
        .Sum(i => ring[i][0] * ring[(i + 1) % ring.Count][1] - ring[(i + 1) % ring.Count][0] * ring[i][1])) / 2;

    // A ring of two circles, the hole drawn the other way round (the extrusion of the flange ring of the sample valve): the
    // caps of the outer circle face out of the solid, as those of any loop, and carry the hole.
    [Fact]
    public void ARingOfTwoCirclesHasItsCapsFacingOutward()
    {
        // 0, 1 centre; 2, 3 outer and inner radius; 4, 5 ends of the extrusion; 6..9 the corners at +-2 and +-1 on the axis of U.
        double[] positions = [0, 0, 2, 1, 0, 1, 2, -2, 1, -1];
        FamilyVertex Corner(int u) => new(u, 1, 1);
        FamilyArcSegment Half(int radius, int way, int quarter) => new(0, 1, radius, way, quarter, 2, 6);
        var ring = new FamilyExtrusion(50, [[Corner(6), Corner(7)], [Corner(8), Corner(9)]], 2, 4, 5,
            new Dictionary<FamilyFaceKey, int>(), null, null,
            [[Half(2, 1, 0), Half(2, 1, 2)], [Half(3, -1, 0), Half(3, -1, 2)]]);

        var faces = FamilyExtrusionBuilder.Faces(ring, positions, _ => 0);

        var caps = faces.Where(face => face.InnerVertices != null).ToList();
        Assert.Equal(2, caps.Count);
        Assert.Equal([-1.0, 1.0], caps.Select(cap => cap.Normal[2]));
        Assert.All(caps, cap => Assert.Single(cap.InnerVertices!));
        // Each corner of a face winds round its normal, the hole against the outline.
        foreach (var cap in caps)
        {
            double Wound(List<double[]> loop) => Enumerable.Range(0, loop.Count)
                .Sum(i => loop[i][0] * loop[(i + 1) % loop.Count][1] - loop[(i + 1) % loop.Count][0] * loop[i][1]);
            Assert.True(cap.Normal[2] * Wound(cap.OuterVertices!) > 0);
            Assert.True(cap.Normal[2] * Wound(cap.InnerVertices![0]) < 0);
        }
        // What is drawn is closed, and its volume is the area between the two circles times the length 1.
        Assert.Equal(XyArea(caps[0].OuterVertices!) - XyArea(caps[0].InnerVertices![0]), ClosedSolid.Volume(faces), 9);
    }

    [Fact]
    public void ASideFacetOfAnArcFacesOutwardAtTheMiddleOfItsTurn()
    {
        var (model, positions) = Solve(SyntheticArcs.RoundedLeaf());

        var faces = FamilyExtrusionBuilder.Faces(model.Extrusions[0], positions, _ => 0);

        // The first facet of the corner at the front right turns from -90° to -60°: its normal is at -75°.
        var facet = faces.First(face => face.OuterVertices!.Count == 4 && Math.Abs(face.Normal[0] - Math.Cos(-Math.PI * 5 / 12)) < 1e-9);
        Assert.Equal(Math.Sin(-Math.PI * 5 / 12), facet.Normal[1], 1e-9);
    }

    // An arc that turns no whole quarters from an axis through its centre runs from the corner it starts at to the one it ends
    // at, the way it turns, and is cut into equal facets of that turn: here one of the radius 2 about (1, -1), of 3 facets.
    [Theory]
    [InlineData(10, 70, 1, new double[] { 30, 50 })]
    [InlineData(70, 10, -1, new double[] { 50, 30 })]
    [InlineData(10, 70, -1, new double[] { -90, -190 })] // the long way round
    [InlineData(170, -170, 1, new double[] { 176.66666666666666, 183.33333333333334 })] // across the half turn
    public void AnArcOfAnyTurnIsCutBetweenItsCorners(double start, double end, int way, double[] between)
    {
        double[] positions = [1, -1, 2];
        (double U, double V) At(double degrees) =>
            (1 + 2 * Math.Cos(degrees * Math.PI / 180), -1 + 2 * Math.Sin(degrees * Math.PI / 180));

        var points = FamilyContourChecks.Between(new FamilyArcSegment(0, 1, 2, way, 0, 0, 3), positions, 0, At(start), At(end)).ToList();

        Assert.Equal(between.Length, points.Count);
        foreach (var (point, expected) in points.Zip(between.Select(At)))
        {
            Assert.Equal(expected.U, point.U, 1e-12);
            Assert.Equal(expected.V, point.V, 1e-12);
        }
    }

    [Fact]
    public void ASegmentOfACircleFollowsTheRadiusBetweenTheLinesThatCutIt()
    {
        var model = SyntheticArcs.Segment();
        var values = new Dictionary<long, double> { [Radius] = 1.3, [Height] = 0.6 };
        var positions = FamilySolver.Solve(model, values).Positions!;

        var (points, segments) = FamilyContourChecks.Outlines(model.Extrusions[0], positions)[0];

        Assert.Null(FamilyContourChecks.Check(model, positions, values));
        double half = Math.Asin(0.6 / 1.3);
        // Its start and the three points between its facets.
        var arc = points.Where((_, p) => segments[p] == 0).ToList();
        Assert.Equal(4, arc.Count);
        for (int p = 0; p < arc.Count; p++)
        {
            Assert.Equal(1.3 * Math.Cos(-half + half / 2 * p), arc[p].U, 1e-12);
            Assert.Equal(1.3 * Math.Sin(-half + half / 2 * p), arc[p].V, 1e-12);
        }
    }

    // The file stores the caps of a circle looking out of the solid, as those of any loop, and every type is computed that way.
    [Fact]
    public void ACircleStoredWithItsCapsLookingOutIsComputedSo()
    {
        var (model, positions) = Solve(SyntheticArcs.Disc(), (Diameter, 3));
        var values = new Dictionary<long, double> { [Height] = 2, [Diameter] = 2 };
        var stored = new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [50] = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 0),
        };

        var (read, _, refusal) = FamilySavedState.Reproduce(model, values, (_, _) => 0, stored);

        Assert.Null(refusal);
        var computed = FamilyExtrusionBuilder.Faces(read!.Extrusions[0], positions, _ => 0);
        var caps = computed.Where(face => face.OuterVertices!.Count == 12).ToList();
        Assert.Equal(2, caps.Count);
        var middle = computed.SelectMany(face => face.OuterVertices!).Aggregate(new double[3],
            (sum, point) => [sum[0] + point[0], sum[1] + point[1], sum[2] + point[2]]);
        int count = computed.Sum(face => face.OuterVertices!.Count);
        Assert.All(caps, cap => Assert.True(Enumerable.Range(0, 3)
            .Sum(i => cap.Normal[i] * (cap.OuterVertices![0][i] - middle[i] / count)) > 0));
        Assert.True(ClosedSolid.Volume(computed) > 0);
    }

    // A circle whose two end faces the file stores looking into the solid is not the solid the model builds: the family is refused.
    [Fact]
    public void ACircleWhoseEndsLookIntoTheSolidIsRefused()
    {
        var model = Model(SyntheticArcs.Disc());
        var faces = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 0);
        foreach (var cap in faces.Where(face => face.OuterVertices!.Count == 12)) FamilySavedState.TurnedOver(cap);

        var refusal = FamilySavedState.Check(model, new Dictionary<long, double> { [Height] = 2, [Diameter] = 2 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = faces });

        Assert.Equal("element 50", refusal?.Detail);
    }

    // A circle whose two end faces the file stores looking different ways is of neither way: the family is refused.
    [Fact]
    public void ACircleWhoseEndsLookDifferentWaysIsRefused()
    {
        var model = Model(SyntheticArcs.Disc());
        var faces = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 0);
        FamilySavedState.TurnedOver(faces[0]);

        var refusal = FamilySavedState.Check(model, new Dictionary<long, double> { [Height] = 2, [Diameter] = 2 }, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = faces });

        Assert.Equal("element 50", refusal?.Detail);
    }

    // A loaded family whose saved type stores the caps of its circles looking out is prepared. A text that a formula of it reads
    // and its types give differently is then asked of each instance.
    [Theory]
    [InlineData(7L)]
    [InlineData(8589934592L)]
    public void ALoadedFamilyWhoseCirclesLookOutIsPrepared(long sourceCaption)
    {
        const long Caption = 7;
        var records = SyntheticArcs.Disc();
        var model = Model(records);
        var geometry = new GeometryData();
        geometry.Faces.AddRange(FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 0));
        Assert.True(ClosedSolid.Volume(geometry.Faces) > 0);
        var info = new RevitFileInfo { IsStandaloneFamily = true };
        info.Elements.Add(new Element { Id = 50, UniqueId = "x50", Geometry = geometry });
        info.Family = new FamilyData
        {
            Elements = [new(50, "ExtrusionElem", true, true, false, true, false)],
            Types = new(0, [Type("saved", "a"), Type("other", "b")])
            {
                SourceParameterIds = new Dictionary<long, long> { [Caption] = sourceCaption },
            },
            Records = records,
        };
        var walker = new WideBlockWalker(new SchemaDocument
        {
            Classes = [new(1, "FunctionExpression", 0, 0, [], []), new(2, "StringConstantExpression", 0, 0, [], []),
                new(3, "NumberConstantExpression", 0, 0, [], []), new(4, "ParameterExpression", 0, 0, [], [])],
        }, (_, _) => null, []);
        var walk = new WideBlockWalker.Walk();
        walk.Queue.AddRange([1, 2, 2, 3, 4]);
        string arguments = WideBlockWalker.AllItemsKeyPrefix + "FunctionExpression.m_subexpressions";
        walk.Captures.Add(new("FunctionExpression.m_function", default, 21, 0, null, true, 0, "FunctionExpression", "m_function"));
        walk.Captures.Add(new(arguments + "#", default, 4, 0, null, true, 0, "FunctionExpression", "m_subexpressions"));
        for (int i = 1; i <= 4; i++)
            walk.Captures.Add(new(arguments + "@" + (i - 1), WideBlockWalker.CaptureKind.PointerClass, walk.Queue[i], 0,
                null, true, 0, "FunctionExpression", "m_subexpressions", QueuePosition: i));
        walk.Captures.Add(new("StringConstantExpression.m_value", default, 0, 0, "sizes", false, 1, "StringConstantExpression", "m_value"));
        walk.Captures.Add(new("StringConstantExpression.m_value", default, 0, 0, "diameter", false, 2, "StringConstantExpression", "m_value"));
        walk.Captures.Add(new("NumberConstantExpression.m_value", default, 0, 1, null, false, 3, "NumberConstantExpression", "m_value"));
        walk.Captures.Add(new("formula-reference", default, sourceCaption, 0, null, false, 4, "ParameterExpression", "formula-reference"));
        var nested = new NestedFamilyData(new LoadedFamily(999, 1, 5, new Dictionary<long, long> { [Caption] = sourceCaption }), info.Family,
            new FamilyFormulas(walker, walk, new Dictionary<long, FamilyFormulas.Row>
            {
                [sourceCaption] = new(sourceCaption, StorageType.String, null, false, new(Text: "a")),
                [Diameter] = new(Diameter, StorageType.Double, 0, false, new(2)),
            }, [new("sizes", ["", "caption", "diameter"], [["first", "a", 2d], ["second", "b", 4d]])]));

        var (shape, refusal) = FamilyNested.Prepare(nested, info);

        Assert.True(refusal == null, refusal?.Detail);
        Assert.NotNull(shape);
        var placement = new FamilyPlacement(60, 61, 61, [0, 1, 2], [[1, 0, 0], [0, 1, 0], [0, 0, 1]], null);
        var symbol = new FamilySymbolRecord(61, 999, [], new Dictionary<int, FamilyLocalPlane>()) { Name = "other" };
        var host = SyntheticFamily.Leaf() with { Symbols = [symbol] };
        var input = new Dictionary<long, double>();
        Assert.Contains("differs between the types", FamilyNested.Values(shape, placement, host, input).Refusal?.Detail);
        host = host with { Symbols = [symbol with { Texts = new Dictionary<long, string> { [Caption] = "b" } }] };
        var (values, failure) = FamilyNested.Values(shape, placement, host, input);
        Assert.Null(failure);
        Assert.Equal(4d, values![Diameter]);

        static RvtFamilyType Type(string name, string caption) => new(name,
        [
            new Parameter { Id = (int)Height, StorageType = StorageType.Double, Value = 2.0 },
            new Parameter { Id = (int)Diameter, StorageType = StorageType.Double, Value = 2.0 },
            new Parameter { Id = (int)Caption, StorageType = StorageType.String, Value = caption },
        ]);
    }

    // The right side of the leaf bulges out as an arc about the origin of no whole quarters, whose ends the sketch holds at no
    // angle: they are where the front and the back meet its circle, and its side keeps the facets the file stores for it.
    [Fact]
    public void AnArcOfAnyTurnEndsWhereTheLinesThatMeetItCutItsCircle()
    {
        var (model, positions) = Solve(SyntheticArcs.BulgedLeaf(), (Radius, 2));

        Assert.Equal((0, 4), (model.Extrusions[0].Arcs![0][1]!.Value.Quarters, model.Extrusions[0].Arcs![0][1]!.Value.Facets));
        Assert.Equal((Math.Round(Math.Sqrt(3.75), 9), -0.5), Corner(model, positions, 0, 1));
        Assert.Equal((Math.Round(Math.Sqrt(3.75), 9), 0.5), Corner(model, positions, 0, 2));
        Assert.Null(FamilySavedState.Check(model, BulgedValues(1.6), (_, _) => 40, new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [50] = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 40),
        }));
    }

    // A loop drawn clockwise runs the arc from its end: it turns the other way, between the same corners, so the outline is
    // the one drawn counter-clockwise, gone round the other way, and not the rest of the circle.
    [Fact]
    public void AnArcOfAnyTurnRunFromItsEndTurnsBackBetweenTheSameCorners()
    {
        var backward = SyntheticArcs.BulgedLeaf().WithExtrusion(e => e with
        {
            ProfileCurves = new Dictionary<int, FamilyProfileCurve>
                { [0] = new(44, true), [1] = new(43, true), [2] = new(42, true), [3] = new(41, true) },
            FaceFacets = new Dictionary<int, int> { [4] = 4 },
        });
        var (model, positions) = Solve(SyntheticArcs.BulgedLeaf(), (Radius, 2));
        var (reversed, reversedPositions) = Solve(backward, (Radius, 2));
        static List<(double U, double V)> Points(FamilyModel model, double[] positions) =>
            [.. FamilyContourChecks.Outlines(model.Extrusions[0], positions)[0].Points
                .Select(point => (Math.Round(point.U, 9), Math.Round(point.V, 9))).Order()];

        Assert.Equal(7, Points(reversed, reversedPositions).Count);
        Assert.Equal(Points(model, positions), Points(reversed, reversedPositions));
        var (forwardArc, backwardArc) = (model.Extrusions[0].Arcs![0][1]!.Value, reversed.Extrusions[0].Arcs![0][2]!.Value);
        Assert.Equal((0, 4, -forwardArc.Way), (backwardArc.Quarters, backwardArc.Facets, backwardArc.Way));
    }

    // A circle that does not reach the lines cannot end on them; one that only reaches them at the centre plane ends there.
    [Theory]
    [InlineData(1.6, null)]
    [InlineData(0.5, null)]
    [InlineData(0.4, "inconsistent")]
    public void AnArcOfAnyTurnRefusesALineItsCircleDoesNotReach(double radius, string? code)
    {
        var model = Model(SyntheticArcs.BulgedLeaf());
        var values = BulgedValues(radius);
        var solution = FamilySolver.Solve(model, values);

        Assert.Equal(code, solution.Refusal?.Code ?? FamilyContourChecks.Check(model, solution.Positions!, values)?.Code);
    }

    private static Dictionary<long, double> BulgedValues(double radius) => new() { [Width] = 3, [Height] = 2, [Radius] = radius };

    private const long Span = 106;

    // An angle between the ends of an arc, mirrored about the plane its centre is on, puts them at half of it either side of
    // the way the arc is drawn, whatever each type gives it short of half a turn: a quarter turn puts them on the diagonals.
    [Theory]
    [InlineData(Math.PI / 2, 1.6, false)]
    [InlineData(0.8, 2.0, false)]
    [InlineData(Math.PI / 2, 1.6, true)]
    [InlineData(0.8, 2.0, true)]
    public void TheEndsOfAnArcMeasuredByItsAngleAreHalfOfItEitherSideOfTheWayItIsDrawn(double angle, double radius, bool flipped)
    {
        var (model, positions) = Solve(SyntheticArcs.SpanLeaf(flipped), (Radius, radius), (Span, angle));

        Assert.Equal((Math.Round(radius * Math.Cos(angle / 2), 9), Math.Round(-radius * Math.Sin(angle / 2), 9)),
            Corner(model, positions, 0, 1));
        Assert.Equal((Math.Round(radius * Math.Cos(angle / 2), 9), Math.Round(radius * Math.Sin(angle / 2), 9)),
            Corner(model, positions, 0, 2));
    }

    // An arc saved past half a turn keeps its ends on the side they are drawn on for any angle past half a turn: the ends are half
    // of it either side of the way the arc is drawn, on the far side of the centre.
    [Theory]
    [InlineData(4.0)]
    [InlineData(5.0)]
    [InlineData(6.0)]
    public void TheEndsOfAnArcSavedPastHalfATurnStayOnTheSideItIsDrawnOn(double angle)
    {
        var (model, positions) = Solve(SyntheticArcs.SpanLeaf(major: true), (Radius, 1.6), (Span, angle));

        Assert.Equal((Math.Round(1.6 * Math.Cos(angle / 2), 9), Math.Round(-1.6 * Math.Sin(angle / 2), 9)), Corner(model, positions, 0, 1));
        Assert.Equal((Math.Round(1.6 * Math.Cos(angle / 2), 9), Math.Round(1.6 * Math.Sin(angle / 2), 9)), Corner(model, positions, 0, 2));
    }

    // The side is only known where the angle is on the saved side of half a turn: at it, short of it and past a whole turn
    // nothing says where the ends go.
    [Theory]
    [InlineData(0.0)]
    [InlineData(3.0)]
    [InlineData(Math.PI)]
    [InlineData(2 * Math.PI)]
    [InlineData(7.0)]
    public void AnArcSavedPastHalfATurnRefusesAnAngleThatIsNotPastHalfAndShortOfAWholeTurn(double angle)
    {
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 1.6, [Span] = angle };

        Assert.Equal("inconsistent", FamilySolver.Solve(Model(SyntheticArcs.SpanLeaf(major: true)), values).Refusal?.Code);
    }

    // The sketch counts the ends of an arc in its own turning sense, so an arc written against the normal of the sketch plane has its
    // end 0 where the file's curve ends: the end held is the same place either way round.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    // The extrusion goes against the normal of its sketch: it is the sketch that counts the ends.
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheEndOfAnArcAnAngleHoldsIsTheSameEndWhicheverWayTheArcIsWritten(bool flipped, bool opposite)
    {
        const double front = -0.5;
        var held = SyntheticArcs.HeldBulgedLeaf();
        var one = (flipped ? SyntheticArcs.Flipped(held) : held) with { ArcEndAngles = [new(40, 42, 0)] };
        if (opposite)
            one = one.WithExtrusion(e => e with
                { PlaneNormal = [.. e.PlaneNormal.Select(value => -value)], SketchNormal = e.PlaneNormal, Start = -e.End, End = -e.Start });

        var model = Model(one);

        var ends = model.ArcEnds.Where(end => end.Angle != null).ToList();
        Assert.Equal(front, model.Variables[Assert.Single(ends).V].Stored, 9);
    }

    // A whole turn or none has no ends to put. Half a turn or more is refused as well where the saved angle is short of it:
    // nothing shows the side Revit keeps the arc on there.
    [Theory]
    [InlineData(0.0)]
    [InlineData(Math.PI)]
    [InlineData(4.0)]
    [InlineData(2 * Math.PI)]
    [InlineData(7.0)]
    public void AnAngleOfAnArcThatIsNoTurnShortOfHalfOfOneIsInconsistent(double angle)
    {
        var model = Model(SyntheticArcs.SpanLeaf());
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 1.6, [Span] = angle };

        Assert.Equal("inconsistent", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // The equality is only a mirror image where the centre is on the plane: without the alignment of the centre to the plane 4
    // the ends are not where the angle puts them, and nothing says where else.
    [Fact]
    public void AnAngleOfAnArcWhoseCentreIsNotOnThePlaneOfItsEqualityIsRefused()
    {
        var span = SyntheticArcs.SpanLeaf();
        var off = span with { Dimensions = [.. span.Dimensions.Where(dimension => dimension.Id != 36)] };

        var (model, refusal) = FamilyModelBuilder.Build(off);

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
        Assert.Contains("AngularDim 62", refusal.Detail);
    }

    // A length with no lock and no label only shows a distance. Between the centre and a plane that stays where it is, at zero as
    // saved, it is read as a hold of the centre on that plane; a plane a type may move would carry the centre along as a lock does,
    // where an unlocked length leaves the centre where it is, so no angle is read there.
    [Theory]
    [InlineData(4, true)]
    [InlineData(12, false)]
    public void AnUnlockedLengthFromTheCentreToAPlaneHoldsItOnlyWhereThePlaneStays(long referenceName, bool read)
    {
        var span = SyntheticArcs.SpanLeaf();
        var shown = span with
        {
            Dimensions = [.. span.Dimensions.Where(dimension => dimension.Id != 36),
                SyntheticFamily.Linear(36, 1, 12, [(42, 1, -1), (4, 0, -1)], [FamilyRules.UnlockedSegmentFlag], [-1], [0])],
            Planes = [.. span.Planes.Select(plane => plane.ElementId == 4 ? plane with { ReferenceName = referenceName } : plane)],
        };

        var (model, refusal) = FamilyModelBuilder.Build(shown);

        if (read)
        {
            Assert.NotNull(model);
            Assert.Contains(model.Equations, equation => equation.SourceElementId == 36 && !equation.IsWeak);
        }
        else
        {
            Assert.Null(model);
            Assert.Contains("AngularDim 62", refusal!.Detail);
        }
    }

    // Without the equality nothing puts the ends in step with the angle, so it is no mirror image of one angle.
    [Fact]
    public void AnAngleOfAnArcWithNoEqualityOfItsEndsIsRefused()
    {
        var span = SyntheticArcs.SpanLeaf();
        var without = span with { Dimensions = [.. span.Dimensions.Where(dimension => dimension.Id != 63)] };

        var (model, refusal) = FamilyModelBuilder.Build(without);

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
        Assert.Contains("AngularDim 62", refusal.Detail);
    }

    private static FamilyRecords WithEquality(FamilyRecords records, Func<FamilyDimensionRecord, FamilyDimensionRecord> change) =>
        records with { Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 63 ? change(dimension) : dimension)] };

    // What makes the angle of an arc a turn about its centre is each of these, and without one the file keeps the shape it has
    // for every type (the angle is then an angle that nothing here follows).
    private static void AssertNotAnAngleOfTheArc(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
        Assert.Contains("AngularDim 62", refusal.Detail);
    }

    // The plane of the equality across the axis the sketch is drawn along puts no end of the arc either side of it in the sketch.
    // The arc is refused whether or not its centre is locked to that plane: the lock along the axis of the sketch is itself
    // unsupported, so the check of the axis is not reached on its own.
    [Fact]
    public void AnEqualityAboutAPlaneAcrossTheAxisOfTheSketchIsNoMirrorOfTheEnds()
    {
        var span = SyntheticArcs.SpanLeaf();
        var level = WithEquality(span, dimension => dimension with
        {
            Axis = [0, 0, 1],
            References = [new(42, 0, 0), new(7, 0, -1), new(42, 0, 1)],
        });

        AssertNotAnAngleOfTheArc(level);
        AssertRefused(level.Add(SyntheticFamily.Alignment(70, 2, (7, 0, -1), (42, 1, -1))), "unsupported-construct", "42");
    }

    // An equality of the same end twice measures nothing between the two.
    [Fact]
    public void AnEqualityOfOneEndOfTheArcTwiceIsRefused() =>
        AssertNotAnAngleOfTheArc(WithEquality(SyntheticArcs.SpanLeaf(), dimension => dimension with
        {
            References = [new(42, 0, 1), new(4, 0, -1), new(42, 0, 1)],
        }));

    // Which end the chain starts from makes no difference.
    [Fact]
    public void AnEqualityOfTheEndsInTheOtherOrderPutsTheEndsTheSame()
    {
        var reversed = WithEquality(SyntheticArcs.SpanLeaf(), dimension => dimension with
        {
            References = [new(42, 0, 1), new(4, 0, -1), new(42, 0, 0)],
        });

        var (model, positions) = Solve(reversed, (Radius, 1.6), (Span, 0.8));

        Assert.Equal((Math.Round(1.6 * Math.Cos(0.4), 9), Math.Round(-1.6 * Math.Sin(0.4), 9)), Corner(model, positions, 0, 1));
        Assert.Equal((Math.Round(1.6 * Math.Cos(0.4), 9), Math.Round(1.6 * Math.Sin(0.4), 9)), Corner(model, positions, 0, 2));
    }

    // A second angle on the arc would say more of it than the one between its ends.
    [Fact]
    public void AnArcWithTwoAnglesIsRefused()
    {
        var span = SyntheticArcs.SpanLeaf();
        var second = span.AngularDimensions![0] with { Id = 64, ParameterId = 107 };

        AssertNotAnAngleOfTheArc(span with
        {
            AngularDimensions = [.. span.AngularDimensions, second],
            Referrers = [.. span.Referrers, new(64, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42)],
        });
    }

    // An equality all of whose segments are locked at one length is held as a length, and puts no mirror image.
    [Fact]
    public void ALockedEqualityOfTheEndsIsNoMirrorImage() =>
        AssertNotAnAngleOfTheArc(WithEquality(SyntheticArcs.SpanLeaf(), dimension => dimension with
        {
            SegmentFlags = [FamilyRules.EqualLockedSegmentFlag, FamilyRules.EqualLockedSegmentFlag],
        }));

    // An arc drawn with its ends at one distance from the plane has its middle along the plane or square to it. One whose
    // middle points elsewhere (here at 0.15 of a radian) is not what the equality holds: its distances are not those the saved
    // state keeps, and no way of the arc to keep is a quarter turn.
    [Fact]
    public void AnArcWhoseMiddleIsNoQuarterTurnIsRefused()
    {
        var span = SyntheticArcs.SpanLeaf();
        const double start = -0.2, end = 0.5;
        var arc = SyntheticArcs.Arc(42, 40, [0, 0, 0], 1.6, start, end);
        var skewed = span.WithLine(42, _ => arc)
            .WithLine(41, line => line with { Start = [-1.5, arc.Start[1], 0], End = arc.Start })
            .WithLine(43, line => line with { Start = arc.End, End = [-1.5, arc.End[1], 0] })
            .WithLine(44, line => line with { Start = [-1.5, arc.End[1], 0], End = [-1.5, arc.Start[1], 0] }) with
        {
            AngularDimensions = [span.AngularDimensions![0] with { Value = end - start }],
        };

        AssertNotAnAngleOfTheArc(skewed);
    }

    // A half turn or none or a whole turn leaves the angle no mirror image of the ends to turn: at none or all of a turn they are
    // one point, and at half of one the arc may be on either side of the circle.
    [Theory]
    [InlineData(Math.PI)]
    [InlineData(Math.PI + 1e-10)]
    public void AnAngleOfAnArcThatIsHalfATurnIsInconsistent(double angle)
    {
        var model = Model(SyntheticArcs.SpanLeaf());
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 1.6, [Span] = angle };

        Assert.Equal("inconsistent", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // The sketch holds both ends of the arc at their angles, and the front and the back put them 1 apart across the centre plane:
    // that fixes the radius, and the distance of the back end from the centre plane then fixes the centre, though nothing labels
    // the radius or places the centre. A circle the ends hold is a circle, whatever relations the arc is given besides.
    [Fact]
    public void AnArcOfAnyTurnWhoseEndsAreHeldAtTheirAnglesTakesItsCentreAndRadiusFromThem()
    {
        double saved = Math.Sqrt(1.6 * 1.6 - 0.25), half = Math.Asin(0.5 / 1.6);
        foreach (double reach in new[] { saved, 2 })
        {
            var (model, positions) = Solve(SyntheticArcs.HeldBulgedLeaf(), (Reach, reach));

            var arc = model.Extrusions[0].Arcs![0][1]!.Value;
            Assert.Equal(1.6, positions[arc.Radius], 1e-8);
            Assert.Equal(reach - 1.6 * Math.Cos(half), positions[arc.CenterU], 1e-8);
            Assert.Equal(0, positions[arc.CenterV], 1e-8);
            var (front, back) = (Corner(model, positions, 0, 1), Corner(model, positions, 0, 2));
            Assert.Equal(reach, front.U, 7);
            Assert.Equal(-0.5, front.V, 7);
            Assert.Equal(reach, back.U, 7);
            Assert.Equal(0.5, back.V, 7);
        }
    }

    [Fact]
    public void AnArcOfAnyTurnHeldAtItsAnglesHasTheShapeTheFileStores()
    {
        var model = Model(SyntheticArcs.HeldBulgedLeaf());
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Reach] = Math.Sqrt(1.6 * 1.6 - 0.25) };

        Assert.Null(FamilySavedState.Check(model, values, (_, _) => 40, new Dictionary<int, IReadOnlyList<GeoFace>>
        {
            [50] = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 40),
        }));
    }

    // The sketch holds only one end of the arc at its angle, and the relations place both ends: the circle is the one through them
    // whose radius at the held end points the held way, whatever distances the types give the ends.
    [Theory]
    [InlineData(1.5712, 1.4386)]
    [InlineData(2, 1.8)]
    [InlineData(0.4, 0.3)]
    public void AnArcOfAnyTurnWithOneEndHeldAtItsAngleIsTheCircleThroughItsEnds(double back, double front)
    {
        double saved = Math.Asin((0.5 - 0.2) / 1.6);
        var (model, positions) = Solve(SyntheticArcs.OneHeldBulgedLeaf(), (Reach, back), (Front, front));

        var arc = model.Extrusions[0].Arcs![0][1]!.Value;
        double radius = positions[arc.Radius], centreU = positions[arc.CenterU], centreV = positions[arc.CenterV];
        Assert.True(radius > 0);
        // The back end is the held one: its direction from the centre is the saved one, and the front end is on the circle.
        Assert.Equal(back - centreU, radius * Math.Cos(saved), 1e-8);
        Assert.Equal(0.5 - centreV, radius * Math.Sin(saved), 1e-8);
        Assert.Equal(radius, Math.Sqrt(Math.Pow(front - centreU, 2) + Math.Pow(-0.5 - centreV, 2)), 1e-8);
    }

    // A radius that an unlocked, unlabelled dimension holds is placed before the ends are looked at, as it was before the circle
    // through them was: the ends then have to lie on it, and a type that moves them off it is refused.
    [Fact]
    public void AnArcOfAnyTurnWithOneEndHeldAtItsAngleKeepsTheRadiusAnUnlockedDimensionHolds()
    {
        var model = Model(SyntheticArcs.OneHeldBulgedLeaf(unlockedRadius: true));
        Dictionary<long, double> Type(double back, double front) =>
            new() { [Width] = 3, [Height] = 2, [Reach] = back, [Front] = front };
        // The ends as saved, on the circle of the radius 1.6 about (0, 0.2), and ends that a type moves off it.
        double saved = Math.Asin((0.5 - 0.2) / 1.6), savedFront = Math.Asin((-0.5 - 0.2) / 1.6);

        Assert.Null(FamilySolver.Solve(model, Type(1.6 * Math.Cos(saved), 1.6 * Math.Cos(savedFront))).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(model, Type(2, 1.8)).Refusal?.Code);
    }

    // With both ends held and one of them placed by nothing, the circle has no radius to be found from the ends: no end of the arc is
    // left free for the circle to pass through, and none is invented.
    [Fact]
    public void AnArcOfAnyTurnWithBothEndsHeldAndOneEndPlacedByNothingStaysUndetermined()
    {
        var model = Model(SyntheticArcs.FreeBackEndLeaf());
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Reach] = Math.Sqrt(1.6 * 1.6 - 0.25) };

        Assert.Equal("underdetermined", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // The two angles of an arc symmetric about an axis are the same up to the last bit of their cosines, and the two relations
    // they make for ends on one vertical line are one: the ends and their angles still give the radius, not one of nothing.
    [Fact]
    public void AnArcOfAnyTurnWhoseEndAnglesDifferInTheLastBitStillHasTheCircleItsEndsMake()
    {
        var (model, positions) = Solve(SyntheticArcs.UnevenAnglesLeaf(), (Reach, 2));

        var arc = model.Extrusions[0].Arcs![0][1]!.Value;
        Assert.Equal(1.6, positions[arc.Radius], 8);
        Assert.Equal(2 - Math.Sqrt(1.6 * 1.6 - 0.25), positions[arc.CenterU], 8);
    }

    // An end held along an axis has no share of the radius across it, not the rounding of a cosine: the centre that another
    // relation places there leaves the radius to the circle through the ends, which the radius of 2 is when the front end is
    // 0.2679 from the left plane and the chord is as long as 1 / sin(30°) allows, and follows that distance (dx² + 1) / (2·dx).
    [Theory]
    [InlineData(0.2679491924311228, 2)]
    [InlineData(0.5, 1.25)]
    [InlineData(1, 1)]
    public void AnArcOfAnyTurnHeldAlongAnAxisTakesItsRadiusFromTheEndsAlone(double distance, double radius)
    {
        var (model, positions) = Solve(SyntheticArcs.LeftArcLeaf(), (Front, distance));

        var arc = model.Extrusions[0].Arcs![0][3]!.Value;
        Assert.Equal(radius, positions[arc.Radius], 8);
        Assert.Equal(-1.5 + radius, positions[arc.CenterU], 8);
        Assert.Equal(0.5, positions[arc.CenterV], 8);
    }

    // A chord square to the held direction lies along the tangent at the held end: no circle through both ends has that direction
    // there, and none is guessed.
    [Fact]
    public void AnArcOfAnyTurnWithOneEndHeldAtItsAngleHasNoCircleWhenTheChordIsSquareToIt()
    {
        var model = Model(SyntheticArcs.OneHeldBulgedLeaf());
        double angle = Math.Asin((0.5 - 0.2) / 1.6);
        // The ends are 1 apart along Y; the chord is square to the direction (cos, sin) where it is 1 / tan(angle) along X.
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Reach] = 1, [Front] = 1 + Math.Sin(angle) / Math.Cos(angle) };

        Assert.Equal("underdetermined", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // An arc turns the one way from its held end: the ends of a type that put the circle behind it have no circle.
    [Fact]
    public void AnArcOfAnyTurnWithOneEndHeldAtItsAngleRefusesEndsWhoseCircleLiesBehindIt()
    {
        var model = Model(SyntheticArcs.OneHeldBulgedLeaf());
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Reach] = 0.4, [Front] = 2.5 };

        Assert.Equal("inconsistent", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // A radius the ends do not hold is one the arc cannot have: the circle the held ends make is the only one.
    [Theory]
    [InlineData(1.6, null)]
    [InlineData(1.3, "inconsistent")]
    public void AnArcOfAnyTurnHeldAtItsAnglesRefusesARadiusItsEndsDoNotHold(double radius, string? code)
    {
        var records = SyntheticArcs.BulgedLeaf() with
        {
            Constraints = [.. SyntheticArcs.BulgedLeaf().Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            ArcEndAngles = [new(40, 42, 0), new(40, 42, 1)],
        };
        var model = Model(records);

        Assert.Equal(code, FamilySolver.Solve(model, BulgedValues(radius)).Refusal?.Code);
    }

    // Shown, it is cut as finely as a circle of so many facets would be, never more coarsely than the file cuts it.
    [Theory]
    [InlineData(36, 6)]
    [InlineData(12, 3)]
    public void AnArcOfAnyTurnIsCutAsFinelyAsACircleWhenShown(int facetsPerTurn, int facets)
    {
        double[] positions = [0, 0, 1];
        (double U, double V) At(double degrees) => (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));

        var points = FamilyContourChecks.Between(new FamilyArcSegment(0, 1, 2, 1, 0, 0, 3), positions, facetsPerTurn, At(10), At(70));

        Assert.Equal(facets - 1, points.Count());
    }

    // The area of the outline of the one loop of the extrusion, by the corners the page and the file cut it at.
    private static double Area(FamilyModel model, double[] positions)
    {
        var points = Assert.Single(FamilyContourChecks.Outlines(model.Extrusions[0], positions)).Points;
        return Math.Abs(Enumerable.Range(0, points.Length).Sum(i =>
            points[i].U * points[(i + 1) % points.Length].V - points[(i + 1) % points.Length].U * points[i].V)) / 2;
    }

    // The right side of the box is half of an ellipse: its semi-axis along X is the parameter that labels it, its ends are held
    // by the front and the back, and it is cut into equal steps of its angle.
    [Theory]
    [InlineData(0.6)]
    [InlineData(0.9)]
    public void AnExtrusionWithHalfAnEllipseInItsProfileFollowsItsSemiAxes(double across)
    {
        var (model, positions) = Solve(SyntheticArcs.EllipsedLeaf(), (Radius, across));

        var arc = model.Extrusions[0].Arcs![0][1]!.Value;
        Assert.Equal((2, 4), (arc.Quarters, arc.Facets));
        Assert.Equal(across, positions[arc.Radius], 1e-9);
        Assert.Equal(0.5, positions[arc.RadiusV!.Value], 1e-9);
        // The box from the left to the middle of the ellipse, and the half of it cut in four: 4 / 2 times sin 45° of a b.
        Assert.Equal(3 - across + across * Math.Sin(Math.PI / 4), Area(model, positions), 1e-9);
    }

    [Fact]
    public void TheStoredStateOfAnExtrusionWithHalfAnEllipseMatches()
    {
        var model = Model(SyntheticArcs.EllipsedLeaf());
        var stored = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 40);

        var refusal = FamilySavedState.Check(model, new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.6 },
            (_, _) => 40, new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = stored });

        Assert.Null(refusal);
    }

    // A file that stores no facets for the side leaves the ellipse the cut a circle has: three to the quarter.
    [Fact]
    public void AnEllipseOfAnExtrusionWhoseFacetsTheFileDoesNotStoreIsCutInThreeToTheQuarter()
    {
        var leaf = SyntheticArcs.EllipsedLeaf();
        var records = leaf with
        {
            Extrusions = [.. leaf.Extrusions.Select(extrusion => extrusion with { FaceFacets = new Dictionary<int, int>() })],
        };

        var (model, _) = Solve(records, (Radius, 0.6));

        var arc = model.Extrusions[0].Arcs![0].OfType<FamilyArcSegment>().Single(segment => segment.RadiusV != null);
        Assert.Equal((2, 6), (arc.Quarters, arc.Facets));
    }

    // A loop that runs the ellipse from its end cuts it from there, and so the same shape.
    [Fact]
    public void AnEllipseRunFromItsEndIsCutAsTheOneRunFromItsStart()
    {
        var (model, positions) = Solve(SyntheticArcs.ReversedEllipsedLeaf(), (Radius, 0.9));

        var arc = model.Extrusions[0].Arcs![0].OfType<FamilyArcSegment>().Single(segment => segment.RadiusV != null);
        Assert.Equal((-1, 1, 2, 4), (arc.Way, arc.StartQuarter, arc.Quarters, arc.Facets));
        Assert.Equal(3 - 0.9 + 0.9 * Math.Sin(Math.PI / 4), Area(model, positions), 1e-9);
        var stored = FamilyExtrusionBuilder.Faces(model.Extrusions[0], [.. model.Variables.Select(v => v.Stored)], _ => 40);
        Assert.Null(FamilySavedState.Check(model, new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.6 },
            (_, _) => 40, new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = stored }));
    }

    // Without the turn of an ellipse or the angle of an end the solver of Revit may turn it or slide an end along it once
    // something moves: it stays as the file draws it, and a type that would move it is refused.
    [Theory]
    [InlineData(new[] { 2, 5 })]
    [InlineData(new[] { 5, 6 })]
    public void AnEllipseOfAnExtrusionTheSketchDoesNotWhollyHoldRefusesATypeThatMovesIt(int[] held)
    {
        var model = Model(SyntheticArcs.EllipsedLeaf(held));

        var codes = new[] { 0.6, 0.9 }.Select(across => FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = across }).Refusal?.Code);

        Assert.Equal([null, "inconsistent"], codes);
    }

    // So does a semi-axis that ties an end only to the centre, which nothing else places: without the dimension of the semi-axis
    // along X, the end on the side and the centre may part.
    [Fact]
    public void AnEllipseOfAnExtrusionWhoseEndAndCentreNothingElseTiesRefusesATypeThatMovesIt()
    {
        var records = SyntheticArcs.EllipsedLeaf();
        var model = Model(records with { Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 36)] });

        var codes = new[] { 3.0, 4.0 }.Select(width => FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = width, [Height] = 2, [Radius] = 0.6 }).Refusal?.Code);

        Assert.Equal([null, "inconsistent"], codes);
    }

    // Where the dimensions give both semi-axes of a quarter of an ellipse, the labels size it though the sketch does not wholly
    // hold it: here the one along Y is locked and the one along X labelled, and nothing but the ellipse places its corners. Of more
    // than a quarter that was not measured.
    [Fact]
    public void AQuarterEllipseWhoseSemiAxesAreDimensionedFollowsItsLabelsWhereTheSketchDoesNotHoldIt()
    {
        static FamilyRecords Sized(FamilyRecords records, int plane, double along) => records with
        {
            Dimensions = [.. records.Dimensions, SyntheticFamily.Alignment(37, 1, (plane, 0, -1), (42, 1, -1)),
                SyntheticFamily.Linear(38, 1, 12, [(42, 7, -1), (42, 1, -1)], [1], [-1], [along])],
        };
        var half = SyntheticArcs.EllipsedLeaf([2, 5]);
        // The ellipse runs from the front corner of the right side to the back.
        var quarter = half with
        {
            Lines = [.. half.Lines.Select(line => line.Id switch
            {
                41 => line with { End = [1.5, -0.5, 0] },
                42 => line with
                {
                    Start = [1.5, -0.5, 0], End = [0.9, 0.5, 0],
                    Ellipse = line.Ellipse! with { Center = [0.9, -0.5, 0], YRadius = 1, StartAngle = 0 },
                },
                _ => line,
            })],
            EllipseAngles = [.. half.EllipseAngles.Select(angle => angle.Parameter == 5 ? angle with { Angle = 0 } : angle)],
        };

        var (model, positions) = Solve(Sized(quarter, 5, 1), (Radius, 0.9));

        var arc = model.Extrusions[0].Arcs![0][1]!.Value;
        Assert.Equal(0.9, positions[arc.Radius], 1e-9);
        Assert.Equal(1, positions[arc.RadiusV!.Value], 1e-9);
        Assert.Equal("inconsistent", FamilySolver.Solve(Model(Sized(half, 4, 0.5)),
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0.9 }).Refusal?.Code);
    }

    // What the sketch does not hold of an ellipse the other relations may place: its centre on the middle plane, its end on the
    // right plane, the lengths of its semi-axes and the corners where it ends. The ellipse then follows them.
    [Fact]
    public void AnEllipseOfAnExtrusionThatTheOtherRelationsPlaceFollowsThemWhereTheSketchDoesNotHoldIt()
    {
        var (model, positions) = Solve(SyntheticArcs.PlacedEllipse(), (Radius, 0.9));

        Assert.Equal(3 - 0.9 + 0.9 * Math.Sin(Math.PI / 4), Area(model, positions), 1e-9);
        var arc = model.Extrusions[0].Arcs![0][1]!.Value;
        Assert.Equal(0.9, positions[arc.Radius], 1e-9);
        Assert.Equal(0.5, positions[arc.RadiusV!.Value], 1e-9);
    }

    // A type whose semi-axis is no length has no ellipse: the contour checks refuse it as they refuse a circle of no radius.
    [Fact]
    public void AnEllipseOfAnExtrusionWithASemiAxisOfNoLengthIsRefused()
    {
        var model = Model(SyntheticArcs.EllipsedLeaf());
        var values = new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = 0 };

        var solution = FamilySolver.Solve(model, values);

        Assert.Equal("degenerate-geometry", solution.Refusal?.Code ?? FamilyContourChecks.Check(model, solution.Positions!, values)?.Code);
    }

    // A quarter of an ellipse whose semi-axis along V is no length is refused though its corners stay where they were and the
    // flat row of points it leaves still runs the way the saved ones do: only the check of the semi-axes says so.
    [Fact]
    public void AnEllipseOfAnExtrusionWhoseSecondSemiAxisIsNoLengthIsRefusedWhereItsCornersHold()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(0, true), new(2, true), new(1, true), new(0, true), new(1, true),
            new(2, true), new(0, true), new(0, true), new(1, true),
        ];
        // The arc from (2, 0) to (0, 1) about the origin, and the chord back; the semi-axes are the variables 2 and 3.
        var extrusion = new FamilyExtrusion(50, [[new(6, 7, -1), new(8, 9, -1)]], 2, 4, 5, new Dictionary<FamilyFaceKey, int>(),
            null, null, [[new FamilyArcSegment(0, 1, 2, 1, 0, 1, 4) { RadiusV = 3 }, null]]);
        var model = new FamilyModel(variables, [], [extrusion]);
        double[] positions = [.. variables.Select(variable => variable.Stored)];
        var values = new Dictionary<long, double>();

        Assert.Null(FamilyContourChecks.Check(model, positions, values));
        positions[3] = 0;
        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(model, positions, values)?.Code);
    }

    // What the model does not know of an ellipse is refused: ends off its axes, and an ellipse in a profile that a blend joins to
    // another.
    [Fact]
    public void AnEllipseOfAnExtrusionWithEndsOffItsAxesOrInABlendIsRefused()
    {
        var turned = SyntheticArcs.EllipsedLeaf();
        turned = turned with
        {
            Lines = [.. turned.Lines.Select(line => line.Ellipse is { } ellipse
                ? line with { Ellipse = ellipse with { EndAngle = Math.PI / 3 } } : line)],
        };

        AssertRefused(turned, "unsupported-construct", "curve 42");
        AssertRefused(SyntheticArcs.Ellipsed(SyntheticFamily.Blend()), "unsupported-construct", "curve 42");
    }

    // The file stores a whole ellipse as the closed curve of the sketch and two half curves in the profile: its semi-axes and
    // centre are those of the closed curve, and the extrusion is the ellipse at each size.
    [Fact]
    public void AWholeEllipseOfTwoHalvesFollowsItsSemiAxis()
    {
        var (model, small) = Solve(SyntheticArcs.ClosedEllipse(), (Radius, 1.5));
        var (_, large) = Solve(SyntheticArcs.ClosedEllipse(), (Radius, 3));

        // The area of the cut ellipse grows with the semi-axis along X alone: twice as long, twice the area.
        Assert.Equal(2, Area(model, large) / Area(model, small), 1e-9);
        var arcs = model.Extrusions[0].Arcs![0].OfType<FamilyArcSegment>().ToList();
        Assert.Equal(2, arcs.Count);
        Assert.All(arcs, arc => Assert.Equal(1, large[arc.RadiusV!.Value], 1e-9));
    }

    // Without the turn of the ellipse the solver of Revit may turn it once something moves: a type that moves it is refused.
    [Fact]
    public void AWholeEllipseTheSketchDoesNotHoldRefusesATypeThatMovesIt()
    {
        var model = Model(SyntheticArcs.ClosedEllipse(0));

        var codes = new[] { 1.5, 3 }.Select(across => FamilySolver.Solve(model,
            new Dictionary<long, double> { [Width] = 3, [Height] = 2, [Radius] = across }).Refusal?.Code);

        Assert.Equal([null, "inconsistent"], codes);
    }

    // What else the sketch holds of the closed curve is not known of its halves either.
    [Fact]
    public void AWholeEllipseThatTheSketchHoldsAtAnAngleItDoesNotStoreIsRefused() =>
        AssertRefused(SyntheticArcs.ClosedEllipse(2, 7), "unrecognized-reference", "angle 7");

    // An end of a curve that is read as its halves is tied to nothing of it: a label on a dimension to it would change nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADimensionToAnEndOfACurveReadAsItsHalvesIsRefused(bool ellipse)
    {
        var records = ellipse ? SyntheticArcs.ClosedEllipse() : SyntheticArcs.ClosedDisc();
        int whole = records.Lines.Select(line => line.CircleId).OfType<int>().First();
        var end = records.Lines.Single(line => line.Id == whole).Start;

        AssertRefused(records.Add(SyntheticFamily.Linear(98, 0, 12, [(1, 0, -1), (whole, 0, 0)], [1], [-1], [end[0]])),
            "unsupported-construct", $"curve {whole} measured by 98");
    }

    private static FamilyEllipse Whole(double start, double end, double across = 1.5, double along = 1, double[]? second = null) =>
        new([0, 0, 0], [1, 0, 0], second ?? [0, 1, 0], across, along, start, end);

    private static List<(int Tag, FamilySketchLine Half)>? Halves(FamilyEllipse first, FamilyEllipse second, bool closed = true,
        bool twoLines = false)
    {
        var line = new FamilySketchLine(41, 40, false, [1.5, 0, 0], [1.5, 0, 0], Ellipse: closed ? Whole(0, 2 * Math.PI) : null);
        return FamilyRelationReader.HalvesOfEllipse([(1, first, line), (2, second, twoLines ? line : null)]);
    }

    [Fact]
    public void TheHalvesOfAWholeEllipseAreFound()
    {
        var halves = Halves(Whole(0, Math.PI), Whole(Math.PI, 2 * Math.PI));
        Assert.NotNull(halves);
        Assert.Equal([FamilySketchLine.HalfId(41, 0), FamilySketchLine.HalfId(41, 1)], halves.Select(half => half.Half.Id));
        Assert.All(halves, half => Assert.Equal(41, half.Half.CircleId));
        // A hole: the second axis of its halves runs the other way round and the angles go with it.
        Assert.NotNull(Halves(Whole(0, Math.PI, second: [0, -1, 0]), Whole(Math.PI, 2 * Math.PI, second: [0, -1, 0])));
    }

    [Theory]
    // The halves do not meet end to start.
    [InlineData("gap")]
    // They are not of the ellipse of the closed curve.
    [InlineData("semi-axis")]
    [InlineData("first axis")]
    [InlineData("second axis")]
    [InlineData("one turned")]
    [InlineData("centre")]
    // They do not turn a whole turn between them.
    [InlineData("short")]
    // Both are numbered by the closed curve, or the closed curve is no ellipse.
    [InlineData("two curves")]
    [InlineData("not closed")]
    public void HalvesThatAreNotTheTwoHalvesOfTheClosedEllipseAreNotFound(string fault)
    {
        var first = Whole(0, Math.PI);
        var second = Whole(Math.PI, 2 * Math.PI);
        var halves = fault switch
        {
            "gap" => Halves(first, Whole(Math.PI + 0.1, 2 * Math.PI + 0.1)),
            "semi-axis" => Halves(first, Whole(Math.PI, 2 * Math.PI, along: 1.1)),
            "first axis" => Halves(first, second with { XAxis = [0, 1, 0], YAxis = [-1, 0, 0] }),
            "second axis" => Halves(first, second with { YAxis = [0.6, 0.8, 0] }),
            "one turned" => Halves(first, second with { YAxis = [0, -1, 0], StartAngle = -Math.PI, EndAngle = -2 * Math.PI }),
            "centre" => Halves(first, second with { Center = [0.1, 0, 0] }),
            "short" => Halves(first, Whole(Math.PI, 1.5 * Math.PI)),
            "two curves" => Halves(first, second, twoLines: true),
            _ => Halves(first, second, closed: false),
        };

        Assert.Null(halves);
    }

    [Fact]
    public void TheStoredFacetedStateMatches()
    {
        foreach (var records in new[] { SyntheticArcs.Disc(), SyntheticArcs.RoundedLeaf() })
        {
            var model = Model(records);
            var stored = FamilyExtrusionBuilder.Faces(model.Extrusions[0],
                model.Variables.Select(v => v.Stored).ToArray(), _ => 40);
            var values = new Dictionary<long, double>
                { [Width] = 3, [Height] = 2, [Diameter] = 2, [Radius] = 0.25 };

            var refusal = FamilySavedState.Check(model, values, (_, _) => 40,
                new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = stored });

            Assert.Null(refusal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FacetsOfOneArcCannotUseDifferentFallbackMaterials(bool first)
    {
        var model = Model(SyntheticArcs.Disc());
        var keys = new List<FamilyFaceKey>();
        var stored = FamilyExtrusionBuilder.Faces(model.Extrusions[0], model.Variables.Select(v => v.Stored).ToArray(),
            key => { keys.Add(key); return 7; });
        var arc = stored.Zip(keys).GroupBy(pair => pair.Second).First(group => group.Count() > 1);
        var other = (first ? arc.First() : arc.Last()).First;
        other.RenderStyleId = null;
        var values = new Dictionary<long, double> { [Height] = 2, [Diameter] = 2 };
        var faces = new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = stored };

        Assert.Null(FamilySavedState.Match(model, values, (_, _) => -1, faces, _ => 7).Refusal);
        var result = FamilySavedState.Match(model, values, (_, _) => -1, faces, face => face == other ? 9 : 7);
        Assert.Equal("saved-state-mismatch", result.Refusal?.Code);
    }

    [Fact]
    public void AStoredCylinderWithOtherFacetsIsAMismatch()
    {
        var model = Model(SyntheticArcs.Disc());
        var other = Model(SyntheticArcs.Disc().WithExtrusion(e => e with
        {
            FaceFacets = new Dictionary<int, int> { [2] = 4, [3] = 4 },
        }));
        var stored = FamilyExtrusionBuilder.Faces(other.Extrusions[0], other.Variables.Select(v => v.Stored).ToArray(), _ => 40);

        var refusal = FamilySavedState.Check(model, new Dictionary<long, double> { [Height] = 2, [Diameter] = 2 },
            (_, _) => 40, new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = stored });

        Assert.Equal("saved-state-mismatch", refusal?.Code);
    }
}

/// <summary>Families with arcs in the profile of their extrusion.</summary>
internal static class SyntheticArcs
{
    private const long Radius = 103, Height = 101;

    /// <summary>A plate from -1 along X to an arc about the origin of the radius of the parameter 103, of no whole quarters, whose
    /// ends are cut by the lines at Y = ±h that the height 101 holds (0.8 along X at the saved radius 1 and h 0.6); the arc ends
    /// where the lines meet its circle. A model, as the builder would make it: 3 and 6 are the ends of the arc.</summary>
    public static FamilyModel Segment()
    {
        FamilyVariable[] variables =
        [
            new(0, true), new(0, true), new(1, false), new(0.8, false), new(-0.6, false), new(0.6, false), new(0.8, false),
            new(-1, true), new(0, true), new(0.1, true),
        ];
        FamilyEquation[] equations =
            [new([new(2, 1)], Radius, 1, 0, 70), new([new(5, 1)], Height, 1, 0, 71), new([new(4, 1)], Height, -1, 0, 72)];
        var extrusion = new FamilyExtrusion(50, [[new(3, 4, -1), new(6, 5, -1), new(7, 5, -1), new(7, 4, -1)]], 2, 8, 9,
            new Dictionary<FamilyFaceKey, int>(), null, null, [[new FamilyArcSegment(0, 1, 2, 1, 0, 0, 4), null, null, null]]);
        return new FamilyModel(variables, equations, [extrusion])
        {
            ArcEnds = [new(3, 4, 0, 1, 2, null, 60), new(6, 5, 0, 1, 2, null, 60)],
        };
    }

    public static FamilySketchLine Arc(int id, int sketch, double[] centre, double radius, double start, double end,
        bool flipped = false)
    {
        double[] x = [1, 0, 0], y = flipped ? [0, -1, 0] : [0, 1, 0];
        double[] At(double angle) => [.. Enumerable.Range(0, 3)
            .Select(i => centre[i] + radius * (Math.Cos(angle) * x[i] + Math.Sin(angle) * y[i]))];
        return new(id, sketch, false, At(start), At(end), new FamilyArc(centre, x, y, radius, start, end));
    }

    private static FamilySketchLine Line(int id, double[] start, double[] end) => new(id, 40, true, start, end);

    private static FamilyArcEndAngle[] EndAngles(params int[] arcs) =>
        [.. arcs.SelectMany(arc => new[] { new FamilyArcEndAngle(40, arc, 0), new FamilyArcEndAngle(40, arc, 1) })];

    /// <summary>A circle of the diameter 2 made of two half arcs about the origin, extruded 2 up from the level; its centre
    /// is on both centre planes and the radial dimension 25 labels it (by default its diameter, with the parameter 102).</summary>
    public static FamilyRecords Disc(bool flipped = false, long style = 9, double value = 2, long parameter = 102)
    {
        FamilyPlaneRecord[] planes =
        [
            new(1, "RefPlane", 1, [0, 0, 0], [1, 0, 0]), new(4, "RefPlane", 4, [0, 0, 0], [0, 1, 0]),
            new(7, "Level", 0, [0, 0, 0], [0, 0, 1]), new(8, "RefPlane", 8, [0, 0, 2], [0, 0, 1]),
        ];
        FamilyDimensionRecord[] dimensions =
        [
            SyntheticFamily.Linear(24, 2, 8, [(7, 0, -1), (8, 0, -1)], [0], [101], [2]),
            SyntheticFamily.Alignment(30, 0, (1, 0, -1), (41, 1, -1)), SyntheticFamily.Alignment(31, 1, (4, 0, -1), (41, 1, -1)),
            SyntheticFamily.Alignment(34, 2, (8, 0, -1), (SyntheticFamily.Extrusion, 0, -1)),
        ];
        FamilySketchLine[] lines =
        [
            Arc(41, 40, [0, 0, 0], 1, 0, Math.PI, flipped), Arc(42, 40, [0, 0, 0], 1, Math.PI, 2 * Math.PI, flipped),
        ];
        FamilySketchJoint[] joints = [new(41, 1, 42, 0), new(42, 1, 41, 0)];
        var extrusion = new FamilyExtrusionRecord(SyntheticFamily.Extrusion, 40, 0, 2, [0, 0, 0], [0, 0, 1], new(7, 0, -1),
            [[0, 1]], new Dictionary<int, FamilyProfileCurve> { [0] = new(41, false), [1] = new(42, false) },
            new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1] },
            new Dictionary<int, int[]>(), new Dictionary<int, int>());
        return new FamilyRecords(dimensions, lines, joints,
            [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchArcEndAngleConstrObj")], planes, [extrusion],
            [
                new(24, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 7),
                new(30, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", 41),
                new(25, "RadialDim", "ArcRef.GeomRef.m_elemId", 41),
                new(51, "SketchPlane", "OnDatumPlaneRef.OneElementMovablePlaneRef.m_datumPlaneId", 7),
                new(SyntheticFamily.Extrusion, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", 40),
                new(41, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 42),
                new(42, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 41),
                new(40, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 41),
            ], [], new HashSet<long>(), [], [new FamilyRadialDimension(25, new(41, 0, -1), parameter, value, 12, 0, false, style)],
            EndAngles(41, 42))
        {
            // The sketch of the reference arcs that tests add to the circle is on the level too.
            SketchPlanes = new Dictionary<int, FamilySketchPlane> { [160] = new([0, 0, 1], new(7, -1, -1)) },
        };
    }

    /// <summary>The circle of <see cref="Disc"/> drawn as the four quarters 41 to 44: the points where they join are on the
    /// centre planes, and nothing names a centre.</summary>
    public static FamilyRecords QuarterDisc()
    {
        var disc = Disc();
        int[] arcs = [41, 42, 43, 44];
        return disc with
        {
            Lines = [.. arcs.Select((id, i) => Arc(id, 40, [0, 0, 0], 1, i * Math.PI / 2, (i + 1) * Math.PI / 2))],
            Joints = [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)],
            Dimensions =
            [
                .. disc.Dimensions.Where(d => d.Id is 24 or 34),
                SyntheticFamily.Alignment(30, 1, (4, 0, -1), (41, 0, 0)), SyntheticFamily.Alignment(31, 0, (1, 0, -1), (41, 0, 1)),
                SyntheticFamily.Alignment(32, 1, (4, 0, -1), (42, 0, 1)), SyntheticFamily.Alignment(33, 0, (1, 0, -1), (43, 0, 1)),
            ],
            Extrusions = [disc.Extrusions[0] with
            {
                Loops = [[0, 1, 2, 3]],
                ProfileCurves = arcs.Select((id, key) => (id, key)).ToDictionary(p => p.key, p => new FamilyProfileCurve(p.id, false)),
                FaceHistory = new Dictionary<int, int[]> { [1] = [1], [0] = [2], [2] = [3, 0], [3] = [3, 1], [4] = [3, 2], [5] = [3, 3] },
            }],
            ArcEndAngles = EndAngles(arcs),
        };
    }

    /// <summary><see cref="QuarterDisc"/> with one arc end free (<paramref name="held"/>: held as saved), the in-plane
    /// alignment of its joined end replaced by an unlocked zero-length dimension, and an unlocked 2-foot height dimension beside
    /// the driving height label.</summary>
    public static FamilyRecords QuarterDiscWithUnlockedHeight(bool held = false)
    {
        var disc = QuarterDisc();
        return disc with
        {
            ArcEndAngles = held ? disc.ArcEndAngles : [.. disc.ArcEndAngles!.Where(end => !(end.ArcLineId == 44 && end.End == 1))],
            Dimensions =
            [
                .. disc.Dimensions.Where(dimension => dimension.Id != 30),
                SyntheticFamily.Linear(30, 1, 8, [(4, 0, -1), (41, 0, 0)], [0], [-1], [0]),
                SyntheticFamily.Linear(61, 2, 8, [(7, 0, -1), (8, 0, -1)], [0], [-1], [2]),
            ],
        };
    }

    /// <summary>The circle of <see cref="Disc"/> as the file has it: the closed arc 41 is all the sketch holds, and the profile
    /// has two half arcs, -1 and -2, that copy it.</summary>
    public static FamilyRecords ClosedDisc(bool halvesFlipped = false)
    {
        var disc = Disc();
        var circle = disc.Lines[0].Arc!;
        FamilySketchLine[] lines =
        [
            Arc(41, 40, [0, 0, 0], 1, 0, 0) with { End = disc.Lines[0].Start },
            Arc(-1, 40, [0, 0, 0], 1, 0, Math.PI, halvesFlipped) with { CircleId = 41 },
            Arc(-2, 40, [0, 0, 0], 1, Math.PI, 2 * Math.PI, halvesFlipped) with { CircleId = 41 },
        ];
        return disc with
        {
            Lines = lines,
            Joints = [new(-1, 1, -2, 0), new(-2, 1, -1, 0)],
            Constraints = [new(40, "VarSketchPPConstrObj")],
            ArcEndAngles = [],
            Extrusions = [disc.Extrusions[0] with
            {
                ProfileCurves = new Dictionary<int, FamilyProfileCurve> { [0] = new(-1, false), [1] = new(-2, false) },
            }],
            Referrers = disc.Referrers.Where(r => r.ClassName != "CurveElem").ToList(),
        };
    }

    /// <summary>An ellipse about the origin with the semi-axis 1.5 along X (the parameter 103 labels it) and 1 along Y, extruded 2
    /// up from the level as <see cref="ClosedDisc"/> is: the closed curve 41 is all the sketch holds, and the profile has two
    /// halves, -1 and -2, that copy it. The sketch holds the parameters of the curve in <paramref name="held"/>, its turn (2) when none is given, and none for 0.</summary>
    public static FamilyRecords ClosedEllipse(params int[] held)
    {
        held = held.Length == 0 ? [2] : held;
        var disc = ClosedDisc();
        const double across = 1.5, along = 1;
        FamilyEllipse Of(double start, double end) => new([0, 0, 0], [1, 0, 0], [0, 1, 0], across, along, start, end);
        FamilySketchLine[] lines =
        [
            new(41, 40, false, [across, 0, 0], [across, 0, 0], Ellipse: Of(0, 2 * Math.PI)),
            new(-1, 40, false, [across, 0, 0], [-across, 0, 0], Ellipse: Of(0, Math.PI), CircleId: 41),
            new(-2, 40, false, [-across, 0, 0], [across, 0, 0], Ellipse: Of(Math.PI, 2 * Math.PI), CircleId: 41),
        ];
        return disc with
        {
            Lines = lines,
            Constraints = [.. disc.Constraints, .. held.Where(parameter => parameter > 0).Select(_ => new FamilySketchConstraint(40, "VarSketchAngleConstrObj"))],
            EllipseAngles = [.. held.Where(parameter => parameter > 0).Select(parameter => new FamilyEllipseAngle(40, 41, parameter, 0))],
            RadialDimensions = [],
            Dimensions =
            [
                .. disc.Dimensions,
                SyntheticFamily.Linear(36, 0, 8, [(41, 6, -1), (41, 5, -1)], [0], [Radius], [across]),
                SyntheticFamily.Linear(38, 1, 12, [(41, 7, -1), (41, 1, -1)], [1], [-1], [along]),
            ],
        };
    }

    /// <summary>The box of <see cref="SyntheticFamily.Leaf"/> whose right side 42 is an arc about the origin of the radius 1.6 that
    /// the parameter 103 labels, its centre on the centre planes, cut by the front and the back: no whole quarters, and no end
    /// held at its angle. The file stores its side as 4 facets.</summary>
    public static FamilyRecords BulgedLeaf()
    {
        var leaf = SyntheticFamily.Leaf();
        const double radius = 1.6;
        double half = Math.Asin(0.5 / radius), reach = Math.Sqrt(radius * radius - 0.25);
        FamilySketchLine[] lines =
        [
            Line(41, [-1.5, -0.5, 0], [reach, -0.5, 0]), Arc(42, 40, [0, 0, 0], radius, -half, half),
            Line(43, [reach, 0.5, 0], [-1.5, 0.5, 0]), Line(44, [-1.5, 0.5, 0], [-1.5, -0.5, 0]),
        ];
        var radial = new FamilyRadialDimension(61, new(42, 0, -1), 103, radius, 12, 0, false, 0);
        return leaf with
        {
            Lines = lines,
            Dimensions =
            [
                .. leaf.Dimensions.Where(dimension => dimension.Id != 31),
                SyntheticFamily.Alignment(35, 0, (1, 0, -1), (42, 1, -1)), SyntheticFamily.Alignment(36, 1, (4, 0, -1), (42, 1, -1)),
            ],
            Extrusions = [leaf.Extrusions[0] with { FaceFacets = new Dictionary<int, int> { [3] = 4 } }],
            Referrers = [.. leaf.Referrers, new FamilyReferrer(radial.Id, "RadialDim", "ArcRef.GeomRef.m_elemId", 42)],
            RadialDimensions = [radial],
        };
    }

    /// <summary><see cref="BulgedLeaf"/> whose front side 41 runs from the front left corner down to the circle, 0.2 lower, where
    /// the arc starts: the parameter 107 labels its angle to the front plane, which now holds only the start of the line. The front
    /// end of the arc is where that line meets the circle, and nothing else holds it.</summary>
    public static FamilyRecords LeaningFrontLeaf()
    {
        var bulged = BulgedLeaf();
        const double radius = 1.6, low = -0.7;
        double half = Math.Asin(0.5 / radius), front = Math.Asin(low / radius), reach = radius * Math.Cos(front);
        var angle = new FamilyAngularDimension(65, [new(41, 0, -1), new(5, 0, -1)], 107, Math.Atan(0.2 / (reach + 1.5)), 12,
            FamilyRules.LockedSegmentFlag, false);
        return bulged with
        {
            Lines =
            [
                Line(41, [-1.5, -0.5, 0], [reach, low, 0]), Arc(42, 40, [0, 0, 0], radius, front, half),
                .. bulged.Lines.Where(line => line.Id is 43 or 44),
            ],
            Dimensions = [.. bulged.Dimensions.Where(dimension => dimension.Id != 30), SyntheticFamily.Alignment(30, 1, (5, 0, -1), (44, 0, 1))],
            AngularDimensions = [angle],
            Constraints = [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj", 43)],
            Referrers =
            [
                .. bulged.Referrers.Where(referrer => referrer.RecordId != 30),
                new(30, "Alignment", "GeomSegInPlaneRef.GeomRef.m_elemId", 44),
                new(angle.Id, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 41),
            ],
        };
    }

    /// <summary><see cref="LeaningFrontLeaf"/> whose labelled front side 41 runs only to (0.5, -0.6): a second side 46 runs from
    /// there down to the circle, held at its slope by the locked angle 66 to the front plane and at its run along the first axis
    /// by the locked length 67. The front end of the arc is then the end of 41 plus a fixed offset, and nothing else holds it.</summary>
    public static FamilyRecords OffsetFrontLeaf()
    {
        var leaning = LeaningFrontLeaf();
        const double radius = 1.6, low = -0.7;
        double half = Math.Asin(0.5 / radius), front = Math.Asin(low / radius), reach = radius * Math.Cos(front);
        double[] bend = [0.5, -0.6, 0];
        double run = reach - bend[0];
        var labelled = leaning.AngularDimensions![0] with { Value = Math.Atan(0.1 / 2.0) };
        var held = new FamilyAngularDimension(66, [new(46, 0, -1), new(5, 0, -1)], -1, Math.Atan(0.1 / run), 12,
            FamilyRules.LockedSegmentFlag, false);
        var extrusion = leaning.Extrusions[0];
        return leaning with
        {
            Lines =
            [
                Line(41, [-1.5, -0.5, 0], bend), Line(46, bend, [reach, low, 0]), Arc(42, 40, [0, 0, 0], radius, front, half),
                .. leaning.Lines.Where(line => line.Id is 43 or 44),
            ],
            Joints = [new(41, 1, 46, 0), new(46, 1, 42, 0), .. leaning.Joints.Where(joint => joint.LineId != 41)],
            Dimensions =
            [
                .. leaning.Dimensions,
                SyntheticFamily.Linear(67, 0, 12, [(46, 0, 0), (46, 0, 1)], [FamilyRules.LockedSegmentFlag], [-1], [run]),
            ],
            AngularDimensions = [labelled, held],
            Extrusions = [extrusion with
            {
                Loops = [[0, 4, 1, 2, 3]],
                ProfileCurves = new Dictionary<int, FamilyProfileCurve>(extrusion.ProfileCurves) { [4] = new(46, false) },
                FaceHistory = new Dictionary<int, int[]>(extrusion.FaceHistory) { [6] = [3, 4] },
            }],
            Referrers =
            [
                .. leaning.Referrers.Where(referrer => !(referrer.RecordId == 41 && referrer.ClassName == "CurveElem")),
                new(held.Id, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 46),
                new(67, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 46),
                new(41, "CurveElem", "CurveElemDriver.EndInfo.m_elemId", 46),
            ],
        };
    }

    /// <summary><see cref="BulgedLeaf"/> whose arc 42 is measured by the angle between its ends, which the parameter 106 labels,
    /// and held by an equality of its ends about the centre plane 4 (the front and the back no longer hold them): the ends are
    /// 0.5 either side of that plane as saved, and at the angle 106 gives, however it changes, either side of the way the arc
    /// is drawn, along the first axis. With <paramref name="flipped"/> the arc is written the other way round (its second axis
    /// reversed): it starts at the back, and the profile runs along it from its end. With <paramref name="major"/> the arc is the
    /// rest of the circle (more than half of it, drawn about the way the first axis runs), the ends 0.5 either side of the plane
    /// still, and the profile only a frame for it.</summary>
    public static FamilyRecords SpanLeaf(bool flipped = false, bool major = false)
    {
        var bulged = BulgedLeaf();
        double half = Math.Asin(0.5 / 1.6);
        var span = new FamilyAngularDimension(62, [new(42, 0, 0), new(42, 0, 1)], 106, major ? 2 * Math.PI - 2 * half : 2 * half, 12,
            FamilyRules.UnlockedSegmentFlag, false);
        var leaf = bulged with
        {
            Dimensions =
            [
                .. bulged.Dimensions.Where(dimension => dimension.Id is not (30 or 32)),
                SyntheticFamily.Linear(63, 1, 140, [(42, 0, 0), (4, 0, -1), (42, 0, 1)], [2, 2], [-1, -1], [0.5, 0.5]),
            ],
            Referrers =
            [
                .. bulged.Referrers.Where(referrer => referrer.RecordId != 30),
                new(span.Id, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42),
                new(63, "LinearDimString", "GeomSegInPlaneRef.GeomRef.m_elemId", 4),
            ],
            AngularDimensions = [span],
        };
        if (major)
        {
            double reach = 1.6 * Math.Cos(Math.PI - half);
            return leaf with
            {
                Lines =
                [
                    Line(41, [-1.5, -0.5, 0], [reach, -0.5, 0]), Arc(42, 40, [0, 0, 0], 1.6, -(Math.PI - half), Math.PI - half),
                    Line(43, [reach, 0.5, 0], [-1.5, 0.5, 0]), Line(44, [-1.5, 0.5, 0], [-1.5, -0.5, 0]),
                ],
            };
        }
        return flipped ? Flipped(leaf) : leaf;
    }

    /// <summary>A leaf whose arc 42 is written the other way round (its second axis reversed): it starts at the back, and the
    /// profile runs along it from its end.</summary>
    public static FamilyRecords Flipped(FamilyRecords leaf)
    {
        double half = Math.Asin(0.5 / 1.6);
        return leaf.WithLine(42, _ => Arc(42, 40, [0, 0, 0], 1.6, -half, half, flipped: true)) with
        {
            Joints = [new(41, 1, 42, 1), new(43, 0, 42, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)],
            Extrusions = [leaf.Extrusions[0] with
            {
                ProfileCurves = new Dictionary<int, FamilyProfileCurve>
                    { [0] = new(41, false), [1] = new(42, true), [2] = new(43, false), [3] = new(44, false) },
            }],
        };
    }

    /// <summary><see cref="BulgedLeaf"/> whose arc 42 has neither a radius nor a centre on the planes, as it has in a profile drawn
    /// freehand: the sketch holds both its ends at their angles. The front and the back hold the ends at Y = ±0.5, and the parameter
    /// 104 holds the back end that far from the centre plane along X (1.5199 as saved).</summary>
    public static FamilyRecords HeldBulgedLeaf()
    {
        var bulged = BulgedLeaf();
        return bulged with
        {
            Dimensions =
            [
                .. bulged.Dimensions.Where(dimension => dimension.Id is not (35 or 36)),
                SyntheticFamily.Linear(37, 0, 8, [(1, 0, -1), (42, 0, 1)], [0], [104], [Math.Sqrt(1.6 * 1.6 - 0.25)]),
            ],
            Constraints = [.. bulged.Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            Referrers = [.. bulged.Referrers.Where(referrer => referrer.ClassName != "RadialDim")],
            RadialDimensions = [],
            ArcEndAngles = EndAngles(42),
        };
    }

    /// <summary><see cref="HeldBulgedLeaf"/> whose back end is placed by nothing: the parameter 104 holds the front end, and only the
    /// arc ties the back end to the circle, which has no radius of its own.</summary>
    public static FamilyRecords FreeBackEndLeaf()
    {
        var held = HeldBulgedLeaf();
        return held with
        {
            Dimensions =
            [
                .. held.Dimensions.Where(dimension => dimension.Id is not (32 or 37)),
                SyntheticFamily.Linear(38, 0, 8, [(1, 0, -1), (41, 0, 1)], [0], [104], [Math.Sqrt(1.6 * 1.6 - 0.25)]),
            ],
        };
    }

    /// <summary><see cref="HeldBulgedLeaf"/> with the arc written from the other side of the turn (2π below its end, as a file may
    /// store it), so that the cosines of its two end angles, equal in mathematics, differ in the last bit, and with the front end
    /// held at the same distance as the back one: both ends are on one vertical line.</summary>
    public static FamilyRecords UnevenAnglesLeaf()
    {
        const double radius = 1.6;
        double half = Math.Asin(0.5 / radius), reach = Math.Sqrt(radius * radius - 0.25);
        var held = HeldBulgedLeaf();
        return held with
        {
            Lines = [.. held.Lines.Select(line => line.Id == 42 ? Arc(42, 40, [0, 0, 0], radius, 2 * Math.PI - half, 2 * Math.PI + half) : line)],
            Dimensions = [.. held.Dimensions.Where(dimension => dimension.Id == 37), SyntheticFamily.Linear(38, 0, 8, [(1, 0, -1), (41, 0, 1)], [0], [104], [reach]), .. held.Dimensions.Where(dimension => dimension.Id != 37)],
        };
    }

    /// <summary><see cref="HeldBulgedLeaf"/> about (0, 0.2) with the radius 1.6, whose sketch holds only the back end of the arc at
    /// its angle: the other end is where the front line meets the circle, and the parameter 105 holds the front end that far
    /// from the centre plane along X, as 104 holds the back end. With <paramref name="unlockedRadius"/> an unlocked, unlabelled
    /// radial dimension shows the radius, and holds it where the other relations leave it free.</summary>
    public static FamilyRecords OneHeldBulgedLeaf(bool unlockedRadius = false)
    {
        const double radius = 1.6, y = 0.2;
        double front = Math.Asin((-0.5 - y) / radius), back = Math.Asin((0.5 - y) / radius);
        double[] frontEnd = [radius * Math.Cos(front), -0.5, 0], backEnd = [radius * Math.Cos(back), 0.5, 0];
        var held = HeldBulgedLeaf();
        var radial = new FamilyRadialDimension(62, new(42, 0, -1), -1, radius, 12, 0, false, 0);
        return held with
        {
            Referrers = unlockedRadius
                ? [.. held.Referrers, new FamilyReferrer(radial.Id, "RadialDim", "ArcRef.GeomRef.m_elemId", 42)] : held.Referrers,
            RadialDimensions = unlockedRadius ? [radial] : [],
            Lines =
            [
                Line(41, [-1.5, -0.5, 0], frontEnd), Arc(42, 40, [0, y, 0], radius, front, back),
                Line(43, backEnd, [-1.5, 0.5, 0]), Line(44, [-1.5, 0.5, 0], [-1.5, -0.5, 0]),
            ],
            Dimensions =
            [
                .. held.Dimensions.Where(dimension => dimension.Id != 37),
                SyntheticFamily.Linear(37, 0, 8, [(1, 0, -1), (42, 0, 1)], [0], [104], [backEnd[0]]),
                SyntheticFamily.Linear(38, 0, 8, [(1, 0, -1), (41, 0, 1)], [0], [105], [frontEnd[0]]),
            ],
            ArcEndAngles = [new(40, 42, 1)],
        };
    }

    /// <summary>The box of <see cref="SyntheticFamily.Leaf"/> whose left side 44 is an arc of the radius 2 about (0.5, 0.5), from the
    /// back left corner at the leftmost point of its circle (the angle π, which the sketch holds, as the other end it leaves
    /// free) to the front line, whose start the parameter 105 holds that far from the left plane along X (0.2679 as saved). The
    /// centre is on the back plane, as the end it holds is: the centre is placed across the held direction by it alone.</summary>
    public static FamilyRecords LeftArcLeaf()
    {
        const double radius = 2;
        double sweep = Math.Asin(1 / radius), front = 0.5 + radius * Math.Cos(Math.PI + sweep);
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Lines =
            [
                Line(41, [front, -0.5, 0], [1.5, -0.5, 0]), .. leaf.Lines.Where(line => line.Id is 42 or 43),
                Arc(44, 40, [0.5, 0.5, 0], radius, Math.PI, Math.PI + sweep),
            ],
            Dimensions =
            [
                .. leaf.Dimensions.Where(dimension => dimension.Id != 33),
                SyntheticFamily.Alignment(33, 0, (2, 0, -1), (44, 0, 0)), SyntheticFamily.Alignment(35, 1, (6, 0, -1), (44, 1, -1)),
                SyntheticFamily.Linear(36, 0, 8, [(2, 0, -1), (41, 0, 0)], [0], [105], [front + 1.5]),
            ],
            Constraints = [.. leaf.Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            Extrusions = [leaf.Extrusions[0] with { FaceFacets = new Dictionary<int, int> { [5] = 4 } }],
            ArcEndAngles = [new(40, 44, 0)],
        };
    }

    /// <summary>The box of <see cref="SyntheticFamily.Leaf"/> whose right side 42 is half of an ellipse about (0.9, 0), from the
    /// front to the back: its semi-axis of 0.6 along X is labelled by the parameter 103 between its end on the X axis (tag 6) and
    /// the line through its centre (tag 5), that end is on the right plane, and the front and the back hold its semi-axis of 0.5
    /// along Y. The sketch holds the ellipse at the parameters of its curve in <paramref name="held"/>: its turn (2) and the angles
    /// of its ends (5 and 6). The file stores its side as 4 facets.</summary>
    public static FamilyRecords EllipsedLeaf(int[]? held = null) => Ellipsed(SyntheticFamily.Leaf(), held);

    /// <summary><see cref="EllipsedLeaf"/> whose sketch holds only the turn and one end angle of the ellipse, with everything else of
    /// it placed by other relations: its centre on the middle plane, the lengths of its semi-axes, and the corners where it ends.</summary>
    public static FamilyRecords PlacedEllipse()
    {
        var records = EllipsedLeaf([2, 5]);
        return records with
        {
            Dimensions =
            [
                .. records.Dimensions, SyntheticFamily.Alignment(37, 1, (4, 0, -1), (42, 1, -1)),
                SyntheticFamily.Linear(38, 1, 12, [(42, 7, -1), (42, 1, -1)], [1], [-1], [0.5]),
                // The corners where the ellipse meets the front and the back are on the line through its centre.
                SyntheticFamily.Alignment(39, 0, (41, 0, 1), (42, 1, -1)), SyntheticFamily.Alignment(40, 0, (43, 0, 0), (42, 1, -1)),
            ],
        };
    }

    /// <summary><see cref="EllipsedLeaf"/> whose loop runs the other way round, so that every curve of it, the ellipse too, is run
    /// from its end.</summary>
    public static FamilyRecords ReversedEllipsedLeaf()
    {
        var leaf = EllipsedLeaf();
        return leaf with
        {
            Extrusions = [.. leaf.Extrusions.Select(extrusion => extrusion with
            {
                Loops = [[3, 2, 1, 0]],
                ProfileCurves = extrusion.ProfileCurves.ToDictionary(curve => curve.Key, curve => curve.Value with { Reversed = true }),
            })],
        };
    }

    /// <summary>The records of <paramref name="leaf"/> with their right side, the line 42, drawn as <see cref="EllipsedLeaf"/> does.</summary>
    public static FamilyRecords Ellipsed(FamilyRecords leaf, int[]? held = null)
    {
        const double across = 0.6, along = 0.5, right = 1.5;
        int[] angles = held ?? [2, 5, 6];
        var ellipse = new FamilyEllipse([right - across, 0, 0], [1, 0, 0], [0, 1, 0], across, along, -Math.PI / 2, Math.PI / 2);
        return leaf with
        {
            Lines = [.. leaf.Lines.Select(line => line.Id switch
            {
                41 => line with { End = [right - across, -along, 0] },
                42 => line with { Start = [right - across, -along, 0], End = [right - across, along, 0], Ellipse = ellipse },
                43 => line with { Start = [right - across, along, 0] },
                _ => line,
            })],
            Constraints = [.. leaf.Constraints, .. angles.Select(_ => new FamilySketchConstraint(40, "VarSketchAngleConstrObj"))],
            Dimensions =
            [
                .. leaf.Dimensions.Where(dimension => dimension.Id != 31),
                SyntheticFamily.Alignment(31, 0, (3, 0, -1), (42, 6, -1)),
                SyntheticFamily.Linear(36, 0, 8, [(42, 6, -1), (42, 5, -1)], [0], [Radius], [across]),
            ],
            Extrusions = [.. leaf.Extrusions.Select(extrusion => extrusion with { FaceFacets = new Dictionary<int, int> { [3] = 4 } })],
            EllipseAngles =
            [
                .. angles.Select(parameter => new FamilyEllipseAngle(40, 42, parameter, parameter switch
                {
                    5 => -Math.PI / 2,
                    6 => Math.PI / 2,
                    _ => 0,
                })),
            ],
        };
    }

    /// <summary>The box of <see cref="SyntheticFamily.Leaf"/> with its four corners rounded: lines 41 to 44 as before, and
    /// the arcs 45 to 48 at the corners, each labelled by the parameter 103 (a radius, 0.25 at the stored state).</summary>
    public static FamilyRecords RoundedLeaf()
    {
        var leaf = SyntheticFamily.Leaf();
        const double a = 1.5, b = 0.5, c = 0.25;
        FamilySketchLine[] lines =
        [
            Line(41, [-a + c, -b, 0], [a - c, -b, 0]), Line(42, [a, -b + c, 0], [a, b - c, 0]),
            Line(43, [a - c, b, 0], [-a + c, b, 0]), Line(44, [-a, b - c, 0], [-a, -b + c, 0]),
            Arc(45, 40, [a - c, -b + c, 0], c, -Math.PI / 2, 0), Arc(46, 40, [a - c, b - c, 0], c, 0, Math.PI / 2),
            Arc(47, 40, [-a + c, b - c, 0], c, Math.PI / 2, Math.PI),
            Arc(48, 40, [-a + c, -b + c, 0], c, Math.PI, 3 * Math.PI / 2),
        ];
        FamilySketchJoint[] joints =
        [
            new(41, 1, 45, 0), new(45, 1, 42, 0), new(42, 1, 46, 0), new(46, 1, 43, 0),
            new(43, 1, 47, 0), new(47, 1, 44, 0), new(44, 1, 48, 0), new(48, 1, 41, 0),
        ];
        int[] order = [41, 45, 42, 46, 43, 47, 44, 48];
        var extrusion = leaf.Extrusions[0] with
        {
            Loops = [[0, 1, 2, 3, 4, 5, 6, 7]],
            ProfileCurves = order.Select((line, key) => (line, key))
                .ToDictionary(item => item.key, item => new FamilyProfileCurve(item.line, false)),
            FaceHistory = new Dictionary<int, int[]>[] { new() { [1] = [1], [0] = [2] } }[0]
                .Concat(Enumerable.Range(0, 8).ToDictionary(i => 2 + i, i => new[] { 3, i })).ToDictionary(p => p.Key, p => p.Value),
        };
        var radials = Enumerable.Range(0, 4)
            .Select(i => new FamilyRadialDimension(61 + i, new(45 + i, 0, -1), 103, c, 12, 0, false, 0)).ToList();
        return leaf with
        {
            Lines = lines,
            Joints = joints,
            Constraints = [.. leaf.Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            Extrusions = [extrusion],
            Referrers = [.. leaf.Referrers, .. radials.Select(r => new FamilyReferrer(r.Id, "RadialDim", "ArcRef.GeomRef.m_elemId", r.Arc.ElementId))],
            RadialDimensions = radials,
            ArcEndAngles = EndAngles(45, 46, 47, 48),
        };
    }

    /// <summary><see cref="RoundedLeaf"/> whose left side 44 is an arc of the radius 1 through the points where that side met the
    /// corners, (-1.5, ±0.25), both on the left plane: the sketch holds only its upper end (0) at its angle, and nothing labels
    /// its radius or places its centre. The end 1 of the lower right corner 45 is free, and a locked length puts it 0.25 above
    /// the centre of the left arc (or, with <paramref name="fromCentre"/> false, the front plane): the relations place the
    /// centre of the left arc, and with it that corner, only once its radius has been found from its ends.</summary>
    public static FamilyRecords ArcSidedRoundedLeaf(bool fromCentre = true)
    {
        const double radius = 1, a = 1.5, c = 0.25;
        double half = Math.Asin(c / radius), centre = -a + Math.Sqrt(radius * radius - c * c);
        var rounded = RoundedLeaf();
        (int, int, int) origin = fromCentre ? (44, 1, -1) : (5, 0, -1);
        return rounded with
        {
            Lines = [.. rounded.Lines.Select(line => line.Id == 44 ? Arc(44, 40, [centre, 0, 0], radius, Math.PI - half, Math.PI + half) : line)],
            Dimensions =
            [
                .. rounded.Dimensions.Where(dimension => dimension.Id != 33),
                SyntheticFamily.Alignment(33, 0, (2, 0, -1), (44, 0, 0)), SyntheticFamily.Alignment(37, 0, (2, 0, -1), (44, 0, 1)),
                SyntheticFamily.Linear(70, 1, 12, [(42, 0, 0), origin], [FamilyRules.LockedSegmentFlag], [-1], [0.25]),
            ],
            ArcEndAngles = [.. rounded.ArcEndAngles!.Where(held => !(held.ArcLineId == 45 && held.End == 1)), new(40, 44, 0)],
        };
    }
}
