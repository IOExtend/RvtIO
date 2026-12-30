using System.Numerics;
using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;
using ShadowReceiver = RvtIO.Print.ViewportShadows.Receiver;

namespace RvtIO.Print;

internal static partial class ShadedViewport
{
    private readonly record struct Point(double X, double Y, double Depth);
    private readonly record struct AnalyticalStroke(Point From, Point To, double Width, int Color);
    private readonly record struct TerrainStroke(double[] Start, double[] End, Point From, Point To, bool Primary);
    private sealed record TerrainContourEdges(ViewportSurfaceEdges? Primary, ViewportSurfaceEdges? Secondary);
    private sealed record Surface(Point[][] Rings, double DepthX, double DepthY, int Rgb, ShadowReceiver Receiver,
        double Transmission, ViewportSurfacePattern? Pattern, ViewportSurfaceEdges? Edges, TerrainContourEdges? Contours = null,
        ViewportSurfaceEdges? CutEdges = null);
    private readonly record struct Pane(Surface Surface, int Order, int FirstRow, int LastRow);
    private readonly record struct PaneSpan(Pane Pane, int Start, int End);
    private readonly record struct PaneHit(Pane Pane, double Depth, double PatternInk, double EdgeInk, double CutInk, double ShadowFactor);

    // Flat Colors uses the stored shading color of the material; Realistic uses the color of its appearance asset when that is
    // a plain color. Appearance textures are not decoded here.
    internal static bool SupportsSavedModelView(Element view) => view is
        { HasSavedOrthographicProjection: true, OrthographicDisplay: { Surfaces: 7 or 8, Transparency: 0 } }
        or { HasSavedOrthographicProjection: true, OrthographicModelBounds: not null, SolarStudy: null,
            OrthographicDisplay: { Surfaces: 4, Transparency: 0 } };

    // A Realistic view lights a face with a constant ambient part and a diffuse part of the sun. Fitted to the samples' Realistic
    // views, which carry Sunlight 30 and 73: the same weights fit both, so the Sunlight slider does not scale them.
    private const double RealisticAmbient = 0.75;
    private const double RealisticSun = 0.7;

    internal static (double X, double Y, double Width, double Height)? Render(PdfPage page, RvtDocument document,
        Element view, double anchorX, double anchorY, int scale)
    {
        var display = SupportsSavedModelView(view) ? view.OrthographicDisplay : null;
        var box = view.OrthographicModelBounds;
        if (view.ViewCrop is not { } camera || box == null && display == null
            || scale <= 0 || !double.IsFinite(anchorX) || !double.IsFinite(anchorY)) return null;
        double factor = 304.8 / scale;
        (double X, double Y) ProjectVector(double[] point) =>
            (factor * Dot(point[0], point[1], point[2], camera.Right), factor * Dot(point[0], point[1], point[2], camera.Up));
        Point Project(double[] point)
        {
            double x = point[0] - camera.OriginX, y = point[1] - camera.OriginY, z = point[2] - camera.OriginZ;
            return new(anchorX + factor * Dot(x, y, z, camera.Right),
                anchorY + factor * Dot(x, y, z, camera.Up), Dot(x, y, z, camera.Look));
        }
        var solar = SolarStudyOverlay.Create(document, view, camera, factor, point =>
        {
            var p = Project(point);
            return (p.X, p.Y, p.Depth);
        });
        var shadows = view.SolarStudy?.ShadowIntensity is > 0 and <= 100 and int intensity
            && solar?.ModelSunDirection is { Z: > 0 } sun
            ? new ViewportShadows(camera, sun, intensity, solar.GroundElevation) : null;
        (Vector3 Sun, int Intensity)? sceneLight = view.SolarStudy?.SunlightIntensity is int sunlight
            && solar?.ModelSunDirection is { Z: > 0 } terrainSun ? (terrainSun, sunlight) : null;
        if (view.SolarStudy == null && ViewRelativeSun(camera, display) is { } viewSun)
        {
            var lighting = display!.Lighting!;
            sceneLight = (viewSun, (int)lighting.Sunlight);
            if (lighting.CastShadows == 1 && lighting.ShadowIntensity is > 0 and <= 100)
                shadows = new ViewportShadows(camera, viewSun, (int)lighting.ShadowIntensity);
        }
        Vector3 lightHalf = Vector3.Zero;
        if (sceneLight is { } shade)
        {
            var look = new Vector3((float)camera.Look[0], (float)camera.Look[1], (float)camera.Look[2]);
            var half = shade.Sun - look;
            if (half.LengthSquared() > 1e-8f) lightHalf = Vector3.Normalize(half);
        }
        var annotation = solar is { AnnotationVisible: true } ? solar : null;
        bool showPatterns = (view.SolarStudy?.ShowSurfacePatterns ?? display?.ShowSurfacePatterns) == true;
        bool showEdges = (view.SolarStudy?.ShowEdges ?? display?.ShowEdges) == true;
        bool fullOutlines = display != null && view.SolarStudy == null;
        var patternOrigin = Project([0, 0, 0]);
        var pens = new Dictionary<(int Category, bool Cut), (double Width, int Color)>();
        (double Width, int Color) Pen(int category, bool cut = false)
        {
            var key = (category, cut);
            if (pens.TryGetValue(key, out var value)) return value;
            double width = PenWidths.TryGetWidth(document, category, cut, scale, out double savedWidth) ? savedWidth : 0.1;
            value = (width, PenWidths.TryGetStyle(document, category, cut, out _, out int color)
                && color is >= 0 and <= 0xffffff ? color : 0);
            pens.Add(key, value);
            return value;
        }

        var planes = box == null ? [] : Enumerable.Range(0, 6).Where(i => box.Active[i]).Select(i =>
        {
            double[] axis = box.Axes[i / 2];
            double sign = i % 2 == 0 ? 1 : -1;
            double[] outward = [axis[0] * sign, axis[1] * sign, axis[2] * sign];
            double offset = sign * box.Offsets[i] + Dot(box.Origin[0], box.Origin[1], box.Origin[2], outward);
            return (Index: i, Outward: outward, Offset: offset);
        }).ToArray();
        bool ClipsRpcOutline(Element element, Element type)
        {
            if (!element.BoundingBoxIsHeaderOutline || !ValidOutline(element.BoundingBox)) return false;
            var bounds = element.BoundingBox!;
            var placement = VerifiedRpcPlacement(element.Transform, type, bounds);
            foreach (var (_, outward, offset) in planes)
            {
                double depth;
                if (placement != null)
                    depth = Dot(placement.Origin[0], placement.Origin[1], placement.Origin[2], outward)
                        + OutlineSupport(type.BoundingBox!, Along(placement.BasisX), Along(placement.BasisY), Along(placement.BasisZ));
                // shortcut: the world outline is exact along Cartesian axes when the placed type outline is unverified.
                else if (outward.Count(value => Math.Abs(value) > 1e-8) == 1)
                    depth = OutlineSupport(bounds, outward[0], outward[1], outward[2]);
                else continue;
                if (depth > offset + 1e-7) return true;

                double Along(double[] axis) => Dot(axis[0], axis[1], axis[2], outward);
            }
            return false;
        }

        double Distance(double[] point, double[] outward, double offset) =>
            offset - Dot(point[0], point[1], point[2], outward);

        List<(double[] Point, bool IncomingEdge)> Clip(List<double[]> ring) => ClipExcept(ring, -1);

        // A ring on a plane of the box is not clipped by that plane, where rounding would decide its side.
        List<(double[] Point, bool IncomingEdge)> ClipExcept(List<double[]> ring, int onPlane)
        {
            var clipped = ring.Select(point => (Point: point, IncomingEdge: true)).ToList();
            foreach (var (index, outward, offset) in planes)
            {
                if (index == onPlane) continue;
                if (clipped.Count < 3) break;
                clipped = ElevationPrinter.ClipHalfPlane3(clipped, point => Distance(point, outward, offset));
            }
            return clipped;
        }

        var materials = new Dictionary<int, (int Color, bool TransmitsLight, double Transmission, int? Shininess, double Smoothness)>();
        (int Color, bool TransmitsLight, double Transmission, int? Shininess, double Smoothness) Material(int id)
        {
            if (materials.TryGetValue(id, out var material)) return material;
            var element = document.GetElement(id);
            int rgb = element?.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value
                is int value and >= 0 and <= 0xffffff ? value : 0xc0c0c0;
            // A Realistic view draws the colour of the appearance asset; the stored shading colour is the one of the other styles.
            if (display?.Surfaces == 8 && element?.SerializedMaterialAssetColor is int assetColor) rgb = assetColor;
            // Reserve pure white for the image's transparent background.
            if (rgb == 0xffffff) rgb = 0xfefefe;
            double transparency = element?.SerializedMaterialTransparency is > 0 and <= 1 and double exact
                ? exact : element?.LookupParameter(BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY)?.Value
                    is int percent and > 0 and <= 100 ? percent / 100d : 0;
            // Appearance assets can override the stored graphics transparency.
            int? shininess = element?.LookupParameter(BuiltInParameter.MATERIAL_PARAM_SHININESS)?.Value
                is int shine and >= 0 and <= 128 ? shine : null;
            double smoothness = element?.LookupParameter(BuiltInParameter.MATERIAL_PARAM_SMOOTHNESS)?.Value
                is int smooth and >= 0 and <= 100 ? smooth / 100d : 0.5;
            material = (rgb, element?.SerializedMaterialTransparency > 0,
                element?.SerializedMaterialUsesRenderAppearance == true ? 0 : transparency, shininess, smoothness);
            materials.Add(id, material);
            return material;
        }

        var surfaces = new List<Surface>();
        var analytical = new List<AnalyticalStroke>();
        var analyticalMembers = display is { AnalyticalModelsExcluded: false }
            ? document.RawData.AnalyticalMemberGraphics : null;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, view.Id);
        var hiddenCategories = display?.HiddenCategories ?? document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        int partsMode = PartsVisibility.Mode(view, hiddenCategories);
        bool ExcludedByOwner(Element element)
        {
            if (element.SerializedOwningElementId is not > 0) return false;
            var seen = new HashSet<int> { element.Id };
            while (element.SerializedOwningElementId is > 0 and int id && seen.Add(id)
                && document.GetElement(id) is { } owner)
            {
                if (owner.NativeIsSymbol == true || owner.SerializedUnplacedOwnerId is > 0
                    || owner.RootClassIs("Family") || owner.RootClassIs("FamilySymbol")
                    || display != null && (hidden?.Contains(id) == true
                        || owner.CategoryId is int category && hiddenCategories?.Contains(category) == true)) return true;
                element = owner;
            }
            return false;
        }
        double left = double.PositiveInfinity, right = double.NegativeInfinity;
        double bottom = double.PositiveInfinity, top = double.NegativeInfinity;
        bool rebarPainted = false;
        // The part of a face outline that lies beyond its face.
        double outlineReach = 0;
        // Strokes that print over the shaded image at their full width: Revit draws the outline of a surface on top of the
        // surface and of the panes in front of it, so the tint of a transparent pane does not dim it.
        var inkLines = new List<(Point From, Point To, double Width, int Color)>();
        void AddSurface(Point[][] rings, double[] normal, double facing, int rgb, double transmission = 0,
            ViewportSurfacePattern? pattern = null, ViewportSurfaceEdges? edges = null, bool prelit = false,
            TerrainContourEdges? contours = null, ViewportSurfaceEdges? cutEdges = null)
        {
            var receiver = prelit ? ShadowReceiver.Prelit
                : shadows?.FacesLight(normal) == true ? ShadowReceiver.FacingSun : ShadowReceiver.FacingAway;
            AddProjectedSurface(new(rings, -Dot(normal[0], normal[1], normal[2], camera.Right) / (factor * facing),
                -Dot(normal[0], normal[1], normal[2], camera.Up) / (factor * facing), rgb, receiver, transmission, pattern, edges,
                contours, cutEdges));
        }

