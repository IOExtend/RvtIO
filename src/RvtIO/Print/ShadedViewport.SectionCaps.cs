using RvtIO.Model;

namespace RvtIO.Print;

internal static partial class ShadedViewport
{
    /// <summary>The faces where a plane of the section box cuts through a solid, as outlines with their openings on the
    /// plane. Nothing when the solid stays behind the plane, when its cut edges do not close, as for a surface that is
    /// not a solid, or when the faces around one cut differ in material.</summary>
    internal static List<(List<List<double[]>> Rings, int MaterialId)> SectionCaps(IReadOnlyList<GeoFace> faces,
        double[] outward, double offset)
    {
        const double tolerance = 1e-6;
        double Distance(double[] point) => offset - Dot(point[0], point[1], point[2], outward);
        if (!faces.Any(face => face.OuterVertices?.Any(point => Distance(point) < -tolerance) == true)) return [];

        // Two directions along the plane.
        double[] across = Math.Abs(outward[2]) < 0.9 ? [-outward[1], outward[0], 0] : [0, -outward[2], outward[1]];
        double length = Math.Sqrt(Dot(across[0], across[1], across[2], across));
        double[] u = [across[0] / length, across[1] / length, across[2] / length];
        double[] v = [outward[1] * u[2] - outward[2] * u[1], outward[2] * u[0] - outward[0] * u[2],
            outward[0] * u[1] - outward[1] * u[0]];
        (double X, double Y) Flat(double[] point) =>
            (Dot(point[0], point[1], point[2], u), Dot(point[0], point[1], point[2], v));

        var corners = new List<(double X, double Y)>();
        int Corner((double X, double Y) point)
        {
            int found = corners.FindIndex(other => double.Hypot(other.X - point.X, other.Y - point.Y) <= tolerance);
            if (found >= 0) return found;
            corners.Add(point);
            return corners.Count - 1;
        }

        // Each cut edge keeps the direction along the plane in which its face looks, out of the material.
        var edges = new List<(int From, int To, int MaterialId, (double X, double Y) Out)>();
        foreach (var face in faces)
        {
            if (face.OuterVertices is not { Count: >= 3 } outline) continue;
            var cut = new List<((double X, double Y) Start, (double X, double Y) End)>();
            foreach (var loop in (face.InnerVertices ?? []).Prepend(outline))
            {
                var clipped = ElevationPrinter.ClipHalfPlane3(
                    loop.Select(point => (Point: point, IncomingEdge: true)).ToList(), Distance);
                for (int i = 0; i < clipped.Count; i++)
                    if (!clipped[i].IncomingEdge)
                        cut.Add((Flat(clipped[(i + clipped.Count - 1) % clipped.Count].Point), Flat(clipped[i].Point)));
            }
            // Clipping closes each loop along the plane, across notches and openings too.
            foreach (var (start, end) in CoveredOddTimes(cut))
            {
                int from = Corner(start), to = Corner(end);
                if (from != to)
                    edges.Add((from, to, face.RenderStyleId ?? face.NestedRenderStyleId ?? 0, Flat(face.Normal)));
            }
        }

        var meeting = new List<int>[corners.Count];
        for (int i = 0; i < corners.Count; i++) meeting[i] = [];
        for (int i = 0; i < edges.Count; i++)
        {
            meeting[edges[i].From].Add(i);
            meeting[edges[i].To].Add(i);
        }
        if (meeting.Any(list => list.Count % 2 != 0)) return [];

        var loops = new List<(List<(double X, double Y)> Points, int? MaterialId, double Area, bool Opening)>();
        var taken = new bool[edges.Count];
        for (int first = 0; first < edges.Count; first++)
        {
            if (taken[first]) continue;
            int start = edges[first].From, current = start, next = first;
            int? material = edges[first].MaterialId;
            var points = new List<(double X, double Y)>();
            // The sums over the loop of twice its area and of how far its faces look to its right.
            double area = 0, rightward = 0;
            while (true)
            {
                taken[next] = true;
                if (edges[next].MaterialId != material) material = null;
                var from = corners[current];
                current = edges[next].From == current ? edges[next].To : edges[next].From;
                var to = corners[current];
                points.Add(from);
                area += from.X * to.Y - to.X * from.Y;
                rightward += edges[next].Out.X * (to.Y - from.Y) - edges[next].Out.Y * (to.X - from.X);
                if (current == start) break;
                // An even number of edges meets at every corner, so a path that entered one can leave it.
                next = meeting[current].First(edge => !taken[edge]);
            }
            // The right of a counterclockwise loop is its outside. Faces that look into the loop bound an opening.
            if (points.Count >= 3) loops.Add((points, material, Math.Abs(area), area * rightward < 0));
        }

        List<double[]> OnPlane(List<(double X, double Y)> points) => points.Select(point => new[]
        {
            u[0] * point.X + v[0] * point.Y + outward[0] * offset,
            u[1] * point.X + v[1] * point.Y + outward[1] * offset,
            u[2] * point.X + v[2] * point.Y + outward[2] * offset,
        }).ToList();

        // An opening belongs to the smallest outline around it. Outlines inside outlines are separate solids.
        var outlines = Enumerable.Range(0, loops.Count).Where(i => !loops[i].Opening).ToList();
        var openings = Enumerable.Range(0, loops.Count).Where(i => loops[i].Opening).ToLookup(i =>
        {
            var (x, y) = ((loops[i].Points[0].X + loops[i].Points[1].X) / 2,
                (loops[i].Points[0].Y + loops[i].Points[1].Y) / 2);
            return outlines.Where(j => ElevationPrinter.PointInPolygon(x, y, loops[j].Points))
                .OrderBy(j => loops[j].Area).Select(j => (int?)j).FirstOrDefault();
        });
        var caps = new List<(List<List<double[]>>, int)>();
        foreach (int i in outlines)
        {
            if (loops[i].MaterialId is not int material || openings[i].Any(j => loops[j].MaterialId != material))
                continue;
            caps.Add((openings[i].Select(j => loops[j].Points).Prepend(loops[i].Points).Select(OnPlane).ToList(),
                material));
        }
        return caps;
    }
}
