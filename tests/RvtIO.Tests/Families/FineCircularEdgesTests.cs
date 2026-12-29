using System.Reflection;
using RvtIO.Internal;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests.Families;

public sealed class FineCircularEdgesTests
{
    private static RvtDocument Open(string path, bool fine) =>
        RvtDocument.Open(path, new() { R22Layout = true, FineCircularEdges = fine });

    private static int Faces(RvtDocument document) =>
        document.RawData.Elements.Sum(element => element.Geometry?.Faces.Count ?? 0);

    // The faces of the file that each element draws, in however many pieces. A face is told by its element, the Geometry node that
    // owns it and its handle: a placed copy keeps the handle of the face it copies (in its mesh marker), and appending it gives
    // its faces a node of their own, so two nodes of one element can own faces with the same handle. Both reads give the elements
    // in the order of the file.
    private static IEnumerable<(int Element, int Node, uint Face)> SourceFaces(RvtDocument document) =>
        document.RawData.Elements.SelectMany((element, index) => SourceFaces(element.Geometry, index));

    private static IEnumerable<(int Element, int Node, uint Face)> SourceFaces(RvtIO.Model.GeometryData? geometry, int element) =>
        (geometry?.Faces ?? []).Select(face => (element, face.GeometryNode, face.SourceFace != 0 ? face.SourceFace : face.MeshMarker));

    // The corners of the faces that lie on the supporting circle of a circular edge of their face (not only on its span).
    private static int PointsOnSupportingCircles(RvtDocument document) =>
        document.RawData.Elements.SelectMany(element => element.Geometry?.Faces ?? [])
            .Where(face => face.MeshArcs is { Count: > 0 })
            .Sum(face => (face.OuterVertices ?? []).Concat((face.InnerVertices ?? []).SelectMany(ring => ring))
                .Count(point => face.MeshArcs!.Any(arc => OnSupportingCircle(arc, point))));

    private static bool OnSupportingCircle(Arc arc, double[] point)
    {
        double[] d = [point[0] - arc.Centre[0], point[1] - arc.Centre[1], point[2] - arc.Centre[2]];
        double[] normal =
        [
            arc.X[1] * arc.Y[2] - arc.X[2] * arc.Y[1],
            arc.X[2] * arc.Y[0] - arc.X[0] * arc.Y[2],
            arc.X[0] * arc.Y[1] - arc.X[1] * arc.Y[0],
        ];
        double x = d[0] * arc.X[0] + d[1] * arc.X[1] + d[2] * arc.X[2], y = d[0] * arc.Y[0] + d[1] * arc.Y[1] + d[2] * arc.Y[2];
        double radius = Math.Abs(arc.Radius); // signed, as the cylinder stores it
        double tolerance = 1e-9 * Math.Max(1, radius);
        return Math.Abs(d[0] * normal[0] + d[1] * normal[1] + d[2] * normal[2]) < tolerance
            && Math.Abs(Math.Sqrt(x * x + y * y) - radius) < tolerance;
    }

    [SkippableFact]
    public void TheStoredPointsOfACircularEdgeGiveMoreFacesThanTheLowDetailSampling()
    {
        int plainFaces = 0, fineFaces = 0, plainPoints = 0, finePoints = 0;
        foreach (string path in FamilyFiles.All())
        {
            RvtDocument without = Open(path, false), with = Open(path, true);
            // No face of the file is lost. The pieces of its faces can still be fewer: a cylinder whose other circle keeps its
            // stored points is cut at both samplings without the option (see the test below). Nor is a file known to have more
            // corners on its circles with the option: it keeps the points the file stores, which are fewer than the low detail
            // sampling takes for a circle stored in few segments (see the sparse test below). Only the corpus as a whole, which
            // stores denser edges, is expected to grow.
            int lost = SourceFaces(without).Except(SourceFaces(with)).Count();
            Assert.True(lost == 0, $"{path}: {lost} faces are drawn only without the option");
            finePoints += PointsOnSupportingCircles(with);
            plainPoints += PointsOnSupportingCircles(without);
            fineFaces += Faces(with);
            plainFaces += Faces(without);
        }
        Assert.True(finePoints > plainPoints);
        Assert.True(fineFaces > plainFaces);
    }

