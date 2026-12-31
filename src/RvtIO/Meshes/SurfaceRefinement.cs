using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Meshes;

/// <summary>
/// Cuts the curved faces of a body finer, on the surfaces of the file, to show them round. A corner of the stored patches that
/// lies on the chord of a neighbour is first put on the surfaces. Then an edge is cut by what the faces it lies between are:
/// every new point is on all of their surfaces, and both faces take the same points, so no crack opens. An edge of a patch
/// whose surface is not read, an edge with an end off its surfaces, and one whose middle is not found on all of them, is left
/// whole.
/// </summary>
internal static class SurfaceRefinement
{
    /// <summary>The widest angle of an edge about the axis of a surface, or along its profile arc, that is left uncut.</summary>
    internal const double MaxAngle = 6 * Math.PI / 180;

    // Points closer than this are one corner of the body, and a point this far from a surface is on it (feet).
    private const double Tolerance = 1e-6;

    // Every cut halves the angle of an edge: no edge of a surface needs more.
    private const int MaxDepth = 12;

    internal static IReadOnlyList<GeoFace> Refine(IReadOnlyList<GeoFace> faces, double maxAngle = MaxAngle) =>
        Refine(faces, out _, maxAngle);

    internal static IReadOnlyList<GeoFace> Refine(IReadOnlyList<GeoFace> faces, out bool hasTakenNode, double maxAngle = MaxAngle,
        List<int>? sourceIndices = null)
    {
        if (!faces.Any(face => face.DisplayFace.Surface != null))
        {
            sourceIndices?.AddRange(Enumerable.Range(0, faces.Count));
            hasTakenNode = faces.Any(face => face.HasTakenNode);
            return faces;
        }
        var drawn = faces.Any(face => face.DrawnDuplicate != null) ? faces.Select(face => face.DisplayFace).ToList() : faces;
        return Cut(Settle(drawn), faces, maxAngle, out hasTakenNode, sourceIndices);
    }

    // What a corner or an edge lies on.
    private class Bounds
    {
        public List<ExactSurface> Curved { get; } = [];
        public List<(double[] Origin, double[] Normal)> Flat { get; } = [];
        // It lies on a patch whose surface is not read: it is left as the file has it.
        public bool Fixed;

        public void Add(GeoFace face, (double[] Origin, double[] Normal)? plane)
        {
            if (face.Surface is { } surface)
            {
                if (!Curved.Contains(surface)) Curved.Add(surface);
            }
            else if (plane is { } flat) Flat.Add(flat);
            else Fixed = true;
        }
    }

    private sealed class Edge : Bounds
    {
        // The corner in the middle: 0 not asked for yet, -1 none, else its number plus 1.
        public int Middle;
        // A face it lies on has a corner off its surface.
        public bool Rough;
    }

    private sealed class Corner : Bounds
    {
        // The longest edge of a face at the corner.
        public double Reach;
    }

    // The corners of the faces: points closer than the tolerance are one.
    private sealed class Weld
    {
        private readonly Dictionary<(long, long, long), List<int>> _cells = new();

        public List<double[]> Points { get; } = [];

        public int Number(double[] point)
        {
            var cell = (X: (long)Math.Floor(point[0] / (4 * Tolerance)), Y: (long)Math.Floor(point[1] / (4 * Tolerance)),
                Z: (long)Math.Floor(point[2] / (4 * Tolerance)));
            for (long x = cell.X - 1; x <= cell.X + 1; x++)
                for (long y = cell.Y - 1; y <= cell.Y + 1; y++)
                    for (long z = cell.Z - 1; z <= cell.Z + 1; z++)
                        if (_cells.TryGetValue((x, y, z), out var near))
                            foreach (int index in near)
                                if (Distance(Points[index], point) <= Tolerance) return index;
            if (!_cells.TryGetValue(cell, out var own)) _cells[cell] = own = [];
            own.Add(Points.Count);
            Points.Add(point);
            return Points.Count - 1;
        }

