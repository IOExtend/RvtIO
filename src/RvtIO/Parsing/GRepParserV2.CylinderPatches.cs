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