    // A face that a placed copy gives back is told from the face it copies: losing only the copy's face is seen.
    [Fact]
    public void TheLossOfOnlyTheFaceOfAPlacedCopyIsSeen()
    {
        // The faces 10 to 15 of a node, and a placed copy of the same faces, which appending gives a node of its own.
        static RvtIO.Model.GeometryData WithCopy(params uint[] copied)
        {
            RvtIO.Model.GeoFace Face(uint handle) => new() { GeometryNode = 1, SourceFace = handle };
            var geometry = new RvtIO.Model.GeometryData { Faces = Enumerable.Range(10, 6).Select(handle => Face((uint)handle)).ToList() };
            ElementBuilder.AppendPlacedGeometry(geometry, new RvtIO.Model.GeometryData { Faces = copied.Select(Face).ToList() });
            return geometry;
        }

        var whole = WithCopy(10, 11, 12, 13, 14, 15);
        Assert.Empty(SourceFaces(whole, 0).Except(SourceFaces(WithCopy(10, 11, 12, 13, 14, 15), 0)));

        var lost = Assert.Single(SourceFaces(whole, 0).Except(SourceFaces(WithCopy(10, 11, 13, 14, 15), 0)));
        Assert.Equal((0, 2, 12u), lost);
        // the face of the node it copies does not stand for it
        Assert.Contains((0, 1, 12u), SourceFaces(WithCopy(10, 11, 13, 14, 15), 0));
    }

    private const int StoredSegments = 12, LowDetailSegments = 7;

    // A cylinder of radius 1 ft between two planes, in two bands. The circle where the bands meet is an edge of two cylinder faces,
    // which no sampling replaces; the file stores twelve segments on each half of every circle, and the low detail level samples
    // a half circle against a plane with seven. Without the option a band is cut at the points of both its circles: it has more
    // faces than with the option, while its cap has fewer points on the circle and more on its chords.
    [Fact]
    public void ABandWhoseOtherCircleKeepsItsStoredPointsIsCutAtTheStoredPointsOnly()
    {
        GRepData without = StackedCylinder(fine: false), with = StackedCylinder(fine: true);

        foreach (uint band in new uint[] { 12, 13, 14, 15 })
        {
            Assert.Equal(StoredSegments, with.Faces.Count(face => face.SourceFace == band));
            Assert.Equal(StoredSegments + LowDetailSegments - 1, without.Faces.Count(face => face.SourceFace == band));
        }
        foreach (uint cap in new uint[] { 10, 11 })
        {
            var stored = Assert.Single(with.Faces, face => face.SourceFace == cap).Vertices!;
            Assert.Equal(2 * StoredSegments, stored.Count);
            Assert.All(stored, point => Assert.Equal(1, Distance(point), 12));
            var sampled = Assert.Single(without.Faces, face => face.SourceFace == cap).Vertices!;
            Assert.Equal(2 * (StoredSegments + LowDetailSegments - 1), sampled.Count);
            Assert.Equal(2 * LowDetailSegments, sampled.Count(point => Math.Abs(Distance(point) - 1) < 1e-12));
        }
        Assert.True(without.Faces.Count > with.Faces.Count);

        static double Distance(double[] point) => Math.Sqrt(point[0] * point[0] + point[1] * point[1]);
    }

    // The same cylinder stored in fewer segments than the low detail level takes for a half circle. With the option every authored
    // sample stays: each cap keeps its stored points on the circle and each band is cut at them only, though the low detail
    // sampling would put more points on the circle (so a file is not expected to gain corners on its circles, only to keep them).
    [Fact]
    public void ACircleStoredInFewSegmentsKeepsEveryAuthoredSample()
    {
        const int sparse = LowDetailSegments - 1;
        GRepData with = StackedCylinder(fine: true, sparse);

        foreach (uint band in new uint[] { 12, 13, 14, 15 })
            Assert.Equal(sparse, with.Faces.Count(face => face.SourceFace == band));
        foreach (uint cap in new uint[] { 10, 11 })
        {
            var points = Assert.Single(with.Faces, face => face.SourceFace == cap).Vertices!;
            Assert.Equal(2 * sparse, points.Count);
            for (int sample = 0; sample < 2 * sparse; sample++)
            {
                double angle = Math.PI * sample / sparse;
                Assert.Contains(points, point => Math.Abs(point[0] - Math.Cos(angle)) < 1e-9 && Math.Abs(point[1] - Math.Sin(angle)) < 1e-9);
            }
        }
    }

