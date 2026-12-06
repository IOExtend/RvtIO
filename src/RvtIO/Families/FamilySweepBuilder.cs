using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>The faces of a sweep for solved variable values; the path and the profile have passed <see cref="Holds"/>. A point
/// of the profile has a coordinate A to the side of the path, and B along the normal of the plane of the path.</summary>
internal static class FamilySweepBuilder
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The key of every face of a sweep: they are all of one style.</summary>
    public static readonly FamilyFaceKey SideKey = new(FamilyFaceKind.Side);

    /// <summary>The axis square to a segment of a path in the plane of the path, and the way along it of the normal of that
    /// plane crossed with the direction of the segment: the side of the path that A goes to.</summary>
    internal static (int Axis, int Way) Side(int normal, FamilyStep step) =>
        (3 - normal - step.Axis, step.Axis == (normal + 1) % 3 ? step.Way : -step.Way);

    /// <summary>A flat face per end of an open path; along each segment a flat face per facet of an arc of the profile, and
    /// one for each plane that the lines of the profile sweep, whole across the mitres. Normals point out of the solid. With
    /// <paramref name="facetsPerTurn"/> above 0 the arcs are cut into facets of a circle of that many (see
    /// <see cref="FamilyContourChecks.Between"/>).</summary>
    public static List<GeoFace> Faces(FamilySweep sweep, IReadOnlyList<double> positions, int facetsPerTurn = 0)
    {
        var (flat, curved) = Build(sweep, positions, facetsPerTurn);
        return [.. flat, .. curved];
    }

    /// <summary>Whether the sweep is still one for these positions: its profile as an extrusion keeps one, the corners no join
    /// closes together, every segment of the path of some length wherever the profile is on it, and no two segments that do
    /// not follow each other within reach of one another.</summary>
    internal static bool Holds(FamilySweep sweep, IReadOnlyList<double> positions, double[] stored)
    {
        foreach (var arc in (sweep.Arcs ?? []).SelectMany(loop => loop).OfType<FamilyArcSegment>())
            if (!(positions[arc.Radius] > Tolerance && double.IsFinite(positions[arc.Radius]))) return false;
        int along = sweep.Steps[sweep.On].Axis;
        foreach (var gap in sweep.Gaps)
            for (int axis = 0; axis < 3; axis++)
                if (axis != along && !(Math.Abs(positions[Component(gap.First, axis)] - positions[Component(gap.Second, axis)]) <= Tolerance))
                    return false;
        var profile = Profile(sweep, positions, 0).Select(outline => outline.Points).ToList();
        if (!FamilyContourChecks.OutlinesHold(profile, [.. Profile(sweep, stored, 0).Select(outline => outline.Points)])) return false;

        var points = profile.SelectMany(loop => loop).ToList();
        var boxes = new List<double[]>();
        for (int segment = 0; segment < sweep.Steps.Count; segment++)
        {
            var step = sweep.Steps[segment];
            var (side, _) = Side(sweep.Normal, step);
            int next = (segment + 1) % sweep.Path.Count;
            bool Goes(double from, double to) => (to - from) * step.Way > Tolerance;
            // The path itself too: past its mitres a profile to one side reaches forward along a segment turned round.
            if (!Goes(positions[Component(sweep.Path[segment], step.Axis)], positions[Component(sweep.Path[next], step.Axis)]))
                return false;
            double[] box = [double.MaxValue, double.MaxValue, double.MinValue, double.MinValue];
            foreach (var point in points)
            {
                var from = At(sweep, positions, segment, point);
                var to = At(sweep, positions, next, point);
                if (!Goes(from[step.Axis], to[step.Axis])) return false;
                foreach (var end in new[] { from, to })
                {
                    box = [Math.Min(box[0], end[step.Axis]), Math.Min(box[1], end[side]),
                        Math.Max(box[2], end[step.Axis]), Math.Max(box[3], end[side])];
                }
            }
            // In the order of the axes of the plane of the path, the same for every segment.
            boxes.Add(step.Axis == (sweep.Normal + 1) % 3 ? box : [box[1], box[0], box[3], box[2]]);
        }
        // shortcut: the boxes of the segments, not their shapes; a path that winds within the reach of its profile is refused.
        for (int first = 0; first < boxes.Count; first++)
            for (int second = first + 2; second < boxes.Count; second++)
            {
                if (sweep.Closed && first == 0 && second == boxes.Count - 1) continue;
                var (a, b) = (boxes[first], boxes[second]);
                if (a[0] <= b[2] + Tolerance && b[0] <= a[2] + Tolerance && a[1] <= b[3] + Tolerance && b[1] <= a[3] + Tolerance)
                    return false;
            }
        return true;
    }

    /// <summary>The stored face whose styles the faces of the sweep take, when the stored faces are those of the sweep at the
    /// stored positions: the flat ones one for one, and the curved ones each on the cylinder of one arc of the profile along
    /// one segment, which they reach from end to end; all of one material, the one <paramref name="material"/> gives when a
    /// parameter does. Null otherwise. With <paramref name="shapeOnly"/> the styles are not compared, and with
    /// <paramref name="insideOut"/> the flat faces are compared turned over.</summary>
    internal static GeoFace? Match(FamilySweep sweep, IReadOnlyList<double> positions, IReadOnlyList<GeoFace> stored, int? material,
        bool insideOut = false, bool shapeOnly = false)
    {
        if (stored.Count == 0) return null;
        // No material is stored as nothing or as an id that is not one.
        static int Material(int? style) => Math.Max(style ?? 0, 0);
        var one = stored[0];
        if (!shapeOnly && stored.Any(face => Material(face.RenderStyleId) != Material(material ?? one.RenderStyleId)
                || face.GeometryStyle != one.GeometryStyle || face.NestedRenderStyleId != one.NestedRenderStyleId)) return null;

        var left = stored.Where(face => face.Surface == null).ToList();
        foreach (var face in Build(sweep, positions, 0).Flat)
        {
            if (insideOut) FamilySavedState.TurnedOver(face);
            int found = left.FindIndex(candidate => FamilySavedState.SameShape(face, candidate));
            if (found < 0) return null;
            left.RemoveAt(found);
        }
        if (left.Count > 0) return null;

        // The file stores a curved side as faces of its own on the surface, so each is placed on the piece of the sweep it is of.
        var pieces = Pieces(sweep, positions).ToList();
        var corners = pieces.Select(_ => new List<double[]>()).ToList();
        foreach (var face in stored.Where(face => face.Surface != null))
        {
            var fits = Enumerable.Range(0, pieces.Count).Where(piece => pieces[piece].Takes(face)).ToList();
            if (fits is not [int only]) return null;
            corners[only].AddRange(face.OuterVertices!);
        }
        return Enumerable.Range(0, pieces.Count).All(piece => pieces[piece].Corners.All(corner =>
            corners[piece].Any(held => Close(held, corner)))) ? one : null;
    }

    // An arc of the profile along a segment: the points that pin its cylinder, its corners among them, and whether a point of
    // that cylinder lies on this part of it.
    private sealed record Piece(double[][] Corners, double[][] Samples, Func<double[], bool> Reaches)
    {
        public bool Takes(GeoFace face) => face.OuterVertices is { Count: >= 3 } corners && corners.All(corner => corner.Length == 3 && Reaches(corner))
            && Samples.All(sample => face.Surface!.TryLocate(sample, out var nearest, out _, out _, out _) && Close(nearest, sample));
    }

    private static IEnumerable<Piece> Pieces(FamilySweep sweep, IReadOnlyList<double> positions)
    {
        if (sweep.Arcs == null) yield break;
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along;
        bool sideFirst = (along + 1) % 3 == across;
        var (_, onWay) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = positions[Component(sweep.Path[sweep.On], across)];
        for (int loop = 0; loop < sweep.Loops.Count; loop++)
            for (int i = 0; i < sweep.Loops[loop].Count; i++)
            {
                if (sweep.Arcs[loop][i] is not { } arc) continue;
                double centreU = positions[arc.CenterU], centreV = positions[arc.CenterV], radius = positions[arc.Radius];
                double start = Math.PI / 2 * arc.StartQuarter, turn = Math.PI / 2 * arc.Quarters;
                (double A, double B) Point(double part)
                {
                    double angle = start + arc.Way * turn * part;
                    double u = centreU + radius * Math.Cos(angle), v = centreV + radius * Math.Sin(angle);
                    var (m, b) = sideFirst ? (u, v) : (v, u);
                    return (onWay * (m - origin), b);
                }
                for (int segment = 0; segment < sweep.Steps.Count; segment++)
                {
                    int from = segment, to = (segment + 1) % sweep.Path.Count;
                    var step = sweep.Steps[segment];
                    var (side, way) = Side(sweep.Normal, step);
                    var path = sweep.Path[segment];
                    double[] corner = [positions[path.X], positions[path.Y], positions[path.Z]];
                    double[][] ends = [At(sweep, positions, from, Point(0)), At(sweep, positions, from, Point(1)),
                        At(sweep, positions, to, Point(0)), At(sweep, positions, to, Point(1))];
                    yield return new(ends, [.. ends, At(sweep, positions, from, Point(0.5)), At(sweep, positions, to, Point(0.5))], point =>
                    {
                        var at = (A: way * (point[side] - corner[side]), B: point[sweep.Normal]);
                        var (m, b) = (origin + onWay * at.A, at.B);
                        var (u, v) = sideFirst ? (m, b) : (b, m);
                        // On the circle, or inside it as far as the middle of one of three chords to the quarter.
                        double distance = Math.Sqrt((u - centreU) * (u - centreU) + (v - centreV) * (v - centreV));
                        if (!(distance >= radius * Math.Cos(Math.PI / 12) - Tolerance && distance <= radius + Tolerance)) return false;
                        double angle = (arc.Way * (Math.Atan2(v - centreV, u - centreU) - start)) % (2 * Math.PI);
                        if (angle < 0) angle += 2 * Math.PI;
                        double slack = Tolerance / radius;
                        if (!(angle <= turn + slack || angle >= 2 * Math.PI - slack)) return false;
                        double reached = point[step.Axis] * step.Way;
                        return reached >= At(sweep, positions, from, at)[step.Axis] * step.Way - Tolerance
                            && reached <= At(sweep, positions, to, at)[step.Axis] * step.Way + Tolerance;
                    });
                }
            }
    }

    private static (List<GeoFace> Flat, List<GeoFace> Curved) Build(FamilySweep sweep, IReadOnlyList<double> positions, int facetsPerTurn)
    {
        var outlines = Profile(sweep, positions, facetsPerTurn);
        var inside = FamilyContourChecks.Nesting([.. outlines.Select(outline => outline.Points)]);
        var depth = Enumerable.Range(0, outlines.Count)
            .Select(loop => Enumerable.Range(0, outlines.Count).Count(other => inside[other, loop])).ToArray();
        // Outer loops run counter-clockwise and holes clockwise, seen along the segment the profile is drawn on.
        for (int loop = 0; loop < outlines.Count; loop++)
        {
            var (points, segments) = outlines[loop];
            int count = points.Length;
            int turn = Math.Sign(Enumerable.Range(0, count)
                .Sum(i => points[i].U * points[(i + 1) % count].V - points[(i + 1) % count].U * points[i].V));
            if (turn == (depth[loop] % 2 == 0 ? 1 : -1)) continue;
            outlines[loop] = ([.. points.AsEnumerable().Reverse()], [.. Enumerable.Range(0, count).Select(i => segments[(2 * count - 2 - i) % count])]);
        }

        var flat = new List<GeoFace>();
        var curved = new List<GeoFace>();
        int steps = sweep.Steps.Count;
        if (!sweep.Closed)
            foreach (var (segment, corner, way) in new[] { (0, 0, -1), (steps - 1, steps, 1) })
            {
                var normal = new double[3];
                normal[sweep.Steps[segment].Axis] = way * sweep.Steps[segment].Way;
                for (int loop = 0; loop < outlines.Count; loop++)
                {
                    if (depth[loop] % 2 != 0) continue;
                    List<double[]> Ring(int of)
                    {
                        var ring = outlines[of].Points.Select(point => At(sweep, positions, corner, point)).ToList();
                        if (way < 0) ring.Reverse();
                        return ring;
                    }
                    var holes = Enumerable.Range(0, outlines.Count)
                        .Where(hole => inside[loop, hole] && depth[hole] == depth[loop] + 1).Select(Ring).ToList();
                    flat.Add(Face(Ring(loop), (double[])normal.Clone(), holes));
                }
            }

        var planes = new List<(int Axis, int Way, double At, List<List<double[]>> Pieces)>();
        for (int segment = 0; segment < steps; segment++)
        {
            var (side, way) = Side(sweep.Normal, sweep.Steps[segment]);
            int next = (segment + 1) % sweep.Path.Count;
            for (int loop = 0; loop < outlines.Count; loop++)
            {
                var (points, segments) = outlines[loop];
                for (int i = 0; i < points.Length; i++)
                {
                    var (p, q) = (points[i], points[(i + 1) % points.Length]);
                    double a = q.U - p.U, b = q.V - p.V, length = Math.Sqrt(a * a + b * b);
                    List<double[]> quad = [At(sweep, positions, segment, p), At(sweep, positions, segment, q),
                        At(sweep, positions, next, q), At(sweep, positions, next, p)];
                    if (sweep.Arcs?[loop][segments[i]] != null)
                    {
                        var normal = new double[3];
                        normal[side] = way * b / length;
                        normal[sweep.Normal] = -a / length;
                        curved.Add(Face(quad, normal, []));
                        continue;
                    }
                    // A line of the profile along one of its axes sweeps a plane across the other.
                    var (axis, faces, at) = Math.Abs(b) <= Math.Abs(a)
                        ? (sweep.Normal, -Math.Sign(a), p.V) : (side, way * Math.Sign(b), quad[0][side]);
                    int found = planes.FindIndex(plane => plane.Axis == axis && plane.Way == faces && Math.Abs(plane.At - at) <= Tolerance);
                    if (found < 0)
                    {
                        found = planes.Count;
                        planes.Add((axis, faces, at, []));
                    }
                    planes[found].Pieces.Add(quad);
                }
            }
        }
        foreach (var (axis, way, _, pieces) in planes) flat.AddRange(Joined(pieces, axis, way));
        return (flat, curved);
    }

    /// <summary>The faces that pieces of one plane make: the sides two of them share, run both ways, go, and what is left runs
    /// round the faces and their holes.</summary>
    private static IEnumerable<GeoFace> Joined(List<List<double[]>> pieces, int axis, int way)
    {
        var sides = new List<(double[] From, double[] To)>();
        foreach (var piece in pieces)
            for (int i = 0; i < piece.Count; i++)
            {
                var (from, to) = (piece[i], piece[(i + 1) % piece.Count]);
                int back = sides.FindIndex(side => Close(side.From, to) && Close(side.To, from));
                if (back >= 0) sides.RemoveAt(back);
                else sides.Add((from, to));
            }
        var rings = new List<List<double[]>>();
        while (sides.Count > 0)
        {
            var (from, to) = sides[0];
            sides.RemoveAt(0);
            List<double[]> ring = [from];
            while (!Close(to, ring[0]))
            {
                int next = sides.FindIndex(side => Close(side.From, to));
                ring.Add(to);
                to = sides[next].To;
                sides.RemoveAt(next);
            }
            rings.Add(ring);
        }
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        var flat = rings.Select(ring => ring.Select(point => (U: point[u], V: point[v])).ToArray()).ToList();
        var area = flat.Select(ring => Enumerable.Range(0, ring.Length)
            .Sum(i => ring[i].U * ring[(i + 1) % ring.Length].V - ring[(i + 1) % ring.Length].U * ring[i].V)).ToList();
        var inside = FamilyContourChecks.Nesting(flat);
        var outer = Enumerable.Range(0, rings.Count).Where(ring => area[ring] * way > 0).ToList();
        // A hole is of the smallest face round it.
        var holeOf = Enumerable.Range(0, rings.Count).Except(outer).ToDictionary(hole => hole,
            hole => outer.Where(ring => inside[ring, hole]).OrderBy(ring => Math.Abs(area[ring])).First());
        var normal = new double[3];
        normal[axis] = way;
        return outer.Select(ring => Face(rings[ring], (double[])normal.Clone(),
            holeOf.Where(hole => hole.Value == ring).Select(hole => rings[hole.Key]).ToList()));
    }

    private static GeoFace Face(List<double[]> outer, double[] normal, List<List<double[]>> holes)
    {
        var face = new GeoFace((double[])outer[0].Clone(), normal) { OuterVertices = outer };
        if (holes.Count > 0) face.InnerVertices = holes;
        return face;
    }

    /// <summary>The outlines of the loops of the profile, cut as <see cref="FamilyContourChecks.Between"/> says, in A, which is
    /// U here, and B, which is V.</summary>
    private static List<((double U, double V)[] Points, int[] Segments)> Profile(FamilySweep sweep, IReadOnlyList<double> positions,
        int facetsPerTurn)
    {
        int along = sweep.Steps[sweep.On].Axis, across = 3 - sweep.Normal - along;
        bool sideFirst = (along + 1) % 3 == across;
        var (_, way) = Side(sweep.Normal, sweep.Steps[sweep.On]);
        double origin = positions[Component(sweep.Path[sweep.On], across)];
        return [.. FamilyContourChecks.Outlines(sweep.Loops, sweep.Arcs, along, positions, facetsPerTurn).Select(outline =>
            (outline.Points.Select(point =>
            {
                var (m, b) = sideFirst ? (point.U, point.V) : (point.V, point.U);
                return (U: way * (m - origin), V: b);
            }).ToArray(), outline.Segments))];
    }

    /// <summary>The point of the profile at <paramref name="corner"/> of the path: as far to the side of each segment that meets
    /// there as the profile has it, so that at a mitre it is on both.</summary>
    private static double[] At(FamilySweep sweep, IReadOnlyList<double> positions, int corner, (double A, double B) point)
    {
        var vertex = sweep.Path[corner];
        double[] at = [positions[vertex.X], positions[vertex.Y], positions[vertex.Z]];
        at[sweep.Normal] = point.B;
        int count = sweep.Steps.Count;
        // Segment corner - 1 ends there and segment corner starts there.
        foreach (int segment in new[] { corner - 1, corner })
        {
            if (!sweep.Closed && (segment < 0 || segment >= count)) continue;
            var (side, way) = Side(sweep.Normal, sweep.Steps[(segment + count) % count]);
            at[side] += way * point.A;
        }
        return at;
    }

    private static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;

    private static bool Close(double[] a, double[] b) =>
        Math.Abs(a[0] - b[0]) <= Tolerance && Math.Abs(a[1] - b[1]) <= Tolerance && Math.Abs(a[2] - b[2]) <= Tolerance;
}
