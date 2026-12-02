using RvtIO.Model;

namespace RvtIO.Families;

/// <summary>
/// The faces of a revolution for solved variable values, and the checks of its profile. A line of a loop turned a whole
/// turn about the axis is a surface of revolution: a cylinder when it runs along the axis, a plane (a ring or a disc) when
/// it runs across it, a cone otherwise; a line on the axis makes none. The surfaces are cut into <see cref="Facets"/> equal
/// turns, so that the faces of neighbouring surfaces share their corners. A loop inside an odd number of loops is a hole.
/// </summary>
internal static class FamilyRevolutionBuilder
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The facets a full turn is cut into: a step of 20 degrees, which is what the file stores for the round
    /// surfaces of the cone sample of the corpus.</summary>
    public const int Facets = 18;

    private static int Component(FamilyVertex vertex, int axis) => axis == 0 ? vertex.X : axis == 1 ? vertex.Y : vertex.Z;

    /// <summary>The corners of each loop as (distance from the axis along the in-plane axis across it, signed; position along
    /// the axis).</summary>
    internal static List<(double D, double V)[]> Profiles(FamilyRevolution revolution, IReadOnlyList<double> positions)
    {
        int across = 3 - revolution.Axis - revolution.Normal;
        double axis = positions[revolution.AxisPosition];
        return [.. revolution.Loops.Select(loop => loop
            .Select(corner => (positions[Component(corner, across)] - axis, positions[Component(corner, revolution.Axis)])).ToArray())];
    }

    // The sign of the side of the axis the profile stands on (the first corner off the axis); 0 when all lie on it.
    private static int SideOfAxis(List<(double D, double V)[]> loops) =>
        loops.SelectMany(loop => loop).Select(corner => Math.Abs(corner.D) > Tolerance ? Math.Sign(corner.D) : 0)
            .FirstOrDefault(sign => sign != 0);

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
        var loops = Profiles(revolution, positions);
        var saved = Profiles(revolution, stored);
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

    /// <summary>A line of a loop that is not on the axis: the face key, its ends (distance from the axis, signed; position along
    /// it) and the way out of the solid in the plane of the profile (along the distance, along the axis).</summary>
    private readonly record struct Side(FamilyFaceKey Key, double D1, double V1, double D2, double V2, double OutD, double OutV);

    private static List<Side> Sides(FamilyRevolution revolution, IReadOnlyList<double> positions)
    {
        var profiles = Profiles(revolution, positions);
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
                sides.Add(new(new(FamilyFaceKind.Side, l, i), d1, v1, d2, v2, turn * dv / length, -turn * dd / length));
            }
        }
        return sides;
    }

    /// <summary>A face for each line of each loop that is not on the axis (the cylinder, ring, disc or cone is one face per
    /// facet, a ring or a disc one face), in the order of the loops and their lines. Normals point out of the solid;
    /// <paramref name="material"/> gives the material of each face.</summary>
    public static List<GeoFace> Faces(FamilyRevolution revolution, IReadOnlyList<double> positions, Func<FamilyFaceKey, int> material)
    {
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double centre = positions[revolution.AxisPosition], plane = positions[revolution.PlanePosition];
        double[] Point(double d, double v, int facet)
        {
            double angle = 2 * Math.PI * facet / Facets;
            var point = new double[3];
            point[axis] = v;
            point[across] = centre + d * Math.Cos(angle);
            point[normal] = plane + d * Math.Sin(angle);
            return point;
        }

        var faces = new List<GeoFace>();
        foreach (var (key, d1, v1, d2, v2, outD, outV) in Sides(revolution, positions))
        {
            if (Math.Abs(v2 - v1) <= Tolerance)
                faces.Add(Flat(Math.Abs(d1), Math.Abs(d2), v1, Math.Sign(d1 + d2) * 1.0, outV, key));
            else
                for (int facet = 0; facet < Facets; facet++)
                {
                    List<double[]> ring = [Point(d1, v1, facet), Point(d1, v1, facet + 1), Point(d2, v2, facet + 1), Point(d2, v2, facet)];
                    // The end on the axis is one point.
                    if (Math.Abs(d1) <= Tolerance) ring.RemoveAt(1);
                    else if (Math.Abs(d2) <= Tolerance) ring.RemoveAt(3);
                    faces.Add(Face(ring, outD, outV, facet, key));
                }
        }
        return faces;

        // A facet of a surface, wound to face along the outward direction of the profile turned to the middle of the facet.
        GeoFace Face(List<double[]> ring, double outD, double outV, int facet, FamilyFaceKey key)
        {
            double middle = 2 * Math.PI * (facet + 0.5) / Facets;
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
            List<double[]> Circle(double radius) => [.. Enumerable.Range(0, Facets).Select(facet => Point(side * radius, v, facet))];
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
    /// every corner of every stored face lies on one surface of the revolution (the line of a loop, turned), every surface has
    /// stored faces that reach both its circles, the faces of a surface share one material (<paramref name="material"/> when a
    /// parameter gives it). The way a stored face faces is not compared: the file stores the caps of a circle facing inward and
    /// one half of the side of a cone facing into the solid, so the way the solid goes is held by the loops (<see cref="Holds"/>).</summary>
    internal static Dictionary<FamilyFaceKey, GeoFace>? Match(FamilyRevolution revolution, IReadOnlyList<double> positions,
        IReadOnlyList<GeoFace> stored, int? material = null)
    {
        int axis = revolution.Axis, normal = revolution.Normal, across = 3 - axis - normal;
        double centre = positions[revolution.AxisPosition], plane = positions[revolution.PlanePosition];
        var surfaces = Sides(revolution, positions)
            .Select(side => (Side: side, Start: (R: Math.Abs(side.D1), V: side.V1), End: (R: Math.Abs(side.D2), V: side.V2))).ToList();

        var reached = surfaces.ToDictionary(surface => surface.Side.Key, _ => new List<(double R, double V)>());
        var matched = new Dictionary<FamilyFaceKey, GeoFace>();
        foreach (var face in stored)
        {
            var corners = (face.OuterVertices ?? []).Concat(face.InnerVertices?.SelectMany(hole => hole) ?? []).ToList();
            if (corners.Count == 0 || corners.Any(corner => corner.Length != 3)) return null;
            var polar = corners.Select(corner => (R: Math.Sqrt(Math.Pow(corner[across] - centre, 2) + Math.Pow(corner[normal] - plane, 2)),
                V: corner[axis])).ToList();
            // A face on a cylinder or a cone reaches along the axis; one at a single position along it is flat, on a disc or a ring,
            // though its corners lie on the circle where a cylinder ends. A face of two surfaces is no face of either.
            double reach = polar.Max(point => point.V) - polar.Min(point => point.V);
            var onSurface = surfaces.Where(surface => polar.All(point => Near(point, surface.Start, surface.End))
                && (Math.Abs(surface.End.V - surface.Start.V) <= Tolerance || reach > Tolerance)).ToList();
            if (onSurface.Count != 1) return null;
            var (side, start, end) = onSurface[0];
            var key = side.Key;
            // No material is stored as nothing or as an id that is not one.
            int own = Math.Max(face.RenderStyleId ?? 0, 0);
            if (material is int expected && own != Math.Max(expected, 0)) return null;
            if (!matched.TryAdd(key, face) && Math.Max(matched[key].RenderStyleId ?? 0, 0) != own) return null;
            reached[key].AddRange(polar);
        }
        foreach (var (side, start, end) in surfaces)
        {
            // An end on the axis is no corner of any face.
            bool Reaches((double R, double V) tip) => tip.R <= Tolerance
                || reached[side.Key].Any(point => Math.Abs(point.R - tip.R) <= Tolerance && Math.Abs(point.V - tip.V) <= Tolerance);
            if (!matched.ContainsKey(side.Key) || !Reaches(start) || !Reaches(end)) return null;
        }
        return matched;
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

    private static (double X, double Y, double Z) Newell(List<double[]> ring)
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
