namespace RvtIO.Print;

using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;

public static partial class ElevationPrinter
{
    internal sealed record CastShadow(double Light, List<List<(double X, double Y)>> Rings,
        List<List<(double X, double Y)>> Openings);

    internal sealed record VisibleSiteFacets(IReadOnlySet<List<(double X, double Y)>> Sources,
        List<List<(double X, double Y)>> Rings, List<List<(double X, double Y)>> Shade, double Light);

    internal sealed class ElevationShadows(double[] h, double[] v, double[] d, double shiftX, double shiftY, double light)
    {
        private const double PlaneTolerance = 0.01; // mm
        private readonly List<ShadowCaster> _casters = [];
        private readonly List<Receiver> _receivers = [];
        private readonly List<VisibleFacet> _visibleFacets = [];
        private readonly List<VisibleFacet> _unlitFacets = [];
        private readonly List<VisibleFacet> _terrainFacets = [];
        private readonly List<VisibleFacet> _planting = [];
        private readonly List<VisibleFacet> _entourage = [];
        private readonly List<VisibleFacet> _modelOccluders = [];
        private TerrainOcclusion? _terrain;
        internal TerrainOcclusion Terrain => _terrain ??= new(h, v, d, _terrainFacets);
        private sealed record ShadowCaster(List<double[]> Outer, List<List<double[]>> Holes,
            (double X0, double Y0, double X1, double Y1) Bounds, double MinDepth, bool SiteOnly, bool ProjectsToSoilCut,
            bool GroundOnly, int? RoofId, bool VerifiedOpaque, bool CastsOnVisiblePlanting, int? RetainedPlantId,
            bool ClipOnTerrain, double MinimumDepthGap);
        private sealed record Receiver(List<(double X, double Y)> Face, GeoFace Geometry,
            double A, double B, double C, double MaxDepth, bool Site,
            (double X0, double Y0, double X1, double Y1) LightBounds, VisibleFacet? Facet = null, bool SoilCut = false,
            bool Terrain = false, bool RoundShaft = false, int? RoofId = null, bool MeshFacet = false,
            bool ReceivesOffscreenPlantShadows = false, int? RetainedPlantId = null);

        internal sealed record VisibleFacet(List<(double X, double Y)> Points, double Dx, double Dy, double Offset,
            (double X0, double Y0, double X1, double Y1) Bounds, bool MasksModel = false)
        {
            internal double DepthAt((double X, double Y) p) => Dx * p.X + Dy * p.Y + Offset;
        }

        internal static ElevationShadows? Create((double Azimuth, double Altitude, int GroundLevel, int Intensity)? sun,
            double[] h, double[] v, double[] d)
        {
            if (sun is not { Intensity: > 0 } settings
                || ViewRelativeShift(settings.Azimuth, settings.Altitude) is not { } shift) return null;
            return new(h, v, d, shift.X, shift.Y, 1 - settings.Intensity / 100.0);
        }

        internal ElevationShadows ForSiteSolid() => new(h, v, d, shiftX, shiftY, light);

        internal void AddSiteSolidFacet(List<(double X, double Y)> ring, GeoFace face, List<double[]> corners,
            List<List<(double X, double Y)>>? holes)
        {
            int first = _visibleFacets.Count;
            AddOccluder(_visibleFacets, h, v, d, ring, face.Normal, corners[0], Dot(corners[0], d), holes);
            if (!face.PlaneSurface || Dot(face.Normal, d) >= -1e-9) return;

            // Use the triangulated pieces both for visibility and as receivers, including concave faces and openings.
            for (int i = first; i < _visibleFacets.Count; i++)
            {
                var facet = _visibleFacets[i];
                AddPlanarReceiver(facet.Points, face, corners, facet, shadeBackFaces: true);
            }
        }

        internal static (double X, double Y)? ViewRelativeShift(double azimuth, double altitude)
        {
            // The view-relative angles describe the light in screen coordinates, even in a plan.
            // Rays enter the scene along the view depth and cast in the opposite screen direction.
            double forward = -Math.Cos(azimuth) * Math.Cos(altitude);
            if (!(forward > 1e-9)) return null;
            return (Math.Sin(azimuth) * Math.Cos(altitude) / forward, Math.Sin(altitude) / forward);
        }

        internal void AddReceiver(List<(double X, double Y)> points, GeoFace face, double depth, bool roundShaft = false)
        {
            if (Dot(face.Normal, d) < 0 && (face.InnerLoops is not { Count: > 0 }
                || face.InnerVertices is { Count: > 0 }))
                _receivers.Add(new(points, face, 0, 0, depth, depth, false,
                    Bounds(points.Select(p => (p.X + shiftX * depth, p.Y + shiftY * depth))), RoundShaft: roundShaft));
        }

        internal void AddPlanarModelReceiver(List<(double X, double Y)> points, GeoFace face, List<double[]> corners,
            bool meshFacet)
        {
            if (face.InnerLoops is not { Count: > 0 } || face.InnerVertices is { Count: > 0 })
                AddPlanarReceiver(points, face, corners, null, site: false, meshFacet: meshFacet);
        }

        internal void AddRoofReceiver(List<(double X, double Y)> points, GeoFace face, List<double[]> corners, int roofId) =>
            AddPlanarReceiver(points, face, corners, null, roofId: roofId, site: false);

        internal void AddTerrainReceiver(List<(double X, double Y)> points, GeoFace face, List<double[]> corners,
            bool placed = true)
        {
            // shortcut: preserve the existing projection for complex faces until their holes and concave outlines are tessellated.
            if (!SupportsTerrainFacet(points, face))
            {
                AddPlanarReceiver(points, face, corners, null);
                return;
            }

            var facet = CreateVisibleFacet(h, v, d, points, face, corners);
            if (facet == null) return;
            if (placed) facet = facet with { MasksModel = true };
            _terrainFacets.Add(facet);
            AddPlanarReceiver(points, face, corners, facet, terrain: true);
        }