        void AddProjectedSurface(Surface surface)
        {
            var rings = surface.Rings;
            var outer = rings[0];
            if (surface.Transmission >= 1 && (display == null || surface.Edges == null)
                || outer.Length < 3 || outer.Any(point => !double.IsFinite(point.X)
                || !double.IsFinite(point.Y) || !double.IsFinite(point.Depth))) return;
            if (fullOutlines && surface.Transmission == 0)
                outlineReach = Math.Max(outlineReach,
                    Math.Max(surface.Edges?.Width ?? 0, surface.CutEdges?.Width ?? 0) / 2);
            left = Math.Min(left, outer.Min(p => p.X));
            right = Math.Max(right, outer.Max(p => p.X));
            bottom = Math.Min(bottom, outer.Min(p => p.Y));
            top = Math.Max(top, outer.Max(p => p.Y));
            surfaces.Add(surface);
        }

        void AddRebar(RebarBars bar, int category)
        {
            var (width, color) = Pen(category);
            foreach (var path in bar.ModelPaths ?? bar.Bars)
            foreach (var segment in path)
            {
                if (segment.Origin is not { Length: 3 } || segment.Axis is not { Length: 3 }
                    || !double.IsFinite(segment.Start) || !double.IsFinite(segment.End)
                    || segment.IsArc && (segment.Axis2 is not { Length: 3 }
                        || !(segment.Radius > 0 && double.IsFinite(segment.Radius))
                        || Math.Abs(segment.End - segment.Start) > 2 * Math.PI)) continue;
                double[] PointAt(double t)
                {
                    if (!segment.IsArc)
                        return [segment.Origin[0] + segment.Axis[0] * t, segment.Origin[1] + segment.Axis[1] * t,
                            segment.Origin[2] + segment.Axis[2] * t];
                    var (sin, cos) = Math.SinCos(t);
                    return Enumerable.Range(0, 3).Select(i => segment.Origin[i]
                        + segment.Radius * (segment.Axis[i] * cos + segment.Axis2[i] * sin)).ToArray();
                }
                int count = segment.IsArc ? ArcSampler.ArcCount(segment.Radius, segment.End - segment.Start, 0.001) : 1;
                var previous = PointAt(segment.Start);
                for (int i = 1; i <= count; i++)
                {
                    var next = PointAt(segment.Start + (segment.End - segment.Start) * i / count);
                    AddBarLine(previous, next, width, color);
                    previous = next;
                }
            }
        }

        void AddBarLine(double[] from, double[] to, double width, int color)
        {
            if (ProjectLine(from, to) is not { } line) return;
            AddLineSurface(line.From, line.To, width, color);
            rebarPainted = true;
        }

        (Point From, Point To)? ProjectLine(double[] from, double[] to)
        {
            foreach (var (_, outward, offset) in planes)
            {
                double start = Distance(from, outward, offset), end = Distance(to, outward, offset);
                if (start < 0 && end < 0) return null;
                if (start >= 0 && end >= 0) continue;
                double t = start / (start - end);
                var intersection = Enumerable.Range(0, 3).Select(i => from[i] + (to[i] - from[i]) * t).ToArray();
                if (start < 0) from = intersection;
                else to = intersection;
            }
            var a = Project(from);
            var b = Project(to);
            double length = double.Hypot(b.X - a.X, b.Y - a.Y);
            return length > 1e-8 && double.IsFinite(length) && double.IsFinite(b.Depth - a.Depth)
                ? (a, b) : null;
        }

