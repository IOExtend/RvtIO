using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    /// <summary>
    /// Samples a circular edge (cylinder meets a plane square to its axis) the way Revit's
    /// renderer does and returns the edge as the file stores it; null when the edge is not of that
    /// kind.
    /// </summary>
    internal static Arc? ResampleCircularEdge(EdgeRec edge, SurfaceRec a, SurfaceRec b, bool resample = true)
    {
        if (!edge.HasEndpoints || (edge.Flags & 6) != 6) return null;
        bool cylinderA = a.Kind == SurfKind.Cylinder;
        var cylinder = cylinderA ? a : b;
        var plane = cylinderA ? b : a;
        if (cylinder.Kind != SurfKind.Cylinder || plane.Kind != SurfKind.Plane
            || Math.Abs(Dot(plane.X, cylinder.Z)) > 1e-10
            || Math.Abs(Dot(plane.Y, cylinder.Z)) > 1e-10) return null;
        var source = new List<EdgeUV> { edge.Start }; source.AddRange(edge.Interior); source.Add(edge.EndP);
        double first = U(cylinderA, source[0]), last = U(cylinderA, source[^1]), height = V(cylinderA, source[0]);
        if (!double.IsFinite(first) || !double.IsFinite(last) || !double.IsFinite(height)
            || Math.Abs(last - first) > 2 * Math.PI || first == last) return null;
        // Called for every circular edge of a model: no closure, so nothing is allocated for the many edges that return early.
        foreach (var p in source)
            if (!double.IsFinite(U(cylinderA, p)) || !double.IsFinite(V(cylinderA, p)) || Math.Abs(V(cylinderA, p) - height) > 1e-10) return null;
        for (int i = 1; i < source.Count; i++)
            if ((U(cylinderA, source[i]) - U(cylinderA, source[i - 1])) * (last - first) < 0) return null;
        double radius = Math.Abs(cylinder.R);
        if (!double.IsFinite(radius) || radius <= 0) return null;
        var circle = new Arc(
            [cylinder.O[0] + height * cylinder.Z[0], cylinder.O[1] + height * cylinder.Z[1], cylinder.O[2] + height * cylinder.Z[2]],
            (double[])cylinder.X.Clone(), (double[])cylinder.Y.Clone(), cylinder.R, first, last, edge.Handle);
        if (!resample) return circle;
        // Native Low LOD surfaceTolerance is halved before the arc sample points are appended.
        double ratio = (0.09998 - 0.2 * 0.1998) * 0.5 / radius;
        double angle = ratio < 0.000005 ? 0.006283185307179587
            : ratio >= 2 ? Math.PI / 2 : Math.Min(Math.PI / 4, 2 * Math.Acos(1 - ratio));
        double count = Math.Ceiling(Math.Abs(last - first) / angle);
        // The renderer takes at least four points of an edge (six for a nearly complete circle, a
        // span above 1.8 pi) and spaces them evenly over the edge when the arc sampler returned
        // fewer: two half circles of a thin rod are a hexagon.
        double minimumPoints = Math.Abs(last - first) > 5.654866776461628 ? 6 : 4;
        if (count + 1 < minimumPoints) count = minimumPoints - 1;
        if (!double.IsFinite(count) || count < 1 || count > 10000) return circle;
        double xx = Dot(plane.X, plane.X), yy = Dot(plane.Y, plane.Y), xy = Dot(plane.X, plane.Y);
        double determinant = xx * yy - xy * xy;
        if (!double.IsFinite(determinant) || determinant <= 0) return circle;
        var sampled = new List<EdgeUV>();
        for (int i = 0; i <= (int)count; i++)
        {
            double u = first + (last - first) * i / count;
            double cos = Math.Cos(u), sin = Math.Sin(u);
            double[] world =
            [
                cylinder.O[0] + cylinder.R * (cos * cylinder.X[0] + sin * cylinder.Y[0]) + height * cylinder.Z[0] - plane.O[0],
                cylinder.O[1] + cylinder.R * (cos * cylinder.X[1] + sin * cylinder.Y[1]) + height * cylinder.Z[1] - plane.O[1],
                cylinder.O[2] + cylinder.R * (cos * cylinder.X[2] + sin * cylinder.Y[2]) + height * cylinder.Z[2] - plane.O[2],
            ];
            double px = Dot(world, plane.X), py = Dot(world, plane.Y);
            double pu = (px * yy - py * xy) / determinant, pv = (py * xx - px * xy) / determinant;
            if (!double.IsFinite(pu) || !double.IsFinite(pv)) return circle;
            sampled.Add(cylinderA ? new() { UA = u, VA = height, UB = pu, VB = pv }
                : new() { UA = pu, VA = pv, UB = u, VB = height });
        }
        edge.AuthoredStart ??= edge.Start; edge.AuthoredEndP ??= edge.EndP; edge.AuthoredInterior ??= edge.Interior;
        edge.Start = sampled[0]; edge.EndP = sampled[^1]; edge.Interior = sampled.GetRange(1, sampled.Count - 2);
        return circle;
        static double U(bool cylinderA, EdgeUV p) => cylinderA ? p.UA : p.UB;
        static double V(bool cylinderA, EdgeUV p) => cylinderA ? p.VA : p.VB;
        static double Dot(double[] x, double[] y) => x[0] * y[0] + x[1] * y[1] + x[2] * y[2];
    }

    // The bounding box of a geometry is computed per face: only authored Edge samples,
    // evaluated on the Edge's first active Face; neither a surface envelope nor analytic extrema.
    private static Dictionary<uint, double[]> ReadFaceEdgeBounds(Cur c, Dictionary<uint, List<int>> loops,
        FastMap<uint, EdgeRec?> edges)
    {
        var result = new Dictionary<uint, double[]>();
        foreach (var (face, indices) in loops)
        {
            var faceEdges = TryGetFaceLoopEdges(c, face, indices, edges);
            if (faceEdges == null) continue;
            double[] bounds = [double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
                double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
            void Include(double x, double y, double z)
            {
                if (x < bounds[0]) bounds[0] = x;
                if (y < bounds[1]) bounds[1] = y;
                if (z < bounds[2]) bounds[2] = z;
                if (x > bounds[3]) bounds[3] = x;
                if (y > bounds[4]) bounds[4] = y;
                if (z > bounds[5]) bounds[5] = z;
            }
            Action<double, double, double> includePoint = Include;
            bool complete = true;
            foreach (var edge in faceEdges)
            {
                if (GetEdgeSurface(c, edge, out bool useA) is not { } surface
                    || !VisitEdgePoints(edge, useA, surface, includePoint))
                { complete = false; break; }
            }
            if (complete && double.IsFinite(bounds[0]))
                result[face] = bounds;
        }
        return result;
    }

    /// <summary>
    /// The points the file stores on the edges of a face, placed on its surface, when every one of them lies within
    /// <paramref name="bounds"/>, the serialized extent of its representation; null when one lies outside it or cannot be placed (a
    /// surface this does not evaluate, loops that do not close, an edge without its stored points). That extent is the box of the
    /// stored edge points, which follow the chords of the curved edges, while the surface between them bulges past the chords: a
    /// patch drawn on it can leave the box though the face belongs to the representation. A face is therefore told by the points
    /// the file stores, not by the corners of its patches.
    /// </summary>
    private static List<double[]>? StoredEdgePointsWithin(Cur c, uint face, SurfaceRec surface, List<int> loops,
        FastMap<uint, EdgeRec?> edges, double[] bounds)
    {
        if (surface.Kind is not (SurfKind.Plane or SurfKind.Cylinder or SurfKind.Cone or SurfKind.Rev)
            || TryGetFaceLoopEdges(c, face, loops, edges) is not { } faceEdges) return null;
        ArcRec profile = default;
        if (surface.Kind == SurfKind.Rev && !c.Curves.TryGetValue(surface.ProfileHandle, out profile)) return null;
        double roundoff = SerializedBoundsRoundoff(bounds);
        var stored = new List<double[]>();
        foreach (var edge in faceEdges)
        {
            // An edge made later has no point list of the file.
            if (!edge.HasEndpoints || edge.RawInterior is not { } interior) return null;
            bool onFirst = edge.FaceA == face;
            if ((edge.Flags & 2) != 0 && !Within(edge.RawStart)) return null;
            foreach (var point in interior)
                if (!Within(point)) return null;
            if ((edge.Flags & 4) != 0 && !Within(edge.RawEndP)) return null;

            bool Within(EdgeUV point)
            {
                if (Place(onFirst ? point.UA : point.UB, onFirst ? point.VA : point.VB) is not { } world
                    || !WithinSerializedBounds(world, bounds, roundoff)) return false;
                stored.Add(world);
                return true;
            }
        }
        return stored;

        // The places TessellateCylinder and TessellateRevolution put a parameter pair at.
        double[]? Place(double u, double v)
        {
            if (surface.Kind == SurfKind.Plane) return World(ToPlane(surface), u, v);
            double radial, axial;
            if (surface.Kind == SurfKind.Rev)
            {
                double[] at = profile.Eval(v);
                (radial, axial) = (at[0], at[2]);
            }
            else
            {
                radial = surface.Kind == SurfKind.Cone ? v * Math.Sin(surface.R) : surface.R;
                axial = surface.Kind == SurfKind.Cone ? v * Math.Cos(surface.R) : v;
            }
            double[] world =
            [
                surface.O[0] + radial * (Math.Cos(u) * surface.X[0] + Math.Sin(u) * surface.Y[0]) + axial * surface.Z[0],
                surface.O[1] + radial * (Math.Cos(u) * surface.X[1] + Math.Sin(u) * surface.Y[1]) + axial * surface.Z[1],
                surface.O[2] + radial * (Math.Cos(u) * surface.X[2] + Math.Sin(u) * surface.Y[2]) + axial * surface.Z[2],
            ];
            return IsFinite(world[0]) && IsFinite(world[1]) && IsFinite(world[2]) ? world : null;
        }
    }

    private static List<double[]>? TryGetEdgePoints(Cur c, EdgeRec edge)
        => GetEdgeSurface(c, edge, out bool useA) is { } surface ? EvaluateEdgePoints(edge, useA, surface) : null;

    private static SurfaceRec? GetEdgeSurface(Cur c, EdgeRec edge, out bool useA)
    {
        useA = false;
        if (!TryIsActive(edge.FaceA, out bool activeA) || !TryIsActive(edge.FaceB, out bool activeB)) return null;
        useA = edge.FaceA != 0 && (activeA || edge.FaceB == 0 || !activeB);
        return c.DirectSurfaceByFace.TryGetValue(useA ? edge.FaceA : edge.FaceB, out var surface) ? surface : null;
        bool TryIsActive(uint handle, out bool active)
        {
            active = false;
            if (handle == 0) return true;
            if (!c.ObjectGInfo.TryGetValue((int)handle, out var info)) return false;
            active = (info.Flags & 0x80000) != 0;
            return true;
        }
    }

    private static List<EdgeRec>? TryGetFaceLoopEdges(Cur c, uint face, List<int> indices,
        FastMap<uint, EdgeRec?> edges)
    {
        var result = new List<EdgeRec>();
        var used = new HashSet<uint>();
        foreach (int index in indices)
        {
            var loop = c.SpaceEdgeLoops[index];
            uint sentinel = (uint)c.Queue[index].V, previous = sentinel, current = loop.Next;
            while (current != sentinel)
            {
                if (!edges.TryGetValue(current, out var edge) || edge == null || !used.Add(current)
                    || edge.FaceA == edge.FaceB || edge.FaceA != face && edge.FaceB != face
                    || (edge.FaceA == face ? edge.PrevA : edge.PrevB) != previous) return null;
                result.Add(edge);
                previous = current;
                current = edge.FaceA == face ? edge.NextA : edge.NextB;
            }
            if (previous != loop.Prev) return null;
        }
        return result;
    }

    internal static List<double[]>? EvaluateEdgePoints(EdgeRec edge, bool useA, SurfaceRec surface)
    {
        var points = new List<double[]>();
        return VisitEdgePoints(edge, useA, surface, (x, y, z) => points.Add([x, y, z])) ? points : null;
    }

    private static bool VisitEdgePoints(EdgeRec edge, bool useA, SurfaceRec surface, Action<double, double, double> visit)
    {
        if (surface.Kind is not (SurfKind.Plane or SurfKind.Cylinder) || !edge.HasEndpoints) return false;
        if ((edge.Flags & 2) != 0 && !Add(edge.Start)) return false;
        foreach (var point in edge.Interior) if (!Add(point)) return false;
        if ((edge.Flags & 4) != 0 && !Add(edge.EndP)) return false;
        return true;

        bool Add(EdgeUV point)
        {
            double u = useA ? point.UA : point.UB, v = useA ? point.VA : point.VB;
            double x = surface.Kind == SurfKind.Cylinder ? surface.R * Math.Cos(u) : u;
            double y = surface.Kind == SurfKind.Cylinder ? surface.R * Math.Sin(u) : v;
            double z = surface.Kind == SurfKind.Cylinder ? v : 0;
            double Coordinate(int k) => surface.O[k] + x * surface.X[k] + y * surface.Y[k] + z * surface.Z[k];
            double wx = Coordinate(0), wy = Coordinate(1), wz = Coordinate(2);
            if (!double.IsFinite(wx) || !double.IsFinite(wy) || !double.IsFinite(wz)) return false;
            visit(wx, wy, wz);
            return true;
        }
    }
}
