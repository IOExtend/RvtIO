using System.Reflection;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>
/// The half wall of a pipe that a pipe of the same radius crosses: the cut runs from one straight side of the half to the other and
/// narrows to a point on both, so the face is two pieces, each with a loop of its own, that meet at two points. The points alone do
/// not tell the two pieces from the opening between them; the loops the file stores do.
/// </summary>
public sealed class TrimLoopsThatMeetTwiceTests
{
    private const uint Face = 10;
    private const int Steps = 12;
    private const double HalfLength = 3;

    private static GRepData HalfPipe(bool revolved)
    {
        var c = new GRepParserV2.Cur();
        c.Queue.AddRange([(2092, 7), (1589, (int)Face), (1254, 101), (1254, 102)]);
        c.QueueLinks.AddRange([(-1, "m_subNodes"), (0, "m_pFaces"), (1, "m_pFirstLoop"), (2, "m_nextLoop")]);
        c.ObjectGInfo[7] = (0, 0, -1, 0x0008C004u);
        c.ObjectGInfo[(int)Face] = (0, 0, -1, 0x00088204u);
        c.FaceOrder.Add(Face);
        c.FaceHasFirstLoop[Face] = true;
        c.DirectSurfaceByFace[Face] = new GRepParserV2.SurfaceRec
        {
            Kind = revolved ? GRepParserV2.SurfKind.Rev : GRepParserV2.SurfKind.Cylinder,
            O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], R = revolved ? 0 : 1, ProfileHandle = 50, Orient = 1,
            Env = [0, -HalfLength, Math.PI, HalfLength],
        };
        // the line at distance 1 from the axis, along it
        if (revolved) c.Curves[50] = new GRepParserV2.ArcRec { C = [1, 0, 0], X = [0, 0, 1], Y = [0, 1, 0], R = 0 };

        void Edge(uint handle, uint next, uint prev, IEnumerable<(double U, double V)> points)
        {
            var uv = points.Select(p => new GRepParserV2.EdgeUV { UA = p.U, VA = p.V, UB = p.U, VB = p.V }).ToList();
            c.Edges.Add(new GRepParserV2.EdgeRec
            {
                Handle = handle, FaceA = Face, FaceB = 20, NextA = next, PrevA = prev, NextB = 0, PrevB = 0,
                Flags = 6, HasEndpoints = true, Start = uv[0], EndP = uv[^1], Interior = uv.GetRange(1, uv.Count - 2),
            });
        }
        void Piece(int queueIndex, uint loop, uint firstEdge, double side)
        {
            c.SpaceEdgeLoops[queueIndex] = new GRepParserV2.SpaceEdgeLoopRec { Face = Face, Next = firstEdge, Prev = firstEdge + 3 };
            var angles = Enumerable.Range(0, Steps + 1).Select(step => Math.PI * step / Steps).ToList();
            Edge(firstEdge, firstEdge + 1, loop, angles.Select(u => (u, side * HalfLength)));
            Edge(firstEdge + 1, firstEdge + 2, firstEdge, [(Math.PI, side * HalfLength), (Math.PI, 0)]);
            Edge(firstEdge + 2, firstEdge + 3, firstEdge + 1,
                angles.Select((u, step) => (u, step is 0 or Steps ? 0 : side * Math.Sin(u))).Reverse());
            Edge(firstEdge + 3, loop, firstEdge + 2, [(0, 0), (0, side * HalfLength)]);
        }
        Piece(2, 101, 201, -1);
        Piece(3, 102, 301, 1);
        c.LastLoops.Add(3);

        var build = typeof(GRepParserV2).GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        return Assert.IsType<GRepData>(build.Invoke(null, [c, false, false, false, false, GRepParserV2.BodyMeasure.None]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothPiecesOfAWallCutThroughByAnEqualPipeAreDrawnAndTheOpeningIsNot(bool revolved)
    {
        var patches = HalfPipe(revolved).Faces.Select(face => face.Vertices!).ToList();

        // Not less than with every patch on one chord of the circle and the cuts straight between the ends of the chords, and not
        // more than on the round wall itself.
        double chord = 2 * Math.Sin(Math.PI / Steps / 2);
        double flat = 2 * chord * Enumerable.Range(0, Steps).Sum(step => HalfLength
            - (Math.Sin(Math.PI * step / Steps) + Math.Sin(Math.PI * (step + 1) / Steps)) / 2);
        Assert.InRange(patches.Sum(Area), flat - 1e-9, 2 * (HalfLength * Math.PI - 2));
        Assert.Equal(-HalfLength, patches.Min(patch => patch.Min(point => point[2])), 9);
        Assert.Equal(HalfLength, patches.Max(patch => patch.Max(point => point[2])), 9);
        // the opening is where |z| is less than the distance y from the plane of the straight sides
        Assert.All(patches, patch => Assert.True(
            Math.Abs(patch.Average(point => point[2])) >= patch.Average(point => point[1]) - 1e-9));
    }

    private static double Area(List<double[]> polygon)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            x += a[1] * b[2] - a[2] * b[1];
            y += a[2] * b[0] - a[0] * b[2];
            z += a[0] * b[1] - a[1] * b[0];
        }
        return Math.Sqrt(x * x + y * y + z * z) / 2;
    }
}
