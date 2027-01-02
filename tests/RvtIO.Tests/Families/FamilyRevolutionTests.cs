using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A revolution turns the closed profile of its sketch about the sketch line that is its axis; its faces are
/// computed from the lines of the profile, a surface of revolution for each.</summary>
public class FamilyRevolutionTests
{
    private const double Millimetre = 1 / 304.8;
    private const long Radius = 100, Height = 101, TopRadius = 102, TopHeight = 103;

    private static RvtDocument Cone() =>
        RvtDocument.Open(TestFiles.FindRelative("families/RR_Cone_R100_H300.rfa"), new RvtReaderOptions());

    private static FamilyModel Model(FamilyRecords records)
    {
        var (model, refusal) = FamilyModelBuilder.Build(records);
        Assert.Null(refusal);
        return model!;
    }

    private static double[] Stored(FamilyModel model) => [.. model.Variables.Select(variable => variable.Stored)];

    private static double[] Solved(FamilyModel model, double radius, double height, double top = 0.5)
    {
        var solution = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Radius] = radius, [Height] = height, [TopRadius] = top });
        Assert.Null(solution.Refusal);
        return solution.Positions!;
    }

    private static List<GeoFace> Faces(FamilyModel model, double[] positions) =>
        FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), positions, _ => 0);

    private static double Area(GeoFace face) => RvtIO.Geometry.BrepMeasures.NetFaceArea(face) ?? 0;

    private const int RingSplitter = 71, RingSketch = 70, RingLine = 72;

    // A face splitter of one whole circle on a face of a revolution: a mark of a region of that face, which is not drawn. Its sketch
    // and the revolution it picks are all it refers to; where the file paints faces, one of the regions may be painted.
    private static FamilyRecords Ringed(string? unknown = null)
    {
        var cylinder = SyntheticRevolution.Cylinder();
        var circle = new FamilyArc([0, 0, 1], [1, 0, 0], [0, 1, 0], 0.5, 0, 2 * Math.PI);
        return cylinder with
        {
            Lines = [.. cylinder.Lines, new(RingLine, RingSketch, false, [0.5, 0, 1], [0.5, 0, 1], circle)],
            Referrers =
            [
                .. cylinder.Referrers,
                new(RingSplitter, "FaceSplitter", "FaceSplitter.m_sketchId", RingSketch),
                new(RingSplitter, "FaceSplitter", "Pick.ElemPick.m_elemId", 50),
                .. unknown == null ? [] : new[] { new FamilyReferrer(RingSplitter, "FaceSplitter", unknown, 50) },
            ],
        };
    }

    [Fact]
    public void ARingThatSplitsAFaceOfARevolutionIsNotDrawn()
    {
        var (model, refusal) = FamilyModelBuilder.Build(Ringed());

        Assert.Null(refusal?.Detail);
        Assert.Single(model!.Revolutions);
        // Nothing else of the splitter is read, and paint may be on one of the regions.
        var (_, other) = FamilyModelBuilder.Build(Ringed("FaceSplitter.m_other"));
        Assert.Equal("unrecognized-reference", other?.Code);
        var (_, painted) = FamilyModelBuilder.Build(Ringed() with { HasPaint = true });
        Assert.Equal("paint of the faces of a split combination", painted?.Detail);
    }

    // The area of a regular polygon of Facets sides inscribed in a circle.
    private static double Polygon(double radius) =>
        FamilyRevolutionBuilder.Facets * Math.Sin(2 * Math.PI / FamilyRevolutionBuilder.Facets) / 2 * radius * radius;

    // The cone of RR_Cone_R100_H300: the triangle (0, 0), (100 mm, 0), (0, 300 mm) in the plane of the sketch, turned about
    // its fourth line, the axis, which is the vertical through the origin.
    [SkippableFact]
    public void ARevolutionIsReadWithItsProfileItsAxisAndItsSweep()
    {
        var records = Cone().RawData.Family!.Records!;

        var revolution = Assert.Single(records.Revolutions!);
        Assert.Equal(2814, revolution.Id);
        Assert.Equal(2813, revolution.SketchId);
        Assert.Equal(2818, revolution.AxisLineId);
        Assert.Equal(0, revolution.StartAngle);
        Assert.Equal(2 * Math.PI, revolution.EndAngle, 1e-12);
        var loop = Assert.Single(revolution.Loops);
        Assert.Equal([2815, 2816, 2817], loop.Select(curve => curve.LineId));
        Assert.All(loop, curve => Assert.False(curve.Reversed));
        // The base is the one circle: the corner of the axis and the apex turn none.
        Assert.Equal([2815], revolution.CircleEdges!.Values);
        Assert.Empty(records.UnsupportedContent);
    }

    [SkippableFact]
    public void ARevolutionOfTheFileBuildsTheSolidItsSketchTurnsAtTheStoredPositions()
    {
        var model = Model(Cone().RawData.Family!.Records!);

        double radius = 100 * Millimetre, height = 300 * Millimetre;
        // The solid is inscribed in the cone: a pyramid of as many sides as the turn has facets.
        Assert.Equal(Polygon(radius) * height / 3, Volume(Faces(model, Stored(model))), 1e-9);
    }

    // Revit 2022 opened each family on 2026-12-02 and gave the volume of its revolution (the exact surfaces, not facets), in mm3:
    // the cones of radius 100 and height 300, and of radius 500 and height 1500. The solid built here has its facets inscribed in
    // the circle, so its volume is the exact one by the ratio of the area of the polygon to that of the circle.
    [SkippableTheory]
    [InlineData("families/RR_Cone_R100_H300.rfa", 3141592.7)]
    [InlineData("families/RR_Shape_cone.rfa", 392699081.7)]
    public void TheVolumeOfARevolutionAtTheStoredPositionsIsTheVolumeRevitGives(string file, double revitVolume)
    {
        var document = RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions());
        var model = Model(document.RawData.Family!.Records!);

        double facets = FamilyRevolutionBuilder.Facets;
        double polygonToCircle = facets * Math.Sin(2 * Math.PI / facets) / (2 * Math.PI);
        double cubicMillimetres = Volume(Faces(model, Stored(model))) / polygonToCircle / Math.Pow(Millimetre, 3);

        Assert.Equal(revitVolume, cubicMillimetres, 0.1);
    }

    [SkippableFact]
    public void TheFacesTheFileStoresForARevolutionAreTheSurfacesItTurns()
    {
        var document = Cone();
        var model = Model(document.RawData.Family!.Records!);
        var stored = document.RawData.Elements.Single(element => element.Id == 2814).Geometry!.Faces;

        var refusal = FamilySavedState.Check(model, new Dictionary<long, double>(), (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [2814] = stored });

        Assert.Null(refusal);
    }

    // Nothing sets the size of this cone, and no nearest shape is chosen for what the file does not hold.
    [SkippableFact]
    public void AConeWhoseSizeNothingHoldsIsRefusedAsUnderdetermined()
    {
        var computed = ElementMeshes.ComputeFamilyType(Cone(), 0);

        Assert.Null(computed.Elements);
        Assert.Equal("underdetermined", computed.Refusal!.Code);
    }

    [Fact]
    public void ACylinderBuildsToTheSolidItsProfileTurnsAtTheStoredPositions()
    {
        var model = Model(SyntheticRevolution.Cylinder());

        // A radius 1 and a height 2.
        Assert.Equal(Polygon(1) * 2, Volume(Faces(model, Stored(model))), 1e-9);
    }

    [Fact]
    public void ACylinderHasADiscAtEachEndAndASideAndNoFaceOnTheAxis()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var faces = new List<FamilyFaceKey>();

        FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), Stored(model), key =>
        {
            faces.Add(key);
            return 0;
        });

        // Lines 0 and 2 of the loop are the bottom and the top, 1 is the side, 3 lies on the axis.
        Assert.Equal(1 + FamilyRevolutionBuilder.Facets + 1, faces.Count);
        Assert.Equal(1, faces.Count(key => key.Segment == 0));
        Assert.Equal(FamilyRevolutionBuilder.Facets, faces.Count(key => key.Segment == 1));
        Assert.Equal(1, faces.Count(key => key.Segment == 2));
        Assert.DoesNotContain(faces, key => key.Segment == 3);
    }

    [Fact]
    public void EveryFaceOfARevolutionFacesOutOfTheSolid()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var positions = Stored(model);
        // The middle of the solid: the axis at half the height.
        double[] middle = [0, 0, 1];

        foreach (var face in Faces(model, positions))
        {
            var corner = face.OuterVertices![0];
            Assert.True(face.Normal.Zip(corner.Zip(middle, (c, m) => c - m), (n, d) => n * d).Sum() > 0,
                $"{string.Join(",", face.Normal)} at {string.Join(",", corner)}");
        }
    }

    [Fact]
    public void ACylinderFollowsItsRadiusAndItsHeight()
    {
        var model = Model(SyntheticRevolution.Cylinder());

        Assert.Equal(Polygon(2) * 3, Volume(Faces(model, Solved(model, 2, 3))), 1e-9);
    }

    [Fact]
    public void AConeFrustumFollowsItsTwoRadiiAndItsHeight()
    {
        var model = Model(SyntheticRevolution.Frustum());

        Assert.Equal(Polygon(1) * 2 / 3 + Polygon(0.5) * 2 / 3 + Math.Sqrt(Polygon(1) * Polygon(0.5)) * 2 / 3,
            Volume(Faces(model, Stored(model))), 1e-9);
        double bottom = Polygon(3), top = Polygon(1.5);
        Assert.Equal((bottom + top + Math.Sqrt(bottom * top)) * 4 / 3, Volume(Faces(model, Solved(model, 3, 4, 1.5))), 1e-9);
    }

    // A right angle between two sides of a profile is not modelled, and the constraint does not name the sides it holds: with two
    // slanted sides it may hold them, as in the profile of an extrusion, whether a label gives the slope (it would turn the other
    // side with the label in the types) or not. Such a sketch is refused. Without the right angle the sketch is read as before.
    [Theory]
    [InlineData(-1L, false, null)]
    [InlineData(-1L, true, "VarSketchLSegPerpToLSegConstrObj of sketch 40")]
    [InlineData(104L, false, null)]
    [InlineData(104L, true, "VarSketchLSegPerpToLSegConstrObj of sketch 40")]
    public void ARightAngleInAProfileWithASideWhoseSlopeALabelGivesIsRefused(long label, bool perpendicular, string? refused)
    {
        var (model, refusal) = FamilyModelBuilder.Build(SyntheticRevolution.SquareTopped(label, perpendicular));

        (string?, string?) expected = refused == null ? (null, null) : ("unrecognized-reference", refused);
        Assert.Equal(expected, (refusal?.Code, refusal?.Detail));
        // The label gives the slope of the side where the sketch is read.
        if (model != null) Assert.Equal(label != -1, model.Equations.Any(equation => equation.SlopeParameterId == label));
    }

    // A side square to a slanted one is slanted too: where only one side is slanted, the right angle is of sides along the axes,
    // which keep them, and the profile is computed as without it.
    [Fact]
    public void ARightAngleBesideTheOnlySlantedSideChangesNothing()
    {
        var frustum = SyntheticRevolution.Frustum();

        var model = Model(frustum with
        {
            Constraints = [.. frustum.Constraints, new FamilySketchConstraint(40, "VarSketchLSegPerpToLSegConstrObj")],
        });

        Assert.Equal(Solved(Model(frustum), 3, 4, 1.5), Solved(model, 3, 4, 1.5));
    }

    // The radius of the cylinder, 1, measured from the centre plane to a rim: the circle that the start of the curve 43 turns
    // at the top, or the end of the curve 41 at the bottom, which the edge tag 28 names, at the point of the profile the file
    // keeps.
    [Theory]
    [InlineData(43)]
    [InlineData(41)]
    public void ADimensionToACircleOfARevolutionHoldsItsRadius(int curve)
    {
        var model = Model(Rimmed(curve: curve));

        Assert.Equal(Polygon(1) * 2, Volume(Faces(model, Stored(model))), 1e-9);
        Assert.Equal(Polygon(3) * 2, Volume(Faces(model, Solved(model, 3, 2))), 1e-9);
    }

    // Only a whole turn was seen dimensioned to such a circle.
    [Fact]
    public void ADimensionToACircleOfAPartTurnIsRefused()
    {
        var rimmed = Rimmed();

        var (model, refusal) = FamilyModelBuilder.Build(rimmed with
        {
            Revolutions = [rimmed.Revolutions![0] with { EndAngle = Math.PI }],
        });

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
        Assert.Contains("reference of 20 to tag 28 of element 50", refusal.Detail);
    }

    // Only a tag of a circle, its sub tag 0, a point at an end of its curve on the side of the profile and a dimension in the
    // plane of the sketch say what is measured.
    [Theory]
    [InlineData(29, 0, 1, 0)]
    [InlineData(28, -1, 1, 0)]
    [InlineData(28, 0, -1, 0)]
    [InlineData(28, 0, 1, 1)]
    public void ADimensionToAnythingElseOfARevolutionIsRefused(int tag, int sub, int side, int axis)
    {
        var (model, refusal) = FamilyModelBuilder.Build(Rimmed(tag, sub, side, axis));

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
        Assert.Contains($"reference of 20 to tag {tag} of element 50", refusal.Detail);
    }

    private static FamilyRecords Rimmed(int tag = 28, int sub = 0, int side = 1, int axis = 0, int curve = 43)
    {
        var cylinder = SyntheticRevolution.Cylinder();
        return cylinder with
        {
            Planes = [.. cylinder.Planes.Where(plane => plane.ElementId != 2)],
            Dimensions =
            [
                .. cylinder.Dimensions.Where(dimension => dimension.Id is not (20 or 34)),
                SyntheticFamily.Linear(20, axis, 8, [(axis == 0 ? 1 : 3, 0, -1), (50, tag, sub)], [0], [Radius], [1]) with
                {
                    RefPoints = [[0, 0, 1], [side, 0, curve == 41 ? 0 : 2]],
                },
            ],
            Revolutions = [SyntheticRevolution.Turn() with { CircleEdges = new Dictionary<int, int> { [28] = curve } }],
        };
    }

    // A circle that relations hold, weakly too, stays held by them: the ends slide along it.
    [Fact]
    public void TheEndsOfAnArcWhoseCircleWeakRelationsHoldSlideAlongIt()
    {
        var bevelled = SyntheticRevolution.Bevelled();
        // An unlabelled, unlocked radius holds only what nothing else does.
        var model = Model(bevelled with { RadialDimensions = [bevelled.RadialDimensions![0] with { ParameterId = -1 }] });

        var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 2.2, [Height] = 2 });

        Assert.Null(solution.Refusal);
        var corners = Assert.Single(model.Revolutions).Loops[0];
        Assert.Equal(Math.Sqrt(1.41), solution.Positions![corners[2].Z], 1e-12);
        Assert.Equal(1.5, solution.Positions[corners[3].X], 1e-12);
    }
    // The top edge of a cylinder of radius 2 and height 2 rounded by an arc about (1, 1), of no whole quarters, that no dimension
    // of its own and no held angle holds. Each end is held half a foot off the side or the top, so both move alike with them:
    // Revit keeps such an arc as it is drawn.
    [Fact]
    public void AnArcThatNothingHoldsKeepsItsShapeAndGoesWithItsEnds()
    {
        var model = Model(Loose(endOfTop: 2));
        var positions = Solved(model, 3, 4);
        var arc = Assert.IsType<FamilyArcSegment>(Assert.Single(Assert.Single(model.Revolutions).Arcs!)[2]);

        // In the plane of the sketch the first direction of an arc is the height and the second the distance from the axis.
        Assert.Equal(3, positions[arc.CenterU], 1e-9);
        Assert.Equal(2, positions[arc.CenterV], 1e-9);
        Assert.Equal(Math.Sqrt(1.25), positions[arc.Radius], 1e-9);
    }

    // The end on the top held from the axis instead stays where it is when the radius grows: no circle of the drawn one's size
    // goes with both ends, and what Revit does then is not known.
    [Fact]
    public void AnArcThatNothingHoldsWhoseEndsMoveApartIsRefused()
    {
        var model = Model(Loose(endOfTop: 1));

        var refusal = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 3, [Height] = 2 }).Refusal;

        Assert.Equal("inconsistent", refusal?.Code);
    }

    private static FamilyRecords Loose(int endOfTop)
    {
        var rounded = SyntheticRevolution.Rounded(heldEnds: 0);
        var arc = new FamilyArc([1, 0, 1], [1, 0, 0], [0, 0, 1], Math.Sqrt(1.25), Math.Atan2(0.5, 1), Math.Atan2(1, 0.5));
        return rounded with
        {
            Lines = [.. rounded.Lines.Select(line => line.Id == 43 ? line with { Arc = arc } : line)],
            Constraints = [.. rounded.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj")],
            Dimensions =
            [
                .. rounded.Dimensions,
                SyntheticFamily.Linear(38, 2, 8, [(43, 0, 0), (5, 0, -1)], [1], [-1], [0.5]),
                SyntheticFamily.Linear(39, 0, 8, [(endOfTop, 0, -1), (43, 0, 1)], [1], [-1], [endOfTop == 2 ? 0.5 : 1.5]),
            ],
            RadialDimensions = [],
        };
    }
    // The cylinder whose loop has one corner no join makes (side 44 to bottom 41): each of the two ends is placed by its own
    // alignments, and the loop closes where they coincide.
    internal static FamilyRecords Unjoined() => SyntheticRevolution.Cylinder() with
    {
        Joints = [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0)],
        Dimensions =
        [
            .. SyntheticRevolution.Cylinder().Dimensions,
            SyntheticFamily.Alignment(35, 0, (1, 0, -1), (41, 0, 0)), SyntheticFamily.Alignment(36, 0, (1, 0, -1), (44, 0, 1)),
            SyntheticFamily.Alignment(37, 2, (4, 0, -1), (44, 0, 1)),
        ],
    };

    [Fact]
    public void ACornerNoJoinMakesIsClosedWhereTheTwoEndsCoincide()
    {
        var model = Model(Unjoined());
        var joined = Model(SyntheticRevolution.Cylinder());
        var gap = Assert.Single(Assert.Single(model.Revolutions).Gaps);

        foreach (var (radius, height) in new[] { (1.0, 2.0), (1.5, 3.0), (3.0, 0.5) })
        {
            var positions = Solved(model, radius, height);
            Assert.True(FamilyRevolutionBuilder.Holds(model.Revolutions[0], positions, Stored(model)));
            Assert.Equal(Faces(joined, Solved(joined, radius, height)).Sum(Area), Faces(model, positions).Sum(Area), 1e-9);
            // Moving one end off the other opens the loop: the type is no shape.
            var apart = (double[])positions.Clone();
            apart[gap.First.X] += 0.1;
            Assert.False(FamilyRevolutionBuilder.Holds(model.Revolutions[0], apart, Stored(model)));
        }
    }

    // Ends that are apart as saved are no closed loop: the file would be read as the shape it does not draw.
    [Fact]
    public void ACornerNoJoinMakesIsRefusedWhereTheEndsAreApartAsSaved()
    {
        var records = Unjoined().WithLine(41, line => line with { Start = [0.2, 0, 0] });

        var (model, refusal) = FamilyModelBuilder.Build(records);

        Assert.Null(model);
        Assert.Equal("unsupported-construct", refusal!.Code);
        Assert.Contains("profile of 50", refusal.Detail);
    }

    // The arc of Loose with its start held at its angle and not held up the side: the angle leaves the centre free along the side,
    // so the arc keeps its shape and moves with its ends, as one whose ends nothing holds does.
    [Fact]
    public void AnArcOfARevolutionWithOneEndHeldAtItsAngleKeepsItsShapeAndGoesWithItsEnds()
    {
        var model = Model(HalfHeld(endOfTop: 2));
        var positions = Solved(model, 3, 4);
        var arc = Assert.IsType<FamilyArcSegment>(Assert.Single(Assert.Single(model.Revolutions).Arcs!)[2]);

        Assert.Equal(3, positions[arc.CenterU], 1e-9);
        Assert.Equal(2, positions[arc.CenterV], 1e-9);
        Assert.Equal(Math.Sqrt(1.25), positions[arc.Radius], 1e-9);
    }

    // Where the ends move apart the arc keeps no shape that goes with both, and what Revit does then is not known.
    [Fact]
    public void AnArcOfARevolutionWithOneEndHeldWhoseEndsMoveApartIsRefused()
    {
        var model = Model(HalfHeld(endOfTop: 1));

        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 3, [Height] = 2 }).Refusal?.Code);
    }

    // Where the relations place both ends themselves, they and the angle give the arc, as before: it keeps no shape of its own.
    [Fact]
    public void AnArcOfARevolutionWithOneEndHeldWhoseEndsAreBothPlacedFollowsThem()
    {
        var model = Model(HalfHeld(endOfTop: 1) with { Dimensions = Loose(1).Dimensions });

        Assert.Equal([null, null, null], new[] { (2.0, 2.0), (2.5, 2.0), (2.0, 3.0) }.Select(type =>
            FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = type.Item1, [Height] = type.Item2 }).Refusal?.Code));
    }

    // A kept form whose places nothing else gives does not decide whether the relations of a rebuilt form place it: the arc
    // still follows its ends, and a type that resizes it is not refused for the free places of the kept form.
    [Fact]
    public void AnArcWhoseEndsAreBothPlacedFollowsThemBesideADisjointKeptExtrusion()
    {
        var model = Model(BothEndsPlacedWithKeptExtrusion());
        var values = new Dictionary<long, double> { [Radius] = 2.5, [Height] = 2 };

        Assert.Equal([53], model.Stored.Keys);
        Assert.DoesNotContain(model.Equations, equation => equation.KeepsShape && equation.SourceElementId == 43);
        Assert.Equal([null, null, null], new[] { (2.0, 2.0), (2.5, 2.0), (2.0, 3.0) }.Select(type =>
            FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = type.Item1, [Height] = type.Item2 },
                keepStored: true).Refusal?.Code));
        // The kept form still holds its stored places, and a type that does not hold them is refused as before.
        var solved = FamilySolver.Solve(model, values, keepStored: true);
        Assert.Null(solved.Refusal);
        Assert.All(model.Stored[53].Variables, variable => Assert.Equal(model.Variables[variable].Stored, solved.Positions![variable], 1e-9));
        Assert.Equal("underdetermined", FamilySolver.Solve(model, values).Refusal?.Code);
    }

    // The same family with a disjoint extrusion 53 kept as the file stores it: its side 148 is no straight line.
    private static FamilyRecords BothEndsPlacedWithKeptExtrusion()
    {
        const int form = 53, sketch = 145, bent = 148;
        var records = HalfHeld(endOfTop: 1) with { Dimensions = Loose(1).Dimensions };
        FamilySketchLine[] lines =
        [
            new(146, sketch, true, [5, 0, 0], [6, 0, 0]), new(147, sketch, true, [6, 0, 0], [6, 1, 0]),
            new(bent, sketch, false, [6, 1, 0], [5, 1, 0]), new(149, sketch, true, [5, 1, 0], [5, 0, 0]),
        ];
        var extrusion = new FamilyExtrusionRecord(form, sketch, 0, 1, [0, 0, 0], [0, 0, 1], new(4, 0, -1), [[0, 1, 2, 3]],
            new Dictionary<int, FamilyProfileCurve>
            {
                [0] = new(146, false), [1] = new(147, false), [2] = new(bent, false), [3] = new(149, false),
            },
            new Dictionary<int, int[]>(), new Dictionary<int, int[]>(), new Dictionary<int, int>());
        return records with
        {
            Lines = [.. records.Lines, .. lines],
            Joints = [.. records.Joints, new(146, 1, 147, 0), new(147, 1, 148, 0), new(148, 1, 149, 0), new(149, 1, 146, 0)],
            Constraints = [.. records.Constraints, new(sketch, "VarSketchPPConstrObj")],
            Extrusions = [.. records.Extrusions, extrusion],
            Referrers = [.. records.Referrers,
                new(form, "ExtrusionElem", "ExtrusionElemExtrusionHelper.ExtrusionHelper.m_sketchId", sketch),
                new(sketch, "VarSketch", "ElementIdIndexPairSet.ElementIdPlusIndex.m_elementId", 146)],
        };
    }

    internal static FamilyRecords HalfHeld(int endOfTop)
    {
        var loose = Loose(endOfTop);
        return loose with
        {
            // Nothing holds the start of the arc up the side now, only the angle there.
            Dimensions = [.. loose.Dimensions.Where(dimension => dimension.Id != 38)],
            Constraints = [.. loose.Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            ArcEndAngles = [new(40, 43, 0)],
        };
    }

    [Fact]
    public void ARevolutionWithoutItsSketchPlaneInTheWayOfItsAxisIsRefused()
    {
        foreach (var (records, detail) in new[]
        {
            (SyntheticRevolution.Cylinder() with { Revolutions = [SyntheticRevolution.Turn() with { EndAngle = 3 * Math.PI }] },
                "sweep of 50"),
            (SyntheticRevolution.Cylinder() with { Revolutions = [SyntheticRevolution.Turn() with { PlaneNormal = [1, 1, 0] }] },
                "sketch plane of 50"),
            (SyntheticRevolution.Cylinder() with { Revolutions = [SyntheticRevolution.Turn() with { PlaneOrigin = [0, 3, 0] }] },
                "axis of 50"),
            // An axis that runs out of the plane of the sketch.
            (SyntheticRevolution.Cylinder().WithLine(SyntheticRevolution.AxisLine, line => line with { End = [0, 1, 2] }),
                "axis of 50"),
            // One that leans in it is read, but nothing holds it at its slope here: its line is measured by a dimension along an axis.
            (SyntheticRevolution.Cylinder().WithLine(SyntheticRevolution.AxisLine, line => line with { End = [1, 0, 2] }),
                "line 45 measured by 31"),
        })
        {
            var (model, refusal) = FamilyModelBuilder.Build(records);

            Assert.Null(model);
            Assert.Equal("unsupported-construct", refusal!.Code);
            Assert.Contains(detail, refusal.Detail);
        }
    }

    [Fact]
    public void ACurvedLineOfTheProfileIsRefused()
    {
        var curved = SyntheticRevolution.Cylinder().WithLine(42, line => line with { IsStraight = false });

        var (model, refusal) = FamilyModelBuilder.Build(curved);

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachRevolutionFaceMustMatchItsOwnStyleWhenTheMaterialIsUnset(bool capsFirst)
    {
        var model = Model(SyntheticRevolution.Cylinder() with { Associations = [new(50, -1002107, 200)] });
        var values = new Dictionary<long, double> { [Radius] = 1, [Height] = 2, [200] = -1 };
        var faces = Faces(model, Stored(model)).OrderBy(face => (face.OuterVertices!.Count == 4) == capsFirst).ToList();
        foreach (var face in faces) face.RenderStyleId = 7;
        int Style(GeoFace face) => face.OuterVertices!.Count == 4 ? 7 : 9;
        RvtFamilyRefusal? Check() => FamilySavedState.Match(model, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = faces }, Style).Refusal;

        Assert.Equal("saved-state-mismatch", Check()?.Code);
        foreach (var face in faces) face.RenderStyleId = Style(face);
        Assert.Null(Check());
    }

    // In the document of a loaded family a face whose parameter holds no material may store any; its shape and a material
    // the parameter does choose are compared as elsewhere.
    [Theory]
    [InlineData(true, -1, 0, true)]
    [InlineData(false, -1, 0, false)]
    [InlineData(true, 7, 0, true)]
    [InlineData(true, 8, 0, false)]
    [InlineData(true, -1, 0.25, false)]
    public void ARevolvedFaceOfALoadedFamilyWithoutAMaterialMayStoreAny(bool loaded, int chosen, double moved, bool reproduced)
    {
        var model = Model(SyntheticRevolution.Cylinder() with { Associations = [new(50, -1002107, 200)] });
        var values = new Dictionary<long, double> { [Radius] = 1, [Height] = 2, [200] = chosen };
        var faces = Faces(model, Stored(model));
        foreach (var face in faces) face.RenderStyleId = 7;
        foreach (var corner in faces[0].OuterVertices!) corner[0] += moved;

        var refusal = FamilySavedState.Match(model, values, (_, _) => -1,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = faces }, loaded: loaded).Refusal;

        Assert.Equal(reproduced, refusal == null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FacetsOfOneRevolutionSurfaceMustShareTheirFallback(bool reverse)
    {
        var model = Model(SyntheticRevolution.Cylinder() with { Associations = [new(50, -1002107, 200)] });
        var values = new Dictionary<long, double> { [Radius] = 1, [Height] = 2, [200] = -1 };
        var faces = Faces(model, Stored(model));
        foreach (var face in faces) face.RenderStyleId = face.OuterVertices!.Count == 4 ? null : 7;
        var firstSide = faces.First(face => face.RenderStyleId == null);
        if (reverse) faces.Reverse();
        RvtFamilyRefusal? Check(Func<GeoFace, int> style) => FamilySavedState.Match(model, values, (_, _) => 0,
            new Dictionary<int, IReadOnlyList<GeoFace>> { [50] = faces }, style).Refusal;

        Assert.Equal("saved-state-mismatch", Check(face => face == firstSide ? 9 : 7)?.Code);
        Assert.Null(Check(face => face.RenderStyleId ?? 9));
    }

    [Fact]
    public void AMaterialAndAVisibilityParameterAreCarried()
    {
        var model = Model(SyntheticRevolution.Cylinder() with
        {
            Associations = [new(50, -1002107, 200), new(50, -1006205, 201)],
        });

        var revolution = Assert.Single(model.Revolutions);
        Assert.Equal((200L, 201L), (revolution.MaterialParameterId, revolution.VisibilityParameterId));
    }

    [Fact]
    public void ADimensionThatLeavesTheProfileOnBothSidesOfTheAxisIsDegenerate()
    {
        var model = Model(SyntheticRevolution.Frustum());
        var revolution = Assert.Single(model.Revolutions);

        // A top radius of -0.5 puts the top of the slanted line across the axis.
        double[] crossed = Solved(model, 1, 2, -0.5);

        Assert.False(FamilyRevolutionBuilder.Holds(revolution, crossed, Stored(model)));
        Assert.Equal("degenerate-geometry", FamilyContourChecks.Check(model, crossed, new Dictionary<long, double>())!.Code);
    }

    // A loop of corners (distance from the axis, position along it) in the plane of a sketch square to the second axis, about
    // the vertical through the origin.
    private static (FamilyRevolution Revolution, double[] Positions) Outline(params (double D, double V)[] corners)
    {
        var positions = new List<double> { 0, 0 };
        var vertices = new List<FamilyVertex>();
        foreach (var (d, v) in corners)
        {
            positions.Add(d);
            positions.Add(v);
            vertices.Add(new(positions.Count - 2, 1, positions.Count - 1));
        }
        return (new(7, [vertices], 2, 1, 0, 1, new Dictionary<FamilyFaceKey, int>(), null, null), [.. positions]);
    }

    [Theory]
    [InlineData(true, 0, 0, 1, 0, 1, 2, 0, 2)] // a rectangle against the axis
    [InlineData(true, 0, 0, 2, 0, 1, 3, 0, 3)] // a trapezoid with a slanted side
    [InlineData(true, 0, 0, -2, 0, -2, 1, 0, 1)] // a rectangle on the other side of the axis
    [InlineData(false, 1, 0, 2, 2, 2, 0, 1, 2)] // the sides cross
    [InlineData(false, 1, 0, 3, 0, 3, 2, 2, 0)] // a corner on a side that is no neighbour
    [InlineData(false, 1, 0, 1, 0, 1, 2, 2, 2)] // a side without a length
    [InlineData(false, -1, 0, 1, 0, 1, 2, -1, 2)] // on both sides of the axis
    [InlineData(false, 0, 0, 0, 1, 0, 2, 0, 3)] // on the axis
    public void AProfileHoldsOnlyAsASimpleOutlineOnOneSideOfTheAxis(bool holds, double d0, double v0, double d1, double v1,
        double d2, double v2, double d3, double v3)
    {
        var (revolution, positions) = Outline((d0, v0), (d1, v1), (d2, v2), (d3, v3));

        Assert.Equal(holds, FamilyRevolutionBuilder.Holds(revolution, positions, positions));
    }

    [Fact]
    public void TheStoredFacesOfARevolutionMatchWhateverWayTheFileCutsItsRoundSurfaces()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);

        // The discs as built, the side as a row of twice as many strips of radius 1 and height 0 to 2.
        var stored = Faces(model, positions).Where(face => face.OuterVertices!.Count != 4).ToList();
        for (int strip = 0; strip < 2 * FamilyRevolutionBuilder.Facets; strip++)
        {
            double[] Round(int step, double z) =>
                [Math.Cos(Math.PI * step / FamilyRevolutionBuilder.Facets), Math.Sin(Math.PI * step / FamilyRevolutionBuilder.Facets), z];
            double middle = Math.PI * (strip + 0.5) / FamilyRevolutionBuilder.Facets;
            stored.Add(new(new double[3], [Math.Cos(middle), Math.Sin(middle), 0])
            {
                OuterVertices = [Round(strip, 0), Round(strip + 1, 0), Round(strip + 1, 2), Round(strip, 2)],
            });
        }

        var matched = FamilyRevolutionBuilder.Match(revolution, positions, stored);

        Assert.NotNull(matched);
        Assert.Equal(3, matched!.Count);
    }

    // A corner of the circle of a radius about the vertical through the origin, at an angle in degrees and a height.
    private static double[] OnCircle(double radius, double degrees, double z) =>
        [radius * Math.Cos(degrees * Math.PI / 180), radius * Math.Sin(degrees * Math.PI / 180), z];

    private static double[] Halfway(double[] a, double[] b) => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];

    private static GeoFace Face(params double[][] corners) => new(new double[3], [0, 0, 1]) { OuterVertices = [.. corners] };

    // A circle as the file stores it, an octagon: its corners at every 45 degrees.
    private static IEnumerable<double[]> Octagon(double radius, double z) => Enumerable.Range(0, 8).Select(step => OnCircle(radius, 45 * step, z));

    // The side between two heights as eight strips; where a strip meets a circle, its corners hold the middle of the chord too, as
    // the sections of the mesh of Revit meet there.
    private static IEnumerable<GeoFace> Strips(double radius, double from, double to) =>
        Enumerable.Range(0, 8).Select(step =>
        {
            double[] a = OnCircle(radius, 45 * step, from), b = OnCircle(radius, 45 * (step + 1), from);
            double[] c = OnCircle(radius, 45 * (step + 1), to), d = OnCircle(radius, 45 * step, to);
            return Face(a, Halfway(a, b), b, c, Halfway(c, d), d);
        });

    // Revit cuts a circle into the sections of a polygon inscribed in it: a corner of a face is on the circle or on a chord between
    // two neighbouring corners of the circle, inside it.
    [Fact]
    public void ACornerOnAChordBetweenTwoNeighbouringCornersOfItsCircleMatches()
    {
        var (revolution, positions) = Outline((0, 0), (1, 0), (1, 2), (0, 2));
        List<GeoFace> stored = [Face([.. Octagon(1, 0)]), Face([.. Octagon(1, 2)]), .. Strips(1, 0, 2)];

        var matched = FamilyRevolutionBuilder.Match(revolution, positions, stored);

        Assert.NotNull(matched);
        Assert.Equal(3, matched!.Count);
    }

    private static double[] Along(double[] a, double[] b, double fraction) =>
        [a[0] + fraction * (b[0] - a[0]), a[1] + fraction * (b[1] - a[1]), a[2] + fraction * (b[2] - a[2])];

    // What the file stores of the cylinder when it cuts the corner of the octagon at 90 degrees away (as the rim of the valve): no
    // corner there, two on the sides that meet at it, on the way to a corner that is stored nowhere. Irregular: the corners of the
    // bottom circle are at 0, 45, 135, 180, 240 and 300 degrees, gaps of 45, 90, 45, 60, 60 and 60: a step of 45 degrees and no
    // regular polygon.
    private static List<GeoFace> WithTheCornerAtNinetyCutAway(double fraction = 0.93, bool irregular = false)
    {
        double[] Side(double from, double z) => Along(OnCircle(1, from, z), OnCircle(1, 90, z), fraction);
        GeoFace Cap(double z) => Face([.. (irregular && z == 0 ? new[] { 0.0, 45, 135, 180, 240, 300 } : new[] { 0.0, 45, 135, 180, 225, 270, 315 })
            .Select(angle => OnCircle(1, angle, z)), Side(45, z), Side(135, z)]);
        return
        [
            Cap(0), Cap(2),
            .. Strips(1, 0, 2).Where((_, step) => irregular ? step is 0 or 3 : step != 1 && step != 2),
            Face(OnCircle(1, 45, 0), Side(45, 0), Side(45, 2), OnCircle(1, 45, 2)),
            Face(Side(135, 0), OnCircle(1, 135, 0), OnCircle(1, 135, 2), Side(135, 2)),
        ];
    }

    // The sections the file cuts a circle into are those of a regular polygon: a corner the file leaves out, where another form
    // trims it away, is a corner of that polygon all the same, and the corners left on the two sides that meet there are on them.
    [Fact]
    public void ACornerOnAChordToACornerTheFileCutAwayMatches()
    {
        var (revolution, positions) = Outline((0, 0), (1, 0), (1, 2), (0, 2));

        var matched = FamilyRevolutionBuilder.Match(revolution, positions, WithTheCornerAtNinetyCutAway());

        Assert.NotNull(matched);
        Assert.Equal(3, matched!.Count);
    }

    [Theory]
    [InlineData("pushed in towards the axis")]
    [InlineData("an irregular polygon")]
    public void ACornerOnNoChordToACornerTheFileCutAwayDoesNotMatch(string change)
    {
        var (revolution, positions) = Outline((0, 0), (1, 0), (1, 2), (0, 2));
        Assert.NotNull(FamilyRevolutionBuilder.Match(revolution, positions, WithTheCornerAtNinetyCutAway()));

        // The same corners with one off the side (a corner of a face of the side: a point of the disc is on the disc wherever it is),
        // or corners of the circle that are not those of a regular polygon.
        var stored = WithTheCornerAtNinetyCutAway(irregular: change == "an irregular polygon");
        if (change == "pushed in towards the axis")
        {
            var corner = stored[^2].OuterVertices![1];
            stored[^2].OuterVertices![1] = [corner[0], corner[1] - 0.05, corner[2]];
        }

        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, stored));
    }

    // The same on a ring, whose face holds the chords of the circle it meets the inner cylinder at.
    [Fact]
    public void ACornerOnAChordOfTheInnerCircleOfARingMatches()
    {
        var (revolution, positions) = Outline((1, 0), (2, 0), (2, 1), (1, 1));
        GeoFace Ring(double z) => Face([.. Octagon(2, z), .. Octagon(1, z), .. Enumerable.Range(0, 8).Select(step =>
            Halfway(OnCircle(1, 45 * step, z), OnCircle(1, 45 * (step + 1), z)))]);
        List<GeoFace> stored = [Ring(0), Ring(1), .. Strips(2, 0, 1), .. Strips(1, 0, 1)];

        var matched = FamilyRevolutionBuilder.Match(revolution, positions, stored);

        Assert.NotNull(matched);
        Assert.Equal(4, matched!.Count);
    }

    [Theory]
    [InlineData("inside the circle, off every chord")]
    [InlineData("on a chord that passes a corner of the circle")]
    public void ACornerInsideItsCircleThatIsOnNoChordBetweenNeighboursDoesNotMatch(string change)
    {
        var (revolution, positions) = Outline((0, 0), (1, 0), (1, 2), (0, 2));
        var strips = Strips(1, 0, 2).ToList();
        List<GeoFace> stored = [Face([.. Octagon(1, 0)]), Face([.. Octagon(1, 2)]), .. strips];
        Assert.NotNull(FamilyRevolutionBuilder.Match(revolution, positions, stored));

        switch (change)
        {
            // The middle of the chord pushed in towards the axis, off the chord.
            case "inside the circle, off every chord": strips[0].OuterVertices![1] = OnCircle(0.8, 22.5, 0); break;
            // A corner of the circle between the ends of the chord: the neighbours are not those two.
            case "on a chord that passes a corner of the circle": stored[0].OuterVertices!.Add(OnCircle(1, 20, 0)); break;
        }

        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, stored));
    }

    // Corners that do not go round the axis (here three, a quarter turn apart, over half of it) are no polygon inscribed in the
    // circle: the chord between two of them says nothing of the surface.
    [Fact]
    public void ACornerOnAChordOfCornersThatDoNotGoRoundTheAxisDoesNotMatch()
    {
        var (revolution, positions) = Outline((0, 0), (1, 0), (1, 2), (0, 2));
        List<GeoFace> FacesWith(bool chord) =>
        [
            Face(OnCircle(1, 0, 0), OnCircle(1, 90, 0), OnCircle(1, 180, 0), OnCircle(0, 0, 0)),
            Face([.. Octagon(1, 2)]),
            Face([OnCircle(1, 0, 0), .. chord ? [Halfway(OnCircle(1, 0, 0), OnCircle(1, 90, 0))] : Array.Empty<double[]>(),
                OnCircle(1, 90, 0), OnCircle(1, 180, 0), OnCircle(1, 180, 2), OnCircle(1, 0, 2)]),
        ];

        Assert.NotNull(FamilyRevolutionBuilder.Match(revolution, positions, FacesWith(false)));
        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, FacesWith(true)));
    }

    [Theory]
    [InlineData("vertex off the surface")]
    [InlineData("surface without faces")]
    [InlineData("circle not reached")]
    [InlineData("material of a surface")]
    [InlineData("face of no surface")]
    public void StoredFacesThatAreNotTheSurfacesOfTheRevolutionDoNotMatch(string change)
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);
        var stored = Faces(model, positions);
        var side = stored.Where(face => face.OuterVertices!.Count == 4).ToList();
        // The unchanged faces are the surfaces: what follows is a change that no longer is.
        Assert.NotNull(FamilyRevolutionBuilder.Match(revolution, positions, stored));

        switch (change)
        {
            case "vertex off the surface": side[0].OuterVertices![0][0] += 0.01; break;
            case "surface without faces": stored.RemoveAll(side.Contains); break;
            // The faces of the side stop half way up: the circle at the top of the side is reached by none.
            case "circle not reached":
                foreach (var corner in side.SelectMany(face => face.OuterVertices!).Where(corner => corner[2] > 1)) corner[2] = 1;
                break;
            case "material of a surface": side[1].RenderStyleId = 7; break;
            case "face of no surface":
                stored.Add(new(new double[3], [0, 0, 1])
                {
                    OuterVertices = [[0, 0, 5], [1, 0, 5], [1, 1, 5]],
                });
                break;
        }

        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, stored));
    }

    // The cone sample stores the facets of one half of its side facing into the solid, the other half facing out: the way a
    // stored face faces says nothing about the surface it is on.
    [Fact]
    public void AStoredFaceOfTheSideMatchesWhicheverWayItFaces()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var stored = Faces(model, Stored(model));
        foreach (var side in stored.Where(face => face.OuterVertices!.Count == 4).Where((_, index) => index % 2 == 0))
            side.Normal = [.. side.Normal.Select(component => -component)];

        Assert.NotNull(FamilyRevolutionBuilder.Match(Assert.Single(model.Revolutions), Stored(model), stored));
    }

    // The file stores the caps of a circle facing inward, so a disc or a ring is a face of its surface whichever way it faces.
    [Fact]
    public void AFlatStoredFaceMatchesWhicheverWayItFaces()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var stored = Faces(model, Stored(model));
        foreach (var disc in stored.Where(face => face.OuterVertices!.Count != 4))
            disc.Normal = [.. disc.Normal.Select(component => -component)];

        Assert.NotNull(FamilyRevolutionBuilder.Match(Assert.Single(model.Revolutions), Stored(model), stored));
    }

    // A face whose corners lie on two surfaces is a face of neither: two rings at one height that overlap.
    [Fact]
    public void AFaceThatFitsTwoSurfacesDoesNotMatch()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);
        var loops = revolution.Loops.Concat(revolution.Loops).ToList();
        var doubled = revolution with { Loops = loops };
        var stored = Faces(model, positions);

        Assert.Null(FamilyRevolutionBuilder.Match(doubled, positions, stored));
    }

    // The material a parameter gives is the material of every stored face of the revolution.
    [Fact]
    public void TheStoredFacesOfARevolutionTakeTheMaterialOfItsParameter()
    {
        var model = Model(SyntheticRevolution.Cylinder());
        var revolution = Assert.Single(model.Revolutions);
        var positions = Stored(model);
        var stored = FamilyRevolutionBuilder.Faces(revolution, positions, _ => 7);

        Assert.NotNull(FamilyRevolutionBuilder.Match(revolution, positions, stored, 7));
        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, stored, 8));
        Assert.Null(FamilyRevolutionBuilder.Match(revolution, positions, Faces(model, positions), 7));
    }

    // Whatever else refers to the plane a revolution is drawn on is a relation that is read or one that moves nothing.
    [Fact]
    public void ARecordOfAnUnknownClassThatRefersToTheSketchPlaneOfARevolutionIsRefused()
    {
        var records = SyntheticRevolution.Cylinder();

        var (model, refusal) = FamilyModelBuilder.Build(records.Add(new FamilyReferrer(99, "SomeUnreadClass", "X.m_id", 3)));

        Assert.Null(model);
        Assert.Equal("unrecognized-reference", refusal!.Code);
    }

    // The volume of the solid a profile of straight pieces turns into, its circles cut into the facets of the file: that of the
    // circles by the ratio of the area of the polygon to the circle.
    private static double Turned(params (double R, double Z)[] side)
    {
        double ratio = Polygon(1) / Math.PI;
        return Enumerable.Range(0, side.Length - 1).Sum(i => Math.PI * (side[i + 1].Z - side[i].Z)
            * (side[i].R * side[i].R + side[i].R * side[i + 1].R + side[i + 1].R * side[i + 1].R) / 3) * ratio;
    }

    // The side of the rounded cylinder of the radius R, the height H and the rounding r, the arc cut into equal pieces.
    private static (double R, double Z)[] RoundedSide(double radius, double height, double rounding, int pieces) =>
    [
        (radius, 0),
        .. Enumerable.Range(0, pieces + 1).Select(i => Math.PI / 2 * i / pieces)
            .Select(angle => (radius - rounding + rounding * Math.Cos(angle), height - rounding + rounding * Math.Sin(angle))),
    ];

    private static double[] Rounded(FamilyModel model, double radius, double height, double rounding) =>
        Solved(model, radius, height, rounding);

    // Of the eighteen facets of a turn an arc of a quarter has five along the profile.
    [Fact]
    public void ARevolutionWithAnArcInItsProfileFollowsItsRadiiAndItsHeight()
    {
        var model = Model(SyntheticRevolution.Rounded());

        Assert.Equal(Turned(RoundedSide(2, 2, 0.5, 5)), Volume(Faces(model, Stored(model))), 1e-9);
        Assert.Equal(Turned(RoundedSide(3, 4, 1, 5)), Volume(Faces(model, Rounded(model, 3, 4, 1))), 1e-9);
    }

    // Cut as fine along the profile as about the axis, the facets of the two multiply: the arc is cut at the angle an arc of a
    // surface of the file is left uncut at, 6 degrees, 15 facets for its quarter.
    [Fact]
    public void AnArcOfAProfileIsCutAtTheAngleOfASurfaceOfTheFileWhenShown()
    {
        var model = Model(SyntheticRevolution.Rounded());

        var faces = FamilyRevolutionBuilder.Faces(Assert.Single(model.Revolutions), Stored(model), _ => 0, 720);

        // The corners along the arc of radius 0.5 about (1.5, 1.5) in radius and height.
        var along = faces.SelectMany(face => face.OuterVertices!)
            .Select(p => (R: Math.Round(Math.Sqrt(p[0] * p[0] + p[1] * p[1]), 9), Z: Math.Round(p[2], 9)))
            .Where(p => p.R >= 1.5 && p.Z >= 1.5 && Math.Abs(Math.Sqrt(Math.Pow(p.R - 1.5, 2) + Math.Pow(p.Z - 1.5, 2)) - 0.5) < 1e-6)
            .Distinct();
        Assert.Equal(16, along.Count());
        // The exact solid: a cylinder of radius 2 up to 1.5, and above it the turned quarter of a circle of radius 0.5.
        double exact = Math.PI * (4 * 1.5 + 1.5 * 1.5 * 0.5 + 2 * 1.5 * Math.PI * 0.25 / 4 + 2 * 0.125 / 3);
        Assert.Equal(exact, Volume(faces), exact * 2e-4);
    }

    [Fact]
    public void ARadiusAsLargeAsTheHeightIsDegenerate()
    {
        var model = Model(SyntheticRevolution.Rounded());
        var revolution = Assert.Single(model.Revolutions);

        Assert.True(FamilyRevolutionBuilder.Holds(revolution, Rounded(model, 2, 2, 1), Stored(model)));
        Assert.False(FamilyRevolutionBuilder.Holds(revolution, Rounded(model, 2, 2, 2), Stored(model)));
        Assert.False(FamilyRevolutionBuilder.Holds(revolution, Rounded(model, 2, 2, 0), Stored(model)));
    }

    // The file cuts the arc as it likes along the profile, so the stored faces are held to the surface, not to the pieces.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void TheStoredFacesOfAnArcAreOnItsSurfaceHoweverTheFileCutsIt(int pieces)
    {
        var model = Model(SyntheticRevolution.Rounded());
        var revolution = Assert.Single(model.Revolutions);
        var cut = revolution with
        {
            Arcs = [.. revolution.Arcs!.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc => arc is { } one
                ? one with { Facets = pieces } : (FamilyArcSegment?)null)])],
        };
        var stored = FamilyRevolutionBuilder.Faces(cut, Stored(model), _ => 0);

        var matched = FamilyRevolutionBuilder.Match(revolution, Stored(model), stored);

        // The bottom, the side, the arc and the top; the line on the axis makes none.
        Assert.Equal([0, 1, 2, 3], matched!.Keys.Select(key => key.Segment).Order());
    }

    // Faces of an arc of another radius between the same two ends of the straight lines are on no surface of the revolution.
    [Fact]
    public void TheStoredFacesOfAnotherArcDoNotMatch()
    {
        var model = Model(SyntheticRevolution.Rounded());
        var revolution = Assert.Single(model.Revolutions);
        var other = FamilyRevolutionBuilder.Faces(revolution, Rounded(model, 2, 2, 0.75), _ => 0);

        Assert.Null(FamilyRevolutionBuilder.Match(revolution, Stored(model), other));
    }

    // A bevel of no whole quarters whose ends the sketch holds at no angle ends where the side and the top meet its circle,
    // wherever the radius, the height and its own radius put them; a circle that misses the side cannot.
    [Theory]
    [InlineData(2, 2, 2.5, null, 1.5, 1.5)]
    [InlineData(2, 2, 2.6, null, 1.661324772583615, 1.661324772583615)] // √2.76
    [InlineData(2, 2.2, 2.5, null, 1.5, 1.1874342087037917)] // √1.41
    [InlineData(2, 2, 1.9, "inconsistent", 0, 0)]
    [InlineData(2, 2, 2, "degenerate-geometry", 0, 0)] // it would end on the corner of the bottom
    [InlineData(2, 1.4, 2.5, "degenerate-geometry", 0, 0)] // it would turn almost round from the side to the top
    public void ABevelOfAnyTurnEndsWhereTheSideAndTheTopMeetItsCircle(double radius, double height, double bevel, string? code,
        double side, double top)
    {
        var model = Model(SyntheticRevolution.Bevelled());
        var values = new Dictionary<long, double> { [Radius] = radius, [Height] = height, [TopRadius] = bevel };
        var solution = FamilySolver.Solve(model, values);

        Assert.Equal(0, Assert.Single(model.Revolutions).Arcs![0][2]!.Value.Quarters);
        Assert.Equal(code, solution.Refusal?.Code ?? FamilyContourChecks.Check(model, solution.Positions!, values)?.Code);
        if (code != null) return;
        // The arc runs from the corner 2, on the side, to the corner 3, on the top.
        var corners = Assert.Single(model.Revolutions).Loops[0];
        Assert.Equal(side, solution.Positions![corners[2].Z], 1e-12);
        Assert.Equal(top, solution.Positions[corners[3].X], 1e-12);
    }

    // The arc of a profile that turns no whole quarters turns into the surface between its ends; what another radius turns is on
    // no surface of the revolution.
    [Fact]
    public void TheStoredFacesOfAnArcOfAnyTurnAreOnItsSurface()
    {
        var model = SyntheticRevolution.Domed();
        var revolution = Assert.Single(model.Revolutions);
        var wider = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 1.5 }).Positions!;

        var matched = FamilyRevolutionBuilder.Match(revolution, Stored(model), Faces(model, Stored(model)));

        Assert.Equal([0, 1, 2], matched!.Keys.Select(key => key.Segment).Order());
        Assert.Null(FamilyRevolutionBuilder.Match(revolution, Stored(model), Faces(model, wider)));
        // Wider, it reaches up to 0.9 and out to 1.875 at the bottom.
        Assert.Equal(0.5 + Math.Sqrt(2.25 - 0.36), wider[3], 1e-12);
        Assert.Equal(0.9, wider[6], 1e-12);
    }

    // The axis of a revolution may lean from the axis of the plane of its sketch: its solid is the upright one turned about the
    // start of the axis by the lean, and what is stored on its surfaces is matched in the turned frame.
    [Fact]
    public void ARevolutionAboutALeaningAxisIsTheUprightOneTurnedAboutTheStartOfTheAxis()
    {
        const double lean = 0.6;
        var upright = SyntheticRevolution.Leaning(0);
        var leaning = SyntheticRevolution.Leaning(lean);
        var (flat, tilted) = (Assert.Single(upright.Revolutions), Assert.Single(leaning.Revolutions));

        var straight = FamilyRevolutionBuilder.Faces(flat, Stored(upright), _ => 0);
        var turned = FamilyRevolutionBuilder.Faces(tilted, Stored(leaning), _ => 0);

        Assert.Equal(straight.Count, turned.Count);
        double[] Turn(double[] p) => [p[0] * Math.Cos(lean) + p[2] * Math.Sin(lean), p[1], -p[0] * Math.Sin(lean) + p[2] * Math.Cos(lean)];
        foreach (var (before, after) in straight.Zip(turned))
        {
            Assert.Equal(before.OuterVertices!.Select(Turn), after.OuterVertices!, new CornerComparer());
            Assert.Equal(Turn(before.Normal), after.Normal, new CornerComparer());
        }
        Assert.Equal(Volume(straight), Volume(turned), 1e-9);
        // The turned faces are the surfaces of the leaning revolution, and the upright ones are not.
        Assert.Equal(3, FamilyRevolutionBuilder.Match(tilted, Stored(leaning), turned)!.Count);
        Assert.Null(FamilyRevolutionBuilder.Match(tilted, Stored(leaning), straight));
        Assert.True(FamilyRevolutionBuilder.Holds(tilted, Stored(leaning), Stored(leaning)));
    }

    private sealed class CornerComparer : IEqualityComparer<double[]>
    {
        public bool Equals(double[]? a, double[]? b) => a != null && b != null && a.Zip(b).All(pair => Math.Abs(pair.First - pair.Second) <= 1e-12);

        public int GetHashCode(double[] value) => 0;
    }

    // An end the sketch holds at no angle leaves the arc anywhere the solver of Revit puts it once something moves: it is
    // where the file has it, and a type that would move it is refused.
    [Fact]
    public void AnArcWithAnUnheldEndStaysAsTheFileDrawsItAndRefusesATypeThatMovesIt()
    {
        var model = Model(SyntheticRevolution.Rounded(heldEnds: 1));

        Assert.Equal(Turned(RoundedSide(2, 2, 0.5, 5)), Volume(Faces(model, Rounded(model, 2, 2, 0.5))), 1e-9);
        var codes = new[] { (3.0, 2.0, 0.5), (2, 3, 0.5), (2, 2, 0.75) }.Select(type => FamilySolver.Solve(model,
            new Dictionary<long, double> { [Radius] = type.Item1, [Height] = type.Item2, [TopRadius] = type.Item3 }).Refusal?.Code);
        Assert.Equal(["inconsistent", "inconsistent", "inconsistent"], codes);
    }

    // Where the other relations place a held end and the radius, the arc follows them and the line its free end is joined to must
    // meet it there: a type whose numbers put that end elsewhere is refused as inconsistent, not held as drawn.
    [Fact]
    public void AnArcWhoseCentreTheOtherRelationsPlaceFollowsThemAndTheFreeEndMustFit()
    {
        var records = SyntheticRevolution.Rounded(heldEnds: 1);
        // The held end stands the length TopHeight above the level.
        var model = Model(records with
        {
            Dimensions = [.. records.Dimensions, SyntheticFamily.Linear(25, 2, 8, [(4, 0, -1), (43, 0, 0)], [0], [TopHeight], [1.5])],
        });
        double Solid(double top, double rise) => FamilySolver.Solve(model,
            new Dictionary<long, double> { [Radius] = 2, [Height] = 2, [TopRadius] = top, [TopHeight] = rise }) is { Refusal: null } found
                ? Volume(Faces(model, found.Positions!)) : double.NaN;

        Assert.Equal(Turned(RoundedSide(2, 2, 0.5, 5)), Solid(0.5, 1.5), 1e-9);
        Assert.Equal(Turned(RoundedSide(2, 2, 0.75, 5)), Solid(0.75, 1.25), 1e-9);
        var refusal = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Radius] = 2, [Height] = 2, [TopRadius] = 0.75, [TopHeight] = 1.5 }).Refusal;
        Assert.Equal("inconsistent", refusal?.Code);
    }

    // Where locked alignments hold the centre on planes that something else places, the arc goes with them in the shape it is
    // drawn, as Revit 2022 moved it in every type of a family exported from it.
    [Fact]
    public void AnArcWithUnheldEndsMovesWithThePlanesItsCentreIsAlignedTo()
    {
        var model = Model(Centred(placed: true));

        Assert.Equal(Turned(RoundedSide(3, 4, 0.5, 5)), Volume(Faces(model, Solved(model, 3, 4))), 1e-9);
    }

    // An arc that no radial dimension sizes and the sketch holds at no angle, whose ends the other relations place (a locked length
    // puts the end on the top line a fixed way from the axis), follows its ends: its radius is what they leave, as Revit moved such
    // an arc with its ends in every type of a family exported from it. Sized (the tests above) or with its centre aligned to a plane
    // (the tests below), it stays as drawn.
    [Fact]
    public void AnArcNothingSizesFollowsTheEndsTheOtherRelationsPlace()
    {
        var rounded = SyntheticRevolution.Rounded(heldEnds: 0);
        var model = Model(rounded with
        {
            RadialDimensions = [],
            Dimensions = [.. rounded.Dimensions, SyntheticFamily.Linear(40, 0, 8, [(1, 0, -1), (44, 0, 0)], [FamilyRules.LockedSegmentFlag], [-1], [1.5])],
        });

        Assert.Equal(Turned(RoundedSide(2, 2, 0.5, 5)), Volume(Faces(model, Solved(model, 2, 2))), 1e-9);
        Assert.Equal(Turned(RoundedSide(3, 4, 1.5, 5)), Volume(Faces(model, Solved(model, 3, 4))), 1e-9);
    }

    // An unlocked dimension holds nothing in Revit: it cannot be what makes an arc follow its ends.
    [Fact]
    public void AnArcThatOnlyAnUnlockedDimensionPlacesDoesNotFollowIt()
    {
        var rounded = SyntheticRevolution.Rounded(heldEnds: 0);
        var model = Model(rounded with
        {
            RadialDimensions = [],
            Dimensions = [.. rounded.Dimensions, SyntheticFamily.Linear(40, 0, 8, [(1, 0, -1), (44, 0, 0)], [FamilyRules.UnlockedSegmentFlag], [-1], [1.5])],
        });

        var solved = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 3, [Height] = 4, [TopRadius] = 0.5 });
        Assert.True(solved.Refusal != null || Math.Abs(Volume(Faces(model, solved.Positions!)) - Turned(RoundedSide(3, 4, 1.5, 5))) > 1e-6, "arc followed an unlocked dimension");
    }

    // Planes that only the arc would place could stay as well, the arc taking another shape: which Revit does is not known.
    [Fact]
    public void AnArcDoesNotMoveThePlanesThatNothingElsePlaces()
    {
        var model = Model(Centred(placed: false));

        var refusal = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Radius] = 3, [Height] = 4, [TopRadius] = 0.5 }).Refusal;

        Assert.Equal("inconsistent", refusal?.Code);
    }

    // The top of the side hangs from the plane 5 and from the end of the arc: where nothing else places that plane, the arc
    // would, though Revit could as well leave it and change the arc.
    [Fact]
    public void AnArcDoesNotCarryAPlaneThatNothingElsePlaces()
    {
        var records = Centred(placed: true);
        var model = Model(records with
        {
            Dimensions =
            [
                .. records.Dimensions.Where(dimension => dimension.Id is not (21 or 23)),
                SyntheticFamily.Linear(23, 2, 8, [(4, 0, -1), (8, 0, -1)], [0], [Height], [1.5]),
            ],
        });

        var refusal = FamilySolver.Solve(model,
            new Dictionary<long, double> { [Radius] = 2, [Height] = 2.5, [TopRadius] = 0.5 }).Refusal;

        Assert.Equal("inconsistent", refusal?.Code);
    }

    // The planes 7 and 8 are where the centre of the arc is drawn, a half foot off the side and the top: placed there by a
    // locked length each, or by nothing.
    private static FamilyRecords Centred(bool placed)
    {
        var rounded = SyntheticRevolution.Rounded(heldEnds: 0);
        return rounded with
        {
            Planes = [.. rounded.Planes, new(7, "RefPlane", 12, [1.5, 0, 0], [1, 0, 0]), new(8, "RefPlane", 12, [0, 0, 1.5], [0, 0, 1])],
            Dimensions =
            [
                .. rounded.Dimensions,
                .. placed
                    ? new[]
                    {
                        SyntheticFamily.Linear(22, 0, 12, [(7, 0, -1), (2, 0, -1)], [1], [-1], [0.5]),
                        SyntheticFamily.Linear(23, 2, 12, [(8, 0, -1), (5, 0, -1)], [1], [-1], [0.5]),
                    }
                    : [],
                SyntheticFamily.Alignment(37, 0, (7, 0, -1), (43, 1, -1)), SyntheticFamily.Alignment(38, 2, (8, 0, -1), (43, 1, -1)),
            ],
            RadialDimensions = [],
        };
    }

    // The side of a ball of the radius R about the origin: the half of its circle, a quarter cut into five pieces.
    private static (double R, double Z)[] BallSide(double radius) =>
    [
        .. Enumerable.Range(0, 11).Select(i => -Math.PI / 2 + Math.PI * i / 10)
            .Select(angle => (Math.Max(0, radius * Math.Cos(angle)), radius * Math.Sin(angle))),
    ];

    // The line that closes the half of a circle lies on the axis through its centre, so where the sketch holds one end of the arc
    // at its angle the other is the other place where that line meets the circle, whatever the radius: the arc keeps its centre
    // and its ends follow its radius, as Revit's ball does for every diameter of a family.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AHalfCircleClosedByTheLineOnTheAxisFollowsItsLabelledDiameterWhenOneEndIsHeld(int held)
    {
        var model = Model(SyntheticRevolution.Ball([held]));

        Assert.Equal(Turned(BallSide(1)), Volume(Faces(model, Stored(model))), 1e-9);
        foreach (double diameter in new[] { 1.5, 4 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = diameter });

            Assert.Null(solution.Refusal);
            Assert.Equal(Turned(BallSide(diameter / 2)), Volume(Faces(model, solution.Positions!)), 1e-9);
        }
    }

    // Where the line is not joined to an end of the arc nothing says the free end is opposite the held one: the arc does not follow
    // its label, whichever end is left unjoined.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AHalfCircleWhoseEndTheLineDoesNotJoinDoesNotFollowItsLabelledDiameter(int unjoinedArcEnd)
    {
        var records = SyntheticRevolution.Ball();
        var unjoined = records with
        {
            Joints = [.. records.Joints.Where(joint => (joint.LineId == 43 ? joint.End : joint.OtherEnd) != unjoinedArcEnd)],
        };
        var model = Model(unjoined);

        Assert.NotNull(FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 4 }).Refusal);
    }

    // Neither end held, either end of the line could be either end of the diameter: the arc stays as the file draws it.
    [Fact]
    public void AHalfCircleWhoseEndsNothingHoldsStaysAsTheFileDrawsItAndRefusesATypeThatMovesIt()
    {
        var model = Model(SyntheticRevolution.Ball([]));

        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 2 }).Refusal);
        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 4 }).Refusal?.Code);
    }

    // The line a revolution turns about may be named by no relation (only a horizontal or vertical constraint holds it): it stays
    // where it is drawn in every type, and the ball is turned about it as it is with the line aligned to the centre plane.
    [Fact]
    public void AnAxisNoRelationNamesStaysWhereItIsDrawn()
    {
        var model = Model(SyntheticRevolution.Ball().Without(31));

        foreach (double diameter in new[] { 2, 1.5, 4 })
        {
            var solution = FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = diameter });

            Assert.Null(solution.Refusal);
            Assert.Equal(Turned(BallSide(diameter / 2)), Volume(Faces(model, solution.Positions!)), 1e-9);
        }
    }

    // The axis stays where it is drawn, so a type that moves the line closing the profile away from it contradicts the line held to
    // the centre plane: it is refused, and no shape is turned about the moved line.
    [Fact]
    public void AProfileThatATypeMovesAwayFromAnAxisNoRelationNamesIsRefused()
    {
        var records = SyntheticRevolution.Ball().Without(31);
        var model = Model(records.Without(30).Add(SyntheticFamily.Linear(30, 0, 8, [(1, 0, -1), (46, 0, -1)], [0], [TopRadius], [0])));

        Assert.Equal("inconsistent", FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 2, [TopRadius] = 0.3 }).Refusal?.Code);
        Assert.Null(FamilySolver.Solve(model, new Dictionary<long, double> { [Radius] = 2, [TopRadius] = 0 }).Refusal);
    }

    // The side of the cylinder of the radius R and the height H whose top edge is a quarter of an ellipse of the semi-axis a
    // across the axis and b along it, cut into equal steps of its angle.
    private static (double R, double Z)[] EllipsedSide(double radius, double height, double across, double along, int pieces) =>
    [
        (radius, 0),
        .. Enumerable.Range(0, pieces + 1).Select(i => Math.PI / 2 * i / pieces)
            .Select(angle => (radius - across + across * Math.Cos(angle), height - along + along * Math.Sin(angle))),
    ];

    private static Dictionary<long, double> Ellipse(double radius, double height, double across, double along) =>
        new() { [Radius] = radius, [Height] = height, [TopRadius] = across, [TopHeight] = along };

    // A quarter of an ellipse whose turn and the angles of whose ends the sketch holds ends on its axes: the dimensions from its
    // ends to the lines through its centre set its semi-axes, and along the profile it is cut as an arc of a quarter is.
    [Fact]
    public void ARevolutionWithAQuarterOfAnEllipseInItsProfileFollowsBothItsSemiAxes()
    {
        var model = Model(SyntheticRevolution.Ellipsed());
        var solution = FamilySolver.Solve(model, Ellipse(3, 4, 1, 0.6));

        Assert.Null(solution.Refusal);
        Assert.Equal(Turned(EllipsedSide(2, 2, 0.5, 0.3, 5)), Volume(Faces(model, Stored(model))), 1e-9);
        Assert.Equal(Turned(EllipsedSide(3, 4, 1, 0.6, 5)), Volume(Faces(model, solution.Positions!)), 1e-9);
    }

    // Without the angle of an end, or without its turn, the solver of Revit may slide or turn the ellipse once something moves:
    // it is where the file has it, and a type that would move it is refused.
    [Theory]
    [InlineData(new[] { 2, 5 })]
    [InlineData(new[] { 5, 6 })]
    public void AnEllipseTheSketchDoesNotWhollyHoldStaysAsTheFileDrawsItAndRefusesATypeThatMovesIt(int[] held)
    {
        var model = Model(SyntheticRevolution.Ellipsed(held));

        var codes = new[] { Ellipse(2, 2, 0.5, 0.3), Ellipse(3, 2, 0.5, 0.3), Ellipse(2, 2, 0.6, 0.3), Ellipse(2, 2, 0.5, 0.4) }
            .Select(values => FamilySolver.Solve(model, values).Refusal?.Code);

        Assert.Equal([null, "inconsistent", "inconsistent", "inconsistent"], codes);
    }

    // The file cuts an ellipse as it likes along the profile, as it does an arc; faces of an ellipse of another semi-axis between
    // the same lines are on no surface of the revolution.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void TheStoredFacesOfAnEllipseAreOnItsSurfaceHoweverTheFileCutsIt(int pieces)
    {
        var model = Model(SyntheticRevolution.Ellipsed());
        var revolution = Assert.Single(model.Revolutions);
        var cut = revolution with
        {
            Arcs = [.. revolution.Arcs!.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(arc => arc is { } one
                ? one with { Facets = pieces } : (FamilyArcSegment?)null)])],
        };
        var other = FamilySolver.Solve(model, Ellipse(2, 2, 0.5, 0.4)).Positions!;

        var matched = FamilyRevolutionBuilder.Match(revolution, Stored(model), FamilyRevolutionBuilder.Faces(cut, Stored(model), _ => 0));

        Assert.Equal([0, 1, 2, 3], matched!.Keys.Select(key => key.Segment).Order());
        Assert.Null(FamilyRevolutionBuilder.Match(revolution, Stored(model), Faces(model, other)));
    }

    // The ends of half of an ellipse on one of its axes tie its other semi-axis to nothing, and nothing measures it: where the
    // solver of Revit puts it once the ends move is not known. The ellipse stays as the file draws it, and a type that would
    // move it is refused.
    [Fact]
    public void AnEllipseWithASemiAxisNothingHoldsStaysAsTheFileDrawsItAndRefusesATypeThatMovesIt()
    {
        var model = Model(SyntheticRevolution.HalfEllipsed());

        var codes = new[] { 2.0, 3.0 }
            .Select(height => FamilySolver.Solve(model, new Dictionary<long, double> { [Height] = height }).Refusal?.Code);

        Assert.Equal([null, "inconsistent"], codes);
    }

    // So does a semi-axis that ties an end only to the centre, which nothing else places: without the dimension of the semi-axis
    // along X, the end on the side and the centre may part.
    [Fact]
    public void AnEllipseWhoseEndAndCentreNothingElseTiesStaysAsTheFileDrawsItAndRefusesATypeThatMovesIt()
    {
        var records = SyntheticRevolution.Ellipsed();
        var model = Model(records with { Dimensions = [.. records.Dimensions.Where(dimension => dimension.Id != 36)] });

        var codes = new[] { Ellipse(2, 2, 0.5, 0.3), Ellipse(3, 2, 0.5, 0.3), Ellipse(2, 2, 0.5, 0.4) }
            .Select(values => FamilySolver.Solve(model, values).Refusal?.Code);

        Assert.Equal([null, "inconsistent", "inconsistent"], codes);
    }

    // What the model does not know of an ellipse is refused: ends off its axes, which the relations would not hold to it, and
    // a dimension from a focus.
    [Fact]
    public void AnEllipseWithEndsOffItsAxesOrMeasuredFromAFocusIsRefused()
    {
        var records = SyntheticRevolution.Ellipsed();
        var turned = records with
        {
            Lines = [.. records.Lines.Select(line => line.Ellipse is { } ellipse
                ? line with { Ellipse = ellipse with { EndAngle = Math.PI / 3 } } : line)],
        };
        var focused = records with
        {
            Dimensions = [.. records.Dimensions.Select(dimension => dimension.Id == 36
                ? dimension with { References = [new(43, 6, -1), new(43, 2, -1)] } : dimension)],
        };

        Assert.Equal("unsupported-construct", FamilyModelBuilder.Build(turned).Refusal?.Code);
        Assert.Equal("unsupported-construct", FamilyModelBuilder.Build(focused).Refusal?.Code);
    }

    // The fixture is a cap turned from a profile with a quarter of an ellipse, whose semi-axes its types label: the ellipse is
    // read with its frame and semi-axes, and every type is computed.
    [SkippableFact]
    public void EveryTypeOfACapWithAnEllipseInItsProfileIsComputed()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/ellipse-revolution.rfa"), new RvtReaderOptions());
        var family = document.RawData.Family!;

        var ellipse = Assert.Single(family.Records!.Lines, line => line.Ellipse != null).Ellipse!;
        // An ellipse, not a circle, in a frame of two square unit axes.
        Assert.True(ellipse.XRadius > 0 && ellipse.YRadius > 0 && Math.Abs(ellipse.XRadius - ellipse.YRadius) > 1e-3);
        Assert.Equal(0, ellipse.XAxis.Zip(ellipse.YAxis, (x, y) => x * y).Sum(), 1e-9);
        Assert.All(new[] { ellipse.XAxis, ellipse.YAxis }, axis => Assert.Equal(1, Math.Sqrt(axis.Sum(c => c * c)), 1e-9));
        Assert.True(family.Types!.Types.Count > 1);
        Assert.All(Enumerable.Range(0, family.Types.Types.Count),
            index => Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal));
    }

    private static double Volume(IEnumerable<GeoFace> faces)
    {
        double volume = 0;
        foreach (var face in faces)
            foreach (var ring in new[] { face.OuterVertices! }.Concat(face.InnerVertices ?? []))
            {
                // The vector area of the ring, twice, and a point of it: a sixth of their product is the part of the volume
                // that the ring bounds with the origin.
                double x = 0, y = 0, z = 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                    x += (a[1] - b[1]) * (a[2] + b[2]);
                    y += (a[2] - b[2]) * (a[0] + b[0]);
                    z += (a[0] - b[0]) * (a[1] + b[1]);
                }
                volume += (ring[0][0] * x + ring[0][1] * y + ring[0][2] * z) / 6;
            }
        return volume;
    }
}