        // The rings of a face as numbers of corners, the same rings as its triangulation takes and in the order of its vertices;
        // null for a face without a polygon of finite points.
        public List<int>[]? Rings(GeoFace face)
        {
            if (face.OuterVertices is not { Count: >= 3 } outer) return null;
            var loops = new List<List<double[]>> { outer };
            if (face.InnerVertices != null) loops.AddRange(face.InnerVertices.Where(ring => ring is { Count: >= 3 }));
            if (loops.Any(loop => loop.Any(p => p.Length < 3 || !double.IsFinite(p[0]) || !double.IsFinite(p[1]) || !double.IsFinite(p[2]))))
                return null;
            return loops.Select(loop => loop.Select(Number).ToList()).ToArray();
        }
    }

    private static GeoFace WithRings(GeoFace face, IReadOnlyList<List<int>> rings, List<double[]> points)
    {
        var copy = face.Copy();
        copy.OuterVertices = rings[0].Select(i => points[i]).ToList();
        copy.InnerVertices = rings.Count > 1 ? rings.Skip(1).Select(ring => ring.Select(i => points[i]).ToList()).ToList() : null;
        return copy;
    }

    // The stored patches can have a corner on the straight chord of a neighbour, off their surface. Such a corner is given to
    // every face whose chord it lies on without naming it, and put where the surfaces and planes of its faces meet.
    private static IReadOnlyList<GeoFace> Settle(IReadOnlyList<GeoFace> faces)
    {
        var weld = new Weld();
        var rings = faces.Select(weld.Rings).ToArray();
        var points = weld.Points;
        var off = new Dictionary<int, HashSet<int>>(); // by geometry node
        for (int index = 0; index < faces.Count; index++)
            if (faces[index].Surface is { } surface && rings[index] is { } loops)
                foreach (int corner in loops.SelectMany(loop => loop))
                    if (!On(surface, points[corner]))
                    {
                        if (!off.TryGetValue(faces[index].GeometryNode, out var set)) off[faces[index].GeometryNode] = set = [];
                        set.Add(corner);
                    }
        if (off.Count == 0) return faces;

        var changed = new bool[faces.Count];
        var sorted = off.ToDictionary(node => node.Key, node =>
        {
            var numbers = node.Value.OrderBy(c => points[c][0]).ToArray();
            return (Numbers: numbers, X: numbers.Select(c => points[c][0]).ToArray());
        });
        for (int index = 0; index < faces.Count; index++)
        {
            if (rings[index] is not { } loops || !sorted.TryGetValue(faces[index].GeometryNode, out var near)) continue;
            foreach (var loop in loops)
            {
                var named = loop.ToHashSet();
                // From the last edge to the first, so that what is put into one edge does not move those still to be seen.
                for (int i = loop.Count - 1; i >= 0; i--)
                {
                    double[] a = points[loop[i]], b = points[loop[(i + 1) % loop.Count]], chord = Subtract(b, a);
                    double length = Math.Sqrt(Dot(chord, chord));
                    if (!(length > 2 * Tolerance)) continue;
                    int first = Array.BinarySearch(near.X, Math.Min(a[0], b[0]) - Tolerance);
                    var on = new List<(double At, int Corner)>();
                    for (int k = first < 0 ? ~first : first; k < near.X.Length && near.X[k] <= Math.Max(a[0], b[0]) + Tolerance; k++)
                    {
                        int c = near.Numbers[k];
                        var from = Subtract(points[c], a);
                        double at = Dot(from, chord) / (length * length);
                        if (at * length <= Tolerance || (1 - at) * length <= Tolerance || named.Contains(c)) continue;
                        if (Distance(from, [at * chord[0], at * chord[1], at * chord[2]]) <= Tolerance) on.Add((at, c));
                    }
                    if (on.Count == 0) continue;
                    loop.InsertRange(i + 1, on.OrderBy(item => item.At).Select(item => item.Corner));
                    changed[index] = true;
                }
            }
        }

        var corners = off.Values.SelectMany(set => set).Distinct().ToDictionary(c => c, _ => new Corner());
        for (int index = 0; index < faces.Count; index++)
        {
            if (rings[index] is not { } loops) continue;
            var plane = faces[index].Surface == null ? Plane(faces[index], loops, points) : null;
            foreach (var loop in loops)
                for (int i = 0; i < loop.Count; i++)
                {
                    if (!corners.TryGetValue(loop[i], out var corner)) continue;
                    corner.Add(faces[index], plane);
                    corner.Reach = Math.Max(corner.Reach, Math.Max(Distance(points[loop[i]], points[loop[(i + 1) % loop.Count]]),
                        Distance(points[loop[i]], points[loop[(i + loop.Count - 1) % loop.Count]])));
                }
        }
        var moved = new List<(int Number, double[] There)>();
        foreach (var (number, corner) in corners)
            // The corner cuts its chord in two, and the longer part is at least half of it; a chord of at most a quarter turn is no
            // farther from its arc than a quarter of the chord: so no farther than half the longest edge at the corner.
            if (!corner.Fixed && Meet(points[number], null, corner) is { } there && Distance(there, points[number]) <= corner.Reach / 2)
                moved.Add((number, there));
        foreach (var (number, there) in moved) points[number] = there;
        var movedNumbers = moved.Select(item => item.Number).ToHashSet();

        return faces.Select((face, index) => rings[index] is { } loops && (changed[index] || loops.Any(loop => loop.Any(movedNumbers.Contains)))
            ? WithRings(face, loops, points) : face).ToList();
    }

