using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    /// <summary>
    /// The origin, the axis and the reference direction of a cylinder, copied once for all the patches of its surface; null for a
    /// surface that is not a cylinder. A model of pipes has millions of patches, and a face only reads these three.
    /// </summary>
    internal static double[][]? AnalyticCylinder(SurfaceRec surface) => surface.Kind == SurfKind.Cylinder
        ? [(double[])surface.O.Clone(), (double[])surface.Z.Clone(), (double[])surface.X.Clone()]
        : null;

    /// <summary>
    /// The surface of a face as a surface of revolution, to show its patches round; null for a surface that is not read as one:
    /// a plane, a ruled or Hermite surface, and a revolved profile that is not a line or a circle in the plane of the axis.
    /// </summary>
    internal static ExactSurface? ExactSurfaceOf(SurfaceRec surface, IReadOnlyDictionary<uint, ArcRec> curves)
    {
        if (surface.Kind == SurfKind.Cylinder) return ExactSurface.Cylinder(surface.O, surface.X, surface.Y, surface.Z, surface.R);
        if (surface.Kind == SurfKind.Cone) return ExactSurface.Cone(surface.O, surface.X, surface.Y, surface.Z, surface.R);
        if (surface.Kind != SurfKind.Rev || !curves.TryGetValue(surface.ProfileHandle, out var profile)
            || profile.HermiteNodes != null || profile.NurbControlPoints != null)
            return null;
        // The profile lies in the local xz plane of the surface (see TessellateRevolution).
        static bool InPlane(double[] v) => Math.Abs(v[1]) < 1e-9;
        double[] centre = profile.C, x = profile.X, y = profile.Y;
        if (!InPlane(centre) || !InPlane(x)) return null;
        if (profile.R == 0) return ExactSurface.RevolvedLine(surface.O, surface.X, surface.Y, surface.Z, centre[0], centre[2], x[0], x[2]);
        // A circle, not an ellipse: equal radii along unit axes square to each other.
        bool circle = (profile.RY == 0 || Math.Abs(Math.Abs(profile.RY) - Math.Abs(profile.R)) < 1e-9) && InPlane(y)
            && Math.Abs(x[0] * x[0] + x[2] * x[2] - 1) < 1e-8 && Math.Abs(y[0] * y[0] + y[2] * y[2] - 1) < 1e-8
            && Math.Abs(x[0] * y[0] + x[2] * y[2]) < 1e-8;
        return circle ? ExactSurface.RevolvedCircle(surface.O, surface.X, surface.Y, surface.Z, centre[0], centre[2], profile.R) : null;
    }

    /// <summary>
    /// One patch of a tessellated cylinder or cone; <paramref name="cylinder"/> is the result of <see cref="AnalyticCylinder"/>
    /// for the surface, shared by its patches.
    /// </summary>
    internal static GRepFace CylindricalPatchFace(SurfaceRec surface, double[][]? cylinder, List<double[]> vertices, double[] normal)
    {
        var face = new GRepFace
        {
            Vertices = vertices,
            Origin = vertices[0],
            XVector = normal,
            CurvedSurface = true,
        };
        if (cylinder != null)
        {
            face.AnalyticCylinderOrigin = cylinder[0];
            face.AnalyticCylinderAxis = cylinder[1];
            face.AnalyticCylinderReferenceDirection = cylinder[2];
            face.AnalyticCylinderRadius = Math.Abs(surface.R);
        }
        return face;
    }
}
