using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public partial class GRepPlanSymbolReaderTests
{
    [Fact]
    public void AxialFixtureProjectionKeepsVisibleRimsAndTheRevolvedSilhouette()
    {
        var graphics = GRepParserV2.ReadPlanFixtureGraphics(AxialFixture())!;
        Assert.NotNull(graphics.MediumProjection);
        Assert.NotNull(graphics.MediumUndersideProjection);

        Check(graphics.MediumProjection!, 1);
        Check(graphics.MediumUndersideProjection!, 0);

        static void Check(Internal.PlanFixtureProjection projection, double innerHeight)
        {
            Assert.NotNull(projection.CircularRims);
            var rings = projection.CircularRims!.OrderBy(ring => ring.Radius).ToArray();
            Assert.Equal(new[] { 0.3, 0.5, 1.0 }, rings.Select(ring => Math.Round(ring.Radius, 8)));
            Assert.Equal(innerHeight, rings[0].Centre[2], 8);
            Assert.Equal(2.5, rings[2].Centre[2], 8);
            Assert.Empty(projection.Masks);
        }
    }

    [Fact]
    public void AxialFixtureProjectionRequiresCoaxialClosedRings()
    {
        Assert.Null(GRepParserV2.ReadPlanFixtureGraphics(AxialFixture(offset: 0.01)));
    }

    private static GRepParserV2.Cur AxialFixture(double offset = 0)
    {
        var frame = new Frame();
        var cur = frame.Cur;
        var lastLoop = new Dictionary<int, int>();

        AddCylinderBody(0.3, 0, 1);
        AddCylinderBody(0.08, 0.2, 0.8); // Hidden from both sides by the larger body.
        int shell = Body();
        int lower = Face(shell, GRepParserV2.SurfKind.Plane, 0, 2.4);
        int upper = Face(shell, GRepParserV2.SurfKind.Plane, 0, 2.6);
        int core = Face(shell, GRepParserV2.SurfKind.Cylinder, 0.5, 0);
        int outer = Face(shell, GRepParserV2.SurfKind.Rev, 0, 0);
        var surface = cur.DirectSurfaceByFace[Handle(outer)];
        surface.O[0] = offset;
        surface.ProfileHandle = 800;
        cur.DirectSurfaceByFace[Handle(outer)] = surface;
        cur.Curves[800] = new()
        {
            C = [0.9, 0, 2.5], X = [1, 0, 0], Y = [0, 0, 1], R = 0.1,
            T0 = -Math.PI / 2, T1 = Math.PI / 2,
        };
        Rim(lower, core, 2.4);
        Rim(upper, core, 2.6);
        Rim(lower, outer, -Math.PI / 2, 0x20); // A tangent join does not print as an edge.
        Rim(upper, outer, Math.PI / 2, 0x20);
        return cur;

        void AddCylinderBody(double radius, double bottom, double top)
        {
            int body = Body();
            int first = Face(body, GRepParserV2.SurfKind.Plane, 0, bottom);
            int last = Face(body, GRepParserV2.SurfKind.Plane, 0, top);
            int side = Face(body, GRepParserV2.SurfKind.Cylinder, radius, 0);
            Rim(first, side, bottom);
            Rim(last, side, top);
        }

        int Body()
        {
            int node = frame.Node(2092, -1, "m_subNodes");
            cur.ObjectGInfo[(int)Handle(node)] = (0, 0, -1, 0x4000);
            return node;
        }

        int Face(int body, GRepParserV2.SurfKind kind, double radius, double elevation)
        {
            int node = frame.Node(1589, body, "m_pFaces");
            cur.ObjectGInfo[(int)Handle(node)] = (0, 0, -1, 0);
            cur.DirectSurfaceByFace[Handle(node)] = new()
            {
                Kind = kind, O = [0, 0, elevation], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], R = radius,
            };
            cur.FaceHasFirstLoop[Handle(node)] = true;
            return node;
        }

        void Rim(int cap, int side, double v, uint flags = 0)
        {
            uint edge = (uint)(900 + cur.Edges.Count);
            uint a = Loop(cap, edge), b = Loop(side, edge);
            cur.Edges.Add(new()
            {
                Handle = edge, FaceA = Handle(cap), FaceB = Handle(side),
                NextA = a, PrevA = a, NextB = b, PrevB = b,
                Start = Sample(0), EndP = Sample(Math.Tau), HasEndpoints = true,
                Interior = [Sample(Math.PI / 2), Sample(Math.PI), Sample(1.5 * Math.PI)],
            });
            cur.ObjectGInfo[(int)edge] = (0, 0, -1, flags);
            GRepParserV2.EdgeUV Sample(double u) => new() { UB = u, VB = v };
        }

        uint Loop(int face, uint edge)
        {
            bool next = lastLoop.TryGetValue(face, out int previous);
            int loop = frame.Node(1254, next ? previous : face, next ? "m_nextLoop" : "m_pFirstLoop");
            if (next) cur.LastLoops.Remove(previous);
            lastLoop[face] = loop;
            cur.LastLoops.Add(loop);
            cur.SpaceEdgeLoops[loop] = new() { Face = Handle(face), Next = edge, Prev = edge };
            return Handle(loop);
        }

        uint Handle(int node) => (uint)cur.Queue[node].V;
    }
}
