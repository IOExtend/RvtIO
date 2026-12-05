using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private const double RevolvedTolerance = 1e-8;

    private static List<(double X1, double Y1, double X2, double Y2)>? TransparentRevolvedFixtureOutline(
        RvtDocument document, GeometryData geometry)
    {
        if (geometry is not { UnresolvedSymbol: false, PlacedSymbolBox: false, UntriangulatedFaces: 0,
                MeshNodes: { Count: > 0 } nodes }
            || geometry.Faces.Any(face => face.ExcludedFromTopPlan || face.InnerVertices is { Count: > 0 }
                || (face.RenderStyleId ?? face.NestedRenderStyleId) is not int material
                || document.GetElement(material)?.SerializedMaterialTransparency is not (> 0 and <= 1)))
            return null;

        var bounds = geometry.PlacedSymbolClipped ? geometry.BoundingBox : null;
        if (geometry.PlacedSymbolClipped && (bounds is not { Length: 6 }
            || bounds.Any(value => !double.IsFinite(value))
            || bounds[0] >= bounds[3] || bounds[1] >= bounds[4] || bounds[2] > bounds[5]))
            return null;

        var placed = geometry.Faces.ToLookup(face => (face.GeometryNode, (int)FixtureMarker(face)));
        var spans = new List<(double Radius, double Start, double Sweep)>();
        (double X, double Y)? centre = null;
        var matched = new HashSet<(int Node, int Marker)>();
        int matchedFaces = 0;
        foreach (var node in nodes)
        {
            if (node.Ghost || node.Placement is not { Length: 12 } transform
                || !ElementBuilder.IsRigidPlacement(transform)
                || double.Hypot(transform[2], transform[5]) > RevolvedTolerance
                || double.Hypot(transform[6], transform[7]) > RevolvedTolerance)
                return null;

            foreach (var face in node.Faces)
            {
                var key = (node.Node, face.Marker);
                var faces = placed[key];
                if (!faces.Any()) continue;
                if (!matched.Add(key)) return null;
                matchedFaces += faces.Count();
                if (face is { SurfaceKind: SurfaceKind.Plane, Plane: { U.Length: 3, V.Length: 3 } plane }
                    && Math.Abs(Pt3.From(plane.U).Z) <= RevolvedTolerance
                    && Math.Abs(Pt3.From(plane.V).Z) <= RevolvedTolerance)
                    continue;
                if (face.Revolved is not { Origin.Length: 3, Axis.Length: 3 } surface
                    || !Pt3.From(surface.Origin).IsFinite
                    || !(double.Hypot(surface.Axis[0], surface.Axis[1]) <= RevolvedTolerance
                        && Math.Abs(Math.Abs(surface.Axis[2]) - 1) <= RevolvedTolerance))
                    return null;
                var axis = ElementBuilder.TransformGeometryPoint(surface.Origin, transform);
                centre ??= (axis[0], axis[1]);
                if (double.Hypot(axis[0] - centre.Value.X, axis[1] - centre.Value.Y) > RevolvedTolerance
                    || !AddRevolvedTangentSpans(face, transform, centre.Value, bounds, spans))
                    return null;
            }
        }

        if (matchedFaces != geometry.Faces.Count || centre is not { } origin || spans.Count == 0) return null;
        var circles = new List<double>();
        var ordered = spans.OrderBy(span => span.Radius).ToArray();
        for (int i = 0; i < ordered.Length;)
        {
            double radius = ordered[i].Radius;
            var intervals = new List<(double Start, double End)>();
            do
            {
                var (_, start, sweep) = ordered[i++];
                double end = start + sweep;
                intervals.Add((start, Math.Min(end, ArcSampler.TwoPi)));
                if (end > ArcSampler.TwoPi) intervals.Add((0, end - ArcSampler.TwoPi));
            } while (i < ordered.Length && ordered[i].Radius - radius <= RevolvedTolerance);

            double covered = 0;
            foreach (var (start, end) in intervals.OrderBy(interval => interval.Start))
            {
                if (start > covered + RevolvedTolerance) return null;
                covered = Math.Max(covered, end);
            }
            if (covered < ArcSampler.TwoPi - RevolvedTolerance) return null;
            circles.Add(radius);
        }

        if (geometry.Faces.SelectMany(face => face.OuterVertices ?? []).Any(point => point.Length != 3
                || !(double.Hypot(point[0] - origin.X, point[1] - origin.Y) <= circles[^1] + RevolvedTolerance)))
            return null;

        var outline = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (double radius in circles)
        {
            var ring = ArcSampler.ArcParams(radius, 0, ArcSampler.TwoPi, 0.1 / FeetToMillimetres, large: true)
                .SkipLast(1).Select(angle =>
                    ((origin.X + radius * Math.Cos(angle)) * FeetToMillimetres,
                     (origin.Y + radius * Math.Sin(angle)) * FeetToMillimetres)).ToList();
            if (bounds != null && radius == circles[^1])
                ring = ElevationPrinter.ClipToWindow(ring, bounds[0] * FeetToMillimetres, bounds[3] * FeetToMillimetres,
                    bounds[1] * FeetToMillimetres, bounds[4] * FeetToMillimetres);
            for (int i = 0; i < ring.Count; i++)
            {
                var (x0, y0) = ring[i];
                var (x1, y1) = ring[(i + 1) % ring.Count];
                if (bounds != null && radius != circles[^1] && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                    bounds[0] * FeetToMillimetres, bounds[1] * FeetToMillimetres,
                    bounds[3] * FeetToMillimetres, bounds[4] * FeetToMillimetres,
                    out x0, out y0, out x1, out y1)) continue;
                if (x0 != x1 || y0 != y1) outline.Add((x0, y0, x1, y1));
            }
        }
        return outline.Count > 0 ? outline : null;
    }

    private static bool AddRevolvedTangentSpans(BrFace face, double[] transform, (double X, double Y) centre,
        double[]? bounds, List<(double Radius, double Start, double Sweep)> spans)
    {
        var surface = face.Revolved!;
        if (surface is not { ProfileAt: null, ProfileStart: null, GeEnvelope: [var u0, var u1, var v0, var v1],
                ArcCenter.Length: 3, ArcE1.Length: 3, ArcE2.Length: 3,
                ArcRadius: > 0 and < double.PositiveInfinity, ArcEps: 1 or -1 }
            || !surface.GeEnvelope.All(double.IsFinite) || u0 >= u1
            || !(v1 - v0 is > RevolvedTolerance and <= ArcSampler.TwoPi + RevolvedTolerance)) return false;

        // Along a meridian the signed horizontal radius is a sinusoid. Its stationary
        // points are the curves where the surface is tangent to vertical sight rays.
        var axis = Pt3.From(surface.Axis);
        var e1 = Pt3.From(surface.ArcE1);
        var e2 = Pt3.From(surface.ArcE2);
        var radial1 = e1 - axis * e1.Dot(axis);
        var radial2 = e2 - axis * e2.Dot(axis);
        var direction = radial1.Norm >= radial2.Norm ? radial1 : radial2;
        if (!(direction.Norm > RevolvedTolerance)) return false;
        direction /= direction.Norm;
        if (!(Pt3.Cross(radial1, direction).Norm <= RevolvedTolerance
            && Pt3.Cross(radial2, direction).Norm <= RevolvedTolerance
            && Math.Abs((Pt3.From(surface.ArcCenter) - Pt3.From(surface.Origin))
                .Dot(Pt3.Cross(axis, direction))) <= RevolvedTolerance)) return false;
        double peak = Math.Atan2(e2.Dot(direction), e1.Dot(direction));
        double t0 = (u0 - surface.U0) * surface.ArcEps, t1 = (u1 - surface.U0) * surface.ArcEps;
        double low = Math.Min(t0, t1), high = Math.Max(t0, t1);
        var evaluate = new RevolvedEval(surface);
        bool checkedTrim = false;
        foreach (double turn in new[] { peak, peak + Math.PI })
        {
            double angle = turn + Math.Ceiling((low - turn) / ArcSampler.TwoPi) * ArcSampler.TwoPi;
            if (!(angle > low + RevolvedTolerance && angle < high - RevolvedTolerance)) continue;
            double u = surface.U0 + angle / surface.ArcEps;
            var start = ElementBuilder.TransformGeometryPoint(evaluate.Pt(u, v0), transform);
            double radius = double.Hypot(start[0] - centre.X, start[1] - centre.Y);
            if (!(radius > RevolvedTolerance) || bounds != null
                && (start[2] < bounds[2] - RevolvedTolerance || start[2] > bounds[5] + RevolvedTolerance)) continue;
            if (!checkedTrim && !HasRectangularRevolvedTrim(face, evaluate, u0, u1, v0, v1))
                return false;
            checkedTrim = true;
            var quarter = ElementBuilder.TransformGeometryPoint(evaluate.Pt(u, v0 + Math.PI / 2), transform);
            double sweep = Math.Min(v1 - v0, ArcSampler.TwoPi);
            double azimuth = Math.Atan2(start[1] - centre.Y, start[0] - centre.X);
            double cross = (start[0] - centre.X) * (quarter[1] - centre.Y)
                - (start[1] - centre.Y) * (quarter[0] - centre.X);
            if (cross < 0) azimuth -= sweep;
            azimuth %= ArcSampler.TwoPi;
            spans.Add((radius, azimuth < 0 ? azimuth + ArcSampler.TwoPi : azimuth, sweep));
        }
        return true;
    }

    private static bool HasRectangularRevolvedTrim(BrFace face, RevolvedEval evaluate,
        double u0, double u1, double v0, double v1)
    {
        if (face.Loops is not [var loop] || loop.Coedges.Count != 4) return false;
        var surface = face.Revolved!;
        var origin = Pt3.From(surface.Origin);
        var axis = Pt3.From(surface.Axis);
        var meridian = Pt3.From(surface.ArcCenter!) - origin;
        var corners = new[] { evaluate.Pt(u0, v0), evaluate.Pt(u0, v1), evaluate.Pt(u1, v1), evaluate.Pt(u1, v0) };
        var remaining = loop.Coedges.ToList();
        for (int i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            bool aroundAxis = i % 2 == 0;
            double sweep = aroundAxis ? v1 - v0 : Math.Abs((u1 - u0) * surface.ArcEps);
            var centre = aroundAxis ? new Pt3(origin.X, origin.Y, a[2]) : MeridianCentre(i == 1 ? v1 : v0);
            double radius = (Pt3.From(a) - centre).Norm;
            int index = remaining.FindIndex(edge => edge.Curve?.Arc is { Center.Length: 3 } arc
                && (Pt3.From(arc.Center) - centre).Norm <= RevolvedTolerance
                && Math.Abs(arc.Radius - radius) <= RevolvedTolerance
                && Math.Abs(Math.Abs(edge.ParamV2 - edge.ParamV1) - sweep) <= RevolvedTolerance
                && (Near(edge.V1, a) && Near(edge.V2, b) || Near(edge.V1, b) && Near(edge.V2, a)));
            if (index < 0) return false;
            remaining.RemoveAt(index);
        }
        return true;

        Pt3 MeridianCentre(double angle)
        {
            double t = angle - surface.V0;
            return origin + meridian * Math.Cos(t) + Pt3.Cross(axis, meridian) * Math.Sin(t)
                + axis * (axis.Dot(meridian) * (1 - Math.Cos(t)));
        }

        static bool Near(double[]? point, double[] corner) => point is { Length: 3 }
            && (Pt3.From(point) - Pt3.From(corner)).Norm <= RevolvedTolerance;
    }
}