        private static bool SupportsTerrainFacet(List<(double X, double Y)> points, GeoFace face) =>
            face.InnerLoops is not { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
            && (points.Count <= 3 || Sides(points).All(side => points.All(point =>
                side.X * point.X + side.Y * point.Y + side.C >= -PlaneTolerance)));

        internal List<(double X, double Y)>? AddSoilCutReceiver(
            (double X0, double Y0, double X1, double Y1) crop, double depth, double baseY)
        {
            double bottom = Math.Max(baseY, crop.Y0);
            if (!(crop.Y1 > bottom && crop.X1 > crop.X0)) return null;
            List<(double X, double Y)> ring =
                [(crop.X0, bottom), (crop.X1, bottom), (crop.X1, crop.Y1), (crop.X0, crop.Y1)];
            var corners = ring.Select(point => Enumerable.Range(0, 3)
                .Select(axis => point.X * h[axis] + point.Y * v[axis] + depth * d[axis]).ToArray()).ToList();
            var face = new GeoFace { Normal = [-d[0], -d[1], -d[2]] };
            AddPlanarReceiver(ring, face, corners, null, soilCut: true);
            return ring;
        }

        internal void AddVisibleFacet(List<(double X, double Y)> points, GeoFace face, List<double[]> corners,
            bool planting = false, bool twoSidedBillboard = false, bool receivesShadow = true,
            bool receivesOffscreenPlantShadows = false, int? retainedPlantId = null, bool entourageMesh = false,
            bool shadeBackFaces = false)
        {
            var facet = CreateVisibleFacet(h, v, d, points, face, corners);
            if (facet == null) return;
            _visibleFacets.Add(facet);
            if (planting) _planting.Add(facet);
            if (twoSidedBillboard || entourageMesh) _entourage.Add(facet);
            if (receivesShadow)
                AddPlanarReceiver(points, face, corners, facet, shadeBackFaces: twoSidedBillboard || shadeBackFaces,
                    receivesOffscreenPlantShadows: receivesOffscreenPlantShadows, retainedPlantId: retainedPlantId);
        }

        internal static VisibleFacet? CreateVisibleFacet(double[] h, double[] v, double[] d,
            List<(double X, double Y)> points, GeoFace face, List<double[]> corners)
        {
            double nz = Dot(face.Normal, d);
            if (Math.Abs(nz) < 1e-9) return null;
            return new(points, -Dot(face.Normal, h) / nz, -Dot(face.Normal, v) / nz,
                Dot(face.Normal, corners[0]) / nz, Bounds(points));
        }

        internal static Dictionary<byte, List<List<(double X, double Y)>>>? VisiblePlantTones(
            List<VisibleFacet> facets, Dictionary<VisibleFacet, (int Owner, byte Gray)> tones,
            out Dictionary<int, Dictionary<byte, List<List<(double X, double Y)>>>> trees)
        {
            trees = [];
            if (tones.Count == 0) return null;
            facets.Sort((left, right) => left.Bounds.X0.CompareTo(right.Bounds.X0));
            var result = new Dictionary<byte, List<List<(double X, double Y)>>>();
            foreach (var (facet, (owner, gray)) in tones)
            {
                var visible = VisibleParts(facet, facets);
                if (visible.Count == 0) continue;
                if (!result.TryGetValue(gray, out var rings)) result.Add(gray, rings = []);
                rings.AddRange(visible);
                if (!trees.TryGetValue(owner, out var palette)) trees.Add(owner, palette = []);
                if (!palette.TryGetValue(gray, out var panels)) palette.Add(gray, panels = []);
                panels.AddRange(visible);
            }
            return result;
        }

        internal sealed class WallPaintVisibility(double[] h, double[] v, double[] d)
        {
            private readonly List<(VisibleFacet Facet, (double Depth, int Index) Order, bool Oblique, bool Roof)> _covers = [];
            private readonly List<(VisibleFacet Facet, (double Depth, int Index) Order, bool Oblique, bool RoofOnly)> _faces = [];

            internal void Add(List<(double X, double Y)> points, GeoFace face, List<double[]> corners,
                double depth, int faceIndex, List<List<(double X, double Y)>>? holes, bool oblique,
                bool roofCover = false)
            {
                if (CreateVisibleFacet(h, v, d, points, face, corners) is not { } facet) return;
                var order = (-depth, faceIndex);
                if (!roofCover)
                {
                    bool cap = face.Normal[2] > 1e-9;
                    _faces.Add((facet, order, oblique, cap));
                    if (cap) return;
                }
                var triangles = new List<VisibleFacet>();
                AddOccluder(triangles, h, v, d, points, face.Normal, corners[0], depth, holes);
                foreach (var triangle in triangles)
                    _covers.Add((triangle, order, oblique, roofCover));
            }

            internal Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>? ClippedFaces()
            {
                if (!_covers.Any(cover => cover.Oblique)) return null;
                var covers = _covers.OrderBy(cover => cover.Facet.Bounds.X0).ToList();
                var clipped = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
                foreach (var (facet, order, oblique, roofOnly) in _faces)
                {
                    // Surfaces painted later already hide the fill. Earlier surfaces need a per-point depth comparison.
                    var earlier = covers.Where(cover => (!roofOnly || cover.Roof)
                        && (oblique || cover.Oblique) && cover.Order.CompareTo(order) < 0)
                        .Select(cover => cover.Facet);
                    var visible = VisibleParts(facet, earlier);
                    if (visible.Count != 1 || !ReferenceEquals(visible[0], facet.Points))
                        clipped.Add(facet.Points, visible);
                }
                return clipped.Count > 0 ? clipped : null;
            }
        }

        internal sealed class TerrainOcclusion(double[] h, double[] v, double[] d, List<VisibleFacet>? facets = null)
        {
            private readonly List<VisibleFacet> _terrain = facets ?? [];
            private readonly List<VisibleFacet> _targets = [];

            internal void AddSurface(List<(double X, double Y)> points, GeoFace face, List<double[]> corners)
            {
                if (SupportsTerrainFacet(points, face) && CreateVisibleFacet(h, v, d, points, face, corners) is { } facet)
                    _terrain.Add(facet with { MasksModel = true });
            }

            internal void AddTarget(List<(double X, double Y)> points, GeoFace face, List<double[]> corners)
            {
                double origin = Dot(face.Normal, corners[0]);
                if (corners.All(corner => Math.Abs(Dot(face.Normal, corner) - origin) < 1e-6)
                    && CreateVisibleFacet(h, v, d, points, face, corners) is { } facet)
                    _targets.Add(facet);
            }

            internal IReadOnlyList<VisibleFacet> Facets => _terrain;

            internal void Sort() => _terrain.Sort((a, b) => a.Bounds.X0.CompareTo(b.Bounds.X0));

            internal Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>? ClippedFaces()
            {
                var terrain = _terrain.Where(facet => facet.MasksModel).ToList();
                if (terrain.Count == 0) return null;
                var result = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
                foreach (var target in _targets)
                {
                    var visible = VisibleParts(target, terrain);
                    if (visible.Count != 1 || !ReferenceEquals(visible[0], target.Points))
                        result.Add(target.Points, visible);
                }
                return result.Count > 0 ? result : null;
            }

            internal List<CollectedEdge> ClipEdges(List<CollectedEdge> edges, bool cut, bool requireFace = true)
            {
                if (!_terrain.Any(facet => facet.MasksModel)) return edges;
                var result = new List<CollectedEdge>(edges.Count);
                foreach (var edge in edges)
                {
                    if (edge.IsCut || requireFace && edge.FaceA < 0 || edge.ViewLineStyleId != 0 || edge.NearDepth is not double depth
                        || cut && edge.CategoryId is not ((int)BuiltInCategory.OST_BuildingPad
                            or (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_StructuralFoundation))
                    {
                        result.Add(edge);
                        continue;
                    }
                    var bounds = (Math.Min(edge.X1, edge.X2), Math.Min(edge.Y1, edge.Y2),
                        Math.Max(edge.X1, edge.X2), Math.Max(edge.Y1, edge.Y2));
                    // shortcut: clip only where terrain is ahead of the entire edge until edge endpoints carry depth.
                    var covers = TerrainCover(bounds, depth).ToList();
                    if (covers.Count == 0) result.Add(edge);
                    else result.AddRange(VisibleTerrainEdges([edge], covers, [], coverBoundary: false));
                }
                return result;
            }

            private IEnumerable<List<(double X, double Y)>> TerrainCover(
                (double X0, double Y0, double X1, double Y1) bounds, double depth)
            {
                foreach (var facet in _terrain)
                {
                    var other = facet.Bounds;
                    if (other.X0 > bounds.X1) break;
                    if (!facet.MasksModel || other.X1 < bounds.X0 || other.Y1 < bounds.Y0 || other.Y0 > bounds.Y1)
                        continue;
                    double Difference((double X, double Y) point) => depth - facet.DepthAt(point) - PlaneTolerance;
                    var cover = ClipHalfPlane(facet.Points, p => Difference(p) > 0, Difference);
                    if (HasArea(cover)) yield return cover;
                }
            }
        }

        internal sealed class TerrainOutlines(double[] h, double[] v, double[] d,
            double[] origin, double? farDepth, bool sectionPerimeters = false, bool elevationPerimeters = false)
        {
            private readonly List<VisibleFacet> _covers = [];
            private readonly List<VisibleFacet>? _perimeterFacets = elevationPerimeters ? [] : null;
            private readonly record struct TerrainEdgeKey((long, long, long) A, (long, long, long) B)
            {
                internal static TerrainEdgeKey From(double[] a, double[] b)
                {
                    var first = Vertex(a);
                    var second = Vertex(b);
                    return first.CompareTo(second) < 0 ? new(first, second) : new(second, first);
                }

                internal static (long, long, long) Vertex(double[] point) =>
                    ((long)Math.Round(point[0] / PlaneTolerance), (long)Math.Round(point[1] / PlaneTolerance),
                        (long)Math.Round(point[2] / PlaneTolerance));
            }

            private readonly Dictionary<TerrainEdgeKey,
                (double[] A, double[] B, VisibleFacet Facet, int Facing, int Owner, bool Shared, bool Standalone,
                    (long, long, long) ThirdVertex)> _edges = [];
            private readonly HashSet<(int Owner, TerrainEdgeKey Edge)> _padBoundaries = [];
            private readonly double _nearDepth = Dot(origin, d);

            internal void AddSurface(GeoFace face, List<double[]> triangle, int owner, bool standaloneSurface = true)
            {
                if (triangle.Count != 3 || face.InnerLoops is { Count: > 0 } || face.InnerVertices is { Count: > 0 })
                    return;
                var ring = ClipBehind(triangle, origin, d);
                if (farDepth is double far) ring = ClipToDepth(ring, d, far).Ring;
                if (ring.Count < 3) return;
                var points = ring.Select(point => (Dot(point, h), Dot(point, v))).ToList();
                if (!HasArea(points) || CreateVisibleFacet(h, v, d, points, face, ring) is not { } facet) return;
                _covers.Add(facet);
                _perimeterFacets?.Add(facet);

                // Adjacent terrain triangles outline their shared edge where the surface folds away from the view.
                int facing = Dot(face.Normal, d) < 0 ? 1 : 2;
                for (int i = 0; i < triangle.Count; i++)
                {
                    var a = triangle[i];
                    var b = triangle[(i + 1) % triangle.Count];
                    var key = TerrainEdgeKey.From(a, b);
                    var thirdVertex = elevationPerimeters ? TerrainEdgeKey.Vertex(triangle[(i + 2) % triangle.Count]) : default;
                    if (_edges.TryGetValue(key, out var previous))
                    {
                        // Coincident copies of a triangle do not close its perimeter.
                        if (elevationPerimeters && previous.ThirdVertex == thirdVertex && previous.Facing == facing)
                            continue;
                        _edges[key] = (previous.A, previous.B, previous.Facet, previous.Facing | facing,
                            previous.Owner, true, previous.Standalone, previous.ThirdVertex);
                    }
                    else
                        _edges.Add(key, (a, b, facet, facing, owner, false, standaloneSurface, thirdVertex));
                }
            }

            internal void AddPadBoundary(int constrainedSurfaceId, IReadOnlyList<GeoFace> faces)
            {
                var perimeter = new Dictionary<TerrainEdgeKey, bool>();
                foreach (var face in faces)
                {
                    if (face.OuterVertices is not { Count: 3 } triangle
                        || triangle.Any(point => point.Length != 3 || !point.All(double.IsFinite))) continue;
                    bool projectsArea = Math.Abs(Dot(face.Normal, d)) > 1e-10;
                    var corners = triangle.Select(point => point.Select(value => value * FeetToMillimetres).ToArray()).ToArray();
                    for (int i = 0; i < corners.Length; i++)
                    {
                        var key = TerrainEdgeKey.From(corners[i], corners[(i + 1) % corners.Length]);
                        if (!perimeter.TryAdd(key, projectsArea)) perimeter[key] = false;
                    }
                }
                // The pad rim joins a visible skirt to a boundary of its constraining surface.
                foreach (var (edge, projectsArea) in perimeter)
                    if (projectsArea) _padBoundaries.Add((constrainedSurfaceId, edge));
            }

            internal void AddModelOccluder(List<(double X, double Y)> points, double[] normal, double[] corner,
                double depth, List<List<(double X, double Y)>>? holes) =>
                AddOccluder(_covers, h, v, d, points, normal, corner, depth, holes);

            internal IEnumerable<CollectedEdge> Project(List<List<(double X, double Y)>> ground)
            {
                _covers.Sort((a, b) => a.Bounds.X0.CompareTo(b.Bounds.X0));
                foreach (var (key, (a, b, source, facing, owner, shared, standalone, _)) in _edges)
                {
                    bool terrainPerimeter = (sectionPerimeters || elevationPerimeters) && standalone && facing == 1;
                    bool padRim = !sectionPerimeters && _padBoundaries.Contains((owner, key));
                    bool visibleBoundary = !shared && (terrainPerimeter || padRim);
                    if (!visibleBoundary && (sectionPerimeters || facing != 3)) continue;
                    double da = Dot(a, d), delta = Dot(b, d) - da;
                    double start = 0, end = 1;
                    if (Math.Abs(delta) < 1e-9)
                    {
                        if (da < _nearDepth || da > farDepth) continue;
                    }
                    else
                    {
                        double nearT = (_nearDepth - da) / delta;
                        double farT = ((farDepth ?? double.PositiveInfinity) - da) / delta;
                        start = Math.Max(0, Math.Min(nearT, farT));
                        end = Math.Min(1, Math.Max(nearT, farT));
                        if (end - start <= 1e-9) continue;
                    }
                    double x = Dot(a, h), y = Dot(a, v), dx = Dot(b, h) - x, dy = Dot(b, v) - y;
                    var edge = new CollectedEdge(x + dx * start, y + dy * start, x + dx * end, y + dy * end,
                        0, 0, -1, -1, 0, 0, 0, 0, false, (int)BuiltInCategory.OST_Topography);
                    var masks = ground.Concat(NearerFacetMasks(edge, source, _covers));
                    bool skyPerimeter = _perimeterFacets != null && terrainPerimeter && !shared && !padRim;
                    if (skyPerimeter)
                    {
                        if (PlanPrinter.SignedArea(source.Points) < 0)
                            edge = edge with { X1 = edge.X2, Y1 = edge.Y2, X2 = edge.X1, Y2 = edge.Y1 };

                        // A projected site facet or the cut ground can occupy the sky side of the edge.
                        double left = Math.Min(edge.X1, edge.X2), right = Math.Max(edge.X1, edge.X2);
                        double bottom = Math.Min(edge.Y1, edge.Y2), top = Math.Max(edge.Y1, edge.Y2);
                        masks = masks.Concat(_perimeterFacets!.Where(facet => facet.Bounds.X0 <= right
                            && facet.Bounds.X1 >= left && facet.Bounds.Y0 <= top && facet.Bounds.Y1 >= bottom)
                            .Select(facet => facet.Points)).Select(Counterclockwise);
                    }
                    foreach (var span in VisibleTerrainEdges([edge], masks, [], coverBoundary: false,
                        coverOppositeEdges: skyPerimeter))
                        if (Math.Abs(span.X2 - span.X1) + Math.Abs(span.Y2 - span.Y1) > PlaneTolerance)
                            yield return span;
                }

                static List<(double X, double Y)> Counterclockwise(List<(double X, double Y)> points) =>
                    PlanPrinter.SignedArea(points) >= 0 ? points : points.AsEnumerable().Reverse().ToList();
            }
        }

        internal sealed class SiteCreases(double[] h, double[] v, double[] d, double[] origin, double? farDepth)
        {
            private readonly List<VisibleFacet> _covers = [];
            private readonly Dictionary<((long, long, long), (long, long, long)), SharedEdge> _edges = [];

            private sealed record SharedEdge(double[] A, double[] B, GeoFace First,
                GeoFace? Second = null, bool Ambiguous = false);

            internal void AddFacet(GeoFace face, List<double[]> world, List<double[]> visible,
                List<(double X, double Y)> ring, double area)
            {
                if (Math.Abs(area) > 1e-6 && CreateVisibleFacet(h, v, d, ring, face, visible) is { } facet)
                {
                    if (face.InnerVertices is { Count: > 0 } holes)
                    {
                        var projected = holes.Select(hole =>
                        {
                            var clipped = ClipBehind(hole.Select(point => new[] { point[0] * FeetToMillimetres,
                                point[1] * FeetToMillimetres, point[2] * FeetToMillimetres }).ToList(), origin, d);
                            if (farDepth is double far) clipped = ClipToDepth(clipped, d, far).Ring;
                            return clipped.Select(point => (Dot(point, h), Dot(point, v))).ToList();
                        }).Where(HasArea).ToList();
                        AddOccluder(_covers, h, v, d, ring, face.Normal, visible[0], facet.Offset, projected);
                    }
                    else _covers.Add(facet);
                }

                if (!face.PlaneSurface || face.MeshMarker == 0) return;
                AddEdges(world);
                if (face.InnerVertices is { Count: > 0 } inner)
                    foreach (var loop in inner)
                        AddEdges(loop.Select(point => new[] { point[0] * FeetToMillimetres,
                            point[1] * FeetToMillimetres, point[2] * FeetToMillimetres }).ToList());

                void AddEdges(List<double[]> loop)
                {
                    for (int i = 0; i < loop.Count; i++)
                    {
                        var a = loop[i];
                        var b = loop[(i + 1) % loop.Count];
                        var first = Vertex(a);
                        var second = Vertex(b);
                        if (first == second) continue;
                        var key = first.CompareTo(second) < 0 ? (first, second) : (second, first);
                        if (_edges.TryGetValue(key, out var edge))
                            _edges[key] = edge.Second == null ? edge with { Second = face } : edge with { Ambiguous = true };
                        else _edges.Add(key, new(a, b, face));
                    }
                }

                static (long, long, long) Vertex(double[] point) =>
                    ((long)Math.Round(point[0] / PlaneTolerance), (long)Math.Round(point[1] / PlaneTolerance),
                        (long)Math.Round(point[2] / PlaneTolerance));
            }

            internal IEnumerable<CollectedEdge> Project(IReadOnlyList<CollectedEdge> outlines, GeometryData geometry)
            {
                _covers.Sort((left, right) => left.Bounds.X0.CompareTo(right.Bounds.X0));
                double near = Dot(origin, d), far = farDepth ?? double.PositiveInfinity;
                foreach (var (a, b, first, second, ambiguous) in _edges.Values)
                {
                    // Only a junction between distinct planar BRep faces can be an authored crease.
                    if (ambiguous || second == null
                        || (first.GeometryNode, first.MeshMarker) == (second.GeometryNode, second.MeshMarker)
                        || Math.Abs(Dot(first.Normal, second.Normal)) >= 1 - 1e-6) continue;

                    foreach (var span in VisibleSpans(a, b)) yield return span;
                }

                foreach (var path in CircularTrimArcs(geometry))
                    for (int i = 1; i < path.Length; i++)
                        foreach (var span in VisibleSpans(path[i - 1], path[i])) yield return span;

                IEnumerable<CollectedEdge> VisibleSpans(double[] a, double[] b)
                {
                    double depth = Dot(a, d), depthDelta = Dot(b, d) - depth;
                    if (DepthInterval(depth, depthDelta, near, far) is not { } interval) yield break;
                    var (lo, hi) = interval;
                    double x = Dot(a, h), y = Dot(a, v), dx = Dot(b, h) - x, dy = Dot(b, v) - y;
                    if ((Math.Abs(dx) + Math.Abs(dy)) * (hi - lo) < PlaneTolerance) yield break;
                    var edge = new CollectedEdge(x + dx * lo, y + dy * lo, x + dx * hi, y + dy * hi,
                        0, 0, -1, -1, 0, 0, 0, 0, false, (int)BuiltInCategory.OST_Site);
                    var covers = NearerFacetMasks(edge, null, _covers, depth + depthDelta * lo, depth + depthDelta * hi);
                    foreach (var span in VisibleTerrainEdges([edge], covers, [], coverBoundary: false))
                    foreach (var uncovered in UncoveredCollinearSpans(span, outlines, PlaneTolerance))
                        yield return uncovered;
                }
            }

            private static IEnumerable<double[][]> CircularTrimArcs(GeometryData geometry)
            {
                if (geometry is not { MeshNodes: { Count: > 0 } nodes, PlacedSymbolClipped: false,
                    PlacedSymbolBox: false, UnresolvedSymbol: false, UntriangulatedFaces: 0 }) yield break;
                foreach (var node in nodes)
                {
                    if (node.Ghost || !node.Faces.Any(face => face.Revolved != null || face.SurfaceKind == SurfaceKind.Cylinder)
                        || node.Placement is { } placement
                        && (placement.Length != 12 || !ElementBuilder.IsRigidPlacement(placement))) continue;
                    var edges = node.Faces.SelectMany(face => face.Loops.SelectMany(loop => loop.Coedges)
                        .Where(edge => edge.EdgeMarker >= 0).Select(edge => (Face: face, Edge: edge)))
                        .GroupBy(item => item.Edge.EdgeMarker);
                    foreach (var edge in edges)
                    {
                        if (edge.Take(3).ToArray() is not [var first, var second] || first.Face.Marker == second.Face.Marker
                            || first.Edge.Curve?.Arc is not { Radius: > 0 and < double.PositiveInfinity,
                                Center.Length: 3, Normal.Length: 3, Ref.Length: 3 } arc
                            || !(arc.End - arc.Start is > 1e-9 and <= 2 * Math.PI + 1e-6)
                            || !(IsRotationRing(first.Face, arc) || IsRotationRing(second.Face, arc)
                                || IsCylinderRim(first.Face, second.Face, arc)
                                || IsCylinderRim(second.Face, first.Face, arc))) continue;

                        var centre = Pt3.From(arc.Center);
                        var radial = Pt3.From(arc.Ref) * arc.Radius;
                        var tangent = Pt3.Cross(Pt3.From(arc.Normal), radial);
                        // Keep the chord error below a tenth of a model millimetre.
                        var angles = ArcSampler.ArcParams(arc.Radius, arc.Start, arc.End, 0.1 / FeetToMillimetres,
                            arc.End - arc.Start > ArcSampler.LargeArc);
                        var points = angles.Select(angle =>
                        {
                            var point = (centre + radial * Math.Cos(angle) + tangent * Math.Sin(angle)).ToArray();
                            if (node.Placement != null) point = ElementBuilder.TransformGeometryPoint(point, node.Placement);
                            return point.Select(value => value * FeetToMillimetres).ToArray();
                        }).ToArray();
                        if (points.All(point => point.All(double.IsFinite))) yield return points;
                    }
                }

                // A split along the profile itself has its circle normal perpendicular to the rotation axis.
                static bool IsRotationRing(BrFace face, Arc arc) =>
                    face.Revolved is { Axis: { Length: 3 } axis } && Math.Abs(Dot(axis, arc.Normal)) >= 1 - 1e-6;

                static bool IsCylinderRim(BrFace curved, BrFace flat, Arc arc) =>
                    flat.SurfaceKind == SurfaceKind.Plane && curved.SurfaceKind == SurfaceKind.Cylinder
                    && curved.Cylinder is { Axis.Length: 3 } cylinder
                    && Math.Abs(Dot(cylinder.Axis, arc.Normal)) >= 1 - 1e-6
                    && Math.Abs(cylinder.Radius - arc.Radius) <= PlaneTolerance / FeetToMillimetres;
            }
        }

        // Nearer facets of the whole proxy hide its farther wire edges, including edges
        // on the other side of the plane when a section shows an intersected proxy.
        internal static IEnumerable<CollectedEdge> ProjectVisibleEntourageWire(
            List<(List<double[]> Points, GeoFace Face, double Facing)> faces, double[] h, double[] v, double[] d)
        {
            var covers = new List<VisibleFacet>();
            foreach (var (corners, face, _) in faces)
            {
                var ring = corners.Select(point => (Dot(point, h), Dot(point, v))).ToList();
                if (HasArea(ring) && CreateVisibleFacet(h, v, d, ring, face, corners) is { } facet)
                    covers.Add(facet);
            }
            covers.Sort((left, right) => left.Bounds.X0.CompareTo(right.Bounds.X0));

            var meshEdges = new HashSet<(Pt3 A, Pt3 B)>();
            var inked = new HashSet<(long Ax, long Ay, long Bx, long By)>();
            foreach (var (corners, _, _) in faces)
            {
                for (int i = 0; i < corners.Count; i++)
                {
                    var a = corners[i];
                    var b = corners[(i + 1) % corners.Count];
                    var start = Pt3.From(a);
                    var end = Pt3.From(b);
                    if (meshEdges.Contains((end, start)) || !meshEdges.Add((start, end))) continue;
                    var edge = new CollectedEdge(Dot(a, h), Dot(a, v), Dot(b, h), Dot(b, v),
                        0, 0, -1, -1, 0, 0, 0, 0, false, (int)BuiltInCategory.OST_Entourage);
                    var projection = ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2);
                    if (projection.Ax == projection.Bx && projection.Ay == projection.By) continue;
                    var masks = NearerFacetMasks(edge, null, covers, Dot(a, d), Dot(b, d));
                    foreach (var span in VisibleTerrainEdges([edge], masks, [], coverBoundary: true))
                    {
                        var key = ProjectedEdgeKey(span.X1, span.Y1, span.X2, span.Y2);
                        if ((key.Ax != key.Bx || key.Ay != key.By) && inked.Add(key)) yield return span;
                    }
                }
            }
        }

        private static (double Lo, double Hi)? DepthInterval(double depth, double delta, double near, double far)
        {
            if (Math.Abs(delta) < 1e-9) return depth >= near && depth <= far ? (0, 1) : null;
            double nearT = (near - depth) / delta, farT = (far - depth) / delta;
            double lo = Math.Max(0, Math.Min(nearT, farT)), hi = Math.Min(1, Math.Max(nearT, farT));
            return lo < hi ? (lo, hi) : null;
        }

        private static IEnumerable<List<(double X, double Y)>> NearerFacetMasks(
            CollectedEdge edge, VisibleFacet? source, List<VisibleFacet> covers,
            double startDepth = 0, double endDepth = 0)
        {
            double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared < PlaneTolerance * PlaneTolerance) yield break;
            double depthSlope = (endDepth - startDepth) / lengthSquared;
            double left = Math.Min(edge.X1, edge.X2), right = Math.Max(edge.X1, edge.X2);
            double low = Math.Min(edge.Y1, edge.Y2), high = Math.Max(edge.Y1, edge.Y2);
            foreach (var cover in covers)
            {
                if (cover.Bounds.X0 > right) break;
                if (ReferenceEquals(source, cover) || cover.Bounds.X1 < left
                    || cover.Bounds.Y0 > high || cover.Bounds.Y1 < low) continue;
                // When only the edge projects, its endpoint depths define the depth along that line.
                double Difference((double X, double Y) point) =>
                    (source?.DepthAt(point) ?? startDepth + depthSlope *
                        ((point.X - edge.X1) * dx + (point.Y - edge.Y1) * dy))
                    - cover.DepthAt(point) - PlaneTolerance;
                var mask = ClipHalfPlane(cover.Points, p => Difference(p) > 0, Difference);
                if (HasArea(mask)) yield return mask;
            }
        }