    private static List<GeoFace> Cut(IReadOnlyList<GeoFace> faces, IReadOnlyList<GeoFace> source, double maxAngle, out bool hasTakenNode,
        List<int>? sourceIndices)
    {
        var weld = new Weld();
        var corners = weld.Points;
        var edges = new Dictionary<(int Node, int Low, int High), Edge>();

        Edge Between(int node, int a, int b)
        {
            var key = (node, Math.Min(a, b), Math.Max(a, b));
            if (!edges.TryGetValue(key, out var edge)) edges[key] = edge = new Edge();
            return edge;
        }

        // A face whose corners came to fewer than three has no area left, and is dropped: cut along its edges it would fold
        // onto itself, and its triangles would span a chord that its neighbours have left for the arc.
        static bool Gone(List<int>[] loops) => loops[0].Distinct().Count() < 3;

        // Whether a corner of the face is off its surface: one that could not be put on it.
        bool Off(ExactSurface surface, List<int>[] loops) => loops.Any(loop => loop.Any(corner => !On(surface, corners[corner])));

        // What each edge of the polygons lies between.
        var rings = faces.Select(weld.Rings).ToArray();
        for (int index = 0; index < faces.Count; index++)
        {
            if (rings[index] is not { } loops || Gone(loops)) continue;
            var face = faces[index];
            var plane = face.Surface == null ? Plane(face, loops, corners) : null;
            bool rough = face.Surface is { } own && Off(own, loops);
            foreach (var ring in loops)
                for (int i = 0; i < ring.Count; i++)
                {
                    var edge = Between(face.GeometryNode, ring[i], ring[(i + 1) % ring.Count]);
                    edge.Add(face, plane);
                    edge.Rough |= rough;
                }
        }

        // The corner that cuts the edge from a to b, or -1.
        int Middle(Edge edge, int node, int a, int b)
        {
            if (edge.Middle != 0) return edge.Middle < 0 ? -1 : edge.Middle - 1;
            edge.Middle = -1;
            if (edge.Fixed || edge.Curved.Count == 0) return -1;
            // The two faces of an edge give its ends in either order: the middle is made from them in one order.
            var (low, high) = (corners[Math.Min(a, b)], corners[Math.Max(a, b)]);
            if (!edge.Curved.Any(surface => Wide(surface, low, high, maxAngle))) return -1;
            // An end off a surface of the edge could not be put on it: a point between would fold the faces over one another.
            if (edge.Curved.Any(surface => !On(surface, low) || !On(surface, high))) return -1;
            double[] chord = Subtract(high, low), halfway = [(low[0] + high[0]) / 2, (low[1] + high[1]) / 2, (low[2] + high[2]) / 2];
            double length = Math.Sqrt(Dot(chord, chord));
            if (!(length > 0)) return -1;
            // Midway on a surface of the edge when that is on all it lies between: such a point is between the ends. Else, as where
            // two surfaces cross, the point of all of them beside the middle of the chord: of one surface alone that would be the
            // nearest point, which on a nearly flat one lies past the edge of the patch. Beside a face with a corner off its
            // surface the point midway would stand out past the chords of that face, and the one beside the chord is taken.
            var point = !edge.Rough && edge.Curved[0].Between(low, high) is { } between && Holds(edge, between) ? between
                : Meet(halfway, [chord[0] / length, chord[1] / length, chord[2] / length], edge);
            // The middle of an arc of at most half a turn is no farther from the middle of its chord than half the chord.
            if (point == null || Distance(point, halfway) > length / 2 + Tolerance) return -1;
            int middle = weld.Number(point);
            if (middle == a || middle == b) return -1;
            edge.Middle = middle + 1;
            foreach (int end in (ReadOnlySpan<int>)[a, b])
            {
                var half = Between(node, end, middle);
                foreach (var surface in edge.Curved)
                    if (!half.Curved.Contains(surface)) half.Curved.Add(surface);
                half.Flat.AddRange(edge.Flat);
                half.Rough |= edge.Rough;
            }
            return middle;
        }

        void Along(List<int> ring, int node, int a, int b, int depth)
        {
            int middle = depth < MaxDepth ? Middle(Between(node, a, b), node, a, b) : -1;
            if (middle < 0) { ring.Add(a); return; }
            Along(ring, node, a, middle, depth + 1);
            Along(ring, node, middle, b, depth + 1);
        }

        var result = new List<GeoFace>(faces.Count);
        hasTakenNode = false;
        for (int index = 0; index < faces.Count; index++)
        {
            var face = faces[index];
            int before = result.Count;
            if (rings[index] is not { } loops) result.Add(face);
            else if (!Gone(loops) && (face.Surface is not { } surface || !Patch(face, surface, loops))) Outline(face, loops);
            if (sourceIndices != null)
                for (int i = before; i < result.Count; i++) sourceIndices.Add(index);
            // Use both copies for node selection, but only if refinement kept the face.
            if (!hasTakenNode && result.Count > before) hasTakenNode = source[index].HasTakenNode;
        }
        return result;

        // A face that keeps its loops: a flat one, or a patch that is not cut inside; its edges take the new corners.
        void Outline(GeoFace face, List<int>[] loops)
        {
            var cut = loops.Select(loop =>
            {
                var ring = new List<int>(loop.Count);
                for (int i = 0; i < loop.Count; i++) Along(ring, face.GeometryNode, loop[i], loop[(i + 1) % loop.Count], 0);
                return ring;
            }).ToList();
            result.Add(cut.Sum(ring => ring.Count) == loops.Sum(loop => loop.Count) ? face : WithRings(face, cut, corners));
        }

        // A patch of a curved surface: its triangles are cut until no edge of them is wide. False when none of it is cut.
        bool Patch(GeoFace face, ExactSurface surface, List<int>[] loops)
        {
            var builder = new ElementMeshes.MeshBuilder(0);
            if (!ElementMeshes.AppendFace(face, builder) || builder.Indices.Count == 0) return false;
            var numbers = loops.SelectMany(loop => loop).ToArray();
            int node = face.GeometryNode;
            bool rough = Off(surface, loops);
            var cut = new List<(int, int, int)>();
            for (int t = 0; t < builder.Indices.Count; t += 3)
                Triangle(numbers[builder.Indices[t]], numbers[builder.Indices[t + 1]], numbers[builder.Indices[t + 2]], 0);
            if (cut.Count == builder.Indices.Count / 3) return false; // nothing of it is wide: it stays one polygon
            foreach (var (a, b, c) in cut)
            {
                if (a == b || b == c || c == a) continue;
                var triangle = WithRings(face, [[a, b, c]], corners);
                triangle.Origin = corners[a];
                var normal = CrossProduct(Subtract(corners[b], corners[a]), Subtract(corners[c], corners[a]));
                double length = Math.Sqrt(Dot(normal, normal));
                if (length > 0) triangle.Normal = [normal[0] / length, normal[1] / length, normal[2] / length];
                result.Add(triangle);
            }
            return true;

            int Split(int a, int b, int depth)
            {
                if (depth >= MaxDepth) return -1;
                var edge = Between(node, a, b);
                // An edge made inside the patch lies on its surface alone.
                if (edge.Curved.Count == 0 && edge.Flat.Count == 0 && !edge.Fixed)
                {
                    edge.Curved.Add(surface);
                    edge.Rough = rough;
                }
                return Middle(edge, node, a, b);
            }

            void Triangle(int a, int b, int c, int depth)
            {
                int ab = Split(a, b, depth), bc = Split(b, c, depth), ca = Split(c, a, depth);
                int next = depth + 1;
                switch ((ab >= 0, bc >= 0, ca >= 0))
                {
                    case (true, true, true):
                        Triangle(a, ab, ca, next); Triangle(ab, b, bc, next); Triangle(ca, bc, c, next); Triangle(ab, bc, ca, next);
                        break;
                    case (true, true, false): Triangle(ab, b, bc, next); Triangle(a, ab, bc, next); Triangle(a, bc, c, next); break;
                    case (false, true, true): Triangle(bc, c, ca, next); Triangle(b, bc, ca, next); Triangle(b, ca, a, next); break;
                    case (true, false, true): Triangle(ca, a, ab, next); Triangle(c, ca, ab, next); Triangle(c, ab, b, next); break;
                    case (true, false, false): Triangle(a, ab, c, next); Triangle(ab, b, c, next); break;
                    case (false, true, false): Triangle(b, bc, a, next); Triangle(bc, c, a, next); break;
                    case (false, false, true): Triangle(c, ca, b, next); Triangle(ca, a, b, next); break;
                    default: cut.Add((a, b, c)); break;
                }
            }
        }
    }

