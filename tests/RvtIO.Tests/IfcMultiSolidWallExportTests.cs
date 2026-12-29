using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.Geometry;
using RvtIO.Geometry.Meshing;
using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>IFC placement, body and height checks for straight walls with one or more solids.</summary>
public class IfcMultiSolidWallExportTests
{
    // A box on [x0,x1] x [0,0.5] and [baseZ, baseZ + height] in feet, faces with normals.
    private static List<GeoFace> Box(double x0, double x1, double height, double baseZ = 0)
    {
        double topZ = baseZ + height;
        double[][] p = [[x0, 0, baseZ], [x1, 0, baseZ], [x1, 0.5, baseZ], [x0, 0.5, baseZ],
            [x0, 0, topZ], [x1, 0, topZ], [x1, 0.5, topZ], [x0, 0.5, topZ]];
        int[][] f = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];
        return f.Select(ix =>
        {
            var ring = ix.Select(i => p[i]).ToList();
            double nx = 0, ny = 0, nz = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i]; var b = ring[(i + 1) % ring.Count];
                nx += (a[1] - b[1]) * (a[2] + b[2]); ny += (a[2] - b[2]) * (a[0] + b[0]); nz += (a[0] - b[0]) * (a[1] + b[1]);
            }
            double area = Math.Sqrt(nx * nx + ny * ny + nz * nz) / 2;
            return new GeoFace { OuterVertices = ring, Normal = [nx / (2 * area), ny / (2 * area), nz / (2 * area)], Area = area };
        }).ToList();
    }

    private static Element Wall(params List<GeoFace>[] solids)
    {
        var shells = new List<GeoBrepSolid>();
        int next = 0;
        foreach (var solid in solids)
        {
            shells.Add(new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(next, solid.Count).ToList() });
            next += solid.Count;
        }
        double[] box = [0, 0, 0, 22, 0.5, solids.Max(solid => solid.Max(face => face.OuterVertices!.Max(point => point[2])))];
        return new Element
        {
            Id = 100, TypeId = 500, CategoryId = -2000011, Category = "OST_Walls", Name = "Wall", IsDiscovered = true,
            Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 }],
            Location = new LocationCurve { CurveType = "Line", StartPoint = [0, 0.25, 0], EndPoint = [10, 0.25, 0], Length = 10 },
            BoundingBox = box,
            Geometry = new GeometryData { BoundingBox = box, Faces = solids.SelectMany(solid => solid).ToList(), BrepSolids = shells },
        };
    }

    private static string Export(Element wall, IfcUnitFamily? unit = null)
    {
        var info = new RevitFileInfo();
        info.Elements.AddRange([wall, new Element { Id = 500, TypeId = -1, CategoryId = -2000011, Name = "Wall type" }]);
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-multi-solid-wall-{Guid.NewGuid():N}.ifc");
        try { new IfcExporter { Profile = IfcProfile.Current, LengthUnit = unit }.Export(info, path); return File.ReadAllText(path); }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static List<string> Entities(string ifc, string type) => Regex.Matches(ifc, $@"^#\d+={type}\(.*\);\s*$", RegexOptions.Multiline)
        .Select(match => match.Value.TrimEnd()).ToList();

    private static string[] Args(string entity) => IfcExporter.SplitStepArguments(entity[(entity.IndexOf('(') + 1)..entity.LastIndexOf(')')]);

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static Dictionary<string, string> ByReference(string ifc) =>
        ifc.Split('\n').Where(line => line.StartsWith('#')).ToDictionary(line => line[..line.IndexOf('=')]);

    [Theory]
    [InlineData(-12.0, null, 304.8)]
    [InlineData(-9.0, null, 304.8)]
    [InlineData(-12.0, IfcUnitFamily.Centimetre, 30.48)]
    public void ConstrainedWall_BaseOffsetIsAppliedOnce(double locationZ, IfcUnitFamily? unit, double unitsPerFoot)
    {
        var wall = Wall(Box(0, 10, 9, baseZ: -12));
        wall.Location!.StartPoint = [0, 0.25, locationZ];
        wall.Location.EndPoint = [10, 0.25, locationZ];
        wall.BoundingBox = wall.Geometry!.BoundingBox = [0, 0, -12, 10, 0.5, -3];
        wall.Parameters.AddRange(
        [
            new Parameter { Id = -1001108, StorageType = StorageType.Double, Value = -3.0 },
            new Parameter { Id = -1001103, StorageType = StorageType.ElementId, Value = 20 },
            new Parameter { Id = -1001105, StorageType = StorageType.Double, Value = 9.0 },
        ]);

        string ifc = Export(wall, unit);
        var entities = ByReference(ifc);
        var occurrence = Args(Assert.Single(Entities(ifc, "IFCWALLSTANDARDCASE")));
        var placement = Args(entities[occurrence[5]]);
        var axis = Args(entities[placement[1]]);
        var origin = Args(entities[axis[0]])[0].Trim('(', ')').Split(',').Select(Number).ToArray();
        double depth = Number(Args(Assert.Single(Entities(ifc, "IFCEXTRUDEDAREASOLID")))[3]);
        Assert.Equal(-12 * unitsPerFoot, origin[2], 6);
        Assert.Equal(-3 * unitsPerFoot, origin[2] + depth, 6);
    }

    // The level is at z = 0 and the location line on it. The parameters give offset .. offset + height, the body is trimmed.
    [Theory]
    [InlineData(-3.0, 12.0, null, 0.0, 9.0)]    // bottom trimmed up to the level: the offset must not be applied again
    [InlineData(-3.0, 12.0, 20, 0.0, 9.0)]      // the same with a top constraint
    [InlineData(-3.0, 40.0, null, 0.0, 9.0)]    // top trimmed as well: the Height parameter says nothing about the body
    [InlineData(-3.0, 12.0, 20, -1.0, 9.0)]     // trimmed by another amount than the offset
    [InlineData(2.0, 10.0, 20, 3.0, 12.0)]      // positive offset
    [InlineData(0.0, 12.0, 20, 8.0, 12.0)]      // no offset at all
    [InlineData(-3.0, 12.0, 20, -3.0, 9.0)]     // untrimmed walls keep their place
    [InlineData(2.0, 10.0, 20, 2.0, 12.0)]
    [InlineData(0.0, 12.0, null, 0.0, 12.0)]
    public void TrimmedWall_BaseAndDepthComeFromTheSameBody(
        double offset, double height, int? topLevel, double bodyBottom, double bodyTop)
    {
        var wall = Wall(Box(0, 10, bodyTop - bodyBottom, baseZ: bodyBottom));
        wall.BoundingBox = wall.Geometry!.BoundingBox = [0, 0, bodyBottom, 10, 0.5, bodyTop];
        wall.Parameters.AddRange(
        [
            new Parameter { Id = -1001108, StorageType = StorageType.Double, Value = offset },
            new Parameter { Id = -1001103, StorageType = StorageType.ElementId, Value = topLevel ?? -1 },
            new Parameter { Id = -1001105, StorageType = StorageType.Double, Value = height },
        ]);

        string ifc = Export(wall);
        var entities = ByReference(ifc);
        var occurrence = Args(Assert.Single(Entities(ifc, "IFCWALLSTANDARDCASE")));
        var frame = Args(entities[Args(entities[occurrence[5]])[1]]);
        double baseZ = Number(Args(entities[frame[0]])[0].Trim('(', ')').Split(',')[2]);
        double depth = Number(Args(Assert.Single(Entities(ifc, "IFCEXTRUDEDAREASOLID")))[3]);
        Assert.Equal(bodyBottom * 304.8, baseZ, 6);
        Assert.Equal(bodyTop * 304.8, baseZ + depth, 6);
    }

    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(true, 0, 0)]
    [InlineData(false, 0, 0.005)]
    [InlineData(true, 0.005, 0.005)]
    public void FullHeightGap_ExportsBothWallPieces(bool reverseSolidOrder, double startInsetFeet, double endInsetFeet)
    {
        // A world coordinate adds the rounded placement and the rounded local coordinate.
        const double toleranceMm = FacetedShell.IfcGeometryPrecisionMetres * 1000;
        double bodyEndFeet = 20 - endInsetFeet;
        var end = Box(startInsetFeet, 0.2, 14);
        var other = Box(8, bodyEndFeet, 14);
        var wall = reverseSolidOrder ? Wall(other, end) : Wall(end, other);
        wall.Location!.EndPoint = [20, 0.25, 0];
        wall.Location.Length = 20;
        wall.BoundingBox = wall.Geometry!.BoundingBox = [startInsetFeet, 0, 0, bodyEndFeet, 0.5, 14];
        wall.OwnWallTrimmedAxis = reverseSolidOrder
            ? [[8, 0.25, 0], [bodyEndFeet, 0.25, 0]]
            : [[startInsetFeet, 0.25, 0], [0.2, 0.25, 0]];

        string ifc = Export(wall);
        var entities = ByReference(ifc);
        var occurrence = Args(Assert.Single(Entities(ifc, "IFCWALL")));
        var placement = Args(entities[occurrence[5]]);
        var frame = Args(entities[placement[1]]);
        double originX = Number(Args(entities[frame[0]])[0].Trim('(', ')').Split(',')[0]);
        Assert.Equal(startInsetFeet * 304.8, originX, tolerance: toleranceMm);
        var reps = Args(entities[occurrence[6]])[2].Trim('(', ')').Split(',').Select(id => Args(entities[id])).ToList();
        var body = Assert.Single(reps, rep => rep[1] == "'Body'");
        Assert.Equal("'Brep'", body[2]);
        var axis = Assert.Single(reps, rep => rep[1] == "'Axis'");
        var trim = Args(entities[axis[3].Trim('(', ')')]);
        double axisEndX = Number(Args(entities[trim[2].Trim('(', ')')])[0].Trim('(', ')').Split(',')[0]);
        Assert.Equal(bodyEndFeet * 304.8, originX + axisEndX, tolerance: toleranceMm);
        var pieces = body[3].Trim('(', ')').Split(',').Select(AlongExtent).OrderBy(bounds => bounds.Min).ToArray();
        Assert.Equal(2, pieces.Length);
        Assert.Equal(startInsetFeet * 304.8, pieces[0].Min, tolerance: toleranceMm);
        Assert.Equal(0.2 * 304.8, pieces[0].Max, tolerance: toleranceMm);
        Assert.Equal(8 * 304.8, pieces[1].Min, tolerance: toleranceMm);
        Assert.Equal(bodyEndFeet * 304.8, pieces[1].Max, tolerance: toleranceMm);

        (double Min, double Max) AlongExtent(string brep)
        {
            var xCoordinates = Args(entities[Args(entities[brep])[0]])[0].Trim('(', ')').Split(',')
                .Select(face => Args(entities[face])[0].Trim('(', ')'))
                .Select(bound => Args(entities[bound])[0])
                .SelectMany(loop => Args(entities[loop])[0].Trim('(', ')').Split(','))
                .Select(point => Number(Args(entities[point])[0].Trim('(', ')').Split(',')[0])).ToArray();
            return (originX + xCoordinates.Min(), originX + xCoordinates.Max());
        }
    }

    // Revit stores the pieces of an edited profile as disjoint shells of one solid. The profile helper of the wall tells them from a
    // wall that a full-height opening cuts in two: that one has no such helper and stays the whole IfcWallStandardCase.
    [Theory]
    [InlineData(0.0, 14.0, 0.0, 14.0)]
    [InlineData(0.0, 14.0, 0.0, 11.0)]      // pieces of different height
    [InlineData(0.0, 4.0, 8.0, 14.0)]       // pieces at different levels
    public void SplitProfile_ExportsEveryPieceOfTheSolid(double bottomA, double topA, double bottomB, double topB)
    {
        var faces = Box(0, 0.2, topA - bottomA, bottomA).Concat(Box(8, 20, topB - bottomB, bottomB)).ToList();
        Element SplitWall()
        {
            var split = Wall(faces);
            split.Location!.EndPoint = [20, 0.25, 0];
            split.Location.Length = 20;
            split.BoundingBox = split.Geometry!.BoundingBox = [0, 0, 0, 20, 0.5, Math.Max(topA, topB)];
            // the end faces of the first piece alone, which is how the wall became a 6 cm sliver
            split.OwnWallTrimmedAxis = [[0, 0.25, 0], [0.2, 0.25, 0]];
            return split;
        }
        var wall = SplitWall();
        wall.OwnWallHelper = new(3524, true, true, [4, 4], OutlineCount: 2);

        string ifc = Export(wall);

        Assert.Single(Entities(ifc, "IFCWALL"));
        Assert.Empty(Entities(ifc, "IFCWALLSTANDARDCASE"));
        Assert.Empty(Entities(ifc, "IFCEXTRUDEDAREASOLID"));
        var entities = ByReference(ifc);
        var pieces = Entities(ifc, "IFCFACETEDBREP").Select(Bounds).OrderBy(box => box.X0).ToArray();
        Assert.Equal(2, pieces.Length);
        AssertBox(pieces[0], 0, 0.2, bottomA, topA);
        AssertBox(pieces[1], 8, 20, bottomB, topB);
        var trim = Args(Assert.Single(Entities(ifc, "IFCTRIMMEDCURVE")));
        Assert.Equal(20 * 304.8, Number(Args(entities[trim[2].Trim('(', ')')])[0].Trim('(', ')').Split(',')[0]), 6);

        // the same body without the helper, or with a hole as the second loop, is not a split profile
        foreach (var helper in new RvtIO.Parsing.TfBlockDeserializer.OwnWallHelperInput[] { new(3524, false, false, []), new(3524, true, true, [4, 4], 1) })
        {
            wall = SplitWall();
            wall.OwnWallHelper = helper;
            Assert.Single(Entities(Export(wall), "IFCWALLSTANDARDCASE"));
        }

        void AssertBox((double X0, double X1, double Z0, double Z1) box, double x0, double x1, double z0, double z1)
        {
            const double toleranceMm = FacetedShell.IfcGeometryPrecisionMetres * 1000;
            Assert.Equal(x0 * 304.8, box.X0, tolerance: toleranceMm);
            Assert.Equal(x1 * 304.8, box.X1, tolerance: toleranceMm);
            Assert.Equal(z0 * 304.8, box.Z0, tolerance: toleranceMm);
            Assert.Equal(z1 * 304.8, box.Z1, tolerance: toleranceMm);
        }

        (double X0, double X1, double Z0, double Z1) Bounds(string brep)
        {
            var points = Args(entities[Args(brep)[0]])[0].Trim('(', ')').Split(',')
                .Select(face => Args(entities[Args(entities[face])[0].Trim('(', ')')])[0])
                .SelectMany(loop => Args(entities[loop])[0].Trim('(', ')').Split(','))
                .Select(point => Args(entities[point])[0].Trim('(', ')').Split(',').Select(Number).ToArray()).ToArray();
            return (points.Min(p => p[0]), points.Max(p => p[0]), points.Min(p => p[2]), points.Max(p => p[2]));
        }
    }

    [Fact]
    public void SplitProfile_WritesNetVolumeOfTheStoredSolid()
    {
        var faces = Box(0, 0.2, 14).Concat(Box(8, 20, 14)).ToList();
        int marker = 0;
        foreach (var face in faces)
        {
            face.GeometryNode = 1;
            face.SourceFace = (uint)++marker;
        }
        var wall = Wall(faces);
        wall.Location!.EndPoint = [20, 0.25, 0];
        wall.Location.Length = 20;
        wall.BoundingBox = wall.Geometry!.BoundingBox = [0, 0, 0, 20, 0.5, 14];
        wall.Geometry.NodeMeasures = [new MeshNodeMeasure(1, 200, 85.4)];
        wall.Geometry.MeshNodes = [new GeometryNode(1, 0,
            Enumerable.Range(1, faces.Count).Select(i => new BrFace { Marker = i, SurfaceKind = SurfaceKind.Plane, Loops = [] }).ToList(), 1)
            { SourceMeasures = (200, 85.4) }];
        wall.OwnWallHelper = new(3524, true, true, [4, 4], OutlineCount: 2);

        string ifc = Export(wall);

        Assert.Single(Entities(ifc, "IFCWALL"));
        var quantity = Args(Assert.Single(Entities(ifc, "IFCQUANTITYVOLUME")));
        Assert.Equal("'NetVolume'", quantity[0]);
        Assert.Equal(85.4 * Math.Pow(0.3048, 3), Number(quantity[3]), 6);
        Assert.Empty(Entities(ifc, "IFCQUANTITYAREA"));
        Assert.Empty(Entities(ifc, "IFCQUANTITYLENGTH"));
    }

    [Fact]
    public void ExtrusionDepthAndHeight_AreThoseOfTheFirstSolid()
    {
        // two rectangular solids, 3 ft and 6 ft high: the wall is the extrusion of the first one
        string ifc = Export(Wall(Box(0, 10, 3), Box(12, 22, 6)));

        var wall = Assert.Single(Entities(ifc, "IFCWALLSTANDARDCASE"));
        Assert.NotNull(wall);
        var solid = Assert.Single(Entities(ifc, "IFCEXTRUDEDAREASOLID"));
        Assert.Equal(3 * 304.8, Number(Args(solid)[3]), 6);
        var height = Assert.Single(Entities(ifc, "IFCQUANTITYLENGTH"), quantity => Args(quantity)[0] == "'Height'");
        Assert.Equal(3 * 304.8, Number(Args(height)[3]), 6);
    }

    [Fact]
    public void OtherSolidsOfTheWall_ClosedOrNot_DoNotChangeTheDepthOrTheHeight()
    {
        // the second solid, 6 ft high, has no top face: it is open, and it is not the solid the wall is extruded from
        var tall = Box(12, 22, 6);
        tall.RemoveAt(1);
        var wall = Wall(Box(0, 10, 3), tall);
        wall.Geometry!.BrepSolids![1].IsClosed = false;

        string ifc = Export(wall);

        Assert.Single(Entities(ifc, "IFCWALLSTANDARDCASE"));
        var solid = Assert.Single(Entities(ifc, "IFCEXTRUDEDAREASOLID"));
        Assert.Equal(3 * 304.8, Number(Args(solid)[3]), 6);
        var height = Assert.Single(Entities(ifc, "IFCQUANTITYLENGTH"), quantity => Args(quantity)[0] == "'Height'");
        Assert.Equal(3 * 304.8, Number(Args(height)[3]), 6);
    }

    [Fact]
    public void WallOfOneSolid_KeepsItsHeightAsDepthAndHeight()
    {
        string ifc = Export(Wall(Box(0, 10, 6)));

        var solid = Assert.Single(Entities(ifc, "IFCEXTRUDEDAREASOLID"));
        Assert.Equal(6 * 304.8, Number(Args(solid)[3]), 6);
        var height = Assert.Single(Entities(ifc, "IFCQUANTITYLENGTH"), quantity => Args(quantity)[0] == "'Height'");
        Assert.Equal(6 * 304.8, Number(Args(height)[3]), 6);
    }
}