        internal void AddModelOccluder(List<(double X, double Y)> points, double[] normal,
            double[] corner, double depth, List<List<(double X, double Y)>>? holes) =>
            AddOccluder(_modelOccluders, h, v, d, points, normal, corner, depth, holes);

        internal sealed class ProjectedFills(double[] h, double[] v, double[] d)
        {
            private readonly List<VisibleFacet> _panels = [];
            private readonly List<VisibleFacet> _covers = [];

            internal void AddPanel(List<(double X, double Y)> ring, GeoFace face, List<double[]> corners)
            {
                if (CreateVisibleFacet(h, v, d, ring, face, corners) is { } facet) _panels.Add(facet);
            }

            internal void AddSolidFace(List<(double X, double Y)> ring, GeoFace face, List<double[]> corners) =>
                AddOccluder(_panels, h, v, d, ring, face.Normal, corners[0], Dot(corners[0], d), null);

            internal void AddCover(List<(double X, double Y)> points, double[] normal, double[] corner,
                double depth, List<List<(double X, double Y)>>? holes) =>
                AddOccluder(_covers, h, v, d, points, normal, corner, depth, holes);

            internal SectionSiteProjection? ProjectSolids(List<(List<CollectedEdge> Edges, double Far)> outlines,
                IReadOnlyList<VisibleFacet>? terrain)
            {
                if (_panels.Count == 0) return null;
                if (terrain != null) _covers.AddRange(terrain.Where(facet => facet.MasksModel));
                _covers.Sort((a, b) => a.Bounds.X0.CompareTo(b.Bounds.X0));
                var rings = _panels.SelectMany(InFrontOfCovers).ToList();
                var edges = outlines.SelectMany(outline => outline.Edges.SelectMany(edge =>
                    VisibleTerrainEdges([edge], NearerFacetMasks(edge, null, _covers, outline.Far, outline.Far),
                        [], coverBoundary: false))).ToList();
                return new(rings, edges);
            }

