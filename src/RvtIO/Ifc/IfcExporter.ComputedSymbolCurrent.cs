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
            solids.Add(new GeoBrepSolid { FaceIndices = solid.FaceIndices.Select(index => index + faceOffset).ToList(), IsClosed = solid.IsClosed, NodeState = solid.NodeState });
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
    /// it with. A solid of <paramref name="light"/> is left out only when it is a placed copy of a solid of a mapped Light Source:
    /// once the symbol's points are moved by the transform, the faces of the two pair off one to one, each pair with the same
    /// outer loop and the same holes (owned by that face). Two loops are the same when they pass through the same points in the
    /// same cyclic order, from any start and in either direction, each point within one step of the precision the points are
    /// written with. A face with no outer loop, or a point that is not three finite numbers, confirms nothing, and its solid is
    /// kept. Faces of no solid are kept. Returns <paramref name="light"/> itself when nothing is left out, and null when nothing
    /// is left.</summary>
    internal static GeometryData? LightSourceBesideMappedBody(
        GeometryData light, IEnumerable<(GeometryData? SymbolLight, PlacementMatrix Transform)> mapped)
    {
        var placed = new List<List<FaceLoops>>();
        foreach (var (symbolLight, transform) in mapped)
        {
            if (symbolLight is not { Faces.Count: > 0 } || transform is not { Length: >= 12 }) continue;
            foreach (var solid in symbolLight.BrepSolids ?? [])
                if (SolidFaceLoops(symbolLight, solid.FaceIndices, transform) is { } loops) placed.Add(loops);
        }
        var solids = light.BrepSolids ?? [];
        if (placed.Count == 0 || solids.Count == 0) return light;

        bool IsCopy(GeoBrepSolid solid) =>
            SolidFaceLoops(light, solid.FaceIndices, null) is { } faces && placed.Any(copy => SameFaces(faces, copy));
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
            NodeState = solid.NodeState,
        }).ToList();
        result.BoundingBox = bounds[0] <= bounds[3] ? bounds : null;
        return result;
    }

    private static IEnumerable<double[]> FaceVertices(GeoFace face) =>
        (face.OuterVertices ?? []).Concat((face.InnerVertices ?? []).SelectMany(loop => loop)).Where(point => point.Length >= 3);

    /// <summary>The outer loop of a face and its holes, in feet.</summary>
    private readonly record struct FaceLoops(List<double[]> Outer, List<List<double[]>> Holes);

    /// <summary>The loops of the faces <paramref name="faceIndices"/> of <paramref name="geometry"/>, each face with its own holes,
    /// moved by <paramref name="transform"/> (row-major, as <see cref="GeoInstance.Transform"/>; null: not moved). Null when an
    /// index is out of range, a face has no outer loop or a point is not three finite numbers.</summary>
    private static List<FaceLoops>? SolidFaceLoops(GeometryData geometry, IReadOnlyList<int> faceIndices, PlacementMatrix? transform)
    {
        List<double[]>? Moved(List<double[]> loop)
        {
            var moved = new List<double[]>(loop.Count);
            foreach (var p in loop)
            {
                if (p.Length < 3 || !double.IsFinite(p[0]) || !double.IsFinite(p[1]) || !double.IsFinite(p[2])) return null;
                moved.Add(transform == null ? p :
                [
                    transform[9] + p[0] * transform[0] + p[1] * transform[1] + p[2] * transform[2],
                    transform[10] + p[0] * transform[3] + p[1] * transform[4] + p[2] * transform[5],
                    transform[11] + p[0] * transform[6] + p[1] * transform[7] + p[2] * transform[8],
                ]);
            }
            return moved;
        }
        var faces = new List<FaceLoops>(faceIndices.Count);
        foreach (int index in faceIndices)
        {
            if ((uint)index >= (uint)geometry.Faces.Count) return null;
            var face = geometry.Faces[index];
            if (face.OuterVertices is not { Count: > 0 } outer || Moved(outer) is not { } movedOuter) return null;
            var holes = new List<List<double[]>>();
            foreach (var hole in face.InnerVertices ?? [])
            {
                if (Moved(hole) is not { } movedHole) return null;
                holes.Add(movedHole);
            }
            faces.Add(new FaceLoops(movedOuter, holes));
        }
        return faces;
    }

    /// <summary>Whether the faces of <paramref name="a"/> and <paramref name="b"/> pair off one to one, each pair the same face (see
    /// <see cref="LightSourceBesideMappedBody"/>).</summary>
    private static bool SameFaces(List<FaceLoops> a, List<FaceLoops> b) =>
        a.Count == b.Count && PairOff(a, b, (x, y) => SameLoop(x.Outer, y.Outer) && PairOff(x.Holes, y.Holes, SameLoop));

    private static bool PairOff<T>(List<T> a, List<T> b, Func<T, T, bool> same)
    {
        if (a.Count != b.Count) return false;
        var used = new bool[b.Count];
        foreach (var item in a)
        {
            int match = -1;
            for (int j = 0; j < b.Count && match < 0; j++)
                if (!used[j] && same(item, b[j])) match = j;
            if (match < 0) return false;
            used[match] = true;
        }
        return true;
    }

    /// <summary>Whether two loops pass through the same points in the same cyclic order, from any start and in either direction,
    /// each point within one step of IFC precision.</summary>
    private static bool SameLoop(List<double[]> a, List<double[]> b)
    {
        int n = a.Count;
        if (n != b.Count) return false;
        for (int start = 0; start < n; start++)
            for (int step = 1; step >= -1; step -= 2)
            {
                bool same = true;
                for (int i = 0; i < n && same; i++)
                {
                    var p = a[i];
                    var q = b[((start + step * i) % n + n) % n];
                    same = Math.Abs(p[0] - q[0]) * FeetToMetres <= IfcGeometryPrecisionMetres
                        && Math.Abs(p[1] - q[1]) * FeetToMetres <= IfcGeometryPrecisionMetres
                        && Math.Abs(p[2] - q[2]) * FeetToMetres <= IfcGeometryPrecisionMetres;
                }
                if (same) return true;
            }
        return n == 0;
    }
}
