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
    private const long Radius = 100, Height = 101, TopRadius = 102;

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

    [Fact]
    public void ARevolutionWithoutItsSketchPlaneInTheWayOfItsAxisIsRefused()
    {
        foreach (var (records, detail) in new[]
        {
            (SyntheticRevolution.Cylinder() with { Revolutions = [SyntheticRevolution.Turn() with { EndAngle = Math.PI }] },
                "sweep of 50"),
            (SyntheticRevolution.Cylinder() with { Revolutions = [SyntheticRevolution.Turn() with { PlaneNormal = [1, 1, 0] }] },
                "sketch plane of 50"),
            (SyntheticRevolution.Cylinder() with { Revolutions = [SyntheticRevolution.Turn() with { PlaneOrigin = [0, 3, 0] }] },
                "axis of 50"),
            // An axis that runs along no axis of the plane of the sketch.
            (SyntheticRevolution.Cylinder().WithLine(SyntheticRevolution.AxisLine, line => line with { End = [1, 0, 2] }),
                "axis of 50"),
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
    private const long Radius = 100, Height = 101, TopRadius = 102;
    public const int AxisLine = 45;

    public static FamilyRevolutionRecord Turn() => new(50, 40, 0, 2 * Math.PI, [0, 0, 0], [0, 1, 0], new(3, 0, -1),
        [[new(41, false), new(42, false), new(43, false), new(44, false)]], AxisLine);

    public static FamilyRecords Cylinder() => Records(1, 1);

    public static FamilyRecords Frustum() => Records(1, 0.5);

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
