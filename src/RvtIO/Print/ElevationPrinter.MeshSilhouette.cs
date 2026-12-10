using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal readonly record struct SmoothSurface(int ElementId, int Node, int Marker, double Radius,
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
                        ? new(elementId, node.Node, 0, Settle(cylinder.Radius), Settle(cylinder.Origin[0]),
                            Settle(cylinder.Origin[1]), Settle(cylinder.Origin[2]), Settle(cylinder.Axis[0]),
                            Settle(cylinder.Axis[1]), Settle(cylinder.Axis[2]))
                        : new(elementId, node.Node, face.Marker, 0, 0, 0, 0, 0, 0, 0);
        return surfaces;

        // The two halves of a cylinder come out of the file with parameters that differ in the last bit.
        static double Settle(double value) => Math.Round(value, 9);
    }

    /// <summary>The nodes and markers of the facets of an element's surfaces of revolution.</summary>
    private static HashSet<(int Node, uint Marker)>? RevolvedMarkers(GeometryData geometry) =>
        geometry.MeshNodes?.SelectMany(node => node.Faces.Where(face => face.SurfaceKind == SurfaceKind.Revolved)
            .Select(face => (node.Node, (uint)face.Marker))).ToHashSet() is { Count: > 0 } markers ? markers : null;

    /// <summary>The outline on the page of facets, each given with the depths of its corners and with which of its sides
    /// ink; side i leaves corner i. Every stroke takes the depth of the facet edge it follows.</summary>
    private static IEnumerable<CollectedEdge> FacetOutline(
        List<(List<(double X, double Y)> Ring, double[] Depths, bool[] Sides)> facets, int category)
    {
        // A facet seen edge-on has no area on the grid the outline is joined on, and would cancel the side it lies along.
        var turned = facets.Where(facet => PlanPrinter.SignedArea(
                facet.Ring.Select(point => (Math.Round(point.X * 10), Math.Round(point.Y * 10))).ToList()) != 0)
            .Select(facet => PlanPrinter.SignedArea(facet.Ring) < 0
                // Read backwards, side i is the side that left corner count - 2 - i.
                ? (Ring: Enumerable.Reverse(facet.Ring).ToList(), Depths: Enumerable.Reverse(facet.Depths).ToArray(),
                    Sides: facet.Sides.Select((_, i) => facet.Sides[(2 * facet.Sides.Length - 2 - i) % facet.Sides.Length])
                        .ToArray())
                : facet).ToList();
        if (turned.Count == 0) yield break;
        foreach (var edge in OutlineJoinedRings(turned.Select(facet => facet.Ring).ToList(), category,
            coverOppositeEdges: true, retainSource: true))
        {
            var (index, first) = edge.SourceRingEdge!.Value;
            var (ring, depths, sides) = turned[index];
            if (!sides[first]) continue;
            int second = (first + 1) % ring.Count;
            var (a, b) = (ring[first], ring[second]);
            double from = depths[first], to = depths[second], dx = b.X - a.X, dy = b.Y - a.Y;
            double slope = (to - from) / (dx * dx + dy * dy);
            var along = new FaceDepth(slope * dx, slope * dy, from - slope * (dx * a.X + dy * a.Y),
                Math.Min(from, to), Math.Max(from, to));
            double start = along.At(edge.X1, edge.Y1), end = along.At(edge.X2, edge.Y2), middle = (start + end) / 2;
            yield return edge with
            {
                Depth = middle, MidDepth = middle, NearDepth = Math.Min(start, end), EdgeDepth = along,
                SourceRingEdge = null,
            };
        }
    }

    /// <summary>The marker of the smooth surface a facet belongs to: the mesh marker of a placed facet, the source face of a
    /// cylinder patch that the file keeps without a mesh marker.</summary>
    private static uint SmoothMarker(GeoFace face) =>
        face.MeshMarker == 0 && face is { CurvedSurface: true, PlaneSurface: false, AnalyticCylinderRadius: > 0 }
            ? face.SourceFace : face.MeshMarker;

    /// <summary>The edges of the cylinder facets to stroke: every edge but the joints between facets that face the same way.
    /// <paramref name="closedOnly"/> keeps the cylinders that go all the way round.</summary>
    internal static Dictionary<GeoFace, bool[]>? CylinderOutlineEdges(int elementId, GeometryData geometry, double[] direction,
        bool closedOnly = false)
    {
        if (SmoothSurfaces(elementId, geometry) is not { Count: > 0 } surfaces) return null;
        // The sides of a fillet or of another part of a cylinder are the edges of the faces next to it.
        var closed = !closedOnly ? null : geometry.MeshNodes!.SelectMany(node => node.Faces
                .Where(face => face.Cylinder != null && surfaces.ContainsKey((node.Node, (uint)face.Marker)))
                .Select(face => (Surface: surfaces[(node.Node, (uint)face.Marker)],
                    Angle: face.Cylinder!.AngleHi - face.Cylinder.AngleLo)))
            .GroupBy(face => face.Surface, face => face.Angle)
            .Where(angles => angles.Sum() >= 2 * Math.PI - 1e-6).Select(angles => angles.Key).ToHashSet();
        var facets = geometry.Faces.Where(face => !face.PlaneSurface && face.OuterVertices is { Count: >= 3 }
            && surfaces.TryGetValue((face.GeometryNode, SmoothMarker(face)), out var surface) && surface.Radius > 0
            && closed?.Contains(surface) != false).ToArray();
        if (facets.Length == 0) return null;
        var flags = CylinderFacetEdges(facets, surfaces, direction);
        foreach (var face in facets)
            if (!flags.ContainsKey(face)) flags.Add(face, Enumerable.Repeat(true, face.OuterVertices!.Count).ToArray());
        return flags;
    }

    private static Dictionary<GeoFace, bool[]> CylinderFacetEdges(IEnumerable<GeoFace> faces,
        IReadOnlyDictionary<(int Node, uint Marker), SmoothSurface> surfaces, double[] direction)
    {
        // Identify joints in the placed mesh before the projection discards narrow or edge-on facets.
        var incidence = new Dictionary<((long X, long Y, long Z) A, (long X, long Y, long Z) B),
            List<(GeoFace Face, int Incoming, bool Forward)>>();
        foreach (var face in faces)
        {
            var vertices = face.OuterVertices!;
            var first = Vertex(vertices[^1]);
            for (int i = 0; i < vertices.Count; i++)
            {
                var second = Vertex(vertices[i]);
                int order = first.CompareTo(second);
                if (order != 0)
                {
                    bool forward = order < 0;
                    var key = forward ? (first, second) : (second, first);
                    if (!incidence.TryGetValue(key, out var used)) incidence[key] = used = [];
                    used.Add((face, i, forward));
                }
                first = second;
            }
        }

        var edgeFlags = new Dictionary<GeoFace, bool[]>();
        foreach (var uses in incidence.Values)
        {
            if (uses is not [var first, var second] || first.Forward == second.Forward
                || first.Face.PlaneSurface || second.Face.PlaneSurface
                || !surfaces.TryGetValue((first.Face.GeometryNode, SmoothMarker(first.Face)), out var surface)
                || surface.Radius <= 0
                || !surfaces.TryGetValue((second.Face.GeometryNode, SmoothMarker(second.Face)), out var adjacent)
                || surface != adjacent)
                continue;
            double a = Facing(first.Face), b = Facing(second.Face);
            if (a > 0.001 && b > 0.001 || a < -0.001 && b < -0.001)
            {
                Omit(first.Face, first.Incoming);
                Omit(second.Face, second.Incoming);
            }
        }
        return edgeFlags;

        double Facing(GeoFace face) => Project(face.Normal, direction, 1)
            / Math.Sqrt(Project(face.Normal, face.Normal, 1));

        void Omit(GeoFace face, int incoming)
        {
            if (!edgeFlags.TryGetValue(face, out var flags))
                edgeFlags.Add(face, flags = Enumerable.Repeat(true, face.OuterVertices!.Count).ToArray());
            flags[incoming] = false;
        }

        // Round placement noise in each coordinate at the tolerance used to match smooth facet vertices.
        static (long X, long Y, long Z) Vertex(double[] point) =>
            ((long)Math.Round(point[0] * FeetToMillimetres * 100), (long)Math.Round(point[1] * FeetToMillimetres * 100),
             (long)Math.Round(point[2] * FeetToMillimetres * 100));
    }

    /// <summary>A curved surface of a node, the same for the halves a cylinder or a surface of revolution is stored in.
    /// <c>Marker</c> keeps apart any other curved face, and a surface of revolution whose profile is no line or arc.</summary>
    private sealed record CurvedSurfaceShape(int Node, int Marker, SurfaceKind Kind, double[] Values)
    {
        // The halves of one surface come out of the file with parameters that differ in the last bits.
        public bool SameAs(CurvedSurfaceShape other) => Node == other.Node && Marker == other.Marker
            && Kind == other.Kind && Values.Length == other.Values.Length
            && Values.Zip(other.Values).All(pair =>
                Math.Abs(pair.First - pair.Second) <= 1e-9 * Math.Max(1, Math.Abs(pair.First)));
    }

    /// <summary>The facet sides of a solid drawn whole that ink: all but the joints of two facets of one curved surface
    /// seen from the same side, whichever way the file winds each of them. A joint where the surface turns away from the
    /// view stays its silhouette. A joint is found in the placed mesh before the projection discards narrow or edge-on
    /// facets.</summary>
    private static Dictionary<GeoFace, bool[]>? CurvedSurfaceJoints(GeometryData geometry, double[] direction)
    {
        if (geometry.MeshNodes is not { Count: > 0 } nodes) return null;
        var shapes = new Dictionary<(int Node, uint Marker), CurvedSurfaceShape>();
        foreach (var node in nodes)
            foreach (var face in node.Faces)
                if (face.SurfaceKind != SurfaceKind.Plane)
                    shapes[(node.Node, (uint)face.Marker)] = Shape(node.Node, face);
        var incidence = new Dictionary<((long X, long Y, long Z) A, (long X, long Y, long Z) B),
            List<(GeoFace Face, int Incoming, bool Forward)>>();
        foreach (var face in geometry.Faces)
        {
            if (face.PlaneSurface || face.OuterVertices is not { Count: >= 3 } vertices
                || !shapes.ContainsKey((face.GeometryNode, SmoothMarker(face)))) continue;
            var first = Vertex(vertices[^1]);
            for (int i = 0; i < vertices.Count; i++)
            {
                var second = Vertex(vertices[i]);
                int order = first.CompareTo(second);
                if (order != 0)
                {
                    bool forward = order < 0;
                    var key = forward ? (first, second) : (second, first);
                    if (!incidence.TryGetValue(key, out var used)) incidence[key] = used = [];
                    used.Add((face, i, forward));
                }
                first = second;
            }
        }
        var flags = new Dictionary<GeoFace, bool[]>();
        foreach (var uses in incidence.Values)
        {
            if (uses is not [var first, var second] || ReferenceEquals(first.Face, second.Face)
                || !shapes[(first.Face.GeometryNode, SmoothMarker(first.Face))]
                    .SameAs(shapes[(second.Face.GeometryNode, SmoothMarker(second.Face))])) continue;
            // Two facets wound alike run along their joint in opposite directions. Where both run the same way, the file
            // wound one of them the other way round, which turns its facing over.
            double a = Facing(first.Face), b = Facing(second.Face) * (first.Forward == second.Forward ? -1 : 1);
            // The joint inks where one facet is seen from the front and the other from behind or edge-on.
            if (!(a > 0.001 && b > 0.001 || a < -0.001 && b < -0.001)) continue;
            Omit(first.Face, first.Incoming);
            Omit(second.Face, second.Incoming);
        }
        return flags.Count > 0 ? flags : null;

        // The facing of the side the vertices wind towards.
        double Facing(GeoFace face)
        {
            var points = face.OuterVertices!;
            double x = 0, y = 0, z = 0;
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                x += (points[j][1] - points[i][1]) * (points[j][2] + points[i][2]);
                y += (points[j][2] - points[i][2]) * (points[j][0] + points[i][0]);
                z += (points[j][0] - points[i][0]) * (points[j][1] + points[i][1]);
            }
            double length = Math.Sqrt((x * x + y * y + z * z) * Project(direction, direction, 1));
            return length > 0 ? Project([x, y, z], direction, 1) / length : 0;
        }

        void Omit(GeoFace face, int incoming)
        {
            if (!flags.TryGetValue(face, out var sides))
                flags.Add(face, sides = Enumerable.Repeat(true, face.OuterVertices!.Count).ToArray());
            sides[incoming] = false;
        }

        static CurvedSurfaceShape Shape(int node, BrFace face) => face switch
        {
            { Cylinder: { } cylinder } => new(node, 0, SurfaceKind.Cylinder,
                [cylinder.Radius, cylinder.ConeHalfAngle, .. cylinder.Origin, .. cylinder.Axis]),
            { Revolved: { ProfileStart.Length: 3, ProfileDir.Length: 3 } line } => new(node, 0, SurfaceKind.Revolved,
                [0, .. line.Origin, .. line.Axis, .. line.ProfileStart, .. line.ProfileDir]),
            { Revolved: { ArcCenter.Length: 3, ArcRadius: > 0 } arc } => new(node, 0, SurfaceKind.Revolved,
                [arc.ArcRadius, .. arc.Origin, .. arc.Axis, .. arc.ArcCenter, 0, 0, 0]),
            _ => new(node, face.Marker, face.SurfaceKind, []),
        };

        // Round placement noise in each coordinate at the tolerance used to match smooth facet vertices.
        static (long X, long Y, long Z) Vertex(double[] point) =>
            ((long)Math.Round(point[0] * FeetToMillimetres * 100), (long)Math.Round(point[1] * FeetToMillimetres * 100),
             (long)Math.Round(point[2] * FeetToMillimetres * 100));
    }

    internal static Dictionary<uint, List<(Pt3 Start, Pt3 End)>>? FurnitureFilletSeams(
        IReadOnlyList<BrFace> faces, double[]? placement)
    {
        const double tolerance = 1e-8;
        var cylinders = faces.Where(face => face.Cylinder != null).ToArray();
        if (cylinders.Length == 0) return null;
        var planes = faces.Where(face => face.Plane != null).ToArray();
        var seams = new Dictionary<uint, List<(Pt3 Start, Pt3 End)>>();
        foreach (var face in cylinders)
        {
            var cylinder = face.Cylinder!;
            if (cylinder is not { Radius: > 0 and < double.PositiveInfinity, ConeHalfAngle: 0,
                Origin.Length: 3, Axis.Length: 3 }) return null;
            var markers = face.Loops.SelectMany(loop => loop.Coedges).Select(edge => edge.EdgeMarker)
                .Where(marker => marker >= 0).ToHashSet();
            var axis = Pt3.From(cylinder.Axis);
            var centre = Pt3.From(cylinder.Origin);
            if (!axis.IsFinite || axis.Norm <= tolerance || !centre.IsFinite) return null;
            var normals = new List<Pt3>();
            foreach (var neighbor in planes.Where(plane => plane.Loops.Any(loop => loop.Coedges.Any(edge => markers.Contains(edge.EdgeMarker)))))
            {
                if (neighbor.Plane is not { U.Length: 3, V.Length: 3, Origin.Length: 3 } plane) return null;
                var normal = Pt3.Cross(Pt3.From(plane.U), Pt3.From(plane.V));
                if (!normal.IsFinite || normal.Norm <= tolerance) return null;
                normal /= normal.Norm;
                double distance = Math.Abs(normal.Dot(centre - Pt3.From(plane.Origin)));
                if (!(Math.Abs(normal.Dot(axis)) <= tolerance * axis.Norm
                    && Math.Abs(distance - cylinder.Radius) <= tolerance)) return null;
                normals.Add(normal);
                foreach (var edge in neighbor.Loops.SelectMany(loop => loop.Coedges))
                {
                    if (!markers.Contains(edge.EdgeMarker) || edge.Curve?.Kind != CurveKind.Line
                        || edge.Start is not { Length: 3 } start || edge.End is not { Length: 3 } end) continue;
                    var a = Place(start);
                    var b = Place(end);
                    if (!a.IsFinite || !b.IsFinite || (b - a).Norm <= tolerance) continue;
                    uint marker = (uint)neighbor.Marker;
                    if (!seams.TryGetValue(marker, out var segments)) seams.Add(marker, segments = []);
                    segments.Add((a, b));
                }
            }
            if (normals.Count < 2 || !normals.Skip(1).Any(normal => Pt3.Cross(normals[0], normal).Norm > tolerance))
                return null;
        }
        return seams;

        Pt3 Place(double[] point) => Pt3.From(placement is { Length: 12 }
            ? ElementBuilder.TransformGeometryPoint(point, placement) : point) * FeetToMillimetres;
    }

    internal static bool IsOnFurnitureFilletSeam(Pt3 from, Pt3 to, Pt3 start, Pt3 end)
    {
        // Match subdivisions of the same placed coedge without confusing a projected overlap at another depth.
        const double tolerance = 0.01;
        var direction = end - start;
        double length = direction.Norm;
        if (!(length > tolerance)) return false;
        direction /= length;
        return Contains(from) && Contains(to);

        bool Contains(Pt3 point)
        {
            var offset = point - start;
            double along = offset.Dot(direction);
            return along >= -tolerance && along <= length + tolerance
                && (offset - along * direction).Norm <= tolerance;
        }
    }

    private static List<CollectedEdge>? ProjectSectionMeshSilhouette(GeometryData geometry,
        double[] horizontal, double[] vertical, double[] direction, double planeDepth, int elementId, int category,
        bool multipleRevolvedNodes, bool cylindricalFurniture, bool furnitureCurvesOnly = false, double? farDepth = null)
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
        var curvedMarkers = nodes.SelectMany(node => node.Faces.Where(face => face.SurfaceKind == curvedKind
                && (!furnitureCurvesOnly || face.Cylinder is { Radius: > 0, ConeHalfAngle: 0 }))
            .Select(face => (node.Node, (uint)face.Marker))).ToHashSet();
        bool IsCurvedFacet(GeoFace face) => !face.PlaneSurface
            && curvedMarkers.Contains((face.GeometryNode, face.MeshMarker));
        if (!geometry.Faces.Any(IsCurvedFacet)) return null;

        // The rest of the solid participates in the outline, while the section already draws its ordinary edges.
        var outlineFaces = furnitureCurvesOnly
            ? Enumerable.Range(0, geometry.Faces.Count).Where(i => IsCurvedFacet(geometry.Faces[i])).ToHashSet()
            : null;
        return ProjectSolidOutline(geometry, horizontal, vertical, direction, planeDepth, farDepth, elementId, category,
            allowEdgeOnOpenings: cylindricalFurniture, allowUnassignedEdgeOnFaces: multipleRevolvedNodes, outlineFaces);
    }

    /// <summary>The outline of a closed solid drawn whole, past the section plane it spans: the boundary of the union of
    /// its projected faces. None when the solid reaches past <paramref name="farDepth"/>.</summary>
    private static List<CollectedEdge>? ProjectWholeSolidOutline(GeometryData geometry,
        double[] horizontal, double[] vertical, double[] direction, double? farDepth, int elementId, int category) =>
        geometry is { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0 }
            && geometry.BrepSolids.All(solid => solid.IsClosed)
            ? ProjectSolidOutline(geometry, horizontal, vertical, direction, double.NegativeInfinity, farDepth, elementId, category,
                allowEdgeOnOpenings: true, allowUnassignedEdgeOnFaces: false)
            : null;

    private static List<CollectedEdge>? ProjectAdditionalSilhouette(RvtDocument document, Element element,
        GeometryData geometry, double[] horizontal, double[] vertical, double[] direction, double planeDepth,
        double? farDepth, IReadOnlySet<int>? hiddenCategories, out bool componentOutlines,
        out IReadOnlySet<int>? fixtureOutlineFaces)
    {
        componentOutlines = false;
        fixtureOutlineFaces = null;
        bool furniture = element.CategoryId == (int)BuiltInCategory.OST_Furniture;
        if (geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0, MeshNodes: { Count: > 0 } nodes }
            || geometry.BrepSolids.Any(solid => !solid.IsClosed)
            || nodes.Any(node => node.Ghost || node.Faces.Any(face =>
                face.SurfaceKind is not (SurfaceKind.Plane or SurfaceKind.Cylinder or SurfaceKind.Revolved)))
            || geometry.Faces.Any(face => MeshHiddenInView(document, face, hiddenCategories)))
            return null;

        if (furniture && (nodes.Count < 2 || !nodes.Any(node => HasTubeBetweenBends(node.Faces))))
        {
            componentOutlines = true;
            if (geometry.BrepSolids.Count < 2) return null;
            // Recover upright supports. Horizontal cylinders such as concealed shade rollers
            // still use the whole-object projection.
            var cylinders = nodes.SelectMany(node => node.Faces
                .Where(face => face.Cylinder is { Radius: > 0, ConeHalfAngle: 0 } cylinder
                    && IsUpright(cylinder.Axis, node.Placement))
                .Select(face => (node.Node, (uint)face.Marker))).ToHashSet();
            if (cylinders.Count == 0) return null;
            var parts = new List<CollectedEdge>();
            foreach (var solid in geometry.BrepSolids)
            {
                if (solid.FaceIndices.Count == 0
                    || solid.FaceIndices.Any(index => (uint)index >= geometry.Faces.Count)) continue;
                var component = solid.FaceIndices.Select(index => geometry.Faces[index]).ToList();
                if (!component.Any(IsCylinder) || component.Any(face => !face.PlaneSurface && !IsCylinder(face))) continue;
                var part = ProjectSolidOutline(geometry, horizontal, vertical, direction, planeDepth, farDepth,
                    element.Id, element.CategoryId!.Value, allowEdgeOnOpenings: true, allowUnassignedEdgeOnFaces: false,
                    componentFaces: solid.FaceIndices.ToHashSet());
                if (part != null) parts.AddRange(part);
            }
            return parts.Count > 0 ? parts : null;

            bool IsCylinder(GeoFace face) => cylinders.Contains((face.GeometryNode, face.MeshMarker));
            bool IsUpright(double[] axis, double[]? placement)
            {
                var direction = placement is { Length: 12 } matrix
                    ? new[]
                    {
                        axis[0] * matrix[0] + axis[1] * matrix[1] + axis[2] * matrix[2],
                        axis[0] * matrix[3] + axis[1] * matrix[4] + axis[2] * matrix[5],
                        axis[0] * matrix[6] + axis[1] * matrix[7] + axis[2] * matrix[8],
                    }
                    : axis;
                double length = Math.Sqrt(Project(direction, direction, 1));
                return length > 1e-9 && Math.Abs(Project(direction, vertical, 1)) >= (1 - 1e-9) * length;
            }
        }

        if (element.CategoryId == (int)BuiltInCategory.OST_PlumbingFixtures)
            return nodes.Any(node => node.Faces.Any(face => face.SurfaceKind is SurfaceKind.Cylinder or SurfaceKind.Revolved))
                ? ProjectSolidOutline(geometry, horizontal, vertical, direction, planeDepth, farDepth,
                    element.Id, element.CategoryId.Value, allowEdgeOnOpenings: true, allowUnassignedEdgeOnFaces: false)
                : null;

        HashSet<int>? outlineFaces = null;
        if (!furniture)
        {
            if (nodes.Any(node => node.Faces.Any(face => face.SurfaceKind == SurfaceKind.Revolved)))
            {
                outlineFaces = RevolvedFixtureOutlineFaces(geometry, nodes);
                if (outlineFaces.Count == 0) return null;
            }
            else if (!nodes.Any(node => node.Faces.Any(face => face.SurfaceKind == SurfaceKind.Cylinder)))
                return null;
        }
        var outline = ProjectSolidOutline(geometry, horizontal, vertical, direction, planeDepth, farDepth,
            element.Id, element.CategoryId!.Value, allowEdgeOnOpenings: furniture, allowUnassignedEdgeOnFaces: false,
            outlineFaces);
        if (outline != null) fixtureOutlineFaces = outlineFaces;
        return outline;
    }

    private static HashSet<int> RevolvedFixtureOutlineFaces(GeometryData geometry, IReadOnlyList<GeometryNode> nodes)
    {
        var straight = nodes.SelectMany(node => node.Faces
            .Where(face => face.Revolved is { ProfileStart.Length: 3, ProfileDir.Length: 3 })
            .Select(face => (node.Node, (uint)face.Marker))).ToHashSet();
        var cylinders = nodes.SelectMany(node => node.Faces
            .Where(face => face.Cylinder is { Radius: > 0, ConeHalfAngle: 0 })
            .Select(face => (node.Node, (uint)face.Marker))).ToHashSet();
        // Outline the closed shade of planar caps, cylindrical rims and straight revolved sides. Other solids
        // still delimit the projected union, while their original strokes already describe the mount.
        return geometry.BrepSolids!.Where(solid => solid.FaceIndices.All(index => (uint)index < geometry.Faces.Count)
                && solid.FaceIndices.Any(index => IsStraightSide(geometry.Faces[index]))
                && solid.FaceIndices.All(index =>
                {
                    var face = geometry.Faces[index];
                    return face.PlaneSurface || IsStraightSide(face) || cylinders.Contains((face.GeometryNode, face.MeshMarker));
                }))
            .SelectMany(solid => solid.FaceIndices).ToHashSet();

        bool IsStraightSide(GeoFace face) => !face.PlaneSurface && straight.Contains((face.GeometryNode, face.MeshMarker));
    }

    private static bool HasTubeBetweenBends(IReadOnlyList<BrFace> faces)
    {
        const double tolerance = 1e-8;
        // A run of a bent frame shares a circular rim with a revolved bend at each end.
        var bendRims = faces.Where(face => face.Revolved is { ArcRadius: > 0, ArcCenter.Length: 3 })
            .SelectMany(face => CircularEdges(face).Select(edge => (edge.EdgeMarker, face.Revolved!.ArcRadius)))
            .ToLookup(rim => rim.EdgeMarker, rim => rim.ArcRadius);
        foreach (var face in faces)
        {
            if (face.Cylinder is not { Radius: > 0, ConeHalfAngle: 0 } cylinder
                || cylinder.AngleHi - cylinder.AngleLo < Math.PI - tolerance
                || cylinder.HeightHi - cylinder.HeightLo <= tolerance) continue;
            var rims = CircularEdges(face).Where(edge => bendRims[edge.EdgeMarker]
                .Any(radius => Math.Abs(radius - cylinder.Radius) <= tolerance)).ToList();
            if (rims.Any(edge => AtHeight(edge, cylinder.HeightLo))
                && rims.Any(edge => AtHeight(edge, cylinder.HeightHi))) return true;
        }
        return false;

        static IEnumerable<MeshCoedge> CircularEdges(BrFace face) => face.Loops.SelectMany(loop => loop.Coedges)
            .Where(edge => edge is { EdgeMarker: >= 0, Curve.Kind: CurveKind.Arc });

        static bool AtHeight(MeshCoedge edge, double height) =>
            edge.UvStart is [_, var start] && edge.UvEnd is [_, var end]
            && Math.Abs(start - height) <= tolerance && Math.Abs(end - height) <= tolerance;
    }

    private static List<CollectedEdge>? ProjectSolidOutline(GeometryData geometry, double[] horizontal, double[] vertical,
        double[] direction, double planeDepth, double? farDepth, int elementId, int category,
        bool allowEdgeOnOpenings, bool allowUnassignedEdgeOnFaces, IReadOnlySet<int>? outlineFaces = null,
        IReadOnlySet<int>? componentFaces = null)
    {
        var assigned = geometry.BrepSolids!.SelectMany(solid => solid.FaceIndices).ToHashSet();
        if ((!allowUnassignedEdgeOnFaces && assigned.Count != geometry.Faces.Count)
            || assigned.Any(index => (uint)index >= geometry.Faces.Count))
            return null;

        var rings = new List<List<(double X, double Y)>>();
        var depths = new List<double[]>();
        var sourceFaces = outlineFaces == null && componentFaces == null ? null : new List<int>();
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
            sourceFaces?.Add(i);
        }

        var strokes = new List<CollectedEdge>();
        var componentRings = componentFaces == null ? null : Enumerable.Range(0, rings.Count)
            .Where(index => componentFaces.Contains(sourceFaces![index])).ToArray();
        var coverFaces = componentFaces == null ? null : Enumerable.Range(0, rings.Count)
            .Where(index => !componentFaces.Contains(sourceFaces![index]))
            .Select(index => rings[index].Select((point, vertex) =>
                new[] { point.X, point.Y, depths[index][vertex] }).ToList()).ToList();
        var outlines = componentRings?.Select(index => rings[index]).ToList() ?? rings;
        foreach (var edge in OutlineJoinedRings(outlines, category, coverOppositeEdges: true, retainSource: true))
        {
            var (outlineIndex, first) = edge.SourceRingEdge!.Value;
            int ringIndex = componentRings?[outlineIndex] ?? outlineIndex;
            if (outlineFaces != null && !outlineFaces.Contains(sourceFaces![ringIndex])) continue;
            var ring = rings[ringIndex];
            int second = (first + 1) % ring.Count;
            var a = ring[first];
            var b = ring[second];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lengthSquared = dx * dx + dy * dy;
            double depth = depths[ringIndex][first];
            double depthChange = depths[ringIndex][second] - depth;
            double DepthAt(double x, double y) => depth
                + depthChange * ((x - a.X) * dx + (y - a.Y) * dy) / lengthSquared;
            IEnumerable<CollectedEdge> spans = [edge];
            if (coverFaces is { Count: > 0 })
            {
                // A sibling solid can hide a component only where it lies closer than the outline.
                double slope = depthChange / lengthSquared;
                double[] origin = [a.X, a.Y, depth - 1];
                double[] normal = [slope * dx, slope * dy, -1];
                var covers = coverFaces.Select(face => ClipBehind(face, origin, normal)
                    .Select(point => (X: point[0], Y: point[1])).ToList())
                    .Where(ring => ring.Count >= 3 && Math.Abs(PlanPrinter.SignedArea(ring)) > 1e-6);
                spans = VisibleTerrainEdges([edge], covers, [], coverBoundary: false);
            }
            foreach (var span in spans)
            {
                double start = DepthAt(span.X1, span.Y1), end = DepthAt(span.X2, span.Y2);
                double mid = (start + end) / 2;
                strokes.Add(span with
                {
                    Depth = mid, MidDepth = mid, NearDepth = Math.Min(start, end),
                    SourceRingEdge = null, SilhouetteOwnerId = elementId,
                });
            }
        }
        return strokes.Count > 0 ? strokes : null;
    }

    private sealed record PlumbingCover(double FarDepth, double Left, double Bottom, double Right, double Top,
        List<List<(double X, double Y)>> Rings);

    private static List<CollectedEdge> ClipBehindPlumbingOutlines(RvtDocument document, List<CollectedEdge> edges,
        List<CollectedEdge> outlines, double[] horizontal, double[] vertical, double[] direction)
    {
        var covers = new List<PlumbingCover>();
        foreach (int owner in outlines.Where(edge => edge.CategoryId == (int)BuiltInCategory.OST_PlumbingFixtures)
                     .Select(edge => edge.SilhouetteOwnerId!.Value).Distinct())
        {
            var faces = document.GetElement(owner)!.Geometry!.Faces;
            if (faces.Any(face => document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                    ?.SerializedMaterialTransparency is > 0))
                continue;

            // The closed projection has already verified that each visible face is complete and has no opening.
            var rings = faces.Select(face => face.OuterVertices!.Select(point =>
                    (X: Project(point, horizontal), Y: Project(point, vertical))).ToList())
                .Where(ring => Math.Abs(PlanPrinter.SignedArea(ring)) >= 1e-6).ToList();
            var vertices = rings.SelectMany(ring => ring);
            covers.Add(new(faces.SelectMany(face => face.OuterVertices!).Max(point => Project(point, direction)),
                vertices.Min(point => point.X), vertices.Min(point => point.Y),
                vertices.Max(point => point.X), vertices.Max(point => point.Y), rings));
        }
        return covers.Count == 0 ? edges : edges.SelectMany(Clip).ToList();

        IEnumerable<CollectedEdge> Clip(CollectedEdge edge)
        {
            if (edge.IsCut || edge.NearDepth is not double depth) return [edge];
            var masks = covers.Where(cover => cover.FarDepth < depth - 1
                    && cover.Left <= Math.Max(edge.X1, edge.X2) && cover.Right >= Math.Min(edge.X1, edge.X2)
                    && cover.Bottom <= Math.Max(edge.Y1, edge.Y2) && cover.Top >= Math.Min(edge.Y1, edge.Y2))
                .SelectMany(cover => cover.Rings).ToList();
            return masks.Count == 0 ? [edge]
                : VisibleTerrainEdges([edge], masks, [], coverBoundary: false, preserveDashOrigin: true);
        }
    }

    private static List<CollectedEdge> ApplyFixturePadContacts(List<CollectedEdge> edges, List<CollectedEdge> contacts)
    {
        const double tolerance = 0.1;
        const int pad = (int)BuiltInCategory.OST_BuildingPad;
        const int fixture = (int)BuiltInCategory.OST_PlumbingFixtures;
        var retained = new List<CollectedEdge>(edges.Count);
        var replaced = new List<CollectedEdge>();
        foreach (var edge in edges)
        {
            if (!edge.IsCut || edge.CategoryId != pad)
            {
                retained.Add(edge);
                continue;
            }
            // The underside's intersection with the section plane supplies the shared boundary.
            var covered = contacts.Select(contact => CommonCollinearSpan(edge, contact, tolerance))
                .OfType<CollectedEdge>().ToArray();
            retained.AddRange(UncoveredCollinearSpans(edge, covered, tolerance));
            replaced.AddRange(covered.Select(span => span with { CategoryId = fixture, IsCut = false }));
        }
        var projections = retained.Where(edge => !edge.IsCut && edge.CategoryId == fixture).ToArray();
        foreach (var span in MergeOverlaps(replaced))
            retained.AddRange(UncoveredCollinearSpans(span, projections, tolerance));
        return retained;
    }
}