    // Each cap of the cylinder is a circle of two halves, so no end of an edge tells which way its loop runs: the loop runs the way
    // the file walks it, and both caps look out of the solid. The sides of each cap are sides of the band faces, and the caps
    // enclose the prism they cut the cylinder into: the band faces stand upright, so the volume under every face, signed by the
    // way it looks, is that of the caps alone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACylinderWhoseCapsAreCirclesInHalvesHasItsCapsLookingOut(bool fine)
    {
        GRepData cylinder = StackedCylinder(fine);

        static (long, long, long) Key(double[] p) =>
            ((long)Math.Round(p[0] * 1e9), (long)Math.Round(p[1] * 1e9), (long)Math.Round(p[2] * 1e9));
        static IEnumerable<((long, long, long), (long, long, long))> Sides(List<double[]> ring) =>
            ring.Select((point, i) => (Key(point), Key(ring[(i + 1) % ring.Count]))).Where(side => side.Item1 != side.Item2);
        // the area of the ring in the xy plane, positive where it runs counter-clockwise seen from above
        static double Area(List<double[]> ring) =>
            ring.Select((a, i) => (a, b: ring[(i + 1) % ring.Count])).Sum(side => side.a[0] * side.b[1] - side.b[0] * side.a[1]) / 2;
        var bandSides = cylinder.Faces.Where(face => face.SourceFace is >= 12 and <= 15)
            .SelectMany(face => Sides(face.Vertices!)).SelectMany(side => new[] { side, (side.Item2, side.Item1) }).ToHashSet();

        double volume = 0;
        foreach (var (handle, height, up) in new[] { (10u, 0.0, false), (11u, 2.0, true) })
        {
            var cap = Assert.Single(cylinder.Faces, face => face.SourceFace == handle);
            var ring = cap.Vertices!;
            Assert.All(ring, point => Assert.Equal(height, point[2], 12));
            Assert.Equal(up, cap.XVector[2] > 0);
            // the ring runs counter-clockwise about the normal of its face
            Assert.True(Area(ring) * cap.XVector[2] > 0);
            Assert.All(Sides(ring), side => Assert.Contains(side, bandSides));
            volume += height * Area(ring);
        }
        double prism = 2 * Math.Abs(Area(Assert.Single(cylinder.Faces, face => face.SourceFace == 10).Vertices!));
        Assert.Equal(prism, volume, 9);
        // the prism lies within the cylinder of radius 1 ft and height 2 ft
        Assert.InRange(prism, 6, 2 * Math.PI);
        // The turned cap still starts at the start of its first edge: what closes a pattern at a circle's seam reads it there.
        Assert.Equal((1_000_000_000L, 0L, 0L), Key(Assert.Single(cylinder.Faces, face => face.SourceFace == 10).Vertices![0]));
    }

