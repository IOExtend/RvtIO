using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.Geometry;
using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The current profile writes the faces of a planar solid one IfcFace per connected region of a serialized Face:
/// the outer loop of the region is the outer bound, its holes are the other bounds, in the order of the file.</summary>
public class IfcExporterCurrentFaceBoundsTests
{
    private static List<double[]> Square(double min, double max, bool counterClockwise = true)
    {
        var ring = new List<double[]> { new[] { min, min, 0.0 }, new[] { max, min, 0.0 }, new[] { max, max, 0.0 }, new[] { min, max, 0.0 } };
        if (!counterClockwise) ring.Reverse();
        return ring;
    }

    private static double SignedArea(IReadOnlyList<double[]> ring)
    {
        double sum = 0;
        for (int index = 0; index < ring.Count; index++)
        {
            var a = ring[index];
            var b = ring[(index + 1) % ring.Count];
            sum += a[0] * b[1] - b[0] * a[1];
        }
        return sum / 2;
    }

    [Fact]
    public void FaceWithAHole_TheLoopListedFirstIsTheOuterBound()
    {
        var outer = Square(0, 4);
        var hole = Square(1, 3, counterClockwise: false);
        var faces = IfcExporter.FaceBoundsCurrent([new GeoFace { OuterVertices = outer, InnerVertices = [hole] }], [outer, hole]);

        Assert.NotNull(faces);
        var bounds = Assert.Single(faces);
        Assert.Equal([true, false], bounds.Select(bound => bound.IsOuter));
        Assert.Equal(16.0, SignedArea(bounds[0].Ring));
        Assert.Equal(-4.0, SignedArea(bounds[1].Ring));
    }

    [Fact]
    public void FaceWithAHole_TheHoleListedFirstStaysFirstAndTheOuterLoopIsTheOuterBound()
    {
        var outer = Square(0, 4);
        var hole = Square(1, 3, counterClockwise: false);
        var faces = IfcExporter.FaceBoundsCurrent([new GeoFace { OuterVertices = outer, InnerVertices = [hole] }], [hole, outer]);

        Assert.NotNull(faces);
        var bounds = Assert.Single(faces);
        Assert.Equal([false, true], bounds.Select(bound => bound.IsOuter));   // the file order is kept, not the outer loop first
        Assert.Equal(-4.0, SignedArea(bounds[0].Ring));
        Assert.Equal(16.0, SignedArea(bounds[1].Ring));
    }

    [Fact]
    public void DisjointCoplanarRegionsOfOneFace_AreFacesOfTheirOwnWithTheWindingOfTheShell()
    {
        var first = Square(0, 1);
        var second = Square(3, 4, counterClockwise: false);
        var faces = IfcExporter.FaceBoundsCurrent(
            [new GeoFace { OuterVertices = first }, new GeoFace { OuterVertices = second }], [second, first]);

        Assert.NotNull(faces);
        Assert.Equal(2, faces.Count);
        Assert.All(faces, bounds => Assert.True(Assert.Single(bounds).IsOuter));
        Assert.Equal([1.0, -1.0], faces.Select(bounds => SignedArea(bounds[0].Ring)));
    }

