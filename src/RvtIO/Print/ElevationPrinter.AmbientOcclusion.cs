using System.Numerics;
using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal sealed record AmbientPatch(PdfRasterImage Image, double X0, double Y0, double X1, double Y1,
        PdfRasterImage? ThroughGlass = null, IReadOnlyList<AmbientGlass>? Glass = null,
        IReadOnlyList<List<Point>>? VisibleRegions = null, PdfRasterImage? BeforeSectionOpening = null);

    internal sealed record AmbientGlass(List<Point> Polygon, List<List<Point>>? Holes, double FarDepth);

    internal sealed class AmbientOcclusion(double ambientFraction, (double X0, double Y0, double X1, double Y1) crop,
        bool binaryVisibility = false, bool terrainProjectionOnly = false)
    {
        private const float RayBias = 0.05f;
        private const int RayCount = 24;
        // shortcut: a local model-space falloff, replace it when the display kernel is available.
        private const float AmbientReach = 1500;
        private readonly List<Occluder> _occluders = [];
        private readonly List<(List<Point> Polygon, List<List<Point>>? Holes, Vector3 Origin, Vector3 Normal,
            double Gray, bool OrientDirectLight, bool IgnoreStairExitHits, bool IgnoreEdgeOnHits,
            bool ExcludeSamplesBehindCut, bool DistanceFalloff, int[]? AttachedRoofIds,
            (double Elevation, float Depth)? ExteriorWall, bool SampleToSectionPlane,
            bool SampleTerrainToSectionPlane, bool VisibleEdgeOccludersOnly, bool ExtendToneAtBoundary,
            bool ProjectedFinishShadows, bool BinaryTerrainVisibility, double? StructuralWallLight,
            bool TerrainLightingOnly, bool SampleProjectedSectionLight, bool KeepToneBeforeSectionOpening,
            bool VisibleProjectedCastersOnly)> _receivers = [];
        private readonly List<AmbientGlass> _glass = [];
        private readonly List<ProjectedSiteCylinder> _siteCylinders = [];

        internal void AddSiteCylinder(ProjectedSiteCylinder cylinder) => _siteCylinders.Add(cylinder);

        private readonly record struct Occluder(Vector3 Origin, Vector3 Normal, Vector3 Min, Vector3 Max,
            int Axis, List<Point> Outline, List<List<Point>>? Holes, bool FrontFaceOnly, int RoofId, bool Terrain,
            bool ProjectedFloor, bool TerrainReceiversOnly, bool EdgeOnWall, float? FloorTop, bool EdgeOnCutWall);
        private sealed record Node(Vector3 Min, Vector3 Max, int Start, int Count, Node? Left, Node? Right);

        internal void AddOccluder(List<Vector3> ring, Vector3 normal, List<List<Vector3>>? holes = null,
            bool frontFaceOnly = false, int roofId = 0, bool terrain = false, bool projectedFloor = false,
            bool terrainReceiversOnly = false, bool edgeOnWall = false, float? floorTop = null, bool edgeOnCutWall = false)
        {
            if (ring.Count < 3 || !(normal.LengthSquared() > 0.5f)) return;
            Vector3 min = ring[0], max = ring[0];
            foreach (Vector3 point in ring)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            var abs = Vector3.Abs(normal);
            int axis = abs.X > abs.Y && abs.X > abs.Z ? 0 : abs.Y > abs.Z ? 1 : 2;
            List<Point> Flatten(List<Vector3> points) => points.Select(point => Flat(point, axis)).ToList();
            var margin = new Vector3(RayBias);
            _occluders.Add(new(ring[0], normal, min - margin, max + margin, axis, Flatten(ring),
                holes?.Select(Flatten).ToList(), frontFaceOnly, roofId, terrain, projectedFloor, terrainReceiversOnly,
                edgeOnWall, floorTop, edgeOnCutWall));
        }

        internal void AddReceiver(List<Point> polygon, List<List<Point>>? holes, Vector3 origin, Vector3 normal,
            double gray = 1, bool orientDirectLight = false, bool ignoreStairExitHits = false,
            bool ignoreEdgeOnHits = false,
            bool excludeSamplesBehindCut = false, bool distanceFalloff = false, int[]? attachedRoofIds = null,
            (double Elevation, float Depth)? exteriorWall = null, bool sampleToSectionPlane = false,
            bool sampleTerrainToSectionPlane = false, bool visibleEdgeOccludersOnly = false, bool extendToneAtBoundary = false,
            bool projectedFinishShadows = false, bool binaryTerrainVisibility = false, double? structuralWallLight = null,
            bool terrainLightingOnly = false, bool sampleProjectedSectionLight = false, bool keepToneBeforeSectionOpening = false,
            bool visibleProjectedCastersOnly = false)
        {
            if (normal.Z < -1e-5f)
                _receivers.Add((polygon, holes, origin, Vector3.Normalize(normal), gray, orientDirectLight,
                    ignoreStairExitHits, ignoreEdgeOnHits, excludeSamplesBehindCut, distanceFalloff, attachedRoofIds,
                    exteriorWall, sampleToSectionPlane, sampleTerrainToSectionPlane, visibleEdgeOccludersOnly,
                    extendToneAtBoundary, projectedFinishShadows, binaryTerrainVisibility, structuralWallLight,
                    terrainLightingOnly, sampleProjectedSectionLight, keepToneBeforeSectionOpening, visibleProjectedCastersOnly));
        }

        internal void AddGlazing(List<Point> polygon, List<List<Point>>? holes, double farDepth) =>
            _glass.Add(new(polygon, holes, farDepth));

        internal IReadOnlyDictionary<List<Point>, AmbientPatch>? Calculate(
            IReadOnlyList<List<Point>>? cutCaps = null, double cutDepth = 0,
            IReadOnlySet<List<Point>>? windowGlass = null,
            IReadOnlyDictionary<List<Point>, List<List<Point>>>? receiverClips = null)
        {
            if ((_receivers.Count == 0 && _siteCylinders.Count == 0) || _occluders.Count == 0) return null;
            var occluders = _occluders.ToArray();
            bool hasTerrain = occluders.Any(face => face.Terrain);
            var tree = Build(occluders, 0, occluders.Length);
            var result = new Dictionary<List<Point>, AmbientPatch>();
            Span<Vector3> rays = stackalloc Vector3[RayCount];
            const int gridSize = 3;
            Span<(double X, double Y, bool OnFace)> samples = stackalloc (double, double, bool)[gridSize * gridSize];
            Span<bool> sampled = stackalloc bool[samples.Length];
            Span<bool> extendTone = stackalloc bool[samples.Length];
            float visibleSpan = (float)Math.Min(crop.X1 - crop.X0, crop.Y1 - crop.Y0);
            foreach (var (polygon, holes, planeOrigin, normal, gray, orientDirectLight, ignoreStairExitHits, ignoreEdgeOnHits,
                excludeSamplesBehindCut, distanceFalloff, attachedRoofIds, exteriorWall, sampleToSectionPlane,
                sampleTerrainToSectionPlane, visibleEdgeOccludersOnly, extendToneAtBoundary, projectedFinishShadows,
                binaryTerrainVisibility, structuralWallLight, terrainLightingOnly, sampleProjectedSectionLight,
                keepToneBeforeSectionOpening, visibleProjectedCastersOnly) in _receivers)
            {
                bool sampleTerrain = hasTerrain && sampleTerrainToSectionPlane;
                bool terrainOnly = terrainProjectionOnly || terrainLightingOnly;
                bool shadeWindowGlass = windowGlass?.Contains(polygon) == true;
                (Node Root, float CutDepth, double? FloorTopLimit, IReadOnlyList<List<Point>>? CutCaps, bool ProjectedFaces)? view =
                    visibleEdgeOccludersOnly || visibleProjectedCastersOnly || ignoreStairExitHits && ignoreEdgeOnHits
                        ? (tree, (float)cutDepth, null, null, visibleProjectedCastersOnly) : null;
                sampled.Clear();
                extendTone.Clear();
                var visible = receiverClips?.GetValueOrDefault(polygon);
                if (visible is { Count: 0 }) continue;
                var footprint = visible?.SelectMany(region => region) ?? polygon;
                double left = Math.Max(crop.X0, footprint.Min(p => p.X));
                double right = Math.Min(crop.X1, footprint.Max(p => p.X));
                double bottom = Math.Max(crop.Y0, footprint.Min(p => p.Y));
                double top = Math.Min(crop.Y1, footprint.Max(p => p.Y));
                if (left >= right || bottom >= top) continue;

                var tangent = Vector3.Normalize(Vector3.Cross(normal,
                    Math.Abs(normal.Z) > 0.9f ? Vector3.UnitX : Vector3.UnitZ));
                var bitangent = Vector3.Cross(normal, tangent);
                for (int k = 0; k < rays.Length; k++)
                {
                    float radius = MathF.Sqrt((k + 0.5f) / rays.Length);
                    float angle = k * MathF.PI * (3 - MathF.Sqrt(5));
                    rays[k] = normal * MathF.Sqrt(1 - radius * radius)
                        + radius * (MathF.Cos(angle) * tangent + MathF.Sin(angle) * bitangent);
                }

                bool hasSurfaceSample = false;
                for (int j = 0; j < gridSize; j++)
                for (int i = 0; i < gridSize; i++)
                {
                    double x = left + (right - left) * (i + 0.5) / gridSize;
                    double y = bottom + (top - bottom) * (j + 0.5) / gridSize;
                    bool onFace = (visible?.Any(region => PointInPolygon(x, y, region)) ?? PointInPolygon(x, y, polygon))
                        && holes?.Any(hole => PointInPolygon(x, y, hole)) != true;
                    hasSurfaceSample |= onFace;
                    samples[(gridSize - 1 - j) * gridSize + i] = (x, y, onFace);
                }

                var rgb = new byte[samples.Length * 3];
                byte unshaded = (byte)Math.Round(255 * gray);
                double baseLinear = gray <= 0.04045 ? gray / 12.92 : Math.Pow((gray + 0.055) / 1.055, 2.4);
                float Depth(double x, double y) => planeOrigin.Z - (normal.X * ((float)x - planeOrigin.X)
                    + normal.Y * ((float)y - planeOrigin.Y)) / normal.Z;
                double directLightLoss = orientDirectLight ? (1 - ambientFraction) * (1 - Math.Clamp(-normal.Z, 0, 1)) : 0;
                List<AmbientGlass>? glass = null;
                if (directLightLoss > 0 && _glass.Count > 0)
                {
                    glass = [];
                    foreach (var pane in _glass)
                    {
                        if (pane.Polygon.Max(p => p.X) <= left || pane.Polygon.Min(p => p.X) >= right
                            || pane.Polygon.Max(p => p.Y) <= bottom || pane.Polygon.Min(p => p.Y) >= top)
                            continue;

                        // The wall depth varies across an oblique face. Only the portion behind the pane
                        // uses the tone for a transmitted view of the wall.
                        double Gap(Point point) => Depth(point.X, point.Y) - pane.FarDepth - 0.01;
                        List<Point> Clip(List<Point> ring) => ClipHalfPlane(ring, p => Gap(p) > 0, Gap);
                        var mask = Clip(pane.Polygon);
                        if (mask.Count >= 3)
                            glass.Add(pane with { Polygon = mask, Holes = pane.Holes?.Select(Clip).Where(h => h.Count >= 3).ToList() });
                    }
                }
                byte[]? throughGlass = glass is { Count: > 0 } ? new byte[rgb.Length] : null;
                if (throughGlass != null) Array.Fill(throughGlass, unshaded);
                byte unoccluded = directLightLoss > 0 ? ToTone(baseLinear * (1 - directLightLoss)) : unshaded;
                Array.Fill(rgb, unoccluded);
                byte[]? beforeOpening = keepToneBeforeSectionOpening ? new byte[rgb.Length] : null;
                if (beforeOpening != null) Array.Fill(beforeOpening, unoccluded);
                bool hasShadow = unoccluded < unshaded;
                byte? terrainWallTone = structuralWallLight is > 0 and < 1
                    ? (byte)Math.Round(structuralWallLight.Value * unshaded) : null;
                for (int i = 0; i < samples.Length; i++)
                {
                    var (x, y, onFace) = samples[i];
                    if (!onFace)
                    {
                        if (hasSurfaceSample)
                        {
                            extendTone[i] = extendToneAtBoundary || visible != null;
                            continue;
                        }
                        // A thin frame may fall between every grid point.
                        var hole = holes?.Find(hole => PointInPolygon(x, y, hole));
                        var closest = hole != null || visible == null
                            ? ClosestPolygonPoint(x, y, hole ?? polygon)
                            : visible.Select(region => ClosestPolygonPoint(x, y, region)).MinBy(point => point.DistanceSquared);
                        (x, y, _) = closest;
                    }
                    float z = Depth(x, y);
                    if (excludeSamplesBehindCut && z > cutDepth + RayBias
                        && cutCaps?.Any(cap => PointInPolygon(x, y, cap)) == true)
                    {
                        extendTone[i] = true;
                        continue;
                    }
                    sampled[i] = true;
                    var receiver = new Vector3((float)x, (float)y, z);
                    double blocked = 0;
                    double sectionBlocked = 0;
                    var sampleView = view;
                    float reach = AmbientReach;
                    if (exteriorWall is { } wall && y < wall.Elevation)
                    {
                        // The cut bounds the reach and screens hidden floor edges below the wall base.
                        reach = Math.Clamp(visibleSpan, AmbientReach, Math.Max(AmbientReach, z - wall.Depth));
                        sampleView ??= (tree, wall.Depth, wall.Elevation, cutCaps, false);
                    }
                    float sectionDepth = sampleToSectionPlane || sampleTerrain || sampleProjectedSectionLight
                        ? z - (float)cutDepth : 0;
                    foreach (var ray in rays)
                    {
                        float rayReach = sectionDepth > reach && ray.Z < -1e-6f ? sectionDepth / -ray.Z : reach;
                        float distance = sampleToSectionPlane ? rayReach : reach;
                        var rayOrigin = receiver + normal * RayBias;
                        if (!terrainOnly && FindHit(tree, occluders, rayOrigin, ray, ignoreStairExitHits, ignoreEdgeOnHits,
                            attachedRoofIds, ref distance, view: sampleView, projectedFinishShadows: projectedFinishShadows,
                            terrainReceiver: sampleTerrain, ignoreCutWallSides: sampleProjectedSectionLight))
                        {
                            if (distance < reach)
                            {
                                float relativeDistance = distance / reach;
                                blocked += binaryVisibility && !distanceFalloff && reach == AmbientReach
                                    ? 1 : 1 - relativeDistance * relativeDistance;
                            }
                            if (sampleToSectionPlane && rayReach > reach)
                            {
                                float relativeDistance = distance / rayReach;
                                sectionBlocked += 1 - relativeDistance * relativeDistance;
                            }
                        }
                        if (sampleProjectedSectionLight)
                        {
                            // Only faces with projected area obstruct the opening light.
                            if (rayReach > reach && FindHit(tree, occluders, rayOrigin, ray, ignoreStairExitHits, true,
                                attachedRoofIds, ref rayReach, terrainReceiver: sampleTerrain))
                                sectionBlocked++;
                            continue;
                        }
                        // Nearby interior geometry and the terrain reduce the section lighting independently.
                        if (sampleTerrain && (terrainOnly ? sectionDepth > 0 && ray.Z < -1e-6f : rayReach > reach))
                        {
                            float terrainReach = terrainOnly ? sectionDepth / -ray.Z : rayReach;
                            float terrainDistance = terrainReach;
                            if (FindHit(tree, occluders, rayOrigin, ray, false, false, null, ref terrainDistance, terrainOnly: true)
                                && (terrainOnly || terrainDistance >= reach))
                            {
                                float relativeDistance = terrainDistance / terrainReach;
                                // The cut plane limits visibility through the opening. A terrain hit blocks that ray.
                                sectionBlocked += binaryTerrainVisibility ? 1 : 1 - relativeDistance * relativeDistance;
                            }
                        }
                    }
                    double ambientLoss = ambientFraction * blocked / RayCount;
                    // Approximate the reduced light through the section opening separately from contact shadows.
                    double openingLightFraction = sampleProjectedSectionLight ? 1 : 1 - ambientFraction;
                    double sectionLight = 1 - openingLightFraction * sectionBlocked / RayCount;
                    double localLight = baseLinear * (1 - ambientLoss - directLightLoss);
                    byte tone = ToTone(localLight * sectionLight);
                    if (terrainWallTone is byte terrainTone)
                    {
                        // A continuous projected wall uses the saved ambient tone where terrain blocks the
                        // section opening. Keep stronger local shadows and extend sampled tones to its boundary.
                        byte localTone = ToTone(localLight);
                        tone = sectionBlocked > 0 ? Math.Min(localTone, terrainTone) : localTone;
                    }
                    // The native topography visibility controls show a weaker response on glass with
                    // uniform tones two sRGB levels apart.
                    if (shadeWindowGlass)
                        tone = (byte)(unshaded - 2 * Math.Round((unshaded - tone) * 0.63 / 2));
                    int pixel = i * 3;
                    rgb[pixel] = rgb[pixel + 1] = rgb[pixel + 2] = tone;
                    if (beforeOpening != null)
                        beforeOpening[pixel] = beforeOpening[pixel + 1] = beforeOpening[pixel + 2] = ToTone(localLight);
                    if (throughGlass != null)
                        throughGlass[pixel] = throughGlass[pixel + 1] = throughGlass[pixel + 2] =
                            ToTone(baseLinear * (1 - ambientLoss));
                    hasShadow |= tone < unshaded;
                }
                if (hasShadow)
                {
                    // Keep interpolation next to a cut cap or face boundary within the range of sampled tones.
                    for (int i = 0; i < extendTone.Length; i++)
                    {
                        if (!extendTone[i]) continue;
                        int nearest = -1;
                        double best = double.PositiveInfinity;
                        for (int j = 0; j < sampled.Length; j++)
                        {
                            if (!sampled[j]) continue;
                            double dx = samples[i].X - samples[j].X;
                            double dy = samples[i].Y - samples[j].Y;
                            double distance = dx * dx + dy * dy;
                            if (distance >= best) continue;
                            nearest = j;
                            best = distance;
                        }
                        if (nearest < 0) continue;
                        Array.Copy(rgb, nearest * 3, rgb, i * 3, 3);
                        if (beforeOpening != null)
                            Array.Copy(beforeOpening, nearest * 3, beforeOpening, i * 3, 3);
                        if (throughGlass != null)
                            Array.Copy(throughGlass, nearest * 3, throughGlass, i * 3, 3);
                    }
                    result.Add(polygon, new(Raster(rgb), left, bottom, right, top,
                        throughGlass != null ? Raster(throughGlass) : null, glass, visible,
                        beforeOpening != null ? Raster(beforeOpening) : null));
                }

                static PdfRasterImage Raster(byte[] samples) => new(gridSize, gridSize, samples) { Interpolate = true };
            }
            if (_siteCylinders.Count > 0) ShadeSiteCylinders(tree, occluders, cutDepth, result);
            return result.Count > 0 ? result : null;
        }

        private void ShadeSiteCylinders(Node tree, Occluder[] occluders, double cutDepth,
            Dictionary<List<Point>, AmbientPatch> result)
        {
            const int siteRayCount = 128;
            Span<Vector3> rays = stackalloc Vector3[siteRayCount];
            for (int i = 0; i < rays.Length; i++)
            {
                float directionDepth = (i + 0.5f) / rays.Length;
                float angle = i * MathF.PI * (3 - MathF.Sqrt(5));
                float span = MathF.Sqrt(1 - directionDepth * directionDepth);
                rays[i] = new(MathF.Cos(angle) * span, MathF.Sin(angle) * span, -directionDepth);
            }

            double baseLinear = Math.Pow((SiteCylinderGray + 0.055) / 1.055, 2.4);
            foreach (var (ring, centerX, centerDepth, radius) in _siteCylinders)
            {
                double left = Math.Max(crop.X0, ring[0].X), right = Math.Min(crop.X1, ring[1].X);
                double bottom = Math.Max(crop.Y0, ring[0].Y), top = Math.Min(crop.Y1, ring[2].Y);
                if (left >= right || bottom >= top) continue;
                // Keep enough samples across the narrow silhouette while bounding tall shafts.
                int columns = Math.Clamp((int)Math.Ceiling((right - left) / 7.5), 3, 64);
                int rows = Math.Clamp((int)Math.Ceiling((top - bottom) / 25), 3, 360);
                var rgb = new byte[rows * columns * 3];
                for (int column = 0; column < columns; column++)
                {
                    float x = (float)(left + (right - left) * (column + 0.5) / columns);
                    float radial = (float)Math.Clamp((x - centerX) / radius, -1, 1);
                    var normal = new Vector3(radial, 0, -MathF.Sqrt(1 - radial * radial));
                    float depth = (float)(centerDepth + radius * normal.Z);
                    for (int row = 0; row < rows; row++)
                    {
                        float y = (float)(top - (top - bottom) * (row + 0.5) / rows);
                        var origin = new Vector3(x, y, depth) + normal * RayBias;
                        double blocked = 0, incident = 0;
                        foreach (var ray in rays)
                        {
                            float cosine = Vector3.Dot(ray, normal);
                            if (cosine <= 0) continue;
                            incident += cosine;
                            float reach = (depth - (float)cutDepth) / -ray.Z;
                            if (FindHit(tree, occluders, origin, ray, false, false, null, ref reach))
                                blocked += cosine;
                        }
                        // Approximate the Hidden Line display response observed on the unobstructed and
                        // wall-occluded shaft. The open part of the cylinder retains most of its base tone.
                        double occlusion = blocked / incident;
                        double loss = Math.Min(1, 3.5 * occlusion * occlusion * occlusion);
                        byte tone = ToTone(baseLinear * (1 - loss));
                        int pixel = 3 * (row * columns + column);
                        rgb[pixel] = rgb[pixel + 1] = rgb[pixel + 2] = tone;
                    }
                }
                result.Add(ring, new(new PdfRasterImage(columns, rows, rgb) { Interpolate = true },
                    left, bottom, right, top));
            }
        }

        internal static byte ToTone(double linear)
        {
            double srgb = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
            return (byte)Math.Round(255 * srgb);
        }

        private static Point Flat(Vector3 p, int axis) => axis switch
        {
            0 => (p.Y, p.Z), 1 => (p.X, p.Z), _ => (p.X, p.Y)
        };

        private static Node Build(Occluder[] faces, int start, int count)
        {
            var min = faces[start].Min;
            var max = faces[start].Max;
            for (int i = start + 1; i < start + count; i++)
            {
                min = Vector3.Min(min, faces[i].Min);
                max = Vector3.Max(max, faces[i].Max);
            }
            if (count <= 8) return new(min, max, start, count, null, null);
            var spread = max - min;
            int axis = spread.X > spread.Y && spread.X > spread.Z ? 0 : spread.Y > spread.Z ? 1 : 2;
            Array.Sort(faces, start, count, Comparer<Occluder>.Create((a, b) =>
                (a.Min[axis] + a.Max[axis]).CompareTo(b.Min[axis] + b.Max[axis])));
            int half = count / 2;
            return new(min, max, start, 0, Build(faces, start, half), Build(faces, start + half, count - half));
        }

        private static bool FindHit(Node node, Occluder[] faces, Vector3 origin, Vector3 direction, bool ignoreStairExitHits,
            bool ignoreEdgeOnHits,
            int[]? attachedRoofIds, ref float limit, bool terrainOnly = false,
            (Node Root, float CutDepth, double? FloorTopLimit, IReadOnlyList<List<Point>>? CutCaps, bool ProjectedFaces)? view = null,
            bool projectedFinishShadows = false, bool terrainReceiver = false, bool ignoreCutWallSides = false)
        {
            if (!HitsBounds(node.Min, node.Max, origin, direction, limit)) return false;
            if (node.Left != null)
            {
                bool left = FindHit(node.Left, faces, origin, direction, ignoreStairExitHits, ignoreEdgeOnHits,
                    attachedRoofIds, ref limit, terrainOnly, view, projectedFinishShadows, terrainReceiver, ignoreCutWallSides);
                bool right = FindHit(node.Right!, faces, origin, direction, ignoreStairExitHits, ignoreEdgeOnHits,
                    attachedRoofIds, ref limit, terrainOnly, view, projectedFinishShadows, terrainReceiver, ignoreCutWallSides);
                return left || right;
            }
            bool found = false;
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                ref readonly var face = ref faces[i];
                // Patterned finishes receive the projected floor shadow and see no area on an edge-on wall face.
                if (projectedFinishShadows && (face.ProjectedFloor || face.EdgeOnWall)) continue;
                if (ignoreCutWallSides && face.EdgeOnCutWall) continue;
                if (terrainOnly ? !face.Terrain : face.TerrainReceiversOnly && !terrainReceiver) continue;
                if (face.RoofId > 0 && attachedRoofIds != null && Array.IndexOf(attachedRoofIds, face.RoofId) >= 0)
                    continue;
                if (ignoreEdgeOnHits && Math.Abs(face.Normal.Z) < 1e-6f) continue;
                float dot = Vector3.Dot(face.Normal, direction);
                if (Math.Abs(dot) < 1e-6f || ignoreStairExitHits && face.FrontFaceOnly && dot > 0) continue;
                float distance = Vector3.Dot(face.Normal, face.Origin - origin) / dot;
                if (distance <= RayBias || distance >= limit) continue;
                var point = origin + distance * direction;
                if (point.X < face.Min.X || point.X > face.Max.X || point.Y < face.Min.Y || point.Y > face.Max.Y
                    || point.Z < face.Min.Z || point.Z > face.Max.Z) continue;
                var (x, y) = Flat(point, face.Axis);
                if (PointInPolygon(x, y, face.Outline) && face.Holes?.Any(hole => PointInPolygon(x, y, hole)) != true)
                {
                    bool stairBack = ignoreStairExitHits && ignoreEdgeOnHits && face.FrontFaceOnly && face.Normal.Z > 1e-6f;
                    if (view is { } section && (section.ProjectedFaces || Math.Abs(face.Normal.Z) < 1e-6f || stairBack)
                        && (section.FloorTopLimit is not double wallBase
                            || face.FloorTop is float top && top < wallBase - RayBias))
                    {
                        // A ray along the underside can meet the boundary of the solid's section cut.
                        if (section.CutCaps?.Any(cap => PointInPolygon(point.X, point.Y, cap)
                            || ClosestPolygonPoint(point.X, point.Y, cap).DistanceSquared <= RayBias * RayBias) == true)
                            continue;
                        // The section screens hits behind a surface visible from the cut plane.
                        var cameraRay = new Vector3(point.X, point.Y, section.CutDepth);
                        float depth = point.Z - section.CutDepth - RayBias;
                        if (depth <= 0 || FindHit(section.Root, faces, cameraRay, Vector3.UnitZ, false, false,
                            null, ref depth, terrainReceiver: terrainReceiver)) continue;
                    }
                    limit = distance;
                    found = true;
                }
            }
            return found;
        }

        private static bool HitsBounds(Vector3 min, Vector3 max, Vector3 origin, Vector3 direction, float limit)
        {
            float near = 0, far = limit;
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(direction[i]) < 1e-8f)
                {
                    if (origin[i] < min[i] || origin[i] > max[i]) return false;
                    continue;
                }
                float a = (min[i] - origin[i]) / direction[i];
                float b = (max[i] - origin[i]) / direction[i];
                near = Math.Max(near, Math.Min(a, b));
                far = Math.Min(far, Math.Max(a, b));
                if (near > far) return false;
            }
            return true;
        }
    }
}
