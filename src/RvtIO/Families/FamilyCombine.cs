using RvtIO.Internal;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>
/// The shape of solid forms joined, less the voids cut out of them. A form is a closed set of flat faces that look out of it.
/// Each face is cut along the lines where the faces of the other forms cross it or lie in it. A piece is part of the shape when
/// the shape is on one side of it and not on the other, and then looks to the side without it; pieces of one face that are kept
/// are one face again. So one rule serves the union and the cut, and faces that lie in one another. Its twin in a page is in
/// <c>family_types.js</c>: a change here is made there too.
/// </summary>
internal static class FamilyCombine
{
    private const double Same = 1e-7;   // feet: points and planes nearer than this are one
    private const double Aside = 1e-6;  // feet: how far off a face its two sides are asked about
    // Feet: no wall of a form is this thin. The facets of one round cut from another start are nearer, up to a radius of ten feet.
    private const double Skin = 1e-4;
    // Feet: corners of the sides a join leaves open are one when nearer than this, a tenth of the thinnest wall of a form.
    private const double Weld = Skin / 10;
    private const double OnSide = 1e-9; // of a triangle: a ray this near a side of one does not count its crossings

    // Directions no face of a form runs along or looks across, tried in turn.
    private static readonly double[][] Rays =
    [
        [0.3141592653, 0.5772156649, 0.7539822368], [-0.6180339887, 0.2718281828, 0.7373], [0.4142135623, -0.7320508075, 0.2360679775],
        [-0.1428571428, -0.4829, -0.8660254037],
    ];

    private sealed class Polygon
    {
        public required GeoFace Source;
        public required double[] Origin, Normal, U, V, Low, High;
        public required List<double[]>[] Loops;           // the outline counter-clockwise about the normal, then the holes
        public List<(double X, double Y)>[] Flat = [];    // the same loops in the plane of the face
    }

    private sealed class Body
    {
        public bool Void;
        public HashSet<int>? SparedBy; // the numbers of the voids that do not cut this solid; null where all do
        public GeoFace? Style; // a face of the material all faces of the form have; null where they differ
        public readonly List<Polygon> Faces = [];
        public readonly List<(double[] A, double[] B, double[] C)> Triangles = []; // of the faces
        // The boxes of the faces in space, and those of the triangles seen along the first ray.
        public Boxes FaceBoxes = null!, TriangleBoxes = null!;
        public readonly double[] Low = [double.MaxValue, double.MaxValue, double.MaxValue];
        public readonly double[] High = [double.MinValue, double.MinValue, double.MinValue];
    }

    /// <summary>Boxes kept in a tree, so that those a test holds for are found without trying each: a form can have tens of
    /// thousands of faces. The test must hold for a box around one it holds for.</summary>
    internal sealed class Boxes
    {
        private readonly double[][] _low, _high;
        private readonly int[] _order;
        // A branch is around the boxes _order[From..To]. Its first half is the branch after it, its second the branch at
        // Second; Second is 0 where it is not halved.
        private readonly List<(double[] Low, double[] High, int From, int To, int Second)> _branches = [];

        public Boxes(double[][] low, double[][] high)
        {
            (_low, _high) = (low, high);
            _order = [.. Enumerable.Range(0, low.Length)];
            if (low.Length > 0) Grow(0, low.Length);
        }

        private void Grow(int from, int to)
        {
            var (low, high) = ((double[])_low[_order[from]].Clone(), (double[])_high[_order[from]].Clone());
            foreach (int box in _order.AsSpan(from, to - from))
                for (int axis = 0; axis < low.Length; axis++)
                    (low[axis], high[axis]) = (Math.Min(low[axis], _low[box][axis]), Math.Max(high[axis], _high[box][axis]));
            int branch = _branches.Count;
            _branches.Add((low, high, from, to, 0));
            if (to - from <= 8) return;
            // Halved across the longest side.
            int longest = 0;
            for (int axis = 1; axis < low.Length; axis++)
                if (high[axis] - low[axis] > high[longest] - low[longest]) longest = axis;
            _order.AsSpan(from, to - from).Sort((a, b) => (_low[a][longest] + _high[a][longest]).CompareTo(_low[b][longest] + _high[b][longest]));
            int half = (from + to) / 2;
            Grow(from, half);
            _branches[branch] = (low, high, from, to, _branches.Count);
            Grow(half, to);
        }

        /// <summary>The numbers of the boxes the test holds for, rising.</summary>
        public List<int> Find(Func<double[], double[], bool> holds)
        {
            var found = new List<int>();
            if (_branches.Count > 0) Visit(0);
            IntegerSort.Sort(found);
            return found;

            void Visit(int branch)
            {
                var (low, high, from, to, second) = _branches[branch];
                if (!holds(low, high)) return;
                if (second > 0)
                {
                    Visit(branch + 1);
                    Visit(second);
                    return;
                }
                foreach (int box in _order.AsSpan(from, to - from))
                    if (holds(_low[box], _high[box])) found.Add(box);
            }
        }
    }

    private readonly record struct Point((double X, double Y) Flat, double[] Space);

    /// <summary>The faces of one form of a model, looking out of it, without styles.</summary>
    internal static List<GeoFace> Shape(FamilyModel model, int form, IReadOnlyList<double> positions, int facetsPerTurn) =>
        [.. KeyedShape(model, form, positions, facetsPerTurn).Select(item => item.Face)];

    /// <summary>The faces of <see cref="Shape"/> each with the key of the side it is a facet of: the facets of a curved side, and for
    /// a sweep the faces that come from one place, share one.</summary>
    internal static List<(FamilyFaceKey Key, GeoFace Face)> KeyedShape(FamilyModel model, int form, IReadOnlyList<double> positions, int facetsPerTurn)
    {
        // A member the file stores whole has its stored faces; each is a face of its own.
        if (model.Frozen.TryGetValue(form, out var frozen))
            return [.. frozen.Select((face, number) => (new FamilyFaceKey(FamilyFaceKind.Side, number), face))];
        var keys = new List<FamilyFaceKey>();
        int Ask(FamilyFaceKey key)
        {
            keys.Add(key);
            return 0;
        }
        if (model.Extrusions.FirstOrDefault(extrusion => extrusion.ElementId == form) is { } extruded)
            return [.. keys.Zip(FamilyExtrusionBuilder.Faces(extruded, positions, Ask, facetsPerTurn, allOut: true)).ToList()];
        if (model.Revolutions.FirstOrDefault(revolution => revolution.ElementId == form) is { } turned)
            return [.. keys.Zip(FamilyRevolutionBuilder.Faces(turned, positions, Ask, facetsPerTurn)).ToList()];
        var (made, identities) = FamilySweepBuilder.KeyedFaces(model.Sweeps.Single(sweep => sweep.ElementId == form) with { CapsTurned = FamilyEnds.None },
            positions, facetsPerTurn);
        return [.. identities.Zip(made)];
    }

    /// <summary>The faces of the union of <paramref name="solids"/> less the union of <paramref name="voids"/>. A piece of a face of
    /// a solid that bounds that solid has the styles of the face; a wall of a cut that is a face of another form has those of the
    /// solid it bounds, as the file stores it. Faces are alike when <paramref name="materialOf"/> gives them one material: that is all
    /// a mesh keeps of a style, and all the twin in a page knows of one. Null where a side of a piece cannot be told, where the solids
    /// a wall bounds are not of one material, or where what is kept is not closed. A void is not taken off the solids
    /// <paramref name="spared"/> pairs with it, by their numbers in the two lists.</summary>
    internal static List<GeoFace>? Join(IReadOnlyList<IReadOnlyList<GeoFace>> solids, IReadOnlyList<IReadOnlyList<GeoFace>> voids,
        Func<GeoFace, int> materialOf, IReadOnlyCollection<(int Solid, int Void)>? spared = null)
    {
        var bodies = solids.Select(faces => Read(Flat(faces), false, materialOf)).Concat(voids.Select(faces => Read(Flat(faces), true, materialOf)))
            .ToList();
        foreach (var (solid, hole) in spared ?? []) (bodies[solid].SparedBy ??= []).Add(solids.Count + hole);
        // Faces meant to be one lie up to the distance the sides are asked at apart, and the fine facets of rounds of one radius do
        // so where these meet. So nearer sides are told apart only where the shape is not closed otherwise, and a shape in which two
        // faces meant to be one were told apart is not taken.
        var plain = Pieces(false);
        if (plain != null && Closed(plain)) return plain;
        var finer = Pieces(true);
        if (finer != null && Closed(finer) && !HasSkin(finer)) return finer;
        // Where a piece thinner than the distance the sides are asked at is lost along a facet of a round, the pieces next to it
        // run to corners that differ by less than a wall can be thick: those corners are one.
        foreach (var open in new[] { plain, finer })
            if (open != null && Welded(open) is { } sealedShape && !HasSkin(sealedShape)) return sealedShape;
        return null;

        List<GeoFace>? Pieces(bool finely)
        {
            var result = new List<GeoFace>();
            for (int own = 0; own < bodies.Count; own++)
                foreach (var face in bodies[own].Faces)
                    if (!AddPieces(bodies, own, face, finely, materialOf, result)) return null;
            return result;
        }
    }

