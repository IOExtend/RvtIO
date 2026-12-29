namespace RvtIO.Geometry;

internal static class GeometryValidation
{
    /// <summary>Checks that the six bounds coordinates are finite and each minimum is at or below its maximum.</summary>
    internal static bool BoundsAreValid(double[]? bounds)
    {
        if (bounds is not { Length: >= 6 }) return false;
        for (int i = 0; i < 6; i++)
            if (!double.IsFinite(bounds[i])) return false;
        return bounds[0] <= bounds[3] && bounds[1] <= bounds[4] && bounds[2] <= bounds[5];
    }

    internal static bool AllVerticesStrictlyInside(IReadOnlyList<double[]> inner, IReadOnlyList<double[]> outer)
    {
        double nx = 0, ny = 0, nz = 0;
        for (int index = 0; index < outer.Count; index++)
        {
            var a = outer[index];
            var b = outer[(index + 1) % outer.Count];
            nx += (a[1] - b[1]) * (a[2] + b[2]);
            ny += (a[2] - b[2]) * (a[0] + b[0]);
            nz += (a[0] - b[0]) * (a[1] + b[1]);
        }
        int drop = Math.Abs(nx) >= Math.Abs(ny) && Math.Abs(nx) >= Math.Abs(nz) ? 0 : Math.Abs(ny) >= Math.Abs(nz) ? 1 : 2;
        (double U, double V) Project(double[] point) => drop switch
        {
            0 => (point[1], point[2]),
            1 => (point[0], point[2]),
            _ => (point[0], point[1]),
        };
        var polygon = outer.Select(Project).ToArray();
        const double tolerance = 1e-9;
        foreach (var vertex in inner)
        {
            var (u, v) = Project(vertex);
            bool inside = false;
            for (int index = 0; index < polygon.Length; index++)
            {
                var (u1, v1) = polygon[index];
                var (u2, v2) = polygon[(index + 1) % polygon.Length];
                double dx = u2 - u1, dy = v2 - v1, length = Math.Sqrt(dx * dx + dy * dy);
                if (length > 0)
                {
                    double along = ((u - u1) * dx + (v - v1) * dy) / length;
                    double across = Math.Abs((u - u1) * dy - (v - v1) * dx) / length;
                    if (across <= tolerance && along >= -tolerance && along <= length + tolerance) return false;
                }
                if ((v1 > v) != (v2 > v) && u < (u2 - u1) * (v - v1) / (v2 - v1) + u1) inside = !inside;
            }
            if (!inside) return false;
        }
        return true;
    }

    /// <summary>
    /// Groups the loops of one planar face into its connected regions: the outer loop of each and the holes directly inside
    /// it, as indices into <paramref name="rings"/>, in the order of the outer loops. A loop inside a hole is a region again.
    /// The loops may touch but not cross.
    /// </summary>
    internal static List<(int Outer, List<int> Holes)> CoplanarRegions(IReadOnlyList<IReadOnlyList<double[]>> rings)
    {
        if (rings.Count == 0) return [];
        // one projection for all loops: along the axis the largest one is flattest against
        double[] Normal(IReadOnlyList<double[]> ring)
        {
            double[] normal = [0, 0, 0];
            for (int index = 0; index < ring.Count; index++)
            {
                var a = ring[index];
                var b = ring[(index + 1) % ring.Count];
                normal[0] += (a[1] - b[1]) * (a[2] + b[2]);
                normal[1] += (a[2] - b[2]) * (a[0] + b[0]);
                normal[2] += (a[0] - b[0]) * (a[1] + b[1]);
            }
            return normal;
        }
        var normals = rings.Select(Normal).ToArray();
        var plane = normals.MaxBy(normal => normal.Sum(value => value * value))!;
        int drop = Enumerable.Range(0, 3).MaxBy(axis => Math.Abs(plane[axis]));
        int first = drop == 0 ? 1 : 0, second = drop == 2 ? 1 : 2;
        var flat = rings.Select(ring => ring.Select(point => (U: point[first], V: point[second])).ToArray()).ToArray();
        var areas = normals.Select(normal => Math.Abs(normal[drop])).ToArray();

        // the holder of a loop is the smallest loop around it; the largest loops come first, so it is placed before
        var holder = new int[rings.Count];
        var depth = new int[rings.Count];
        foreach (int index in Enumerable.Range(0, rings.Count).OrderByDescending(index => areas[index]))
        {
            holder[index] = -1;
            foreach (int candidate in Enumerable.Range(0, rings.Count).Where(other => areas[other] > areas[index]).OrderBy(other => areas[other]))
                if (LiesInside(flat[index], flat[candidate]))
                {
                    holder[index] = candidate;
                    depth[index] = depth[candidate] + 1;
                    break;
                }
        }
        return Enumerable.Range(0, rings.Count).Where(index => depth[index] % 2 == 0)
            .Select(index => (index, Enumerable.Range(0, rings.Count).Where(hole => depth[hole] % 2 == 1 && holder[hole] == index).ToList()))
            .ToList();
    }

    // Loops of one face do not cross, so one point tells. The corner or the middle of an edge farthest from the outline is
    // taken: points where the loops touch may lie on either side by rounding or by the chords of an arc.
    private static bool LiesInside((double U, double V)[] ring, (double U, double V)[] outline)
    {
        double farthest = 1e-9;
        bool result = false;
        for (int corner = 0; corner < ring.Length; corner++)
        {
            var next = ring[(corner + 1) % ring.Length];
            foreach (var (u, v) in new[] { ring[corner], ((ring[corner].U + next.U) / 2, (ring[corner].V + next.V) / 2) })
            {
                bool inside = false;
                double nearest = double.PositiveInfinity;
                for (int index = 0; index < outline.Length; index++)
                {
                    var (u1, v1) = outline[index];
                    var (u2, v2) = outline[(index + 1) % outline.Length];
                    double du = u2 - u1, dv = v2 - v1, square = du * du + dv * dv;
                    double along = square > 0 ? Math.Clamp(((u - u1) * du + (v - v1) * dv) / square, 0, 1) : 0;
                    nearest = Math.Min(nearest, double.Hypot(u1 + along * du - u, v1 + along * dv - v));
                    if ((v1 > v) != (v2 > v) && u < du * (v - v1) / dv + u1) inside = !inside;
                }
                if (nearest > farthest) (farthest, result) = (nearest, inside);
            }
        }
        return result;
    }
}
