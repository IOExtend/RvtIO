using RvtIO.Model;
using static RvtIO.Geometry.FacetedShell;

namespace RvtIO.Ifc;

public partial class IfcExporter
{
    /// <summary>
    /// Gives each instance that has one (<see cref="Element.SerializedComputedSymbolGeometry"/>) the geometry of its computed
    /// symbol and returns what to put back after the export.
    /// </summary>
    internal static List<(Element Element, GeometryData? Original)> UseComputedSymbolGeometryCurrent(IEnumerable<Element> elements)
    {
        var swapped = new List<(Element, GeometryData?)>();
        foreach (var element in elements)
        {
            if (element.SerializedComputedSymbolGeometry is not { } geometry) continue;
            swapped.Add((element, element.Geometry));
            element.Geometry = geometry;
        }
        return swapped;
    }

    /// <summary>
    /// Gives each element that has one (<see cref="Element.LightSourceGeometry"/>) its full geometry with the solids of its Light
    /// Source appended, and returns what to put back after the export: Revit's exporter writes them as part of the body of a
    /// lighting fixture. The geometry is a copy of the element's own, nested symbols and every flag included. An element that
    /// took the geometry of its computed symbol keeps it.
    /// </summary>
    internal static List<(Element Element, GeometryData? Original)> UseLightSourceGeometryCurrent(IEnumerable<Element> elements)
    {
        var swapped = new List<(Element, GeometryData?)>();
        foreach (var element in elements)
        {
            if (element.LightSourceGeometry is not { Faces.Count: > 0 } light || element.SerializedComputedSymbolGeometry != null) continue;
            var withLight = WithLightSource(element.Geometry, light);
            swapped.Add((element, element.Geometry));
            element.Geometry = withLight;
        }
        return swapped;
    }

    /// <summary>A copy of <paramref name="own"/> (null: none) with the faces and closed solids of <paramref name="light"/> after
    /// its own. Neither argument is changed: the light faces are copied, and their Geometry nodes numbered after every node of
    /// the copy (those of nested symbols included).</summary>
    internal static GeometryData WithLightSource(GeometryData? own, GeometryData light)
    {
        var result = own?.ShallowCopy() ?? new GeometryData();
        var faces = new List<GeoFace>(result.Faces);
        int faceOffset = faces.Count;
        int nodeOffset = 0;
        foreach (var face in faces) nodeOffset = Math.Max(nodeOffset, Math.Abs(face.GeometryNode));
        foreach (var node in result.MeshNodes ?? []) nodeOffset = Math.Max(nodeOffset, Math.Abs(node.Node));
        foreach (var measure in result.NodeMeasures ?? []) nodeOffset = Math.Max(nodeOffset, Math.Abs(measure.Node));
        foreach (var ghost in result.GhostNodes ?? []) nodeOffset = Math.Max(nodeOffset, Math.Abs(ghost.Node));
        foreach (var face in light.Faces)
        {
            var copy = face.Copy();
            copy.GeometryNode += Math.Sign(copy.GeometryNode) * nodeOffset;
            faces.Add(copy);
        }
        result.Faces = faces;
        var solids = new List<GeoBrepSolid>(result.BrepSolids ?? []);
        foreach (var solid in light.BrepSolids ?? [])
            solids.Add(new GeoBrepSolid { FaceIndices = solid.FaceIndices.Select(index => index + faceOffset).ToList(), IsClosed = solid.IsClosed });
        result.BrepSolids = solids;
        if (light.BoundingBox is { Length: 6 } box)
            result.BoundingBox = result.BoundingBox is { Length: 6 } own6
                ? [Math.Min(own6[0], box[0]), Math.Min(own6[1], box[1]), Math.Min(own6[2], box[2]),
                    Math.Max(own6[3], box[3]), Math.Max(own6[4], box[4]), Math.Max(own6[5], box[5])]
                : own == null ? (double[])box.Clone() : result.BoundingBox;
        return result;
    }