        void AddLineSurface(Point a, Point b, double width, int color)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double length = double.Hypot(dx, dy);
            double sx = -dy / length * width / 2, sy = dx / length * width / 2;
            double rise = (b.Depth - a.Depth) / length;
            // The transverse offsets share each endpoint's depth, so the stroke participates in the same depth
            // test and transparency composition as the solid geometry.
            AddProjectedSurface(new([[new(a.X + sx, a.Y + sy, a.Depth), new(b.X + sx, b.Y + sy, b.Depth),
                new(b.X - sx, b.Y - sy, b.Depth), new(a.X - sx, a.Y - sy, a.Depth)]],
                rise * dx / length, rise * dy / length, color, ShadowReceiver.Prelit, 0, null, null));
        }

        List<TerrainStroke> ProjectContours(IReadOnlyList<TfBlockDeserializer.SiteContour> contours)
        {
            var strokes = new List<TerrainStroke>();
            foreach (var contour in contours)
            {
                int category = (int)(contour.Primary ? BuiltInCategory.OST_TopographyContours
                    : BuiltInCategory.OST_SecondaryTopographyContours);
                if (hiddenCategories?.Contains(category) == true) continue;
                foreach (var line in contour.Lines)
                {
                    if (line.Count < 2) continue;
                    var start = new[] { line[0].X, line[0].Y, contour.Elevation };
                    for (int i = 1; i < line.Count; i++)
                    {
                        var end = new[] { line[i].X, line[i].Y, contour.Elevation };
                        if (ProjectLine(start, end) is { } projected)
                            strokes.Add(new(start, end, projected.From, projected.To, contour.Primary));
                        start = end;
                    }
                }
            }
            return strokes;
        }

        TerrainContourEdges? ContoursOnFace(List<TerrainStroke> strokes, double[][] ring, double[] normal)
        {
            // A contour belongs to the mesh faces in its plane. Paint it with those faces so it cannot
            // bleed through nearer geometry, including another part of the same terrain surface.
            const double tolerance = 0.01 / 304.8;
            var corner = ring[0];
            double left = ring.Min(p => p[0]), right = ring.Max(p => p[0]);
            double bottom = ring.Min(p => p[1]), top = ring.Max(p => p[1]);
            double PlaneGap(double[] p) => Dot(p[0] - corner[0], p[1] - corner[1], p[2] - corner[2], normal);
            var lines = strokes.Where(stroke => Math.Max(stroke.Start[0], stroke.End[0]) >= left - tolerance
                && Math.Min(stroke.Start[0], stroke.End[0]) <= right + tolerance
                && Math.Max(stroke.Start[1], stroke.End[1]) >= bottom - tolerance
                && Math.Min(stroke.Start[1], stroke.End[1]) <= top + tolerance
                && Math.Abs(PlaneGap(stroke.Start)) <= tolerance && Math.Abs(PlaneGap(stroke.End)) <= tolerance).ToArray();
            if (lines.Length == 0) return null;
            var groups = lines.ToLookup(stroke => stroke.Primary);
            return new(Edges(true, BuiltInCategory.OST_TopographyContours),
                Edges(false, BuiltInCategory.OST_SecondaryTopographyContours));

            ViewportSurfaceEdges? Edges(bool primary, BuiltInCategory category)
            {
                if (!groups.Contains(primary)) return null;
                var (width, color) = Pen((int)category);
                return new(groups[primary].Select(stroke => ((stroke.From.X, stroke.From.Y), (stroke.To.X, stroke.To.Y))),
                    width, color);
            }
        }

        double terrainBase = box == null ? 0 : box.Origin[2] + box.Offsets[5];
        int cutMaterial = document.RawData.SiteCutGraphics?.MaterialId ?? -1;
        var terrainSides = box != null && box.Active[5] && box.Axes[2][2] > 1 - 1e-8 && cutMaterial > 0
            ? planes.Where(plane => plane.Index < 4 && Math.Abs(plane.Outward[2]) < 1e-8
                && Dot(plane.Outward[0], plane.Outward[1], plane.Outward[2], camera.Look) < -1e-8)
                .Select(side =>
                {
                    var outward = side.Outward;
                    int soil = Material(cutMaterial).Color;
                    int color = sceneLight is { } light ? ShadeTerrainCut(soil, outward, light.Sun, light.Intensity) : soil;
                    ViewportSurfacePattern? pattern = null;
                    if (showPatterns)
                    {
                        var origin = Project([outward[0] * side.Offset, outward[1] * side.Offset, 0]);
                        // Drafting dimensions are paper sizes before the cut plane is foreshortened by the camera.
                        var u = ProjectVector([-outward[1] * scale, outward[0] * scale, 0]);
                        var v = ProjectVector([0, 0, scale]);
                        pattern = ViewportSurfacePattern.CreateDraftingCut(document, cutMaterial, (origin.X, origin.Y), u, v, 0.1);
                    }
                    return (side.Index, side.Outward, side.Offset, Color: color, Pattern: pattern);
                }).ToArray()
            : [];
        foreach (var element in document.Elements)
        {
            var memberLines = analyticalMembers?.GetValueOrDefault(element.Id);
            if (element.Geometry is not { Faces.Count: > 0 } && (display == null || element.RebarBars == null)
                    && memberLines == null
                || element.IsDiscovered
                || element.OwnerViewId is > 0 || element.SerializedUnplacedOwnerId is > 0 || element.NativeIsSymbol == true
                || element.RootClassIs("FamilySymbol")
                || element.CategoryId is not int category || category >= 0 || hidden?.Contains(element.Id) == true
                || hiddenCategories?.Contains(category) == true
                || element.CategoryId is (int)BuiltInCategory.OST_Constraints or (int)BuiltInCategory.OST_CLines
                    or (int)BuiltInCategory.OST_Cameras or (int)BuiltInCategory.OST_LightingFixtureSource) continue;
            if (memberLines != null)
            {
                // Analytical graphics have their own visibility. Their physical owners can be hidden.
                foreach (var stroke in memberLines)
                    if (document.RawData.GraphicsStylePens?.GetValueOrDefault(stroke.StyleId) is
                        { GStyleType: 1, LinePatternId: -3000010, Color: >= 0 and <= 0xffffff } style
                        && hiddenCategories?.Contains(style.CategoryId) != true
                        && document.RawData.PenWidthTable is { } widths
                        && PenWidths.TryPenWidth(widths, style.PenNumber, scale, out double strokeWidth)
                        && ProjectLine(stroke.Start, stroke.End) is { } line)
                        analytical.Add(new(line.From, line.To, strokeWidth, style.Color));
                continue;
            }
            // A view of parts draws them in place of the element they divide.
            if (PartsVisibility.Hides(document, partsMode, element)) continue;
            // Analytical boundary-condition families describe glyphs in their own coordinates.
            if (ExcludedByOwner(element) || display != null
                && category == (int)BuiltInCategory.OST_BoundaryConditions && element.SerializedOwningElementId is > 0) continue;
            if (display != null && category == (int)BuiltInCategory.OST_Rebar
                && element.RebarBars is { SystemId: 0, ShapeId: > 0, IsFreeForm: false, ViewVisibility: { } visibility }
                    bar && !visibility.Solid.Contains(view.Id) && !visibility.Unobscured.Contains(view.Id))
            {
                AddRebar(bar, category);
                continue;
            }
            if (element.Geometry is not { Faces.Count: > 0 } geometry) continue;
            if (ElevationPrinter.ResolveCurtainPanels(document, element) is { Complete: true }) continue;
            Element? rpcType = category == (int)BuiltInCategory.OST_Planting && document.GetElement(element.TypeId) is { } type
                && type.LookupParameter(BuiltInParameter.RENDER_RPC_FILENAME)?.Value is string { Length: > 0 } ? type : null;
            if (rpcType != null && ClipsRpcOutline(element, rpcType)) continue;
            int? transparency = display?.ElementTransparency?.GetValueOrDefault(element.Id)
                is > 0 and int elementPercent ? elementPercent
                : display?.CategoryTransparency?.GetValueOrDefault(category);
            List<TerrainStroke> terrainContours = showEdges && view.SolarStudy != null
                && category == (int)BuiltInCategory.OST_Topography
                && document.RawData.SiteContours?.TryGetValue(element.Id, out var contours) == true
                ? ProjectContours(contours) : [];
            bool solarRailing = showEdges && view.SolarStudy != null
                && category is (int)BuiltInCategory.OST_StairsRailing or (int)BuiltInCategory.OST_RailingTopRail
                    or (int)BuiltInCategory.OST_RailingHandRail;
            bool solarRoofWindow = showEdges && view.SolarStudy != null && category == (int)BuiltInCategory.OST_Windows
                && element.SerializedHostId is > 0 and int roofId
                && document.GetElement(roofId)?.CategoryId == (int)BuiltInCategory.OST_Roofs;
            // Use the same display rings for outline incidence and drawing, even when a duplicate draws the face.
            var visibleFaces = geometry.Faces.Select(face => face.DisplayFace).Where(face =>
                face.OuterVertices is { Count: >= 3 } && !face.EarlierState
                && !ElevationPrinter.MeshHiddenInView(document, face, hiddenCategories));
            // A Realistic view outlines the round bodies; the lines along a fillet are the edges of its neighbours.
            var cylinderEdges = solarRailing || showEdges && display is { Surfaces: 7 or 8 }
                ? ElevationPrinter.CylinderOutlineEdges(element.Id, geometry, visibleFaces, camera.Look,
                    closedOnly: !solarRailing && display!.Surfaces == 8) : null;
            foreach (var face in visibleFaces)
            {
                var ring = face.OuterVertices!;
                bool rpcMesh = rpcType != null && face.PolygonMesh;
                var normal = face.Normal;
                double facing = Dot(normal[0], normal[1], normal[2], camera.Look);
                if (rpcMesh && facing > 1e-8)
                {
                    normal = [-normal[0], -normal[1], -normal[2]];
                    facing = -facing;
                }
                bool visible = facing < -1e-8;
                double[]? casterNormal = null;
                if (shadows?.FacesLight(normal) == true) casterNormal = normal;
                else if (rpcMesh && shadows != null)
                {
                    double[] otherSide = [-normal[0], -normal[1], -normal[2]];
                    if (shadows.FacesLight(otherSide)) casterNormal = otherSide;
                }
                if (!visible && casterNormal == null) continue;
                var clipped = Clip(ring);
                if (clipped.Count < 3) continue;
                var rings = new List<double[][]> { clipped.Select(vertex => vertex.Point).ToArray() };
                if (face.InnerVertices != null)
                    rings.AddRange(face.InnerVertices.Select(Clip).Where(hole => hole.Count >= 3)
                        .Select(hole => hole.Select(vertex => vertex.Point).ToArray()));
                int materialId = face.RenderStyleId ?? face.NestedRenderStyleId ?? 0;
                var material = Material(materialId);
                // A solar study measures exposure, so every surface blocks the sun there, glass included. In an
                // ordinary shaded view the shortcut stays opaque casters, until the renderer can accumulate
                // transmission through separate panes.
                bool castsShadow = !material.TransmitsLight || view.SolarStudy != null;
                if (casterNormal != null && castsShadow) shadows!.AddCaster(rings, casterNormal);
                if (!visible) continue;
                ViewportSurfacePattern? pattern = null;
                if (showPatterns && face.ModelPattern != null)
                {
                    int pen = category == (int)BuiltInCategory.OST_Roofs ? (int)BuiltInCategory.OST_RoofsSurfacePattern : category;
                    pattern = ViewportSurfacePattern.Create(document, face, ProjectVector, patternOrigin.X, patternOrigin.Y,
                        Pen(pen).Width, sceneLight.HasValue && materialId > 0 ? material.Color : null);
                }
                // shortcut: saved planar boundary loops, until non-planar source edges are projected.
                ViewportSurfaceEdges? edges = null;
                ViewportSurfaceEdges? boxEdges = null;
                if (showEdges)
                {
                    bool[]? incoming = cylinderEdges?.GetValueOrDefault(face);
                    if (!face.PolygonMesh && (face.PlaneSurface && (solarRailing || solarRoofWindow) || incoming != null))
                    {
                        if (face.PlaneSurface && face.SourceLoops is { Count: > 0 } projectionLoops)
                            foreach (var loop in projectionLoops) DrawProjectionEdges(loop, null, category);
                        else
                        {
                            DrawProjectionEdges(ring, incoming, category, ink: !solarRailing && incoming != null);
                            if (solarRoofWindow && face.InnerVertices != null)
                                foreach (var hole in face.InnerVertices) DrawProjectionEdges(hole, null, category);
                        }
                    }
                    else if (face.PlaneSurface && face.SourceLoops is { Count: > 0 } loops)
                    {
                        edges = SourceEdges(loops, category);
                        if (view.SolarStudy != null && category == (int)BuiltInCategory.OST_Floors)
                            boxEdges = SourceEdges(loops, category, sectionCut: true);
                    }
                    else if (face.PolygonMesh && category == (int)BuiltInCategory.OST_Entourage
                        || display != null && face.PlaneSurface && !face.PolygonMesh)
                        edges = SourceEdges([ring], category);
                    // A saved view also strokes the edges that its section box makes across a face.
                    if (fullOutlines && planes.Length > 0 && face.PlaneSurface && !face.PolygonMesh)
                        boxEdges = SectionBoxEdges(ring, face.InnerVertices, category);
                }
                var (surfaceColor, filled, transmission) = Paint(materialId, normal, category, transparency);
                if (filled) pattern = null;
                AddSurface(rings.Select(loop => loop.Select(Project).ToArray()).ToArray(), normal, facing,
                    surfaceColor, transmission, pattern, edges,
                    contours: terrainContours.Count > 0 && normal[2] > 0
                        ? ContoursOnFace(terrainContours, rings[0], normal) : null,
                    cutEdges: boxEdges);
                if (terrainSides.Length == 0 || element.CategoryId != (int)BuiltInCategory.OST_Topography
                    || normal[2] <= 0) continue;
                for (int i = 0; i < clipped.Count; i++)
                {
                    var a = clipped[i].Point;
                    var b = clipped[(i + 1) % clipped.Count].Point;
                    foreach (var (side, outward, offset, color, cutPattern) in terrainSides)
                    {
                        if (Math.Abs(Distance(a, outward, offset)) >= 1e-7
                            || Math.Abs(Distance(b, outward, offset)) >= 1e-7) continue;
                        var first = Project(a);
                        var last = Project(b);
                        var firstBase = Project([a[0], a[1], terrainBase]);
                        var lastBase = Project([b[0], b[1], terrainBase]);
                        ViewportSurfaceEdges? cutEdges = null;
                        if (showEdges && view.SolarStudy != null)
                        {
                            var lines = new List<((double X, double Y) Start, (double X, double Y) End)>
                            {
                                ((first.X, first.Y), (last.X, last.Y)),
                                ((firstBase.X, firstBase.Y), (lastBase.X, lastBase.Y)),
                            };
                            // The cap is assembled from clipped mesh faces. Only the box corners, where
                            // two side planes meet, have a vertical section-box edge.
                            if (AtBoxCorner(a, side)) lines.Add(((first.X, first.Y), (firstBase.X, firstBase.Y)));
                            if (AtBoxCorner(b, side)) lines.Add(((last.X, last.Y), (lastBase.X, lastBase.Y)));
                            var (penWidth, penColor) = Pen(category);
                            cutEdges = new(lines, penWidth, penColor);
                        }
                        AddSurface([[first, last, lastBase, firstBase]], outward,
                            Dot(outward[0], outward[1], outward[2], camera.Look), color,
                            pattern: cutPattern, edges: cutEdges, prelit: sceneLight.HasValue);
                    }
                }
            }
            // A saved view closes the solid its section box cuts through with a face on the box. A category that Revit
            // cuts would show the cut graphics of its layers there, which are not drawn.
            if (fullOutlines && planes.Length > 0 && PenWidths.NeverCuts(document, category)) AddSectionCaps();

            void AddSectionCaps()
            {
                var solid = geometry.Faces.Select(face => face.DisplayFace).Where(face => !face.EarlierState
                    && !ElevationPrinter.MeshHiddenInView(document, face, hiddenCategories)).ToList();
                foreach (var (index, outward, offset) in planes)
                {
                    double facing = Dot(outward[0], outward[1], outward[2], camera.Look);
                    if (facing >= -1e-8) continue;
                    foreach (var (cap, materialId) in SectionCaps(solid, outward, offset))
                    {
                        var clipped = cap.Select(loop => ClipExcept(loop, index)).Where(loop => loop.Count >= 3).ToArray();
                        if (clipped.Length == 0) continue;
                        var rings = clipped.Select(loop => loop.Select(vertex => Project(vertex.Point)).ToArray()).ToArray();
                        var (color, _, transmission) = Paint(materialId, outward, category, transparency);
                        ViewportSurfaceEdges? edges = null;
                        if (showEdges)
                        {
                            var own = new List<((double X, double Y) Start, (double X, double Y) End)>();
                            var boxMade = new List<((double X, double Y) Start, (double X, double Y) End)>();
                            for (int ring = 0; ring < rings.Length; ring++)
                            for (int i = 0; i < rings[ring].Length; i++)
                            {
                                var a = rings[ring][(i + rings[ring].Length - 1) % rings[ring].Length];
                                var b = rings[ring][i];
                                (clipped[ring][i].IncomingEdge ? own : boxMade).Add(((a.X, a.Y), (b.X, b.Y)));
                            }
                            // Another plane of the box closes each loop along it, across an opening too.
                            var (width, ink) = Pen(category);
                            edges = new([.. own, .. CoveredOddTimes(boxMade)], width, ink);
                        }
                        AddSurface(rings, outward, facing, color, transmission, edges: edges);
                    }
                }
            }
        }

        (int Color, bool Filled, double Transmission) Paint(int materialId, double[] normal, int category,
            int? transparency)
        {
            var material = Material(materialId);
            int color = material.Color;
            bool filled = false;
            if (showPatterns && display?.CategoryProjectionFills?.GetValueOrDefault(category) is { PatternId: > 0 } fill
                && document.RawData.FillPatterns?.GetValueOrDefault(fill.PatternId) is { Grids.Count: 0 })
            {
                color = fill.Color == 0xffffff ? 0xfefefe : fill.Color;
                filled = true;
            }
            double transmission = transparency is > 0 and int percent ? percent / 100d : material.Transmission;
            if (sceneLight is { } light)
            {
                if (materialId <= 0 && !filled) color = 0x808080;
                color = ShadeColor(color, display?.Surfaces == 8
                    ? RealisticAmbient + RealisticSun * Math.Max(0, Dot(light.Sun.X, light.Sun.Y, light.Sun.Z, normal))
                    : SolarFaceLight(normal, light.Sun, lightHalf,
                    light.Intensity, material.Shininess, material.Smoothness));
            }
            return (color, filled, transmission);
        }
        bool AtBoxCorner(double[] point, int side) => planes.Any(plane => plane.Index < 4
            && plane.Index / 2 != side / 2 && Math.Abs(Distance(point, plane.Outward, plane.Offset)) < 1e-7);

        double clipLeft = camera.Active ? Math.Max(0, anchorX + camera.X0 * factor) : 0;
        double clipRight = camera.Active ? Math.Min(page.Size.WidthMillimetres, anchorX + camera.X1 * factor) : page.Size.WidthMillimetres;
        double clipBottom = camera.Active ? Math.Max(0, anchorY + camera.Y0 * factor) : 0;
        double clipTop = camera.Active ? Math.Min(page.Size.HeightMillimetres, anchorY + camera.Y1 * factor) : page.Size.HeightMillimetres;
        if (analytical.Count > 0)
        {
            if (surfaces.Count == 0 && (view.SolarStudy == null || shadows == null) && annotation == null)
            {
                var frame = DrawAnalyticalStrokes(page, analytical, clipLeft, clipBottom, clipRight, clipTop);
                if (frame.HasValue) DrawSavedNotes();
                return frame;
            }
            foreach (var stroke in analytical)
                AddLineSurface(stroke.From, stroke.To, stroke.Width, stroke.Color);
        }
        ViewportSurfaceEdges? SourceEdges(IReadOnlyList<List<double[]>> loops, int category, bool sectionCut = false)
        {
            var lines = loops.SelectMany(loop => LoopLines(loop, sectionCut)).ToList();
            if (lines.Count == 0) return null;
            var (edgeWidth, color) = Pen(category, cut: sectionCut);
            return new(lines, edgeWidth, color);
        }

        // The edges of a loop after clipping: those the section box made, or those the loop had already.
        IEnumerable<((double X, double Y) Start, (double X, double Y) End)> LoopLines(List<double[]> loop, bool sectionCut)
        {
            var clipped = Clip(loop);
            for (int i = 0; i < clipped.Count; i++)
            {
                // Edges created by the section box use the cut pen. Saved edges use the projection pen.
                if (clipped[i].IncomingEdge == sectionCut) continue;
                var a = Project(clipped[(i + clipped.Count - 1) % clipped.Count].Point);
                var b = Project(clipped[i].Point);
                yield return ((a.X, a.Y), (b.X, b.Y));
            }
        }

        ViewportSurfaceEdges? SectionBoxEdges(List<double[]> outline, IReadOnlyList<List<double[]>>? openings, int category)
        {
            // Clipping closes each loop along the box, across notches and openings too. The face ends only along the
            // parts that an odd number of these lines cover.
            var lines = CoveredOddTimes((openings ?? []).Prepend(outline)
                .SelectMany(loop => LoopLines(loop, sectionCut: true)).ToList());
            if (lines.Count == 0) return null;
            // A category that Revit never cuts keeps its projection pen.
            var (edgeWidth, color) = Pen(category, cut: !PenWidths.NeverCuts(document, category));
            return new(lines, edgeWidth, color);
        }

        void AddInkLine(Point from, Point to, double width, int color)
        {
            if (!(double.Hypot(to.X - from.X, to.Y - from.Y) > 1e-8)) return;
            double half = width / 2;
            left = Math.Min(left, Math.Min(from.X, to.X) - half);
            right = Math.Max(right, Math.Max(from.X, to.X) + half);
            bottom = Math.Min(bottom, Math.Min(from.Y, to.Y) - half);
            top = Math.Max(top, Math.Max(from.Y, to.Y) + half);
            inkLines.Add((from, to, width, color));
        }

        void DrawProjectionEdges(List<double[]> ring, bool[]? incoming, int category, bool ink = false)
        {
            var (width, color) = Pen(category);
            for (int i = 0; i < ring.Count; i++)
            {
                if (incoming?[i] == false || ProjectLine(ring[(i + ring.Count - 1) % ring.Count], ring[i]) is not { } line)
                    continue;
                if (ink) AddInkLine(line.From, line.To, width, color);
                else AddLineSurface(line.From, line.To, width, color);
            }
        }


        if (shadows?.GroundShadowBounds is { } footprint)
        {
            left = Math.Min(left, anchorX + factor * footprint.Left);
            right = Math.Max(right, anchorX + factor * footprint.Right);
            bottom = Math.Min(bottom, anchorY + factor * footprint.Bottom);
            top = Math.Max(top, anchorY + factor * footprint.Top);
        }
        if (annotation != null)
        {
            double span = annotation.Radius * 1.18;
            left = Math.Min(left, annotation.X - span);
            right = Math.Max(right, annotation.X + span);
            bottom = Math.Min(bottom, annotation.Y - span);
            top = Math.Max(top, annotation.Y + span);
        }
        left = Math.Max(left, clipLeft);
        right = Math.Min(right, clipRight);
        bottom = Math.Max(bottom, clipBottom);
        top = Math.Min(top, clipTop);
        double width = right - left, height = top - bottom;
        if (!(width > 0 && height > 0)) return null;

        bool solarGraphics = annotation != null || sceneLight.HasValue;
        int rasterDpi = solarGraphics ? 300 : (rebarPainted || analytical.Count > 0 ? 288 : 144);
        double pixelsPerMillimetre = rasterDpi / 25.4;
        int limit = solarGraphics ? 3072 : 2048;
        int columns = (int)Math.Clamp(Math.Ceiling(width * pixelsPerMillimetre), 1, limit);
        int rows = (int)Math.Clamp(Math.Ceiling(height * pixelsPerMillimetre), 1, limit);
        double stepX = width / columns, stepY = height / rows;
        if (outlineReach > 0)
        {
            // Add whole pixels around the model for the outer half of its outermost outlines, so the pixels over the
            // model stay where they are. A crop still ends the picture.
            // A picture thinner than a pixel has a step far below it, which must not multiply the count.
            int Added(double room, double step) => (int)Math.Clamp(Math.Floor(room / step), 0,
                Math.Ceiling(outlineReach / Math.Max(step, 1 / pixelsPerMillimetre)));
            int west = Added(left - clipLeft, stepX), east = Added(clipRight - right, stepX);
            int south = Added(bottom - clipBottom, stepY), north = Added(clipTop - top, stepY);
            left -= west * stepX;
            bottom -= south * stepY;
            top += north * stepY;
            columns += west + east;
            rows += south + north;
            width = columns * stepX;
            height = rows * stepY;
        }
        var depth = new double[columns * rows];
        var rgbBytes = new byte[depth.Length * 3];
        var shadowReceivers = shadows != null ? new ShadowReceiver[depth.Length] : null;
        Array.Fill(depth, double.PositiveInfinity);
        Array.Fill(rgbBytes, byte.MaxValue);
        // The edge ink a face has put on each of its pixels: coverage in the high byte over the colour.
        var faceEdgeInk = outlineReach > 0 ? new int[depth.Length] : null;
        for (int i = 0; i < surfaces.Count; i++)
        {
            var surface = surfaces[i];
            if (surface.Pattern is not { } pattern) continue;
            var rasterPattern = pattern.ForRaster(stepX, stepY, surface.DepthX * factor, surface.DepthY * factor);
            if (rasterPattern != pattern) surfaces[i] = surface with { Pattern = rasterPattern };
        }
        var crossings = new List<double>();
        int FirstRow(Surface surface) => RasterIndex((top - surface.Rings[0].Max(p => p.Y)) / stepY, rows);
        int LastRow(Surface surface) => RasterIndex((top - surface.Rings[0].Min(p => p.Y)) / stepY, rows);
        int AtColumn(double x) => RasterIndex((x - left) / stepX, columns);
        foreach (var surface in surfaces.Where(s => s.Transmission == 0))
        {
            var outer = surface.Rings[0];
            var origin = outer[0];
            int first = FirstRow(surface), last = LastRow(surface);
            for (int row = first; row < last; row++)
            {
                double y = top - (row + 0.5) * stepY;
                GetCrossings(surface, y, crossings);
                for (int i = 1; i < crossings.Count; i += 2)
                {
                    int start = AtColumn(crossings[i - 1]);
                    int end = AtColumn(crossings[i]);
                    for (int column = start; column < end; column++)
                    {
                        double x = left + (column + 0.5) * stepX;
                        double z = origin.Depth + (x - origin.X) * surface.DepthX + (y - origin.Y) * surface.DepthY;
                        int pixel = row * columns + column;
                        if (!(z < depth[pixel])) continue;
                        depth[pixel] = z;
                        if (shadowReceivers != null) shadowReceivers[pixel] = surface.Receiver;
                        if (faceEdgeInk != null) faceEdgeInk[pixel] = 0;
                        if (surface.Pattern == null && surface.Edges == null && surface.Contours == null && surface.CutEdges == null)
                        {
                            rgbBytes[3 * pixel] = (byte)surface.Rgb;
                            rgbBytes[3 * pixel + 1] = (byte)(surface.Rgb >> 8);
                            rgbBytes[3 * pixel + 2] = (byte)(surface.Rgb >> 16);
                            continue;
                        }
                        double patternInk = surface.Pattern?.Coverage(x, y, stepX, stepY) ?? 0;
                        double edgeInk = surface.Edges?.Coverage(x, y, stepX, stepY) ?? 0;
                        double cutInk = surface.CutEdges?.Coverage(x, y, stepX, stepY) ?? 0;
                        if (faceEdgeInk != null && (edgeInk > 0 || cutInk > 0))
                            faceEdgeInk[pixel] = (int)Math.Round(Math.Min(Math.Max(edgeInk, cutInk), 1) * 255) << 24
                                | (cutInk > edgeInk ? surface.CutEdges! : surface.Edges!).Color;
                        var primary = surface.Contours?.Primary;
                        var secondary = surface.Contours?.Secondary;
                        double primaryInk = primary?.Coverage(x, y, stepX, stepY) ?? 0;
                        double secondaryInk = secondary?.Coverage(x, y, stepX, stepY) ?? 0;
                        for (int channel = 0; channel < 3; channel++)
                        {
                            int tint = (surface.Rgb >> (channel * 8)) & 255;
                            double inked = ApplyInk(surface, channel, tint, patternInk, edgeInk, cutInk);
                            if (secondary != null) inked += (((secondary.Color >> (channel * 8)) & 255) - inked) * secondaryInk;
                            if (primary != null) inked += (((primary.Color >> (channel * 8)) & 255) - inked) * primaryInk;
                            rgbBytes[3 * pixel + channel] = (byte)Math.Round(inked);
                        }
                    }
                }
            }
        }
        bool[]? solarShadows = annotation != null && sceneLight.HasValue && shadows != null
            ? new bool[depth.Length] : null;
        Func<double, double, double, bool>? shadedAt = null;
        if (shadows != null && shadowReceivers != null)
            shadedAt = shadows.Apply(rgbBytes, depth, shadowReceivers, columns, rows, left, top, stepX, stepY,
                anchorX, anchorY, factor, solarShadows);
        if (faceEdgeInk != null) PaintOutlineHalves(faceEdgeInk);
        CompositePanes();
        PaintInk();
        annotation?.Paint(rgbBytes, columns, rows, left, top, stepX, stepY, depth, solarShadows,
            shadows?.ShadowMultiplier ?? 1, shadedAt);
        page.DrawImage(new PdfRasterImage(columns, rows, rgbBytes) { TransparentWhite = true }, left, bottom, width, height);
        if (annotation != null)
        {
            page.BeginClip(left, bottom, width, height);
            annotation.DrawLabels(page);
            page.EndClip();
        }
        DrawSavedNotes();
        return (left, bottom, width, height);

        void DrawSavedNotes()
        {
            if (display != null && !camera.Active)
                PlanPrinter.DrawSpatialNotes(page, document, view, camera.Right, camera.Up, point =>
                {
                    var p = Project(point);
                    return (p.X, p.Y);
                });
        }

        // An edge is inked with its face, which gives the half of the stroke that lies on the face. Where the other half
        // hangs over the background or over something clearly farther, it is inked here, before the panes, so that a
        // pane in front tints both halves alike.
        void PaintOutlineHalves(int[] onFaces)
        {
            var ink = new float[depth.Length];
            var inkColor = new int[depth.Length];
            var inkDepth = new double[depth.Length];
            foreach (var (surface, edges) in surfaces.Where(surface => surface.Transmission == 0)
                .SelectMany(surface => new[] { surface.Edges, surface.CutEdges }.OfType<ViewportSurfaceEdges>(),
                    (surface, edges) => (surface, edges)))
            {
                var origin = surface.Rings[0][0];
                // How far the face itself can recede across the width of the stroke.
                double slack = (Math.Abs(surface.DepthX) + Math.Abs(surface.DepthY)) * (edges.Width / 2 + stepX) + 1e-6;
                edges.Visit(left, top, stepX, stepY, columns, rows, (pixel, coverage, x, y) =>
                {
                    double z = origin.Depth + (x - origin.X) * surface.DepthX + (y - origin.Y) * surface.DepthY;
                    if (!(depth[pixel] > z + slack)) return;
                    // The nearer stroke wins; of two at one depth, the one that covers more of the pixel.
                    if (ink[pixel] > 0 && (z > inkDepth[pixel] + slack
                        || z >= inkDepth[pixel] - slack && coverage <= ink[pixel])) return;
                    ink[pixel] = (float)coverage;
                    inkColor[pixel] = edges.Color;
                    inkDepth[pixel] = z;
                });
            }
            for (int pixel = 0; pixel < ink.Length; pixel++)
            {
                if (!(ink[pixel] > 0)) continue;
                // A face that shares the edge has inked part of the same stroke already: add only what is missing.
                int level = (int)Math.Round(ink[pixel] * 255);
                int done = (onFaces[pixel] & 0xffffff) == inkColor[pixel] ? onFaces[pixel] >>> 24 : 0;
                if (level <= done) continue;
                double add = (level - done) / (255d - done);
                for (int channel = 0; channel < 3; channel++)
                {
                    double shade = rgbBytes[3 * pixel + channel];
                    rgbBytes[3 * pixel + channel] = (byte)Math.Round(
                        shade + (((inkColor[pixel] >> (channel * 8)) & 255) - shade) * add);
                }
                if (level >= 128) depth[pixel] = inkDepth[pixel];
            }
        }

        void PaintInk()
        {
            foreach (var (from, to, strokeWidth, color) in inkLines)
            {
                double dx = to.X - from.X, dy = to.Y - from.Y, lengthSquared = dx * dx + dy * dy;
                var stroke = new ViewportSurfaceEdges([((from.X, from.Y), (to.X, to.Y))], strokeWidth, color);
                double margin = strokeWidth / 2 + Math.Max(stepX, stepY);
                int firstColumn = AtColumn(Math.Min(from.X, to.X) - margin), lastColumn = AtColumn(Math.Max(from.X, to.X) + margin);
                int firstRow = RasterIndex((top - Math.Max(from.Y, to.Y) - margin) / stepY, rows);
                int lastRow = RasterIndex((top - Math.Min(from.Y, to.Y) + margin) / stepY, rows);
                // The stroke lies on its own surface, which slopes away from the viewer beside the outline.
                double bias = 2 * strokeWidth / factor;
                for (int row = firstRow; row <= Math.Min(lastRow, rows - 1); row++)
                for (int column = firstColumn; column <= Math.Min(lastColumn, columns - 1); column++)
                {
                    double x = left + (column + 0.5) * stepX, y = top - (row + 0.5) * stepY;
                    double ink = stroke.Coverage(x, y, stepX, stepY);
                    if (!(ink > 0)) continue;
                    double along = Math.Clamp(((x - from.X) * dx + (y - from.Y) * dy) / lengthSquared, 0, 1);
                    int pixel = row * columns + column;
                    if (from.Depth + along * (to.Depth - from.Depth) > depth[pixel] + bias) continue;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        double shade = rgbBytes[3 * pixel + channel];
                        rgbBytes[3 * pixel + channel] = (byte)Math.Round(
                            shade + (((stroke.Color >> (channel * 8)) & 255) - shade) * Math.Min(ink, 1));
                    }
                }
            }
        }

        void CompositePanes()
        {
            var panes = surfaces.Select((surface, order) => (surface, order)).Where(pair => pair.surface.Transmission > 0)
                .Select(pair => new Pane(pair.surface, pair.order, FirstRow(pair.surface), LastRow(pair.surface)))
                .Where(pane => pane.FirstRow < pane.LastRow).OrderBy(pane => pane.FirstRow).ToArray();
            if (panes.Length == 0) return;
            var activePanes = new List<Pane>();
            var spans = new List<PaneSpan>();
            var activeSpans = new List<PaneSpan>();
            var hits = new List<PaneHit>();
            int nextPane = 0, lastRow = panes.Max(pane => pane.LastRow);
            for (int row = panes[0].FirstRow; row < lastRow; row++)
            {
                activePanes.RemoveAll(pane => pane.LastRow <= row);
                while (nextPane < panes.Length && panes[nextPane].FirstRow == row)
                    activePanes.Add(panes[nextPane++]);
                double y = top - (row + 0.5) * stepY;
                spans.Clear();
                foreach (var pane in activePanes)
                {
                    GetCrossings(pane.Surface, y, crossings);
                    for (int i = 1; i < crossings.Count; i += 2)
                    {
                        int start = AtColumn(crossings[i - 1]), end = AtColumn(crossings[i]);
                        if (start < end) spans.Add(new(pane, start, end));
                    }
                }
                if (spans.Count == 0) continue;
                spans.Sort(static (a, b) => a.Start.CompareTo(b.Start));
                activeSpans.Clear();
                int nextSpan = 0, lastColumn = spans.Max(span => span.End);
                for (int column = spans[0].Start; column < lastColumn; column++)
                {
                    activeSpans.RemoveAll(span => span.End <= column);
                    while (nextSpan < spans.Count && spans[nextSpan].Start == column)
                        activeSpans.Add(spans[nextSpan++]);
                    hits.Clear();
                    int pixel = row * columns + column;
                    double x = left + (column + 0.5) * stepX;
                    foreach (var span in activeSpans)
                    {
                        var surface = span.Pane.Surface;
                        var origin = surface.Rings[0][0];
                        double z = origin.Depth + (x - origin.X) * surface.DepthX + (y - origin.Y) * surface.DepthY;
                        if (!(z < depth[pixel])) continue;
                        double light = sceneLight.HasValue && shadows != null
                            && (surface.Receiver == ShadowReceiver.FacingAway || shadedAt?.Invoke(x, y, z) == true)
                            ? shadows.ShadowMultiplier : 1;
                        hits.Add(new(span.Pane, z, surface.Pattern?.Coverage(x, y, stepX, stepY) ?? 0,
                            surface.Edges?.Coverage(x, y, stepX, stepY) ?? 0,
                            surface.CutEdges?.Coverage(x, y, stepX, stepY) ?? 0, light));
                    }
                    if (hits.Count == 0) continue;
                    // Surfaces can cross in the view. Sort where each output ray actually meets them.
                    hits.Sort(static (a, b) => a.Depth == b.Depth
                        ? b.Pane.Order.CompareTo(a.Pane.Order) : b.Depth.CompareTo(a.Depth));
                    for (int channel = 0; channel < 3; channel++)
                    {
                        double color = rgbBytes[3 * pixel + channel];
                        foreach (var hit in hits)
                        {
                            var surface = hit.Pane.Surface;
                            double tint = ((surface.Rgb >> (channel * 8)) & 255) * hit.ShadowFactor;
                            color = tint * (1 - surface.Transmission) + color * surface.Transmission;
                            color = ApplyInk(surface, channel, color, hit.PatternInk, hit.EdgeInk, hit.CutInk);
                        }
                        rgbBytes[3 * pixel + channel] = (byte)Math.Round(color);
                    }
                }
            }
        }
    }

    private static (double X, double Y, double Width, double Height)? DrawAnalyticalStrokes(PdfPage page,
        IReadOnlyList<AnalyticalStroke> strokes, double x0, double y0, double x1, double y1)
    {
        if (x1 <= x0 || y1 <= y0) return null;
        double left = double.PositiveInfinity, bottom = double.PositiveInfinity;
        double right = double.NegativeInfinity, top = double.NegativeInfinity;
        foreach (var (from, to, width, color) in strokes)
        {
            if (!ElevationPrinter.ClipSegment(from.X, from.Y, to.X, to.Y, x0, y0, x1, y1,
                out double ax, out double ay, out double bx, out double by)) continue;
            if (double.IsPositiveInfinity(left)) page.BeginClip(x0, y0, x1 - x0, y1 - y0);
            double half = width / 2;
            left = Math.Min(left, Math.Min(ax, bx) - half);
            right = Math.Max(right, Math.Max(ax, bx) + half);
            bottom = Math.Min(bottom, Math.Min(ay, by) - half);
            top = Math.Max(top, Math.Max(ay, by) + half);
            page.DrawLine(ax, ay, bx, by, width,
                new PdfColor((color & 255) / 255d, ((color >> 8) & 255) / 255d, (color >> 16) / 255d));
        }
        if (double.IsPositiveInfinity(left)) return null;
        page.EndClip();
        left = Math.Max(left, x0);
        bottom = Math.Max(bottom, y0);
        return (left, bottom, Math.Min(right, x1) - left, Math.Min(top, y1) - bottom);
    }

    private static InstanceTransform? VerifiedRpcPlacement(InstanceTransform? candidate, Element type, double[] worldBounds)
    {
        if (candidate is not { Origin.Length: 3, BasisX.Length: 3, BasisY.Length: 3, BasisZ.Length: 3 } placement
            || placement.SymbolId != type.Id || !type.BoundingBoxIsHeaderOutline || !ValidOutline(type.BoundingBox))
            return null;

        // Check that the placed type outline reproduces the saved world box before applying an oblique plane.
        var local = type.BoundingBox!;
        for (int axis = 0; axis < 3; axis++)
        {
            double x = placement.BasisX[axis], y = placement.BasisY[axis], z = placement.BasisZ[axis];
            double max = placement.Origin[axis] + OutlineSupport(local, x, y, z);
            double min = placement.Origin[axis] - OutlineSupport(local, -x, -y, -z);
            if (!(Math.Abs(max - worldBounds[3 + axis]) <= 1e-6 && Math.Abs(min - worldBounds[axis]) <= 1e-6))
                return null;
        }
        return placement;
    }

    /// <summary>The parts of the straight lines that an odd number of the lines along them cover.</summary>
    private static List<((double X, double Y) Start, (double X, double Y) End)> CoveredOddTimes(
        IReadOnlyList<((double X, double Y) Start, (double X, double Y) End)> lines)
    {
        const double tolerance = 1e-6;
        var result = new List<((double X, double Y) Start, (double X, double Y) End)>();
        var taken = new bool[lines.Count];
        var ends = new List<double>();
        for (int i = 0; i < lines.Count; i++)
        {
            var origin = lines[i].Start;
            double dx = lines[i].End.X - origin.X, dy = lines[i].End.Y - origin.Y, length = double.Hypot(dx, dy);
            if (taken[i] || !(length > tolerance)) continue;
            double ux = dx / length, uy = dy / length;
            double Off((double X, double Y) point) => Math.Abs((point.X - origin.X) * uy - (point.Y - origin.Y) * ux);
            double Along((double X, double Y) point) => (point.X - origin.X) * ux + (point.Y - origin.Y) * uy;
            ends.Clear();
            for (int j = i; j < lines.Count; j++)
            {
                var (start, end) = lines[j];
                if (taken[j] || Off(start) > tolerance || Off(end) > tolerance) continue;
                taken[j] = true;
                ends.Add(Along(start));
                ends.Add(Along(end));
            }
            ends.Sort();
            // Every end changes the count by one, so every other span between the sorted ends has an odd count.
            for (int k = 0; k + 1 < ends.Count; k += 2)
                if (ends[k + 1] - ends[k] > tolerance)
                    result.Add(((origin.X + ux * ends[k], origin.Y + uy * ends[k]),
                        (origin.X + ux * ends[k + 1], origin.Y + uy * ends[k + 1])));
        }
        return result;
    }

    private static bool ValidOutline(double[]? bounds) =>
        bounds is { Length: 6 } && bounds.All(double.IsFinite)
        && bounds[0] <= bounds[3] && bounds[1] <= bounds[4] && bounds[2] <= bounds[5];

    private static double OutlineSupport(double[] bounds, double x, double y, double z) =>
        x * bounds[x < 0 ? 0 : 3] + y * bounds[y < 0 ? 1 : 4] + z * bounds[z < 0 ? 2 : 5];

    /// <summary>The direction to the sun of a Shaded or Realistic view whose lighting follows the camera, in model space. The saved
    /// angles live in the camera's own frame: the azimuth turns from the viewing direction towards the right of the
    /// screen, and the altitude rises from the plane of the view's horizontal axes towards its up axis. In an isometric
    /// view that is higher than the horizon altitude of the same numbers. The lighting model is the calibrated one for
    /// zero configured ambient light; other views have none.</summary>
    private static Vector3? ViewRelativeSun(ViewCropFrame camera, ViewModelDisplay? display)
    {
        if (display is not { Surfaces: 4 or 8, Transparency: 0 }
            || display.Lighting is not { Lighting: 1, Ambient: 0, Sunlight: >= 0 and <= 100, ViewRelativeSun: { } angles }) return null;
        double cosAltitude = Math.Cos(angles.Altitude);
        double ahead = Math.Cos(angles.Azimuth) * cosAltitude, aside = Math.Sin(angles.Azimuth) * cosAltitude;
        double up = Math.Sin(angles.Altitude);
        var sun = new Vector3(
            (float)(ahead * camera.Look[0] + aside * camera.Right[0] + up * camera.Up[0]),
            (float)(ahead * camera.Look[1] + aside * camera.Right[1] + up * camera.Up[1]),
            (float)(ahead * camera.Look[2] + aside * camera.Right[2] + up * camera.Up[2]));
        return sun.Z > 0 && float.IsFinite(sun.X) && float.IsFinite(sun.Y) ? sun : null;
    }

    private static double SolarFaceLight(double[] normal, Vector3 sun, Vector3 half, int intensity,
        int? shininess, double smoothness)
    {
        double diffuse = Math.Max(0, Dot(sun.X, sun.Y, sun.Z, normal));
        double light = SolarStudyOverlay.LightFloor(sun, intensity) + diffuse;
        if (diffuse > 0 && smoothness > 0 && shininess is int exponent
            && Dot(half.X, half.Y, half.Z, normal) is > 0 and double facing)
            light += smoothness * Math.Pow(Math.Min(facing, 1), exponent);
        return light;
    }

    private static int ShadeTerrainCut(int color, double[] normal, Vector3 sun, int intensity)
    {
        // shortcut: calibrated for vertical terrain cuts with zero configured ambient light.
        double sky = SolarStudyOverlay.LightFloor(sun, intensity);
        double direct = Math.Max(0, sun.X * normal[0] + sun.Y * normal[1]);
        return ShadeColor(color, sky + direct);
    }

    private static int ShadeColor(int color, double light)
    {
        // Saturate each colour channel, reserving pure white for the viewport background.
        int Scale(int channel) => Math.Min(254, (int)Math.Round(((color >> channel) & 255) * light));
        return Scale(0) | Scale(8) << 8 | Scale(16) << 16;
    }

    private static double ApplyInk(Surface surface, int channel, double color, double patternInk, double edgeInk, double cutInk)
    {
        if (surface.Pattern is { } pattern)
            color += (((pattern.Color >> (channel * 8)) & 255) - color) * patternInk;
        if (surface.Edges is { } edges)
            color += (((edges.Color >> (channel * 8)) & 255) - color) * edgeInk;
        if (surface.CutEdges is { } cut)
            color += (((cut.Color >> (channel * 8)) & 255) - color) * cutInk;
        return color;
    }

    private static void GetCrossings(Surface surface, double y, List<double> crossings)
    {
        crossings.Clear();
        // The even-odd crossings include the face's opening loops.
        foreach (var ring in surface.Rings)
        {
            var previous = ring[^1];
            foreach (var next in ring)
            {
                if ((previous.Y > y) != (next.Y > y))
                    crossings.Add(previous.X + (next.X - previous.X) * (y - previous.Y) / (next.Y - previous.Y));
                previous = next;
            }
        }
        crossings.Sort();
    }

    private static double Dot(double x, double y, double z, double[] axis) => x * axis[0] + y * axis[1] + z * axis[2];

    private static int RasterIndex(double coordinate, int count) => (int)Math.Clamp(Math.Ceiling(coordinate - 0.5), 0, count);
}
