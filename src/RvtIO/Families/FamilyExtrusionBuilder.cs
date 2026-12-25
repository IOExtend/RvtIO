using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The faces of an extrusion for solved variable values; the profiles have passed
/// <see cref="FamilyContourChecks"/>.</summary>
internal static class FamilyExtrusionBuilder
{
    /// <summary>A side face per segment (per flat piece of an arc) and, for every loop that is not a hole, a face at each end with its holes. A loop
    /// inside an odd number of others is a hole. Normals point out of the solid; <paramref name="material"/> gives the
    /// material of each face. With <paramref name="facetsPerTurn"/> above 0 the arcs are cut into facets of a circle of that many
    /// (see <see cref="FamilyContourChecks.Between"/>): the shape to show, where the facets of the file are the shape to compare.
    /// A blend (<see cref="FamilyExtrusion.Blend"/>) has the end face of its other loop at its end, and side faces from each
    /// segment of the outline at the start to the one of the outline at the end it is joined to; its end faces look as the
    /// file stores them unless <paramref name="allOut"/> asks for them to look out.</summary>
    public static List<GeoFace> Faces(FamilyExtrusion extrusion, IReadOnlyList<double> positions,
        Func<FamilyFaceKey, int> material, int facetsPerTurn = 0, bool allOut = false)
    {
        var outlines = FamilyContourChecks.Outlines(extrusion, positions, facetsPerTurn);
        var loops = outlines.Select(outline => outline.Points).ToList();
        var inside = FamilyContourChecks.Nesting(loops);
        var depth = Enumerable.Range(0, loops.Count)
            .Select(loop => Enumerable.Range(0, loops.Count).Count(other => inside[other, loop])).ToArray();
        // 1 for a loop drawn counter-clockwise seen from the end of the axis, -1 for the other way round.
        static int Turn((double U, double V)[] loop) => Math.Sign(Enumerable.Range(0, loop.Length)
            .Sum(i => loop[i].U * loop[(i + 1) % loop.Length].V - loop[(i + 1) % loop.Length].U * loop[i].V));
        var turn = loops.Select(Turn).ToArray();
        var blend = extrusion.Blend;
        ((double U, double V)[] Points, int[] Segments)? ends =
            blend == null ? null : FamilyContourChecks.EndOutline(extrusion, positions, facetsPerTurn);

        double[] Point((double U, double V) corner, double along)
        {
            var point = new double[3];
            point[(extrusion.Axis + 1) % 3] = corner.U;
            point[(extrusion.Axis + 2) % 3] = corner.V;
            point[extrusion.Axis] = along;
            return point;
        }
        // The corners of an outline, counter-clockwise (way 1) or clockwise (way -1) seen from the end of the axis.
        List<double[]> Corners((double U, double V)[] outline, double along, int way)
        {
            var ring = outline.Select(corner => Point(corner, along)).ToList();
            if (Turn(outline) != way) ring.Reverse();
            return ring;
        }
        List<double[]> Ring(int loop, double along, int way) => Corners(loops[loop], along, way);
        GeoFace Face(List<double[]> outer, double[] normal, FamilyFaceKey key) =>
            new((double[])outer[0].Clone(), normal) { OuterVertices = outer, RenderStyleId = material(key) };

        double start = positions[extrusion.Start], end = positions[extrusion.End];
        // A blend drawn from the higher profile to the lower one has its faces wound the other way round.
        int flip = blend != null && end < start ? -1 : 1;
        var faces = new List<GeoFace>();
        for (int loop = 0; loop < loops.Count; loop++)
        {
            if (depth[loop] % 2 != 0) continue;
            var holes = Enumerable.Range(0, loops.Count)
                .Where(hole => inside[loop, hole] && depth[hole] == depth[loop] + 1).ToList();
            // The caps of every loop, a circle as any other, face out of the solid; a family whose stored caps face otherwise is
            // refused by the saved-state check.
            foreach (var (kind, along, way) in new[]
                { (FamilyFaceKind.StartCap, start, -flip), (FamilyFaceKind.EndCap, end, flip) })
            {
                bool inward = blend != null && !allOut && (kind == FamilyFaceKind.StartCap ? blend.StartInward : blend.EndInward);
                int facing = inward ? -way : way;
                var normal = new double[3];
                normal[extrusion.Axis] = facing;
                var cap = Face(ends is { } top && kind == FamilyFaceKind.EndCap ? Corners(top.Points, along, facing) : Ring(loop, along, facing),
                    normal, new(kind, loop));
                if (holes.Count > 0) cap.InnerVertices = holes.Select(hole => Ring(hole, along, -facing)).ToList();
                faces.Add(cap);
            }
        }
        for (int loop = 0; loop < loops.Count; loop++)
        {
            // The right side of a segment is outside a counter-clockwise loop; the solid of a hole lies outside it.
            int outward = depth[loop] % 2 == 0 ? turn[loop] : -turn[loop];
            if (ends is { } other)
            {
                // Where corners are joined by pairs, a side is a fan from a corner of one profile over a segment of the other.
                foreach (var (onStart, segment, apex, across) in blend!.Steps ?? [])
                {
                    // A side between a segment of each profile leans from the one to the other as one of a blend joined segment to segment.
                    if (across >= 0)
                    {
                        var (below, above) = (Row(loops[loop], outlines[loop].Segments, segment), Row(other.Points, other.Segments, across));
                        var cuts = Cuts(below.Count - 1, above.Count - 1);
                        for (int i = 0; i + 1 < cuts.Count; i++)
                        {
                            List<double[]> leaning = [Point(At(below, cuts[i]), start), Point(At(below, cuts[i + 1]), start),
                                Point(At(above, cuts[i + 1]), end), Point(At(above, cuts[i]), end)];
                            if (outward * flip < 0) leaning.Reverse();
                            var (x, y, z) = FamilyRevolutionBuilder.Newell(leaning);
                            double size = Math.Sqrt(x * x + y * y + z * z);
                            faces.Add(Face(leaning, [x / size, y / size, z / size], new(FamilyFaceKind.Side, loop, segment)));
                        }
                        continue;
                    }
                    var (row, corner) = onStart
                        ? (Row(loops[loop], outlines[loop].Segments, segment), Row(other.Points, other.Segments, apex)[0])
                        : (Row(other.Points, other.Segments, segment), Row(loops[loop], outlines[loop].Segments, apex)[0]);
                    for (int i = 0; i + 1 < row.Count; i++)
                    {
                        List<double[]> fan = onStart ? [Point(row[i], start), Point(row[i + 1], start), Point(corner, end)]
                            : [Point(corner, start), Point(row[i + 1], end), Point(row[i], end)];
                        if (outward * flip < 0) fan.Reverse();
                        var (x, y, z) = FamilyRevolutionBuilder.Newell(fan);
                        double size = Math.Sqrt(x * x + y * y + z * z);
                        faces.Add(Face(fan, [x / size, y / size, z / size], new(FamilyFaceKind.Side, onStart ? loop : loop + 1, segment)));
                    }
                }
                if (blend.Steps != null) continue;
                // The side of a blend leans from a segment at the start to the one at the end it is joined to.
                for (int segment = 0; segment < extrusion.Loops[loop].Count; segment++)
                {
                    var (below, above) = (Row(loops[loop], outlines[loop].Segments, segment), Row(other.Points, other.Segments, segment));
                    var cuts = Cuts(below.Count - 1, above.Count - 1);
                    for (int i = 0; i + 1 < cuts.Count; i++)
                    {
                        List<double[]> leaning = [Point(At(below, cuts[i]), start), Point(At(below, cuts[i + 1]), start),
                            Point(At(above, cuts[i + 1]), end), Point(At(above, cuts[i]), end)];
                        if (outward * flip < 0) leaning.Reverse();
                        var (x, y, z) = FamilyRevolutionBuilder.Newell(leaning);
                        double size = Math.Sqrt(x * x + y * y + z * z);
                        faces.Add(Face(leaning, [x / size, y / size, z / size], new(FamilyFaceKind.Side, loop, segment)));
                    }
                }
                continue;
            }
            for (int i = 0; i < loops[loop].Length; i++)
            {
                var (a, b) = (loops[loop][i], loops[loop][(i + 1) % loops[loop].Length]);
                var key = new FamilyFaceKey(FamilyFaceKind.Side, loop, outlines[loop].Segments[i]);
                double length = Math.Sqrt((b.U - a.U) * (b.U - a.U) + (b.V - a.V) * (b.V - a.V));
                var normal = new double[3];
                normal[(extrusion.Axis + 1) % 3] = outward * (b.V - a.V) / length;
                normal[(extrusion.Axis + 2) % 3] = outward * (a.U - b.U) / length;
                List<double[]> quad = [Point(a, start), Point(b, start), Point(b, end), Point(a, end)];
                if (outward < 0) quad.Reverse();
                // A curved segment is a row of flat faces, which all go by the segment.
                faces.Add(Face(quad, normal, key));
            }
        }
        return FamilyTurnedFrame.Back(faces, extrusion.Lean);
    }

