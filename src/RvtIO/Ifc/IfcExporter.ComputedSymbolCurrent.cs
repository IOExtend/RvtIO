using RvtIO.Model;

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
}