            internal List<BillboardTone>? Project(IReadOnlyDictionary<List<(double X, double Y)>, AmbientPatch>? tones)
            {
                if (tones == null || _panels.Count == 0 || _covers.Count == 0) return null;
                _covers.Sort((a, b) => a.Bounds.X0.CompareTo(b.Bounds.X0));
                var result = new List<BillboardTone>();
                foreach (var panel in _panels)
                {
                    if (!tones.TryGetValue(panel.Points, out var tone)) continue;
                    var rings = InFrontOfCovers(panel);
                    if (rings.Count > 0) result.Add(new(rings, tone));
                }
                return result.Count > 0 ? result : null;
            }

            private List<List<(double X, double Y)>> InFrontOfCovers(VisibleFacet panel)
            {
                var backing = new List<List<(double X, double Y)>>();
                foreach (var cover in _covers)
                {
                    if (cover.Bounds.X0 >= panel.Bounds.X1) break;
                    if (cover.Bounds.X1 <= panel.Bounds.X0 || cover.Bounds.Y1 <= panel.Bounds.Y0
                        || cover.Bounds.Y0 >= panel.Bounds.Y1) continue;
                    double Gap((double X, double Y) point) => cover.DepthAt(point) - panel.DepthAt(point) - PlaneTolerance;
                    var farther = ClipHalfPlane(cover.Points, point => Gap(point) > 0, Gap);
                    if (HasArea(farther)) backing.Add(farther);
                }
                // Overpaint farther model faces while leaving nearer geometry and the existing site fill visible.
                return backing.Count == 0 ? [] : ClipRings(backing, VisibleParts(panel, _covers));
            }
        }

