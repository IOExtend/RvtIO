using RvtIO.Geometry.Meshing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The convex decomposition + fan against the expected fans (fixtures/FaceMesh/getess.json.gz: random polygons with holes,
/// pinched polygons and the polygons the planar mesher produced for real faces).</summary>
public class MeshTessTests
{
    [Fact]
    public void Triangulate_profile_reproduces_the_research_fans()
    {
        using var doc = MeshFixtures.Load("getess.json.gz");
        var cases = doc.RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.True(cases.Count >= 400);
        var failures = new List<string>();
        int n = 0;
        foreach (var c in cases)
        {
            var pts = c.GetProperty("pts").EnumerateArray().Select(p => (X: p[0].GetDouble(), Y: p[1].GetDouble())).ToArray();
            var loops = c.GetProperty("loops").EnumerateArray().Select(l => l.EnumerateArray().Select(x => x.GetInt32()).ToArray()).ToList();
            var expected = c.GetProperty("fans").EnumerateArray().Select(t => (t[0].GetInt32(), t[1].GetInt32(), t[2].GetInt32())).ToList();
            // the fixture polygons are regions (outer first, holes after): the pieces are the same as the profile's
            var actual = GeTess.ConvexPieces(pts, loops)
                .SelectMany(p => Enumerable.Range(1, p.Length - 2).Select(j => (p[0], p[j], p[j + 1]))).ToList();
            if (!expected.SequenceEqual(actual)) failures.Add($"#{n} {c.GetProperty("kind").GetString()}");
            n++;
        }
        Assert.True(failures.Count == 0, $"{failures.Count} of {cases.Count}: {string.Join(", ", failures.Take(30))}");
    }

    [Fact]
    public void Triangulate_profile_assigns_holes_to_the_enclosing_outer_loop()
    {
        var pts = new (double X, double Y)[]
        {
            (0, 0), (10, 0), (10, 10), (0, 10), // outer, counter-clockwise
            (2, 2), (2, 4), (4, 4), (4, 2),     // hole, clockwise
            (20, 0), (30, 0), (30, 10), (20, 10),
        };
        var tris = GeTess.TriangulateProfile(pts, new[] { new[] { 0, 1, 2, 3 }, new[] { 4, 5, 6, 7 }, new[] { 8, 9, 10, 11 } });
        double Area((int A, int B, int C) t) => Math.Abs((pts[t.B].X - pts[t.A].X) * (pts[t.C].Y - pts[t.A].Y) - (pts[t.C].X - pts[t.A].X) * (pts[t.B].Y - pts[t.A].Y)) / 2;
        Assert.Equal(100 - 4 + 100, tris.Sum(Area), 9);
        Assert.All(tris, t => Assert.True(Area(t) > 0));
    }

    [Fact]
    public void Triangulate_profile_keeps_an_island_inside_a_concentric_hole()
    {
        // outer 10 x 10, a hole 8 x 8 (clockwise) and an island 6 x 6 (counter-clockwise) in the same centre: the centre of the hole lies in the island,
        // yet the hole belongs to the outer loop
        var pts = new (double X, double Y)[]
        {
            (0, 0), (10, 0), (10, 10), (0, 10),
            (1, 1), (1, 9), (9, 9), (9, 1),
            (2, 2), (8, 2), (8, 8), (2, 8),
        };
        var tris = GeTess.TriangulateProfile(pts, new[] { new[] { 0, 1, 2, 3 }, new[] { 4, 5, 6, 7 }, new[] { 8, 9, 10, 11 } });
        double Area((int A, int B, int C) t) => Math.Abs((pts[t.B].X - pts[t.A].X) * (pts[t.C].Y - pts[t.A].Y) - (pts[t.C].X - pts[t.A].X) * (pts[t.B].Y - pts[t.A].Y)) / 2;
        Assert.Equal(100 - 64 + 36, tris.Sum(Area), 9);
    }

    /// <summary>The profile triangulation as it was written with queries: the same pieces from the same loops.</summary>
    private static List<(int A, int B, int C)> TriangulateWithQueries(IReadOnlyList<(double X, double Y)> pts,
        IReadOnlyList<int[]> loops, bool[]? outerFlags)
    {
        var flat = loops.SelectMany(l => l).ToArray();
        var coords = flat.Select(i => pts[i]).ToArray();
        var local = new List<int[]>();
        int k = 0;
        foreach (var lp in loops) { local.Add(Enumerable.Range(k, lp.Length).ToArray()); k += lp.Length; }
        var polys = loops.Select(lp => lp.Select(i => pts[i]).ToList()).ToList();
        outerFlags ??= polys.Select(p => GeTess.SignedArea(p) > 0).ToArray();
        var outers = Enumerable.Range(0, polys.Count).Where(i => outerFlags[i]).ToList();
        var groups = outers.ToDictionary(i => i, _ => new List<int>());
        for (int h = 0; h < polys.Count; h++)
        {
            if (outerFlags[h]) continue;
            int best = -1;
            foreach (int o in outers)
                if (polys[h].Count(p => GeTess.InsideEvenOdd(p, new IReadOnlyList<(double X, double Y)>[] { polys[o] })) * 2 > polys[h].Count
                    && (best < 0 || Math.Abs(GeTess.SignedArea(polys[o])) < Math.Abs(GeTess.SignedArea(polys[best])))) best = o;
            if (best >= 0) groups[best].Add(h);
        }
        var tris = new List<(int A, int B, int C)>();
        foreach (var (outer, holes) in outers.Select(o => (o, groups[o])))
        {
            var region = new List<int[]> { local[outer] };
            region.AddRange(holes.Select(h => local[h]));
            foreach (var piece in GeTess.ConvexPieces(coords, region))
                for (int j = 1; j < piece.Length - 1; j++)
                    tris.Add((flat[piece[0]], flat[piece[j]], flat[piece[j + 1]]));
        }
        return tris;
    }

    [Fact]
    public void Triangulate_profile_gives_the_triangles_of_the_queries_it_was_written_with()
    {
        var random = new Random(17);
        int withTriangles = 0, withNestedLoops = 0, withAHoleInTwoOuters = 0, withAHoleAcrossAnOuter = 0;
        for (int round = 0; round < 600; round++)
        {
            // one round in three: squares in a row, some inside one another (a hole, an island in the hole). The next:
            // two outer loops, one in the other, and a hole in both, in any order. The third: rectangles on a small
            // lattice, which overlap, so that a hole lies half in an outer loop.
            // The loops turn either way, and their points go into one pool that also holds points no loop uses.
            var rectangles = new List<(double X, double Y, double Width, double Height, bool CounterClockwise)>();
            bool nested = round % 3 == 0;
            int rows = random.Next(1, 4);
            if (round % 3 == 1)
            {
                double shift = random.Next(0, 3) * 0.5;
                rectangles.Add((0, 0, 12, 12, true));
                rectangles.Add((1 + shift, 1 + shift, 8, 8, true));
                rectangles.Add((3 + shift, 3 + shift, 2, 2, false));
                for (int i = rectangles.Count - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (rectangles[i], rectangles[j]) = (rectangles[j], rectangles[i]);
                }
            }
            else if (nested)
                for (int row = 0; row < rows; row++)
                {
                    double x = row * 20, size = 10;
                    int depth = random.Next(1, 4);
                    for (int level = 0; level < depth; level++, x += 1.5, size -= 3)
                        rectangles.Add((x, level * 1.5, size, size, random.Next(4) == 0 ? level % 2 != 0 : level % 2 == 0));
                }
            else
                for (int count = random.Next(1, 6); count > 0; count--)
                {
                    // one in three is small, so that it fits into the large ones
                    bool small = random.Next(3) == 0;
                    rectangles.Add((random.Next(0, 7), random.Next(0, 7), small ? random.Next(1, 3) : random.Next(4, 10),
                        small ? random.Next(1, 3) : random.Next(4, 10), random.Next(2) == 0));
                }
            var pool = new List<(double X, double Y)>();
            for (int i = 0; i < 3; i++) pool.Add((random.NextDouble() * 50, random.NextDouble() * 50));
            var loops = new List<int[]>();
            foreach (var (x, y, width, height, counterClockwise) in rectangles)
            {
                (double X, double Y)[] corners = [(x, y), (x + width, y), (x + width, y + height), (x, y + height)];
                if (!counterClockwise) Array.Reverse(corners);
                var loop = new int[4];
                for (int i = 0; i < 4; i++) { loop[i] = pool.Count; pool.Add(corners[i]); }
                loops.Add(loop);
            }
            // the pool behind either kind of list; the flags left to the turn of the loops, or given: the first loop
            // alone as the faces of a model give them, or any, which do not follow the turn
            IReadOnlyList<(double X, double Y)> pts = random.Next(2) == 0 ? pool : pool.ToArray();
            bool[]? flags = random.Next(3) switch
            {
                0 => null,
                1 => rectangles.Select((_, index) => index == 0).ToArray(),
                _ => rectangles.Select(_ => random.Next(2) == 0).ToArray(),
            };

            var expected = TriangulateWithQueries(pts, loops, (bool[]?)flags?.Clone());
            var actual = GeTess.TriangulateProfile(pts, loops, flags);

            Assert.Equal(expected, actual);
            if (actual.Count > 0) withTriangles++;
            if (nested && rectangles.Count > rows) withNestedLoops++;
            // what the classification meets in this round, counted the plain way
            bool[] outer = flags ?? rectangles.Select(rectangle => rectangle.CounterClockwise).ToArray();
            for (int hole = 0; hole < rectangles.Count; hole++)
            {
                if (outer[hole]) continue;
                int inMostOfIt = 0, inPartOfIt = 0;
                for (int other = 0; other < rectangles.Count; other++)
                {
                    if (!outer[other]) continue;
                    int inside = loops[hole].Count(index => GeTess.InsideEvenOdd(pts[index],
                        new IReadOnlyList<(double X, double Y)>[] { loops[other].Select(i => pts[i]).ToList() }));
                    if (inside * 2 > 4) inMostOfIt++;
                    else if (inside > 0) inPartOfIt++;
                }
                if (inMostOfIt > 1) withAHoleInTwoOuters++;
                if (inPartOfIt > 0) withAHoleAcrossAnOuter++;
            }
        }
        Assert.True(withTriangles > 400 && withNestedLoops > 100 && withAHoleInTwoOuters > 50 && withAHoleAcrossAnOuter > 30,
            $"{withTriangles} with triangles, {withNestedLoops} with nested loops, {withAHoleInTwoOuters} holes in two outer "
            + $"loops, {withAHoleAcrossAnOuter} holes across an outer loop");
    }
}
