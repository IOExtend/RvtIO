using RvtIO.Geometry;
using RvtIO.Model;
using static RvtIO.Geometry.FacetedShell;

namespace RvtIO.Ifc;

public partial class IfcExporter
{
    /// <summary>A closed shell the faceted writer found: the faces of <c>GeometryData.Faces</c> it comes from, its oriented faces, the
    /// faces it uses up and the face of <c>GeometryData.Faces</c> each oriented face was made of (null when that is not one to one).
    /// <c>NodeState</c> is that of the solid it comes from (<c>GeoBrepSolid.NodeState</c>).</summary>
    internal sealed record ClosedComponentCurrent(List<int> SourceIndices, List<GeoFace> OrientedFaces, List<int> ConsumedIndices,
        List<int>? OrientedSources, sbyte? NodeState = null);

    /// <summary>An oriented face with the serialized Face it is a region of (0 and null when it is not known to be one).</summary>
    private sealed record PreparedFaceCurrent(GeoFace Face, uint SourceFace, IReadOnlyList<List<double[]>>? SourceLoops);

    /// <summary>
    /// The bounds of the IfcFaces the current profile writes for one serialized Face of a planar solid: one IfcFace per
    /// connected region of the loops, in the order of the regions of <paramref name="regions"/>. IFC takes every inner
    /// bound for a hole of the outer one, so the outer loop of another region cannot be a bound of the same IfcFace. The
    /// loops are grouped by containment rather than by <paramref name="regions"/>: a loop that touches its outline is a
    /// hole of it. The bounds of a region keep the order the file lists its loops in; a hole winds against its outer
    /// loop. Null when the rings are not the loops of the Face.
    /// </summary>
    internal static List<List<(List<double[]> Ring, bool IsOuter)>>? FaceBoundsCurrent(
        IReadOnlyList<GeoFace> regions, IReadOnlyList<IReadOnlyList<double[]>> sourceLoops)
    {
        if (regions.Count == 0 || sourceLoops.Count == 0 || regions.Any(region => region.OuterVertices is not { Count: >= 3 }))
            return null;

        var rings = new List<List<double[]>>();
        foreach (var region in regions)
        {
            rings.Add(region.OuterVertices!);
            foreach (var hole in region.InnerVertices ?? [])
            {
                if (hole.Count < 3) return null;
                rings.Add(hole);
            }
        }
        if (rings.Count != sourceLoops.Count) return null;

        // each ring is a cleaned copy of exactly one serialized loop: the loop that shares most of its vertices
        var loopKeys = sourceLoops.Select(loop => loop.Select(point => IfcPrecisionKeyFeet(point)).ToHashSet()).ToList();
        var ordered = new int[sourceLoops.Count];
        Array.Fill(ordered, -1);
        for (int ringIndex = 0; ringIndex < rings.Count; ringIndex++)
        {
            var keys = rings[ringIndex].Select(point => IfcPrecisionKeyFeet(point)).ToList();
            int best = -1, bestShared = 0;
            for (int index = 0; index < loopKeys.Count; index++)
            {
                int shared = keys.Count(key => loopKeys[index].Contains(key));
                if (shared > bestShared) { best = index; bestShared = shared; }
            }
            if (best < 0 || bestShared * 2 < keys.Count || ordered[best] >= 0) return null;
            ordered[best] = ringIndex;
        }

        var grouped = GeometryValidation.CoplanarRegions(rings);
        var faces = grouped.Select(_ => new List<(List<double[]> Ring, bool IsOuter)>()).ToList();
        var faceOf = new int[rings.Count];
        var outerRing = new bool[rings.Count];
        for (int face = 0; face < grouped.Count; face++)
        {
            var (outer, holes) = grouped[face];
            faceOf[outer] = face;
            outerRing[outer] = true;
            var outerNormal = Newell(rings[outer]);
            foreach (int hole in holes)
            {
                faceOf[hole] = face;
                var holeNormal = Newell(rings[hole]);
                if (outerNormal[0] * holeNormal[0] + outerNormal[1] * holeNormal[1] + outerNormal[2] * holeNormal[2] > 0)
                    rings[hole] = rings[hole].AsEnumerable().Reverse().ToList();
            }
        }
        foreach (int ringIndex in ordered)
            faces[faceOf[ringIndex]].Add((rings[ringIndex], outerRing[ringIndex]));
        return faces;

        static double[] Newell(IReadOnlyList<double[]> ring)
        {
            double x = 0, y = 0, z = 0;
            for (int index = 0; index < ring.Count; index++)
            {
                var a = ring[index];
                var b = ring[(index + 1) % ring.Count];
                x += (a[1] - b[1]) * (a[2] + b[2]);
                y += (a[2] - b[2]) * (a[0] + b[0]);
                z += (a[0] - b[0]) * (a[1] + b[1]);
            }
            return [x, y, z];
        }
    }
}