    /// <summary>The Light Source of an instance whose body is the maps of its symbols, without the solids that the maps hold already.
    /// <paramref name="mapped"/> gives, for each mapped symbol, its Light Source (null: none) and the transform the instance places
    /// it with. A solid of <paramref name="light"/> is left out when it is a placed copy of a solid of a mapped Light Source: as
    /// many faces, and the same vertices once the symbol's are moved by the transform, each within one step of the precision
    /// the points are written with. Faces of no solid are kept. Returns <paramref name="light"/> itself when nothing is left out,
    /// and null when nothing is left.</summary>
    internal static GeometryData? LightSourceBesideMappedBody(
        GeometryData light, IEnumerable<(GeometryData? SymbolLight, double[] Transform)> mapped)
    {
        var placed = new List<(int FaceCount, HashSet<(long X, long Y, long Z)> Keys)>();
        foreach (var (symbolLight, transform) in mapped)
        {
            if (symbolLight is not { Faces.Count: > 0 } || transform is not { Length: >= 12 }) continue;
            foreach (var solid in symbolLight.BrepSolids ?? [])
                placed.Add((solid.FaceIndices.Count, SolidVertexKeys(symbolLight, solid.FaceIndices, transform)));
        }
        var solids = light.BrepSolids ?? [];
        if (placed.Count == 0 || solids.Count == 0) return light;

        static bool Near(HashSet<(long X, long Y, long Z)> keys, (long X, long Y, long Z) key)
        {
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    for (long dz = -1; dz <= 1; dz++)
                        if (keys.Contains((key.X + dx, key.Y + dy, key.Z + dz))) return true;
            return false;
        }
        bool IsCopy(GeoBrepSolid solid)
        {
            var keys = SolidVertexKeys(light, solid.FaceIndices, null);
            return placed.Any(copy => copy.FaceCount == solid.FaceIndices.Count && copy.Keys.Count == keys.Count
                && keys.All(key => Near(copy.Keys, key)) && copy.Keys.All(key => Near(keys, key)));
        }
        var kept = solids.Where(solid => !IsCopy(solid)).ToList();
        if (kept.Count == solids.Count) return light;

        var inSolid = new HashSet<int>(solids.SelectMany(solid => solid.FaceIndices));
        var keep = new SortedSet<int>(kept.SelectMany(solid => solid.FaceIndices).Where(index => (uint)index < (uint)light.Faces.Count));
        for (int index = 0; index < light.Faces.Count; index++)
            if (!inSolid.Contains(index)) keep.Add(index);
        if (keep.Count == 0) return null;

        var newIndex = new Dictionary<int, int>();
        var faces = new List<GeoFace>(keep.Count);
        foreach (int index in keep)
        {
            newIndex[index] = faces.Count;
            faces.Add(light.Faces[index]);
        }
        double[] bounds = [double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue];
        foreach (var point in faces.SelectMany(FaceVertices))
            for (int axis = 0; axis < 3; axis++)
            {
                bounds[axis] = Math.Min(bounds[axis], point[axis]);
                bounds[axis + 3] = Math.Max(bounds[axis + 3], point[axis]);
            }
        var result = light.ShallowCopy();
        result.Faces = faces;
        result.BrepSolids = kept.Select(solid => new GeoBrepSolid
        {
            FaceIndices = solid.FaceIndices.Where(newIndex.ContainsKey).Select(index => newIndex[index]).ToList(),
            IsClosed = solid.IsClosed,
        }).ToList();
        result.BoundingBox = bounds[0] <= bounds[3] ? bounds : null;
        return result;
    }

    private static IEnumerable<double[]> FaceVertices(GeoFace face) =>
        (face.OuterVertices ?? []).Concat((face.InnerVertices ?? []).SelectMany(loop => loop)).Where(point => point.Length >= 3);

    /// <summary>The vertices of the faces <paramref name="faceIndices"/> of <paramref name="geometry"/>, moved by
    /// <paramref name="transform"/> (row-major, as <see cref="GeoInstance.Transform"/>; null: not moved), at IFC precision.</summary>
    private static HashSet<(long X, long Y, long Z)> SolidVertexKeys(GeometryData geometry, IEnumerable<int> faceIndices, double[]? transform)
    {
        var keys = new HashSet<(long X, long Y, long Z)>();
        foreach (int index in faceIndices)
        {
            if ((uint)index >= (uint)geometry.Faces.Count) continue;
            foreach (var p in FaceVertices(geometry.Faces[index]))
                keys.Add(IfcPrecisionKeyFeet(transform == null ? p :
                [
                    transform[9] + p[0] * transform[0] + p[1] * transform[1] + p[2] * transform[2],
                    transform[10] + p[0] * transform[3] + p[1] * transform[4] + p[2] * transform[5],
                    transform[11] + p[0] * transform[6] + p[1] * transform[7] + p[2] * transform[8],
                ]));
        }
        return keys;
    }
}
