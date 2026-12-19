namespace RvtIO.Print;

using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Pdf;

/// <summary>An elevation view that can be printed: its element id, name and the direction it looks at, decoded from the
/// name (North, South, East, West).</summary>
/// <param name="ViewId">The element id of the view.</param>
/// <param name="Name">The view name.</param>
/// <param name="Direction">The direction the view looks at: north, south, east or west.</param>
/// <param name="Scale">The view scale denominator.</param>
public sealed record ElevationView(int ViewId, string Name, string Direction, int Scale)
{
    /// <summary>Lossless decimal native 64-bit Revit element ID when the file renumbered it to fit <see cref="ViewId"/>; null when unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceElementId { get; init; }
}

/// <summary>A section trace on a plan: the polyline points in model millimetres and whether they are
/// the file's decoded extent (bounded: drawn as-is) or a legacy straight-line mark (a ray through the
/// two points, extended to the drawing bounds the way an undecodable trace was always drawn).</summary>
internal sealed record SectionMark(List<(double X, double Y)> Points, bool Bounded, string Name, int ViewId = 0,
    bool UsesPlanExtent = false);

/// <summary>
/// Prints an elevation from the 3D geometry the reader decodes: every planar face of the model (walls, floors, roofs,
/// columns, windows and doors) is projected on the vertical plane of the view, painted white from the farthest to the
/// nearest and outlined when it faces the viewer. The view plane itself is not decoded yet, so the direction is taken
/// from the view name (North, South, East, West); a section is not printed (see docs/printing.md).
/// </summary>
public static partial class ElevationPrinter
{
    private const double FeetToMillimetres = 304.8;
    internal const double ModelCropDatumMarginFeetOnPaper = 43d / 512;

    /// <param name="document">The opened document.</param>
    /// <param name="host">The curtain wall.</param>
    /// <param name="panelOrder">The panel ids to resolve when the wall's stored order is not read; the stored order by
    /// default.</param>
    internal static (List<Element> Panels, bool Complete)? ResolveCurtainPanels(RvtDocument document, Element host,
        int[]? panelOrder = null)
    {
        if (host.CategoryId != (int)BuiltInCategory.OST_Walls
            || (panelOrder ?? host.SerializedCurtainPanelOrder) is not { Length: > 0 } order
            || document.GetElement(host.TypeId)?.RootClassIs("NewCurtainWallType") != true) return null;

        var panels = order.Select(document.GetElement).OfType<Element>().Where(panel => panel is
            { IsDiscovered: false, Geometry: { } panelGeometry }
            && panel.SerializedHostId == host.Id && panel.NativeIsSymbol != true
            && panel.SerializedUnplacedOwnerId is not > 0
            && panelGeometry.Faces.Any(face => !face.CurvedSurface && face.OuterVertices is { Count: >= 3 })).ToList();
        return (panels, panels.Count == order.Length);
    }

    /// <summary>The elevation views of the document: named North, South, East or West, by name.</summary>
    /// <param name="document">The opened document.</param>
    public static IReadOnlyList<ElevationView> Views(RvtDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var views = new List<ElevationView>();
        // The views the project places on a sheet: a section-class view without a compass word in its name is only
        // printed when a sheet places it (the library of the file holds hundreds of family sections otherwise).
        var placedViews = new HashSet<int>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Viewports) continue;
            if (element.ViewportViewId is int placedId) placedViews.Add(placedId);
        }
        foreach (var element in document.Elements)
        {
            if (element.RootClassName is not ("DBViewSection" or "DBViewElevation") && element.NativeRecordClass != 1016)
                continue;
            if (element.LookupParameter(BuiltInParameter.VIEW_NAME)?.Value is not string name || name.Length == 0)
                continue;
            // A view of the section class is a section even when its name carries no compass word (a stair detail).
            bool sectionClass = element.RootClassName is "DBViewSection" or "DBViewElevation"
                || element.NativeRecordClass == 1016;
            bool placed = placedViews.Contains(element.Id);
            string? direction = DirectionOf(name) ?? (sectionClass && placed ? "section" : null);
            if (direction == null) continue;
            int? storedScale = element.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value as int?;
            int scale = storedScale is int value && value > 0 ? value : direction == "section" ? 0 : 100;
            // A detail section (1:10 to 1:50) is drawn from the same whole-model projection, which is not the detail:
            // only a building section (1:100 or wider, with its scale decoded) is printed, and a stair section, which
            // projects its stairs alone.
            bool section = direction == "section";
            bool planeDecoded = element.ViewDirection is { Length: 3 };
            // A section is printed when it is a building section (1:100 or wider), a stair section, or a detail section
            // whose cutting plane the reader decoded: the detail is then cut at its plane inside a window around it.
            if (section && (scale == 0 || scale < 100) && !name.Contains("stair", StringComparison.OrdinalIgnoreCase)
                && !(planeDecoded && placed))
                continue;
            views.Add(new ElevationView(element.Id, name, direction, scale)
            {
                SourceElementId = RvtIO.Sheets.SheetCatalog.SourceIdText(document.RawData, element.Id, element),
            });
        }
        views.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        return views;
    }

    /// <summary>The direction a view name looks at, or null when the name is not a compass elevation.</summary>
    internal static string? DirectionOf(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("north")) return "north";
        if (lower.Contains("south")) return "south";
        if (lower.Contains("east")) return "east";
        if (lower.Contains("west")) return "west";
        if (lower.Contains("section")) return "section";
        return null;
    }

    /// <summary>The projected faces of an elevation: the polygons in view millimetres for the fills, the frame
    /// extents, the faces that get an outline, and the visible edges to ink (shared coplanar diagonals removed,
    /// duplicates drawn once).</summary>
    internal sealed record ElevationContent(
        List<(List<(double X, double Y)> Points, double Depth, bool Outline)> Faces,
        List<(double Y, string Label, double X0, double X1)> Levels,
        List<(double X, string Name)> Grids,
        List<(List<(double X, double Y)> Points, double Depth, bool Terrain)> Context,
        List<CollectedEdge> Edges,
        double MinX, double MinY, double MaxX, double MaxY,
        TerrainHatch? GroundHatch = null,
        IReadOnlyDictionary<double, NativeLevelLine>? NativeLevels = null,
        IReadOnlyDictionary<double, NativeGridLine>? NativeGrids = null,
        List<CollectedEdge>? Insulation = null,
        IReadOnlyList<DetailAnnotations.BreakLine>? DetailBreaks = null,
        IReadOnlyList<DetailAnnotations.LayerHatch>? LayerHatches = null,
        IReadOnlyList<CircularAnnotations.Placement>? AnnotationSymbols = null,
        SurfaceHatches? Hatch = null,
        IReadOnlyDictionary<List<(double X, double Y)>, ModelHatch>? ModelHatches = null,
        IReadOnlyDictionary<List<(double X, double Y)>, CastShadow>? CastShadows = null,
        (int Sky, int Horizon, int? Ground)? SkyGradient = null,
        List<List<(double X, double Y)>>? SiteSilhouettes = null,
        bool OpaqueSection = false,
        IReadOnlyList<CollectedEdge>? SiteOutlines = null,
        IReadOnlyDictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>? FaceOpenings = null,
        VisibleSiteFacets? ForegroundSite = null,
        IReadOnlyList<SectionBand>? SectionBands = null,
        IReadOnlyList<List<(double X, double Y)>>? DetailCutFaces = null,
        AmbientGlazing? Glazing = null,
        IReadOnlyDictionary<List<(double X, double Y)>, AmbientPatch>? AmbientTones = null,
        IReadOnlyDictionary<List<(double X, double Y)>, double?>? FaceFills = null,
        IReadOnlyDictionary<List<(double X, double Y)>, (double Gray, double Opacity)>? DetailGlass = null,
        IReadOnlyDictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>? TerrainClippedFaces = null,
        IReadOnlyDictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>? WallClippedFaces = null,
        bool KeepDoorDepths = false,
        IReadOnlyList<List<(double X, double Y)>>? SectionBillboards = null,
        IReadOnlyDictionary<byte, List<List<(double X, double Y)>>>? PlantTones = null,
        IReadOnlyDictionary<byte, AmbientPatch>? PlantTerrainTones = null,
        IReadOnlyList<BillboardTone>? PlantPanelBlends = null,
        IReadOnlyDictionary<List<(double X, double Y)>, AmbientPatch>? ScreenTones = null,
        IReadOnlyList<SectionRebarPiece>? Reinforcement = null,
        bool EngineeringHiddenLine = false, ZoneSectionLines? ZoneBoundaries = null,
        bool ShadedElectricalView = false,
        IReadOnlyDictionary<List<(double X, double Y)>, PdfColor>? SolidSurfaces = null,
        IReadOnlyList<(PdfColor Color, List<List<(double X, double Y)>> Rings)>? SolidCuts = null,
        bool WhiteSiteSilhouettes = false,
        IReadOnlyList<List<(double X, double Y)>>? AmbientSiteCylinders = null,
        IReadOnlyDictionary<List<(double X, double Y)>, SmoothSurface>? FurnitureAmbientSurfaces = null,
        IReadOnlyList<BillboardTone>? BillboardTones = null,
        SectionSiteProjection? SectionSite = null,
        List<CastShadow>? SiteSolidShadows = null,
        bool CoarseReinforcement = false);

    internal sealed record BillboardTone(List<List<(double X, double Y)>> Rings, AmbientPatch Tone);
    internal sealed record SectionSiteProjection(List<List<(double X, double Y)>> Rings, List<CollectedEdge> Edges);

    internal sealed record SectionBand(double Left, double Right, double Depth, ElevationContent Content);

    internal sealed record SurfaceHatches(double AnchorX, double AnchorY,
        IReadOnlyDictionary<List<(double X, double Y)>, (Parsing.TfBlockDeserializer.PatternGrid Grid, double Width)> Faces,
        IReadOnlyDictionary<List<(double X, double Y)>, DashedSurfaceHatch> DashedFaces,
        bool UseClippedLines,
        IReadOnlyDictionary<List<(double X, double Y)>, List<SurfaceHatchRegion>>? Regions = null);

    internal sealed record RoundShaft(double CenterX, double Radius, double AnchorX);

    internal sealed record DashedSurfaceHatch(IReadOnlyList<Parsing.TfBlockDeserializer.PatternGrid> Grids,
        RoundShaft? Shaft, double PenWidth, PdfColor? Color = null, double Compression = 1, double AnchorShift = 0);

    internal sealed record SurfaceHatchRegion(Parsing.TfBlockDeserializer.PatternGrid Grid,
        List<(double X, double Y)> Outer, List<List<(double X, double Y)>> Holes);

    internal sealed record ModelHatch(IReadOnlyList<FillHatch.ModelGrid> Grids,
        IReadOnlyList<List<(double X, double Y)>> Holes, PdfColor? Color = null, double Width = 0.1);

    internal sealed record TerrainHatch(double AnchorX, double AnchorY, double BaseY,
        IReadOnlyList<CollectedEdge> Profile, IReadOnlyList<Parsing.TfBlockDeserializer.PatternGrid> Grids,
        IReadOnlyList<List<(double X, double Y)>>? SectionMasks = null, CastShadow? Shadow = null, PdfColor? Color = null);

    internal sealed record NativeLevelLine(double Left, double HeadX, double HeadY, double LineEnd, double Radius,
        (double X, double Y)? Elbow, int SymbolId = 0, int LineCategory = 0);
    internal sealed record NativeGridLine(double Bottom, double Top, double Radius, NativeGridLeader? Leader = null,
        int SymbolId = 0);
    internal sealed record NativeGridLeader(double EndY, (double X, double Y) Elbow, double HeadX);

    /// <summary>Projects the model geometry on the vertical plane of a direction. Null when the model has no face.</summary>
    /// <summary>The categories a stair section draws: the stairs, their railings and supports. Treads and
    /// risers are their own categories (the tread/riser boards the plane passes through); without that mass a
    /// stair section leaves projection edges of the stair body inked that the reference hides behind it.</summary>
    private static readonly HashSet<int> StairCategories =
    [
        (int)BuiltInCategory.OST_Stairs, (int)BuiltInCategory.OST_StairsRailing,
        (int)BuiltInCategory.OST_StairsSupports, (int)BuiltInCategory.OST_Lines,
        (int)BuiltInCategory.OST_StairsTrisers,
    ];

    internal static ElevationContent? Collect(RvtDocument document, string direction, bool stairsOnly = false,
        Element? planeView = null, (double Width, double Height)? window = null, bool isDetail = false,
        (double X0, double Y0, double X1, double Y1)? cropWindow = null, int? viewportScale = null,
        int? phaseViewId = null)
    {
        ElevationContent? At(double[]? source, List<SectionJog>? jogs = null) =>
            CollectPlane(document, direction, stairsOnly, planeView, window, isDetail, cropWindow,
                viewportScale, source, phaseViewId, jogs);
        if (direction != "section" || planeView is not
            {
                SectionViewerId: int viewerId, ViewOrigin: { Length: 3 } origin,
                ViewDirection: { Length: 3 } look, ViewHorizontalDirection: { Length: 3 } horizontal,
                ViewVerticalDirection: { Length: 3 } vertical,
            } || document.RawData.SectionViews?.GetValueOrDefault(viewerId).FrontCut is not { Count: >= 4 } frontCut
            || frontCut.Count % 2 != 0) return At(planeView?.ViewOrigin);

        const double tolerance = 0.1; // Same model precision as the projected edges.
        var points = frontCut.Select(p => (X: Project(p, horizontal), Y: Project(p, vertical),
            Depth: Project(p, look))).ToArray();
        if (points[0].X > points[^1].X) Array.Reverse(points);
        if (points.Any(p => Math.Abs(p.Y - points[0].Y) > tolerance)) return At(origin);
        for (int i = 0; i < points.Length; i += 2)
        {
            var start = points[i];
            var end = points[i + 1];
            if (end.X - start.X <= tolerance || Math.Abs(end.Depth - start.Depth) > tolerance
                || i > 0 && Math.Abs(start.X - points[i - 1].X) > tolerance) return At(origin);
        }

        var bands = new List<SectionBand>(points.Length / 2);
        double originalDepth = Project(origin, look);
        ElevationContent? original = null;
        for (int i = 0; i < points.Length; i += 2)
        {
            // A section's end marks bound its plan symbol. The end planes extend to the model crop.
            double left = i == 0 ? double.NegativeInfinity : points[i].X;
            double right = i + 2 == points.Length ? double.PositiveInfinity : points[i + 2].X;
            if (cropWindow is { } crop && (right <= crop.X0 || left >= crop.X1)) continue;
            double depth = points[i].Depth, depthShift = depth - originalDepth;
            bool atOriginal = Math.Abs(depthShift) <= tolerance;
            if (atOriginal && cropWindow is { } detail && left <= detail.X0 && right >= detail.X1)
                return At(origin);
            List<SectionJog>? jogs = null;
            if (i > 0 && points[i - 1].Depth > depth + tolerance)
                (jogs ??= []).Add(new(left, points[i - 1].Depth));
            if (i + 2 < points.Length && points[i + 2].Depth > depth + tolerance)
                (jogs ??= []).Add(new(right, points[i + 2].Depth));
            double delta = depthShift / FeetToMillimetres;
            double[] bandOrigin = atOriginal ? origin : [origin[0] + look[0] * delta, origin[1] + look[1] * delta,
                origin[2] + look[2] * delta];
            var bandContent = At(bandOrigin, jogs);
            if (bandContent == null) continue;
            if (atOriginal) original ??= bandContent;
            else bandContent = bandContent with { Edges = TrimProjectedEdgesAtCuts(bandContent.Edges).ToList() };
            bands.Add(new(left, right, depth, bandContent));
        }
        if (bands.Count == 0) return null;
        var frame = original ?? At(origin) ?? bands[0].Content;
        return frame with
        {
            MinX = Math.Min(frame.MinX, bands.Min(band => band.Content.MinX)),
            MinY = Math.Min(frame.MinY, bands.Min(band => band.Content.MinY)),
            MaxX = Math.Max(frame.MaxX, bands.Max(band => band.Content.MaxX)),
            MaxY = Math.Max(frame.MaxY, bands.Max(band => band.Content.MaxY)),
            SectionBands = bands,
        };
    }

    // A polygon mesh is drawn in the subcategory its graphics style names, and a view can hide that subcategory alone, as
    // it does the Light Source of lighting fixtures. The element's own category stays visible then.
    internal static bool MeshHiddenInView(RvtDocument document, GeoFace face, IReadOnlySet<int>? hiddenCategories) =>
        face.PolyMeshStyle > 0 && hiddenCategories != null
        && document.RawData.GraphicsStyles?.TryGetValue(face.PolyMeshStyle, out var style) == true
        && hiddenCategories.Contains(style.Category);

    private static ElevationContent? CollectPlane(RvtDocument document, string direction, bool stairsOnly,
        Element? planeView, (double Width, double Height)? window, bool isDetail,
        (double X0, double Y0, double X1, double Y1)? cropWindow, int? viewportScale, double[]? projectionOrigin,
        int? phaseViewId, List<SectionJog>? jogs)
    {
        double[] planeOrigin = [];
        bool cut = false;
        double[] H, V, D;
        if (projectionOrigin is { Length: 3 } origin && planeView is { ViewDirection: { Length: 3 } dir,
            ViewVerticalDirection: { Length: 3 } vert, ViewHorizontalDirection: { Length: 3 } horiz })
        {
            (H, V, D) = (horiz, vert, dir);
            // Face vertices and the detail window use model millimetres; the file stores the view origin in feet,
            // like every model coordinate, so the cut plane and the detail window need it converted.
            planeOrigin = [origin[0] * FeetToMillimetres, origin[1] * FeetToMillimetres,
                origin[2] * FeetToMillimetres];
            // A near bound saved in front of the view origin is the plane the view is cut at, and the far bound is
            // measured from the origin itself.
            if (planeView.ViewCrop is { NearClip: double nearOffset } nearCrop
                && SheetComposer.ViewBasisMatches(planeView, nearCrop))
                for (int axis = 0; axis < 3; axis++)
                    planeOrigin[axis] += dir[axis] * nearOffset * FeetToMillimetres;
            // A section is cut at its plane: only what stands behind it is drawn.
            cut = direction == "section";
        }
        else
        {
        if (direction == "section")
        {
            // A section is not decoded to its cutting plane yet: it is projected along the short axis of the building,
            // the way a longitudinal section looks.
            double wallMinX = double.MaxValue, wallMinY = double.MaxValue;
            double wallMaxX = double.MinValue, wallMaxY = double.MinValue;
            foreach (var element in document.Elements)
            {
                if (element.CategoryId != (int)BuiltInCategory.OST_Walls) continue;
                if (element.Location is not { CurveType: "Line" } line) continue;
                foreach (var point in new[] { line.StartPoint, line.EndPoint })
                {
                    double x = point[0] * FeetToMillimetres, y = point[1] * FeetToMillimetres;
                    wallMinX = Math.Min(wallMinX, x); wallMaxX = Math.Max(wallMaxX, x);
                    wallMinY = Math.Min(wallMinY, y); wallMaxY = Math.Max(wallMaxY, y);
                }
            }
            direction = wallMaxX - wallMinX >= wallMaxY - wallMinY ? "south" : "east";
        }
        (H, V, D) = direction switch
        {
            "south" => (new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 1 }, new[] { 0.0, 1, 0 }),
            "north" => (new[] { -1.0, 0, 0 }, new[] { 0.0, 0, 1 }, new[] { 0.0, -1, 0 }),
            "east" => (new[] { 0.0, 1, 0 }, new[] { 0.0, 0, 1 }, new[] { -1.0, 0, 0 }),
            // The view of a 3D view: an isometric projection from above the south west corner.
            "iso" => (new[] { 0.7071068, -0.7071068, 0 }, new[] { 0.4082483, 0.4082483, 0.8164966 },
                new[] { 0.5773503, 0.5773503, -0.5773503 }),
            _ => (new[] { 0.0, -1, 0 }, new[] { 0.0, 0, 1 }, new[] { 1.0, 0, 0 }),
        };
        }
        // "iso" stands in for a 3D view and applies none of that view's crop or visibility.
        bool isometricStandIn = direction == "iso";
        var faces = new List<(List<(double X, double Y)> Points, double Depth, bool Outline)>();
        // The plants, the topography and the site surfaces print as the faded background of an elevation, behind the
        // building, the way the reference export fades them.
        var context = new List<(List<(double X, double Y)> Points, double Depth, bool Terrain)>();
        // The outlined faces for the shared-edge pass below, with their 3D rings for midpoint depths
        // and the category of the element they came from (a cut edge inks with its own category's pen).
        var edgeFaces = new List<ProjectionFace>();
        // Every face for the occlusion pass below, even a face turned away from the view, so that an edge hidden behind
        // nearer mass is not inked although the painter's fills cover it only visually. DepthPlane gives the depth a flat
        // face has at each point; where an edge is judged whole, a face counts at its nearest corner.
        var faceOccluders = new List<(double MinDepth, int ElementId, int? HostId, int CategoryId,
            PlanarOcclusion? Plane, FaceDepth? DepthPlane, bool MeshFacet, bool Transparent, bool RevealsBacking)>();
        var roofInsertFaces = new HashSet<int>();
        var stairMasks = new Dictionary<int, List<(double X, double Y)>>();
        var railingMaskDepths = new Dictionary<int, double>();
        var topRailEdges = new List<CollectedEdge>();
        var sweepProfiles = new List<CollectedEdge>();
        var elevationTubes = new List<(CollectedEdge Edge, int Owner, List<GeoFace> Patches)>();
        var elevationTubeOccluders = new Dictionary<(int Owner, GeoFace Face), int>();
        List<CollectedEdge>? jogEdges = jogs != null ? [] : null;
        var viewLines = new List<CollectedEdge>();
        // The chords where the cut plane slices through a face, in page coordinates: the cut profile of
        // solids the plane passes through. Transverse faces never outline, so the cut flag never marks their
        // boundary, yet the plane carves a profile out of them (a wall cross-section in a detail). Outline
        // faces keep their flagged boundary instead, so the same line is never inked twice. Each chord keeps
        // its source face normal and element type: a pair of parallel chords a type thickness apart gets the
        // type's layer boundaries drawn between them.
        var rawChords = new List<(double X1, double Y1, double X2, double Y2,
            double Nx, double Ny, double Nz, int TypeId, int CategoryId, double Depth)>();
        var wallChordSources = new Dictionary<int, (int WallId, int MaterialId)>();
        var slabChordOwners = new Dictionary<int, (int ElementId, int CategoryId)>();
        var roundCuts = new Dictionary<int, (double X, double Y, double Radius)>();
        var facetChords = new List<(int Index, double X1, double Y1, double X2, double Y2)>();
        var wallCutRegions = new List<(int WallId, int MaterialId, List<(double X, double Y)> Ring)>();
        bool hideModel = planeView?.LookupParameter(BuiltInParameter.VIEW_MODEL_DISPLAY_MODE)?.Value is 2;
        bool detailPath = window != null || isDetail || cropWindow != null;
        int viewScale = planeView?.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value is int scaleValue && scaleValue > 0
            ? scaleValue : 100;
        bool keepWindowJambs = !detailPath && viewScale >= 100;
        int lineScale = viewportScale ?? viewScale;
        double projectedPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls,
            false, lineScale, out double projectedPenWidth)
            ? projectedPenWidth : cut ? DefaultProjectionPen : DefaultOutlinePen;
        // The width of a projected line in model millimetres.
        double strokeWidth = lineScale * projectedPen;
        // An elevation inks each projected edge with the pen of its own category, so two lines print as one stroke
        // only when they lie closer than those pens say.
        var categoryStrokes = new Dictionary<int, double>();
        Func<CollectedEdge, double>? strokeOf = cut || isometricStandIn ? null : edge =>
        {
            if (edge.IsCut) return strokeWidth;
            if (!categoryStrokes.TryGetValue(edge.CategoryId, out double stroke))
                categoryStrokes[edge.CategoryId] = stroke = PenWidths.TryGetWidth(document, edge.CategoryId, false,
                    lineScale, out double width) ? lineScale * width : strokeWidth;
            return stroke;
        };
        var surfacePatterns = new Dictionary<List<(double X, double Y)>,
            (Parsing.TfBlockDeserializer.PatternGrid Grid, double Width)>();
        var modelHatches = new Dictionary<List<(double X, double Y)>, ModelHatch>();
        var solidSurfaces = new Dictionary<List<(double X, double Y)>, PdfColor>();
        var solidCuts = new List<(PdfColor Color, List<List<(double X, double Y)>> Rings)>();
        Dictionary<List<(double X, double Y)>, List<SurfaceHatchRegion>>? regionHatches = null;
        var faceFills = new Dictionary<List<(double X, double Y)>, double?>();
        var roundShaftFaces = new HashSet<int>();
        var turnedAwayFaces = new HashSet<int>();
        var paintOpenings = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
        var dashedSurfacePatterns = new Dictionary<List<(double X, double Y)>, DashedSurfaceHatch>();
        double shaftPatternPen = document.RawData.PenWidthTable is { } patternPens
            && PenWidths.TryPenWidth(patternPens, 1, viewportScale ?? viewScale, out double shaftWidth)
            ? shaftWidth : 0.18;
        double fillPatternWidth = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_FillPatterns,
            false, viewportScale ?? viewScale, out double patternWidth) ? patternWidth : 0.1;
        var sunSettings = !hideModel && !cut && !stairsOnly && planeOrigin.Length == 3 && Math.Abs(V[2] - 1) < 1e-9
            ? document.RawData.ViewGroundShadows?.GetValueOrDefault(planeView!.Id)
            : null;
        var shadows = ElevationShadows.Create(sunSettings, H, V, D);
        // A visible floor face can cast a shadow only if it reaches above the saved sun ground level.
        double floorShadowLevel = shadows != null && sunSettings is { GroundLevel: > 0 } light
            && document.GetElement(light.GroundLevel)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value
                is double groundLevel && double.IsFinite(groundLevel) ? groundLevel : double.NegativeInfinity;
        var elevationTerrainCrop = !hideModel && !cut && !stairsOnly && planeView?.ViewCrop is { Active: true } terrainCrop
            && SheetComposer.ViewBasisMatches(planeView, terrainCrop) ? SheetComposer.CropContentRect(terrainCrop)
            : ((double X0, double Y0, double X1, double Y1)?)null;
        var shadowTerrainCrop = shadows != null ? elevationTerrainCrop : null;
        // shortcut: keep the unlit ground backdrop white until its terrain coverage is decoded.
        (int Sky, int Horizon, int? Ground)? skyGradient = !hideModel && !cut && !stairsOnly && planeView is { ViewCrop.Active: true }
            && Math.Abs(V[2] - 1) < 1e-9
            && document.RawData.ViewSkyGradients?.TryGetValue(planeView.Id, out var sky) == true
            ? (sky.Sky, sky.Horizon, shadowTerrainCrop != null ? sky.Ground : null)
            : null;
        bool fineSection = cut && viewScale <= 50;
        bool keepDoorDepths = fineSection && !detailPath;
        int? viewDetail = planeOrigin.Length == 3
            ? planeView?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value as int? : null;
        bool showSurfacePatterns = planeView != null
            && document.RawData.OpaqueViewsWithSurfacePatterns?.Contains(planeView.Id) == true;
        bool sectionSurfacePatterns = false;
        bool sectionMaterialPatterns = planeOrigin.Length == 3 && planeView != null
            && document.RawData.SectionMaterialPatternViews?.TryGetValue(planeView.Id, out sectionSurfacePatterns) == true;
        bool consistentColors = sectionMaterialPatterns
            && document.RawData.ConsistentColorSectionViews?.Contains(planeView!.Id) == true;
        // shortcut: surface hatching in fine sections, until the view's coarse surface overrides are decoded.
        bool showDraftingPatterns = fineSection && showSurfacePatterns;
        var datumCrop = isDetail ? cropWindow : null;
        if (datumCrop == null && window == null && cut
            && planeView is { ViewAnnotationCropActive: true, ViewCrop: { Active: true } viewCrop }
            && SheetComposer.ViewBasisMatches(planeView, viewCrop))
            datumCrop = SheetComposer.CropContentRect(viewCrop);
        (double X0, double Y0, double X1, double Y1)? sectionAnnotationCrop = null;
        if (datumCrop is { } modelCrop && planeView?.ViewAnnotationCrop is { } offsets)
        {
            double paperToModel = FeetToMillimetres * (viewportScale ?? viewScale);
            sectionAnnotationCrop = (modelCrop.X0 - offsets.Left * paperToModel, modelCrop.Y0 - offsets.Bottom * paperToModel,
                modelCrop.X1 + offsets.Right * paperToModel, modelCrop.Y1 + offsets.Top * paperToModel);
        }
        var sectionCrop = cropWindow;
        if (fineSection && window == null && sectionCrop == null && planeView?.ViewCrop is { Active: true } sectionViewCrop
            && SheetComposer.ViewBasisMatches(planeView, sectionViewCrop))
            sectionCrop = SheetComposer.CropContentRect(sectionViewCrop);
        bool drawTerrainCut = !hideModel && planeOrigin.Length == 3 && !stairsOnly && !detailPath && viewScale >= 100;
        bool overviewSection = cut && drawTerrainCut;
        bool drawGround = drawTerrainCut || !hideModel && cut && !stairsOnly && sectionCrop != null;
        bool detailCallout = planeView?.SectionViewerId is int sectionViewer
            && document.RawData.SectionViews?.GetValueOrDefault(sectionViewer).ParentViewId is > 0;
        // The backing surfaces are available in a full section, outside the detail cut-cap pipeline.
        var glazing = fineSection && !detailPath && showSurfacePatterns && planeView != null
            && document.RawData.ViewAmbientLight?.TryGetValue(planeView.Id, out double ambientLight) == true
            ? new AmbientGlazing(ambientLight, detailCallout) : null;
        bool paintDetailCuts = cut && isDetail && cropWindow != null && planeView != null
            && document.RawData.OpaquePlanViews?.Contains(planeView.Id) == true;
        bool savedDetailCallout = paintDetailCuts && detailCallout && planeView != null
            && document.RawData.DetailSectionViews?.Contains(planeView.Id) == true;
        bool opaqueSection = cut && planeView != null && document.RawData.OpaquePlanViews?.Contains(planeView.Id) == true;
        bool opaqueFineSection = opaqueSection && fineSection && sectionCrop != null;
        // A section drawn without surface shading still fills its cut hosts with their material's cut pattern.
        bool unshadedCutSection = cut && !opaqueSection && fineSection && sectionCrop != null;
        bool fullSectionCallout = opaqueFineSection && detailCallout && !detailPath;
        bool regularFineSection = opaqueFineSection && !detailPath && !detailCallout;
        bool regularOpaqueSection = regularFineSection || opaqueSection && drawTerrainCut && showSurfacePatterns;
        var sectionTerrainCrop = opaqueSection && drawTerrainCut && showSurfacePatterns
            && planeView?.ViewCrop is { Active: true } sectionTerrainViewCrop
            && SheetComposer.ViewBasisMatches(planeView, sectionTerrainViewCrop)
            ? SheetComposer.CropContentRect(sectionTerrainViewCrop)
            : ((double X0, double Y0, double X1, double Y1)?)null;
        bool fineOverviewSection = sectionTerrainCrop.HasValue && viewDetail == 3;
        var unlitTerrainCrop = shadowTerrainCrop == null && elevationTerrainCrop.HasValue && planeView != null
            && document.RawData.OpaquePlanViews?.Contains(planeView.Id) == true ? elevationTerrainCrop : null;
        var terrainMaskCrop = sectionTerrainCrop ?? unlitTerrainCrop;
        var terrainOcclusion = shadowTerrainCrop != null ? shadows!.Terrain
            : terrainMaskCrop.HasValue ? new ElevationShadows.TerrainOcclusion(H, V, D) : null;
        var terrainFillCrop = (skyGradient != null ? elevationTerrainCrop : shadowTerrainCrop) ?? terrainMaskCrop;
        double ambientFraction = 0;
        var ambient = opaqueFineSection && (!detailPath || paintDetailCuts) && sectionCrop is { } lightCrop
            && document.RawData.ViewAmbientFractions?.TryGetValue(planeView!.Id, out ambientFraction) == true
            ? new AmbientOcclusion(ambientFraction, lightCrop, binaryVisibility: regularFineSection) : null;
        double overviewLight = 0;
        var overviewTerrainAmbient = sectionTerrainCrop is { } terrainLightCrop
            && document.RawData.ViewAmbientLight?.TryGetValue(planeView!.Id, out overviewLight) == true
            && overviewLight is > 0 and < 1
            ? new AmbientOcclusion(overviewLight, terrainLightCrop, terrainProjectionOnly: true) : null;
        const double overviewGlassGray = 253 / 255d;
        var overviewGlassPanes = overviewTerrainAmbient == null ? null : new HashSet<List<(double X, double Y)>>();
        bool screenShadows = ambient != null && glazing != null && detailCallout;
        var belowBaseWallFaces = paintDetailCuts && ambient != null
            ? new Dictionary<List<(double X, double Y)>, List<(double X, double Y)>>() : null;
        var screenPaneOwners = screenShadows ? new HashSet<int>() : null;
        var screenFloorOwners = screenShadows ? new HashSet<int>() : null;
        var patternedWallReceivers = screenShadows ? new Dictionary<List<(double X, double Y)>, double>() : null;
        var projectedFinishReceivers = fullSectionCallout && ambient != null
            ? new Dictionary<List<(double X, double Y)>, double>() : null;
        var projectedFinishWallOwners = projectedFinishReceivers != null ? new HashSet<int>() : null;
        var overviewWallCasters = overviewTerrainAmbient != null ? new HashSet<int>() : null;
        var obliqueWallReceivers = overviewTerrainAmbient != null
            ? new Dictionary<List<(double X, double Y)>, double>() : null;
        var screenWallReceivers = screenShadows || overviewWallCasters != null
            ? new Dictionary<List<(double X, double Y)>, double>() : null;
        var plantSun = sectionTerrainCrop.HasValue ? SolarStudyOverlay.StillSunDirection(document.RawData, planeView!.Id) : null;
        double plantAmbientFraction = plantSun.HasValue
            ? document.RawData.ViewAmbientFractions?.GetValueOrDefault(planeView!.Id, 1) ?? 1 : 1;
        var plantFacets = new List<ElevationShadows.VisibleFacet>();
        var plantTones = new Dictionary<ElevationShadows.VisibleFacet, (int Owner, byte Gray)>();
        var plantTerrain = plantAmbientFraction < 1 && lineScale == 100
            ? new List<(List<(double X, double Y)> Ring, List<List<(double X, double Y)>>? Holes)>() : null;
        var detailGlass = paintDetailCuts && ambient != null
            ? new Dictionary<List<(double X, double Y)>, (double Gray, double Opacity)>()
            : null;
        bool fullCalloutPanes = !detailPath && detailCallout && ambient != null && glazing != null
            && document.RawData.DetailSectionViews?.Contains(planeView!.Id) == true;
        var paneReceivers = (savedDetailCallout || fullCalloutPanes) && ambient != null
            ? new Dictionary<List<(double X, double Y)>, double>() : null;
        var paneCasters = paneReceivers != null
            ? new List<(List<(double X, double Y)> Points, double Depth, int Owner, List<List<(double X, double Y)>>? Holes)>() : null;
        var terrainPaneReceivers = paintDetailCuts && paneReceivers == null && viewDetail == 3
            ? new Dictionary<List<(double X, double Y)>, (System.Numerics.Vector3 Origin, System.Numerics.Vector3 Normal, double Gray)>()
            : null;
        var roofSectionCrop = opaqueFineSection || paintDetailCuts ? sectionCrop : null;
        if (roofSectionCrop == null && opaqueSection && viewDetail == 3 && window == null
            && planeView?.ViewCrop is { Active: true } roofViewCrop && SheetComposer.ViewBasisMatches(planeView, roofViewCrop))
            roofSectionCrop = SheetComposer.CropContentRect(roofViewCrop);
        List<List<(double X, double Y)>>? modelSectionMasks = roofSectionCrop != null && !paintDetailCuts ? [] : null;
        var sectionedLayerChords = new HashSet<int>();
        bool hasSiteProjection = !stairsOnly && planeOrigin.Length == 3;
        bool projectSiteMeshes = hasSiteProjection && (!cut || drawTerrainCut);
        bool projectFineSectionEntourage = opaqueFineSection && !detailPath;
        bool projectEntourage = projectSiteMeshes || projectFineSectionEntourage;
        bool projectSiteFamilies = projectSiteMeshes || hasSiteProjection && paintDetailCuts;
        List<List<(double X, double Y)>>? siteSilhouettes =
            projectEntourage || projectSiteFamilies ? [] : null;
        bool clipSiteContext = cut && !projectSiteMeshes;
        var siteObjects = new List<(List<CollectedEdge> Edges, double Near, bool ClipByDepth, double? SolidFar)>();
        var sectionSiteOutlines = new List<(List<CollectedEdge> Edges, double Far)>();
        List<CastShadow>? siteSolidShadows = null;
        var sectionBillboards = new List<List<(double X, double Y)>>();
        var ambientSiteCylinders = paintDetailCuts && ambient != null && Math.Abs(V[2] - 1) < 1e-9
            ? new List<List<(double X, double Y)>>() : null;
        var plantMasks = new List<(List<(double X, double Y)> Points, double Far)>();
        var siteModelMasks = new List<(List<(double X, double Y)> Points, double Near, double Far)>();
        double[]? towardViewer = drawTerrainCut && !cut ? [-D[0], -D[1], -D[2]] : null;
        double viewPlaneDepth = planeOrigin.Length == 3
            ? planeOrigin[0] * D[0] + planeOrigin[1] * D[1] + planeOrigin[2] * D[2] : 0;
        // The far clipping plane as a depth along D, measured from the view's own origin: a jogged section moves
        // the cut plane of a band, not this one.
        // shortcut: what stands wholly beyond it is left out, and faces, openings and round shafts are cut at it. The
        // outlines of planting and other meshes, billboard silhouettes, entourage wires and the single lines of thin
        // rail tubes are not, so an element crossing the plane keeps those whole, until a sample view shows one.
        double? farClipDepth = planeOrigin.Length == 3 && planeView?.ViewCrop is { FarClip: double farOffset } farCrop
            && SheetComposer.ViewBasisMatches(planeView, farCrop)
            ? Project([farCrop.OriginX, farCrop.OriginY, farCrop.OriginZ], D) + farOffset * FeetToMillimetres : null;
        var plantingOutlines = drawTerrainCut && showSurfacePatterns
            ? new ElevationShadows.PlantingOutlines(H, V, D, viewPlaneDepth, shadows, terrainOcclusion, farClipDepth) : null;
        var billboardFills = overviewTerrainAmbient != null && shadows == null
            && document.Elements.Any(element => element.CategoryId == (int)BuiltInCategory.OST_Entourage)
            ? new ElevationShadows.ProjectedFills(H, V, D) : null;
        var sectionSiteFills = overviewSection && opaqueSection && document.Elements.Any(element =>
            element.CategoryId == (int)BuiltInCategory.OST_Site && element.Geometry?.BrepSolids is { Count: > 0 })
            ? new ElevationShadows.ProjectedFills(H, V, D) : null;
        // Revit clips legacy topography slightly behind the model plane.
        const double legacyTerrainCutInsetFeet = 0.074140625;
        double[]? insetTerrainPlane = drawGround && planeOrigin.Length == 3 && Math.Abs(V[2] - 1) < 1e-9
            ? [.. planeOrigin.Select((coordinate, i) => coordinate + D[i] * legacyTerrainCutInsetFeet * FeetToMillimetres)]
            : null;
        double[]? terrainCutOrigin = cut ? insetTerrainPlane : null;
        var terrainEdges = new List<CollectedEdge>();
        var terrainSideEdges = new List<(CollectedEdge Edge, double SectionOffset, int SoilSide)>();
        var terrainPads = new List<(double From, double To)>();
        var padProfile = new List<CollectedEdge>();
        var fixturePadContacts = new List<CollectedEdge>();
        var terrainForeground = new List<List<(double X, double Y)>>();
        var terrainSectionMasks = new List<List<(double X, double Y)>>();
        var cutFaces = paintDetailCuts ? terrainSectionMasks : modelSectionMasks;
        bool hasClosedStairCut = false;
        List<List<(double X, double Y)>>? detailRoofCuts = paintDetailCuts ? [] : null;
        bool joinSectionCores = regularFineSection && viewDetail == 3;
        Dictionary<int, List<List<(double X, double Y)>>>? jointRings = paintDetailCuts || joinSectionCores
            ? [] : null;
        List<List<(double X, double Y)>>? detailWallCuts = paintDetailCuts ? [] : null;
        Dictionary<int, ProjectionFace>? calloutWallFaces = opaqueFineSection && detailCallout && viewDetail == 3
            ? [] : null;
        var sectionWallFaces = new Dictionary<int, (int TypeId, int MaterialId, double Depth)>();
        var detailWallOccluders = paintDetailCuts ? new List<(List<(double X, double Y)> Points, double Depth)>() : null;
        bool patternedOverviewElevation = !cut && drawTerrainCut && showSurfacePatterns;
        bool sectionRoofPaint = overviewSection && opaqueSection && showSurfacePatterns;
        var wallPaintVisibility = patternedOverviewElevation && shadows != null || sectionRoofPaint
            ? new ElevationShadows.WallPaintVisibility(H, V, D) : null;
        bool drawElevationFloorLayers = patternedOverviewElevation && viewDetail == 3 && elevationTerrainCrop.HasValue
            && document.RawData.OpaquePlanViews?.Contains(planeView!.Id) == true;
        List<DetailAnnotations.LayerBoundary>? layerBoundaries =
            roofSectionCrop != null || drawElevationFloorLayers ? [] : null;
        var spanOccluders = fineSection || patternedOverviewElevation
            ? new List<(List<(double X, double Y)> Points, double FarDepth, bool ViewAlignedSlabSide)>() : null;
        var spanOpenings = patternedOverviewElevation
            ? new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>() : null;
        var elevationCutEdges = new List<CollectedEdge>();
        List<List<(double X, double Y)>>? elevationFloorCuts = patternedOverviewElevation ? [] : null;
        var meshSilhouettes = new List<CollectedEdge>();
        var meshStandIns = new HashSet<int>();
        var componentSilhouettes = new List<CollectedEdge>();
        var supplementalSilhouettes = new HashSet<int>();
        var furnitureFilletFacets = new HashSet<int>();
        bool calloutFurnitureMeshes = opaqueFineSection && detailCallout && !detailPath;
        var furnitureAmbientSurfaces = calloutFurnitureMeshes && ambient != null
            ? new Dictionary<List<(double X, double Y)>, SmoothSurface>() : null;
        var furnitureCovers = overviewSection && opaqueSection ? new Dictionary<int, double>() : null;
        Dictionary<int, List<OcclusionFacet>>? ruledCovers = null;
        TerrainHatch? groundHatch = null;
        List<DetailAnnotations.LayerHatch>? layerHatches = sectionCrop != null && (isDetail || fineSection && window == null)
            || roofSectionCrop != null && window == null || towardViewer != null && showSurfacePatterns
            || fineOverviewSection
            ? [] : null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        double maxElevationTubeDiameter = 0;
        if (!cut && drawTerrainCut && showSurfacePatterns)
        {
            int scale = viewportScale ?? viewScale;
            double width = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls, false, scale, out double pen)
                ? pen : 0.2;
            maxElevationTubeDiameter = width * scale / FeetToMillimetres;
        }
        // The 3D stand-in takes only the phase and design options of its view, a view-less print the default ones.
        var hiddenElements = planeView == null
            ? ViewPhaseVisibility.LeftOut(document.RawData, phaseViewId)
            : ViewPhaseVisibility.HiddenInView(document.RawData, planeView.Id);
        var hiddenCategories = planeView == null ? null : document.RawData.ViewHiddenCategories?.GetValueOrDefault(planeView.Id);
        var terrainOutlines = (!cut || sectionTerrainCrop.HasValue) && drawTerrainCut && planeView?.ViewCrop is { Active: true } terrainViewCrop
            && SheetComposer.ViewBasisMatches(planeView, terrainViewCrop)
            ? new ElevationShadows.TerrainOutlines(H, V, D, planeOrigin, farClipDepth,
                sectionPerimeters: cut, elevationPerimeters: skyGradient != null) : null;
        bool shadedElectricalView = !hideModel && farClipDepth.HasValue
            && planeView is { ViewCrop.Active: true }
            && planeView.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 8
            && document.RawData.ShadedVerticalViewKinds?.TryGetValue(planeView.Id, out int viewKind) == true
            && (viewKind == 2 && viewDetail == 1 || viewKind == 0 && viewDetail == 3);
        bool fineShadedElectricalSection = shadedElectricalView && viewDetail == 3;
        // A building service projected whole in such a section is outlined over the other solids' planar faces.
        var meshCovers = opaqueSection && (drawTerrainCut || regularFineSection || calloutFurnitureMeshes)
            || fineShadedElectricalSection
            ? new List<(List<(double X, double Y)> Points, double FarDepth, int ElementId)>()
            : null;
        bool shadedWallPatterns = shadedElectricalView && planeView != null
            && document.RawData.ShadedVerticalViewsWithSurfacePatterns?.Contains(planeView.Id) == true;
        var unassignedServiceMaterials = shadedElectricalView && planeView != null
            && document.RawData.ShadedVerticalViewsWithAmbientLighting?.Contains(planeView.Id) == true
            ? document.RawData.GraphicsStyles?.Where(entry =>
                    (IsShadedElectricalService(entry.Value.Category) || fineShadedElectricalSection && IsRoundService(entry.Value.Category)
                        || viewDetail == 1 && entry.Value.Category == (int)BuiltInCategory.OST_ConduitFitting)
                    && document.RawData.GraphicsStylePens?.GetValueOrDefault(entry.Key) is { OwnerId: -1, GStyleType: 1 })
                .Select(entry => entry.Value).GroupBy(style => style.Category)
                .Where(styles => styles.All(style => style.Material == -1))
                .Select(styles => styles.Key).ToHashSet()
            : null;
        bool engineeringSection = cut && planeView?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 4 or 8;
        bool engineeringHiddenLine = engineeringSection && planeView != null
            && document.RawData.UnshadedHiddenLineViews?.Contains(planeView.Id) == true;
        // The cut patterns of the building fade with its lines, whether or not the section paints opaque cuts.
        bool halftoneCutPatterns = engineeringHiddenLine || unshadedCutSection && engineeringSection;
        // A mechanical, electrical or plumbing view that shows hidden lines draws the parts of ducts and pipes that other
        // ducts and pipes hide with the line style of Mechanical Settings.
        int mepHiddenLineStyle = !hideModel && planeView != null
            && planeView.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 4 or 8 or 16
            && document.RawData.ViewHiddenLineModes?.GetValueOrDefault(planeView.Id) is 1 or 2
            ? MepHiddenLineStyle(document) : 0;
        var serviceHiddenLines = mepHiddenLineStyle > 0 ? new List<CollectedEdge>() : null;
        // A Fine hidden-line engineering section draws its pipes, pipe fittings and flexible ducts whole, by the saved
        // patches of their round surfaces, which ink their silhouettes only.
        bool fineRoundServices = viewDetail == 3 && engineeringHiddenLine;
        // The end face a section cuts through a duct hides what stands behind it without a hidden line (a cut pipe has
        // no such face yet).
        double? servicePlaneDepth = cut ? viewPlaneDepth : null;
        // The gaps are lengths on paper: inside the outline of the service in front, on the hidden line, and outside it.
        var serviceGaps = mepHiddenLineStyle > 0 && document.RawData.MepHiddenLines is { } hiddenLineSettings
            ? (hiddenLineSettings.InsideGap * FeetToMillimetres * (viewportScale ?? viewScale),
                hiddenLineSettings.OutsideGap * FeetToMillimetres * (viewportScale ?? viewScale))
            : default((double Inside, double Outside));
        var electricalPipes = !hideModel && (shadedElectricalView || engineeringHiddenLine) && viewDetail == 1 && farClipDepth is double pipeFar
            ? CollectElectricalPipes(document, H, V, D, viewPlaneDepth, pipeFar, viewportScale ?? viewScale,
                hiddenElements, hiddenCategories)
            : null;
        var electricalDucts = !hideModel && (shadedElectricalView || engineeringHiddenLine) && viewDetail == 1 && farClipDepth is double ductFar
            ? CollectElectricalDucts(document, H, V, D, viewPlaneDepth, ductFar, viewportScale ?? viewScale,
                hiddenElements, hiddenCategories)
            : null;
        var carrierLines = !hideModel && (shadedElectricalView || engineeringHiddenLine) && viewDetail == 1 && farClipDepth is double conduitFar
            ? CollectCableCarriers(document, H, V, D, viewPlaneDepth, conduitFar, viewportScale ?? viewScale,
                hiddenElements, hiddenCategories)
            : null;
        // Medium and Fine sections keep the duct bodies, but a duct seen end on shows its end and its symbol, and a
        // cable tray they cut does the same.
        var ductEnds = !hideModel && cut && viewDetail is 2 or 3
            ? CollectElectricalDucts(document, H, V, D, viewPlaneDepth, farClipDepth ?? double.PositiveInfinity,
                viewportScale ?? viewScale, hiddenElements, hiddenCategories, endsOnly: true)
            : null;
        var pipeCenterLines = !hideModel && !stairsOnly && viewDetail == 3
            ? CollectPipeCenterLines(document, H, V, D, viewPlaneDepth, farClipDepth ?? double.PositiveInfinity,
                hiddenElements, hiddenCategories, shadedElectricalView)
            : null;
        // Hidden-line overview sections can ink the common boundary of a curtain panel and its mullion twice.
        bool keepCurtainCategories = overviewSection && planeView != null
            && document.RawData.UnshadedHiddenLineViews?.Contains(planeView.Id) == true;
        ILookup<int, Element>? cutCurtainMullions = null;
        // The curved facets of a Consistent Colors view that stay out of the drawing, by their edges.
        Dictionary<SegmentKey, List<double[]>>? skippedFacets = consistentColors ? [] : null;
        foreach (var element in document.Elements)
        {
            if (hideModel && element.OwnerViewId != planeView!.Id || hiddenElements?.Contains(element.Id) == true
                || element.CategoryId is int category && hiddenCategories?.Contains(category) == true) continue;
            // With an exact element table, neither a record outside it nor a family type places anything: the first
            // is loaded family content or a record the document no longer holds, and a type's geometry is in the
            // family's own coordinates, which would draw it at the model origin.
            if (document.RawData.ElemTableIsExact && (element.IsDiscovered || element.NativeIsSymbol == true
                || element.RootClassIs("FamilySymbol"))) continue;
            // A family definition can carry a solid in its own coordinates alongside the placed occurrence.
            if (document.RawData.ElemTableIsExact
                && element.SerializedOwningElementId is > 0 and int owner
                && document.GetElement(owner) is { } family && family.RootClassIs("Family")
                && (opaqueFineSection || element.CategoryId is (int)BuiltInCategory.OST_Walls
                        or (int)BuiltInCategory.OST_Mass or (int)BuiltInCategory.OST_MassForm
                    || HasResolvedExtrusionPlacement(element, family))) continue;
            if (regularFineSection && (element.NativeIsSymbol == true || element.SerializedUnplacedOwnerId is > 0
                || element.RootClassIs("FamilySymbol"))) continue;
            if (regularOpaqueSection && document.RawData.ElemTableIsExact
                && element.CategoryId is ((int)BuiltInCategory.OST_Casework or (int)BuiltInCategory.OST_StructuralColumns
                    or (int)BuiltInCategory.OST_PlumbingFixtures or (int)BuiltInCategory.OST_Furniture
                    or (int)BuiltInCategory.OST_StructuralFoundation or (int)BuiltInCategory.OST_SpecialityEquipment)
                && !PlacedSiteElement(element)) continue;
            // A rectangular wall opening is a void. Its host wall supplies the visible opening edges.
            if (element.CategoryId is (int)BuiltInCategory.OST_Viewports or (int)BuiltInCategory.OST_SWallRectOpening
                || (regularFineSection || drawTerrainCut) && element.RootClassName == "FillPatternElem"
                || electricalPipes?.ReplacedBodies.Contains(element.Id) == true
                || electricalDucts?.ReplacedBodies.Contains(element.Id) == true
                || carrierLines?.ReplacedBodies.Contains(element.Id) == true) continue;
            // The section projects the generated railing symbol through its saved occurrence.
            if (cut && element.NativeRecordClass == 492 && element.SerializedOwningElementId is > 0 and int railingId
                && document.GetElement(railingId) is { SerializedBaseRailingSymbolId: int symbolId,
                    Geometry: { Faces.Count: > 0, UnresolvedSymbol: false } railing }
                && symbolId == element.Id
                && (railing.Instances is [{ SymbolId: var placedId }] && placedId == symbolId
                        && railing.Faces.Count == element.Geometry?.Faces.Count
                    || fullSectionCallout && railing is { PlacedSymbolClipped: false, PlacedSymbolBox: false, UntriangulatedFaces: 0 }
                        && railing.Instances?.Any(instance => instance.SymbolId == symbolId) == true))
                continue;
            if (element.IsDiscovered && element.CategoryId is (int)BuiltInCategory.OST_Materials
                or (int)BuiltInCategory.OST_Constraints or (int)BuiltInCategory.OST_CLines
                or (int)BuiltInCategory.OST_LightingFixtureSource) continue;
            if (farClipDepth is double bound && element.Geometry is { } body && StandsBeyond(body, D, bound)) continue;
            bool siteCategory = element.CategoryId is (int)BuiltInCategory.OST_Planting
                or (int)BuiltInCategory.OST_Topography or (int)BuiltInCategory.OST_Site or (int)BuiltInCategory.OST_Entourage;
            bool outlineSiteObject = projectSiteFamilies
                && element.CategoryId == (int)BuiltInCategory.OST_Site
                && element.RootClassIs("FamilyInstance");
            if (siteSilhouettes != null && (outlineSiteObject
                || projectSiteMeshes && element.CategoryId == (int)BuiltInCategory.OST_Planting
                || projectEntourage && element.CategoryId == (int)BuiltInCategory.OST_Entourage))
            {
                if (PlacedSiteElement(element) && element.Geometry is { Faces.Count: > 0 } placedGeometry)
                {
                    int silhouetteStart = siteSilhouettes.Count;
                    var siteLight = outlineSiteObject ? null : shadows;
                    bool planting = element.CategoryId == (int)BuiltInCategory.OST_Planting;
                    // The RPC insertion point determines whether its proxy casts onto visible geometry.
                    bool rpcPlant = planting && Math.Abs(D[2]) < 1e-9
                        && element.InstanceOriginXY != null
                        && document.GetElement(element.TypeId)?.LookupParameter(BuiltInParameter.RENDER_RPC_FILENAME)
                            ?.Value is string { Length: > 0 };
                    bool groundOnly = rpcPlant && element.InstanceOriginXY is { } insertion
                        && (insertion.X * D[0] + insertion.Y * D[1]) * FeetToMillimetres < viewPlaneDepth;
                    bool hasSavedRpcExtent = rpcPlant && element.BoundingBoxIsHeaderOutline
                        && element.BoundingBox is { Length: 6 } outlineBounds && outlineBounds.All(double.IsFinite);
                    bool outlineBeforePlane = hasSavedRpcExtent && HeaderOutlineIsBeforePlane(element, D, viewPlaneDepth);
                    bool proxyBeforePlane = groundOnly && placedGeometry.Faces.All(face =>
                        face.OuterVertices is { Count: >= 3 } vertices
                        && vertices.All(point => Project(point, D) < viewPlaneDepth));
                    // The saved RPC extent can intersect the view even when its display panels lie in front of it.
                    bool retainRpcProxy = proxyBeforePlane && hasSavedRpcExtent && !outlineBeforePlane;
                    // An elevation admits the RPC by its saved outline and projects the whole display mesh.
                    bool clipProxyAtViewPlane = !retainRpcProxy && (cut || !hasSavedRpcExtent || outlineBeforePlane);
                    int? retainedPlantId = retainRpcProxy ? element.Id : null;
                    bool receivesOffscreenPlantShadows = rpcPlant
                        && (!groundOnly || hasSavedRpcExtent && !outlineBeforePlane);
                    var tree = planting && plantingOutlines != null && placedGeometry.Faces.All(face =>
                        face.PolygonMesh && face.OuterVertices is { Count: 3 })
                        ? new ElevationShadows.PlantingOutlines.Mesh(clipAtViewPlane: clipProxyAtViewPlane) : null;
                    var wireFaces = element.CategoryId == (int)BuiltInCategory.OST_Entourage
                        && element.RootClassIs("FamilyInstance")
                        ? new List<(List<double[]> Points, GeoFace Face, double Facing)>() : null;
                    var billboardPlanes = wireFaces != null ? CrossedBillboardPlanes(placedGeometry.Faces) : null;
                    bool crossedBillboard = billboardPlanes != null;
                    bool shadePlant = planting && plantAmbientFraction < 1 && CrossedBillboardPlanes(placedGeometry.Faces) != null;
                    var siteCreases = outlineSiteObject && placedGeometry.BrepSolids is { Count: > 0 } solids
                        && solids.All(solid => solid.IsClosed)
                        ? new ElevationShadows.SiteCreases(H, V, D, planeOrigin, farClipDepth) : null;
                    bool foregroundSolid = siteCreases != null && sectionSiteFills != null;
                    HashSet<GeoFace>? replacedSiteFaces = null;
                    if (paintDetailCuts && opaqueFineSection && siteCreases != null && !foregroundSolid
                        && Math.Abs(V[2] - 1) < 1e-9)
                        foreach (var (cylinder, replaced) in ProjectSiteCylinders(placedGeometry, H, V, D,
                            viewPlaneDepth, farClipDepth))
                        {
                            if (replaced != null)
                            {
                                (replacedSiteFaces ??= []).UnionWith(replaced);
                                siteSilhouettes.Add(cylinder.Ring);
                            }
                            if (ambientSiteCylinders != null)
                            {
                                ambientSiteCylinders.Add(cylinder.Ring);
                                ambient!.AddSiteCylinder(cylinder);
                            }
                        }
                    // Keep the solid's self-shadows separate from the other receivers in the elevation.
                    var solidLight = siteCreases != null ? shadows?.ForSiteSolid() : null;
                    if (billboardPlanes != null && opaqueSection && drawTerrainCut
                        && ProjectSectionBillboard(placedGeometry.Faces, billboardPlanes, H, V, D, viewPlaneDepth)
                            is { } billboard)
                    {
                        sectionBillboards.AddRange(billboard.Rings);
                        siteObjects.Add((billboard.Edges, viewPlaneDepth, true, null));
                        continue;
                    }
                    double objectNear = double.PositiveInfinity;
                    double objectFar = double.NegativeInfinity;
                    foreach (var face in placedGeometry.Faces)
                    {
                        if (face.OuterVertices is not { Count: >= 3 } vertices) continue;
                        var world = vertices.Select(point => new[] { point[0] * FeetToMillimetres,
                            point[1] * FeetToMillimetres, point[2] * FeetToMillimetres }).ToList();
                        bool entourageMesh = wireFaces != null && face.PolygonMesh
                            && face.RenderStyleId == null && face.NestedRenderStyleId == null;
                        if (entourageMesh)
                            wireFaces!.Add((world, face, Project(face.Normal, D, 1)));
                        if (face.PlaneSurface || vertices.Count == 3)
                            siteLight?.AddCaster(face, world, siteOnly: !planting, planting: planting,
                                groundOnly: groundOnly, castsOnVisiblePlanting: groundOnly,
                                castsOnSoilCut: !groundOnly || !outlineBeforePlane, retainedPlantId: retainedPlantId);
                        var visible = clipProxyAtViewPlane ? ClipBehind(world, planeOrigin, D) : world;
                        if (farClipDepth is double siteBound) visible = ClipToDepth(visible, D, siteBound).Ring;
                        // Curved tessellation is part of the solid and can cast a shadow onto a planar face.
                        solidLight?.AddCaster(face, world, siteOnly: true);
                        var ring = visible.Select(point => (Project(point, H, 1), Project(point, V, 1))).ToList();
                        double area = PlanPrinter.SignedArea(ring);
                        siteCreases?.AddFacet(face, world, visible, ring, area);
                        if (tree != null) plantingOutlines!.AddFacet(tree, world, ring, face, visible);
                        if (Math.Abs(area) < 1e-6) continue;
                        if (area < 0) ring.Reverse();
                        if (replacedSiteFaces?.Contains(face) != true) siteSilhouettes.Add(ring);
                        if (solidLight != null)
                        {
                            var holes = face.InnerVertices?.Select(loop =>
                            {
                                var corners = loop.Select(point => point.Select(value => value * FeetToMillimetres).ToArray()).ToList();
                                if (clipProxyAtViewPlane) corners = ClipBehind(corners, planeOrigin, D);
                                if (farClipDepth is double far) corners = ClipToDepth(corners, D, far).Ring;
                                return corners.Select(point => (Project(point, H, 1), Project(point, V, 1))).ToList();
                            }).Where(loop => loop.Count >= 3).ToList();
                            solidLight.AddSiteSolidFacet(ring, face, visible, holes);
                        }
                        if (foregroundSolid) sectionSiteFills!.AddSolidFace(ring, face, visible);
                        if (billboardFills != null && entourageMesh && crossedBillboard)
                        {
                            billboardFills.AddPanel(ring, face, visible);
                            var normal = AmbientVector(face.Normal, 1);
                            if (normal.Z > 0) normal = -normal;
                            // An isolated materialless mesh prints nearly white in Hidden Line.
                            overviewTerrainAmbient!.AddReceiver(ring, null, AmbientVector(visible[0], 1), normal,
                                253 / 255d, sampleTerrainToSectionPlane: true, extendToneAtBoundary: true);
                        }
                        if (plantSun is { } sun && plantAmbientFraction < 1 && vertices.Count == 3 && !face.CurvedSurface
                            && ElevationShadows.CreateVisibleFacet(H, V, D, ring, face, visible) is { } facet)
                        {
                            plantFacets.Add(facet);
                            if (shadePlant)
                            {
                                // The untextured proxy uses both sides of its saved display panels.
                                double incidence = Math.Abs(face.Normal[0] * sun.X + face.Normal[1] * sun.Y + face.Normal[2] * sun.Z);
                                double linear = Math.Min(1, plantAmbientFraction + (1 - plantAmbientFraction) * incidence);
                                double gray = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
                                plantTones.Add(facet, (element.Id, (byte)Math.Round(255 * gray)));
                            }
                        }
                        if (planting)
                        {
                            plantMasks.Add((ring, visible.Max(point => Project(point, D, 1))));
                            billboardFills?.AddCover(ring, face.Normal, visible[0],
                                visible.Average(point => Project(point, D, 1)), null);
                            terrainOutlines?.AddModelOccluder(ring, face.Normal, visible[0],
                                visible.Average(point => Project(point, D, 1)), null);
                        }
                        else if (shadows != null || plantingOutlines != null)
                        {
                            double siteDepth = visible.Average(point => Project(point, D, 1));
                            shadows?.AddModelOccluder(ring, face.Normal, visible[0], siteDepth, null);
                            plantingOutlines?.AddModelOccluder(ring, face.Normal, visible[0], siteDepth, null);
                        }
                        if (outlineSiteObject)
                        {
                            objectNear = Math.Min(objectNear, visible.Min(point => Project(point, D, 1)));
                            if (siteCreases != null) objectFar = Math.Max(objectFar, visible.Max(point => Project(point, D, 1)));
                        }
                        if (vertices.Count == 3 && !face.CurvedSurface)
                            siteLight?.AddVisibleFacet(ring, face, visible, planting, crossedBillboard,
                                receivesOffscreenPlantShadows: receivesOffscreenPlantShadows, retainedPlantId: retainedPlantId,
                                entourageMesh: entourageMesh);
                    }
                    if (solidLight?.Project(viewPlaneDepth) is { Count: > 0 } siteShade)
                        (siteSolidShadows ??= []).AddRange(siteShade.Values);
                    if (tree != null) plantingOutlines!.AddTree(tree);
                    if (outlineSiteObject && siteSilhouettes.Count > silhouetteStart)
                    {
                        var outlines = OutlineJoinedRings(siteSilhouettes.Skip(silhouetteStart).ToList(),
                            element.CategoryId!.Value).ToList();
                        if (siteCreases != null)
                            outlines.AddRange(siteCreases.Project(outlines, placedGeometry).ToList());
                        if (foregroundSolid) sectionSiteOutlines.Add((outlines, objectFar));
                        else
                        {
                            bool closedElevation = !cut && !isometricStandIn && siteCreases != null;
                            siteObjects.Add((outlines, objectNear, closedElevation, closedElevation ? objectFar : null));
                        }
                    }
                    if (wireFaces is { Count: > 0 })
                    {
                        double near = wireFaces.Min(face => face.Points.Min(point => Project(point, D, 1)));
                        bool cutMesh = cut && near < viewPlaneDepth;
                        bool wholeMesh = !cutMesh && wireFaces.Count == placedGeometry.Faces.Count;
                        bool wholeSectionProxy = cutMesh && !crossedBillboard && wireFaces.Count == placedGeometry.Faces.Count
                            && wireFaces.All(face => face.Points.Count == 3)
                            && wireFaces.Any(face => face.Points.Any(point => Project(point, D, 1) >= viewPlaneDepth));
                        bool outlineBillboard = wholeMesh && crossedBillboard;
                        bool showBothPanels = outlineBillboard && (!cut || opaqueSection && drawTerrainCut);
                        const int entourageCategory = (int)BuiltInCategory.OST_Entourage;
                        var visiblePanels = showBothPanels && !billboardPlanes!.Any(plane => plane.IsEdgeOn(D))
                            ? ProjectBillboard(placedGeometry.Faces, billboardPlanes!, H, V, D,
                                clipProxyAtViewPlane ? viewPlaneDepth : null, farClipDepth)
                            : null;
                        bool wholeElevationMesh = !cut && !crossedBillboard && wholeMesh && near >= viewPlaneDepth
                            && (farClipDepth is not double far || wireFaces.All(face =>
                                face.Points.All(point => Project(point, D, 1) <= far)));
                        // Keep the existing outline treatment for meshes built from parallel panels.
                        var facetNormal = Pt3.From(wireFaces[0].Face.Normal);
                        bool resolveMeshVisibility = wholeSectionProxy || wholeElevationMesh
                            && wireFaces.All(face => face.Points.Count == 3)
                            && wireFaces.Any(face => face.Facing < -1e-6)
                            && wireFaces.Any(face => Pt3.Cross(facetNormal, Pt3.From(face.Face.Normal)).Norm > 1e-6);
                        var entourageEdges = resolveMeshVisibility
                            ? ElevationShadows.ProjectVisibleEntourageWire(wireFaces, H, V, D)
                            : outlineBillboard
                            ? (IEnumerable<CollectedEdge>?)visiblePanels?.Edges ?? OutlineJoinedRings(
                                siteSilhouettes.Skip(silhouetteStart).ToList(),
                                entourageCategory, coverOppositeEdges: true)
                            : SiteWireEdges(wireFaces, H, V, D, viewPlaneDepth, cutMesh);
                        if (showBothPanels)
                        {
                            var side = ProjectEdgeOnBillboard(placedGeometry.Faces, billboardPlanes!, H, V, D,
                                viewPlaneDepth, farClipDepth);
                            if (side.Count > 0)
                            {
                                var outline = entourageEdges.ToList();
                                entourageEdges = outline.Concat(side.SelectMany(edge => UncoveredCollinearSpans(edge, outline, 0.1)));
                            }
                        }
                        // A one-sided mesh can project a silhouette when its facets face away or are edge-on.
                        if (!resolveMeshVisibility && !outlineBillboard && wholeMesh && wireFaces.All(face => face.Facing >= -1e-6))
                            entourageEdges = entourageEdges.Concat(OutlineJoinedRings(
                                siteSilhouettes.Skip(silhouetteStart).ToList(), entourageCategory));
                        else if (!resolveMeshVisibility && wholeElevationMesh && wireFaces.Any(face => face.Facing >= 0))
                        {
                            // Back-facing facets can extend the silhouette of a saved polygon proxy.
                            // Add its exposed boundary without adding back-facing mesh diagonals.
                            var wire = entourageEdges.ToList();
                            var outline = OutlineJoinedRings(siteSilhouettes.Skip(silhouetteStart).ToList(),
                                entourageCategory, coverOppositeEdges: true);
                            entourageEdges = wire.Concat(outline.SelectMany(edge => UncoveredCollinearSpans(edge, wire, 0.1)));
                        }
                        siteObjects.Add((entourageEdges.ToList(), Math.Max(near, viewPlaneDepth), true, null));
                    }
                }
                continue;
            }
            if (siteCategory)
            {
                if (clipSiteContext && !PlacedSiteElement(element)) continue;
                if (element.Geometry is { Faces.Count: > 0 } siteGeometry)
                {
                    bool outlineTerrain = terrainOutlines != null && PlacedSiteElement(element);
                    if (!cut && outlineTerrain && element.CategoryId == (int)BuiltInCategory.OST_Topography
                        && element.SerializedSiteBoundary is { } boundary
                        && document.GetElement(boundary.BoundaryElementId)?.CategoryId == (int)BuiltInCategory.OST_BuildingPad)
                        terrainOutlines!.AddPadBoundary(boundary.SurfaceId, siteGeometry.Faces);
                    bool padTerrain = element.CategoryId == (int)BuiltInCategory.OST_Topography
                        && element.SerializedSiteBoundary is { } padBoundary
                        && document.GetElement(padBoundary.BoundaryElementId)?.CategoryId == (int)BuiltInCategory.OST_BuildingPad;
                    foreach (var siteFace in siteGeometry.Faces)
                    {
                        if (siteFace.OuterVertices is not { Count: >= 3 } siteVertices) continue;
                        var world = siteVertices.Select(point => new[] { point[0] * FeetToMillimetres,
                            point[1] * FeetToMillimetres, point[2] * FeetToMillimetres }).ToList();
                        bool upwardTerrain = element.CategoryId == (int)BuiltInCategory.OST_Topography
                            && siteFace.Normal[2] > 0;
                        bool padTerrainSide = padTerrain && Math.Abs(siteFace.Normal[2]) < 1e-9;
                        bool verticalTerrainSide = insetTerrainPlane != null && padTerrainSide;
                        if (drawGround && (upwardTerrain || verticalTerrainSide))
                        {
                            double cutDepth = verticalTerrainSide ? viewPlaneDepth + legacyTerrainCutInsetFeet * FeetToMillimetres : 0;
                            var terrainPlane = verticalTerrainSide ? insetTerrainPlane! : terrainCutOrigin ?? planeOrigin;
                            double lateral = verticalTerrainSide ? Project(siteFace.Normal, H, 1) : 0;
                            double sectionOffset = Math.Abs(lateral) > 1e-9
                                ? Project(siteFace.Normal, D, 1) / lateral * (cutDepth - viewPlaneDepth) : 0;
                            foreach (var (a, b) in CutChords(world, terrainPlane, D))
                            {
                                var edge = new CollectedEdge(Project(a, H, 1), Project(a, V, 1),
                                    Project(b, H, 1), Project(b, V, 1),
                                    cutDepth, cutDepth, -1, -1, 0, 0, 0, 0, true, (int)BuiltInCategory.OST_Topography);
                                if (verticalTerrainSide) terrainSideEdges.Add((edge, sectionOffset, Math.Sign(lateral)));
                                else terrainEdges.Add(edge);
                            }
                        }
                        if (upwardTerrain && outlineTerrain)
                            terrainOutlines!.AddSurface(siteFace, world, element.Id,
                                standaloneSurface: element.SerializedSiteBoundary == null);
                        bool planarSiteFace = siteFace.PlaneSurface || siteVertices.Count == 3;
                        bool planarTerrain = upwardTerrain && planarSiteFace;
                        bool placedMaskTerrain = planarTerrain && terrainMaskCrop != null && PlacedSiteElement(element);
                        if (plantTerrain != null && placedMaskTerrain
                            && (siteFace.InnerLoops is not { Count: > 0 } || siteFace.InnerVertices is { Count: > 0 }))
                            plantTerrain.Add((world.Select(p => (Project(p, H, 1), Project(p, V, 1))).ToList(),
                                siteFace.InnerVertices?.Select(ring => ring.Select(p => (Project(p, H), Project(p, V))).ToList()).ToList()));
                        bool clipTerrain = placedMaskTerrain || upwardTerrain && drawTerrainCut && skyGradient?.Ground != null;
                        var visible = clipSiteContext || clipTerrain
                            ? ClipBehind(world, planeOrigin, D) : world;
                        if (farClipDepth is double terrainBound) visible = ClipToDepth(visible, D, terrainBound).Ring;
                        if (visible.Count < 3) continue;
                        bool calloutTerrain = paintDetailCuts && element.CategoryId == (int)BuiltInCategory.OST_Topography;
                        var groundAmbient = regularFineSection || screenShadows || calloutTerrain ? ambient : overviewTerrainAmbient;
                        // The pad excavation's vertical soil faces also block light through detail sections.
                        bool ambientTerrain = planarTerrain || calloutTerrain && padTerrainSide && planarSiteFace;
                        if (groundAmbient != null && ambientTerrain && (regularFineSection || placedMaskTerrain
                            || (screenShadows || calloutTerrain) && PlacedSiteElement(element))
                            && (siteFace.InnerLoops is not { Count: > 0 } || siteFace.InnerVertices is { Count: > 0 }))
                            groundAmbient.AddOccluder(visible.Select(point => AmbientVector(point, 1)).ToList(),
                                AmbientVector(siteFace.Normal, 1), siteFace.InnerVertices?.Select(ring =>
                                    ring.Select(point => AmbientVector(point, FeetToMillimetres)).ToList()).ToList(),
                                terrain: true, terrainReceiversOnly: calloutTerrain);
                        var sitePoints = visible.Select(point => (X: Project(point, H, 1), Y: Project(point, V, 1))).ToList();
                        double siteArea = 0;
                        for (int i = 0; i < sitePoints.Count; i++)
                        {
                            var a = sitePoints[i];
                            var b = sitePoints[(i + 1) % sitePoints.Count];
                            siteArea += a.X * b.Y - b.X * a.Y;
                        }
                        // Small vertical facets of the terrain beside a pad still cover the section background.
                        bool projectedPadTerrainSide = regularFineSection && verticalTerrainSide
                            && siteFace.InnerLoops is not { Count: > 0 } && siteFace.InnerVertices is not { Count: > 0 };
                        bool terrainFacet = placedMaskTerrain || !cut && planarTerrain || projectedPadTerrainSide;
                        var contextCrop = projectedPadTerrainSide ? sectionCrop : terrainFillCrop;
                        if (terrainFacet && contextCrop is { } terrainBounds)
                        {
                            if (Math.Abs(siteArea) < 1e-6 || sitePoints.All(p => p.X < terrainBounds.X0)
                                || sitePoints.All(p => p.X > terrainBounds.X1) || sitePoints.All(p => p.Y < terrainBounds.Y0)
                                || sitePoints.All(p => p.Y > terrainBounds.Y1)) continue;
                        }
                        // Keep the size cutoff for other site context.
                        else if (Math.Abs(siteArea) / 2 < 500_000 || context.Count >= 3000) continue;
                        if (projectedPadTerrainSide && ambient != null)
                        {
                            var normal = AmbientVector(siteFace.Normal, 1);
                            if (normal.Z > 0) normal = -normal;
                            ambient.AddReceiver(sitePoints, null, AmbientVector(visible[0], 1), normal,
                                distanceFalloff: true, sampleTerrainToSectionPlane: true, extendToneAtBoundary: true);
                        }
                        if (placedMaskTerrain)
                            terrainOcclusion!.AddSurface(sitePoints, siteFace, visible);
                        context.Add((sitePoints, visible.Average(point => Project(point, D, 1)),
                            element.CategoryId == (int)BuiltInCategory.OST_Topography));
                        if (planarTerrain)
                            shadows?.AddTerrainReceiver(sitePoints, siteFace, visible, PlacedSiteElement(element));
                    }
                }
                continue;
            }
            var ductCap = (electricalDucts ?? ductEnds)?.Caps.GetValueOrDefault(element.Id);
            // A column, a framing member or a cable tray fitting has the geometry of the detail level the view is drawn
            // at, not its Fine one.
            var levelGeometry = viewDetail == 2 ? element.MediumGeometry : null;
            if ((ductCap ?? levelGeometry ?? element.Geometry) is not { Faces.Count: > 0 } geometry) continue;
            List<List<(double X, double Y)>>? curtainOpenings = null;
            bool replaceCurtainCut = false;
            if (ResolveCurtainPanels(document, element) is { } curtain)
            {
                var (panels, complete) = curtain;
                // A fully decoded curtain assembly prints its own panels and mullions.
                if (complete) continue;
                replaceCurtainCut = overviewSection && HasCompleteCurtainCut(element, geometry, panels);
                if (fineSection && showSurfacePatterns && window == null)
                {
                    curtainOpenings = [];
                    foreach (var panel in panels.Distinct().Where(panel => panel.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels))
                    {
                        var fronts = panel.Geometry!.Faces.Where(face => face.PlaneSurface && !face.CurvedSurface
                            && Project(face.Normal, D, 1) < -1 + 1e-9
                            && face.InnerLoops is not { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
                            && face.OuterVertices is { Count: 4 } ring
                            && ring.All(point => point.Length == 3 && point.All(double.IsFinite)
                                && Project(point, D) >= viewPlaneDepth - 1e-6)
                            && HasGlazingPattern(face)).Take(2).ToArray();
                        if (fronts is [{ OuterVertices: { } vertices }])
                        {
                            var opening = ProjectRing(vertices);
                            if (IsProjectedRectangle(opening) && !curtainOpenings.Any(other => RectanglesOverlap(opening, other)))
                                curtainOpenings.Add(opening);
                        }
                    }
                }
            }
            // A stair section draws the stair, not the building around it.
            if (stairsOnly && !StairCategories.Contains(element.CategoryId ?? -1)) continue;
            int categoryId = element.CategoryId ?? 0;
            if (jogEdges != null && categoryId is (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Stairs
                && PlacedSiteElement(element))
                foreach (var jog in jogs!)
                    jogEdges.AddRange(CollectJogSolidEdges(geometry, categoryId, H, V, D, jog, viewPlaneDepth, farClipDepth));
            // These projection-only families, the families that never cut in a fine shaded electrical section and the ducts
            // of a Medium or Fine section stay whole where the section passes through their geometry.
            bool projectWhole = (overviewSection && opaqueSection
                    && categoryId is ((int)BuiltInCategory.OST_SpecialityEquipment or (int)BuiltInCategory.OST_FurnitureSystems)
                    && element.RootClassIs("FamilyInstance")
                    || fineShadedElectricalSection && element.RootClassIs("FamilyInstance")
                    || ductEnds != null && categoryId == (int)BuiltInCategory.OST_DuctCurves)
                && PenWidths.NeverCuts(document, categoryId) && SpansSectionPlane(geometry.Faces, D, viewPlaneDepth);
            bool fineEquipmentMesh = regularFineSection && categoryId == (int)BuiltInCategory.OST_SpecialityEquipment
                && element.RootClassIs("FamilyInstance");
            bool fineOverviewEquipment = fineOverviewSection && categoryId == (int)BuiltInCategory.OST_SpecialityEquipment
                && PlacedSiteElement(element) && geometry is { BrepSolids.Count: > 0, UntriangulatedFaces: 0,
                    UnresolvedSymbol: false, PlacedSymbolBox: false, PlacedSymbolClipped: false }
                && geometry.BrepSolids.All(solid => solid.IsClosed);
            bool fineFurnitureMesh = calloutFurnitureMeshes && categoryId == (int)BuiltInCategory.OST_Furniture
                && element.RootClassIs("FamilyInstance");
            bool fineFurnitureCurves = regularFineSection && categoryId == (int)BuiltInCategory.OST_Furniture
                && element.RootClassIs("FamilyInstance")
                && !geometry.Faces.Any(face => MeshHiddenInView(document, face, hiddenCategories));
            bool fineFurniture = fineFurnitureMesh || fineFurnitureCurves;
            // The sliver filter can erase furniture of small mesh facets from an overview section altogether.
            bool overviewFurnitureMesh = !calloutFurnitureMeshes && overviewSection && opaqueSection
                && categoryId == (int)BuiltInCategory.OST_Furniture && element.RootClassIs("FamilyInstance");
            // Small facets of a closed ruled assembly define components such as upholstered arms.
            bool ruledFurniture = overviewFurnitureMesh && PlacedSiteElement(element)
                && geometry is { BrepSolids.Count: > 0, UntriangulatedFaces: 0, UnresolvedSymbol: false,
                    PlacedSymbolBox: false, PlacedSymbolClipped: false, MeshNodes.Count: > 0 }
                && geometry.BrepSolids.All(solid => solid.IsClosed)
                && geometry.MeshNodes.Any(node => !node.Ghost && node.Faces.Any(f => f.SurfaceKind == Geometry.Meshing.SurfaceKind.Ruled));
            var filletSeams = overviewFurnitureMesh && meshCovers != null && PlacedSiteElement(element)
                && geometry is { BrepSolids.Count: 1, MeshNodes: [{ Ghost: false } furnitureNode] }
                && !geometry.Faces.Any(face => MeshHiddenInView(document, face, hiddenCategories))
                ? FurnitureFilletSeams(furnitureNode.Faces, furnitureNode.Placement) : null;
            bool furnitureFillets = filletSeams != null;
            // A building service projected whole is outlined by the union of its projected faces.
            bool wholeServiceMesh = fineShadedElectricalSection && projectWhole && element.RootClassIs("FamilyInstance");
            var meshSilhouette = !PlacedSiteElement(element) ? null
                : wholeServiceMesh ? ProjectWholeSolidOutline(geometry, H, V, D, farClipDepth, element.Id, categoryId)
                : fineEquipmentMesh || fineFurniture || overviewFurnitureMesh
                    || opaqueSection && drawTerrainCut && categoryId == (int)BuiltInCategory.OST_GenericModel
                ? ProjectSectionMeshSilhouette(geometry, H, V, D, viewPlaneDepth, element.Id, categoryId,
                    multipleRevolvedNodes: fineEquipmentMesh,
                    cylindricalFurniture: fineFurniture || overviewFurnitureMesh,
                    furnitureCurvesOnly: fineFurnitureCurves, farDepth: fineFurnitureCurves || furnitureFillets ? farClipDepth : null)
                : null;
            furnitureFillets &= meshSilhouette != null;
            wholeServiceMesh &= meshSilhouette != null;
            if (meshSilhouette != null && (fineFurniture || furnitureFillets || wholeServiceMesh))
                supplementalSilhouettes.Add(element.Id);
            bool finePlumbing = viewDetail == 3 && categoryId == (int)BuiltInCategory.OST_PlumbingFixtures;
            bool canMaskPad = finePlumbing && overviewSection && opaqueSection && PlacedSiteElement(element)
                && PenWidths.NeverCuts(document, categoryId)
                && geometry.BrepSolids is { Count: > 0 } fixtureSolids && fixtureSolids.All(solid => solid.IsClosed);
            IReadOnlySet<int>? fixtureOutlineFaces = null;
            if (overviewSection && opaqueSection && (overviewFurnitureMesh || finePlumbing
                    || categoryId == (int)BuiltInCategory.OST_LightingFixtures)
                && PlacedSiteElement(element) && ProjectAdditionalSilhouette(document, element, geometry, H, V, D,
                    viewPlaneDepth, farClipDepth, hiddenCategories, out bool componentOutlines, out fixtureOutlineFaces)
                    is { } additional)
            {
                if (componentOutlines) componentSilhouettes.AddRange(additional);
                else
                {
                    meshSilhouette = additional;
                    if (!finePlumbing) supplementalSilhouettes.Add(element.Id);
                }
            }
            if (meshSilhouette != null) meshSilhouettes.AddRange(meshSilhouette);
            if (meshSilhouette != null && (overviewFurnitureMesh || finePlumbing)
                && !supplementalSilhouettes.Contains(element.Id))
                meshStandIns.Add(element.Id);
            bool castColumnShadow = shadows != null && categoryId == (int)BuiltInCategory.OST_StructuralColumns
                && PlacedSiteElement(element);
            bool castCurtainShadow = shadows != null && patternedOverviewElevation && PlacedSiteElement(element)
                && (categoryId == (int)BuiltInCategory.OST_CurtainWallMullions
                    || categoryId == (int)BuiltInCategory.OST_Doors && element.SerializedCurtainHostId is > 0);
            double curtainStroke = castCurtainShadow
                && PenWidths.TryGetWidth(document, categoryId, false, lineScale, out double curtainPen)
                ? lineScale * curtainPen : strokeWidth;
            bool shadeDoorFinish = keepDoorDepths && ambient != null && categoryId == (int)BuiltInCategory.OST_Doors
                && !element.IsDiscovered && element.NativeIsSymbol != true && element.SerializedUnplacedOwnerId is not > 0
                && !geometry.Faces.Any(face => document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                    ?.SerializedMaterialTransparency is > 0 and <= 1);
            bool physicalOccluder = ambient != null && !element.IsDiscovered && element.NativeIsSymbol != true
                && element.SerializedUnplacedOwnerId is not > 0
                && categoryId != (int)BuiltInCategory.OST_LightingFixtureSource
                && !(categoryId == (int)BuiltInCategory.OST_Walls
                    && document.GetElement(element.TypeId)?.RootClassIs("NewCurtainWallType") == true);
            float? ambientFloorTop = regularFineSection && physicalOccluder && categoryId == (int)BuiltInCategory.OST_Floors
                ? (float)geometry.Faces.SelectMany(face => face.OuterVertices ?? []).Select(point => Project(point, V))
                    .DefaultIfEmpty(double.PositiveInfinity).Max()
                : null;
            bool screenFloor = screenFloorOwners != null && physicalOccluder && categoryId == (int)BuiltInCategory.OST_Floors;
            if (screenFloor) screenFloorOwners!.Add(element.Id);
            if (projectedFinishWallOwners != null && physicalOccluder && categoryId == (int)BuiltInCategory.OST_Walls)
                projectedFinishWallOwners.Add(element.Id);
            if (overviewWallCasters != null && categoryId == (int)BuiltInCategory.OST_Walls && PlacedSiteElement(element)
                && document.GetElement(element.TypeId)?.RootClassIs("NewCurtainWallType") != true
                && !geometry.Faces.Any(face => document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                    ?.SerializedMaterialTransparency is > 0))
                overviewWallCasters.Add(element.Id);
            bool regularCurtainPane = regularFineSection && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels;
            int paneTransparency = 0;
            bool overviewWindow = overviewTerrainAmbient != null && categoryId == (int)BuiltInCategory.OST_Windows
                && hiddenCategories?.Contains((int)BuiltInCategory.OST_WindowsGlassProjection) != true
                && PlacedSiteElement(element);
            if ((overviewWindow || regularCurtainPane || (savedDetailCallout || fullCalloutPanes || terrainPaneReceivers != null)
                    && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels)
                && planeView?.SectionDisplay is { } display && PlacedSiteElement(element))
                paneTransparency = display.ElementTransparency?.GetValueOrDefault(element.Id) is > 0 and int percent
                    ? percent : display.CategoryTransparency?.GetValueOrDefault(categoryId) ?? 0;
            bool screenPane = screenPaneOwners != null && PlacedSiteElement(element)
                && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels
                && geometry.Faces.All(face => document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                    ?.SerializedMaterialTransparency is > 0 and <= 1);
            bool shadeStructuralSlab = regularFineSection && physicalOccluder && categoryId == (int)BuiltInCategory.OST_Floors
                && element.LookupParameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL)?.Value is 1
                && element.LookupParameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.Value is > 0 and int slabMaterial
                && document.GetElement(slabMaterial) is { HasShadingAppearance: true,
                    SerializedMaterialUsesRenderAppearance: false, SerializedMaterialTransparency: 0 };
            bool regularFineUprightMullion = regularFineSection && categoryId == (int)BuiltInCategory.OST_CurtainWallMullions
                && element.Transform?.BasisZ is { Length: 3 } mullionAxis && Math.Abs(mullionAxis[2]) >= 1 - 1e-9;
            bool projectedSectionBody = physicalOccluder
                && (savedDetailCallout && categoryId == (int)BuiltInCategory.OST_Floors
                    || (savedDetailCallout || fullSectionCallout)
                        && categoryId is ((int)BuiltInCategory.OST_StairsRailing
                            or (int)BuiltInCategory.OST_StairsRailingBaluster or (int)BuiltInCategory.OST_CurtainWallMullions)
                    || regularFineUprightMullion)
                && geometry.Faces.All(face => face.OuterVertices is { Count: >= 3 } ring
                    && ring.All(point => Project(point, D) > viewPlaneDepth));
            var wallType = opaqueFineSection && (!detailPath || paintDetailCuts) && physicalOccluder
                && categoryId == (int)BuiltInCategory.OST_Walls
                ? document.GetElement(element.TypeId) : null;
            int? overviewWallMaterial = overviewTerrainAmbient != null && categoryId == (int)BuiltInCategory.OST_Walls
                && PlacedSiteElement(element) && document.GetElement(element.TypeId) is
                    { SerializedBasicWallTypeFunction: 1,
                        SerializedHostTypeLayers: [{ RawFunction: 1, RawMaterialId: > 0 and int overviewCore }] }
                && document.GetElement(overviewCore)?.SerializedMaterialTransparency is not > 0
                && document.RawData.MaterialPatterns?.GetValueOrDefault(overviewCore).SurfacePatternId is not > 0
                ? overviewCore : null;
            var wallFaceLayers = detailCallout && !detailPath ? wallType?.SerializedHostTypeLayers : null;
            int? calloutWallCore = paintDetailCuts && wallType is
                { SerializedBasicWallTypeFunction: 1,
                    SerializedHostTypeLayers: [{ RawFunction: 1, RawMaterialId: > 0 and int core }] }
                ? core : null;
            double? calloutWallBaseY = calloutWallCore.HasValue && Math.Abs(V[2] - 1) < 1e-9
                && element.LookupParameter(BuiltInParameter.WALL_BASE_CONSTRAINT)?.Value is > 0 and int calloutBaseLevel
                && document.GetElement(calloutBaseLevel)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double calloutBaseElevation
                && double.IsFinite(calloutBaseElevation)
                ? calloutBaseElevation * FeetToMillimetres : null;
            var unattachedExteriorWallLayers = (regularFineSection || paintDetailCuts)
                && wallType?.SerializedBasicWallTypeFunction == 1
                && element.LookupParameter(BuiltInParameter.WALL_TOP_IS_ATTACHED)?.Value is 0
                && wallType.SerializedHostTypeLayers is { Length: > 1 } layers ? layers : null;
            int? interiorFinish = unattachedExteriorWallLayers?[^1] is
                { RawFunction: 4 or 5, RawMaterialId: > 0 and int insideFinish } ? insideFinish : null;
            int? exteriorFinish = unattachedExteriorWallLayers?[0] is
                { RawFunction: 4 or 5, RawMaterialId: > 0 and int outsideFinish } ? outsideFinish : null;
            int? structuralWallMaterial = regularFineSection
                && wallType is { SerializedBasicWallTypeFunction: 1,
                    SerializedHostTypeLayers: [{ RawFunction: 1, RawMaterialId: > 0 and int structuralLayer }] }
                && element.LookupParameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT)?.Value is 1
                && element.LookupParameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.Value is int wallStructuralId
                && wallStructuralId == structuralLayer
                && document.GetElement(wallStructuralId) is { HasShadingAppearance: true, SerializedMaterialTransparency: 0 }
                ? wallStructuralId : null;
            double? structuralWallBaseY = structuralWallMaterial.HasValue && Math.Abs(V[2] - 1) < 1e-9
                && element.LookupParameter(BuiltInParameter.WALL_BASE_CONSTRAINT)?.Value is > 0 and int baseLevelId
                && document.GetElement(baseLevelId)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double baseElevation
                && double.IsFinite(baseElevation)
                ? baseElevation * FeetToMillimetres : null;
            int? exposedWallFinish = regularFineSection && wallType?.SerializedBasicWallTypeFunction == 1
                && element.LookupParameter(BuiltInParameter.WALL_TOP_IS_ATTACHED)?.Value is 1
                && wallType.SerializedHostTypeLayers is { Length: > 1 } exteriorLayers
                && exteriorLayers[0] is { RawFunction: 4 or 5, RawMaterialId: > 0 and int exteriorMaterial }
                && !exteriorLayers.Skip(1).Any(layer => layer.RawMaterialId == exteriorMaterial)
                ? exteriorMaterial : null;
            int? wallMaterial = paintDetailCuts && categoryId == (int)BuiltInCategory.OST_Walls
                && geometry.Faces[0].RenderStyleId is > 0 and int material
                && geometry.Faces.All(face => face.RenderStyleId == material) ? material : null;
            if (drawGround && categoryId == (int)BuiltInCategory.OST_BuildingPad)
            {
                foreach (var padFace in geometry.Faces)
                {
                    // shortcut: leave pads with inner loops alone until their islands are cut as well.
                    if (padFace.Normal[2] <= 0 || padFace.OuterVertices is not { Count: >= 3 } padVertices
                        || padFace.InnerVertices is { Count: > 0 }) continue;
                    var ring = padVertices.Select(v => new[]
                    {
                        v[0] * FeetToMillimetres, v[1] * FeetToMillimetres, v[2] * FeetToMillimetres,
                    }).ToList();
                    foreach (var (a, b) in CutChords(ring, planeOrigin, D))
                    {
                        double x0 = a[0] * H[0] + a[1] * H[1] + a[2] * H[2];
                        double x1 = b[0] * H[0] + b[1] * H[1] + b[2] * H[2];
                        terrainPads.Add((Math.Min(x0, x1), Math.Max(x0, x1)));
                        padProfile.Add(new CollectedEdge(x0, a[0] * V[0] + a[1] * V[1] + a[2] * V[2],
                            x1, b[0] * V[0] + b[1] * V[1] + b[2] * V[2],
                            0, 0, -1, -1, 0, 0, 0, 0, true, categoryId));
                    }
                }
            }
            var roofType = roofSectionCrop != null && categoryId == (int)BuiltInCategory.OST_Roofs
                ? document.GetElement(element.TypeId) : null;
            var roofStack = roofType?.SerializedHostTypeLayers;
            bool layeredRoofCut = roofStack is { Length: > 1 };
            bool horizontalHostWithOpenings = opaqueSection
                && categoryId is (int)BuiltInCategory.OST_Floors or (int)BuiltInCategory.OST_Ceilings
                && geometry.Faces.Any(face => face.InnerVertices is { Count: > 0 });
            var hostOpeningRings = horizontalHostWithOpenings
                ? ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V,
                    allowUncutCurvedPatches: categoryId == (int)BuiltInCategory.OST_Floors)
                : null;
            if (cutFaces != null && (opaqueFineSection || paintDetailCuts) && viewDetail == 3
                && categoryId is (int)BuiltInCategory.OST_Ceilings or (int)BuiltInCategory.OST_CurtainWallMullions
                && geometry.BrepSolids is [{ IsClosed: true } cutSolid]
                && cutSolid.FaceIndices.Count == geometry.Faces.Count)
            {
                var profile = horizontalHostWithOpenings ? hostOpeningRings
                    : ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V);
                if (profile != null) cutFaces.AddRange(profile);
            }
            List<List<(double X, double Y)>>? wallCutRings = null;
            List<List<(double X, double Y)>>? roofCutRings = null;
            bool hasClosedWallCut = false;
            // A cut slab edge or beam covers the soil and takes the cut pattern of its material, as a floor does.
            // A detail view paints them with the other detail cuts.
            bool cutSweptBody = opaqueSection && drawGround && !paintDetailCuts
                && categoryId is (int)BuiltInCategory.OST_EdgeSlab or (int)BuiltInCategory.OST_StructuralFraming;
            if ((layeredRoofCut || cutSweptBody || drawGround && categoryId is ((int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Floors
                or (int)BuiltInCategory.OST_BuildingPad or (int)BuiltInCategory.OST_StructuralFoundation))
                && element.BoundingBox is { Length: 6 } bounds
                && Enumerable.Range(0, 3).Sum(i => bounds[D[i] < 0 ? i + 3 : i] * D[i]) * FeetToMillimetres < viewPlaneDepth
                && Enumerable.Range(0, 3).Sum(i => bounds[D[i] < 0 ? i : i + 3] * D[i]) * FeetToMillimetres > viewPlaneDepth)
            {
                // The verified wall cut covers projected geometry, including where openings split the cut.
                if (modelSectionMasks != null && (opaqueFineSection || overviewSection && viewDetail == 3)
                    && categoryId == (int)BuiltInCategory.OST_Walls
                    && geometry.BrepSolids is [{ IsClosed: true } wallSolid]
                    && wallSolid.FaceIndices.Count == geometry.Faces.Count
                    && ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V) is { } wallCaps)
                {
                    modelSectionMasks.AddRange(wallCaps);
                    wallCutRings = wallCaps;
                    hasClosedWallCut = true;
                }
                var rings = layeredRoofCut ? [] : ClosedSectionRings(geometry.Faces, planeOrigin, D, H, V).ToList();
                if (rings.Count == 0 && (layeredRoofCut || paintDetailCuts && categoryId == (int)BuiltInCategory.OST_Walls))
                    rings = ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V) ?? rings;
                if (wallMaterial is int materialId && rings is [var wallRing])
                    wallCutRegions.Add((element.Id, materialId, wallRing));
                if (sectionTerrainCrop.HasValue && viewDetail == 3 && categoryId == (int)BuiltInCategory.OST_Floors
                    && layerHatches != null && planeView?.ViewOrigin is { Length: 3 } floorViewOrigin)
                {
                    var floorCuts = rings.Count > 0 ? rings : horizontalHostWithOpenings ? hostOpeningRings
                        : ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V, allowUncutCurvedPatches: true);
                    if (floorCuts != null && !HasNestedSectionRings(floorCuts))
                        foreach (var ring in floorCuts)
                            DetailAnnotations.AddClosedHostCutHatches(layerHatches, document, element, ring, H, V,
                                floorViewOrigin, layerBoundaries, penWidth: 0.1, halftone: halftoneCutPatterns);
                }
                if (cutSweptBody && sectionTerrainCrop.HasValue && viewDetail == 3 && layerHatches != null
                    && planeView?.ViewOrigin is { Length: 3 } sweptViewOrigin && !HasNestedSectionRings(rings)
                    && (geometry.Faces[0].RenderStyleId ?? geometry.Faces[0].NestedRenderStyleId) is > 0 and int sweptMaterial
                    && geometry.Faces.All(face => (face.RenderStyleId ?? face.NestedRenderStyleId) == sweptMaterial))
                    foreach (var ring in rings)
                        DetailAnnotations.AddMaterialCutHatch(layerHatches, document, sweptMaterial, ring, H, V,
                            sweptViewOrigin, penWidth: 0.1, halftone: halftoneCutPatterns);
                // An engineering section hides what stands behind a cut slab, with openings in the slab or without.
                if (engineeringHiddenLine && cutFaces != null && categoryId == (int)BuiltInCategory.OST_Floors
                    && ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V, allowUncutCurvedPatches: true)
                        is { } slabCaps)
                    cutFaces.AddRange(slabCaps);
                if (rings.Count > 0)
                {
                    if (layeredRoofCut) roofCutRings = rings;
                    if (paintDetailCuts && categoryId == (int)BuiltInCategory.OST_Walls && !HasNestedSectionRings(rings))
                        wallCutRings = rings;
                    bool needsClosedCap = regularFineSection && !hasClosedWallCut && categoryId == (int)BuiltInCategory.OST_Walls
                        || categoryId == (int)BuiltInCategory.OST_Floors
                            && (opaqueFineSection && detailCallout || overviewSection && viewDetail == 3);
                    if (modelSectionMasks != null && needsClosedCap && rings.Count == 1
                        && geometry.BrepSolids is [{ IsClosed: true } capSolid]
                        && (!overviewSection || capSolid.FaceIndices.Count == geometry.Faces.Count)
                        && ClosedSectionRings(geometry.Faces, planeOrigin, D, H, V, requireClosed: true)
                            .ToList() is [var cap])
                        modelSectionMasks.Add(cap);
                }
                if (paintDetailCuts && rings.Count > 0 && !HasNestedSectionRings(rings))
                {
                    if (categoryId == (int)BuiltInCategory.OST_Roofs) detailRoofCuts!.AddRange(rings);
                    if (categoryId == (int)BuiltInCategory.OST_Walls) detailWallCuts!.AddRange(rings);
                    if (rings is [var jointRing] && categoryId is (int)BuiltInCategory.OST_Roofs or (int)BuiltInCategory.OST_Walls)
                        jointRings!.TryAdd(element.Id, [jointRing]);
                }
                var elevationFloorLayers = drawElevationFloorLayers && categoryId == (int)BuiltInCategory.OST_Floors
                    && rings.Count > 0 && !HasNestedSectionRings(rings) ? layerBoundaries : null;
                foreach (var ring in rings)
                {
                    if (!layeredRoofCut || paintDetailCuts) terrainSectionMasks.Add(ring);
                    if (regularFineSection && (cutSweptBody
                        || categoryId is (int)BuiltInCategory.OST_BuildingPad or (int)BuiltInCategory.OST_Floors))
                        modelSectionMasks?.Add(ring);
                    if (cut) continue;
                    if (categoryId == (int)BuiltInCategory.OST_Floors) elevationFloorCuts?.Add(ring);
                    if (layerHatches != null && planeView?.ViewOrigin is { Length: 3 } cutViewOrigin)
                        DetailAnnotations.AddClosedHostCutHatches(layerHatches, document, element, ring, H, V,
                            cutViewOrigin, elevationFloorLayers, halftone: halftoneCutPatterns);
                    for (int i = 0; i < ring.Count; i++)
                    {
                        var (ax, ay) = ring[i];
                        var (bx, by) = ring[(i + 1) % ring.Count];
                        elevationCutEdges.Add(new(ax, ay, bx, by, viewPlaneDepth, viewPlaneDepth,
                            -1, -1, 0, 0, 0, 0, true, categoryId));
                    }
                }
            }
            bool isRoof = element.CategoryId == (int)BuiltInCategory.OST_Roofs;
            var roofSlopes = isRoof && overviewSection && opaqueSection
                && hiddenCategories?.Contains((int)BuiltInCategory.OST_RoofsInteriorEdges) != true
                && geometry is { BrepSolids: [{ IsClosed: true } roofSolid], UntriangulatedFaces: 0 }
                && roofSolid.FaceIndices.Count == geometry.Faces.Count ? new List<RoofSlope>() : null;
            bool fineFixture = (fineSection || overviewSection && opaqueSection && viewDetail == 3)
                && categoryId == (int)BuiltInCategory.OST_LightingFixtures
                && !element.IsDiscovered;
            bool castRailingShadow = shadows != null && IsRailingCategory(categoryId) && PlacedSiteElement(element);
            bool groupedEquipment = planeOrigin.Length == 3
                && categoryId == (int)BuiltInCategory.OST_ElectricalEquipment
                && element.SerializedGroupId is > 0 && !element.IsGroupTemplate && !element.IsDiscovered
                && element.RootClassIs("FamilyInstance");
            bool reachesViewPlane = (towardViewer != null || groupedEquipment) && geometry.Faces.Any(face =>
                face.OuterVertices?.Any(vertex => Project(vertex, D) >= viewPlaneDepth) == true);
            bool visibleEquipment = groupedEquipment && reachesViewPlane;
            bool structuralPatterns = sectionMaterialPatterns
                && categoryId is (int)BuiltInCategory.OST_StructuralFraming or (int)BuiltInCategory.OST_StructuralColumns;
            bool preciseGroupDepth = visibleEquipment || planeOrigin.Length == 3
                && categoryId == (int)BuiltInCategory.OST_IOSModelGroups;
            List<(int Index, GeoFace Face)>? roofLayers = showSurfacePatterns && isRoof
                && geometry.BrepSolids is [{ IsClosed: true } shell] && shell.FaceIndices.Count == geometry.Faces.Count
                && geometry.Faces.Any(face => face.ModelPattern != null) ? [] : null;
            // shortcut: a single prismatic top rail, until segmented native profiles are supported.
            bool straightTopRail = fineSection && window == null && element.RootClassName == "TopRail" && geometry.Faces.Count == 6
                && geometry.Faces.All(face => face.PlaneSurface && face.OuterVertices is { Count: 4 }
                    && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 });
            bool splitRoofCut = roofCutRings is { Count: > 1 }
                && geometry.Faces.Any(face => face.InnerVertices is { Count: > 0 });
            bool cutFaceOpenings = splitRoofCut || roofCutRings != null && roofType?.SerializedVariableLayerIndex != null
                || hostOpeningRings != null || hasClosedWallCut;
            int firstChord = rawChords.Count;
            facetChords.Clear();
            int firstFace = faces.Count;
            bool isInsert = categoryId is (int)BuiltInCategory.OST_Windows or (int)BuiltInCategory.OST_Doors;
            int? hostId = isInsert
                && element.SerializedHostId is > 0 ? element.SerializedHostId : null;
            bool hasWindowFrame = keepWindowJambs && (!cut || overviewSection && opaqueSection) && hostId.HasValue
                && categoryId == (int)BuiltInCategory.OST_Windows && geometry.Faces.Any(IsWindowFrameFace);
            int? roofHostId = hostId is int host
                && document.GetElement(host)?.CategoryId == (int)BuiltInCategory.OST_Roofs ? host : null;
            bool roofInsert = roofHostId.HasValue && (fineSection || overviewSection && opaqueSection
                || !cut && HasEdgeOnRoofGlazing(geometry.Faces));
            // Lit elevations need the structural column's original faces for cast shadows.
            bool projectRoundShafts = showSurfacePatterns && PlacedSiteElement(element)
                && ((patternedOverviewElevation || paintDetailCuts || regularOpaqueSection)
                        && categoryId == (int)BuiltInCategory.OST_GenericModel
                    || categoryId == (int)BuiltInCategory.OST_StructuralColumns
                        && (regularOpaqueSection || patternedOverviewElevation && shadows == null)
                    || categoryId == (int)BuiltInCategory.OST_StructuralFoundation && (!cut && shadows != null || paintDetailCuts));
            bool shadeStair = ambient != null && IsStairBodyCategory(categoryId);
            var outwardStairFaces = shadeStair ? OutwardConvexStairFaces(geometry) : null;
            bool stairIntersectsCut = shadeStair && SpansSectionPlane(geometry.Faces, D, viewPlaneDepth);
            bool shadedRoundService = (fineShadedElectricalSection || fineRoundServices) && IsRoundService(categoryId);
            var smoothSurfaces = SmoothSurfaces(element.Id, geometry);
            var facetFaces = fixtureOutlineFaces?.Select(index => geometry.Faces[index])
                ?? (fineFurniture && meshSilhouette != null ? geometry.Faces : null);
            var cylinderFacetEdges = wholeServiceMesh ? CurvedSurfaceJoints(geometry, D)
                : facetFaces != null && smoothSurfaces != null ? CylinderFacetEdges(facetFaces, smoothSurfaces, D) : null;
            // A rail along a curve is a surface of revolution, meshed into facets too small to ink one by one. With
            // consistent colours every facet of a round that faces the view already takes part.
            var bentRails = IsRailingCategory(categoryId) && !consistentColors ? RevolvedMarkers(geometry) : null;
            var bentRailFacets = new List<(List<(double X, double Y)> Ring, double[] Depths, bool[] Sides)>();
            foreach (var (face, projectedSilhouette, shaft) in SectionFaces(document, element, geometry,
                fineSection || cut && drawTerrainCut, H, V, D, planeOrigin, projectRoundShafts,
                maxElevationTubeDiameter, elevationTubes, farClipDepth, paintDetailCuts))
            {
                bool roundShaft = projectRoundShafts && projectedSilhouette;
                if (face.OuterVertices is not { Count: >= 3 } vertices || face.EarlierState
                    || MeshHiddenInView(document, face, hiddenCategories)) continue;
                // Cylinder patches share the smooth surface identified by their source face and the mesh node.
                // Retain the other saved curved patches on the round services in Fine electrical sections.
                bool cylinderPatch = (shadedRoundService || categoryId is (int)BuiltInCategory.OST_StructuralFoundation
                        or (int)BuiltInCategory.OST_StructuralColumns)
                    && face is { CurvedSurface: true, PlaneSurface: false, MeshMarker: 0, SourceFace: not 0,
                        AnalyticCylinderRadius: > 0 }
                    && smoothSurfaces?.ContainsKey((face.GeometryNode, face.SourceFace)) == true;
                uint meshMarker = cylinderPatch ? face.SourceFace : face.MeshMarker;
                SmoothSurface? surface = !face.PlaneSurface && meshMarker != 0
                    && smoothSurfaces?.TryGetValue((face.GeometryNode, meshMarker), out var meshSurface) == true
                    ? meshSurface : null;
                bool fineFixtureCylinder = fineSection && fineFixture && surface is { Radius: > 0 } fixtureSurface
                    && 2 * fixtureSurface.Radius * FeetToMillimetres <= strokeWidth;
                if (face.CurvedSurface && !cylinderPatch && !shadedRoundService)
                {
                    if (skippedFacets != null)
                        AddSkippedFacet(skippedFacets, vertices.Select(vertex => new[] { vertex[0] * FeetToMillimetres,
                            vertex[1] * FeetToMillimetres, vertex[2] * FeetToMillimetres }).ToList(), face.Normal);
                    continue;
                }
                var corners = new List<double[]>(vertices.Count);
                foreach (var vertex in vertices)
                    corners.Add([vertex[0] * FeetToMillimetres, vertex[1] * FeetToMillimetres,
                        vertex[2] * FeetToMillimetres]);
                double facing = Math.Abs(face.Normal[0] * D[0] + face.Normal[1] * D[1] + face.Normal[2] * D[2]);
                bool regularPaneOverride = regularCurtainPane && paneTransparency > 0 && HasGlazingPattern(face);
                var paneMaterial = (paintDetailCuts && ambient != null || regularPaneOverride)
                    && face.PlaneSurface && facing > 1 - 1e-9
                    && categoryId is ((int)BuiltInCategory.OST_CurtainWallPanels or (int)BuiltInCategory.OST_Windows
                        or (int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Mass
                        or (int)BuiltInCategory.OST_MassForm)
                    ? document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                    : null;
                (double Gray, double Transmission)? paneStyle = paneMaterial is { HasShadingAppearance: true,
                    SerializedMaterialTransparency: > 0 and <= 1 and double transmission }
                    && paneMaterial.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value
                        is >= 0 and <= 0xffffff and int color
                    ? (((color & 255) * 0.2126 + ((color >> 8) & 255) * 0.7152 + (color >> 16) * 0.0722) / 255, transmission)
                    : null;
                bool overridePane = paneTransparency > 0 && paneStyle.HasValue;
                bool revealsBacking = regularPaneOverride && overridePane;
                bool seeThrough = (preciseGroupDepth || groupedEquipment || roofInsert)
                    && (face.RenderStyleId ?? face.NestedRenderStyleId) is int faceMaterialId
                    && document.GetElement(faceMaterialId)?.SerializedMaterialTransparency is > 0;
                // Placed cable rails retain their curved sides as mesh facets.
                bool railingCaster = castRailingShadow && (face.PlaneSurface || meshMarker != 0);
                bool curtainCaster = castCurtainShadow
                    && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency == 0;
                if (shadows != null && (railingCaster || face.PlaneSurface && (curtainCaster
                    || categoryId is ((int)BuiltInCategory.OST_Walls
                    or (int)BuiltInCategory.OST_Roofs or (int)BuiltInCategory.OST_Stairs)
                    || categoryId == (int)BuiltInCategory.OST_Floors && vertices.Any(vertex => vertex[2] > floorShadowLevel)
                    || castColumnShadow && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency is not > 0)))
                    shadows.AddCaster(face, corners, clipOnTerrain: !cut,
                        minimumProjectedOffset: curtainCaster ? curtainStroke : 0,
                        verifiedOpaque: document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1) is
                            { HasShadingAppearance: true, SerializedMaterialUsesRenderAppearance: false,
                                SerializedMaterialTransparency: 0 });
                if (!cut && shadows != null && roofHostId is int roof && face.PlaneSurface
                    && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency is not > 0)
                    shadows.AddCaster(face, corners, roofId: roof);
                if (groupedEquipment && face.PlaneSurface && !seeThrough) shadows?.AddCaster(face, corners, siteOnly: true);
                // The chords come from the unclipped ring: clipping moves or drops the plane crossings, and a
                // window-clipped polygon loses the vertex correspondence entirely. They are projected and kept
                // below, next to the face they were carved from.
                List<(double[] A, double[] B)>? chords = null;
                bool cutRoofOpeningFace = splitRoofCut && face.InnerVertices is { Count: > 0 };
                if (cut && !projectWhole && !replaceCurtainCut && planeOrigin.Length == 3 && (facing <= 0.5 || cutRoofOpeningFace))
                    chords = cutFaceOpenings
                        ? CutFaceChords(face, corners, planeOrigin, D)
                        : CutChords(corners, planeOrigin, D);
                if (chords != null)
                {
                    double planeDepth = planeOrigin[0] * D[0] + planeOrigin[1] * D[1] + planeOrigin[2] * D[2];
                    bool fixtureBase = canMaskPad && face.PlaneSurface && Project(face.Normal, V, 1) < -1 + 1e-9
                        && face.InnerLoops is not { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
                        && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                            ?.SerializedMaterialTransparency is not > 0;
                    foreach (var (ca, cb) in chords)
                    {
                        double ax = ca[0] * H[0] + ca[1] * H[1] + ca[2] * H[2];
                        double ay = ca[0] * V[0] + ca[1] * V[1] + ca[2] * V[2];
                        double bx = cb[0] * H[0] + cb[1] * H[1] + cb[2] * H[2];
                        double by = cb[0] * V[0] + cb[1] * V[1] + cb[2] * V[2];
                        if (Math.Abs(bx - ax) + Math.Abs(by - ay) < 0.5) continue;
                        if (window is { } win && cut && planeOrigin.Length == 3)
                        {
                            double cx = planeOrigin[0] * H[0] + planeOrigin[1] * H[1] + planeOrigin[2] * H[2];
                            double cy = planeOrigin[0] * V[0] + planeOrigin[1] * V[1] + planeOrigin[2] * V[2];
                            if (!ClipSegment(ax, ay, bx, by,
                                cx - win.Width / 2, cy - win.Height / 2,
                                cx + win.Width / 2, cy + win.Height / 2,
                                out ax, out ay, out bx, out by)) continue;
                        }
                        if (cropWindow is { } chordCrop && cut && planeOrigin.Length == 3)
                        {
                            if (!ClipSegment(ax, ay, bx, by,
                                chordCrop.X0, chordCrop.Y0, chordCrop.X1, chordCrop.Y1,
                                out ax, out ay, out bx, out by)) continue;
                        }
                        double nl = Math.Sqrt(face.Normal[0] * face.Normal[0] + face.Normal[1] * face.Normal[1] + face.Normal[2] * face.Normal[2]);
                        double nnx = 0, nny = 0, nnz = 0;
                        if (nl > 1e-12) { nnx = face.Normal[0] / nl; nny = face.Normal[1] / nl; nnz = face.Normal[2] / nl; }
                        if (wallMaterial is int chordMaterial)
                            wallChordSources.Add(rawChords.Count, (element.Id, chordMaterial));
                        if (categoryId is (int)BuiltInCategory.OST_Floors or (int)BuiltInCategory.OST_EdgeSlab)
                            slabChordOwners.Add(rawChords.Count, (element.Id, categoryId));
                        if (!face.PlaneSurface) facetChords.Add((rawChords.Count, ax, ay, bx, by));
                        rawChords.Add((ax, ay, bx, by, nnx, nny, nnz,
                            element.TypeId, element.CategoryId ?? 0, planeDepth));
                        if (fixtureBase && Math.Abs(ay - by) < 1e-6)
                            fixturePadContacts.Add(new CollectedEdge(ax, ay, bx, by, planeDepth, planeDepth,
                                -1, -1, 0, 0, 0, 0, CategoryId: categoryId));
                        minX = Math.Min(minX, Math.Min(ax, bx)); maxX = Math.Max(maxX, Math.Max(ax, bx));
                        minY = Math.Min(minY, Math.Min(ay, by)); maxY = Math.Max(maxY, Math.Max(ay, by));
                    }
                }
                if (towardViewer != null && reachesViewPlane && corners.Any(point => Project(point, D, 1) < viewPlaneDepth))
                {
                    var foreground = ClipBehind(corners, planeOrigin, towardViewer);
                    var mask = foreground.Select(point => (X: Project(point, H, 1), Y: Project(point, V, 1))).ToList();
                    if (mask.Count >= 3 && Math.Abs(PlanPrinter.SignedArea(mask)) >= 2000) terrainForeground.Add(mask);
                }
                // A duct end is already on the plane or behind it, where rounding must not clip it away.
                if (!projectWhole && ductCap == null && (cut || visibleEquipment || drawTerrainCut || shadedElectricalView)
                    && planeOrigin.Length == 3)
                {
                    corners = ClipBehind(corners, planeOrigin, D);
                    if (corners.Count < 3) continue;
                }
                bool[]? incomingEdges = cylinderFacetEdges?.GetValueOrDefault(face);
                if (furnitureFillets && face.PlaneSurface && filletSeams!.TryGetValue(face.MeshMarker, out var seams))
                    incomingEdges = corners.Select((corner, i) => !seams.Any(seam => IsOnFurnitureFilletSeam(
                        Pt3.From(corners[(i + corners.Count - 1) % corners.Count]), Pt3.From(corner),
                        seam.Start, seam.End))).ToArray();
                double? openFarCut = null;
                if (farClipDepth is double faceBound && corners.Any(corner => Project(corner, D, 1) > faceBound))
                {
                    (corners, var farEdges) = ClipToDepth(corners, D, faceBound);
                    if (corners.Count < 3) continue;
                    // Without a line the cut stays open.
                    if (planeView!.ViewCrop!.FarClipLine is false)
                    {
                        incomingEdges = farEdges;
                        openFarCut = faceBound;
                    }
                }
                SmoothSurface? furnitureCylinder = fineFurnitureMesh && !face.PlaneSurface && meshMarker != 0
                    && smoothSurfaces?.TryGetValue((face.GeometryNode, meshMarker), out var furnitureSurface) == true
                    && furnitureSurface.Radius > 0 ? furnitureSurface : null;
                bool furnitureCylinderFacet = furnitureCylinder.HasValue;
                bool ambientBlocker = physicalOccluder && !roundShaft
                    && (face.PlaneSurface || furnitureCylinderFacet || regularFineSection && corners.All(corner =>
                        Math.Abs(Project(corner, face.Normal, 1) - Project(corners[0], face.Normal, 1)) < 1e-6))
                    && (face.InnerLoops is not { Count: > 0 } || face.InnerVertices is { Count: > 0 })
                    && ((face.RenderStyleId ?? face.NestedRenderStyleId) is not (> 0 and int ambientMaterial)
                        || document.GetElement(ambientMaterial)?.SerializedMaterialTransparency is not > 0);
                System.Numerics.Vector3 ambientNormal = default, ambientOrigin = default;
                if (ambientBlocker)
                {
                    ambientNormal = AmbientVector(face.Normal, 1);
                    ambientOrigin = AmbientVector(corners[0], 1);
                    if (paneCasters != null && savedDetailCallout && projectedSectionBody && facing > 1e-6)
                        paneCasters.Add((corners.Select(point => (Project(point, H, 1), Project(point, V, 1))).ToList(),
                            corners.Average(point => Project(point, D, 1)), element.Id,
                            face.InnerVertices?.Select(ring => ring.Select(point => (Project(point, H), Project(point, V))).ToList()).ToList()));
                    // The associated terrain supplies the pad's ground contribution in Fine sections.
                    if (categoryId != (int)BuiltInCategory.OST_BuildingPad || !regularFineSection && !paintDetailCuts)
                    {
                        bool edgeOnWall = categoryId == (int)BuiltInCategory.OST_Walls && Math.Abs(ambientNormal.Z) < 1e-6f;
                        ambient!.AddOccluder(corners.Select(point => AmbientVector(point, 1)).ToList(), ambientNormal,
                            face.InnerVertices?.Select(ring => ring.Select(point => AmbientVector(point, FeetToMillimetres)).ToList()).ToList(),
                            frontFaceOnly: outwardStairFaces?.Contains(face) == true, roofId: isRoof ? element.Id : 0,
                            projectedFloor: screenFloor,
                            edgeOnWall: edgeOnWall, floorTop: ambientFloorTop,
                            edgeOnCutWall: fullSectionCallout && edgeOnWall && wallCutRings is { Count: > 0 });
                    }
                }
                var points = new List<(double X, double Y)>(corners.Count);
                double depth = 0, minDepth = double.PositiveInfinity;
                foreach (var corner in corners)
                    points.Add((corner[0] * H[0] + corner[1] * H[1] + corner[2] * H[2],
                        corner[0] * V[0] + corner[1] * V[1] + corner[2] * V[2]));
                var railBoundary = straightTopRail && Math.Abs(facing - 1) < 1e-9 ? points : null;
                bool bentRail = !face.PlaneSurface && bentRails?.Contains((face.GeometryNode, face.MeshMarker)) == true;
                if (window is { } detail && cut && planeOrigin.Length == 3)
                {
                    // A detail section shows the part of the cut around the point of its plane, at the height its kind
                    // stands at (a roof detail high, a foundation detail low).
                    double cx = planeOrigin[0] * H[0] + planeOrigin[1] * H[1] + planeOrigin[2] * H[2];
                    double cy = planeOrigin[0] * V[0] + planeOrigin[1] * V[1] + planeOrigin[2] * V[2];
                    // The depths of a bent rail's facet are read at the corners of the clipped ring.
                    if (incomingEdges == null && !bentRail)
                        points = ClipToWindow(points, cx - detail.Width / 2, cx + detail.Width / 2,
                            cy - detail.Height / 2, cy + detail.Height / 2);
                    else
                    {
                        // An open far cut stays open only while ring and flags are clipped together. The sides of the
                        // window ink, as they do above.
                        (corners, incomingEdges) = ClipToWindow3(corners, H, V, cx - detail.Width / 2,
                            cx + detail.Width / 2, cy - detail.Height / 2, cy + detail.Height / 2,
                            incomingEdges, inkWindow: true);
                        points = corners.Select(corner => (Project(corner, H, 1), Project(corner, V, 1))).ToList();
                    }
                    if (points.Count < 3) continue;
                    foreach (var point in points)
                    {
                        minX = Math.Min(minX, point.X); maxX = Math.Max(maxX, point.X);
                        minY = Math.Min(minY, point.Y); maxY = Math.Max(maxY, point.Y);
                    }
                }
                if (cropWindow is { } cropRect && cut && planeOrigin.Length == 3)
                {
                    // A crop-drawn detail filters by its file crop rectangle instead of the invented window:
                    // the occlusion pass below needs the tight in-crop faces, not the whole model (whose coarse
                    // grid hides the fine construction lines), and the frame maps onto the crop either way.
                    // The clip runs on the 3D ring and projects afterwards: clipping the projected points alone
                    // broke the one-to-one correspondence with the ring, and `isCut` (which reads the ring) was
                    // never computed, so every detail view lost its cut profile.
                    (corners, incomingEdges) = ClipToWindow3(corners, H, V, cropRect.X0, cropRect.X1, cropRect.Y0, cropRect.Y1,
                        incomingEdges);
                    if (corners.Count < 3) continue;
                    points = corners.Select(corner => (
                        corner[0] * H[0] + corner[1] * H[1] + corner[2] * H[2],
                        corner[0] * V[0] + corner[1] * V[1] + corner[2] * V[2])).ToList();
                }
                foreach (var corner in corners)
                {
                    depth += corner[0] * D[0] + corner[1] * D[1] + corner[2] * D[2];
                    minDepth = Math.Min(minDepth, corner[0] * D[0] + corner[1] * D[1] + corner[2] * D[2]);
                }
                // A sliver of a face adds a line to the page and nothing to the drawing.
                double projected = 0;
                for (int i = 0; i < points.Count; i++)
                {
                    var a = points[i];
                    var b = points[(i + 1) % points.Count];
                    projected += a.X * b.Y - b.X * a.Y;
                }
                // The facets of a bent rail that are turned one way cover its whole outline.
                if (bentRail && Project(face.Normal, D, 1) < -1e-9)
                {
                    bentRailFacets.Add((points, corners.Select(corner => Project(corner, D, 1)).ToArray(),
                        corners.Select((_, i) => incomingEdges?[(i + 1) % corners.Count] ?? true).ToArray()));
                    foreach (var (x, y) in points)
                    {
                        minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                        minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    }
                }
                bool roundServiceFront = shadedRoundService && Project(face.Normal, D, 1) < -1e-9;
                // A small planar sash or sill face still carries a visible edge in a fine section.
                bool fineWindowFace = opaqueFineSection && categoryId == (int)BuiltInCategory.OST_Windows
                    && face.PlaneSurface && facing > 1 - 1e-9;
                bool fineEquipmentFace = fineOverviewEquipment && face.PlaneSurface && facing > 1 - 1e-9;
                // Every facet of a round part of a structural member that faces the view takes part in the facet-joint
                // rule, however narrow or steeply seen: the joints between them stay unlinked and only the joint where the
                // surface turns away from the view inks, as its silhouette. Without the steep facets a round pile prints
                // narrower than it is. With consistent colours this holds for every category, as a flat face there does
                // not ink its smooth join with a round.
                bool roundFront = (consistentColors || categoryId is (int)BuiltInCategory.OST_StructuralFoundation
                        or (int)BuiltInCategory.OST_StructuralColumns or (int)BuiltInCategory.OST_StructuralFraming)
                    && surface.HasValue && Project(face.Normal, D, 1) < -1e-9;
                // The end of a thin-walled member is its section, drawn however little of the sheet its walls cover.
                bool framingEnd = categoryId == (int)BuiltInCategory.OST_StructuralFraming && face.PlaneSurface
                    && Project(face.Normal, D, 1) < -1 + 1e-9;
                // Every facet of a service drawn whole takes part, whichever way the file winds it: it fills the body.
                bool fineFace = ruledFurniture || roundServiceFront || roundFront || wholeServiceMesh
                    || fineFixtureCylinder || fineWindowFace || framingEnd
                    || visibleEquipment && face.PlaneSurface
                    || fineEquipmentFace
                    || fineFixture && facing > 0.5 && (face.PlaneSurface
                        || corners.All(corner => Math.Abs(Project(corner, face.Normal, 1)
                            - Project(corners[0], face.Normal, 1)) < 1e-6));
                bool fineFurnitureSurface = furnitureCylinder is { Radius: > 0 } && meshSilhouette != null
                    && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency is not > 0;
                if (Math.Abs(projected) < (projectedSilhouette || fineFace || fineFurnitureSurface ? 1e-6 : 4000))
                {
                    // The facets of a round that stay out as slivers still keep its flat neighbours from inking the join.
                    if (skippedFacets != null && !face.PlaneSurface) AddSkippedFacet(skippedFacets, corners, face.Normal);
                    continue;
                }
                depth /= corners.Count;
                foreach (var (x, y) in points)
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
                if ((roundShaft || (drawTerrainCut || showDraftingPatterns) && showSurfacePatterns
                        && categoryId == (int)BuiltInCategory.OST_Walls)
                    && face.PlaneSurface && Project(face.Normal, D, 1) < 0
                    && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 }
                    && face.RenderStyleId is int surfaceMaterialId
                    && document.RawData.MaterialPatterns?.TryGetValue(surfaceMaterialId, out var surfaceMaterial) == true
                    && surfaceMaterial.SurfacePatternColor is >= 0 and <= 0xffffff and var patternColor
                    && document.RawData.FillPatterns?.TryGetValue(surfaceMaterial.SurfacePatternId, out var surfacePattern) == true
                    && surfacePattern.Grids.Count > 0
                    && surfacePattern.Grids.All(grid => grid is { Target: 0, Orientation: 0, Segments.Length: > 0 }))
                {
                    // A drafting pattern lies in the plane of its face, so a vertical wall turned away from the view compresses
                    // it along the view's horizontal by the cosine between the wall's own direction and that axis.
                    // The lattice starts where the perpendicular from the view origin meets the face plane.
                    double compression = 1, anchorShift = 0;
                    if (shaft == null && Math.Abs(face.Normal[2]) < 1e-9)
                    {
                        double along = Math.Sqrt(face.Normal[0] * face.Normal[0] + face.Normal[1] * face.Normal[1]);
                        double cosine = along > 1e-9 ? Project([-face.Normal[1] / along, face.Normal[0] / along, 0], H, 1) : 0;
                        if (cosine is > 0.05 and < 1 - 1e-9)
                        {
                            compression = cosine;
                            anchorShift = -(Project(planeOrigin, face.Normal, 1) - Project(corners[0], face.Normal, 1))
                                * Project(face.Normal, H, 1);
                        }
                    }
                    double hatchPen = shaft != null ? shaftPatternPen
                        : showDraftingPatterns && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_WallsSurfacePattern,
                            false, viewportScale ?? viewScale, out double wallPatternPen) ? wallPatternPen : 0.1;
                    dashedSurfacePatterns.Add(points, new(surfacePattern.Grids, shaft, hatchPen,
                        patternColor == 0 ? null : new PdfColor((patternColor & 255) / 255d,
                            ((patternColor >> 8) & 255) / 255d, (patternColor >> 16) / 255d), compression, anchorShift));
                    if (overviewTerrainAmbient != null && categoryId == (int)BuiltInCategory.OST_Walls
                        && PlacedSiteElement(element) && document.GetElement(element.TypeId)?.RootClassIs("NewCurtainWallType") != true
                        && document.GetElement(surfaceMaterialId)?.SerializedMaterialTransparency is not > 0)
                    {
                        overviewTerrainAmbient.AddReceiver(points, null, AmbientVector(corners[0], 1), AmbientVector(face.Normal, 1),
                            sampleTerrainToSectionPlane: true);
                        if (Math.Abs(facing - 1) < 1e-9)
                        {
                            screenWallReceivers!.Add(points, depth);
                            // Remove each receiving wall from the caster set.
                            overviewWallCasters!.Remove(element.Id);
                        }
                    }
                }
                bool inclinedWallTop = (!cut || overviewSection && opaqueSection)
                    && categoryId == (int)BuiltInCategory.OST_Walls && face.PlaneSurface
                    && face.Normal[2] > 1e-9 && Project(face.Normal, D, 1) < -1e-9;
                // A building service keeps the outline of a flat face however steeply the view sees it: the faces beside it
                // are often edge-on, as around the sloped frame of a ceiling diffuser, so nothing else would draw it.
                bool steepServiceFace = face.PlaneSurface && IsBuildingService(categoryId)
                    && Project(face.Normal, D, 1) < -1e-9;
                bool outline = ductCap == null
                    && (facing > 0.5 || fineFace || inclinedWallTop || steepServiceFace
                        || dashedSurfacePatterns.ContainsKey(points));
                if (roundShaft) roundShaftFaces.Add(faces.Count);
                if (face.PlaneSurface && Project(face.Normal, D, 1) > 1e-9) turnedAwayFaces.Add(faces.Count);
                faces.Add((points, depth, outline));
                PdfColor? solidInk = structuralPatterns && sectionSurfacePatterns && face.PlaneSurface
                    && Project(face.Normal, D, 1) < 0 && (face.InnerLoops?.Count ?? 0) <= (face.InnerVertices?.Count ?? 0)
                    ? FillHatch.SolidMaterialPattern(document, face.RenderStyleId ?? face.NestedRenderStyleId, cut: false) : null;
                // A solid surface pattern wins over the flat shading colour of the Consistent Colors style.
                if (solidInk == null && consistentColors && (!face.PlaneSurface || Project(face.Normal, D, 1) < 0)
                    && (face.InnerLoops?.Count ?? 0) <= (face.InnerVertices?.Count ?? 0))
                    solidInk = FillHatch.ShadingColor(document, face.RenderStyleId ?? face.NestedRenderStyleId);
                if (solidInk is { } ink)
                    solidSurfaces.Add(points, ink);
                bool projectedSlabSide = shadeStructuralSlab && face.PlaneSurface && facing > 0.5
                    && Math.Abs(face.Normal[2]) <= 1e-6;
                bool projectedFixtureSide = ambientBlocker && (regularFineSection || fullSectionCallout)
                    && fineFixture && face.PlaneSurface && Math.Abs(facing - 1) < 1e-9;
                bool alignedUprightSide = ambientBlocker && face.PlaneSurface
                    && Project(face.Normal, D, 1) < -1 + 1e-9 && Math.Abs(face.Normal[2]) <= 1e-6;
                bool neutralCalloutSlab = detailCallout && !paintDetailCuts && alignedUprightSide
                    && categoryId == (int)BuiltInCategory.OST_Floors;
                bool projectedSectionSide = projectedSectionBody && alignedUprightSide;
                // Use each rail face's depth. A saved top rail keeps edge-on shadow casters.
                bool projectedCalloutRail = fullSectionCallout && alignedUprightSide && minDepth > viewPlaneDepth
                    && IsRailingCategory(categoryId);
                bool projectedCalloutInnerFinish = fullSectionCallout && alignedUprightSide && minDepth > viewPlaneDepth
                    && wallType?.SerializedBasicWallTypeFunction == 1 && wallFaceLayers is { Length: > 1 }
                    && wallFaceLayers[^1] is { RawFunction: 4 or 5, RawMaterialId: > 0 and int inwardFinish }
                    && face.RenderStyleId == inwardFinish;
                bool projectedFurnitureSide = regularFineSection && alignedUprightSide
                    && categoryId == (int)BuiltInCategory.OST_Furniture;
                bool projectedWallEnd = (fullSectionCallout || savedDetailCallout || regularFineSection)
                    && alignedUprightSide && minDepth > viewPlaneDepth
                    && wallType?.SerializedHostTypeLayers is { Length: > 1 } endWallLayers
                    && element.Location is { CurveType: "Line", Direction: { Length: 3 } calloutWallAxis }
                    && Math.Abs(Project(face.Normal, calloutWallAxis, 1)) >= 1 - 1e-9
                    && (face.RenderStyleId ?? face.NestedRenderStyleId) is > 0 and int calloutEndMaterial
                    && !endWallLayers.Any(layer => layer.RawMaterialId == calloutEndMaterial);
                double? sideGray = neutralCalloutSlab || projectedSectionSide || projectedCalloutRail || projectedFurnitureSide
                    || projectedWallEnd || projectedFixtureSide ? 253 / 255d : null;
                // Use the isolated Hidden Line glass tone as the base for the saved window subcategory.
                bool overviewGlass = overviewWindow && paneTransparency == 0 && face.PlaneSurface
                    && Project(face.Normal, D, 1) < -1e-9
                    && document.RawData.GraphicsStyles?.GetValueOrDefault(face.GeometryStyle).Category
                        == (int)BuiltInCategory.OST_WindowsGlassProjection;
                if (overviewGlass) sideGray = overviewGlassGray;
                const double neutralWallGray = 253 / 255d;
                bool shadeOverviewWall = overviewWallMaterial is int coreMaterialId
                    && face.RenderStyleId == coreMaterialId && face.PlaneSurface && minDepth > viewPlaneDepth
                    && Math.Abs(face.Normal[2]) <= 1e-6 && Project(face.Normal, D, 1) < -1e-9;
                if (shadeOverviewWall) sideGray = neutralWallGray;
                bool structuralWallProjection = structuralWallMaterial.HasValue && ambientBlocker
                    && face.RenderStyleId == structuralWallMaterial && Project(face.Normal, D, 1) < -1 + 1e-9
                    && minDepth > viewPlaneDepth;
                if (wallFaceLayers != null && face.PlaneSurface && outline && Math.Abs(facing - 1) < 1e-9
                    && face.RenderStyleId is > 0 and int wallFaceFinish
                    && wallFaceLayers.Any(layer => layer.RawFunction is 4 or 5 && layer.RawMaterialId == wallFaceFinish)
                    && document.GetElement(wallFaceFinish) is { HasShadingAppearance: true,
                        SerializedMaterialUsesRenderAppearance: false, SerializedMaterialTransparency: 0 } wallFinish
                    && wallFinish.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value is int wallColour
                        and >= 0 and <= 0xffffff)
                    sideGray = (0.2126 * (wallColour & 255) + 0.7152 * ((wallColour >> 8) & 255)
                        + 0.0722 * ((wallColour >> 16) & 255)) / 255;
                if (sideGray.HasValue) faceFills.Add(points, sideGray);
                double? terrainPaneGray = null;
                if (paneStyle is { } pane)
                {
                    double viewTransmission = pane.Transmission;
                    // Small transparency overrides blend in a regular section but cover the backing in a detail.
                    if (overridePane)
                        viewTransmission = revealsBacking || paneTransparency >= 22 ? paneTransparency / 100d : 0;
                    bool front = Project(face.Normal, D, 1) < 0;
                    bool terrainPane = terrainPaneReceivers != null && !overridePane
                        && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels;
                    double paneGray = overridePane ? 253 / 255d : pane.Gray;
                    double opacity = front ? 1 - viewTransmission : 0;
                    if (terrainPane && front)
                    {
                        // Hidden Line gives the pane its own tone in the absence of a view transparency override.
                        paneGray = (1 - pane.Transmission) * pane.Gray + pane.Transmission;
                        opacity = 1;
                        terrainPaneGray = paneGray;
                    }
                    (detailGlass ??= []).Add(points, (paneGray, opacity));
                    if (paneReceivers != null && !overridePane && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels
                        && Project(face.Normal, D, 1) < -1 + 1e-9)
                        paneReceivers.Add(points, depth);
                }
                if ((visibleEquipment || roundShaft && regularFineSection || shadeDoorFinish) && face.PlaneSurface
                    && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1) is { } faceMaterialElement)
                {
                    // shortcut: transparent equipment covers keep their edges until their appearance is composited.
                    if (seeThrough) faceFills.Add(points, null);
                    else if (faceMaterialElement.HasShadingAppearance
                        && (roundShaft || faceMaterialElement.SerializedMaterialUsesRenderAppearance == false)
                        && (!shadeDoorFinish || faceMaterialElement.SerializedMaterialTransparency == 0)
                        && faceMaterialElement.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value
                            is int colour and >= 0 and <= 0xffffff)
                        faceFills.Add(points, (0.2126 * (colour & 255) + 0.7152 * ((colour >> 8) & 255)
                            + 0.0722 * ((colour >> 16) & 255)) / 255);
                }
                // The electrical view retains the architectural faces for occlusion and draws their strokes in halftone.
                if (shadedElectricalView && IsShadedElectricalBackground(categoryId))
                    faceFills[points] = 1;
                else if (unassignedServiceMaterials?.Contains(categoryId) == true
                    && (roundServiceFront || face.PlaneSurface && Project(face.Normal, D, 1) < -1 + 1e-9)
                    && face.RenderStyleId is null or -1 && face.NestedRenderStyleId is null or -1
                    && face.PolyMeshStyle <= 0)
                    faceFills[points] = UnpaintedAmbientGrey;
                if (fineSection && IsStairBodyCategory(categoryId) && face.PlaneSurface
                    && Math.Abs(facing - 1) < 1e-9 && Math.Abs(minDepth - depth) < 1e-6
                    && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 })
                    stairMasks.Add(faces.Count - 1, points);
                if (fineSection && (IsRailingCategory(categoryId) || categoryId == (int)BuiltInCategory.OST_StairsRailingBaluster)
                    && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 })
                    railingMaskDepths.Add(faces.Count - 1, corners.Max(point => Project(point, D, 1)));
                if (siteSilhouettes != null)
                    siteModelMasks.Add((points, minDepth, corners.Max(point => Project(point, D, 1))));
                if (shadows != null && face.PlaneSurface && Math.Abs(facing - 1) < 1e-9)
                {
                    if (roundShaft && categoryId == (int)BuiltInCategory.OST_StructuralFoundation)
                        shadows.AddPlanarModelReceiver(points, face, corners, meshFacet: true);
                    else
                        shadows.AddReceiver(points, face, depth, roundShaft: roundShaft);
                }
                else if (!cut && shadows != null && Project(face.Normal, D, 1) < -1e-9
                    && (categoryId == (int)BuiltInCategory.OST_Walls && face.PlaneSurface
                        || categoryId == (int)BuiltInCategory.OST_StructuralFoundation && PlacedSiteElement(element)
                        && Math.Abs(face.Normal[2]) <= 1e-6 && meshMarker != 0
                        && (!face.CurvedSurface || cylinderPatch) && corners.All(corner =>
                            Math.Abs(Project(corner, face.Normal, 1) - Project(corners[0], face.Normal, 1)) < 1e-6)))
                    shadows.AddPlanarModelReceiver(points, face, corners,
                        meshFacet: categoryId == (int)BuiltInCategory.OST_StructuralFoundation);
                else if (!cut && shadows != null && isRoof && face.PlaneSurface
                    && face.Normal[2] > 1e-9 && Project(face.Normal, D, 1) < -1e-9
                    && face.InnerVertices is { Count: > 0 })
                    shadows.AddRoofReceiver(points, face, corners, element.Id);
                if (face.PlaneSurface) roofLayers?.Add((faces.Count - 1, face));
                bool projectedWallDraftingPattern = (!cut || overviewSection) && showSurfacePatterns && planeOrigin.Length == 3
                    && categoryId == (int)BuiltInCategory.OST_Walls && face.PlaneSurface
                    && minDepth >= viewPlaneDepth - 1e-6 && Project(face.Normal, D, 1) < 0
                    && (face.InnerLoops is not { Count: > 0 } || face.InnerVertices is { Count: > 0 });
                if (outline && (projectedWallDraftingPattern || showDraftingPatterns
                    && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 })
                    && face.RenderStyleId is int materialId
                    && document.RawData.MaterialPatterns?.TryGetValue(materialId, out var faceMaterial) == true
                    && faceMaterial.SurfacePatternColor == 0
                    && document.RawData.FillPatterns?.TryGetValue(faceMaterial.SurfacePatternId, out var pattern) == true
                    && pattern.Grids is [{ Target: 0, Orientation: 0, Segments.Length: 0, Offset: > 0 } grid]
                    && double.IsFinite(grid.Angle) && double.IsFinite(grid.OriginX) && double.IsFinite(grid.OriginY)
                    && double.IsFinite(grid.Offset))
                {
                    int patternCategory = categoryId switch
                    {
                        (int)BuiltInCategory.OST_Walls => (int)BuiltInCategory.OST_WallsSurfacePattern,
                        (int)BuiltInCategory.OST_Floors => (int)BuiltInCategory.OST_FloorsSurfacePattern,
                        (int)BuiltInCategory.OST_Roofs => (int)BuiltInCategory.OST_RoofsSurfacePattern,
                        (int)BuiltInCategory.OST_Ceilings => (int)BuiltInCategory.OST_CeilingsSurfacePattern,
                        _ => 0,
                    };
                    double width = fineSection && drawGround && !detailPath && patternCategory != 0
                        && PenWidths.TryGetWidth(document, patternCategory, false, viewportScale ?? viewScale, out double savedWidth)
                        ? savedWidth : 0.1;
                    surfacePatterns.Add(points, (grid, width));
                }
                if (outline && showSurfacePatterns && face.PlaneSurface
                    && categoryId == (int)BuiltInCategory.OST_Walls && Project(face.Normal, D, 1) < 0
                    && face.SurfaceRegions is { Count: > 0 }
                    && document.RawData.MaterialPatterns?.GetValueOrDefault(face.RenderStyleId ?? -1).SurfacePatternId is not > 0)
                {
                    foreach (var region in face.SurfaceRegions)
                    {
                        if (document.RawData.MaterialPatterns?.GetValueOrDefault(region.MaterialId) is not { SurfacePatternColor: 0 } paint
                            || document.RawData.FillPatterns?.GetValueOrDefault(paint.SurfacePatternId).Grids
                                is not [{ Target: 0, Orientation: 0, Segments.Length: 0, Offset: > 0 } paintGrid])
                            continue;
                        var outer = ProjectRing(region.Outer);
                        if (outer.Count < 3 || Math.Abs(PlanPrinter.SignedArea(outer)) <= 1e-6) continue;
                        var regionHoles = region.Holes.Select(ProjectRing).Where(ring => ring.Count >= 3).ToList();
                        regionHatches ??= [];
                        if (!regionHatches.TryGetValue(points, out var hatches)) regionHatches.Add(points, hatches = []);
                        hatches.Add(new(paintGrid, outer, regionHoles));
                    }
                }
                bool glazedFace = outline && Project(face.Normal, D, 1) < 0
                    && categoryId is ((int)BuiltInCategory.OST_CurtainWallPanels or
                        (int)BuiltInCategory.OST_Windows or (int)BuiltInCategory.OST_Doors)
                    && HasGlazingPattern(face);
                glazing?.Add(document, points, minDepth, corners.Max(point => Project(point, D, 1)),
                    face.RenderStyleId ?? face.NestedRenderStyleId, glazedFace && !overridePane,
                    coversBacking: regularFineSection && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels);
                if (fullCalloutPanes && categoryId == (int)BuiltInCategory.OST_CurtainWallPanels
                    && PlacedSiteElement(element) && paneTransparency == 0 && face.PlaneSurface
                    && Project(face.Normal, D, 1) < -1 + 1e-9 && glazing?.IsPane(points) == true)
                    paneReceivers!.Add(points, depth);
                if (screenPane && face.PlaneSurface && Math.Abs(facing - 1) < 1e-9 && glazing?.IsPane(points) == true)
                    screenPaneOwners!.Add(element.Id);
                PdfColor? wallPatternInk = shadedWallPatterns && outline && categoryId == (int)BuiltInCategory.OST_Walls
                    && face.PlaneSurface && Project(face.Normal, D, 1) < -1 + 1e-9
                    && face.ModelPattern is { } placement
                    && document.RawData.MaterialPatterns?.GetValueOrDefault(face.RenderStyleId ?? -1).SurfacePatternId
                        == placement.PatternId
                    ? EngineeringHalftone(placement.Color) : null;
                if ((wallPatternInk != null || showSurfacePatterns && (isRoof || glazedFace) && window == null)
                    && planeOrigin.Length == 3
                    && (face.InnerLoops is not { Count: > 0 } || face.InnerVertices is { Count: > 0 })
                    && face.InnerVertices?.All(hole => hole.Count >= 3
                        && hole.All(point => point.Length == 3 && point.All(double.IsFinite))) != false)
                {
                    (double X, double Y) InView(double[] p) => (Project(p, H), Project(p, V));
                    IReadOnlyList<FillHatch.ModelGrid>? hatchGrids = isRoof || wallPatternInk != null
                        ? FillHatch.ProjectModelGrid(document, face, InView) is { } modelGrid ? [modelGrid] : null
                        : FillHatch.ProjectDashedModelGrids(document, face, InView);
                    if (hatchGrids != null)
                        modelHatches.Add(points, new ModelHatch(hatchGrids, ProjectOpenings(face).ToList(), wallPatternInk,
                            glazedFace ? fillPatternWidth : 0.1));
                }
                // A saved opening is both a paint hole and a source of projection edges.
                var bodyOpenings = (overviewFurnitureMesh || projectWhole) && PlacedSiteElement(element) && outline
                    && face.PlaneSurface && face.InnerVertices is { Count: > 0 } bodyHoles
                    ? ProjectOpeningEdges(bodyHoles, wallProfile: false, clipAtNearPlane: !projectWhole).ToList() : null;
                var wallOpeningEdges = patternedOverviewElevation && categoryId == (int)BuiltInCategory.OST_Walls
                    && PlacedSiteElement(element) && outline && face.PlaneSurface && Project(face.Normal, D, 1) < -1e-9
                    && face.InnerVertices is { Count: > 0 } wallHoles
                    ? ProjectOpeningEdges(wallHoles, wallProfile: true) : null;
                if (bodyOpenings is { Count: > 0 })
                    paintOpenings.Add(points, bodyOpenings.Select(opening => opening.Points).ToList());
                bool hasPaintOpenings = face.PlaneSurface && face.InnerVertices is { Count: > 0 }
                    && (categoryId is (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_StructuralFraming
                        || !cut && isInsert);
                if (hasPaintOpenings)
                {
                    var openings = ProjectOpenings(face).ToList();
                    if (openings.Count > 0) paintOpenings.Add(points, openings);
                }
                if (curtainOpenings is { Count: > 0 } && face.PlaneSurface && Math.Abs(facing - 1) < 1e-9
                    && (face.RenderStyleId ?? face.NestedRenderStyleId) is not > 0
                    && face.InnerLoops is not { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
                    && IsProjectedRectangle(points))
                {
                    // Clear the fallback only over the saved panes, leaving unresolved cells covered.
                    var openings = curtainOpenings.Where(ring => ring.All(point =>
                        PointInPolygon(point.X, point.Y, points) || DistToPolygon(point.X, point.Y, points) < 1e-6)).ToList();
                    if (openings.Count > 0) paintOpenings.Add(points, openings);
                }
                var faceOpenings = paintOpenings.GetValueOrDefault(points);
                if (terrainPaneGray is double receiverGray)
                    terrainPaneReceivers!.Add(points, (AmbientVector(corners[0], 1), AmbientVector(face.Normal, 1), receiverGray));
                if (overviewGlass)
                {
                    overviewGlassPanes!.Add(points);
                    overviewTerrainAmbient!.AddReceiver(points, faceOpenings,
                        AmbientVector(corners[0], 1), AmbientVector(face.Normal, 1),
                        overviewGlassGray, sampleTerrainToSectionPlane: true);
                }
                if (shadeOverviewWall)
                {
                    overviewTerrainAmbient!.AddReceiver(points, faceOpenings,
                        AmbientVector(corners[0], 1), AmbientVector(face.Normal, 1), neutralWallGray,
                        sampleTerrainToSectionPlane: true, extendToneAtBoundary: true);
                    if (facing < 1 - 1e-9)
                        obliqueWallReceivers!.Add(points, depth);
                }
                if (!regularPaneOverride && detailGlass?.GetValueOrDefault(points).Opacity is > 0)
                    ambient?.AddGlazing(points, faceOpenings, corners.Max(point => Project(point, D, 1)));
                double? authoredDoorGray = shadeDoorFinish ? faceFills.GetValueOrDefault(points) : null;
                bool doorTerrain = authoredDoorGray.HasValue && regularFineSection && alignedUprightSide
                    && minDepth > viewPlaneDepth;
                if (ambientBlocker && (face.PlaneSurface || furnitureCylinderFacet) && !glazedFace && !neutralCalloutSlab
                    && (!shadeDoorFinish || !faceFills.ContainsKey(points) || doorTerrain))
                {
                    if (furnitureCylinder is { } cylinder)
                        furnitureAmbientSurfaces?.Add(points, cylinder);
                    if (screenWallReceivers != null && categoryId == (int)BuiltInCategory.OST_Walls
                        && sideGray == null && Project(face.Normal, D, 1) < -1 + 1e-9)
                        screenWallReceivers.Add(points, depth);
                    if (projectedCalloutInnerFinish) projectedFinishReceivers?.Add(points, depth);
                    bool exposedFinish = exposedWallFinish is int finishMaterial
                        && face.RenderStyleId == finishMaterial && Math.Abs(facing - 1) < 1e-9;
                    bool patternedExteriorFinish = wallFaceLayers is { Length: > 1 }
                        && wallFaceLayers[0] is { RawFunction: 4 or 5, RawMaterialId: > 0 and int exteriorSurface }
                        && face.RenderStyleId == exteriorSurface && Math.Abs(facing - 1) < 1e-9
                        && surfacePatterns.ContainsKey(points);
                    bool projectedFinishShadows = patternedWallReceivers != null && patternedExteriorFinish;
                    if (projectedFinishShadows)
                    {
                        patternedWallReceivers!.Add(points, depth);
                        // Isolated patterned finishes print with the neutral Hidden Line base.
                        const double neutralFinishGray = 253 / 255d;
                        if (faceFills.TryAdd(points, neutralFinishGray)) sideGray = neutralFinishGray;
                    }
                    bool joinedWallEndFinish = structuralWallMaterial is int coreMaterial && alignedUprightSide
                        && face.RenderStyleId is > 0 and int endFinish && endFinish != coreMaterial
                        && HasJoinedWallEndFinish(document, element, face.Normal, endFinish);
                    bool exposedCalloutCore = calloutWallCore is int coreId && face.RenderStyleId == coreId
                        && Math.Abs(face.Normal[2]) <= 1e-6 && minDepth > viewPlaneDepth;
                    bool belowWallBase = exposedCalloutCore && calloutWallBaseY is double calloutBase
                        && points.All(point => point.Y <= calloutBase + 1e-6);
                    if (belowBaseWallFaces != null && exposedCalloutCore && ambientNormal.Z < -1e-5f
                        && calloutWallBaseY is double foundationDatum)
                    {
                        if (belowWallBase)
                            belowBaseWallFaces.Add(points, points);
                        else if (points.Any(point => point.Y < foundationDatum - 1e-6))
                        {
                            // Sample the foundation separately from the part receiving direct light above the level.
                            var foundation = ClipHalfPlane(points, point => point.Y <= foundationDatum,
                                point => foundationDatum - point.Y);
                            belowBaseWallFaces.Add(points, foundation);
                            ambient!.AddReceiver(foundation, faceOpenings, ambientOrigin, ambientNormal,
                                ignoreEdgeOnHits: true, sampleTerrainToSectionPlane: true,
                                binaryTerrainVisibility: alignedUprightSide);
                        }
                    }
                    bool interiorWallProjection = regularFineSection && wallType?.SerializedBasicWallTypeFunction == 0
                        && Math.Abs(facing - 1) < 1e-9 && Math.Abs(face.Normal[2]) <= 1e-6;
                    bool projectedRiser = shadeStair && !stairIntersectsCut && Math.Abs(face.Normal[2]) <= 1e-6
                        && minDepth > viewPlaneDepth;
                    ambient!.AddReceiver(points, faceOpenings, ambientOrigin, ambientNormal, authoredDoorGray ?? sideGray ?? 1,
                        orientDirectLight: paintDetailCuts
                            && (categoryId == (int)BuiltInCategory.OST_Walls && !belowWallBase || projectedRiser),
                        ignoreStairExitHits: IsStairBodyCategory(categoryId),
                        // An edge-on blocker has no surface in the projected view.
                        ignoreEdgeOnHits: belowWallBase || projectedSectionSide || projectedFurnitureSide || projectedWallEnd
                            || joinedWallEndFinish || Math.Abs(face.Normal[2]) <= 1e-6
                            && (stairIntersectsCut || Math.Abs(facing - 1) < 1e-9
                                && (interiorFinish is int inside && face.RenderStyleId == inside
                                    || exteriorFinish is int outside && face.RenderStyleId == outside)),
                        distanceFalloff: exposedFinish,
                        visibleEdgeOccludersOnly: patternedExteriorFinish || exposedCalloutCore || projectedCalloutInnerFinish,
                        attachedRoofIds: exposedFinish ? element.SerializedWallTopAttachmentTargets : null,
                        excludeSamplesBehindCut: paintDetailCuts && categoryId == (int)BuiltInCategory.OST_Floors
                            && Math.Abs(face.Normal[2]) <= 1e-6,
                        exteriorWall: structuralWallProjection && structuralWallBaseY is double exteriorBase
                            ? (exteriorBase, (float)viewPlaneDepth) : null,
                        structuralWallLight: structuralWallProjection
                            ? document.RawData.ViewAmbientLight?.GetValueOrDefault(planeView!.Id) : null,
                        sampleToSectionPlane: projectedSlabSide || regularFineSection && projectedFixtureSide,
                        sampleTerrainToSectionPlane: belowWallBase || projectedFinishShadows || joinedWallEndFinish
                            || interiorWallProjection || structuralWallProjection || projectedWallEnd || doorTerrain
                            || projectedFixtureSide || projectedCalloutRail || projectedCalloutInnerFinish,
                        extendToneAtBoundary: structuralWallProjection,
                        projectedFinishShadows: projectedFinishShadows,
                        binaryTerrainVisibility: belowWallBase && alignedUprightSide
                            || interiorWallProjection || structuralWallProjection || doorTerrain || projectedCalloutInnerFinish,
                        terrainLightingOnly: doorTerrain, sampleProjectedSectionLight: projectedCalloutRail,
                        keepToneBeforeSectionOpening: projectedCalloutInnerFinish,
                        visibleProjectedCastersOnly: (savedDetailCallout || regularFineSection) && projectedWallEnd
                            || regularFineUprightMullion && projectedSectionSide);
                }
                else if (regularFineSection && face.PlaneSurface && ambient != null
                    && glazing?.AmbientBackgroundGray(points) is double glazedBackground)
                    ambient.AddReceiver(points, faceOpenings, AmbientVector(corners[0], 1), AmbientVector(face.Normal, 1),
                        glazedBackground);
                shadows?.AddModelOccluder(points, face.Normal, corners[0], depth, faceOpenings);
                terrainOutlines?.AddModelOccluder(points, face.Normal, corners[0], depth, faceOpenings);
                plantingOutlines?.AddModelOccluder(points, face.Normal, corners[0], depth, faceOpenings);
                if (!cut || sectionTerrainCrop.HasValue && categoryId == (int)BuiltInCategory.OST_Walls
                    || categoryId is (int)BuiltInCategory.OST_BuildingPad or (int)BuiltInCategory.OST_StructuralFoundation)
                    terrainOcclusion?.AddTarget(points, face, corners);
                faceOpenings ??= (isRoof || preciseGroupDepth || solidInk.HasValue)
                    && face.InnerVertices is { Count: > 0 } holes
                    ? holes.Where(hole => hole.Count >= 3).Select(hole => hole.Select(p => (
                        (p[0] * H[0] + p[1] * H[1] + p[2] * H[2]) * FeetToMillimetres,
                        (p[0] * V[0] + p[1] * V[1] + p[2] * V[2]) * FeetToMillimetres)).ToList()).ToList()
                    : null;
                if (faceOpenings != null && solidInk.HasValue)
                    paintOpenings.TryAdd(points, faceOpenings);
                if (!seeThrough)
                {
                    billboardFills?.AddCover(points, face.Normal, corners[0], depth, faceOpenings);
                    sectionSiteFills?.AddCover(points, face.Normal, corners[0], depth, faceOpenings);
                }
                if (wallPaintVisibility != null && face.PlaneSurface && facing > 1e-9
                    && (isRoof || categoryId == (int)BuiltInCategory.OST_Walls)
                    && PlacedSiteElement(element)
                    && (face.InnerLoops?.Count ?? 0) <= (face.InnerVertices?.Count ?? 0))
                {
                    double? transparency = document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency;
                    bool roofCover = isRoof && face.Normal[2] > 1e-9 && transparency is not > 0
                        && (!sectionRoofPaint || modelHatches.ContainsKey(points));
                    if (roofCover || categoryId == (int)BuiltInCategory.OST_Walls
                        && face.Normal[2] >= -1e-9 && transparency == 0)
                        wallPaintVisibility.Add(points, face, corners, depth, faces.Count - 1, faceOpenings,
                            oblique: roofCover || Math.Abs(facing - 1) > 1e-9, roofCover: roofCover);
                }
                PlanarOcclusion? occludingPlane = null;
                bool isWindowFrame = hasWindowFrame && IsWindowFrameFace(face);
                bool verifiedDetailPlane = paintDetailCuts
                    && (IsStairBodyCategory(categoryId)
                        || categoryId is ((int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Floors))
                    && corners.All(corner => Math.Abs(Project(corner, face.Normal, 1)
                        - Project(corners[0], face.Normal, 1)) < 1e-6);
                bool exactStairProjectionDepth = overviewSection && face.PlaneSurface
                    && (IsStairBodyCategory(categoryId) || categoryId == (int)BuiltInCategory.OST_Walls);
                bool transverseHostWallFace = (drawTerrainCut
                        || opaqueFineSection && (paintDetailCuts || detailCallout && viewScale < 100))
                    && categoryId == (int)BuiltInCategory.OST_Walls && face.PlaneSurface
                    && element.Location is { CurveType: "Line", Direction.Length: 3 } wallAxis
                    && Math.Abs(Project(face.Normal, wallAxis.Direction!, 1)) >= 1 - 1e-9;
                if (isRoof || verifiedDetailPlane || exactStairProjectionDepth || isWindowFrame || transverseHostWallFace
                    || face.PlaneSurface && (preciseGroupDepth || hasPaintOpenings || faceOpenings != null || roofInsert))
                {
                    var normal = face.Normal;
                    double nd = normal[0] * D[0] + normal[1] * D[1] + normal[2] * D[2];
                    if (Math.Abs(nd) > 1e-10)
                    {
                        var corner = corners[0];
                        var windowFrameOpenings = isWindowFrame
                            ? face.InnerVertices!.Where(hole => hole.Count >= 3)
                                .Select(hole => hole.Select(p => (Project(p, H), Project(p, V))).ToList()).ToList()
                            : null;
                        if (overviewWindow && paneTransparency == 0 && windowFrameOpenings is { Count: > 0 })
                            paintOpenings.TryAdd(points, windowFrameOpenings);
                        occludingPlane = new PlanarOcclusion(
                            -(normal[0] * H[0] + normal[1] * H[1] + normal[2] * H[2]) / nd,
                            -(normal[0] * V[0] + normal[1] * V[1] + normal[2] * V[2]) / nd,
                            (normal[0] * corner[0] + normal[1] * corner[1] + normal[2] * corner[2]) / nd,
                            faceOpenings, seeThrough, exactStairProjectionDepth, windowFrameOpenings, transverseHostWallFace);
                    }
                }
                if (maxElevationTubeDiameter > 0 && meshMarker != 0 && element.SerializedBaseRailingSymbolId.HasValue)
                    elevationTubeOccluders[(element.Id, face)] = faceOccluders.Count;
                var faceDepth = FaceDepth.Of(corners, H, V, D);
                faceOccluders.Add((minDepth, element.Id, hostId, categoryId, occludingPlane, faceDepth,
                    !face.PlaneSurface && meshMarker != 0,
                    document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency is > 0, revealsBacking));
                // A warped facet covers at its local depth. Its nearest corner can lie well in front of
                // a visible edge beside the rest of the facet.
                if (ruledFurniture && faceDepth == null && points.Count == corners.Count
                    && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 })
                {
                    var triangles = new List<OcclusionFacet>();
                    var loop = Enumerable.Range(0, points.Count).ToArray();
                    foreach (var (a, b, c) in Geometry.Meshing.GeTess.TriangulateProfile(points, [loop], [true]))
                        if (FaceDepth.Of([corners[a], corners[b], corners[c]], H, V, D) is { } triangleDepth)
                            triangles.Add(new OcclusionFacet([points[a], points[b], points[c]], triangleDepth));
                    if (triangles.Count > 0) (ruledCovers ??= []).Add(faces.Count - 1, triangles);
                }
                if (meshCovers != null && face.PlaneSurface && !seeThrough && !glazedFace
                    && faceOpenings is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 }
                    && face.InnerVertices is not { Count: > 0 })
                {
                    double farDepth = corners.Max(point => Project(point, D, 1));
                    meshCovers.Add((points, farDepth, element.Id));
                    if (furnitureCovers != null && categoryId == (int)BuiltInCategory.OST_Furniture
                        && !element.IsDiscovered && document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                            ?.SerializedMaterialTransparency is not > 0)
                        furnitureCovers.Add(faces.Count - 1, farDepth);
                }
                // A shaded electrical view shows its services through the architectural context.
                if (spanOccluders != null && face.PlaneSurface && !element.IsDiscovered
                    && !(shadedElectricalView && IsShadedElectricalBackground(categoryId))
                    && (face.InnerLoops is not { Count: > 0 } loops || patternedOverviewElevation
                        && Math.Max(face.InnerVertices?.Count ?? 0, faceOpenings?.Count ?? 0) >= loops.Count)
                    && (patternedOverviewElevation || face.InnerVertices is not { Count: > 0 } && faceOpenings is not { Count: > 0 })
                    && ((face.RenderStyleId ?? face.NestedRenderStyleId) is not (> 0 and int spanMaskMaterial)
                        || document.GetElement(spanMaskMaterial)?.SerializedMaterialTransparency is not > 0))
                {
                    bool viewAlignedSlabSide = categoryId == (int)BuiltInCategory.OST_Floors
                        && Math.Abs(face.Normal[2]) < 1e-6 && Project(face.Normal, D, 1) < -1 + 1e-9;
                    spanOccluders.Add((points, corners.Max(point => Project(point, D, 1)), viewAlignedSlabSide));
                    if (spanOpenings != null)
                    {
                        var openings = faceOpenings;
                        if (face.InnerVertices is { Count: > 0 } inner)
                            openings = [.. openings ?? [], .. inner.Where(ring => ring.Count >= 3)
                                .Select(ring => ring.Select(p => (Project(p, H), Project(p, V))).ToList())];
                        if (openings is { Count: > 0 }) spanOpenings.Add(points, openings);
                    }
                }
                if (detailWallOccluders != null && categoryId == (int)BuiltInCategory.OST_Walls && !seeThrough
                    && Math.Abs(depth - minDepth) < 1e-6 && faceOpenings is not { Count: > 0 }
                    && face.InnerLoops is not { Count: > 0 } && face.InnerVertices is not { Count: > 0 })
                    detailWallOccluders.Add((points, minDepth));
                bool[]? farRoofOutline = null;
                if (!outline && overviewSection && opaqueSection && isRoof && face.PlaneSurface
                    && face.Normal[2] > 1e-9 && Project(face.Normal, D, 1) < -1e-9 && openFarCut is double farRoofDepth)
                {
                    // A front roof slope can end in a visible silhouette at the far plane even with the cut open.
                    // Only take its clipped edge, keeping the ordinary surface and crop edges unoutlined.
                    farRoofOutline = corners.Select((point, i) => !incomingEdges![i]
                        && Math.Abs(Project(point, D, 1) - farRoofDepth) <= 1e-6
                        && Math.Abs(Project(corners[(i + corners.Count - 1) % corners.Count], D, 1) - farRoofDepth) <= 1e-6)
                        .ToArray();
                }
                double slopeFacing = roofSlopes == null ? 0 : Project(face.Normal, D, 1);
                bool ridgeSlope = !outline && face.PlaneSurface && face.Normal[2] > 1e-9 && Math.Abs(slopeFacing) > 1e-9;
                bool inkFace = outline || farRoofOutline?.Contains(true) == true;
                if (inkFace || ridgeSlope)
                {
                    if (roofInsert) roofInsertFaces.Add(faces.Count - 1);
                    if (sectionTerrainCrop.HasValue && categoryId == (int)BuiltInCategory.OST_Walls
                        && element.TypeId > 0 && PlacedSiteElement(element) && face.PlaneSurface
                        && Math.Abs(Project(face.Normal, D, 1) + 1) < 1e-9
                        && faceOpenings is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 }
                        && face.InnerVertices is not { Count: > 0 }
                        && (face.RenderStyleId ?? face.NestedRenderStyleId) is > 0 and int wallFaceMaterial
                        && document.GetElement(wallFaceMaterial)?.SerializedMaterialTransparency is not > 0
                        && corners.All(point => Math.Abs(Project(point, D, 1) - minDepth) < 1e-6))
                        sectionWallFaces.Add(faces.Count - 1, (element.TypeId, wallFaceMaterial, minDepth));
                    // The plane of the face for edge sharing: a triangulation diagonal is the edge of two
                    // coplanar faces, a crease or silhouette the edge of two different planes.
                    double nx = face.Normal[0], ny = face.Normal[1], nz = face.Normal[2];
                    double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (length > 1e-12) { nx /= length; ny /= length; nz /= length; }
                    var corner = corners[0];
                    bool[]? inkedEdges = farRoofOutline ?? incomingEdges;
                    if (cutRoofOpeningFace && chords is { Count: > 0 } && farRoofOutline == null)
                    {
                        // The hole-aware chords already supply the cut edge of this face.
                        inkedEdges = corners.Select((point, i) => (incomingEdges?[i] ?? true)
                            && (Math.Abs(Project(point, D, 1) - viewPlaneDepth) > 1e-6
                                || Math.Abs(Project(corners[(i + corners.Count - 1) % corners.Count], D, 1)
                                    - viewPlaneDepth) > 1e-6)).ToArray();
                    }
                    var projectedFace = new ProjectionFace(points, corners, depth,
                        (long)Math.Round(nx * 1000), (long)Math.Round(ny * 1000), (long)Math.Round(nz * 1000),
                        (long)Math.Round((nx * corner[0] + ny * corner[1] + nz * corner[2]) * 2.0),
                        faces.Count - 1, element.CategoryId ?? 0, inkedEdges)
                    {
                        Surface = surface,
                        PenStyleId = categoryId == (int)BuiltInCategory.OST_StructuralFraming
                            && document.RawData.GraphicsStylePens?.GetValueOrDefault(face.GeometryStyle)
                                is { GStyleType: 1 } faceStyle && faceStyle.CategoryId != categoryId ? face.GeometryStyle : 0,
                        FineFixtureCylinder = fineFixtureCylinder,
                        Curved = !face.PlaneSurface,
                        RuledFurniture = ruledFurniture,
                        WholeSolid = wholeServiceMesh,
                        WindowFrame = hasWindowFrame ? isWindowFrame : null,
                    };
                    if (furnitureFillets && surface is { Radius: > 0 })
                        furnitureFilletFacets.Add(projectedFace.FaceIndex);
                    if (inkFace)
                    {
                        if (calloutWallFaces != null && categoryId == (int)BuiltInCategory.OST_Walls
                            && face.PlaneSurface && !faceOccluders[^1].Transparent
                            && Math.Abs(Project(face.Normal, D, 1) + 1) < 1e-9
                            && corners.All(point => Math.Abs(Project(point, D, 1) - minDepth) < 1e-6))
                            calloutWallFaces.Add(projectedFace.FaceIndex, projectedFace);
                        edgeFaces.Add(projectedFace);
                        if ((wallOpeningEdges ?? bodyOpenings) is { } openingEdges)
                            foreach (var (ring, opening, incoming) in openingEdges)
                                edgeFaces.Add(projectedFace with
                                {
                                    Ring = ring, Points = opening, IncomingEdges = incoming,
                                    WallOpening = wallOpeningEdges != null,
                                });
                    }
                    if (ridgeSlope) roofSlopes!.Add(new(projectedFace with { IncomingEdges = incomingEdges }, slopeFacing));
                    if (railBoundary != null)
                    {
                        for (int i = 0; i < railBoundary.Count; i++)
                        {
                            var (x1, y1) = railBoundary[i];
                            var (x2, y2) = railBoundary[(i + 1) % railBoundary.Count];
                            if (sectionCrop is { } railCrop && !ClipSegment(x1, y1, x2, y2,
                                railCrop.X0, railCrop.Y0, railCrop.X1, railCrop.Y1, out x1, out y1, out x2, out y2)) continue;
                            var key = ProjectedEdgeKey(x1, y1, x2, y2);
                            if (key.Ax == key.Bx && key.Ay == key.By) continue;
                            topRailEdges.Add(new CollectedEdge(x1, y1, x2, y2, depth, depth,
                                faces.Count - 1, -1, 0, 0, 0, 0, false, element.CategoryId ?? 0)
                            {
                                EdgeDepth = faceDepth,
                            });
                        }
                    }
                }
            }
            foreach (var outline in FacetOutline(bentRailFacets, categoryId))
            {
                var (x1, y1, x2, y2) = (outline.X1, outline.Y1, outline.X2, outline.Y2);
                if (sectionCrop is { } bentCrop && !ClipSegment(x1, y1, x2, y2,
                    bentCrop.X0, bentCrop.Y0, bentCrop.X1, bentCrop.Y1, out x1, out y1, out x2, out y2)) continue;
                topRailEdges.Add(outline with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 });
            }
            if (facetChords.Count > 0) AddRoundCuts(roundCuts, document, geometry, facetChords, H, V, D);
            if (structuralPatterns && rawChords.Count > firstChord
                && (geometry.Faces[0].RenderStyleId ?? geometry.Faces[0].NestedRenderStyleId) is > 0 and int cutMaterial
                && FillHatch.SolidMaterialPattern(document, cutMaterial, cut: true) is { } cutInk
                && geometry.Faces.All(face => (face.RenderStyleId ?? face.NestedRenderStyleId) == cutMaterial
                    && !face.CurvedSurface && (face.InnerLoops?.Count ?? 0) <= (face.InnerVertices?.Count ?? 0)))
            {
                var rings = ClosedSectionRings(geometry.Faces, planeOrigin, D, H, V,
                    requireClosed: true, includeFaceOpenings: true).ToList();
                if (rings.Count > 0) solidCuts.Add((cutInk, rings));
            }
            // A coarse view draws a wall's cut with the fill its type names for coarse scale.
            if (cut && viewDetail == 1 && categoryId == (int)BuiltInCategory.OST_Walls && rawChords.Count > firstChord
                && document.GetElement(element.TypeId)?.SerializedHostTypeCoarseFill is { } coarseFill
                && FillHatch.SolidFill(document, coarseFill.PatternId, coarseFill.Color) is { } coarseInk
                && (wallCutRings ?? ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V)) is { Count: > 0 } coarseRings)
                solidCuts.Add((coarseInk, coarseRings));
            bool capStair = opaqueFineSection && categoryId == (int)BuiltInCategory.OST_Stairs;
            bool cappedStair = false;
            if (capStair && cutFaces != null && geometry.BrepSolids is { Count: > 0 } stairSolidsToCap)
            {
                // A cut tread or riser masks the projection behind it. Trace each solid separately
                // so adjoining parts cannot leave branches in the cut profile.
                foreach (var solid in stairSolidsToCap)
                {
                    if (!solid.IsClosed || solid.FaceIndices.Count < 4
                        || solid.FaceIndices.Any(index => (uint)index >= (uint)geometry.Faces.Count))
                        continue;
                    var solidFaces = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
                    if (ClosedSectionWithOpenings(solidFaces, planeOrigin, D, H, V) is { } caps)
                    {
                        cutFaces.AddRange(caps);
                        cappedStair = true;
                        hasClosedStairCut = true;
                    }
                }
            }
            if ((opaqueFineSection || fineOverviewSection) && !isDetail && layerHatches != null && rawChords.Count > firstChord
                && categoryId == (int)BuiltInCategory.OST_Stairs && planeView?.ViewOrigin is { Length: 3 } stairViewOrigin
                && (geometry.Faces[0].RenderStyleId ?? geometry.Faces[0].NestedRenderStyleId) is > 0 and int stairMaterial
                && geometry.Faces.All(face => (face.RenderStyleId ?? face.NestedRenderStyleId) == stairMaterial
                    && !face.CurvedSurface && face.OuterVertices is { Count: >= 3 }))
            {
                var stairCut = ClosedSectionRings(geometry.Faces, planeOrigin, D, H, V, requireClosed: true).ToList();
                if (!HasNestedSectionRings(stairCut))
                {
                    if (regularFineSection && !cappedStair && geometry.BrepSolids is { Count: > 0 } stairSolids
                        && stairSolids.All(solid => solid.IsClosed))
                        modelSectionMasks?.AddRange(stairCut);
                    foreach (var ring in stairCut)
                        DetailAnnotations.AddMaterialCutHatch(layerHatches, document, stairMaterial, ring, H, V,
                            stairViewOrigin, fineOverviewSection ? fillPatternWidth : null, halftone: halftoneCutPatterns);
                }
            }
            // A Coarse view replaces the layers of a compound host with its coarse fill. A footing without layers keeps
            // the cut pattern of its material at every detail level.
            if ((paintDetailCuts || unshadedCutSection && categoryId == (int)BuiltInCategory.OST_Floors)
                && (viewDetail is 2 or 3 || categoryId == (int)BuiltInCategory.OST_StructuralFoundation
                    && document.GetElement(element.TypeId)?.SerializedHostTypeLayers is null or { Length: 0 })
                && layerHatches != null && rawChords.Count > firstChord
                && planeView?.ViewOrigin is { Length: 3 } detailCutOrigin
                && categoryId is (int)BuiltInCategory.OST_Floors or (int)BuiltInCategory.OST_EdgeSlab
                    or (int)BuiltInCategory.OST_StructuralFraming or (int)BuiltInCategory.OST_StructuralFoundation)
            {
                // A slab's layer supplies its cut material. Swept edges, beams and foundations carry it on their faces.
                int? materialId = categoryId == (int)BuiltInCategory.OST_Floors
                    ? document.GetElement(element.TypeId)?.SerializedHostTypeLayers is [{ RawMaterialId: > 0 } layer]
                        ? layer.RawMaterialId : null
                    : geometry.Faces[0].RenderStyleId ?? geometry.Faces[0].NestedRenderStyleId;
                if (materialId is > 0 and int id
                    && geometry.Faces.All(face => (face.RenderStyleId ?? face.NestedRenderStyleId) == id)
                    && DetailAnnotations.CutGrids(document, id) is { } detailGrids
                    && ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V, allowUncutCurvedPatches: true)
                        is { } detailRings)
                {
                    int rgb = document.RawData.MaterialCutPatternColors?.GetValueOrDefault(id) ?? 0;
                    if (rgb is < 0 or > 0xffffff) rgb = 0;
                    PdfColor? color = halftoneCutPatterns
                        && categoryId == (int)BuiltInCategory.OST_Floors
                        ? EngineeringHalftone(rgb)
                        : rgb != 0 ? new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb >> 16) / 255d) : null;
                    foreach (var ring in detailRings)
                        layerHatches.Add(new(ring, detailGrids, Project(detailCutOrigin, H), Project(detailCutOrigin, V),
                            PenWidth: 0.18, Color: color));
                    if (categoryId != (int)BuiltInCategory.OST_Floors)
                        terrainSectionMasks.AddRange(detailRings);
                }
            }
            if (roofCutRings != null && layerBoundaries != null && roofSectionCrop is { } roofCrop && roofStack != null)
            {
                int prior = layerBoundaries.Count;
                // The drafting patterns of a detail print with the 0.18 mm pen, as the reference does.
                double? roofHatchPen = isDetail ? 0.18 : null;
                if (roofType?.SerializedVariableLayerIndex is not int variableLayer
                    || !AddTaperedRoofLayers(layerBoundaries, roofCutRings, roofStack, variableLayer, H, V, roofCrop,
                        document, layerHatches, planeView?.ViewOrigin, roofHatchPen, halftoneCutPatterns))
                    AddRoofLayers(layerBoundaries, rawChords.Skip(firstChord), roofCutRings, roofStack, H, V, D, roofCrop,
                        document, layerHatches, planeView?.ViewOrigin, element.Id, splitRoofCut, roofHatchPen,
                        halftoneCutPatterns);
                if (layerBoundaries.Count > prior)
                {
                    modelSectionMasks?.AddRange(roofCutRings);
                    if (joinSectionCores && geometry.BrepSolids is [{ IsClosed: true } jointRoof]
                        && jointRoof.FaceIndices.Count == geometry.Faces.Count)
                        jointRings!.TryAdd(element.Id, roofCutRings);
                }
            }
            bool overviewWallCut = fineOverviewSection && categoryId == (int)BuiltInCategory.OST_Walls;
            if (layerHatches != null && (!cut || sectionCrop != null || overviewWallCut) && rawChords.Count > firstChord
                && planeView?.ViewOrigin is { Length: 3 } viewOrigin)
            {
                if (overviewWallCut || !isDetail && opaqueFineSection && categoryId == (int)BuiltInCategory.OST_Walls
                    || unshadedCutSection && categoryId == (int)BuiltInCategory.OST_Walls
                    && document.GetElement(element.TypeId)?.SerializedHostTypeLayers is [{ RawMaterialId: > 0 }])
                    wallCutRings ??= ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V);

                bool drawSectionWallLayers = (regularFineSection && viewDetail == 3 || overviewWallCut)
                    && categoryId == (int)BuiltInCategory.OST_Walls && wallCutRings != null
                    && geometry.BrepSolids is [{ IsClosed: true } sectionWall]
                    && sectionWall.FaceIndices.Count == geometry.Faces.Count;
                bool drawHorizontalLayers = opaqueFineSection && viewDetail == 3
                    && (!paintDetailCuts && categoryId == (int)BuiltInCategory.OST_Ceilings
                        || regularFineSection && categoryId == (int)BuiltInCategory.OST_Floors);
                var horizontalCutRings = drawHorizontalLayers
                    && document.GetElement(element.TypeId)?.SerializedHostTypeLayers is { Length: > 1 }
                    && geometry.BrepSolids is [{ IsClosed: true } sectionHost]
                    && sectionHost.FaceIndices.Count == geometry.Faces.Count
                    ? hostOpeningRings ?? ClosedSectionWithOpenings(geometry.Faces, planeOrigin, D, H, V,
                        allowUncutCurvedPatches: categoryId == (int)BuiltInCategory.OST_Floors)
                    : null;
                int priorBoundaries = layerBoundaries?.Count ?? 0;
                if (viewDetail is 2 or 3 && wallCutRings is { Count: > 0 }
                    && document.GetElement(element.TypeId)?.SerializedHostTypeLayers is [{ RawMaterialId: > 0 } singleWallLayer]
                    && !HasNestedSectionRings(wallCutRings))
                {
                    foreach (var ring in wallCutRings)
                        DetailAnnotations.AddMaterialCutHatch(layerHatches, document, singleWallLayer.RawMaterialId,
                            ring, H, V, viewOrigin, penWidth: overviewWallCut ? 0.1 : null,
                            halftone: halftoneCutPatterns);
                }
                else if (!overviewWallCut || wallCutRings != null)
                    DetailAnnotations.AddLayerHatches(layerHatches, document, element,
                        rawChords.Skip(firstChord).Select(c => (c.X1, c.Y1, c.X2, c.Y2)), H, V, viewOrigin,
                        paintDetailCuts || hasClosedWallCut && detailCallout || drawSectionWallLayers || horizontalCutRings != null
                            ? layerBoundaries : null, wallCutRings ?? horizontalCutRings,
                        penWidth: overviewWallCut ? 0.1 : null, halftone: halftoneCutPatterns);
                if (layerBoundaries?.Count > priorBoundaries)
                {
                    if (drawSectionWallLayers && joinSectionCores) jointRings!.TryAdd(element.Id, wallCutRings!);
                    for (int i = firstChord; i < rawChords.Count; i++) sectionedLayerChords.Add(i);
                }
            }
            if (planeOrigin.Length == 3 && firstFace < faces.Count
                && (isInsert || categoryId is (int)BuiltInCategory.OST_StructuralFraming
                    or (int)BuiltInCategory.OST_StructuralColumns)
                && !element.IsDiscovered && element.NativeIsSymbol != true && !element.RootClassIs("FamilySymbol")
                && element.SerializedUnplacedOwnerId is not > 0
                // The lines carry their own detail condition, and the Medium body of a member does not repeat them.
                && (geometry.ViewFacingLines ?? element.Geometry?.ViewFacingLines) is { Count: > 0 } lines)
            {
                foreach (var line in lines)
                {
                    bool facing = line.HiddenAlong is { } hiddenAlong
                        ? hiddenAlong.All(direction => Math.Abs(Project(direction, D, 1)) < 1 - 1e-9)
                        : Project(line.Axis, D, 1) >= 1 - 1e-9;
                    if (!facing || line.DetailCondition is { } detail
                        && (viewDetail is not (>= 1 and <= 3)
                            || !Parsing.GRepParserV2.CompareSerializedInteger(viewDetail.Value, detail.Comparison, detail.Level))) continue;
                    // The view can turn off the family subcategory the line is drawn with.
                    if (hiddenCategories != null
                        && document.RawData.GraphicsStylePens?.TryGetValue(line.StyleId, out var lineStyle) == true
                        && hiddenCategories.Contains(lineStyle.CategoryId)) continue;
                    double startDepth = Project(line.Start, D), endDepth = Project(line.End, D);
                    if (Math.Min(startDepth, endDepth) < viewPlaneDepth - 1e-6
                        || Math.Max(startDepth, endDepth) > farClipDepth + 1e-6) continue;
                    double depth = (startDepth + endDepth) / 2;
                    double x1 = Project(line.Start, H), y1 = Project(line.Start, V);
                    double x2 = Project(line.End, H), y2 = Project(line.End, V);
                    // A side line of a member turned in plan runs into the view: it is hidden from the depth it has at
                    // each point.
                    double dx = x2 - x1, dy = y2 - y1, run = dx * dx + dy * dy, slope = (endDepth - startDepth) / run;
                    var along = line.HiddenAlong == null || run <= 1e-12 || Math.Abs(endDepth - startDepth) <= 1e-6
                        ? null
                        : new FaceDepth(slope * dx, slope * dy, startDepth - slope * (dx * x1 + dy * y1),
                            Math.Min(startDepth, endDepth), Math.Max(startDepth, endDepth));
                    viewLines.Add(new CollectedEdge(x1, y1, x2, y2, depth, depth, firstFace, -1, 0, 0, 0, 0,
                        CategoryId: categoryId, NearDepth: Math.Min(startDepth, endDepth))
                    { ViewLineStyleId = line.StyleId, EdgeDepth = along });
                }
            }
            if (roofLayers is { Count: > 1 })
                OrderRoofLayerPaint(roofLayers);
            if (roofSlopes is { Count: > 1 })
                edgeFaces.AddRange(OutlineRoofRidges(roofSlopes, D, viewPlaneDepth, farClipDepth));
            if (overviewSection && opaqueSection && categoryId == (int)BuiltInCategory.OST_Cornices)
                sweepProfiles.AddRange(WallSweepProfiles(element, geometry, H, V, D, viewPlaneDepth, farClipDepth));
        }
        if (sectionBillboards.Count > 0)
            foreach (var (x, y) in sectionBillboards.SelectMany(ring => ring))
            {
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        var zoneCrop = shadedElectricalView && planeView?.ViewCrop is { } engineeringCrop
            ? SheetComposer.CropContentRect(engineeringCrop) : sectionCrop;
        var zoneBoundaries = !hideModel && (engineeringHiddenLine || shadedElectricalView)
            && zoneCrop is { } zoneBounds && planeView != null
            ? CollectZoneSectionLines(document, planeView, planeOrigin, D, H, V, zoneBounds, viewportScale ?? viewScale,
                hiddenElements, hiddenCategories, shadedElectricalView, useSpaceOutlines: fineShadedElectricalSection)
            : null;
        if (faces.Count == 0 && rawChords.Count == 0 && sectionBillboards.Count == 0 && elevationTubes.Count == 0
            && topRailEdges.Count == 0)
        {
            if (hideModel && planeView?.ViewCrop is { Active: true } modelHiddenCrop
                && SheetComposer.ViewBasisMatches(planeView, modelHiddenCrop))
                (minX, minY, maxX, maxY) = SheetComposer.CropContentRect(modelHiddenCrop);
            else if ((zoneBoundaries != null || electricalPipes?.Edges.Count > 0 || electricalDucts?.Edges.Count > 0
                    || carrierLines?.Edges.Count > 0)
                && zoneCrop is { } bounds)
                (minX, minY, maxX, maxY) = bounds;
            else
            {
                if (towardViewer == null && !projectFineSectionEntourage
                    || siteSilhouettes is not { Count: > 0 }) return null;
                foreach (var (x, y) in siteSilhouettes.SelectMany(ring => ring))
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            }
        }
        if (elevationTubes.Count > 0)
            foreach (var (edge, _, _) in elevationTubes)
            {
                minX = Math.Min(minX, Math.Min(edge.X1, edge.X2)); maxX = Math.Max(maxX, Math.Max(edge.X1, edge.X2));
                minY = Math.Min(minY, Math.Min(edge.Y1, edge.Y2)); maxY = Math.Max(maxY, Math.Max(edge.Y1, edge.Y2));
            }
        // The chords become inked edges on the cutting plane's own key, so the same line coming from two
        // solids sharing the cut surface merges into one below.
        var cutChords = new List<CollectedEdge>();
        long pnx = 0, pny = 0, pnz = 0, poff = 0;
        if (cut && planeOrigin.Length == 3)
        {
            pnx = (long)Math.Round(D[0] * 1000);
            pny = (long)Math.Round(D[1] * 1000);
            pnz = (long)Math.Round(D[2] * 1000);
            poff = (long)Math.Round((planeOrigin[0] * D[0] + planeOrigin[1] * D[1] + planeOrigin[2] * D[2]) * 2.0);
        }
        for (int i = 0; i < rawChords.Count; i++)
        {
            var chord = rawChords[i];
            var edge = new CollectedEdge(chord.X1, chord.Y1, chord.X2, chord.Y2,
                chord.Depth, chord.Depth, -1, -1, pnx, pny, pnz, poff, true, chord.CategoryId);
            if (wallChordSources.TryGetValue(i, out var source) && wallCutRegions.Count > 0)
            {
                // Only interior spans are hidden. Coincident contours and material changes still ink.
                var covers = wallCutRegions.Where(region => region.WallId != source.WallId
                    && region.MaterialId == source.MaterialId).Select(region => region.Ring);
                cutChords.AddRange(VisibleTerrainEdges([edge], covers, [], coverBoundary: false));
            }
            else if (slabChordOwners.ContainsKey(i))
            {
                cutChords.AddRange(WithoutSlabSeams(edge, i, slabChordOwners, rawChords));
            }
            else
            {
                cutChords.Add(roundCuts.TryGetValue(i, out var circle) ? edge with { Round = circle } : edge);
            }
        }
        var joinedCores = jointRings is { Count: > 1 } && layerBoundaries is { Count: > 0 }
            && layerHatches != null && planeView?.ViewOrigin is { Length: 3 } jointOrigin
            ? ContinueJoinedRoofWallCores(document, jointRings, layerBoundaries, layerHatches,
                H, V, jointOrigin, viewPlaneDepth, halftoneCutPatterns) : [];
        // Layer boundaries share the exact material bands and keep any spans left by an authored cut edge.
        List<CollectedEdge>? modelLayerEdges = null;
        if (layerBoundaries is { Count: > 0 })
        {
            var sections = new List<CollectedEdge>(cut ? cutChords : elevationCutEdges);
            foreach (var layer in layerBoundaries.DistinctBy(layer => (layer.Start, layer.End, layer.CategoryId)))
                sections.Add(new(layer.Start.X, layer.Start.Y, layer.End.X, layer.End.Y,
                    viewPlaneDepth, viewPlaneDepth, -1, -1, pnx, pny, pnz, poff, false, layer.CategoryId));
            var boundaries = TrimProjectedEdgesAtCuts(sections).Where(edge => !edge.IsCut);
            if (paintDetailCuts) cutChords.AddRange(boundaries);
            else modelLayerEdges = boundaries.ToList();
        }
        if (detailPath && viewScale <= 50 && rawChords.Count > 0)
            AddLayerLines(rawChords, document, cutChords, D, H, V, pnx, pny, pnz, poff, sectionedLayerChords);
        var tubeSourceFaces = new Dictionary<CollectedEdge, HashSet<int>>(ReferenceEqualityComparer.Instance);
        if (elevationTubes.Count > 0)
        {
            // The axis replaces its tube's outline. The patches still shade and cover other objects.
            var replacedTubeOutlines = new HashSet<int>();
            foreach (var (edge, owner, patches) in elevationTubes)
            {
                var indices = new HashSet<int>();
                foreach (var patch in patches)
                    if (elevationTubeOccluders.TryGetValue((owner, patch), out int index))
                    {
                        indices.Add(index);
                        replacedTubeOutlines.Add(index);
                    }
                tubeSourceFaces.Add(edge, indices);
            }
            edgeFaces.RemoveAll(face => replacedTubeOutlines.Contains(face.FaceIndex));
        }
        if (skippedFacets is { Count: > 0 })
            for (int i = 0; i < edgeFaces.Count; i++)
                edgeFaces[i] = WithoutSmoothFacetEdges(edgeFaces[i], skippedFacets, D);
        HashSet<(long Ax, long Ay, long Bx, long By)>? railSeams = fineSection ? [] : null;
        // Coincident nosing edges can lie at different depths. Keep the front candidate through occlusion.
        bool keepStairDepths = paintDetailCuts || overviewSection;
        var deduped = DedupeEdges(edgeFaces, D, cut ? planeOrigin : null, keepComponentDepths: drawTerrainCut,
            keepCurtainCategories: keepCurtainCategories,
            fineSection: fineSection, keepStairDepths: keepStairDepths, railSeams: railSeams,
            keepDoorDepths: keepDoorDepths, keepDetailProfileDepths: paintDetailCuts,
            sharedWindowHost: !cut && keepWindowJambs ? SharesWindowHost : null, smoothJoints: consistentColors);
        if (jogEdges != null) deduped.AddRange(jogEdges);

        bool SharesWindowHost(int first, int second)
        {
            var a = faceOccluders[first];
            var b = faceOccluders[second];
            return a.HostId.HasValue && a.HostId == b.HostId && a.ElementId != b.ElementId;
        }

        bool IsWindowFrameFace(GeoFace face) => face.PlaneSurface && face.InnerVertices is { Count: > 0 }
            && Math.Abs(Project(face.Normal, D, 1)) > 1 - 1e-9;

        if (calloutWallFaces is { Count: > 1 })
            deduped = TrimJoinedWallProjectionSeams(document, deduped, calloutWallFaces,
                index => faceOccluders[index].ElementId).ToList();
        foreach (var shaftIndex in roundShaftFaces)
        {
            var shaft = faces[shaftIndex];
            // Only the edges behind the full cylinder can be clipped at its whole silhouette.
            double far = shaft.Depth + (shaft.Points.Max(p => p.X) - shaft.Points.Min(p => p.X)) / 2;
            bool BehindShaft(CollectedEdge edge) => !edge.IsCut && edge.NearDepth is double near
                && near > far + 1 && Math.Abs(near - edge.MidDepth) < 1e-6;
            if (faceOccluders[shaftIndex].CategoryId is (int)BuiltInCategory.OST_GenericModel
                or (int)BuiltInCategory.OST_StructuralFoundation)
            {
                deduped = deduped.SelectMany(edge => BehindShaft(edge)
                    ? VisibleTerrainEdges([edge], [shaft.Points], [], coverBoundary: false)
                    : [edge]).ToList();
                continue;
            }
            var behind = deduped.Where(BehindShaft).ToList();
            deduped.RemoveAll(BehindShaft);
            deduped.AddRange(VisibleTerrainEdges(behind, [shaft.Points], [], coverBoundary: false));
        }
        // The carved chords join the shared-edge pass late on purpose: they are already de-duplicated by
        // construction (one span per inside interval), and the merge below still unions the same line coming
        // from two solids sharing the cut surface.
        deduped.AddRange(cutChords);
        if (paintDetailCuts)
        {
            // Coincident constant-depth copies have the same projected endpoints.
            // Keep the nearest copy before splitting it around solid covers.
            var nearestProfiles = deduped.Where(IsConstantDepthDetailProfile)
                .GroupBy(edge => (ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2),
                    IsMullion: edge.CategoryId == (int)BuiltInCategory.OST_CurtainWallMullions))
                .Select(group => group.MinBy(edge => edge.MidDepth)!).ToList();
            deduped.RemoveAll(IsConstantDepthDetailProfile);
            deduped.AddRange(nearestProfiles);
        }
        if (detailWallOccluders is { Count: > 0 })
        {
            // Split a horizontal wall edge at nearer opaque faces before testing the remaining midpoints.
            deduped = deduped.SelectMany(edge => ClipDetailWallEdge(edge, detailWallOccluders)).ToList();
        }
        var calloutWallSpans = new List<CollectedEdge>();
        var clippedCalloutWalls = new HashSet<((long Ax, long Ay, long Bx, long By) Edge, double Depth)>();
        if (spanOccluders is { Count: > 0 })
        {
            // A nearer face can cover the midpoint of an edge with visible spans on either side.
            var projectedSpans = deduped.Where(NeedsSpanClipping).GroupBy(edge => edge.MidDepth).ToList();
            deduped.RemoveAll(NeedsSpanClipping);
            foreach (var group in projectedSpans)
                deduped.AddRange(VisibleTerrainEdges(group,
                    spanOccluders.Where(mask => mask.FarDepth < group.Key - 1).Select(mask => mask.Points), [],
                    openings: spanOpenings));
            if (opaqueFineSection && !detailPath)
            {
                var slabs = spanOccluders.Where(mask => mask.ViewAlignedSlabSide).ToList();
                if (slabs.Count > 0)
                {
                    // A projected slab can hide the middle of a wall or railing upright while leaving both ends visible.
                    var uprights = deduped.Where(IsSlabCoveredProfile).GroupBy(edge => edge.NearDepth!.Value).ToList();
                    deduped.RemoveAll(IsSlabCoveredProfile);
                    foreach (var group in uprights)
                        deduped.AddRange(VisibleTerrainEdges(group,
                            slabs.Where(mask => mask.FarDepth < group.Key - 1).Select(mask => mask.Points), [],
                            coverBoundary: false));
                }
            }
            if (opaqueFineSection && !regularFineSection)
                foreach (var group in deduped.Where(IsSlopingWall).GroupBy(edge => edge.MidDepth))
                {
                    var masks = spanOccluders.Where(mask => mask.FarDepth < group.Key - 1)
                        .Select(mask => mask.Points).ToList();
                    foreach (var edge in group)
                    {
                        var spans = VisibleTerrainEdges([edge], masks, []).ToList();
                        var key = ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2);
                        if (spans is [var span] && key == ProjectedEdgeKey(span.X1, span.Y1, span.X2, span.Y2))
                            continue;
                        clippedCalloutWalls.Add((key, edge.MidDepth));
                        calloutWallSpans.AddRange(spans);
                    }
                }
        }
        bool NeedsSpanClipping(CollectedEdge edge) =>
            !edge.IsCut && edge.NearDepth is double near && Math.Abs(near - edge.MidDepth) < 1e-6
            && (fineSection && edge.CategoryId == (int)BuiltInCategory.OST_LightingFixtures
                || roundShaftFaces.Contains(edge.FaceA) || roundShaftFaces.Contains(edge.FaceB)
                || regularFineSection && IsSlopingWall(edge)
                || paintDetailCuts && IsVerticalDetailProfile(edge.CategoryId, edge.X1, edge.X2));

        static bool IsSlabCoveredProfile(CollectedEdge edge) =>
            !edge.IsCut && edge.NearDepth is double near && Math.Abs(near - edge.MidDepth) < 1e-6
            && (IsVerticalDetailProfile(edge.CategoryId, edge.X1, edge.X2)
                || edge.CategoryId == (int)BuiltInCategory.OST_Walls && Math.Abs(edge.X1 - edge.X2) < 1e-6);

        static bool IsConstantDepthDetailProfile(CollectedEdge edge) =>
            !edge.IsCut && edge.NearDepth is double near && Math.Abs(near - edge.MidDepth) < 1e-6
            && IsVerticalDetailProfile(edge.CategoryId, edge.X1, edge.X2);

        static bool IsSlopingWall(CollectedEdge edge) =>
            !edge.IsCut && edge.CategoryId == (int)BuiltInCategory.OST_Walls
            && edge.NearDepth is double near && Math.Abs(near - edge.MidDepth) < 1e-6
            && Math.Abs(edge.X1 - edge.X2) > 1e-6 && Math.Abs(edge.Y1 - edge.Y2) > 1e-6;

        IEnumerable<CollectedEdge> ClipDetailWallEdge(CollectedEdge edge,
            List<(List<(double X, double Y)> Points, double Depth)> masks)
        {
            if (edge.IsCut || edge.CategoryId != (int)BuiltInCategory.OST_Walls
                || Math.Abs(edge.Y1 - edge.Y2) >= 1e-6 || edge.NearDepth is not double depth)
                return [edge];
            var plane = edge.FaceA >= 0 ? faceOccluders[edge.FaceA].Plane : null;
            if (plane == null && Math.Abs(depth - edge.MidDepth) >= 1e-6)
                return [edge];
            return VisibleTerrainEdges([edge], masks.Where(face => face.Depth < depth - 1).Select(face => face.Points), [])
                .Select(span => plane == null ? span : span with
                {
                    MidDepth = plane.DepthAt((span.X1 + span.X2) / 2, (span.Y1 + span.Y2) / 2),
                    NearDepth = Math.Min(plane.DepthAt(span.X1, span.Y1), plane.DepthAt(span.X2, span.Y2)),
                });
        }
        // A drop symbol is an opaque disc at the depth of the conduit end it marks: nearer mass covers it, and it covers
        // what stands behind it.
        if (shadedElectricalView && carrierLines != null)
            foreach (var (ring, depth, runId, dropCategory) in carrierLines.Discs)
            {
                if (!PenWidths.TryGetStyle(document, dropCategory, false, out _, out int dropColor)) continue;
                faces.Add((ring, depth, false));
                faceOccluders.Add((depth, runId, null, dropCategory, null, new FaceDepth(0, 0, depth, depth, depth),
                    false, false, false));
                solidSurfaces.Add(ring, DropSymbolFill(dropColor,
                    document.RawData.ShadedVerticalViewsWithAmbientLighting?.Contains(planeView!.Id) == true));
            }
        var behindRailings = new List<CollectedEdge>();
        var occluded = OccludeEdges(faces, faceOccluders, deduped, keepWindowJambs,
            stairMaskFaces: stairMasks.Count > 0 ? stairMasks : null,
            railingMaskDepths: railingMaskDepths.Count > 0 ? railingMaskDepths : null,
            behindRailings: behindRailings, useDetailPlaneDepth: detailWallOccluders != null,
            stairAssembly: overviewSection ? StairAssembly : null, furnitureCovers: furnitureCovers,
            mechanicalThroughContext: shadedElectricalView, opaqueOverviewSection: overviewSection && opaqueSection,
            opaqueFineSection: opaqueFineSection,
            patternedOverviewElevation: patternedOverviewElevation, elevationFloorCuts: elevationFloorCuts,
            curtainHost: keepCurtainCategories ? id => document.GetElement(id)?.SerializedCurtainHostId : null,
            ruledCovers: ruledCovers, ductEndCaps: ductEnds?.Caps, serviceHiddenLines: serviceHiddenLines,
            serviceGaps: serviceGaps, clipRoundServices: fineRoundServices, servicePlaneDepth: servicePlaneDepth);
        if (keepStairDepths)
        {
            var stairEdges = occluded.Where(edge => IsStairBodyCategory(edge.CategoryId) && !edge.IsCut)
                .GroupBy(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))
                .Select(group => group.MinBy(edge => edge.MidDepth)!).ToList();
            occluded.RemoveAll(edge => IsStairBodyCategory(edge.CategoryId) && !edge.IsCut);
            occluded.AddRange(stairEdges);
        }
        if (viewLines.Count > 0)
            viewLines = OccludeEdges(faces, faceOccluders, viewLines, keepWindowJambs: false,
                furnitureCovers: furnitureCovers, serviceHiddenLines: serviceHiddenLines, serviceGaps: serviceGaps,
                servicePlaneDepth: servicePlaneDepth);
        if (drawTerrainCut)
        {
            var visibleComponentEdges = occluded.Where(edge => HasCoincidentComponents(edge.CategoryId, !cut))
                .GroupBy(edge => (ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2),
                    keepCurtainCategories && IsCurtainComponent(edge.CategoryId) ? edge.CategoryId : 0))
                .Select(group => group.MinBy(edge => edge.MidDepth)!).ToList();
            occluded.RemoveAll(edge => HasCoincidentComponents(edge.CategoryId, !cut));
            foreach (var group in visibleComponentEdges.GroupBy(edge => edge.NearDepth))
                occluded.AddRange(group.Key is double depth
                    ? VisibleTerrainEdges(group, plantMasks.Where(mask => mask.Far < depth).Select(mask => mask.Points), [])
                    : group);
        }
        if (stairMasks.Count > 0)
        {
            // Trim visible edges that continue behind the stair.
            occluded = occluded.SelectMany(ClipAtStairs).ToList();
        }
        IEnumerable<CollectedEdge> ClipAtStairs(CollectedEdge edge) =>
            stairMasks.Count > 0 && !edge.IsCut && !IsStairBodyCategory(edge.CategoryId) && edge.NearDepth is double near
                ? VisibleTerrainEdges([edge], stairMasks.Where(mask => faceOccluders[mask.Key].MinDepth < near - 1)
                    .Select(mask => mask.Value), [])
                : new[] { edge };
        bool IsRoundElevationEdge(CollectedEdge edge) =>
            edge.CategoryId == (int)BuiltInCategory.OST_GenericModel
            && (roundShaftFaces.Contains(edge.FaceA) || roundShaftFaces.Contains(edge.FaceB));
        var roundElevationEdges = !cut && roundShaftFaces.Count > 0
            ? occluded.Where(IsRoundElevationEdge).ToList() : null;
        if (roundElevationEdges is { Count: > 0 }) occluded.RemoveAll(IsRoundElevationEdge);
        int sectionPenScale = viewportScale ?? viewScale;
        double wallCutWidth = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls, true,
            sectionPenScale, out double wallPen) ? wallPen : 0.2;
        // A category Revit never cuts has its projection pen only, so a real cut sharing a line outweighs it.
        double CutWidth(CollectedEdge edge) =>
            PenWidths.TryGetWidth(document, edge.CategoryId, !PenWidths.NeverCuts(document, edge.CategoryId),
                sectionPenScale, out double width) ? width : wallCutWidth;
        if (detailRoofCuts is { Count: > 0 } && detailWallCuts is { Count: > 0 })
            occluded = ResolveRoofWallCutJoins(occluded, detailRoofCuts, detailWallCuts,
                viewPlaneDepth, (pnx, pny, pnz, poff), joinedCores.Select(core => core.Seam).ToList());
        else if (joinSectionCores)
            foreach (var core in joinedCores)
                occluded = ResolveRoofWallCutJoins(occluded, [core.RoofRing], [core.WallRing],
                    viewPlaneDepth, (pnx, pny, pnz, poff), [core.Seam]);
        List<CollectedEdge> edges = MergeOverlaps(occluded, CutWidth, keepCurtainCategories);
        // Every visible edge inks, horizontals included: the reference prints the wall top, the slab and roof
        // outlines and the ground line. (An earlier rule dropped model horizontals because the reference's vector
        // layer lacks them вЂ” but on A101/A103/A104/A105 the reference carries the drawing as a raster image and only
        // the annotation as vector, so that comparison measured an export artifact.)
        // A detail's own annotation curves: Revit stores detail and insulation lines of a view as curve
        // elements that name the view as their owner (OST_Lines, OST_InsulationLines), with their points in
        // model feet вЂ” they lie on the view plane and belong to no solid, so no face ever reaches them.
        List<CollectedEdge>? insulationLines = null;
        var drawnLines = new List<CollectedEdge>();
        if (planeView != null)
        {
            foreach (var element in document.Elements)
            {
                if (element.OwnerViewId != planeView.Id || hiddenElements?.Contains(element.Id) == true
                    || element.Location is not { CurveType: "Line" } curve) continue;
                if (element.CategoryId is not ((int)BuiltInCategory.OST_Lines
                    or (int)BuiltInCategory.OST_InsulationLines or (int)BuiltInCategory.OST_SketchLines))
                    continue;
                if (curve.StartPoint.Length < 3 || curve.EndPoint.Length < 3) continue;
                var a = curve.StartPoint;
                var b = curve.EndPoint;
                double ax = (a[0] * H[0] + a[1] * H[1] + a[2] * H[2]) * FeetToMillimetres;
                double ay = (a[0] * V[0] + a[1] * V[1] + a[2] * V[2]) * FeetToMillimetres;
                double bx = (b[0] * H[0] + b[1] * H[1] + b[2] * H[2]) * FeetToMillimetres;
                double by = (b[0] * V[0] + b[1] * V[1] + b[2] * V[2]) * FeetToMillimetres;
                if (Math.Abs(bx - ax) + Math.Abs(by - ay) < 1e-6) continue;
                if (isDetail && cropWindow != null && element.DetailInsulation is { } insulation
                    // shortcut: unit-scale batt profile; retain the curve until non-unit scaling is verified.
                    && Math.Abs(insulation.Scale - 1) < 1e-9)
                {
                    var strokes = DetailAnnotations.BattInsulation(ax, ay, bx, by,
                        insulation.Width * FeetToMillimetres, insulation.Mirrored).ToList();
                    if (strokes.Count > 0)
                    {
                        (insulationLines ??= []).AddRange(strokes);
                        continue;
                    }
                }
                // The file keeps annotation the viewport does not show (a line drawn past the crop edge):
                // only the part inside the crop is printed, and it does not stretch the drawing's frame.
                if (cropWindow is { } curveCrop)
                {
                    if (!ClipSegment(ax, ay, bx, by, curveCrop.X0, curveCrop.Y0, curveCrop.X1, curveCrop.Y1,
                        out ax, out ay, out bx, out by)) continue;
                    if (Math.Abs(bx - ax) + Math.Abs(by - ay) < 1e-6) continue;
                }
                // A drawn curve prints with its own line style. An invisible line, and a line of a subcategory the
                // view turns off, does not print but still frames the drawing. Sketch curves keep the default pen.
                int curveStyle = element.LookupParameter(BuiltInParameter.BUILDING_CURVE_GSTYLE)?.Value as int? ?? 0;
                bool unseen = false;
                if (document.RawData.GraphicsStylePens?.TryGetValue(curveStyle, out var drawn) == true
                    && drawn.GStyleType == 1)
                    unseen = drawn.CategoryId == (int)BuiltInCategory.OST_InvisibleLines
                        || hiddenCategories?.Contains(drawn.CategoryId) == true;
                else
                    curveStyle = 0;
                if (element.CategoryId == (int)BuiltInCategory.OST_SketchLines) curveStyle = 0;
                if (!unseen)
                    drawnLines.Add(new CollectedEdge(ax, ay, bx, by, 0, 0, -1, -1, 0, 0, 0, 0,
                        false, element.CategoryId ?? 0) { ViewLineStyleId = curveStyle });
                minX = Math.Min(minX, Math.Min(ax, bx)); maxX = Math.Max(maxX, Math.Max(ax, bx));
                minY = Math.Min(minY, Math.Min(ay, by)); maxY = Math.Max(maxY, Math.Max(ay, by));
            }
        }
        // A detail keeps its fine construction lines; anywhere else coincident modeling
        // (a railing family drawing the same board four times) inks once.
        if (window == null && !isDetail)
            edges = ConsolidateCoincident(edges, keepFineSectionProfiles: fineSection, strokeWidth: strokeWidth,
                cutWidth: CutWidth, isometricStandIn: isometricStandIn, keepCurtainCategories: keepCurtainCategories,
                strokeOf: strokeOf);
        // A line drawn in the view prints over the model edge it follows, so neither stands in for the other.
        edges.AddRange(drawnLines);
        if (roundElevationEdges is { Count: > 0 })
        {
            // Both sides of a round shaft are distinct even when they are closer than the merge tolerance.
            var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            foreach (var edge in roundElevationEdges)
                if (inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))) edges.Add(edge);
        }
        if (roofInsertFaces.Count > 0)
        {
            // Resolve the two sides of roof inserts before reducing them to projected lines.
            var roofEdges = DedupeEdges(edgeFaces.Where(face => roofInsertFaces.Contains(face.FaceIndex)).ToList(),
                D, cut ? planeOrigin : null, roofInsertFaces: roofInsertFaces);
            var visibleRoofEdges = OccludeEdges(faces, faceOccluders, roofEdges, keepWindowJambs: false,
                    roofInsertFaces: roofInsertFaces, roofInsertCutDepth: overviewSection && opaqueSection ? viewPlaneDepth : null)
                .GroupBy(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))
                .Select(group => group.MinBy(edge => edge.MidDepth)!).ToList();
            edges.RemoveAll(edge => roofInsertFaces.Contains(edge.FaceA));
            edges.AddRange(window == null && !isDetail
                ? ConsolidateCoincident(visibleRoofEdges, strokeWidth: strokeWidth,
                    isometricStandIn: isometricStandIn, strokeOf: strokeOf)
                : visibleRoofEdges);
        }
        if (topRailEdges.Count > 0)
        {
            // Projected duplicates are resolved after visibility; a back face can share the visible face's boundary.
            var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            var visible = OccludeEdges(faces, faceOccluders, topRailEdges, keepWindowJambs: false);
            foreach (var edge in visible)
                if (inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))) edges.Add(edge);
        }
        if (sweepProfiles.Count > 0)
        {
            // Their separate native lines can lie closer together than the projection pen.
            var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            foreach (var edge in OccludeEdges(faces, faceOccluders, sweepProfiles, keepWindowJambs: false))
                if (inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))) edges.Add(edge);
        }
        if (railingMaskDepths.Count > 0)
        {
            // Consolidate the original strokes first so subdividing jambs cannot change which rail edges survive.
            edges = edges.SelectMany(ClipAtRailings).ToList();
            var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            var restored = MergeOverlaps(behindRailings.SelectMany(ClipAtStairs).SelectMany(ClipAtRailings).ToList());
            // Fine railing profiles can have two visible edges just millimetres apart.
            var jambs = ConsolidateCoincident(restored.FindAll(edge => !IsRailingCategory(edge.CategoryId)),
                strokeWidth: strokeWidth, isometricStandIn: isometricStandIn, strokeOf: strokeOf);
            foreach (var edge in jambs.Concat(restored.Where(edge => IsRailingCategory(edge.CategoryId))))
                if (inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))) edges.Add(edge);
        }
        IEnumerable<CollectedEdge> ClipAtRailings(CollectedEdge edge) =>
            RailingClipDepth(edge) is double near
                ? VisibleTerrainEdges([edge], railingMaskDepths.Where(mask => mask.Value < near
                        && ClipsAtBaluster(edge, faceOccluders[mask.Key].CategoryId))
                    .Select(mask => faces[mask.Key].Points), [], coverBoundary: false)
                : new[] { edge };
        if (furnitureFilletFacets.Count > 0)
        {
            // The verified projected outline supplies rounded corners. Planar faces keep the solid's sharp creases.
            edges.RemoveAll(edge => !edge.IsCut && (furnitureFilletFacets.Contains(edge.FaceA)
                || furnitureFilletFacets.Contains(edge.FaceB)));
        }
        if (meshStandIns.Count > 0)
        {
            // An overview silhouette stands in for a mesh only when its regular edges leave it without ink.
            var inking = edges.Where(edge => !edge.IsCut && edge.FaceA >= 0)
                .Select(edge => faceOccluders[edge.FaceA].ElementId).ToHashSet();
            meshSilhouettes.RemoveAll(edge => edge.SilhouetteOwnerId is int owner
                && meshStandIns.Contains(owner) && inking.Contains(owner));
        }
        if (meshCovers != null && meshSilhouettes.Count > 0)
        {
            // Replace the owning mesh's strokes after resolving the adjacent model's edge candidates.
            var meshOwners = meshSilhouettes.Select(edge => edge.SilhouetteOwnerId!.Value)
                .Where(owner => !supplementalSilhouettes.Contains(owner)).ToHashSet();
            edges.RemoveAll(edge => !edge.IsCut && edge.FaceA >= 0
                && meshOwners.Contains(faceOccluders[edge.FaceA].ElementId));
            var visible = VisibleMeshOutlines(meshSilhouettes);
            edges = ClipBehindPlumbingOutlines(document, edges, visible, H, V, D);
            if (supplementalSilhouettes.Count > 0)
            {
                // Supplemental silhouettes keep the placed object's existing interior detail.
                var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
                visible.RemoveAll(edge => edge.SilhouetteOwnerId is int owner && supplementalSilhouettes.Contains(owner)
                    && !inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)));
            }
            edges.AddRange(visible);
        }
        if (meshCovers != null && componentSilhouettes.Count > 0)
        {
            var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            edges.AddRange(VisibleMeshOutlines(componentSilhouettes).Where(edge =>
                inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))));
        }
        List<CollectedEdge> VisibleMeshOutlines(List<CollectedEdge> outlines)
        {
            var spans = new List<CollectedEdge>();
            foreach (var group in outlines.GroupBy(edge => (edge.NearDepth, edge.SilhouetteOwnerId)))
            {
                var covers = meshCovers!.Where(face => face.ElementId != group.Key.SilhouetteOwnerId
                    && face.FarDepth < group.Key.NearDepth - 1).Select(face => face.Points);
                if (modelSectionMasks != null) covers = covers.Concat(modelSectionMasks);
                spans.AddRange(VisibleTerrainEdges(group, covers, [], coverBoundary: false));
            }
            return MergeOverlaps(OccludeEdges(faces, faceOccluders, spans, keepWindowJambs: false));
        }
        var padSides = new List<CollectedEdge>();
        if (terrainSideEdges.Count > 0)
        {
            // Model cuts lie in front of the inset terrain side, including elevation cuts added below.
            var modelCuts = edges.Where(edge => edge.IsCut).Concat(elevationCutEdges).ToArray();
            var supports = opaqueSection ? modelCuts.Where(edge => edge.CategoryId is
                (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_BuildingPad).ToArray() : [];
            // A detail view prints a pad side over the face of the slab or slab edge it digs the soil from.
            var covering = !paintDetailCuts ? modelCuts : modelCuts.Where(edge => edge.CategoryId is not
                ((int)BuiltInCategory.OST_Floors or (int)BuiltInCategory.OST_EdgeSlab)).ToArray();
            foreach (var (side, offset, soilSide) in terrainSideEdges)
            {
                foreach (var visible in UncoveredCollinearSpans(side, covering, 0.1))
                {
                    // Compare a pad side and the adjacent cut on the same section plane. The
                    // terrain contour is drawn at its inset, so the two projected uprights can differ.
                    var sectionSide = visible with { X1 = visible.X1 + offset, X2 = visible.X2 + offset };
                    var contacts = supports.Select(edge => CommonCollinearSpan(sectionSide, edge, 0.1))
                        .OfType<CollectedEdge>().ToArray();
                    if (contacts.Length == 0)
                    {
                        (paintDetailCuts ? padSides : terrainEdges).Add(visible);
                        continue;
                    }
                    var spans = contacts.Select(edge => edge with
                    {
                        X1 = visible.X1, X2 = visible.X2, TerrainSoilSide = soilSide,
                    }).ToArray();
                    (paintDetailCuts ? padSides : terrainEdges).AddRange(UncoveredCollinearSpans(visible, spans, 0.1));
                    terrainEdges.AddRange(spans);
                }
            }
        }
        if (terrainEdges.Count > 0 || padSides.Count > 0)
        {
            var terrainMasks = !cut ? terrainForeground
                : terrainSectionMasks.Count > 0 ? terrainSectionMasks : faces.Select(face => face.Points);
            var terrainProfile = MergeOverlaps([.. terrainEdges, .. padSides]);
            var visibleGrade = VisibleTerrainEdges(MergeOverlaps(terrainEdges), terrainMasks, terrainPads)
                .Concat(VisibleTerrainEdges(MergeOverlaps(padSides), terrainMasks, terrainPads, coverBoundary: false,
                    boundaryTolerance: 0.1)).ToList();
            if (cropWindow is { } gradeCrop)
            {
                foreach (var edge in visibleGrade)
                    if (ClipSegment(edge.X1, edge.Y1, edge.X2, edge.Y2, gradeCrop.X0, gradeCrop.Y0,
                        gradeCrop.X1, gradeCrop.Y1, out double x1, out double y1, out double x2, out double y2))
                        edges.Add(edge with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 });
            }
            else
            {
                edges.AddRange(visibleGrade);
            }
            if (document.RawData.SiteCutGraphics is { } site
                && document.RawData.MaterialPatterns?.TryGetValue(site.MaterialId, out var material) == true
                && document.RawData.FillPatterns?.TryGetValue(material.CutPatternId, out var pattern) == true
                && pattern.Grids.Count > 0)
            {
                var hatchProfile = cut ? VisibleTerrainEdges(terrainProfile, [], terrainPads) : visibleGrade;
                int rgb = document.RawData.MaterialCutPatternColors?.GetValueOrDefault(site.MaterialId) ?? 0;
                PdfColor? color = rgb is > 0 and <= 0xffffff
                    ? new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb >> 16) / 255d)
                    : null;
                // Drafting grids share the stored view origin across the profile and pad spans.
                groundHatch = new TerrainHatch(
                    planeOrigin[0] * H[0] + planeOrigin[1] * H[1] + planeOrigin[2] * H[2],
                    planeOrigin[0] * V[0] + planeOrigin[1] * V[1] + planeOrigin[2] * V[2],
                    site.BaseFeet * FeetToMillimetres, hatchProfile.Concat(padProfile).ToList(), pattern.Grids,
                    terrainSectionMasks.Count > 0 ? terrainSectionMasks : null, Color: color);
                if ((!cut || groundHatch.SectionMasks != null)
                    && FillHatch.DraftingTiles(pattern.Grids, 0, 0, 0.1, continuousLines: true) is { Count: > 0 })
                {
                    bool BehindGround(CollectedEdge edge) =>
                        !edge.IsCut && (edge.FaceA >= 0 || edge.EdgeDepth != null) && edge.MidDepth > viewPlaneDepth + 1;
                    var covers = JoinedGroundSpans(groundHatch);
                    if (!cut) covers = covers.Concat(terrainSectionMasks);
                    var projected = edges.Where(BehindGround).ToList();
                    var visible = VisibleTerrainEdges(projected, covers, [], coverBoundary: false).ToList();
                    if (!cut && spanOccluders is { Count: > 0 })
                    {
                        // The original midpoint can be outside a nearer face even when the grade only leaves a span behind it.
                        var originalSpans = projected.ToHashSet();
                        bool NeedsModelClip(CollectedEdge edge) => edge.NearDepth.HasValue
                            && edge.CategoryId is ((int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_StructuralFoundation)
                            && (!originalSpans.Contains(edge) || WithinPadCut(edge));
                        bool WithinPadCut(CollectedEdge edge)
                        {
                            if (Math.Abs(edge.X1 - edge.X2) >= 1e-6) return false;
                            double x = edge.X1;
                            return terrainPads.Any(pad => x > pad.From && x < pad.To)
                                && terrainProfile.Any(grade => x >= Math.Min(grade.X1, grade.X2)
                                    && x <= Math.Max(grade.X1, grade.X2) && grade.X1 != grade.X2
                                    && Math.Min(edge.Y1, edge.Y2) < grade.Y1
                                        + (x - grade.X1) * (grade.Y2 - grade.Y1) / (grade.X2 - grade.X1));
                        }
                        var trimmed = visible.Where(NeedsModelClip).GroupBy(edge => edge.NearDepth!.Value).ToList();
                        visible.RemoveAll(NeedsModelClip);
                        foreach (var group in trimmed)
                            visible.AddRange(VisibleTerrainEdges(group,
                                spanOccluders.Where(mask => mask.FarDepth < group.Key - 1).Select(mask => mask.Points), [],
                                coverBoundary: false, openings: spanOpenings));
                    }
                    edges.RemoveAll(edge => BehindGround(edge));
                    edges.AddRange(visible);
                }
            }
        }
        edges.AddRange(elevationCutEdges);
        // Clip after merging so the selection of other coincident edges stays independent of these spans.
        if (sectionWallFaces.Count > 1)
        {
            var wallFacesByFinish = sectionWallFaces.ToLookup(face => (face.Value.TypeId, face.Value.MaterialId));
            var trimmedSpans = new List<CollectedEdge>();
            edges = edges.SelectMany(ClipWallOverlap).ToList();
            if (trimmedSpans.Count > 0)
            {
                // What nearer mass leaves of the trimmed spans stands in for them.
                var visible = OccludeEdges(faces, faceOccluders, trimmedSpans, keepWindowJambs: false);
                var trimmed = trimmedSpans.ToHashSet();
                edges.RemoveAll(trimmed.Contains);
                edges.AddRange(visible);
            }

            IEnumerable<CollectedEdge> ClipWallOverlap(CollectedEdge edge)
            {
                if (edge.IsCut || edge.ViewLineStyleId != 0 || edge.NearDepth is not double near
                    || Math.Abs(edge.MidDepth - near) >= 1e-6
                    || !sectionWallFaces.TryGetValue(edge.FaceA, out var wall)) return [edge];

                int elementId = faceOccluders[edge.FaceA].ElementId;
                var covers = wallFacesByFinish[(wall.TypeId, wall.MaterialId)]
                    .Where(face => faceOccluders[face.Key].ElementId != elementId
                        && Math.Abs(face.Value.Depth - wall.Depth) < 1e-6)
                    .Select(face => faces[face.Key].Points).ToList();
                if (covers.Count == 0) return [edge];
                var spans = VisibleTerrainEdges([edge], covers, [], coverBoundary: false).ToList();
                if (spans is [var span] && Math.Abs(span.X2 - edge.X2) < 1e-6 && Math.Abs(span.Y2 - edge.Y2) < 1e-6
                    && Math.Abs(span.X1 - edge.X1) < 1e-6 && Math.Abs(span.Y1 - edge.Y1) < 1e-6) return [edge];
                trimmedSpans.AddRange(spans);
                return spans;
            }
        }
        if (sectionWallFaces.Count > 0)
            edges = edges.SelectMany(ClipSlopingRailBehindWall).ToList();

        IEnumerable<CollectedEdge> ClipSlopingRailBehindWall(CollectedEdge edge)
        {
            if (edge.IsCut || edge.ViewLineStyleId != 0 || !IsRailingCategory(edge.CategoryId)
                || edge.NearDepth is not double near || Math.Abs(near - edge.MidDepth) >= 1e-6
                || Math.Abs(edge.X1 - edge.X2) < 1e-6 || Math.Abs(edge.Y1 - edge.Y2) < 1e-6)
                return [edge];

            var covers = sectionWallFaces.Where(face => face.Value.Depth < near - 1)
                .Select(face => faces[face.Key].Points);
            return VisibleTerrainEdges([edge], covers, [], coverBoundary: false);
        }
        // The site around the building is drawn, but it does not decide the frame: the building does, with a little
        // air around it for the trees and the ground. Context beyond that air (a tree far down the site) is dropped,
        // so the drawing stays the size of the building.
        if (context.Count > 0)
        {
            double breadth = maxX - minX, heightExtent = maxY - minY;
            double keepLeft = minX - breadth * 0.25, keepRight = maxX + breadth * 0.25;
            double keepBottom = minY - heightExtent * 0.08, keepTop = maxY + heightExtent * 0.08;
            context.RemoveAll(shape => (!shape.Terrain || terrainFillCrop == null) &&
                shape.Points.Any(point => point.X < keepLeft || point.X > keepRight
                    || point.Y < keepBottom || point.Y > keepTop));
            minX -= breadth * 0.02;
            maxX += breadth * 0.02;
            minY -= heightExtent * 0.02;
            maxY += heightExtent * 0.02;
        }
        // The levels of the model and the grids that stand across the view are drawn dashed, as an elevation prints
        // them, with the level name and the grid bubble. Only the level records of the project count: the families
        // each carry their own reference levels (dozens sharing the category), which no project view shows.
        var levels = new List<(double Y, string Label, Element Plane)>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Levels || hiddenElements?.Contains(element.Id) == true) continue;
            if (element.RootClassName != "Level") continue;
            if (element.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is not double elevation) continue;
            levels.Add((elevation * FeetToMillimetres, element.Name ?? "", element));
        }
        levels = levels.OrderBy(level => level.Y).ToList();
        // The project holds many level elements at the same height (one per family); an elevation notes each height
        // once, with the first name it finds. The line of a level runs to its datum envelope projected on the
        // view's right axis (rvt-prt datums.py); without a decoded plane it spans the content like before.
        var distinctLevels = new List<(double Y, string Label, double X0, double X1)>();
        var nativeLevels = new Dictionary<double, NativeLevelLine>();
        var defaultLevelHeads = new List<(double Y, int Type, double Left, double Right, double Radius, int SymbolId)>();
        var savedModelExtentHeads = new List<(int Type, double Left, double Right, double Head)>();
        var datumExtents = planeView != null ? document.RawData.DatumExtents?.GetValueOrDefault(planeView.Id) : null;
        if (datumExtents != null && Math.Abs(datumExtents.Normal[0] * D[0] + datumExtents.Normal[1] * D[1]
            + datumExtents.Normal[2] * D[2] - 1) > 1e-6) datumExtents = null;
        (double X0, double Y0, double X1, double Y1)? elevationDatumBounds = null;
        if (!cut && planeView?.ViewCrop is { Active: true } elevationCrop
            && SheetComposer.ViewBasisMatches(planeView, elevationCrop))
        {
            var bounds = SheetComposer.CropContentRect(elevationCrop);
            double margin = ModelCropDatumMarginFeetOnPaper * FeetToMillimetres * (viewportScale ?? viewScale);
            elevationDatumBounds = (bounds.X0 - margin, bounds.Y0 - margin, bounds.X1 + margin, bounds.Y1 + margin);
        }
        var overviewDatumCrop = overviewSection && opaqueSection
            && planeView is { ViewAnnotationCropActive: false, ViewCrop: { Active: true } overviewCrop }
            && SheetComposer.ViewBasisMatches(planeView, overviewCrop)
            ? SheetComposer.CropContentRect(overviewCrop) : ((double X0, double Y0, double X1, double Y1)?)null;
        var modelLevelCrop = fineSection ? sectionCrop : overviewDatumCrop;
        foreach (var level in levels)
        {
            // A section shows a level only where its extent reaches the volume the section looks into; a level of a
            // few hundred millimetres across, wholly on the viewer's side of the section plane, is not in it.
            if (cut && planeOrigin.Length == 3
                && !LevelExtentMeetsPlane(level.Plane.LevelPlane, D, viewPlaneDepth, farClipDepth)) continue;
            if (distinctLevels.Count > 0 && Math.Abs(distinctLevels[^1].Y - level.Y) < 1.0)
            {
                if (distinctLevels[^1].Label.Length == 0)
                    distinctLevels[^1] = (distinctLevels[^1].Y, level.Label, distinctLevels[^1].X0, distinctLevels[^1].X1);
                continue;
            }
            double x0 = minX, x1 = maxX;
            if (level.Plane.LevelPlane is { Envelope.Length: 4, Origin.Length: 3, XVector.Length: 3, YVector.Length: 3 } plane)
            {
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                for (int corner = 0; corner < 4; corner++)
                {
                    double u = plane.Envelope[corner == 0 || corner == 3 ? 0 : 2];
                    double v = plane.Envelope[corner < 2 ? 1 : 3];
                    double s = (plane.Origin[0] + u * plane.XVector[0] + v * plane.YVector[0]) * H[0]
                        + (plane.Origin[1] + u * plane.XVector[1] + v * plane.YVector[1]) * H[1]
                        + (plane.Origin[2] + u * plane.XVector[2] + v * plane.YVector[2]) * H[2];
                    lo = Math.Min(lo, s);
                    hi = Math.Max(hi, s);
                }
                if (hi > lo && double.IsFinite(lo) && double.IsFinite(hi))
                {
                    x0 = lo * FeetToMillimetres;
                    x1 = hi * FeetToMillimetres;
                }
            }
            distinctLevels.Add((level.Y, level.Label, x0, x1));
            if (level.Plane.LevelPlane is not { Origin: var levelOrigin }
                || document.RawData.DatumHeads?.GetValueOrDefault(level.Plane.TypeId) is not { } head
                || CircleHeadRadius(document, head.SymbolId, "M_Level Head - Circle") is not double radius) continue;
            var extent = datumExtents?.Datums.GetValueOrDefault(level.Plane.Id);
            // Model extents keep the model crop margin when the annotation crop is active.
            if (extent == null && modelLevelCrop is { } levelCrop
                && (planeView is { ViewAnnotationCropActive: false } || sectionAnnotationCrop.HasValue)
                && head.LevelLineCategory != 0 && V[2] > 0.999999
                && document.GetElement(level.Plane.TypeId) is { } levelType
                && levelType.LookupParameter(BuiltInParameter.DATUM_BUBBLE_END_1)?.Value is 0
                && levelType.LookupParameter(BuiltInParameter.DATUM_BUBBLE_END_2)?.Value is 1
                && level.Plane.LevelPlane is { Envelope.Length: 4, Origin.Length: 3, XVector.Length: 3, YVector.Length: 3 } modelPlane)
            {
                double margin = ModelCropDatumMarginFeetOnPaper * FeetToMillimetres * (viewportScale ?? viewScale);
                double modelLeft = overviewDatumCrop.HasValue ? x0 : levelCrop.X0 - margin;
                double modelRight = overviewDatumCrop.HasValue ? x1 : levelCrop.X1 + margin;
                if (level.Y >= levelCrop.Y0 && level.Y <= levelCrop.Y1
                    && ClipLevelToSection(modelPlane, planeOrigin, H, modelLeft, modelRight,
                        out double left, out double right))
                {
                    nativeLevels.Add(level.Y, new NativeLevelLine(left, right, level.Y, right, radius,
                        null, head.SymbolId, head.LevelLineCategory));
                }
                else distinctLevels.RemoveAt(distinctLevels.Count - 1);
            }
            else if (extent == null && sectionAnnotationCrop is { } annotation)
            {
                double left = Math.Max(x0, annotation.X0), right = Math.Min(x1, annotation.X1);
                if (right > left)
                    nativeLevels.Add(level.Y, new NativeLevelLine(left, right, level.Y, right, radius, null, head.SymbolId));
            }
            else if (extent == null && datumExtents != null)
            {
                if (elevationDatumBounds is { } defaultBounds
                    && level.Y >= defaultBounds.Y0 && level.Y <= defaultBounds.Y1
                    && Math.Max(x0, defaultBounds.X0) < Math.Min(x1, defaultBounds.X1))
                    nativeLevels.Add(level.Y, new NativeLevelLine(Math.Max(x0, defaultBounds.X0), Math.Min(x1, defaultBounds.X1),
                        level.Y, Math.Min(x1, defaultBounds.X1), radius, null, head.SymbolId, head.LevelLineCategory));
                else
                    defaultLevelHeads.Add((level.Y, level.Plane.TypeId, x0, x1, radius, head.SymbolId));
            }
            // shortcut: support the authored right head until left and dual heads are decoded.
            else if (extent is { Overrides: 0 or 0x20 or 0x30, FreeEndLeader: null }
                && (extent.Overrides == 0x30 ? extent.FreeEnd : extent.FreeEnd3d) is double freeEnd
                && double.IsFinite(freeEnd))
            {
                double datumOrigin = Project(levelOrigin, H);
                double left = datumOrigin + freeEnd * FeetToMillimetres;
                // An end that follows the model stops where the view does.
                if (extent.Overrides != 0x30)
                {
                    if (elevationDatumBounds is { } modelBounds) left = Math.Max(left, modelBounds.X0);
                    else if (sectionAnnotationCrop is { } levelAnnotation) left = Math.Max(left, levelAnnotation.X0);
                    else if (fineSection && sectionCrop is { } modelEdge
                        && planeView is { ViewAnnotationCropActive: false })
                        left = Math.Max(left, modelEdge.X0
                            - ModelCropDatumMarginFeetOnPaper * FeetToMillimetres * (viewportScale ?? viewScale));
                }
                // A leader remains authored when both endpoints use the model extent.
                if (extent is { Overrides: 0, BubbleLeader: null }) continue;
                double headX = extent.Overrides == 0
                    ? Project(extent.BubbleLeader!.Anchor, H)
                    : datumOrigin + extent.BubbleEnd * FeetToMillimetres;
                if (!(headX > left)) continue;
                var line = new NativeLevelLine(left, headX, level.Y, headX, radius, null, head.SymbolId,
                    head.LevelLineCategory);
                if (extent.BubbleLeader is { } leader)
                {
                    double endX = Project(leader.End, H);
                    double endY = Project(leader.End, V);
                    var elbow = (X: Project(leader.Elbow, H), Y: Project(leader.Elbow, V));
                    double headY = Project(leader.Anchor, V);
                    if (Math.Abs(endY - level.Y) > 1 || Math.Abs(Project(leader.Anchor, H) - headX) > 1
                        || endX < left || elbow.X < endX || headX < elbow.X) continue;
                    if (Math.Abs(headY - level.Y) > 1 || Math.Abs(elbow.Y - level.Y) > 1)
                        line = line with { HeadY = headY, LineEnd = endX, Elbow = elbow };
                }
                nativeLevels.Add(level.Y, line);
                if (extent.Overrides == 0 && extent.BubbleEnd3d is double modelRight
                    && headX <= x1 && Math.Abs(left - x0) <= 1
                    && Math.Abs(datumOrigin + modelRight * FeetToMillimetres - x1) <= 1)
                    savedModelExtentHeads.Add((level.Plane.TypeId, x0, x1, headX));
            }
        }
        foreach (var level in defaultLevelHeads)
        {
            // Model-extent leaders can expose the shared head column even when straight levels have no view record.
            var heads = savedModelExtentHeads.Where(head => head.Type == level.Type
                && Math.Abs(head.Left - level.Left) <= 1 && Math.Abs(head.Right - level.Right) <= 1)
                .Select(head => head.Head).ToList();
            if (heads.Count >= 2 && heads.Max() - heads.Min() <= 1)
                nativeLevels.Add(level.Y, new NativeLevelLine(level.Left, heads[0], level.Y, heads[0],
                    level.Radius, null, level.SymbolId));
        }
        var grids = new List<(double X, string Name)>();
        var nativeGrids = new Dictionary<double, NativeGridLine>();
        bool modelCropDatums = fineSection && sectionCrop != null
            && planeView is { ViewAnnotationCropActive: false };
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Grids || hiddenElements?.Contains(element.Id) == true) continue;
            if (modelCropDatums && hiddenCategories?.Contains((int)BuiltInCategory.OST_Grids) == true) continue;
            if (element.Location is not { CurveType: "Line" } line) continue;
            double dx = line.EndPoint[0] - line.StartPoint[0], dy = line.EndPoint[1] - line.StartPoint[1];
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-9) continue;
            if (Math.Abs(dx / length * H[0] + dy / length * H[1]) > 0.2) continue;
            double x = (line.StartPoint[0] * H[0] + line.StartPoint[1] * H[1]) * FeetToMillimetres;
            grids.Add((x, element.Name ?? ""));
            if (planeView is { ViewOrigin.Length: 3 } && V[2] > 0.999
                && element.GridPlane is { Envelope.Length: 4 } gridPlane
                && document.RawData.DatumHeads?.GetValueOrDefault(element.TypeId) is { GridBubblePosition: 2 } head
                && CircleHeadRadius(document, head.SymbolId, "M_Grid Head - Circle") is double radius)
            {
                var extent = datumExtents?.Datums.GetValueOrDefault(element.Id);
                bool authored = extent is { Overrides: 0x20 or 0x30, BubbleLeader: null, FreeEndLeader: null,
                    FreeEnd3d: not null, BubbleEnd3d: not null };
                bool unboundedSection = fineSection && !detailPath && !stairsOnly && sectionCrop != null
                    && planeView.ViewAnnotationCropActive is false && extent == null;
                bool croppedDefault = modelCropDatums && extent == null;
                if (croppedDefault)
                {
                    if (line.StartPoint.Length < 3 || line.EndPoint.Length < 3) continue;
                    double startDepth = Project(line.StartPoint, D);
                    double endDepth = Project(line.EndPoint, D);
                    double sectionDepth = planeOrigin[0] * D[0] + planeOrigin[1] * D[1] + planeOrigin[2] * D[2];
                    if (sectionDepth < Math.Min(startDepth, endDepth) || sectionDepth > Math.Max(startDepth, endDepth))
                        continue;
                }
                if (!authored && !unboundedSection && !croppedDefault && elevationDatumBounds == null
                    && (detailPath || stairsOnly || viewScale < 100)
                    && (sectionAnnotationCrop == null || extent != null)) continue;
                var e = gridPlane.Envelope;
                double datumOrigin = Project(gridPlane.Origin, V);
                double u = Project(gridPlane.XVector, V);
                double v = Project(gridPlane.YVector, V);
                double bottom = datumOrigin + Math.Min(u * e[0], u * e[2]) + Math.Min(v * e[1], v * e[3]);
                double top = datumOrigin + Math.Max(u * e[0], u * e[2]) + Math.Max(v * e[1], v * e[3]);
                if (authored)
                {
                    // The stored 2D and 3D values share an origin, even when the detail view itself moved.
                    top += (extent!.BubbleEnd - extent.BubbleEnd3d!.Value) * FeetToMillimetres;
                    if (extent.Overrides == 0x30)
                        bottom += (extent.FreeEnd - extent.FreeEnd3d!.Value) * FeetToMillimetres;
                }
                else if (sectionAnnotationCrop is { } annotation
                    && !(fineSection && extent == null && sectionCrop != null))
                {
                    bottom = Math.Max(bottom, annotation.Y0);
                    top = Math.Min(top, annotation.Y1);
                }
                else if (elevationDatumBounds is { } elevationBounds && extent == null)
                {
                    bottom = Math.Max(bottom, elevationBounds.Y0);
                    top = Math.Min(top, elevationBounds.Y1);
                }
                // Model extents keep the model crop margin when the annotation crop is active, as the levels do.
                else if ((croppedDefault || sectionAnnotationCrop.HasValue) && sectionCrop is { } modelBounds)
                {
                    double margin = ModelCropDatumMarginFeetOnPaper * FeetToMillimetres * (viewportScale ?? viewScale);
                    bottom = Math.Max(bottom, modelBounds.Y0 - margin);
                    top = Math.Min(top, modelBounds.Y1 + margin);
                }
                else if (unboundedSection)
                {
                    // The default grid envelope includes the head above the end of the line.
                    top -= 2 * radius * (viewportScale ?? viewScale);
                }
                if (!double.IsFinite(bottom) || !double.IsFinite(top) || top <= bottom) continue;
                NativeGridLeader? gridLeader = null;
                if (overviewDatumCrop.HasValue
                    && extent is { Overrides: 0, FreeEndLeader: null,
                        BubbleLeader: { End.Length: 3, Elbow.Length: 3, Anchor.Length: 3 } leader }
                    && Math.Abs(Project(leader.End, D) - viewPlaneDepth) <= 1
                    && Math.Abs(Project(leader.Elbow, D) - viewPlaneDepth) <= 1
                    && Math.Abs(Project(leader.Anchor, D) - viewPlaneDepth) <= 1)
                {
                    double endY = Project(leader.End, V);
                    var elbow = (X: Project(leader.Elbow, H), Y: Project(leader.Elbow, V));
                    double headX = Project(leader.Anchor, H), headY = Project(leader.Anchor, V);
                    if (endY > bottom && elbow.Y > endY && headY > elbow.Y
                        && Math.Abs(Project(leader.End, H) - x) <= 1
                        && Math.Abs(elbow.X - headX) <= 1 && Math.Abs(headY - top) <= 1)
                    {
                        top = headY;
                        gridLeader = new NativeGridLeader(endY, elbow, headX);
                    }
                }
                nativeGrids.TryAdd(x, new NativeGridLine(bottom, top, radius, gridLeader, head.SymbolId));
            }
        }
        grids = grids.OrderBy(grid => grid.X).ToList();
        context = context.OrderByDescending(shape => shape.Depth).ToList();
        // Detail datums need authored ends or a decoded annotation crop. A detail without a model crop
        // also omits the level rows because their visible height is unknown.
        if (window != null || isDetail)
        {
            if (cropWindow == null) distinctLevels.Clear();
            grids.RemoveAll(grid => !nativeGrids.ContainsKey(grid.X));
        }
        // The grid bubbles print above the frame: without grids (a windowed detail) the frame ends at the model.
        if (grids.Count > 0) maxY += 4500;
        var detailBreaks = isDetail && cropWindow != null && planeView != null
            ? DetailAnnotations.BreakLines(document, planeView.Id, H, V) : null;
        var surfaceHatches = surfacePatterns.Count == 0 && dashedSurfacePatterns.Count == 0 && regionHatches == null
            ? null : new SurfaceHatches(
            planeOrigin[0] * H[0] + planeOrigin[1] * H[1] + planeOrigin[2] * H[2],
            planeOrigin[0] * V[0] + planeOrigin[1] * V[1] + planeOrigin[2] * V[2], surfacePatterns, dashedSurfacePatterns,
            UseClippedLines: opaqueFineSection && !detailPath, Regions: regionHatches);
        // shortcut: use wholly nearer masks for site meshes until their edges carry per-point depths.
        foreach (var group in viewLines.GroupBy(edge => edge.NearDepth))
            edges.AddRange(VisibleTerrainEdges(group, plantMasks.Where(mask => mask.Far < group.Key).Select(mask => mask.Points), []));
        // shortcut: the single-line pipes and ducts below name no element they belong to, so another service only hides
        // them and none of them becomes a hidden line. The duct ends of a Medium or Fine section name their duct.
        if (electricalPipes?.Edges is { Count: > 0 } pipeEdges)
            edges.AddRange(OccludeEdges(faces, faceOccluders, pipeEdges, keepWindowJambs: false,
                ignoreArchitecturalContext: true, mechanicalThroughContext: shadedElectricalView));
        // An engineering view shows its ducts through the building; other sections hide what lies behind it.
        if ((electricalDucts ?? ductEnds)?.Edges is { Count: > 0 } ductEdges)
            edges.AddRange(OccludeEdges(faces, faceOccluders, ductEdges, keepWindowJambs: false,
                ignoreArchitecturalContext: electricalDucts != null || engineeringSection,
                mechanicalThroughContext: shadedElectricalView, serviceHiddenLines: serviceHiddenLines,
                serviceGaps: serviceGaps, servicePlaneDepth: servicePlaneDepth));
        if (pipeCenterLines is { Count: > 0 })
            edges.AddRange(OccludeEdges(faces, faceOccluders, pipeCenterLines, keepWindowJambs: false,
                mechanicalThroughContext: shadedElectricalView));
        if (carrierLines?.Edges is { Count: > 0 } conduitEdges)
            edges.AddRange(OccludeEdges(faces, faceOccluders, conduitEdges, keepWindowJambs: false,
                ignoreArchitecturalContext: true, mechanicalThroughContext: shadedElectricalView));
        // Hidden lines of services pass behind the stair masks that occlusion left to the stair clip.
        if (serviceHiddenLines is { Count: > 0 })
            edges.AddRange(serviceHiddenLines.SelectMany(ClipAtStairs)
                .Select(edge => edge with { ViewLineStyleId = mepHiddenLineStyle }));
        // Keep layer edges out of the selection of coincident model edges.
        if (modelLayerEdges != null) edges.AddRange(modelLayerEdges);
        if (clippedCalloutWalls.Count > 0)
        {
            // Adding the split spans earlier can change the selection of unrelated coincident edges.
            edges.RemoveAll(edge => (edge.Unsliced ?? edge) is var whole && IsSlopingWall(whole)
                && clippedCalloutWalls.Contains((ProjectedEdgeKey(whole.X1, whole.Y1, whole.X2, whole.Y2),
                    whole.MidDepth)));
            var visibleSlopes = OccludeEdges(faces, faceOccluders, calloutWallSpans, keepWindowJambs: false,
                useDetailPlaneDepth: detailWallOccluders != null);
            edges.AddRange(MergeOverlaps(visibleSlopes.SelectMany(ClipAtStairs).SelectMany(ClipAtRailings).ToList()));
        }
        if (cutFaces is { Count: > 0 })
        {
            bool BehindCap(CollectedEdge edge) =>
                edge.FaceA >= 0 && !edge.IsCut && (edge.NearDepth > viewPlaneDepth + 1
                    // A projected stair edge can start at the cut plane and recede behind a cut riser.
                    || hasClosedStairCut && IsStairBodyCategory(edge.CategoryId)
                        && edge.NearDepth >= viewPlaneDepth - 1e-6 && edge.MidDepth > viewPlaneDepth + 1);
            var visible = VisibleTerrainEdges(edges.Where(BehindCap), cutFaces, [], coverBoundary: false).ToList();
            edges.RemoveAll(edge => BehindCap(edge));
            edges.AddRange(visible);
        }
        List<(double X, double Y)>? soilReceiver = null;
        if (shadows != null && groundHatch != null && shadowTerrainCrop is { } soilBounds)
            soilReceiver = shadows.AddSoilCutReceiver(soilBounds, viewPlaneDepth, groundHatch.BaseY);
        var castShadows = shadows?.Project(viewPlaneDepth);
        if (groundHatch != null && soilReceiver != null && castShadows?.Remove(soilReceiver, out var soilShadow) == true)
            groundHatch = groundHatch with { Shadow = soilShadow };
        if (terrainOcclusion != null)
        {
            if (terrainMaskCrop.HasValue) terrainOcclusion.Sort();
            edges = terrainOcclusion.ClipEdges(edges, cut);
        }
        if (patternedOverviewElevation && plantingOutlines != null)
            edges = plantingOutlines.ClipProjectedEdges(edges);
        if (elevationTubes.Count > 0)
        {
            var visible = OccludeEdges(faces, faceOccluders, [.. tubeSourceFaces.Keys], keepWindowJambs: false,
                patternedOverviewElevation: patternedOverviewElevation, analyticEdgeFaces: tubeSourceFaces);
            if (terrainOcclusion != null) visible = terrainOcclusion.ClipEdges(visible, cut: false, requireFace: false);
            var inked = edges.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            var exposed = visible.GroupBy(edge => edge.NearDepth)
                .SelectMany(group => VisibleTerrainEdges(group,
                    plantMasks.Where(mask => mask.Far < group.Key).Select(mask => mask.Points), [])).ToList();
            foreach (var edge in ConsolidateCoincident(exposed, strokeWidth: strokeWidth,
                isometricStandIn: isometricStandIn, strokeOf: strokeOf))
                if (inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2))) edges.Add(edge);
        }
        if (sectionBillboards.Count > 0)
        {
            var points = sectionBillboards.SelectMany(ring => ring).ToArray();
            double left = points.Min(point => point.X), right = points.Max(point => point.X);
            double bottom = points.Min(point => point.Y), top = points.Max(point => point.Y);
            bool BehindBillboard(CollectedEdge edge) => edge.FaceA >= 0 && !edge.IsCut
                && edge.ViewLineStyleId == 0 && edge.MidDepth >= viewPlaneDepth
                && Math.Min(edge.X1, edge.X2) < right && Math.Max(edge.X1, edge.X2) > left
                && Math.Min(edge.Y1, edge.Y2) < top && Math.Max(edge.Y1, edge.Y2) > bottom;
            var visible = VisibleTerrainEdges(edges.Where(BehindBillboard), sectionBillboards, [],
                coverBoundary: false).ToList();
            edges.RemoveAll(edge => BehindBillboard(edge));
            edges.AddRange(visible);
        }
        // Removing seams earlier can change which other coincident model edge is selected.
        if (railSeams is { Count: > 0 })
            edges.RemoveAll(edge => !edge.IsCut && edge.ViewLineStyleId == 0 && IsRailingCategory(edge.CategoryId)
                && railSeams.Contains(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)));
        var siteOutlines = siteObjects.Count == 0 ? null : siteObjects.SelectMany(site =>
            VisibleTerrainEdges(site.Edges, plantMasks.Where(mask => mask.Far < site.Near).Select(mask => mask.Points)
                .Concat(site.ClipByDepth
                    ? siteModelMasks.Where(mask => mask.Near >= viewPlaneDepth
                        && (site.SolidFar is double far ? mask.Near <= far : mask.Far < site.Near))
                        .Select(mask => mask.Points)
                    : faces.Select(face => face.Points)), [], openings: site.ClipByDepth ? paintOpenings : null)).ToList();
        if (plantingOutlines != null || terrainOutlines != null)
        {
            var ground = groundHatch != null ? GroundSpans(groundHatch, groundHatch.BaseY).ToList() : [];
            var terrain = terrainOutlines?.Project(ground) ?? [];
            if (cut) terrain = MergeOverlaps(terrain.ToList());
            var outlines = plantingOutlines != null ? MergeOverlaps(plantingOutlines.Project(ground).ToList()) : [];
            outlines.AddRange(terrain);
            if (outlines.Count > 0) (siteOutlines ??= []).AddRange(outlines);
        }
        if (cropWindow is { } finalCrop)
        {
            // Layer boundaries and roof-wall seams can be derived from full host rings after the faces were clipped.
            edges = edges.Select(edge => ClipCollectedEdge(edge, finalCrop)).OfType<CollectedEdge>().ToList();
        }
        if (edges.Exists(edge => edge.WallOpening))
        {
            // The roof or framing can already ink the same projected reveal from another depth.
            var inked = edges.Where(edge => !edge.WallOpening)
                .Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            edges.RemoveAll(edge => edge.WallOpening
                && !inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)));
        }
        var foundationClips = belowBaseWallFaces is { Count: > 0 } ? FindFoundationClips(belowBaseWallFaces) : null;
        HashSet<List<(double X, double Y)>>? terrainShadedPanes = null;
        if (terrainPaneReceivers is { Count: > 0 })
        {
            var terrain = context.Where(face => face.Terrain).Select(face => face.Points).ToArray();
            foreach (var (pane, receiver) in terrainPaneReceivers)
            {
                double left = pane.Min(point => point.X), right = pane.Max(point => point.X);
                double bottom = pane.Min(point => point.Y), top = pane.Max(point => point.Y);
                // This ground contribution is visible where the terrain projects into the height of the pane.
                if (!terrain.Any(ring => Math.Abs(PlanPrinter.SignedArea(ClipToWindow(ring, left, right, bottom, top))) > 1e-6))
                    continue;
                (terrainShadedPanes ??= []).Add(pane);
                ambient!.AddReceiver(pane, paintOpenings.GetValueOrDefault(pane), receiver.Origin, receiver.Normal,
                    receiver.Gray, sampleTerrainToSectionPlane: true, terrainLightingOnly: true);
            }
        }
        var ambientTones = ambient?.Calculate(paintDetailCuts || regularFineSection ? cutFaces : null,
            viewPlaneDepth, windowGlass: terrainShadedPanes, receiverClips: foundationClips)
            ?? overviewTerrainAmbient?.Calculate(cutDepth: viewPlaneDepth, windowGlass: overviewGlassPanes);
        var screenCasters = screenPaneOwners ?? overviewWallCasters;
        var screenTones = screenCasters is { Count: > 0 } && screenWallReceivers is { Count: > 0 }
            && (overviewWallCasters != null ? sectionTerrainCrop : sectionCrop) is { } screenCrop
            ? new ScreenSpaceShadows(screenCrop, viewportScale ?? viewScale, overviewWallCasters != null ? overviewLight : ambientFraction)
                .Calculate(faces, faceOccluders.Select(owner => owner.ElementId).ToArray(), paintOpenings,
                    screenCasters, screenWallReceivers, ambientTones)
            : null;
        if (belowBaseWallFaces is { Count: > 0 })
        {
            var merged = screenTones?.ToDictionary() ?? [];
            foreach (var (wall, foundation) in belowBaseWallFaces)
            {
                if (ReferenceEquals(wall, foundation)) continue;
                var visible = foundationClips?.GetValueOrDefault(foundation);
                if (visible is { Count: 0 }) continue;
                merged[wall] = ambientTones?.GetValueOrDefault(foundation)
                    ?? new AmbientPatch(new PdfRasterImage(1, 1, [255, 255, 255]),
                        foundation.Min(p => p.X), foundation.Min(p => p.Y),
                        foundation.Max(p => p.X), foundation.Max(p => p.Y), VisibleRegions: visible);
            }
            screenTones = merged;
        }
        if (obliqueWallReceivers is { Count: > 0 } && overviewWallCasters is { Count: > 0 }
            && sectionTerrainCrop is { } obliqueCrop)
        {
            var owners = faceOccluders.Select(face => face.ElementId).ToArray();
            var casters = new HashSet<int>(overviewWallCasters);
            for (int i = 0; i < faces.Count; i++)
                if (obliqueWallReceivers.ContainsKey(faces[i].Points)) casters.Remove(owners[i]);

            var obliqueTones = new ScreenSpaceShadows(obliqueCrop, viewportScale ?? viewScale, overviewLight)
                .Calculate(faces, owners, paintOpenings, casters, obliqueWallReceivers, ambientTones,
                    baseFills: faceFills, faceDepths: faceOccluders.Select(face => face.DepthPlane).ToArray());
            if (obliqueTones != null)
            {
                var merged = screenTones?.ToDictionary() ?? [];
                foreach (var (wall, tone) in obliqueTones) merged[wall] = tone;
                screenTones = merged;
            }
        }
        if (overviewGlassPanes is { Count: > 0 } && ambientTones != null)
        {
            var merged = screenTones?.ToDictionary() ?? [];
            foreach (var pane in overviewGlassPanes)
            {
                if (!modelHatches.ContainsKey(pane) || !ambientTones.TryGetValue(pane, out var tone)) continue;
                (detailGlass ??= [])[pane] = (overviewGlassGray, 1);
                merged[pane] = tone;
            }
            screenTones = merged;
        }
        if (screenFloorOwners is { Count: > 0 } && patternedWallReceivers is { Count: > 0 }
            && sectionCrop is { } floorScreenCrop)
        {
            // On patterned wall finishes the floor's visible silhouette supplies its shading.
            var casters = new HashSet<int>(screenFloorOwners);
            if (screenPaneOwners != null) casters.UnionWith(screenPaneOwners);
            var floorTones = new ScreenSpaceShadows(floorScreenCrop, viewportScale ?? viewScale, ambientFraction)
                .Calculate(faces, faceOccluders.Select(owner => owner.ElementId).ToArray(), paintOpenings,
                    casters, patternedWallReceivers, ambientTones, baseFills: faceFills);
            var merged = screenTones?.ToDictionary() ?? [];
            foreach (var wall in patternedWallReceivers.Keys)
            {
                if (floorTones?.GetValueOrDefault(wall) is { } floorTone) merged[wall] = floorTone;
                else merged.Remove(wall);
            }
            screenTones = merged;
        }
        if (projectedFinishReceivers is { Count: > 0 } && projectedFinishWallOwners is { Count: > 0 }
            && sectionCrop is { } finishScreenCrop)
        {
            // A visible wall can shade an inward finish beyond the reach of the local contact rays.
            var owners = faceOccluders.Select(face => face.ElementId).ToArray();
            for (int i = 0; i < faces.Count; i++)
                if (projectedFinishReceivers.ContainsKey(faces[i].Points)) projectedFinishWallOwners.Remove(owners[i]);
            var finishTones = new ScreenSpaceShadows(finishScreenCrop, viewportScale ?? viewScale, ambientFraction)
                .Calculate(faces, owners, paintOpenings, projectedFinishWallOwners, projectedFinishReceivers, ambientTones,
                    baseFills: faceFills, faceDepths: faceOccluders.Select(face => face.DepthPlane).ToArray());
            if (finishTones != null)
            {
                var merged = screenTones?.ToDictionary() ?? [];
                foreach (var (finish, tone) in finishTones) merged[finish] = tone;
                screenTones = merged;
            }
        }
        if (fullCalloutPanes && paneReceivers is { Count: > 0 })
        {
            // These callouts collect the full section. Sample the opaque geometry already in its projected scene.
            for (int i = 0; i < faces.Count; i++)
            {
                var (ring, depth, _) = faces[i];
                var owner = faceOccluders[i];
                if (owner.Transparent || faceFills.TryGetValue(ring, out var fill) && fill == null) continue;
                paneCasters!.Add((ring, depth, owner.ElementId, paintOpenings.GetValueOrDefault(ring)));
            }
        }
        if (paneReceivers is { Count: > 0 } && paneCasters is { Count: > 0 } && sectionCrop is { } paneCrop)
        {
            var projected = paneCasters.Select(caster => (caster.Points, caster.Depth, false)).ToList();
            projected.AddRange(paneReceivers.Select(pane => (pane.Key, pane.Value, false)));
            var owners = paneCasters.Select(caster => caster.Owner)
                .Concat(Enumerable.Repeat(0, paneReceivers.Count)).ToArray();
            var openings = paneCasters.Where(caster => caster.Holes is { Count: > 0 })
                .ToDictionary(caster => caster.Points, caster => caster.Holes!);
            foreach (var pane in paneReceivers.Keys)
                if (paintOpenings.TryGetValue(pane, out var holes)) openings.Add(pane, holes);
            // Projected decks and railings can shade panes through the crop boundary.
            double margin = ScreenSpaceShadows.PaperRadius * lineScale;
            const double baseGray = 253 / 255d;
            var paneTones = new ScreenSpaceShadows((paneCrop.X0 - margin, paneCrop.Y0 - margin,
                paneCrop.X1 + margin, paneCrop.Y1 + margin), lineScale, ambientFraction)
                .Calculate(projected, owners, openings, paneCasters.Select(caster => caster.Owner).ToHashSet(),
                    paneReceivers, null, defaultGray: baseGray);
            if (paneTones != null)
            {
                var merged = screenTones?.ToDictionary() ?? [];
                foreach (var (pane, patch) in paneTones)
                {
                    (detailGlass ??= [])[pane] = (baseGray, 1);
                    merged[pane] = patch;
                }
                screenTones = merged;
            }
        }
        if (regularFineSection && detailGlass is { Count: > 0 })
        {
            for (int i = 0; i < faces.Count; i++)
            {
                var (points, depth, _) = faces[i];
                if (!faceOccluders[i].RevealsBacking || !detailGlass.TryGetValue(points, out var pane)
                    || pane.Opacity <= 0) continue;
                edges = TintEdgesBehindPane(edges, points, depth, pane.Opacity, paintOpenings);
            }
        }
        // The cut flag has done its geometric work; what Revit never cuts draws with the projection pen.
        for (int i = 0; i < edges.Count; i++)
            if (edges[i].IsCut && PenWidths.NeverCuts(document, edges[i].CategoryId))
                edges[i] = edges[i] with { IsCut = false };
        if (fixturePadContacts.Count > 0)
            edges = ApplyFixturePadContacts(edges, fixturePadContacts);
        // Visibility uses face indices in collection order. Reorder the fills only for painting.
        // Stable at each depth. Shaded electrical views paint equipment and duct caps over muted context.
        var painted = shadedElectricalView
            ? faces.Select((face, index) => (Face: face,
                    Foreground: IsBuildingService(faceOccluders[index].CategoryId)
                        || viewDetail == 1 && faceOccluders[index].CategoryId
                            is (int)BuiltInCategory.OST_ConduitFitting or (int)BuiltInCategory.OST_ConduitDrop
                                or (int)BuiltInCategory.OST_ConduitRiseDrop or (int)BuiltInCategory.OST_CableTrayDrop
                                or (int)BuiltInCategory.OST_CableTrayRiseDrop
                        || (electricalDucts ?? ductEnds)?.Caps.ContainsKey(faceOccluders[index].ElementId) == true))
                .OrderBy(item => item.Foreground).ThenByDescending(item => item.Face.Depth)
                .Select(item => item.Face).ToList()
            : PaintOrder(faces, faceOccluders.Select(owner => (owner.ElementId, owner.Transparent)).ToList(), turnedAwayFaces);
        var visiblePlantTones = ElevationShadows.VisiblePlantTones(plantFacets, plantTones, out var plantPanels);
        var plantTerrainTones = plantTerrain is { Count: > 0 } && visiblePlantTones is { Count: > 0 }
            && sectionTerrainCrop is { } plantCrop
            ? ScreenSpaceShadows.PlantTerrainTones(plantCrop, plantTerrain, visiblePlantTones) : null;
        var plantPanelBlends = sectionTerrainCrop is { } panelCrop && plantPanels.Count != 0
            ? plantPanels.Values.Select(panels =>
                ScreenSpaceShadows.BlendPlantPanels(panelCrop, lineScale, panels, plantTerrainTones))
                .OfType<BillboardTone>().ToList() : null;
        if (sectionSiteFills != null && sectionSiteOutlines.Count > 0)
            foreach (var ring in terrainSectionMasks)
            {
                var (x, y) = ring[0];
                var corner = Enumerable.Range(0, 3)
                    .Select(i => x * H[i] + y * V[i] + viewPlaneDepth * D[i]).ToArray();
                sectionSiteFills.AddCover(ring, D, corner, viewPlaneDepth, null);
            }
        return new ElevationContent(painted, distinctLevels, grids, context, edges, minX, minY, maxX, maxY,
            groundHatch, nativeLevels, nativeGrids, insulationLines, detailBreaks, layerHatches,
            CircularAnnotations.Project(document, planeView?.Id, H, V), surfaceHatches,
            modelHatches.Count > 0 ? modelHatches : null, castShadows, skyGradient,
            siteSilhouettes is { Count: > 0 } ? siteSilhouettes : null,
            opaqueSection && (drawGround && !detailPath || paintDetailCuts && ambient != null),
            siteOutlines,
            paintOpenings.Count > 0 ? paintOpenings : null, shadows?.ClipSiteFacets(castShadows),
            DetailCutFaces: cutFaces is { Count: > 0 } ? cutFaces : null,
            Glazing: glazing is { HasPanes: true } ? glazing : null,
            AmbientTones: ambientTones,
            FaceFills: faceFills.Count > 0 ? faceFills : null,
            DetailGlass: detailGlass is { Count: > 0 } ? detailGlass : null,
            TerrainClippedFaces: terrainOcclusion?.ClippedFaces(),
            WallClippedFaces: wallPaintVisibility?.ClippedFaces(),
            KeepDoorDepths: keepDoorDepths,
            SectionBillboards: sectionBillboards.Count > 0 ? sectionBillboards : null,
            PlantTones: visiblePlantTones,
            PlantTerrainTones: plantTerrainTones,
            PlantPanelBlends: plantPanelBlends,
            ScreenTones: screenTones,
            Reinforcement: !hideModel && cut && planeView?.ViewCrop is { Active: true } barCrop
                && SheetComposer.ViewBasisMatches(planeView, barCrop)
                ? CollectSectionRebar(document, H, V, D, viewPlaneDepth, farClipDepth,
                    SheetComposer.CropContentRect(barCrop), hiddenElements, hiddenCategories)
                : null,
            EngineeringHiddenLine: engineeringHiddenLine, ZoneBoundaries: zoneBoundaries,
            ShadedElectricalView: shadedElectricalView,
            SolidSurfaces: solidSurfaces.Count > 0 ? solidSurfaces : null,
            SolidCuts: solidCuts.Count > 0 ? solidCuts : null,
            WhiteSiteSilhouettes: projectFineSectionEntourage,
            AmbientSiteCylinders: ambientSiteCylinders is { Count: > 0 } ? ambientSiteCylinders : null,
            FurnitureAmbientSurfaces: furnitureAmbientSurfaces is { Count: > 0 } ? furnitureAmbientSurfaces : null,
            BillboardTones: billboardFills?.Project(ambientTones),
            SectionSite: sectionSiteFills?.ProjectSolids(sectionSiteOutlines, terrainOcclusion?.Facets),
            SiteSolidShadows: siteSolidShadows,
            CoarseReinforcement: viewDetail == 1);

        Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>> FindFoundationClips(
            Dictionary<List<(double X, double Y)>, List<(double X, double Y)>> foundations)
        {
            var bounds = Bounds(foundations.Values.SelectMany(points => points));
            bool Overlaps(List<(double X, double Y)> ring)
            {
                var area = Bounds(ring);
                return area.X0 < bounds.X1 && area.X1 > bounds.X0 && area.Y0 < bounds.Y1 && area.Y1 > bounds.Y0;
            }

            var covers = new List<ElevationShadows.VisibleFacet>();
            for (int i = 0; i < faces.Count; i++)
            {
                var (ring, depth, _) = faces[i];
                var cover = faceOccluders[i];
                if (cover.Transparent || cover.RevealsBacking
                    || faceFills.TryGetValue(ring, out var fill) && fill == null
                    || detailGlass?.TryGetValue(ring, out var glass) == true && glass.Opacity < 1
                    || !Overlaps(ring)) continue;
                var plane = cover.DepthPlane;
                ElevationShadows.AddProjectedFacets(covers, ring, plane?.Dx ?? 0, plane?.Dy ?? 0,
                    plane?.OriginDepth ?? depth, paintOpenings.GetValueOrDefault(ring));
            }
            foreach (var cap in cutFaces ?? [])
                if (Overlaps(cap))
                    ElevationShadows.AddProjectedFacets(covers, cap, 0, 0, viewPlaneDepth, null);

            var sorted = covers.OrderBy(facet => facet.Bounds.X0).ToArray();
            var clips = new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>();
            for (int i = 0; i < faces.Count; i++)
            {
                if (!foundations.TryGetValue(faces[i].Points, out var foundation)) continue;
                var plane = faceOccluders[i].DepthPlane;
                if (plane == null) continue;
                var receiver = new List<ElevationShadows.VisibleFacet>();
                ElevationShadows.AddProjectedFacets(receiver, foundation, plane.Dx, plane.Dy, plane.OriginDepth, null);
                var visible = receiver.SelectMany(facet => ElevationShadows.VisibleParts(facet, sorted)).ToList();
                if (!visible.SequenceEqual(receiver.Select(facet => facet.Points)))
                    clips.Add(foundation, visible);
            }
            return clips;
        }

        System.Numerics.Vector3 AmbientVector(double[] point, double units) =>
            new((float)Project(point, H, units), (float)Project(point, V, units), (float)Project(point, D, units));

        int StairAssembly(int id) =>
            document.GetElement(id)?.SerializedOwningElementId is > 0 and int owner
            && document.GetElement(owner)?.CategoryId == (int)BuiltInCategory.OST_Stairs ? owner : id;

        static bool PlacedSiteElement(Element element) => !element.IsDiscovered
            && element.SerializedUnplacedOwnerId is not > 0 && element.NativeIsSymbol != true
            && !element.RootClassIs("FamilySymbol");

        bool HasCompleteCurtainCut(Element host, GeometryData geometry, List<Element> panels)
        {
            if (host.Location is not { CurveType: "Line", Direction.Length: 3 } axis
                || Math.Abs(Project(axis.Direction!, D, 1)) < 1 - 1e-9
                || ClosedSectionRings(geometry.Faces, planeOrigin, D, H, V, requireClosed: true)
                    .Take(2).ToArray() is not [var coarseCut]) return false;

            var glass = panels.Where(panel => panel.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels)
                .SelectMany(PartCuts).ToList();
            if (glass.Count == 0) return false;
            cutCurtainMullions ??= document.Elements.Where(part => part.CategoryId == (int)BuiltInCategory.OST_CurtainWallMullions
                && part.SerializedCurtainHostId is > 0).ToLookup(part => part.SerializedCurtainHostId!.Value);

            // The glass can be inset from the fallback wall. Compare the height of the cut profiles.
            var coverage = JoinStretches(glass.Concat(cutCurtainMullions[host.Id].SelectMany(PartCuts))
                .Select(ring => (ring.Min(p => p.Y), ring.Max(p => p.Y))));
            double bottom = coarseCut.Min(p => p.Y), top = coarseCut.Max(p => p.Y);
            return coverage.Any(span => span.From <= bottom + 1e-6 && span.To >= top - 1e-6);

            IEnumerable<List<(double X, double Y)>> PartCuts(Element part)
                => part.SerializedCurtainHostId == host.Id && PlacedSiteElement(part)
                    && (part.CategoryId is not int category || hiddenCategories?.Contains(category) != true)
                    && hiddenElements?.Contains(part.Id) != true
                    && part.Geometry is { UnresolvedSymbol: false, PlacedSymbolBox: false, PlacedSymbolClipped: false,
                        BrepSolids: [{ IsClosed: true } solid] } body && solid.FaceIndices.Count == body.Faces.Count
                    && SpansSectionPlane(body.Faces, D, viewPlaneDepth)
                    && !body.Faces.Any(face => MeshHiddenInView(document, face, hiddenCategories))
                    ? ClosedSectionRings(body.Faces, planeOrigin, D, H, V, requireClosed: true) : [];
        }

        bool HasResolvedExtrusionPlacement(Element element, Element family)
            => element.RootClassIs("ExtrusionElem")
                && family.SerializedOwningElementId is > 0 and int symbolId
                && document.GetElement(symbolId) is { SerializedOwningElementId: > 0 and int instanceId } symbol
                && symbol.RootClassIs("FamilySymbol")
                && document.GetElement(instanceId) is { Geometry: { Faces.Count: > 0, UnresolvedSymbol: false,
                    PlacedSymbolBox: false, PlacedSymbolClipped: false } } instance
                && instance.RootClassIs("FamilyInstance") && instance.TypeId == symbolId && PlacedSiteElement(instance);

        bool HasEdgeOnRoofGlazing(List<GeoFace> geometryFaces)
        {
            bool hasPane = false;
            foreach (var face in geometryFaces)
            {
                // The thickness of the pane has vertical faces even when the pane itself is seen edge-on.
                if (!face.PlaneSurface || Math.Abs(face.Normal[2]) <= 1e-9
                    || document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                        ?.SerializedMaterialTransparency is not > 0)
                    continue;
                if (Math.Abs(Project(face.Normal, D, 1)) > 1e-9) return false;
                hasPane = true;
            }
            return hasPane;
        }

        bool HasGlazingPattern(GeoFace face) =>
            (face.RenderStyleId ?? face.NestedRenderStyleId) is > 0 and int material
            && document.GetElement(material)?.SerializedMaterialTransparency is > 0
            && document.RawData.MaterialPatterns?.TryGetValue(material, out var pattern) == true
            && pattern.SurfacePatternColor == 0 && pattern.SurfacePatternId == face.ModelPattern?.PatternId;

        static bool RectanglesOverlap(List<(double X, double Y)> a, List<(double X, double Y)> b) =>
            Math.Min(a.Max(point => point.X), b.Max(point => point.X))
                - Math.Max(a.Min(point => point.X), b.Min(point => point.X)) > 1e-6
            && Math.Min(a.Max(point => point.Y), b.Max(point => point.Y))
                - Math.Max(a.Min(point => point.Y), b.Min(point => point.Y)) > 1e-6;

        List<(double X, double Y)> ProjectRing(List<double[]> vertices)
        {
            var ring = vertices.Select(p => p.Select(value => value * FeetToMillimetres).ToArray()).ToList();
            if (cut || drawTerrainCut || shadedElectricalView) ring = ClipBehind(ring, planeOrigin, D);
            if (farClipDepth is double ringBound) ring = ClipToDepth(ring, D, ringBound).Ring;
            var points = ring.Select(p => (X: Project(p, H, 1), Y: Project(p, V, 1))).ToList();
            return cropWindow is { } crop ? ClipToWindow(points, crop.X0, crop.X1, crop.Y0, crop.Y1) : points;
        }

        IEnumerable<List<(double X, double Y)>> ProjectOpenings(GeoFace face)
        {
            foreach (var hole in face.InnerVertices ?? [])
            {
                if (hole.Count < 3 || hole.Any(point => point.Length != 3 || !point.All(double.IsFinite))) continue;
                var points = ProjectRing(hole);
                if (points.Count >= 3 && Math.Abs(PlanPrinter.SignedArea(points)) > 1e-6) yield return points;
            }
        }

        IEnumerable<(List<double[]> Ring, List<(double X, double Y)> Points, bool[] IncomingEdges)>
            ProjectOpeningEdges(List<List<double[]>> holes, bool wallProfile, bool clipAtNearPlane = true)
        {
            foreach (var hole in holes)
            {
                if (hole.Count < 3 || hole.Any(point => point.Length != 3 || !point.All(double.IsFinite))) continue;
                // A sloped profile has a boundary distinct from the orthogonal frames projected over wall openings.
                if (wallProfile && !HasSlopedSide(hole)) continue;
                var clips = hole.Select(point => (Point: point.Select(value => value * FeetToMillimetres).ToArray(), IncomingEdge: true))
                    .ToList();
                if (clipAtNearPlane && (cut || wallProfile && drawTerrainCut) && planeOrigin.Length == 3)
                    clips = ClipHalfPlane3(clips, point => Project(point, D, 1) - viewPlaneDepth);
                if (farClipDepth is double far)
                    clips = ClipHalfPlane3(clips, point => far - Project(point, D, 1));
                var ring = clips.Select(vertex => vertex.Point).ToList();
                var incoming = clips.Select(vertex => vertex.IncomingEdge).ToArray();
                var projected = ring.Select(point => (X: Project(point, H, 1), Y: Project(point, V, 1))).ToList();
                if (projected.Count >= 3 && Math.Abs(PlanPrinter.SignedArea(projected)) > 1e-6)
                    yield return (ring, projected, incoming);
            }

            bool HasSlopedSide(List<double[]> hole)
            {
                for (int i = 0; i < hole.Count; i++)
                {
                    var a = hole[i];
                    var b = hole[(i + 1) % hole.Count];
                    if (Math.Abs(Project(a, H) - Project(b, H)) > 1e-6
                        && Math.Abs(Project(a, V) - Project(b, V)) > 1e-6) return true;
                }
                return false;
            }
        }

        void OrderRoofLayerPaint(List<(int Index, GeoFace Face)> roofLayers)
        {
            foreach (var (index, exterior) in roofLayers)
            {
                var patterned = faces[index];
                if (!modelHatches.ContainsKey(patterned.Points) || exterior.GeometryNode == 0) continue;
                double nd = Project(D, exterior.Normal, 1);
                if (Math.Abs(nd) < 1e-6) continue;
                double exteriorPlane = Project(exterior.OuterVertices![0], exterior.Normal);
                foreach (var (otherIndex, other) in roofLayers)
                {
                    if (other.GeometryNode != exterior.GeometryNode
                        || Math.Abs(other.Normal[0] + exterior.Normal[0])
                            + Math.Abs(other.Normal[1] + exterior.Normal[1])
                            + Math.Abs(other.Normal[2] + exterior.Normal[2]) > 1e-6) continue;
                    double gap = (Project(other.OuterVertices![0], exterior.Normal) - exteriorPlane) / nd;
                    var underside = faces[otherIndex];
                    if (gap <= 1 || underside.Depth > patterned.Depth) continue;
                    // Different extents can reverse the mean depths of parallel skins of the same solid.
                    faces[otherIndex] = (underside.Points, patterned.Depth + gap, underside.Outline);
                }
            }
        }
    }

    private static bool IsProjectedRectangle(List<(double X, double Y)> points) =>
        points.Count == 4 && Math.Abs(PlanPrinter.SignedArea(points)) > 1e-6
        && points.Zip(points.Skip(1).Append(points[0])).All(edge =>
            Math.Abs(edge.First.X - edge.Second.X) < 1e-6 || Math.Abs(edge.First.Y - edge.Second.Y) < 1e-6);

    private static bool ClipLevelToSection(GridPlaneData plane, double[] sectionOrigin, double[] horizontal,
        double left, double right, out double start, out double end)
    {
        double u0 = Project(sectionOrigin, plane.XVector, 1) - Project(plane.Origin, plane.XVector);
        double v0 = Project(sectionOrigin, plane.YVector, 1) - Project(plane.Origin, plane.YVector);
        double alongU = Project(horizontal, plane.XVector, 1), alongV = Project(horizontal, plane.YVector, 1);
        double originX = Project(sectionOrigin, horizontal, 1);
        left -= originX;
        right -= originX;
        double[] envelope = plane.Envelope;
        start = end = 0;
        if (!ClipSegment(u0 + left * alongU, v0 + left * alongV, u0 + right * alongU, v0 + right * alongV,
            envelope[0] * FeetToMillimetres, envelope[1] * FeetToMillimetres,
            envelope[2] * FeetToMillimetres, envelope[3] * FeetToMillimetres,
            out double u1, out double v1, out double u2, out double v2)) return false;
        double datumX = Project(plane.Origin, horizontal);
        start = datumX + u1 * alongU + v1 * alongV;
        end = datumX + u2 * alongU + v2 * alongV;
        return end > start && double.IsFinite(end - start);
    }

    /// <summary>Whether the extent of a level reaches the volume a section shows, which starts at the plane of the
    /// section (a depth in millimetres along the direction the section looks) and ends at its far clip when it has
    /// one. A level whose plane is not decoded is taken to reach it.</summary>
    internal static bool LevelExtentMeetsPlane(GridPlaneData? plane, double[] direction, double planeDepth,
        double? farDepth)
    {
        if (plane is not { Envelope.Length: 4, Origin.Length: 3, XVector.Length: 3, YVector.Length: 3 }) return true;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        for (int corner = 0; corner < 4; corner++)
        {
            double u = plane.Envelope[corner == 0 || corner == 3 ? 0 : 2];
            double v = plane.Envelope[corner < 2 ? 1 : 3];
            double depth = Project([plane.Origin[0] + u * plane.XVector[0] + v * plane.YVector[0],
                plane.Origin[1] + u * plane.XVector[1] + v * plane.YVector[1],
                plane.Origin[2] + u * plane.XVector[2] + v * plane.YVector[2]], direction);
            lo = Math.Min(lo, depth);
            hi = Math.Max(hi, depth);
        }
        return !double.IsFinite(lo) || !double.IsFinite(hi)
            || (hi >= planeDepth - 1 && (farDepth is not double far || lo <= far + 1));
    }

    internal static double? CircleHeadRadius(RvtDocument document, int symbolId, string familyName)
    {
        if (document.RawData.CircularDatumHeadRadiiFeet?.GetValueOrDefault(symbolId) is > 0 and double radius)
            return radius * FeetToMillimetres;
        var family = document.GetElement(symbolId);
        if (family is not { FamilyName: var name, BoundingBox: { Length: 6 } box } || name != familyName) return null;
        double width = (box[3] - box[0]) * FeetToMillimetres;
        double height = (box[4] - box[1]) * FeetToMillimetres;
        return height > 0 && Math.Abs(width - height) < 0.01 ? height / 2 : null;
    }

    /// <summary>A projected edge for inking: its ends in view millimetres, the painter's depth of its face,
    /// the depth of its midpoint for occlusion, the incident faces (FaceB is -1 when single), its plane key
    /// for coplanar merging, whether the section cut created it (inked with its own category's cut pen;
    /// other edges use the projection pen), and the category of the face it came from.</summary>
    internal sealed record CollectedEdge(double X1, double Y1, double X2, double Y2, double Depth, double MidDepth,
        int FaceA, int FaceB, long Nx, long Ny, long Nz, long Off, bool IsCut = false, int CategoryId = 0,
        double? NearDepth = null)
    {
        internal int ViewLineStyleId { get; init; }
        /// <summary>The line style of the subcategory whose pen inks this projected edge; 0 for the category's.</summary>
        internal int PenStyleId { get; init; }
        /// <summary>A view line printed with the thinnest pen instead of the pen of its style.</summary>
        internal bool Hairline { get; init; }
        internal double PaneTransmission { get; init; } = 1;
        internal CollectedEdge? UnclippedViewLine { get; init; }
        /// <summary>For a piece that occlusion cut out of an edge, that whole edge.</summary>
        internal CollectedEdge? Unsliced { get; init; }
        internal (int Ring, int Segment)? SourceRingEdge { get; init; }
        internal int? SilhouetteOwnerId { get; init; }
        internal SmoothSurface? FixtureCylinder { get; init; }
        internal bool SharedWindowFrameEdge { get; init; }
        internal bool WallOpening { get; init; }
        internal int TerrainSoilSide { get; init; }
        /// <summary>The circle a chord of a round cut lies on: the chord is stroked as that arc.</summary>
        internal (double X, double Y, double Radius)? Round { get; init; }
        /// <summary>A piece of such an arc, stroked with round ends so that its joints close.</summary>
        internal bool OnRound { get; init; }
        /// <summary>Depth interpolated along a projected segment whose original endpoints are known.</summary>
        internal FaceDepth? EdgeDepth { get; init; }
    }

    // Which of two lines at one depth prints must follow from those two lines. List.Sort is unstable, so wherever a
    // comparison leaves them tied, any other line of the view can swap them. This order leaves no tie between lines
    // that differ in print. Longer lines come first, then cut ones: where two print as one stroke, the one kept
    // loses the least ink.
    private static readonly Comparer<CollectedEdge> TieOrder =
        Comparer<CollectedEdge>.Create((left, right) => TieKey(left).CompareTo(TieKey(right)));

    private static (double, bool, double, double, double, double, double, double?, int, int, int, int, int?,
        (long, long, long, long)) TieKey(CollectedEdge edge)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
        return (-(dx * dx + dy * dy), !edge.IsCut, edge.X1, edge.Y1, edge.X2, edge.Y2, edge.MidDepth, edge.NearDepth,
            edge.CategoryId, edge.ViewLineStyleId, edge.FaceA, edge.FaceB, edge.SilhouetteOwnerId,
            (edge.Nx, edge.Ny, edge.Nz, edge.Off));
    }

    private static int FarthestFirst(CollectedEdge left, CollectedEdge right)
    {
        int depth = right.Depth.CompareTo(left.Depth);
        return depth != 0 ? depth : TieOrder.Compare(left, right);
    }

    /// <summary>Whether coplanar faces of these two categories meet in a seam that Revit inks. A sweep along the edge of
    /// its host (a slab edge on its floor or foundation slab, a wall sweep on its wall, a fascia, gutter or soffit on
    /// its roof) joins the host and leaves no seam; faces of one category leave none either, as the facets of one
    /// surface.</summary>
    internal static bool SeparateSurfaces(int category, int other) =>
        category != other && !SweepJoins(category, other) && !SweepJoins(other, category);

    private static bool SweepJoins(int sweep, int host) => sweep switch
    {
        (int)BuiltInCategory.OST_EdgeSlab =>
            host is (int)BuiltInCategory.OST_Floors or (int)BuiltInCategory.OST_StructuralFoundation,
        (int)BuiltInCategory.OST_Cornices => host == (int)BuiltInCategory.OST_Walls,
        (int)BuiltInCategory.OST_Fascia or (int)BuiltInCategory.OST_Gutter or (int)BuiltInCategory.OST_RoofSoffit
            => host == (int)BuiltInCategory.OST_Roofs,
        _ => false,
    };

    internal static (long Ax, long Ay, long Bx, long By) ProjectedEdgeKey(double x1, double y1, double x2, double y2)
    {
        long ax = (long)Math.Round(x1 * 10), ay = (long)Math.Round(y1 * 10);
        long bx = (long)Math.Round(x2 * 10), by = (long)Math.Round(y2 * 10);
        return (ax < bx || (ax == bx && ay <= by)) ? (ax, ay, bx, by) : (bx, by, ax, ay);
    }

    /// <summary>A 3D edge of a face, in 0.1 mm, whichever way it runs.</summary>
    private readonly record struct SegmentKey(long X1, long Y1, long Z1, long X2, long Y2, long Z2);

    private static SegmentKey KeyOfSegment(double[] a, double[] b)
    {
        (long, long, long) first = ((long)Math.Round(a[0] * 10), (long)Math.Round(a[1] * 10), (long)Math.Round(a[2] * 10));
        (long, long, long) second = ((long)Math.Round(b[0] * 10), (long)Math.Round(b[1] * 10), (long)Math.Round(b[2] * 10));
        if (first.CompareTo(second) > 0) (first, second) = (second, first);
        return new(first.Item1, first.Item2, first.Item3, second.Item1, second.Item2, second.Item3);
    }

    /// <summary>Notes the edges of a curved facet that the drawing leaves out, with its unit normal.</summary>
    private static void AddSkippedFacet(Dictionary<SegmentKey, List<double[]>> facets, List<double[]> corners, double[] normal)
    {
        double length = Math.Sqrt(normal[0] * normal[0] + normal[1] * normal[1] + normal[2] * normal[2]);
        // A curved surface that is not a facet of a mesh has no single normal.
        if (length < 0.5) return;
        double[] unit = [normal[0] / length, normal[1] / length, normal[2] / length];
        for (int i = 0; i < corners.Count; i++)
        {
            var key = KeyOfSegment(corners[i], corners[(i + 1) % corners.Count]);
            if (!facets.TryGetValue(key, out var normals)) facets[key] = normals = [];
            normals.Add(unit);
        }
    }

    /// <summary>A face that turns toward the viewer meets a facet that the drawing leaves out in no edge when that
    /// turns toward the viewer too and their normals differ by less than one facet step: the join is smooth, not a
    /// crease. The silhouette of a round stays an edge of the face that turns away (see <see cref="DedupeEdges"/>,
    /// which does the same where both faces are drawn).</summary>
    private static ProjectionFace WithoutSmoothFacetEdges(ProjectionFace face,
        Dictionary<SegmentKey, List<double[]>> facets, double[] viewDirection)
    {
        if (face.Ring.Count != face.Points.Count) return face;
        double facing = (face.Nx * viewDirection[0] + face.Ny * viewDirection[1] + face.Nz * viewDirection[2]) / 1000.0;
        if (facing >= -1e-3) return face;
        bool[]? inked = null;
        for (int i = 0; i < face.Ring.Count; i++)
        {
            int next = (i + 1) % face.Ring.Count;
            if (face.IncomingEdges?[next] == false
                || !facets.TryGetValue(KeyOfSegment(face.Ring[i], face.Ring[next]), out var normals)) continue;
            if (!normals.Any(normal =>
                {
                    double neighbourFacing = normal[0] * viewDirection[0] + normal[1] * viewDirection[1] + normal[2] * viewDirection[2];
                    return neighbourFacing < -1e-3
                        && (face.Nx * normal[0] + face.Ny * normal[1] + face.Nz * normal[2]) / 1000.0 >= 0.85;
                })) continue;
            inked ??= face.IncomingEdges?.ToArray() ?? Enumerable.Repeat(true, face.Ring.Count).ToArray();
            inked[next] = false;
        }
        return inked == null ? face : face with { IncomingEdges = inked };
    }

    /// <summary>Visible edges of the projected faces: an edge shared by exactly two coplanar faces is a
    /// triangulation diagonal inside a flat surface and is not inked; every other edge is drawn once, so a
    /// crease shared by two faces is not inked twice. Endpoints quantize to 0.1 mm, plane normals to 0.001
    /// and plane offsets to 0.5 mm. Each edge carries its 3D midpoint depth and its incident faces. An edge
    /// both of whose 3D ends lie on the cut plane (within a millimetre) is cut-created.</summary>
    private sealed record ProjectionFace(List<(double X, double Y)> Points, List<double[]> Ring,
        double Depth, long Nx, long Ny, long Nz, long Off, int FaceIndex, int CategoryId, bool[]? IncomingEdges)
    {
        /// <summary>The curved surface this flat face is a facet of; null for a face of the model.</summary>
        internal SmoothSurface? Surface { get; init; }
        /// <summary>The projection line style of the subcategory the face belongs to; 0 for the element's category.</summary>
        internal int PenStyleId { get; init; }
        internal bool FineFixtureCylinder { get; init; }
        /// <summary>A facet of a curved face, such as the round of a bent plate.</summary>
        internal bool Curved { get; init; }
        internal bool RuledFurniture { get; init; }
        /// <summary>A face of a solid drawn whole, whose edges are hidden where they pass behind other faces.</summary>
        internal bool WholeSolid { get; init; }
        /// <summary>Null when the window has no decoded frame face with a glazing opening.</summary>
        internal bool? WindowFrame { get; init; }
        internal bool WallOpening { get; init; }
    }

    private static List<CollectedEdge> DedupeEdges(
        List<ProjectionFace> edgeFaces,
        double[] viewDir, double[]? cutOrigin = null, bool keepComponentDepths = false,
        IReadOnlySet<int>? roofInsertFaces = null, bool fineSection = false, bool keepStairDepths = false,
        HashSet<(long Ax, long Ay, long Bx, long By)>? railSeams = null, bool keepDoorDepths = false,
        bool keepDetailProfileDepths = false, Func<int, int, bool>? sharedWindowHost = null,
        bool keepCurtainCategories = false, bool smoothJoints = false)
    {
        var byEdge = new Dictionary<((long Ax, long Ay, long Bx, long By) Edge, long Start, long End, int Category),
            List<(int Face, int Vertex)>>();
        var bySurface = new Dictionary<SmoothSurface, List<(int Face, int Vertex)>>();
        for (int f = 0; f < edgeFaces.Count; f++)
        {
            var face = edgeFaces[f];
            for (int i = 0; i < face.Points.Count; i++)
            {
                if (face.IncomingEdges?[(i + 1) % face.Points.Count] == false) continue;
                var key = EdgeKey(face.Points, face.Ring, PreserveDepth(face, i), i, face.CategoryId);
                if (key.Edge.Ax == key.Edge.Bx && key.Edge.Ay == key.Edge.By) continue;
                if (!byEdge.TryGetValue(key, out var members)) byEdge[key] = members = [];
                members.Add((f, i));
                if (face.RuledFurniture && face.Ring.Count == face.Points.Count && face.Surface is { } surface)
                {
                    if (!bySurface.TryGetValue(surface, out var facets)) bySurface[surface] = facets = [];
                    facets.Add((f, i));
                }
            }
        }
        var edges = new List<CollectedEdge>();
        var standing = new Dictionary<((long Ax, long Ay, long Bx, long By) Edge, long Start, long End, int Category),
            (int Face, int Vertex)>();
        for (int f = 0; f < edgeFaces.Count; f++)
        {
            var face = edgeFaces[f];
            var (points, ring, depth, nx, ny, nz, off, faceIndex, categoryId, incomingEdges) = face;
            // Window-clipped polygons lose the one-to-one vertex correspondence with the 3D ring;
            // those small details fall back to the face-average depth.
            bool hasRing = ring.Count == points.Count;
            for (int i = 0; i < points.Count; i++)
            {
                int next = (i + 1) % points.Count;
                if (incomingEdges?[next] == false) continue;
                var a = points[i];
                var b = points[next];
                var key = EdgeKey(points, ring, PreserveDepth(face, i), i, face.CategoryId);
                if (key.Edge.Ax == key.Edge.Bx && key.Edge.Ay == key.Edge.By) continue;
                var members = byEdge[key];
                if (smoothJoints && IsSmoothJoint(members)) continue;
                if (!standing.TryGetValue(key, out var copy)) standing[key] = copy = NearestCopy(members);
                if (copy != (f, i) || hasRing && IsFacetJoint(copy, members)) continue;
                if (railSeams != null && IsRailingCategory(categoryId) && members.Count > 2 && IsProjectedRailSeam(members, a, b))
                    railSeams.Add(key.Edge);
                int other = members.Count == 2 ? (members[0].Face == f ? members[1].Face : members[0].Face) : -1;
                int otherFace = -1;
                bool sharedWindowFrameEdge = false;
                if (other >= 0)
                {
                    var o = edgeFaces[other];
                    // Opposite sides form a seam. Same-side copies can belong to the same native face.
                    // Coplanar faces of two categories, such as the jamb of a floor opening flush with the walls of the
                    // shaft, are two surfaces: Revit inks the seam between them.
                    if (o.Nx == nx && o.Ny == ny && o.Nz == nz && o.Off == off
                        && !SeparateSurfaces(categoryId, o.CategoryId)
                        && (!UsesDetailProfileDepth(face, i)
                            || ProjectedSide(a, b, points) * ProjectedSide(a, b, o.Points) == -1))
                    {
                        if (!IsSharedWindowJamb()) continue;
                        sharedWindowFrameEdge = face.WindowFrame == true && o.WindowFrame == true;
                    }
                    otherFace = o.FaceIndex;

                    bool IsSharedWindowJamb() =>
                        categoryId == (int)BuiltInCategory.OST_Windows && o.CategoryId == categoryId
                        && face.WindowFrame != false && o.WindowFrame != false
                        && Math.Abs(a.X - b.X) <= 0.1 && sharedWindowHost?.Invoke(faceIndex, o.FaceIndex) == true
                        && ProjectedSide(a, b, points) * ProjectedSide(a, b, o.Points) == -1;
                }
                double midDepth = depth;
                double? nearDepth = null;
                bool isCut = false;
                FaceDepth? edgeDepth = null;
                if (hasRing)
                {
                    var ca = ring[i];
                    var cb = ring[(i + 1) % ring.Count];
                    midDepth = ((ca[0] + cb[0]) / 2) * viewDir[0] + ((ca[1] + cb[1]) / 2) * viewDir[1]
                        + ((ca[2] + cb[2]) / 2) * viewDir[2];
                    nearDepth = Math.Min(Project(ca, viewDir, 1), Project(cb, viewDir, 1));
                    isCut = IsCutEdge(ca, cb);
                    if (face.RuledFurniture || face.WholeSolid)
                    {
                        double from = Project(ca, viewDir, 1), to = Project(cb, viewDir, 1);
                        double dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
                        double slope = (to - from) / lengthSquared;
                        edgeDepth = new FaceDepth(slope * dx, slope * dy, from - slope * (dx * a.X + dy * a.Y),
                            Math.Min(from, to), Math.Max(from, to));
                    }
                }
                // A horizontal face projects to a horizontal line, so it is seen edge-on and the edge along it is not
                // inked (the reference draws the wall top as the ends of its boards, without a line across them).
                // A section keeps the edges its own cut created - those are the cut profile of a horizontal slab.
                var edge = new CollectedEdge(a.X, a.Y, b.X, b.Y, depth, midDepth, faceIndex, otherFace, nx, ny, nz, off,
                    isCut, categoryId, nearDepth)
                {
                    FixtureCylinder = face.FineFixtureCylinder ? face.Surface : null,
                    PenStyleId = face.PenStyleId,
                    EdgeDepth = edgeDepth,
                    SharedWindowFrameEdge = sharedWindowFrameEdge, WallOpening = face.WallOpening,
                };
                if (!isCut && hasRing && face.RuledFurniture && face.Surface is { } surface)
                    AddPieces(edges, edge, JoinStretches(SharedFacetSpans(f, i, bySurface[surface])));
                else edges.Add(edge);
            }
        }
        // A railing repeats every bar in the element and in the nested symbol it places. The copies land within a
        // millimetre of each other on the sheet, so the exact-key dedupe keeps them all and they ink twice. Group the
        // horizontal bars within a one-millimetre tolerance and keep the copy nearest the viewer; a second bar more
        // than 20 mm behind stays a line of its own.
        var railLines = new List<(List<int> Members, double Y, double X0, double X1)>();
        for (int e = 0; e < edges.Count; e++)
        {
            var edge = edges[e];
            if (edge.IsCut || !IsRailingCategory(edge.CategoryId) || Math.Abs(edge.Y1 - edge.Y2) > 1e-6) continue;
            double x0 = Math.Min(edge.X1, edge.X2), x1 = Math.Max(edge.X1, edge.X2);
            int found = railLines.FindIndex(line => Math.Abs(line.Y - edge.Y1) <= 1
                && Math.Abs(line.X0 - x0) <= 1 && Math.Abs(line.X1 - x1) <= 1);
            if (found < 0) railLines.Add(([e], edge.Y1, x0, x1));
            else railLines[found].Members.Add(e);
        }
        if (railLines.Count > 0)
        {
            var drop = new HashSet<int>();
            foreach (var line in railLines)
            {
                double keptDepth = double.NegativeInfinity;
                foreach (int e in line.Members.OrderBy(index => edges[index].MidDepth))
                {
                    if (keptDepth == double.NegativeInfinity || Math.Abs(edges[e].MidDepth - keptDepth) > 20)
                        keptDepth = edges[e].MidDepth;
                    else drop.Add(e);
                }
            }
            if (drop.Count > 0) edges = edges.Where((_, index) => !drop.Contains(index)).ToList();
        }
        edges.Sort(FarthestFirst);
        return edges;

        // The copy nearest the viewer stands for the edges that share a projection: a face between them can hide a
        // farther copy, and with it the only stroke. Of the copies within a millimetre of it, the first listed stands.
        (int Face, int Vertex) NearestCopy(List<(int Face, int Vertex)> members)
        {
            double nearest = members.Min(CopyDepth);
            return members.First(member => CopyDepth(member) <= nearest + 1);
        }

        double CopyDepth((int Face, int Vertex) member)
        {
            var face = edgeFaces[member.Face];
            if (face.Ring.Count != face.Points.Count) return face.Depth;
            return (Project(face.Ring[member.Vertex], viewDir, 1)
                + Project(face.Ring[(member.Vertex + 1) % face.Ring.Count], viewDir, 1)) / 2;
        }

        // A joint of two facets is no edge of the model: it inks only where their surface turns away from the viewer,
        // with one facet seen from the front and the other from behind or edge-on.
        bool IsFacetJoint((int Face, int Vertex) own, List<(int Face, int Vertex)> members)
        {
            var face = edgeFaces[own.Face];
            if (face.Surface is not { } surface) return false;
            double[] a = face.Ring[own.Vertex], b = face.Ring[(own.Vertex + 1) % face.Ring.Count];
            var turns = new List<double>(2);
            foreach (var (index, vertex) in members)
            {
                var other = edgeFaces[index];
                if (other.Surface != surface || other.Ring.Count != other.Points.Count) continue;
                double[] c = other.Ring[vertex], d = other.Ring[(vertex + 1) % other.Ring.Count];
                if (SamePoint(a, c) && SamePoint(b, d) || SamePoint(a, d) && SamePoint(b, c))
                    turns.Add(Facing(other));
            }
            // The normals are kept in thousandths; within one of them a facet is seen edge-on.
            return turns is [var first, var second] && Math.Abs(first) > 1 && Math.Abs(second) > 1 && first * second > 0;

            static bool SamePoint(double[] p, double[] q) => Math.Abs(p[0] - q[0]) < 0.01
                && Math.Abs(p[1] - q[1]) < 0.01 && Math.Abs(p[2] - q[2]) < 0.01;
        }

        // Adjacent facets of a ruled surface may subdivide only one side of their common edge.
        // Suppress shared stretches in model space so unrelated outlines at different depths survive.
        IEnumerable<(double From, double To)> SharedFacetSpans(int f, int i, List<(int Face, int Vertex)> facets)
        {
            // The short facets approximate the same boundary with slightly different chords.
            const double tolerance = 0.5;
            var face = edgeFaces[f];
            int next = (i + 1) % face.Points.Count;
            var start = face.Points[i];
            var end = face.Points[next];
            int side = ProjectedSide(start, end, face.Points);
            double turn = Facing(face);
            if (side == 0 || Math.Abs(turn) <= 1) yield break;

            var a = face.Ring[i];
            var b = face.Ring[next];
            double dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
            double lengthSquared = dx * dx + dy * dy + dz * dz;
            double minX = Math.Min(start.X, end.X) - tolerance, maxX = Math.Max(start.X, end.X) + tolerance;
            double minY = Math.Min(start.Y, end.Y) - tolerance, maxY = Math.Max(start.Y, end.Y) + tolerance;
            foreach (var (otherFace, vertex) in facets)
            {
                if (otherFace == f) continue;
                var other = edgeFaces[otherFace];
                int otherNext = (vertex + 1) % other.Points.Count;
                var c = other.Points[vertex];
                var d = other.Points[otherNext];
                if (Math.Min(c.X, d.X) > maxX || Math.Max(c.X, d.X) < minX
                    || Math.Min(c.Y, d.Y) > maxY || Math.Max(c.Y, d.Y) < minY) continue;
                double otherTurn = Facing(other);
                if (Math.Abs(otherTurn) <= 1 || turn * otherTurn <= 0
                    || !OnLine(other.Ring[vertex], out double t0)
                    || !OnLine(other.Ring[otherNext], out double t1)) continue;
                double from = Math.Max(0, Math.Min(t0, t1));
                double to = Math.Min(1, Math.Max(t0, t1));
                if (to > from && side * ProjectedSide(start, end, other.Points) == -1)
                    yield return (from, to);
            }

            bool OnLine(double[] point, out double t)
            {
                double x = point[0] - a[0], y = point[1] - a[1], z = point[2] - a[2];
                t = (x * dx + y * dy + z * dz) / lengthSquared;
                x -= t * dx;
                y -= t * dy;
                z -= t * dz;
                return x * x + y * y + z * z <= tolerance * tolerance;
            }
        }

        double Facing(ProjectionFace face) => face.Nx * viewDir[0] + face.Ny * viewDir[1] + face.Nz * viewDir[2];

        // A curved face meets its neighbour in no drawn edge when both turn toward the same side and their normals
        // differ by less than one facet step (about 31 degrees): the join is smooth, not a crease or a silhouette.
        bool IsSmoothJoint(List<(int Face, int Vertex)> members)
        {
            if (members.Count != 2) return false;
            var first = edgeFaces[members[0].Face];
            var second = edgeFaces[members[1].Face];
            if (!first.Curved && !second.Curved) return false;
            double facingFirst = Facing(first), facingSecond = Facing(second);
            if (Math.Abs(facingFirst) <= 1 || Math.Abs(facingSecond) <= 1 || facingFirst * facingSecond < 0) return false;
            return (first.Nx * second.Nx + first.Ny * second.Ny + first.Nz * second.Nz) / 1e6 >= 0.85;
        }

        bool PreserveDepth(ProjectionFace face, int index) => roofInsertFaces?.Contains(face.FaceIndex) == true
            || face.RuledFurniture
            || fineSection && face.CategoryId == (int)BuiltInCategory.OST_LightingFixtures
            || keepDoorDepths && face.CategoryId == (int)BuiltInCategory.OST_Doors
            || keepStairDepths && IsStairBodyCategory(face.CategoryId)
            || keepComponentDepths && HasCoincidentComponents(face.CategoryId, cutOrigin == null)
            || UsesDetailProfileDepth(face, index);

        bool UsesDetailProfileDepth(ProjectionFace face, int index)
        {
            int next = (index + 1) % face.Points.Count;
            // Cut edges still share the cut-plane key and use the existing cut pens.
            return keepDetailProfileDepths && face.Ring.Count == face.Points.Count
                && IsVerticalDetailProfile(face.CategoryId, face.Points[index].X, face.Points[next].X)
                && !IsCutEdge(face.Ring[index], face.Ring[next]);
        }

        bool IsCutEdge(double[] a, double[] b)
        {
            if (cutOrigin == null) return false;
            double da = (a[0] - cutOrigin[0]) * viewDir[0] + (a[1] - cutOrigin[1]) * viewDir[1]
                + (a[2] - cutOrigin[2]) * viewDir[2];
            double db = (b[0] - cutOrigin[0]) * viewDir[0] + (b[1] - cutOrigin[1]) * viewDir[1]
                + (b[2] - cutOrigin[2]) * viewDir[2];
            return Math.Abs(da) <= 1.0 && Math.Abs(db) <= 1.0;
        }

        bool IsProjectedRailSeam(List<(int Face, int Vertex)> members, (double X, double Y) start,
            (double X, double Y) end) =>
            members.All(member => IsRailingCategory(edgeFaces[member.Face].CategoryId))
            && members.GroupBy(member =>
            {
                var face = edgeFaces[member.Face];
                return EdgeKey(face.Points, face.Ring, true, member.Vertex);
            }).All(group =>
            {
                var faces = group.Select(member => edgeFaces[member.Face]).ToArray();
                var first = faces[0];
                if (faces.Any(face => (face.Nx, face.Ny, face.Nz, face.Off) != (first.Nx, first.Ny, first.Nz, first.Off)))
                    return false;
                // A railing and its embedded components can repeat both faces of one joint.
                var sides = faces.Select(face => ProjectedSide(start, end, face.Points)).ToArray();
                return sides.Contains(-1) && sides.Contains(1);
            });

        ((long Ax, long Ay, long Bx, long By) Edge, long Start, long End, int Category) EdgeKey(
            List<(double X, double Y)> points, List<double[]> ring, bool preserveDepth, int index, int categoryId = 0)
        {
            int next = (index + 1) % points.Count;
            var a = points[index];
            var b = points[next];
            var edge = ProjectedEdgeKey(a.X, a.Y, b.X, b.Y);
            int category = keepCurtainCategories && IsCurtainComponent(categoryId) ? categoryId : 0;
            if (!preserveDepth || ring.Count != points.Count) return (edge, 0, 0, category);

            // A far component can share a projection with a nearer one that covers it.
            long da = (long)Math.Round(Project(ring[index], viewDir, 1) * 10);
            long db = (long)Math.Round(Project(ring[next], viewDir, 1) * 10);
            return edge.Ax == (long)Math.Round(a.X * 10) && edge.Ay == (long)Math.Round(a.Y * 10)
                ? (edge, da, db, category) : (edge, db, da, category);
        }
    }

    private static bool IsRailingCategory(int categoryId) =>
        categoryId is (int)BuiltInCategory.OST_StairsRailing or (int)BuiltInCategory.OST_RailingTopRail;

    private static bool IsVerticalDetailProfile(int categoryId, double x1, double x2) =>
        Math.Abs(x1 - x2) < 1e-6
        && (IsRailingCategory(categoryId)
            || categoryId is (int)BuiltInCategory.OST_StairsRailingBaluster or (int)BuiltInCategory.OST_CurtainWallMullions);

    private static bool ClipsAtBaluster(CollectedEdge edge, int maskCategory) =>
        maskCategory != (int)BuiltInCategory.OST_StairsRailingBaluster || IsRailingCategory(edge.CategoryId);

    private static bool IsCurtainComponent(int categoryId) => categoryId is
        (int)BuiltInCategory.OST_CurtainWallPanels or (int)BuiltInCategory.OST_CurtainWallMullions;

    private static bool HasCoincidentComponents(int categoryId, bool elevation) =>
        IsRailingCategory(categoryId)
        || IsCurtainComponent(categoryId)
        || elevation && categoryId is (int)BuiltInCategory.OST_Walls
            or (int)BuiltInCategory.OST_Windows or (int)BuiltInCategory.OST_Doors;

    private static double? RailingClipDepth(CollectedEdge edge) =>
        !edge.IsCut && edge.ViewLineStyleId == 0
        && (IsRailingCategory(edge.CategoryId)
            || edge.CategoryId is ((int)BuiltInCategory.OST_Windows or (int)BuiltInCategory.OST_Doors))
            ? edge.NearDepth - 1 : null;

    private sealed record PlanarOcclusion(double Dx, double Dy, double OriginDepth,
        List<List<(double X, double Y)>>? Openings, bool Transparent, bool ExactStairProjectionDepth,
        List<List<(double X, double Y)>>? WindowFrameOpenings = null, bool TransverseHostWallFace = false)
    {
        internal double DepthAt(double x, double y) => OriginDepth + Dx * x + Dy * y;
    }

    /// <summary>Edges without what nearer mass hides of them. In a projection of the model, where the depth along an
    /// edge is known, each nearer face takes away the stretch it covers, a flat face counting at the depth it has there.
    /// Any other edge goes or stays whole: a face hides it when the midpoint lies inside the face and the face's
    /// nearest corner stands 1 mm or more nearer. A uniform grid over the frame keeps each edge to the faces
    /// overlapping its cells; the edge's own incident faces never occlude it. A point
    /// on the boundary of a nearer face counts as inside (half a millimetre): stacked wall layers and window frames
    /// project their edges onto the silhouette of the mass in front, and the reference draws that silhouette
    /// once. With serviceHiddenLines, the stretches of a duct or pipe that only other ducts and pipes hide go there;
    /// serviceGaps, in millimetres of the model, are taken from such a stretch and from the visible edge beside it
    /// where the edge crosses the outline of the service in front. A face of a service that lies in the plane
    /// servicePlaneDepth, its cut, hides without a hidden line.</summary>
    private static List<CollectedEdge> OccludeEdges(
        List<(List<(double X, double Y)> Points, double Depth, bool Outline)> faces,
        List<(double MinDepth, int ElementId, int? HostId, int CategoryId,
            PlanarOcclusion? Plane, FaceDepth? DepthPlane, bool MeshFacet, bool Transparent, bool RevealsBacking)> faceOccluders,
        List<CollectedEdge> edges, bool keepWindowJambs, IReadOnlySet<int>? roofInsertFaces = null,
        IReadOnlyDictionary<int, List<(double X, double Y)>>? stairMaskFaces = null,
        IReadOnlyDictionary<int, double>? railingMaskDepths = null,
        List<CollectedEdge>? behindRailings = null, bool useDetailPlaneDepth = false, Func<int, int>? stairAssembly = null,
        IReadOnlyDictionary<int, double>? furnitureCovers = null, bool ignoreArchitecturalContext = false,
        bool mechanicalThroughContext = false, bool opaqueOverviewSection = false,
        bool opaqueFineSection = false,
        bool patternedOverviewElevation = false, IReadOnlyList<List<(double X, double Y)>>? elevationFloorCuts = null,
        IReadOnlyDictionary<CollectedEdge, HashSet<int>>? analyticEdgeFaces = null, Func<int, int?>? curtainHost = null,
        double? roofInsertCutDepth = null,
        IReadOnlyDictionary<int, List<OcclusionFacet>>? ruledCovers = null,
        IReadOnlyDictionary<int, GeometryData>? ductEndCaps = null,
        List<CollectedEdge>? serviceHiddenLines = null, (double Inside, double Outside) serviceGaps = default,
        bool clipRoundServices = false, double? servicePlaneDepth = null)
    {
        const int Cells = 128;
        int firstServiceHiddenLine = serviceHiddenLines?.Count ?? 0;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var face in faces)
            foreach (var (x, y) in face.Points)
            {
                minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
        if (!(maxX > minX) || !(maxY > minY) || faces.Count == 0 || edges.Count == 0) return edges;
        double cellW = (maxX - minX) / Cells + 1e-9, cellH = (maxY - minY) / Cells + 1e-9;
        var grid = new List<int>[Cells * Cells];
        var boxes = new (double Left, double Bottom, double Right, double Top)[faces.Count];
        for (int f = 0; f < faces.Count; f++)
        {
            double fx0 = double.MaxValue, fy0 = double.MaxValue, fx1 = double.MinValue, fy1 = double.MinValue;
            foreach (var (x, y) in faces[f].Points)
            {
                fx0 = Math.Min(fx0, x); fy0 = Math.Min(fy0, y);
                fx1 = Math.Max(fx1, x); fy1 = Math.Max(fy1, y);
            }
            boxes[f] = (fx0, fy0, fx1, fy1);
            if (faceOccluders[f].RevealsBacking) continue;
            int gx0 = Math.Clamp((int)((fx0 - minX) / cellW), 0, Cells - 1);
            int gx1 = Math.Clamp((int)((fx1 - minX) / cellW), 0, Cells - 1);
            int gy0 = Math.Clamp((int)((fy0 - minY) / cellH), 0, Cells - 1);
            int gy1 = Math.Clamp((int)((fy1 - minY) / cellH), 0, Cells - 1);
            for (int gx = gx0; gx <= gx1; gx++)
                for (int gy = gy0; gy <= gy1; gy++)
                    (grid[gy * Cells + gx] ??= new List<int>()).Add(f);
        }
        var kept = new List<CollectedEdge>(edges.Count);
        // The last edge each face was read for: a face lies in several of the cells along one edge.
        var readFor = new int[faces.Count];
        var parameters = new List<double>();
        var behind = new List<(double From, double To)>();
        var deep = new List<(double From, double To)>();
        var stretches = new List<(double From, double To, bool Rail, bool Service)>();
        // The faces of other services that took a stretch from the edge.
        var serviceFaces = new List<int>();
        for (int number = 1; number <= edges.Count; number++)
        {
            var edge = edges[number - 1];
            var analyticFaces = analyticEdgeFaces?.GetValueOrDefault(edge);
            double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1, length = Math.Sqrt(dx * dx + dy * dy);
            var source = edge.FaceA >= 0 ? faceOccluders[edge.FaceA] : default;
            // A duct or pipe that another one hides is drawn as a hidden line there. Its own faces only hide it. The
            // rise or drop symbol of a duct seen end on is the duct's.
            int serviceOwner = serviceHiddenLines != null && !edge.IsCut && (IsMepHiddenLineCategory(edge.CategoryId)
                    || edge.CategoryId is (int)BuiltInCategory.OST_DuctCurvesRiseDrop or (int)BuiltInCategory.OST_DuctCurvesDrop)
                ? edge.SilhouetteOwnerId ?? source.ElementId : 0;
            // A wall end can continue below the slab that separates it from the glazed facade.
            bool wallEndBelowFloor = elevationFloorCuts is { Count: > 0 } && !edge.IsCut
                && edge.CategoryId == (int)BuiltInCategory.OST_Walls && Math.Abs(dx) < 1e-6 && Math.Abs(dy) > 1e-6
                && VisibleTerrainEdges([edge], elevationFloorCuts, [], coverBoundary: false).Skip(1).Any();
            bool sweepProfile = edge.CategoryId == (int)BuiltInCategory.OST_Cornices && edge.SilhouetteOwnerId.HasValue;
            bool isInsert = edge.CategoryId is (int)BuiltInCategory.OST_Windows or (int)BuiltInCategory.OST_Doors;
            bool roofInsert = roofInsertFaces?.Contains(edge.FaceA) == true;
            bool stairBody = IsStairBodyCategory(edge.CategoryId);
            bool stairProjection = !edge.IsCut && (stairBody || IsRailingCategory(edge.CategoryId)
                || edge.CategoryId == (int)BuiltInCategory.OST_StairsRailingBaluster);
            bool horizontalTread = stairBody && !edge.IsCut && Math.Abs(edge.Y1 - edge.Y2) < 1e-6;
            int assembly = horizontalTread ? stairAssembly?.Invoke(source.ElementId) ?? source.ElementId : 0;
            double? stairDepth = !edge.IsCut && edge.ViewLineStyleId == 0 && !stairBody
                ? edge.NearDepth : null;
            double? railingDepth = railingMaskDepths != null ? RailingClipDepth(edge) : null;
            double? furnitureDepth = furnitureCovers is { Count: > 0 } ? FurnitureClipDepth(edge) : null;
            // The plane of FaceA is the edge's own only where the edge came off that face. View lines and the strokes
            // without a plane key name a face of their element, not the one they lie on.
            var ownPlane = edge.EdgeDepth ?? (edge.ViewLineStyleId == 0 && edge.FaceA >= 0
                && (edge.Nx, edge.Ny, edge.Nz) != (0, 0, 0) ? faceOccluders[edge.FaceA].DepthPlane : null);
            bool obliqueWallEdge = patternedOverviewElevation && !edge.IsCut
                && edge.CategoryId == (int)BuiltInCategory.OST_Walls && Math.Abs(dy) < 1e-6
                && ownPlane != null && Math.Abs(ownPlane.Dx) > 1e-6;
            // A rounded steel profile can meet a flat side at an upright with an exact, constant depth.
            bool columnUpright = patternedOverviewElevation && edge.CategoryId == (int)BuiltInCategory.OST_StructuralColumns
                && !edge.IsCut && Math.Abs(dx) < 1e-6 && edge.NearDepth is double columnDepth
                && Math.Abs(columnDepth - edge.MidDepth) < 1e-6
                && edge.FaceA >= 0 && edge.FaceB >= 0 && IsMeshFacet(edge.FaceA) != IsMeshFacet(edge.FaceB);
            bool clipsToStretches = length > 1e-9
                // The depth along the edge has to be known: it lies on a flat face or stands at one depth.
                && (ownPlane != null || edge.IsCut || edge.ViewLineStyleId > 0
                    || edge.NearDepth is double nearest && Math.Abs(nearest - edge.MidDepth) < 1e-6)
                // shortcut: a tessellated surface inks facet joints wherever the steep facets beside them never become
                // edges, and only the midpoint rule hides some of those strokes. Structural framing, the round braces,
                // is clipped, and so are the round services whose patches ink their silhouettes only; the rest can follow
                // once such a surface does the same. A line the family draws is no facet joint, whatever face of its
                // element it names.
                && (edge.CategoryId == (int)BuiltInCategory.OST_StructuralFraming || edge.ViewLineStyleId > 0
                    || clipRoundServices && IsRoundService(edge.CategoryId)
                    || columnUpright || edge.EdgeDepth != null || !IsMeshFacet(edge.FaceA) && !IsMeshFacet(edge.FaceB));
            if (!clipsToStretches)
            {
                double mx = (edge.X1 + edge.X2) / 2, my = (edge.Y1 + edge.Y2) / 2;
                int gx = Math.Clamp((int)((mx - minX) / cellW), 0, Cells - 1);
                int gy = Math.Clamp((int)((my - minY) / cellH), 0, Cells - 1);
                bool hidden = false;
                bool hiddenByRail = false;
                var candidates = grid[gy * Cells + gx];
                if (candidates != null)
                {
                    foreach (int f in candidates)
                    {
                        if (!HidesAtMiddle(f)) continue;
                        if (MasksAsRailing(f))
                        {
                            hiddenByRail = true;
                            continue;
                        }
                        hidden = true;
                        break;
                    }
                }
                // shortcut: without a depth along it, such an edge never becomes a hidden line of a service. Where another
                // service hides its middle it is left out; its pieces need that depth to tell what is hidden.
                if (hidden) continue;
                if (hiddenByRail) behindRailings!.Add(edge);
                else kept.Add(edge);
                continue;
            }

            double farthest = ownPlane == null ? edge.MidDepth
                : Math.Max(ownPlane.At(edge.X1, edge.Y1), ownPlane.At(edge.X2, edge.Y2));
            stretches.Clear();
            serviceFaces.Clear();
            foreach (int cell in CellsAlong(edge, minX, minY, cellW, cellH, Cells))
                if (grid[cell] is { } bucket)
                    foreach (int f in bucket)
                        if (readFor[f] != number)
                        {
                            readFor[f] = number;
                            AddHiddenStretches(f);
                        }
            if (stretches.Count == 0)
            {
                kept.Add(edge);
                continue;
            }
            var covered = JoinStretches(stretches.Select(stretch => (stretch.From, stretch.To)));
            covered.RemoveAll(stretch => (stretch.To - stretch.From) * length <= 0.1
                && (stretch.From > 1e-9 || stretch.To < 1 - 1e-9));
            if (!stretches.Any(stretch => stretch.Service)) AddPieces(kept, edge, covered);
            else
            {
                // What only other services cover is drawn as a hidden line.
                var byService = JoinStretches(stretches.Where(stretch => stretch.Service)
                    .Select(stretch => (stretch.From, stretch.To)));
                var byOther = JoinStretches(stretches.Where(stretch => !stretch.Service)
                    .Select(stretch => (stretch.From, stretch.To)));
                var hidden = new List<(double From, double To)>();
                foreach (var (from, to) in covered)
                    foreach (var (start, end) in byService)
                        if (Math.Min(to, end) > Math.Max(from, start))
                            hidden.AddRange(Between(byOther, Math.Max(from, start), Math.Min(to, end)));
                // Where the edge passes from sight behind the outline of a service, the settings leave a gap before
                // the outline and another after it, each measured square to the side of the outline it crosses and
                // within the stretch it belongs to.
                var outsideGaps = new List<(double From, double To)>();
                var insideGaps = new List<(double From, double To)>();
                if (serviceGaps.Inside > 0 || serviceGaps.Outside > 0)
                {
                    var rings = serviceFaces.Select(f => faces[f].Points).ToList();
                    foreach (var (start, end) in Between(covered, 0, 1))
                        foreach (var (from, to) in hidden)
                        {
                            if (Math.Abs(end - from) < 1e-9)
                            {
                                if (GapReach(edge, end, serviceGaps.Outside, rings) is { } outside)
                                    outsideGaps.Add((Math.Max(start, end - outside.Back), end));
                                if (GapReach(edge, from, serviceGaps.Inside, rings) is { } inside)
                                    insideGaps.Add((from, Math.Min(to, from + inside.Ahead)));
                            }
                            if (Math.Abs(start - to) < 1e-9)
                            {
                                if (GapReach(edge, start, serviceGaps.Outside, rings) is { } outside)
                                    outsideGaps.Add((start, Math.Min(end, start + outside.Ahead)));
                                if (GapReach(edge, to, serviceGaps.Inside, rings) is { } inside)
                                    insideGaps.Add((Math.Max(from, to - inside.Back), to));
                            }
                        }
                }
                AddPieces(kept, edge, outsideGaps.Count > 0 ? JoinStretches(covered.Concat(outsideGaps)) : covered);
                var gaps = JoinStretches(insideGaps);
                foreach (var (from, to) in hidden) AddPieces(serviceHiddenLines!, edge, gaps, from, to);
            }
            if (behindRailings == null) continue;
            // What only a railing covers waits for the railing pass.
            var solid = JoinStretches(stretches.Where(stretch => !stretch.Rail)
                .Select(stretch => (stretch.From, stretch.To)));
            foreach (var (from, to) in covered) AddPieces(behindRailings, edge, solid, from, to);

            bool ShowsServiceBehind(int f) => serviceOwner > 0 && faceOccluders[f].ElementId != serviceOwner
                && IsMepHiddenLineCategory(faceOccluders[f].CategoryId)
                && !(servicePlaneDepth is double plane && faceOccluders[f].DepthPlane is { } cover
                    && Math.Abs(cover.Near - plane) < 0.01 && Math.Abs(cover.Far - plane) < 0.01);

            void AddHiddenStretches(int f)
            {
                if (IsOwnFace(f) || analyticFaces?.Contains(f) == true) return;
                var (left, bottom, right, top) = boxes[f];
                if (Math.Max(edge.X1, edge.X2) < left - 0.5 || Math.Min(edge.X1, edge.X2) > right + 0.5
                    || Math.Max(edge.Y1, edge.Y2) < bottom - 0.5 || Math.Min(edge.Y1, edge.Y2) > top + 0.5) return;
                if (ruledCovers?.TryGetValue(f, out var triangles) == true)
                {
                    foreach (var triangle in triangles) AddFaceStretches(f, triangle.Points, triangle.Depth);
                }
                else AddFaceStretches(f, faces[f].Points, faceOccluders[f].DepthPlane);
            }

            void AddFaceStretches(int f, List<(double X, double Y)> polygon, FaceDepth? coverDepth)
            {
                var cover = faceOccluders[f];
                bool rail = MasksAsRailing(f);
                bool service = ShowsServiceBehind(f);
                bool clipAtCurtainPane = cover.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels
                    && (sweepProfile || coverDepth != null && (wallEndBelowFloor || obliqueWallEdge
                        || patternedOverviewElevation && !edge.IsCut && (stairProjection
                            || edge.CategoryId == (int)BuiltInCategory.OST_Floors && Math.Abs(dy) < 1e-6
                            || edge.CategoryId is (int)BuiltInCategory.OST_LightingFixtures or (int)BuiltInCategory.OST_Furniture)
                        || opaqueOverviewSection && !edge.IsCut && edge.CategoryId == (int)BuiltInCategory.OST_Walls
                        || opaqueFineSection && !edge.IsCut && edge.CategoryId == (int)BuiltInCategory.OST_ElectricalEquipment));
                bool clipAtFixture = opaqueFineSection && !edge.IsCut && edge.CategoryId == (int)BuiltInCategory.OST_Furniture
                    && cover.CategoryId == (int)BuiltInCategory.OST_PlumbingFixtures && coverDepth != null;
                bool coplanarWallOverFloor = (opaqueFineSection || opaqueOverviewSection) && !edge.IsCut
                    && edge.CategoryId == (int)BuiltInCategory.OST_Floors && ownPlane != null
                    && Math.Abs(ownPlane.Dx * dx + ownPlane.Dy * dy) > 0.01
                    && cover.CategoryId == (int)BuiltInCategory.OST_Walls && !cover.Transparent
                    && coverDepth is { } wallPlane
                    && Math.Abs(wallPlane.Dx - ownPlane.Dx) < 1e-9 && Math.Abs(wallPlane.Dy - ownPlane.Dy) < 1e-9
                    && Math.Abs(wallPlane.OriginDepth - ownPlane.OriginDepth) < 0.01;
                if (cover.Transparent && !clipAtCurtainPane && !clipAtFixture && !CutRoofGlazing(f))
                {
                    // A see-through face cuts no stretch out of an edge: it hides one whole or leaves it whole.
                    // shortcut: it still counts at its nearest corner, so one pane over the middle of a long edge takes
                    // all of it. Reading it on its plane added wrong lines to the samples; change this together with
                    // a measured rule for what the reference shows through glass.
                    if (HidesAtMiddle(f)) stretches.Add((0, 1, rail, service));
                    return;
                }
                // A face that nowhere stands in front of any of the edge has no stretch to take.
                if (!coplanarWallOverFloor && (coverDepth != null || cover.Plane == null)
                    && farthest - (coverDepth?.Near ?? cover.MinDepth) - (Clearance(f) - 1) <= 1) return;
                parameters.Clear();
                parameters.Add(0);
                parameters.Add(1);
                AddRingBreaks(edge, polygon, parameters);
                if ((OwnWindowFrameOpenings(f) ?? cover.Plane?.Openings) is { } holes)
                    foreach (var hole in holes) AddRingBreaks(edge, hole, parameters);
                coverDepth?.AddKinks(edge, parameters);
                ownPlane?.AddKinks(edge, parameters);
                parameters.Sort();
                behind.Clear();
                deep.Clear();
                for (int i = 1; i < parameters.Count; i++)
                {
                    double from = parameters[i - 1], to = parameters[i];
                    if (to - from < 1e-9) continue;
                    double x = edge.X1 + dx * (from + to) / 2, y = edge.Y1 + dy * (from + to) / 2;
                    if (!Within(polygon, x, y) || !CanHide(f, x, y, out var sloped) || IsNeighbourPaneBeside(f))
                        continue;
                    // An oblique wall face covers coplanar floor edges running into the section.
                    if (coplanarWallOverFloor)
                    {
                        if (DistToPolygon(x, y, polygon) > 0.01) stretches.Add((from, to, false, service));
                        continue;
                    }
                    // How far the face stands in front of the edge, past what an insert is allowed to be set back by.
                    // Linear between two parameters.
                    double Lead(double at)
                    {
                        double px = edge.X1 + dx * at, py = edge.Y1 + dy * at;
                        double depth = coverDepth?.At(px, py) ?? sloped?.DepthAt(px, py) ?? cover.MinDepth;
                        return (ownPlane?.At(px, py) ?? edge.MidDepth) - depth - (Clearance(f) - 1);
                    }
                    double first = Lead(from), last = Lead(to);
                    if (BelowZero(from, to, 0.01 - first, 0.01 - last) is { } passed) behind.Add(passed);
                    if (BelowZero(from, to, 1 - first, 1 - last) is { } clear) deep.Add(clear);
                }
                // A millimetre decides whether the face hides the edge, but the edge is cut where it passes behind the
                // face: one sinking from a face it starts on would otherwise leave a stub there.
                if (deep.Count == 0) return;
                foreach (var (from, to) in JoinStretches(behind))
                    if (deep.Any(part => part.From >= from - 1e-9 && part.To <= to + 1e-9))
                    {
                        stretches.Add((from, to, rail, service));
                        if (service && (serviceFaces.Count == 0 || serviceFaces[^1] != f)) serviceFaces.Add(f);
                    }
            }

            bool HidesAtMiddle(int f)
            {
                double mx = (edge.X1 + edge.X2) / 2, my = (edge.Y1 + edge.Y2) / 2;
                if (!CanHide(f, mx, my, out var sloped)) return false;
                // A facet of a building service covers an edge of its own element at the depth it has there. Its nearest
                // corner can stand in front of an edge that the facet itself passes behind, as on the rim of a round body.
                // Elsewhere the nearest corner is what hides the joints of a tessellated surface.
                double coverDepth = sloped?.DepthAt(mx, my)
                    ?? (faceOccluders[f] is { MeshFacet: true, DepthPlane: { } facet } && faceOccluders[f].ElementId == source.ElementId
                        && ReadsOwnFacetsInPlace(edge.CategoryId) ? facet.At(mx, my) : faceOccluders[f].MinDepth);
                return coverDepth < edge.MidDepth - Clearance(f) && Within(faces[f].Points, mx, my)
                    && !IsNeighbourPaneBeside(f);
            }

            // The faces the edge lies on cannot hide it. A family line only names a face of its element.
            bool IsOwnFace(int f) => f == edge.FaceB || f == edge.FaceA && edge.ViewLineStyleId == 0;

            // Whether the face may hide the edge at a point of it, whatever the depths. sloped is the plane its depth is
            // read on there, null where the face counts at its nearest corner.
            bool CanHide(int f, double x, double y, out PlanarOcclusion? sloped)
            {
                sloped = null;
                if (IsOwnFace(f) || analyticFaces?.Contains(f) == true) return false;
                if (furnitureDepth is double lineDepth && furnitureCovers!.TryGetValue(f, out double farDepth)
                    && farDepth < lineDepth - 1) return false;
                var cover = faceOccluders[f];
                int elementId = cover.ElementId, categoryId = cover.CategoryId;
                // A duct end draws no outline of its own, so a line that coincides with it, such as the outline of the
                // fitting behind, stays.
                if (ductEndCaps?.ContainsKey(elementId) == true && DistToPolygon(x, y, faces[f].Points) <= 0.5)
                    return false;
                if (curtainHost != null && !edge.IsCut && IsCurtainComponent(edge.CategoryId)
                    && curtainHost(source.ElementId) is > 0 and int host)
                {
                    // The decoded curtain children supply detail over their own coarse parent surface.
                    if (elementId == host && categoryId == (int)BuiltInCategory.OST_Walls) return false;
                    if (edge.CategoryId != categoryId && IsCurtainComponent(categoryId)
                        && DistToPolygon(x, y, faces[f].Points) <= 0.01 && host == curtainHost(elementId))
                        return false;
                }
                // Preserve a roof stroke that traces the boundary of a nearer slope whose
                // faces contribute no outline. Interior spans still go behind the slope.
                if (opaqueOverviewSection && clipsToStretches && !edge.IsCut
                    && source.ElementId > 0 && elementId == source.ElementId
                    && edge.CategoryId is (int)BuiltInCategory.OST_Roofs or (int)BuiltInCategory.OST_RoofsInteriorEdges
                    && !faces[f].Outline && cover.DepthPlane != null
                    && DistToPolygon(x, y, faces[f].Points) <= 1e-5)
                    return false;
                if ((ignoreArchitecturalContext || mechanicalThroughContext
                    && IsBuildingService(edge.CategoryId))
                    && (mechanicalThroughContext ? IsShadedElectricalBackground(categoryId)
                        : IsElectricalViewBackground(categoryId))) return false;
                // The glazing of a roof insert can meet its frame along the projected edge of a bevel.
                // Only the interior of that face can cover the glazing line along the opening.
                if (roofInsert && !edge.IsCut && source.Transparent && elementId == source.ElementId && cover.Plane != null
                    && DistToPolygon(x, y, faces[f].Points) <= 1e-5)
                    return false;
                var plane = cover.Plane;
                if (OwnWindowFrameOpenings(f) is { } frameOpenings)
                {
                    if (frameOpenings.Any(hole => PointInPolygon(x, y, hole)
                        || DistToPolygon(x, y, hole) <= 0.1)) return false;
                    sloped = plane;
                }
                // The projected union already resolves overlaps within this mesh.
                if (edge.SilhouetteOwnerId == elementId
                    && (!sweepProfile || DistToPolygon(x, y, faces[f].Points) <= 1e-5)) return false;
                if (stairDepth is double near && cover.MinDepth < near - 1 && stairMaskFaces?.ContainsKey(f) == true)
                    return false; // This face clips the span after midpoint occlusion.
                if (plane != null && (roofInsert && elementId == source.ElementId
                    || source.Plane != null && source.CategoryId == (int)BuiltInCategory.OST_ElectricalEquipment
                        && categoryId is ((int)BuiltInCategory.OST_ElectricalEquipment
                            or (int)BuiltInCategory.OST_IOSModelGroups)))
                {
                    if (plane.Transparent && !CutRoofGlazing(f) || plane.Openings?.Any(hole => PointInPolygon(x, y, hole)) == true)
                        return false;
                    sloped = plane;
                }
                if (categoryId is (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Windows
                    or (int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Furniture or (int)BuiltInCategory.OST_Roofs
                    or (int)BuiltInCategory.OST_SpecialityEquipment or (int)BuiltInCategory.OST_FurnitureSystems
                    && plane?.Openings is { Count: > 0 } openings)
                {
                    if (openings.Any(hole => PointInPolygon(x, y, hole))) return false;
                    sloped = plane;
                }
                if (plane != null && (stairProjection && plane.ExactStairProjectionDepth
                    && (categoryId == (int)BuiltInCategory.OST_Walls
                        || assembly > 0 && Math.Abs(plane.Dx) > 1e-6 && Math.Abs(plane.Dy) < 1e-6
                            && (elementId == source.ElementId || stairAssembly?.Invoke(elementId) == assembly))
                    || useDetailPlaneDepth
                    && (IsStairBodyCategory(categoryId)
                        || categoryId is ((int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Floors))))
                    sloped = plane;
                if (elementId == source.HostId)
                {
                    // A wall end can cover an insert hosted farther along the same wall.
                    bool hidesInsert = !edge.IsCut && plane?.TransverseHostWallFace == true && !cover.Transparent
                        && (edge.CategoryId == (int)BuiltInCategory.OST_Windows
                            || opaqueOverviewSection && edge.CategoryId == (int)BuiltInCategory.OST_Doors);
                    if (categoryId == (int)BuiltInCategory.OST_Walls && !hidesInsert
                        || plane?.Openings?.Any(hole => PointInPolygon(x, y, hole)) == true) return false;
                    if (plane != null) sloped = plane;
                }
                return true;
            }

            // In overview, a sectioned pane hides the inset of its own frame behind the glass.
            bool CutRoofGlazing(int f) =>
                roofInsert && !edge.IsCut && roofInsertCutDepth is double cutDepth
                && faceOccluders[f] is { Plane.Transparent: true } cover && cover.ElementId == source.ElementId
                && Math.Abs(cover.MinDepth - cutDepth) <= 1e-6;

            // shortcut: keep the insert's inset detail until the occlusion pass handles glazing materials.
            double Clearance(int f) =>
                !roofInsert && isInsert && faceOccluders[f].ElementId == source.ElementId
                    && OwnWindowFrameOpenings(f) == null
                    && (!edge.SharedWindowFrameEdge || faceOccluders[f].Transparent) ? 500.0 : 1.0;

            List<List<(double X, double Y)>>? OwnWindowFrameOpenings(int f)
            {
                var cover = faceOccluders[f];
                return keepWindowJambs && !edge.IsCut && edge.ViewLineStyleId == 0
                    && edge.CategoryId == (int)BuiltInCategory.OST_Windows
                    && cover.ElementId == source.ElementId && !cover.Transparent
                    && cover.Plane?.WindowFrameOpenings is { Count: > 0 } openings ? openings : null;
            }

            static bool Within(List<(double X, double Y)> polygon, double x, double y) =>
                PointInPolygon(x, y, polygon) || DistToPolygon(x, y, polygon) <= 0.5;

            // Ganged windows touch at a projected jamb, so the adjacent pane cannot hide that edge.
            bool IsNeighbourPaneBeside(int f)
            {
                var pane = faceOccluders[f];
                return keepWindowJambs && edge.CategoryId == (int)BuiltInCategory.OST_Windows
                    && Math.Abs(edge.X2 - edge.X1) <= 0.1
                    && pane.CategoryId == edge.CategoryId && pane.ElementId != source.ElementId
                    && (!edge.SharedWindowFrameEdge || pane.Transparent)
                    && pane.HostId.HasValue && pane.HostId == source.HostId
                    && ProjectedSide((edge.X1, edge.Y1), (edge.X2, edge.Y2), faces[f].Points)
                        * ProjectedSide((edge.X1, edge.Y1), (edge.X2, edge.Y2), faces[edge.FaceA].Points) == -1;
            }

            bool MasksAsRailing(int f) => railingDepth is double limit
                && railingMaskDepths!.TryGetValue(f, out var far) && far < limit
                && ClipsAtBaluster(edge, faceOccluders[f].CategoryId);
        }
        kept.Sort(FarthestFirst);
        if (furnitureCovers is not { Count: > 0 }) return kept;

        // Keep the original order of coincident edges for the later merge. Only replace a jamb
        // or opening mark when it encounters a nearer furniture face.
        var furnitureMasks = furnitureCovers.Select(mask =>
        {
            var polygon = faces[mask.Key].Points;
            return (mask.Value, Polygon: polygon, Left: polygon.Min(p => p.X), Right: polygon.Max(p => p.X),
                Bottom: polygon.Min(p => p.Y), Top: polygon.Max(p => p.Y));
        }).ToArray();
        // The hidden lines of services that this call added pass behind the same furniture.
        if (serviceHiddenLines != null && serviceHiddenLines.Count > firstServiceHiddenLine)
        {
            var clipped = serviceHiddenLines.Skip(firstServiceHiddenLine).SelectMany(ClipAtFurniture).ToList();
            serviceHiddenLines.RemoveRange(firstServiceHiddenLine, serviceHiddenLines.Count - firstServiceHiddenLine);
            serviceHiddenLines.AddRange(clipped);
        }
        return kept.SelectMany(ClipAtFurniture).ToList();

        bool IsMeshFacet(int f) => f >= 0 && faceOccluders[f].MeshFacet;

        IEnumerable<CollectedEdge> ClipAtFurniture(CollectedEdge edge)
        {
            if (FurnitureClipDepth(edge) is not double depth) return [edge];
            double left = Math.Min(edge.X1, edge.X2), right = Math.Max(edge.X1, edge.X2);
            double bottom = Math.Min(edge.Y1, edge.Y2), top = Math.Max(edge.Y1, edge.Y2);
            var covers = furnitureMasks.Where(mask => mask.Value < depth - 1
                && mask.Left <= right && mask.Right >= left && mask.Bottom <= top && mask.Top >= bottom)
                .Select(mask => mask.Polygon).ToList();
            return covers.Count == 0 ? [edge] : VisibleTerrainEdges([edge], covers, [],
                coverBoundary: false, preserveDashOrigin: true);
        }
    }

    private static double? FurnitureClipDepth(CollectedEdge edge)
    {
        if (edge.IsCut || edge.NearDepth is not double depth) return null;
        if (edge.ViewLineStyleId > 0 || edge.CategoryId == (int)BuiltInCategory.OST_Windows
            && Math.Abs(edge.X1 - edge.X2) < 1e-6 && Math.Abs(depth - edge.MidDepth) < 1e-6)
            return depth;
        return null;
    }

    private static IEnumerable<CollectedEdge> TrimJoinedWallProjectionSeams(RvtDocument document,
        List<CollectedEdge> edges, Dictionary<int, ProjectionFace> wallFaces, Func<int, int> faceOwner)
    {
        var walls = wallFaces.Values.ToLookup(face => faceOwner(face.FaceIndex));
        var pairs = new List<(int Wall, int Partner)>();
        foreach (var wall in walls)
        {
            foreach (var join in document.GetElement(wall.Key)?.SerializedWallEndJoins ?? [])
            {
                if (join.JoinType != 0 || join.ElementId == wall.Key || !walls.Contains(join.ElementId)) continue;
                // One driver can name the butt join for both walls.
                pairs.Add((wall.Key, join.ElementId));
                pairs.Add((join.ElementId, wall.Key));
            }
        }
        var partners = pairs.Distinct().ToLookup(pair => pair.Wall, pair => pair.Partner);

        const double tolerance = 1e-5;
        foreach (var edge in edges)
        {
            if (edge.IsCut || !wallFaces.TryGetValue(edge.FaceA, out var source)
                || !partners.Contains(faceOwner(edge.FaceA)))
            {
                yield return edge;
                continue;
            }

            var a = (edge.X1, edge.Y1);
            var b = (edge.X2, edge.Y2);
            int side = ProjectedSide(a, b, source.Points);
            var covers = new List<CollectedEdge>();
            foreach (var face in partners[faceOwner(edge.FaceA)].SelectMany(id => walls[id]))
            {
                if (Math.Abs(face.Depth - source.Depth) > tolerance
                    || side * ProjectedSide(a, b, face.Points) != -1) continue;
                for (int i = 0; i < face.Points.Count; i++)
                {
                    int next = (i + 1) % face.Points.Count;
                    if (face.IncomingEdges?[next] == false) continue;
                    var from = face.Points[i];
                    var to = face.Points[next];
                    covers.Add(edge with { X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y });
                }
            }

            foreach (var span in UncoveredCollinearSpans(edge, covers, tolerance))
                yield return span;
        }
    }

    private static int ProjectedSide((double X, double Y) start, (double X, double Y) end,
        List<(double X, double Y)> polygon)
    {
        double dx = end.X - start.X, dy = end.Y - start.Y;
        double tolerance = 0.1 * Math.Sqrt(dx * dx + dy * dy);
        int side = 0;
        foreach (var (x, y) in polygon)
        {
            double cross = dx * (y - start.Y) - dy * (x - start.X);
            int vertexSide = cross > tolerance ? 1 : cross < -tolerance ? -1 : 0;
            if (vertexSide == 0) continue;
            if (side != 0 && side != vertexSide) return 0;
            side = vertexSide;
        }
        return side;
    }

    /// <summary>Merges overlapping collinear edges on one plane into their union: stacked wall layers and
    /// coincident faces ink the same stretch several times, while the reference draws it once. Only true
    /// overlaps merge (touching ends stay separate); the plane key keeps different depths apart.</summary>
    internal static List<CollectedEdge> MergeOverlaps(List<CollectedEdge> edges,
        Func<CollectedEdge, double>? cutWidth = null, bool keepCurtainCategories = false)
    {
        var groups = new Dictionary<(long Ang, long Off, long Nx, long Ny, long Nz, long Pln, int Category, int SoilSide), List<CollectedEdge>>();
        foreach (var edge in edges)
        {
            double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (!(len > 1e-9)) continue;
            // The line orientation (0..180 degrees) and its offset from the origin, coarsened to the edge quantum.
            // Both come from one direction of the line: an offset signed by the edge's own direction would group
            // opposed lines on the two sides of the origin.
            if (dy < 0 || dy == 0 && dx < 0) (dx, dy) = (-dx, -dy);
            double ang = Math.Atan2(dy, dx);
            double off = edge.X1 * -dy / len + edge.Y1 * dx / len;
            var key = ((long)Math.Round(ang * 360.0), (long)Math.Round(off * 10),
                edge.Nx, edge.Ny, edge.Nz, edge.Off,
                keepCurtainCategories && IsCurtainComponent(edge.CategoryId) ? edge.CategoryId : 0, edge.TerrainSoilSide);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<CollectedEdge>();
            list.Add(edge);
        }
        var merged = new List<CollectedEdge>(edges.Count);
        foreach (var list in groups.Values)
        {
            if (list.Count == 1) { merged.Add(list[0]); continue; }
            list.Sort(TieOrder);
            bool horizontal = Math.Abs(list[0].Y2 - list[0].Y1) <= Math.Abs(list[0].X2 - list[0].X1);
            var spans = new List<(double Lo, double Hi, CollectedEdge Edge)>(list.Count);
            foreach (var edge in list)
            {
                double lo = horizontal ? Math.Min(edge.X1, edge.X2) : Math.Min(edge.Y1, edge.Y2);
                double hi = horizontal ? Math.Max(edge.X1, edge.X2) : Math.Max(edge.Y1, edge.Y2);
                spans.Add((lo, hi, edge));
            }
            if (cutWidth != null && list.All(edge => edge.IsCut && edge.ViewLineStyleId == 0))
            {
                var cuts = spans.Select(span => (span.Lo, span.Hi, span.Edge, Width: cutWidth(span.Edge)))
                    .OrderByDescending(span => span.Width).ToArray();
                if (cuts[0].Width > cuts[^1].Width)
                {
                    // A wider pen covers only the part supplied by that cut, not the whole joined edge.
                    var ends = cuts.SelectMany(span => new[] { span.Lo, span.Hi }).Distinct().Order().ToArray();
                    int owner = -1, start = 0;
                    for (int i = 0; i < ends.Length; i++)
                    {
                        int next = i + 1 == ends.Length ? -1
                            : Array.FindIndex(cuts, span => span.Lo <= ends[i] && span.Hi >= ends[i + 1]);
                        if (next == owner) continue;
                        if (owner >= 0)
                            merged.Add(WithSpan(cuts[owner].Edge, ends[start], ends[i], horizontal));
                        owner = next;
                        start = i;
                    }
                    continue;
                }
            }
            spans = spans.OrderBy(span => span.Lo).ToList();
            double curLo = spans[0].Lo, curHi = spans[0].Hi, curDepth = spans[0].Edge.Depth;
            var cur = spans[0].Edge;
            bool lengthened = false;
            for (int i = 1; i < spans.Count; i++)
            {
                if (spans[i].Lo < curHi - 0.1)
                {
                    lengthened |= spans[i].Hi > curHi + 0.1;
                    curHi = Math.Max(curHi, spans[i].Hi);
                    curDepth = Math.Max(curDepth, spans[i].Edge.Depth);
                }
                else
                {
                    Emit();
                    cur = spans[i].Edge;
                    curLo = spans[i].Lo; curHi = spans[i].Hi; curDepth = spans[i].Edge.Depth;
                    lengthened = false;
                }
            }
            Emit();

            // A line that another edge lengthens is no longer a piece of any one edge.
            void Emit() => merged.Add(WithSpan(cur, curLo, curHi, horizontal) with
            {
                Depth = curDepth, Unsliced = lengthened ? null : cur.Unsliced,
            });
        }
        merged.Sort(FarthestFirst);
        return merged;
    }

    /// <summary>Collapses coincident modeling drawn several times into one inked line: edges parallel within
    /// 50 mm, within 50 mm of depth, overlapping over most of their length and of about the same length (a railing
    /// family drawing one board four times, a window jamb doubled by its frame). Only full duplicates collapse: a
    /// short edge on a long one stays (a head on a wall top), lines farther apart in depth stay (a rail in front
    /// of its wall), and staggered layers stay. Lines collapse only when they would print as one stroke: closer
    /// than the stroke width, or within a millimetre. The nearest edge survives, the way the reference inks the
    /// visible one. <paramref name="isometricStandIn"/> also lets the nearer of two lines that print apart stand
    /// for both when their depths differ.</summary>
    internal static List<CollectedEdge> ConsolidateCoincident(List<CollectedEdge> edges,
        bool keepFineSectionProfiles = false, double strokeWidth = 0, Func<CollectedEdge, double>? cutWidth = null,
        bool isometricStandIn = false, bool keepCurtainCategories = false, Func<CollectedEdge, double>? strokeOf = null)
    {
        const double ToleranceMillimetres = 50.0, DuplicateMillimetres = 1.0;
        var survivors = new List<CollectedEdge>(edges.Count);
        List<CollectedEdge>? fineProfiles = null;
        foreach (var edge in edges.OrderBy(e => e.MidDepth).ThenBy(e => e, TieOrder))
        {
            double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (!(len > 1e-9)) continue;
            bool horizontal = Math.Abs(dy) <= Math.Abs(dx);
            double lo = horizontal ? Math.Min(edge.X1, edge.X2) : Math.Min(edge.Y1, edge.Y2);
            double hi = horizontal ? Math.Max(edge.X1, edge.X2) : Math.Max(edge.Y1, edge.Y2);
            bool absorbed = false;
            for (int k = 0; k < survivors.Count; k++)
            {
                var kept = survivors[k];
                if (keepCurtainCategories && edge.CategoryId != kept.CategoryId && !edge.IsCut && !kept.IsCut
                    && IsCurtainComponent(edge.CategoryId) && IsCurtainComponent(kept.CategoryId)) continue;
                double kdx = kept.X2 - kept.X1, kdy = kept.Y2 - kept.Y1;
                double klen = Math.Sqrt(kdx * kdx + kdy * kdy);
                if (!(klen > 1e-9)) continue;
                bool kHorizontal = Math.Abs(kdy) <= Math.Abs(kdx);
                if (kHorizontal != horizontal) continue;
                // Parallel within the tolerance: the perpendicular distance of both ends.
                double sep = horizontal
                    ? Math.Max(Math.Abs(edge.Y1 - kept.Y1), Math.Abs(edge.Y2 - kept.Y2))
                    : Math.Max(Math.Abs(edge.X1 - kept.X1), Math.Abs(edge.X2 - kept.X2));
                if (sep > ToleranceMillimetres) continue;
                // The reference inks a beam's edge as often as the file draws it: its sheet export carries a beam's lower
                // edge twice at one place, and the doubled stroke prints darker. Projected framing edges that coincide
                // within a millimetre stay; framing edges farther apart still collapse when they print as one stroke.
                if (sep <= DuplicateMillimetres && !edge.IsCut && !kept.IsCut
                    && edge.CategoryId == (int)BuiltInCategory.OST_StructuralFraming
                    && kept.CategoryId == (int)BuiltInCategory.OST_StructuralFraming) continue;
                // Both silhouette edges of a fixture's cylinder are visible even within one pen width.
                if (sep > 0.1 && keepFineSectionProfiles && edge.FixtureCylinder is { } cylinder
                    && kept.FixtureCylinder == cylinder) continue;
                // The two sides of a cut tread or riser can be only 50 mm apart.
                if (sep > 0.1 && keepFineSectionProfiles
                    && (edge.IsCut && IsStairBodyCategory(edge.CategoryId) || kept.IsCut && IsStairBodyCategory(kept.CategoryId))) continue;
                if (Math.Abs(edge.MidDepth - kept.MidDepth) > ToleranceMillimetres) continue;
                // Lines that print apart both stay. The isometric stand-in for a 3D view, which applies none of that
                // view's crop or visibility, keeps the older rule: the nearer line still stands for both across depths.
                double stroke = strokeOf != null ? (strokeOf(edge) + strokeOf(kept)) / 2 : strokeWidth;
                if (sep > Math.Max(DuplicateMillimetres, stroke)
                    && (!isometricStandIn || Math.Abs(edge.MidDepth - kept.MidDepth) <= DuplicateMillimetres)) continue;
                double klo = horizontal ? Math.Min(kept.X1, kept.X2) : Math.Min(kept.Y1, kept.Y2);
                double khi = horizontal ? Math.Max(kept.X1, kept.X2) : Math.Max(kept.Y1, kept.Y2);
                double overlap = Math.Min(hi, khi) - Math.Max(lo, klo);
                double shorter = Math.Min(len, klen);
                if (overlap < 0.8 * shorter) continue;
                if (Math.Min(len, klen) < 0.8 * Math.Max(len, klen)) continue;
                if (sep > 0.1 && !edge.IsCut && !kept.IsCut && keepFineSectionProfiles
                    && (edge.CategoryId == (int)BuiltInCategory.OST_Doors || IsRailingCategory(edge.CategoryId))
                    && kept.CategoryId == edge.CategoryId
                    && edge.FaceA >= 0 && kept.FaceA >= 0
                    && (edge.FaceA == kept.FaceA || edge.FaceA == kept.FaceB
                        || edge.FaceB >= 0 && (edge.FaceB == kept.FaceA || edge.FaceB == kept.FaceB)))
                    (fineProfiles ??= []).Add(edge);
                // Two cuts along one line at one depth: neither is nearer, so the heavier pen prints.
                if (cutWidth != null && edge.IsCut && kept.IsCut
                    && Math.Abs(edge.MidDepth - kept.MidDepth) <= DuplicateMillimetres && cutWidth(edge) > cutWidth(kept))
                    survivors[k] = edge;
                absorbed = true;
                break;
            }
            if (!absorbed) survivors.Add(edge);
        }
        survivors.Sort(FarthestFirst);
        if (fineProfiles != null)
        {
            // Recover both edges of the same profile face without changing the model edge selection.
            var inked = survivors.Select(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToHashSet();
            foreach (var edge in fineProfiles)
                if (inked.Add(ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)))
                    survivors.Add(edge);
        }
        return survivors;
    }

    internal static bool HeaderOutlineIsBeforePlane(Element element, double[] direction, double planeDepth)
        // An RPC outline can reach the view plane even when all its proxy triangles lie in front of it.
        => element.BoundingBoxIsHeaderOutline && element.BoundingBox is { Length: 6 } bounds
            && bounds.All(double.IsFinite)
            && Enumerable.Range(0, 3).Sum(i => bounds[direction[i] < 0 ? i : i + 3] * direction[i])
                * FeetToMillimetres < planeDepth;

    internal static bool SpansSectionPlane(List<GeoFace> faces, double[] direction, double planeDepth)
    {
        foreach (var face in faces)
        {
            if (face.OuterVertices is not { Count: >= 3 } vertices) continue;
            bool before = false, beyond = false;
            foreach (var vertex in vertices)
            {
                double depth = Project(vertex, direction);
                before |= depth < planeDepth - 1e-6;
                beyond |= depth > planeDepth + 1e-6;
                if (before && beyond) return true;
            }
        }
        return false;
    }

    private static bool IsStairBodyCategory(int category) => category is
        (int)BuiltInCategory.OST_Stairs or (int)BuiltInCategory.OST_StairsRuns or (int)BuiltInCategory.OST_StairsTrisers;

    private static bool AddTaperedRoofLayers(List<DetailAnnotations.LayerBoundary> output,
        List<List<(double X, double Y)>> rings, Internal.RawCompoundStructureLayer[] layers, int variableLayer,
        double[] right, double[] up, (double X0, double Y0, double X1, double Y1) crop,
        RvtDocument document, List<DetailAnnotations.LayerHatch>? hatches, double[]? viewOrigin, double? hatchPen,
        bool halftone = false)
    {
        const double tolerance = 0.01;
        if (Math.Abs(up[2] - 1) > 1e-6 || (uint)variableLayer >= (uint)layers.Length) return false;

        var widths = layers.Select(layer => BitConverter.Int64BitsToDouble(layer.LayerWidthBits)
            * FeetToMillimetres).ToArray();
        if (widths.Any(width => !(width is >= 0 and < 10000))) return false;

        double fixedAbove = widths.Take(variableLayer).Sum();
        double fixedBelow = widths.Skip(variableLayer + 1).Sum();
        var profiles = new List<((double X, double Y)[] Top, double Bottom)>();
        bool differsFromNominal = false;
        foreach (var ring in rings)
        {
            double bottom = ring.Min(point => point.Y);
            int bottomEdge = ring.FindIndex(point => point.Y == bottom);
            int previous = (bottomEdge + ring.Count - 1) % ring.Count;
            if (Math.Abs(ring[previous].Y - bottom) < tolerance) bottomEdge = previous;
            if (ring.Count < 4 || Math.Abs(ring[(bottomEdge + 1) % ring.Count].Y - bottom) >= tolerance) return false;

            var top = Enumerable.Range(2, ring.Count - 2).Select(i => ring[(bottomEdge + i) % ring.Count]).ToArray();
            var a = ring[bottomEdge];
            var b = ring[(bottomEdge + 1) % ring.Count];
            if (Math.Abs(b.X - top[0].X) >= tolerance || Math.Abs(a.X - top[^1].X) >= tolerance
                || top.Any(point => point.Y <= bottom + fixedBelow + fixedAbove + tolerance))
                return false;

            if (a.X < b.X) Array.Reverse(top);
            for (int i = 1; i < top.Length; i++)
                if (top[i].X <= top[i - 1].X + tolerance) return false;
            profiles.Add((top, bottom));
            differsFromNominal |= top.Any(point =>
                Math.Abs(point.Y - bottom - fixedBelow - fixedAbove - widths[variableLayer]) >= 0.1);
        }
        if (!differsFromNominal) return false;

        // A shape-edited roof with a flat deck has two independent layer stacks. The
        // upper layers follow the raised surface, and the lower ones start at the deck.
        foreach (var (top, bottom) in profiles)
        {
            var upper = top;
            double depth = 0;
            double lowerHeight = bottom + fixedBelow;
            for (int i = 0; i < layers.Length; i++)
            {
                if (i != variableLayer && widths[i] == 0) continue;
                (double X, double Y)[] lower;
                if (i < variableLayer)
                {
                    depth += widths[i];
                    lower = top.Select(point => (point.X, point.Y - depth)).ToArray();
                }
                else
                {
                    if (i > variableLayer) lowerHeight -= widths[i];
                    lower = [(top[0].X, lowerHeight), (top[^1].X, lowerHeight)];
                }

                if (hatches != null && viewOrigin is { Length: 3 }
                    && DetailAnnotations.CutGrids(document, layers[i].RawMaterialId) is { } grids)
                {
                    var band = upper.Concat(lower.AsEnumerable().Reverse()).ToList();
                    hatches.Add(new(band, grids, Project(viewOrigin, right), Project(viewOrigin, up), PenWidth: hatchPen ?? 0.1,
                        Color: RoofPatternColor(document, layers[i].RawMaterialId, halftone)));
                }

                if (i < variableLayer || (i < layers.Length - 1 && lowerHeight > bottom + tolerance))
                    for (int j = 1; j < lower.Length; j++)
                        if (ClipSegment(lower[j - 1].X, lower[j - 1].Y, lower[j].X, lower[j].Y,
                            crop.X0, crop.Y0, crop.X1, crop.Y1, out double ax, out double ay, out double bx, out double by)
                            && (ax, ay) != (bx, by))
                            output.Add(new((ax, ay), (bx, by), (int)BuiltInCategory.OST_Roofs));
                upper = lower;
            }
        }

        return true;
    }

    // Roof layers print their patterns black; a faded section prints them in halftone like its other cut patterns.
    private static PdfColor? RoofPatternColor(RvtDocument document, int materialId, bool halftone) =>
        halftone ? DetailAnnotations.CutPatternColor(document, materialId, halftone) : null;

    private static void AddRoofLayers(List<DetailAnnotations.LayerBoundary> output,
        IEnumerable<(double X1, double Y1, double X2, double Y2, double Nx, double Ny, double Nz,
            int TypeId, int CategoryId, double Depth)> chords,
        List<List<(double X, double Y)>> rings, Internal.RawCompoundStructureLayer[] layers,
        double[] right, double[] up, double[] direction, (double X0, double Y0, double X1, double Y1) crop,
        RvtDocument document, List<DetailAnnotations.LayerHatch>? hatches, double[]? viewOrigin, int hostId, bool splitCut,
        double? hatchPen = null, bool halftone = false)
    {
        var sides = chords.ToArray();
        if (splitCut)
        {
            // The two ends of a roof opening split each intersected skin plane into several chords.
            sides = sides.DistinctBy(side =>
            {
                double nx = side.Nx * right[0] + side.Ny * right[1] + side.Nz * right[2];
                double ny = side.Nx * up[0] + side.Ny * up[1] + side.Nz * up[2];
                return (side.Nx, side.Ny, side.Nz, Math.Round(nx * side.X1 + ny * side.Y1, 6));
            }).ToArray();
        }
        var tops = sides.Where(side => side.Nz > 0.01).Take(3).ToArray();
        if (tops.Length is 0 or > 2) return;
        // A common high end and eaves on opposite sides identify a single ridge.
        if (tops is [var first, var second])
        {
            if (rings.Count != 1) return;
            double ridgeY = Math.Max(first.Y1, first.Y2);
            double ridgeX = first.Y1 > first.Y2 ? first.X1 : first.X2;
            double secondRidgeY = Math.Max(second.Y1, second.Y2);
            double secondRidgeX = second.Y1 > second.Y2 ? second.X1 : second.X2;
            if (Math.Abs(ridgeX - secondRidgeX) > 0.1 || Math.Abs(ridgeY - secondRidgeY) > 0.1
                || Math.Min(first.Y1, first.Y2) >= ridgeY - 0.1
                || Math.Min(second.Y1, second.Y2) >= ridgeY - 0.1
                || (first.X1 + first.X2 - 2 * ridgeX) * (second.X1 + second.X2 - 2 * ridgeX) >= 0)
                return;
        }

        var widths = layers.Select(layer => BitConverter.Int64BitsToDouble(layer.LayerWidthBits)
            * FeetToMillimetres).ToArray();
        if (widths.Any(width => !(width is >= 0 and < 10000))) return;
        double thickness = widths.Sum();
        var planes = new List<(double[] Normal, double Distance)>();
        foreach (var top in tops)
        {
            if ((!splitCut && Math.Abs(top.Nx * direction[0] + top.Ny * direction[1] + top.Nz * direction[2]) >= 1e-6)
                || sides.Where(bottom => top.Nx * bottom.Nx + top.Ny * bottom.Ny + top.Nz * bottom.Nz < -1 + 1e-6)
                    .Take(2).ToArray() is not [var bottom])
                return;
            var normal = new[] { top.Nx * right[0] + top.Ny * right[1] + top.Nz * right[2],
                top.Nx * up[0] + top.Ny * up[1] + top.Nz * up[2], 0d };
            double measured = (top.X1 - bottom.X1) * normal[0] + (top.Y1 - bottom.Y1) * normal[1];
            if (Math.Abs(thickness - measured) >= 0.1) return;
            planes.Add((normal, top.X1 * normal[0] + top.Y1 * normal[1]));
        }

        foreach (var ring in rings)
        {
            var profile = ring.Select(point => new[] { point.X, point.Y, 0d }).ToList();
            double offset = 0;
            for (int layer = 0; layer < widths.Length; layer++)
            {
                double start = offset, width = widths[layer];
                offset += width;
                if (width <= 0) continue;

                bool drawBoundary = layer < widths.Length - 1 && offset >= 0.01 && thickness - offset >= 0.01;
                var grids = hatches != null && viewOrigin is { Length: 3 }
                    ? DetailAnnotations.CutGrids(document, layers[layer].RawMaterialId) : null;
                if (!drawBoundary && grids == null) continue;

                for (int i = 0; i < planes.Count; i++)
                {
                    var (normal, distance) = planes[i];
                    if (grids != null)
                    {
                        var band = RoofMaterialBand(ring, planes[i], planes.Count == 2 ? planes[1 - i] : null,
                            start, offset);
                        if (band.Count >= 3 && Math.Abs(PlanPrinter.SignedArea(band)) > 1e-6)
                            hatches!.Add(new(band, grids, Project(viewOrigin!, right), Project(viewOrigin!, up), hatchPen,
                                RoofPatternColor(document, layers[layer].RawMaterialId, halftone)));
                    }
                    if (!drawBoundary) continue;
                    // Projecting the unit roof normal into an oblique section shortens it.
                    double step = (distance - offset) / (normal[0] * normal[0] + normal[1] * normal[1]);
                    var origin = new[] { normal[0] * step, normal[1] * step, 0d };
                    foreach (var (a, b) in CutChords(profile, origin, normal))
                    {
                        double x1 = a[0], y1 = a[1], x2 = b[0], y2 = b[1];
                        if (planes.Count == 2)
                        {
                            var adjacent = planes[1 - i];
                            double da = a[0] * adjacent.Normal[0] + a[1] * adjacent.Normal[1] - adjacent.Distance + offset;
                            double db = b[0] * adjacent.Normal[0] + b[1] * adjacent.Normal[1] - adjacent.Distance + offset;
                            if (da > 0 && db > 0) continue;
                            if (da > 0 || db > 0)
                            {
                                double t = da / (da - db);
                                double x = a[0] + (b[0] - a[0]) * t, y = a[1] + (b[1] - a[1]) * t;
                                if (da > 0) (x1, y1) = (x, y);
                                else (x2, y2) = (x, y);
                            }
                        }
                        if (ClipSegment(x1, y1, x2, y2, crop.X0, crop.Y0, crop.X1, crop.Y1,
                            out double ax, out double ay, out double bx, out double by))
                            output.Add(new((ax, ay), (bx, by), (int)BuiltInCategory.OST_Roofs, hostId, layer));
                    }
                }
            }
        }
    }

    private static List<(double X, double Y)> RoofMaterialBand(List<(double X, double Y)> ring,
        (double[] Normal, double Distance) plane, (double[] Normal, double Distance)? adjacent, double outer, double inner)
    {
        double Depth((double X, double Y) point) => plane.Distance - point.X * plane.Normal[0] - point.Y * plane.Normal[1];
        var band = ClipHalfPlane(ring, point => Depth(point) >= outer, point => Depth(point) - outer);
        band = ClipHalfPlane(band, point => Depth(point) <= inner, point => inner - Depth(point));
        if (adjacent is { } other)
        {
            // The closest exterior plane owns each side of the ridge.
            double RidgeDistance((double X, double Y) point) =>
                other.Distance - point.X * other.Normal[0] - point.Y * other.Normal[1] - Depth(point);
            band = ClipHalfPlane(band, point => RidgeDistance(point) >= 0, RidgeDistance);
        }
        return band;
    }

    private static CollectedEdge? ClipCollectedEdge(CollectedEdge edge,
        (double X0, double Y0, double X1, double Y1) crop)
    {
        if (!ClipSegment(edge.X1, edge.Y1, edge.X2, edge.Y2, crop.X0, crop.Y0, crop.X1, crop.Y1,
            out double x1, out double y1, out double x2, out double y2)
            || (x1, y1) == (x2, y2)) return null;
        return edge with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
    }

    internal static List<CollectedEdge> ResolveRoofWallCutJoins(List<CollectedEdge> edges,
        IReadOnlyList<List<(double X, double Y)>> roofs, IReadOnlyList<List<(double X, double Y)>> walls,
        double depth, (long Nx, long Ny, long Nz, long Off) plane, IReadOnlyList<CollectedEdge>? joinedCoreSeams = null)
    {
        const double tolerance = 1e-5;
        const int roofCategory = (int)BuiltInCategory.OST_Roofs;
        const int wallCategory = (int)BuiltInCategory.OST_Walls;
        var wallBoundaries = Boundaries(walls).ToList();
        var seams = new List<CollectedEdge>();
        foreach (var roof in Boundaries(roofs))
        {
            double dx = roof.X2 - roof.X1, dy = roof.Y2 - roof.Y1;
            bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
            foreach (var wall in wallBoundaries)
            {
                // Counterclockwise rings put their interiors to the left.
                if (dx * (wall.X2 - wall.X1) + dy * (wall.Y2 - wall.Y1) >= 0) continue;
                if (CollinearOverlap(roof, wall, horizontal, tolerance) is { } overlap)
                    seams.Add(WithSpan(roof, overlap.Lo, overlap.Hi, horizontal));
            }
        }
        if (seams.Count == 0) return edges;

        var uniqueSeams = MergeOverlaps(seams)
            .DistinctBy(edge => ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList();
        var result = new List<CollectedEdge>(edges.Count + uniqueSeams.Count);
        foreach (var edge in edges)
        {
            if (edge.IsCut && edge.ViewLineStyleId == 0 && edge.CategoryId is roofCategory or wallCategory)
                result.AddRange(UncoveredCollinearSpans(edge, uniqueSeams, tolerance));
            else
                result.Add(edge);
        }
        if (joinedCoreSeams is { Count: > 0 })
            result.AddRange(uniqueSeams.SelectMany(seam => UncoveredCollinearSpans(seam, joinedCoreSeams, tolerance)));
        else
            result.AddRange(uniqueSeams);
        return result;

        IEnumerable<CollectedEdge> Boundaries(IReadOnlyList<List<(double X, double Y)>> rings)
        {
            foreach (var ring in rings)
            {
                bool counterclockwise = PlanPrinter.SignedArea(ring) > 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % ring.Count];
                    if (!counterclockwise) (a, b) = (b, a);
                    yield return new(a.X, a.Y, b.X, b.Y, depth, depth, -1, -1,
                        plane.Nx, plane.Ny, plane.Nz, plane.Off, CategoryId: roofCategory);
                }
            }
        }
    }

    internal static IEnumerable<CollectedEdge> TrimProjectedEdgesAtCuts(IReadOnlyList<CollectedEdge> edges,
        Func<CollectedEdge, bool>? coversProjection = null)
    {
        const double tolerance = 0.1;
        var cuts = edges.Where(edge => edge.IsCut && (coversProjection?.Invoke(edge) ?? true)).ToList();
        foreach (var edge in edges)
        {
            if (edge.IsCut || edge.ViewLineStyleId > 0 || cuts.Count == 0)
                yield return edge;
            else
                foreach (var span in UncoveredCollinearSpans(edge, cuts, tolerance))
                    yield return span;
        }
    }

    private static (double Lo, double Hi)? CollinearOverlap(
        CollectedEdge edge, CollectedEdge cover, bool horizontal, double tolerance)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= tolerance) return null;

        double Distance(double x, double y) => Math.Abs((x - edge.X1) * dy - (y - edge.Y1) * dx) / length;
        if (Distance(cover.X1, cover.Y1) > tolerance || Distance(cover.X2, cover.Y2) > tolerance) return null;

        double a = horizontal ? edge.X1 : edge.Y1, b = horizontal ? edge.X2 : edge.Y2;
        double c = horizontal ? cover.X1 : cover.Y1, d = horizontal ? cover.X2 : cover.Y2;
        double lo = Math.Max(Math.Min(a, b), Math.Min(c, d));
        double hi = Math.Min(Math.Max(a, b), Math.Max(c, d));
        return hi > lo ? (lo, hi) : null;
    }

    internal static CollectedEdge? CommonCollinearSpan(CollectedEdge edge, CollectedEdge other, double tolerance)
    {
        bool horizontal = Math.Abs(edge.X2 - edge.X1) >= Math.Abs(edge.Y2 - edge.Y1);
        return CollinearOverlap(edge, other, horizontal, tolerance) is { } span && span.Hi - span.Lo > tolerance
            ? WithSpan(edge, span.Lo, span.Hi, horizontal) : null;
    }

    internal static IEnumerable<CollectedEdge> UncoveredCollinearSpans(
        CollectedEdge edge, IReadOnlyList<CollectedEdge> covers, double tolerance)
    {
        bool horizontal = Math.Abs(edge.X2 - edge.X1) >= Math.Abs(edge.Y2 - edge.Y1);
        double a = horizontal ? edge.X1 : edge.Y1, b = horizontal ? edge.X2 : edge.Y2;
        double start = Math.Min(a, b), end = Math.Max(a, b);
        var covered = covers.Where(cover => cover.MidDepth <= edge.MidDepth + tolerance)
            .Select(cover => CollinearOverlap(edge, cover, horizontal, tolerance))
            .OfType<(double Lo, double Hi)>().OrderBy(span => span.Lo);
        double cursor = start;
        foreach (var span in covered)
        {
            if (span.Lo > cursor + tolerance) yield return WithSpan(edge, cursor, span.Lo, horizontal);
            cursor = Math.Max(cursor, span.Hi);
            if (cursor >= end) break;
        }
        if (cursor == start) yield return edge;
        else if (end > cursor + tolerance) yield return WithSpan(edge, cursor, end, horizontal);
    }

    private static List<CollectedEdge> TintEdgesBehindPane(List<CollectedEdge> edges,
        List<(double X, double Y)> pane, double depth, double opacity,
        IReadOnlyDictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>> openings)
    {
        var result = new List<CollectedEdge>(edges.Count);
        double left = pane.Min(p => p.X), right = pane.Max(p => p.X);
        double bottom = pane.Min(p => p.Y), top = pane.Max(p => p.Y);
        var holes = openings.GetValueOrDefault(pane);
        foreach (var edge in edges)
        {
            if (Math.Max(edge.X1, edge.X2) < left || Math.Min(edge.X1, edge.X2) > right
                || Math.Max(edge.Y1, edge.Y2) < bottom || Math.Min(edge.Y1, edge.Y2) > top)
            {
                result.Add(edge);
                continue;
            }

            double Gap((double X, double Y) p) => (edge.EdgeDepth is { } plane
                ? plane.OriginDepth + plane.Dx * p.X + plane.Dy * p.Y : edge.MidDepth) - depth - 1;
            double start = Gap((edge.X1, edge.Y1)), end = Gap((edge.X2, edge.Y2));
            if (edge.IsCut || edge.ViewLineStyleId != 0 || Math.Max(start, end) <= 0)
            {
                result.Add(edge);
                continue;
            }

            var mask = Math.Min(start, end) > 0 ? pane : ClipHalfPlane(pane, point => Gap(point) > 0, Gap);
            if (mask.Count < 3)
            {
                result.Add(edge);
                continue;
            }
            var masks = holes == null ? null
                : new Dictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>> { [mask] = holes };
            result.AddRange(VisibleTerrainEdges([edge], [mask], [], coverBoundary: false, openings: masks));
            result.AddRange(VisibleTerrainEdges([edge], [mask], [], coverBoundary: false, openings: masks, keepCovered: true)
                .Select(piece => piece with { PaneTransmission = piece.PaneTransmission * (1 - opacity) }));
        }
        return result;
    }

    private static CollectedEdge WithSpan(CollectedEdge edge, double lo, double hi, bool horizontal)
    {
        double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
        double denom = horizontal ? dx : dy;
        if (Math.Abs(denom) < 1e-12) return edge;
        double baseLo = horizontal ? edge.X1 : edge.Y1;
        double t0 = (lo - baseLo) / denom, t1 = (hi - baseLo) / denom;
        return edge with
        {
            X1 = edge.X1 + t0 * dx,
            Y1 = edge.Y1 + t0 * dy,
            X2 = edge.X1 + t1 * dx,
            Y2 = edge.Y1 + t1 * dy,
        };
    }

    internal static IEnumerable<CollectedEdge> VisibleTerrainEdges(IEnumerable<CollectedEdge> terrainEdges,
        IEnumerable<List<(double X, double Y)>> polygons, List<(double From, double To)> pads,
        double minimumLengthSquared = 0.01, bool coverBoundary = true, bool coverOppositeEdges = false,
        IReadOnlyDictionary<List<(double X, double Y)>, List<List<(double X, double Y)>>>? openings = null,
        bool preserveDashOrigin = false, bool keepCovered = false, double boundaryTolerance = 1e-5)
    {
        // Clip projected segments to the requested side of the opaque polygons.
        var masks = polygons.Select(points => (Points: points, X0: points.Min(p => p.X), Y0: points.Min(p => p.Y),
            X1: points.Max(p => p.X), Y1: points.Max(p => p.Y))).ToList();
        foreach (var edge in terrainEdges)
        {
            double dx = edge.X2 - edge.X1, dy = edge.Y2 - edge.Y1;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared < minimumLengthSquared) continue;
            double crossTolerance = coverOppositeEdges ? 1e-5 * Math.Sqrt(lengthSquared) : 0;
            double left = Math.Min(edge.X1, edge.X2), right = Math.Max(edge.X1, edge.X2);
            double bottom = Math.Min(edge.Y1, edge.Y2), top = Math.Max(edge.Y1, edge.Y2);
            var covered = new List<(double From, double To)>();
            // A building pad replaces the terrain within its footprint, at every height in the section.
            foreach (var (from, to) in pads)
            {
                if (right <= from || left >= to) continue;
                if (Math.Abs(dx) < 1e-9)
                {
                    covered.Add((0, 1));
                    break;
                }
                double t0 = (from - edge.X1) / dx, t1 = (to - edge.X1) / dx;
                covered.Add((Math.Max(0, Math.Min(t0, t1)), Math.Min(1, Math.Max(t0, t1))));
            }
            foreach (var (polygon, x0, y0, x1, y1) in masks)
            {
                if (x1 < left || x0 > right || y1 < bottom || y0 > top) continue;
                var crossings = new List<double> { 0, 1 };
                var holes = openings?.GetValueOrDefault(polygon);
                AddCrossings(polygon);
                if (holes != null)
                    foreach (var hole in holes) AddCrossings(hole);
                crossings.Sort();
                for (int i = 1; i < crossings.Count; i++)
                {
                    double from = crossings[i - 1], to = crossings[i];
                    if (to - from < 1e-9) continue;
                    double mid = (from + to) / 2;
                    double x = edge.X1 + dx * mid, y = edge.Y1 + dy * mid;
                    if (PointInPolygon(x, y, polygon) && (coverBoundary || DistToPolygon(x, y, polygon) > boundaryTolerance)
                        && holes?.Any(hole => PointInPolygon(x, y, hole)) != true)
                        covered.Add((from, to));
                }

                void AddCrossings(List<(double X, double Y)> ring)
                {
                    for (int i = 0; i < ring.Count; i++)
                    {
                        var a = ring[i];
                        var b = ring[(i + 1) % ring.Count];
                        double ex = b.X - a.X, ey = b.Y - a.Y;
                        double ax = a.X - edge.X1, ay = a.Y - edge.Y1;
                        if (coverOppositeEdges && dx * ex + dy * ey < 0)
                        {
                            double bx = b.X - edge.X1, by = b.Y - edge.Y1;
                            if (Math.Abs(ax * dy - ay * dx) <= crossTolerance && Math.Abs(bx * dy - by * dx) <= crossTolerance)
                            {
                                // Opposite boundary directions put material on both sides of their common span.
                                double from = Math.Max(0, (bx * dx + by * dy) / lengthSquared);
                                double to = Math.Min(1, (ax * dx + ay * dy) / lengthSquared);
                                if (to > from) covered.Add((from, to));
                                continue;
                            }
                        }
                        double denominator = dx * ey - dy * ex;
                        if (Math.Abs(denominator) < 1e-9) continue;
                        double t = (ax * ey - ay * ex) / denominator;
                        double u = (ax * dy - ay * dx) / denominator;
                        if (t > 0 && t < 1 && u >= 0 && u <= 1) crossings.Add(t);
                    }
                }
            }
            if (covered.Count == 0)
            {
                if (!keepCovered) yield return edge;
                continue;
            }
            double cursor = 0;
            foreach (var (from, to) in covered.OrderBy(interval => interval.From))
            {
                if (keepCovered)
                {
                    double start = Math.Max(from, cursor);
                    if (to > start + 1e-9) yield return Slice(start, to);
                }
                else if (from > cursor + 1e-9) yield return Slice(cursor, from);
                cursor = Math.Max(cursor, to);
            }
            if (!keepCovered && cursor < 1 - 1e-9) yield return Slice(cursor, 1);

            CollectedEdge Slice(double from, double to) => edge with
            {
                X1 = edge.X1 + dx * from, Y1 = edge.Y1 + dy * from,
                X2 = edge.X1 + dx * to, Y2 = edge.Y1 + dy * to,
                UnclippedViewLine = preserveDashOrigin && edge.ViewLineStyleId > 0 && (from > 1e-9 || to < 1 - 1e-9)
                    ? edge.UnclippedViewLine ?? edge : edge.UnclippedViewLine,
            };
        }
    }

    private static IEnumerable<List<(double X, double Y)>> GroundSpans(TerrainHatch terrain, double baseY)
    {
        foreach (var edge in terrain.Profile)
        {
            if (Math.Abs(edge.X1 - edge.X2) < 1e-9 || baseY >= Math.Max(edge.Y1, edge.Y2)) continue;
            double x1 = edge.X1, y1 = edge.Y1, x2 = edge.X2, y2 = edge.Y2;
            if (y1 < baseY)
            {
                x1 += (x2 - x1) * (baseY - y1) / (y2 - y1);
                y1 = baseY;
            }
            else if (y2 < baseY)
            {
                x2 += (x1 - x2) * (baseY - y2) / (y1 - y2);
                y2 = baseY;
            }
            yield return [(x1, y1), (x2, y2), (x2, baseY), (x1, baseY)];
        }
    }

    internal static IEnumerable<List<(double X, double Y)>> JoinedGroundSpans(TerrainHatch terrain)
    {
        const double tolerance = 1e-6;
        var spans = GroundSpans(terrain, terrain.BaseY)
            .Select(ring => ring[0].X < ring[1].X ? (Left: ring[0], Right: ring[1]) : (Left: ring[1], Right: ring[0]))
            .OrderBy(span => span.Left.X);
        var profile = new List<(double X, double Y)>();
        foreach (var (left, right) in spans)
        {
            if (profile.Count == 0) profile.Add(left);
            else if (Math.Abs(profile[^1].X - left.X) > tolerance || right.X <= profile[^1].X)
            {
                yield return Close(profile);
                profile = [left];
            }
            else if (Math.Abs(profile[^1].Y - left.Y) > tolerance)
            {
                // The grade can step at a pad edge. Below the step the two soil spans form one mask.
                profile.Add((profile[^1].X, left.Y));
            }
            profile.Add(right);
        }
        if (profile.Count > 0) yield return Close(profile);

        List<(double X, double Y)> Close(List<(double X, double Y)> points)
        {
            points.Add((points[^1].X, terrain.BaseY));
            points.Add((points[0].X, terrain.BaseY));
            return points;
        }
    }

    internal static List<List<(double X, double Y)>>? ClosedSectionWithOpenings(IReadOnlyList<GeoFace> faces,
        double[] origin, double[] direction, double[] horizontal, double[] vertical, bool allowUncutCurvedPatches = false)
    {
        if (faces.Any(face => face.OuterVertices is not { Count: >= 3 } outer
            || face.CurvedSurface && (!allowUncutCurvedPatches || !PatchOutsideCut(outer))
            || (face.InnerLoops?.Count ?? 0) > (face.InnerVertices?.Count ?? 0))) return null;

        var rings = ClosedSectionRings(faces, origin, direction, horizontal, vertical,
            requireClosed: true, includeFaceOpenings: true).ToList();
        // shortcut: nested profiles need a cut mask with holes.
        return rings.Count > 0 && !HasNestedSectionRings(rings) ? rings : null;

        bool PatchOutsideCut(List<double[]> vertices)
        {
            // The placed curved surface is tessellated into patches. A patch wholly on either
            // side contributes no chord to this cut.
            double depth = Project(origin, direction, 1);
            const double tolerance = 0.01;
            return vertices.All(point => Project(point, direction) > depth + tolerance)
                || vertices.All(point => Project(point, direction) < depth - tolerance);
        }
    }

    private static bool HasJoinedWallEndFinish(RvtDocument document, Element wall, double[] normal, int finish)
    {
        if (wall.Location is not { CurveType: "Line", Direction.Length: 3 } axis) return false;
        double alignment = Project(normal, axis.Direction!, 1);
        if (Math.Abs(alignment) < 1 - 1e-9) return false;

        int end = alignment > 0 ? 1 : 0;
        return wall.SerializedWallEndJoins?.Any(join => join.End == end && join.ElementId != wall.Id
            && document.GetElement(join.ElementId) is { CategoryId: (int)BuiltInCategory.OST_Walls } neighbor
            && document.GetElement(neighbor.TypeId)?.SerializedHostTypeLayers?.Any(layer =>
                layer.RawFunction is 4 or 5 && layer.RawMaterialId == finish) == true) == true;
    }

    internal static bool HasNestedSectionRings(List<List<(double X, double Y)>> rings) =>
        rings.Any(ring => rings.Any(other => other != ring && PointInPolygon(ring[0].X, ring[0].Y, other)));

    private static HashSet<GeoFace>? OutwardConvexStairFaces(GeometryData geometry)
    {
        if (geometry.BrepSolids == null) return null;
        var outward = new HashSet<GeoFace>();
        foreach (var solid in geometry.BrepSolids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Count < 4
                || solid.FaceIndices.Any(index => (uint)index >= (uint)geometry.Faces.Count))
                continue;
            var faces = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
            if (faces.Any(face => !face.PlaneSurface || face.OuterVertices is not { Count: >= 3 }))
                continue;

            var vertices = faces.SelectMany(face => face.OuterVertices!).ToArray();
            // The original face normals point outward only when the shell lies behind every supporting plane.
            if (faces.All(face =>
            {
                double depth = Project(face.OuterVertices![0], face.Normal);
                return vertices.All(point => Project(point, face.Normal) <= depth + 1e-6);
            }))
                outward.UnionWith(faces);
        }
        return outward.Count > 0 ? outward : null;
    }

    internal static IEnumerable<List<(double X, double Y)>> ClosedSectionRings(IReadOnlyList<GeoFace> faces,
        double[] origin, double[] direction, double[] horizontal, double[] vertical, bool requireClosed = false,
        bool includeFaceOpenings = false, bool joinNearbyEnds = false)
    {
        if (!includeFaceOpenings && faces.Any(face => face.InnerVertices is { Count: > 0 } || face.InnerLoops is { Count: > 0 }))
            yield break;
        var points = new Dictionary<(long, long), (double X, double Y)>();
        var neighbors = new Dictionary<(long, long), HashSet<(long, long)>>();
        foreach (var face in faces)
        {
            if (face.CurvedSurface || face.OuterVertices is not { Count: >= 3 } corners) continue;
            var ring = corners.Select(p => new[] { p[0] * FeetToMillimetres, p[1] * FeetToMillimetres,
                p[2] * FeetToMillimetres }).ToList();
            var chords = includeFaceOpenings ? CutFaceChords(face, ring, origin, direction)
                : CutChords(ring, origin, direction);
            if (chords == null) yield break;
            foreach (var (from, to) in chords)
            {
                var a = (X: Project(from, horizontal, 1), Y: Project(from, vertical, 1));
                var b = (X: Project(to, horizontal, 1), Y: Project(to, vertical, 1));
                var ka = ((long)Math.Round(a.X * 10), (long)Math.Round(a.Y * 10));
                var kb = ((long)Math.Round(b.X * 10), (long)Math.Round(b.Y * 10));
                if (ka == kb) continue;
                if (points.TryAdd(ka, a)) neighbors.Add(ka, []);
                if (points.TryAdd(kb, b)) neighbors.Add(kb, []);
                neighbors[ka].Add(kb);
                neighbors[kb].Add(ka);
            }
        }
        if (joinNearbyEnds && !JoinSectionEnds(points, neighbors)) yield break;
        if (requireClosed && neighbors.Values.Any(end => end.Count != 2)) yield break;
        var visited = new HashSet<(long, long)>();
        foreach (var start in points.Keys)
        {
            if (!visited.Add(start) || neighbors[start].Count != 2) continue;
            var ring = new List<(double X, double Y)> { points[start] };
            var current = neighbors[start].First();
            var previous = start;
            while (neighbors[current].Count == 2 && visited.Add(current))
            {
                ring.Add(points[current]);
                var next = neighbors[current].First(neighbor => neighbor != previous);
                previous = current;
                current = next;
            }
            if (current == start && ring.Count >= 3 && Math.Abs(PlanPrinter.SignedArea(ring)) > 1e-6)
                yield return ring;
        }
    }

    private static bool JoinSectionEnds(Dictionary<(long, long), (double X, double Y)> points,
        Dictionary<(long, long), HashSet<(long, long)>> neighbors)
    {
        var ends = neighbors.Where(entry => entry.Value.Count == 1).Select(entry => entry.Key).ToArray();
        if (ends.Length == 0) return true;
        // Match unmatched ends across rounding cells within the same 0.1 mm resolution.
        const double tolerance = 0.1;
        var pairs = new Dictionary<(long, long), (long, long)>();
        foreach (var end in ends)
        {
            var nearby = ends.Where(other => other != end && !neighbors[end].Contains(other)
                && WithinTolerance(points[end], points[other])).Take(2).ToArray();
            if (nearby.Length != 1) return false;
            pairs.Add(end, nearby[0]);
        }
        foreach (var (end, other) in pairs)
        {
            if (end.CompareTo(other) >= 0) continue;
            var next = neighbors[other].Single();
            neighbors[next].Remove(other);
            neighbors[next].Add(end);
            neighbors[end].Add(next);
            neighbors.Remove(other);
            points.Remove(other);
        }
        return true;

        static bool WithinTolerance((double X, double Y) a, (double X, double Y) b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return dx * dx + dy * dy <= tolerance * tolerance;
        }
    }

    private static List<(double[] A, double[] B)>? CutFaceChords(GeoFace face, List<double[]> ring,
        double[] origin, double[] direction)
    {
        var chords = CutChords(ring, origin, direction);
        if (face.InnerVertices is not { Count: > 0 } holes) return chords;
        var openings = holes.SelectMany(hole => CutChords(hole.Select(p => new[]
            { p[0] * FeetToMillimetres, p[1] * FeetToMillimetres, p[2] * FeetToMillimetres }).ToList(),
            origin, direction)).ToList();
        return openings.Count == 0 ? chords : SubtractFaceOpeningChords(chords, openings);
    }

    private static List<(double[] A, double[] B)>? SubtractFaceOpeningChords(
        List<(double[] A, double[] B)> outer, List<(double[] A, double[] B)> openings)
    {
        if (outer.Count == 0) return null;
        // Every crossing of a planar face lies on one line. Sort its endpoints along the dominant axis.
        var (start, end) = outer[0];
        int axis = Enumerable.Range(0, 3).MaxBy(i => Math.Abs(end[i] - start[i]));
        var holes = openings.Select(chord => Ascending(chord.A, chord.B)).OrderBy(hole => hole.Low[axis]).ToList();
        var result = new List<(double[] A, double[] B)>();
        int matched = 0;
        foreach (var (a, b) in outer)
        {
            var (low, high) = Ascending(a, b);
            var cursor = low;
            foreach (var (first, last) in holes)
            {
                if (first[axis] < low[axis] || last[axis] > high[axis]) continue;
                if (first[axis] < cursor[axis]) return null;
                if (first[axis] > cursor[axis]) result.Add((cursor, first));
                cursor = last;
                matched++;
            }
            if (cursor[axis] < high[axis]) result.Add((cursor, high));
        }
        return matched == holes.Count ? result : null;

        (double[] Low, double[] High) Ascending(double[] a, double[] b) => a[axis] <= b[axis] ? (a, b) : (b, a);
    }

    internal static IEnumerable<CollectedEdge> OutlineJoinedRings(List<List<(double X, double Y)>> rings, int category,
        bool coverOppositeEdges = false, bool retainSource = false, bool snapEndpoints = true)
    {
        var edges = new Dictionary<((double X, double Y) A, (double X, double Y) B), (CollectedEdge Edge, int Sides)>();
        for (int ringIndex = 0; ringIndex < rings.Count; ringIndex++)
        {
            var ring = rings[ringIndex];
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                var start = snapEndpoints ? (Math.Round(a.X * 10), Math.Round(a.Y * 10)) : a;
                var end = snapEndpoints ? (Math.Round(b.X * 10), Math.Round(b.Y * 10)) : b;
                if (start == end) continue;
                // Counterclockwise rings put their interiors on the left of each directed edge.
                bool forward = start.CompareTo(end) < 0;
                var key = forward ? (start, end) : (end, start);
                int side = forward ? 1 : 2;
                if (edges.TryGetValue(key, out var existing))
                    edges[key] = (existing.Edge, existing.Sides | side);
                else
                    edges.Add(key, (new(a.X, a.Y, b.X, b.Y, 0, 0, -1, -1, 0, 0, 0, 0, false, category)
                        { SourceRingEdge = retainSource ? (ringIndex, i) : null }, side));
            }
        }
        return VisibleTerrainEdges(edges.Values.Where(e => e.Sides != 3).Select(e => e.Edge), rings, [],
            coverBoundary: false, coverOppositeEdges: coverOppositeEdges);
    }

    private static double Project(double[] point, double[] basis, double units = FeetToMillimetres) =>
        (point[0] * basis[0] + point[1] * basis[1] + point[2] * basis[2]) * units;

    private static double Project(double[] point, DirectionVector basis, double units = FeetToMillimetres) =>
        (point[0] * basis.X + point[1] * basis.Y + point[2] * basis.Z) * units;

    private static double Project(DirectionVector point, double[] basis, double units = FeetToMillimetres) =>
        (point.X * basis[0] + point.Y * basis[1] + point.Z * basis[2]) * units;

    private static IEnumerable<CollectedEdge> SiteWireEdges(
        List<(List<double[]> Points, GeoFace Face, double Facing)> faces, double[] horizontal, double[] vertical,
        double[] direction, double planeDepth, bool cutMesh)
    {
        var edges = new HashSet<(long Ax, long Ay, long Bx, long By)>();
        foreach (var (points, _, facing) in faces)
        {
            if (!cutMesh && facing >= 0) continue;
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                double da = Project(a, direction, 1) - planeDepth, db = Project(b, direction, 1) - planeDepth;
                if (da < 0 && db < 0) continue;
                double ax = Project(a, horizontal, 1), ay = Project(a, vertical, 1);
                double bx = Project(b, horizontal, 1), by = Project(b, vertical, 1);
                if (da < 0 || db < 0)
                {
                    double t = da / (da - db);
                    double x = ax + t * (bx - ax), y = ay + t * (by - ay);
                    if (da < 0) { ax = x; ay = y; }
                    else { bx = x; by = y; }
                }
                var key = ProjectedEdgeKey(ax, ay, bx, by);
                if (key.Ax == key.Bx && key.Ay == key.By || !edges.Add(key)) continue;
                yield return new CollectedEdge(ax, ay, bx, by, 0, 0, -1, -1, 0, 0, 0, 0, false,
                    (int)BuiltInCategory.OST_Entourage);
            }
        }
    }

    internal static bool PointInPolygon(double x, double y, List<(double X, double Y)> polygon)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (xi, yi) = polygon[i];
            var (xj, yj) = polygon[j];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>The distance from a point to the boundary of a polygon, in the polygon's units.</summary>
    internal static double DistToPolygon(double x, double y, List<(double X, double Y)> polygon) =>
        Math.Sqrt(ClosestPolygonPoint(x, y, polygon).DistanceSquared);

    private static (double X, double Y, double DistanceSquared) ClosestPolygonPoint(
        double x, double y, List<(double X, double Y)> polygon)
    {
        var best = (X: x, Y: y, DistanceSquared: double.PositiveInfinity);
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (ax, ay) = polygon[j];
            var (bx, by) = polygon[i];
            double dx = bx - ax, dy = by - ay;
            double lengthSquared = dx * dx + dy * dy;
            double t = lengthSquared > 1e-18 ? ((x - ax) * dx + (y - ay) * dy) / lengthSquared : 0;
            t = Math.Clamp(t, 0, 1);
            double px = ax + t * dx, py = ay + t * dy;
            double distSquared = (x - px) * (x - px) + (y - py) * (y - py);
            if (distSquared < best.DistanceSquared) best = (px, py, distSquared);
        }
        return best;
    }

    /// <summary>Prints one elevation view to a one-page PDF document at the view's scale.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="viewId">The element id of the view; it must be one of <see cref="Views"/>.</param>
    /// <param name="options">The paper and margin; null uses the defaults.</param>
    public static PdfDocument Render(RvtDocument document, int viewId, PlanPrintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new PlanPrintOptions();
        var views = new Dictionary<int, ElevationView>();
        foreach (var view in Views(document)) views[view.ViewId] = view;
        if (!views.TryGetValue(viewId, out var elevation))
            throw new InvalidOperationException($"View {viewId} is not a compass elevation (see ElevationPrinter.Views).");
        var pdf = new PdfDocument { Font = PdfFonts.TryFind(out _), Compress = true };
        AddElevationPage(pdf, document, elevation, options);
        return pdf;
    }

    /// <summary>Draws one elevation as a page of the document.</summary>
    internal static void AddElevationPage(PdfDocument pdf, RvtDocument document, ElevationView view,
        PlanPrintOptions options, Element? planeView = null)
    {
        ElevationContent? collected = Collect(document, view.Direction, false, planeView, phaseViewId: view.ViewId);
        if (collected == null)
        {
            var leftOut = ViewPhaseVisibility.LeftOut(document.RawData, view.ViewId);
            if (document.Elements.Any(element => leftOut.Contains(element.Id) && element.Geometry is { Faces.Count: > 0 }))
            {
                PlanPrinter.AddEmptyViewPage(pdf, view.Name, options);
                return;
            }
        }
        ElevationContent content = collected
            ?? throw new InvalidOperationException($"The model has no face to project for the {view.Name} elevation.");
        double width = (content.MaxX - content.MinX) / view.Scale + LabelMarginMillimetres;
        double height = (content.MaxY - content.MinY) / view.Scale;
        PdfPageSize paper = options.PaperSize ?? (width + 2 * options.MarginMillimetres <= PdfPageSize.A4.Landscape.WidthMillimetres
            && height + 2 * options.MarginMillimetres <= PdfPageSize.A4.Landscape.HeightMillimetres
            ? PdfPageSize.A4.Landscape
            : width + 2 * options.MarginMillimetres <= PdfPageSize.A3.Landscape.WidthMillimetres
                && height + 2 * options.MarginMillimetres <= PdfPageSize.A3.Landscape.HeightMillimetres
                ? PdfPageSize.A3.Landscape
                : width + 2 * options.MarginMillimetres <= PdfPageSize.A2.Landscape.WidthMillimetres
                    && height + 2 * options.MarginMillimetres <= PdfPageSize.A2.Landscape.HeightMillimetres
                    ? PdfPageSize.A2.Landscape
                    : PdfPageSize.A1.Landscape);
        double usableWidth = paper.WidthMillimetres - 2 * options.MarginMillimetres;
        double usableHeight = paper.HeightMillimetres - 2 * options.MarginMillimetres;
        double scale = view.Scale;
        if (width > usableWidth || height > usableHeight)
            scale = view.Scale * Math.Max(width / usableWidth, height / usableHeight);
        double offsetX = (paper.WidthMillimetres - (content.MaxX - content.MinX) / scale - LabelMarginMillimetres) / 2;
        double offsetY = (paper.HeightMillimetres - (content.MaxY - content.MinY) / scale) / 2;
        PdfPage page = pdf.AddPage(paper);
        page.RoundLineCaps = true;
        if (!string.IsNullOrEmpty(view.Name)) page.OutlineTitle = view.Name;
        if (options.DrawFrame)
        {
            double m = options.MarginMillimetres;
            page.DrawRectangle(m, m, paper.WidthMillimetres - 2 * m, paper.HeightMillimetres - 2 * m, 0.25);
        }
        DrawContent(page, content, scale, offsetX, offsetY, view.Direction == "section" ? 0.82 : 1, document,
            unshadedHiddenLine: document.RawData.UnshadedHiddenLineViews?.Contains(view.ViewId) == true,
            annotationView: document.GetElement(view.ViewId));
        PlanPrinter.DrawSectionNotes(page, document, document.GetElement(view.ViewId), scale, offsetX, offsetY,
            content.MinX, content.MinY);
        if (pdf.Font != null)
        {
            page.DrawText(view.Name, options.MarginMillimetres + 2, paper.HeightMillimetres - options.MarginMillimetres - 6, 4);
            page.DrawText($"1:{view.Scale}", options.MarginMillimetres + 2,
                paper.HeightMillimetres - options.MarginMillimetres - 11, 3, PdfTextAlignment.Left, 0.35);
        }
    }

    /// <summary>The width reserved to the right of an elevation for the level markers and their labels, in
    /// millimetres of the page.</summary>
    internal const double LabelMarginMillimetres = 42;

    /// <summary>The part of a projected polygon inside a rectangle: the detail window of a section,
    /// or the crop rectangle a clipped plan draws.</summary>
    internal static List<(double X, double Y)> ClipToWindow(List<(double X, double Y)> polygon, double left,
        double right, double bottom, double top)
    {
        var result = ClipHalfPlane(polygon, point => point.X >= left, point => point.X - left);
        result = ClipHalfPlane(result, point => point.X <= right, point => right - point.X);
        result = ClipHalfPlane(result, point => point.Y >= bottom, point => point.Y - bottom);
        result = ClipHalfPlane(result, point => point.Y <= top, point => top - point.Y);
        return result;
    }

    internal static List<(double X, double Y)> ClipHalfPlane(List<(double X, double Y)> polygon,
        Func<(double X, double Y), bool> inside, Func<(double X, double Y), double> distance)
    {
        var result = new List<(double X, double Y)>(polygon.Count + 2);
        for (int i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            double da = distance(a), db = distance(b);
            if (inside(a)) result.Add(a);
            if (inside(a) != inside(b))
            {
                double t = da / (da - db);
                result.Add((a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
            }
        }
        return result;
    }
    /// <summary>Draws the compound-layer boundaries inside wall and floor cross-sections: two parallel cut chords
    /// a wall type thickness apart are the two faces of one wall, and the type's layer stack subdivides the span
    /// between them. Only pairs with no third parallel edge between them qualify, so two separate walls at one
    /// type thickness apart keep their gap instead of gaining phantom layers. The stack runs interior-first (the
    /// mirrored choice measured higher on the sample), so the source face normal decides the side: a face
    /// looking away from its pair starts the stack as authored, a face looking at it runs the stack mirrored.
    /// Layer lines ink thin, like projection edges.</summary>
    internal static void AddLayerLines(
        List<(double X1, double Y1, double X2, double Y2, double Nx, double Ny, double Nz, int TypeId, int CategoryId, double Depth)> raw,
        RvtDocument document,
        List<CollectedEdge> output,
        double[] viewDir, double[] horiz, double[] vert,
        long pnx, long pny, long pnz, long poff, IReadOnlySet<int>? sectionedLayerChords = null)
    {
        var stacks = new Dictionary<int, (double Total, double[] Offsets)>();
        foreach (var chord in raw)
        {
            if (chord.CategoryId != (int)BuiltInCategory.OST_Walls
                && chord.CategoryId != (int)BuiltInCategory.OST_Floors) continue;
            if (chord.TypeId <= 0 || stacks.ContainsKey(chord.TypeId)) continue;
            var layers = document.GetElement(chord.TypeId)?.SerializedHostTypeLayers;
            if (layers is not { Length: > 1 }) continue;
            var cumulative = new List<double>();
            double total = 0;
            foreach (var layer in layers)
            {
                total += BitConverter.Int64BitsToDouble(layer.LayerWidthBits) * 304.8;
                cumulative.Add(total);
            }
            if (total < 10) continue;
            stacks[chord.TypeId] = (total, cumulative.Take(cumulative.Count - 1).ToArray());
        }
        if (stacks.Count == 0) return;
        var cand = new List<int>();
        for (int k = 0; k < raw.Count; k++)
        {
            var chord = raw[k];
            if ((chord.CategoryId == (int)BuiltInCategory.OST_Walls
                    || chord.CategoryId == (int)BuiltInCategory.OST_Floors)
                && stacks.ContainsKey(chord.TypeId)) cand.Add(k);
        }
        for (int a = 0; a < cand.Count; a++)
        {
            for (int b = a + 1; b < cand.Count; b++)
            {
                if (sectionedLayerChords?.Contains(cand[a]) == true
                    || sectionedLayerChords?.Contains(cand[b]) == true) continue;
                var first = raw[cand[a]];
                var second = raw[cand[b]];
                if (first.TypeId != second.TypeId) continue;
                double ux = first.X2 - first.X1, uy = first.Y2 - first.Y1;
                double ulen = Math.Sqrt(ux * ux + uy * uy);
                if (ulen < 100) continue;
                ux /= ulen; uy /= ulen;
                double vx = second.X2 - second.X1, vy = second.Y2 - second.Y1;
                double vlen = Math.Sqrt(vx * vx + vy * vy);
                if (vlen < 100) continue;
                vx /= vlen; vy /= vlen;
                if (Math.Abs(ux * vy - uy * vx) > 0.003) continue;
                double nx = -uy, ny = ux;
                double mxi = (first.X1 + first.X2) / 2, myi = (first.Y1 + first.Y2) / 2;
                double mxj = (second.X1 + second.X2) / 2, myj = (second.Y1 + second.Y2) / 2;
                if ((mxj - mxi) * nx + (myj - myi) * ny < 0) { nx = -nx; ny = -ny; }
                double gap = Math.Abs((mxj - mxi) * nx + (myj - myi) * ny);
                var (total, offsets) = stacks[first.TypeId];
                if (Math.Abs(gap - total) > Math.Max(2.0, 0.02 * total)) continue;
                double ai0 = (first.X1 - mxi) * ux + (first.Y1 - myi) * uy;
                double ai1 = (first.X2 - mxi) * ux + (first.Y2 - myi) * uy;
                double aj0 = (second.X1 - mxi) * ux + (second.Y1 - myi) * uy;
                double aj1 = (second.X2 - mxi) * ux + (second.Y2 - myi) * uy;
                double lo = Math.Max(Math.Min(ai0, ai1), Math.Min(aj0, aj1));
                double hi = Math.Min(Math.Max(ai0, ai1), Math.Max(aj0, aj1));
                if (hi - lo < 120) continue;
                bool blocked = false;
                for (int kk = 0; kk < cand.Count && !blocked; kk++)
                {
                    if (kk == a || kk == b) continue;
                    var other = raw[cand[kk]];
                    double wx = other.X2 - other.X1, wy = other.Y2 - other.Y1;
                    double wlen = Math.Sqrt(wx * wx + wy * wy);
                    if (wlen < 20) continue;
                    wx /= wlen; wy /= wlen;
                    if (Math.Abs(ux * wy - uy * wx) > 0.01) continue;
                    double mox = (other.X1 + other.X2) / 2, moy = (other.Y1 + other.Y2) / 2;
                    double dk = Math.Abs((mox - mxi) * nx + (moy - myi) * ny);
                    if (!(dk > 0.5 && dk < gap - 0.5)) continue;
                    double q0 = (other.X1 - mxi) * ux + (other.Y1 - myi) * uy;
                    double q1 = (other.X2 - mxi) * ux + (other.Y2 - myi) * uy;
                    if (Math.Min(hi, Math.Max(q0, q1)) - Math.Max(lo, Math.Min(q0, q1)) > 10) blocked = true;
                }
                if (blocked) continue;
                double m3x = nx * horiz[0] + ny * vert[0];
                double m3y = nx * horiz[1] + ny * vert[1];
                double m3z = nx * horiz[2] + ny * vert[2];
                double side = first.Nx * m3x + first.Ny * m3y + first.Nz * m3z;
                double[] use = side > 0 ? offsets : offsets.Select(o => total - o).ToArray();
                foreach (double offset in use)
                {
                    double t0 = (first.X1 - mxi) * ux + (first.Y1 - myi) * uy;
                    double t1 = (first.X2 - mxi) * ux + (first.Y2 - myi) * uy;
                    double nt0 = Math.Max(Math.Min(t0, t1), lo);
                    double nt1 = Math.Min(Math.Max(t0, t1), hi);
                    if (nt1 - nt0 < 5) continue;
                    double pax = mxi + ux * nt0 + nx * offset, pay = myi + uy * nt0 + ny * offset;
                    double pbx = mxi + ux * nt1 + nx * offset, pby = myi + uy * nt1 + ny * offset;
                    bool covered = false;
                    foreach (var have in raw)
                    {
                        double hx = have.X2 - have.X1, hy = have.Y2 - have.Y1;
                        double hlen = Math.Sqrt(hx * hx + hy * hy);
                        if (hlen < 5) continue;
                        hx /= hlen; hy /= hlen;
                        if (Math.Abs(ux * hy - uy * hx) > 0.01) continue;
                        double hd = Math.Abs((pax - have.X1) * -hy + (pay - have.Y1) * hx);
                        if (hd > 0.7) continue;
                        double h0 = (have.X1 - mxi) * ux + (have.Y1 - myi) * uy;
                        double h1 = (have.X2 - mxi) * ux + (have.Y2 - myi) * uy;
                        if (Math.Min(nt1, Math.Max(h0, h1)) - Math.Max(nt0, Math.Min(h0, h1)) > 5)
                        { covered = true; break; }
                    }
                    if (covered) continue;
                    output.Add(new CollectedEdge(pax, pay, pbx, pby, first.Depth, first.Depth,
                        -1, -1, pnx, pny, pnz, poff, false, first.CategoryId));
                }
            }
        }
    }

    // Whether every face vertex stands past the depth; a body without one gives nothing to tell by.
    private static bool StandsBeyond(GeometryData geometry, double[] direction, double depth)
    {
        bool any = false;
        foreach (var face in geometry.Faces)
            foreach (var vertex in face.OuterVertices ?? [])
            {
                if (Project(vertex, direction) <= depth + 1e-6) return false;
                any = true;
            }
        return any;
    }

    /// <summary>The part of a polygon no deeper than <paramref name="depth"/>, retaining which edges came from its
    /// perimeter.</summary>
    private static (List<double[]> Ring, bool[] IncomingEdges) ClipToDepth(List<double[]> ring, double[] direction,
        double depth)
    {
        var vertices = ClipHalfPlane3(ring.Select(point => (Point: point, IncomingEdge: true)).ToList(),
            point => depth - Project(point, direction, 1));
        return (vertices.Select(vertex => vertex.Point).ToList(), vertices.Select(vertex => vertex.IncomingEdge).ToArray());
    }

    /// <summary>Clips a face for painting and occlusion, retaining which edges came from its perimeter.</summary>
    private static (List<double[]> Ring, bool[] IncomingEdges) ClipToWindow3(List<double[]> ring,
        double[] horizontal, double[] vertical, double left, double right, double bottom, double top,
        bool[]? incomingEdges = null, bool inkWindow = false)
    {
        var vertices = ring.Select((point, i) => (Point: point, IncomingEdge: incomingEdges?[i] ?? true)).ToList();
        vertices = ClipHalfPlane3(vertices, point => Project(point, horizontal, 1) - left, inkWindow);
        vertices = ClipHalfPlane3(vertices, point => right - Project(point, horizontal, 1), inkWindow);
        vertices = ClipHalfPlane3(vertices, point => Project(point, vertical, 1) - bottom, inkWindow);
        vertices = ClipHalfPlane3(vertices, point => top - Project(point, vertical, 1), inkWindow);
        return (vertices.Select(vertex => vertex.Point).ToList(), vertices.Select(vertex => vertex.IncomingEdge).ToArray());
    }

    internal static List<(double[] Point, bool IncomingEdge)> ClipHalfPlane3(
        List<(double[] Point, bool IncomingEdge)> ring, Func<double[], double> distance, bool inkBoundary = false)
    {
        var result = new List<(double[] Point, bool IncomingEdge)>(ring.Count + 2);
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            double da = distance(a.Point), db = distance(b.Point);
            bool insideA = da >= 0, insideB = db >= 0;
            if (insideA) result.Add(a);
            if (insideA == insideB) continue;

            double t = da / (da - db);
            var from = a.Point;
            var to = b.Point;
            // Along the crop boundary the entrance follows the previous exit across an artificial edge.
            result.Add(([from[0] + (to[0] - from[0]) * t, from[1] + (to[1] - from[1]) * t,
                from[2] + (to[2] - from[2]) * t], insideA ? b.IncomingEdge : inkBoundary));
        }
        return result;
    }

    internal static bool ClipSegment(double x0, double y0, double x1, double y1,
        double rx0, double ry0, double rx1, double ry1,
        out double cx0, out double cy0, out double cx1, out double cy1)
    {
        cx0 = x0; cy0 = y0; cx1 = x1; cy1 = y1;
        double dx = x1 - x0, dy = y1 - y0;
        double t0 = 0, t1 = 1;
        double[] p = [-dx, dx, -dy, dy];
        double[] q = [x0 - rx0, rx1 - x0, y0 - ry0, ry1 - y0];
        for (int i = 0; i < 4; i++)
        {
            if (Math.Abs(p[i]) < 1e-12) { if (q[i] < 0) return false; }
            else
            {
                double t = q[i] / p[i];
                if (p[i] < 0) t0 = Math.Max(t0, t);
                else t1 = Math.Min(t1, t);
            }
        }
        if (t0 > t1) return false;
        cx0 = x0 + t0 * dx; cy0 = y0 + t0 * dy;
        cx1 = x0 + t1 * dx; cy1 = y0 + t1 * dy;
        return (cx1 - cx0) * (cx1 - cx0) + (cy1 - cy0) * (cy1 - cy0) > 1e-12;
    }
    /// <summary>Chords where the cut plane slices through a face: the intersection segments of the ring with the
    /// plane, in 3D. Only a face the plane passes through (vertices strictly on both sides, 1 mm tolerance, the
    /// same tolerance that flags a cut edge) yields chords; a face lying wholly in the plane is skipped because
    /// its boundary is already cut-flagged when the face outlines. Crossing points interpolate along the ring
    /// edges; consecutive points pair along the chord's dominant axis, one span per inside interval.</summary>
    internal static List<(double[] A, double[] B)> CutChords(List<double[]> ring, double[] origin, double[] dir)
    {
        int n = ring.Count;
        var dist = new double[n];
        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < n; i++)
        {
            dist[i] = (ring[i][0] - origin[0]) * dir[0] + (ring[i][1] - origin[1]) * dir[1]
                + (ring[i][2] - origin[2]) * dir[2];
            if (dist[i] < min) min = dist[i];
            if (dist[i] > max) max = dist[i];
        }
        var result = new List<(double[], double[])>();
        if (!(min < -1.0 && max > 1.0)) return result;
        var points = new List<double[]>();
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            if (Math.Abs(dist[i]) <= 1.0) points.Add(ring[i]);
            if ((dist[i] < -1.0 && dist[j] > 1.0) || (dist[i] > 1.0 && dist[j] < -1.0))
            {
                double t = dist[i] / (dist[i] - dist[j]);
                points.Add([ring[i][0] + (ring[j][0] - ring[i][0]) * t,
                    ring[i][1] + (ring[j][1] - ring[i][1]) * t,
                    ring[i][2] + (ring[j][2] - ring[i][2]) * t]);
            }
        }
        var unique = new List<double[]>();
        foreach (var point in points)
        {
            bool seen = false;
            foreach (var have in unique)
            {
                if (Math.Abs(point[0] - have[0]) + Math.Abs(point[1] - have[1]) + Math.Abs(point[2] - have[2]) < 0.3)
                { seen = true; break; }
            }
            if (!seen) unique.Add(point);
        }
        if (unique.Count < 2) return result;
        double x0 = unique.Min(p => p[0]), x1 = unique.Max(p => p[0]);
        double y0 = unique.Min(p => p[1]), y1 = unique.Max(p => p[1]);
        double z0 = unique.Min(p => p[2]), z1 = unique.Max(p => p[2]);
        int axis = 0;
        double spread = x1 - x0;
        if (y1 - y0 > spread) { axis = 1; spread = y1 - y0; }
        if (z1 - z0 > spread) axis = 2;
        unique.Sort((a, b) => a[axis].CompareTo(b[axis]));
        for (int i = 0; i + 1 < unique.Count; i += 2)
            result.Add((unique[i], unique[i + 1]));
        return result;
    }

    /// <summary>The faces far to near, the order the fills paint in. A face turned away from the view lies at the
    /// back of its own opaque solid, behind every face of that solid that faces the view, so it takes the depth of
    /// the solid's farthest face. The average depth of its corners can lie nearer than the faces in front of it (an
    /// inclined flange face whose outline carries many vertices at one end), and the turned face would paint over them.
    /// At one depth such a face still paints first, under the face of its solid that set the depth; otherwise equal
    /// depths keep their collection order.</summary>
    internal static List<(List<(double X, double Y)> Points, double Depth, bool Outline)> PaintOrder(
        IReadOnlyList<(List<(double X, double Y)> Points, double Depth, bool Outline)> faces,
        IReadOnlyList<(int ElementId, bool Transparent)> owners, IReadOnlySet<int> turnedAway)
    {
        var depths = faces.Select(face => face.Depth).ToArray();
        if (turnedAway.Count > 0)
        {
            var farthest = new Dictionary<int, double>();
            for (int i = 0; i < faces.Count; i++)
                farthest[owners[i].ElementId] = farthest.TryGetValue(owners[i].ElementId, out double far)
                    ? Math.Max(far, depths[i]) : depths[i];
            foreach (int index in turnedAway)
                if (!owners[index].Transparent) depths[index] = farthest[owners[index].ElementId];
        }
        return Enumerable.Range(0, faces.Count).OrderByDescending(index => depths[index])
            .ThenByDescending(index => turnedAway.Contains(index) && !owners[index].Transparent)
            .Select(index => faces[index]).ToList();
    }

    /// <summary>The part of a polygon that stands behind the cutting plane (the side the view direction points
    /// to), the plane crossing a polygon adding the points where it crosses the plane.</summary>
    internal static List<double[]> ClipBehind(List<double[]> polygon, double[] origin, double[] direction)
    {
        var result = new List<double[]>(polygon.Count + 2);
        for (int i = 0; i < polygon.Count; i++)
        {
            double[] a = polygon[i], b = polygon[(i + 1) % polygon.Count];
            double da = (a[0] - origin[0]) * direction[0] + (a[1] - origin[1]) * direction[1]
                + (a[2] - origin[2]) * direction[2];
            double db = (b[0] - origin[0]) * direction[0] + (b[1] - origin[1]) * direction[1]
                + (b[2] - origin[2]) * direction[2];
            if (da >= 0) result.Add(a);
            if (da >= 0 != db >= 0)
            {
                double t = da / (da - db);
                result.Add([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t]);
            }
        }
        return result;
    }

    /// <summary>Draws the projected elevation with (MinX, MinY) at (originX, originY), one model unit per 1/scale.</summary>
    /// <summary>The section marks of a plan: the trace of every section plane on the plan, so a plan shows where it is
    /// cut, the way the reference plans show their section marks. The point is the origin of the plane, the direction
    /// the trace runs, and the name of the view the mark belongs to, all in millimetres.
    /// </summary>
    /// <summary>The section marks of the plan viewports: the trace of each section plane, filtered to the
    /// viewport showing it. A mark is skipped when its view is not a section (an undecodable block), when its
    /// section annotation names a section or elevation parent (a callout belongs to that view, not to a plan),
    /// when the viewport scale is coarser than the section allows, and when its section names another plan as
    /// parent. Without a viewport context no viewport filtering applies.</summary>
    internal static List<SectionMark> SectionMarks(RvtDocument document,
        int? viewportViewId = null, double? viewportScaleDenominator = null)
    {
        var marks = new List<SectionMark>();
        var traces = new List<((double X, double Y) Start, (double X, double Y) End)>();
        var viewportView = viewportViewId is int shownId ? document.GetElement(shownId) : null;
        if (viewportViewId is int categoriesId && document.RawData.ViewHiddenCategories?.GetValueOrDefault(categoriesId)
            ?.Contains((int)BuiltInCategory.OST_Sections) == true) return marks;
        var hidden = viewportViewId is int planId ? ViewPhaseVisibility.HiddenInView(document.RawData, planId) : null;
        var planExtents = viewportViewId is int ownerId
            && document.GetElement(ownerId) is { ViewAnnotationCropActive: false, ViewCrop: { Right: [1, 0, 0], Up: [0, 1, 0] } }
            && document.RawData.DatumExtents?.GetValueOrDefault(ownerId) is { Normal: [0, 0, -1] } savedExtents
            ? savedExtents.Sections : null;
        foreach (var view in document.Elements)
        {
            if (view.CategoryId != (int)BuiltInCategory.OST_Views) continue;
            if (view.RootClassName is not ("DBViewSection" or "DBViewElevation") || hidden?.Contains(view.Id) == true) continue;
            if (viewportView != null && (!PlanElevationMarks.ShowsMarkOf(viewportView, view)
                    || !ReachesViewRange(document, viewportView, view))) continue;
            string name = view.Name ?? "";
            // The crop frame carries the same axes where the view saved none of its own.
            var own = view.ViewCrop;
            if ((view.ViewOrigin ?? (own == null ? null : [own.OriginX, own.OriginY, own.OriginZ])) is not { Length: 3 } origin
                || (view.ViewDirection ?? own?.Look) is not { Length: 3 } direction
                || (view.ViewVerticalDirection ?? own?.Up) is not { Length: 3 } vertical) continue;
            if (Math.Abs(vertical[2]) < 0.9) continue;
            // A plan trace needs the file's section extent: traces are drawn from Section records, so a
            // section view with no decoded extent (no viewer record) leaves no trace, the way the
            // reference draws none for the Architectural Section (viewer -1, no extent record) while
            // rvt-prt draws traces only from Section m_frontCut extents.
            if (view.SectionViewerId is not int viewerId || viewerId <= 0 || hidden?.Contains(viewerId) == true
                || document.RawData.SectionViews?.TryGetValue(viewerId, out var section) != true)
                continue;
            // A callout of another view marks that view, not the plan; a finer-scale-only section
            // (a 1:20 detail) stays off a coarser plan, and a plan-parented mark stays in its plan.
            if (section.ParentViewId > 0
                && document.GetElement(section.ParentViewId) is { } parent
                && parent.RootClassName is ("DBViewSection" or "DBViewElevation"))
                continue;
            if (viewportScaleDenominator is double scale && scale > 0 && section.CoarserScale > 0
                && 1.0 / scale < section.CoarserScale - 1e-9)
                continue;
            if (viewportViewId is int viewportId && section.ParentViewId > 0
                && section.ParentViewId != viewportId
                && document.GetElement(section.ParentViewId) is { } owner
                && owner.RootClassName is not ("DBViewSection" or "DBViewElevation"))
                continue;
            // The trace of the plane runs along the horizontal in-plane axis: the cross product of the view direction
            // and the vertical of the view.
            double dx = direction[1] * vertical[2] - direction[2] * vertical[1];
            double dy = direction[2] * vertical[0] - direction[0] * vertical[2];
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.2) continue;
            double x = origin[0] * FeetToMillimetres, y = origin[1] * FeetToMillimetres;
            double ux = dx / length, uy = dy / length;
            // The file's front-cut polyline is the true trace (a jogged section draws its jogs); without a
            // decoded extent the mark stays a straight ray through the plane origin, as before.
            List<(double X, double Y)> points;
            (double X, double Y) savedStart, savedEnd;
            bool bounded, usesPlanExtent = false;
            if (section.FrontCut is { Count: >= 2 } cut)
            {
                points = cut.Select(p => (p[0] * FeetToMillimetres, p[1] * FeetToMillimetres)).ToList();
                (savedStart, savedEnd) = (points[0], points[^1]);
                if (planExtents?.GetValueOrDefault(viewerId) is { } extent && extent.SegmentCount == points.Count - 1
                    && document.RawData.SectionTraceOrigins?.TryGetValue(viewerId, out var traceOrigin) == true)
                    usesPlanExtent = ApplyPlanSectionExtent(points, ux, uy, traceOrigin, extent);
                // A plan with no extent of its own draws a straight section over the width of the section's own
                // crop: a plan that is not cropped always, a cropped one where that width meets its crop. The view
                // the section was drawn in keeps the saved trace.
                if (!usesPlanExtent && viewportView?.ViewCrop is { Right: [1, 0, 0], Up: [0, 1, 0] } planCrop
                    && view.ViewCrop is { Active: true } sectionCrop
                    && document.RawData.SectionCreationViews?.GetValueOrDefault(viewerId) != viewportViewId
                    && points.Count == 2)
                {
                    var wide = new List<(double X, double Y)>(points);
                    if (ApplyCropWidth(wide, sectionCrop)
                        && (!planCrop.Active || CutToPlanCrop(wide, viewportView, planCrop, viewportScaleDenominator)))
                        (points, usesPlanExtent) = (wide, true);
                }
                bounded = true;
            }
            else if (section.FrontCut != null)
            {
                continue;
            }
            else
            {
                points = [(x, y), (x + ux, y + uy)];
                (savedStart, savedEnd) = (points[0], points[^1]);
                bounded = false;
            }
            // A detail section that shares the plane of the building section marks the same cut: one mark is enough.
            // The saved cuts are compared, before either mark was stretched to what its plan shows.
            var (sx, sy) = savedStart;
            double sdx = savedEnd.X - sx, sdy = savedEnd.Y - sy;
            double slen = Math.Sqrt(sdx * sdx + sdy * sdy);
            if (slen < 1e-9) continue;
            int same = traces.FindIndex(trace =>
            {
                double mdx = trace.End.X - trace.Start.X, mdy = trace.End.Y - trace.Start.Y;
                return Math.Abs(trace.Start.X - sx) < 50 && Math.Abs(trace.Start.Y - sy) < 50
                    && Math.Abs((mdx * sdx + mdy * sdy) / (Math.Sqrt(mdx * mdx + mdy * mdy) * slen)) > 0.99;
            });
            if (same >= 0)
            {
                // A mark that stands outside the cropped plan does not stand for one that crosses it.
                if (bounded && marks[same].Bounded && viewportView?.ViewCrop is { Active: true } seen
                    && SheetComposer.CropContentRect(seen) is var box
                    && !Meets(marks[same].Points, box) && Meets(points, box))
                    marks[same] = new SectionMark(points, bounded, name, view.Id, usesPlanExtent);
                continue;
            }
            traces.Add((savedStart, savedEnd));
            marks.Add(new SectionMark(points, bounded, name, view.Id, usesPlanExtent));
        }
        return marks;
    }

    /// <summary>Whether any leg of a trace passes through a box.</summary>
    private static bool Meets(List<(double X, double Y)> trace, (double X0, double Y0, double X1, double Y1) box) =>
        trace.Skip(1).Where((end, i) => ClipSegment(trace[i].X, trace[i].Y, end.X, end.Y,
            box.X0, box.Y0, box.X1, box.Y1, out _, out _, out _, out _)).Any();

    /// <summary>Whether the crop of a section reaches into the view range of a plan: the plan shows the mark only
    /// then. A floor plan sees from its view depth up to its top, a reflected ceiling plan looks up, from its bottom
    /// to its view depth. A section without an upright crop, and a view without a decoded range, are not
    /// limited.</summary>
    private static bool ReachesViewRange(RvtDocument document, Element view, Element section)
    {
        if (section.ViewCrop is not { Active: true } crop || !IsVertical(crop)
            || document.RawData.PlanViewRanges?.GetValueOrDefault(view.Id) is not
                ({ Length: >= 4 } offsets, { Length: >= 4 } levels))
            return true;
        bool looksUp = view.NativeListFields?.GetValueOrDefault(
            Parsing.TfClassNames.Key("DBViewPlan", "m_planViewType")) == 2;
        double low = Plane(looksUp ? 2 : 3, double.NegativeInfinity);
        double high = Plane(looksUp ? 3 : 1, double.PositiveInfinity);
        return !(crop.OriginZ + Math.Min(crop.Y0, crop.Y1) > high || crop.OriginZ + Math.Max(crop.Y0, crop.Y1) < low);

        // A plane that is not decoded is NaN, which limits nothing.
        double Plane(int index, double unlimited) => levels[index] == -4 ? unlimited
            : document.GetElement(levels[index])?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double height
                ? height + offsets[index] : double.NaN;
    }

    private static bool ApplyPlanSectionExtent(List<(double X, double Y)> points, double ux, double uy,
        (double X, double Y) origin, Parsing.TfBlockDeserializer.SectionTraceExtent extent)
    {
        // View extents are distances along the section axis from its stored trace origin.
        // Move the outer endpoints along their own legs so the jogs keep their model positions.
        double zero = (origin.X * ux + origin.Y * uy) * FeetToMillimetres;
        double first = zero + extent.Start * FeetToMillimetres;
        double last = zero + extent.End * FeetToMillimetres;
        double startLeg = Along(points[1]) - Along(points[0]);
        double endLeg = Along(points[^1]) - Along(points[^2]);
        if (!(startLeg > 0 && endLeg > 0 && first < Along(points[1]) && last > Along(points[^2])
            && Math.Abs(Cross(points[0]) - Cross(points[1])) < 1e-6
            && Math.Abs(Cross(points[^2]) - Cross(points[^1])) < 1e-6)) return false;

        points[0] = Extend(points[0], first);
        points[^1] = Extend(points[^1], last);
        return true;

        double Along((double X, double Y) p) => p.X * ux + p.Y * uy;
        double Cross((double X, double Y) p) => p.X * uy - p.Y * ux;
        (double X, double Y) Extend((double X, double Y) p, double distance)
        {
            double delta = distance - Along(p);
            return (p.X + delta * ux, p.Y + delta * uy);
        }
    }

    /// <summary>Whether a straight trace in millimetres meets the crop of a plan. Where the plan crops annotations too,
    /// the trace is cut to that crop, which stands outside the model crop by the saved offsets on paper.</summary>
    private static bool CutToPlanCrop(List<(double X, double Y)> points, Element plan, ViewCropFrame crop,
        double? scaleDenominator)
    {
        var box = SheetComposer.CropContentRect(crop);
        var (a, b) = (points[0], points[1]);
        if (!ClipSegment(a.X, a.Y, b.X, b.Y, box.X0, box.Y0, box.X1, box.Y1, out _, out _, out _, out _)) return false;
        if (plan is { ViewAnnotationCropActive: true, ViewAnnotationCrop: { } offsets }
            && scaleDenominator is double scale && scale > 0)
        {
            double paper = FeetToMillimetres * scale;
            if (ClipSegment(a.X, a.Y, b.X, b.Y, box.X0 - offsets.Left * paper, box.Y0 - offsets.Bottom * paper,
                    box.X1 + offsets.Right * paper, box.Y1 + offsets.Top * paper,
                    out double x0, out double y0, out double x1, out double y1))
                (points[0], points[1]) = ((x0, y0), (x1, y1));
        }
        return true;
    }

    /// <summary>Stretches a straight trace in millimetres to the width of the crop of its section, keeping each end on
    /// the side of the crop it already is on, so the head stays at the same end. False when the trace is not
    /// straight along the crop or the crop does not stand upright.</summary>
    private static bool ApplyCropWidth(List<(double X, double Y)> points, ViewCropFrame crop)
    {
        if (points.Count != 2 || !IsVertical(crop)) return false;
        double rx = crop.Right[0], ry = crop.Right[1];
        double low = Math.Min(crop.X0, crop.X1), high = Math.Max(crop.X0, crop.X1);
        double first = Along(points[0]), last = Along(points[1]);
        if (Math.Abs(Across(points[0]) - Across(points[1])) > 1e-6 || Math.Abs(first - last) < 1e-6) return false;

        var (head, tail) = first > last ? (high, low) : (low, high);
        points[0] = At(points[0], head);
        points[1] = At(points[1], tail);
        return true;

        double Along((double X, double Y) p) =>
            (p.X / FeetToMillimetres - crop.OriginX) * rx + (p.Y / FeetToMillimetres - crop.OriginY) * ry;
        double Across((double X, double Y) p) =>
            (p.X / FeetToMillimetres - crop.OriginX) * -ry + (p.Y / FeetToMillimetres - crop.OriginY) * rx;
        (double X, double Y) At((double X, double Y) p, double along)
        {
            double delta = (along - Along(p)) * FeetToMillimetres;
            return (p.X + delta * rx, p.Y + delta * ry);
        }
    }

    internal static void DrawContent(PdfPage page, ElevationContent content, double scale, double originX,
        double originY, double faceFill = 1, RvtDocument? document = null,
        (double X0, double Y0, double X1, double Y1)? clipRect = null, bool drawNativeDatums = true,
        bool unshadedHiddenLine = false, Element? annotationView = null)
    {
        if (content.SectionBands is { } bands)
        {
            var crop = clipRect ?? (content.MinX, content.MinY, content.MaxX, content.MaxY);
            // The nearer band owns the wall or stair edge on a jog. Its pen straddles the band boundary.
            foreach (var band in bands.OrderByDescending(band => band.Depth))
            {
                double left = Math.Max(crop.Item1, band.Left), right = Math.Min(crop.Item3, band.Right);
                if (right <= left) continue;
                DrawModel(page, band.Content, scale, originX + (band.Content.MinX - content.MinX) / scale,
                    originY + (band.Content.MinY - content.MinY) / scale, faceFill, document,
                    (left, crop.Item2, right, crop.Item4), unshadedHiddenLine);
            }
        }
        else
            DrawModel(page, content, scale, originX, originY, faceFill, document, clipRect, unshadedHiddenLine);

        if (document != null && annotationView != null)
            FilledRegions.Draw(page, document, annotationView, scale, originX, originY, content.MinX, content.MinY,
                clipRect, content.DetailBreaks);
        DrawFallbackDatums(page, content, scale, originX, originY, document, clipRect);
        if (drawNativeDatums)
        {
            DrawNativeDatums(page, content, scale, originX, originY, document, clipRect);
            CircularAnnotations.Draw(page, document, content.AnnotationSymbols ?? [], scale,
                x => (x - content.MinX) / scale + originX, y => (y - content.MinY) / scale + originY);
        }
    }

    private const double DefaultOutlinePen = 0.2, DefaultProjectionPen = 0.1;

    private static void DrawModel(PdfPage page, ElevationContent content, double scale, double originX,
        double originY, double faceFill, RvtDocument? document,
        (double X0, double Y0, double X1, double Y1)? clipRect, bool unshadedHiddenLine)
    {
        double ToX(double x) => (x - content.MinX) / scale + originX;
        double ToY(double y) => (y - content.MinY) / scale + originY;
        // The pen widths of the document's Object Styles, when they decoded: a section cuts its mass with each
        // category's own cut pen (a railing cuts thinner than a wall), an elevation outlines it with the Walls
        // projection pen. Only the edges the cut created ink cut; the projected edges of a section ink thin
        // like the reference does.
        bool isSection = faceFill < 1;
        double faceLine = DefaultOutlinePen, projLine = DefaultProjectionPen;
        int penScale = (int)Math.Round(scale);
        if (document != null)
        {
            if (PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls, isSection, penScale, out double w))
                faceLine = w;
            if (isSection && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls, false, penScale, out double p))
                projLine = p;
        }
        // An elevation has no cut: every edge inks with the face line as before.
        if (!isSection) projLine = faceLine;
        double clipX0 = clipRect?.X0 ?? content.MinX, clipY0 = clipRect?.Y0 ?? content.MinY;
        double clipX1 = clipRect?.X1 ?? content.MaxX, clipY1 = clipRect?.Y1 ?? content.MaxY;
        var groundPolygons = new List<List<(double X, double Y)>>();
        if (content.GroundHatch is { } terrain && terrain.BaseY < clipY1)
        {
            double baseY = Math.Max(terrain.BaseY, clipY0);
            foreach (var span in GroundSpans(terrain, baseY))
            {
                var polygon = ClipToWindow(span, clipX0, clipX1, baseY, clipY1);
                if (polygon.Count >= 3) groundPolygons.Add(polygon.Select(p => (ToX(p.X), ToY(p.Y))).ToList());
            }
        }
        double groundPen = document != null
            && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_TopographySurface, true, penScale, out var soilPen)
            ? soilPen : 0.1;
        var groundTiles = content.GroundHatch is { } tiledGround && groundPolygons.Count > 0
            ? FillHatch.DraftingTiles(tiledGround.Grids, ToX(tiledGround.AnchorX), ToY(tiledGround.AnchorY), groundPen,
                continuousLines: true) : null;
        if (content.SkyGradient is { } gradient)
        {
            if (clipY1 > 0)
            {
                double bottom = Math.Max(0, clipY0);
                var horizon = Color(gradient.Horizon);
                var sky = Color(gradient.Sky);
                double t = bottom / clipY1;
                page.FillVerticalGradient(ToX(clipX0), ToY(bottom), (clipX1 - clipX0) / scale, (clipY1 - bottom) / scale,
                    new PdfColor(horizon.R + (sky.R - horizon.R) * t, horizon.G + (sky.G - horizon.G) * t,
                        horizon.B + (sky.B - horizon.B) * t), sky);
            }
            if (clipY0 < 0 && gradient.Ground is int groundColor)
            {
                double top = Math.Min(0, clipY1);
                page.DrawPolyline([(ToX(clipX0), ToY(clipY0)), (ToX(clipX1), ToY(clipY0)),
                    (ToX(clipX1), ToY(top)), (ToX(clipX0), ToY(top))], 0, true, Color(groundColor));
            }

            static PdfColor Color(int packed) => new((packed & 255) / 255d, ((packed >> 8) & 255) / 255d,
                (packed >> 16) / 255d);
        }
        // In opaque hidden line, the site surface covers the gradient behind the building.
        var terrainShadows = new List<List<(double X, double Y)>>();
        double terrainShadowFill = 1;
        foreach (var (contextPoints, _, isTerrain) in content.Context)
        {
            var points = clipRect.HasValue ? ClipToWindow(contextPoints, clipX0, clipX1, clipY0, clipY1) : contextPoints;
            if (points.Count < 3) continue;
            var polygon = points.Select(point => (X: ToX(point.X), Y: ToY(point.Y))).ToList();
            double fill = isTerrain && content.SkyGradient != null ? 1 : 0.9;
            page.DrawPolyline(polygon, 0, true, fill);
            if (content.AmbientTones?.GetValueOrDefault(contextPoints) is { } terrainShade)
            {
                page.BeginPolygonClip([polygon]);
                page.DrawImage(terrainShade.Image, ToX(terrainShade.X0), ToY(terrainShade.Y0),
                    (terrainShade.X1 - terrainShade.X0) / scale, (terrainShade.Y1 - terrainShade.Y0) / scale);
                page.EndClip();
            }
            if (content.CastShadows?.GetValueOrDefault(contextPoints) is not { } shadow) continue;
            double winding = Math.Sign(PlanPrinter.SignedArea(points));
            if (winding == 0) continue;
            var sides = new List<(double X, double Y, double C)>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                double x = (a.Y - b.Y) * winding, y = (b.X - a.X) * winding;
                sides.Add((x, y, -x * a.X - y * a.Y));
            }
            if (shadow.Openings.Count > 0 || sides.Any(side => points.Any(p =>
                side.X * p.X + side.Y * p.Y + side.C < -0.01)))
            {
                DrawShadow(contextPoints, polygon, fill);
                continue;
            }
            foreach (var ring in shadow.Rings)
            {
                var clipped = ring;
                foreach (var (x, y, c) in sides)
                {
                    double Distance((double X, double Y) p) => x * p.X + y * p.Y + c;
                    clipped = ClipHalfPlane(clipped, p => Distance(p) >= 0, Distance);
                }
                if (clipped.Count >= 3) terrainShadows.Add(clipped.Select(p => (ToX(p.X), ToY(p.Y))).ToList());
            }
            terrainShadowFill = fill * shadow.Light;
        }
        if (terrainShadows.Count > 0)
        {
            page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
            ClipShadowAtGround(ToX(clipX0), ToY(clipY0), ToX(clipX1), ToY(clipY1));
            page.FillPolygonUnion(terrainShadows, terrainShadowFill);
            page.EndClip();
        }
        // From here to the foreground site the white only hides what stands behind: cut regions are filled later.
        page.BeginProjection();
        if (content.SiteSilhouettes is { } silhouettes)
        {
            var background = silhouettes.Where(ring => content.ForegroundSite?.Sources.Contains(ring) != true).ToList();
            var rings = background.Select(ring => ClipToWindow(ring, clipX0, clipX1, clipY0, clipY1))
                .Where(ring => ring.Count >= 3).Select(ring =>
                    ring.Select(point => (ToX(point.X), ToY(point.Y))).ToList());
            double fill = content.WhiteSiteSilhouettes || content.SkyGradient != null ? 1 : 0.9;
            page.FillPolygonUnion(rings, fill);
            if (content.AmbientSiteCylinders is { } cylinders)
                foreach (var ring in cylinders)
                {
                    var clipped = ClipToWindow(ring, clipX0, clipX1, clipY0, clipY1);
                    if (clipped.Count < 3) continue;
                    var polygon = ToPage(clipped);
                    if (content.AmbientTones?.GetValueOrDefault(ring) is { } tone)
                    {
                        page.BeginPolygonClip([polygon]);
                        page.DrawImage(tone.Image, ToX(tone.X0), ToY(tone.Y0),
                            (tone.X1 - tone.X0) / scale, (tone.Y1 - tone.Y0) / scale);
                        page.EndClip();
                    }
                    else page.FillPolygonUnion([polygon], SiteCylinderGray);
                }
            if (content.PlantTones is { } shades)
                foreach (var (gray, visible) in shades)
                {
                    var clipped = visible.Select(ring => ClipToWindow(ring, clipX0, clipX1, clipY0, clipY1))
                        .Where(ring => ring.Count >= 3).Select(ToPage).ToList();
                    page.FillPolygonUnion(clipped, gray / 255.0);
                    if (content.PlantTerrainTones?.GetValueOrDefault(gray) is not { } shade) continue;
                    page.BeginPolygonClip(clipped, evenOdd: false);
                    page.DrawImage(shade.Image, ToX(shade.X0), ToY(shade.Y0),
                        (shade.X1 - shade.X0) / scale, (shade.Y1 - shade.Y0) / scale);
                    page.EndClip();
                }
            if (content.PlantPanelBlends is { } blends)
                foreach (var (plantRings, shade) in blends)
                {
                    var clipped = plantRings.Select(ring => ClipToWindow(ring, clipX0, clipX1, clipY0, clipY1))
                        .Where(ring => ring.Count >= 3).Select(ToPage).ToList();
                    if (clipped.Count == 0) continue;
                    page.BeginPolygonClip(clipped, evenOdd: false);
                    page.DrawImage(shade.Image, ToX(shade.X0), ToY(shade.Y0),
                        (shade.X1 - shade.X0) / scale, (shade.Y1 - shade.Y0) / scale);
                    page.EndClip();
                }
            var siteShadows = content.CastShadows == null ? []
                : background.Select(ring => content.CastShadows.GetValueOrDefault(ring)).OfType<CastShadow>().ToList();
            if (content.SiteSolidShadows != null) siteShadows.AddRange(content.SiteSolidShadows);
            if (siteShadows.Count > 0)
            {
                page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
                ClipShadowAtGround(ToX(clipX0), ToY(clipY0), ToX(clipX1), ToY(clipY1));
                page.FillPolygonUnion(siteShadows.SelectMany(shadow => shadow.Rings).Select(ToPage), fill * siteShadows[0].Light);
                page.EndClip();
            }
        }
        var sectionMasks = content.GroundHatch?.SectionMasks;
        if (isSection && groundTiles != null && sectionMasks == null) DrawGroundTiles(groundTiles);
        // The faces only fill, far to near, so nearer mass covers what stands behind it; the shared edge
        // set below inks the visible lines, without the triangulation diagonals. A crop rectangle drops
        // the faces wholly outside it and clips the ones crossing it, so only the crop is drawn.
        // shortcut: use the saved opaque base in sections, until local ambient shadows are supported.
        double surfaceFill = unshadedHiddenLine || content.OpaqueSection ? 1 : faceFill;
        var surfaceTiles = new Dictionary<(IReadOnlyList<Parsing.TfBlockDeserializer.PatternGrid> Grids, PdfColor? Color),
            List<PdfLinePattern>?>();
        var surfaceHatches = content.Hatch;
        var cylinderFills = BatchFurnitureAmbient(content, scale, clipRect);
        foreach (var (points, _, _) in content.Faces)
        {
            if (cylinderFills?.TryGetValue(points, out var cylinderFill) == true)
            {
                if (cylinderFill is { } batch)
                {
                    var batchShade = batch.Shade;
                    page.BeginPolygonClip(batch.Rings.Select(ToPage), evenOdd: false);
                    page.DrawImage(batchShade.Image, ToX(batchShade.X0), ToY(batchShade.Y0),
                        (batchShade.X1 - batchShade.X0) / scale, (batchShade.Y1 - batchShade.Y0) / scale);
                    page.EndClip();
                }
                continue;
            }
            var pagePoints = points;
            if (clipRect.HasValue)
            {
                double fx0 = double.MaxValue, fy0 = double.MaxValue, fx1 = double.MinValue, fy1 = double.MinValue;
                foreach (var point in points)
                {
                    fx0 = Math.Min(fx0, point.X); fy0 = Math.Min(fy0, point.Y);
                    fx1 = Math.Max(fx1, point.X); fy1 = Math.Max(fy1, point.Y);
                }
                if (fx1 < clipX0 || fx0 > clipX1 || fy1 < clipY0 || fy0 > clipY1) continue;
                if (fx0 < clipX0 || fx1 > clipX1 || fy0 < clipY0 || fy1 > clipY1)
                {
                    pagePoints = ClipToWindow(points, clipX0, clipX1, clipY0, clipY1);
                    if (pagePoints.Count < 3) continue;
                }
            }
            var polygon = pagePoints.Select(point => (X: ToX(point.X), Y: ToY(point.Y))).ToList();
            var modelHatch = content.ModelHatches?.GetValueOrDefault(points);
            double fill = modelHatch != null ? 1 : surfaceFill;
            double shadowBase = surfaceFill;
            if (content.FaceFills?.TryGetValue(points, out double? materialFill) == true)
            {
                if (!materialFill.HasValue) continue;
                fill = shadowBase = materialFill.Value;
            }
            var openings = content.FaceOpenings?.GetValueOrDefault(points);
            var rings = openings == null ? null : FaceRings(polygon, openings);
            var terrainVisible = content.TerrainClippedFaces?.GetValueOrDefault(points);
            var wallVisible = content.WallClippedFaces?.GetValueOrDefault(points);
            if (terrainVisible is { Count: 0 } || wallVisible is { Count: 0 }) continue;
            if (terrainVisible != null) page.BeginPolygonClip(terrainVisible.Select(ToPage), evenOdd: false);
            if (wallVisible != null) page.BeginPolygonClip(wallVisible.Select(ToPage), evenOdd: false);
            bool opaquePane = false;
            if (content.DetailGlass?.TryGetValue(points, out var pane) == true)
            {
                page.FillPolygonUnion(rings ?? [polygon], pane.Gray, pane.Opacity);
                opaquePane = pane.Opacity == 1;
            }
            else if (content.SolidSurfaces?.TryGetValue(points, out var ink) == true)
                page.FillPolygons(rings ?? [polygon], ink);
            else if (rings == null)
                page.DrawPolyline(polygon, 0, true, fill);
            else
                page.FillPolygonUnion(rings, fill);
            var glazing = content.Glazing;
            bool paintPane = glazing?.IsPane(points) == true && !opaquePane;
            if (!paintPane && (modelHatch == null || opaquePane) && content.AmbientTones?.GetValueOrDefault(points) is { } shade)
            {
                page.BeginPolygonClip(rings ?? [polygon]);
                if (shade.VisibleRegions is { } visible) page.BeginPolygonClip(visible.Select(ToPage));
                double x = ToX(shade.X0), y = ToY(shade.Y0);
                double width = ToX(shade.X1) - x, height = ToY(shade.Y1) - y;
                page.DrawImage(shade.Image, x, y, width, height);
                if (shade.ThroughGlass is { } throughGlass && shade.Glass is { } glassMasks)
                {
                    foreach (var mask in glassMasks)
                    {
                        var paneRing = ToPage(mask.Polygon);
                        page.BeginPolygonClip(mask.Holes == null ? [paneRing] : FaceRings(paneRing, mask.Holes));
                        page.DrawImage(throughGlass, x, y, width, height);
                        page.EndClip();
                    }
                }
                if (shade.VisibleRegions != null) page.EndClip();
                page.EndClip();
            }
            if (paintPane)
                glazing!.Draw(page, content, points, rings ?? [polygon], ToX, ToY, FaceRings);
            if ((modelHatch == null || opaquePane) && content.ScreenTones?.GetValueOrDefault(points) is { } screenTone)
            {
                page.BeginPolygonClip(rings ?? [polygon]);
                if (screenTone.VisibleRegions is { } visible) page.BeginPolygonClip(visible.Select(ToPage));
                double x = ToX(screenTone.X0), y = ToY(screenTone.Y0);
                page.DrawImage(screenTone.Image, x, y, ToX(screenTone.X1) - x, ToY(screenTone.Y1) - y);
                if (screenTone.VisibleRegions != null) page.EndClip();
                page.EndClip();
            }
            DrawShadow(points, polygon, shadowBase);
            if (surfaceHatches is { } hatch && hatch.Faces.TryGetValue(points, out var surfacePattern))
            {
                var (grid, width) = surfacePattern;
                double spacing = grid.Offset * FeetToMillimetres;
                double anchorX = ToX(hatch.AnchorX) + grid.OriginX * FeetToMillimetres;
                double anchorY = ToY(hatch.AnchorY) + grid.OriginY * FeetToMillimetres;
                if (hatch.UseClippedLines)
                    page.FillWithClippedParallelLines(rings ?? [polygon], spacing, grid.Angle, anchorX, anchorY, width);
                else
                    page.FillWithParallelLines(rings ?? [polygon], spacing, grid.Angle, anchorX, anchorY, width);
            }
            if (surfaceHatches?.Regions?.TryGetValue(points, out var regions) == true)
            {
                page.BeginPolygonClip(rings ?? [polygon]);
                foreach (var region in regions)
                {
                    var grid = region.Grid;
                    var regionRings = FaceRings(ToPage(region.Outer), region.Holes);
                    page.FillWithClippedParallelLines(regionRings, grid.Offset * FeetToMillimetres,
                        grid.Angle, ToX(surfaceHatches.AnchorX) + grid.OriginX * FeetToMillimetres,
                        ToY(surfaceHatches.AnchorY) + grid.OriginY * FeetToMillimetres, 0.1);
                }
                page.EndClip();
            }
            if (surfaceHatches?.DashedFaces.TryGetValue(points, out var dashedHatch) == true)
            {
                var grids = dashedHatch.Grids;
                double anchorY = ToY(surfaceHatches.AnchorY);
                if (dashedHatch.Shaft is { } shaft)
                    FillHatch.DrawOnCylinder(page, polygon, grids, ToX(shaft.CenterX), shaft.Radius / scale,
                        ToX(shaft.AnchorX), anchorY, dashedHatch.PenWidth, dashedHatch.Color);
                else if (dashedHatch.Compression < 1)
                {
                    // Lay the pattern out in the plane of the face and compress it about its own origin.
                    double anchorX = ToX(surfaceHatches.AnchorX + dashedHatch.AnchorShift), scaleX = dashedHatch.Compression;
                    var flat = polygon.Select(point => (X: anchorX + (point.X - anchorX) / scaleX, point.Y)).ToList();
                    page.DrawSegments(FillHatch.Strokes([flat], grids, anchorX, anchorY).Select(stroke =>
                        (anchorX + (stroke.X1 - anchorX) * scaleX, stroke.Y1, anchorX + (stroke.X2 - anchorX) * scaleX, stroke.Y2)),
                        dashedHatch.PenWidth, dashedHatch.Color ?? new PdfColor(0, 0, 0));
                }
                else
                {
                    if (!surfaceTiles.TryGetValue((grids, dashedHatch.Color), out var tiles))
                    {
                        tiles = FillHatch.DraftingTiles(grids, ToX(surfaceHatches.AnchorX), anchorY, dashedHatch.PenWidth)
                            ?.Select(tile => tile with { Color = dashedHatch.Color }).ToList();
                        surfaceTiles.Add((grids, dashedHatch.Color), tiles);
                    }
                    foreach (var tile in tiles ?? []) page.FillWithLinePattern([polygon], tile);
                }
            }
            if (modelHatch != null)
            {
                var modelRings = FaceRings(polygon, modelHatch.Holes);
                foreach (var modelGrid in modelHatch.Grids)
                {
                    if (modelHatch.Color is { } color && modelGrid.Segments == null)
                        page.FillWithClippedParallelLines(modelRings, modelGrid.Spacing / scale, modelGrid.Angle,
                            ToX(modelGrid.X), ToY(modelGrid.Y), modelHatch.Width, color);
                    else if (modelGrid.Segments == null)
                        page.FillWithParallelLines(modelRings, modelGrid.Spacing / scale, modelGrid.Angle,
                            ToX(modelGrid.X), ToY(modelGrid.Y), modelHatch.Width);
                    else
                        page.FillWithLinePattern(modelRings, new PdfLinePattern(modelGrid.Spacing / scale, modelGrid.Angle,
                            ToX(modelGrid.X), ToY(modelGrid.Y), modelHatch.Width, modelGrid.Shift / scale,
                            modelGrid.Segments.Select(segment => segment / scale).ToArray()));
                }
            }
            if (wallVisible != null) page.EndClip();
            if (terrainVisible != null) page.EndClip();
        }
        if (content.ForegroundSite is { Rings.Count: > 0 } site)
        {
            double fill = content.SkyGradient != null ? 1 : 0.9;
            page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
            page.FillPolygonUnion(site.Rings.Select(ToPage), fill);
            ClipShadowAtGround(ToX(clipX0), ToY(clipY0), ToX(clipX1), ToY(clipY1));
            page.FillPolygonUnion(site.Shade.Select(ToPage), fill * site.Light);
            page.EndClip();
        }
        page.EndProjection();

        List<(double X, double Y)> ToPage(List<(double X, double Y)> ring) =>
            ring.Select(point => (ToX(point.X), ToY(point.Y))).ToList();

        if (content.BillboardTones is { Count: > 0 } billboardTones)
        {
            page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
            foreach (var (rings, tone) in billboardTones)
            {
                page.BeginPolygonClip(rings.Select(ToPage), evenOdd: false);
                page.DrawImage(tone.Image, ToX(tone.X0), ToY(tone.Y0),
                    (tone.X1 - tone.X0) / scale, (tone.Y1 - tone.Y0) / scale);
                page.EndClip();
            }
            page.EndClip();
        }

        if (groundTiles != null && sectionMasks != null)
        {
            List<(double X, double Y)> frame =
                [(ToX(clipX0), ToY(clipY0)), (ToX(clipX1), ToY(clipY0)),
                 (ToX(clipX1), ToY(clipY1)), (ToX(clipX0), ToY(clipY1))];
            var caps = new List<List<(double X, double Y)>>();
            page.BeginPolygonClip([frame]);
            foreach (var mask in sectionMasks)
            {
                var clipped = ClipToWindow(mask, clipX0, clipX1, clipY0, clipY1);
                if (clipped.Count < 3) continue;
                var polygon = clipped.Select(point => (ToX(point.X), ToY(point.Y))).ToList();
                page.IntersectPolygonClip([frame, polygon]);
                if (isSection) continue;
                if (PlanPrinter.SignedArea(polygon) < 0) polygon.Reverse();
                caps.Add(polygon);
            }
            DrawGroundTiles(groundTiles, opaque: true);
            if (document != null
                && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Topography, true, penScale, out double terrainOutline))
            {
                var soilCuts = content.Edges.Where(edge => edge.IsCut && edge.CategoryId == (int)BuiltInCategory.OST_BuildingPad
                    && terrainOutline > CutPen(edge)).ToList();
                if (!isSection && content.GroundHatch is { } grade)
                {
                    var wallCuts = content.Edges.Where(edge => edge.IsCut && edge.CategoryId == (int)BuiltInCategory.OST_Walls
                        && Math.Abs(edge.X1 - edge.X2) < 0.1 && terrainOutline > CutPen(edge)).ToList();
                    if (wallCuts.Count > 0)
                        foreach (var ring in JoinedGroundSpans(grade))
                        for (int i = 1; i < ring.Count - 2; i++)
                        {
                            var (a, b) = (ring[i - 1], ring[i]);
                            if (a.X != b.X) continue;
                            foreach (var wall in wallCuts)
                            {
                                var step = wall with { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y };
                                if (CommonCollinearSpan(wall, step, 0.1) is { } span)
                                    soilCuts.Add(span);
                            }
                        }
                }
                if (soilCuts.Count > 0)
                {
                    // The intersected ground adds its cut pen only on the soil side of the shared contour.
                    page.BeginPolygonClip(groundPolygons, evenOdd: false);
                    foreach (var edge in soilCuts)
                    {
                        double x1 = ToX(edge.X1), y1 = ToY(edge.Y1), x2 = ToX(edge.X2), y2 = ToY(edge.Y2);
                        double dx = x2 - x1, dy = y2 - y1;
                        double length = Math.Sqrt(dx * dx + dy * dy);
                        if (length == 0) continue;
                        double nx = -dy * terrainOutline / (2 * length), ny = dx * terrainOutline / (2 * length);
                        page.DrawPolyline([(x1 - nx, y1 - ny), (x2 - nx, y2 - ny),
                            (x2 + nx, y2 + ny), (x1 + nx, y1 + ny)], 0, closed: true, fillGray: 0);
                    }
                    page.EndClip();
                }
            }
            page.EndClip();
            if (caps.Count > 0) page.FillPolygonUnion(caps, 1);
        }
        if (content.SectionBillboards is { Count: > 0 } billboards)
        {
            page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
            page.BeginProjection();
            page.FillPolygonUnion(billboards.Select(ToPage), 1);
            page.EndProjection();
            page.EndClip();
        }
        if (content.DetailCutFaces is { } cutFaces)
        {
            // Closed cuts cover projected surfaces before the cut patterns and linework are drawn.
            var caps = cutFaces.Select(face => ClipToWindow(face, clipX0, clipX1, clipY0, clipY1))
                .Where(face => face.Count >= 3).Select(ToPage).ToList();
            foreach (var cap in caps)
                if (PlanPrinter.SignedArea(cap) < 0) cap.Reverse();
            if (caps.Count > 0) page.FillPolygonUnion(caps, 1);
        }
        if (content.SolidCuts is { Count: > 0 } solidCuts)
        {
            page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
            foreach (var (color, rings) in solidCuts)
            {
                page.CoverBelow(rings.Select(ToPage), evenOdd: true);
                page.FillPolygons(rings.Select(ToPage), color, evenOdd: true);
            }
            page.EndClip();
        }
        if (content.SiteOutlines is { Count: > 0 } siteEdges)
            DrawSiteEdges(siteEdges);

        void DrawSiteEdges(IReadOnlyList<CollectedEdge> siteEdges)
        {
            foreach (var group in siteEdges.GroupBy(edge => edge.CategoryId))
            {
                double width = document != null
                    && PenWidths.TryGetWidth(document, group.Key, false, penScale, out double savedWidth)
                    ? savedWidth : 0.1;
                var inked = new HashSet<(long Ax, long Ay, long Bx, long By)>();
                foreach (var edge in group)
                {
                    if (ClipSegment(edge.X1, edge.Y1, edge.X2, edge.Y2, clipX0, clipY0, clipX1, clipY1,
                        out double x1, out double y1, out double x2, out double y2)
                        && inked.Add(ProjectedEdgeKey(x1, y1, x2, y2)))
                        page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), width);
                }
            }
        }
        List<IReadOnlyList<(double X, double Y)>> FaceRings(List<(double X, double Y)> polygon,
            IReadOnlyList<List<(double X, double Y)>> openings)
        {
            bool positive = PlanPrinter.SignedArea(polygon) > 0;
            var rings = new List<IReadOnlyList<(double X, double Y)>> { polygon };
            foreach (var hole in openings)
            {
                var clipped = clipRect.HasValue ? ClipToWindow(hole, clipX0, clipX1, clipY0, clipY1) : hole;
                if (clipped.Count < 3) continue;
                var ring = clipped.Select(point => (ToX(point.X), ToY(point.Y))).ToList();
                double area = PlanPrinter.SignedArea(ring);
                if (area == 0) continue;
                // Opposite winding keeps the opening clear in the face fill.
                if ((area > 0) == positive) ring.Reverse();
                rings.Add(ring);
            }
            return rings;
        }

        void DrawShadow(List<(double X, double Y)> face, List<(double X, double Y)> polygon, double fill)
        {
            if (content.CastShadows?.GetValueOrDefault(face) is not { } shadow) return;
            page.BeginPolygonClip([polygon, .. shadow.Openings.Select(ring =>
                ring.Select(point => (ToX(point.X), ToY(point.Y))).ToList())]);
            if (groundPolygons.Count > 0)
                ClipShadowAtGround(polygon.Min(p => p.X), polygon.Min(p => p.Y),
                    polygon.Max(p => p.X), polygon.Max(p => p.Y));
            page.FillPolygonUnion(shadow.Rings.Select(ring =>
                ring.Select(point => (ToX(point.X), ToY(point.Y))).ToList()), fill * shadow.Light);
            page.EndClip();
        }

        void ClipShadowAtGround(double left, double bottom, double right, double top)
        {
            // The terrain cut hides the projected shadows in its hatched area.
            List<(double X, double Y)> frame =
                [(ToX(clipX0), ToY(clipY0)), (ToX(clipX1), ToY(clipY0)),
                 (ToX(clipX1), ToY(clipY1)), (ToX(clipX0), ToY(clipY1))];
            foreach (var mask in groundPolygons)
                if (mask.Max(p => p.X) > left && mask.Min(p => p.X) < right
                    && mask.Max(p => p.Y) > bottom && mask.Min(p => p.Y) < top)
                    page.IntersectPolygonClip([frame, mask]);
        }

        if (groundTiles != null)
        {
            if (!isSection && sectionMasks == null) DrawGroundTiles(groundTiles, opaque: true);
        }
        else if (content.GroundHatch is { } ground && groundPolygons.Count > 0)
        {
            var strokes = FillHatch.Strokes(groundPolygons, ground.Grids, ToX(ground.AnchorX), ToY(ground.AnchorY),
                    continuousLines: true)
                .Select(line => new CollectedEdge(line.X1, line.Y1, line.X2, line.Y2, 0, 0, -1, -1, 0, 0, 0, 0));
            // Covered portions must be absent from the PDF, including when compared as vectors.
            if (isSection)
                strokes = VisibleTerrainEdges(strokes,
                    content.Faces.Select(face => face.Points.Select(p => (ToX(p.X), ToY(p.Y))).ToList()),
                    [], 0.01 / (scale * scale));
            foreach (var line in strokes)
            {
                if (ground.Color is { } color)
                    page.DrawLine(line.X1, line.Y1, line.X2, line.Y2, groundPen, color);
                else
                    page.DrawLine(line.X1, line.Y1, line.X2, line.Y2, groundPen);
            }
        }
        void DrawGroundTiles(List<PdfLinePattern> tiles, bool opaque = false)
        {
            foreach (var polygon in groundPolygons)
                if (PlanPrinter.SignedArea(polygon) < 0) polygon.Reverse();
            if (opaque)
            {
                page.FillPolygonUnion(groundPolygons, 1);
                if (content.GroundHatch?.Shadow is { } soilShadow)
                {
                    page.BeginPolygonClip(groundPolygons, evenOdd: false);
                    page.FillPolygonUnion(soilShadow.Rings.Select(ToPage), soilShadow.Light);
                    page.EndClip();
                }
            }
            var color = content.GroundHatch?.Color;
            foreach (var tile in tiles)
                page.FillWithLinePattern(groundPolygons, color.HasValue ? tile with { Color = color } : tile);
        }
        var masks = content.DetailBreaks is { Count: > 0 } breaks
            ? breaks.Select(b => b.Mask).ToList() : null;
        if (masks != null)
            foreach (var polygon in masks)
            {
                var clipped = ClipToWindow(polygon, clipX0, clipX1, clipY0, clipY1);
                if (clipped.Count >= 3)
                    page.DrawPolyline(clipped.Select(p => (ToX(p.X), ToY(p.Y))).ToList(), 0, true, 1);
            }
        if (content.LayerHatches is { } hatches)
        {
            foreach (var group in hatches.GroupBy(p => (p.Grids, p.AnchorX, p.AnchorY, p.PenWidth, p.Color)))
            {
                var polygons = group.Select(p => ClipToWindow(p.Polygon, clipX0, clipX1, clipY0, clipY1)
                    .Select(point => (ToX(point.X), ToY(point.Y))).ToList());
                // A cut pattern marks a cut region, which covers the views below although only its lines are drawn.
                foreach (var polygon in polygons) page.CoverBelow([polygon]);
                double anchorX = ToX(group.Key.AnchorX), anchorY = ToY(group.Key.AnchorY);
                var grids = group.Key.Grids;
                double draftingPen = group.Key.PenWidth ?? 0.1;
                if ((!isSection || group.Key.PenWidth.HasValue) && masks == null
                    && FillHatch.DraftingTiles(grids, anchorX, anchorY, draftingPen) is { } tiles)
                {
                    var rings = polygons.Where(p => p.Count >= 3).ToList();
                    foreach (var ring in rings)
                        if (PlanPrinter.SignedArea(ring) < 0) ring.Reverse();
                    foreach (var tile in tiles) page.FillWithLinePattern(rings, tile with { Color = group.Key.Color });
                    foreach (var grid in grids.Where(g => g.Segments.Length == 0))
                        page.FillWithLinePattern(rings, new PdfLinePattern(Math.Abs(grid.Offset) * FeetToMillimetres,
                            grid.Angle, anchorX + grid.OriginX * FeetToMillimetres,
                            anchorY + grid.OriginY * FeetToMillimetres, draftingPen) { Color = group.Key.Color });
                    continue;
                }
                var strokes = FillHatch.Strokes(polygons, grids, anchorX, anchorY, continuousLines: true)
                    .Select(s => new CollectedEdge(s.X1, s.Y1, s.X2, s.Y2, 0, 0, -1, -1, 0, 0, 0, 0));
                if (masks != null)
                    strokes = VisibleTerrainEdges(strokes, masks.Select(p => p.Select(point =>
                        (ToX(point.X), ToY(point.Y))).ToList()), [], 1e-9);
                foreach (var stroke in strokes)
                    if (group.Key.Color is { } ink)
                        page.DrawLine(stroke.X1, stroke.Y1, stroke.X2, stroke.Y2, group.Key.PenWidth ?? 0.18, ink);
                    else
                        page.DrawLine(stroke.X1, stroke.Y1, stroke.X2, stroke.Y2, group.Key.PenWidth ?? 0.18);
            }
        }
        HashSet<(long Ax, long Ay, long Bx, long By)>? doorProjections = content.KeepDoorDepths ? [] : null;
        var visibleEdges = Unmasked(content.Edges);
        if (isSection && clipRect.HasValue)
            visibleEdges = TrimProjectedEdgesAtCuts(visibleEdges.ToList(),
                edge => edge.ViewLineStyleId == 0 && CutPen(edge) >= projLine);
        foreach (var edge in visibleEdges.SelectMany(AlongArc))
        {
            double x1 = edge.X1, y1 = edge.Y1, x2 = edge.X2, y2 = edge.Y2;
            if ((clipRect.HasValue || edge.CategoryId == (int)BuiltInCategory.OST_Topography)
                && !ClipSegment(x1, y1, x2, y2, clipX0, clipY0, clipX1, clipY1,
                out x1, out y1, out x2, out y2)) continue;
            // Different physical door edges can leave the same visible span after clipping.
            if (doorProjections != null && edge.CategoryId == (int)BuiltInCategory.OST_Doors
                && !edge.IsCut && edge.ViewLineStyleId == 0
                && !doorProjections.Add(ProjectedEdgeKey(x1, y1, x2, y2))) continue;
            // A cut edge inks with its own category's cut pen (falling back to the Walls cut pen when the
            // category decodes none); anything else inks with the projection pen.
            double width = edge.IsCut ? CutPen(edge) : ProjectionPen(edge);
            if (edge.CategoryId == (int)BuiltInCategory.OST_RoofsInteriorEdges && document != null
                && PenWidths.TryGetStyle(document, edge.CategoryId, false, out int ridgePen, out int ridgeColor)
                && document.RawData.PenWidthTable is { } ridgePens
                && PenWidths.TryPenWidth(ridgePens, ridgePen, penScale, out double ridgeWidth))
            {
                var color = new PdfColor((ridgeColor & 255) / 255d, ((ridgeColor >> 8) & 255) / 255d,
                    ((ridgeColor >> 16) & 255) / 255d);
                page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), ridgeWidth, color);
                continue;
            }
            if (edge.ViewLineStyleId > 0)
            {
                if (document == null || document.RawData.GraphicsStylePens?.TryGetValue(edge.ViewLineStyleId, out var style) != true
                    || style.GStyleType != 1) continue;
                var color = new PdfColor((style.Color & 255) / 255d, ((style.Color >> 8) & 255) / 255d,
                    ((style.Color >> 16) & 255) / 255d);
                width = document.RawData.PenWidthTable is { } widths
                    && PenWidths.TryPenWidth(widths, edge.Hairline ? 1 : style.PenNumber, penScale, out double patternPen)
                        ? patternPen : projLine;
                if (LinePatterns.TryGetPatternDashes(document, style.LinePatternId, out var dashes))
                {
                    double dx = x2 - x1, dy = y2 - y1;
                    double length = Math.Sqrt(dx * dx + dy * dy);
                    double phase = 0;
                    if (edge.UnclippedViewLine is { } source)
                    {
                        dx = source.X2 - source.X1;
                        dy = source.Y2 - source.Y1;
                        length = Math.Sqrt(dx * dx + dy * dy);
                        double offset = ((x1 - source.X1) * dx + (y1 - source.Y1) * dy) / length;
                        phase = Math.Max(0, offset) / scale * 72 / 25.4;
                    }
                    page.SetDashPoints(LinePatterns.FitEndpointDashes(length / scale * 72 / 25.4, dashes), phase);
                }
                page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), width, color);
                page.ResetDash();
                continue;
            }
            // An engineering view prints the building around the services in halftone.
            bool halftone = content.EngineeringHiddenLine && (IsShadedElectricalBackground(edge.CategoryId)
                    || IsRailingCategory(edge.CategoryId) || IsStairBodyCategory(edge.CategoryId)
                    || edge.CategoryId == (int)BuiltInCategory.OST_StairsRailingBaluster)
                || content.ShadedElectricalView && IsShadedElectricalBackground(edge.CategoryId);
            if (halftone || content.ShadedElectricalView)
            {
                int rgb = 0;
                if (document != null && (PenWidths.TryGetStyle(document, edge.CategoryId, edge.IsCut, out int pen, out rgb)
                    || halftone && edge.IsCut && PenWidths.TryGetStyle(document, edge.CategoryId, false, out pen, out rgb))
                    && document.RawData.PenWidthTable is { } pens
                    && PenWidths.TryPenWidth(pens, pen, penScale, out double savedWidth))
                    width = savedWidth;
                var ink = halftone ? EngineeringHalftone(rgb)
                    : new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
                page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), width, ink, roundCaps: edge.OnRound);
            }
            else if (edge.OnRound)
            {
                double gray = 253 / 255d * (1 - edge.PaneTransmission);
                page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), width, new PdfColor(gray, gray, gray), roundCaps: true);
            }
            else
            {
                double offset = edge.TerrainSoilSide * width / 4;
                if (edge.TerrainSoilSide != 0) width /= 2;
                page.DrawLine(ToX(x1) + offset, ToY(y1), ToX(x2) + offset, ToY(y2), width,
                    253 / 255d * (1 - edge.PaneTransmission));
            }
        }
        if (content.SectionSite is { } sectionSite)
        {
            page.BeginClip(ToX(clipX0), ToY(clipY0), (clipX1 - clipX0) / scale, (clipY1 - clipY0) / scale);
            page.FillPolygonUnion(sectionSite.Rings.Select(ToPage), 253 / 255d);
            page.EndClip();
            DrawSiteEdges(sectionSite.Edges);
        }
        if (content.ZoneBoundaries is { } zoneBoundaries)
            foreach (var (x0, y0, x1, y1) in zoneBoundaries.Lines)
                if (ClipSegment(x0, y0, x1, y1, clipX0, clipY0, clipX1, clipY1,
                    out double ax, out double ay, out double bx, out double by))
                    page.DrawLine(ToX(ax), ToY(ay), ToX(bx), ToY(by), zoneBoundaries.Pen, zoneBoundaries.Color, roundCaps: true);
        if (content.Reinforcement is { Count: > 0 } reinforcement)
            DrawSectionRebar(page, document, reinforcement, scale, ToX, ToY, (clipX0, clipY0, clipX1, clipY1),
                content.CoarseReinforcement);
        if (content.Insulation != null)
        {
            double pen = 0.18;
            if (document != null && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_InsulationLines,
                false, penScale, out double width))
                pen = width;
            foreach (var edge in Unmasked(content.Insulation))
                if (ClipSegment(edge.X1, edge.Y1, edge.X2, edge.Y2, clipX0, clipY0, clipX1, clipY1,
                    out double x1, out double y1, out double x2, out double y2))
                    page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), pen);
        }
        if (content.DetailBreaks is { } detailBreaks)
            foreach (var detail in detailBreaks)
            for (int i = 1; i < detail.Line.Count; i++)
            {
                var a = detail.Line[i - 1];
                var b = detail.Line[i];
                if (ClipSegment(a.X, a.Y, b.X, b.Y, clipX0, clipY0, clipX1, clipY1,
                    out double x1, out double y1, out double x2, out double y2))
                    page.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), 0.35);
            }

        double CutPen(CollectedEdge edge) => document != null
            && PenWidths.TryGetWidth(document, edge.CategoryId, true, penScale, out double width) ? width : faceLine;

        // A Consistent Colors section inks a projected edge with its own category's projection pen.
        // A Coarse hidden-line section draws ducts and pipes as single lines inked with their category's projection pen.
        // A framing member drawn in a family subcategory, such as the chords of a joist, takes that subcategory's pen.
        double ProjectionPen(CollectedEdge edge)
        {
            if (document == null) return projLine;
            if (document.RawData.GraphicsStylePens?.GetValueOrDefault(edge.PenStyleId) is { GStyleType: 1 } own
                && document.RawData.PenWidthTable is { } table
                && PenWidths.TryPenWidth(table, own.PenNumber, penScale, out double width)) return width;
            return PenWidths.TryGetWidth(document, edge.CategoryId, false, penScale, out width) ? width : projLine;
        }

        IEnumerable<CollectedEdge> Unmasked(List<CollectedEdge> edges) =>
            masks == null ? edges : VisibleTerrainEdges(edges, masks, []);
    }

    private static bool IsElectricalViewBackground(int categoryId) =>
        categoryId is (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Floors
            or (int)BuiltInCategory.OST_StructuralColumns or (int)BuiltInCategory.OST_CurtainWallPanels
            or (int)BuiltInCategory.OST_CurtainWallMullions or (int)BuiltInCategory.OST_Windows
            or (int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Ceilings or (int)BuiltInCategory.OST_Roofs
            or (int)BuiltInCategory.OST_Stairs or (int)BuiltInCategory.OST_StairsRailing
            or (int)BuiltInCategory.OST_StairsTrisers;

    // Generic models fade with the rest of the background. They stop hiding what is behind them only where services
    // show through the context.
    private static bool IsShadedElectricalBackground(int categoryId) =>
        IsElectricalViewBackground(categoryId) || categoryId == (int)BuiltInCategory.OST_GenericModel;

    // A shaded electrical view shows these through the architectural context in front of them.
    private static bool IsBuildingService(int categoryId) => categoryId is
        (int)BuiltInCategory.OST_MechanicalEquipment or (int)BuiltInCategory.OST_DuctCurves
        or (int)BuiltInCategory.OST_FlexDuctCurves or (int)BuiltInCategory.OST_DuctFitting
        or (int)BuiltInCategory.OST_DuctTerminal or (int)BuiltInCategory.OST_DuctAccessory
        or (int)BuiltInCategory.OST_PipeCurves or (int)BuiltInCategory.OST_PipeFitting
        or (int)BuiltInCategory.OST_ElectricalEquipment or (int)BuiltInCategory.OST_ElectricalFixtures
        or (int)BuiltInCategory.OST_LightingFixtures or (int)BuiltInCategory.OST_LightingDevices;

    // Also the other runs and devices of the services, whose round bodies have the same rims.
    private static bool ReadsOwnFacetsInPlace(int categoryId) => IsBuildingService(categoryId) || categoryId is
        (int)BuiltInCategory.OST_PipeAccessory or (int)BuiltInCategory.OST_FlexPipeCurves
        or (int)BuiltInCategory.OST_Conduit or (int)BuiltInCategory.OST_ConduitFitting
        or (int)BuiltInCategory.OST_CableTray or (int)BuiltInCategory.OST_CableTrayFitting
        or (int)BuiltInCategory.OST_Sprinklers;

    /// <summary>The grey of a face with no material facing the viewer in a view shaded with ambient light alone, kept
    /// above 197/255 after four-decimal serialization.</summary>
    internal const double UnpaintedAmbientGrey = 0.7726;

    /// <summary>The projection style of the line style that Mechanical Settings draw hidden ducts and pipes with, or 0
    /// when the document turns those lines off or the style is not the only projection style of its subcategory.</summary>
    internal static int MepHiddenLineStyle(RvtDocument document)
    {
        if (document.RawData.MepHiddenLines is not { Draw: true, LineStyleId: > 0 and int lineStyle }
            || document.RawData.GraphicsStylePens is not { } pens) return 0;
        var styles = pens.Where(entry => entry.Value is { OwnerId: -1, GStyleType: 1 }
            && entry.Value.CategoryId == lineStyle).Take(2).ToArray();
        return styles is [var style] ? style.Key : 0;
    }

    // The duct and pipe runs that Mechanical Settings draw as hidden lines where another of them hides them.
    private static bool IsMepHiddenLineCategory(int categoryId) => categoryId is
        (int)BuiltInCategory.OST_DuctCurves or (int)BuiltInCategory.OST_FlexDuctCurves
        or (int)BuiltInCategory.OST_DuctFitting or (int)BuiltInCategory.OST_DuctAccessory
        or (int)BuiltInCategory.OST_DuctTerminal or (int)BuiltInCategory.OST_PipeCurves
        or (int)BuiltInCategory.OST_FlexPipeCurves or (int)BuiltInCategory.OST_PipeFitting
        or (int)BuiltInCategory.OST_PipeAccessory;

    private static bool IsShadedElectricalService(int categoryId) => categoryId is
        (int)BuiltInCategory.OST_ElectricalEquipment or (int)BuiltInCategory.OST_DuctCurves
        or (int)BuiltInCategory.OST_DuctFitting or (int)BuiltInCategory.OST_DuctTerminal
        or (int)BuiltInCategory.OST_MechanicalEquipment;

    private static bool IsRoundService(int categoryId) => categoryId is (int)BuiltInCategory.OST_PipeCurves
        or (int)BuiltInCategory.OST_PipeFitting or (int)BuiltInCategory.OST_FlexDuctCurves;

    internal static PdfColor EngineeringHalftone(int rgb)
    {
        // The default Revit PDF halftone retains one third of the model stroke color.
        return new(Fade(rgb & 255), Fade((rgb >> 8) & 255), Fade((rgb >> 16) & 255));

        static double Fade(int channel) => (2 + channel / 255d) / 3;
    }

    private static void DrawFallbackDatums(PdfPage page, ElevationContent content, double scale, double originX,
        double originY, RvtDocument? document, (double X0, double Y0, double X1, double Y1)? clipRect)
    {
        double ToX(double x) => (x - content.MinX) / scale + originX;
        double ToY(double y) => (y - content.MinY) / scale + originY;
        var (clipX0, clipY0, clipX1, clipY1) = clipRect ?? (content.MinX, content.MinY, content.MaxX, content.MaxY);
        // Grids first, then the levels: light over the faces the way an elevation prints them. The grids
        // dash coarsely from the grid type's line pattern ([36 9 9 9] pt on the sample, decoded below);
        // their bubbles print solid like the reference.
        if (content.Grids.Count > 0)
        {
            // Grids are datum elements: they ink with the annotation pen table (fixed weights), not the
            // scale-dependent model table вЂ” pen 1 annotates 0.1 mm (0.283 pt) at every scale on the reference.
            double gridLine = 0.1;
            if (document != null && PenWidths.TryGetPenNumber(document, (int)BuiltInCategory.OST_Grids, false, out int gridPen)
                && PenWidths.TryAnnotationWidth(document, gridPen, out double g))
                gridLine = g;
            double[]? dashes = document != null && LinePatterns.TryGetGridDashes(document, out var decoded)
                ? decoded
                // Measured on the reference export (the file's own "Grid Line" pattern decodes to the same
                // [36 9 9 9] pt): the grid type's center-segment pattern when its links did not decode.
                : [36.0, 9.0, 9.0, 9.0];
            double top = ToY(Math.Min(content.MaxY, clipY1)) - 8;
            double bottom = ToY(Math.Max(content.MinY, clipY0));
            foreach (var (x, name) in content.Grids)
            {
                if (content.NativeGrids?.ContainsKey(x) == true) continue;
                if (x < clipX0 || x > clipX1) continue;
                double pageX = ToX(x);
                // The dash pattern starts at the top of the line, as the reference grids do (a cut 36 pt
                // dash at the crop top where the line enters the viewport).
                if (dashes != null) page.SetDashPoints(dashes);
                page.DrawLine(pageX, top, pageX, bottom, gridLine, 0.55);
                if (dashes != null) page.ResetDash();
                var circle = new List<(double X, double Y)>(24);
                for (int i = 0; i < 24; i++)
                {
                    double angle = i * Math.PI * 2 / 24;
                    circle.Add((pageX + 3.5 * Math.Cos(angle), top + 3.5 + 3.5 * Math.Sin(angle)));
                }
                page.DrawPolyline(circle, 0.1, true, 1);
                if (name.Length > 0) page.DrawText(name, pageX, top + 2.4, 2.8, PdfTextAlignment.Center);
            }
        }
        if (content.Levels.Count > 0)
        {
            // A level line is thin (0.283 pt on the reference) and dashed short: 3 mm on, 1.5 mm off.
            // It follows its datum while it stays near the crop; only its height is always clipped to the crop.
            // The line stays near the crop: a datum far wider than a narrow crop (the stair at 1:50) would
            // otherwise run ten metres past the frame, while the reference ends its lines at the markers
            // just past the crop. The margin is the label strip the markers and labels take on the right.
            double marginContent = LabelMarginMillimetres * scale;
            double lastLabelY = double.NegativeInfinity;
            foreach (var (y, label, x0, x1) in content.Levels)
            {
                if (content.NativeLevels?.ContainsKey(y) == true) continue;
                // A level belongs to the crop, not to the collected model bounds: stairs-only content ends
                // above the Foundation while the crop reaches it, and the reference draws it.
                if (y < clipY0 - 1 || y > clipY1 + 1) continue;
                double pageY = ToY(y);
                // The line follows its datum envelope while it stays near the crop. A datum far wider than
                // a narrow crop (the stair at 1:50) is clipped to the crop plus a label-strip margin on each
                // side, the way the reference ends its lines at the markers just past the frame.
                double left = ToX(x0), right = ToX(x1);
                if (x1 - x0 > 2 * (clipX1 - clipX0))
                {
                    left = ToX(Math.Max(x0, clipX0 - marginContent));
                    right = ToX(Math.Min(x1, clipX1 + marginContent));
                }
                else
                {
                    left = ToX(Math.Min(x0, clipX0));
                }
                if (right <= left) continue;
                // The markers stand just past the crop frame (measured 10 mm on the sample), and each row
                // runs out to its marker instead of stopping at the datum end. Without a crop the marker
                // stays at the datum end as before.
                const double MarkerPastCropMillimetres = 10.0;
                double markerX = clipRect.HasValue
                    ? ToX(clipX1) + MarkerPastCropMillimetres
                    : right + 4;
                // Only the row itself dashes; the marker inks solid like the reference.
                page.SetDash(3.0, 1.5);
                page.DrawLine(left, pageY, markerX - 2.5, pageY, 0.1, 0.55);
                page.ResetDash();
                // The level marker at the right end of the line: a circle with an arrow head, the level name above its
                // height in millimetres, as an elevation notes them.
                var marker = new List<(double X, double Y)>(20);
                for (int i = 0; i < 20; i++)
                {
                    double angle = i * Math.PI * 2 / 20;
                    marker.Add((markerX + 2.5 * Math.Cos(angle), pageY + 2.5 * Math.Sin(angle)));
                }
                page.DrawPolyline(marker, 0.12, true, 1);
                page.DrawLine(markerX - 3.5, pageY, markerX, pageY, 0.15);
                page.DrawLine(markerX, pageY, markerX - 1.5, pageY + 1.1, 0.15);
                page.DrawLine(markerX, pageY, markerX - 1.5, pageY - 1.1, 0.15);
                // Two levels a few millimetres apart (Ceiling over Level 1) would print their labels on top of each
                // other; the label is pushed down instead.
                double labelY = pageY;
                if (labelY - lastLabelY < 6) labelY = lastLabelY + 6;
                if (label.Length > 0 && labelY - lastLabelY >= 6)
                {
                    page.DrawText(label, markerX + 4, labelY + 0.6, 2.2, PdfTextAlignment.Left, 0.4);
                    page.DrawText($"{y:0}", markerX + 4, labelY - 3.6, 2, PdfTextAlignment.Left, 0.4);
                    page.DrawLine(markerX + 2.5, pageY, markerX + 3.5, labelY + 0.4, 0.12, 0.4);
                    lastLabelY = labelY;
                }
            }
            page.ResetDash();
        }
    }

    internal static void DrawNativeDatums(PdfPage page, ElevationContent content, double scale, double originX,
        double originY, RvtDocument? document, (double X0, double Y0, double X1, double Y1)? crop)
    {
        double ToX(double x) => (x - content.MinX) / scale + originX;
        double ToY(double y) => (y - content.MinY) / scale + originY;
        if (content.NativeGrids is { Count: > 0 } grids)
        {
            double[] pattern = document != null && LinePatterns.TryGetGridDashes(document, out var gridDashes)
                ? gridDashes.Select(p => p * 25.4 / 72).ToArray()
                : [];
            foreach (var (x, name) in content.Grids)
            {
                if (!grids.TryGetValue(x, out var g)) continue;
                if (crop is { } c && (x < c.X0 || x > c.X1 || g.Top < c.Y0 || g.Bottom > c.Y1)) continue;
                double pageX = ToX(x), top = ToY(g.Top), center = top + g.Radius;
                double stemEnd = g.Leader is { } leader ? ToY(leader.EndY) : top;
                DrawDatumDashes(page, pageX, ToY(g.Bottom), pageX, stemEnd, pattern);
                double headX = pageX;
                if (g.Leader is { } bend)
                {
                    headX = ToX(bend.HeadX);
                    double elbowX = ToX(bend.Elbow.X), elbowY = ToY(bend.Elbow.Y);
                    page.DrawLine(pageX, stemEnd, elbowX, elbowY, 0.1);
                    page.DrawLine(elbowX, elbowY, headX, top, 0.1);
                }
                page.DrawPolyline(DatumCircle(headX, center, g.Radius, 25), 0.1, true);
                DrawGridLabel(page, document, g.SymbolId, name, headX, center);
            }
        }

        if (content.NativeLevels is not { Count: > 0 } lines) return;
        foreach (var (y, label, _, _) in content.Levels)
        {
            if (!lines.TryGetValue(y, out var line)) continue;
            if (crop is { } c && (y < c.Y0 - 1 || y > c.Y1 + 1 || line.HeadX < c.X0 || line.Left > c.X1)) continue;
            double left = ToX(line.Left), right = ToX(line.LineEnd), rowY = ToY(y);
            if (line.LineCategory != 0 && document != null
                && PenWidths.TryGetStyle(document, line.LineCategory, false, out int pen, out int rgb))
            {
                double[] pattern = [];
                if (LinePatterns.TryGetDashes(document, line.LineCategory, out var dashes) && dashes.Length % 2 == 0)
                {
                    // The longest dash is centered at the ends. Preserve the rest of the authored cycle.
                    int first = 0;
                    for (int i = 2; i < dashes.Length; i += 2)
                        if (dashes[i] > dashes[first]) first = i;
                    pattern = [.. dashes.Skip(first).Concat(dashes.Take(first)).Select(pt => pt * 25.4 / 72)];
                }
                double width = PenWidths.TryAnnotationWidth(document, pen, out double savedWidth) ? savedWidth : 0.1;
                var color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
                DrawDatumDashes(page, left, rowY, right, rowY, pattern, width, roundCaps: true, color: color);
            }
            else DrawDatumDashes(page, left, rowY, right, rowY, [3, 1.5]);

            double headLeft = ToX(line.HeadX), headY = ToY(line.HeadY);
            if (line.Elbow is { } e)
            {
                page.DrawLine(right, rowY, ToX(e.X), ToY(e.Y), 0.1);
                page.DrawLine(ToX(e.X), ToY(e.Y), headLeft, headY, 0.1);
            }
            double cx = headLeft + line.Radius;
            var outline = DatumCircle(cx, headY, line.Radius, 20);
            page.DrawPolyline(outline, 0.1, true);
            page.DrawPolyline([(cx, headY), .. outline.Skip(5).Take(6)], 0, true, 0);
            page.DrawPolyline([(cx, headY), .. outline.Skip(15), outline[0]], 0, true, 0);
            string elevation = $"{y:0}";
            if (DrawSavedLevelLabels(page, document, line.SymbolId, headLeft, headY, label, elevation)) continue;
            page.DrawText(label, headLeft - 4, headY + 1.85, 12 * 25.4 / 72, PdfTextAlignment.Right);
            page.DrawText(elevation, headLeft - 4, headY - 5.05, 12 * 25.4 / 72, PdfTextAlignment.Right);
        }
    }

    internal static void DrawGridLabel(PdfPage page, RvtDocument? document, int symbolId, string name,
        double x, double y)
    {
        if (page.Owner.Font is { } font
            && document?.RawData.TitleBlockLabels?.GetValueOrDefault(symbolId) is [var label]
            && label.ParamId == (int)BuiltInParameter.DATUM_TEXT && IsHorizontalDatumLabel(label))
        {
            DrawSavedDatumLabel(page, document, font, label, name, x, y, allowOtherArialSizes: true);
        }
        else if (page.Owner.Font != null || name.All(c => c is >= ' ' and <= '~'))
        {
            page.DrawText(name, x, y - 2.17, 18 * 25.4 / 72, PdfTextAlignment.Center);
        }
    }

    private static bool IsHorizontalDatumLabel(Parsing.TfBlockDeserializer.TitleBlockLabel label) =>
        label is { Bx: 1, By: 0, Hx: 0, Hy: 1, Height: > 0 }
        && double.IsFinite(label.Height) && double.IsFinite(label.Ox) && double.IsFinite(label.Oy);

    private static bool DrawSavedLevelLabels(PdfPage page, RvtDocument? document, int symbolId,
        double x, double y, string name, string elevation)
    {
        if (document?.RawData.TitleBlockLabels?.GetValueOrDefault(symbolId) is not [var first, var second] labels
            || first.ParamId == second.ParamId || page.Owner.Font is not { } font
            || labels.Any(label => (BuiltInParameter)label.ParamId is not (BuiltInParameter.DATUM_TEXT or BuiltInParameter.LEVEL_ELEV)
                || !IsHorizontalDatumLabel(label))) return false;

        foreach (var label in labels)
            DrawSavedDatumLabel(page, document, font, label,
                label.ParamId == (int)BuiltInParameter.DATUM_TEXT ? name : elevation, x, y);
        return true;
    }

    private static void DrawSavedDatumLabel(PdfPage page, RvtDocument document, PdfTrueTypeFont font,
        Parsing.TfBlockDeserializer.TitleBlockLabel label, string value, double x, double y, bool allowOtherArialSizes = false)
    {
        value = label.Prefix + value + label.Suffix;
        double height = label.Height * FeetToMillimetres;
        double cap = document.RawData.TitleBlockCapHeightsFeet?.GetValueOrDefault(label.AttrId) ?? 0;
        double size = SheetComposer.SymbolLabelTextSize(font, height, cap);
        double width = label.Width * FeetToMillimetres;
        bool wrap = label.Wrap && width > 0 && page.MeasureText(value, size) > width;
        var lines = PlanPrinter.WrapPlanNoteText(page, value, size, width, wrap);
        bool opaque = document.RawData.OpaqueSymbolLabelStyles?.Contains(label.AttrId) == true;
        bool useArialLayout = document.RawData.RegularArialSymbolLabelStyles?.Contains(label.AttrId) == true
            && font.Name.Equals("Arial", StringComparison.OrdinalIgnoreCase);
        SheetComposer.DrawTitleBlockText(page, lines, x + label.Ox * FeetToMillimetres,
            y + label.Oy * FeetToMillimetres, size, height * lines.Count, label.Flags,
            label.Bx, label.By, label.Hx, label.Hy, opaque, useArialLayout, allowOtherArialSizes);
    }

    internal static List<(double X, double Y)> DatumCircle(double x, double y, double radius, int count)
    {
        var circle = new List<(double X, double Y)>(count);
        for (int i = 0; i < count; i++)
        {
            double a = i * 2 * Math.PI / count;
            circle.Add((x + radius * Math.Cos(a), y + radius * Math.Sin(a)));
        }
        return circle;
    }

    internal static void DrawDatumDashes(PdfPage page, double x1, double y1, double x2, double y2,
        double[] pattern, double width = 0.1, bool roundCaps = false, PdfColor? color = null)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double length = Math.Sqrt(dx * dx + dy * dy), period = pattern.Sum();
        if (!(length > 0)) return;
        int cycles = period > 0 ? (int)Math.Floor(length / period) : 0;
        if (cycles <= 0)
        {
            Stroke(0, length);
            return;
        }
        // Revit balances the two end dashes around the full-length interior dashes.
        double endDash = (length - cycles * period + pattern[0]) / 2;
        Stroke(0, endDash);
        double cursor = endDash;
        for (int repeat = 0; repeat < cycles; repeat++)
        {
            for (int i = 1; i < pattern.Length; i++)
            {
                double next = cursor + pattern[i];
                if (i % 2 == 0) Stroke(cursor, next);
                cursor = next;
            }
            if (repeat + 1 < cycles)
            {
                Stroke(cursor, cursor + pattern[0]);
                cursor += pattern[0];
            }
        }
        Stroke(length - endDash, length);

        void Stroke(double from, double to)
        {
            var a = (X: x1 + from * dx / length, Y: y1 + from * dy / length);
            var b = (X: x1 + to * dx / length, Y: y1 + to * dy / length);
            if (color is { } stroke) page.DrawLine(a.X, a.Y, b.X, b.Y, width, stroke, roundCaps);
            else if (roundCaps) page.DrawRoundDashedPolyline([a, b], width, []);
            else page.DrawLine(a.X, a.Y, b.X, b.Y, width);
        }
    }
}
