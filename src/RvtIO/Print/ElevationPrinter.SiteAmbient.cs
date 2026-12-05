using RvtIO.Model;
using RvtIO.Parsing;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private const double SiteCylinderGray = 253 / 255d;

    internal sealed record ProjectedSiteCylinder(List<Point> Ring, double CenterX, double Depth, double Radius);

    private static IEnumerable<ProjectedSiteCylinder> ProjectSiteCylinders(GeometryData geometry,
        double[] horizontal, double[] vertical, double[] direction, double planeDepth, double? farDepth)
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

            // The solid supplies the silhouette. Reconstruct the smooth surface only for an intact shaft.
            if (lower.Concat(upper).Any(vertex => Project(vertex, direction) < planeDepth
                || farDepth is double far && Project(vertex, direction) > far)) continue;
            double left = lower.Min(vertex => Project(vertex, horizontal));
            double right = lower.Max(vertex => Project(vertex, horizontal));
            double bottom = Project(lower[0], vertical);
            double top = Project(upper[0], vertical);
            if (left >= right || bottom >= top) continue;
            yield return new([(left, bottom), (right, bottom), (right, top), (left, top)],
                Project(circle.Center, horizontal), Project(circle.Center, direction), circle.Radius * FeetToMillimetres);
        }
    }
}