/// <summary>A cylinder of radius 1 and height 2 about the vertical through the origin, drawn in the plane of the sketch
/// through the origin square to the second axis (a rectangle of four lines and the axis line), held by reference planes, a
/// labelled radius and a labelled height; and the same with a top that is narrower than the bottom, a slanted side, and a
/// labelled top radius.</summary>
internal static class SyntheticRevolution
{
    private const long Radius = 100, Height = 101, TopRadius = 102, TopHeight = 103;
    public const int AxisLine = 45;

    public static FamilyRevolutionRecord Turn() => new(50, 40, 0, 2 * Math.PI, [0, 0, 0], [0, 1, 0], new(3, 0, -1),
        [[new(41, false), new(42, false), new(43, false), new(44, false)]], AxisLine);

    public static FamilyRecords Cylinder() => Records(1, 1);
    public static FamilyRecords Cylinder(double radius) => Records(radius, radius);

    public static FamilyRecords Frustum() => Records(1, 0.5);

    /// <summary>The <see cref="Frustum"/> whose top is cut square to its slanted side 42: the side 46 runs from the top of 42, on
    /// the plane of the height, down to the axis, at the right angle to 42, held at its slope by the locked angle 38 to the
    /// level. The angle 37 to the level holds 42 at its slope, labelled by <paramref name="label"/> (-1 for none), in place of the
    /// top radius; with <paramref name="perpendicular"/> the sketch also holds the right angle between 42 and 46.</summary>
    public static FamilyRecords SquareTopped(long label, bool perpendicular)
    {
        var frustum = Frustum();
        FamilyAngularDimension[] angles =
        [
            new(37, [new(42, 0, -1), new(4, 0, -1)], label, Math.Atan(4), 12, FamilyRules.LockedSegmentFlag, false),
            new(38, [new(46, 0, -1), new(4, 0, -1)], -1, Math.Atan(0.25), 12, FamilyRules.LockedSegmentFlag, false),
        ];
        return frustum with
        {
            Planes = [.. frustum.Planes.Where(plane => plane.ElementId != 6)],
            Lines =
            [
                .. frustum.Lines.Where(line => line.Id is 41 or 42 or AxisLine),
                new(46, 40, true, [0.5, 0, 2], [0, 0, 1.875]), new(44, 40, true, [0, 0, 1.875], [0, 0, 0]),
            ],
            Joints = [new(41, 1, 42, 0), new(42, 1, 46, 0), new(46, 1, 44, 0), new(44, 1, 41, 0)],
            Dimensions =
            [
                .. frustum.Dimensions.Where(dimension => dimension.Id is not (22 or 33 or 35)),
                SyntheticFamily.Alignment(33, 2, (5, 0, -1), (42, 0, 1)),
            ],
            Constraints =
            [
                .. frustum.Constraints,
                .. perpendicular ? new[] { new FamilySketchConstraint(40, "VarSketchLSegPerpToLSegConstrObj") } : [],
            ],
            AngularDimensions = angles,
            Referrers =
            [
                .. frustum.Referrers, new(37, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 42),
                new(38, "AngularDim", "GeomSegInPlaneRef.GeomRef.m_elemId", 46),
            ],
            Revolutions = [Turn() with { Loops = [[new(41, false), new(42, false), new(46, false), new(44, false)]] }],
        };
    }

