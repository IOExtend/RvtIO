namespace RvtIO.Geometry.Meshing;

/// <summary>Proves coverage or interior separation without welding nearby boundaries.</summary>
internal static class PlanarPartition
{
    // The proof compares edge pairs and sorts the active edges between consecutive vertex heights.
    internal const int MaxEdges = 512;

    private readonly record struct Edge(UvPoint Low, UvPoint High, int Polygon, int Delta);

    /// <summary>Regions owned by another outline may be outside this face, but must not cover any of it.</summary>
    internal static bool Covers(IReadOnlyList<UvPoint[]> face, IReadOnlyList<(UvPoint[][] Rings, bool Owned)> regions) =>
        Check(face, regions, requireCoverage: true);

    /// <summary>Proves that two polygons, with any holes, have no common interior. Their boundaries may touch.</summary>
    internal static bool Disjoint(UvPoint[][] face, UvPoint[][] other) => Check(face, [(other, false)], requireCoverage: false);

    private static bool Check(IReadOnlyList<UvPoint[]> face, IReadOnlyList<(UvPoint[][] Rings, bool Owned)> regions, bool requireCoverage)
    {
        var edges = new List<Edge>();
        int remaining = MaxEdges;
        if (!Add(face, 0)) return false;
        for (int i = 0; i < regions.Count; i++)
            if (!Add(regions[i].Rings, i + 1)) return false;

        // Crossing edges change their order inside a strip; refuse instead of rounding a new intersection into the partition.
        for (int i = 0; i < edges.Count; i++)
            for (int j = i + 1; j < edges.Count; j++)
            {
                var (a, b) = (edges[i], edges[j]);
                if (a.Low.Y >= b.High.Y || b.Low.Y >= a.High.Y) continue;
                if (First(a, b) * Last(a, b) < 0) return false;
            }

        var heights = edges.SelectMany(edge => new[] { edge.Low.Y, edge.High.Y }).Distinct().Order().ToArray();
        var active = new List<Edge>();
        var winding = new int[regions.Count + 1];
        bool hasInterior = false, otherHasInterior = false;
        for (int h = 1; h < heights.Length; h++)
        {
            active.Clear();
            foreach (var edge in edges)
                if (edge.Low.Y <= heights[h - 1] && edge.High.Y >= heights[h]) active.Add(edge);
            active.Sort(static (a, b) =>
            {
                int first = First(a, b);
                return first != 0 ? first : Last(a, b);
            });
            int owned = 0, other = 0;
            for (int i = 0; i < active.Count;)
            {
                // Apply coincident edges together. Opposite edges of neighboring regions cancel without an interval between them.
                int start = i;
                do
                {
                    var edge = active[i++];
                    winding[edge.Polygon] += edge.Delta;
                    if (edge.Polygon == 0) continue;
                    if (regions[edge.Polygon - 1].Owned) owned += edge.Delta;
                    else other += edge.Delta;
                }
                while (i < active.Count && First(active[start], active[i]) == 0 && Last(active[start], active[i]) == 0);

                for (int j = start; j < i; j++)
                    if (winding[active[j].Polygon] is not (0 or 1)) return false;
                if (requireCoverage && owned != winding[0] || winding[0] != 0 && other != 0) return false;
                hasInterior |= winding[0] == 1;
                otherHasInterior |= other > 0;
            }
            if (winding.Any(value => value != 0)) return false;
        }
        return hasInterior && (requireCoverage || otherHasInterior);

        bool Add(IReadOnlyList<UvPoint[]> rings, int polygon)
        {
            for (int ring = 0; ring < rings.Count; ring++)
            {
                var points = rings[ring];
                remaining -= points.Length;
                if (remaining < 0 || points.Length < 3 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return false;
                var origin = points[0];
                double area = GeTess.SignedArea(points.Select(p => (p.X - origin.X, p.Y - origin.Y)).ToArray());
                if (!double.IsFinite(area) || area == 0) return false;
                int way = (area > 0) == (ring == 0) ? 1 : -1;
                for (int i = 0; i < points.Length; i++)
                {
                    var (a, b) = (points[i], points[(i + 1) % points.Length]);
                    if (a.Y < b.Y) edges.Add(new(a, b, polygon, -way));
                    if (b.Y < a.Y) edges.Add(new(b, a, polygon, way));
                }
            }
            return true;
        }
    }

    // Compare left-to-right at the bottom and top of the common height range, using a stored endpoint instead of a rounded X.
    private static int First(Edge a, Edge b) => a.Low.Y >= b.Low.Y ? Side(b, a.Low) : -Side(a, b.Low);
    private static int Last(Edge a, Edge b) => a.High.Y <= b.High.Y ? Side(b, a.High) : -Side(a, b.High);

    private static int Side(Edge edge, UvPoint point) => edge.Low.X == edge.High.X ? point.X.CompareTo(edge.Low.X)
        : point == edge.Low || point == edge.High ? 0 : -PlanarPredicates.OrientationSign(edge.Low, edge.High, point);
}
