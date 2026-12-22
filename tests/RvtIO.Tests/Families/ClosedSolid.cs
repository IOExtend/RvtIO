using RvtIO.Meshes;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>Whether what is drawn of a solid is closed, and its volume: the faces are cut into triangles as they are drawn, every
/// side of a triangle must be a side of another one run the other way, and the volume is signed by the way the triangles wind,
/// so a solid whose faces look out of it has its own volume and one with a face that looks into it has none.</summary>
internal static class ClosedSolid
{
    public static double Volume(IReadOnlyList<GeoFace> faces)
    {
        var (meshes, failed) = ElementMeshes.Triangulate(faces, _ => 0);
        Assert.Equal(0, failed);
        return Volume(meshes);
    }

    public static double Volume(IEnumerable<TriangleMesh> meshes, double grid = 1e-9)
    {
        var sides = new Dictionary<((long, long, long) From, (long, long, long) To), int>();
        double volume = 0;
        foreach (var mesh in meshes)
        {
            var p = mesh.Positions;
            (long, long, long) Key(int vertex) =>
                ((long)Math.Round(p[vertex * 3] / grid), (long)Math.Round(p[vertex * 3 + 1] / grid), (long)Math.Round(p[vertex * 3 + 2] / grid));
            for (int t = 0; t < mesh.Indices.Length; t += 3)
            {
                int i = mesh.Indices[t] * 3, j = mesh.Indices[t + 1] * 3, k = mesh.Indices[t + 2] * 3;
                volume += (p[i] * (p[j + 1] * p[k + 2] - p[j + 2] * p[k + 1]) - p[i + 1] * (p[j] * p[k + 2] - p[j + 2] * p[k])
                    + p[i + 2] * (p[j] * p[k + 1] - p[j + 1] * p[k])) / 6;
                for (int c = 0; c < 3; c++)
                {
                    var side = (Key(mesh.Indices[t + c]), Key(mesh.Indices[t + (c + 1) % 3]));
                    if (side.Item1 == side.Item2) continue;
                    sides[side] = sides.GetValueOrDefault(side) + 1;
                }
            }
        }
        var open = sides.Where(side => sides.GetValueOrDefault((side.Key.To, side.Key.From)) != side.Value).ToList();
        Assert.True(open.Count == 0, $"{open.Count} sides of triangles are not run back by another triangle");
        return volume;
    }
}
