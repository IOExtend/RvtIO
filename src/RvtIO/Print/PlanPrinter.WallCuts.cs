using RvtIO.Model;
using RvtIO.BuiltIns;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record WallCut(int TypeId, List<List<(double X, double Y)>> Rings,
        (double X, double Y)? Exterior)
    {
        internal List<(double X, double Y)>? ProjectedTop { get; init; }
    }

    private static readonly double[] WallCutNormal = [0, 0, 1], WallCutRight = [1, 0, 0], WallCutUp = [0, 1, 0];

    private static List<(int CategoryId, bool IsCut, List<(double X, double Y)> Ring)> CollectCurtainProfiles(
        RvtDocument document, int viewId, double cutHeight, double? bottom,
        List<(int Id, double X1, double Y1, double X2, double Y2, double Width)> walls,
        out HashSet<int>? resolvedWalls)
    {
        var result = new List<(int CategoryId, bool IsCut, List<(double X, double Y)> Ring)>();
        var drawnPanels = new HashSet<int>();
        var cutRingsByHost = new Dictionary<int, List<List<(double X, double Y)>>>();
        var hiddenElements = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        double[] origin = [0, 0, cutHeight * FeetToMillimetres];
        double[] horizontal = [1, 0, 0], vertical = [0, 1, 0], direction = [0, 0, 1];
        foreach (var part in document.Elements)
        {
            if (part.CategoryId is not ((int)BuiltInCategory.OST_CurtainWallPanels or (int)BuiltInCategory.OST_CurtainWallMullions)
                || part.IsDiscovered || part.NativeIsSymbol == true || part.SerializedUnplacedOwnerId is > 0
                || part.SerializedHostId is not > 0
                || part.BoundingBox is not { Length: 6 } bounds || !(bounds[2] < cutHeight)
                || (bounds[5] <= cutHeight
                    && (part.CategoryId != (int)BuiltInCategory.OST_CurtainWallMullions || !(bounds[5] > bottom)))
                || hiddenCategories?.Contains(part.CategoryId.Value) == true
                || hiddenElements?.Contains(part.Id) == true || hiddenElements?.Contains(part.SerializedHostId.Value) == true
                || part.Geometry is not { BrepSolids: [var solid] } geometry
                || solid.FaceIndices.Count != geometry.Faces.Count
                || !(solid.IsClosed || EdgesPaired(geometry.Faces))
                || geometry.Faces.Any(face => face.CurvedSurface || face.InnerLoops is { Count: > 0 }
                    || face.InnerVertices is { Count: > 0 } || face.OuterVertices is not { Count: >= 3 } vertices
                    || vertices.Any(p => p.Length != 3 || !p.All(double.IsFinite))))
                continue;

            if (cutHeight < bounds[5])
            {
                foreach (var ring in ElevationPrinter.ClosedSectionRings(geometry.Faces, origin, direction,
                    horizontal, vertical, requireClosed: true))
                {
                    result.Add((part.CategoryId.Value, true, ring));
                    int hostId = part.SerializedHostId.Value;
                    if (!cutRingsByHost.TryGetValue(hostId, out var rings))
                        cutRingsByHost[hostId] = rings = [];
                    rings.Add(ring);
                    if (part.CategoryId == (int)BuiltInCategory.OST_CurtainWallPanels)
                        drawnPanels.Add(part.Id);
                }
            }
            else
            {
                // A mullion below the cut projects its saved horizontal top faces. A profile with a groove for the
                // glass has one on each side of it.
                foreach (var top in geometry.Faces.Where(face => face.PlaneSurface && !face.ExcludedFromTopPlan
                    && face.Normal is [_, _, > 0] && face.OuterVertices!.All(p => Math.Abs(p[2] - bounds[5]) < 1e-7)))
                    result.Add((part.CategoryId.Value, false, top.OuterVertices!.Select(InPlan).ToList()));
            }
        }
        resolvedWalls = null;
        var allCutRings = cutRingsByHost.Values.SelectMany(rings => rings).ToList();
        Dictionary<int, (HashSet<int> Panels, List<Element> Doors)>? hosted = null;
        foreach (var wall in walls)
            if (document.GetElement(wall.Id) is { } host
                && PanelOrder(host) is { } order
                && ElevationPrinter.ResolveCurtainPanels(document, host, order) is { } curtain
                && curtain.Panels.Any(panel => drawnPanels.Contains(panel.Id))
                && curtain.Panels.All(HasPlanRepresentation)
                && (curtain.Complete || order.All(id => curtain.Panels.Any(panel => panel.Id == id)
                        || IsCurtainPanelWithoutBounds(document, wall.Id, id))
                    && CoversCurtainWallCut(wall, allCutRings,
                        HostedOn(wall.Id).Doors.Where(HasPlanRepresentation).Select(door => door.BoundingBox),
                        Reach(host))))
                (resolvedWalls ??= []).Add(wall.Id);

        return result;

        // A curtain wall states no width of its own, and the stand-in width it is listed with says nothing about how
        // far its panels stand off its line or how far short of its ends its grid stops. The file does: the parts it
        // hosts are its own, and the grid stops short of a wall it runs into.
        (List<List<(double X, double Y)>> Own, double Start, double End) Reach(Element host) => WidthOf(host) != null
            ? ([], 0, 0)
            : (cutRingsByHost.GetValueOrDefault(host.Id) ?? [], EndSlack(host, 0), EndSlack(host, 1));

        // The thickness of the widest wall met at that end of the location line.
        double EndSlack(Element host, int end) => host.SerializedWallEndJoins?
            .Where(join => join.End == end && join.JoinType == 0 && join.ElementId != host.Id)
            .Max(join => document.GetElement(join.ElementId) is { } partner ? WidthOf(partner) : null) ?? 0;

        // The stored grid order of a curtain wall. A wall root the reader does not decode to its end has none: the
        // panels the file hosts on the wall are then its panels (they equal the stored order wherever both exist).
        int[]? PanelOrder(Element host)
        {
            if (host.SerializedCurtainPanelOrder is { Length: > 0 } stored) return stored;
            if (host.CategoryId != (int)BuiltInCategory.OST_Walls
                || document.GetElement(host.TypeId)?.RootClassIs("NewCurtainWallType") != true) return null;
            return HostedOn(host.Id).Panels is { Count: > 0 } panels ? [.. panels] : null;
        }

        // The panels and the doors the file hosts on a wall.
        (HashSet<int> Panels, List<Element> Doors) HostedOn(int hostId)
        {
            if (hosted == null)
            {
                hosted = [];
                foreach (var part in document.Elements)
                    if (part.CategoryId is (int)BuiltInCategory.OST_CurtainWallPanels or (int)BuiltInCategory.OST_Doors
                        && part.SerializedHostId is > 0)
                    {
                        if (!hosted.TryGetValue(part.SerializedHostId.Value, out var group))
                            hosted[part.SerializedHostId.Value] = group = ([], []);
                        if (part.CategoryId == (int)BuiltInCategory.OST_Doors) group.Doors.Add(part);
                        else group.Panels.Add(part.Id);
                    }
            }
            return hosted.TryGetValue(hostId, out var found) ? found : ([], []);
        }

        bool HasPlanRepresentation(Element panel) =>
            drawnPanels.Contains(panel.Id) || hiddenElements?.Contains(panel.Id) == true
            || panel.CategoryId is int category && hiddenCategories?.Contains(category) == true
            || panel.BoundingBox is { Length: 6 } bounds && (bounds[2] >= cutHeight || bounds[5] <= cutHeight)
            || panel is { CategoryId: (int)BuiltInCategory.OST_Doors, OwnDoorPlanSymbols: { } door }
                && SelectDoorPlanSymbol(door.Symbols, door.Transform, cutHeight, panel.BoundingBox,
                    detailLevel: ViewDetail(document, viewId)) != null;
    }

    // The reader flags a solid closed only when its face corners agree bit for bit; a pane whose faces meet to within
    // a micron of a foot in every edge, each edge shared by exactly two faces in opposite directions, is as closed.
    private static bool EdgesPaired(IReadOnlyList<GeoFace> faces)
    {
        const double resolution = 1e-6;
        static (long, long, long) Key(double[] p) => ((long)Math.Round(p[0] / resolution),
            (long)Math.Round(p[1] / resolution), (long)Math.Round(p[2] / resolution));
        var uses = new Dictionary<((long, long, long), (long, long, long)), (int Count, int Direction)>();
        foreach (var face in faces)
        {
            if (face.OuterVertices is not { Count: >= 3 } ring || face.InnerVertices is { Count: > 0 }
                || ring.Any(p => p.Length != 3 || !p.All(double.IsFinite))) return false;
            for (int index = 0; index < ring.Count; index++)
            {
                var a = Key(ring[index]);
                var b = Key(ring[(index + 1) % ring.Count]);
                if (a == b) return false;
                var edge = a.CompareTo(b) < 0 ? (a, b) : (b, a);
                uses.TryGetValue(edge, out var use);
                uses[edge] = (use.Count + 1, use.Direction + (a.CompareTo(b) < 0 ? 1 : -1));
            }
        }
        return uses.Count > 0 && uses.Values.All(use => use is { Count: 2, Direction: 0 });
    }

    // Revit retains a panel instance in a cell too narrow for glass between the cut mullions, and in a cell a door fills.
    private static bool IsCurtainPanelWithoutBounds(RvtDocument document, int hostId, int id) =>
        document.GetElement(id) is
        {
            CategoryId: (int)BuiltInCategory.OST_CurtainWallPanels, SerializedHostId: int owner,
            IsDiscovered: false, NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0,
            BoundingBox: null, Geometry: { Faces.Count: 0, StoredNodeSummary: (0, 0) }
        } && owner == hostId;

    // Only use the remaining sections where the cuts, and the doors the wall hosts, cover the host's length, apart from
    // the span of one wall thickness at each end, its own or that of the wall run into, where the wall joins the next
    // one and its body or corner post covers the plan.
    private static bool CoversCurtainWallCut(
        (int Id, double X1, double Y1, double X2, double Y2, double Width) wall,
        List<List<(double X, double Y)>> rings, IEnumerable<double[]?> doorBounds,
        (List<List<(double X, double Y)>> Own, double Start, double End) reach)
    {
        const double endpointResolution = 0.1;
        double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0) || !double.IsFinite(length)) return false;
        double ux = dx / length, uy = dy / length;
        double Along((double X, double Y) p) => (p.X - wall.X1) * ux + (p.Y - wall.Y1) * uy;
        double Across((double X, double Y) p) => (p.X - wall.X1) * uy - (p.Y - wall.Y1) * ux;
        // A corner post is wider than a thin host and sticks out of it on both sides: the centre of the cut
        // decides whether it belongs to the host.
        bool WithinWall(List<(double X, double Y)> ring) =>
            Math.Abs((ring.Min(Across) + ring.Max(Across)) / 2) <= wall.Width / 2 + endpointResolution;

        // A door the file hosts on the wall stands in a cell of the grid: its own plan symbol covers that span.
        var doorSpans = doorBounds.OfType<double[]>().Where(bounds => bounds.Length == 6).Select(bounds =>
        {
            var corners = new (double X, double Y)[]
            {
                (bounds[0] * FeetToMillimetres, bounds[1] * FeetToMillimetres),
                (bounds[3] * FeetToMillimetres, bounds[1] * FeetToMillimetres),
                (bounds[3] * FeetToMillimetres, bounds[4] * FeetToMillimetres),
                (bounds[0] * FeetToMillimetres, bounds[4] * FeetToMillimetres),
            };
            return (From: corners.Min(Along), To: corners.Max(Along));
        });

        double coveredThrough = Math.Max(wall.Width, reach.Start);
        foreach (var (from, to) in reach.Own.Concat(rings.Where(WithinWall))
            .Select(ring => (From: ring.Min(Along), To: ring.Max(Along))).Concat(doorSpans).OrderBy(span => span.From))
        {
            if (from > coveredThrough + endpointResolution) break;
            coveredThrough = Math.Max(coveredThrough, to);
        }
        return coveredThrough >= length - Math.Max(wall.Width, reach.End) - endpointResolution;
    }

    internal static Dictionary<int, List<(double X, double Y)>> CollectProjectedWallTops(
        RvtDocument document, IEnumerable<int> wallIds, Dictionary<int, List<(double From, double To)>> gaps,
        double bottom, double cutHeight)
    {
        var result = new Dictionary<int, List<(double X, double Y)>>();
        foreach (int id in wallIds)
        {
            if (gaps.TryGetValue(id, out var openings) && openings.Count > 0) continue;
            if (document.GetElement(id) is not { BoundingBox: { Length: 6 } bounds, Geometry: { Faces.Count: > 0 } geometry }
                || !(bounds[2] < bounds[5] && bounds[5] >= bottom && bounds[5] < cutHeight)
                || geometry.Faces.Any(face => face.CurvedSurface || !UsableWallRing(face.OuterVertices))) continue;

            var tops = geometry.Faces.Where(face => face.PlaneSurface && !face.ExcludedFromTopPlan
                && face.InnerLoops is not { Count: > 0 } && face.InnerVertices is not { Count: > 0 }
                && face.Normal is [_, _, > 0] && face.OuterVertices!.All(p => Math.Abs(p[2] - bounds[5]) < 1e-7))
                .Take(2).ToArray();
            if (tops is [{ OuterVertices: { } top }] && TopMaskCoversBody(top, geometry))
                result.Add(id, top.Select(InPlan).ToList());
        }
        return result;
    }

    internal sealed record OtherLevelWallTop(List<(double X, double Y)> Ring,
        List<List<List<(double X, double Y)>>> Covers);
    internal sealed record OtherLevelWallProjection(List<OtherLevelWallTop> Tops,
        List<ElevationPrinter.CollectedEdge> WallEdges, List<ElevationPrinter.CollectedEdge> FloorJoints);

    private static OtherLevelWallProjection? ProjectOtherLevelWalls(RvtDocument document,
        int levelId, double bottom, double cut, Func<Element, bool> isHidden, bool beamsCover)
    {
        const int category = (int)BuiltInCategory.OST_Walls;
        var walls = document.Elements.Where(wall => wall is { CategoryId: category, IsDiscovered: false,
                NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0, Geometry.UnresolvedSymbol: false }
            && LevelOf(wall) is int wallLevel && wallLevel != levelId && !isHidden(wall));
        var tops = CollectProjectedWallTops(document, walls.Select(wall => wall.Id), [], bottom, cut);
        if (tops.Count == 0) return null;

        const double heightTolerance = 1e-8;
        var floors = CollectFramingFloorCovers(document, isHidden, bottom, cut);
        var beams = beamsCover ? CollectFramingFloorCovers(document,
            element => isHidden(element) || !IsPlacedBody(element), bottom, cut, BuiltInCategory.OST_StructuralFraming,
            sloped: true) : [];
        var projectedTops = new List<OtherLevelWallTop>();
        var wallEdges = new List<ElevationPrinter.CollectedEdge>();
        var joints = new List<ElevationPrinter.CollectedEdge>();
        foreach (var (id, top) in tops)
        {
            double height = document.GetElement(id)!.BoundingBox![5];
            var covers = floors.Concat(beams).Where(cover => cover.Height > height + heightTolerance)
                .Select(cover => cover.Rings).ToList();
            var openings = covers.Where(rings => rings.Count > 1).ToDictionary(rings => rings[0], rings => rings.Skip(1).ToList());
            var outline = ElevationPrinter.OutlineJoinedRings([top], category);
            // Higher floors cover both fill and outline. A coplanar floor keeps the outline and takes over the shared fill.
            var exposed = ElevationPrinter.VisibleTerrainEdges(outline, covers.Select(rings => rings[0]), [], openings: openings);
            wallEdges.AddRange(exposed);
            var coplanar = floors.Where(floor => Math.Abs(floor.Height - height) <= heightTolerance).ToList();
            projectedTops.Add(new(top, covers.Concat(coplanar.Select(floor => floor.Rings))
                .Concat(beams.Where(beam => Math.Abs(beam.Height - height) <= heightTolerance).Select(beam => beam.Rings))
                .ToList()));
            foreach (var floor in coplanar)
            {
                var borders = floor.Rings.SelectMany(ring =>
                    ElevationPrinter.OutlineJoinedRings([ring], (int)BuiltInCategory.OST_Floors));
                var insideTop = ElevationPrinter.VisibleTerrainEdges(borders, [top], [], coverBoundary: false, keepCovered: true);
                joints.AddRange(ElevationPrinter.VisibleTerrainEdges(insideTop, covers.Select(rings => rings[0]), [], openings: openings));
            }
        }
        return new(projectedTops, wallEdges, joints.DistinctBy(edge =>
            ElevationPrinter.ProjectedEdgeKey(edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList());
    }

    private static List<WallCut> CollectOtherLevelWallCuts(
        RvtDocument document, int levelId, double cutHeight, Func<Element, bool> isHidden)
    {
        var cuts = new List<WallCut>();
        double[] origin = [0, 0, cutHeight * FeetToMillimetres];
        foreach (var wall in document.Elements)
        {
            if (wall is not { CategoryId: (int)BuiltInCategory.OST_Walls, IsDiscovered: false,
                    NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0, Geometry.UnresolvedSymbol: false,
                    BoundingBox: { Length: 6 } bounds }
                || !(bounds[2] < cutHeight && cutHeight < bounds[5])
                || LevelOf(wall) is not int wallLevel || wallLevel == levelId || isHidden(wall)
                || document.GetElement(wall.TypeId)?.RootClassIs("NewCurtainWallType") == true) continue;

            // The section of the saved body already accounts for openings at this plan's cut height.
            if (ReadWallCut(wall, origin) is { } cut && !ElevationPrinter.HasNestedSectionRings(cut.Rings))
                cuts.Add(cut);
        }
        return cuts;
    }

    private static Dictionary<int, WallCut> CollectWallCuts(RvtDocument document, int viewId, PlanContent content)
    {
        var result = new Dictionary<int, WallCut>();
        if (PlanCutHeight(document, viewId) is not double cutHeight) return result;
        bool architectural = document.GetElement(viewId)?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 1;
        double[] origin = [0, 0, cutHeight * FeetToMillimetres];
        foreach (var wall in content.Walls)
        {
            var element = document.GetElement(wall.Id);
            if (content.ResolvedCurtainWalls?.Contains(wall.Id) != true
                && ReadWallCut(element, origin) is { } cut
                && PreserveWallOpenings(wall, cut.Rings, content.Gaps.GetValueOrDefault(wall.Id)))
            {
                if (architectural && cut.Rings.Count == 1
                    && content.Gaps.GetValueOrDefault(wall.Id) is not { Count: > 0 }
                    && element is { Geometry: { } geometry } && LevelOf(element) is int level
                    && GetPlanRange(document, level, viewId) is { } range)
                    cut = cut with { ProjectedTop = ProjectSlopingWallTop(geometry, range.Bottom, cutHeight) };
                result[wall.Id] = cut;
            }
        }
        return result;
    }

    private static List<(double X, double Y)>? ProjectSlopingWallTop(GeometryData geometry, double bottom, double cut)
    {
        if (geometry.Faces.Any(face => face.InnerVertices is { Count: > 0 } || face.InnerLoops is { Count: > 0 }))
            return null;
        var tops = geometry.Faces.Where(face => face is
            { PlaneSurface: true, ExcludedFromTopPlan: false, Normal: [_, _, > 1e-8] }).Take(2).ToArray();
        if (tops is not [{ OuterVertices: { } ring, Normal: { } normal }]
            || ring.Min(point => point[2]) < bottom
            || !ring.Any(point => point[2] < cut - 1e-8) || !ring.Any(point => point[2] > cut + 1e-8)
            || !TopMaskCoversBody(ring, geometry, normal)) return null;

        var projected = ElevationPrinter.ClipBehind(ring, [0, 0, cut], [0, 0, -1]).Select(InPlan).ToList();
        if (SignedArea(projected) < 0) projected.Reverse();
        return projected.Count >= 3 ? projected : null;
    }

    private static WallCut? ReadWallCut(Element? wall, double[] origin)
    {
        if (!double.IsFinite(origin[2])
            || wall is not { TypeId: > 0, Geometry: { Faces.Count: > 0 } geometry }
            || geometry.Faces.Any(face => face.CurvedSurface || !UsableWallRing(face.OuterVertices)
                || (face.InnerLoops?.Count ?? 0) > (face.InnerVertices?.Count ?? 0)
                || (face.InnerVertices is { Count: > 0 } holes && (!face.PlaneSurface || holes.Any(hole => !UsableWallRing(hole))))))
            return null;

        var rings = ElevationPrinter.ClosedSectionRings(geometry.Faces, origin, WallCutNormal, WallCutRight, WallCutUp,
            requireClosed: true, includeFaceOpenings: true).ToList();
        if (rings.Count == 0) return null;
        foreach (var ring in rings)
            if (SignedArea(ring) < 0) ring.Reverse();
        (double X, double Y)? exterior = null;
        if (wall.Location is { CurveType: "Line", Direction: [var dx, var dy, var dz] }
            && wall.SerializedWallFlipped is bool flipped && Math.Abs(dz) < 1e-6
            && Math.Abs(dx * dx + dy * dy - 1) < 1e-6)
            exterior = flipped ? (dy, -dx) : (-dy, dx);
        return new(wall.TypeId, rings, exterior);
    }

    private static bool UsableWallRing(IReadOnlyList<double[]>? ring) =>
        ring is { Count: >= 3 } && ring.All(point => point.Length == 3 && point.All(double.IsFinite));

    private static bool PreserveWallOpenings((int Id, double X1, double Y1, double X2, double Y2, double Width) wall,
        List<List<(double X, double Y)>> rings, List<(double From, double To)>? gaps)
    {
        if (rings.Count == 1 && gaps is not { Count: > 0 }) return true;
        double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0) || !double.IsFinite(length)) return false;
        double Along((double X, double Y) point) => ((point.X - wall.X1) * dx + (point.Y - wall.Y1) * dy) / length;
        // The plan draws its saved hosted openings even when the model cut passes below a sash.
        const double endpointResolution = 0.1; // Same model millimetre resolution as ClosedSectionRings.
        double coveredThrough = double.NegativeInfinity;
        foreach (var (from, to) in rings.Select(ring => (From: ring.Min(Along), To: ring.Max(Along))).OrderBy(span => span.From))
        {
            if (coveredThrough - from > endpointResolution
                || gaps?.Any(gap => Math.Min(gap.To, to) - Math.Max(gap.From, from) > endpointResolution) == true)
                return false;
            coveredThrough = Math.Max(coveredThrough, to);
        }
        return true;
    }

    private static void DrawWallCuts(PdfPage page, RvtDocument document, IEnumerable<WallCut> cuts,
        Func<double, double> toX, Func<double, double> toY, double width,
        (double X0, double Y0, double X1, double Y1)? clip, PdfColor? ink, bool drawCutPatterns,
        bool drawLayerBoundaries, bool drawLayerPatterns, bool halftoneCutPatterns)
    {
        foreach (var ring in cuts.SelectMany(cut => cut.Rings))
        {
            var fill = clip is { } frame
                ? ElevationPrinter.ClipToWindow(ring, frame.X0, frame.X1, frame.Y0, frame.Y1) : ring;
            if (fill.Count >= 3)
                page.DrawPolyline(fill.Select(p => (toX(p.X), toY(p.Y))).ToList(), 0, true, 1);
        }
        foreach (var sameType in cuts.GroupBy(cut => cut.TypeId))
        {
            var rings = sameType.SelectMany(cut => cut.Rings).ToList();
            if (drawCutPatterns
                && document.GetElement(sameType.Key)?.SerializedHostTypeLayers is [{ RawMaterialId: > 0 } layer]
                && document.RawData.MaterialPatterns?.GetValueOrDefault(layer.RawMaterialId) is { CutPatternId: > 0 } material
                && document.RawData.MaterialCutPatternColors?.TryGetValue(layer.RawMaterialId, out int rgb) == true)
                DrawPlanDraftingHatch(page, document, material.CutPatternId, rgb, rings, toX, toY, clip, halftone: halftoneCutPatterns);
            if (drawLayerBoundaries)
                foreach (var cut in sameType)
                    DrawWallLayers(page, document, cut, toX, toY, clip, ink, drawLayerPatterns);
            foreach (var edge in ElevationPrinter.OutlineJoinedRings(rings, (int)BuiltInCategory.OST_Walls,
                coverOppositeEdges: true))
            {
                double x0 = edge.X1, y0 = edge.Y1, x1 = edge.X2, y1 = edge.Y2;
                if (clip is { } frame && !ElevationPrinter.ClipSegment(x0, y0, x1, y1, frame.X0, frame.Y0,
                    frame.X1, frame.Y1, out x0, out y0, out x1, out y1)) continue;
                if (ink is PdfColor color) page.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), width, color);
                else page.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), width);
            }
        }
    }

    private static void DrawWallLayers(PdfPage page, RvtDocument document, WallCut cut,
        Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip, PdfColor? ink, bool drawPatterns)
    {
        if (cut.Exterior is not { } normal
            || document.GetElement(cut.TypeId)?.SerializedHostTypeLayers is not { Length: > 1 } layers
            || ElevationPrinter.HasNestedSectionRings(cut.Rings)) return;

        var widths = layers.Select(layer => BitConverter.Int64BitsToDouble(layer.LayerWidthBits)
            * FeetToMillimetres).ToArray();
        if (widths.Any(width => !(width is >= 0 and < 10000)) || widths.Count(width => width > 0) < 2) return;

        var localRings = cut.Rings.Select(ring => ring.Select(p =>
            (X: p.X * normal.X + p.Y * normal.Y, Y: p.Y * normal.X - p.X * normal.Y)).ToList()).ToList();
        double interior = localRings.Min(ring => ring.Min(p => p.X));
        double exterior = localRings.Max(ring => ring.Max(p => p.X));
        if (Math.Abs(exterior - interior - widths.Sum()) > 0.1) return;

        double pen = PenWidths.TryAnnotationWidth(document, 1, out double width) ? width : 0.1;
        double high = exterior;
        for (int i = 0; i < widths.Length; i++)
        {
            if (widths[i] == 0) continue;
            double low = high - widths[i];
            int materialId = layers[i].RawMaterialId;
            if (drawPatterns && document.RawData.MaterialPatterns?.GetValueOrDefault(materialId) is { CutPatternId: > 0 } material)
            {
                int rgb = document.RawData.MaterialCutPatternColors?.GetValueOrDefault(materialId) ?? 0;
                var bands = localRings.Select(ring => ElevationPrinter.ClipToWindow(ring, low, high,
                        double.NegativeInfinity, double.PositiveInfinity))
                    .Where(band => band.Count >= 3)
                    .Select(band => band.Select(p => ToPlan(p.X, p.Y)).ToList());
                DrawPlanDraftingHatch(page, document, material.CutPatternId, rgb, bands, toX, toY, clip);
            }
            if (low > interior + 0.1)
            {
                foreach (var ring in localRings)
                foreach (var (a, b) in ElevationPrinter.CutChords(
                    ring.Select(p => new[] { p.X, p.Y, 0d }).ToList(), [low, 0, 0], [1, 0, 0]))
                {
                    var (x0, y0) = ToPlan(low, a[1]);
                    var (x1, y1) = ToPlan(low, b[1]);
                    if (clip is { } frame && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                        frame.X0, frame.Y0, frame.X1, frame.Y1, out x0, out y0, out x1, out y1)) continue;
                    if (ink is PdfColor color) page.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), pen, color);
                    else page.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), pen);
                }
            }
            high = low;
        }

        (double X, double Y) ToPlan(double across, double along) =>
            (across * normal.X - along * normal.Y, across * normal.Y + along * normal.X);
    }
}