    [Fact]
    public void RegionsWithHolesAndAnIsland_KeepTheirOwnHolesWhateverTheOrderOfTheLoops()
    {
        var outer = Square(0, 10);
        var hole = Square(1, 9, counterClockwise: false);
        var island = Square(2, 8);
        var islandHole = Square(3, 7, counterClockwise: false);
        var other = Square(20, 24);
        var otherHole = Square(21, 23, counterClockwise: false);
        List<List<double[]>> loops = [otherHole, island, hole, other, islandHole, outer];
        var faces = IfcExporter.FaceBoundsCurrent(
            [new GeoFace { OuterVertices = outer, InnerVertices = [hole] }, new GeoFace { OuterVertices = other, InnerVertices = [otherHole] },
             new GeoFace { OuterVertices = island, InnerVertices = [islandHole] }], loops);

        Assert.NotNull(faces);
        Assert.Equal([[-64.0, 100.0], [-4.0, 16.0], [36.0, -16.0]], faces.Select(bounds => bounds.Select(bound => SignedArea(bound.Ring)).ToArray()));
        Assert.Equal([[false, true], [false, true], [true, false]], faces.Select(bounds => bounds.Select(bound => bound.IsOuter).ToArray()));

        // the same loops grouped by geometry alone, as the literal room body does
        var regions = GeometryValidation.CoplanarRegions(loops);
        Assert.Equal([1, 3, 5], regions.Select(region => region.Outer));
        Assert.Equal([[4], [0], [2]], regions.Select(region => region.Holes.ToArray()));
    }

    [Fact]
    public void CoplanarRegions_LoopsThatTouchAreHolesOnlyWhenTheyLieInside()
    {
        var outer = Square(0, 4);
        var holeAtTheCorner = Square(0, 2, counterClockwise: false);
        var besideTheCorner = Square(4, 6);
        List<double[]> notched = [[10, 0, 0], [16, 0, 0], [16, 6, 0], [14, 6, 0], [14, 2, 0], [12, 2, 0], [12, 6, 0], [10, 6, 0]];
        List<double[]> inTheNotch = [[12, 2, 0], [14, 2, 0], [14, 6, 0], [12, 6, 0]];
        var regions = GeometryValidation.CoplanarRegions([holeAtTheCorner, outer, besideTheCorner, notched, inTheNotch]);
        Assert.Equal([1, 2, 3, 4], regions.Select(region => region.Outer));
        Assert.Equal([[0], [], [], []], regions.Select(region => region.Holes.ToArray()));
        Assert.Empty(GeometryValidation.CoplanarRegions([]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CoplanarRegions_WorkInEveryPlane(int axis)
    {
        List<double[]> Turned(List<double[]> ring) => ring.Select(point => axis switch
        {
            0 => new[] { 5.0, point[0], point[1] },
            1 => new[] { point[0], 5.0, point[1] },
            _ => new[] { point[0], point[1], 5.0 },
        }).ToList();
        var regions = GeometryValidation.CoplanarRegions([Turned(Square(1, 3)), Turned(Square(0, 4)), Turned(Square(6, 7))]);
        Assert.Equal([1, 2], regions.Select(region => region.Outer));
        Assert.Equal([[0], []], regions.Select(region => region.Holes.ToArray()));
    }

    [Fact]
    public void RegionsThatAreNotTheLoopsOfTheSerializedFace_GiveNoBounds()
    {
        var region = Square(0, 1);
        Assert.Null(IfcExporter.FaceBoundsCurrent([new GeoFace { OuterVertices = region }], [Square(5, 6)]));
        Assert.Null(IfcExporter.FaceBoundsCurrent([new GeoFace { OuterVertices = region }], [region, Square(5, 6)]));   // a loop no region has
        Assert.Null(IfcExporter.FaceBoundsCurrent([new GeoFace { OuterVertices = region }], []));
    }

    [Fact]
    public void AllVerticesStrictlyInside_ABoundaryVertexIsNotInside()
    {
        var outer = Square(0, 4);
        Assert.True(GeometryValidation.AllVerticesStrictlyInside(Square(1, 3), outer));
        Assert.False(GeometryValidation.AllVerticesStrictlyInside(Square(5, 6), outer));
        Assert.False(GeometryValidation.AllVerticesStrictlyInside(Square(0, 2), outer));   // shares the corner with the outer loop
        Assert.False(GeometryValidation.AllVerticesStrictlyInside(Square(2, 6), outer));   // one vertex inside, the others out
        // a polygon of a vertical plane: the projection drops the axis along which the plane is flat
        var wall = new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 0.0, 4, 0 }, new[] { 0.0, 4, 4 }, new[] { 0.0, 0, 4 } };
        var window = new List<double[]> { new[] { 0.0, 1, 1 }, new[] { 0.0, 3, 1 }, new[] { 0.0, 3, 3 }, new[] { 0.0, 1, 3 } };
        Assert.True(GeometryValidation.AllVerticesStrictlyInside(window, wall));
        Assert.False(GeometryValidation.AllVerticesStrictlyInside(wall, window));
    }


    private static readonly double[][] Corners = [[0, 0, 0], [4, 0, 0], [4, 3, 0], [0, 3, 0], [0, 0, 2], [4, 0, 2], [4, 3, 3], [0, 3, 3]];

    private static GeoFace Face(IEnumerable<double[]> ring, int node, uint source = 0, IReadOnlyList<List<double[]>>? loops = null)
    {
        var vertices = ring.Select(point => (double[])point.Clone()).ToList();
        return new GeoFace { OuterVertices = vertices, GeometryNode = node, SourceFace = source, SourceLoops = loops ?? (source == 0 ? null : [vertices]) };
    }

    // The box of Corners (its top slopes, so the solid stays a Brep) whose bottom is two regions of ONE serialized Face
    // (handle 11, two loops): the halves x<2 and x>2, the front and back faces carry the point between them.
    private static GeometryData BoxWithASplitBottom()
    {
        double[] p(int index) => Corners[index];
        double[] middleFront = [2, 0, 0], middleBack = [2, 3, 0];
        var left = new List<double[]> { p(0), middleFront, middleBack, p(3) };
        var right = new List<double[]> { middleFront, p(1), p(2), middleBack };
        List<List<double[]>> bottomLoops = [left, right];
        var faces = new List<GeoFace>
        {
            Face(left, 1, 11, bottomLoops),
            Face(right, 1, 11, bottomLoops),
            Face([p(4), p(5), p(6), p(7)], 1, 12),
            Face([p(0), middleFront, p(1), p(5), p(4)], 1, 13),
            Face([p(2), middleBack, p(3), p(7), p(6)], 1, 14),
            Face([p(1), p(2), p(6), p(5)], 1, 15),
            Face([p(3), p(0), p(4), p(7)], 1, 16),
        };
        return new GeometryData
        {
            BoundingBox = [0, 0, 0, 4, 3, 3], Faces = faces,
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
        };
    }

    private static Element Product(GeometryData geometry) => new()
    {
        Id = 100, TypeId = 0, SuperInstanceId = 999, IsDiscovered = true, CategoryId = -2000151, Category = "OST_GenericModel",
        Name = "Product 100", References = [3],
        Parameters = [new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 3 }],
        BoundingBox = geometry.BoundingBox, Geometry = geometry,
    };

