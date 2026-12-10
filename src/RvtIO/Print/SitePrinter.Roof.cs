using RvtIO.BuiltIns;
using RvtIO.Geometry;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class SitePrinter
{
    internal sealed record SiteGraphics(
        IReadOnlyList<SiteSurface> Surfaces,
        IReadOnlyList<List<(double X, double Y)>> GroundShadows,
        double ShadowGray,
        PlanFixtureProjection? Equipment,
        IReadOnlyDictionary<List<double[]>, List<List<(double X, double Y)>>> EquipmentShadows,
        IReadOnlyList<(DoorPlanSymbol Symbol, double[] Transform)> DoorSymbols);
    internal sealed record SiteSurface(List<List<(double X, double Y)>> Rings, FillHatch.ModelGrid? Grid,
        IReadOnlyList<List<(double X, double Y)>>? Glazing = null,
        IReadOnlyList<List<(double X, double Y)>>? Shadows = null,
        IReadOnlyList<List<(double X, double Y)>>? Visible = null,
        BuiltInCategory Category = BuiltInCategory.OST_Roofs,
        int RailId = 0, (double X, double Y, double Radius)? Circle = null,
        (TfBlockDeserializer.PatternGrid Grid, double X, double Y)? WallHatch = null,
        PdfColor? RoofPatternColor = null, IReadOnlySet<int>? OmittedRoofEdges = null,
        bool OutlineOnly = false, bool WallHatchOnly = false, double? WallPlane = null, bool WindowPane = false);

    internal static SiteGraphics? CollectOpaqueGraphics(RvtDocument document, int viewId, ViewCropFrame? basis,
        IReadOnlySet<int>? drawnWalls = null)
    {
        if (PlanPrinter.GetPlanRange(document, -1, viewId) is not { } range) return null;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        bool showPatterns = document.RawData.OpaqueViewsWithSurfacePatterns?.Contains(viewId) == true;
        var roofWindows = document.Elements.Where(window =>
                window.CategoryId == (int)BuiltInCategory.OST_Windows && !window.IsDiscovered
                && window.NativeIsSymbol != true && window.SerializedUnplacedOwnerId is not > 0
                && !window.RootClassIs("FamilySymbol") && window.SerializedHostId is > 0
                && hidden?.Contains(window.Id) != true
                && hiddenCategories?.Contains((int)BuiltInCategory.OST_Windows) != true
                && window.Geometry is { Faces.Count: > 0 })
            .ToLookup(window => window.SerializedHostId!.Value);
        var surfaces = new List<(double Height, GeoFace Face, SiteSurface Surface, int RoofId)>();
        var clippedFaces = new HashSet<GeoFace>();
        var addedCasters = new Dictionary<int, List<GeoFace>>();
        var opaquePanes = new List<GeoFace>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId is not ((int)BuiltInCategory.OST_Roofs or (int)BuiltInCategory.OST_Stairs
                    or (int)BuiltInCategory.OST_Floors
                    or (int)BuiltInCategory.OST_RailingTopRail or (int)BuiltInCategory.OST_GenericModel
                    or (int)BuiltInCategory.OST_Walls)
                || element.IsDiscovered || element.SerializedFamilyId is > 0 || hidden?.Contains(element.Id) == true
                || hiddenCategories?.Contains(element.CategoryId.Value) == true
                || element.Geometry is not { Faces.Count: > 0 } geometry)
                continue;
            var category = (BuiltInCategory)element.CategoryId.Value;
            if (category == BuiltInCategory.OST_Walls)
            {
                CollectWallTops(element, geometry);
                continue;
            }
            if (category == BuiltInCategory.OST_GenericModel)
            {
                if (CircularTop(element, viewId, range.Bottom, range.Cut) is not { } circularTop) continue;
                var (top, arc) = circularTop;
                var centre = InView(arc.Centre);
                var circle = (centre.X, centre.Y, arc.Radius * FeetToMillimetres);
                surfaces.Add((arc.Centre[2], top, new SiteSurface(Rings(top), null, Category: category, Circle: circle), 0));
                clippedFaces.Add(top);
                addedCasters.Add(element.Id, geometry.Faces.Append(top).ToList());
                continue;
            }

            bool horizontal = category is BuiltInCategory.OST_Stairs or BuiltInCategory.OST_Floors;
            bool rail = category == BuiltInCategory.OST_RailingTopRail;
            if (horizontal && (element.NativeIsSymbol == true || element.SerializedUnplacedOwnerId is > 0
                || !element.RootClassIs(category == BuiltInCategory.OST_Stairs ? "StairsElement" : "Floor")))
                continue;
            if (rail && !VisibleTopRail(element)) continue;
            var railFaces = rail ? new List<GeoFace>() : null;
            List<List<(double X, double Y)>>? glazing = null;
            // The plan projection range for floors and stairs extends four feet below the bottom plane.
            double bottom = horizontal ? range.Bottom - 4 : range.Bottom;
            foreach (var face in geometry.Faces)
            {
                if (face.CurvedSurface || face.OuterVertices is not { Count: >= 3 } outer || !InRange(outer, bottom)
                    || face.InnerVertices?.Any(hole => hole.Any(p => !Valid(p))) == true) continue;
                if (rail)
                {
                    if (!face.PlaneSurface || face.InnerLoops is { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
                        || document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                            ?.SerializedMaterialTransparency is > 0) continue;
                    railFaces!.Add(face);
                }
                if (face.Normal is not { Length: 3 } normal || !(normal[2] > (rail ? 1e-9 : 0))) continue;
                if (horizontal && (!face.PlaneSurface || outer.Any(point => Math.Abs(point[2] - outer[0][2]) > 1e-8)
                    || face.InnerLoops is { Count: > 0 } && face.InnerVertices is not { Count: > 0 })) continue;
                var rings = Rings(face);
                if (rings.Count == 0) continue;
                if (category == BuiltInCategory.OST_Roofs && rings.Count > 1)
                    glazing ??= CollectSkylights(element.Id);
                if (horizontal || rail) clippedFaces.Add(face);
                var grid = showPatterns && category == BuiltInCategory.OST_Roofs
                    ? FillHatch.ProjectModelGrid(document, face, InView) : null;
                PdfColor? patternColor = null;
                if (grid != null && document.RawData.MaterialPatterns?.GetValueOrDefault(face.RenderStyleId
                        ?? face.NestedRenderStyleId ?? -1) is { SurfacePatternColor: >= 0 and <= 0xffffff and int rgb } paint
                    && paint.SurfacePatternId == face.ModelPattern?.PatternId)
                    patternColor = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb >> 16) / 255d);
                surfaces.Add((outer.Average(p => p[2]), face, new SiteSurface(rings,
                    grid,
                    rings.Count > 1 && glazing is { Count: > 0 } ? glazing : null,
                    Category: category, RailId: rail ? element.Id : 0, RoofPatternColor: patternColor,
                    OutlineOnly: horizontal && outer[0][2] < range.Bottom),
                    category == BuiltInCategory.OST_Roofs ? element.Id : 0));
            }
            if (railFaces is { Count: > 0 }) addedCasters.Add(element.Id, railFaces);
        }

        var equipment = CollectEquipment(document, viewId, range.Bottom, range.Cut, hidden, addedCasters,
            out var equipmentCasters, out var equipmentShadowMasks);
        var surfaceFaces = surfaces.Select(entry => entry.Face).ToHashSet();
        var (shadows, gray) = CollectShadows(document, viewId, basis, range.Cut, hidden, equipmentCasters,
            addedCasters, opaquePanes, surfaceFaces, clippedFaces, equipmentShadowMasks,
            out var surfaceShadows, out var visibility, out var equipmentShadows);
        var doors = CollectSiteDoorSymbols(document, viewId, basis, range, hidden, hiddenCategories);
        if (surfaces.Count == 0 && shadows.Count == 0 && equipment == null && doors.Count == 0) return null;
        var sorted = surfaces.OrderBy(entry => entry.RoofId == 0).ThenBy(entry => entry.Height).ToArray();
        var ordered = new SiteSurface[sorted.Length];
        var roofEdges = new HashSet<(int Owner, (double X, double Y, double Z) A, (double X, double Y, double Z) B)>();
        for (int i = sorted.Length - 1; i >= 0; i--)
        {
            var (_, face, surface, roofId) = sorted[i];
            var visible = visibility.GetValueOrDefault(face);
            HashSet<int>? omitted = null;
            if (roofId != 0 && visible == null && face.PlaneSurface)
            {
                var boundary = face.OuterVertices!;
                if (PlanPrinter.SignedArea(boundary.Select(InView).ToList()) < 0)
                    boundary = boundary.AsEnumerable().Reverse().ToList();
                for (int edgeIndex = 0; edgeIndex < boundary.Count; edgeIndex++)
                {
                    var a = RoofVertexKey(boundary[edgeIndex]);
                    var b = RoofVertexKey(boundary[(edgeIndex + 1) % boundary.Count]);
                    if (a == b) continue;
                    // Keep shared 3D edges on the last face so its fill does not overpaint the stroke.
                    if (!roofEdges.Add(a.CompareTo(b) < 0 ? (roofId, a, b) : (roofId, b, a)))
                        (omitted ??= []).Add(edgeIndex);
                }
            }
            ordered[i] = surface with
            {
                Shadows = surfaceShadows.GetValueOrDefault(face),
                Visible = visible,
                OmittedRoofEdges = omitted,
            };
        }
        return new SiteGraphics(ordered, shadows, gray, equipment, equipmentShadows, doors);

        // Match the projection's 0.1 mm endpoint precision in all three model axes.
        static (double X, double Y, double Z) RoofVertexKey(double[] point) =>
            (Math.Round(point[0] * FeetToMillimetres * 10), Math.Round(point[1] * FeetToMillimetres * 10),
                Math.Round(point[2] * FeetToMillimetres * 10));

        void CollectWallTops(Element wall, GeometryData geometry)
        {
            if (wall.NativeIsSymbol == true || wall.SerializedUnplacedOwnerId is > 0
                || wall.OwnerViewId is > 0 && wall.OwnerViewId != viewId) return;
            bool hatchOnly = drawnWalls?.Contains(wall.Id) == true;
            if (hatchOnly && !showPatterns) return;
            var (x, y) = basis == null ? (0.0, 0.0) : InView([basis.OriginX, basis.OriginY, basis.OriginZ]);
            foreach (var face in geometry.Faces)
            {
                if (face is not { PlaneSurface: true, CurvedSurface: false, ExcludedFromTopPlan: false,
                        Normal: [_, _, > 1e-9], OuterVertices: { Count: >= 3 } outer }
                    || outer.Any(point => !Valid(point) || point[2] > range.Cut + 1e-9)
                    || outer.All(point => point[2] <= range.Bottom + 1e-9)
                    || face.InnerLoops is { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
                    || face.InnerVertices?.Any(hole => hole.Count < 3 || hole.Any(point => !Valid(point))) == true)
                    continue;

                bool flat = outer.All(point => Math.Abs(point[2] - outer[0][2]) <= 1e-8);
                (TfBlockDeserializer.PatternGrid, double, double)? hatch = null;
                if (showPatterns && flat
                    && document.RawData.MaterialPatterns?.GetValueOrDefault(face.RenderStyleId
                        ?? face.NestedRenderStyleId ?? -1) is { SurfacePatternColor: 0 } material
                    && document.RawData.FillPatterns?.GetValueOrDefault(material.SurfacePatternId).Grids
                        is [{ Target: 0, Orientation: 0, Segments.Length: 0, Offset: > 0 } grid])
                    hatch = (grid, x, y);
                if (hatchOnly && hatch == null) continue;

                var rings = Rings(face);
                if (rings.Count == 0) continue;
                double height = flat ? outer[0][2] : outer.Average(point => point[2]);
                double? plane = flat ? Math.Round(height * FeetToMillimetres * 10) : null;
                surfaces.Add((height, face, new SiteSurface(rings, null,
                    Category: BuiltInCategory.OST_Walls, WallHatch: hatch, WallHatchOnly: hatchOnly, WallPlane: plane), 0));
                clippedFaces.Add(face);
            }
        }

        bool VisibleTopRail(Element rail) =>
            rail is { RootClassName: "TopRail", NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0,
                SerializedOwningElementId: > 0 and int ownerId }
            && hidden?.Contains(ownerId) != true
            && document.GetElement(ownerId) is { RootClassName: "BaseRailing", CategoryId: int ownerCategory,
                IsDiscovered: false, NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0 }
            && hiddenCategories?.Contains(ownerCategory) != true;

        List<List<(double X, double Y)>> CollectSkylights(int hostId)
        {
            var panes = new List<List<(double X, double Y)>>();
            foreach (var window in roofWindows[hostId])
            {
                var frameFaces = new List<GeoFace>();
                var windowPanes = new List<(GeoFace Face, List<(double X, double Y)> Ring)>();
                bool hasProjectedFrame = false;
                foreach (var face in window.Geometry!.Faces)
                {
                    if (!face.PlaneSurface || face.CurvedSurface
                        || face.OuterVertices is not { Count: >= 3 } vertices || !InRange(vertices, range.Bottom)) continue;
                    var material = document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1);
                    if (material?.SerializedMaterialTransparency == 0)
                    {
                        frameFaces.Add(face);
                        if (!face.ExcludedFromTopPlan && face.Normal is [_, _, > 1e-9]
                            && (face.InnerLoops is not { Count: > 0 } || face.InnerVertices is { Count: > 0 })
                            && (face.InnerVertices?.All(hole => hole.Count >= 3 && hole.All(Valid)) ?? true)
                            && Rings(face) is { Count: > 0 } frame)
                        {
                            surfaces.Add((vertices.Average(point => point[2]), face,
                                new SiteSurface(frame, null, Category: BuiltInCategory.OST_Windows), 0));
                            clippedFaces.Add(face);
                            hasProjectedFrame = true;
                        }
                    }
                    else if (material?.SerializedMaterialTransparency is > 0 and <= 1
                        && face.Normal is [_, _, > 0]
                        && face.InnerVertices is not { Count: > 0 } && face.InnerLoops is not { Count: > 0 }
                        && Project(vertices, true) is { } pane)
                        windowPanes.Add((face, pane));
                }
                foreach (var (face, ring) in windowPanes)
                {
                    opaquePanes.Add(face);
                    if (!hasProjectedFrame || face.ExcludedFromTopPlan)
                    {
                        panes.Add(ring);
                        continue;
                    }

                    // A placed pane can project over the roof beyond the opening. Use its own
                    // depth and the surrounding frame to determine the visible white fill.
                    surfaces.Add((face.OuterVertices!.Average(point => point[2]), face,
                        new SiteSurface([ring], null, Category: BuiltInCategory.OST_Windows, WindowPane: true), 0));
                    clippedFaces.Add(face);
                }
                if (frameFaces.Count > 0) addedCasters.Add(window.Id, frameFaces);
            }
            return panes;
        }

        static bool Valid(double[] point) => point.Length == 3 && point.All(double.IsFinite);
        bool InRange(List<double[]> vertices, double bottom) =>
            vertices.All(p => Valid(p) && p[2] >= bottom - 1e-9 && p[2] <= range.Cut + 1e-9);

        (double X, double Y) InView(double[] point) => basis == null
            ? (point[0] * FeetToMillimetres, point[1] * FeetToMillimetres)
            : ((point[0] * basis.Right[0] + point[1] * basis.Right[1]) * FeetToMillimetres,
                (point[0] * basis.Up[0] + point[1] * basis.Up[1]) * FeetToMillimetres);

        List<List<(double X, double Y)>> Rings(GeoFace face)
        {
            var outer = Project(face.OuterVertices!, true);
            if (outer == null) return [];
            var result = new List<List<(double X, double Y)>> { outer };
            foreach (var hole in face.InnerVertices ?? [])
                if (Project(hole, false) is { } ring) result.Add(ring);
            return result;
        }

        List<(double X, double Y)>? Project(List<double[]> vertices, bool exterior)
        {
            var ring = vertices.Select(InView).ToList();
            double area = PlanPrinter.SignedArea(ring);
            if (!double.IsFinite(area) || Math.Abs(area) < 1e-6) return null;
            if ((area > 0) != exterior) ring.Reverse();
            return ring;
        }
    }

    private static (GeoFace Face, Arc Outline)? CircularTop(Element element, int viewId, double bottom, double cut)
    {
        const double tolerance = 1e-7;
        if (element is { NativeIsSymbol: true } or { SerializedUnplacedOwnerId: > 0 }
            || element.OwnerViewId is > 0 && element.OwnerViewId != viewId || !element.RootClassIs("FamilyInstance")
            || element.Geometry is not { PlacedSymbolBox: false, PlacedSymbolClipped: false, UnresolvedSymbol: false } geometry
            || element.BoundingBox is not { Length: 6 } box || !box.All(double.IsFinite)
            || box[5] < bottom || box[5] > cut) return null;

        var halves = new List<Arc>();
        foreach (var face in geometry.Faces)
        {
            if (face is not { PlaneSurface: true, Normal: [_, _, > 0.999999],
                    OuterVertices: { Count: >= 3 } ring }
                || !ring.All(point => point.Length == 3 && Math.Abs(point[2] - box[5]) < tolerance)) continue;
            if (face.InnerLoops is { Count: > 0 } || face.InnerVertices is { Count: > 0 }
                || face.MeshArcs is not [var half] || !IsHalfDisk(ring, half)) return null;
            halves.Add(half);
        }

        if (halves is not [var first, var second] || Math.Abs(first.Radius - second.Radius) >= tolerance
            || !Near(first.Centre, second.Centre)) return null;
        double[] a = first.At(first.First), b = first.At(first.Last);
        double[] c = second.At(second.First), d = second.At(second.Last);
        if (!(Near(a, c) && Near(b, d) || Near(a, d) && Near(b, c))) return null;
        double[] firstMid = first.At((first.First + first.Last) / 2);
        double[] secondMid = second.At((second.First + second.Last) / 2);
        if (!Near(firstMid.Select((coordinate, axis) => (coordinate + secondMid[axis]) / 2).ToArray(), first.Centre))
            return null;

        // The polygon is for fill and occlusion; the PDF ink uses the saved circular outline.
        var top = new GeoFace
        {
            Normal = [0, 0, 1], PlaneSurface = true,
            OuterVertices = Enumerable.Range(0, 64).Select(index => first.At(index * Math.Tau / 64)).ToList(),
        };
        return (top, first);

        bool IsHalfDisk(List<double[]> ring, Arc half)
        {
            if (!(half.Radius > tolerance && double.IsFinite(half.Radius)
                    && Math.Abs(Math.Abs(half.Last - half.First) - Math.PI) < tolerance)
                || half.Centre is not [_, _, var z] || !half.Centre.All(double.IsFinite)
                || Math.Abs(z - box[5]) >= tolerance
                || half.X is not [var xx, var xy, var xz] || half.Y is not [var yx, var yy, var yz]
                || !(Math.Abs(xz) < tolerance && Math.Abs(yz) < tolerance
                    && Math.Abs(xx * xx + xy * xy - 1) < tolerance && Math.Abs(yx * yx + yy * yy - 1) < tolerance
                    && Math.Abs(xx * yx + xy * yy) < tolerance)
                || ring.Any(point => !point.All(double.IsFinite))
                || ArcRuns.FindArcRunsCurrent(ring, [half]).Count != 1) return false;

            double[] mid = half.At((half.First + half.Last) / 2);
            double ux = (mid[0] - half.Centre[0]) / half.Radius, uy = (mid[1] - half.Centre[1]) / half.Radius;
            // Some source half-disks subdivide their straight diameter with extra vertices.
            bool hasCurvedSide = false;
            foreach (var point in ring)
            {
                double dx = point[0] - half.Centre[0], dy = point[1] - half.Centre[1];
                double radial = Math.Sqrt(dx * dx + dy * dy), side = dx * ux + dy * uy;
                if (radial > half.Radius + tolerance || side < -tolerance
                    || side > tolerance && Math.Abs(radial - half.Radius) >= tolerance) return false;
                hasCurvedSide |= side > tolerance;
            }
            return hasCurvedSide;
        }

        static bool Near(double[] a, double[] b) => a.Zip(b).All(pair => Math.Abs(pair.First - pair.Second) < tolerance);
    }

    private static List<(DoorPlanSymbol Symbol, double[] Transform)> CollectSiteDoorSymbols(
        RvtDocument document, int viewId, ViewCropFrame? basis, (double Bottom, double Cut, double Top) range,
        IReadOnlySet<int>? hidden, IReadOnlySet<int>? hiddenCategories)
    {
        const int category = (int)BuiltInCategory.OST_Doors;
        var doors = new List<(DoorPlanSymbol, double[])>();
        if (hiddenCategories?.Contains(category) == true) return doors;
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != category || element.IsDiscovered || element.NativeIsSymbol == true
                || element.SerializedUnplacedOwnerId is > 0 || element.RootClassIs("FamilySymbol")
                || element.OwnerViewId is > 0 && element.OwnerViewId != viewId || hidden?.Contains(element.Id) == true
                || element.BoundingBox is not { Length: 6 } box || !box.All(double.IsFinite)
                || box[5] < range.Bottom || box[2] > range.Cut || box[2] > box[5]
                || element.OwnDoorPlanSymbols is not { } display) continue;

            var symbol = PlanPrinter.SelectDoorPlanSymbol(display.Symbols, display.Transform, range.Cut, box,
                allowProjection: true, detailLevel: PlanPrinter.ViewDetail(document, viewId));
            if (symbol == null) continue;
            var transform = display.Transform;
            if (basis != null)
            {
                transform = (double[])transform.Clone();
                for (int column = 0; column < 3; column++)
                    (transform[column], transform[column + 3]) =
                        Map(display.Transform[column], display.Transform[column + 3]);
                (transform[9], transform[10]) = Map(display.Transform[9], display.Transform[10]);

                (double X, double Y) Map(double x, double y) =>
                    (x * basis.Right[0] + y * basis.Right[1], x * basis.Up[0] + y * basis.Up[1]);
            }
            doors.Add((symbol, transform));
        }
        return doors;
    }

    internal static void DrawSurfaces(PdfPage page, RvtDocument document, SiteGraphics graphics, SiteContent site,
        double scale, double originX, double originY)
    {
        int printedScale = (int)Math.Round(scale);
        double roofPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Roofs, false,
            printedScale, out double width) ? width : 0.1;
        double roofHatchPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_RoofsSurfacePattern, false,
            printedScale, out width) ? width : roofPen;
        double stairPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Stairs, false,
            printedScale, out width) ? width : 0.1;
        double floorPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Floors, false,
            printedScale, out width) ? width : 0.1;
        double railPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_RailingTopRail, false,
            printedScale, out width) ? width : stairPen;
        double windowPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Windows, false,
            printedScale, out width) ? width : 0.1;
        if (graphics.DoorSymbols.Count > 0)
        {
            double doorPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Doors, false,
                printedScale, out width) ? width : 0.1;
            // Draw the symbols before the covering site surfaces, such as the roof over an entry.
            foreach (var (symbol, transform) in graphics.DoorSymbols)
                PlanPrinter.DrawDoorPlanSymbol(page, symbol, transform, scale,
                    x => originX + (x - site.MinX) / scale, y => originY + (y - site.MinY) / scale, null, doorPen);
        }

        double capPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_GenericModel, false,
            printedScale, out width) ? width : 0.1;
        double wallHatchPen = PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_WallsSurfacePattern, false,
            printedScale, out width) ? width : 0.1;
        const BuiltInCategory walls = BuiltInCategory.OST_Walls;
        const double edgeTolerance = 0.1;
        double wallPen = PenWidths.TryGetWidth(document, (int)walls, false, printedScale, out width) ? width : 0.1;
        var wallOutlines = graphics.Surfaces
            .Where(surface => surface.WallPlane.HasValue)
            .GroupBy(surface => surface.WallPlane!.Value)
            .ToDictionary(group => group.Key, group => ElevationPrinter.OutlineJoinedRings(
                group.SelectMany(surface => surface.Rings).ToList(), (int)walls, coverOppositeEdges: true).ToList());
        var drawnEdges = graphics.Surfaces.Any(surface => surface.Category == walls && !surface.WallHatchOnly)
            ? graphics.Surfaces.Where(surface => surface.Category != walls && surface.Circle == null)
                .SelectMany(VisibleSurfaceEdges).ToList()
            : [];
        foreach (var surface in graphics.Surfaces)
        {
            if (surface.Visible is { Count: 0 }) continue;
            double pen = surface.Category switch
            {
                BuiltInCategory.OST_Stairs => stairPen,
                BuiltInCategory.OST_Floors => floorPen,
                BuiltInCategory.OST_GenericModel => capPen,
                BuiltInCategory.OST_Windows => windowPen,
                _ => roofPen,
            };
            var projected = surface.Rings.Select(OnPage).ToList();
            if (surface.Visible is { } visible) page.BeginPolygonClip(visible.Select(OnPage), evenOdd: false);
            // Below-range projections retain the ground and its shadow behind the outline.
            if (!surface.OutlineOnly && !surface.WallHatchOnly)
            {
                page.FillPolygonUnion(projected, 1);
                if (surface.Shadows is { Count: > 0 } shadows)
                {
                    page.BeginPolygonClip(projected);
                    page.FillPolygonUnion(shadows.Select(OnPage), graphics.ShadowGray);
                    page.EndClip();
                }
            }
            if (surface.WallHatch is { } hatch)
            {
                // Drafting patterns use paper lengths and follow the paper axes even on a rotated site plan.
                var (x, y) = PagePoint((hatch.X, hatch.Y));
                page.FillWithParallelLines(projected, hatch.Grid.Offset * FeetToMillimetres, hatch.Grid.Angle,
                    x + hatch.Grid.OriginX * FeetToMillimetres, y + hatch.Grid.OriginY * FeetToMillimetres, wallHatchPen);
            }
            if (surface.Grid is { } grid)
                page.FillWithClippedParallelLines(projected, grid.Spacing / scale, grid.Angle,
                    originX + (grid.X - site.MinX) / scale, originY + (grid.Y - site.MinY) / scale,
                    roofHatchPen, surface.RoofPatternColor);
            if (surface.Glazing is { Count: > 0 } glazing)
            {
                // The hidden-line pane covers the view through the opening. Keep the roof and its
                // pattern above panes that project beyond the opening's perimeter.
                page.BeginPolygonClip(projected.Skip(1));
                page.FillPolygonUnion(glazing.Select(OnPage), 1);
                page.EndClip();
            }
            if (surface.Circle is { } circle)
            {
                var (x, y) = PagePoint((circle.X,circle.Y));
                page.DrawArc(x, y, circle.Radius / scale, 0, 360, pen);
            }
            else if (surface.Category == walls)
            {
                if (!surface.WallHatchOnly) DrawWallOutline(surface);
            }
            else if (surface.RailId == 0 && !surface.WindowPane)
            {
                if (surface.OmittedRoofEdges is { } omitted)
                    DrawOpenOutline(projected[0], omitted, pen);
                else
                    page.DrawPolyline(projected[0], pen, true);
                foreach (var ring in projected.Skip(1)) page.DrawPolyline(ring, pen, true);
            }
            if (surface.Visible != null) page.EndClip();
        }
        foreach (var rail in graphics.Surfaces.Where(surface => surface.RailId > 0).GroupBy(surface => surface.RailId))
        {
            var visible = rail.SelectMany(surface => surface.Visible ?? surface.Rings).ToList();
            if (visible.Count == 0) continue;
            bool clipped = rail.Any(surface => surface.Visible != null);
            if (clipped) page.BeginPolygonClip(visible.Select(OnPage), evenOdd: false);
            var outlines = ElevationPrinter.OutlineJoinedRings(rail.SelectMany(surface => surface.Rings).ToList(),
                (int)BuiltInCategory.OST_RailingTopRail);
            foreach (var edge in outlines)
            {
                var (x1, y1) = PagePoint((edge.X1, edge.Y1));
                var (x2, y2) = PagePoint((edge.X2, edge.Y2));
                page.DrawLine(x1, y1, x2, y2, railPen);
            }
            if (clipped) page.EndClip();
        }

        void DrawWallOutline(SiteSurface wall)
        {
            var exposed = VisibleSurfaceEdges(wall);
            if (wall.WallPlane is double plane)
                exposed = exposed.SelectMany(edge => wallOutlines[plane].Select(outline =>
                    ElevationPrinter.CommonCollinearSpan(edge, outline, edgeTolerance)).OfType<ElevationPrinter.CollectedEdge>());
            foreach (var edge in exposed)
                foreach (var span in ElevationPrinter.UncoveredCollinearSpans(edge, drawnEdges, edgeTolerance))
                {
                    var (x1, y1) = PagePoint((span.X1, span.Y1));
                    var (x2, y2) = PagePoint((span.X2, span.Y2));
                    page.DrawLine(x1, y1, x2, y2, wallPen);
                    drawnEdges.Add(span);
                }
        }

        static IEnumerable<ElevationPrinter.CollectedEdge> VisibleSurfaceEdges(SiteSurface surface)
        {
            var original = RingEdges(surface.Rings, surface.Category).ToList();
            if (surface.Visible == null) return original;
            var visible = RingEdges(surface.Visible, surface.Category).ToList();
            // Keep the source edges that bound visible facets and leave occlusion boundaries unstroked.
            return original.SelectMany(edge =>
            {
                var covered = ElevationPrinter.UncoveredCollinearSpans(edge, visible, edgeTolerance).ToList();
                return ElevationPrinter.UncoveredCollinearSpans(edge, covered, edgeTolerance);
            });
        }

        static IEnumerable<ElevationPrinter.CollectedEdge> RingEdges(
            IReadOnlyList<List<(double X, double Y)>> rings, BuiltInCategory category)
        {
            foreach (var ring in rings)
                for (int i = 0; i < ring.Count; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % ring.Count];
                    yield return new(a.X, a.Y, b.X, b.Y, 0, 0, -1, -1, 0, 0, 0, 0, false, (int)category);
                }
        }

        void DrawOpenOutline(List<(double X, double Y)> ring, IReadOnlySet<int> omitted, double pen)
        {
            int start = (omitted.Min() + 1) % ring.Count;
            var run = new List<(double X, double Y)> { ring[start] };
            for (int offset = 0; offset < ring.Count; offset++)
            {
                int edge = (start + offset) % ring.Count;
                var next = ring[(edge + 1) % ring.Count];
                if (omitted.Contains(edge))
                {
                    page.DrawPolyline(run, pen);
                    run.Clear();
                }
                run.Add(next);
            }
        }

        List<(double X, double Y)> OnPage(List<(double X, double Y)> ring) => ring.Select(PagePoint).ToList();
        (double X, double Y) PagePoint((double X, double Y) point) =>
            (originX + (point.X - site.MinX) / scale, originY + (point.Y - site.MinY) / scale);
    }
}
