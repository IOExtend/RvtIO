using RvtIO.BuiltIns;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    /// <summary>The span of a floor's cut that faces a slab edge's cut is a seam inside one slab: the reference does
    /// not ink it. The two chords lie on one line, with opposite face normals.</summary>
    internal static IEnumerable<CollectedEdge> WithoutSlabSeams(CollectedEdge edge, int index,
        IReadOnlyDictionary<int, (int ElementId, int CategoryId)> owners,
        IReadOnlyList<(double X1, double Y1, double X2, double Y2, double Nx, double Ny, double Nz, int TypeId,
            int CategoryId, double Depth)> chords)
    {
        var owner = owners[index];
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
        double lengthSquared = dx * dx + dy * dy;
        var self = chords[index];
        var covered = new List<(double From, double To)>();
        if (lengthSquared > 0)
        {
            double length = Math.Sqrt(lengthSquared);
            foreach (var (other, otherOwner) in owners)
            {
                if (other == index || otherOwner.ElementId == owner.ElementId || otherOwner.CategoryId == owner.CategoryId)
                    continue;
                var chord = chords[other];
                if (self.Nx * chord.Nx + self.Ny * chord.Ny + self.Nz * chord.Nz > -0.99) continue;
                double ax = chord.X1 - edge.X1, ay = chord.Y1 - edge.Y1, bx = chord.X2 - edge.X1, by = chord.Y2 - edge.Y1;
                if (Math.Abs(ax * dy - ay * dx) > 0.01 * length || Math.Abs(bx * dy - by * dx) > 0.01 * length) continue;
                double from = Math.Max(0, Math.Min(ax * dx + ay * dy, bx * dx + by * dy) / lengthSquared);
                double to = Math.Min(1, Math.Max(ax * dx + ay * dy, bx * dx + by * dy) / lengthSquared);
                if (to - from > 1e-9) covered.Add((from, to));
            }
        }

        if (covered.Count == 0)
        {
            yield return edge;
            yield break;
        }

        double cursor = 0;
        foreach (var (from, to) in covered.OrderBy(interval => interval.From))
        {
            if (from > cursor + 1e-9) yield return Slice(cursor, from);
            cursor = Math.Max(cursor, to);
        }
        if (cursor < 1 - 1e-9) yield return Slice(cursor, 1);

        CollectedEdge Slice(double from, double to) => edge with
        {
            X1 = edge.X1 + dx * from, Y1 = edge.Y1 + dy * from,
            X2 = edge.X1 + dx * to, Y2 = edge.Y1 + dy * to,
        };
    }
}