    private static string Export(IfcProfile version, GeometryData geometry)
    {
        var info = new RevitFileInfo();
        info.Elements.Add(Product(geometry));
        string path = Path.Combine(Path.GetTempPath(), $"revitreader-bounds-{Guid.NewGuid():N}.ifc");
        try
        {
            new IfcExporter { Profile = version }.Export(info, path);
            return File.ReadAllText(path);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static List<int> FacesPerClosedShell(string ifc, out List<int> boundsPerFace)
    {
        var shellFaces = Regex.Matches(ifc, @"=IFCCLOSEDSHELL\(\(([^)]*)\)\);").Select(match => match.Groups[1].Value.Split(',').Length).ToList();
        boundsPerFace = Regex.Matches(ifc, @"=IFCFACE\(\(([^)]*)\)\);").Select(match => match.Groups[1].Value.Split(',').Length).ToList();
        return shellFaces;
    }

    [Fact]
    public void ExportCurrent_TwoRegionsOfOneSerializedFace_AreTwoIfcFaces()
    {
        string ifc = Export(IfcProfile.Current, BoxWithASplitBottom());

        Assert.Equal([7], FacesPerClosedShell(ifc, out var bounds));
        Assert.All(bounds, count => Assert.Equal(1, count));
        Assert.Equal(7, Regex.Matches(ifc, @"=IFCFACEOUTERBOUND\(").Count);   // one outer bound per face
        Assert.DoesNotContain("=IFCFACEBOUND(", ifc);
    }

    // The bounds of every IfcFace with the points of their polygons.
    private static List<List<(bool IsOuter, List<double[]> Ring)>> ReadFaces(string ifc)
    {
        var points = Regex.Matches(ifc, @"#(\d+)=IFCCARTESIANPOINT\(\(([^,)]*),([^,)]*),([^)]*)\)\);").ToDictionary(match => match.Groups[1].Value,
            match => Enumerable.Range(2, 3).Select(group => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture)).ToArray());
        var loops = Regex.Matches(ifc, @"#(\d+)=IFCPOLYLOOP\(\(([^)]*)\)\);").ToDictionary(match => match.Groups[1].Value,
            match => match.Groups[2].Value.Split(',').Select(token => points[token[1..]]).ToList());
        var bounds = Regex.Matches(ifc, @"#(\d+)=(IFCFACEOUTERBOUND|IFCFACEBOUND)\(#(\d+),\.T\.\);").ToDictionary(match => match.Groups[1].Value,
            match => (IsOuter: match.Groups[2].Value == "IFCFACEOUTERBOUND", Ring: loops[match.Groups[3].Value]));
        return Regex.Matches(ifc, @"=IFCFACE\(\(([^)]*)\)\);")
            .Select(match => match.Groups[1].Value.Split(',').Select(token => bounds[token[1..]]).ToList()).ToList();
    }

    private static GeometryData BoxWithATouchingHole(bool sameWinding, bool withSliverRegion = false)
    {
        var outer = new List<double[]> { new[] { 0d, 0, 0 }, new[] { 4d, 0, 0 }, new[] { 4d, 4, 0 }, new[] { 0d, 4, 0 } };
        var triangle = new List<double[]> { new[] { 1d, 1, 0 }, new[] { 2d, 0, 0 }, new[] { 3d, 1, 0 } };
        if (!sameWinding) triangle.Reverse();
        List<List<double[]>> loops = [outer, triangle];
        var regions = GRepParserV2.ClassifyCoplanarRings(loops, exactPredicates: true);
        var faces = new List<GeoFace>();
        foreach (var region in regions)
            faces.Add(new GeoFace
            {
                OuterVertices = region.Outer, InnerVertices = region.Holes.Count > 0 ? region.Holes : null,
                GeometryNode = 1, SourceFace = 11, SourceLoops = loops,
            });
        faces.Add(Face([[0, 0, 2], [4, 0, 2], [4, 4, 3], [0, 4, 3]], 1, 12));
        faces.Add(Face([[0, 0, 0], [4, 0, 0], [4, 0, 2], [0, 0, 2]], 1, 13));
        faces.Add(Face([[4, 0, 0], [4, 4, 0], [4, 4, 3], [4, 0, 2]], 1, 14));
        faces.Add(Face([[4, 4, 0], [0, 4, 0], [0, 4, 3], [4, 4, 3]], 1, 15));
        faces.Add(Face([[0, 4, 0], [0, 0, 0], [0, 0, 2], [0, 4, 3]], 1, 16));
        if (withSliverRegion)
        {
            // a second region of the same Face, with an inner loop of no area
            var square = Square(6, 8);
            List<double[]> sliver = [[6.5, 7, 0], [7, 7, 0], [7.5, 7, 0]];
            loops.AddRange([square, sliver]);
            faces.Add(new GeoFace { OuterVertices = square, InnerVertices = [sliver], GeometryNode = 1, SourceFace = 11, SourceLoops = loops });
        }
        return new GeometryData
        {
            BoundingBox = [0, 0, 0, 8, 8, 3], Faces = faces,
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExportCurrent_HoleTouchingItsOutline_IsAnInnerBoundOfItsRegion(bool sameWinding)
    {
        var geometry = BoxWithATouchingHole(sameWinding);
        var bottomLoops = geometry.Faces[0].SourceLoops!;
        var split = GRepParserV2.ClassifyCoplanarRings(bottomLoops, exactPredicates: true);
        Assert.Equal(2, split.Count);
        Assert.All(split, region => Assert.Empty(region.Holes));
        var grouped = Assert.Single(GeometryValidation.CoplanarRegions(bottomLoops));
        Assert.Equal(0, grouped.Outer);
        Assert.Equal([1], grouped.Holes);

        string ifc = Export(IfcProfile.Current, geometry);

        var bottom = Assert.Single(ReadFaces(ifc), face => face.All(bound => bound.Ring.All(point => point[2] == 0)));
        Assert.Equal([true, false], bottom.Select(bound => bound.IsOuter));
        double unit = bottom[0].Ring.Max(point => point[0]) / 4;
        Assert.Equal(16.0, SignedArea(bottom[0].Ring) / (unit * unit), 6);
        Assert.Equal(-1.0, SignedArea(bottom[1].Ring) / (unit * unit), 6);
    }

    [Fact]
    public void ExportCurrent_InnerLoopWithoutArea_IsLeftOutAndItsRegionIsStillWritten()
    {
        string ifc = Export(IfcProfile.Current, BoxWithATouchingHole(sameWinding: false, withSliverRegion: true));

        var bottom = ReadFaces(ifc).Where(face => face.All(bound => bound.Ring.All(point => point[2] == 0))).ToList();
        Assert.Equal([[true, false], [true]], bottom.Select(face => face.Select(bound => bound.IsOuter).ToArray()));
        double unit = bottom[0][0].Ring.Max(point => point[0]) / 4;
        Assert.Equal([[16.0, -1.0], [4.0]],
            bottom.Select(face => face.Select(bound => Math.Round(SignedArea(bound.Ring) / (unit * unit), 6)).ToArray()));
    }

    // Three bodies of one solid that stand on one serialized Face (handle 11): a ring, a pillar inside the hole of the ring and
    // a second ring beside them. The tops slope, so the solid stays a Brep.
    private static GeometryData RingsAndAPillarOnOneFace()
    {
        var faces = new List<GeoFace>();
        uint handle = 20;
        static double[] Up(double[] point) => [point[0], point[1], 5 + point[1] / 4];
        static List<double[]> Reversed(IEnumerable<double[]> ring) => ring.Reverse().ToList();
        // the loops of the bottom as the file lists them: no region is contiguous and holes come before their outer loops
        List<double[]> hole = Square(1, 9), pillar = Reversed(Square(3, 7)), outer = Reversed(Square(0, 10)),
            otherHole = Square(21, 23), other = Reversed(Square(20, 24));
        List<List<double[]>> bottomLoops = [otherHole, hole, pillar, outer, other];
        foreach (var (outside, inside) in new[] { (outer, hole), (pillar, null), (other, otherHole) })
        {
            var bottom = Face(outside, 1, 11, bottomLoops);
            var top = Face(Reversed(outside).Select(Up), 1, ++handle);
            if (inside != null)
            {
                bottom.InnerVertices = [inside];
                top.InnerVertices = [Reversed(inside).Select(Up).ToList()];
                top.SourceLoops = [top.OuterVertices!, top.InnerVertices[0]];
            }
            faces.Add(bottom);
            faces.Add(top);
            foreach (var ring in new[] { outside, inside })
                for (int index = 0; index < (ring?.Count ?? 0); index++)
                {
                    double[] a = ring![index], b = ring[(index + 1) % ring.Count];
                    faces.Add(Face([b, a, Up(a), Up(b)], 1, ++handle));
                }
        }
        return new GeometryData
        {
            BoundingBox = [0, 0, 0, 24, 24, 11], Faces = faces,
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }],
        };
    }

    [Fact]
    public void ExportCurrent_EveryBoundLiesInsideTheOuterBoundOfItsFace()
    {
        string ifc = Export(IfcProfile.Current, RingsAndAPillarOnOneFace());

        var faces = ReadFaces(ifc);

        foreach (var face in faces)
        {
            var outer = Assert.Single(face, bound => bound.IsOuter).Ring;
            Assert.All(face.Where(bound => !bound.IsOuter), bound => Assert.True(GeometryValidation.AllVerticesStrictlyInside(bound.Ring, outer)));
        }

        // the bottom: every region once, each hole with its own region and turned the other way, the regions wound alike
        double foot = faces.Max(face => face.Max(bound => bound.Ring.Max(point => point[0]))) / 24;   // the bodies are 24 feet wide
        var bottom = faces.Where(face => face.All(bound => bound.Ring.All(point => point[2] == bound.Ring[0][2])))
            .Select(face => face.OrderByDescending(bound => bound.IsOuter)
                .Select(bound => Math.Round(SignedArea(bound.Ring) / (foot * foot), 6)).ToArray())
            .OrderBy(areas => areas[0]).ThenBy(areas => areas.Length);
        Assert.Equal([[-100.0, 64.0], [-16.0], [-16.0, 4.0]], bottom);
    }

    [Fact]
    public void ExportLegacy_KeepsEveryRegionAsAFaceOfItsOwn()
    {
        string ifc = Export(IfcProfile.Legacy, BoxWithASplitBottom());

        Assert.Equal([7], FacesPerClosedShell(ifc, out var bounds));
        Assert.All(bounds, count => Assert.Equal(1, count));
        Assert.DoesNotContain("=IFCFACEBOUND(", ifc);
    }

    // Two disjoint boxes, one serialized solid or two; the faces carry the given Geometry node (0: they know none).
    private static GeometryData TwoDisjointBoxes(int node, bool oneSolid = true)
    {
        int[][] rings = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];
        var faces = new List<GeoFace>();
        for (int box = 0; box < 2; box++)
            faces.AddRange(rings.Select(ring => Face(ring.Select(index => new[] { Corners[index][0] + 10 * box, Corners[index][1], Corners[index][2] }), node)));
        return new GeometryData
        {
            BoundingBox = [0, 0, 0, 14, 3, 3], Faces = faces,
            BrepSolids = oneSolid
                ? [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, faces.Count).ToList() }]
                : [new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(0, 6).ToList() },
                   new GeoBrepSolid { IsClosed = true, FaceIndices = Enumerable.Range(6, 6).ToList() }],
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExportCurrent_ShellsOfAGeometryWithoutNodes_AreOneItem(bool oneSolid)
    {
        // a wall has one Geometry node however many solids its GRep holds
        string ifc = Export(IfcProfile.Current, TwoDisjointBoxes(node: 0, oneSolid));

        Assert.Single(Regex.Matches(ifc, @"=IFCFACETEDBREP\("));
        Assert.Equal([12], FacesPerClosedShell(ifc, out _));
    }

    [Fact]
    public void ExportCurrent_ShellsOfOneNode_AreOneItemAsBefore()
    {
        string ifc = Export(IfcProfile.Current, TwoDisjointBoxes(node: 1));

        Assert.Single(Regex.Matches(ifc, @"=IFCFACETEDBREP\("));
        Assert.Equal([12], FacesPerClosedShell(ifc, out _));
    }

    [Fact]
    public void ExportLegacy_ShellsOfOneSerializedSolid_AreItemsOfTheirOwn()
    {
        string ifc = Export(IfcProfile.Legacy, TwoDisjointBoxes(node: 0));

        Assert.Equal(2, Regex.Matches(ifc, @"=IFCFACETEDBREP\(").Count);
    }
}
