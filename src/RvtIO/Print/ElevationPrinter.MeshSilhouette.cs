using RvtIO.Geometry.Meshing;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private readonly record struct SmoothSurface(int ElementId, int Node, int Marker, double Radius,
        double X, double Y, double Z, double AxisX, double AxisY, double AxisZ);

    /// <summary>The curved surfaces of an element by the node and the marker its facets carry. The native faces of one
    /// cylinder (its two halves) are one surface; any other curved face stands for itself.</summary>
    private static Dictionary<(int Node, uint Marker), SmoothSurface>? SmoothSurfaces(int elementId, GeometryData geometry)
    {
        if (geometry.MeshNodes is not { Count: > 0 } nodes) return null;
        var surfaces = new Dictionary<(int Node, uint Marker), SmoothSurface>();
        foreach (var node in nodes)
            foreach (var face in node.Faces)
                if (face.SurfaceKind != SurfaceKind.Plane)
                    surfaces[(node.Node, (uint)face.Marker)] = face.Cylinder is { } cylinder
                        ? new(elementId, node.Node, 0, cylinder.Radius, cylinder.Origin[0], cylinder.Origin[1],
                            cylinder.Origin[2], cylinder.Axis[0], cylinder.Axis[1], cylinder.Axis[2])
                        : new(elementId, node.Node, face.Marker, 0, 0, 0, 0, 0, 0, 0);
        return surfaces;
    }

    private static List<CollectedEdge>? ProjectSectionMeshSilhouette(GeometryData geometry,
        double[] horizontal, double[] vertical, double[] direction, double planeDepth, int elementId, int category,
        bool multipleRevolvedNodes, bool cylindricalFurniture)
    {
        if (geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0, MeshNodes: { Count: > 0 } nodes }
            || !cylindricalFurniture && geometry.BrepSolids.Count < 2
            || geometry.BrepSolids.Any(solid => !solid.IsClosed)
            || nodes.Any(node => node.Ghost || node.Faces.Any(face =>
                face.SurfaceKind is not (SurfaceKind.Plane or SurfaceKind.Cylinder or SurfaceKind.Revolved)))
            || !cylindricalFurniture && (multipleRevolvedNodes
                ? nodes.Count < 2 || nodes.Any(node => !node.Faces.Any(face => face.SurfaceKind == SurfaceKind.Revolved))
                : nodes.Count != 1))
            return null;

        var curvedKind = cylindricalFurniture ? SurfaceKind.Cylinder : SurfaceKind.Revolved;
        var curvedMarkers = nodes.SelectMany(node => node.Faces.Where(face => face.SurfaceKind == curvedKind)
            .Select(face => (node.Node, (uint)face.Marker))).ToHashSet();
        if (!geometry.Faces.Any(face => !face.PlaneSurface
                && curvedMarkers.Contains((face.GeometryNode, face.MeshMarker))))
            return null;

        return ProjectSolidOutline(geometry, horizontal, vertical, direction, planeDepth, null, elementId, category,
            allowEdgeOnOpenings: cylindricalFurniture, allowUnassignedEdgeOnFaces: multipleRevolvedNodes);
    }

    private static List<CollectedEdge>? ProjectFixtureSilhouette(RvtDocument document, Element element,
        GeometryData geometry, double[] horizontal, double[] vertical, double[] direction, double planeDepth,
        double? farDepth, IReadOnlySet<int>? hiddenCategories)
    {
        if (geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0, MeshNodes: { Count: > 0 } nodes }
            || geometry.BrepSolids.Any(solid => !solid.IsClosed)
            || nodes.Any(node => node.Ghost || node.Faces.Any(face =>
                face.SurfaceKind is not (SurfaceKind.Plane or SurfaceKind.Cylinder)))
            || !nodes.Any(node => node.Faces.Any(face => face.SurfaceKind == SurfaceKind.Cylinder))
            || geometry.Faces.Any(face => MeshHiddenInView(document, face, hiddenCategories)))
            return null;

        return ProjectSolidOutline(geometry, horizontal, vertical, direction, planeDepth, farDepth,
            element.Id, element.CategoryId!.Value, allowEdgeOnOpenings: false, allowUnassignedEdgeOnFaces: false);
    }

    private static List<CollectedEdge>? ProjectSolidOutline(GeometryData geometry, double[] horizontal, double[] vertical,
        double[] direction, double planeDepth, double? farDepth, int elementId, int category,
        bool allowEdgeOnOpenings, bool allowUnassignedEdgeOnFaces)
    {
        var assigned = geometry.BrepSolids!.SelectMany(solid => solid.FaceIndices).ToHashSet();
        if ((!allowUnassignedEdgeOnFaces && assigned.Count != geometry.Faces.Count)
            || assigned.Any(index => (uint)index >= geometry.Faces.Count))
            return null;

        var rings = new List<List<(double X, double Y)>>();
        var depths = new List<double[]>();
        for (int i = 0; i < geometry.Faces.Count; i++)
        {
            var face = geometry.Faces[i];
            bool hasOpenings = face.InnerVertices is { Count: > 0 } || face.InnerLoops is { Count: > 0 };
            if (face.CurvedSurface || !allowEdgeOnOpenings && hasOpenings
                || face.OuterVertices is not { Count: >= 3 } vertices
                || vertices.Any(point => point.Length != 3 || !point.All(double.IsFinite)))
                return null;

            var vertexDepths = vertices.Select(point => Project(point, direction)).ToArray();
            if (vertexDepths.Any(depth => depth <= planeDepth + 1e-6 || depth > farDepth)) return null;
            var ring = vertices.Select(point => (Project(point, horizontal), Project(point, vertical))).ToList();
            double area = PlanPrinter.SignedArea(ring);
            if (Math.Abs(area) < 1e-6) continue;
            // Unassigned display faces may be edge-on in this view. A visible open face uses the fallback.
            if (hasOpenings || !assigned.Contains(i)) return null;
            if (area < 0)
            {
                ring.Reverse();
                Array.Reverse(vertexDepths);
            }
            rings.Add(ring);
            depths.Add(vertexDepths);
        }

        var strokes = new List<CollectedEdge>();
        foreach (var edge in OutlineJoinedRings(rings, category, coverOppositeEdges: true, retainSource: true))
        {
            var (ringIndex, first) = edge.SourceRingEdge!.Value;
            var ring = rings[ringIndex];
            int second = (first + 1) % ring.Count;
            var a = ring[first];
            var b = ring[second];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            double DepthAt(double x, double y) => depths[ringIndex][first]
                + (depths[ringIndex][second] - depths[ringIndex][first])
                    * ((x - a.X) * dx + (y - a.Y) * dy) / lengthSquared;
            double start = DepthAt(edge.X1, edge.Y1), end = DepthAt(edge.X2, edge.Y2);
            double mid = (start + end) / 2;
            strokes.Add(edge with
            {
                Depth = mid, MidDepth = mid, NearDepth = Math.Min(start, end),
                SourceRingEdge = null, SilhouetteOwnerId = elementId,
            });
        }
        return strokes.Count > 0 ? strokes : null;
    }
}
