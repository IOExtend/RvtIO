using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The faces of an extrusion for solved variable values; the profiles have passed
/// <see cref="FamilyContourChecks"/>.</summary>
internal static class FamilyExtrusionBuilder
{
    /// <summary>A side face per segment (per flat piece of an arc) and, for every loop that is not a hole, a face at each end with its holes. A loop
    /// inside an odd number of others is a hole. Normals point out of the solid, but those of the ends of a circle, which are as
    /// the file stores them unless <paramref name="allOut"/> asks for them to point out too; <paramref name="material"/> gives the
    /// material of each face. With <paramref name="facetsPerTurn"/> above 0 the arcs are cut into facets of a circle of that many
    /// (see <see cref="FamilyContourChecks.Between"/>): the shape to show, where the facets of the file are the shape to compare.</summary>
    public static List<GeoFace> Faces(FamilyExtrusion extrusion, IReadOnlyList<double> positions,
        Func<FamilyFaceKey, int> material, int facetsPerTurn = 0, bool allOut = false)
    {
        var outlines = FamilyContourChecks.Outlines(extrusion, positions, facetsPerTurn);
        var loops = outlines.Select(outline => outline.Points).ToList();
        var inside = FamilyContourChecks.Nesting(loops);
        var depth = Enumerable.Range(0, loops.Count)
            .Select(loop => Enumerable.Range(0, loops.Count).Count(other => inside[other, loop])).ToArray();
        // 1 for a loop drawn counter-clockwise seen from the end of the axis, -1 for the other way round.
        var turn = loops.Select(loop => Math.Sign(Enumerable.Range(0, loop.Length)
            .Sum(i => loop[i].U * loop[(i + 1) % loop.Length].V - loop[(i + 1) % loop.Length].U * loop[i].V))).ToArray();

        double[] Point((double U, double V) corner, double along)
        {
            var point = new double[3];
            point[(extrusion.Axis + 1) % 3] = corner.U;
            point[(extrusion.Axis + 2) % 3] = corner.V;
            point[extrusion.Axis] = along;
            return point;
        }
        // The corners of a loop, counter-clockwise (way 1) or clockwise (way -1) seen from the end of the axis.
        List<double[]> Ring(int loop, double along, int way)
        {
            var ring = loops[loop].Select(corner => Point(corner, along)).ToList();
            if (turn[loop] != way) ring.Reverse();
            return ring;
        }
        GeoFace Face(List<double[]> outer, double[] normal, FamilyFaceKey key) =>
            new((double[])outer[0].Clone(), normal) { OuterVertices = outer, RenderStyleId = material(key) };

        double start = positions[extrusion.Start], end = positions[extrusion.End];
        var faces = new List<GeoFace>();
        for (int loop = 0; loop < loops.Count; loop++)
        {
            if (depth[loop] % 2 != 0) continue;
            var holes = Enumerable.Range(0, loops.Count)
                .Where(hole => inside[loop, hole] && depth[hole] == depth[loop] + 1).ToList();
            // The file stores the caps of a loop of arcs alone, a circle, facing inward (every one of the 17 such extrusions of
            // the corpus, whichever way the circle is drawn; and the ring of the sample valve, a circle with a circle for its
            // hole), and the caps of the other loops facing outward. A loop of arcs with a hole of lines, or a loop of arcs and
            // lines, is not measured: it takes the outward way, and a family whose stored caps differ is refused by the
            // saved-state check.
            bool OfArcs(int of) => extrusion.Arcs?[of].All(arc => arc != null) == true;
            bool circle = !allOut && OfArcs(loop) && holes.All(OfArcs);
            foreach (var (kind, along, way) in new[]
                { (FamilyFaceKind.StartCap, start, -1), (FamilyFaceKind.EndCap, end, 1) })
            {
                int facing = circle ? -way : way;
                var normal = new double[3];
                normal[extrusion.Axis] = facing;
                var cap = Face(Ring(loop, along, facing), normal, new(kind, loop));
                if (holes.Count > 0) cap.InnerVertices = holes.Select(hole => Ring(hole, along, -facing)).ToList();
                faces.Add(cap);
            }
        }
        for (int loop = 0; loop < loops.Count; loop++)
        {
            // The right side of a segment is outside a counter-clockwise loop; the solid of a hole lies outside it.
            int outward = depth[loop] % 2 == 0 ? turn[loop] : -turn[loop];
            for (int i = 0; i < loops[loop].Length; i++)
            {
                var (a, b) = (loops[loop][i], loops[loop][(i + 1) % loops[loop].Length]);
                double length = Math.Sqrt((b.U - a.U) * (b.U - a.U) + (b.V - a.V) * (b.V - a.V));
                var normal = new double[3];
                normal[(extrusion.Axis + 1) % 3] = outward * (b.V - a.V) / length;
                normal[(extrusion.Axis + 2) % 3] = outward * (a.U - b.U) / length;
                List<double[]> quad = [Point(a, start), Point(b, start), Point(b, end), Point(a, end)];
                if (outward < 0) quad.Reverse();
                // A curved segment is a row of flat faces, which all go by the segment.
                faces.Add(Face(quad, normal, new(FamilyFaceKind.Side, loop, outlines[loop].Segments[i])));
            }
        }
        return faces;
    }
}