        private static void AddOccluder(List<VisibleFacet> occluders, double[] h, double[] v, double[] d,
            List<(double X, double Y)> points, double[] normal, double[] corner, double depth,
            List<List<(double X, double Y)>>? holes)
        {
            double nd = Dot(normal, d);
            double dx = 0, dy = 0;
            if (Math.Abs(nd) > 1e-10)
            {
                dx = -Dot(normal, h) / nd;
                dy = -Dot(normal, v) / nd;
                depth = Dot(normal, corner) / nd;
            }

            AddProjectedFacets(occluders, points, dx, dy, depth, holes);
        }

        internal static void AddProjectedFacets(List<VisibleFacet> facets, List<(double X, double Y)> points,
            double dx, double dy, double depth, List<List<(double X, double Y)>>? holes)
        {
            if (points.Count == 3 && holes is not { Count: > 0 })
            {
                facets.Add(new(points, dx, dy, depth, Bounds(points)));
                return;
            }

            var vertices = points.ToList();
            var loops = new List<int[]> { Enumerable.Range(0, points.Count).ToArray() };
            foreach (var hole in holes ?? [])
            {
                loops.Add(Enumerable.Range(vertices.Count, hole.Count).ToArray());
                vertices.AddRange(hole);
            }
            var outer = new bool[loops.Count];
            outer[0] = true;
            foreach (var (a, b, c) in GeTess.TriangulateProfile(vertices, loops, outer))
            {
                var triangle = new List<(double X, double Y)> { vertices[a], vertices[b], vertices[c] };
                facets.Add(new(triangle, dx, dy, depth, Bounds(triangle)));
            }
        }