    /// <summary>The faces a file stores for a member, each looking out of the shape (a void is stored inside out), and the corners
    /// of faces that meet taken as one; null where the faces do not close or the shell has no finite nonzero signed volume.</summary>
    internal static List<GeoFace>? Outward(IReadOnlyList<GeoFace> stored)
    {
        var faces = new List<GeoFace>();
        double[]? origin = null;
        double volume = 0, spread = 0;
        double ringTerms = 0;
        foreach (var held in stored)
        {
            if (held.OuterVertices is not { Count: >= 3 } outer || held.InnerVertices?.Any(ring => ring.Count < 3) == true) return null;
            var across = Newell(outer, out double acrossScale, boundRounding: true);
            double length = Math.Sqrt(Dot(across, across));
            // A sliver has no area and is no part of the shape, as Read leaves it.
            if (!(length > 0) || !held.Normal.All(double.IsFinite)) continue;
            // The face looks the way its normal says, and its holes run against its outline.
            bool turned = Dot(across, held.Normal) < 0;
            var face = held.Copy();
            face.OuterVertices = turned ? [.. outer.AsEnumerable().Reverse()] : [.. outer];
            var normal = turned ? [-across[0] / length, -across[1] / length, -across[2] / length] : new[] { across[0] / length, across[1] / length, across[2] / length };
            double area = length / 2;
            face.InnerVertices = null;
            double faceTerms = outer.Count;
            foreach (var hole in held.InnerVertices ?? [])
            {
                var around = Newell(hole, out double aroundScale, boundRounding: true);
                area -= Math.Sqrt(Dot(around, around)) / 2;
                acrossScale += aroundScale;
                faceTerms += hole.Count;
                (face.InnerVertices ??= []).Add(Dot(around, normal) > 0 ? [.. hole.AsEnumerable().Reverse()] : [.. hole]);
            }
            face.Normal = normal;
            // Measure from the shell so a large placement does not dominate the signed sum.
            origin ??= outer[0];
            var offset = Minus(outer[0], origin);
            volume += area * Dot(normal, offset) / 3;
            // The pyramids of a flat shell cancel to zero; bound their rounding by machine epsilon times their sizes.
            spread += acrossScale * (Math.Abs(offset[0]) + Math.Abs(offset[1]) + Math.Abs(offset[2])) / 6;
            ringTerms = Math.Max(ringTerms, faceTerms);
            faces.Add(face);
        }
        // Include accumulation within a face and across the shell, in addition to the per-face arithmetic.
        double roundoff = (faces.Count + ringTerms + 16) * (Math.BitIncrement(1.0) - 1.0) * spread;
        if (!double.IsFinite(volume) || !(Math.Abs(volume) > roundoff) || !Closed(faces)) return null;
        // A shape that the faces look into is turned over.
        if (volume < 0)
            foreach (var face in faces)
            {
                face.Normal = [-face.Normal[0], -face.Normal[1], -face.Normal[2]];
                face.OuterVertices!.Reverse();
                foreach (var hole in face.InnerVertices ?? []) hole.Reverse();
            }
        return faces;
    }

    // The side of a blend between outlines that are not alike is a quad whose four corners lie in no plane: Read would lay it in
    // one, off the corners the faces next to it share. It is two triangles along its shorter diagonal, each in a plane.
    internal static IReadOnlyList<GeoFace> Flat(IReadOnlyList<GeoFace> faces)
    {
        if (!faces.Any(Warped)) return faces;
        var flat = new List<GeoFace>();
        foreach (var face in faces)
        {
            if (!Warped(face))
            {
                flat.Add(face);
                continue;
            }
            var c = face.OuterVertices!;
            // The diagonal that is shorter, from the corner it starts at; where that one lies outside a quad that is concave in
            // projection (a triangle of it then runs the wrong way) or leaves a triangle without area, the other one is taken.
            int shorter = Dot(Minus(c[2], c[0]), Minus(c[2], c[0])) <= Dot(Minus(c[3], c[1]), Minus(c[3], c[1])) ? 0 : 1;
            if ((Halves(c, shorter) ?? Halves(c, 1 - shorter)) is not { } halves)
            {
                flat.Add(face);
                continue;
            }
            foreach (var corners in halves)
            {
                var normal = Unit(Newell(corners));
                if (Dot(normal, face.Normal) < 0) normal = [-normal[0], -normal[1], -normal[2]];
                flat.Add(new GeoFace(corners[0], normal)
                {
                    OuterVertices = [.. corners], RenderStyleId = face.RenderStyleId, GeometryStyle = face.GeometryStyle,
                    NestedRenderStyleId = face.NestedRenderStyleId,
                });
            }
        }
        return flat;
    }

    // The two triangles of a quad along the diagonal that starts at corner <paramref name="at"/>, or null when either has no area or
    // looks away from the quad.
    private static double[][][]? Halves(List<double[]> c, int at)
    {
        double[][][] halves = [[c[at], c[at + 1], c[at + 2]], [c[at], c[at + 2], c[(at + 3) % 4]]];
        var whole = Newell(c);
        return halves.All(corners => Newell(corners) is var n && Dot(n, n) > 0 && Dot(n, whole) > 0) ? halves : null;
    }

    // A quad with no holes whose fourth corner is off the plane of the other three by more than a wall can be thin.
    private static bool Warped(GeoFace face)
    {
        if (face.OuterVertices is not { Count: 4 } c || face.InnerVertices is { Count: > 0 }) return false;
        var normal = Cross(Minus(c[1], c[0]), Minus(c[2], c[0]));
        double length = Math.Sqrt(Dot(normal, normal));
        return length > 0 && Math.Abs(Dot(Minus(c[3], c[0]), normal)) / length > Skin;
    }

