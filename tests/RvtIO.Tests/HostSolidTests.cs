using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Quantities the scene measures from the closed solids of walls, slabs, roofs and structural members.</summary>
public class HostSolidTests
{
    private const uint Type = 500, BasePoint = 9;

    [Fact]
    public void WallHasVolumeAndTheAreaOfItsSides()
    {
        var wall = Measure("SWall", Box(10, 1, 8, volume: 80), width: 1);
        Assert.Equal((80d, 80d), Round(wall.SolidSizes!.Volume, wall.SolidSizes.Area));
        Assert.Contains("Area", Names(wall));
        Assert.Contains("Volume", Names(wall));
    }

    [Theory]
    [InlineData(null, 12, "7.43224 m²", "2.26535 m³")]
    [InlineData(2, 24, "11.8916 m²", "3.62456 m³")]
    [InlineData(-2, 12, "7.43224 m²", "2.26535 m³")]
    public void WallAreaMeasuresTheSameShellsAsTheMesh(int? secondNode, int triangles, string area, string volume)
    {
        var geometry = Box(10, 1, 8, volume: 80);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        geometry.NodeMeasures = [new MeshNodeMeasure(1, 0, 80)];
        if (secondNode is int node)
        {
            var second = Box(6, 1, 8, volume: 48);
            foreach (var face in second.Faces)
            {
                face.GeometryNode = node;
                foreach (var point in face.OuterVertices!) point[0] += 20;
            }
            geometry.Faces.AddRange(second.Faces);
            geometry.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = [6, 7, 8, 9, 10, 11], IsClosed = true });
            if (node > 0) geometry.NodeMeasures.Add(new MeshNodeMeasure(node, 0, 48));
        }

        var wall = Measure("SWall", geometry, width: 1, category: BuiltInCategory.OST_Walls);
        wall.SerializedCreatedPhaseId = 9;
        wall.Parameters = [new Parameter { Id = (int)BuiltInParameter.PHASE_CREATED, Value = 9 }];
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [wall] });
        var meshes = Assert.Single(ElementMeshes.Extract(document).Elements).Meshes;
        Assert.Equal(triangles, meshes.Sum(mesh => mesh.Indices.Length / 3));
        var properties = Properties(wall);
        Assert.Contains(("Volume", volume), properties);
        Assert.Contains(("Area", area), properties);
    }

    [Fact]
    public void WallWithAnUndrawnSideHasNoArea()
    {
        var geometry = Box(10, 1, 8, volume: 80);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        geometry.Faces[2].GeometryNode = -2;
        geometry.NodeMeasures = [new MeshNodeMeasure(1, 0, 80)];
        var wall = Measure("SWall", geometry, width: 1);
        Assert.Contains("Volume", Names(wall));
        Assert.DoesNotContain("Area", Names(wall));
    }

    [Fact]
    public void WallWithoutTheWidthOfItsTypeBetweenItsSidesHasNoArea()
    {
        Assert.Null(Measure("SWall", Box(10, 1, 8, volume: 80), width: 0.5).SolidSizes!.Area);
        // a curtain wall type has no layers
        Assert.Null(Measure("SWall", Box(10, 1, 8, volume: 80), width: 0).SolidSizes);
    }

    [Theory]
    [InlineData(1, 1, true, null)]
    [InlineData(1.25, 1, true, null)]
    [InlineData(1, 1, false, null)]
    [InlineData(1, 0.5, true, 7d)]
    public void BasicWallWidthIsMeasuredAcrossTheDriveLineNotBetweenSteppedEnds(double length, double width, bool drive, double? area)
    {
        // Extrude a stepped XZ profile through half a foot of wall thickness.
        (double X, double Z)[] profile = [(0, 0), (length, 0), (length, 4), (0.75, 4), (0.75, 8), (0, 8)];
        double[] Point(int i, double y) => [profile[i].X, y, profile[i].Z];
        var faces = new List<GeoFace>
        {
            new() { PlaneSurface = true, OuterVertices = Enumerable.Range(0, 6).Select(i => Point(i, 0)).ToList() },
            new() { PlaneSurface = true, OuterVertices = Enumerable.Range(0, 6).Reverse().Select(i => Point(i, 0.5)).ToList() },
        };
        for (int i = 0; i < 6; i++)
        {
            int next = (i + 1) % 6;
            faces.Add(new() { PlaneSurface = true, OuterVertices = [Point(next, 0), Point(i, 0), Point(i, 0.5), Point(next, 0.5)] });
        }
        var solid = new GeometryData { Faces = faces, BrepSolids = [new() { IsClosed = true, FaceIndices = [.. Enumerable.Range(0, faces.Count)] }] };
        var wall = Measure("SWall", solid, width: width, hasDriveLine: drive);
        Assert.Equal(2 * (length + 0.75), wall.SolidSizes!.Volume!.Value, 6);
        Assert.Equal(area, wall.SolidSizes.Area);
    }

    [Theory]
    [InlineData(0.5, 1, 8d)]
    [InlineData(0.5, 0.5, 8d)]
    [InlineData(0, 1, null)]
    public void WallAreaUsesValidatedEnvelopeNotLayerSum(double width, double layerSum, double? area)
    {
        var wall = Measure("SWall", Box(1, 0.5, 8, volume: 4), width: width, layerSum: layerSum);
        Assert.Equal(4, wall.SolidSizes!.Volume!.Value, 6);
        Assert.Equal(area, wall.SolidSizes.Area);
    }

    [Theory]
    [InlineData(0d, false, true)]
    [InlineData(0d, true, true)]
    // the base point is off elevation zero: the elevations are not those Revit shows
    [InlineData(3d, false, false)]
    [InlineData(3d, true, false)]
    [InlineData(null, true, false)]
    public void FlatFloorHasItsSizes(double? basePoint, bool releaseRecords, bool elevations)
    {
        var floor = Measure("Floor", Box(10, 4, 1, volume: 40), basePoint: basePoint, releaseRecords: releaseRecords);
        var sizes = floor.SolidSizes!;
        Assert.Equal((40d, 40d), Round(sizes.Volume, sizes.Area));
        Assert.Equal((28d, 1d), Round(sizes.Perimeter, sizes.Thickness));
        Assert.Equal(elevations ? 1d : null, sizes.Top);
        Assert.Equal(elevations ? 0d : null, sizes.Bottom);
        Assert.Contains("Perimeter", Names(floor));
        Assert.Equal(elevations, Names(floor).Contains("Elevation at Top"));
    }

    [Theory]
    [InlineData(0d, 1d)]
    [InlineData(3d, null)]  // the point is off elevation zero
    [InlineData(null, null)] // neither read reached the point
    public void FloorElevationsTakeTheBasePointOfASourceRead(double? basePoint, double? top)
    {
        // A read with partition scratch fills no table of the base points.
        var floor = new Element { Id = 1, NativeRootClassName = "Floor", CategoryId = (int)BuiltInCategory.OST_Floors,
            Geometry = Box(10, 4, 1, volume: 40) };
        ElementBuilder.MeasureHostSolids(floor, new ParsingState { SourceProjectBasePointElevation = basePoint });
        Assert.Equal(top, floor.SolidSizes!.Top);
    }

    [Theory]
    [InlineData(true)]
    // the history of the floor was not decoded
    [InlineData(null)]
    public void CutOutFloorHasNoPerimeter(bool? cutout)
    {
        var sizes = Measure("Floor", Box(10, 4, 1, volume: 40), cutout: cutout).SolidSizes!;
        Assert.NotNull(sizes.Area);
        Assert.Null(sizes.Perimeter);
    }

    [Theory]
    // a cut pair and an embedded wall open the floor; a cut by sketch, listed by no step, notches it
    [InlineData(977, false)]
    [InlineData(4138, false)]
    [InlineData(982, false)]
    // a step of a class that Revit 2022 does not have
    [InlineData(0, false)]
    // a cleanup join leaves the outline of the floor as it is
    [InlineData(677, true)]
    public void SlabHasAPerimeterOnlyWhereNoStepCanCutIt(int classId, bool perimeter)
    {
        var steps = new HostCutSteps();
        steps.Classify(677);
        steps.Classify(classId);
        var floor = new Element
        {
            Id = 1, NativeRootClassName = "Floor", CategoryId = (int)BuiltInCategory.OST_Floors, Geometry = Box(10, 4, 1, volume: 40),
            CutOutSteps = steps,
        };
        ElementBuilder.MeasureHostSolids(floor, new ParsingState());
        double? expected = perimeter ? 28 : null;
        double? actual = floor.SolidSizes!.Perimeter is { } length ? Math.Round(length, 6) : null;
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FloorWithAHoleHasNoPerimeter()
    {
        var floor = Box(10, 4, 1, volume: 36);
        foreach (int side in new[] { 0, 1 })
            floor.Faces[side].InnerVertices = [[[4, 1, side], [6, 1, side], [6, 3, side], [4, 3, side]]];
        var sizes = Measure("Floor", floor).SolidSizes!;
        Assert.Equal((36d, 36d), Round(sizes.Volume, sizes.Area));
        Assert.Null(sizes.Perimeter);
    }

    [Theory]
    // a cutout of the class whose sides Revit does not take as the larger one
    [InlineData(true, null)]
    [InlineData(null, null)]
    [InlineData(false, 80d)]
    public void WallWithUnevenSidesHasAnAreaOnlyWithoutACutout(bool? cutout, double? expected)
    {
        var wall = Box(10, 1, 8, volume: 78);
        wall.Faces[2].InnerVertices = [[[4, 0, 2], [6, 0, 2], [6, 0, 3], [4, 0, 3]]];
        double? area = Measure("SWall", wall, width: 1, cutout: cutout).SolidSizes!.Area;
        Assert.Equal(expected, area is { } value ? Math.Round(value, 6) : null);
    }

    [Theory]
    [InlineData(false, false, false, "2.26535 m³")]
    [InlineData(true, false, false, null)]
    [InlineData(true, true, false, null)]
    [InlineData(true, true, true, "3.39802 m³")]
    public void WallVolumeRequiresCoverageOfDisplayOnlyNodes(bool displayOnly, bool measuredShell, bool measuredDisplay, string? expected)
    {
        var geometry = Box(10, 1, 8, volume: 80);
        if (!measuredShell) geometry.NodeMeasures = null;
        if (displayOnly) geometry.GhostNodes = [(5, 0, 0)];
        if (measuredDisplay) geometry.NodeMeasures!.Add(new MeshNodeMeasure(5, 0, 40));
        var wall = Measure("SWall", geometry, width: 1, category: BuiltInCategory.OST_Walls);

        var properties = Properties(wall);
        Assert.Contains(properties, property => property.Name == "Area");
        Assert.Equal(expected, properties.SingleOrDefault(property => property.Name == "Volume").Text);
    }

    [Theory]
    [InlineData(false, false, 80d)]
    [InlineData(true, false, null)] // a side has an opening
    [InlineData(false, true, null)] // a tilted face
    public void SteppedWallHasTheAreaOfItsLargerSideWithoutAnOpeningOrTilt(bool opening, bool tilted, double? expected)
    {
        var wall = SteppedWall(bothSides: false);
        if (opening) wall.Faces[2].InnerVertices = [[[4, 0, 2], [6, 0, 2], [6, 0, 3], [4, 0, 3]]];
        if (tilted)
            foreach (var point in wall.Faces.SelectMany(face => face.OuterVertices!)) point[2] += 0.1 * point[0];
        double? area = Measure("SWall", wall, width: 1, hasDriveLine: true).SolidSizes!.Area;
        Assert.Equal(expected, area is { } value ? Math.Round(value, 6) : null);
    }

    [Fact]
    public void WallWhoseUnsteppedSideIsTheSmallerOneHasNoArea()
    {
        // A slanted groove cuts the low side without a face parallel to it, so no side is known to be the larger whole one.
        var geometry = SteppedWall(bothSides: false,
            outline: [(0, 0), (1, 0), (4.5, 0.4), (8, 0), (10, 0), (10, 0.75), (5, 0.75), (5, 1), (0, 1)]);
        Assert.Null(Measure("SWall", geometry, width: 1, hasDriveLine: true, cutout: true).SolidSizes!.Area);
    }

    [Theory]
    [InlineData(true, 80d)]
    [InlineData(null, null)] // the cuts were not read
    public void SteppedWallWithUnequalSidesNeedsItsCuts(bool? cutout, double? expected)
    {
        var wall = SteppedWall(bothSides: false);
        double? area = Measure("SWall", wall, width: 1, cutout: cutout, hasDriveLine: true).SolidSizes!.Area;
        Assert.Equal(expected, area is { } value ? Math.Round(value, 6) : null);
    }

    [Theory]
    [InlineData(false, 80d)]
    [InlineData(true, null)]
    public void SteppedWallAreaNeedsOneCompleteExtremeSide(bool bothSides, double? expected)
    {
        var wall = Measure("SWall", SteppedWall(bothSides), width: 1, hasDriveLine: true, cutout: true);
        Assert.Equal(expected, wall.SolidSizes!.Area);
        Assert.Equal(bothSides ? 60 : 70, wall.SolidSizes.Volume!.Value, 6);
    }

    [Theory]
    [InlineData(false, "7.43224 m²", 74)]
    [InlineData(true, null, 73)]
    public void AnObliqueCornerCutDoesNotCompleteAnOtherwiseRecessedWall(bool clipped, string? area, double volume)
    {
        (double X, double Y)[] outline = [.. clipped ? new[] { (0d, 0.25), (1d, 0d) } : [(0d, 0d)],
            (10, 0), (10, 1), (7, 1), (7, 0.75), (4, 0.75), (4, 1), (0, 1)];
        var wall = Measure("SWall", SteppedWall(false, outline: outline), width: 1, hasDriveLine: true,
            cutout: true, category: BuiltInCategory.OST_Walls);
        Assert.Equal(volume, wall.SolidSizes!.Volume!.Value, 6);
        wall.SerializedCreatedPhaseId = 9;
        wall.Parameters = [new Parameter { Id = (int)BuiltInParameter.PHASE_CREATED, Value = 9 }];
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [wall], Metadata = new() { RevitVersion = "2022" } });
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(RvtSceneReader.Read(document, new() { ModelKey = "m" }).Document));
        var product = Assert.Single(scene.Elements);
        var instance = Assert.Single(scene.PropertySets, set => set.Key == "revit:instance" && product.PropertySetIds.Contains(set.Id));
        Assert.Contains(instance.Properties, property => property.Name == "Volume");
        Assert.Equal(area, instance.Properties.SingleOrDefault(property => property.Name == "Area")?.Value.Text);
    }

    [Theory]
    [InlineData(null, "7.43224 m²", 70)]
    [InlineData(false, null, 66)] // an explicit inner ring on each side
    [InlineData(true, null, 66)]  // the same sides separated into patches
    public void SteppedWallWithEmbeddedCutChecksBothKindsOfOpening(bool? patches, string? area, double volume)
    {
        var wall = Measure("SWall", SteppedWall(bothSides: false, openingPatches: patches), width: 1, hasDriveLine: true,
            category: BuiltInCategory.OST_Walls, cutoutClass: 4138); // WallEmbedWallGStep
        Assert.Equal(volume, wall.SolidSizes!.Volume!.Value, 6);
        wall.SerializedCreatedPhaseId = 9;
        wall.Parameters = [new Parameter { Id = (int)BuiltInParameter.PHASE_CREATED, Value = 9 }];
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [wall], Metadata = new() { RevitVersion = "2022" } });
        var output = RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "m" }).Document;
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(output));
        var product = Assert.Single(scene.Elements);
        var instance = Assert.Single(scene.PropertySets, set => set.Key == "revit:instance" && product.PropertySetIds.Contains(set.Id));
        Assert.Contains(instance.Properties, property => property.Name == "Volume");
        Assert.Equal(area, instance.Properties.SingleOrDefault(property => property.Name == "Area")?.Value.Text);
    }

    [Theory]
    // a notch in one end: its faces cover more than the other side does, which is complete all the same
    [InlineData(true)]
    // and so is it where the wall has no stored drive line (and no cutout, which unequal sides would need it for)
    [InlineData(false)]
    public void WallWithANotchedEndHasTheAreaOfItsCompleteSide(bool drive)
    {
        var geometry = SteppedWall(bothSides: false, outline: [(0, 0), (9, 0), (9, 0.25), (10, 0.25), (10, 1), (0, 1)]);
        double? area = Measure("SWall", geometry, width: 1, hasDriveLine: drive, cutout: drive).SolidSizes!.Area;
        Assert.Equal(80, area!.Value, 6);
    }

    [Theory]
    // a V notch is a step of one side, and the other side is complete
    [InlineData(0, 80d)]
    // a V notch and a rectangular recess on the same side
    [InlineData(1, 80d)]
    // a V notch opposite a recess: neither side is complete
    [InlineData(2, null)]
    // a taper that starts 200 ft along, opposite a recess: neither extreme side is complete
    [InlineData(3, null)]
    public void ObliqueStepsAreStepsOfTheirSide(int shape, double? expected)
    {
        (double X, double Y)[] outline = shape switch
        {
            0 => [(0, 0), (10, 0), (10, 1), (6, 1), (5, 0.5), (4, 1), (0, 1)],
            1 => [(0, 0), (10, 0), (10, 1), (8, 1), (8, 0.75), (6, 0.75), (6, 1), (4, 1), (3, 0.5), (2, 1), (0, 1)],
            2 => [(0, 0), (5, 0), (5, 0.25), (10, 0.25), (10, 1), (6, 1), (5, 0.5), (4, 1), (0, 1)],
            _ => [(0, 0.25), (200, 0), (500, 0), (500, 1), (455, 1), (455, 0.75), (205, 0.75), (205, 1), (0, 1)],
        };
        var geometry = SteppedWall(bothSides: false, outline: outline);
        double? area = Measure("SWall", geometry, width: 1, hasDriveLine: true, cutout: true).SolidSizes!.Area;
        Assert.Equal(expected, area is { } value ? Math.Round(value, 6) : null);
    }

    [Theory]
    [InlineData(true, 80d)]
    // without the holes in the top and bottom the same faces are steps that look both ways
    [InlineData(false, null)]
    public void ShaftInsideAWallIsNoStepOfItsSides(bool mouths, double? expected)
    {
        var geometry = SteppedWall(bothSides: false);
        (double X, double Y)[] shaft = [(1, 0.25), (2, 0.25), (2, 0.5), (1, 0.5)];
        static List<double[]> Ring((double X, double Y)[] corners, double z) => [.. corners.Select(c => new[] { c.X, c.Y, z })];
        if (mouths)
        {
            geometry.Faces[0].InnerVertices = [Ring(shaft, 0)];
            geometry.Faces[1].InnerVertices = [Ring(shaft, 8)];
        }
        for (int i = 0; i < 4; i++)
        {
            var (a, b) = (shaft[(i + 1) % 4], shaft[i]);
            geometry.Faces.Add(new() { PlaneSurface = true, OuterVertices = [[a.X, a.Y, 0], [b.X, b.Y, 0], [b.X, b.Y, 8], [a.X, a.Y, 8]] });
        }
        geometry.BrepSolids![0].FaceIndices = [.. Enumerable.Range(0, geometry.Faces.Count)];
        double? area = Measure("SWall", geometry, width: 1, hasDriveLine: true, cutout: true).SolidSizes!.Area;
        Assert.Equal(expected, area is { } value ? Math.Round(value, 6) : null);
    }

    [Fact]
    public void HiddenShellDoesNotTakeAwayTheAreaOfAWall()
    {
        var geometry = Box(10, 1, 8, volume: 80);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        geometry.NodeMeasures = [new MeshNodeMeasure(1, 0, 80)];
        // A triangular prism beside the wall on a node that is not drawn: two of its sides are oblique to the wall.
        (double X, double Y)[] corners = [(3, 5), (5, 5), (4, 6)];
        static List<double[]> Ring(IEnumerable<(double X, double Y)> points, double z) => [.. points.Select(p => new[] { p.X, p.Y, z })];
        List<List<double[]>> loops = [Ring(Enumerable.Reverse(corners), 0), Ring(corners, 8)];
        for (int i = 0; i < 3; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % 3]);
            loops.Add([[a.X, a.Y, 0], [b.X, b.Y, 0], [b.X, b.Y, 8], [a.X, a.Y, 8]]);
        }
        geometry.Faces.AddRange(loops.Select(loop => new GeoFace { PlaneSurface = true, GeometryNode = -2, OuterVertices = loop }));
        geometry.BrepSolids!.Add(new GeoBrepSolid { IsClosed = true, FaceIndices = [6, 7, 8, 9, 10] });

        Assert.Equal(80, Measure("SWall", geometry, width: 1).SolidSizes!.Area!.Value, 6);
    }

    [Theory]
    // a recess on each side: neither side is whole
    [InlineData(true, 0, null)]
    [InlineData(true, 0.5, null)]
    // two recesses on one side: the other one is whole
    [InlineData(false, 0, 80d)]
    [InlineData(false, 0.5, 80d)]
    public void SteppedWallAreaDoesNotDependOnTheStoredWindings(bool bothSides, double turn, double? expected)
    {
        (double X, double Y)[] outline = bothSides
            ? [(0, 0), (2, 0), (2, 0.25), (4, 0.25), (4, 0), (10, 0), (10, 1), (8, 1), (8, 0.75), (6, 0.75), (6, 1), (0, 1)]
            : [(0, 0), (2, 0), (2, 0.25), (4, 0.25), (4, 0), (6, 0), (6, 0.25), (8, 0.25), (8, 0), (10, 0), (10, 1), (0, 1)];
        outline = [.. outline.Select(p => (p.X * Math.Cos(turn) - p.Y * Math.Sin(turn), p.X * Math.Sin(turn) + p.Y * Math.Cos(turn)))];
        int faces = SteppedWall(false, outline: outline).Faces.Count;
        // as stored (-1), then with the loop of one face after another the other way round
        for (int reversed = -1; reversed < faces; reversed++)
        {
            var wall = SteppedWall(false, outline: outline);
            if (reversed >= 0) wall.Faces[reversed].OuterVertices!.Reverse();
            double? area = Measure("SWall", wall, width: 1).SolidSizes!.Area;
            Assert.Equal((reversed, expected), (reversed, area is { } value ? Math.Round(value, 6) : null));
        }
    }

    [Theory]
    [InlineData(false)]
    // the recess on the other side
    [InlineData(true)]
    public void AStepAtAMitredEndLooksAwayFromTheWholeSide(bool mirrored)
    {
        // The recess runs into the slanted end: on one side a ray across the wall from most of its step leaves through that end.
        (double X, double Y)[] outline = [(0, 0), (6, 0), (6, 0.25), (10, 0.25), (6.5, 1), (0, 1)];
        if (mirrored) outline = [.. outline.Select(point => (point.X, 1 - point.Y))];
        // whichever corner of a face is stored first
        for (int first = 0; first < 4; first++)
        {
            var wall = SteppedWall(bothSides: false, outline: outline);
            foreach (var face in wall.Faces) face.OuterVertices = [.. face.OuterVertices!.Skip(first), .. face.OuterVertices!.Take(first)];
            Assert.Equal(52, Measure("SWall", wall, width: 1, hasDriveLine: true).SolidSizes!.Area!.Value, 6);
        }
    }

    private static GeometryData SteppedWall(bool bothSides, bool? openingPatches = null, (double X, double Y)[]? outline = null)
    {
        // Each recess occupies half the run. With opposite recesses, neither extreme contains more than half a side.
        outline ??= bothSides
            ? [(0, 0.25), (5, 0.25), (5, 0), (10, 0), (10, 0.75), (5, 0.75), (5, 1), (0, 1)]
            : [(0, 0), (10, 0), (10, 0.75), (5, 0.75), (5, 1), (0, 1)];
        static double[] At((double X, double Y) point, double z) => [point.X, point.Y, z];
        var faces = new List<GeoFace>();
        void Face(List<double[]> loop) => faces.Add(new() { PlaneSurface = true, OuterVertices = loop });
        Face(outline.Select(point => At(point, 0)).Reverse().ToList());
        Face(outline.Select(point => At(point, 8)).ToList());
        static double[][] Hole(double y) => [[1, y, 3], [3, y, 3], [3, y, 5], [1, y, 5]];
        for (int i = 0; i < outline.Length; i++)
        {
            var a = outline[i];
            var b = outline[(i + 1) % outline.Length];
            List<double[]> side = [At(a, 0), At(b, 0), At(b, 8), At(a, 8)];
            if (openingPatches == null || a.Y != b.Y || a.Y is not (0 or 1))
            {
                Face(side);
                continue;
            }
            var hole = Hole(a.Y);
            if (a.Y == 1) hole = [hole[1], hole[0], hole[3], hole[2]];
            if (openingPatches == true)
                for (int j = 0; j < 4; j++)
                {
                    int next = (j + 1) % 4;
                    Face([side[j], side[next], hole[next], hole[j]]);
                }
            else
            {
                Face(side);
                faces[^1].InnerVertices = [Enumerable.Reverse(hole).ToList()];
            }
        }
        if (openingPatches != null)
        {
            var front = Hole(0);
            var back = Hole(1);
            for (int i = 0; i < 4; i++)
            {
                int next = (i + 1) % 4;
                Face([front[i], front[next], back[next], back[i]]);
            }
        }
        return new()
        {
            Faces = faces,
            BrepSolids = [new() { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
        };
    }

    [Theory]
    [InlineData(true, "2022", "7.43224 m²")]
    [InlineData(true, "2027", null)] // compared in Revit 2022 only
    [InlineData(null, "2022", null)] // the cuts were not read
    public void WallCutWithoutAnOpeningHasTheAreaOfItsLargerSide(bool? cutout, string release, string? expected)
    {
        var wall = Box(10, 1, 8, volume: 76);
        // one side is shorter than the other
        foreach (var point in wall.Faces.SelectMany(face => face.OuterVertices!))
            if (point[0] == 10 && point[1] == 1) point[0] = 9;
        var element = Measure("SWall", wall, width: 1, cutout: cutout, hasDriveLine: true);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [element], Metadata = new() { RevitVersion = release } });

        Assert.Equal(expected, new SceneParameters(document).Read(element, isType: false).SingleOrDefault(property => property.Name == "Area")?.Value.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WallCutDoesNotMistakeItsUnequalEndsForSides(bool hasDriveLine)
    {
        var wall = Box(1, 0.5, 8, volume: 4.5);
        foreach (var point in wall.Faces.SelectMany(face => face.OuterVertices!))
            if (point[2] > 0) point[2] += 2 * point[0];
        var element = Measure("SWall", wall, width: 1, cutout: true, hasDriveLine: hasDriveLine);
        Assert.Null(element.SolidSizes!.Area);
        Assert.Equal(4.5, element.SolidSizes.Volume!.Value, 6);
    }

    // A floor that is one plate tilted along X: caps 10 x 4 in plan, one foot apart vertically.
    private static Element SlopedFloor(bool opening = false, bool shaped = false, bool? cutout = false, bool smallerCap = false,
        bool curvedSide = false, double slope = 0.1)
    {
        var geometry = Box(10, 4, 1, volume: 40);
        foreach (var face in geometry.Faces)
            foreach (var point in face.OuterVertices!) point[2] += slope * point[0];
        if (opening)
            foreach (int cap in new[] { 0, 1 })
                geometry.Faces[cap].InnerVertices = [[[4, 1, cap + 0.4], [4, 3, cap + 0.4], [6, 3, cap + 0.6], [6, 1, cap + 0.6]]];
        if (shaped) geometry.Faces[1].OuterVertices![2][2] += 0.5;
        if (smallerCap)
            foreach (var point in geometry.Faces[1].OuterVertices!) (point[0], point[2]) = (0.9 * point[0], point[2] - 0.01 * point[0]);
        if (curvedSide) geometry.Faces[^1].CurvedSurface = true;
        return Measure("Floor", geometry, cutout: cutout, typeLayers: 1 / Math.Sqrt(1 + slope * slope));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(0.00025)]
    [InlineData(0.1)]
    public void SlopedFloorHasVolumeAreaAndItsPerimeterInPlan(double slope)
    {
        var sizes = SlopedFloor(slope: slope).SolidSizes!;

        Assert.Equal(40, sizes.Volume);
        Assert.Equal(40 * Math.Sqrt(1 + slope * slope), sizes.Area!.Value, 9);
        Assert.Equal(28, sizes.Perimeter!.Value, 6);
        Assert.Equal(1 / Math.Sqrt(1 + slope * slope), sizes.Thickness!.Value, 9);
        Assert.Equal(slope == 0 ? 1d : null, sizes.Top);
    }

    [Theory]
    [InlineData(1.5e-7, false)]
    [InlineData(0.00025, false)]
    [InlineData(0.1, false)]
    // the seam of the right patch is one bit off the seam of the left, as a rounded coordinate can make it
    [InlineData(1.5e-7, true)]
    [InlineData(0.125, true)]
    public void SlopedFloorWithSplitCapsKeepsItsSceneQuantities(double slope, bool roundedSeam)
    {
        // Join two half plates without their interface. The cap seam and the side subdivisions share actual edges.
        var geometry = Box(5, 4, 1, volume: 20);
        var right = Box(5, 4, 1, volume: 20);
        geometry.Faces.RemoveAt(3);
        right.Faces.RemoveAt(5);
        foreach (var point in right.Faces.SelectMany(face => face.OuterVertices!)) point[0] += 5;
        if (roundedSeam)
            foreach (var point in right.Faces.SelectMany(face => face.OuterVertices!))
                if (point[0] == 5) point[0] = Math.BitIncrement(5);
        geometry.Faces.AddRange(right.Faces);
        geometry.Faces[0].OuterVertices!.Reverse();
        geometry.Faces[6].OuterVertices!.Reverse();
        foreach (var point in geometry.Faces.SelectMany(face => face.OuterVertices!)) point[2] += slope * point[0];
        geometry.BrepSolids![0].FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList();
        geometry.NodeMeasures = null; // prove the subdivided shell closes without relying on a stored integral
        var floor = Measure("Floor", geometry, typeLayers: 1 / Math.Sqrt(1 + slope * slope));

        (string Name, string Text)[] Listed(Element element, string release)
        {
            element.SerializedCreatedPhaseId = 9;
            element.Parameters = [new Parameter { Id = (int)BuiltInParameter.PHASE_CREATED, Value = 9 }];
            var input = RvtDocument.FromInfo(new RevitFileInfo { Elements = [element], Metadata = new() { RevitVersion = release } });
            var output = RvtSceneReader.Read(input, new RvtSceneOptions { ModelKey = "m" }).Document;
            var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(output));
            var product = Assert.Single(scene.Elements);
            var instance = Assert.Single(scene.PropertySets, set => set.Key == "revit:instance" && product.PropertySetIds.Contains(set.Id));
            return instance.Properties.Where(property => property.Name is "Volume" or "Area" or "Perimeter" or "Thickness")
                .Select(property => (property.Name, property.Value.Text)).ToArray();
        }

        var control = Listed(SlopedFloor(slope: slope), "2022");
        Assert.Equal(["Volume", "Area", "Perimeter", "Thickness"], control.Select(property => property.Name));
        Assert.Equal(control, Listed(floor, "2022"));
        Assert.Equal(["Thickness"], Listed(floor, "2027").Select(property => property.Name));
    }

    [Theory]
    [InlineData(false, 12d)]
    [InlineData(true, null)]
    public void CoplanarCapBoundaryRejectsAHoleBetweenFaces(bool hole, double? perimeter)
    {
        List<(List<double[]> Ring, bool Reverse)> faces = [];
        static double[] Point(int x, int y) => [x, y, x * 0.125];
        for (int x = 0; x < 3; x++)
            for (int y = 0; y < 3; y++)
                if (!hole || x != 1 || y != 1)
                    faces.Add(([Point(x, y), Point(x + 1, y), Point(x + 1, y + 1), Point(x, y + 1)], false));
        Assert.Equal(perimeter, RvtIO.Geometry.BrepMeasures.PlanBoundaryLength(faces));
    }

    [Theory]
    [InlineData(true, 2, 0, 0, null)]  // the patches go round an opening, so neither side is the larger one
    [InlineData(false, 2, 0, 0, 80d)]  // the same patches fill the hole: the larger side is the area
    // far from the origin a small opening still turns the other way
    [InlineData(true, 0.125, 100_000_001, 100_000_002, null)]
    [InlineData(true, 0.125, -100_000_001, -100_000_002, null)]
    [InlineData(false, 0.125, 100_000_001, 100_000_002, 80d)]
    public void WallWithUnevenSidesSplitAroundAnOpeningHasNoArea(bool opening, double size, double x, double z, double? expected)
    {
        var geometry = SplitUnevenWall(opening, size);
        foreach (var point in geometry.Faces.SelectMany(face => face.OuterVertices!))
            (point[0], point[2]) = (point[0] + x, point[2] + z);
        var wall = Measure("SWall", geometry, width: 1, cutout: true, hasDriveLine: true);
        Assert.Equal(expected, wall.SolidSizes!.Area is { } value ? Math.Round(value, 4) : null);
    }

    /// <summary>A wall 8 ft high and 1 ft thick, whose sides are 10 and 9 ft long. Each side is cut into patches that share their
    /// seams; with <paramref name="opening"/> they go round a square hole of <paramref name="size"/> ft through the wall, and
    /// without it the middle patch fills that hole. Both ends are split where the patches meet them.</summary>
    private static GeometryData SplitUnevenWall(bool opening, double size)
    {
        double right = 4 + size, top = 3 + size;
        var faces = new List<GeoFace>();
        void Add(double[][] ring, double[] normal)
        {
            var loop = ring.ToList();
            var face = new GeoFace { PlaneSurface = true, OuterVertices = loop };
            // Every face leaves the solid, so its winding follows the normal it should have.
            if (RvtIO.Geometry.BrepMeasures.FaceUnitNormal(face) is { } actual && actual[0] * normal[0] + actual[1] * normal[1] + actual[2] * normal[2] < 0)
                loop.Reverse();
            faces.Add(face);
        }
        // Each side is a ring of (x, z) points; the collinear points are where the neighbouring patches meet.
        void Side(double y, double length, double[] normal)
        {
            double[] Point(double x, double z) => [x, y, z];
            Add([Point(0, 0), Point(length, 0), Point(length, 3), Point(right, 3), Point(4, 3), Point(0, 3)], normal);
            Add([Point(0, top), Point(4, top), Point(right, top), Point(length, top), Point(length, 8), Point(0, 8)], normal);
            Add([Point(0, 3), Point(4, 3), Point(4, top), Point(0, top)], normal);
            Add([Point(right, 3), Point(length, 3), Point(length, top), Point(right, top)], normal);
            if (!opening) Add([Point(4, 3), Point(right, 3), Point(right, top), Point(4, top)], normal);
        }
        Side(0, 10, [0, -1, 0]);
        Side(1, 9, [0, 1, 0]);
        foreach (var (a, b) in new[] { (0d, 3d), (3d, top), (top, 8d) })
        {
            Add([[0, 0, a], [0, 0, b], [0, 1, b], [0, 1, a]], [-1, 0, 0]);
            Add([[10, 0, a], [9, 1, a], [9, 1, b], [10, 0, b]], [1, 1, 0]);
        }
        Add([[0, 0, 0], [10, 0, 0], [9, 1, 0], [0, 1, 0]], [0, 0, -1]);
        Add([[0, 0, 8], [0, 1, 8], [9, 1, 8], [10, 0, 8]], [0, 0, 1]);
        if (opening)
        {
            Add([[4, 0, 3], [4, 1, 3], [4, 1, top], [4, 0, top]], [1, 0, 0]);
            Add([[right, 0, 3], [right, 0, top], [right, 1, top], [right, 1, 3]], [-1, 0, 0]);
            Add([[4, 0, 3], [right, 0, 3], [right, 1, 3], [4, 1, 3]], [0, 0, 1]);
            Add([[4, 0, top], [4, 1, top], [right, 1, top], [right, 0, top]], [0, 0, -1]);
        }
        return new()
        {
            Faces = faces,
            BrepSolids = [new() { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
            NodeMeasures = [new MeshNodeMeasure(0, 0, opening ? 76 - size * size : 76)],
        };
    }

    [Theory]
    [InlineData(10)] // equal sides
    [InlineData(9)]  // uneven sides, whose patches are searched for openings
    public void SubdividedWallBoundsSideWork(double other)
    {
        // A wall 8 ft high and 1 ft thick, with 64 by 64 patches on each side.
        var geometry = Box(10, 1, 8, volume: 40 + 4 * other);
        foreach (var point in geometry.Faces.SelectMany(face => face.OuterVertices!))
            if (point[0] > 5 && point[1] > 0.5) point[0] = other;
        geometry.Faces.RemoveAt(4);
        geometry.Faces.RemoveAt(2);
        foreach (var (y, length) in new[] { (0d, 10d), (1d, other) })
            for (int i = 0; i < 64; i++)
                for (int j = 0; j < 64; j++)
                {
                    double left = i * length / 64, right = (i + 1) * length / 64, low = j / 8d, high = (j + 1) / 8d;
                    List<double[]> loop = [[left, y, low], [right, y, low], [right, y, high], [left, y, high]];
                    if (y > 0) loop.Reverse();
                    geometry.Faces.Add(new() { PlaneSurface = true, OuterVertices = loop });
                }
        geometry.BrepSolids![0].FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList();
        Measure("SWall", geometry, width: 1, cutout: true, hasDriveLine: true); // warm up

        long before = GC.GetAllocatedBytesForCurrentThread();
        var wall = Measure("SWall", geometry, width: 1, cutout: true, hasDriveLine: true);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(80, wall.SolidSizes!.Area!.Value, 6);
        Assert.InRange(bytes, 0, 20_000_000);
    }

    [Theory]
    // the ends of the seam are less than the tolerance apart, on either side of a multiple of it
    [InlineData(-5e-10, 4e-10, 22d)]
    [InlineData(4e-10, -5e-10, 22d)]
    [InlineData(0, 3e-9, null)] // farther apart they are two points, and the boundary is not one loop
    public void SeamEndsWithinTheToleranceAreOnePoint(double first, double second, double? perimeter)
    {
        static double[] Point(double x, double y, double off) => [x + off, y + off, off];
        List<(List<double[]> Ring, bool Reverse)> faces =
        [
            ([[0, 0, 0], Point(5, 0, first), Point(5, 1, first), [0, 1, 0]], false),
            ([Point(5, 0, second), [10, 0, 0], [10, 1, 0], Point(5, 1, second)], false),
        ];
        double? length = RvtIO.Geometry.BrepMeasures.PlanBoundaryLength(faces);
        Assert.Equal(perimeter, length is { } value ? Math.Round(value, 6) : null);
    }

    [Theory]
    [InlineData("native", 80d)] // the wall has no decoded driver: its native curve direction gives the drive line
    [InlineData("line", 80d)]   // and with no native direction, its location line
    [InlineData("arc", null)]   // an arc location gives no drive line
    [InlineData("none", null)]
    public void WallCutTakesItsDriveLineFromTheNativeCurveOrTheLocation(string source, double? expected)
    {
        var wall = Box(10, 1, 8, volume: 76);
        foreach (var point in wall.Faces.SelectMany(face => face.OuterVertices!))
            if (point[0] == 10 && point[1] == 1) point[0] = 9;
        var element = new Element { Id = 1, NativeRootClassName = "SWall", CategoryId = (int)BuiltInCategory.OST_Walls, Geometry = wall };
        var steps = new HostCutSteps();
        steps.Classify(4137);
        steps.Add((4137, 2, true));
        element.CutOutSteps = steps;
        var state = new ParsingState();
        state.SystemOccurrenceTypeIds[1] = (1, 3524, (int)Type);
        state.SystemTypeRoots[Type] = (1, 512, null);
        state.OwnSourceBasicWallWidths[Type] = 1;
        state.CompoundLayers[Type] = [new CompoundLayer { ThicknessFt = 1 }];
        switch (source)
        {
            case "native":
                var native = state.NativeParams[1] = new TfBlockDeserializer.NativeParams();
                native.DoubleFields["87:m_pCrv.dirVec@0"] = 1;
                native.DoubleFields["87:m_pCrv.dirVec@1"] = 0;
                native.DoubleFields["87:m_pCrv.dirVec@2"] = 0;
                break;
            case "line":
                element.Location = new LocationCurve { CurveType = "Line", StartPoint = [0, 0, 0], EndPoint = [10, 0, 0] };
                break;
            case "arc":
                element.Location = new LocationCurve { CurveType = "Arc" };
                break;
        }
        ElementBuilder.MeasureHostSolids(element, state);

        double? area = element.SolidSizes!.Area;
        Assert.Equal(expected, area is { } value ? Math.Round(value, 6) : null);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, null)] // the cuts were not read
    public void OtherSlopedFloorsHaveNoArea(bool opening, bool shaped, bool? cutout)
    {
        var floor = SlopedFloor(opening, shaped, cutout);

        Assert.Null(floor.SolidSizes?.Area);
        Assert.Null(floor.SolidSizes?.Volume);
    }

    [Theory]
    [InlineData(true, false)] // the caps differ
    [InlineData(false, true)] // a side is curved
    public void SlopedFloorThatIsNoPlateHasNoArea(bool smallerCap, bool curvedSide) =>
        Assert.Null(SlopedFloor(smallerCap: smallerCap, curvedSide: curvedSide).SolidSizes?.Area);

    [Theory]
    [InlineData(0.00025)]
    [InlineData(0.1)]
    public void SlopedFloorQuantitiesAreListedForRevit2022Only(double slope)
    {
        var floor = SlopedFloor(slope: slope);
        string[] Listed(string release) => new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [floor], Metadata = new() { RevitVersion = release } }))
            .Read(floor, isType: false).Select(property => property.Name).Where(name => name is "Volume" or "Area" or "Perimeter" or "Thickness").ToArray();

        Assert.Equal(["Volume", "Area", "Perimeter", "Thickness"], Listed("2022"));
        Assert.Equal(["Thickness"], Listed("2027"));
    }

    [Theory]
    [InlineData(10, 1, true, false, "7.43224 m²")]
    [InlineData(10, 1.5, true, false, null)] // the span of a sweep, not the distance between the sides
    [InlineData(1.5, 1.5, true, false, null)] // the ends happen to be this far apart
    [InlineData(1.5, 1.5, false, false, null)] // no verified drive line
    [InlineData(1.5, 1, true, false, "1.11484 m²")]
    [InlineData(1.5, 1.5, false, true, "1.11484 m²")] // the verified unswept width takes precedence
    [InlineData(1.5, 1.5, true, false, null, true)] // the source-schema thickness is also a swept span
    [InlineData(1.5, 1, true, false, "1.11484 m²", true)]
    public void SweptGridCanMeasureWallAreaOnlyAcrossTheSides(double length, double grid, bool hasDriveLine, bool unsweptWidth, string? area,
        bool sourceSweptWidth = false)
    {
        var wall = new Element { Id = 1, NativeRootClassName = "SWall", CategoryId = (int)BuiltInCategory.OST_Walls,
            Geometry = Box(length, 1, 8, volume: length * 8), CutOutSteps = [] };
        var state = new ParsingState();
        state.SystemOccurrenceTypeIds[1] = (1, 3524, (int)Type);
        if (!sourceSweptWidth) state.WallTypeSweptGridWidthFeet[Type] = grid;
        if (hasDriveLine) state.OwnWallLocationLines[1] = new() { DirectionVector = [1, 0, 0], EndParams = [0, length] };
        if (unsweptWidth || sourceSweptWidth)
        {
            state.SystemTypeRoots[Type] = (1, 512, null);
            state.OwnSourceBasicWallWidths[Type] = sourceSweptWidth ? grid : 1;
            if (sourceSweptWidth) state.OwnSourceSweptBasicWallTypes.Add(Type);
        }
        ElementBuilder.MeasureHostSolids(wall, state);
        Assert.Equal(length * 8, wall.SolidSizes!.Volume!.Value, 6);
        Assert.Equal(area, Properties(wall).SingleOrDefault(property => property.Name == "Area").Text);
    }

    [Fact]
    public void GeometryOfAPlacedSymbolIsNotMeasured()
    {
        var mapped = Box(10, 4, 1, volume: 40);
        mapped.ExactMappedInstances = [new GeoInstance()];
        Assert.Null(Measure("Floor", mapped).SolidSizes);
        var clipped = Box(10, 4, 1, volume: 40);
        clipped.PlacedSymbolClipped = true;
        // faces of its own beside a nested symbol that placed nothing
        var partial = Box(10, 4, 1, volume: 40);
        partial.UnresolvedSymbol = true;
        Assert.Null(Measure("FamilyInstance", partial, category: BuiltInCategory.OST_StructuralFraming).SolidSizes);
        Assert.Null(Measure("FamilyInstance", clipped, category: BuiltInCategory.OST_StructuralFraming).SolidSizes);
    }

    [Theory]
    [InlineData(1, "0.0283168 m³")]
    [InlineData(1e30, "1.13267 m³")]
    public void OnlyUsableStoredVolumeTakesPrecedence(double value, string expected)
    {
        var floor = Measure("Floor", Box(10, 4, 1, volume: 40));
        floor.Parameters = [new Parameter
        {
            Id = (int)BuiltInParameter.HOST_VOLUME_COMPUTED, Value = value, FromNativeFields = true, StorageType = StorageType.Double,
            Definition = new Definition { Id = (int)BuiltInParameter.HOST_VOLUME_COMPUTED, BuiltInParameter = "HOST_VOLUME_COMPUTED", Name = "Volume" },
        }];
        Assert.Equal(expected, Properties(floor).Single(property => property.Name == "Volume").Text);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0.025, false)]
    public void ShallowSlopePreventsAllFlatFloorQuantities(double rise, bool flat)
    {
        var floor = Box(100, 4, 1, volume: 400);
        foreach (var point in floor.Faces.SelectMany(face => face.OuterVertices!))
            point[2] += point[0] * (rise / 100);
        var element = Measure("Floor", floor);
        if (flat)
            Assert.Equal(new HostSolidSizes(400, 400, 208, 1, 1, 0), element.SolidSizes);
        else // only the volume of the body is kept, for the scene to decide on
            Assert.Equal(new HostSolidSizes(null) { BodyVolume = 400 }, element.SolidSizes);
    }

    [Fact]
    public void SlopedOrOpenFloorHasNoSizes()
    {
        var sloped = Box(10, 4, 1, volume: 40);
        sloped.Faces[1].OuterVertices![2][2] = 2;
        sloped.Faces[1].OuterVertices![3][2] = 2;
        Assert.Equal(new HostSolidSizes(null) { BodyVolume = 40 }, Measure("Floor", sloped).SolidSizes);
        var open = Box(10, 4, 1, volume: 40);
        open.BrepSolids![0].IsClosed = false;
        Assert.Null(Measure("Floor", open).SolidSizes);
    }

    [Theory]
    [InlineData(null, 12, "3.71612 m²", "1.13267 m³", "8534.4 mm")]
    [InlineData(2, 24, "8.36127 m²", "2.54852 m³", null)]
    [InlineData(-2, 12, "3.71612 m²", "1.13267 m³", "8534.4 mm")]
    public void FloorCapsMeasureTheSameShellsAsTheMesh(int? secondNode, int triangles, string area, string volume, string? perimeter)
    {
        var geometry = Box(10, 4, 1, volume: 40);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        geometry.NodeMeasures = [new MeshNodeMeasure(1, 0, 40)];
        if (secondNode is int node)
        {
            var second = Box(10, 5, 1, volume: 50);
            foreach (var face in second.Faces)
            {
                face.GeometryNode = node;
                foreach (var point in face.OuterVertices!) point[0] += 20;
            }
            geometry.Faces.AddRange(second.Faces);
            geometry.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = [6, 7, 8, 9, 10, 11], IsClosed = true });
            if (node > 0) geometry.NodeMeasures.Add(new MeshNodeMeasure(node, 0, 50));
        }

        var floor = Measure("Floor", geometry);
        floor.SerializedCreatedPhaseId = 9;
        floor.Parameters = [new Parameter { Id = (int)BuiltInParameter.PHASE_CREATED, Value = 9 }];
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [floor] });
        var meshes = Assert.Single(ElementMeshes.Extract(document).Elements).Meshes;
        Assert.Equal(triangles, meshes.Sum(mesh => mesh.Indices.Length / 3));
        var properties = Properties(floor);
        Assert.Contains(("Area", area), properties);
        Assert.Contains(("Volume", volume), properties);
        Assert.Equal(perimeter, properties.SingleOrDefault(property => property.Name == "Perimeter").Text);
    }

    [Fact]
    public void FloorWithAPartlyDrawnShellKeepsOnlyItsIndependentVolume()
    {
        var geometry = Box(10, 4, 1, volume: 40);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        geometry.Faces[2].GeometryNode = -2;
        geometry.NodeMeasures = [new MeshNodeMeasure(1, 0, 40)];

        var floor = Measure("Floor", geometry);
        Assert.Equal(new HostSolidSizes(40), floor.SolidSizes);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "0.679604 m³")]
    public void FloorVolumeNeedsIntegralsForEveryShell(bool fullyMeasured, string? volume)
    {
        var geometry = Box(4, 3, 1, volume: 12);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        var second = Box(4, 3, 1, volume: 12);
        foreach (var face in second.Faces)
        {
            face.GeometryNode = fullyMeasured ? 2 : 0;
            foreach (var point in face.OuterVertices!) point[0] += 10;
        }
        geometry.Faces.AddRange(second.Faces);
        geometry.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = [6, 7, 8, 9, 10, 11], IsClosed = true });
        geometry.NodeMeasures = [new MeshNodeMeasure(1, 0, 12)];
        if (fullyMeasured) geometry.NodeMeasures.Add(new MeshNodeMeasure(2, 0, 12));

        var properties = Properties(Measure("Floor", geometry));
        Assert.Contains(("Area", "2.22967 m²"), properties);
        Assert.Equal(volume, properties.SingleOrDefault(property => property.Name == "Volume").Text);
    }

    [Fact]
    public void WallWithoutNodeIntegralsTakesTheVolumeOfItsShell()
    {
        // an own wall without Geometry node ids is node 0, which keeps none
        var geometry = Box(10, 1, 8, volume: 80);
        geometry.NodeMeasures = null;
        var wall = Measure("SWall", geometry, width: 1);
        Assert.Equal((80d, 80d), Round(wall.SolidSizes!.Volume, wall.SolidSizes.Area));
        Assert.Contains("Volume", Names(wall));
    }

    [Theory]
    // a node Revit does not take
    [InlineData("untaken node")]
    [InlineData("cutting node")]
    // the second shell can be a void in the first
    [InlineData("two shells")]
    [InlineData("curved face")]
    public void ShellThatIsNotOneTakenBodyHasNoVolumeWithoutNodeIntegrals(string mutation)
    {
        var geometry = Box(10, 1, 8, volume: 80);
        geometry.NodeMeasures = null;
        switch (mutation)
        {
            case "untaken node":
                foreach (var face in geometry.Faces) face.GeometryNode = -5;
                break;
            case "cutting node":
                foreach (var face in geometry.Faces) face.GeometryNode = 5;
                geometry.NodeMeasures = [new MeshNodeMeasure(5, 0, -80)];
                break;
            case "two shells":
                geometry.Faces.AddRange(Box(1, 0.5, 1, volume: 0.5).Faces);
                geometry.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = [6, 7, 8, 9, 10, 11], IsClosed = true });
                break;
            case "curved face":
                geometry.Faces[2].CurvedSurface = true;
                break;
        }
        Assert.Null(Measure("SWall", geometry, width: 1).SolidSizes!.Volume);
    }

    [Theory]
    [InlineData(new[] { 1 }, 0)]
    [InlineData(new[] { 0 }, 0)]
    [InlineData(new[] { 0, 1 }, 0)]
    [InlineData(new[] { 1 }, 30)]
    public void FloorWithAReversedCapHasTheSameSizes(int[] reversed, double degrees)
    {
        var floor = Box(10, 4, 1, volume: 40);
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        foreach (var point in floor.Faces.SelectMany(face => face.OuterVertices!))
            (point[0], point[1]) = (point[0] * cos - point[1] * sin, point[0] * sin + point[1] * cos);
        foreach (int face in reversed) floor.Faces[face].OuterVertices!.Reverse();
        var sizes = Measure("Floor", floor).SolidSizes!;
        Assert.Equal((40d, 40d), Round(sizes.Volume, sizes.Area));
        Assert.Equal((28d, 1d), Round(sizes.Perimeter, sizes.Thickness));
        Assert.Equal((1d, 0d), Round(sizes.Top, sizes.Bottom));
    }

    [Theory]
    [InlineData(500, false, 2000d, 1d)]
    [InlineData(16, true, 64d, null)]
    [InlineData(500, true, null, null)]
    public void SubdividedFloorBoundsCapWork(int strips, bool recessed, double? area, double? thickness)
    {
        double volume = strips * 4 - (recessed ? 0.25 : 0);
        var geometry = Box(strips, 4, 1, volume);
        // A single closed shell, with matched strip edges on its caps and long sides.
        geometry.Faces = [geometry.Faces[3], geometry.Faces[5]];
        for (int i = 0; i < strips; i++)
        {
            var strip = Box(1, 4, 1, volume: 4);
            foreach (int index in new[] { 0, 1, 2, 4 })
            {
                var face = strip.Faces[index];
                foreach (var point in face.OuterVertices!) point[0] += i;
                if (i % 2 == 0) face.OuterVertices!.Reverse();
                geometry.Faces.Add(face);
            }
        }
        if (recessed)
        {
            var recess = Box(0.5, 1, 0.5, volume: 0.25);
            foreach (var point in recess.Faces.SelectMany(face => face.OuterVertices!))
                (point[0], point[1], point[2]) = (point[0] + 0.25, point[1] + 1, point[2] + 0.5);
            geometry.Faces[3].InnerVertices = [recess.Faces[1].OuterVertices!];
            geometry.Faces.AddRange(recess.Faces.Where((_, index) => index != 1));
        }
        geometry.BrepSolids![0].FaceIndices = Enumerable.Range(0, geometry.Faces.Count).ToList();

        var floor = new Element { Id = 1, NativeRootClassName = "Floor", Geometry = geometry };
        var state = new ParsingState();
        ElementBuilder.MeasureHostSolids(floor, state);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ElementBuilder.MeasureHostSolids(floor, state);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(volume, floor.SolidSizes!.Volume!.Value, 6);
        Assert.Equal(area, floor.SolidSizes.Area is double measured ? Math.Round(measured, 6) : null);
        Assert.Equal(thickness, floor.SolidSizes.Thickness);
        Assert.InRange(bytes, 0, 4_000_000);
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 0 })]
    [InlineData(new[] { 1 })]
    [InlineData(new[] { 6 })]
    [InlineData(new[] { 0, 1, 6 })]
    public void RecessedFloorCountsBothItsTops(int[] reversed)
    {
        // a recess of 2 x 2 x 0.5 in the top, its walls left out of the four sides of the box
        var floor = Box(10, 4, 1, volume: 38);
        floor.Faces[1].InnerVertices = [[[4, 1, 1], [4, 3, 1], [6, 3, 1], [6, 1, 1]]];
        floor.Faces.Add(new GeoFace { PlaneSurface = true, OuterVertices = [[4, 1, 0.5], [6, 1, 0.5], [6, 3, 0.5], [4, 3, 0.5]] });
        floor.BrepSolids![0].FaceIndices = [0, 1, 2, 3, 4, 5, 6];
        foreach (int face in reversed) floor.Faces[face].OuterVertices!.Reverse();
        var sizes = Measure("Floor", floor).SolidSizes!;
        Assert.Equal((38d, 40d), Round(sizes.Volume, sizes.Area));
        Assert.Equal((null, null, null, null), (sizes.Perimeter, sizes.Thickness, sizes.Top, sizes.Bottom));
    }

    [Fact]
    public void RoofAndMemberHaveOnlyVolume()
    {
        Assert.Equal(new HostSolidSizes(40), Rounded(Measure("Roof", Box(10, 4, 1, volume: 40))));
        Assert.Equal(new HostSolidSizes(40), Rounded(Measure("FamilyInstance", Box(10, 4, 1, volume: 40),
            category: BuiltInCategory.OST_StructuralFraming)));
        Assert.Null(Measure("FamilyInstance", Box(10, 4, 1, volume: 40), category: BuiltInCategory.OST_GenericModel).SolidSizes);

        static HostSolidSizes Rounded(Element element) => new(Math.Round(element.SolidSizes!.Volume!.Value, 6));
    }

    private static (double, double) Round(double? first, double? second) => (Math.Round(first!.Value, 6), Math.Round(second!.Value, 6));

    [Theory]
    // the faces of a sloped slab are the width of its type apart, measured across them
    [InlineData("Floor", 1, false, true)]
    [InlineData("Roof", 1, false, true)]
    [InlineData("Floor", 2, false, false)]
    // a slab shaped by points has caps of another distance
    [InlineData("Floor", 1, true, false)]
    // a type or an occurrence read from two blocks proves nothing
    [InlineData("Floor", 1, false, false, 2)]
    [InlineData("Floor", 1, false, false, 1, 2)]
    public void SlopedSlabHasTheThicknessOfItsTypeOnlyWhereItsFacesProveIt(string recordClass, double width, bool shaped, bool listed,
        int typeBlocks = 1, int occurrenceBlocks = 1)
    {
        var box = Box(10, 4, 1, volume: 40);
        // sheared, so the sides stay vertical and the faces are closer than the box is high
        const double slope = 0.1;
        foreach (var point in box.Faces.SelectMany(face => face.OuterVertices!))
            point[2] += point[0] * slope + (shaped && point[2] > 0 && point[0] > 0 ? 0.5 : 0);
        var slab = Measure(recordClass, box, typeLayers: width / Math.Sqrt(1 + slope * slope),
            typeBlocks: typeBlocks, occurrenceBlocks: occurrenceBlocks);

        Assert.Equal(listed, Names(slab).Contains("Thickness"));
    }

    [Theory]
    [InlineData(null, 1d)]
    // the caps of one direction are the width apart, but another direction has one face only
    [InlineData("tilted face", null)]
    // or two faces another distance apart
    [InlineData("tilted pair", null)]
    [InlineData("upright cylinder", 1d)]
    [InlineData("lying cylinder", null)]
    [InlineData("free surface", null)]
    public void CapSpacingIsGivenOnlyWhereEveryCapAgrees(string? extra, double? spacing)
    {
        var box = Box(10, 4, 1, volume: 40);
        GeoFace Tilted(double z) => new() { PlaneSurface = true, OuterVertices = [[0, 0, z], [1, 0, z + 1], [1, 1, z + 1], [0, 1, z]] };
        GeoFace Curved(double[]? axis) => new() { AnalyticCylinderAxis = axis, OuterVertices = [[0, 0, 0], [1, 0, 0], [1, 0, 1]] };
        box.Faces.AddRange(extra switch
        {
            "tilted face" => [Tilted(0)],
            "tilted pair" => [Tilted(0), Tilted(2)],
            "upright cylinder" => [Curved([0, 0, -1])],
            "lying cylinder" => [Curved([1, 0, 0])],
            "free surface" => [Curved(null)],
            _ => Array.Empty<GeoFace>(),
        });

        Assert.Equal(spacing, ElementBuilder.CapSpacing(box));
    }

    [Theory]
    // two wedges whose bottoms, and whose tops, are a foot apart: neither has a constant thickness
    [InlineData("Floor", true, false)]
    [InlineData("Roof", true, false)]
    // two bodies on the same two planes that each have it
    [InlineData("Floor", false, true)]
    [InlineData("Roof", false, true)]
    public void SeparateShellsProveTheirThicknessEach(string recordClass, bool wedges, bool listed)
    {
        // the top rises from 2 ft by 3 ft over 4 ft, above a flat bottom or parallel to the bottom a foot below it
        double width = wedges ? 1 : 0.8;
        var geometry = Box(4, 1, 2, volume: 14);
        var second = Box(4, 1, 2, volume: 14);
        foreach (var body in new[] { geometry, second })
            foreach (var point in body.Faces.SelectMany(face => face.OuterVertices!))
                point[2] = point[2] > 0 ? 2 + 0.75 * point[0] : wedges ? 0 : 1 + 0.75 * point[0];
        var (dx, dz) = wedges ? (-1.0 / 3, 1.0) : (0.0, 0.0);
        foreach (var point in second.Faces.SelectMany(face => face.OuterVertices!))
            (point[0], point[1], point[2]) = (point[0] + dx, point[1] + 5, point[2] + dz);
        geometry.Faces.AddRange(second.Faces);
        geometry.BrepSolids!.Add(new GeoBrepSolid { FaceIndices = [6, 7, 8, 9, 10, 11], IsClosed = true });

        var host = Measure(recordClass, geometry, typeLayers: width);

        Assert.Equal(listed, Names(host).Contains("Thickness"));
    }

    // A planar cap of the given slope (z = z0 + slope * x) over a span of the given length.
    private static GeoFace SlopedCap(double slope, double z0, double length = 1) => new()
    {
        PlaneSurface = true,
        OuterVertices = [[0, 0, z0], [length, 0, z0 + slope * length], [length, 1, z0 + slope * length], [0, 1, z0]],
    };

    [Fact]
    public void ParallelSlopedCapsAreMeasuredAcrossTheirNormal()
    {
        var geometry = new GeometryData { Faces = [SlopedCap(0.1, 0), SlopedCap(0.1, 1)] };

        Assert.Equal(1 / Math.Sqrt(1.01), ElementBuilder.CapSpacing(geometry)!.Value, 9);
    }

    [Fact]
    public void NearlyParallelCapsOfAnOpenSpanHaveNoConstantSeparation()
    {
        // The normals differ by about 1e-5 rad, inside the angular match, yet the caps part by about 0.1 ft over the span.
        var geometry = new GeometryData { Faces = [SlopedCap(0.1, 0, 10000), SlopedCap(0.10001, 1, 10000)] };

        Assert.Null(ElementBuilder.CapSpacing(geometry));
    }

    [Fact]
    public void CapBetweenTwoPlanesOfAGroupHasNoConstantSeparation()
    {
        // The two outer caps are a foot apart, but the cap at half a foot lies between them and is not at that separation.
        var geometry = new GeometryData { Faces = [SlopedCap(0, 0), SlopedCap(0, 1), SlopedCap(0, 0.5)] };

        Assert.Null(ElementBuilder.CapSpacing(geometry));
    }

    [Theory]
    [InlineData(false, 100d, null, null)]
    [InlineData(false, 0d, null, null)]
    [InlineData(true, 100d, "3657.6 mm", "3352.8 mm")]
    public void FloorProjectElevationsDoNotUseStoredSurveyElevations(bool measured, double surveyShift, string? top, string? bottom)
    {
        Parameter Stored(BuiltInParameter id, double value) => new()
        {
            Id = (int)id, Value = value, StorageType = StorageType.Double, FromNativeFields = true,
        };
        var floor = new Element
        {
            Id = 1, NativeRootClassName = "Floor", CategoryId = (int)BuiltInCategory.OST_Floors,
            SolidSizes = measured ? new HostSolidSizes(1, Top: 12, Bottom: 11) : null,
            Parameters =
            [
                Stored(BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP_SURVEY, 12 + surveyShift),
                Stored(BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM_SURVEY, 11 + surveyShift),
            ],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [floor], ProjectBasePointElevationFeet = 0 });
        var properties = new SceneParameters(document).Read(floor, isType: false);
        string? Text(BuiltInParameter id) => properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)id}")?.Value.Text;

        Assert.Equal(top, Text(BuiltInParameter.STRUCTURAL_ELEVATION_AT_TOP));
        Assert.Equal(bottom, Text(BuiltInParameter.STRUCTURAL_ELEVATION_AT_BOTTOM));
    }

    [Theory]
    [InlineData("Floor", false, 41d)]
    // a cut may take a part of the height, and only floors were compared
    [InlineData("Floor", true, null)]
    [InlineData("Ceiling", false, null)]
    public void UncutFloorWithACurvedSideHasTheAreaOfItsPrism(string recordClass, bool cut, double? area)
    {
        var body = Box(10, 4, 1, volume: 41);
        (body.Faces[2].PlaneSurface, body.Faces[2].AnalyticCylinderAxis) = (false, [0, 0, 1]);
        var sizes = Measure(recordClass, body, cutout: cut).SolidSizes!;
        Assert.Equal(area, sizes.Area is double value ? Math.Round(value, 6) : null);
    }

    [Theory]
    [InlineData(1d, 0d, true)]
    // the body is higher than its layers: it is not level
    [InlineData(0.5, 0d, false)]
    [InlineData(1d, 3d, false)]
    [InlineData(null, 0d, false)]
    public void FloorWithoutCapQuantitiesKeepsItsBodyVolumeAndSpan(double? layers, double basePoint, bool span)
    {
        // a curved side that is no vertical cylinder leaves the slab unmeasured
        var body = Box(10, 4, 1, volume: 39);
        body.Faces[2].PlaneSurface = false;
        var sizes = Measure("Floor", body, typeLayers: layers, basePoint: basePoint).SolidSizes!;
        Assert.Null(sizes.Volume);
        Assert.Equal(39, sizes.BodyVolume!.Value, 6);
        Assert.Equal(span ? (1d, 0d) : null, sizes.LevelSpan);
    }

    private static Element Measure(string recordClass, GeometryData geometry, double width = 0, double? basePoint = 0,
        bool? cutout = false, BuiltInCategory category = BuiltInCategory.OST_Floors, double? layerSum = null, bool releaseRecords = false, double? typeLayers = null,
        int typeBlocks = 1, int occurrenceBlocks = 1, bool hasDriveLine = false, ushort? cutoutClass = null)
    {
        var element = new Element { Id = 1, NativeRootClassName = recordClass, CategoryId = (int)category, Geometry = geometry };
        if (cutout is { } cut)
        {
            var steps = new HostCutSteps();
            if (cut || cutoutClass != null)
            {
                ushort classId = cutoutClass ?? 4137;
                steps.Classify(classId);
                steps.Add((classId, 2, true));
            }
            element.CutOutSteps = steps;
        }
        var state = new ParsingState();
        state.SystemOccurrenceTypeIds[1] = (occurrenceBlocks, 3524, (int)Type);
        if (hasDriveLine) state.OwnWallLocationLines[1] = new() { DirectionVector = [1, 0, 0] };
        if (typeLayers is double layer)
            state.HostTypeCompoundStructures[Type] = (typeBlocks, 1915,
                [new RawCompoundStructureLayer(BitConverter.DoubleToInt64Bits(layer), 0, 0, -1, -1, 0, 0)], null);
        if ((layerSum ?? width) is > 0 and var thickness)
            state.CompoundLayers[Type] = [new CompoundLayer { ThicknessFt = thickness }];
        if (width > 0)
        {
            state.SystemTypeRoots[Type] = (1, 512, null);
            state.OwnSourceBasicWallWidths[Type] = width;
        }
        if (basePoint is double z)
        {
            state.Records[BasePoint] = new ElementRecord { ElemId = BasePoint, CategoryId = (int)BuiltInCategory.OST_ProjectBasePoint };
            state.BasePointCoordinates[BasePoint] = ([0, 0, z], [0, 0, 0]);
        }
        if (releaseRecords) state.ReleaseRecordWalkTables();
        ElementBuilder.MeasureHostSolids(element, state);
        return element;
    }

    private static List<string> Names(Element element) => Properties(element).Select(property => property.Name).ToList();

    private static List<(string Name, string Text)> Properties(Element element) =>
        new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [element] })).Read(element, isType: false)
            .Select(property => (property.Name, property.Value.Text)).ToList();

    /// <summary>A closed box: bottom, top and four sides, wound outward, with the volume of its geometry node.</summary>
    internal static GeometryData Box(double x, double y, double z, double volume)
    {
        double[][] p = [[0, 0, 0], [x, 0, 0], [x, y, 0], [0, y, 0], [0, 0, z], [x, 0, z], [x, y, z], [0, y, z]];
        int[][] loops = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];
        return new GeometryData
        {
            Faces = loops.Select(loop => new GeoFace { PlaneSurface = true, OuterVertices = loop.Select(i => (double[])p[i].Clone()).ToList() }).ToList(),
            BrepSolids = [new GeoBrepSolid { FaceIndices = [0, 1, 2, 3, 4, 5], IsClosed = true }],
            NodeMeasures = [new MeshNodeMeasure(0, 0, volume)],
        };
    }
}