        internal sealed class PlantingOutlines(double[] h, double[] v, double[] d, double viewPlaneDepth,
            ElevationShadows? shadows, TerrainOcclusion? terrain = null, double? farDepth = null)
        {
            private readonly List<Mesh> _trees = [];
            private readonly List<VisibleFacet> _model = [];

            internal sealed class Mesh(bool clipAtViewPlane)
            {
                internal bool ClipAtViewPlane { get; } = clipAtViewPlane;
                internal readonly List<VisibleFacet> Facets = [];
                internal readonly Dictionary<((long, long, long), (long, long, long)),
                    (double[] A, double[] B, VisibleFacet? Source)> Edges = [];
            }

            internal void AddFacet(Mesh tree, List<double[]> world, List<(double X, double Y)> ring, GeoFace face,
                List<double[]> corners)
            {
                var facet = HasArea(ring) ? CreateVisibleFacet(h, v, d, ring, face, corners) : null;
                if (facet != null) tree.Facets.Add(facet);
                for (int i = 0; i < world.Count; i++)
                {
                    var a = world[i];
                    var b = world[(i + 1) % world.Count];
                    var first = Key(a);
                    var second = Key(b);
                    var key = first.CompareTo(second) < 0 ? (first, second) : (second, first);
                    if (!tree.Edges.TryAdd(key, (a, b, facet))) tree.Edges[key] = default;
                }

                static (long, long, long) Key(double[] point) => ((long)Math.Round(point[0] / PlaneTolerance),
                    (long)Math.Round(point[1] / PlaneTolerance), (long)Math.Round(point[2] / PlaneTolerance));
            }

            internal void AddTree(Mesh tree)
            {
                if (tree.Facets.Count > 0) _trees.Add(tree);
            }

            internal void AddModelOccluder(List<(double X, double Y)> points, double[] normal,
                double[] corner, double depth, List<List<(double X, double Y)>>? holes)
            {
                if (shadows == null)
                    AddOccluder(_model, h, v, d, points, normal, corner, depth, holes);
            }

            internal List<CollectedEdge> ClipProjectedEdges(List<CollectedEdge> edges)
            {
                if (_trees.Count == 0) return edges;
                var covers = _trees.SelectMany(tree => tree.Facets).OrderBy(facet => facet.Bounds.X0).ToList();
                var visible = new List<CollectedEdge>(edges.Count);
                foreach (var edge in edges)
                {
                    if (edge is not { FaceA: >= 0, IsCut: false, ViewLineStyleId: 0, NearDepth: double depth })
                    {
                        visible.Add(edge);
                        continue;
                    }
                    var masks = NearerFacetMasks(edge, null, covers, depth, depth).ToList();
                    if (masks.Count == 0) visible.Add(edge);
                    else visible.AddRange(VisibleTerrainEdges([edge], masks, [], coverBoundary: false));
                }
                return visible;
            }

            internal IEnumerable<CollectedEdge> Project(List<List<(double X, double Y)>> ground)
            {
                if (_trees.Count == 0) yield break;
                var covers = (shadows?._modelOccluders ?? _model).Concat(_trees.SelectMany(tree => tree.Facets))
                    .Concat(terrain?.Facets.Where(facet => facet.MasksModel) ?? [])
                    .OrderBy(facet => facet.Bounds.X0).ToList();
                foreach (var tree in _trees)
                foreach (var (a, b, source) in tree.Edges.Values)
                {
                    if (a == null || b == null) continue;
                    if (source == null)
                    {
                        foreach (var span in EdgeOnBoundary(a, b, tree.ClipAtViewPlane, ground, covers))
                            yield return span;
                        continue;
                    }
                    double start = Dot(a, d) - viewPlaneDepth, end = Dot(b, d) - viewPlaneDepth;
                    if (tree.ClipAtViewPlane && start < 0 && end < 0) continue;
                    double x0 = Dot(a, h), y0 = Dot(a, v), x1 = Dot(b, h), y1 = Dot(b, v);
                    if (tree.ClipAtViewPlane && (start < 0 || end < 0))
                    {
                        double t = start / (start - end);
                        double x = x0 + t * (x1 - x0), y = y0 + t * (y1 - y0);
                        if (start < 0) (x0, y0) = (x, y);
                        else (x1, y1) = (x, y);
                    }
                    var edge = new CollectedEdge(x0, y0, x1, y1, 0, 0, -1, -1, 0, 0, 0, 0,
                        false, (int)BuiltInCategory.OST_Planting);
                    var masks = ground.Concat(NearerFacetMasks(edge, source, covers));
                    foreach (var span in VisibleTerrainEdges([edge], masks, [], coverBoundary: false))
                        yield return span;
                }
            }

            private IEnumerable<CollectedEdge> EdgeOnBoundary(double[] a, double[] b, bool clipAtViewPlane,
                List<List<(double X, double Y)>> ground, List<VisibleFacet> covers)
            {
                double depth = Dot(a, d), depthDelta = Dot(b, d) - depth;
                double near = clipAtViewPlane ? viewPlaneDepth : double.NegativeInfinity;
                double far = farDepth ?? double.PositiveInfinity;
                if (DepthInterval(depth, depthDelta, near, far) is not { } interval) yield break;
                var (lo, hi) = interval;
                double x = Dot(a, h), y = Dot(a, v), dx = Dot(b, h) - x, dy = Dot(b, v) - y;
                if (Math.Abs(dx) + Math.Abs(dy) < PlaneTolerance) yield break;
                var edge = new CollectedEdge(x + dx * lo, y + dy * lo, x + dx * hi, y + dy * hi,
                    0, 0, -1, -1, 0, 0, 0, 0, false, (int)BuiltInCategory.OST_Planting);
                var masks = ground.Concat(NearerFacetMasks(edge, null, covers,
                    depth + depthDelta * lo, depth + depthDelta * hi));
                foreach (var span in VisibleTerrainEdges([edge], masks, [], coverBoundary: false))
                    yield return span;
            }
        }