    // Whether two faces of a shape look away from one another with next to nothing between them, or at one another with next to
    // nothing open.
    private static bool HasSkin(List<GeoFace> faces)
    {
        var shape = Read(faces, false, _ => 0);
        return shape.Faces.Exists(face =>
        {
            var corners = face.Flat.SelectMany(ring => ring).ToList();
            return Triangles(face.Flat).Exists(triangle =>
            {
                var (a, b, c) = (corners[triangle.A], corners[triangle.B], corners[triangle.C]);
                var at = Space(face, ((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3));
                return shape.FaceBoxes.Find((low, high) => Enumerable.Range(0, 3).All(axis => low[axis] <= at[axis] + Skin && high[axis] >= at[axis] - Skin))
                    .Exists(number => shape.Faces[number] is var other && Dot(face.Normal, other.Normal) < -0.999
                        && Math.Abs(Dot(Minus(at, other.Origin), other.Normal)) <= Skin && GeTess.InsideEvenOdd(Project(other, at), other.Flat));
            });
        });
    }

    // Whether every side of a face is run back by another: a shape that is not closed has lost a piece. Facets so near another form
    // that the two count as one are lost so, and not drawn.
    private static bool Closed(List<GeoFace> faces) => Sides(faces).Open.Count == 0;

    // The corners of the faces and, of the sides that none run back (cut at the corners that lie along them), how many times each
    // is run from its first corner, less the times it is run back.
    private static (List<double[]> Corners, Func<double[], int> CornerOf, Dictionary<(int, int), int> Open) Sides(List<GeoFace> faces)
    {
        var corners = new List<double[]>();
        var cells = new Dictionary<(long, long, long), List<int>>();
        int Corner(double[] point)
        {
            const double Cell = 4 * Aside;
            long x = (long)Math.Floor(point[0] / Cell), y = (long)Math.Floor(point[1] / Cell), z = (long)Math.Floor(point[2] / Cell);
            for (long i = x - 1; i <= x + 1; i++)
                for (long j = y - 1; j <= y + 1; j++)
                    for (long k = z - 1; k <= z + 1; k++)
                        if (cells.TryGetValue((i, j, k), out var held))
                            foreach (int corner in held)
                            {
                                var apart = Minus(corners[corner], point);
                                if (Dot(apart, apart) <= Aside * Aside) return corner;
                            }
            if (!cells.TryGetValue((x, y, z), out var cell)) cells[(x, y, z)] = cell = [];
            cell.Add(corners.Count);
            corners.Add(point);
            return corners.Count - 1;
        }
        // How many times a side is run from its first corner, less the times it is run back.
        static void Run(Dictionary<(int, int), int> sides, int a, int b, int times)
        {
            if (a == b) return;
            var side = a < b ? (a, b) : (b, a);
            sides[side] = sides.GetValueOrDefault(side) + (a < b ? times : -times);
        }

        var sides = new Dictionary<(int, int), int>();
        foreach (var face in faces)
            foreach (var ring in new[] { face.OuterVertices! }.Concat(face.InnerVertices ?? []))
            {
                var numbers = ring.ConvertAll(Corner);
                for (int i = 0; i < numbers.Count; i++) Run(sides, numbers[i], numbers[(i + 1) % numbers.Count], 1);
            }
        var left = sides.Where(side => side.Value != 0).ToList();
        if (left.Count == 0) return (corners, Corner, []);
        // A side may be run back by shorter ones: cut those left at the corners that lie along them.
        var ends = left.SelectMany(side => new[] { side.Key.Item1, side.Key.Item2 }).Distinct().ToList();
        var parts = new Dictionary<(int, int), int>();
        foreach (var ((a, b), times) in left)
        {
            var along = Minus(corners[b], corners[a]);
            double length = Dot(along, along);
            int previous = a;
            foreach (var (between, _) in ends.Select(end => (end, T: Dot(Minus(corners[end], corners[a]), along) / length))
                         .Where(at =>
                         {
                             if (at.end == a || at.end == b || !(at.T > 0 && at.T < 1)) return false;
                             var off = Minus(corners[at.end], corners[a]);
                             off = [off[0] - at.T * along[0], off[1] - at.T * along[1], off[2] - at.T * along[2]];
                             return Dot(off, off) <= Aside * Aside;
                         }).OrderBy(at => at.T))
            {
                Run(parts, previous, between, times);
                previous = between;
            }
            Run(parts, previous, b, times);
        }
        return (corners, Corner, parts.Where(side => side.Value != 0).ToDictionary(side => side.Key, side => side.Value));
    }

    // The faces with the corners of the sides left open that lie within Weld of one another made one, when that closes the shape;
    // null when it does not. A face left with fewer than three corners is gone.
    private static List<GeoFace>? Welded(List<GeoFace> faces)
    {
        var (corners, cornerOf, open) = Sides(faces);
        if (open.Count == 0) return null;
        var ends = open.Keys.SelectMany(side => new[] { side.Item1, side.Item2 }).Distinct().Order().ToList();
        var root = ends.ToDictionary(end => end, end => end);
        int Find(int end)
        {
            while (root[end] != end) end = root[end] = root[root[end]];
            return end;
        }
        for (int i = 0; i < ends.Count; i++)
            for (int j = i + 1; j < ends.Count; j++)
            {
                var apart = Minus(corners[ends[i]], corners[ends[j]]);
                if (Dot(apart, apart) <= Weld * Weld) root[Find(ends[j])] = Find(ends[i]);
            }
        if (ends.All(end => Find(end) == end)) return null;
        // The corner each corner is welded to: the first of those in reach of one another.
        int Welding(double[] point) => cornerOf(point) is var corner && root.ContainsKey(corner) ? Find(corner) : corner;
        List<double[]>? Ring(List<double[]> ring)
        {
            var kept = new List<(int Corner, double[] Point)>();
            foreach (var point in ring)
            {
                int corner = Welding(point);
                if (kept.Count == 0 || kept[^1].Corner != corner) kept.Add((corner, root.ContainsKey(corner) ? corners[corner] : point));
            }
            if (kept.Count > 1 && kept[0].Corner == kept[^1].Corner) kept.RemoveAt(kept.Count - 1);
            return kept.Count < 3 ? null : [.. kept.Select(item => (double[])item.Point.Clone())];
        }
        var welded = new List<GeoFace>();
        foreach (var face in faces)
        {
            if (Ring(face.OuterVertices!) is not { } outer) continue;
            var holes = (face.InnerVertices ?? []).Select(Ring).OfType<List<double[]>>().ToList();
            welded.Add(new GeoFace(outer[0], (double[])face.Normal.Clone())
            {
                OuterVertices = outer, InnerVertices = holes.Count > 0 ? holes : null, RenderStyleId = face.RenderStyleId,
                GeometryStyle = face.GeometryStyle, NestedRenderStyleId = face.NestedRenderStyleId,
            });
        }
        return Closed(welded) ? welded : null;
    }
    private static Body Read(IReadOnlyList<GeoFace> faces, bool isVoid, Func<GeoFace, int> materialOf)
    {
        var body = new Body { Void = isVoid };
        var (seenLow, seenHigh) = (new List<double[]>(), new List<double[]>());
        foreach (var face in faces)
        {
            if (face.OuterVertices is not { Count: >= 3 } outer) continue;
            var loops = new[] { outer }.Concat((face.InnerVertices ?? []).Where(ring => ring.Count >= 3)).Select(ring => ring.ToList()).ToArray();
            var normal = Newell(outer);
            double length = Math.Sqrt(Dot(normal, normal));
            if (!(length > 0)) continue;
            double sign = Dot(normal, face.Normal) < 0 ? -1 : 1;
            normal = [sign * normal[0] / length, sign * normal[1] / length, sign * normal[2] / length];
            // In-plane axes u, v with u x v = n.
            double[] helper = Math.Abs(normal[0]) <= Math.Abs(normal[1]) && Math.Abs(normal[0]) <= Math.Abs(normal[2]) ? [1, 0, 0]
                : Math.Abs(normal[1]) <= Math.Abs(normal[2]) ? [0, 1, 0] : [0, 0, 1];
            var u = Cross(helper, normal);
            double size = Math.Sqrt(Dot(u, u));
            u = [u[0] / size, u[1] / size, u[2] / size];
            var polygon = new Polygon
            {
                Source = face, Origin = outer[0], Normal = normal, U = u, V = Cross(normal, u), Loops = loops,
                Low = [double.MaxValue, double.MaxValue, double.MaxValue], High = [double.MinValue, double.MinValue, double.MinValue],
            };
            polygon.Flat = new List<(double X, double Y)>[loops.Length];
            for (int ring = 0; ring < loops.Length; ring++)
            {
                var flat = loops[ring].ConvertAll(point => Project(polygon, point));
                if (GeTess.SignedArea(flat) < 0 == (ring == 0))
                {
                    flat.Reverse();
                    loops[ring].Reverse();
                }
                polygon.Flat[ring] = flat;
            }
            foreach (var point in outer)
                for (int axis = 0; axis < 3; axis++)
                {
                    polygon.Low[axis] = Math.Min(polygon.Low[axis], point[axis]);
                    polygon.High[axis] = Math.Max(polygon.High[axis], point[axis]);
                    body.Low[axis] = Math.Min(body.Low[axis], point[axis]);
                    body.High[axis] = Math.Max(body.High[axis], point[axis]);
                }
            body.Faces.Add(polygon);
            var corners = loops.SelectMany(ring => ring).ToList();
            foreach (var (a, b, c) in Triangles(polygon.Flat))
            {
                var (p, q, r) = (Seen(corners[a]), Seen(corners[b]), Seen(corners[c]));
                body.Triangles.Add((corners[a], corners[b], corners[c]));
                seenLow.Add([Math.Min(p.X, Math.Min(q.X, r.X)), Math.Min(p.Y, Math.Min(q.Y, r.Y))]);
                seenHigh.Add([Math.Max(p.X, Math.Max(q.X, r.X)), Math.Max(p.Y, Math.Max(q.Y, r.Y))]);
            }
        }
        body.FaceBoxes = new([.. body.Faces.Select(face => face.Low)], [.. body.Faces.Select(face => face.High)]);
        body.TriangleBoxes = new([.. seenLow], [.. seenHigh]);
        if (body.Faces.Count > 0 && body.Faces.TrueForAll(face => materialOf(face.Source) == materialOf(body.Faces[0].Source)))
            body.Style = body.Faces[0].Source;
        return body;
    }

    // Where a point is across the first ray.
    private static readonly double[] Right = Unit(Cross(Rays[0], [1, 0, 0])), Up = Unit(Cross(Rays[0], Right));

    private static (double X, double Y) Seen(double[] point) => (Dot(point, Right), Dot(point, Up));

    private static double[] Unit(double[] a)
    {
        double length = Math.Sqrt(Dot(a, a));
        return [a[0] / length, a[1] / length, a[2] / length];
    }

    // The style the solids that hold the point are of; null where they are of more than one material, or a side cannot be told.
    private static GeoFace? StyleAt(List<Body> bodies, double[] point, Func<GeoFace, int> materialOf)
    {
        GeoFace? style = null;
        bool partly = bodies.Exists(body => body.SparedBy != null);
        foreach (var body in bodies)
        {
            if (body.Void) continue;
            if (Inside(body, point) is not bool inside) return null;
            if (!inside) continue;
            // Where some void cuts not every solid, one that holds the point may be cut away there while another is not.
            if (partly)
            {
                if (CutAway(bodies, body, hole => Inside(bodies[hole], point)) is not bool gone) return null;
                if (gone) continue;
            }
            if (body.Style == null || style != null && materialOf(style) != materialOf(body.Style)) return null;
            style = body.Style;
        }
        return style;
    }

    // Whether a void that cuts the solid is there; null where that cannot be told.
    private static bool? CutAway(List<Body> bodies, Body solid, Func<int, bool?> there)
    {
        for (int hole = 0; hole < bodies.Count; hole++)
            if (bodies[hole].Void && solid.SparedBy?.Contains(hole) != true && there(hole) is var cut && cut != false) return cut;
        return false;
    }

    private static List<(int A, int B, int C)> Triangles(IReadOnlyList<(double X, double Y)>[] loops)
    {
        var points = new List<(double X, double Y)>();
        var numbers = new List<int[]>(loops.Length);
        foreach (var ring in loops)
        {
            numbers.Add([.. Enumerable.Range(points.Count, ring.Count)]);
            points.AddRange(ring);
        }
        return GeTess.TriangulateFace([.. points], numbers);
    }

    // How the corners of a triangle are weighed for a point inside it: its middle, then points off the lines through the middle.
    private static readonly (int A, int B, int C)[] Weights = [(1, 1, 1), (6, 3, 1), (1, 6, 3), (3, 1, 6)];

    /// <summary>A point well inside a piece, in the largest triangle that has one with all the <paramref name="room"/> asked for
    /// (1); where none in the sixteen largest has, the one with the most, the middle of the largest triangle where none has any (0).
    /// Null for a piece without area.</summary>
    internal static (double X, double Y)? Inner(IReadOnlyList<(double X, double Y)>[] loops,
        Func<(double X, double Y), double>? room = null)
    {
        var points = loops.SelectMany(ring => ring).ToList();
        (double X, double Y)? best = null;
        double most = 0;
        foreach (var (p, q, r, _) in Triangles(loops)
                     .Select(triangle => (P: points[triangle.A], Q: points[triangle.B], R: points[triangle.C]))
                     .Select(t => (t.P, t.Q, t.R, Area: Math.Abs((t.Q.X - t.P.X) * (t.R.Y - t.P.Y) - (t.Q.Y - t.P.Y) * (t.R.X - t.P.X))))
                     .Where(t => t.Area > 0).OrderByDescending(t => t.Area).Take(16))
            foreach (var (a, b, c) in Weights)
            {
                var at = ((a * p.X + b * q.X + c * r.X) / (a + b + c), (a * p.Y + b * q.Y + c * r.Y) / (a + b + c));
                double has = room?.Invoke(at) ?? 1;
                if (has >= 1) return at;
                if (best != null && !(has > most)) continue;
                (best, most) = (at, has);
            }
        return best;
    }

    // How far the face is from the point, at least; no more than twice as far as the sides of a piece are asked about.
    private static double Gap(Polygon face, double[] point)
    {
        double gap = Math.Abs(Dot(Minus(point, face.Origin), face.Normal));
        if (gap >= 2 * Aside) return 2 * Aside;
        var at = Project(face, point);
        if (GeTess.InsideEvenOdd(at, face.Flat)) return gap;
        double beside = face.Flat.Min(ring => Enumerable.Range(0, ring.Count).Min(k => Distance(at, ring[k], ring[(k + 1) % ring.Count])));
        return Math.Min(Math.Max(gap, beside), 2 * Aside);
    }

    private static bool AddPieces(List<Body> bodies, int own, Polygon face, bool finely, Func<GeoFace, int> materialOf,
        List<GeoFace> result)
    {
        var near = new List<(int Body, Polygon Face)>();
        for (int other = 0; other < bodies.Count; other++)
        {
            if (other == own || !Overlap(face.Low, face.High, bodies[other].Low, bodies[other].High)) continue;
            foreach (int candidate in bodies[other].FaceBoxes.Find((low, high) => Overlap(face.Low, face.High, low, high)))
                near.Add((other, bodies[other].Faces[candidate]));
        }
        // The face whose styles a piece takes that looks to a side from a point of the face.
        // One that a void cuts away there gives none: a solid the void spares bounds the shape in the same plane.
        bool partly = bodies.Exists(body => body.SparedBy != null);
        GeoFace? Style(double[] point, int side, double aside)
        {
            double[] within = [point[0] - side * aside * face.Normal[0], point[1] - side * aside * face.Normal[1], point[2] - side * aside * face.Normal[2]];
            return !bodies[own].Void && side > 0 && (!partly || CutAway(bodies, bodies[own], hole => Inside(bodies[hole], within)) == false)
                ? face.Source : StyleAt(bodies, within, materialOf);
        }
        if (near.Count == 0)
        {
            if (Inner(face.Flat) is not { } middle) return true;
            var at = Space(face, middle);
            if (Facing(bodies, own, face, at, Aside) is not int whole) return false;
            if (whole == 0) return true;
            if (Style(at, whole, Aside) is not { } of) return false;
            result.Add(Piece(face, face.Loops[0], face.Loops.Skip(1), whole, of));
            return true;
        }

        var segments = new List<(Point A, Point B)>();
        for (int ring = 0; ring < face.Loops.Length; ring++)
            for (int i = 0; i < face.Loops[ring].Count; i++)
            {
                int next = (i + 1) % face.Loops[ring].Count;
                segments.Add((new(face.Flat[ring][i], face.Loops[ring][i]), new(face.Flat[ring][next], face.Loops[ring][next])));
            }
        var coplanar = new List<(int Body, Polygon Face)>();
        var offPlane = new List<Polygon>();
        foreach (var (other, candidate) in near)
            if (Cut(face, candidate, segments)) coplanar.Add((other, candidate));
            else offPlane.Add(candidate);
        // A form may touch a face in a point, or along a line that parts no piece off it: asked there, the answer would be
        // that of the touch and not of the piece. So a piece is asked about at a point that no face off its plane comes to,
        // where one of the points tried is such; finely, else at the one farthest from them.
        double Free((double X, double Y) at)
        {
            var point = Space(face, at);
            double free = 2 * Aside;
            foreach (var other in offPlane)
                if (!((free = Math.Min(free, Gap(other, point))) > 0)) break;
            return finely || free >= 2 * Aside ? free : 0;
        }

        var graph = new Arrangement(segments);
        // Kept pieces of one kind, the way they look and their material, are one face again; a piece of no kind (0) is not kept.
        var kinds = new List<(int Side, GeoFace Style)>();
        var kind = new int[graph.Cycles.Count];
        for (int cycle = 0; cycle < graph.Cycles.Count; cycle++)
        {
            if (graph.Region[cycle] != cycle) continue;
            var loops = graph.Loops(cycle);
            // The triangles of a sliver may reach out of it, so a point is also looked up in the loops of the piece.
            if (Inner(loops, at => GeTess.InsideEvenOdd(at, loops) ? Free(at) / (2 * Aside) : 0) is not { } middle) continue;
            if (!GeTess.InsideEvenOdd(middle, face.Flat)) continue;
            var point = Space(face, middle);
            // Faces that lie in one another give a piece once: the form listed first does.
            if (coplanar.Any(held => held.Body < own && GeTess.InsideEvenOdd(Project(held.Face, point), held.Face.Flat))) continue;
            // The sides are asked about before the next face, unless that is so near that the two count as one.
            double free = Free(middle), aside = free > 2 * Same ? free / 2 : Aside;
            if (Facing(bodies, own, face, point, aside) is not int side) return false;
            if (side == 0) continue;
            if (Style(point, side, aside) is not { } style) return false;
            int known = kinds.FindIndex(held => held.Side == side && materialOf(held.Style) == materialOf(style));
            if (known < 0)
            {
                known = kinds.Count;
                kinds.Add((side, style));
            }
            kind[cycle] = known + 1;
        }
        for (int number = 1; number <= kinds.Count; number++)
            if (!AddKind(graph, kind, number, face, kinds[number - 1].Side, kinds[number - 1].Style, result)) return false;
        return true;
    }

    // Adds the pieces of a kind as faces, those that share a side as one.
    private static bool AddKind(Arrangement graph, int[] kind, int number, Polygon face, int side, GeoFace style, List<GeoFace> result)
    {
        var outlines = new List<(List<int> Corners, double Area)>();
        var holes = new List<List<int>>();
        foreach (var loop in graph.Boundaries(kind, number))
        {
            double area = graph.Area(loop);
            if (area > 0) outlines.Add((loop, area));
            else if (area < 0) holes.Add(loop);
        }
        var inside = outlines.Select(_ => new List<List<double[]>>()).ToList();
        foreach (var hole in holes)
        {
            var (a, b) = (graph.Points[hole[0]].Flat, graph.Points[hole[1]].Flat);
            var middle = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            int held = -1;
            for (int i = 0; i < outlines.Count; i++)
                if ((held < 0 || outlines[i].Area < outlines[held].Area) && GeTess.InsideEvenOdd(middle, [graph.Flat(outlines[i].Corners)]))
                    held = i;
            if (held < 0) return false;
            inside[held].Add([.. hole.Select(corner => graph.Points[corner].Space)]);
        }
        for (int i = 0; i < outlines.Count; i++)
            result.Add(Piece(face, [.. outlines[i].Corners.Select(corner => graph.Points[corner].Space)], inside[i], side, style));
        return true;
    }

    /// <summary>The faces that lie in the plane of a paint and look the way it does, parted by its lines.</summary>
    private sealed class SplitPlane
    {
        public required List<Polygon> Faces;
        public required Arrangement Graph;
        public readonly Dictionary<int, List<int>> Pieces = []; // by its outline, the face a piece is of, the sides of lines it lies along and the solid that bounds it
        public readonly List<int> Runs = [];
    }

    // Null where a line is not in the plane of the others or runs another way than in the saved state.
    private static SplitPlane? Split(IReadOnlyList<GeoFace> faces, IReadOnlyList<IReadOnlyList<GeoFace>> solids, FamilySplitPaint paint,
        IReadOnlyList<double> positions)
    {
        double[] At(FamilyVertex end) => [positions[end.X], positions[end.Y], positions[end.Z]];
        var lines = paint.Lines.Select(line => (A: At(line.Start), B: At(line.End))).ToList();
        double level = lines[0].A[paint.Axis];
        if (paint.Lines.Zip(lines).Any(line => !(Math.Abs(line.Second.A[paint.Axis] - level) <= Same) || !(Math.Abs(line.Second.B[paint.Axis] - level) <= Same)
                || !(line.First.Way * (line.Second.B[line.First.Along] - line.Second.A[line.First.Along]) > Same))) return null;
        List<Polygon> InPlane(IReadOnlyList<GeoFace> of) => Read([.. of.Where(face => face.Normal[paint.Axis] * paint.Looks > 0
            && face.OuterVertices!.TrueForAll(point => Math.Abs(point[paint.Axis] - level) <= Same))], false, _ => 0).Faces;
        var there = InPlane(faces);
        if (there.Count == 0) return null;
        Point On(double[] point) => new(Project(there[0], point), point);
        var segments = there.SelectMany(face => face.Loops).SelectMany(ring => ring.Select((point, i) => (On(point), On(ring[(i + 1) % ring.Count])))).ToList();
        segments.AddRange(lines.Select(line => (On(line.A), On(line.B))));
        var split = new SplitPlane { Faces = there, Graph = new Arrangement(segments) };
        List<List<(double X, double Y)>[]> Flat(List<Polygon> of) => of.ConvertAll(face => Array.ConvertAll(face.Loops, ring => ring.ConvertAll(point => On(point).Flat)));
        var flat = Flat(there);
        var middles = new Dictionary<int, (double X, double Y)>();
        for (int cycle = 0; cycle < split.Graph.Cycles.Count; cycle++)
        {
            if (split.Graph.Region[cycle] != cycle) continue;
            var loops = split.Graph.Loops(cycle);
            if (Inner(loops, at => GeTess.InsideEvenOdd(at, loops) ? 1 : 0) is not { } middle) continue;
            int held = flat.FindIndex(face => GeTess.InsideEvenOdd(middle, face));
            if (held < 0) continue;
            split.Pieces.Add(cycle, [held]);
            middles.Add(cycle, middle);
        }
        // A side of a line parts two pieces of one face; along the edge of a face it parts none. Two pieces that meet along a line on
        // both sides of a hole meet once.
        for (int line = 0; line < lines.Count; line++)
        {
            var met = new List<(int Left, int Right)>();
            foreach (var sides in split.Graph.Along(On(lines[line].A).Flat, On(lines[line].B).Flat))
            {
                if (sides.Left == sides.Right || met.Contains(sides) || !split.Pieces.TryGetValue(sides.Left, out var left)
                    || !split.Pieces.TryGetValue(sides.Right, out var right) || left[0] != right[0]) continue;
                left.AddRange([line, met.Count, 0]);
                right.AddRange([line, met.Count, 1]);
                met.Add(sides);
            }
            split.Runs.Add(met.Count);
        }
        // Which face of the plane a piece is of does not tell the solid: one may be covered where another comes to light.
        var bounds = solids.Select(solid => Flat(InPlane(solid))).ToList();
        foreach (var (piece, along) in split.Pieces)
            along.Add(bounds.FindIndex(solid => solid.Exists(face => GeTess.InsideEvenOdd(middles[piece], face))));
        return split;
    }

    /// <summary>The faces with the painted pieces of a plane as faces of their own, with the material of the paint; the rest of a face
    /// keeps its style. Null where the lines do not part the faces as they do in the saved state: which piece is painted is then not known.</summary>
    internal static List<GeoFace>? Paint(IReadOnlyList<GeoFace> faces, IReadOnlyList<IReadOnlyList<GeoFace>> solids, FamilySplitPaint paint,
        IReadOnlyList<double> positions)
    {
        if (Split(faces, solids, paint, positions) is not { } split || split.Pieces.Count != paint.Pieces || !split.Runs.SequenceEqual(paint.Runs)
            || !Order(paint, positions).SequenceEqual(paint.Order)) return null;
        static IEnumerable<string> Kinds(IEnumerable<IReadOnlyList<int>> pieces) =>
            pieces.Select(along => string.Join(' ', along)).Order(StringComparer.Ordinal);
        if (paint.Whole.Count > 0 && !Kinds(split.Pieces.Values).SequenceEqual(Kinds(paint.Whole))) return null;
        // The kind of a piece: the number of its paint, or that of the faces when it has none.
        var kind = new int[split.Graph.Cycles.Count];
        foreach (int piece in split.Pieces.Keys) kind[piece] = paint.Regions.Count + 1 + split.Pieces[piece][0];
        var painted = new List<int>();
        for (int region = 0; region < paint.Regions.Count; region++)
        {
            if (split.Pieces.Where(piece => piece.Value.SequenceEqual(paint.Regions[region].Along)).ToList() is not [var only]) return null;
            kind[only.Key] = region + 1;
            painted.Add(only.Value[0]);
        }
        var result = new List<GeoFace>();
        foreach (var face in faces)
        {
            int number = split.Faces.FindIndex(held => held.Source == face);
            if (!painted.Contains(number))
            {
                result.Add(face);
                continue;
            }
            if (!AddKind(split.Graph, kind, paint.Regions.Count + 1 + number, split.Faces[number], 1, face, result)) return null;
            for (int region = 0; region < painted.Count; region++)
                if (painted[region] == number && !AddKind(split.Graph, kind, region + 1, split.Faces[number], 1,
                        Meshes.ElementMeshes.Finished(face, paint.Regions[region].Material), result)) return null;
        }
        return result;
    }

    /// <summary>The paint with what tells its pieces in the saved state, whose faces are <paramref name="faces"/>: the regions the file
    /// stores for its faces (<paramref name="stored"/>). Each mark has to name a piece between its lines that is such a region with its
    /// material, and each region that looks unlike its face has to be named; null otherwise.</summary>
    internal static FamilySplitPaint? Told(FamilySplitPaint paint, IReadOnlyList<GeoFace> faces, IReadOnlyList<IReadOnlyList<GeoFace>> solids,
        IReadOnlyList<GeoFace> stored, IReadOnlyList<double> positions, Func<GeoFace, int> materialOf)
    {
        var here = stored.Where(face => face.SurfaceRegions is { Count: > 0 } && InPlane(face, paint, positions)).ToList();
        if (here.Select(face => Math.Sign(face.Normal[paint.Axis])).Distinct().ToList() is not [var looks]) return null;
        paint = paint with { Looks = looks };
        if (Split(faces, solids, paint, positions) is not { } split) return null;
        var frame = split.Faces[0];
        int u = (paint.Axis + 1) % 3, v = (paint.Axis + 2) % 3;
        // Drop the paint axis to keep shared outline coordinates exact.
        UvPoint[][] Flat(IEnumerable<List<double[]>> loops) => [.. loops.Select(ring =>
            ring.Select(point => new UvPoint(point[u], point[v])).ToArray())];
        var regions = new Dictionary<int, int>(); // the material of the stored region each piece is
        foreach (var face in here)
        {
            UvPoint[][]? outline = null;
            foreach (var region in face.SurfaceRegions!)
            {
                List<(double X, double Y)>[] rings = [.. region.Holes.Prepend(region.Outer).Select(ring => ring.ConvertAll(point => Project(frame, point)))];
                int piece = split.Pieces.Keys.Append(-1).First(piece => piece < 0 || Alike(rings, split.Graph.Loops(piece)));
                if (piece >= 0)
                {
                    // Two stored outlines may repeat evidence, but cannot assign different materials to one piece.
                    if (!regions.TryAdd(piece, region.MaterialId) && regions[piece] != region.MaterialId) return null;
                }
                // The base material needs no mark. Different paint can belong to another outline only if it covers none of this face.
                else if (materialOf(Meshes.ElementMeshes.Finished(face, region.MaterialId)) != materialOf(face)
                    && !PlanarPartition.Disjoint(outline ??= Flat((face.InnerVertices ?? []).Prepend(face.OuterVertices!)),
                        Flat(region.Holes.Prepend(region.Outer)))) return null;
            }
        }
        var named = new HashSet<int>();
        // A mark paints the face of its number. The history also numbers pieces that a face would have where the splitter met other
        // edges: where every face and region of the stored shape is numbered and none has the number of a mark, it paints nothing
        // here, nor in a type whose every piece is of the same face and lies along the same sides of the lines (Whole).
        var there = stored.Select(face => face.GInfoFlags == null ? (int?)null : face.GInfoTag)
            .Concat(stored.SelectMany(face => face.SurfaceRegions ?? []).Select(region => region.Tag)).ToHashSet();
        var drawn = paint.Marks.Where((_, i) => there.Contains(null) || paint.Tags.Count == 0 || there.Contains(paint.Tags[i]) || paint.Tags[i] == null)
            .ToList();
        foreach (var marks in drawn.GroupBy(mark => mark.Material))
        {
            bool Between(int piece, IReadOnlyList<int> lines) => split.Pieces[piece] is { Count: > 2 } along
                && Enumerable.Range(0, along.Count / 3).All(i => lines.Contains(along[3 * i + 1]));
            var can = marks.Select(mark => regions.Where(region => region.Value == marks.Key && Between(region.Key, mark.Lines)).Select(region => region.Key).ToList()).ToList();
            var pieces = can.SelectMany(own => own).Distinct().ToList();
            if (pieces.Count != can.Count || can.Exists(own => own.Count == 0)) return null;
            named.UnionWith(pieces);
        }
        foreach (var (piece, material) in regions)
            if (materialOf(Meshes.ElementMeshes.Finished(split.Faces[split.Pieces[piece][0]].Source, material)) is var own
                && (named.Contains(piece) ? own != material : own != materialOf(split.Faces[split.Pieces[piece][0]].Source))) return null;
        return paint with
        {
            Pieces = split.Pieces.Count, Runs = split.Runs, Order = Order(paint, positions),
            Whole = drawn.Count < paint.Marks.Count ? [.. split.Pieces.Values] : [],
            Regions = [.. named.Order().Select(piece => (regions[piece], (IReadOnlyList<int>)split.Pieces[piece]))],
        };
    }

    // On which side of each line every other one starts and ends: across a ring, two that change places keep every count, and what was
    // between them is then the rest. Two on one line, each placed by relations of its own, differ by a rounding.
    private static List<int> Order(FamilySplitPaint paint, IReadOnlyList<double> positions) =>
        [.. from a in paint.Lines from b in paint.Lines where !ReferenceEquals(a, b)
            from end in new[] { b.Start, b.End }
            let across = 3 - paint.Axis - a.Along
            let further = positions[Component(end, across)] - positions[Component(a.Start, across)]
            select further > Same ? 1 : further < -Same ? -1 : 0];

    /// <summary>Whether a flat face lies in the plane of the lines of a paint.</summary>
    internal static bool InPlane(GeoFace face, FamilySplitPaint paint, IReadOnlyList<double> positions) =>
        Math.Abs(Math.Abs(face.Normal[paint.Axis]) - 1) <= Same
            && Math.Abs(face.OuterVertices![0][paint.Axis] - positions[Component(paint.Lines[0].Start, paint.Axis)]) <= Aside;

    /// <summary>The faces a file stores with the regions face splitters part them into as faces of their own, where paint makes one look
    /// unlike its face. Null where the regions of such a face do not make up the face.</summary>
    internal static IReadOnlyList<GeoFace>? InRegions(IReadOnlyList<GeoFace> faces, Func<GeoFace, int> materialOf)
    {
        bool Painted(GeoFace face) => face.SurfaceRegions?.Any(region =>
            materialOf(Meshes.ElementMeshes.Finished(face, region.MaterialId)) != materialOf(face)) == true;
        var result = new List<GeoFace>();
        foreach (var face in faces)
        {
            if (!Painted(face))
            {
                result.Add(face);
                continue;
            }
            var regions = face.SurfaceRegions!;
            static long Edges(List<double[]>? outer, IEnumerable<List<double[]>> holes) =>
                (outer?.Count ?? 0) + holes.Sum(hole => (long)hole.Count);
            if (Edges(face.OuterVertices, face.InnerVertices ?? []) + regions.Sum(region => Edges(region.Outer, region.Holes))
                    > PlanarPartition.MaxEdges || Read([face], false, _ => 0).Faces is not [var whole]) return null;

            // Dropping one axis preserves shared points and avoids rounding edges through a rotation into the face plane.
            int drop = Enumerable.Range(0, 3).MaxBy(axis => Math.Abs(whole.Normal[axis]));
            UvPoint[][] Flat(Polygon polygon) => [.. polygon.Loops.Select(ring =>
                ring.ConvertAll(point => new UvPoint(point[(drop + 1) % 3], point[(drop + 2) % 3])).ToArray())];
            var coverage = new List<(UvPoint[][] Rings, bool Owned)>();
            var pieces = new List<GeoFace>();
            foreach (var region in regions)
            {
                var own = face.Copy();
                (own.OuterVertices, own.InnerVertices) = (region.Outer, region.Holes.Count > 0 ? region.Holes : null);
                if (Read([own], false, _ => 0).Faces is not [var part] || part.Loops.Length != region.Holes.Count + 1
                    || part.Loops.Any(ring => ring.Any(point => !(Math.Abs(Dot(Minus(point, whole.Origin), whole.Normal)) <= Same))))
                    return null;
                List<(double X, double Y)>[] rings = [.. part.Loops.Select(ring => ring.ConvertAll(point => Project(whole, point)))];
                // A face of two outlines has the regions of both on each.
                if (Inner(rings) is not { } middle) return null;
                bool owned = GeTess.InsideEvenOdd(middle, whole.Flat);
                coverage.Add((Flat(part), owned));
                if (!owned) continue;
                // Read turned the rings the way the face looks.
                (own.OuterVertices, own.InnerVertices) = (part.Loops[0], part.Loops.Length > 1 ? [.. part.Loops.Skip(1)] : null);
                (own.RenderStyleId, own.SurfaceRegions, own.StoredPoints, own.Area) = (region.MaterialId, null, null, null);
                pieces.Add(own);
            }
            if (pieces.Count == 0 || !PlanarPartition.Covers(Flat(whole), coverage)) return null;
            result.AddRange(pieces);
        }
        return result;
    }

    private static double Area(IReadOnlyList<(double X, double Y)>[] rings) =>
        Math.Abs(GeTess.SignedArea(rings[0])) - rings.Skip(1).Sum(ring => Math.Abs(GeTess.SignedArea(ring)));

    private static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;

    // Whether two pieces have one area and every corner of each lies on the outline of the other.
    private static bool Alike(IReadOnlyList<(double X, double Y)>[] first, IReadOnlyList<(double X, double Y)>[] second)
    {
        static bool Holds(IReadOnlyList<(double X, double Y)>[] rings, IReadOnlyList<(double X, double Y)>[] others) =>
            rings.SelectMany(ring => ring).All(point => others.Any(ring => Enumerable.Range(0, ring.Count).Any(i => Distance(point, ring[i], ring[(i + 1) % ring.Count]) <= Aside)));
        return Math.Abs(Area(first) - Area(second)) <= Aside && Holds(first, second) && Holds(second, first);
    }

    private static GeoFace Piece(Polygon face, IEnumerable<double[]> outline, IEnumerable<IReadOnlyList<double[]>> holes, int side,
        GeoFace style)
    {
        List<double[]> Ring(IEnumerable<double[]> corners)
        {
            var ring = corners.Select(point => (double[])point.Clone()).ToList();
            if (side < 0) ring.Reverse();
            return ring;
        }
        var outer = Ring(outline);
        var inner = holes.Select(Ring).ToList();
        return new((double[])outer[0].Clone(), [side * face.Normal[0], side * face.Normal[1], side * face.Normal[2]])
        {
            OuterVertices = outer, InnerVertices = inner.Count > 0 ? inner : null, RenderStyleId = style.RenderStyleId,
            GeometryStyle = style.GeometryStyle, NestedRenderStyleId = style.NestedRenderStyleId,
        };
    }

    /// <summary>1 where the shape is behind the point of the face and not before it, so the piece looks as the face does; -1 the
    /// other way round; 0 where the shape is on both sides or on neither; null where a side cannot be told.</summary>
    private static int? Facing(List<Body> bodies, int own, Polygon face, double[] point, double aside)
    {
        var n = face.Normal;
        double[] behind = [point[0] - aside * n[0], point[1] - aside * n[1], point[2] - aside * n[2]];
        double[] before = [point[0] + aside * n[0], point[1] + aside * n[1], point[2] + aside * n[2]];
        var (inBehind, inBefore) = (new bool[bodies.Count], new bool[bodies.Count]);
        for (int other = 0; other < bodies.Count; other++)
        {
            // The form of the face is behind it and not before it.
            bool? first = other == own ? true : Inside(bodies[other], behind), second = other == own ? false : Inside(bodies[other], before);
            if (first == null || second == null) return null;
            (inBehind[other], inBefore[other]) = (first.Value, second.Value);
        }
        bool Holds(bool[] inside) => Enumerable.Range(0, bodies.Count).Any(solid => inside[solid] && !bodies[solid].Void
            && CutAway(bodies, bodies[solid], hole => inside[hole]) == false);
        bool back = Holds(inBehind), front = Holds(inBefore);
        return back == front ? 0 : back ? 1 : -1;
    }

    /// <summary>Whether the point is in the form: a ray from it crosses the faces an odd number of times.</summary>
    private static bool? Inside(Body body, double[] point)
    {
        for (int axis = 0; axis < 3; axis++)
            if (point[axis] < body.Low[axis] || point[axis] > body.High[axis]) return false;
        var (x, y) = Seen(point);
        foreach (var ray in Rays)
        {
            bool odd = false, told = true;
            // Most triangles are nowhere near the first ray.
            foreach (int number in ray == Rays[0]
                         ? body.TriangleBoxes.Find((low, high) => !(x < low[0] - Aside || x > high[0] + Aside || y < low[1] - Aside
                             || y > high[1] + Aside))
                         : Enumerable.Range(0, body.Triangles.Count))
            {
                var triangle = body.Triangles[number];
                var (a, e1, e2) = (triangle.A, Minus(triangle.B, triangle.A), Minus(triangle.C, triangle.A));
                var p = Cross(ray, e2);
                double det = Dot(e1, p);
                var from = Minus(point, a);
                double scale = Math.Sqrt(Dot(e1, e1) * Dot(e2, e2));
                if (!(Math.Abs(det) > 1e-12 * scale))
                {
                    var n = Cross(e1, e2);
                    // A ray in the plane of a triangle crosses it nowhere or all along.
                    if (Math.Abs(Dot(from, n)) <= Same * Math.Sqrt(Dot(n, n))) { told = false; break; }
                    continue;
                }
                double u = Dot(from, p) / det;
                var q = Cross(from, e1);
                double v = Dot(ray, q) / det, t = Dot(e2, q) / det;
                if (!(t > 0) || u < -OnSide || v < -OnSide || u + v > 1 + OnSide) continue;
                if (u <= OnSide || v <= OnSide || u + v >= 1 - OnSide) { told = false; break; }
                odd = !odd;
            }
            if (told) return odd;
        }
        return null;
    }

    /// <summary>Adds to <paramref name="segments"/> where the other face crosses the plane of the face, or its sides where it lies
    /// in that plane; true for a face that lies in it.</summary>
    private static bool Cut(Polygon face, Polygon other, List<(Point A, Point B)> segments)
    {
        var heights = other.Loops.Select(ring => ring.ConvertAll(point => Dot(Minus(point, face.Origin), face.Normal))).ToArray();
        Point On(double[] point) => new(Project(face, point), point);
        if (heights.All(ring => ring.TrueForAll(height => Math.Abs(height) <= Same)))
        {
            foreach (var ring in other.Loops)
                for (int i = 0; i < ring.Count; i++)
                    segments.Add((On(ring[i]), On(ring[(i + 1) % ring.Count])));
            return true;
        }
        var crossings = new List<double[]>();
        for (int ring = 0; ring < other.Loops.Length; ring++)
            for (int i = 0; i < other.Loops[ring].Count; i++)
            {
                int next = (i + 1) % other.Loops[ring].Count;
                double[] a = other.Loops[ring][i], b = other.Loops[ring][next];
                double from = heights[ring][i], to = heights[ring][next];
                if (Math.Abs(from) <= Same) crossings.Add(a);
                else if (from > Same && to < -Same || from < -Same && to > Same)
                {
                    double t = from / (from - to);
                    crossings.Add([a[0] + t * (b[0] - a[0]), a[1] + t * (b[1] - a[1]), a[2] + t * (b[2] - a[2])]);
                }
            }
        if (crossings.Count < 2) return false;
        var line = Cross(face.Normal, other.Normal);
        var ordered = crossings.OrderBy(point => Dot(point, line)).ToList();
        for (int i = 0; i + 1 < ordered.Count; i++)
        {
            var (a, b) = (ordered[i], ordered[i + 1]);
            if (Apart(Project(face, a), Project(face, b)) <= Same) continue;
            var middle = Project(other, [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2]);
            if (GeTess.InsideEvenOdd(middle, other.Flat) || other.Flat.Any(ring => Enumerable.Range(0, ring.Count)
                    .Any(k => Distance(middle, ring[k], ring[(k + 1) % ring.Count]) <= Same)))
                segments.Add((On(a), On(b)));
        }
        return false;
    }

    /// <summary>The pieces that segments of a plane part it into: their corners, and the loops around them.</summary>
    private sealed class Arrangement
    {
        public readonly List<Point> Points = [];
        private readonly Dictionary<(long, long), List<int>> _cells = [];
        private readonly List<List<int>> _next = []; // the neighbours of each corner, counter-clockwise
        private readonly Dictionary<(int, int), int> _cycleOf = [];
        public readonly List<List<int>> Cycles = [];

        /// <summary>The piece each cycle bounds, by the cycle around it: itself for an outline, the outline that holds it for
        /// a hole, -1 for the plane around everything.</summary>
        public readonly List<int> Region = [];

        public Arrangement(List<(Point A, Point B)> segments)
        {
            var cuts = segments.Select(segment => new List<(double T, Point Point)> { (0, segment.A), (1, segment.B) }).ToList();
            for (int i = 0; i < segments.Count; i++)
                for (int j = i + 1; j < segments.Count; j++)
                    Meet(segments[i], cuts[i], segments[j], cuts[j]);

            var sides = new List<(int A, int B)>();
            var known = new HashSet<(int, int)>();
            foreach (var list in cuts)
            {
                var corners = list.OrderBy(cut => cut.T).Select(cut => Corner(cut.Point)).ToList();
                for (int i = 0; i + 1 < corners.Count; i++)
                {
                    var (a, b) = (corners[i], corners[i + 1]);
                    if (a != b && known.Add(a < b ? (a, b) : (b, a))) sides.Add((a, b));
                }
            }
            foreach (var (a, b) in sides)
            {
                _next[a].Add(b);
                _next[b].Add(a);
            }
            // A side that ends nowhere bounds no piece.
            var loose = new Stack<int>(Enumerable.Range(0, Points.Count).Where(corner => _next[corner].Count == 1));
            while (loose.Count > 0)
            {
                int corner = loose.Pop();
                if (_next[corner].Count != 1) continue;
                int other = _next[corner][0];
                _next[corner].Clear();
                _next[other].Remove(corner);
                if (_next[other].Count == 1) loose.Push(other);
            }
            for (int corner = 0; corner < Points.Count; corner++)
            {
                var at = Points[corner].Flat;
                _next[corner] = [.. _next[corner].OrderBy(other => Math.Atan2(Points[other].Flat.Y - at.Y, Points[other].Flat.X - at.X))];
            }
            Trace();
        }

        private static void Meet((Point A, Point B) first, List<(double T, Point Point)> firstCuts,
            (Point A, Point B) second, List<(double T, Point Point)> secondCuts)
        {
            var (a, b, c, d) = (first.A.Flat, first.B.Flat, second.A.Flat, second.B.Flat);
            if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) - Same || Math.Max(c.X, d.X) < Math.Min(a.X, b.X) - Same
                || Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) - Same || Math.Max(c.Y, d.Y) < Math.Min(a.Y, b.Y) - Same) return;
            // An end of one on the other cuts the other there.
            static void End((Point A, Point B) segment, List<(double T, Point Point)> cuts, Point end)
            {
                var (p, q) = (segment.A.Flat, segment.B.Flat);
                double dx = q.X - p.X, dy = q.Y - p.Y, length = dx * dx + dy * dy;
                if (!(length > 0)) return;
                double t = ((end.Flat.X - p.X) * dx + (end.Flat.Y - p.Y) * dy) / length;
                if (t > 0 && t < 1 && Apart(end.Flat, (p.X + t * dx, p.Y + t * dy)) <= Same) cuts.Add((t, end));
            }
            End(first, firstCuts, second.A);
            End(first, firstCuts, second.B);
            End(second, secondCuts, first.A);
            End(second, secondCuts, first.B);
            // They cross where the ends of each are clear of the line of the other, one on either side. Sides that lie along one
            // another cross nowhere, whatever the last digits of their coordinates say: their ends alone cut them.
            if (Across(c, d, a, b) is not double s || Across(a, b, c, d) is not double r) return;
            var (from, to) = (first.A.Space, first.B.Space);
            var met = new Point((a.X + s * (b.X - a.X), a.Y + s * (b.Y - a.Y)),
                [from[0] + s * (to[0] - from[0]), from[1] + s * (to[1] - from[1]), from[2] + s * (to[2] - from[2])]);
            firstCuts.Add((s, met));
            secondCuts.Add((r, met));
        }

        // How far along from p to q the line through a and b is crossed; null unless p and q are clear of it, one on either side.
        private static double? Across((double X, double Y) a, (double X, double Y) b, (double X, double Y) p, (double X, double Y) q)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0)) return null;
            double from = (dx * (p.Y - a.Y) - dy * (p.X - a.X)) / length, to = (dx * (q.Y - a.Y) - dy * (q.X - a.X)) / length;
            return from > Same && to < -Same || from < -Same && to > Same ? from / (from - to) : null;
        }

        private int Corner(Point point)
        {
            const double Cell = 4 * Same;
            long x = (long)Math.Floor(point.Flat.X / Cell), y = (long)Math.Floor(point.Flat.Y / Cell);
            for (long i = x - 1; i <= x + 1; i++)
                for (long j = y - 1; j <= y + 1; j++)
                    if (_cells.TryGetValue((i, j), out var held))
                        foreach (int corner in held)
                            if (Apart(Points[corner].Flat, point.Flat) <= Same) return corner;
            if (!_cells.TryGetValue((x, y), out var cell)) _cells[(x, y)] = cell = [];
            cell.Add(Points.Count);
            Points.Add(point);
            _next.Add([]);
            return Points.Count - 1;
        }

        private void Trace()
        {
            for (int corner = 0; corner < Points.Count; corner++)
                foreach (int other in _next[corner])
                {
                    if (_cycleOf.ContainsKey((corner, other))) continue;
                    var cycle = new List<int>();
                    var (a, b) = (corner, other);
                    while (!_cycleOf.ContainsKey((a, b)))
                    {
                        _cycleOf[(a, b)] = Cycles.Count;
                        cycle.Add(a);
                        // The next side of the piece on the left: the first clockwise from the way back.
                        (a, b) = (b, _next[b][(_next[b].IndexOf(a) + _next[b].Count - 1) % _next[b].Count]);
                    }
                    Cycles.Add(cycle);
                }
            // The corners that sides join; a hole is held by an outline of other sides than its own.
            var group = Enumerable.Repeat(-1, Points.Count).ToArray();
            for (int corner = 0; corner < Points.Count; corner++)
            {
                if (group[corner] >= 0) continue;
                var open = new Stack<int>([corner]);
                group[corner] = corner;
                while (open.Count > 0)
                    foreach (int other in _next[open.Pop()])
                        if (group[other] < 0)
                        {
                            group[other] = corner;
                            open.Push(other);
                        }
            }
            var areas = Cycles.ConvertAll(Area);
            for (int cycle = 0; cycle < Cycles.Count; cycle++)
            {
                if (areas[cycle] > 0) { Region.Add(cycle); continue; }
                int held = -1;
                var corner = Points[Cycles[cycle][0]].Flat;
                for (int outline = 0; outline < Cycles.Count; outline++)
                    if (areas[outline] > 0 && group[Cycles[outline][0]] != group[Cycles[cycle][0]]
                        && (held < 0 || areas[outline] < areas[held]) && GeTess.InsideEvenOdd(corner, [Flat(Cycles[outline])]))
                        held = outline;
                Region.Add(held);
            }
        }

        public List<(double X, double Y)> Flat(List<int> loop) => loop.ConvertAll(corner => Points[corner].Flat);

        public double Area(List<int> loop) => GeTess.SignedArea(Flat(loop));

        /// <summary>The pieces on the left and on the right of each side that lies along a segment, in its order.</summary>
        public IEnumerable<(int Left, int Right)> Along((double X, double Y) from, (double X, double Y) to)
        {
            double Run(int corner) => (Points[corner].Flat.X - from.X) * (to.X - from.X) + (Points[corner].Flat.Y - from.Y) * (to.Y - from.Y);
            var on = Enumerable.Range(0, Points.Count).Where(corner => Distance(Points[corner].Flat, from, to) <= Same).OrderBy(Run).ToList();
            return on.SelectMany(a => _next[a].Where(b => on.Contains(b) && Run(b) > Run(a)).Select(b => (Region[_cycleOf[(a, b)]], Region[_cycleOf[(b, a)]])));
        }

        /// <summary>The outline of the piece of a cycle and its holes.</summary>
        public IReadOnlyList<(double X, double Y)>[] Loops(int outline) =>
            [.. new[] { outline }.Concat(Enumerable.Range(0, Cycles.Count).Where(cycle => cycle != outline && Region[cycle] == outline))
                .Select(cycle => Flat(Cycles[cycle]))];

        /// <summary>The loops around the pieces of a kind, joined where they share a side.</summary>
        public IEnumerable<List<int>> Boundaries(int[] kind, int number)
        {
            bool Kept(int a, int b) => Region[_cycleOf[(a, b)]] is var region && region >= 0 && kind[region] == number;
            bool Bounds(int a, int b) => Kept(a, b) && !Kept(b, a);
            var used = new HashSet<(int, int)>();
            for (int corner = 0; corner < Points.Count; corner++)
                foreach (int other in _next[corner])
                {
                    if (!Bounds(corner, other) || used.Contains((corner, other))) continue;
                    var loop = new List<int>();
                    var (a, b) = (corner, other);
                    while (used.Add((a, b)))
                    {
                        loop.Add(a);
                        int back = _next[b].IndexOf(a), step = 1;
                        while (step < _next[b].Count && !Bounds(b, _next[b][(back + _next[b].Count - step) % _next[b].Count])) step++;
                        (a, b) = (b, _next[b][(back + _next[b].Count - step) % _next[b].Count]);
                    }
                    yield return loop;
                }
        }
    }

    private static (double X, double Y) Project(Polygon face, double[] point)
    {
        var from = Minus(point, face.Origin);
        return (Dot(from, face.U), Dot(from, face.V));
    }

    private static double[] Space(Polygon face, (double X, double Y) point) =>
    [
        face.Origin[0] + point.X * face.U[0] + point.Y * face.V[0], face.Origin[1] + point.X * face.U[1] + point.Y * face.V[1],
        face.Origin[2] + point.X * face.U[2] + point.Y * face.V[2],
    ];

    private static bool Overlap(double[] low, double[] high, double[] otherLow, double[] otherHigh) =>
        low[0] <= otherHigh[0] + Aside && otherLow[0] <= high[0] + Aside && low[1] <= otherHigh[1] + Aside
        && otherLow[1] <= high[1] + Aside && low[2] <= otherHigh[2] + Aside && otherLow[2] <= high[2] + Aside;

    private static double Apart((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double Distance((double X, double Y) point, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
        double t = length > 0 ? Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / length, 0, 1) : 0;
        return Apart(point, (a.X + t * dx, a.Y + t * dy));
    }

    private static double[] Newell(IReadOnlyList<double[]> ring) => Newell(ring, out _, boundRounding: false);

    // The Newell vector of a ring and the sum of the magnitudes of the products it adds, for bounding rounding.
    private static double[] Newell(IReadOnlyList<double[]> ring, out double scale, bool boundRounding)
    {
        var origin = ring[0];
        double x = 0, y = 0, z = 0;
        scale = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            double[] a = Minus(ring[i], origin), b = Minus(ring[(i + 1) % ring.Count], origin);
            double dx = (a[1] - b[1]) * (a[2] + b[2]);
            double dy = (a[2] - b[2]) * (a[0] + b[0]);
            double dz = (a[0] - b[0]) * (a[1] + b[1]);
            x += dx;
            y += dy;
            z += dz;
            if (boundRounding)
            {
                // Use the magnitudes before cancellation in either factor of each product.
                double sx = Math.Abs(a[0]) + Math.Abs(b[0]);
                double sy = Math.Abs(a[1]) + Math.Abs(b[1]);
                double sz = Math.Abs(a[2]) + Math.Abs(b[2]);
                scale += sy * sz + sz * sx + sx * sy;
            }
        }
        return [x, y, z];
    }

    private static double[] Minus(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}
