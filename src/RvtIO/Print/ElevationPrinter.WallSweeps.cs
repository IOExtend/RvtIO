using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private static IEnumerable<CollectedEdge> WallSweepProfiles(Element element, GeometryData geometry,
        double[] horizontal, double[] vertical, double[] view, double near, double? far)
    {
        if (geometry is not { UntriangulatedFaces: 0, BrepSolids: [{ IsClosed: true } solid],
                MeshNodes: [{ Ghost: false, Placement: null } node] }
            || solid.FaceIndices.Count != geometry.Faces.Count) yield break;
        var direction = Pt3.From(view);
        var right = Pt3.From(horizontal);
        var up = Pt3.From(vertical);
        var cylinders = node.Faces.Where(face => face.Cylinder != null).ToList();
        if (cylinders.Count == 0 || cylinders.Any(face => face.Cylinder!.Axis is not { Length: 3 } axis
                || !Pt3.From(axis).IsFinite || Math.Abs(Pt3.From(axis).Dot(direction)) > 1e-8)) yield break;
        const int category = (int)BuiltInCategory.OST_Cornices;
        bool hasTangents = false;
        foreach (var face in cylinders)
            foreach (var (from, to) in TrimmedSweepTangents(face, direction))
                if (ProjectEdge(from, to) is { } tangent)
                {
                    hasTangents = true;
                    yield return tangent;
                }
        if (!hasTangents) yield break;

        // The crown also has an authored crease between the sloping top and its front return.
        var normals = geometry.Faces.Where(face => face.PlaneSurface && face.GeometryNode == node.Node && face.SourceFace > 0)
            .ToLookup(face => face.SourceFace);
        var planarEdges = node.Faces.Where(face => face.SurfaceKind == SurfaceKind.Plane)
            .SelectMany(face => face.Loops.SelectMany(loop => loop.Coedges)
                .Where(edge => edge is { EdgeMarker: >= 0, Curve.Kind: CurveKind.Line, Start.Length: 3, End.Length: 3 })
                .Select(edge => (face.Marker, Edge: edge)));
        foreach (var group in planarEdges.GroupBy(item => item.Edge.EdgeMarker))
        {
            if (group.Take(3).ToArray() is not [var a, var b] || a.Marker == b.Marker
                || normals[(uint)a.Marker].Take(2).ToArray() is not [{ Normal: { Length: 3 } first }]
                || normals[(uint)b.Marker].Take(2).ToArray() is not [{ Normal: { Length: 3 } second }]) continue;
            var n = Pt3.From(first);
            var m = Pt3.From(second);
            if (n.Dot(direction) >= -1e-8 || m.Dot(direction) >= -1e-8
                || !(n.Dot(up) > 1e-8 && Math.Abs(m.Dot(up)) < 1e-8
                    || m.Dot(up) > 1e-8 && Math.Abs(n.Dot(up)) < 1e-8)) continue;
            var from = Pt3.From(a.Edge.Start!);
            var to = Pt3.From(a.Edge.End!);
            var delta = to - from;
            if (Math.Abs(delta.Dot(up)) > 1e-8 || Math.Abs(delta.Dot(direction)) > 1e-8
                || !cylinders.Any(face => Pt3.Cross(delta, Pt3.From(face.Cylinder!.Axis)).Norm < 1e-8)) continue;
            if (ProjectEdge(from, to) is { } crease) yield return crease;
        }

        CollectedEdge? ProjectEdge(Pt3 a, Pt3 b)
        {
            double depth = a.Dot(direction) * FeetToMillimetres;
            double x1 = a.Dot(right) * FeetToMillimetres, y1 = a.Dot(up) * FeetToMillimetres;
            double x2 = b.Dot(right) * FeetToMillimetres, y2 = b.Dot(up) * FeetToMillimetres;
            if (!a.IsFinite || !b.IsFinite || depth < near || depth > far || (x1, y1) == (x2, y2)) return null;
            return new CollectedEdge(x1, y1, x2, y2, depth, depth, -1, -1, 0, 0, 0, 0,
                CategoryId: category, NearDepth: depth) { SilhouetteOwnerId = element.Id };
        }
    }

    internal static IEnumerable<(Pt3 From, Pt3 To)> TrimmedSweepTangents(BrFace face, Pt3 view)
    {
        const double tolerance = 1e-8;
        if (face.Cylinder is not { Outer: true, ConeHalfAngle: 0, Radius: > 0 and < double.PositiveInfinity } cylinder
            || face.Loops is not [{ Coedges.Count: 4 } loop]
            || cylinder is not { Axis.Length: 3, Ref.Length: 3, Origin.Length: 3 }
            || !double.IsFinite(cylinder.AngleLo) || !double.IsFinite(cylinder.AngleHi)
            || !(cylinder.AngleHi > cylinder.AngleLo && cylinder.AngleHi - cylinder.AngleLo <= Math.Tau + tolerance)) yield break;
        var ends = loop.Coedges.Where(edge => edge.Curve?.Kind == CurveKind.Nurbs).ToArray();
        if (ends is not [var first, var last] || loop.Coedges.Count(edge => edge.Curve?.Kind == CurveKind.Line) != 2
            || !SpansAngleRange(first) || !SpansAngleRange(last)
            || MiterPlane(first) is not { } start || MiterPlane(last) is not { } finish) yield break;
        var axis = Pt3.From(cylinder.Axis);
        var reference = Pt3.From(cylinder.Ref);
        var origin = Pt3.From(cylinder.Origin);
        if (!origin.IsFinite || !axis.IsFinite || !reference.IsFinite
            || Math.Abs(axis.Norm - 1) > tolerance || Math.Abs(reference.Norm - 1) > tolerance
            || Math.Abs(axis.Dot(reference)) > tolerance) yield break;
        var perpendicular = Pt3.Cross(axis, reference);
        var side = Pt3.Cross(axis, view);
        if (Math.Abs(axis.Dot(view)) > tolerance || !(side.Norm > tolerance)) yield break;
        double startRate = start.Normal.Dot(axis), finishRate = finish.Normal.Dot(axis);
        if (Math.Abs(startRate) < tolerance || Math.Abs(finishRate) < tolerance) yield break;

        foreach (double sign in (double[])[-1, 1])
        {
            var radial = side * (sign / side.Norm);
            double angle = Math.Atan2(radial.Dot(perpendicular), radial.Dot(reference));
            angle += Math.Tau * Math.Ceiling((cylinder.AngleLo - angle - tolerance) / Math.Tau);
            if (angle > cylinder.AngleHi + tolerance) continue;
            var point = origin + radial * cylinder.Radius;
            // The end splines of a miter lie in two planes. Intersect the exact cylinder
            // generator with those planes instead of using the cylinder's bounding heights.
            double a = start.Normal.Dot(start.Origin - point) / startRate;
            double b = finish.Normal.Dot(finish.Origin - point) / finishRate;
            if (!(Math.Min(a, b) >= cylinder.HeightLo - tolerance
                && Math.Max(a, b) <= cylinder.HeightHi + tolerance && Math.Abs(b - a) > tolerance)) continue;
            yield return (point + a * axis, point + b * axis);
        }

        bool SpansAngleRange(MeshCoedge edge) =>
            edge.UvStart is [var u, _] && edge.UvEnd is [var v, _]
            && Math.Abs(Math.Min(u, v) - cylinder.AngleLo) <= tolerance
            && Math.Abs(Math.Max(u, v) - cylinder.AngleHi) <= tolerance;

        static (Pt3 Origin, Pt3 Normal)? MiterPlane(MeshCoedge edge)
        {
            if (edge.Curve?.Nurbs?.ControlPoints is not { Length: >= 3 } points
                || points.Any(point => point.Length != 3 || !Pt3.From(point).IsFinite)) return null;
            var origin = Pt3.From(points[0]);
            var chord = Pt3.From(points[^1]) - origin;
            var normal = points.Select(point => Pt3.Cross(chord, Pt3.From(point) - origin)).MaxBy(vector => vector.Norm);
            if (normal.Norm < 1e-12) return null;
            normal /= normal.Norm;
            return points.All(point => Math.Abs(normal.Dot(Pt3.From(point) - origin)) <= tolerance)
                ? (origin, normal) : null;
        }
    }
}
