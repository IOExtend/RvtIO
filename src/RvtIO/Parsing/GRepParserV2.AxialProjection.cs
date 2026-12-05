using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    private const double AxialTolerance = 1e-8;

    private readonly record struct AxialSection(double Radius, double Height, double Start, double End);
    private readonly record struct AxialBand(double Inner, double Outer, double Low, double High);
    private readonly record struct AxialFace(SurfaceRec Surface, List<EdgeRec> Edges, int Body);

    /// <summary>
    /// Project the circular rims and silhouettes of a coaxial fixture body. A revolved fillet has an
    /// outline at its radial extremum, even when that outline is absent from the saved edge loops.
    /// </summary>
    private static (PlanFixtureProjection? Top, PlanFixtureProjection? Underside) ReadAxialFixture(Cur c)
    {
        if (c.IncludeNonVisible || c.Instances.Count != 0 || !c.DirectSurfaceByFace.Values.Any(surface => surface.Kind == SurfKind.Rev
                && c.Curves.TryGetValue(surface.ProfileHandle, out var curve) && curve.R > 0))
            return default;

        var faces = ReadAxialFaces(c);
        if (faces == null) return default;
        if (faces.Values.FirstOrDefault(face => face.Surface.Kind == SurfKind.Cylinder).Surface.O
            is not { Length: 3 } origin)
            return default;
        var rims = new List<AxialSection>();
        var planes = new Dictionary<(int Body, double Height), List<AxialSection>>();
        var sweeps = new List<AxialBand>();
        foreach (var (handle, face) in faces)
        {
            var surface = face.Surface;
            if (!surface.O.All(IsFinite) || Math.Abs(surface.X[2]) > AxialTolerance
                || Math.Abs(surface.Y[2]) > AxialTolerance)
                return default;
            if (surface.Kind == SurfKind.Plane)
            {
                var key = (face.Body, AxialKey(surface.O[2]));
                if (!planes.TryGetValue(key, out var boundary)) planes.Add(key, boundary = []);
                if (!ReadAxialCap(c, faces, handle, face, boundary)) return default;
                continue;
            }

            if (surface.Kind is not (SurfKind.Cylinder or SurfKind.Rev)
                || Math.Abs(surface.O[0] - origin[0]) > AxialTolerance
                || Math.Abs(surface.O[1] - origin[1]) > AxialTolerance
                || Math.Abs(Math.Abs(surface.Z[2]) - 1) > AxialTolerance)
                return default;

            if (ReadAxialSweep(c, faces, handle, face, rims) is not { } sweep) return default;
            sweeps.Add(sweep);
        }

        var caps = new List<AxialBand>();
        foreach (var boundary in planes.Values)
        {
            var rings = boundary.GroupBy(section => AxialKey(section.Radius)).ToArray();
            if (rings.Length is < 1 or > 2 || rings.Any(ring => !CoversTurn(ring))) return default;
            double height = boundary[0].Height;
            caps.Add(new(rings.Length == 1 ? 0 : boundary.Min(section => section.Radius),
                boundary.Max(section => section.Radius), height, height));
        }

        var circles = rims.GroupBy(rim => (AxialKey(rim.Radius), AxialKey(rim.Height))).ToArray();
        if (circles.Length == 0 || circles.Any(circle => !CoversTurn(circle))) return default;
        var top = Project(false);
        var underside = Project(true);
        return top != null && underside != null ? (top, underside) : default;

        PlanFixtureProjection? Project(bool underside)
        {
            double Direction(double value) => underside ? -value : value;
            var visible = new List<(double[] Centre, double Radius)>();
            foreach (var circle in circles.Select(group => group.First()).OrderByDescending(rim => Direction(rim.Height))
                .DistinctBy(rim => AxialKey(rim.Radius)))
            {
                if (caps.Any(cap => cap.Inner <= circle.Radius + AxialTolerance && cap.Outer >= circle.Radius - AxialTolerance
                    && Direction(cap.Low - circle.Height) > AxialTolerance))
                    continue;
                // A nearer curved face can hide part of a ring. Only project the entire ring when it is clear.
                if (sweeps.Any(band => band.Inner + AxialTolerance < circle.Radius && band.Outer - AxialTolerance > circle.Radius
                    && Direction((underside ? band.Low : band.High) - circle.Height) > AxialTolerance))
                    return null;
                visible.Add(([origin[0], origin[1], circle.Height], circle.Radius));
            }
            return visible.Count > 0 ? new([], []) { CircularRims = visible } : null;
        }
    }

    private static Dictionary<uint, AxialFace>? ReadAxialFaces(Cur c)
    {
        var faces = new Dictionary<uint, AxialFace>();
        var loops = CompleteFaceLoops(c);
        var edges = EdgesByHandle(c);
        for (int i = 0; i < c.Queue.Count; i++)
        {
            if (c.Queue[i].Cls != 1589 || !IsPhysicalModelBranch(c, i)) continue;
            uint handle = (uint)c.Queue[i].V;
            if (!c.ObjectGInfo.TryGetValue((int)handle, out var faceInfo) || faceInfo.Category > 0 || (faceInfo.Flags & 0x20) != 0
                || !c.DirectSurfaceByFace.TryGetValue(handle, out var surface)
                || !loops.TryGetValue(handle, out var indices)
                || TryGetFaceLoopEdges(c, handle, indices, edges) is not { Count: > 0 } boundary
                || boundary.Any(edge => !edge.HasEndpoints))
                return null;
            var (body, field) = c.QueueLinks[i];
            if (body < 0 || field != "m_pFaces" || c.Queue[body].Cls != 2092
                || !c.ObjectGInfo.TryGetValue(c.Queue[body].V, out var bodyInfo) || bodyInfo.Category > 0
                || (bodyInfo.Flags & 0x20) != 0)
                return null;
            for (int parent = c.QueueLinks[body].ParentQueueIndex; parent >= 0; parent = c.QueueLinks[parent].ParentQueueIndex)
            {
                if (c.Queue[parent].Cls != 2015) continue;
                var filter = ReadModelFilter(c, parent);
                if (!filter.AllEvaluated || filter.HasDirection || !filter.Allows(2)) return null;
            }
            if (!faces.TryAdd(handle, new(surface, boundary, body))) return null;
        }
        return faces;
    }

    private static bool ReadAxialCap(Cur c, Dictionary<uint, AxialFace> faces, uint handle,
        AxialFace face, List<AxialSection> boundary)
    {
        var surface = face.Surface;
        foreach (var edge in face.Edges)
        {
            uint other = edge.FaceA == handle ? edge.FaceB : edge.FaceA;
            if (!faces.TryGetValue(other, out var neighbour)) return false;
            if (neighbour.Surface.Kind == SurfKind.Plane)
            {
                if (Math.Abs(neighbour.Surface.O[2] - surface.O[2]) > AxialTolerance) return false;
                continue;
            }

            var span = AxialEdge(edge, other);
            if (!span.All(point => IsFinite(point.U) && Math.Abs(point.V - span[0].V) < AxialTolerance)
                || !AxialProfile(c, neighbour.Surface, span[0].V, out var point)
                || Math.Abs(point.Height - surface.O[2]) > AxialTolerance)
                return false;
            if (point.Radius > AxialTolerance)
                boundary.Add(AxialArc(neighbour.Surface, point, span[0].U, span[^1].U));
        }
        return true;
    }

    private static AxialBand? ReadAxialSweep(Cur c, Dictionary<uint, AxialFace> faces, uint handle,
        AxialFace face, List<AxialSection> rims)
    {
        var surface = face.Surface;
        var rimsOfFace = new List<(double V, double Start, double End)>();
        foreach (var edge in face.Edges)
        {
            if (!faces.ContainsKey(edge.FaceA) || !faces.ContainsKey(edge.FaceB)) return null;
            var span = AxialEdge(edge, handle);
            if (span.Any(point => !IsFinite(point.U) || !IsFinite(point.V))) return null;
            bool horizontal = span.All(point => Math.Abs(point.V - span[0].V) < AxialTolerance);
            if (!horizontal && !span.All(point => Math.Abs(Math.IEEERemainder(point.U - span[0].U, Math.Tau)) < AxialTolerance))
                return null;
            if (!horizontal) continue;
            double start = Math.Min(span[0].U, span[^1].U), end = Math.Max(span[0].U, span[^1].U);
            if (end - start < AxialTolerance || end - start > Math.Tau + AxialTolerance
                || span.Any(point => point.U < start - AxialTolerance || point.U > end + AxialTolerance))
                return null;
            rimsOfFace.Add((span[0].V, start, end));
            if (c.ObjectGInfo.TryGetValue((int)edge.Handle, out var info) && (info.Flags & 0x20) == 0
                && AxialProfile(c, surface, span[0].V, out var point) && point.Radius > AxialTolerance)
                rims.Add(AxialArc(surface, point, start, end));
        }

        // Both end rims must span the same angles. Keep an authored full turn intact even when
        // its seam vertices coincide in XYZ.
        if (rimsOfFace is not [var endA, var endB]
            || Math.Abs(Math.IEEERemainder(endA.Start - endB.Start, Math.Tau)) > AxialTolerance
            || Math.Abs((endA.End - endA.Start) - (endB.End - endB.Start)) > AxialTolerance)
            return null;
        double v0 = Math.Min(endA.V, endB.V), v1 = Math.Max(endA.V, endB.V);
        if (v1 - v0 < AxialTolerance || !AxialProfile(c, surface, v0, out var first)
            || !AxialProfile(c, surface, v1, out var last))
            return null;
        var profilePoints = new List<(double Radius, double Height)> { first, last };
        if (surface.Kind == SurfKind.Rev && c.Curves[surface.ProfileHandle] is { R: > 0 } profile)
        {
            double radialExtremum = Math.Atan2(profile.Y[0], profile.X[0]);
            double axialExtremum = Math.Atan2(profile.Y[2], profile.X[2]);
            foreach (var (angle, radial) in new[] { (radialExtremum, true), (radialExtremum + Math.PI, true),
                (axialExtremum, false), (axialExtremum + Math.PI, false) })
            {
                double parameter = v0 + PositiveAngle(angle - v0);
                if (parameter <= v0 + AxialTolerance || parameter >= v1 - AxialTolerance) continue;
                if (!AxialProfile(c, surface, parameter, out var point)) return null;
                profilePoints.Add(point);
                if (radial && point.Radius > AxialTolerance) rims.Add(AxialArc(surface, point, endA.Start, endA.End));
            }
        }
        return new(profilePoints.Min(p => p.Radius), profilePoints.Max(p => p.Radius),
            profilePoints.Min(p => p.Height), profilePoints.Max(p => p.Height));
    }

    private static List<(double U, double V)> AxialEdge(EdgeRec edge, uint face)
    {
        var span = new List<(double U, double V)>(edge.Interior.Count + 2);
        bool first = edge.FaceA == face;
        Add(edge.Start);
        foreach (var point in edge.Interior) Add(point);
        Add(edge.EndP);
        return span;
        void Add(EdgeUV point) => span.Add(first ? (point.UA, point.VA) : (point.UB, point.VB));
    }

    private static bool AxialProfile(Cur c, SurfaceRec surface, double parameter, out (double Radius, double Height) point)
    {
        point = default;
        if (surface.Kind == SurfKind.Cylinder)
            point = (surface.R, surface.O[2] + parameter * surface.Z[2]);
        else if (surface.Kind == SurfKind.Rev && c.Curves.TryGetValue(surface.ProfileHandle, out var profile)
            && profile.NurbControlPoints == null && profile.HermiteNodes == null && profile.RY == 0)
        {
            var coordinates = profile.Eval(parameter);
            point = (coordinates[0], surface.O[2] + coordinates[2] * surface.Z[2]);
        }
        else
            return false;
        return IsFinite(point.Radius) && point.Radius >= -AxialTolerance && IsFinite(point.Height);
    }

    private static AxialSection AxialArc(SurfaceRec surface, (double Radius, double Height) point, double u0, double u1)
    {
        double angle = Math.Atan2(surface.X[1], surface.X[0]);
        double sign = Math.Sign(surface.X[0] * surface.Y[1] - surface.X[1] * surface.Y[0]);
        double start = angle + sign * u0, end = angle + sign * u1;
        return new(point.Radius, point.Height, Math.Min(start, end), Math.Max(start, end));
    }

    private static double AxialKey(double value) => Math.Round(value / AxialTolerance);
    private static double PositiveAngle(double value) => (value % Math.Tau + Math.Tau) % Math.Tau;

    private static bool CoversTurn(IEnumerable<AxialSection> sections)
    {
        var intervals = new List<(double Start, double End)>();
        foreach (var section in sections)
        {
            double start = PositiveAngle(section.Start);
            double end = start + section.End - section.Start;
            intervals.Add((start, Math.Min(end, Math.Tau)));
            if (end > Math.Tau) intervals.Add((0, end - Math.Tau));
        }
        double covered = 0;
        foreach (var (start, end) in intervals.OrderBy(interval => interval.Start))
        {
            if (start > covered + AxialTolerance) return false;
            covered = Math.Max(covered, end);
        }
        return covered >= Math.Tau - AxialTolerance;
    }
}