    private static GRepData StackedCylinder(bool fine, int stored = StoredSegments)
    {
        var c = new GRepParserV2.Cur { RootTightBoundingBox = [-1, -1, 0, 1, 1, 2] };
        // the Geometry node 7, its faces 10..15 and their loops 101..106
        c.Queue.AddRange([(2092, 7), (1589, 10), (1589, 11), (1589, 12), (1589, 13), (1589, 14), (1589, 15),
            (1254, 101), (1254, 102), (1254, 103), (1254, 104), (1254, 105), (1254, 106)]);
        c.QueueLinks.Add((-1, "m_subNodes"));
        for (int face = 1; face <= 6; face++) c.QueueLinks.Add((0, "m_pFaces"));
        for (int face = 1; face <= 6; face++) c.QueueLinks.Add((face, "m_pFirstLoop"));
        c.ObjectGInfo[7] = (0, 0, -1, 0x0008C004u);
        for (uint face = 10; face <= 15; face++)
        {
            c.ObjectGInfo[(int)face] = (0, 0, -1, 0x00088204u);
            c.FaceOrder.Add(face);
            c.FaceHasFirstLoop[face] = true;
        }

        // the caps 10 (z = 0) and 11 (z = 2); the halves 12, 13 of the lower band and 14, 15 of the upper one
        GRepParserV2.SurfaceRec Plane(double z, byte orient) => new()
        {
            Kind = GRepParserV2.SurfKind.Plane, O = [0, 0, z], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], Orient = orient, Env = [-1, -1, 1, 1],
        };
        GRepParserV2.SurfaceRec Cylinder(double bottom) => new()
        {
            Kind = GRepParserV2.SurfKind.Cylinder, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], R = 1, Orient = 1,
            Env = [0, bottom, 2 * Math.PI, bottom + 1],
        };
        c.DirectSurfaceByFace[10] = Plane(0, 0);
        c.DirectSurfaceByFace[11] = Plane(2, 1);
        c.DirectSurfaceByFace[12] = Cylinder(0);
        c.DirectSurfaceByFace[13] = Cylinder(0);
        c.DirectSurfaceByFace[14] = Cylinder(1);
        c.DirectSurfaceByFace[15] = Cylinder(1);

        void Loop(int queueIndex, uint face, uint next, uint prev)
        {
            c.SpaceEdgeLoops[queueIndex] = new GRepParserV2.SpaceEdgeLoopRec { Face = face, Next = next, Prev = prev };
            c.LastLoops.Add(queueIndex);
        }
        Loop(7, 10, 201, 202);
        Loop(8, 11, 204, 203);
        Loop(9, 12, 201, 208);
        Loop(10, 13, 202, 207);
        Loop(11, 14, 205, 210);
        Loop(12, 15, 206, 209);

        void Edge(uint handle, uint faceA, uint faceB, (uint Next, uint Prev) a, (uint Next, uint Prev) b,
            Func<double, GRepParserV2.EdgeUV> at, double from, double to, int segments)
        {
            var points = Enumerable.Range(0, segments + 1).Select(i => at(from + (to - from) * i / segments)).ToList();
            c.Edges.Add(new GRepParserV2.EdgeRec
            {
                Handle = handle, FaceA = faceA, FaceB = faceB, NextA = a.Next, PrevA = a.Prev, NextB = b.Next, PrevB = b.Prev,
                Flags = 6, HasEndpoints = true, Start = points[0], EndP = points[^1], Interior = points.GetRange(1, segments - 1),
            });
        }
        Func<double, GRepParserV2.EdgeUV> OnCap(double z) => u => new() { UA = u, VA = z, UB = Math.Cos(u), VB = Math.Sin(u) };
        Func<double, GRepParserV2.EdgeUV> Between(double v) => u => new() { UA = u, VA = v, UB = u, VB = v };
        Func<double, GRepParserV2.EdgeUV> Seam(double uA, double uB) => v => new() { UA = uA, VA = v, UB = uB, VB = v };
        Edge(201, 12, 10, (207, 103), (202, 101), OnCap(0), 0, Math.PI, stored);
        Edge(202, 13, 10, (208, 104), (101, 201), OnCap(0), Math.PI, 2 * Math.PI, stored);
        Edge(203, 14, 11, (210, 209), (102, 204), OnCap(2), Math.PI, 0, stored);
        Edge(204, 15, 11, (209, 210), (203, 102), OnCap(2), 2 * Math.PI, Math.PI, stored);
        Edge(205, 12, 14, (208, 207), (209, 105), Between(1), Math.PI, 0, stored);
        Edge(206, 13, 15, (207, 208), (210, 106), Between(1), 2 * Math.PI, Math.PI, stored);
        Edge(207, 12, 13, (205, 201), (104, 206), Seam(Math.PI, Math.PI), 0, 1, 1);
        Edge(208, 13, 12, (206, 202), (103, 205), Seam(2 * Math.PI, 0), 0, 1, 1);
        Edge(209, 14, 15, (203, 205), (106, 204), Seam(Math.PI, Math.PI), 1, 2, 1);
        Edge(210, 15, 14, (204, 206), (105, 203), Seam(2 * Math.PI, 0), 1, 2, 1);

        var fineCircularEdges = typeof(GRepParserV2).GetField("t_fineCircularEdges", BindingFlags.Static | BindingFlags.NonPublic)!;
        var build = typeof(GRepParserV2).GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        fineCircularEdges.SetValue(null, fine);
        try
        {
            return Assert.IsType<GRepData>(build.Invoke(null, [c, false, false, false, false, GRepParserV2.BodyMeasure.None]));
        }
        finally { fineCircularEdges.SetValue(null, false); }
    }

    [SkippableFact]
    public void TheOptionIsOffByDefault()
    {
        Assert.False(new RvtReaderOptions().FineCircularEdges);
        Assert.False(new RvtSceneOptions().FineCircularEdges);
    }

    private static int Triangles(string path, RvtSceneOptions? options) =>
        RvtSceneReader.Read(path, options).Document.Geometries.Sum(geometry => geometry.Indices.Count() / 3);

    [SkippableFact]
    public void ASceneReadWithTheOptionDrawsMoreTrianglesAndWithoutItTheSameAsBefore()
    {
        int plain = 0, fine = 0;
        foreach (string path in FamilyFiles.All())
        {
            int none = Triangles(path, null);
            // The option off is the default: the scene is the one of a read without options.
            Assert.Equal(none, Triangles(path, new RvtSceneOptions { FineCircularEdges = false }));
            int withOption = Triangles(path, new RvtSceneOptions { FineCircularEdges = true });
            Assert.True(withOption >= none, path);
            plain += none;
            fine += withOption;
        }
        Assert.True(fine > plain);
    }

    // The option also shows the other round faces of a family round: they are cut finer on the surfaces the file gives them.
    [SkippableFact]
    public void ASceneWithTheOptionCutsTheCurvedFacesOfAFamilyOnTheirSurfaces()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/cast-iron-bend.rfa"),
            new RvtReaderOptions { R22Layout = true, FineCircularEdges = true });

        int Of(bool fine) => RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "bend", FineCircularEdges = fine })
            .Document.Geometries.Sum(geometry => geometry.Indices.Count() / 3);

        int stored = Of(false), cut = Of(true);
        Assert.True(cut > 2 * stored, $"{stored} triangles became {cut}");
    }
}
