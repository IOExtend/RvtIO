using System.Reflection;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// The root extent of a representation (m_tightbBox) is the box of the edge points the file stores, which follow the chords of
/// its curved edges. A point that tessellation puts on the curved surface between those points can lie outside the box, so a face
/// is judged by the points the file stores for it, not by the corners of its patches.
/// </summary>
public sealed class SerializedBoundsOfCurvedFacesTests
{
    private const uint Face = 10;

    // One patch of a torus: the profile circle of radius 1 about (4, 0) in the xz plane turned from 0 to a half turn about the
    // z axis, from its outer pole (v = 0) over its top to its inner pole (v = pi). The end rings are stored in two segments, the
    // inner pole seam in two, the outer pole seam as one chord, so no stored point lies on the outer pole half way round.
    private static (GRepData Geometry, double[] StoredBox) TorusPatch(Func<double[], double[]?> rootBox)
    {
        var c = new GRepParserV2.Cur();
        c.Queue.AddRange([(2092, 7), (1589, (int)Face), (1254, 101)]);
        c.QueueLinks.AddRange([(-1, "m_subNodes"), (0, "m_pFaces"), (1, "m_pFirstLoop")]);
        c.ObjectGInfo[7] = (0, 0, -1, 0x0008C004u);
        c.ObjectGInfo[(int)Face] = (0, 0, -1, 0x00088204u);
        c.FaceOrder.Add(Face);
        c.FaceHasFirstLoop[Face] = true;

        double[] one = [1, 0, 0], two = [0, 1, 0], up = [0, 0, 1];
        c.DirectSurfaceByFace[Face] = new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Rev, O = [0, 0, 0], X = one, Y = two, Z = up, ProfileHandle = 50, Orient = 1,
            Env = [0, 0, Math.PI, Math.PI],
        };
        c.Curves[50] = new GRepParserV2.ArcRec { C = [4, 0, 0], X = one, Y = up, R = 1 };

        c.SpaceEdgeLoops[2] = new GRepParserV2.SpaceEdgeLoopRec { Face = Face, Next = 201, Prev = 204 };
        c.LastLoops.Add(2);

        var stored = new List<double[]>();
        double[] Point(double u, double v)
        {
            double radial = 4 + Math.Cos(v);
            return [radial * Math.Cos(u), radial * Math.Sin(u), Math.Sin(v)];
        }
        void Edge(uint handle, uint next, uint prev, params (double U, double V)[] points)
        {
            var uv = points.Select(p => new GRepParserV2.EdgeUV { UA = p.U, VA = p.V, UB = p.U, VB = p.V }).ToList();
            c.Edges.Add(new GRepParserV2.EdgeRec
            {
                Handle = handle, FaceA = Face, FaceB = 20, NextA = next, PrevA = prev, NextB = 0, PrevB = 0,
                Flags = 6, HasEndpoints = true, Start = uv[0], EndP = uv[^1], Interior = uv.GetRange(1, uv.Count - 2),
            });
            foreach (var p in points) stored.Add(Point(p.U, p.V));
        }
        double pi = Math.PI;
        Edge(201, 202, 101, (0, 0), (0, pi / 2), (0, pi));
        Edge(202, 203, 201, (0, pi), (pi / 2, pi), (pi, pi));
        Edge(203, 204, 202, (pi, pi), (pi, pi / 2), (pi, 0));
        // the outer pole seam is one chord of the circle it lies on
        Edge(204, 101, 203, (pi, 0), (0, 0));

        double[] box =
        [
            stored.Min(p => p[0]), stored.Min(p => p[1]), stored.Min(p => p[2]),
            stored.Max(p => p[0]), stored.Max(p => p[1]), stored.Max(p => p[2]),
        ];
        c.RootTightBoundingBox = rootBox(box);

        var build = typeof(GRepParserV2).GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        var geometry = Assert.IsType<GRepData>(build.Invoke(null, [c, false, false, false, false, GRepParserV2.BodyMeasure.None]));
        return (geometry, box);
    }

    private static List<double[]> Corners(GRepData geometry) =>
        geometry.Faces.SelectMany(face => face.Vertices!.Concat((face.InnerVertices ?? []).SelectMany(ring => ring))).ToList();

    [Fact]
    public void APatchThatLiesBeyondTheChordsOfItsStoredEdgesIsNotCutByTheBoxOfThosePoints()
    {
        var (uncut, box) = TorusPatch(stored => null);
        var (bounded, _) = TorusPatch(stored => stored);

        // the surface does leave the box of the stored points
        Assert.Contains(Corners(uncut), point => point[1] > box[4] + 1e-9);
        Assert.Equal(uncut.Faces.Count, bounded.Faces.Count);
        for (int i = 0; i < uncut.Faces.Count; i++)
            Assert.Equal(uncut.Faces[i].Vertices, bounded.Faces[i].Vertices);
    }

    [Fact]
    public void APatchWhoseStoredPointsLeaveTheBoxIsStillCutByIt()
    {
        // the box ends half way along the first end ring: stored points lie outside it
        var (bounded, box) = TorusPatch(stored => [stored[0], stored[1], stored[2], stored[3], stored[4], 0.5 * stored[5]]);

        Assert.NotEmpty(bounded.Faces);
        Assert.All(Corners(bounded), point => Assert.InRange(point[2], box[2] - 1e-9, 0.5 * box[5] + 1e-9));
    }

    // A triangle whose corner sticks out of the unit cube; the points the file stores for it are given.
    private static GeometryData Placed(params double[][] stored) => new()
    {
        Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1.1, 0, 0], [0, 1, 0]], StoredPoints = [.. stored] }],
    };

    [Fact]
    public void AFacePlacedInAnInstanceIsNotCutByTheBoxOfTheInstanceWhenItsStoredPointsLieWithinIt()
    {
        var clipped = ElementBuilder.ClipGeometryToBounds(Placed([0, 0, 0], [1, 0, 0]), [0, 0, 0, 1, 1, 1], out bool changed);

        Assert.False(changed);
        Assert.Equal([[0, 0, 0], [1.1, 0, 0], [0, 1, 0]], Assert.Single(clipped!.Faces).OuterVertices);
    }

    [Fact]
    public void AFacePlacedInAnInstanceIsCutByTheBoxOfTheInstanceWhenAStoredPointLiesOutsideIt()
    {
        var clipped = ElementBuilder.ClipGeometryToBounds(Placed([0, 0, 0], [1.1, 0, 0]), [0, 0, 0, 1, 1, 1], out bool changed);

        Assert.True(changed);
        Assert.All(Assert.Single(clipped!.Faces).OuterVertices!, point => Assert.InRange(point[0], 0, 1));
    }

    [Fact]
    public void TheStoredPointsOfAFaceAreMovedWithItByAPlacement()
    {
        double[] moveBy5 = [1, 0, 0, 0, 1, 0, 0, 0, 1, 5, 0, 0];
        var placed = ElementBuilder.TransformGeometry(Placed([0, 0, 0], [1, 0, 0]), moveBy5)!;

        Assert.Equal([[5, 0, 0], [6, 0, 0]], Assert.Single(placed.Faces).StoredPoints);
        ElementBuilder.ClipGeometryToBounds(placed, [5, 0, 0, 6, 1, 1], out bool changed);
        Assert.False(changed);
    }
}