using RvtIO.Geometry;
using RvtIO.Model;
using static RvtIO.Geometry.FacetedShell;

namespace RvtIO.Ifc;

public partial class IfcExporter
{
    /// <summary>A closed shell the faceted writer found: the faces of <c>GeometryData.Faces</c> it comes from, its oriented faces, the
    /// faces it uses up and the face of <c>GeometryData.Faces</c> each oriented face was made of (null when that is not one to one).</summary>
    internal sealed record ClosedComponentCurrent(List<int> SourceIndices, List<GeoFace> OrientedFaces, List<int> ConsumedIndices,
        List<int>? OrientedSources);

    /// <summary>An oriented face with the serialized Face it is a region of (0 and null when it is not known to be one).</summary>
    private sealed record PreparedFaceCurrent(GeoFace Face, uint SourceFace, IReadOnlyList<List<double[]>>? SourceLoops);

    /// <summary>
    /// The bounds of the IfcFaces the current profile writes for one serialized Face of a planar solid: one IfcFace per
    /// connected region, in the order of <paramref name="regions"/>. IFC takes every inner bound for a hole of the outer one, so
    /// the outer loop of another region cannot be a bound of the same IfcFace. The bounds of a region keep the order the file
    /// lists its loops in and the winding the shell gave the region. Null when the rings are not the loops of the Face.
    /// </summary>
    internal static List<List<(List<double[]> Ring, bool IsOuter)>>? FaceBoundsCurrent(
        IReadOnlyList<GeoFace> regions, IReadOnlyList<IReadOnlyList<double[]>> sourceLoops)
    {
        if (regions.Count == 0 || sourceLoops.Count == 0 || regions.Any(region => region.OuterVertices is not { Count: >= 3 }))
            return null;

        var rings = new List<(int Region, List<double[]> Ring, bool IsOuter)>();
        for (int region = 0; region < regions.Count; region++)
        {
            rings.Add((region, regions[region].OuterVertices!, true));
            foreach (var hole in regions[region].InnerVertices ?? [])
            {
                if (hole.Count < 3) return null;
                rings.Add((region, hole, false));
            }
        }
        if (rings.Count != sourceLoops.Count) return null;

        // each ring is a cleaned copy of exactly one serialized loop: the loop that shares most of its vertices
        var loopKeys = sourceLoops.Select(loop => loop.Select(point => IfcPrecisionKeyFeet(point)).ToHashSet()).ToList();
        var ordered = new (int Region, List<double[]> Ring, bool IsOuter)?[sourceLoops.Count];
        foreach (var ring in rings)
        {
            var keys = ring.Ring.Select(point => IfcPrecisionKeyFeet(point)).ToList();
            int best = -1, bestShared = 0;
            for (int index = 0; index < loopKeys.Count; index++)
            {
                int shared = keys.Count(key => loopKeys[index].Contains(key));
                if (shared > bestShared) { best = index; bestShared = shared; }
            }
            if (best < 0 || bestShared * 2 < keys.Count || ordered[best] != null) return null;
            ordered[best] = ring;
        }

        var faces = regions.Select(_ => new List<(List<double[]> Ring, bool IsOuter)>()).ToList();
        foreach (var ring in ordered) faces[ring!.Value.Region].Add((ring.Value.Ring, ring.Value.IsOuter));
        return faces;
    }
}