    /// <summary>The points of an outline from the start of a segment to the start of the next one.</summary>
    private static List<(double U, double V)> Row((double U, double V)[] points, int[] segments, int segment)
    {
        int first = Array.IndexOf(segments, segment);
        return [.. Enumerable.Range(first, segments.Count(of => of == segment) + 1).Select(p => points[p % points.Length])];
    }

    /// <summary>A side of a blend joins a segment of <paramref name="below"/> facets to one of <paramref name="above"/>: a face
    /// runs from each point where a facet of either begins to the next such point. The points as fractions of the segment, in
    /// turn; each where both have one once.</summary>
    private static List<(long Numerator, long Denominator)> Cuts(int below, int above)
    {
        var cuts = new List<(long, long)>();
        for (int i = 0, j = 0; i <= below;)
        {
            long order = (long)i * above - (long)j * below;
            if (order <= 0)
            {
                cuts.Add((i, below));
                if (order == 0) j++;
                i++;
            }
            else cuts.Add((j++, above));
        }
        return cuts;
    }

    /// <summary>The point of a row of facets the fraction <paramref name="cut"/> of the way along it: on the facet it falls on,
    /// as far along that facet.</summary>
    private static (double U, double V) At(List<(double U, double V)> row, (long Numerator, long Denominator) cut)
    {
        int facets = row.Count - 1;
        long along = cut.Numerator * facets;
        if (along % cut.Denominator == 0) return row[(int)(along / cut.Denominator)];
        int facet = (int)(along / cut.Denominator);
        double t = (double)(along % cut.Denominator) / cut.Denominator;
        var (a, b) = (row[facet], row[facet + 1]);
        return (a.U + (b.U - a.U) * t, a.V + (b.V - a.V) * t);
    }
}