    /// <summary>The cylinder of <see cref="Rounded"/> whose top edge is bevelled by the arc 43 about the origin of the radius 2.5
    /// that the parameter of the top radius labels, its centre held to the centre plane and the level: from (2, 1.5) on the side
    /// to (1.5, 2) on the top, no whole quarters, and no end held at its angle.</summary>
    public static FamilyRecords Bevelled()
    {
        var rounded = Rounded(heldEnds: 0);
        double start = Math.Atan2(1.5, 2), end = Math.Atan2(2, 1.5);
        var arc = new FamilyArc([0, 0, 0], [1, 0, 0], [0, 0, 1], 2.5, start, end);
        return rounded with
        {
            Lines = [.. rounded.Lines.Select(line => line.Id == 43 ? line with { Arc = arc } : line)],
            Constraints = [.. rounded.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj")],
            Dimensions =
            [
                .. rounded.Dimensions,
                SyntheticFamily.Alignment(37, 0, (1, 0, -1), (43, 1, -1)), SyntheticFamily.Alignment(38, 2, (4, 0, -1), (43, 1, -1)),
            ],
            RadialDimensions = [new(36, new(43, 0, -1), TopRadius, 2.5, 8, 0, false, 2)],
        };
    }

    /// <summary>A ball: the half of the circle 43 of radius 1 about the origin on the side of +X, from (0, 0, -1) to (0, 0, 1), and
    /// the line 46 on the axis that closes it, turned about the axis 45 (a vertical through the origin). A radial dimension of the
    /// style of a diameter, 36, labels the circle with the parameter 100 (a diameter of 2 at the stored state); the centre is held
    /// to the centre plane and the level, the line to the centre plane. The sketch holds the ends of the arc in
    /// <paramref name="held"/> (0 at its start, at the bottom; 1 at its end; by default the end) at their angles.</summary>
    public static FamilyRecords Ball(int[]? held = null)
    {
        held ??= [1];
        var cylinder = Records(1, 1);
        var arc = new FamilyArc([0, 0, 0], [1, 0, 0], [0, 0, 1], 1, -Math.PI / 2, Math.PI / 2);
        FamilySketchLine[] lines =
        [
            new(43, 40, false, [0, 0, -1], [0, 0, 1], arc), new(46, 40, true, [0, 0, 1], [0, 0, -1]),
            new(AxisLine, 40, true, [0, 0, 0], [0, 0, 2], IsRevolutionAxis: true),
        ];
        return cylinder with
        {
            Lines = lines,
            Joints = [new(43, 1, 46, 0), new(46, 1, 43, 0)],
            Planes = [.. cylinder.Planes.Where(plane => plane.ElementId is 1 or 3 or 4)],
            Constraints = [.. cylinder.Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            Dimensions =
            [
                SyntheticFamily.Alignment(30, 0, (1, 0, -1), (46, 0, -1)), SyntheticFamily.Alignment(31, 0, (1, 0, -1), (AxisLine, 0, -1)),
                SyntheticFamily.Alignment(37, 0, (1, 0, -1), (43, 1, -1)), SyntheticFamily.Alignment(38, 2, (4, 0, -1), (43, 1, -1)),
            ],
            RadialDimensions = [new(36, new(43, 0, -1), Radius, 2, 12, 0, false, 9)],
            ArcEndAngles = [.. held.Select(end => new FamilyArcEndAngle(40, 43, end))],
            Revolutions = [Turn() with { Loops = [[new(43, false), new(46, false)]] }],
        };
    }

    /// <summary>A model, as the builder would make it, of a turn about Z of a profile in the plane Y = 0: from (0.5, 0) along the
    /// bottom to where the circle about (0.5, -0.6) of the radius of the parameter 100 meets it, up that circle (no whole quarters)
    /// to where it meets the vertical X = 0.5, and down that back. The variables 3 and 6 are the ends of the arc.</summary>
    public static FamilyModel Domed()
    {
        FamilyVariable[] variables =
            [new(0, true), new(0.5, true), new(0, true), new(1.3, false), new(-0.6, true), new(1, false), new(0.4, false)];
        var revolution = new FamilyRevolution(50, [[new(1, 0, 2), new(3, 0, 2), new(1, 0, 6)]], 2, 1, 0, 0,
            new Dictionary<FamilyFaceKey, int>(), null, null, [[null, new FamilyArcSegment(4, 1, 5, -1, 0, 0, 6), null]]);
        return new FamilyModel(variables, [new([new(5, 1)], Radius, 1, 0, 70)], [])
        {
            Revolutions = [revolution],
            ArcEnds = [new(2, 3, 4, 1, 5, null, 60), new(6, 1, 4, 1, 5, null, 60)],
        };
    }

    /// <summary>A model of a cylinder of radius 1 and height 2 turned about an axis that starts at the origin and leans from the
    /// vertical towards X by <paramref name="lean"/>: the corners are those of the upright profile turned about the start of the
    /// axis. Variable 0 is the plane of the sketch (Y), 1 and 2 the start of the axis along X and Z.</summary>
    public static FamilyModel Leaning(double lean)
    {
        double cos = Math.Cos(lean), sin = Math.Sin(lean);
        (double D, double S)[] flat = [(0, 0), (1, 0), (1, 2), (0, 2)];
        var variables = new List<FamilyVariable> { new(0, true), new(0, true), new(0, true) };
        var corners = new List<FamilyVertex>();
        foreach (var (d, s) in flat)
        {
            variables.Add(new(d * cos + s * sin, true));
            variables.Add(new(-d * sin + s * cos, true));
            corners.Add(new(variables.Count - 2, 0, variables.Count - 1));
        }
        var revolution = new FamilyRevolution(50, [corners], 2, 1, 1, 0, new Dictionary<FamilyFaceKey, int>(), null, null)
        {
            Lean = lean, AxisAlong = lean == 0 ? -1 : 2,
        };
        return new FamilyModel(variables, [], []) { Revolutions = [revolution] };
    }

    /// <summary>A cylinder of radius 2 and height 2 whose top edge is a quarter circle of radius 0.5, labelled by the radial
    /// dimension 36 with the parameter of the top radius; the sketch holds the first <paramref name="heldEnds"/> ends of the arc
    /// 43 at their angles. Lines 41 bottom, 42 side, 43 arc, 44 top, 46 on the axis, 45 the axis.</summary>
    public static FamilyRecords Rounded(int heldEnds = 2)
    {
        const double radius = 2, height = 2, rounding = 0.5;
        var cylinder = Records(radius, radius);
        var arc = new FamilyArc([radius - rounding, 0, height - rounding], [1, 0, 0], [0, 0, 1], rounding, 0, Math.PI / 2);
        FamilySketchLine[] lines =
        [
            new(41, 40, true, [0, 0, 0], [radius, 0, 0]), new(42, 40, true, [radius, 0, 0], [radius, 0, height - rounding]),
            new(43, 40, false, [radius, 0, height - rounding], [radius - rounding, 0, height], arc),
            new(44, 40, true, [radius - rounding, 0, height], [0, 0, height]), new(46, 40, true, [0, 0, height], [0, 0, 0]),
            new(AxisLine, 40, true, [0, 0, 0], [0, 0, height], IsRevolutionAxis: true),
        ];
        return cylinder with
        {
            Lines = lines,
            Joints = [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 46, 0), new(46, 1, 41, 0)],
            Constraints = [.. cylinder.Constraints, new(40, "VarSketchArcEndAngleConstrObj")],
            Dimensions =
            [
                SyntheticFamily.Linear(20, 0, 8, [(1, 0, -1), (2, 0, -1)], [0], [Radius], [radius]),
                SyntheticFamily.Linear(21, 2, 8, [(4, 0, -1), (5, 0, -1)], [0], [Height], [height]),
                SyntheticFamily.Alignment(30, 0, (1, 0, -1), (46, 0, -1)), SyntheticFamily.Alignment(31, 0, (1, 0, -1), (AxisLine, 0, -1)),
                SyntheticFamily.Alignment(32, 2, (4, 0, -1), (41, 0, -1)), SyntheticFamily.Alignment(33, 2, (5, 0, -1), (44, 0, -1)),
                SyntheticFamily.Alignment(34, 0, (2, 0, -1), (42, 0, -1)),
            ],
            RadialDimensions = [new(36, new(43, 0, -1), TopRadius, rounding, 8, 0, false, 2)],
            ArcEndAngles = [.. Enumerable.Range(0, heldEnds).Select(end => new FamilyArcEndAngle(40, 43, end))],
            Revolutions = [Turn() with { Loops = [[new(41, false), new(42, false), new(43, false), new(44, false), new(46, false)]] }],
        };
    }

    /// <summary>The cylinder of <see cref="Rounded"/> whose top edge is a quarter of ellipse 43. Its semi-axis
    /// <paramref name="across"/> along X (tags 6 and 5) is labelled with the top radius, and its semi-axis
    /// <paramref name="along"/> along Z (tags 7 and 4) with parameter 103. The sketch holds the ellipse parameters in
    /// <paramref name="held"/>: its turn (2) and the angles of its ends (5 and 6).</summary>
    public static FamilyRecords Ellipsed(int[]? held = null, double across = 0.5, double along = 0.3, bool inward = false)
    {
        const double radius = 2, height = 2;
        var rounded = Rounded();
        var ellipse = inward
            ? new FamilyEllipse([radius, 0, height], [-1, 0, 0], [0, 0, 1], across, along, -Math.PI / 2, 0)
            : new FamilyEllipse([radius - across, 0, height - along], [1, 0, 0], [0, 0, 1], across, along, 0, Math.PI / 2);
        int[] angles = held ?? [2, 5, 6];
        return rounded with
        {
            Lines = [.. rounded.Lines.Select(line => line.Id switch
            {
                42 => line with { End = [radius, 0, height - along] },
                43 => line with { Start = [radius, 0, height - along], End = [radius - across, 0, height], Arc = null, Ellipse = ellipse },
                44 => line with { Start = [radius - across, 0, height] },
                _ => line,
            })],
            Constraints =
            [
                .. rounded.Constraints.Where(constraint => constraint.ClassName != "VarSketchArcEndAngleConstrObj"),
                .. angles.Select(_ => new FamilySketchConstraint(40, "VarSketchAngleConstrObj")),
            ],
            Dimensions =
            [
                .. rounded.Dimensions,
                SyntheticFamily.Linear(36, 0, 8, [(43, 6, -1), (43, 5, -1)], [0], [TopRadius], [across]),
                SyntheticFamily.Linear(37, 2, 8, [(43, 7, -1), (43, 4, -1)], [0], [TopHeight], [along]),
            ],
            RadialDimensions = [],
            ArcEndAngles = [],
            EllipseAngles = [.. angles.Select(parameter => new FamilyEllipseAngle(40, 43, parameter,
                parameter == 5 ? ellipse.StartAngle : ellipse.EndAngle))],
        };
    }

    /// <summary>A turn about Z of half of the ellipse 43 about (0, 0, 1) in the plane Y = 0, closed by the line 44 on the axis:
    /// its semi-axis of 1 along Z, from its top (tag 6) on the plane 5 to its bottom (tag 8) on the level, which the parameter
    /// of the height sets, and its semi-axis of 0.5 along X, which nothing measures. The sketch holds its turn and the angles of
    /// its ends.</summary>
    public static FamilyRecords HalfEllipsed()
    {
        var ellipse = new FamilyEllipse([0, 0, 1], [0, 0, 1], [1, 0, 0], 1, 0.5, 0, Math.PI);
        FamilyPlaneRecord[] planes =
        [
            new(1, "RefPlane", 1, [0, 0, 0], [1, 0, 0]), new(3, "RefPlane", 4, [0, 0, 0], [0, 1, 0]),
            new(4, "Level", 0, [0, 0, 0], [0, 0, 1]), new(5, "RefPlane", 8, [0, 0, 2], [0, 0, 1]),
        ];
        FamilyDimensionRecord[] dimensions =
        [
            SyntheticFamily.Linear(21, 2, 8, [(4, 0, -1), (5, 0, -1)], [0], [Height], [2]),
            SyntheticFamily.Alignment(30, 0, (1, 0, -1), (43, 1, -1)), SyntheticFamily.Alignment(31, 0, (1, 0, -1), (AxisLine, 0, -1)),
            SyntheticFamily.Alignment(32, 2, (5, 0, -1), (43, 6, -1)), SyntheticFamily.Alignment(33, 2, (4, 0, -1), (43, 8, -1)),
            SyntheticFamily.Alignment(34, 0, (1, 0, -1), (44, 0, -1)),
        ];
        FamilySketchLine[] lines =
        [
            new(43, 40, false, [0, 0, 2], [0, 0, 0], Ellipse: ellipse), new(44, 40, true, [0, 0, 0], [0, 0, 2]),
            new(AxisLine, 40, true, [0, 0, 0], [0, 0, 2], IsRevolutionAxis: true),
        ];
        return new FamilyRecords(dimensions, lines, [new(43, 1, 44, 0), new(44, 1, 43, 0)],
            [
                new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj"),
                .. new[] { 2, 5, 6 }.Select(_ => new FamilySketchConstraint(40, "VarSketchAngleConstrObj")),
            ],
            planes, [], [], [], new HashSet<long>(), [],
            Revolutions: [Turn() with { Loops = [[new(43, false), new(44, false)]] }])
        {
            EllipseAngles = [new(40, 43, 2, Math.PI / 2), new(40, 43, 5, 0), new(40, 43, 6, Math.PI)],
        };
    }

    // Planes: 1 centre left/right, 2 right, 3 centre front/back, 4 level, 5 top, 6 top radius. Lines 41-44, counter-clockwise
    // in the plane of the sketch seen along its normal, 45 the axis.
    private static FamilyRecords Records(double bottom, double top)
    {
        bool slanted = top != bottom;
        FamilyPlaneRecord[] planes =
        [
            new(1, "RefPlane", 1, [0, 0, 0], [1, 0, 0]), new(2, "RefPlane", 12, [bottom, 0, 0], [1, 0, 0]),
            new(3, "RefPlane", 4, [0, 0, 0], [0, 1, 0]), new(4, "Level", 0, [0, 0, 0], [0, 0, 1]),
            new(5, "RefPlane", 8, [0, 0, 2], [0, 0, 1]), new(6, "RefPlane", 12, [top, 0, 0], [1, 0, 0]),
        ];
        List<FamilyDimensionRecord> dimensions =
        [
            SyntheticFamily.Linear(20, 0, 8, [(1, 0, -1), (2, 0, -1)], [0], [Radius], [bottom]),
            SyntheticFamily.Linear(21, 2, 8, [(4, 0, -1), (5, 0, -1)], [0], [Height], [2]),
            SyntheticFamily.Alignment(30, 0, (1, 0, -1), (44, 0, -1)), SyntheticFamily.Alignment(31, 0, (1, 0, -1), (AxisLine, 0, -1)),
            SyntheticFamily.Alignment(32, 2, (4, 0, -1), (41, 0, -1)), SyntheticFamily.Alignment(33, 2, (5, 0, -1), (43, 0, -1)),
            SyntheticFamily.Alignment(34, 0, (2, 0, -1), slanted ? (41, 0, 1) : (42, 0, -1)),
        ];
        if (slanted)
        {
            dimensions.Add(SyntheticFamily.Linear(22, 0, 8, [(1, 0, -1), (6, 0, -1)], [0], [TopRadius], [top]));
            dimensions.Add(SyntheticFamily.Alignment(35, 0, (6, 0, -1), (43, 0, 0)));
        }
        FamilySketchLine[] lines =
        [
            new(41, 40, true, [0, 0, 0], [bottom, 0, 0]),
            slanted ? new(42, 40, true, [bottom, 0, 0], [top, 0, 2]) : new(42, 40, true, [bottom, 0, 0], [bottom, 0, 2]),
            new(43, 40, true, [top, 0, 2], [0, 0, 2]), new(44, 40, true, [0, 0, 2], [0, 0, 0]),
            new(AxisLine, 40, true, [0, 0, 0], [0, 0, 2], IsRevolutionAxis: true),
        ];
        FamilySketchJoint[] joints = [new(41, 1, 42, 0), new(42, 1, 43, 0), new(43, 1, 44, 0), new(44, 1, 41, 0)];
        return new FamilyRecords(dimensions, lines, joints,
            [new(40, "VarSketchPPConstrObj"), new(40, "VarSketchHorVerConstrObj")], planes, [], [], [], new HashSet<long>(), [],
            Revolutions: [Turn()]);
    }
}