        internal VisibleSiteFacets? ClipSiteFacets(Dictionary<List<(double X, double Y)>, CastShadow>? shadows)
        {
            if (_planting.Count == 0 && _entourage.Count == 0) return null;
            var terrain = _planting.Count > 0 ? _terrainFacets.Where(facet => facet.MasksModel).ToList() : [];
            if (_modelOccluders.Count == 0 && terrain.Count == 0) return null;
            _modelOccluders.Sort((a, b) => a.Bounds.X0.CompareTo(b.Bounds.X0));
            var plantingCovers = terrain.Count == 0 ? _modelOccluders
                : _modelOccluders.Concat(terrain).OrderBy(facet => facet.Bounds.X0).ToList();
            var sources = new HashSet<List<(double X, double Y)>>();
            var rings = new List<List<(double X, double Y)>>();
            var shade = new List<List<(double X, double Y)>>();
            foreach (var facet in _planting) AddVisible(facet, plantingCovers);
            if (_entourage.Count > 0 && _modelOccluders.Count > 0)
            {
                var covers = _modelOccluders.Concat(_planting).OrderBy(facet => facet.Bounds.X0).ToList();
                foreach (var facet in _entourage) AddVisible(facet, covers);
            }
            return new(sources, rings, shade, light);

            void AddVisible(VisibleFacet facet, List<VisibleFacet> covers)
            {
                sources.Add(facet.Points);
                var visible = VisibleParts(facet, covers);
                rings.AddRange(visible);
                if (shadows?.GetValueOrDefault(facet.Points) is { } shadow)
                    shade.AddRange(visible.Count == 1 && ReferenceEquals(visible[0], facet.Points)
                        ? shadow.Rings : ClipRings(shadow.Rings, visible));
            }
        }

        private void AddPlanarReceiver(List<(double X, double Y)> points, GeoFace face, List<double[]> corners,
            VisibleFacet? facet, bool soilCut = false, bool terrain = false, bool shadeBackFaces = false, int? roofId = null,
            bool site = true, bool meshFacet = false, bool receivesOffscreenPlantShadows = false, int? retainedPlantId = null)
        {
            double nx = Dot(face.Normal, h), ny = Dot(face.Normal, v);
            double viewNormal = Dot(face.Normal, d);
            double nz = viewNormal - nx * shiftX - ny * shiftY;
            // A face shaded by its orientation receives direct light only on the side visible in the view.
            if (shadeBackFaces && facet != null && (viewNormal < 0 ? nz >= -1e-9 : nz <= 1e-9))
            {
                _unlitFacets.Add(facet);
                return;
            }
            // Foundation mesh facets can receive a verified model shadow from either side.
            if (!meshFacet && (facet == null || terrain) ? !(nz < -1e-9) : Math.Abs(nz) < 1e-9) return;
            // In light coordinates (u, v, depth), the receiving plane has depth A*u + B*v + C.
            var lightRing = corners.Select(point => LightCoordinates(point, 1)).ToList();
            _receivers.Add(new(points, face, -nx / nz, -ny / nz, Dot(face.Normal, corners[0]) / nz,
                lightRing.Max(point => point[2]), site, Bounds(lightRing.Select(point => (point[0], point[1]))),
                facet, soilCut, terrain, RoofId: roofId, MeshFacet: meshFacet,
                ReceivesOffscreenPlantShadows: receivesOffscreenPlantShadows, RetainedPlantId: retainedPlantId));
        }

        internal void AddCaster(GeoFace face, List<double[]> corners, bool siteOnly = false, bool planting = false,
            bool groundOnly = false, int? roofId = null, bool verifiedOpaque = false,
            bool castsOnVisiblePlanting = false, bool castsOnSoilCut = true, int? retainedPlantId = null,
            bool clipOnTerrain = false, double minimumProjectedOffset = 0)
        {
            if (face.InnerLoops is { Count: > 0 } && face.InnerVertices is not { Count: > 0 }) return;
            var outer = corners.Select(point => LightCoordinates(point, 1)).ToList();
            if (outer.Any(point => !point.All(double.IsFinite))) return;
            var holes = (face.InnerVertices ?? []).Select(ring =>
                ring.Select(point => LightCoordinates(point, FeetToMillimetres)).ToList()).ToList();
            if (holes.Any(ring => ring.Count < 3 || ring.Any(point => !point.All(double.IsFinite)))) return;
            // The foreground faces of the cut's planting projection are the ones facing
            // into the view. Edge-on faces can still project along the light direction.
            bool projectsToSoilCut = planting && castsOnSoilCut && Dot(face.Normal, d) >= -1e-6;
            // The projection pen covers shadows displaced by less than its width.
            double minimumDepthGap = minimumProjectedOffset
                / Math.Max(1e-9, Math.Max(Math.Abs(shiftX), Math.Abs(shiftY)));
            _casters.Add(new(outer, holes, Bounds(outer.Select(point => (point[0], point[1]))),
                outer.Min(point => point[2]), siteOnly, projectsToSoilCut, groundOnly, roofId, verifiedOpaque,
                castsOnVisiblePlanting, retainedPlantId, clipOnTerrain, minimumDepthGap));
        }

        internal Dictionary<List<(double X, double Y)>, CastShadow>? Project(double viewDepth)
        {
            var result = new Dictionary<List<(double X, double Y)>, CastShadow>();
            var facets = _visibleFacets.OrderBy(facet => facet.Bounds.X0).ToList();
            _terrainFacets.Sort((a, b) => a.Bounds.X0.CompareTo(b.Bounds.X0));
            var visibleCasters = new List<ShadowCaster>();
            if (facets.Count > 0 || _receivers.Any(receiver => !receiver.Site)
                || _casters.Any(caster => caster.ClipOnTerrain))
            {
                double[] near = [0, 0, viewDepth], away = [0, 0, 1];
                foreach (var caster in _casters)
                {
                    if (caster.GroundOnly) continue;
                    if (caster.MinDepth >= viewDepth) { visibleCasters.Add(caster); continue; }
                    var outer = ClipBehind(caster.Outer, near, away);
                    if (outer.Count < 3) continue;
                    visibleCasters.Add(caster with
                    {
                        Outer = outer,
                        Holes = caster.Holes.Select(hole => ClipBehind(hole, near, away)).ToList(),
                        Bounds = Bounds(outer.Select(point => (point[0], point[1]))),
                        MinDepth = viewDepth,
                    });
                }
            }
            List<ShadowCaster>? plantingCasters = null, terrainCasters = null;
            ILookup<int?, ShadowCaster>? retainedPlantCasters = null;
            foreach (var receiver in _receivers)
            {
                var (face, geometry, a, b, c, maxDepth, site, lightBounds, facet, soilCut, terrain, roundShaft, roofId,
                    meshFacet, receivesOffscreenPlantShadows, retainedPlantId) = receiver;
                var bounds = Bounds(face);
                double[] limit = [0, 0, c - PlaneTolerance], normal = [a, b, -1];
                var rings = new List<List<(double X, double Y)>>();
                if (roundShaft && shiftX != 0)
                {
                    // Project the point where the horizontal light ray is tangent to the cylinder.
                    double radius = (bounds.X1 - bounds.X0) / 2;
                    double terminator = bounds.X0 + radius - Math.CopySign(radius / Math.Sqrt(1 + shiftX * shiftX), shiftX);
                    var shade = ClipToWindow(face, shiftX > 0 ? bounds.X0 : terminator,
                        shiftX > 0 ? terminator : bounds.X1, bounds.Y0, bounds.Y1);
                    if (PlanPrinter.SignedArea(shade) < 0) shade.Reverse();
                    if (HasArea(shade)) rings.Add(shade);
                }
                IEnumerable<ShadowCaster> casters;
                if (retainedPlantId is int plant)
                {
                    // A retained display proxy in front of the view plane is shaded by its own facets.
                    retainedPlantCasters ??= _casters.Where(caster => caster.RetainedPlantId.HasValue)
                        .ToLookup(caster => caster.RetainedPlantId);
                    casters = retainedPlantCasters[plant];
                }
                else if (site && (facet == null || terrain))
                {
                    casters = soilCut ? _casters : terrainCasters ??= visibleCasters.Where(caster => caster.ClipOnTerrain)
                        .Concat(_casters.Where(caster => !caster.ClipOnTerrain)).ToList();
                }
                else
                    casters = receivesOffscreenPlantShadows
                        ? plantingCasters ??= visibleCasters.Concat(_casters.Where(caster => caster.CastsOnVisiblePlanting)).ToList()
                        : visibleCasters;
                foreach (var caster in casters)
                {
                    double gap = Math.Max(PlaneTolerance, caster.MinimumDepthGap);
                    if (caster.RoofId != roofId || meshFacet && !caster.VerifiedOpaque
                        || soilCut && !caster.ProjectsToSoilCut || caster.SiteOnly && !site
                        || caster.MinDepth >= maxDepth - gap
                        || caster.Bounds.X0 >= lightBounds.X1 || caster.Bounds.X1 <= lightBounds.X0
                        || caster.Bounds.Y0 >= lightBounds.Y1 || caster.Bounds.Y1 <= lightBounds.Y0) continue;
                    limit[2] = c - gap;
                    if (!AddRing(caster.Outer, false)) continue;
                    foreach (var hole in caster.Holes) AddRing(hole, true);
                }
                if (rings.Count == 0) continue;
                if (facet != null)
                {
                    rings = ClipToVisibleFacet(rings, facet, terrain ? _terrainFacets : facets);
                    if (rings.Count == 0) continue;
                }
                var openings = (geometry.InnerVertices ?? []).Select(ring => ring.Select(point =>
                    (Dot(point, h) * FeetToMillimetres, Dot(point, v) * FeetToMillimetres)).ToList()).ToList();
                result.Add(face, new CastShadow(light, rings, openings));

                bool AddRing(List<double[]> polygon, bool hole)
                {
                    var ring = ClipBehind(polygon, limit, normal).Select(point =>
                    {
                        double depth = a * point[0] + b * point[1] + c;
                        return (point[0] - depth * shiftX, point[1] - depth * shiftY);
                    }).ToList();
                    ring = ClipToWindow(ring, bounds.X0, bounds.X1, bounds.Y0, bounds.Y1);
                    double area = PlanPrinter.SignedArea(ring);
                    if (Math.Abs(area) <= PlaneTolerance * PlaneTolerance) return false;
                    if ((area > 0) == hole) ring.Reverse();
                    rings.Add(ring);
                    return true;
                }
            }
            foreach (var facet in _unlitFacets)
            {
                var shade = VisibleParts(facet, facets);
                if (shade.Count > 0) result.Add(facet.Points, new CastShadow(light, shade, []));
            }
            return result.Count > 0 ? result : null;
        }

