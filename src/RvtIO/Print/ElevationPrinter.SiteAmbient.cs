using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private const double SiteCylinderGray = 253 / 255d;

    internal sealed record ProjectedSiteCylinder(List<Point> Ring, double CenterX, double Depth, double Radius);

    private static IEnumerable<(ProjectedSiteCylinder Cylinder, GeoFace[]? ReplacedFaces)> ProjectSiteCylinders(
        GeometryData geometry, double[] horizontal, double[] vertical, double[] direction, double planeDepth, double? farDepth)
    {
        foreach (var solid in geometry.BrepSolids!)
        {
            var faces = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
            if (faces.Length < 6 || faces.Any(face => face.InnerLoops is { Count: > 0 }
                || face.InnerVertices is { Count: > 0 })) continue;
            var caps = faces.Where(face => face.PlaneSurface && Math.Abs(Math.Abs(face.Normal[2]) - 1) < 1e-9
                && face.OuterVertices is { Count: >= 4 }).OrderBy(face => face.OuterVertices![0][2]).ToArray();
            if (caps.Length != 2 || faces.Any(face => !caps.Contains(face)
                && (face.PlaneSurface || face.OuterVertices?.Count != 4 || Math.Abs(face.Normal[2]) > 1e-9))) continue;

            var lower = caps[0].OuterVertices!;
            var upper = caps[1].OuterVertices!;
            if (lower.Count != upper.Count || faces.Length != lower.Count + 2
                || !GRepParserV2.TryFitCircle(lower.ToList(), out var circle)
                || !GRepParserV2.TryFitCircle(upper.ToList(), out var topCircle)
                || Math.Abs(circle.Radius - topCircle.Radius) > 1e-7
                || Math.Abs(circle.Center[0] - topCircle.Center[0]) > 1e-7
                || Math.Abs(circle.Center[1] - topCircle.Center[1]) > 1e-7) continue;

            double bottom = Project(lower[0], vertical);
            double top = Project(upper[0], vertical);
            if (bottom >= top) continue;
            if (NativeSiteCylinder(geometry, faces, circle.Center, circle.Radius, lower[0][2], upper[0][2])
                is { } native)
            {
                double centerX = Project(native.Center, horizontal), depth = Project(native.Center, direction);
                double radius = native.Radius * FeetToMillimetres;
                if (depth - radius < planeDepth || depth + radius > farDepth) continue;
                yield return (Shaft(centerX - radius, centerX + radius, bottom, top, centerX, depth, radius), faces);
                continue;
            }

            // The cap vertices support shading behind the saved outline when the native cylinder is unavailable.
            if (lower.Concat(upper).Any(vertex => Project(vertex, direction) < planeDepth
                || farDepth is double far && Project(vertex, direction) > far)) continue;
            double left = lower.Min(vertex => Project(vertex, horizontal));
            double right = lower.Max(vertex => Project(vertex, horizontal));
            if (left >= right) continue;
            yield return (Shaft(left, right, bottom, top, Project(circle.Center, horizontal),
                Project(circle.Center, direction), circle.Radius * FeetToMillimetres), null);
        }

        static ProjectedSiteCylinder Shaft(double left, double right, double bottom, double top,
            double centerX, double depth, double radius) =>
            new([(left, bottom), (right, bottom), (right, top), (left, top)], centerX, depth, radius);
    }

    private static (double[] Center, double Radius)? NativeSiteCylinder(GeometryData geometry, GeoFace[] faces,
        double[] placedCenter, double placedRadius, double bottom, double top)
    {
        int meshId = faces[0].GeometryNode;
        if (geometry is not { MeshNodes: { } nodes, PlacedSymbolClipped: false, PlacedSymbolBox: false,
            UnresolvedSymbol: false, UntriangulatedFaces: 0 } || faces.Any(face => face.GeometryNode != meshId)
            || nodes.Where(node => node.Node == meshId && !node.Ghost).Take(2).ToArray() is not [var node]
            || node.Placement is { } transform && (transform.Length != 12
                || !ElementBuilder.IsRigidPlacement(transform) || Math.Abs(Math.Abs(transform[8]) - 1) > 1e-9)
            || node.Faces.Count != 4 || node.Faces.Count(face => face.SurfaceKind == SurfaceKind.Plane) != 2
            || node.Faces.Where(face => face.SurfaceKind == SurfaceKind.Cylinder).Select(face => face.Cylinder)
                .ToArray() is not [{ } first, { } second]) return null;

        if (!first.Outer || !second.Outer || first.ConeHalfAngle != 0 || second.ConeHalfAngle != 0
            || !(Math.Abs(first.Radius - placedRadius) <= 1e-7) || !(Math.Abs(first.Radius - second.Radius) <= 1e-9)
            || first.Origin.Length != 3 || first.Ref.Length != 3 || first.Axis.Length != 3
            || !(Math.Abs(Math.Abs(first.Axis[2]) - 1) <= 1e-9)
            || !first.Axis.SequenceEqual(second.Axis) || !first.Origin.SequenceEqual(second.Origin)
            || !first.Ref.SequenceEqual(second.Ref)
            || Math.Abs(first.HeightLo - second.HeightLo) > 1e-9 || Math.Abs(first.HeightHi - second.HeightHi) > 1e-9
            || Math.Abs(first.AngleHi - first.AngleLo - Math.PI) > 1e-9
            || Math.Abs(second.AngleHi - second.AngleLo - Math.PI) > 1e-9
            || Math.Abs(Math.Cos(first.AngleLo - second.AngleLo) + 1) > 1e-9) return null;

        var center = Place(first.Origin);
        double a = Place([first.Origin[0], first.Origin[1], first.Origin[2] + first.Axis[2] * first.HeightLo])[2];
        double b = Place([first.Origin[0], first.Origin[1], first.Origin[2] + first.Axis[2] * first.HeightHi])[2];
        if (!(Math.Abs(center[0] - placedCenter[0]) <= 1e-7 && Math.Abs(center[1] - placedCenter[1]) <= 1e-7
            && Math.Abs(Math.Min(a, b) - bottom) <= 1e-7 && Math.Abs(Math.Max(a, b) - top) <= 1e-7)) return null;
        return (center, first.Radius);

        double[] Place(double[] point) => node.Placement is { } placement
            ? ElementBuilder.TransformGeometryPoint(point, placement) : point;
    }
}
