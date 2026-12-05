using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private static void CollectOverheadGenericModel(GeometryData geometry,
        List<List<(double X, double Y)>> masks, Action<double, double> grow,
        ref List<(double X1, double Y1, double X2, double Y2, bool Cut)>? lines)
    {
        if (geometry is not { Faces.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false }) return;
        // The top plane determines visibility of the element. Once visible, the full family
        // projects from above, including parts that extend beyond the top plane.
        var faces = FurnitureFaces(geometry.Faces.Where(face => !face.ExcludedFromTopPlan));
        if (faces.Count == 0) return;
        var outline = (geometry.Faces.Any(face => face.ExcludedFromTopPlan) ? null : FixtureProfiles(geometry))
            ?.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList()
            ?? SilhouetteLines(faces, 5);
        if (outline.Count == 0) return;
        lines ??= [];
        foreach (var line in outline)
        {
            lines.Add((line.X1, line.Y1, line.X2, line.Y2, false));
            grow(line.X1, line.Y1);
            grow(line.X2, line.Y2);
        }
        foreach (var face in faces)
        {
            masks.Add(face.Outer);
            masks.AddRange(face.Holes);
        }
    }

    private static void CollectSectionedGenericModel(GeometryData geometry, double bottom, double cut,
        List<List<(double X, double Y)>> masks,
        ref List<(double X1, double Y1, double X2, double Y2, bool Cut)>? lines)
    {
        if (geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0 }) return;
        var faces = geometry.Faces;
        var members = new HashSet<int>();
        var projection = new List<List<(double X, double Y)>>();
        var sections = new List<List<(double X, double Y)>>();
        var openings = new List<List<(double X, double Y)>>();
        double[] lower = [0, 0, bottom], upper = [0, 0, cut];
        double[] up = [0, 0, 1], down = [0, 0, -1];
        foreach (var solid in geometry.BrepSolids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Count == 0
                || solid.FaceIndices.Any(index => (uint)index >= (uint)faces.Count)) return;

            var crossing = new List<GeoFace>();
            foreach (int index in solid.FaceIndices)
            {
                var face = faces[index];
                if (face.ExcludedFromTopPlan || face.CurvedSurface
                    || face.OuterVertices is not { Count: >= 3 } vertices
                    || vertices.Any(point => point.Length != 3 || !point.All(double.IsFinite))) return;
                double min = vertices.Min(point => point[2]), max = vertices.Max(point => point[2]);
                if (max < bottom || min > cut)
                {
                    members.Add(index);
                    continue;
                }
                if (face.InnerVertices is { Count: > 0 } || face.InnerLoops is { Count: > 0 }) return;
                if (min < cut && max > cut) crossing.Add(face);
                if (!members.Add(index)) continue;
                var clipped = min < bottom ? ElevationPrinter.ClipBehind(vertices, lower, up) : vertices;
                if (max > cut) clipped = ElevationPrinter.ClipBehind(clipped, upper, down);
                if (clipped.Count < 3) continue;

                var ring = clipped.Select(InPlan).ToList();
                double area = SignedArea(ring);
                if (Math.Abs(area) < 1e-8) continue;
                if (area < 0) ring.Reverse();
                projection.Add(ring);
            }

            if (crossing.Count == 0) continue;
            var rings = ElevationPrinter.ClosedSectionRings(crossing, [0, 0, cut * FeetToMillimetres], up,
                [1, 0, 0], [0, 1, 0], requireClosed: true, joinNearbyEnds: true).ToList();
            if (!AddGenericModelSections(rings, sections, openings)) return;
        }
        if (members.Count != faces.Count || sections.Count == 0) return;

        projection.AddRange(sections);
        // A thin projected facet can have distinct boundaries within the same snapped coordinate.
        var outline = ElevationPrinter.OutlineJoinedRings(projection, (int)BuiltInCategory.OST_GenericModel,
            coverOppositeEdges: true, snapEndpoints: false).ToList();
        if (outline.Count == 0) return;
        masks.AddRange(projection);
        lines ??= [];
        // Reverse cut rings so their coincident spans cover the projection edges as well as their interiors.
        var cutMasks = sections.Select(ring => ring.AsEnumerable().Reverse().ToList());
        lines.AddRange(ElevationPrinter.VisibleTerrainEdges(outline, cutMasks, [], coverOppositeEdges: true)
            .Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2, false)));
        if (openings.Count > 0)
            lines.AddRange(VisibleGenericModelCavityEdges(faces, bottom, cut, sections, openings)
                .Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2, false)));
        lines.AddRange(ElevationPrinter.OutlineJoinedRings(sections, (int)BuiltInCategory.OST_GenericModel,
            coverOppositeEdges: true).Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2, true)));
    }

    private static IEnumerable<ElevationPrinter.CollectedEdge> VisibleGenericModelCavityEdges(
        IReadOnlyList<GeoFace> faces, double bottom, double cut, List<List<(double X, double Y)>> sections,
        List<List<(double X, double Y)>> openings)
    {
        var caps = faces.Where(face => face is { PlaneSurface: true, Normal: [_, _, > 0.999999] }
                && face.OuterVertices![0][2] >= bottom && face.OuterVertices[0][2] < cut)
            .GroupBy(face => face.OuterVertices![0][2]);
        double[] upper = [0, 0, cut], down = [0, 0, -1], up = [0, 0, 1];
        foreach (var cap in caps)
        {
            double z = cap.Key;
            var rings = new List<List<(double X, double Y)>>();
            foreach (var face in cap)
            {
                var outer = face.OuterVertices!;
                if (outer.Any(p => Math.Abs(p[2] - z) > 1e-8)) continue;
                (outer, _) = ResampleFixtureArcs(face, outer, []);
                var ring = outer.Select(InPlan).ToList();
                if (SignedArea(ring) < 0) ring.Reverse();
                rings.Add(ring);
            }
            if (rings.Count == 0) continue;
            var points = rings.SelectMany(ring => ring);
            double left = points.Min(p => p.X), right = points.Max(p => p.X);
            double bottomY = points.Min(p => p.Y), top = points.Max(p => p.Y);
            // This mask limits the additional ink to voids at the cut. The ordinary
            // projection silhouette already accounts for the exterior.
            List<(double X, double Y)> outside =
                [(left - 1, bottomY - 1), (right + 1, bottomY - 1), (right + 1, top + 1), (left - 1, top + 1)];
            var apertures = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>
                { [outside] = openings };
            var masks = new List<List<(double X, double Y)>> { outside };
            masks.AddRange(sections);
            double[] lower = [0, 0, z + 1e-8];
            foreach (var occluder in faces)
            {
                var vertices = occluder.OuterVertices!;
                if (vertices.All(p => p[2] <= z + 1e-8) || vertices.All(p => p[2] > cut)) continue;
                var clipped = ElevationPrinter.ClipBehind(ElevationPrinter.ClipBehind(vertices, lower, up), upper, down);
                var cover = clipped.Select(InPlan).ToList();
                if (cover.Count >= 3 && Math.Abs(SignedArea(cover)) > 1e-8) masks.Add(cover);
            }
            var edges = ElevationPrinter.OutlineJoinedRings(rings, (int)BuiltInCategory.OST_GenericModel,
                coverOppositeEdges: true, snapEndpoints: false);
            foreach (var edge in ElevationPrinter.VisibleTerrainEdges(edges, masks, [], openings: apertures))
                yield return edge;
        }
    }

    private static bool AddGenericModelSections(List<List<(double X, double Y)>> rings,
        List<List<(double X, double Y)>> sections, List<List<(double X, double Y)>> openings)
    {
        if (rings.Count == 0) return false;
        var depths = rings.Select(ring => rings.Count(other => other != ring
            && PointInPolygon(ring[0].X, ring[0].Y, other))).ToArray();
        if (depths.All(depth => depth == 0))
        {
            foreach (var ring in rings)
            {
                if (SignedArea(ring) < 0) ring.Reverse();
                sections.Add(ring);
            }
            return true;
        }

        // The outline union takes solid polygons. Partition the material around the openings
        // into triangles so internal edges cancel and voids stay outside the fill.
        var vertices = rings.SelectMany(ring => ring).ToArray();
        var loops = new List<int[]>(rings.Count);
        int offset = 0;
        foreach (var ring in rings)
        {
            loops.Add(Enumerable.Range(offset, ring.Count).ToArray());
            offset += ring.Count;
        }
        var outer = depths.Select(depth => depth % 2 == 0).ToArray();
        openings.AddRange(rings.Where((_, i) => !outer[i]));
        double materialArea = rings.Select((ring, i) => Math.Abs(SignedArea(ring)) * (outer[i] ? 1 : -1)).Sum();
        double triangleArea = 0;
        foreach (var (a, b, c) in GeTess.TriangulateProfile(vertices, loops, outer))
        {
            var triangle = new List<(double X, double Y)> { vertices[a], vertices[b], vertices[c] };
            double area = SignedArea(triangle);
            if (area < 0) triangle.Reverse();
            if (area == 0) continue;
            sections.Add(triangle);
            triangleArea += Math.Abs(area);
        }
        return materialArea > 0 && Math.Abs(materialArea - triangleArea) <= materialArea * 1e-7;
    }
}