        private static List<List<(double X, double Y)>> ClipToVisibleFacet(List<List<(double X, double Y)>> rings,
            VisibleFacet facet, List<VisibleFacet> facets)
        {
            return ClipRings(rings, VisibleParts(facet, facets));
        }

        internal Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>> ClippedReceivers(
            IReadOnlySet<List<(double X, double Y)>> targets, IReadOnlyList<VisibleFacet> additionalCovers)
        {
            var visible = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
            if (targets.Count == 0) return visible;
            var facets = _visibleFacets.Concat(additionalCovers).OrderBy(facet => facet.Bounds.X0).ToList();
            foreach (var facet in facets)
            {
                if (!targets.Contains(facet.Points)) continue;
                var parts = VisibleParts(facet, facets);
                if (parts.Count != 1 || !ReferenceEquals(parts[0], facet.Points))
                    visible.Add(facet.Points, parts);
            }
            return visible;
        }

        internal static List<List<(double X, double Y)>> VisibleParts(VisibleFacet facet, IEnumerable<VisibleFacet> facets)
        {
            List<List<(double X, double Y)>> visible = [facet.Points];
            // Intersect each covering facet with the half-plane where it is closer to the view.
            foreach (var nearer in facets)
            {
                if (nearer.Bounds.X0 >= facet.Bounds.X1 || visible.Count == 0) break;
                if (ReferenceEquals(facet, nearer) || nearer.Bounds.X1 <= facet.Bounds.X0
                    || nearer.Bounds.Y0 >= facet.Bounds.Y1 || nearer.Bounds.Y1 <= facet.Bounds.Y0) continue;
                double Difference((double X, double Y) point) =>
                    facet.DepthAt(point) - nearer.DepthAt(point) - PlaneTolerance;
                var cover = ClipHalfPlane(nearer.Points, point => Difference(point) > 0, Difference);
                if (!HasArea(cover)) continue;
                var sides = Sides(cover);
                var uncovered = new List<List<(double X, double Y)>>();
                foreach (var polygon in visible)
                {
                    if (!HasArea(ClipConvex(polygon, sides)))
                    {
                        uncovered.Add(polygon);
                        continue;
                    }
                    var inside = polygon;
                    foreach (var (x, y, c) in sides)
                    {
                        double Distance((double X, double Y) p) => x * p.X + y * p.Y + c;
                        var outside = ClipHalfPlane(inside, p => Distance(p) < 0, Distance);
                        if (HasArea(outside)) uncovered.Add(outside);
                        inside = ClipHalfPlane(inside, p => Distance(p) >= 0, Distance);
                    }
                }
                visible = uncovered;
            }
            return visible;
        }

        private static List<List<(double X, double Y)>> ClipRings(List<List<(double X, double Y)>> rings,
            List<List<(double X, double Y)>> visible)
        {
            var result = new List<List<(double X, double Y)>>();
            foreach (var polygon in visible)
            {
                var sides = Sides(polygon);
                foreach (var ring in rings)
                {
                    var clipped = ClipConvex(ring, sides);
                    if (HasArea(clipped)) result.Add(clipped);
                }
            }
            return result;

        }

        private static bool HasArea(List<(double X, double Y)> polygon) =>
            Math.Abs(PlanPrinter.SignedArea(polygon)) > PlaneTolerance * PlaneTolerance;

        private static List<(double X, double Y, double C)> Sides(List<(double X, double Y)> polygon)
        {
            int winding = Math.Sign(PlanPrinter.SignedArea(polygon));
            var sides = new List<(double X, double Y, double C)>(polygon.Count);
            for (int i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                double x = winding * (a.Y - b.Y), y = winding * (b.X - a.X);
                sides.Add((x, y, -x * a.X - y * a.Y));
            }
            return sides;
        }

        private static List<(double X, double Y)> ClipConvex(List<(double X, double Y)> polygon,
            List<(double X, double Y, double C)> sides)
        {
            foreach (var (x, y, c) in sides)
            {
                double Distance((double X, double Y) p) => x * p.X + y * p.Y + c;
                polygon = ClipHalfPlane(polygon, p => Distance(p) >= 0, Distance);
                if (polygon.Count < 3) break;
            }
            return polygon;
        }

        private double[] LightCoordinates(double[] point, double units)
        {
            double depth = Dot(point, d) * units;
            return [Dot(point, h) * units + depth * shiftX, Dot(point, v) * units + depth * shiftY, depth];
        }

        private static double Dot(double[] point, double[] axis) =>
            point[0] * axis[0] + point[1] * axis[1] + point[2] * axis[2];

        private static (double X0, double Y0, double X1, double Y1) Bounds(IEnumerable<(double X, double Y)> points)
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
            double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            foreach (var (x, y) in points)
            {
                x0 = Math.Min(x0, x); y0 = Math.Min(y0, y);
                x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
            }
            return (x0, y0, x1, y1);
        }
    }
}