    // Whether the edge from a to b turns about the axis of the surface, or along its profile arc, by more than the angle.
    // shortcut: beside a pole the angle about the axis cuts finer than the surface needs (some thousands of triangles); a
    // measure by the surface itself has to keep the circles of a torus round and stay bounded where surfaces touch.
    private static bool Wide(ExactSurface surface, double[] a, double[] b, double maxAngle)
    {
        if (!surface.TryLocate(a, out _, out _, out double turnA, out double alongA)) { turnA = double.NaN; alongA = double.NaN; }
        if (!surface.TryLocate(b, out _, out _, out double turnB, out double alongB)) { turnB = double.NaN; alongB = double.NaN; }
        static double Apart(double one, double other) =>
            double.IsNaN(one) || double.IsNaN(other) ? 0 : Math.Abs(Math.IEEERemainder(one - other, 2 * Math.PI));
        return Apart(turnA, turnB) > maxAngle || Apart(alongA, alongB) > maxAngle;
    }

    private static bool On(ExactSurface surface, double[] point) =>
        surface.TryLocate(point, out var nearest, out _, out _, out _) && Distance(nearest, point) <= Tolerance;

    // The point beside the start that lies on every surface and plane of the bounds and, with a direction, on the plane square
    // to it through the start; null when Newton's steps find none.
    private static double[]? Meet(double[] start, double[]? across, Bounds bounds)
    {
        var x = start;
        var normals = new List<double[]>(3);
        var offsets = new List<double>(3);
        var square = new List<double[]>(3); // the normals taken, made square to one another

        // Takes one condition of the step, unless it says what those taken already say (surfaces that touch).
        void Take(double[] normal, double offset)
        {
            if (square.Count == 3) return;
            double[] rest = normal;
            foreach (var axis in square)
            {
                double part = Dot(rest, axis);
                rest = [rest[0] - part * axis[0], rest[1] - part * axis[1], rest[2] - part * axis[2]];
            }
            double length = Math.Sqrt(Dot(rest, rest));
            if (length < 1e-3) return;
            square.Add([rest[0] / length, rest[1] / length, rest[2] / length]);
            normals.Add(normal);
            offsets.Add(offset);
        }

        for (int step = 0; step < 50; step++)
        {
            normals.Clear(); offsets.Clear(); square.Clear();
            if (across != null) Take(across, Dot(Subtract(x, start), across));
            foreach (var surface in bounds.Curved)
            {
                if (!surface.TryLocate(x, out var nearest, out var normal, out _, out _)) return null;
                Take(normal, Dot(Subtract(x, nearest), normal));
            }
            foreach (var (origin, normal) in bounds.Flat) Take(normal, Dot(Subtract(x, origin), normal));
            if (offsets.All(offset => Math.Abs(offset) < 1e-11)) break;
            // The shortest step that takes the offsets away is along the normals: the sum of (n_i . n_j) k_j is -offset_i.
            int count = normals.Count;
            var system = new double[count, count + 1];
            for (int i = 0; i < count; i++)
            {
                for (int j = 0; j < count; j++) system[i, j] = Dot(normals[i], normals[j]);
                system[i, count] = -offsets[i];
            }
            // The matrix is positive definite, as the normals are independent: no row has to be exchanged.
            for (int i = 0; i < count; i++)
                for (int row = 0; row < count; row++)
                {
                    if (row == i) continue;
                    double factor = system[row, i] / system[i, i];
                    for (int j = i; j <= count; j++) system[row, j] -= factor * system[i, j];
                }
            double[] next = [x[0], x[1], x[2]];
            for (int i = 0; i < count; i++)
                for (int axis = 0; axis < 3; axis++) next[axis] += system[i, count] / system[i, i] * normals[i][axis];
            x = next;
        }

        if (across != null && Math.Abs(Dot(Subtract(x, start), across)) > Tolerance) return null;
        return Holds(bounds, x) ? x : null;
    }

