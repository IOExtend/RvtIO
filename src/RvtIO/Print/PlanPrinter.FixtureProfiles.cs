using RvtIO.Geometry.Meshing;
using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private sealed record FixtureFacet(List<double[]> World, List<(double X, double Y)> Ring,
        double Left, double Bottom, double Right, double Top, double MaxZ, int Node, uint Marker, int StyleId);

    private sealed record FixtureCircularStep(Internal.Arc Arc, HashSet<uint> OutsideFaces);

    /// <summary>
    /// The top view of a family instance. Its solids hide one another; where one is left open, as where a symbol was
    /// cut to the bounds of its instance, nothing can be proven hidden and only the outline of all the faces remains.
    /// </summary>
    private static List<ElevationPrinter.CollectedEdge> TopOutline(RvtDocument document, GeometryData geometry,
        IReadOnlySet<int>? hiddenCategories)
    {
        if (geometry is { UnresolvedSymbol: true } or { PlacedSymbolBox: true }) return [];
        // A mesh belongs to no solid, so a body with one comes here too; a view can hide its subcategory alone.
        return FixtureProfiles(geometry, respectTopPlanVisibility: true, solidProfiles: true)
            ?? ElevationPrinter.OutlineJoinedRings(
                FurnitureFaces(geometry.Faces.Where(face => !face.ExcludedFromTopPlan
                    && !ElevationPrinter.MeshHiddenInView(document, face, hiddenCategories))).Select(face => face.Outer).ToList(),
                0, coverOppositeEdges: true).ToList();
    }

    private static List<ElevationPrinter.CollectedEdge>? FixtureProfiles(
        GeometryData geometry, bool respectTopPlanVisibility = false, bool ignoreInactiveNodes = false,
        bool includePlanarSteps = false, bool includeCircularSteps = false,
        IReadOnlyList<FixtureFacet>? furnitureCovers = null, Func<int, int>? projectionStyle = null,
        bool solidProfiles = false)
    {
        if (geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0 }
            || geometry.BrepSolids.Any(solid => !solid.IsClosed || solid.FaceIndices.Count == 0))
            return null;

        var circularSteps = includeCircularSteps ? FixtureCircularSteps(geometry) : null;
        bool drawSolidProfiles = solidProfiles || geometry.BrepSolids.Count > 1 || includePlanarSteps
            || furnitureCovers is { Count: > 0 };
        if (!drawSolidProfiles && circularSteps == null) return null;

        var groups = new List<(List<FixtureFacet> Facets, List<int> FaceIndices)>();
        var faces = geometry.Faces;
        var assigned = new HashSet<int>();
        foreach (var solid in geometry.BrepSolids)
        {
            var facets = new List<FixtureFacet>();
            var members = new HashSet<int>();
            var visibleFaces = new List<int>();
            bool decoded = true;
            foreach (int index in solid.FaceIndices)
            {
                if ((uint)index >= faces.Count || !members.Add(index)) return null;
                // The reader can deduplicate an identical face referenced by different closed solids.
                assigned.Add(index);
                if (respectTopPlanVisibility && faces[index].ExcludedFromTopPlan
                    || ignoreInactiveNodes && faces[index].GeometryNode < 0) continue;
                visibleFaces.Add(index);
                if (decoded) decoded = AddFacets(faces[index], facets);
            }
            if (visibleFaces.Count == 0) continue;
            if (!decoded)
            {
                facets.Clear();
                // Meshing the entire solid would bring back faces excluded by the family.
                if (visibleFaces.Count != members.Count || !MeshFixtureSolid(geometry, solid, facets)) return null;
            }
            if (facets.Count == 0)
            {
                // The remaining faces of a partly hidden solid can all project edge-on.
                if (visibleFaces.Count < members.Count) continue;
                return null;
            }
            groups.Add((facets, visibleFaces));
        }
        if (assigned.Count != faces.Count) return null;

        var segments = new List<ElevationPrinter.CollectedEdge>();
        for (int i = 0; i < groups.Count; i++)
        {
            var (group, faceIndices) = groups[i];
            var otherFacets = groups.Where((_, index) => index != i).SelectMany(part => part.Facets)
                .Concat(furnitureCovers ?? []).ToList();
            var rings = group.Select(facet => facet.Ring).ToList();
            var sources = group.SelectMany(facet =>
            {
                int styleId = projectionStyle?.Invoke(facet.StyleId) ?? 0;
                return Enumerable.Range(0, facet.Ring.Count).Select(vertex =>
                {
                    int next = (vertex + 1) % facet.Ring.Count;
                    var a = facet.Ring[vertex];
                    var b = facet.Ring[next];
                    var (start, end) = a.CompareTo(b) <= 0
                        ? (facet.World[vertex], facet.World[next]) : (facet.World[next], facet.World[vertex]);
                    return (Key: ElevationPrinter.ProjectedEdgeKey(a.X, a.Y, b.X, b.Y), Start: start, End: end, StyleId: styleId);
                });
            }).ToLookup(source => source.Key);
            var solidOutline = drawSolidProfiles
                ? ElevationPrinter.OutlineJoinedRings(rings, 0, coverOppositeEdges: true, retainSource: true) : [];
            foreach (var edge in solidOutline)
            {
                var (ring, vertex) = edge.SourceRingEdge!.Value;
                var a = rings[ring][vertex];
                var b = rings[ring][(vertex + 1) % rings[ring].Count];
                var key = ElevationPrinter.ProjectedEdgeKey(a.X, a.Y, b.X, b.Y);
                // Several edges at different heights can share a projected silhouette.
                // Any visible span of the original edges contributes to the outline.
                foreach (var source in sources[key].DistinctBy(source => (source.Start[2], source.End[2], source.StyleId)))
                    AddVisible(edge with { ViewLineStyleId = source.StyleId }, source.Start, source.End, otherFacets);
            }

            if (includePlanarSteps)
            {
                var covers = group.Concat(otherFacets).ToList();
                foreach (var (a, b) in FixturePlanarSteps(faceIndices.Select(index => faces[index])))
                {
                    var start = InPlan(a);
                    var end = InPlan(b);
                    AddVisible(new(start.X, start.Y, end.X, end.Y, 0, 0, -1, -1, 0, 0, 0, 0),
                        a, b, covers);
                }
            }

            if (circularSteps != null)
            {
                foreach (int index in faceIndices)
                {
                    if (!circularSteps.TryGetValue(index, out var steps)) continue;
                    int node = faces[index].GeometryNode;
                    foreach (var (arc, outsideFaces) in steps)
                    {
                        var covers = group.Concat(otherFacets).Where(facet =>
                            facet.Node != node || !outsideFaces.Contains(facet.Marker)).ToList();
                        double[] angles = ArcSampler.ArcParams(arc.Radius, arc.First, arc.Last,
                            0.1 / FeetToMillimetres, Math.Abs(arc.Last - arc.First) > ArcSampler.LargeArc);
                        var a = arc.At(angles[0]);
                        foreach (double angle in angles.Skip(1))
                        {
                            var b = arc.At(angle);
                            var start = InPlan(a);
                            var end = InPlan(b);
                            AddVisible(new(start.X, start.Y, end.X, end.Y, 0, 0, -1, -1, 0, 0, 0, 0),
                                a, b, covers);
                            a = b;
                        }
                    }
                }
            }

            if (!drawSolidProfiles) continue;
            double height = faceIndices.Max(index =>
                faces[index].OuterVertices!.Max(point => point[2]));
            foreach (int index in faceIndices)
            {
                // An upward cap with a hole defines the visible rims of the vessel.
                if (faces[index] is not { PlaneSurface: true, Normal: [_, _, > 0.999999],
                        OuterVertices: { } outer, InnerVertices: { Count: > 0 } holes }
                    || outer.Any(p => Math.Abs(p[2] - height) > 1e-8)
                    || holes.Any(hole => hole.Any(p => Math.Abs(p[2] - height) > 1e-8)))
                    continue;
                (outer, holes) = ResampleFixtureArcs(faces[index], outer, holes);
                int styleId = projectionStyle?.Invoke(faces[index].GeometryStyle) ?? 0;
                foreach (var loop in holes.Prepend(outer))
                    for (int j = 0; j < loop.Count; j++)
                    {
                        var a = loop[j];
                        var b = loop[(j + 1) % loop.Count];
                        var start = InPlan(a);
                        var end = InPlan(b);
                        AddVisible(new(start.X, start.Y, end.X, end.Y, 0, 0, -1, -1, 0, 0, 0, 0)
                            { ViewLineStyleId = styleId },
                            a, b, otherFacets);
                    }
            }
        }

        // A successful projection can be completely covered by a nearer mask.
        if (segments.Count == 0)
            return furnitureCovers is { Count: > 0 } && groups.Count > 0 ? [] : null;
        return segments.Any(edge => edge.ViewLineStyleId != 0)
            ? segments.GroupBy(edge => edge.ViewLineStyleId)
                .SelectMany(group => ElevationPrinter.MergeOverlaps(group.ToList())).ToList()
            : ElevationPrinter.MergeOverlaps(segments);

        void AddVisible(ElevationPrinter.CollectedEdge edge, double[] a, double[] b,
            List<FixtureFacet> otherFacets)
        {
            double dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared < 1e-12) return;

            // Along this edge the plane has the same height as the original straight segment.
            // A projected face can obscure it only where the face lies above that plane.
            double[] origin = [a[0], a[1], a[2] + 1e-8];
            double[] normal = [-dx * dz / lengthSquared, -dy * dz / lengthSquared, 1];
            double left = Math.Min(edge.X1, edge.X2), right = Math.Max(edge.X1, edge.X2);
            double bottom = Math.Min(edge.Y1, edge.Y2), top = Math.Max(edge.Y1, edge.Y2);
            var covers = otherFacets.Where(facet => facet.MaxZ >= Math.Min(a[2], b[2])
                    && facet.Left <= right && facet.Right >= left && facet.Bottom <= top && facet.Top >= bottom)
                .Select(facet => ElevationPrinter.ClipBehind(facet.World, origin, normal).Select(InPlan).ToList())
                .Where(ring => ring.Count >= 3 && Math.Abs(SignedArea(ring)) > 1e-8);
            foreach (var span in ElevationPrinter.VisibleTerrainEdges([edge], covers, [], coverBoundary: false))
                segments.Add((span.X1, span.Y1).CompareTo((span.X2, span.Y2)) <= 0 ? span
                    : span with { X1 = span.X2, Y1 = span.Y2, X2 = span.X1, Y2 = span.Y1 });
        }
    }

    private static List<(double X1, double Y1, double X2, double Y2)>? RevolvedFixtureSilhouette(
        GeometryData geometry, List<FurnitureFace> projected)
    {
        if (geometry is not { UnresolvedSymbol: false, PlacedSymbolBox: false, UntriangulatedFaces: 0 }
            || geometry.MeshNodes?.Any(node => !node.Ghost
                && node.Faces.Any(face => face.SurfaceKind == SurfaceKind.Revolved)) != true
            || projected.Any(face => face.Holes.Count > 0)) return null;

        // The placed face rings retain the sloping sides and any trim from the occurrence bounds.
        // Use their exterior edges even when the trim opens the original solid. Thin facets
        // can have distinct boundaries that snap to the same coordinate before coverage testing.
        var outline = ElevationPrinter.OutlineJoinedRings(projected.Select(face => face.Outer).ToList(),
            0, coverOppositeEdges: true, snapEndpoints: false).ToList();
        return outline.Count > 0 ? ElevationPrinter.MergeOverlaps(outline)
            .Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList() : null;
    }

    private static Dictionary<int, List<FixtureCircularStep>>? FixtureCircularSteps(GeometryData geometry)
    {
        if (geometry.MeshNodes is not { Count: > 0 } nodes) return null;
        var result = new Dictionary<int, List<FixtureCircularStep>>();
        var faces = geometry.Faces;
        for (int i = 0; i < faces.Count; i++)
        {
            var face = faces[i];
            if (face is not { ExcludedFromTopPlan: false, PlaneSurface: true, Normal: [_, _, > 0.999999],
                    OuterVertices: { Count: >= 3 } outer, MeshArcs: { Count: > 0 } curves }) continue;
            if (nodes.Where(node => node.Node == face.GeometryNode && !node.Ghost).Take(2).ToArray()
                is not [var node])
                continue;
            int marker = (int)FixtureMarker(face);
            foreach (var run in Geometry.ArcRuns.FindArcRunsCurrent(outer, curves))
            {
                var arc = run.Arc;
                if (arc.Edge == 0 || !(arc.Radius is > 0 and < double.PositiveInfinity)
                    || !(Math.Abs(arc.Last - arc.First) is > 1e-9 and <= 2 * Math.PI + 1e-6)
                    || Math.Abs(arc.X[2]) > 1e-8 || Math.Abs(arc.Y[2]) > 1e-8) continue;
                var adjoining = node.Faces.SelectMany(candidate => candidate.Loops.SelectMany(loop => loop.Coedges)
                    .Where(edge => edge.EdgeMarker == (int)arc.Edge).Select(edge => (Face: candidate, Edge: edge)))
                    .Take(3).ToArray();
                if (adjoining.Length != 2) continue;
                var (first, second) = (adjoining[0], adjoining[1]);
                if (second.Face.Marker == marker) (first, second) = (second, first);
                if (first.Face.Marker != marker || first.Face.SurfaceKind != SurfaceKind.Plane
                    || first.Edge.Curve?.Arc is not { Radius: > 0, Center.Length: 3, Normal.Length: 3 } source
                    || second.Face.SurfaceKind != SurfaceKind.Cylinder || !OutsideFixtureRim(second.Face, source))
                    continue;
                // The authored edge is a rim between the horizontal face and a cylinder.
                // The cap's straight splits and the cylinder's smooth patches add no line.
                if (!result.TryGetValue(i, out var arcs)) result.Add(i, arcs = []);
                arcs.Add(new(arc, node.Faces.Where(candidate => OutsideFixtureRim(candidate, source))
                    .Select(candidate => (uint)candidate.Marker).ToHashSet()));
            }
        }
        return result.Count > 0 ? result : null;
    }

    private static bool OutsideFixtureRim(BrFace face, Geometry.Meshing.Arc rim)
    {
        const double tolerance = 1e-8;
        var axis = Pt3.From(rim.Normal);
        var centre = Pt3.From(rim.Center);
        double radius = rim.Radius - tolerance;

        bool Coaxial(double[] origin, double[] direction) => origin.Length == 3 && direction.Length == 3
            && Pt3.Cross(Pt3.From(direction), axis).Norm <= tolerance
            && Pt3.Cross(Pt3.From(origin) - centre, axis).Norm <= tolerance;

        if (face.Cylinder is { ConeHalfAngle: 0 } cylinder)
            return cylinder.Radius >= radius && Coaxial(cylinder.Origin, cylinder.Axis);
        if (face.Revolved is not { ProfileAt: null, GeEnvelope: [var low, var high, _, _] } side
            || !Coaxial(side.Origin, side.Axis) || !(low <= high)) return false;
        if (side.ProfileStart != null
            ? side.ProfileStart.Length != 3 || side.ProfileDir is not { Length: 3 }
            : side is not { ArcCenter.Length: 3, ArcE1.Length: 3, ArcE2.Length: 3, ArcRadius: > 0 }) return false;

        var evaluate = new RevolvedEval(side);
        var first = Pt3.From(evaluate.Pt(low, side.V0)) - centre;
        var radial = first - axis * first.Dot(axis);
        if (!(radial.Norm >= radius)) return false;
        var direction = radial / radial.Norm;
        var last = Pt3.From(evaluate.Pt(high, side.V0)) - centre;
        if (!(last.Dot(direction) >= radius)) return false;
        if (side.ProfileStart != null) return true;

        // The signed radial coordinate of a circular meridian is a sinusoid.
        // Test its minimum over the face's parameter interval, as well as both endpoints.
        double a = Pt3.From(side.ArcE1!).Dot(direction), b = Pt3.From(side.ArcE2!).Dot(direction);
        double t0 = side.ArcEps * (low - side.U0), t1 = side.ArcEps * (high - side.U0);
        (double start, double finish) = (Math.Min(t0, t1), Math.Max(t0, t1));
        double minimum = Math.Atan2(b, a) + Math.PI;
        minimum += Math.Ceiling((start - minimum) / ArcSampler.TwoPi) * ArcSampler.TwoPi;
        return minimum > finish || (Pt3.From(side.ArcCenter!) - centre).Dot(direction)
            - side.ArcRadius * Math.Sqrt(a * a + b * b) >= radius;
    }

    private static IEnumerable<(double[] Start, double[] End)> FixturePlanarSteps(IEnumerable<GeoFace> faces)
    {
        var edges = new Dictionary<((long, long, long), (long, long, long)),
            (double[] Start, double[] End, bool Top, int Count, bool Step)>();
        foreach (var face in faces)
        {
            if (face is not { PlaneSurface: true, Normal: [_, _, var z], OuterVertices: { } outer }
                || !(z > 1 - 1e-6 || Math.Abs(z) < 1e-6)) continue;
            bool top = z > 0.5;
            foreach (var loop in (face.InnerVertices ?? []).Prepend(outer))
                for (int i = 0; i < loop.Count; i++)
                {
                    var a = loop[i];
                    var b = loop[(i + 1) % loop.Count];
                    var first = Vertex(a);
                    var second = Vertex(b);
                    if (first.Item1 == second.Item1 && first.Item2 == second.Item2) continue;
                    var key = first.CompareTo(second) < 0 ? (first, second) : (second, first);
                    edges[key] = edges.TryGetValue(key, out var edge)
                        ? (edge.Start, edge.End, edge.Top, edge.Count + 1, edge.Top != top)
                        : (a, b, top, 1, false);
                }
        }

        // The shared boundary of an upward cap and a vertical face is a model edge, even when
        // both project inside one solid's outline. Later depth clipping discards its buried spans.
        foreach (var edge in edges.Values)
            if (edge.Count == 2 && edge.Step)
                yield return (edge.Start, edge.End);

        static (long, long, long) Vertex(double[] point) =>
            ((long)Math.Round(point[0] * FeetToMillimetres * 100),
                (long)Math.Round(point[1] * FeetToMillimetres * 100),
                (long)Math.Round(point[2] * FeetToMillimetres * 100));
    }

    private static (List<double[]> Outer, List<List<double[]>> Holes) ResampleFixtureArcs(
        GeoFace face, List<double[]> outer, List<List<double[]>> holes)
    {
        if (face is not { PlaneSurface: true, Normal: [_, _, var z], MeshArcs: { Count: > 0 } arcs }
            || !(Math.Abs(z) > 0.999999)) return (outer, holes);

        // A split face carries the arc list of the source face. Match only runs on this region.
        var regionArcs = new List<Internal.Arc>();
        foreach (var ring in holes.Prepend(outer))
        {
            var occupied = new HashSet<int>();
            foreach (var run in Geometry.ArcRuns.FindArcRunsCurrent(ring, arcs))
            {
                for (int i = 0; i < run.Steps; i++)
                    if (!occupied.Add((run.First + i) % ring.Count)) return (outer, holes);
                regionArcs.Add(run.Arc);
            }
        }
        return IfcExporter.TryResampleArcsCurrent(outer, holes, regionArcs,
            out var curvedOuter, out var curvedHoles, out _) ? (curvedOuter, curvedHoles) : (outer, holes);
    }

    private static bool AddFacets(GeoFace face, List<FixtureFacet> facets)
    {
        if (face.OuterVertices is not { Count: >= 3 } outer
            || face.InnerLoops?.Count > (face.InnerVertices?.Count ?? 0)) return false;
        var holes = face.InnerVertices ?? [];
        var contours = holes.Prepend(outer).ToList();
        if (contours.Any(loop => loop.Count < 3 || loop.Any(p => p.Length != 3 || !p.All(double.IsFinite))))
            return false;
        // An edge-on plane has no area in plan. Noise in the placed vertices can otherwise
        // put its two projected sides on opposite sides of an actual silhouette edge.
        if (face is { PlaneSurface: true, Normal: [var nx, var ny, var nz] }
            && Math.Abs(nz) <= 1e-9 && nx * nx + ny * ny > 1e-12)
            return true;
        (outer, holes) = ResampleFixtureArcs(face, outer, holes);
        contours = holes.Prepend(outer).ToList();
        var projected = contours.Select(loop => loop.Select(InPlan).ToList()).ToList();
        if (holes.Count == 0 && (face.PlaneSurface || outer.Count == 3))
        {
            AddFixtureFacet(outer, projected[0], facets, face.GeometryNode, FixtureMarker(face), face.GeometryStyle);
            return true;
        }

        var world = contours.SelectMany(loop => loop).ToArray();
        var plan = projected.SelectMany(loop => loop).ToArray();
        if (face.Normal is not { Length: 3 } normal || !normal.All(double.IsFinite)
            || normal.All(value => value == 0)) return false;
        // A curved patch can fold over itself in plan. Triangulate its native ring in the
        // dominant plane of the patch normal, then project the individual triangles.
        int axis = Array.IndexOf(normal, normal.MaxBy(value => Math.Abs(value)));
        var local = world.Select(p => (X: p[(axis + 1) % 3], Y: p[(axis + 2) % 3])).ToArray();
        int offset = 0;
        var indices = contours.Select(loop =>
        {
            var range = Enumerable.Range(offset, loop.Count).ToArray();
            offset += loop.Count;
            return range;
        }).ToArray();
        var outerFlags = new bool[indices.Length];
        outerFlags[0] = true;
        double outerArea = Math.Abs(SignedArea(indices[0].Select(index => local[index]).ToList()));
        if (outerArea < 1e-12) return true;
        double expected = outerArea - indices.Skip(1).Sum(loop =>
            Math.Abs(SignedArea(loop.Select(index => local[index]).ToList())));
        double area = 0;
        foreach (var (a, b, c) in GeTess.TriangulateProfile(local, indices, outerFlags))
        {
            area += Math.Abs(SignedArea([local[a], local[b], local[c]]));
            AddFixtureFacet([world[a], world[b], world[c]], [plan[a], plan[b], plan[c]], facets,
                face.GeometryNode, FixtureMarker(face), face.GeometryStyle);
        }
        return expected > 0 && Math.Abs(area - expected) <= 1e-7 * outerArea;
    }

    private static bool MeshFixtureSolid(GeometryData geometry, GeoBrepSolid solid, List<FixtureFacet> facets)
    {
        var source = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
        int id = source[0].GeometryNode;
        if (id <= 0 || source.Any(face => face.GeometryNode != id)
            || geometry.MeshNodes?.Where(node => node.Node == id && !node.Ghost).Take(2).ToArray()
                is not [var meshNode]
            || meshNode.Placement is not { Length: 12 } placement
            || !ElementBuilder.IsRigidPlacement(placement)) return false;

        var markers = meshNode.Faces.Select(face => (uint)face.Marker).ToHashSet();
        if (source.Any(face => !markers.Contains(face.SourceFace != 0 ? face.SourceFace : face.MeshMarker)))
            return false;

        // Some curved trims fold across a projection of the dense polygons. In that case use
        // the same authored surface and edge sampler used to mesh the node for export.
        const double lod = 0.2;
        bool freeform = meshNode.Faces.Any(FreeformSolid.IsFreeform);
        var sampler = freeform ? FreeformSolid.Create(meshNode.Faces, lod, meshNode.Diagonal) : null;
        if (freeform && sampler == null) return false;
        foreach (var face in meshNode.Faces)
        {
            bool ok = FreeformSolid.IsFreeform(face) ? sampler!.TryMesh(face, out var mesh)
                : FaceMesher.TryMesh(GRepParserV2.WithSamples(face, lod, meshNode.Diagonal, sampler),
                    lod, meshNode.Diagonal, out mesh);
            if (!ok) return false;
            var world = mesh.Vertices.Select(point => ElementBuilder.TransformGeometryPoint(point, placement)).ToArray();
            if (world.Any(point => !point.All(double.IsFinite))) return false;
            var plan = world.Select(InPlan).ToArray();
            var styles = source.Where(item => FixtureMarker(item) == (uint)face.Marker)
                .Select(item => item.GeometryStyle).Distinct().Take(2).ToArray();
            int styleId = styles is [var uniqueStyle] ? uniqueStyle : 0;
            foreach (var triangle in mesh.Triangles)
                AddFixtureFacet([world[triangle[0]], world[triangle[1]], world[triangle[2]]],
                    [plan[triangle[0]], plan[triangle[1]], plan[triangle[2]]], facets, id, (uint)face.Marker, styleId);
        }
        return facets.Count > 0;
    }

    private static uint FixtureMarker(GeoFace face) => face.SourceFace != 0 ? face.SourceFace : face.MeshMarker;

    private static void AddFixtureFacet(List<double[]> vertices, List<(double X, double Y)> ring,
        List<FixtureFacet> facets, int node, uint marker, int styleId = 0)
    {
        double signed = SignedArea(ring);
        if (Math.Abs(signed) < 1e-8) return;
        if (signed < 0)
        {
            vertices = [.. vertices.AsEnumerable().Reverse()];
            ring.Reverse();
        }
        facets.Add(new(vertices, ring, ring.Min(p => p.X), ring.Min(p => p.Y),
            ring.Max(p => p.X), ring.Max(p => p.Y), vertices.Max(p => p[2]), node, marker, styleId));
    }

    private static (double X, double Y) InPlan(double[] point) =>
        (point[0] * FeetToMillimetres, point[1] * FeetToMillimetres);
}
