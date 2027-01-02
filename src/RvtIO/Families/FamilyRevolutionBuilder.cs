using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>
/// The faces of a revolution for solved variable values, and the checks of its profile. A line of a loop turned a whole
/// turn about the axis is a surface of revolution: a cylinder when it runs along the axis, a plane (a ring or a disc) when
/// it runs across it, a cone otherwise; a line on the axis makes none; an arc of a loop turns into a torus or a sphere. The
/// surfaces are cut into <see cref="Facets"/> equal turns, so that the faces of neighbouring surfaces share their corners;
/// an arc is cut along the profile too. A loop inside an odd number of loops is a hole. A part turn runs between its angles,
/// in as many equal steps as it takes of those of a whole turn, a line across the axis turns into a sector, and the profile
/// closes the solid at each end of the turn.
/// </summary>
internal static class FamilyRevolutionBuilder
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The facets a full turn is cut into: a step of 20 degrees, which is what the file stores for the round
    /// surfaces of the cone sample of the corpus.</summary>
    public const int Facets = 18;

    /// <summary>The facets of a turn an arc of a profile is cut into at most when shown: 6 degrees, the angle a curve of a
    /// surface of the file is left uncut at (<see cref="Meshes.SurfaceRefinement.MaxAngle"/>). Cut as fine as the turn about
    /// the axis, the facets of the two multiply into far more triangles than the shape needs.</summary>
    public const int ProfileFacets = 60;

    private static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;

    /// <summary>A revolution about a leaning axis as one about an axis along <see cref="FamilyRevolution.Axis"/>: every corner and
    /// arc centre is turned about the point of the axis by the lean, into new variables after those of <paramref name="positions"/>,
    /// with the axis at 0. The revolution is returned as it is where its axis is along an axis.</summary>
    private static (FamilyRevolution Flat, IReadOnlyList<double> Positions) Flatten(FamilyRevolution revolution,
        IReadOnlyList<double> positions)
    {
        if (revolution.Lean == 0) return (revolution, positions);
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double cos = Math.Cos(revolution.Lean), sin = Math.Sin(revolution.Lean);
        double u0 = positions[revolution.AxisPosition], v0 = positions[revolution.AxisAlong];
        var turned = positions.ToList();
        int Add(double value)
        {
            turned.Add(value);
            return turned.Count - 1;
        }
        // The distance from the axis and the place along it, as the two corners of the turned frame.
        (int D, int S) Turn(double u, double v) =>
            (Add((u - u0) * cos - (v - v0) * sin), Add((u - u0) * sin + (v - v0) * cos));
        FamilyVertex Corner(FamilyVertex vertex)
        {
            var (d, s) = Turn(positions[Component(vertex, across)], positions[Component(vertex, axis)]);
            int[] nodes = [Component(vertex, 0), Component(vertex, 1), Component(vertex, 2)];
            (nodes[across], nodes[axis]) = (d, s);
            return new(nodes[0], nodes[1], nodes[2]);
        }
        int first = (normal + 1) % 3;
        FamilyArcSegment? Arc(FamilyArcSegment? segment)
        {
            if (segment is not { } arc) return null;
            // The centre is given in the two axes that follow the normal; its place in them is that of the turned frame.
            double cu = positions[arc.CenterU], cv = positions[arc.CenterV];
            var (d, s) = first == across ? Turn(cu, cv) : Turn(cv, cu);
            return arc with { CenterU = first == across ? d : s, CenterV = first == across ? s : d };
        }
        var flat = revolution with
        {
            Loops = [.. revolution.Loops.Select(loop => (IReadOnlyList<FamilyVertex>)[.. loop.Select(Corner)])],
            Arcs = revolution.Arcs == null ? null : [.. revolution.Arcs.Select(loop => (IReadOnlyList<FamilyArcSegment?>)[.. loop.Select(Arc)])],
            AxisPosition = Add(0), Lean = 0, AxisAlong = -1,
        };
        return (flat, turned);
    }

    // A point of the family as a point of the frame of a leaning revolution (see Flatten) or the other way; a direction is turned
    // alone (<paramref name="point"/> is then no place).
    private static double[] Carry(FamilyRevolution revolution, IReadOnlyList<double> positions, double[] point, bool toFlat, bool place = true)
    {
        int axis = revolution.Axis, across = 3 - axis - revolution.Normal;
        double cos = Math.Cos(revolution.Lean), sin = Math.Sin(revolution.Lean);
        double u0 = place ? positions[revolution.AxisPosition] : 0, v0 = place ? positions[revolution.AxisAlong] : 0;
        var result = (double[])point.Clone();
        if (toFlat)
        {
            double du = point[across] - u0, dv = point[axis] - v0;
            (result[across], result[axis]) = (du * cos - dv * sin, du * sin + dv * cos);
        }
        else
            (result[across], result[axis]) = (u0 + point[across] * cos + point[axis] * sin, v0 - point[across] * sin + point[axis] * cos);
        return result;
    }

    // The faces as they are in the frame of a leaning revolution, or turned back out of it.
    private static List<GeoFace> CarryFaces(FamilyRevolution revolution, IReadOnlyList<double> positions, IEnumerable<GeoFace> faces,
        bool toFlat) => [.. faces.Select(face =>
    {
        var carried = face.Copy();
        carried.Origin = Carry(revolution, positions, face.Origin, toFlat);
        carried.Normal = Carry(revolution, positions, face.Normal, toFlat, place: false);
        carried.OuterVertices = face.OuterVertices?.Select(corner => Carry(revolution, positions, corner, toFlat)).ToList();
        carried.InnerVertices = face.InnerVertices?.Select(hole => hole.Select(corner => Carry(revolution, positions, corner, toFlat)).ToList()).ToList();
        return carried;
    })];

    /// <summary>The corners of each loop as (distance from the axis along the in-plane axis across it, signed; position along
    /// the axis).</summary>
    internal static List<(double D, double V)[]> Profiles(FamilyRevolution revolution, IReadOnlyList<double> positions)
    {
        int across = 3 - revolution.Axis - revolution.Normal;
        double axis = positions[revolution.AxisPosition];
        return [.. revolution.Loops.Select(loop => loop
            .Select(corner => (positions[Component(corner, across)] - axis, positions[Component(corner, revolution.Axis)])).ToArray())];
    }

    // The loops as Profiles, with the points between the ends of the arcs; Segments[p] is the curve of the loop whose outline
    // edge starts at point p.
    private static List<((double D, double V)[] Points, int[] Segments)> Outlines(FamilyRevolution revolution,
        IReadOnlyList<double> positions, int facetsPerTurn = 0)
    {
        double axis = positions[revolution.AxisPosition];
        // An arc is in the two axes that follow the normal; one of them is across the axis of the turn, the other along it.
        bool acrossFirst = AcrossFirst(revolution);
        return [.. Profiles(revolution, positions).Select((loop, l) =>
        {
            var points = new List<(double D, double V)>();
            var segments = new List<int>();
            for (int i = 0; i < loop.Length; i++)
            {
                points.Add(loop[i]);
                segments.Add(i);
                if (revolution.Arcs?[l][i] is not { } arc) continue;
                foreach (var (u, v) in FamilyContourChecks.Between(arc, positions, facetsPerTurn, InPlane(revolution, l, i, positions),
                    InPlane(revolution, l, (i + 1) % loop.Length, positions)))
                {
                    points.Add(acrossFirst ? (u - axis, v) : (v - axis, u));
                    segments.Add(i);
                }
            }
            return (points.ToArray(), segments.ToArray());
        })];
    }

    private static bool AcrossFirst(FamilyRevolution revolution) =>
        3 - revolution.Axis - revolution.Normal == (revolution.Normal + 1) % 3;

    // Corner i of loop l in the two axes that follow the normal, which the arcs are in.
    private static (double U, double V) InPlane(FamilyRevolution revolution, int l, int i, IReadOnlyList<double> positions)
    {
        var corner = revolution.Loops[l][i];
        return (positions[Component(corner, (revolution.Normal + 1) % 3)], positions[Component(corner, (revolution.Normal + 2) % 3)]);
    }

    // The sign of the side of the axis the profile stands on (the first corner off the axis); 0 when all lie on it.
    private static int SideOfAxis(List<(double D, double V)[]> loops) =>
        loops.SelectMany(loop => loop).Select(corner => Math.Abs(corner.D) > Tolerance ? Math.Sign(corner.D) : 0)
            .FirstOrDefault(sign => sign != 0);

    /// <summary>The angles the profile turns from and to here, from where it is drawn, positive from the axis across towards
    /// the positive end of the normal: a point at the distance d from the axis is at d times the cosine across and d times the
    /// sine along the normal. A profile on the negative side of the axis turns the other way round for the same angle.</summary>
    private static (double From, double To) Turn(FamilyRevolution revolution, IReadOnlyList<double> positions)
    {
        if (revolution.IsWholeTurn) return (0, 2 * Math.PI);
        int side = SideOfAxis([.. Outlines(revolution, positions).Select(outline => outline.Points)]);
        return (side * revolution.StartAngle, side * revolution.EndAngle);
    }

    /// <summary>The equal steps a part turn is cut into: as many as it takes of at most those of a whole turn cut into
    /// <paramref name="facets"/>.</summary>
    private static int Steps(double turn, int facets) =>
        Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / (2 * Math.PI) * facets - 1e-9));

    // The loops as seen from the side they stand on, to tell what lies inside what.
    private static List<(double U, double V)[]> OneSide(List<(double D, double V)[]> loops, int side) =>
        [.. loops.Select(loop => loop.Select(corner => (U: corner.D * side, corner.V)).ToArray())];

    private static double Area((double D, double V)[] loop) =>
        Enumerable.Range(0, loop.Length).Sum(i => loop[i].D * loop[(i + 1) % loop.Length].V - loop[(i + 1) % loop.Length].D * loop[i].V) / 2;

    /// <summary>Whether the loops are simple closed outlines of lines of some length that stand on one side of the axis, meet
    /// neither themselves nor each other, keep the direction of every line they had at the stored positions and keep what
    /// lies inside what.</summary>
    internal static bool Holds(FamilyRevolution revolution, IReadOnlyList<double> positions, IReadOnlyList<double> stored)
    {
        if (revolution.Lean != 0)
        {
            var (flat, now) = Flatten(revolution, positions);
            return Holds(flat, now, Flatten(revolution, stored).Positions);
        }
        // A radius that is not above zero is no arc, nor a semi-axis an ellipse.
        foreach (var arc in (revolution.Arcs ?? []).SelectMany(loop => loop).OfType<FamilyArcSegment>())
            foreach (int radius in arc.RadiusV is int across ? [arc.Radius, across] : new[] { arc.Radius })
                if (!(positions[radius] > Tolerance && double.IsFinite(positions[radius]))) return false;
        // The curves of a corner no join makes end together.
        foreach (var gap in revolution.Gaps)
            for (int axis = 0; axis < 3; axis++)
                if (axis != revolution.Normal && !(Math.Abs(positions[Component(gap.First, axis)] - positions[Component(gap.Second, axis)]) <= Tolerance))
                    return false;
        var loops = Outlines(revolution, positions).Select(outline => outline.Points).ToList();
        var saved = Outlines(revolution, stored).Select(outline => outline.Points).ToList();
        // Every comparison is false for a position that is not a number.
        if (!loops.Concat(saved).SelectMany(loop => loop).All(corner => double.IsFinite(corner.D) && double.IsFinite(corner.V)))
            return false;
        // Loops on both sides of the axis would turn into solids that overlap.
        int side = SideOfAxis(loops);
        if (side == 0 || loops.Any(loop => loop.Any(corner => corner.D * side < -Tolerance))) return false;

        var segments = new List<(int Loop, int Index, (double D, double V) A, (double D, double V) B)>();
        for (int l = 0; l < loops.Count; l++)
        {
            int count = loops[l].Length;
            if (count < 3 || !(Math.Abs(Area(loops[l])) > Tolerance)) return false;
            for (int i = 0; i < count; i++)
            {
                var (a, b) = (loops[l][i], loops[l][(i + 1) % count]);
                var (savedA, savedB) = (saved[l][i], saved[l][(i + 1) % count]);
                double dd = b.D - a.D, dv = b.V - a.V;
                if (!(Math.Sqrt(dd * dd + dv * dv) > Tolerance && dd * (savedB.D - savedA.D) + dv * (savedB.V - savedA.V) > 0))
                    return false;
                segments.Add((l, i, a, b));
            }
        }

        for (int first = 0; first < segments.Count; first++)
            for (int second = first + 1; second < segments.Count; second++)
            {
                var (s, t) = (segments[first], segments[second]);
                bool follows = s.Loop == t.Loop && (s.Index + 1) % loops[s.Loop].Length == t.Index;
                bool precedes = s.Loop == t.Loop && (t.Index + 1) % loops[s.Loop].Length == s.Index;
                if (follows || precedes)
                {
                    // They share a corner; neither may run back along the other.
                    var (before, after) = follows ? (s, t) : (t, s);
                    if (FamilyContourChecks.Distance(before.A, after.A, after.B) <= Tolerance
                        || FamilyContourChecks.Distance(after.B, before.A, before.B) <= Tolerance) return false;
                }
                else if (Meet(s.A, s.B, t.A, t.B)) return false;
            }

        return FamilyContourChecks.Nesting(OneSide(loops, side)).Cast<bool>()
            .SequenceEqual(FamilyContourChecks.Nesting(OneSide(saved, side)).Cast<bool>());
    }

    /// <summary>Whether the segments a-b and c-d have a point in common.</summary>
    private static bool Meet((double D, double V) a, (double D, double V) b, (double D, double V) c, (double D, double V) d)
    {
        static double Cross((double D, double V) o, (double D, double V) p, (double D, double V) q) =>
            (p.D - o.D) * (q.V - o.V) - (p.V - o.V) * (q.D - o.D);
        double d1 = Cross(c, d, a), d2 = Cross(c, d, b), d3 = Cross(a, b, c), d4 = Cross(a, b, d);
        double scale = Math.Max(1, Math.Max(Math.Abs(b.D - a.D) + Math.Abs(b.V - a.V), Math.Abs(d.D - c.D) + Math.Abs(d.V - c.V)));
        double eps = Tolerance * scale;
        bool Opposite(double x, double y) => x > eps && y < -eps || x < -eps && y > eps;
        if (Opposite(d1, d2) && Opposite(d3, d4)) return true;
        // A line that touches the other, or lies along it.
        bool On((double D, double V) s, (double D, double V) e, (double D, double V) p) =>
            Math.Abs(Cross(s, e, p)) <= eps && p.D >= Math.Min(s.D, e.D) - Tolerance && p.D <= Math.Max(s.D, e.D) + Tolerance
            && p.V >= Math.Min(s.V, e.V) - Tolerance && p.V <= Math.Max(s.V, e.V) + Tolerance;
        return On(c, d, a) || On(c, d, b) || On(a, b, c) || On(a, b, d);
    }

    /// <summary>An edge of an outline that is not on the axis: the face key of its curve, its ends (distance from the axis,
    /// signed; position along it) and the way out of the solid in the plane of the profile (along the distance, along the
    /// axis).</summary>
    private readonly record struct Side(FamilyFaceKey Key, double D1, double V1, double D2, double V2, double OutD, double OutV);

    private static List<Side> Sides(FamilyRevolution revolution, IReadOnlyList<double> positions, int facetsPerTurn)
    {
        var outlines = Outlines(revolution, positions, facetsPerTurn);
        var profiles = outlines.Select(outline => outline.Points).ToList();
        var nesting = FamilyContourChecks.Nesting(OneSide(profiles, SideOfAxis(profiles)));
        var sides = new List<Side>();
        for (int l = 0; l < profiles.Count; l++)
        {
            var loop = profiles[l];
            // The loop runs counter-clockwise in (distance, position) when its area is positive; the solid is then on the left of
            // each line, and what faces out is on its right. Inside an odd number of loops it is a hole: the solid is outside it.
            int depth = Enumerable.Range(0, profiles.Count).Count(other => nesting[other, l]);
            double turn = Math.Sign(Area(loop)) * (depth % 2 == 0 ? 1 : -1);
            for (int i = 0; i < loop.Length; i++)
            {
                var ((d1, v1), (d2, v2)) = (loop[i], loop[(i + 1) % loop.Length]);
                if (Math.Abs(d1) <= Tolerance && Math.Abs(d2) <= Tolerance) continue;
                double dd = d2 - d1, dv = v2 - v1, length = Math.Sqrt(dd * dd + dv * dv);
                sides.Add(new(new(FamilyFaceKind.Side, l, outlines[l].Segments[i]), d1, v1, d2, v2, turn * dv / length,
                    -turn * dd / length));
            }
        }
        return sides;
    }

    /// <summary>A face for each edge of each outline that is not on the axis (the cylinder or cone is one face per
    /// facet, a ring, a disc or the sector of a part turn one face), in the order of the loops and their curves, then for a part
    /// turn the profile at its start and at its end, a face for each loop that is no hole. Normals point out of the solid;
    /// <paramref name="material"/> gives the material of each face. With <paramref name="facetsPerTurn"/> above 0 a turn is cut into
    /// that many facets, never into fewer than <see cref="Facets"/> (a part turn into steps of at most those), and the arcs of
    /// the profile into at most <see cref="ProfileFacets"/> a turn: the shape to show, where the facets of the file are the shape
    /// to compare.</summary>
    public static List<GeoFace> Faces(FamilyRevolution revolution, IReadOnlyList<double> positions, Func<FamilyFaceKey, int> material,
        int facetsPerTurn = 0)
    {
        if (revolution.Lean != 0)
        {
            var (flat, now) = Flatten(revolution, positions);
            return CarryFaces(revolution, positions, Faces(flat, now, material, facetsPerTurn), toFlat: false);
        }
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double centre = positions[revolution.AxisPosition], plane = positions[revolution.PlanePosition];
        int facets = Math.Max(Facets, facetsPerTurn);
        // A part turn is cut into as many equal steps as it takes of those of a whole turn.
        var (from, to) = Turn(revolution, positions);
        int steps = revolution.IsWholeTurn ? facets : Steps(to - from, facets);
        double At(double step) => from + (to - from) * step / steps;
        double[] Point(double d, double v, double angle)
        {
            var point = new double[3];
            point[axis] = v;
            point[across] = centre + d * Math.Cos(angle);
            point[normal] = plane + d * Math.Sin(angle);
            return point;
        }

        var faces = new List<GeoFace>();
        foreach (var (key, d1, v1, d2, v2, outD, outV) in Sides(revolution, positions, Math.Min(facetsPerTurn, ProfileFacets)))
        {
            if (Math.Abs(v2 - v1) <= Tolerance)
                faces.Add(revolution.IsWholeTurn ? Flat(Math.Abs(d1), Math.Abs(d2), v1, Math.Sign(d1 + d2) * 1.0, outV, key)
                    : Sector(d1, d2, v1, outV, key));
            else
                for (int step = 0; step < steps; step++)
                {
                    List<double[]> ring = [Point(d1, v1, At(step)), Point(d1, v1, At(step + 1)), Point(d2, v2, At(step + 1)), Point(d2, v2, At(step))];
                    // The end on the axis is one point.
                    if (Math.Abs(d1) <= Tolerance) ring.RemoveAt(1);
                    else if (Math.Abs(d2) <= Tolerance) ring.RemoveAt(3);
                    faces.Add(Face(ring, outD, outV, step, key));
                }
        }
        if (!revolution.IsWholeTurn) faces.AddRange(Ends());
        return faces;

        // A facet of a surface, wound to face along the outward direction of the profile turned to the middle of the facet.
        GeoFace Face(List<double[]> ring, double outD, double outV, int step, FamilyFaceKey key)
        {
            double middle = At(step + 0.5);
            var outward = new double[3];
            outward[axis] = outV;
            outward[across] = outD * Math.Cos(middle);
            outward[normal] = outD * Math.Sin(middle);
            return Wound(ring, outward, key);
        }

        // The disc or the ring at a position along the axis: its outer circle and, for a ring, the circle of the hole.
        GeoFace Flat(double outer, double inner, double v, double side, double outV, FamilyFaceKey key)
        {
            if (outer < inner) (outer, inner) = (inner, outer);
            side = side < 0 ? -1 : 1;
            var up = new double[3];
            up[axis] = Math.Sign(outV);
            List<double[]> Circle(double radius) => [.. Enumerable.Range(0, facets).Select(facet => Point(side * radius, v, At(facet)))];
            var face = Wound(Circle(outer), up, key);
            if (inner > Tolerance)
            {
                var hole = Circle(inner);
                // A hole runs the other way round from the outline.
                if (Winding(face.OuterVertices!, up) * Winding(hole, up) > 0) hole.Reverse();
                face.InnerVertices = [hole];
            }
            return face;
        }

        // What a line across the axis turns into in a part turn: the sector between the arc of its end further from the axis and
        // that of the nearer one, or the axis.
        GeoFace Sector(double d1, double d2, double v, double outV, FamilyFaceKey key)
        {
            var (outer, inner) = Math.Abs(d1) >= Math.Abs(d2) ? (d1, d2) : (d2, d1);
            List<double[]> ring = [.. Enumerable.Range(0, steps + 1).Select(step => Point(outer, v, At(step)))];
            if (Math.Abs(inner) > Tolerance) ring.AddRange(Enumerable.Range(0, steps + 1).Reverse().Select(step => Point(inner, v, At(step))));
            else ring.Add(Point(0, v, 0));
            var up = new double[3];
            up[axis] = Math.Sign(outV);
            return Wound(ring, up, key);
        }

        // The profile at each end of a part turn: a face for each loop that is no hole, with the holes in it, facing away from
        // the turn.
        List<GeoFace> Ends()
        {
            var profiles = Outlines(revolution, positions, Math.Min(facetsPerTurn, ProfileFacets)).Select(outline => outline.Points).ToList();
            int side = SideOfAxis(profiles);
            var inside = FamilyContourChecks.Nesting(OneSide(profiles, side));
            int Depth(int loop) => Enumerable.Range(0, profiles.Count).Count(other => inside[other, loop]);
            List<double[]> Placed(int loop, double angle) => [.. profiles[loop].Select(corner => Point(corner.D, corner.V, angle))];
            var ends = new List<GeoFace>();
            foreach (var (kind, angle, away) in new[] { (FamilyFaceKind.StartCap, from, -1), (FamilyFaceKind.EndCap, to, 1) })
            {
                // A point of the profile moves along side (-sin, cos) of the angle as the angle grows.
                double sense = away * Math.Sign(to - from) * side;
                var outward = new double[3];
                outward[across] = -sense * Math.Sin(angle);
                outward[normal] = sense * Math.Cos(angle);
                for (int loop = 0; loop < profiles.Count; loop++)
                {
                    if (Depth(loop) % 2 != 0) continue;
                    var face = Wound(Placed(loop, angle), outward, new(kind, loop));
                    var holes = Enumerable.Range(0, profiles.Count).Where(hole => inside[loop, hole] && Depth(hole) == Depth(loop) + 1)
                        .Select(hole => Placed(hole, angle)).ToList();
                    // A hole runs the other way round from the outline.
                    foreach (var hole in holes)
                        if (Winding(face.OuterVertices!, outward) * Winding(hole, outward) > 0) hole.Reverse();
                    if (holes.Count > 0) face.InnerVertices = holes;
                    ends.Add(face);
                }
            }
            return ends;
        }

        GeoFace Wound(List<double[]> ring, double[] outward, FamilyFaceKey key)
        {
            if (Winding(ring, outward) < 0) ring.Reverse();
            var (x, y, z) = Newell(ring);
            double length = Math.Sqrt(x * x + y * y + z * z);
            double[] facing = length > 0 && Winding(ring, outward) != 0 ? [x / length, y / length, z / length] : outward;
            return new((double[])ring[0].Clone(), facing) { OuterVertices = ring, RenderStyleId = material(key) };
        }
    }

    /// <summary>The stored face that stands for each surface of the revolution at the stored positions, or null when they are
    /// not the surfaces the file stores. The file cuts its round surfaces as it likes, so faces are not compared one for one:
    /// every corner of every stored face lies on one surface of the revolution (the line or arc of a loop, turned), every surface has
    /// stored faces that reach both its circles, the faces of a surface share one material (<paramref name="material"/> when a
    /// parameter gives it). A corner is on the surface or inside it on a chord of a circle of it: the file cuts a circle into the
    /// sections of a polygon inscribed in it, and where the sections of two surfaces meet, a corner lies on a side of that polygon,
    /// between two neighbouring corners that are on the circle, or between two corners of the regular polygon those define where
    /// the file leaves a corner out (see <see cref="Circles"/> and <see cref="OnChord"/>). The way a stored face faces is not
    /// compared: the file stores one half of the side of a cone facing into the solid, so the way the solid goes is held by the
    /// loops (<see cref="Holds"/>). With <paramref name="shapeOnly"/> the materials are
    /// not compared. <paramref name="patch"/> checks each face against its key and whether the surface is flat.</summary>
    internal static Dictionary<FamilyFaceKey, GeoFace>? Match(FamilyRevolution revolution, IReadOnlyList<double> positions,
        IReadOnlyList<GeoFace> stored, int? material = null, bool shapeOnly = false, Func<GeoFace, int>? styled = null,
        Func<FamilyFaceKey, GeoFace, bool, bool>? patch = null)
    {
        if (revolution.Lean != 0)
        {
            // The stored faces are looked at in the frame of the revolution, and are given back as they were.
            var (flat, now) = Flatten(revolution, positions);
            var turned = CarryFaces(revolution, positions, stored, toFlat: true);
            var original = new Dictionary<GeoFace, GeoFace>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < turned.Count; i++) original[turned[i]] = stored[i];
            var found = Match(flat, now, turned, material, shapeOnly, styled == null ? null : face => styled(original[face]),
                patch == null ? null : (key, face, flatFace) => patch(key, original[face], flatFace));
            return found?.ToDictionary(pair => pair.Key, pair => original[pair.Value]);
        }
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double centre = positions[revolution.AxisPosition], plane = positions[revolution.PlanePosition];
        var surfaces = Surfaces(revolution, positions);

        // Every corner as the distance from the axis, the position along it and the angle about it.
        var polars = new List<List<(double R, double V, double Angle)>>();
        foreach (var face in stored)
        {
            var corners = (face.OuterVertices ?? []).Concat(face.InnerVertices?.SelectMany(hole => hole) ?? []).ToList();
            if (corners.Count == 0 || corners.Any(corner => corner.Length != 3)) return null;
            polars.Add([.. corners.Select(corner =>
            {
                double x = corner[across] - centre, y = corner[normal] - plane;
                return (Math.Sqrt(x * x + y * y), corner[axis], Math.Atan2(y, x));
            })]);
        }
        // Of a part turn, the angles each surface reaches at the ends of the turn, and the loops that are no hole.
        var turn = revolution.IsWholeTurn ? null : new PartTurn(revolution, positions);
        var circles = surfaces.ToDictionary(surface => surface.Key,
            surface => Circles(polars.SelectMany(polar => polar), surface.Holds, turn));

        var reached = surfaces.ToDictionary(surface => surface.Key, _ => new List<(double R, double V)>());
        var matched = new Dictionary<FamilyFaceKey, GeoFace>();
        bool MatchMaterial(FamilyFaceKey key, GeoFace face)
        {
            int own = Math.Max(face.RenderStyleId ?? 0, 0);
            if (material is int expected && own != Math.Max(expected, 0)) return false;
            if (matched.TryAdd(key, face) || shapeOnly) return true;
            // One face supplies the whole surface's fallback, including when another type clears the parameter.
            var first = matched[key];
            return Math.Max(first.RenderStyleId ?? 0, 0) == own
                && (styled == null || (own > 0 && revolution.MaterialParameterId == null) || styled(first) == styled(face));
        }
        var ends = surfaces.ToDictionary(surface => surface.Key, _ => (Start: false, End: false));
        for (int f = 0; f < stored.Count; f++)
        {
            var (face, polar) = (stored[f], polars[f]);
            if (turn != null)
            {
                // Every corner off the axis is between the ends of the turn; a face whose corners are all at one end, on the
                // curves of a loop of the profile, is that loop there.
                if (polar.Any(point => point.R > Tolerance && !turn.Holds(point.Angle, point.R))) return null;
                if (turn.EndOf(polar, face.OuterVertices?.Count ?? 0, surfaces) is { } end)
                {
                    if (patch?.Invoke(end, face, true) == false || !MatchMaterial(end, face)) return null;
                    continue;
                }
            }
            // A face on a cylinder, a cone or a turned arc reaches along the axis; one at a single position along it is flat, on a
            // disc or a ring, though its corners lie on the circle where a cylinder ends. A face of two surfaces is no face of either.
            double reach = polar.Max(point => point.V) - polar.Min(point => point.V);
            var onSurface = surfaces.Where(surface => polar.All(point => surface.Holds((point.R, point.V))
                    || OnChord(point, circles[surface.Key]))
                && (surface.Flat || reach > Tolerance)).ToList();
            if (onSurface.Count != 1) return null;
            var key = onSurface[0].Key;
            if (patch?.Invoke(key, face, onSurface[0].Flat) == false) return null;
            if (!MatchMaterial(key, face)) return null;
            reached[key].AddRange(polar.Select(point => (point.R, point.V)));
            if (turn != null)
                ends[key] = (ends[key].Start || polar.Any(point => turn.At(point.Angle, point.R, turn.From)),
                    ends[key].End || polar.Any(point => turn.At(point.Angle, point.R, turn.To)));
        }
        foreach (var surface in surfaces)
        {
            // An end on the axis is no corner of any face.
            bool Reaches((double R, double V) tip) => tip.R <= Tolerance
                || reached[surface.Key].Any(point => Math.Abs(point.R - tip.R) <= Tolerance && Math.Abs(point.V - tip.V) <= Tolerance);
            if (!matched.ContainsKey(surface.Key) || !Reaches(surface.Start) || !Reaches(surface.End)) return null;
            if (turn != null && !(ends[surface.Key].Start && ends[surface.Key].End)) return null;
        }
        // Each loop that is no hole has the profile at both ends of a part turn.
        if (turn != null && turn.Outer.Any(loop => !matched.ContainsKey(new(FamilyFaceKind.StartCap, loop))
                || !matched.ContainsKey(new(FamilyFaceKind.EndCap, loop))))
            return null;
        return matched;
    }

    /// <summary>For each stored face, whether every one of its corners lies on a surface of the whole turn of the revolution, as
    /// <see cref="Match"/> takes it: the faces among those of several revolutions that are the revolution's to match. Null for a part
    /// turn, which tells its faces apart by the ends of the turn.</summary>
    internal static bool[]? Belongs(FamilyRevolution revolution, IReadOnlyList<double> positions, IReadOnlyList<GeoFace> stored)
    {
        if (revolution.Lean != 0)
        {
            var (flat, now) = Flatten(revolution, positions);
            return Belongs(flat, now, CarryFaces(revolution, positions, stored, toFlat: true));
        }
        if (!revolution.IsWholeTurn) return null;
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double centre = positions[revolution.AxisPosition], plane = positions[revolution.PlanePosition];
        var surfaces = Surfaces(revolution, positions);
        var polars = new List<List<(double R, double V, double Angle)>>();
        foreach (var face in stored)
        {
            var corners = (face.OuterVertices ?? []).Concat(face.InnerVertices?.SelectMany(hole => hole) ?? []).ToList();
            if (corners.Count == 0 || corners.Any(corner => corner.Length != 3)) return null;
            polars.Add([.. corners.Select(corner =>
            {
                double x = corner[across] - centre, y = corner[normal] - plane;
                return (Math.Sqrt(x * x + y * y), corner[axis], Math.Atan2(y, x));
            })]);
        }
        var circles = surfaces.ToDictionary(surface => surface.Key, surface => Circles(polars.SelectMany(polar => polar), surface.Holds, null));
        return [.. polars.Select(polar =>
        {
            double reach = polar.Max(point => point.V) - polar.Min(point => point.V);
            return surfaces.Any(surface => polar.All(point => surface.Holds((point.R, point.V)) || OnChord(point, circles[surface.Key]))
                && (surface.Flat || reach > Tolerance));
        })];
    }

    /// <summary>The ends of a part turn as the corners of stored faces tell them: <c>From</c> and <c>To</c> are the angles of
    /// <see cref="Turn"/> as those of a corner about the axis from the axis across (the angle of a point of a profile on the
    /// negative side is half a turn on), and <c>Outer</c> the loops that are no hole.</summary>
    private sealed class PartTurn
    {
        private readonly double _low, _high;
        private readonly int[] _depths;

        public PartTurn(FamilyRevolution revolution, IReadOnlyList<double> positions)
        {
            var profiles = Outlines(revolution, positions).Select(outline => outline.Points).ToList();
            int side = SideOfAxis(profiles);
            var (from, to) = Turn(revolution, positions);
            double half = side < 0 ? Math.PI : 0;
            (From, To) = (from + half, to + half);
            (_low, _high) = (Math.Min(From, To), Math.Max(From, To));
            var inside = FamilyContourChecks.Nesting(OneSide(profiles, side));
            int Depth(int loop) => Enumerable.Range(0, profiles.Count).Count(other => inside[other, loop]);
            Outer = [.. Enumerable.Range(0, profiles.Count).Where(loop => Depth(loop) % 2 == 0)];
            _depths = [.. Enumerable.Range(0, profiles.Count).Select(Depth)];
        }

        public double From { get; }

        public double To { get; }

        public int[] Outer { get; }

        public double Unwrap(double angle, double r)
        {
            double fromStart = angle - _low;
            return angle - 2 * Math.PI * Math.Floor((fromStart + Tolerance / r) / (2 * Math.PI));
        }

        /// <summary>Whether a corner at the angle and the distance from the axis is in the turn, to the tolerance.</summary>
        public bool Holds(double angle, double r) => Unwrap(angle, r) <= _high + Tolerance / r;

        /// <summary>Whether a corner at the angle and the distance from the axis is at the end at <paramref name="end"/>.</summary>
        public bool At(double angle, double r, double end) =>
            r > Tolerance && Math.Abs(Math.IEEERemainder(angle - end, 2 * Math.PI)) <= Tolerance / r;

        /// <summary>The key of the profile at an end that a face is, or null: every corner off the axis is at one end, at least
        /// one is, and every corner of its outline (the first <paramref name="outline"/>) is on a curve of one loop that is no
        /// hole, or on the axis.</summary>
        public FamilyFaceKey? EndOf(List<(double R, double V, double Angle)> polar, int outline, List<Surface> surfaces)
        {
            var off = polar.Where(point => point.R > Tolerance).ToList();
            if (off.Count == 0) return null;
            FamilyFaceKind kind;
            if (off.All(point => At(point.Angle, point.R, From))) kind = FamilyFaceKind.StartCap;
            else if (off.All(point => At(point.Angle, point.R, To))) kind = FamilyFaceKind.EndCap;
            else return null;
            if (!polar.All(point => point.R <= Tolerance || surfaces.Any(surface => surface.Holds((point.R, point.V))))) return null;
            var loops = polar.Take(outline).Where(point => point.R > Tolerance).Select(point => surfaces
                .Where(surface => surface.Holds((point.R, point.V))).Select(surface => surface.Key.Loop).ToHashSet()).ToList();
            var common = loops.Count == 0 ? [] : loops.Aggregate((all, one) => [.. all.Intersect(one)]);
            return common.Count == 1 && _depths[common.Single()] % 2 == 0 ? new(kind, common.Single()) : null;
        }
    }

    /// <summary>A curve of the profile that turns into a surface: its ends and what lies on it, each as (distance from the
    /// axis, position along it); <c>Flat</c> for a line at one position along the axis.</summary>
    private sealed record Surface(FamilyFaceKey Key, (double R, double V) Start, (double R, double V) End,
        Func<(double R, double V), bool> Holds, bool Flat);

    internal static IEnumerable<FamilyFaceKey> CurvedKeys(FamilyRevolution revolution, IReadOnlyList<double> positions)
    {
        var (flat, now) = Flatten(revolution, positions);
        return Surfaces(flat, now).Where(surface => !surface.Flat).Select(surface => surface.Key);
    }

    /// <summary>Whether a corner of the matched side lies on its profile away from the rims and cannot be part of a
    /// planar facet of the straight side between them.</summary>
    internal static bool LeavesRims(FamilyRevolution revolution, IReadOnlyList<double> positions, FamilyFaceKey key, IEnumerable<GeoFace> faces)
    {
        var (flat, now) = Flatten(revolution, positions);
        var side = Surfaces(flat, now).Single(surface => surface.Key == key);
        int axis = flat.Axis, normal = flat.Normal, across = 3 - axis - normal;
        double centre = now[flat.AxisPosition], plane = now[flat.PlanePosition];
        double dr = side.End.R - side.Start.R, dv = side.End.V - side.Start.V;
        double length = double.Hypot(dr, dv);
        if (!(length > 0) || !double.IsFinite(length)) return false;
        double radial = dr / length, axial = dv / length;
        foreach (var face in revolution.Lean == 0 ? faces : CarryFaces(revolution, positions, faces, toFlat: true))
        {
            var ring = face.OuterVertices!;
            (Pt3 Area, double Perimeter)? facet = null;
            foreach (var corner in ring)
            {
                double v = corner[axis], along = v - side.Start.V;
                if (Math.Abs(along) <= Tolerance || Math.Abs(v - side.End.V) <= Tolerance) continue;
                double x = corner[across] - centre, y = corner[normal] - plane, r = double.Hypot(x, y);
                if (Math.Abs((r - side.Start.R) * axial - along * radial) <= Tolerance || !side.Holds((r, v)))
                    continue;
                if (v < Math.Min(side.Start.V, side.End.V) || v > Math.Max(side.Start.V, side.End.V)) return true;
                if (side.Start.R == 0 && side.End.R == 0) return true; // The straight side would lie on the axis.

                // Every facet of a faceted cone scales about the axis between the rims. Its generator through this corner
                // stays in its plane even at an azimuth between the facet's rim vertices. Test the polygon, not its normal
                // metadata (which need not be in this frame) or just the corner's distance from the round cone.
                double t = along / dv;
                double radius = (1 - t) * side.Start.R + t * side.End.R;
                if (!(radius > 0)) continue;
                double scale = dr / radius;
                var generator = new Pt3(x * scale, y * scale, dv);
                var (area, perimeter) = facet ??= MeasureFacet(ring, across, normal, axis);
                // A nearly collinear piece cannot give a reliable plane: allow for corner error along its entire boundary.
                if (Math.Abs(area.Dot(generator)) > Tolerance * (area.Norm + 2 * perimeter * generator.Norm)) return true;
            }
        }
        return false;
    }

    private static (Pt3 Area, double Perimeter) MeasureFacet(List<double[]> ring, int across, int normal, int axis)
    {
        var origin = ring[0];
        var area = new Pt3();
        double perimeter = 0;
        var previous = new Pt3();
        for (int i = 1; i < ring.Count; i++)
        {
            var point = ring[i];
            var next = new Pt3(point[across] - origin[across], point[normal] - origin[normal], point[axis] - origin[axis]);
            area += Pt3.Cross(previous, next);
            perimeter += (next - previous).Norm;
            previous = next;
        }
        return (area, perimeter + previous.Norm);
    }

    private static List<Surface> Surfaces(FamilyRevolution revolution, IReadOnlyList<double> positions)
    {
        var profiles = Profiles(revolution, positions);
        int side = SideOfAxis([.. Outlines(revolution, positions).Select(outline => outline.Points)]);
        var surfaces = new List<Surface>();
        for (int l = 0; l < profiles.Count; l++)
            for (int i = 0; i < profiles[l].Length; i++)
            {
                var ((d1, v1), (d2, v2)) = (profiles[l][i], profiles[l][(i + 1) % profiles[l].Length]);
                var arc = revolution.Arcs?[l][i];
                // A line on the axis turns into nothing.
                if (arc == null && Math.Abs(d1) <= Tolerance && Math.Abs(d2) <= Tolerance) continue;
                (double R, double V) start = (Math.Abs(d1), v1), end = (Math.Abs(d2), v2);
                var (first, last) = (InPlane(revolution, l, i, positions), InPlane(revolution, l, (i + 1) % profiles[l].Length, positions));
                surfaces.Add(new(new(FamilyFaceKind.Side, l, i), start, end,
                    arc is { } turned ? point => OnArc(point, turned, revolution, positions, side, first, last) : point => Near(point, start, end),
                    arc == null && Math.Abs(v2 - v1) <= Tolerance));
            }
        return surfaces;
    }

    // Whether the point (distance from the axis, position along it) is on the arc of a profile that stands on <paramref
    // name="side"/> of the axis, to the tolerance. An arc of no whole quarters runs from the corner <paramref name="first"/> to
    // <paramref name="last"/>, in the axes that follow the normal.
    private static bool OnArc((double R, double V) point, FamilyArcSegment arc, FamilyRevolution revolution,
        IReadOnlyList<double> positions, int side, (double U, double V) first, (double U, double V) last)
    {
        double across = positions[revolution.AxisPosition] + side * point.R;
        var (u, v) = AcrossFirst(revolution) ? (across, point.V) : (point.V, across);
        double centreU = positions[arc.CenterU], centreV = positions[arc.CenterV];
        double du = u - centreU, dv = v - centreV, radius = positions[arc.Radius];
        double radiusV = arc.RadiusV is int semiAxis ? positions[semiAxis] : radius;
        // The angle of the point of the curve the point is scaled to: for a circle, the one it is in line with from the centre. A
        // point of the curve is that point.
        double angle = arc.RadiusV == null ? Math.Atan2(dv, du) : Math.Atan2(dv / radiusV, du / radius);
        if (!(Math.Sqrt(Math.Pow(du - radius * Math.Cos(angle), 2) + Math.Pow(dv - radiusV * Math.Sin(angle), 2)) <= Tolerance))
            return false;
        // The angle from the start of the arc, the way it turns, and the whole turn of the arc.
        double Turn(double from, double to)
        {
            double turn = arc.Way * (to - from);
            return turn - 2 * Math.PI * Math.Floor(turn / (2 * Math.PI));
        }
        double start = arc.Quarters > 0 ? Math.PI / 2 * arc.StartQuarter : Math.Atan2(first.V - centreV, first.U - centreU);
        double whole = arc.Quarters > 0 ? Math.PI / 2 * arc.Quarters : Turn(start, Math.Atan2(last.V - centreV, last.U - centreU));
        double turn = Turn(start, angle);
        double slack = Tolerance / Math.Min(radius, radiusV);
        return turn <= whole + slack || turn >= 2 * Math.PI - slack;
    }

    /// <summary>The circles about the axis that corners lie on and that the curve of the profile <paramref name="on"/> holds
    /// passes through, with the angles of the corners on each, sorted. Corners that do not go
    /// round the axis (a gap of half a turn between neighbours) make no circle: a chord between them is no side of a polygon that
    /// holds the axis, and says nothing of the surface. The file cuts a circle into the sections of a regular polygon and leaves a
    /// corner of it out where another form trims it away: when every corner of a circle is on the grid of the regular polygon whose
    /// step is the smallest gap between them (a whole number of sections to the turn), that polygon is the circle's
    /// (<c>Grid</c> is its step, otherwise 0 and the polygon is the corners there are). The corners of a circle of a part turn
    /// (<paramref name="turn"/>) lie between the ends of the turn: its polygon is open, with no side across the part that is not
    /// turned, and two corners are enough.</summary>
    private static List<(double R, double V, double[] Angles, double Grid, bool Open)> Circles(IEnumerable<(double R, double V, double Angle)> points,
        Func<(double R, double V), bool> on, PartTurn? turn)
    {
        bool open = turn != null;
        var found = new List<(double R, double V, List<double> Angles)>();
        foreach (var (r, v, angle) in points)
        {
            // A corner on the axis is on no circle.
            if (r <= Tolerance || !on((r, v))) continue;
            // Cut the angular range at the sector's start, not where Atan2 wraps within it.
            double placed = turn?.Unwrap(angle, r) ?? angle;
            int at = found.FindIndex(circle => Math.Abs(circle.R - r) <= Tolerance && Math.Abs(circle.V - v) <= Tolerance);
            if (at < 0) found.Add((r, v, [placed]));
            else found[at].Angles.Add(placed);
        }

        var circles = new List<(double R, double V, double[] Angles, double Grid, bool Open)>();
        foreach (var (r, v, all) in found)
        {
            IntegerSort.Sort(all);
            // A corner is in many faces; and the angle of a turn is the same at either end of the range.
            double same = Tolerance / r;
            var angles = new List<double>();
            foreach (var angle in all)
                if (angles.Count == 0 || angle - angles[^1] > same) angles.Add(angle);
            if (!open && angles.Count > 1 && angles[0] + 2 * Math.PI - angles[^1] <= same) angles.RemoveAt(angles.Count - 1);
            double Gap(int i) => i + 1 < angles.Count ? angles[i + 1] - angles[i] : angles[0] + 2 * Math.PI - angles[i];
            var gaps = Enumerable.Range(0, open ? angles.Count - 1 : angles.Count).ToList();
            if (angles.Count < (open ? 2 : 3) || !gaps.All(i => Gap(i) < Math.PI - same)) continue;

            int sections = (int)Math.Round(2 * Math.PI / gaps.Min(Gap));
            double unit = 2 * Math.PI / sections;
            bool regular = sections >= 3 && angles.All(angle =>
            {
                double steps = (angle - angles[0]) / unit;
                return Math.Abs(steps - Math.Round(steps)) * unit <= 2 * same;
            });
            circles.Add((r, v, [.. angles], regular ? unit : 0, open));
        }
        return circles;
    }

    // The corner lies on a side of the polygon of one of the circles, to the tolerance: a chord between two neighbouring corners of
    // the circle, or between two corners of its regular polygon where the file leaves some of them out.
    private static bool OnChord((double R, double V, double Angle) point, List<(double R, double V, double[] Angles, double Grid, bool Open)> circles)
    {
        double x = point.R * Math.Cos(point.Angle), y = point.R * Math.Sin(point.Angle);
        foreach (var (radius, v, angles, grid, open) in circles)
        {
            if (Math.Abs(v - point.V) > Tolerance) continue;
            for (int i = 0; i < (open ? angles.Length - 1 : angles.Length); i++)
            {
                double from = angles[i], gap = (i + 1 < angles.Length ? angles[i + 1] : angles[0] + 2 * Math.PI) - from;
                // The angle of the corner, counted from the first corner of the pair: only the sides between the two are its.
                double turn = point.Angle - from;
                turn -= 2 * Math.PI * Math.Floor(turn / (2 * Math.PI));
                if (turn > gap) continue;
                int sides = grid > 0 ? (int)Math.Round(gap / grid) : 1;
                double side = gap / sides;
                int j = Math.Min((int)(turn / side), sides - 1);
                double a = from + j * side, b = from + (j + 1) * side;
                if (Near((x, y), (radius * Math.Cos(a), radius * Math.Sin(a)), (radius * Math.Cos(b), radius * Math.Sin(b)))) return true;
            }
        }
        return false;
    }

    // The point (distance from the axis, position along it) is on the segment from a to b, to the tolerance.
    private static bool Near((double R, double V) point, (double R, double V) a, (double R, double V) b)
    {
        double dr = b.R - a.R, dv = b.V - a.V, length = dr * dr + dv * dv;
        double t = length > 0 ? Math.Clamp(((point.R - a.R) * dr + (point.V - a.V) * dv) / length, 0, 1) : 0;
        return Math.Sqrt(Math.Pow(point.R - a.R - t * dr, 2) + Math.Pow(point.V - a.V - t * dv, 2)) <= Tolerance;
    }

    // The sign of the turn of a ring seen from the end of <outward> it faces: positive when counter-clockwise.
    private static double Winding(List<double[]> ring, double[] outward)
    {
        var (x, y, z) = Newell(ring);
        return x * outward[0] + y * outward[1] + z * outward[2];
    }

    internal static (double X, double Y, double Z) Newell(List<double[]> ring)
    {
        double x = 0, y = 0, z = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            x += (a[1] - b[1]) * (a[2] + b[2]);
            y += (a[2] - b[2]) * (a[0] + b[0]);
            z += (a[0] - b[0]) * (a[1] + b[1]);
        }
        return (x, y, z);
    }
}