    private static bool Holds(Bounds bounds, double[] x) => bounds.Curved.All(surface => On(surface, x))
        && bounds.Flat.All(plane => Math.Abs(Dot(Subtract(x, plane.Origin), plane.Normal)) <= Tolerance);

    // The plane of a face the file puts on a plane: a corner and the unit Newell normal of its outer ring; null for another
    // face and when a corner of the face is off the plane. Corners in one plane do not make a face flat: those of a patch of a
    // surface of revolution are in one, and such a patch can come without its surface and its mark (placed or cut).
    private static (double[] Origin, double[] Normal)? Plane(GeoFace face, List<int>[] loops, List<double[]> points)
    {
        if (!face.PlaneSurface) return null;
        var ring = loops[0];
        var origin = points[ring[0]];
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            double[] a = Subtract(points[ring[i]], origin), b = Subtract(points[ring[(i + 1) % ring.Count]], origin);
            x += (a[1] - b[1]) * (a[2] + b[2]);
            y += (a[2] - b[2]) * (a[0] + b[0]);
            z += (a[0] - b[0]) * (a[1] + b[1]);
        }
        double length = Math.Sqrt(x * x + y * y + z * z);
        if (!(length > 0)) return null;
        double[] normal = [x / length, y / length, z / length];
        return loops.All(loop => loop.All(corner => Math.Abs(Dot(Subtract(points[corner], origin), normal)) <= Tolerance))
            ? (origin, normal) : null;
    }

    private static double[] Subtract(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    private static double[] CrossProduct(double[] a, double[] b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    private static double Distance(double[] a, double[] b) { var d = Subtract(a, b); return Math.Sqrt(Dot(d, d)); }
}
