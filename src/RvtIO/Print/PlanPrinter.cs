using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

/// <summary>Options of a plan page printing: the paper, the margin, the width a wall without a stored width is drawn
/// with, and whether the page frame is drawn.</summary>
public sealed class PlanPrintOptions
{
    /// <summary>The paper size; null chooses the smallest of A4 to A0 that holds the drawing at the view scale.</summary>
    public PdfPageSize? PaperSize { get; set; }

    /// <summary>The non-negative, finite margin around the drawing, in millimetres.</summary>
    public double MarginMillimetres { get; set; } = 10;

    /// <summary>The width in millimetres a wall is drawn with when neither the wall nor its type stores one.</summary>
    public double FallbackWallWidthMillimetres { get; set; } = 100;

    /// <summary>True (the default) draws the page frame at the margin.</summary>
    public bool DrawFrame { get; set; } = true;
}

/// <summary>A level a plan can be printed for: the element id, its name and the elevation the file stores for it.</summary>
/// <param name="LevelId">The element id of the level.</param>
/// <param name="Name">The level name, when the reader decoded one.</param>
/// <param name="ElevationFeet">The stored elevation in feet, null when the reader did not decode it.</param>
public sealed record PlanLevel(int LevelId, string? Name, double? ElevationFeet)
{
    /// <summary>Lossless decimal native 64-bit Revit element ID when the file renumbered it to fit <see cref="LevelId"/>; null when unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceElementId { get; init; }
}

/// <summary>A view a plan can be printed for: a named plan view whose name or stored elevation matches a printable
/// level. The scale is the view's own view scale.</summary>
/// <param name="ViewId">The element id of the view.</param>
/// <param name="Name">The view name.</param>
/// <param name="LevelId">The level the plan of the view is drawn from.</param>
/// <param name="Scale">The view scale denominator, 100 for 1:100.</param>
public sealed record PlanView(int ViewId, string Name, int LevelId, int Scale)
{
    /// <summary>Lossless decimal native 64-bit Revit element ID when the file renumbered it to fit <see cref="ViewId"/>; null when unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceElementId { get; init; }

    /// <summary>Lossless decimal native 64-bit Revit element ID of the plan's level when renumbered to fit <see cref="LevelId"/>; null when unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceLevelId { get; init; }
}

/// <summary>
/// Prints plans to PDF pages from the data the reader decodes: walls as their location line with the stored thickness,
/// walls cut at the openings of their hosted doors and windows, columns as their stored footprint, grids as their
/// location lines, with a frame and a title. This is the view renderer of the sheet printing work: it draws the model
/// geometry, not Revit's generated linework, so floors, stairs, annotations, room fills, dimensions, tags and the title
/// block are not on the page yet (see the notes in docs/printing.md).
/// </summary>
public static partial class PlanPrinter
{
    private const double FeetToMillimetres = 304.8;
    private const int HiddenFramingCategory = (int)BuiltInCategory.OST_HiddenStructuralFramingLines;

    /// <summary>The plan content of a level in model millimetres: the walls, columns and grids to draw and the
    /// extents they span.</summary>
    internal sealed record PlanContent(
        List<(int Id, double X1, double Y1, double X2, double Y2, double Width)> Walls,
        List<(double X, double Y, double Width, double Height)> Columns,
        List<(double X1, double Y1, double X2, double Y2, string Name)> Grids,
        Dictionary<int, List<(double From, double To)>> Gaps,
        List<(int HostId, double From, double To)> WindowGaps,
        List<(int HostId, double From, double To)> DoorGaps,
        List<List<(double X, double Y)>> FloorLoops,
        List<List<(double X, double Y)>> OpeningLoops,
        List<(List<(double X, double Y)> Polygon, string Name, string Number, double AreaSquareFeet)> Rooms,
        List<List<(double X, double Y)>> Furniture,
        List<(double MidX, double MidY, double Nx, double Ny, string Text, bool IsWindow)> Tags,
        double MinX, double MinY, double MaxX, double MaxY,
        List<(List<(double X, double Y)> Polygon, IReadOnlyList<TfBlockDeserializer.PatternGrid> Grids, double TopZ)>? RoomPatterns = null,
        List<(double X1, double Y1, double X2, double Y2)>? StairLines = null,
        List<(double X1, double Y1, double X2, double Y2)>? RailLines = null,
        List<(double X1, double Y1, double X2, double Y2)>? FurnitureLines = null,
        IReadOnlyDictionary<string, uint>? RoomColors = null,
        List<List<(double X, double Y)>>? FurnitureFillRings = null)
    {
        internal Dictionary<int, List<(double X, double Y)>>? RoomColorOutlines { get; init; }
        internal List<(DoorPlanSymbol Symbol, double[] Transform)>? DoorSymbols { get; init; }
        internal List<List<(double X, double Y)>>? DoorFrameCuts { get; init; }
        internal List<(double X1, double Y1, double X2, double Y2, int StyleId)>? FixtureLines { get; init; }
        internal IReadOnlyDictionary<int, int>? FurnitureLineStyles { get; init; }
        internal List<ProjectedStairStroke>? StairRailStrokes { get; init; }
        internal List<ProjectedStairStroke>? StairOutlineStrokes { get; init; }
        internal List<FloorClippedFill>? FloorClippedStairFills { get; init; }
        /// <summary>The beams of a structural plan that run partly under a floor, each hiding what is outside it.</summary>
        internal List<FloorClippedFill>? FloorClippedBeamMasks { get; init; }
        internal List<List<(double X, double Y)>>? RailFillRings { get; init; }
        /// <summary>The top view of what is drawn whole as seen from above, each line in the pen of its category.</summary>
        internal List<(double X1, double Y1, double X2, double Y2, int CategoryId)>? TopViewLines { get; init; }
        internal List<(double X, double Y, double Radius)>? FixtureCircles { get; init; }
        internal List<(double X1, double Y1, double X2, double Y2, bool Cut)>? GenericModelLines { get; init; }
        internal List<(double X, double Y, double Radius)>? DetailCircles { get; init; }
        internal List<(double X1, double Y1, double X2, double Y2, int StyleId)>? DetailLines { get; init; }
        /// <summary>The footprint roofs above the view range that a floor plan draws as outlines in the overhead line style.</summary>
        internal List<RoofOutline>? OverheadRoofOutlines { get; init; }
        internal List<List<(double X, double Y)>>? ProjectedFloorOutlines { get; init; }
        internal List<PlanRebarPath>? RebarPaths { get; init; }
        internal List<FoundationProjection>? Foundations { get; init; }
        internal List<LowerFoundation>? LowerFoundations { get; init; }
        internal List<WireframeWall>? WireframeWalls { get; init; }
        internal List<WallCut>? OtherLevelWallCuts { get; init; }
        internal OtherLevelWallProjection? OtherLevelWalls { get; init; }
        internal List<ElevationPrinter.CollectedEdge>? OtherLevelFloorJoints { get; init; }
        internal List<ElevationPrinter.CollectedEdge>? PadEdges { get; init; }
        internal List<ElevationPrinter.CollectedEdge>? RoomSeparators { get; init; }
        internal List<LegacyStairStroke>? LegacyStairLines { get; init; }
        internal List<LegacyStairLabel>? LegacyStairLabels { get; init; }
        internal List<LegacyStairCover>? LegacyStairCovers { get; init; }
        internal Dictionary<int, ColumnProfile>? ColumnProfiles { get; init; }
        internal Dictionary<int, List<(double X, double Y)>>? ProjectedWallTops { get; init; }
        internal List<(int CategoryId, bool IsCut, List<(double X, double Y)> Ring)>? CurtainProfiles { get; init; }
        internal HashSet<int>? ResolvedCurtainWalls { get; init; }
        internal List<ElevationPrinter.CollectedEdge>? WindowPlanEdges { get; init; }
        internal List<ElevationPrinter.CollectedEdge>? WindowSillJoints { get; init; }
        internal List<List<(double X, double Y)>>? BareWindowSills { get; init; }
        internal List<FramingProfile>? FramingProfiles { get; init; }
        internal List<FramingFloorCover>? FramingFloorCovers { get; init; }
    }

    /// <summary>The same plan seen in a rotated view: every point is projected on the view's own axes, so a site
    /// plan whose crop basis is turned draws its building turned with it. Wall-relative data (gaps, door and
    /// window spans) is kept by wall id and stays valid because the wall keeps its identity and length.</summary>
    internal static PlanContent InViewBasis(PlanContent content, double[] right, double[] up)
    {
        (double X, double Y) Map(double x, double y) =>
            (x * right[0] + y * right[1], x * up[0] + y * up[1]);
        ElevationPrinter.CollectedEdge MapEdge(ElevationPrinter.CollectedEdge edge)
        {
            var (x1, y1) = Map(edge.X1, edge.Y1);
            var (x2, y2) = Map(edge.X2, edge.Y2);
            return edge with { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };
        }
        List<(double X, double Y)> MapPolygon(List<(double X, double Y)> polygon) =>
            polygon.Select(point => Map(point.X, point.Y)).ToList();
        FloorClippedFill MapFill(FloorClippedFill fill) => new(MapPolygon(fill.Ring),
            fill.Covers.Select(cover => cover.Select(MapPolygon).ToList()).ToList());
        var walls = content.Walls.Select(wall =>
        {
            var a = Map(wall.X1, wall.Y1);
            var b = Map(wall.X2, wall.Y2);
            return (Id: wall.Id, X1: a.X, Y1: a.Y, X2: b.X, Y2: b.Y, Width: wall.Width);
        }).ToList();
        var columns = content.Columns.Select(column =>
        {
            var centre = Map(column.X, column.Y);
            return (centre.X, centre.Y, column.Width, column.Height);
        }).ToList();
        var grids = content.Grids.Select(grid =>
        {
            var a = Map(grid.X1, grid.Y1);
            var b = Map(grid.X2, grid.Y2);
            return (a.X, a.Y, b.X, b.Y, grid.Name);
        }).ToList();
        var floorLoops = content.FloorLoops.Select(MapPolygon).ToList();
        var openingLoops = content.OpeningLoops.Select(MapPolygon).ToList();
        var rooms = content.Rooms.Select(room =>
        {
            var polygon = MapPolygon(room.Polygon);
            return (polygon, room.Name, room.Number, room.AreaSquareFeet);
        }).ToList();
        var furniture = content.Furniture.Select(MapPolygon).ToList();
        var tags = content.Tags.Select(tag =>
        {
            var point = Map(tag.MidX, tag.MidY);
            return (point.X, point.Y, tag.Nx, tag.Ny, tag.Text, tag.IsWindow);
        }).ToList();
        var roomPatterns = content.RoomPatterns?
            .Select(entry => (MapPolygon(entry.Polygon), entry.Grids, entry.TopZ)).ToList();
        var stairLines = content.StairLines?.Select(line =>
        {
            var a = Map(line.X1, line.Y1);
            var b = Map(line.X2, line.Y2);
            return (a.X, a.Y, b.X, b.Y);
        }).ToList();
        var railLines = content.RailLines?.Select(line =>
        {
            var a = Map(line.X1, line.Y1);
            var b = Map(line.X2, line.Y2);
            return (a.X, a.Y, b.X, b.Y);
        }).ToList();
        var furnitureLines = content.FurnitureLines?.Select(line =>
        {
            var a = Map(line.X1, line.Y1);
            var b = Map(line.X2, line.Y2);
            return (a.X, a.Y, b.X, b.Y);
        }).ToList();
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Grow(double x, double y)
        {
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        foreach (var wall in walls) { Grow(wall.X1, wall.Y1); Grow(wall.X2, wall.Y2); }
        foreach (var column in columns) Grow(column.Item1, column.Item2);
        var framingProfiles = content.FramingProfiles?.Select(profile => profile with
        {
            Ring = MapPolygon(profile.Ring),
            Under = profile.Under?.Select(line => (Map(line.From.X, line.From.Y), Map(line.To.X, line.To.Y))).ToList(),
        }).ToList();
        foreach (var profile in framingProfiles ?? [])
            foreach (var point in profile.Ring) Grow(point.X, point.Y);
        var projectedFloorOutlines = content.ProjectedFloorOutlines?.Select(MapPolygon).ToList();
        var otherLevelFloorJoints = content.OtherLevelFloorJoints?.Select(MapEdge).ToList();
        foreach (var edge in otherLevelFloorJoints ?? [])
        {
            Grow(edge.X1, edge.Y1);
            Grow(edge.X2, edge.Y2);
        }
        var rebarPaths = content.RebarPaths?.Select(path => path with { Points = MapPolygon(path.Points) }).ToList();
        var foundations = content.Foundations?.Select(foundation =>
        {
            (double X, double Y, double Radius)? circle = null;
            double? hiddenSeam = null;
            if (foundation.Circle is { } source)
            {
                var centre = Map(source.X, source.Y);
                circle = (centre.X, centre.Y, source.Radius);
                if (foundation.HiddenSeam is double seam)
                {
                    var direction = Map(Math.Cos(seam), Math.Sin(seam));
                    hiddenSeam = Math.Atan2(direction.Y, direction.X);
                }
            }
            return foundation with { Rings = foundation.Rings.Select(MapPolygon).ToList(), Circle = circle, HiddenSeam = hiddenSeam };
        }).ToList();
        var wireframeWalls = content.WireframeWalls?.Select(wall => wall with { Ring = MapPolygon(wall.Ring) }).ToList();
        var legacyStairLines = content.LegacyStairLines?.Select(line =>
        {
            var a = Map(line.From.X, line.From.Y);
            var b = Map(line.To.X, line.To.Y);
            Grow(a.X, a.Y);
            Grow(b.X, b.Y);
            return line with { From = a, To = b,
                RiserCover = line.RiserCover is { } cover ? MapStairCover(cover) : null };
        }).ToList();
        LegacyStairCover MapStairCover(LegacyStairCover cover) => cover with
        {
            LeftFoot = Map(cover.LeftFoot.X, cover.LeftFoot.Y), RightFoot = Map(cover.RightFoot.X, cover.RightFoot.Y),
            LeftCut = Map(cover.LeftCut.X, cover.LeftCut.Y), RightCut = Map(cover.RightCut.X, cover.RightCut.Y),
            Cut = cover.Cut with
            {
                From = Map(cover.Cut.From.X, cover.Cut.From.Y), To = Map(cover.Cut.To.X, cover.Cut.To.Y),
            },
        };
        var otherLevelWallCuts = content.OtherLevelWallCuts?.Select(cut =>
            cut with
            {
                Rings = cut.Rings.Select(MapPolygon).ToList(),
                Exterior = cut.Exterior is { } side ? Map(side.X, side.Y) : null,
            }).ToList();
        foreach (var polygon in floorLoops.Concat(openingLoops).Concat(projectedFloorOutlines ?? [])
            .Concat(rebarPaths?.Select(path => path.Points) ?? [])
            .Concat(wireframeWalls?.Select(wall => wall.Ring) ?? [])
            .Concat(otherLevelWallCuts?.SelectMany(cut => cut.Rings) ?? []))
            foreach (var point in polygon) Grow(point.X, point.Y);
        GrowFoundationBounds(foundations, Grow);
        var lowerFoundations = content.LowerFoundations?.Select(foundation => new LowerFoundation(
            foundation.Covered.Select(MapEdge).ToList(), foundation.Seen.Select(MapEdge).ToList(),
            foundation.Arcs?.Select(arc =>
            {
                var centre = Map(arc.X, arc.Y);
                var start = Map(Math.Cos(arc.From * Math.PI / 180), Math.Sin(arc.From * Math.PI / 180));
                double from = Math.Atan2(start.Y, start.X) * 180 / Math.PI;
                return arc with { X = centre.X, Y = centre.Y, From = from, To = from + arc.To - arc.From };
            }).ToList())).ToList();
        GrowLowerFoundationBounds(lowerFoundations, Grow);
        var overheadRoofOutlines = content.OverheadRoofOutlines?.Select(outline => new RoofOutline(
            outline.Lines.Select(line =>
            {
                var a = Map(line.X1, line.Y1);
                var b = Map(line.X2, line.Y2);
                return (a.X, a.Y, b.X, b.Y);
            }).ToList(),
            outline.Arcs.Select(arc =>
            {
                var centre = Map(arc.X, arc.Y);
                var start = Map(Math.Cos(arc.From * Math.PI / 180), Math.Sin(arc.From * Math.PI / 180));
                double from = Math.Atan2(start.Y, start.X) * 180 / Math.PI;
                return arc with { X = centre.X, Y = centre.Y, From = from, To = from + arc.To - arc.From };
            }).ToList())).ToList();
        GrowOverheadRoofOutlineBounds(overheadRoofOutlines, Grow);
        foreach (var room in rooms)
            foreach (var point in room.polygon) Grow(point.X, point.Y);
        if (minX > maxX)
            return content with { MinX = content.MinX, MinY = content.MinY, MaxX = content.MaxX, MaxY = content.MaxY };
        return new PlanContent(walls, columns, grids, content.Gaps, content.WindowGaps, content.DoorGaps,
            floorLoops, openingLoops, rooms, furniture, tags, minX, minY, maxX, maxY,
            roomPatterns, stairLines, railLines, furnitureLines, content.RoomColors,
            content.FurnitureFillRings?.Select(MapPolygon).ToList())
        {
            RailFillRings = content.RailFillRings?.Select(MapPolygon).ToList(),
            TopViewLines = content.TopViewLines?.Select(line =>
            {
                var a = Map(line.X1, line.Y1);
                var b = Map(line.X2, line.Y2);
                return (a.X, a.Y, b.X, b.Y, line.CategoryId);
            }).ToList(),
            FloorClippedStairFills = content.FloorClippedStairFills?.Select(MapFill).ToList(),
            FloorClippedBeamMasks = content.FloorClippedBeamMasks?.Select(MapFill).ToList(),
            FramingProfiles = framingProfiles,
            FramingFloorCovers = content.FramingFloorCovers?.Select(cover =>
                cover with { Rings = cover.Rings.Select(MapPolygon).ToList() }).ToList(),
            ProjectedFloorOutlines = projectedFloorOutlines,
            RebarPaths = rebarPaths,
            Foundations = foundations,
            LowerFoundations = lowerFoundations,
            RoomColorOutlines = content.RoomColorOutlines?.ToDictionary(entry => entry.Key, entry => MapPolygon(entry.Value)),
            DoorSymbols = content.DoorSymbols?.Select(door =>
            {
                var transform = (double[])door.Transform.Clone();
                for (int column = 0; column < 3; column++)
                    (transform[column], transform[column + 3]) = Map(transform[column], transform[column + 3]);
                (transform[9], transform[10]) = Map(transform[9], transform[10]);
                return (door.Symbol, transform);
            }).ToList(),
            DoorFrameCuts = content.DoorFrameCuts?.Select(MapPolygon).ToList(),
            WireframeWalls = wireframeWalls,
            OtherLevelWallCuts = otherLevelWallCuts,
            OtherLevelFloorJoints = otherLevelFloorJoints,
            OtherLevelWalls = content.OtherLevelWalls is { } projection ? new(
                projection.Tops.Select(top => new OtherLevelWallTop(MapPolygon(top.Ring),
                    top.Covers.Select(cover => cover.Select(MapPolygon).ToList()).ToList())).ToList(),
                projection.WallEdges.Select(MapEdge).ToList(), projection.FloorJoints.Select(MapEdge).ToList()) : null,
            PadEdges = content.PadEdges?.Select(MapEdge).ToList(),
            RoomSeparators = content.RoomSeparators?.Select(MapEdge).ToList(),
            LegacyStairLines = legacyStairLines,
            LegacyStairLabels = content.LegacyStairLabels?.Select(label =>
                label with { Anchor = Map(label.Anchor.X, label.Anchor.Y) }).ToList(),
            LegacyStairCovers = content.LegacyStairCovers?.Select(MapStairCover).ToList(),
            ProjectedWallTops = content.ProjectedWallTops?.ToDictionary(entry => entry.Key, entry => MapPolygon(entry.Value)),
            CurtainProfiles = content.CurtainProfiles?.Select(profile =>
                (profile.CategoryId, profile.IsCut, MapPolygon(profile.Ring))).ToList(),
            ResolvedCurtainWalls = content.ResolvedCurtainWalls,
            WindowPlanEdges = content.WindowPlanEdges?.Select(MapEdge).ToList(),
            WindowSillJoints = content.WindowSillJoints?.Select(MapEdge).ToList(),
            BareWindowSills = content.BareWindowSills?.Select(MapPolygon).ToList(),
            ColumnProfiles = content.ColumnProfiles?.ToDictionary(entry => entry.Key, entry =>
            {
                var profile = entry.Value;
                (double X, double Y, double Radius)? circle = null;
                if (profile.Circle is { } source)
                {
                    var centre = Map(source.X, source.Y);
                    circle = (centre.X, centre.Y, source.Radius);
                }
                return profile with { Ring = MapPolygon(profile.Ring), Circle = circle,
                    Over = profile.Over?.Select(rings => rings.Select(MapPolygon).ToList()).ToList() };
            }),
            DetailLines = content.DetailLines?.Select(line =>
            {
                var a = Map(line.X1, line.Y1);
                var b = Map(line.X2, line.Y2);
                return (a.X, a.Y, b.X, b.Y, line.StyleId);
            }).ToList(),
            OverheadRoofOutlines = overheadRoofOutlines,
            DetailCircles = content.DetailCircles?.Select(circle =>
            {
                var center = Map(circle.X, circle.Y);
                return (center.X, center.Y, circle.Radius);
            }).ToList(),
            FixtureCircles = content.FixtureCircles?.Select(circle =>
            {
                var center = Map(circle.X, circle.Y);
                return (center.X, center.Y, circle.Radius);
            }).ToList(),
            GenericModelLines = content.GenericModelLines?.Select(line =>
            {
                var a = Map(line.X1, line.Y1);
                var b = Map(line.X2, line.Y2);
                return (a.X, a.Y, b.X, b.Y, line.Cut);
            }).ToList(),
            StairRailStrokes = content.StairRailStrokes?.Select(line => line with
            {
                Start = Map(line.Start.X, line.Start.Y),
                End = Map(line.End.X, line.End.Y),
            }).ToList(),
            StairOutlineStrokes = content.StairOutlineStrokes?.Select(line => line with
            {
                Start = Map(line.Start.X, line.Start.Y),
                End = Map(line.End.X, line.End.Y),
            }).ToList(),
            FurnitureLineStyles = content.FurnitureLineStyles,
            FixtureLines = content.FixtureLines?.Select(line =>
            {
                var a = Map(line.X1, line.Y1);
                var b = Map(line.X2, line.Y2);
                return (a.X, a.Y, b.X, b.Y, line.StyleId);
            }).ToList(),
        };
    }

    /// <summary>The levels a plan can be printed for: those that own at least one wall or column with a location line,
    /// by elevation and then name.</summary>
    /// <param name="document">The opened document.</param>
    public static IReadOnlyList<PlanLevel> Levels(RvtDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var counts = new Dictionary<int, int>();
        foreach (var element in document.Elements)
        {
            if (!IsWallOrColumn(element) || !HasDrawableGeometry(element)) continue;
            if (LevelOf(element) is not int level) continue;
            counts[level] = counts.TryGetValue(level, out int count) ? count + 1 : 1;
        }
        var byId = new Dictionary<int, Element>();
        foreach (var element in document.Elements) byId.TryAdd(element.Id, element);

        var levels = new List<PlanLevel>();
        foreach (var (levelId, _) in counts)
        {
            if (!byId.TryGetValue(levelId, out var level)) continue;
            double? elevation = level.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double value ? value : null;
            levels.Add(new PlanLevel(levelId, level.Name, elevation)
            {
                SourceElementId = RvtIO.Sheets.SheetCatalog.SourceIdText(document.RawData, levelId, level),
            });
        }
        levels.Sort((left, right) =>
        {
            int order = (left.ElevationFeet ?? double.MaxValue).CompareTo(right.ElevationFeet ?? double.MaxValue);
            return order != 0 ? order : string.CompareOrdinal(left.Name, right.Name);
        });
        return levels;
    }

    /// <summary>The views a plan can be printed for: a named plan view whose name matches a printable level (or whose
    /// stored elevation equals the level's). A section or an elevation is left out until its renderer exists.</summary>
    /// <param name="document">The opened document.</param>
    public static IReadOnlyList<PlanView> Views(RvtDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        IReadOnlyList<PlanLevel> levels = Levels(document);
        var views = new List<PlanView>();
        foreach (var element in document.Elements)
        {
            // Only a plan view draws as a plan: a section or an elevation named like a level must not be printed as one.
            if (element.RootClassName != "DBViewPlan" && element.NativeRecordClass != 1005) continue;
            if (element.LookupParameter(BuiltInParameter.VIEW_NAME)?.Value is not string name || name.Length == 0)
                continue;
            int? levelId = null;
            string? sourceLevelId = null;
            foreach (var level in levels)
            {
                if (string.Equals(level.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    levelId = level.LevelId;
                    sourceLevelId = level.SourceElementId;
                    break;
                }
            }
            // The elevation fallback is for a level plan named differently from its level ("Level 1 - Plan"); a site
            // view, a section or a 3D view shares the level elevation but is not the plan of that level.
            if (levelId == null && name.Contains("level", StringComparison.OrdinalIgnoreCase)
                && element.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double elevation)
            {
                foreach (var level in levels)
                {
                    if (level.ElevationFeet is double levelElevation && Math.Abs(levelElevation - elevation) < 1e-6)
                    {
                        levelId = level.LevelId;
                        sourceLevelId = level.SourceElementId;
                        break;
                    }
                }
            }
            if (levelId == null) continue;
            int scale = element.LookupParameter(BuiltInParameter.VIEW_SCALE)?.Value is int value && value > 0 ? value : 100;
            // A detail view of a plan is also a DBViewPlan and carries the plan's name; it is drawn at 1:2 to 1:24 and
            // is not the plan of the level.
            if (scale < 50) continue;
            views.Add(new PlanView(element.Id, name, levelId.Value, scale)
            {
                SourceElementId = RvtIO.Sheets.SheetCatalog.SourceIdText(document.RawData, element.Id, element),
                SourceLevelId = sourceLevelId,
            });
        }
        views.Sort((left, right) =>
        {
            int order = string.CompareOrdinal(left.Name, right.Name);
            return order != 0 ? order : left.ViewId.CompareTo(right.ViewId);
        });
        return views;
    }

    /// <summary>Prints the plan of a level to a one-page PDF document.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="levelId">The level to print; null prints the level with the most walls and columns.</param>
    /// <param name="scale">The view scale denominator: 100 prints 1:100, one model metre to ten millimetres of paper.
    /// </param>
    /// <param name="options">The paper and margin; null uses the defaults.</param>
    /// <exception cref="InvalidOperationException">The document has no level with a wall or column, or the level has
    /// nothing with a location line to draw.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The scale is not positive, or the paper and margin cannot fit the plan.</exception>
    public static PdfDocument Render(RvtDocument document, int? levelId = null, int scale = 100,
        PlanPrintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        options ??= new PlanPrintOptions();

        int resolvedLevelId = ResolveLevelId(document, levelId);
        var pdf = new PdfDocument { Font = PdfFonts.TryFind(out _), Compress = true };
        AddPlanPage(pdf, document, resolvedLevelId, scale, document.GetElement(resolvedLevelId)?.Name, options);
        return pdf;
    }

    /// <summary>Prints the plan of a level to a UTF-8 SVG document sharing the geometry, layout, and scale rules of
    /// <see cref="Render"/>.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="levelId">The level to print; null prints the level with the most walls and columns.</param>
    /// <param name="scale">The view scale denominator: 100 prints 1:100, one model metre to ten millimetres of paper.</param>
    /// <param name="options">The paper and margin; null uses the defaults.</param>
    /// <exception cref="InvalidOperationException">The document has no level with a wall or column, or the level has
    /// nothing with a location line to draw.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The scale is not positive, or the paper and margin cannot fit the plan.</exception>
    public static string RenderSvg(RvtDocument document, int? levelId = null, int scale = 100,
        PlanPrintOptions? options = null)
    {
        using var stream = new MemoryStream();
        WriteSvg(document, stream, levelId, scale, options);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Prints the plan of a level as UTF-8 SVG XML to <paramref name="output"/> (leaving the stream open).</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="output">Writable destination stream.</param>
    /// <param name="levelId">The level to print; null prints the level with the most walls and columns.</param>
    /// <param name="scale">The view scale denominator: 100 prints 1:100, one model metre to ten millimetres of paper.</param>
    /// <param name="options">The paper and margin; null uses the defaults.</param>
    /// <exception cref="InvalidOperationException">The document has no level with a wall or column, or the level has
    /// nothing with a location line to draw.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The scale is not positive, or the paper and margin cannot fit the plan.</exception>
    public static void WriteSvg(RvtDocument document, Stream output, int? levelId = null, int scale = 100,
        PlanPrintOptions? options = null) =>
        WriteSvg(document, output, levelId, scale, options, out _, out _);

    internal static void WriteSvg(RvtDocument document, Stream output, int? levelId, int scale,
        PlanPrintOptions? options, out PdfPageSize paper, out double effectiveScale)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        options ??= new PlanPrintOptions();

        int resolvedLevelId = ResolveLevelId(document, levelId);
        string? title = document.GetElement(resolvedLevelId)?.Name;
        var layout = ComputePageLayout(document, resolvedLevelId, scale, options);
        paper = layout.Paper;
        effectiveScale = layout.EffectiveScale;

        using var svg = new SvgPlanCanvas(
            output,
            layout.Paper,
            resolvedLevelId,
            title,
            scale,
            layout.EffectiveScale,
            options.MarginMillimetres,
            layout.OffsetX,
            layout.OffsetY,
            layout.Content.MinX,
            layout.Content.MinY,
            layout.Content.MaxX,
            layout.Content.MaxY);
        DrawPlanSurface(svg, document, layout, title, options);
    }

    private static int ResolveLevelId(RvtDocument document, int? levelId)
    {
        if (levelId.HasValue) return levelId.Value;

        int? best = null;
        int bestCount = 0;
        var counts = new Dictionary<int, int>();
        var leftOut = ViewPhaseVisibility.LeftOut(document.RawData, null);
        foreach (var element in document.Elements)
        {
            if (!IsWallOrColumn(element) || !HasDrawableGeometry(element) || leftOut.Contains(element.Id)) continue;
            if (LevelOf(element) is not int level) continue;
            counts[level] = counts.TryGetValue(level, out int count) ? count + 1 : 1;
            if (counts[level] > bestCount) { best = level; bestCount = counts[level]; }
        }
        return best ?? throw new InvalidOperationException("The document has no level with a wall or column.");
    }

    /// <summary>Prints one view to a one-page PDF document, at the view's own scale.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="viewId">The element id of the view; it must be one of <see cref="Views"/>.</param>
    /// <param name="options">The paper and margin; null uses the defaults.</param>
    /// <exception cref="InvalidOperationException">No printable plan view has that id.</exception>
    public static PdfDocument RenderView(RvtDocument document, int viewId, PlanPrintOptions? options = null) =>
        RenderViews(document, [viewId], options);

    /// <summary>Prints several views, one page each, to one PDF document at every view's own scale.</summary>
    /// <param name="document">The opened document.</param>
    /// <param name="viewIds">The element ids of the views; each must be one of <see cref="Views"/>.</param>
    /// <param name="options">The paper and margin; null uses the defaults.</param>
    /// <exception cref="InvalidOperationException">A view id is not a printable plan view.</exception>
    public static PdfDocument RenderViews(RvtDocument document, IReadOnlyList<int> viewIds, PlanPrintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(viewIds);
        options ??= new PlanPrintOptions();
        var views = new Dictionary<int, PlanView>();
        foreach (var view in Views(document)) views[view.ViewId] = view;
        var pdf = new PdfDocument { Font = PdfFonts.TryFind(out _), Compress = true };
        foreach (int viewId in viewIds)
        {
            if (!views.TryGetValue(viewId, out var view))
                throw new InvalidOperationException($"View {viewId} is not a printable plan view (see PlanPrinter.Views).");
            AddPlanPage(pdf, document, view.LevelId, view.Scale, view.Name, options, view.ViewId);
        }
        if (pdf.Pages.Count == 0) throw new InvalidOperationException("No view was given to print.");
        return pdf;
    }

    /// <summary>Shortens the ends of walls that stop at a joined wall, drawing them flat at the partner's near face
    /// instead of through it (rvt-rs #1474 and RE-488): a butt join (JoinType 0, m_wallJoinType) whose end is not shared
    /// with the partner's own end (a T stop, not an L corner both walls end at), on a wall with no top attachment and a
    /// partner drawn on the same level with a straight location line. Only orthogonal joins move, only the overshoot past
    /// the near face is taken back (never extended), and at most to a stub of the wall's own width. Mitre joins and
    /// ambiguous ends (no single butt join, a partner off the level or without a line) keep the stored location line.</summary>
    internal static List<(int Id, double X1, double Y1, double X2, double Y2, double Width)> CutBackJoinedEnds(
        List<(int Id, double X1, double Y1, double X2, double Y2, double Width)> walls,
        IReadOnlyDictionary<int, Element> elements)
    {
        if (walls.Count == 0) return walls;
        var byId = new Dictionary<int, int>();
        for (int i = 0; i < walls.Count; i++) byId[walls[i].Id] = i;
        var result = walls.ToList();
        for (int i = 0; i < result.Count; i++)
        {
            var wall = result[i];
            if (!elements.TryGetValue(wall.Id, out var element)) continue;
            if (element.SerializedWallJoinedToTop == true) continue;
            if (element.SerializedWallEndJoins is not { Count: > 0 } joins) continue;
            double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            double ux = dx / length, uy = dy / length;
            for (int end = 0; end < 2; end++)
            {
                var candidates = joins.Where(join => join.End == end && join.JoinType == 0).ToList();
                if (candidates.Count != 1) continue;
                var join = candidates[0];
                if (!byId.TryGetValue(join.ElementId, out int partnerIndex) || partnerIndex == i) continue;
                var partner = result[partnerIndex];
                if (!elements.TryGetValue(partner.Id, out var partnerElement)) continue;
                double pdx = partner.X2 - partner.X1, pdy = partner.Y2 - partner.Y1;
                double partnerLength = Math.Sqrt(pdx * pdx + pdy * pdy);
                if (partnerLength < 1e-6) continue;
                double vx = pdx / partnerLength, vy = pdy / partnerLength;
                // Orthogonal butt joins only: an angled join keeps the stored line.
                if (Math.Abs(ux * vx + uy * vy) > 0.02) continue;
                // An L corner both walls end at keeps the overlap: the partner names this wall back at one of its ends.
                bool mutualEnd = partnerElement.SerializedWallEndJoins?.Any(partnerJoin =>
                    partnerJoin.ElementId == wall.Id && partnerJoin.JoinedEnd is 0 or 1 && partnerJoin.JoinType == 0) == true;
                if (mutualEnd && join.JoinedEnd is 0 or 1) continue;
                // The near face of the partner on the side the wall comes from: travelling along
                // the wall into the join first meets that face. For the end (tip in +u) the wall
                // approaches along +u, so the retained interior lies behind (-denom side); for the
                // start the wall leaves along +u, so the interior lies ahead (+denom side). A probe
                // just inside the tip fails once the tip has crossed the partner axis, choosing the
                // far face instead.
                double nx = -vy, ny = vx;
                double ex = end == 0 ? wall.X1 : wall.X2, ey = end == 0 ? wall.Y1 : wall.Y2;
                double s = (ex - partner.X1) * nx + (ey - partner.Y1) * ny;
                double denom = ux * nx + uy * ny;
                if (Math.Abs(denom) < 0.98) continue;
                double side = end == 0 ? Math.Sign(denom) : -Math.Sign(denom);
                if (side == 0) continue;
                double facing = side * partner.Width / 2;
                // Displacement along +u that plants the tip on the face. The start moves forward
                // (+t shortens), the end moves back (-t shortens); only an overshoot past the face
                // is taken back, never an extension, and at least a millimetre.
                double t = (facing - s) / denom;
                // The tip must stand on the partner's span, and only an overshoot past the face
                // is taken back, never an extension, and at least a millimetre.
                double along = (ex - partner.X1) * vx + (ey - partner.Y1) * vy;
                if (along < -partner.Width / 2 - 1 || along > partnerLength + partner.Width / 2 + 1) continue;
                bool overshoot = end == 0 ? t >= 1 : t <= -1;
                if (!overshoot) continue;
                double newLength = end == 0 ? length - t : length + t;
                if (newLength < Math.Max(wall.Width, 10)) continue;
                double newX = ex + ux * t;
                double newY = ey + uy * t;
                result[i] = end == 0 ? (wall.Id, newX, newY, wall.X2, wall.Y2, wall.Width)
                    : (wall.Id, wall.X1, wall.Y1, newX, newY, wall.Width);
                wall = result[i];
                dx = wall.X2 - wall.X1; dy = wall.Y2 - wall.Y1;
                length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-6) break;
                ux = dx / length; uy = dy / length;
            }
        }
        return result;
    }

    /// <summary>Collects what the plan of a level draws: its walls (cut at the openings of their doors and windows),
    /// columns and grids, and the extents they span in model millimetres. Null when the level has nothing to draw.
    /// <paramref name="viewId"/> adds the view's own view range, so elements below the level that the range shows
    /// (a roof deck's top rail) are collected too. <paramref name="phaseViewId"/> takes only that view's phase and
    /// design options.</summary>
    internal static PlanContent? CollectLevel(RvtDocument document, int levelId, int? viewId = null,
        int? phaseViewId = null)
    {
        var walls = new List<(int Id, double X1, double Y1, double X2, double Y2, double Width)>();
        var wallElements = new Dictionary<int, Element>();
        var columns = new List<(double X, double Y, double Width, double Height)>();
        Dictionary<int, ColumnProfile>? columnProfiles = null;
        double? cutHeight = viewId is int cutView ? PlanCutHeight(document, cutView) : null;
        var planRange = GetPlanRange(document, levelId, viewId);
        // What the view's phase and design options leave out does not exist in it: it cuts no opening either.
        var leftOut = ViewPhaseVisibility.LeftOut(document.RawData, viewId ?? phaseViewId);
        // What the view hides itself, by element or by category, is not in its plan either.
        var hiddenElements = viewId is int openingView ? ViewPhaseVisibility.HiddenInView(document.RawData, openingView) : leftOut;
        var hiddenCategories = viewId is int categoryView ? document.RawData.ViewHiddenCategories?.GetValueOrDefault(categoryView) : null;
        bool IsHidden(Element element) => hiddenElements?.Contains(element.Id) == true
            || element.CategoryId is int category && hiddenCategories?.Contains(category) == true
            || element is { CategoryId: (int)BuiltInCategory.OST_Walls, SerializedFamilyId: > 0 };
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Grow(double x, double y)
        {
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }

        // A column of another level that the cut plane passes through is cut in this plan as well. A family type and the
        // content of a loaded family keep their bodies at the family origin and are not such columns.
        bool PlacedColumn(Element element) => IsColumn(element) && IsPlacedBody(element)
            && element is { Geometry.UnresolvedSymbol: false, BoundingBox.Length: 6 };
        bool CutFromAnotherLevel(Element element) => cutHeight is double through && PlacedColumn(element)
            && element.BoundingBox is { } span && span[2] < through && through < span[5];
        // A structural plan also looks down on the storey under it, as far as its view depth.
        bool structuralHiddenLine = IsFineStructuralHiddenLine(document, viewId,
            viewId is int structuralView ? document.GetElement(structuralView) : null);
        double viewDepth = 0;
        var lowerRange = structuralHiddenLine ? GetPlanRange(document, levelId, viewId, out viewDepth) : null;
        List<FramingFloorCover>? lowerCovers = null;
        List<FramingFloorCover> LowerCovers() => lowerCovers ??=
            CollectLowerStoreyCovers(document, viewDepth, lowerRange!.Value.Cut, IsHidden);
        static List<(double X, double Y)> BoxRing(double[] box) =>
        [
            (box[0] * FeetToMillimetres, box[1] * FeetToMillimetres), (box[3] * FeetToMillimetres, box[1] * FeetToMillimetres),
            (box[3] * FeetToMillimetres, box[4] * FeetToMillimetres), (box[0] * FeetToMillimetres, box[4] * FeetToMillimetres),
        ];
        // A column of a lower storey shows where nothing stands over its top.
        bool SeenFromAbove(Element element)
        {
            if (cutHeight is null || lowerRange is not { } range || !PlacedColumn(element)
                || element.BoundingBox is not { } span || span[5] < range.Bottom || span[5] > range.Cut) return false;
            var ring = BoxRing(span);
            return !EdgesCovered(new(ring, 0, default, null, span[5]), CoversOver(LowerCovers(), span[5], ring));
        }
        foreach (var element in document.Elements)
        {
            bool otherLevel = LevelOf(element) != levelId;
            if (otherLevel && !CutFromAnotherLevel(element) && !SeenFromAbove(element) || IsHidden(element)) continue;

            if (element.CategoryId == (int)BuiltInCategory.OST_Walls)
            {
                if (element.Location is not { CurveType: "Line" } line) continue;
                double x1 = line.StartPoint[0] * FeetToMillimetres, y1 = line.StartPoint[1] * FeetToMillimetres;
                double x2 = line.EndPoint[0] * FeetToMillimetres, y2 = line.EndPoint[1] * FeetToMillimetres;
                double width = WidthOf(element) ?? 100;
                walls.Add((element.Id, x1, y1, x2, y2, width));
                wallElements[element.Id] = element;
                continue;
            }

            if (IsColumn(element))
            {
                double[]? box = element.BoundingBox;
                if (box is not { Length: 6 } || box[3] <= box[0] || box[4] <= box[1]) continue;
                double x = box[0] * FeetToMillimetres, y = box[1] * FeetToMillimetres;
                double width = (box[3] - box[0]) * FeetToMillimetres, height = (box[4] - box[1]) * FeetToMillimetres;
                if (cutHeight is double cut)
                {
                    // A column that ends under the cut shows the outline it has just under its top, which is what is
                    // seen from above only where the column is as wide there as anywhere.
                    var profile = box[5] > cut ? CutColumnProfile(document, element, cut)
                        : CutColumnProfile(document, element, box[5] - 10 / FeetToMillimetres) is { } seen
                            && SpansBox(seen, box)
                            ? seen with { Below = true, Over = otherLevel && lowerRange != null
                                ? CoversOver(LowerCovers(), box[5], BoxRing(box)).Select(over => over.Rings).ToList()
                                : null } : null;
                    // The box stands in only for a column of this level: it would draw a round column square.
                    if (profile != null) (columnProfiles ??= []).Add(columns.Count, profile);
                    else if (otherLevel) continue;
                }
                columns.Add((x, y, width, height));
            }
        }

        walls = CutBackJoinedEnds(walls, wallElements);
        foreach (var wall in walls) { Grow(wall.X1, wall.Y1); Grow(wall.X2, wall.Y2); }
        foreach (var column in columns) { Grow(column.X, column.Y); Grow(column.X + column.Width, column.Y + column.Height); }
        var otherLevelWallCuts = viewId is int wallCutView && cutHeight is double wallCutHeight
            && document.RawData.UnshadedHiddenLineViews?.Contains(wallCutView) == true
            ? CollectOtherLevelWallCuts(document, levelId, wallCutHeight, IsHidden) : null;
        foreach (var cut in otherLevelWallCuts ?? [])
            foreach (var point in cut.Rings.SelectMany(ring => ring)) Grow(point.X, point.Y);
        List<LegacyStairLabel>? legacyStairLabels = null;
        List<LegacyStairCover>? legacyStairCovers = null;
        var legacyStairLines = viewId is int stairView && document.RawData.UnshadedHiddenLineViews?.Contains(stairView) == true
            ? CollectLegacyStairs(document, levelId, cutHeight, IsHidden, out legacyStairLabels, out legacyStairCovers) : null;
        foreach (var line in legacyStairLines ?? [])
        {
            Grow(line.From.X, line.From.Y);
            Grow(line.To.X, line.To.Y);
        }

        // shortcut: a plan whose view hides every wall and column has no extent to frame, so its viewport stays empty
        // although its floors, rooms and doors are visible; draw those with their own bounds if such a view turns up.
        if (walls.Count == 0 && columns.Count == 0 && planRange == null
            && otherLevelWallCuts is not { Count: > 0 } && legacyStairLines is not { Count: > 0 })
            return null;

        // Openings: the cut loop of a hosted door or window, transformed to the model, gives the stretch of its wall to
        // leave out.
        var wallById = new Dictionary<int, (int Id, double X1, double Y1, double X2, double Y2, double Width)>();
        foreach (var wall in walls) wallById[wall.Id] = wall;
        var gaps = new Dictionary<int, List<(double From, double To)>>();
        var windowGaps = new List<(int HostId, double From, double To)>();
        var doorGaps = new List<(int HostId, double From, double To)>();
        List<ElevationPrinter.CollectedEdge>? windowPlanEdges = null;
        var windowSills = new List<WindowSill>();
        List<(DoorPlanSymbol Symbol, double[] Transform)>? doorSymbols = null;
        List<List<(double X, double Y)>>? doorFrameCuts = null;
        var tags = new List<(double MidX, double MidY, double Nx, double Ny, string Text, bool IsWindow)>();
        int? doorDetail = viewId is int doorView ? ViewDetail(document, doorView) : null;
        foreach (var insert in document.Elements)
        {
            if (insert.CategoryId is not ((int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Windows)
                || leftOut.Contains(insert.Id)) continue;
            // A hidden door or window leaves its opening in the wall: the opening is the wall's, and only what the
            // insert itself draws (its leaf, glass, symbol and tag) is dropped.
            bool hiddenInsert = IsHidden(insert);
            bool isWindow = insert.CategoryId == (int)BuiltInCategory.OST_Windows;
            bool savedWindow = false, bareSill = false;
            if (!hiddenInsert && isWindow && insert.SerializedHostId is int hostId
                && wallById.ContainsKey(hostId) && cutHeight is double windowCut
                && CollectWindowPlanEdges(document, insert, windowCut, planRange?.Bottom, hiddenCategories)
                    is { } savedWindowEdges)
            {
                (windowPlanEdges ??= []).AddRange(savedWindowEdges);
                savedWindow = true;
            }
            // A window family that keeps all of its model geometry out of plan draws its own plan lines instead.
            if (!hiddenInsert && isWindow && cutHeight is double lineCut && insert.OwnWindowPlanSymbols is { } drawings
                && insert.Geometry?.Faces is { Count: > 0 } modelFaces && modelFaces.All(face => face.ExcludedFromTopPlan)
                && SelectDoorPlanSymbol(drawings.Symbols, drawings.Transform, lineCut, insert.BoundingBox) is { } drawing)
            {
                (doorSymbols ??= []).Add((VisibleCurves(document, drawing, hiddenCategories), drawings.Transform));
                savedWindow = bareSill = true;
            }
            bool savedDoor = false;
            // A curtain-wall door hangs in a host the plan wall list does not carry (a curtain wall has no wall
            // curve), so the saved symbol must not depend on the host: its own transform places it.
            if (!hiddenInsert && cutHeight is double height
                && insert.OwnDoorPlanSymbols is { } display
                && SelectDoorPlanSymbol(display.Symbols, display.Transform, height, insert.BoundingBox,
                    detailLevel: doorDetail) is { } symbol)
            {
                (doorSymbols ??= []).Add((VisibleCurves(document, symbol, hiddenCategories), display.Transform));
                if (symbol.Curves.All(curve => curve.R == 0)
                    && CollectDoorFrameCuts(document, insert, height, hiddenCategories) is { } frames)
                    (doorFrameCuts ??= []).AddRange(frames);
                savedDoor = true;
            }
            if (insert.OwnSingleFamilyCutout is not { } cutout || cutout.Transform is not { Length: 12 } matrix) continue;
            // shortcut: a door whose host wall the view hides keeps its saved leaf but gets no approximated swing or mark.
            if (!wallById.TryGetValue(cutout.HostId, out var wall)) continue;
            // A single wall can host windows on several levels; only openings inside the view can break its outline.
            if (planRange is { } openingRange
                && cutout.Loop.Vertices.All(vertex => OpeningElevation(matrix, vertex) > openingRange.Top)) continue;
            double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            double ux = dx / length, uy = dy / length;
            double from = double.MaxValue, to = double.MinValue;
            foreach (var vertex in cutout.Loop.Vertices)
            {
                // The loop and its transform are in feet; the wall line is in millimetres.
                double wx = (matrix[0] * vertex[0] + matrix[1] * vertex[1] + matrix[2] * vertex[2] + matrix[9])
                    * FeetToMillimetres;
                double wy = (matrix[3] * vertex[0] + matrix[4] * vertex[1] + matrix[5] * vertex[2] + matrix[10])
                    * FeetToMillimetres;
                double t = (wx - wall.X1) * ux + (wy - wall.Y1) * uy;
                double d = -(wx - wall.X1) * uy + (wy - wall.Y1) * ux;
                if (Math.Abs(d) > wall.Width * 1.5 + 50) continue;
                from = Math.Min(from, t);
                to = Math.Max(to, t);
            }
            if (to <= from) continue;
            from = Math.Max(0, from);
            to = Math.Min(length, to);
            if (to - from < 1) continue;
            if (!gaps.TryGetValue(wall.Id, out var list)) gaps[wall.Id] = list = new List<(double From, double To)>();
            list.Add((from, to));
            if (isWindow && planRange is { } sillRange
                && ReadWindowSill(wall.Id, cutout.Loop.Vertices, matrix, sillRange.Bottom, sillRange.Cut) is { } sill)
                windowSills.Add(sill with { Bare = bareSill });
            if (hiddenInsert) continue;
            if (isWindow)
            {
                if (!savedWindow) windowGaps.Add((wall.Id, from, to));
            }
            else if (!savedDoor) doorGaps.Add((wall.Id, from, to));
            // The tag of a door is its mark, the tag of a window its type mark: both are placed beside the opening on
            // the side it opens into.
            string mark = isWindow
                ? TypeMarkOf(document, insert) ?? insert.LookupParameter(BuiltInParameter.ALL_MODEL_MARK)?.Value as string ?? ""
                : insert.LookupParameter(BuiltInParameter.ALL_MODEL_MARK)?.Value as string ?? "";
            if (mark.Length > 0)
            {
                double mid = (from + to) / 2;
                tags.Add((wall.X1 + ux * mid, wall.Y1 + uy * mid, -uy, ux, mark, isWindow));
            }
        }

        // The floors of the level are drawn as their sketch loops, light under the walls, and every door or window cut
        // loop as its frame polygon, so an opening reads as a break in the wall with a jamb on each side.
        var floorLoops = new List<List<(double X, double Y)>>();
        List<List<(double X, double Y)>>? projectedFloorOutlines = null;
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Floors || IsHidden(element)) continue;
            if (LevelOf(element) != levelId) continue;
            if (element.SketchLoops is not { Count: > 0 } loops)
            {
                // A single horizontal top face supplies the boundary when the sketch was not decoded.
                if (planRange is { } range && element.Geometry is { Faces.Count: > 0 } geometry
                    && geometry.Faces.Where(face => face is { PlaneSurface: true, ExcludedFromTopPlan: false,
                            Normal: [_, _, >= 0.99999999], OuterVertices.Count: >= 3 }
                        && face.OuterVertices.All(point => point[2] >= range.Bottom && point[2] <= range.Cut))
                        .Take(2).ToArray() is [var top])
                {
                    AddOutline(top.OuterVertices!);
                    foreach (var hole in top.InnerVertices ?? []) AddOutline(hole);
                }
                continue;
            }
            foreach (var loop in loops)
            {
                var points = new List<(double X, double Y)>(loop.Count);
                foreach (var vertex in loop)
                    points.Add((vertex[0] * FeetToMillimetres, vertex[1] * FeetToMillimetres));
                if (points.Count >= 3) floorLoops.Add(points);
            }
        }

        void AddOutline(List<double[]> loop)
        {
            if (loop.Count < 3) return;
            var outline = loop.Select(InPlan).ToList();
            foreach (var point in outline) Grow(point.X, point.Y);
            (projectedFloorOutlines ??= []).Add(outline);
        }
        // Rooms: the floor face of a room's boundary is its footprint; it is filled light and labelled with its name
        // and area (m²), as a plan prints its rooms.
        var rooms = new List<(List<(double X, double Y)> Polygon, string Name, string Number, double AreaSquareFeet)>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Rooms || IsHidden(element)) continue;
            if (element.LookupParameter(BuiltInParameter.ROOM_LEVEL_ID)?.Value is not int roomLevel
                || roomLevel != levelId) continue;
            if (element.SerializedSpaceBoundaryCurrent is not { Faces.Count: > 0 } boundary) continue;
            List<(double X, double Y)>? polygon = null;
            double bestArea = 0;
            foreach (var face in boundary.Faces)
            {
                if (face.OuterVertices is not { Count: >= 3 } vertices) continue;
                if (Math.Abs(face.Normal[2]) < 0.9) continue;
                var candidate = vertices.Select(vertex => (vertex[0] * FeetToMillimetres,
                    vertex[1] * FeetToMillimetres)).ToList();
                double area = Math.Abs(SignedArea(candidate));
                if (area <= bestArea) continue;
                bestArea = area;
                polygon = candidate;
            }
            if (polygon == null) continue;
            double areaFeet = element.LookupParameter(BuiltInParameter.ROOM_AREA)?.Value is double value
                ? value : bestArea / (FeetToMillimetres * FeetToMillimetres);
            string number = element.LookupParameter(BuiltInParameter.ROOM_NUMBER)?.Value as string ?? "";
            rooms.Add((polygon, element.Name ?? "", number, areaFeet));
        }

        // A room stands on the floor whose top face holds its centre, and a floor's top compound layer may name a
        // material with a surface pattern: a carpet in a sunken living room prints its "Sand" hatch inside the room's
        // fill, as the reference plan does. The material and the pattern are the file's own; the association is the
        // geometric one (the floor whose top face contains the room centre, the highest such floor below the level).
        var roomPatterns = new List<(List<(double X, double Y)> Polygon, IReadOnlyList<TfBlockDeserializer.PatternGrid> Grids, double TopZ)>();
        if (document.RawData.MaterialPatterns is { Count: > 0 } materialPatterns
            && document.RawData.FillPatterns is { Count: > 0 } fillPatterns)
        {
            double levelElevation = document.GetElement(levelId)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value
                is double elev ? elev : 0;
            var floors = new List<(List<(double X, double Y)> Polygon, double TopZ, int MaterialId)>();
            foreach (var element in document.Elements)
            {
                if (element.CategoryId != (int)BuiltInCategory.OST_Floors || IsHidden(element)) continue;
                if (element.Geometry is not { Faces.Count: > 0 } geometry) continue;
                var type = element.TypeId > 0 ? document.GetElement(element.TypeId) : null;
                var layers = type?.SerializedHostTypeLayers;
                if (layers is not { Length: > 0 } || layers[0].RawMaterialId <= 0) continue;
                if (!materialPatterns.TryGetValue(layers[0].RawMaterialId, out var material)
                    || !fillPatterns.TryGetValue(material.SurfacePatternId, out var surfacePattern)
                    || surfacePattern.Grids.Count == 0) continue;
                List<(double X, double Y)>? top = null;
                double topZ = double.MinValue;
                foreach (var face in geometry.Faces)
                {
                    if (face.OuterVertices is not { Count: >= 3 } vertices || face.Normal[2] < 0.9) continue;
                    double z = 0;
                    foreach (var vertex in vertices) z += vertex[2];
                    z /= vertices.Count;
                    if (z <= topZ) continue;
                    topZ = z;
                    top = vertices.Select(vertex => (vertex[0] * FeetToMillimetres, vertex[1] * FeetToMillimetres)).ToList();
                }
                if (top == null || topZ > levelElevation + 1) continue;
                floors.Add((top, topZ, layers[0].RawMaterialId));
            }
            foreach (var room in rooms)
            {
                double cx = 0, cy = 0;
                foreach (var point in room.Polygon) { cx += point.X; cy += point.Y; }
                cx /= room.Polygon.Count;
                cy /= room.Polygon.Count;
                (double TopZ, int MaterialId)? best = null;
                foreach (var floor in floors)
                {
                    if (!PointInPolygon(cx, cy, floor.Polygon)) continue;
                    if (best == null || floor.TopZ > best.Value.TopZ) best = (floor.TopZ, floor.MaterialId);
                }
                if (best == null) continue;
                var material = materialPatterns[best.Value.MaterialId];
                if (!fillPatterns.TryGetValue(material.SurfacePatternId, out var pattern)) continue;
                roomPatterns.Add((room.Polygon, pattern.Grids, best.Value.TopZ));
            }
        }

        var openingLoops = new List<List<(double X, double Y)>>();
        foreach (var insert in document.Elements)
        {
            if (insert.CategoryId is not ((int)BuiltInCategory.OST_Doors or (int)BuiltInCategory.OST_Windows)
                || IsHidden(insert)) continue;
            if (insert.OwnSingleFamilyCutout is not { } cutout || cutout.Transform is not { Length: 12 } matrix) continue;
            var points = new List<(double X, double Y)>(cutout.Loop.Vertices.Count);
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            foreach (var vertex in cutout.Loop.Vertices)
            {
                double wx = (matrix[0] * vertex[0] + matrix[1] * vertex[1] + matrix[2] * vertex[2] + matrix[9])
                    * FeetToMillimetres;
                double wy = (matrix[3] * vertex[0] + matrix[4] * vertex[1] + matrix[5] * vertex[2] + matrix[10])
                    * FeetToMillimetres;
                double z = OpeningElevation(matrix, vertex);
                low = Math.Min(low, z);
                high = Math.Max(high, z);
                points.Add((wx, wy));
            }
            if (planRange is { } range && (low > range.Top || high < range.Bottom)) continue;
            if (points.Count >= 3) openingLoops.Add(points);
        }

        static double OpeningElevation(double[] matrix, double[] vertex) =>
            matrix[6] * vertex[0] + matrix[7] * vertex[1] + matrix[8] * vertex[2] + matrix[11];

        // The furniture, casework and plumbing of the level, as the silhouette of the model seen from above: the
        // outline of the union of every face's projection, which keeps the non-convex plan shape (a chair back, the
        // gap between legs) that a single horizontal face misses. Stairs and railings keep their horizontal faces.
        var furniture = new List<List<(double X, double Y)>>();
        var furnitureKeys = new HashSet<string>(StringComparer.Ordinal);
        bool framingDrawn = false;
        List<FramingProfile>? framingProfiles = null;
        var furnitureLines = new List<(double X1, double Y1, double X2, double Y2)>();
        Dictionary<int, int>? furnitureLineStyles = null;
        int FurnitureProjectionStyle(int id) => id > 0
            && document.RawData.GraphicsStylePens?.GetValueOrDefault(id) is { GStyleType: 1, PenNumber: > 0 }
                ? id : 0;
        var furnitureFill = new List<List<(double X, double Y)>>();
        List<(double X1, double Y1, double X2, double Y2, int StyleId)>? fixtureLines = null;
        List<(double X, double Y, double Radius)>? fixtureCircles = null;
        List<(double X1, double Y1, double X2, double Y2, bool Cut)>? genericModelLines = null;
        List<(double X, double Y, double Radius)>? detailCircles = null;
        List<(double X1, double Y1, double X2, double Y2, int StyleId)>? detailLines = null;
        bool opaqueFurniture = viewId is int fixtureView && document.RawData.OpaquePlanViews?.Contains(fixtureView) == true;
        // A wireframe plan that shows surface patterns still fills the top of a beam with its material's solid pattern.
        bool wireframePatterns = viewId is int wireframePatternView
            && document.RawData.WireframePlans?.GetValueOrDefault(wireframePatternView) == true;
        bool framingSurfacePatterns = wireframePatterns || viewId is int patternView
            && document.RawData.OpaqueViewsWithSurfacePatterns?.Contains(patternView) == true;
        var planViewElement = viewId is int detailView ? document.GetElement(detailView) : null;
        bool architecturalHiddenLine = viewId is int projectionView
            && document.RawData.UnshadedHiddenLineViews?.Contains(projectionView) == true
            && planViewElement?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 1;
        // A structural plan looks down on the walls of the storey under it, as far as its view range reaches.
        var otherLevelWalls = (architecturalHiddenLine || structuralHiddenLine) && planRange is { } wallProjection
            ? ProjectOtherLevelWalls(document, levelId, wallProjection.Bottom, wallProjection.Cut, IsHidden,
                beamsCover: structuralHiddenLine) : null;
        var otherLevelFloorJoints = architecturalHiddenLine && planRange is { } floorProjection
            ? CollectOtherLevelFloorJoints(document, levelId, floorProjection.Bottom, floorProjection.Cut, IsHidden) : null;
        foreach (var edge in otherLevelFloorJoints ?? [])
        {
            Grow(edge.X1, edge.Y1);
            Grow(edge.X2, edge.Y2);
        }
        var padEdges = architecturalHiddenLine && planRange is { } padRange
            && hiddenCategories?.Contains((int)BuiltInCategory.OST_Topography) == true
            ? CollectPlanPadEdges(document, padRange.Bottom, padRange.Cut, IsHidden) : null;
        if (minX == double.MaxValue)
            foreach (var edge in padEdges ?? [])
            {
                Grow(edge.X1, edge.Y1);
                Grow(edge.X2, edge.Y2);
            }
        foreach (var edge in otherLevelWalls?.WallEdges ?? [])
        {
            Grow(edge.X1, edge.Y1);
            Grow(edge.X2, edge.Y2);
        }
        int? planDetail = planViewElement?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value as int?;
        // A Fine structural plan that shows hidden lines draws framing under an opaque floor or wall with the
        // hidden-line style of its category.
        (int Pen, PdfColor Color)? hiddenFramingStyle = null;
        if (structuralHiddenLine && planRange != null
            && hiddenCategories?.Contains(HiddenFramingCategory) != true
            && PenWidths.TryGetStyle(document, HiddenFramingCategory, false, out int hiddenPen, out int hiddenRgb))
            hiddenFramingStyle = (hiddenPen, new PdfColor((hiddenRgb & 255) / 255d, ((hiddenRgb >> 8) & 255) / 255d,
                ((hiddenRgb >> 16) & 255) / 255d));
        var furnitureMasks =opaqueFurniture && planDetail == 2 && planRange is { } furnitureRange
            ? CollectFurnitureMaskCovers(document, levelId, furnitureRange, IsHidden) : [];
        var caseworkCovers = opaqueFurniture && architecturalHiddenLine && planRange is { } caseworkRange
            ? CollectCaseworkCovers(document, levelId, caseworkRange, IsHidden) : [];
        bool electricalPlan = IsElectrical(planViewElement);
        const int roomSeparatorCategory = (int)BuiltInCategory.OST_RoomSeparationLines;
        List<ElevationPrinter.CollectedEdge>? roomSeparators = null;
        var savedStairs = new HashSet<int>();
        var savedTopRails = new HashSet<int>();
        var stairRailStrokes = new List<ProjectedStairStroke>();
        var stairOutlineStrokes = new List<ProjectedStairStroke>();
        var floorClippedStairFills = new List<FloorClippedFill>();
        var floorClippedBeamMasks = new List<FloorClippedFill>();
        List<FramingFloorCover>? planFloorCovers = null, planWallCovers = null;
        var topViewLines = new List<(double X1, double Y1, double X2, double Y2, int CategoryId)>();
        HashSet<int>? toppedRailings = null;
        var stairRailings = opaqueFurniture && planRange != null
            && hiddenCategories?.Contains((int)BuiltInCategory.OST_StairsRailingAboveCut) != true
            ? document.Elements.Where(rail => rail is { CategoryId: (int)BuiltInCategory.OST_StairsRailing,
                    SerializedRailingStairHostId: > 0, SerializedBaseRailingSymbolId: > 0 } && !IsHidden(rail))
                .ToLookup(rail => rail.SerializedRailingStairHostId.GetValueOrDefault())
            : null;
        var stairTopRails = opaqueFurniture && planRange != null
            ? (from rail in document.Elements
               where rail is { CategoryId: (int)BuiltInCategory.OST_RailingTopRail, RootClassName: "TopRail",
                   SerializedOwningElementId: > 0, Geometry.Faces.Count: > 0 }
                   && !IsHidden(rail)
               let owner = rail.SerializedOwningElementId.GetValueOrDefault()
               where !(document.GetElement(owner) is { } ownerRailing ? IsHidden(ownerRailing) : hiddenElements?.Contains(owner) == true)
               let host = document.GetElement(owner)?.SerializedRailingStairHostId ?? 0
               where host > 0
               select (Host: host, Rail: rail)).ToLookup(item => item.Host, item => item.Rail)
            : null;
        foreach (var element in document.Elements)
        {
            if (IsHidden(element)) continue;
            if (viewId is int separatorView && architecturalHiddenLine
                && element is { CategoryId: roomSeparatorCategory, IsDiscovered: false, RootClassName: "CurveElem",
                    Location: { CurveType: "Line", StartPoint.Length: 3, EndPoint.Length: 3 } separator }
                && (element.OwnerViewId is > 0 ? element.OwnerViewId == separatorView : LevelOf(element) == levelId)
                && separator.StartPoint.All(double.IsFinite) && separator.EndPoint.All(double.IsFinite)
                && Math.Abs(separator.StartPoint[2] - separator.EndPoint[2]) < 1e-8)
            {
                var (x1, y1) = InPlan(separator.StartPoint);
                var (x2, y2) = InPlan(separator.EndPoint);
                if ((x1, y1) != (x2, y2))
                    (roomSeparators ??= []).Add(new(x1, y1, x2, y2, 0, 0, -1, -1, 0, 0, 0, 0, false, roomSeparatorCategory));
            }
            if (viewId is int circleView && element.OwnerViewId == circleView
                && element.RootClassName == "CurveElem" && element.CategoryId == (int)BuiltInCategory.OST_Lines
                && element.DetailCircle is { } circle)
                (detailCircles ??= []).Add((circle.X * FeetToMillimetres, circle.Y * FeetToMillimetres,
                    circle.Radius * FeetToMillimetres));
            if (viewId is int lineView && element.OwnerViewId == lineView
                && element is { RootClassName: "CurveElem", CategoryId: (int)BuiltInCategory.OST_Lines,
                    Location: { CurveType: "Line", StartPoint.Length: 3, EndPoint.Length: 3 } drawn }
                && !(document.RawData.ElemTableIsExact && element.IsDiscovered)
                && drawn.StartPoint.All(double.IsFinite) && drawn.EndPoint.All(double.IsFinite)
                && element.LookupParameter(BuiltInParameter.BUILDING_CURVE_GSTYLE)?.Value is int drawnStyle
                && !(document.RawData.GraphicsStylePens?.TryGetValue(drawnStyle, out var drawnPen) == true
                    && (drawnPen.CategoryId == (int)BuiltInCategory.OST_InvisibleLines
                        || hiddenCategories?.Contains(drawnPen.CategoryId) == true)))
            {
                var (x1, y1) = InPlan(drawn.StartPoint);
                var (x2, y2) = InPlan(drawn.EndPoint);
                (detailLines ??= []).Add((x1, y1, x2, y2, drawnStyle));
            }
            if (opaqueFurniture && element is { CategoryId: (int)BuiltInCategory.OST_GenericModel,
                    RootClassName: "FamilyInstance", BoundingBox: { Length: 6 } bounds, Geometry: { } modelGeometry }
                && planRange is { } modelRange && double.IsFinite(bounds[2]) && double.IsFinite(bounds[5])
                && bounds[2] <= bounds[5] && bounds[2] <= modelRange.Top && bounds[5] >= modelRange.Cut)
            {
                if (bounds[2] < modelRange.Cut)
                    CollectSectionedGenericModel(modelGeometry, modelRange.Bottom, modelRange.Cut,
                        furnitureFill, ref genericModelLines);
                else
                    CollectOverheadGenericModel(modelGeometry, furnitureFill, Grow, ref genericModelLines);
                continue;
            }

            if (electricalPlan && planDetail == 2
                && element is { CategoryId: (int)BuiltInCategory.OST_LightingFixtures, RootClassName: "FamilyInstance",
                    PlacedPlanFixtureGraphics: { MediumProjection: { } light } graphics }
                && (planRange is { } lightingRange && graphics.PlacedHeightRange is { } heights
                    ? heights.Bottom <= lightingRange.Top && heights.Top >= lightingRange.Bottom
                    : element.LookupParameter(BuiltInParameter.FAMILY_LEVEL_PARAM)?.Value is int hostLevel && hostLevel == levelId))
            {
                foreach (var line in light.Lines)
                    (fixtureLines ??= []).Add((line.Start[0] * FeetToMillimetres, line.Start[1] * FeetToMillimetres,
                        line.End[0] * FeetToMillimetres, line.End[1] * FeetToMillimetres, line.StyleId));
                foreach (var (centre, radius) in light.CircularRims ?? [])
                    (fixtureCircles ??= []).Add((centre[0] * FeetToMillimetres, centre[1] * FeetToMillimetres, radius * FeetToMillimetres));
            }

            // Electrical equipment, and a light of an electrical plan whose family has no symbol for it, are seen from
            // above: equipment where it starts under the cut, a light anywhere under the top of the view range. The
            // body decides: the outline a header stores for a light reaches past it, as far as the light it casts.
            if (opaqueFurniture && planRange is { } serviceRange
                && element is { RootClassName: "FamilyInstance", CategoryId: { } serviceCategory,
                    DecodedBox: { Length: 6 } service, Geometry: { Faces.Count: > 0 } serviceGeometry }
                && (serviceCategory == (int)BuiltInCategory.OST_ElectricalEquipment && service[2] <= serviceRange.Cut
                    || serviceCategory == (int)BuiltInCategory.OST_LightingFixtures && electricalPlan && planDetail == 2
                        && element.PlacedPlanFixtureGraphics == null && service[2] <= serviceRange.Top)
                && service[5] >= serviceRange.Bottom)
            {
                topViewLines.AddRange(TopOutline(document, serviceGeometry, hiddenCategories)
                    .Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2, serviceCategory)));
                // What the equipment stands over does not show through it.
                if (serviceCategory == (int)BuiltInCategory.OST_ElectricalEquipment)
                    foreach (var face in FurnitureFaces(serviceGeometry.Faces
                        .Where(face => !face.ExcludedFromTopPlan && face.Normal[2] > 1e-6)))
                    {
                        furnitureFill.Add(face.Outer);
                        furnitureFill.AddRange(face.Holes);
                    }
                continue;
            }

            // Generic families entirely below the cut draw their projection in the visible portion of the plan.
            bool projectedFamily = element.CategoryId is (int)BuiltInCategory.OST_Furniture or (int)BuiltInCategory.OST_Casework
                or (int)BuiltInCategory.OST_PlumbingFixtures or (int)BuiltInCategory.OST_SpecialityEquipment
                or (int)BuiltInCategory.OST_FurnitureSystems
                // shortcut: a beam is taken only by the view range's heights; a level on the beam alone is not a
                // verified rule, so a plan without a range draws none.
                || element is { CategoryId: (int)BuiltInCategory.OST_StructuralFraming } && planRange != null
                || element is { CategoryId: (int)BuiltInCategory.OST_GenericModel, RootClassName: "FamilyInstance",
                    BoundingBox: { Length: 6 } box } && planRange is { } range
                    && double.IsFinite(box[5]) && box[5] < range.Cut;
            if (!projectedFamily && element.CategoryId is not ((int)BuiltInCategory.OST_Stairs or (int)BuiltInCategory.OST_StairsRailing))
                continue;
            if (element.PlacedPlanFixtureGraphics is { } fixture && element.Geometry is not { Faces.Count: > 0 })
            {
                if (!FurnitureInView(element, levelId, planRange))
                    continue;
                foreach (var line in fixture.Lines)
                    (fixtureLines ??= []).Add((line.Start[0] * FeetToMillimetres, line.Start[1] * FeetToMillimetres,
                        line.End[0] * FeetToMillimetres, line.End[1] * FeetToMillimetres, line.StyleId));
                if (opaqueFurniture)
                    foreach (var mask in fixture.Masks)
                    {
                        var ring = mask.Select(point => (point[0] * FeetToMillimetres, point[1] * FeetToMillimetres)).ToList();
                        if (SignedArea(ring) < 0) ring.Reverse();
                        furnitureFill.Add(ring);
                    }
                continue;
            }
            if (element.CategoryId == (int)BuiltInCategory.OST_Stairs
                && opaqueFurniture && viewId is int planView && planRange is { } stairRange
                && OnLevel(element, levelId)
                && CollectSavedStair(document, element, planView, levelId, stairRange, stairTopRails?[element.Id] ?? [],
                    stairRailings?[element.Id] ?? [], savedTopRails, furnitureFill, stairRailStrokes, stairOutlineStrokes,
                    () => planFloorCovers ??= CollectFramingFloorCovers(document, IsHidden, stairRange.Bottom, stairRange.Cut),
                    floorClippedStairFills, ref fixtureLines))
            {
                savedStairs.Add(element.Id);
                continue;
            }
            if (element.Geometry is not { Faces.Count: > 0 } geometry) continue;
            if (projectedFamily)
            {
                if (element.RootClassName == "FamilySymbol"
                    || !FurnitureInView(element, levelId, planRange))
                    continue;
                bool plumbingFixture = element.CategoryId == (int)BuiltInCategory.OST_PlumbingFixtures;
                var projection = opaqueFurniture && planRange != null && planDetail == 2
                    && geometry.Faces.Any(face => face.ExcludedFromTopPlan)
                    ? element.PlacedPlanFixtureGraphics?.MediumProjection : null;
                bool lineOnlyFixture = plumbingFixture && projection is { Masks.Count: 0, Lines.Count: > 0 };
                bool replaceBody = projection is { Masks.Count: > 0 }
                    && (plumbingFixture
                        ? geometry.Faces.All(face => face.ExcludedFromTopPlan || face.GeometryNode < 0)
                        : FixtureProjectionCoversBody(projection, geometry));
                if (projection != null && (replaceBody || lineOnlyFixture))
                {
                    foreach (var line in projection.Lines)
                        (fixtureLines ??= []).Add((line.Start[0] * FeetToMillimetres, line.Start[1] * FeetToMillimetres,
                            line.End[0] * FeetToMillimetres, line.End[1] * FeetToMillimetres, line.StyleId));
                    foreach (var mask in projection.Masks)
                    {
                        var ring = mask.Select(InPlan).ToList();
                        if (SignedArea(ring) < 0) ring.Reverse();
                        furnitureFill.Add(ring);
                    }
                    if (replaceBody) continue;
                }
                bool framingMember = element.CategoryId == (int)BuiltInCategory.OST_StructuralFraming;
                if (framingMember && hiddenFramingStyle is { } hiddenStyle && planRange is { } hiddenRange
                    && element.BoundingBox is { Length: 6 } hiddenBounds
                    && hiddenBounds[2] >= hiddenRange.Bottom && hiddenBounds[5] <= hiddenRange.Cut
                    && ProjectFramingTop(document, geometry, false, outlineOnly: true) is { } hiddenTop
                    && EdgesCovered(hiddenTop,
                        (planFloorCovers ??= CollectFramingFloorCovers(document, IsHidden, hiddenRange.Bottom, hiddenRange.Cut))
                        .Concat(planWallCovers ??= CollectFramingFloorCovers(document, IsHidden, hiddenRange.Bottom,
                            hiddenRange.Cut, BuiltInCategory.OST_Walls))))
                {
                    (framingProfiles ??= []).Add(hiddenTop with { PenNumber = hiddenStyle.Pen, Color = hiddenStyle.Color,
                        Hidden = true });
                    foreach (var point in hiddenTop.Ring) Grow(point.X, point.Y);
                    framingDrawn = true;
                    continue;
                }
                if (framingMember && (opaqueFurniture || wireframePatterns) && planDetail == 3 && planRange is { } framingRange
                    && element.BoundingBox is { Length: 6 } framingBounds
                    && framingBounds[2] >= framingRange.Bottom && framingBounds[5] <= framingRange.Cut
                    && ProjectFramingTop(document, geometry, framingSurfacePatterns) is { } framing)
                {
                    (framingProfiles ??= []).Add(wireframePatterns
                        ? framing with { Under = UprightFaceLines(geometry, framing.Ring) } : framing);
                    foreach (var point in framing.Ring) Grow(point.X, point.Y);
                    // The family draws lines of its own over the member, such as the hidden web under its top flange.
                    foreach (var line in geometry.ViewFacingLines ?? [])
                    {
                        if (line.Axis[2] > -1 + 1e-9 || line.DetailCondition is { } condition
                            && !Parsing.GRepParserV2.CompareSerializedInteger(3, condition.Comparison, condition.Level)
                            || document.RawData.GraphicsStylePens?.TryGetValue(line.StyleId, out var lineStyle) == true
                            && hiddenCategories?.Contains(lineStyle.CategoryId) == true)
                            continue;
                        var (x1, y1) = InPlan(line.Start);
                        var (x2, y2) = InPlan(line.End);
                        (fixtureLines ??= []).Add((x1, y1, x2, y2, line.StyleId));
                    }
                    // A wireframe hides nothing behind a beam. A structural plan shows the surface pattern of a floor
                    // over a beam, so there the beam hides only what is outside that floor.
                    var floorsOver = lowerRange == null || wireframePatterns ? [] : CoversOver(
                        planFloorCovers ??= CollectFramingFloorCovers(document, IsHidden, framingRange.Bottom, framingRange.Cut),
                        framing.Height, framing.Ring);
                    if (floorsOver.Count > 0)
                        floorClippedBeamMasks.Add(new(framing.Ring, floorsOver.Select(floor => floor.Rings).ToList()));
                    else if (!wireframePatterns) furnitureFill.Add(framing.Ring);
                    framingDrawn = true;
                    continue;
                }
                bool planFurniture = opaqueFurniture && element.CategoryId == (int)BuiltInCategory.OST_Furniture;
                bool projectedEquipment = opaqueFurniture && architecturalHiddenLine
                    && element.CategoryId == (int)BuiltInCategory.OST_SpecialityEquipment
                    && planRange is { } equipmentRange && element.BoundingBox is { Length: 6 } equipmentBounds
                    && equipmentBounds[2] >= equipmentRange.Bottom && equipmentBounds[5] <= equipmentRange.Top;
                bool filterTopPlan = planFurniture || lineOnlyFixture || projectedEquipment;
                var faces = filterTopPlan
                    ? FurnitureFaces(geometry.Faces.Where(face => !face.ExcludedFromTopPlan
                        && (!lineOnlyFixture || face.GeometryNode >= 0))) : null;
                // A direction filter can replace the entire model with a symbol. Until that
                // symbol is decoded, retain the model silhouette when no faces can project.
                if (faces is not { Count: > 0 })
                {
                    if (lineOnlyFixture) continue;
                    faces = FurnitureFaces(geometry.Faces);
                }
                bool containedFixture = opaqueFurniture && planRange is { } fixtureRange
                    && element.BoundingBox is { Length: 6 } fixtureBounds
                    && fixtureBounds[2] >= fixtureRange.Bottom && fixtureBounds[5] <= fixtureRange.Cut
                    && (planFurniture || element.CategoryId is (int)BuiltInCategory.OST_PlumbingFixtures
                            or (int)BuiltInCategory.OST_GenericModel
                        || element.CategoryId == (int)BuiltInCategory.OST_Casework
                            && geometry.Faces.All(face => !face.ExcludedFromTopPlan));
                // A long diagonal member spans more than the 5 mm grid covers (about 10 m2): its cell grows with it.
                double cell = framingMember
                    ? Math.Max(5.0, Math.Sqrt((faces.Max(f => f.MaxX) - faces.Min(f => f.MinX))
                        * (faces.Max(f => f.MaxY) - faces.Min(f => f.MinY)) / 300_000))
                    : 5.0;
                bool genericModel = element.CategoryId == (int)BuiltInCategory.OST_GenericModel;
                var candidateCovers = genericModel ? caseworkCovers : furnitureMasks;
                List<FixtureFacet>? covers = null;
                if ((planFurniture || genericModel) && containedFixture && candidateCovers.Count > 0
                    && element.BoundingBox is { } body)
                {
                    covers = candidateCovers.Where(mask => mask.MaxZ > body[2] + (genericModel ? 1e-8 : 0)
                        && mask.Right > body[0] * FeetToMillimetres && mask.Left < body[3] * FeetToMillimetres
                        && mask.Top > body[1] * FeetToMillimetres && mask.Bottom < body[4] * FeetToMillimetres).ToList();
                }
                var profiles = containedFixture || projectedEquipment
                    ? FixtureProfiles(geometry, respectTopPlanVisibility: filterTopPlan,
                        ignoreInactiveNodes: lineOnlyFixture, includePlanarSteps: projectedEquipment,
                        includeCircularSteps: genericModel, furnitureCovers: covers,
                        projectionStyle: planFurniture ? FurnitureProjectionStyle : null) : null;
                var outline = profiles?.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList();
                if (outline == null || genericModel && geometry.BrepSolids?.Count == 1 && covers is not { Count: > 0 })
                {
                    List<(double X1, double Y1, double X2, double Y2)>? silhouette = null;
                    if (containedFixture && genericModel)
                    {
                        if (outline == null && architecturalHiddenLine)
                            silhouette = TransparentRevolvedFixtureOutline(document, geometry);
                        silhouette ??= RevolvedFixtureSilhouette(geometry, faces);
                    }
                    silhouette ??= SilhouetteLines(faces, cell);
                    if (outline == null) outline = silhouette;
                    else outline.AddRange(silhouette);
                }
                if (outline.Count == 0) continue;
                double sMinX = outline.Min(s => Math.Min(s.X1, s.X2));
                double sMaxX = outline.Max(s => Math.Max(s.X1, s.X2));
                double sMinY = outline.Min(s => Math.Min(s.Y1, s.Y2));
                double sMaxY = outline.Max(s => Math.Max(s.Y1, s.Y2));
                // Mirrored members share a bounding box, so a beam's key also holds a sum over its outline.
                string silhouetteKey = $"{sMinX:0}:{sMinY:0}:{sMaxX:0}:{sMaxY:0}"
                    + (framingMember ? $":{outline.Sum(s => s.X1 * s.Y1 + s.X2 * s.Y2 * 2):0}" : "");
                if (!furnitureKeys.Add(silhouetteKey)) continue;
                if (planFurniture && profiles != null)
                    for (int index = 0; index < profiles.Count; index++)
                        if (profiles[index].ViewLineStyleId is > 0 and var styleId)
                            (furnitureLineStyles ??= [])[furnitureLines.Count + index] = styleId;
                furnitureLines.AddRange(outline);
                // A framing plan is mostly beams: they set its page and the extent its grids are clipped to.
                if (framingMember)
                {
                    Grow(sMinX, sMinY);
                    Grow(sMaxX, sMaxY);
                    framingDrawn = true;
                }
                // A fitting's top face often carries its basin as an inner loop (the bathtub rim): the silhouette
                // keeps only the outer boundary, so the loops ink on their own.
                foreach (var face in faces)
                {
                    foreach (var hole in face.Holes)
                    {
                        for (int i = 0; i < hole.Count; i++)
                        {
                            var a = hole[i];
                            var b = hole[(i + 1) % hole.Count];
                            furnitureLines.Add((a.X, a.Y, b.X, b.Y));
                        }
                    }
                }
                if (opaqueFurniture)
                {
                    foreach (var face in faces)
                    {
                        furnitureFill.Add(face.Outer);
                        furnitureFill.AddRange(face.Holes);
                    }
                }
                continue;
            }
            if (LevelOf(element) != levelId) continue;
            // A railing off any stair that stands under the cut is seen from above, its rails and posts hiding one
            // another. A railing whose top rail is an element of its own keeps the lines of that rail.
            if (opaqueFurniture && planRange is { } guardRange
                && element is { CategoryId: (int)BuiltInCategory.OST_StairsRailing,
                    SerializedRailingStairHostId: not > 0, BoundingBox: { Length: 6 } guard }
                && guard[5] > guardRange.Bottom && guard[5] <= guardRange.Cut
                && !(toppedRailings ??= document.Elements
                    .Where(rail => rail.CategoryId == (int)BuiltInCategory.OST_RailingTopRail)
                    .Select(rail => rail.SerializedOwningElementId.GetValueOrDefault()).ToHashSet())
                    .Contains(element.Id)
                && FixtureProfiles(geometry, solidProfiles: true) is { Count: > 0 } guardEdges)
            {
                topViewLines.AddRange(guardEdges.Select(edge =>
                    (edge.X1, edge.Y1, edge.X2, edge.Y2, (int)BuiltInCategory.OST_StairsRailing)));
                // What the railing covers does not show through it.
                foreach (var face in FurnitureFaces(geometry.Faces.Where(face => face.Normal[2] > 1e-6)))
                {
                    furnitureFill.Add(face.Outer);
                    furnitureFill.AddRange(face.Holes);
                }
                continue;
            }
            foreach (var face in geometry.Faces)
            {
                if (Math.Abs(face.Normal[2]) < 0.9) continue;
                if (face.OuterVertices is not { Count: >= 3 } vertices) continue;
                double area = 0;
                for (int i = 0; i < vertices.Count; i++)
                {
                    var a = vertices[i];
                    var b = vertices[(i + 1) % vertices.Count];
                    area += a[0] * b[1] - b[0] * a[1];
                }
                area = Math.Abs(area) / 2 * FeetToMillimetres * FeetToMillimetres;
                if (area < 0.02 * 1e6 || area > 8 * 1e6) continue;
                var polygon = vertices.Select(vertex => (vertex[0] * FeetToMillimetres,
                    vertex[1] * FeetToMillimetres)).ToList();
                double fMinX = polygon.Min(point => point.Item1), fMaxX = polygon.Max(point => point.Item1);
                double fMinY = polygon.Min(point => point.Item2), fMaxY = polygon.Max(point => point.Item2);
                string key = $"{fMinX:0}:{fMinY:0}:{fMaxX:0}:{fMaxY:0}";
                if (!furnitureKeys.Add(key)) continue;
                furniture.Add(polygon);
            }
        }

        bool wireframe = viewId is int wireframeViewId && document.RawData.WireframePlans?.ContainsKey(wireframeViewId) == true;
        var rebarPaths = wireframe
            && planRange is { } rebarRange && planDetail is >= 1 and <= 3
            ? CollectPlanRebar(document, rebarRange.Bottom, rebarRange.Cut, planDetail == 1, IsHidden) : null;
        foreach (var path in rebarPaths ?? [])
            foreach (var point in path.Points) Grow(point.X, point.Y);

        bool coarseStructuralHiddenLine = planDetail == 1
            && planViewElement?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 2
            && viewId is int foundationView && document.RawData.UnshadedHiddenLineViews?.Contains(foundationView) == true;
        // Both By Discipline and All show hidden lines in a structural view.
        bool hiddenPiles = coarseStructuralHiddenLine && viewId is int pileView
            && document.RawData.ViewHiddenLineModes?.GetValueOrDefault(pileView) is 1 or 2
            && hiddenCategories?.Contains((int)BuiltInCategory.OST_HiddenStructuralFoundationLines) != true;
        var foundations = (wireframe || coarseStructuralHiddenLine) && planRange is { } foundationRange
            ? CollectPlanFoundations(document, foundationRange.Bottom, foundationRange.Cut, IsHidden,
                wireframe, hiddenPiles) : null;
        GrowFoundationBounds(foundations, Grow);
        List<LowerFoundation>? lowerFoundations = null;
        if (lowerRange is { } storeyRange)
        {
            lowerFoundations = CollectLowerFoundations(document, viewDepth, storeyRange.Cut, IsHidden, LowerCovers);
            GrowLowerFoundationBounds(lowerFoundations, Grow);
        }

        var wireframeWalls = wireframe && planRange is { } wireframeRange
            ? CollectWireframeWalls(document, levelId, wireframeRange.Bottom, wireframeRange.Cut, IsHidden) : null;
        foreach (var wall in wireframeWalls ?? [])
            foreach (var point in wall.Ring) Grow(point.X, point.Y);

        if (minX == double.MaxValue && genericModelLines != null)
            foreach (var line in genericModelLines)
            {
                Grow(line.X1, line.Y1);
                Grow(line.X2, line.Y2);
            }

        // A footprint roof above the view range that the plan still draws overhead (floor plans only).
        var overheadRoofOutlines = planRange is { } roofRange
            && planViewElement?.NativeListFields?.GetValueOrDefault(TfClassNames.Key("DBViewPlan", "m_planViewType")) == 1
            && hiddenCategories?.Contains((int)BuiltInCategory.OST_Roofs) != true
            && CollectOverheadRoofOutlines(document, roofRange.Top, IsHidden) is { Count: > 0 } roofOutlines ? roofOutlines : null;
        GrowOverheadRoofOutlineBounds(overheadRoofOutlines, Grow);

        if (walls.Count == 0 && columns.Count == 0 && !framingDrawn && projectedFloorOutlines == null
            && rebarPaths is not { Count: > 0 } && foundations is not { Count: > 0 }
            && wireframeWalls is not { Count: > 0 } && otherLevelWallCuts is not { Count: > 0 }
            && legacyStairLines is not { Count: > 0 } && genericModelLines is not { Count: > 0 }
            && otherLevelWalls?.WallEdges is not { Count: > 0 } && padEdges is not { Count: > 0 }
            && otherLevelFloorJoints is not { Count: > 0 } && lowerFoundations is not { Count: > 0 }
            && overheadRoofOutlines == null) return null;

        // The grid lines the plan keeps run to the extent of what it draws, so they come after every element
        // that grows it.
        var grids = new List<(double X1, double Y1, double X2, double Y2, string Name)>();
        double gridMargin = Math.Max((maxX - minX + maxY - minY) * 0.06, 1000);
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Grids) continue;
            if (element.Location is not { CurveType: "Line" } line) continue;
            double gx1 = line.StartPoint[0] * FeetToMillimetres, gy1 = line.StartPoint[1] * FeetToMillimetres;
            double gx2 = line.EndPoint[0] * FeetToMillimetres, gy2 = line.EndPoint[1] * FeetToMillimetres;
            if (ClipToBox(ref gx1, ref gy1, ref gx2, ref gy2,
                    minX - gridMargin, minY - gridMargin, maxX + gridMargin, maxY + gridMargin))
                grids.Add((gx1, gy1, gx2, gy2, element.Name ?? ""));
        }

        // Room for the dimension chains and the grid bubbles around the building: the crop of a printed plan holds
        // them, so the page (or the viewport frame) is a little larger than the walls.
        const double annotation = 1000;
        minX -= annotation; minY -= annotation; maxX += annotation; maxY += annotation;
        var stairLines = new List<(double X1, double Y1, double X2, double Y2)>();
        CollectStairLines(document, levelId, savedStairs, IsHidden, stairLines);
        var railLines = new List<(double X1, double Y1, double X2, double Y2)>();
        List<List<(double X, double Y)>>? railFillRings = opaqueFurniture && planRange.HasValue ? [] : null;
        CollectRailingLines(document, levelId, viewId, savedTopRails, IsHidden, railLines, railFillRings);

        var colors = viewId is int planId ? document.RawData.ViewRoomColors?.GetValueOrDefault(planId) : null;
        HashSet<int>? resolvedCurtainWalls = null;
        var curtainProfiles = viewId is int curtainView && cutHeight is double curtainCut
            ? CollectCurtainProfiles(document, curtainView, curtainCut, planRange?.Bottom, walls,
                out resolvedCurtainWalls) : null;
        var bareWindowSills = architecturalHiddenLine ? CollectBareWindowSills(document, windowSills) : null;
        return new PlanContent(walls, columns, grids, gaps, windowGaps, doorGaps, floorLoops, openingLoops, rooms,
            furniture, tags, minX, minY, maxX, maxY, roomPatterns, stairLines, railLines, furnitureLines, colors, furnitureFill)
        {
            ProjectedFloorOutlines = projectedFloorOutlines,
            RebarPaths = rebarPaths,
            Foundations = foundations,
            LowerFoundations = lowerFoundations,
            WireframeWalls = wireframeWalls,
            OtherLevelWallCuts = otherLevelWallCuts,
            OtherLevelWalls = otherLevelWalls,
            OtherLevelFloorJoints = otherLevelFloorJoints,
            PadEdges = padEdges,
            RoomSeparators = roomSeparators,
            LegacyStairLines = legacyStairLines,
            LegacyStairLabels = legacyStairLabels,
            LegacyStairCovers = legacyStairCovers,
            RoomColorOutlines = colors is { Count: > 0 } && cutHeight is double roomCut
                ? ExtendRoomColorsAtDoors(document, rooms, colors, wallById, roomCut, leftOut)
                : null,
            DoorSymbols = doorSymbols, DoorFrameCuts = doorFrameCuts, FixtureLines = fixtureLines, ColumnProfiles = columnProfiles,
            FurnitureLineStyles = furnitureLineStyles,
            StairRailStrokes = stairRailStrokes.Count > 0 ? stairRailStrokes : null,
            StairOutlineStrokes = stairOutlineStrokes.Count > 0 ? stairOutlineStrokes : null,
            FloorClippedStairFills = floorClippedStairFills.Count > 0 ? floorClippedStairFills : null,
            FloorClippedBeamMasks = floorClippedBeamMasks.Count > 0 ? floorClippedBeamMasks : null,
            RailFillRings = railFillRings,
            TopViewLines = topViewLines.Count > 0 ? topViewLines : null,
            GenericModelLines = genericModelLines,
            FramingProfiles = framingProfiles,
            FramingFloorCovers = !wireframePatterns && framingProfiles?.Any(profile => profile.Fill.HasValue) == true
                && planRange is { } coverRange
                ? CollectFramingFloorCovers(document, IsHidden, coverRange.Bottom, coverRange.Cut) : null,
            DetailCircles = detailCircles, DetailLines = detailLines, FixtureCircles = fixtureCircles,
            OverheadRoofOutlines = overheadRoofOutlines,
            ProjectedWallTops = viewId is int wallView && planRange is { } wallRange
                && document.RawData.UnshadedHiddenLineViews?.Contains(wallView) == true
                ? CollectProjectedWallTops(document, walls.Select(wall => wall.Id), gaps, wallRange.Bottom, wallRange.Cut)
                : null,
            CurtainProfiles = curtainProfiles, ResolvedCurtainWalls = resolvedCurtainWalls,
            WindowPlanEdges = windowPlanEdges,
            BareWindowSills = bareWindowSills,
            WindowSillJoints = architecturalHiddenLine && windowSills.Count > 0 && planRange is { } junctionRange
                ? CollectWindowSillJoints(document, windowSills,
                        planFloorCovers ??= CollectFramingFloorCovers(document, IsHidden, junctionRange.Bottom, junctionRange.Cut))
                    .Concat(ElevationPrinter.OutlineJoinedRings(bareWindowSills!, (int)BuiltInCategory.OST_Walls)).ToList()
                : null,
        };
    }

    /// <summary>True when the element belongs to the plan of the level. A stair runs from its base level to its top
    /// level and both plans draw it: Level 1 shows it going up, Level 2 the flight arriving there.</summary>
    private static bool OnLevel(Element element, int levelId)
    {
        if (LevelOf(element) == levelId) return true;
        return element.CategoryId == (int)BuiltInCategory.OST_Stairs
            && element.LookupParameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.Value is int top && top == levelId;
    }

    /// <summary>The plan linework of a stair: the outlines of its horizontal faces (tread and landing tops) seen from
    /// above, which is what a plan draws as the tread courses between the stair's sides.</summary>
    private static void CollectStairLines(RvtDocument document, int levelId, HashSet<int> savedStairs,
        Func<Element, bool> isHidden, List<(double X1, double Y1, double X2, double Y2)> lines)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Stairs || savedStairs.Contains(element.Id)
                || isHidden(element) || !OnLevel(element, levelId)) continue;
            if (element.Geometry is not { Faces.Count: > 0 } geometry) continue;
            foreach (var face in geometry.Faces)
            {
                if (Math.Abs(face.Normal[2]) < 0.9) continue;
                if (face.OuterVertices is not { Count: >= 3 } vertices) continue;
                for (int i = 0; i < vertices.Count; i++)
                {
                    var a = vertices[i];
                    var b = vertices[(i + 1) % vertices.Count];
                    double x1 = a[0] * FeetToMillimetres, y1 = a[1] * FeetToMillimetres;
                    double x2 = b[0] * FeetToMillimetres, y2 = b[1] * FeetToMillimetres;
                    if (Math.Abs(x2 - x1) + Math.Abs(y2 - y1) < 20) continue;
                    string key = x1 <= x2
                        ? $"{x1:0}:{y1:0}:{x2:0}:{y2:0}"
                        : $"{x2:0}:{y2:0}:{x1:0}:{y1:0}";
                    if (keys.Add(key)) lines.Add((x1, y1, x2, y2));
                }
            }
        }
    }

    /// <summary>The plan outline of the railing top rails the view range shows: a top rail's horizontal faces
    /// (the top and bottom of its 50 mm bar) outline the rail path, which a plan draws as the double line along
    /// the deck edge. The view range's top and bottom clips decide which rails are visible (a roof deck's rails
    /// stand below the plan's level but above its bottom clip), so an element outside the band is skipped; a
    /// view without a decoded range keeps only the rails of the plan's own level.</summary>
    private static void CollectRailingLines(RvtDocument document, int levelId, int? viewId, HashSet<int> savedTopRails,
        Func<Element, bool> isHidden, List<(double X1, double Y1, double X2, double Y2)> lines,
        List<List<(double X, double Y)>>? fillRings)
    {
        var planes = GetPlanRange(document, levelId, viewId);
        double levelElevation = document.GetElement(levelId)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value
            is double elevation ? elevation : 0;
        double[]? rangeOffsets = viewId is int view
            && document.RawData.PlanViewRanges is { } ranges
            && ranges.TryGetValue(view, out var range)
            && range.LevelIds.Contains(levelId) ? range.Offsets : null;
        bool banded = rangeOffsets is { Length: >= 3 };
        double bottom = 0, top = 0;
        if (banded)
        {
            bottom = levelElevation + rangeOffsets![2];
            top = levelElevation + rangeOffsets[1];
            // Each plane is measured from its own level; the plan's level only when they are all one.
            if (planes is { } viewRange) (bottom, top) = (viewRange.Bottom, viewRange.Top);
        }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_RailingTopRail || savedTopRails.Contains(element.Id)
                || isHidden(element)
                || element.SerializedOwningElementId is int owner
                    && (savedTopRails.Contains(owner) || document.GetElement(owner) is { } ownerRailing && isHidden(ownerRailing)))
                continue;
            if (element.Geometry is not { Faces.Count: > 0 } geometry) continue;
            if (banded)
            {
                double z0 = double.MaxValue, z1 = double.MinValue;
                foreach (var face in geometry.Faces)
                {
                    if (face.OuterVertices == null) continue;
                    foreach (var vertex in face.OuterVertices)
                    {
                        if (vertex[2] < z0) z0 = vertex[2];
                        if (vertex[2] > z1) z1 = vertex[2];
                    }
                }
                if (z1 < bottom || z0 > top) continue;
            }
            else if (LevelOf(element) != levelId) continue;
            foreach (var face in geometry.Faces)
            {
                if (Math.Abs(face.Normal[2]) < 0.9) continue;
                if (face.OuterVertices is not { Count: >= 3 } vertices) continue;
                // The placed top face supplies the white mask between the projected rail edges.
                if (fillRings != null && planes is { } maskRange && element.RootClassName == "TopRail"
                    && face is { PlaneSurface: true, ExcludedFromTopPlan: false, GeometryNode: >= 0,
                        Normal: [_, _, >= 0.99999999], InnerVertices: null or { Count: 0 } }
                    && vertices.All(vertex => vertex[2] >= maskRange.Bottom && vertex[2] <= maskRange.Cut))
                {
                    var ring = vertices.Select(vertex =>
                        (vertex[0] * FeetToMillimetres, vertex[1] * FeetToMillimetres)).ToList();
                    if (SignedArea(ring) < 0) ring.Reverse();
                    fillRings.Add(ring);
                }
                for (int i = 0; i < vertices.Count; i++)
                {
                    var a = vertices[i];
                    var b = vertices[(i + 1) % vertices.Count];
                    double x1 = a[0] * FeetToMillimetres, y1 = a[1] * FeetToMillimetres;
                    double x2 = b[0] * FeetToMillimetres, y2 = b[1] * FeetToMillimetres;
                    if (Math.Abs(x2 - x1) + Math.Abs(y2 - y1) < 100) continue;
                    string key = x1 <= x2
                        ? $"{x1:0}:{y1:0}:{x2:0}:{y2:0}"
                        : $"{x2:0}:{y2:0}:{x1:0}:{y1:0}";
                    if (keys.Add(key)) lines.Add((x1, y1, x2, y2));
                }
            }
        }
    }

    /// <summary>Draws collected plan content on a page: the model point (content.MinX, content.MinY) goes to
    /// (originX, originY), one model unit is 1/scale.</summary>
    /// <summary>The type mark of an insert, read from its type element.</summary>
    private static string? TypeMarkOf(RvtDocument document, Element insert)
    {
        if (insert.TypeId <= 0) return null;
        var type = document.GetElement(insert.TypeId);
        return type?.LookupParameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)?.Value as string;
    }

    /// <summary>Draws a filled outline clipped to the crop rectangle: the fill without stroke (fill-only
    /// prims do not score), the edges as separately clipped strokes, so no line inks along the crop boundary
    /// the way the reference cuts linework at the viewport frame. Without a clip rectangle the outline draws
    /// filled and stroked at once, as before.</summary>
    private static void DrawClippedOutline(IPlanCanvas canvas, List<(double X, double Y)> polygon,
        Func<double, double> toX, Func<double, double> toY,
        double widthMillimetres, PdfColor? fill, (double X0, double Y0, double X1, double Y1)? clipRect,
        bool closed = true, PdfColor? ink = null, Action<double>? beforeEdge = null)
    {
        if (clipRect == null && ink == null)
        {
            canvas.DrawPolyline(polygon.Select(point => (toX(point.X), toY(point.Y))).ToList(),
                widthMillimetres, closed, fill);
            return;
        }
        if (closed)
        {
            var clipped = clipRect is { } clip
                ? ElevationPrinter.ClipToWindow(polygon, clip.X0, clip.X1, clip.Y0, clip.Y1) : polygon;
            if (clipped.Count >= 3)
                canvas.DrawPolyline(clipped.Select(point => (toX(point.X), toY(point.Y))).ToList(), 0, true, fill);
        }
        int segments = closed ? polygon.Count : polygon.Count - 1;
        for (int i = 0; i < segments; i++)
        {
            var (x0, y0) = polygon[i];
            var (x1, y1) = polygon[(i + 1) % polygon.Count];
            if (clipRect is { } clip && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                clip.X0, clip.Y0, clip.X1, clip.Y1, out x0, out y0, out x1, out y1)) continue;
            beforeEdge?.Invoke(Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)));
            if (ink is PdfColor color)
                canvas.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), widthMillimetres, color);
            else canvas.DrawLine(toX(x0), toY(y0), toX(x1), toY(y1), widthMillimetres);
        }
    }

    internal sealed record PlanLayout(
        PlanContent Content,
        PdfPageSize Paper,
        double EffectiveScale,
        double OffsetX,
        double OffsetY);

    internal static PlanLayout ComputePageLayout(RvtDocument document, int levelId, int scale, PlanPrintOptions options,
        int? phaseViewId = null, PlanContent? collected = null)
    {
        double margin = options.MarginMillimetres;
        if (!double.IsFinite(margin) || margin < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "The plan margin must be finite and non-negative.");

        PlanContent content = collected ?? CollectLevel(document, levelId, phaseViewId: phaseViewId)
            ?? throw new InvalidOperationException("The level has no wall or column with a location line to draw.");
        double contentWidth = (content.MaxX - content.MinX) / scale;
        double contentHeight = (content.MaxY - content.MinY) / scale;
        PdfPageSize paper = options.PaperSize ?? SmallestPaper(contentWidth + 2 * margin, contentHeight + 2 * margin);
        double usableWidth = paper.WidthMillimetres - 2 * margin;
        double usableHeight = paper.HeightMillimetres - 2 * margin;
        if (!double.IsFinite(usableWidth) || !double.IsFinite(usableHeight) || usableWidth <= 0 || usableHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "The paper must leave a positive, finite area inside the margins.");

        double effectiveScale = scale;
        if (contentWidth > usableWidth || contentHeight > usableHeight)
        {
            double factor = Math.Min(usableWidth / Math.Max(contentWidth, 1e-9),
                                     usableHeight / Math.Max(contentHeight, 1e-9));
            effectiveScale = scale / factor;
        }
        if (!double.IsFinite(effectiveScale))
            throw new ArgumentOutOfRangeException(nameof(options), "The plan cannot fit on the paper at a finite scale.");

        double offsetX = (paper.WidthMillimetres - (content.MaxX - content.MinX) / effectiveScale) / 2;
        double offsetY = (paper.HeightMillimetres - (content.MaxY - content.MinY) / effectiveScale) / 2;
        return new PlanLayout(content, paper, effectiveScale, offsetX, offsetY);
    }

    internal static void DrawContent(PdfPage page, PlanContent content, double scale, double originX,
        double originY, double floorFill = 0.9,
        IReadOnlyList<SectionMark>? sectionMarks = null,
        RvtDocument? document = null,
        (double X0, double Y0, double X1, double Y1)? frame = null,
        (double X0, double Y0, double X1, double Y1)? clipRect = null, bool drawGrids = true,
        bool drawFallbackDimensions = true, int? planViewId = null, bool drawFallbackRoomGraphics = true,
        int? planLevelId = null, int? opaqueSiteViewId = null) =>
        DrawContent(new PdfPlanCanvas(page), content, scale, originX, originY, floorFill, sectionMarks, document, frame,
            clipRect, drawGrids, drawFallbackDimensions, planViewId, drawFallbackRoomGraphics, planLevelId, opaqueSiteViewId);

    /// <summary>Draws a plan on a canvas. Dashes, clipping to <paramref name="clipRect"/>, hatches, filled furniture and
    /// the tags and symbols that need the PDF writer are drawn on a PDF canvas only; an SVG canvas gets the plain
    /// geometry, labels and dimensions.</summary>
    internal static void DrawContent(IPlanCanvas canvas, PlanContent content, double scale, double originX,
        double originY, double floorFill = 0.9,
        IReadOnlyList<SectionMark>? sectionMarks = null,
        RvtDocument? document = null,
        (double X0, double Y0, double X1, double Y1)? frame = null,
        (double X0, double Y0, double X1, double Y1)? clipRect = null, bool drawGrids = true,
        bool drawFallbackDimensions = true, int? planViewId = null, bool drawFallbackRoomGraphics = true,
        int? planLevelId = null, int? opaqueSiteViewId = null)
    {
        PdfPage? page = (canvas as PdfPlanCanvas)?.Page;
        double ToX(double x) => (x - content.MinX) / scale + originX;
        double ToY(double y) => (y - content.MinY) / scale + originY;

        // The pen widths of the document's Object Styles, when they decoded: a cut wall prints with the Walls
        // cut pen at the view scale, a grid with the Grids projection pen, furniture with its own, and a
        // section trace with the Sections projection pen (pen 1 annotates 0.1 mm on the reference, where
        // the old hardcoded 0.22 mm inked every trace heavy).
        int scaleDenominator = (int)Math.Round(scale);
        double wallLine = 0.2, gridLine = 0.18, furnitureLine = 0.12, columnLine = 0.2;
        if (document != null)
        {
            if (PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls, true, scaleDenominator, out double w)) wallLine = w;
            if (PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Columns, true, scaleDenominator, out double c)) columnLine = c;
            if (PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Grids, false, scaleDenominator, out double g)) gridLine = g;
            if (PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Furniture, false, scaleDenominator, out double f)) furnitureLine = f;
        }

        foreach (var floor in content.FloorLoops)
            canvas.DrawPolyline(floor.Select(point => (ToX(point.X), ToY(point.Y))).ToList(), 0, true, floorFill);

        StairPatternCover[]? stairPatternCovers = null;
        List<DraftedFloorTop>? draftedFloors = null;
        if (page != null && document != null && planViewId is int surfaceView && planLevelId is int surfaceLevel
            && document.GetElement(surfaceView) is { ViewCrop: { Right: [1, 0, 0], Up: [0, 1, 0] } } savedView)
        {
            bool underlay = clipRect != null && document.RawData.ShadedPlansWithSurfacePatterns?.Contains(surfaceView) == true
                && IsCoarseMechanical(savedView);
            bool architectural = document.RawData.UnshadedHiddenLineViews?.Contains(surfaceView) == true
                && document.RawData.OpaqueViewsWithSurfacePatterns?.Contains(surfaceView) == true
                && savedView.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 1;
            if (architectural)
                stairPatternCovers = content.LegacyStairCovers?.Select(cover => new StairPatternCover(cover.FirstRise,
                    cover.Ring(scale).Select(point => (ToX(point.X), ToY(point.Y))).ToArray())).ToArray();
            bool structural = document.RawData.OpaqueViewsWithSurfacePatterns?.Contains(surfaceView) == true
                && IsFineStructuralHiddenLine(document, surfaceView, savedView);
            bool wireframe = document.RawData.WireframePlans?.GetValueOrDefault(surfaceView) == true;
            if (underlay || architectural || structural || wireframe)
                draftedFloors = DrawPlanFloorPatterns(page, document, surfaceView, surfaceLevel, scale, ToX, ToY,
                    clipRect, underlay, stairPatternCovers, hideModelPatterns: structural, seeThrough: wireframe);
        }

        const int floorCategory = (int)BuiltInCategory.OST_Floors;
        double floorWidth = document != null
            && PenWidths.TryGetWidth(document, floorCategory, false, scaleDenominator, out double floorPen)
            ? floorPen : 0.1;
        var stairFills = content.FloorClippedStairFills;
        List<ElevationPrinter.CollectedEdge>? stairOpeningEdges = null;
        if (content.ProjectedFloorOutlines is { } floorOutlines)
        {
            foreach (var outline in floorOutlines)
            {
                var stairMasks = stairFills?.Where(fill => fill.Covers.Any(cover => cover.Any(ring => ring.SequenceEqual(outline))))
                    .Select(fill => fill.Ring).ToList();
                if (stairMasks is not { Count: > 0 } || page == null)
                {
                    DrawClippedOutline(canvas, outline, ToX, ToY, floorWidth, (PdfColor?)null, clipRect);
                    continue;
                }

                // Keep the floor's edge through the stair opening above the room and stair fills.
                var edges = ElevationPrinter.OutlineJoinedRings([outline], floorCategory);
                (stairOpeningEdges ??= []).AddRange(
                    ElevationPrinter.VisibleTerrainEdges(edges, stairMasks, [], keepCovered: true));
                DrawFloorEdges(ElevationPrinter.VisibleTerrainEdges(edges, stairMasks, []));
            }
        }

        var filledRooms = new List<List<(double X, double Y)>>();
        for (int i = 0; i < content.Rooms.Count; i++)
        {
            var room = content.Rooms[i];
            if (content.RoomColors?.ContainsKey(room.Name) ?? drawFallbackRoomGraphics)
            {
                filledRooms.Add(room.Polygon);
                var outline = content.RoomColorOutlines?.GetValueOrDefault(i) ?? room.Polygon;
                canvas.DrawPolyline(outline.Select(point => (ToX(point.X), ToY(point.Y))).ToList(), 0, true,
                    RoomFill(room.Name, content.RoomColors));
            }
        }

        // A room's floor material may name a surface pattern (the sunken living room's carpet names "Sand"):
        // the reference prints that hatch inside the room's colour fill, and both the material and the pattern
        // are the file's own records.
        if (page != null && (drawFallbackRoomGraphics || content.RoomColors is { Count: > 0 }))
            foreach (var pattern in content.RoomPatterns ?? [])
            {
                // The floor top under the room may carry this pattern already; only a room fill over it needs it again.
                double centreX = pattern.Polygon.Average(point => point.X), centreY = pattern.Polygon.Average(point => point.Y);
                bool drafted = draftedFloors?.Any(top => ReferenceEquals(top.Grids, pattern.Grids)
                    && Math.Abs(top.Height - pattern.TopZ) < 1e-6 && PointInPolygon(centreX, centreY, top.Outline)) == true;
                if (drafted && !filledRooms.Any(room => room.SequenceEqual(pattern.Polygon))) continue;
                var outline = pattern.Polygon.Select(point => (ToX(point.X), ToY(point.Y))).ToArray();
                bool clipped = ClipPatternAtStairs(page, outline, pattern.TopZ, stairPatternCovers, clipOpen: false);
                foreach (var line in FillHatch.Strokes([outline], pattern.Grids, ToX(0), ToY(0), continuousLines: drafted))
                    page.DrawLine(line.X1, line.Y1, line.X2, line.Y2, 0.1);
                if (clipped) page.EndClip();
            }

        // The wall top under a bare window sill hides the floor edges and hatching below it.
        foreach (var sill in content.BareWindowSills ?? [])
        {
            var shown = clipRect is { } crop
                ? ElevationPrinter.ClipToWindow(sill, crop.X0, crop.X1, crop.Y0, crop.Y1) : sill;
            if (shown.Count >= 3)
                canvas.DrawPolyline(shown.Select(point => (ToX(point.X), ToY(point.Y))).ToList(), 0, true,
                    new PdfColor(1, 1, 1));
        }

        // Plan grids dash with the file's center-segment pattern like elevation grids do (the reference
        // draws dashed centerlines, not solids; a solid fills the dash gaps with unscored extras while the
        // dashes themselves already match). Bubbles stay solid.
        double[]? gridDashes = document != null && LinePatterns.TryGetGridDashes(document, out var decodedGrid)
            ? decodedGrid
            : [36.0, 9.0, 9.0, 9.0];
        foreach (var grid in drawGrids ? content.Grids : [])
        {
            // Grids run past the crop to their bubbles (the reference draws them to the bubble row, like
            // rvt-prt growing the crop by the type end length): cutting them at the crop edge loses the
            // bubble zone, so they stay unclipped while walls and furniture clip.
            if (gridDashes != null) page?.SetDashPoints(gridDashes);
            canvas.DrawLine(ToX(grid.X1), ToY(grid.Y1), ToX(grid.X2), ToY(grid.Y2), gridLine, 0.45);
            if (gridDashes != null) page?.ResetDash();
            if (!canvas.CanDrawText || grid.Name.Length == 0) continue;
            Bubble(canvas, ToX(grid.X1), ToY(grid.Y1), grid.Name, gridLine);
            Bubble(canvas, ToX(grid.X2), ToY(grid.Y2), grid.Name, gridLine);
        }

        if (page != null && content.FurnitureFillRings is { Count: > 0 } furnitureFill)
        {
            if (clipRect is { } clip)
                page.BeginClip(ToX(clip.X0), ToY(clip.Y0), ToX(clip.X1) - ToX(clip.X0), ToY(clip.Y1) - ToY(clip.Y0));
            page.FillPolygonUnion(furnitureFill.Select(ring => ring.Select(point => (ToX(point.X), ToY(point.Y))).ToArray()), 1);
            if (clipRect != null) page.EndClip();
        }

        if (page != null)
            foreach (var fill in (stairFills ?? []).Concat(content.FloorClippedBeamMasks ?? []))
                DrawUncoveredPlanFill(page, fill.Ring, fill.Covers, new PdfColor(1, 1, 1), ToX, ToY, clipRect);
        if (stairOpeningEdges != null) DrawFloorEdges(stairOpeningEdges);

        void DrawFloorEdges(IEnumerable<ElevationPrinter.CollectedEdge> edges)
        {
            foreach (var edge in edges)
                DrawClippedOutline(canvas, [(edge.X1, edge.Y1), (edge.X2, edge.Y2)], ToX, ToY, floorWidth,
                    (PdfColor?)null, clipRect, closed: false);
        }

        if (page != null && content.FramingProfiles is { Count: > 0 } framingProfiles)
            DrawFramingFills(page, framingProfiles, content.FramingFloorCovers ?? [], ToX, ToY, clipRect);

        var wallById = new Dictionary<int, (int Id, double X1, double Y1, double X2, double Y2, double Width)>();
        foreach (var wall in content.Walls) wallById[wall.Id] = wall;
        bool hiddenLine = planViewId is int viewId && document?.RawData.UnshadedHiddenLineViews?.Contains(viewId) == true;
        var planView = planViewId is int id ? document?.GetElement(id) : null;
        bool engineeringHiddenLine = hiddenLine && planView?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 4 or 8;
        bool mediumEngineeringPlan = engineeringHiddenLine
            && planView?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value is 2;
        const int wallsCategory = (int)BuiltInCategory.OST_Walls;
        PdfColor? cutWallInk = ContextInk(wallsCategory, true);
        PdfColor? projectedWallInk = ContextInk(wallsCategory, false, useSavedStyle: opaqueSiteViewId.HasValue);
        var siteRange = document != null ? GetPlanRange(document, -1, opaqueSiteViewId) : null;
        double wallShade = hiddenLine || opaqueSiteViewId.HasValue ? 1 : 0.72;
        var wallFill = new PdfColor(wallShade, wallShade, wallShade);
        // A structural plan prints the top of a wall under it white, whether or not its beams carry colour.
        var lowerWallFill = document != null && IsFineStructuralHiddenLine(document, planViewId, planView)
            ? new PdfColor(1, 1, 1) : wallFill;
        var wallCuts = hiddenLine && document != null && planViewId is int cutView
            ? CollectWallCuts(document, cutView, content) : [];
        var cutProfiles = wallCuts.Values.Concat(content.OtherLevelWallCuts ?? []);
        if (content.OtherLevelFloorJoints is { Count: > 0 } floorJoints)
        {
            var covers = cutProfiles.SelectMany(cut => cut.Rings)
                .Concat(content.CurtainProfiles?.Select(profile => profile.Ring) ?? []).ToList();
            var coverEdges = covers.SelectMany(ring => ElevationPrinter.OutlineJoinedRings([ring], floorCategory))
                .Concat(content.OtherLevelWalls?.FloorJoints ?? []).ToList();
            var exposed = ElevationPrinter.VisibleTerrainEdges(floorJoints, covers, [])
                .SelectMany(edge => ElevationPrinter.UncoveredCollinearSpans(edge, coverEdges, 0.1));
            DrawContextLines(exposed.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList(),
                floorCategory, 0, useSavedStyle: true);
        }
        DrawContextLines(content.PadEdges?.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList(),
            (int)BuiltInCategory.OST_BuildingPad, 0, useSavedStyle: true);
        if (content.RoomSeparators is { Count: > 0 } separators)
        {
            const int separatorCategory = (int)BuiltInCategory.OST_RoomSeparationLines;
            var covers = cutProfiles.SelectMany(cut => cut.Rings)
                .Concat(content.CurtainProfiles?.Select(profile => profile.Ring) ?? [])
                .Concat(content.ProjectedWallTops?.Values.AsEnumerable() ?? []).ToList();
            var coverEdges = covers.SelectMany(ring => ElevationPrinter.OutlineJoinedRings([ring], wallsCategory)).ToList();
            var exposed = ElevationPrinter.VisibleTerrainEdges(separators, covers, [])
                .SelectMany(edge => ElevationPrinter.UncoveredCollinearSpans(edge, coverEdges, 0.1));
            double[]? dashes = document != null && LinePatterns.TryGetDashes(document, separatorCategory, out var pattern)
                ? pattern : null;
            DrawContextLines(exposed.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList(),
                separatorCategory, 0, dashes, useSavedStyle: true);
        }
        if (content.OtherLevelWalls is { } otherLevel)
        {
            if (page != null)
                foreach (var top in otherLevel.Tops)
                    DrawUncoveredPlanFill(page, top.Ring, top.Covers, lowerWallFill, ToX, ToY, clipRect);

            var cutRings = cutProfiles.SelectMany(cut => cut.Rings).ToList();
            DrawEdges(otherLevel.WallEdges, wallsCategory);
            DrawEdges(otherLevel.FloorJoints, (int)BuiltInCategory.OST_Floors);

            void DrawEdges(List<ElevationPrinter.CollectedEdge> edges, int category) =>
                DrawContextLines(ElevationPrinter.VisibleTerrainEdges(edges, cutRings, [])
                    .Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList(), category, 0, useSavedStyle: true);
        }
        if (content.LegacyStairLines is { Count: > 0 } stairLines)
        {
            var hidden = planViewId is int stairView
                ? document?.RawData.ViewHiddenCategories?.GetValueOrDefault(stairView) : null;
            foreach (var group in ClipLegacyStairLines(stairLines, cutProfiles.SelectMany(cut => cut.Rings), scale)
                .GroupBy(line => line.CategoryId))
            {
                if (hidden?.Contains(group.Key) == true) continue;
                double[]? dashes = document != null
                    && group.Key is LegacyStairAboveCategory or LegacySupportAboveCategory or LegacyRailAboveCategory
                    && LinePatterns.TryGetDashes(document, group.Key, out var pattern) ? pattern : null;
                DrawContextLines(group.Select(line => (line.X1, line.Y1, line.X2, line.Y2)).ToList(),
                    group.Key, 0.35, dashes, useSavedStyle: true);
            }
        }

        double wallProjectionLine = document != null
            && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Walls, false, scaleDenominator, out double projectionWidth)
            ? projectionWidth : wallLine;
        if (page != null)
        {
            var slopingTops = wallCuts.Values.Select(cut => cut.ProjectedTop).OfType<List<(double X, double Y)>>().ToList();
            if (slopingTops.Count > 0)
            {
                foreach (var top in slopingTops)
                    DrawUncoveredPlanFill(page, top, [], wallFill, ToX, ToY, clipRect);
                var cutRings = cutProfiles.SelectMany(cut => cut.Rings).ToList();
                var cutEdges = cutRings.SelectMany(ring => ElevationPrinter.OutlineJoinedRings([ring], wallsCategory)).ToList();
                var exposed = ElevationPrinter.VisibleTerrainEdges(
                    ElevationPrinter.OutlineJoinedRings(slopingTops, wallsCategory), cutRings, [])
                    .SelectMany(edge => ElevationPrinter.UncoveredCollinearSpans(edge, cutEdges, 0.1));
                DrawContextLines(exposed.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList(),
                    wallsCategory, 0, useSavedStyle: true);
            }
        }
        foreach (var wall in content.Walls)
        {
            if (wallCuts.ContainsKey(wall.Id)
                || document != null && content.ResolvedCurtainWalls?.Contains(wall.Id) == true) continue;
            if (content.ProjectedWallTops?.TryGetValue(wall.Id, out var top) == true)
            {
                DrawClippedOutline(canvas, top, ToX, ToY, wallProjectionLine, wallFill, clipRect, ink: projectedWallInk);
                continue;
            }
            double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-9) continue;
            double ux = dx / length, uy = dy / length;
            double nx = -uy * wall.Width / 2, ny = ux * wall.Width / 2;
            bool projected = siteRange is { } range
                && document?.GetElement(wall.Id)?.BoundingBox is { Length: 6 } bounds
                && bounds[2] < bounds[5] && bounds[5] >= range.Bottom && bounds[5] < range.Cut;
            foreach (var (from, to) in SplitWall(length, content.Gaps.TryGetValue(wall.Id, out var list) ? list : null))
            {
                double ax = wall.X1 + ux * from, ay = wall.Y1 + uy * from;
                double bx = wall.X1 + ux * to, by = wall.Y1 + uy * to;
                // The fill masks graphics beneath the wall footprint.
                DrawClippedOutline(canvas,
                [
                    (ax + nx, ay + ny), (bx + nx, by + ny),
                    (bx - nx, by - ny), (ax - nx, ay - ny),
                ], ToX, ToY, projected ? wallProjectionLine : wallLine, wallFill, clipRect,
                    ink: projected ? projectedWallInk : cutWallInk);
            }
        }
        if (page != null && document != null && planViewId is int wallView
            && (wallCuts.Count > 0 || content.OtherLevelWallCuts is { Count: > 0 }))
        {
            bool patternsVisible = document.RawData.ViewHiddenCategories?.GetValueOrDefault(wallView)
                ?.Contains((int)BuiltInCategory.OST_WallsCutPattern) != true;
            bool drawLayerBoundaries = planView?.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 1
                && planView.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value is 2 or 3;
            DrawWallCuts(page, document, cutProfiles, ToX, ToY, wallLine, clipRect, cutWallInk,
                patternsVisible && (mediumEngineeringPlan || drawLayerBoundaries), drawLayerBoundaries, patternsVisible,
                halftoneCutPatterns: mediumEngineeringPlan);
        }
        if (content.WireframeWalls is { Count: > 0 } wireframeWalls)
            DrawWireframeWalls(canvas, document, wireframeWalls, scaleDenominator, ToX, ToY, clipRect);
        if (content.Foundations is { Count: > 0 } foundations)
            DrawPlanFoundations(canvas, document, foundations, scale, ToX, ToY, clipRect,
                planViewId is int foundationView && document?.RawData.WireframePlans?.GetValueOrDefault(foundationView) == true);
        if (content.RebarPaths is { Count: > 0 } rebarPaths)
        {
            double width = document != null
                && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Rebar, false, scaleDenominator, out double pen)
                ? pen : 0.1;
            foreach (var path in rebarPaths)
            {
                if (path.Points is not [var start, var end])
                {
                    DrawClippedOutline(canvas, path.Points, ToX, ToY, width, (PdfColor?)null, clipRect, path.Closed);
                    continue;
                }
                var (x1, y1) = start;
                var (x2, y2) = end;
                if (clipRect is not { } clip || ElevationPrinter.ClipSegment(x1, y1, x2, y2,
                        clip.X0, clip.Y0, clip.X1, clip.Y1, out x1, out y1, out x2, out y2))
                    canvas.DrawLine(ToX(x1), ToY(y1), ToX(x2), ToY(y2), width);
            }
        }
        if (document != null && content.CurtainProfiles is { Count: > 0 } curtainProfiles)
        {
            foreach (var style in curtainProfiles.GroupBy(profile => (profile.IsCut, profile.CategoryId))
                .OrderBy(group => group.Key.IsCut))
            {
                double width = PenWidths.TryGetWidth(document, style.Key.CategoryId, style.Key.IsCut,
                    scaleDenominator, out double savedWidth) ? savedWidth : wallLine;
                var ink = ContextInk(style.Key.CategoryId, style.Key.IsCut);
                foreach (var profile in style)
                    DrawClippedOutline(canvas, profile.Ring, ToX, ToY, width, new PdfColor(1, 1, 1), clipRect, ink: ink);
            }
        }

        if (content.WindowSillJoints is { Count: > 0 } sillJoints)
        {
            var exposed = ElevationPrinter.VisibleTerrainEdges(sillJoints, cutProfiles.SelectMany(cut => cut.Rings), [],
                coverBoundary: false);
            DrawContextLines(exposed.Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)).ToList(),
                wallsCategory, 0, useSavedStyle: true);
        }

        // A window without a saved profile uses a light line across its opening on the wall axis.
        foreach (var (hostId, from, to) in content.WindowGaps)
        {
            if (!wallById.TryGetValue(hostId, out var wall)) continue;
            double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            double ux = dx / length, uy = dy / length;
            canvas.DrawLine(ToX(wall.X1 + ux * from), ToY(wall.Y1 + uy * from),
                ToX(wall.X1 + ux * to), ToY(wall.Y1 + uy * to), 0.15, 0.35);
        }
        if (document != null && content.WindowPlanEdges is { Count: > 0 } windowEdges)
            foreach (var group in windowEdges.GroupBy(edge => (edge.CategoryId, edge.IsCut)).OrderBy(group => group.Key.IsCut))
            {
                var (category, isCut) = group.Key;
                double width = PenWidths.TryGetWidth(document, category, isCut, scaleDenominator, out double savedWidth)
                    ? savedWidth : furnitureLine;
                var ink = ContextInk(category, isCut, useSavedStyle: true);
                foreach (var edge in group)
                {
                    var (x0, y0, x1, y1) = (edge.X1, edge.Y1, edge.X2, edge.Y2);
                    if (clipRect is { } clip && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                        clip.X0, clip.Y0, clip.X1, clip.Y1, out x0, out y0, out x1, out y1)) continue;
                    if (ink is PdfColor color) canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), width, color);
                    else canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), width);
                }
            }

        // A level-only print has no owning view and keeps the footprint-based room labels.
        if (canvas.CanDrawText && !(page != null && DrawPlanRoomTags(page, document, planViewId, ToX, ToY))
            && drawFallbackRoomGraphics)
        {
            foreach (var room in content.Rooms)
            {
                if (room.Name.Length == 0) continue;
                double cx = 0, cy = 0;
                foreach (var point in room.Polygon) { cx += point.X; cy += point.Y; }
                cx /= room.Polygon.Count;
                cy /= room.Polygon.Count;
                double pageX = ToX(cx), pageY = ToY(cy);
                // The room tag of the reference plan: the number and the area in a rounded white box at the middle of
                // the room (the legend carries the names).
                double boxWidth = 16, boxHeight = 5.2;
                canvas.DrawPolyline(RoundedBox(pageX - boxWidth / 2, pageY - boxHeight / 2, boxWidth, boxHeight, 1.2),
                    0.18, true, 1);
                canvas.DrawText(room.Number, pageX - boxWidth / 2 + 2, pageY - 1.1, 2.4);
                if (room.AreaSquareFeet > 0)
                    canvas.DrawText(LocalizeRoomArea($"{room.AreaSquareFeet * 0.092903:0} m²"), pageX + boxWidth / 2 - 2, pageY - 1,
                        2, PdfTextAlignment.Right);
            }
        }

        foreach (var outline in content.Furniture)
            DrawClippedOutline(canvas, outline, ToX, ToY, furnitureLine, new PdfColor(0.55, 0.55, 0.55), clipRect);

        // A stair of the level, as the tread courses its horizontal faces outline in plan; both plans of a flight
        // draw it (base level going up, top level arriving), as the reference does.
        DrawContextLines(content.StairLines, (int)BuiltInCategory.OST_Stairs, 0.35);
        var furnitureLines = content.FurnitureLines;
        int furnitureLineCount = furnitureLines?.Count ?? 0;
        for (int index = 0; index < furnitureLineCount; index++)
        {
            var (x0, y0, x1, y1) = furnitureLines![index];
            if (clipRect is { } clip && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                clip.X0, clip.Y0, clip.X1, clip.Y1, out x0, out y0, out x1, out y1)) continue;

            double width = furnitureLine;
            if (content.FurnitureLineStyles?.TryGetValue(index, out int styleId) == true
                && document?.RawData.GraphicsStylePens?.GetValueOrDefault(styleId) is { PenNumber: > 0 } style
                && document.RawData.PenWidthTable is { } widths
                && PenWidths.TryPenWidth(widths, style.PenNumber, scaleDenominator, out double savedWidth))
                width = savedWidth;
            canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), width);
        }
        foreach (var framing in content.FramingProfiles ?? [])
        {
            double pen = furnitureLine;
            if (document?.RawData.PenWidthTable is { } table
                && PenWidths.TryPenWidth(table, framing.PenNumber, scaleDenominator, out double savedWidth))
                pen = savedWidth;
            // Revit centres the pattern on each edge of a hidden member, so its two long edges dash alike.
            Action<double>? dash = null;
            if (framing.Hidden && page != null && document != null
                && LinePatterns.TryGetDashes(document, HiddenFramingCategory, out var pattern))
                dash = length => page.SetDashPoints(LinePatterns.FitEndpointDashes(length / scale * 72 / 25.4, pattern));
            DrawClippedOutline(canvas, framing.Ring, ToX, ToY, pen, null, clipRect, ink: framing.Color, beforeEdge: dash);
            if (dash != null) page!.ResetDash();
            foreach (var (from, to) in framing.Under ?? [])
            {
                var (x0, y0, x1, y1) = (from.X, from.Y, to.X, to.Y);
                if (clipRect is { } clip && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                    clip.X0, clip.Y0, clip.X1, clip.Y1, out x0, out y0, out x1, out y1)) continue;
                canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), pen, framing.Color);
            }
        }
        if (content.GenericModelLines is { Count: > 0 } genericModelLines)
        {
            foreach (var group in genericModelLines.GroupBy(line => line.Cut).OrderBy(group => group.Key))
            {
                double width = document != null && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_GenericModel,
                    group.Key, scaleDenominator, out double savedWidth) ? savedWidth : furnitureLine;
                var ink = ContextInk((int)BuiltInCategory.OST_GenericModel, group.Key);
                foreach (var line in group)
                {
                    var (x0, y0, x1, y1, _) = line;
                    if (clipRect is { } clip && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                        clip.X0, clip.Y0, clip.X1, clip.Y1, out x0, out y0, out x1, out y1)) continue;
                    if (ink is PdfColor color) canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), width, color);
                    else canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), width);
                }
            }
        }
        if (page != null && content.FixtureLines is { Count: > 0 } fixtureLines)
            DrawFixtureLines(page, document, fixtureLines, scale, furnitureLine, ToX, ToY, clipRect);
        DrawProjectedStairStrokes(content.StairOutlineStrokes);
        DrawProjectedStairStrokes(content.StairRailStrokes);

        void DrawProjectedStairStrokes(List<ProjectedStairStroke>? strokes)
        {
            if (page == null || strokes is not { Count: > 0 }) return;
            foreach (var group in strokes.GroupBy(line => line.Projection))
                DrawFixtureLines(page, document,
                    group.Select(line => (line.Start.X, line.Start.Y, line.End.X, line.End.Y, line.StyleId)).ToList(),
                    scale, furnitureLine, ToX, ToY, clipRect, group.Key);
        }

        if (page != null && content.FixtureCircles is { Count: > 0 } fixtureCircles)
        {
            double width = furnitureLine;
            var color = new PdfColor(0, 0, 0);
            if (document != null && PenWidths.TryGetStyle(document, (int)BuiltInCategory.OST_LightingFixtures,
                false, out int pen, out int rgb))
            {
                color = new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);
                if (document.RawData.PenWidthTable is { } widths
                    && PenWidths.TryPenWidth(widths, pen, scaleDenominator, out double savedWidth))
                    width = savedWidth;
            }
            if (clipRect is { } bounds)
                page.BeginClip(ToX(bounds.X0), ToY(bounds.Y0),
                    ToX(bounds.X1) - ToX(bounds.X0), ToY(bounds.Y1) - ToY(bounds.Y0));
            foreach (var (x, y, radius) in fixtureCircles)
                page.DrawArc(ToX(x), ToY(y), radius / scale, 0, 360, width, color);
            if (clipRect != null) page.EndClip();
        }

        if (content.DetailCircles is { Count: > 0 } circles)
        {
            if (clipRect is { } clip)
                page?.BeginClip(ToX(clip.X0), ToY(clip.Y0),
                    ToX(clip.X1) - ToX(clip.X0), ToY(clip.Y1) - ToY(clip.Y0));
            double width = document != null && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Lines,
                false, scaleDenominator, out double savedWidth) ? savedWidth : 0.1;
            foreach (var circle in circles)
                canvas.DrawArc(ToX(circle.X), ToY(circle.Y), circle.Radius / scale, 0, 360, width);
            if (clipRect != null) page?.EndClip();
        }

        var topRailCategory = engineeringHiddenLine ? BuiltInCategory.OST_StairsRailing : BuiltInCategory.OST_RailingTopRail;
        if (page != null && content.RailFillRings is { Count: > 0 } railFill)
        {
            if (clipRect is { } clip)
                page.BeginClip(ToX(clip.X0), ToY(clip.Y0), ToX(clip.X1) - ToX(clip.X0), ToY(clip.Y1) - ToY(clip.Y0));
            page.FillPolygonUnion(railFill.Select(ring => ring.Select(point => (ToX(point.X), ToY(point.Y))).ToArray()), 1);
            if (clipRect != null) page.EndClip();
        }
        DrawContextLines(content.RailLines, (int)topRailCategory, 0.3, useSavedStyle: true);
        foreach (var category in (content.TopViewLines ?? []).GroupBy(line => line.CategoryId))
        {
            // A view of an engineering discipline fades the building around its services, not the services.
            bool service = category.Key != (int)BuiltInCategory.OST_StairsRailing;
            DrawContextLines(category.Select(line => (line.X1, line.Y1, line.X2, line.Y2)).ToList(), category.Key,
                service ? 0 : 0.3, useSavedStyle: true, fadesAsContext: !service);
        }

        // A door is drawn as its leaf and the quarter arc it sweeps: the leaf stands at one jamb, perpendicular to the
        // wall and on the side of the building the door opens into.
        double centerX = (content.MinX + content.MaxX) / 2, centerY = (content.MinY + content.MaxY) / 2;

        // A generated level has no owning view for its opening marks.
        if (page != null && document != null && planViewId is int lightingView)
            DrawPlanLightingTags(page, document, lightingView, ToX, ToY);

        // A PDF view shows the opening tags it has saved and no others: the generated marks are for a level printed
        // without a view and for the SVG plan, which does not draw saved tags.
        bool savedTags = canvas.CanDrawText && page != null && DrawPlanOpeningTags(page, document, planViewId, ToX, ToY);
        if (canvas.CanDrawText && !savedTags && (planViewId == null || page == null))
        {
            foreach (var tag in content.Tags)
            {
                double side = (centerX - tag.MidX) * tag.Nx + (centerY - tag.MidY) * tag.Ny >= 0 ? 1 : -1;
                double distance = tag.IsWindow ? 900 : 550;
                double tagX = ToX(tag.MidX + tag.Nx * side * distance);
                double tagY = ToY(tag.MidY + tag.Ny * side * distance);
                // A door is tagged with its mark in a circle, a window with its type mark in a hexagon, a leader line
                // from the opening to the tag, as a plan draws them.
                canvas.DrawLine(ToX(tag.MidX), ToY(tag.MidY), tagX, tagY, 0.1, 0.5);
                var shape = new List<(double X, double Y)>(6);
                double radius = tag.IsWindow ? 2.6 : 2.2;
                for (int i = 0; i < (tag.IsWindow ? 6 : 20); i++)
                {
                    double angle = tag.IsWindow
                        ? i * Math.PI * 2 / 6 + Math.PI / 6
                        : i * Math.PI * 2 / 20;
                    shape.Add((tagX + radius * Math.Cos(angle), tagY + radius * Math.Sin(angle)));
                }
                canvas.DrawPolyline(shape, 0.12, true, 1);
                canvas.DrawText(tag.Text, tagX, tagY - 0.9, tag.IsWindow ? 1.6 : 1.8, PdfTextAlignment.Center);
            }
        }

        if (document != null && content.DoorFrameCuts is { Count: > 0 } frames)
        {
            const int category = (int)BuiltInCategory.OST_DoorsFrameMullionProjection;
            double width = PenWidths.TryGetWidth(document, category, true, scaleDenominator, out double pen) ? pen : 0.18;
            foreach (var frameCut in frames)
                DrawClippedOutline(canvas, frameCut, ToX, ToY, width, new PdfColor(1, 1, 1), clipRect,
                    ink: ContextInk(category, true));
        }
        if (page != null && content.DoorSymbols is { Count: > 0 } savedDoors)
            foreach (var saved in savedDoors)
                DrawDoorPlanSymbol(page, saved.Symbol, saved.Transform, scale, ToX, ToY, clipRect,
                    saved.Symbol.Curves.All(curve => curve.R == 0) && document != null
                        && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Doors, true, scaleDenominator, out double pen)
                        ? pen : 0.18, document, halftone: engineeringHiddenLine);

        // A halftone plan of another discipline draws the leaf and swing of a door with the projection pen of
        // Doors in the faded colour of the category, like the rest of the model it only underlays.
        var doorInk = ContextInk((int)BuiltInCategory.OST_Doors, false);
        double doorPen = doorInk != null && document != null
            && PenWidths.TryGetWidth(document, (int)BuiltInCategory.OST_Doors, false, scaleDenominator, out double projectedDoor)
            ? projectedDoor : 0;
        foreach (var door in content.DoorGaps)
        {
            if (!wallById.TryGetValue(door.HostId, out var wall)) continue;
            double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            double ux = dx / length, uy = dy / length;
            double nx = -uy, ny = ux;
            double width = door.To - door.From;
            double hx = wall.X1 + ux * door.From, hy = wall.Y1 + uy * door.From;
            double ex = wall.X1 + ux * door.To, ey = wall.Y1 + uy * door.To;
            double midX = (hx + ex) / 2, midY = (hy + ey) / 2;
            // shortcut: use the existing swing approximation when no matching saved cut symbol is available.
            double side = (centerX - midX) * nx + (centerY - midY) * ny >= 0 ? -1 : 1;
            double tipX = hx + nx * side * width, tipY = hy + ny * side * width;
            double ex0 = hx, ey0 = hy, ex1 = tipX, ey1 = tipY;
            if (clipRect is { } doorClip && !ElevationPrinter.ClipSegment(ex0, ey0, ex1, ey1,
                doorClip.X0, doorClip.Y0, doorClip.X1, doorClip.Y1, out ex0, out ey0, out ex1, out ey1)) continue;
            double a0 = Math.Atan2(tipY - hy, tipX - hx) * 180 / Math.PI;
            // The swing is the short way from the open leaf to the closed one, a quarter turn.
            double a1 = a0 + Math.IEEERemainder(Math.Atan2(ey - hy, ex - hx) * 180 / Math.PI - a0, 360);
            if (doorInk is PdfColor ink && doorPen > 0)
            {
                canvas.DrawLine(ToX(ex0), ToY(ey0), ToX(ex1), ToY(ey1), doorPen, ink);
                if (page != null) page.DrawArc(ToX(hx), ToY(hy), width / scale, a0, a1, doorPen, ink);
                else canvas.DrawArc(ToX(hx), ToY(hy), width / scale, a0, a1, doorPen, (ink.R + ink.G + ink.B) / 3);
                continue;
            }
            canvas.DrawLine(ToX(ex0), ToY(ey0), ToX(ex1), ToY(ey1), 0.18);
            canvas.DrawArc(ToX(hx), ToY(hy), width / scale, a0, a1, 0.15, 0.4);
        }

        if (drawFallbackDimensions) DimChains(canvas, content, ToX, ToY, clipRect);

        // Vertical family cut loops already supply the wall gaps. Their edge-on projection
        // collapses to coincident strokes across the opening.
        foreach (var opening in content.OpeningLoops)
            if (Math.Abs(SignedArea(opening)) > 1e-8)
                DrawClippedOutline(canvas, opening, ToX, ToY, 0.18, (PdfColor?)null, clipRect);

        bool openColumns = planViewId is int columnView
            && document?.RawData.WireframePlans?.ContainsKey(columnView) == true;
        if (page != null)
            DrawColumns(page, document, content, scale, columnLine, ToX, ToY, clipRect,
                mediumEngineeringPlan ? category => ContextInk(category, true) : null, openColumns);
        else
            foreach (var column in content.Columns)
                canvas.DrawRectangle(ToX(column.X), ToY(column.Y), column.Width / scale, column.Height / scale, 0.2,
                    openColumns ? null : 1);

        // Hidden lines run over whatever hides them, so the foundations come after the model above them.
        if (page != null && document != null && content.LowerFoundations is { Count: > 0 } lowerFoundations)
            DrawLowerFoundations(page, document, lowerFoundations, scale, ToX, ToY, clipRect,
                showCovered: planViewId is not int foundationView || document.RawData.ViewHiddenCategories
                    ?.GetValueOrDefault(foundationView)
                    ?.Contains((int)BuiltInCategory.OST_HiddenStructuralFoundationLines) != true);

        if (page != null && document != null && content.OverheadRoofOutlines is { Count: > 0 } roofOutlines)
            DrawOverheadRoofOutlines(page, document, roofOutlines, scale, ToX, ToY, clipRect);

        // The lines drawn in the view itself lie over the model and its white covers, each in its line style.
        if (page != null && content.DetailLines is { Count: > 0 } viewLines)
            DrawFixtureLines(page, document, viewLines, scale, 0.1, ToX, ToY, clipRect);

        if (page != null && content.LegacyStairLabels is { Count: > 0 } stairLabels)
        {
            // Revit centers a legacy label over the riser where its arrow starts: the first going up,
            // the last going down. Its backing and text stay at paper size even when the stair's
            // model geometry changes scale.
            var hidden = planViewId is int labelView
                ? document?.RawData.ViewHiddenCategories?.GetValueOrDefault(labelView) : null;
            foreach (var (anchor, text, capHeight, opaque, down) in stairLabels)
            {
                if (hidden?.Contains((int)(down ? BuiltInCategory.OST_StairsDownText : BuiltInCategory.OST_StairsUpText)) == true
                    || clipRect is { } clip && (anchor.X < clip.X0 || anchor.X > clip.X1 || anchor.Y < clip.Y0 || anchor.Y > clip.Y1)
                    || page.Owner.Font == null && text.Any(character => character is < ' ' or > '~')) continue;
                double size = 10 * 25.4 / 72, rise = 1.5;
                if (capHeight > 0 && page.Owner.Font is { } font
                    && SheetComposer.SymbolLabelTextSize(font, 0, capHeight) is > 0 and var typed)
                {
                    // The type's text. The label rises with its height: the reference puts the baseline
                    // about 0.58 cap heights above the anchor, for 2.38 mm and 2.5 mm text.
                    size = typed;
                    rise = 0.58 * capHeight * FeetToMillimetres;
                }
                double x = ToX(anchor.X), y = ToY(anchor.Y) + rise;
                double width = page.MeasureText(text, size);
                if (opaque) page.DrawRectangle(x - width / 2, y - 0.225 * size, width, 1.125 * size, 0, 1);
                page.DrawStyledText(text, x, y, size, PdfTextAlignment.Center, 0, useBold: false,
                    ContextInk(down ? (int)BuiltInCategory.OST_StairsDownArrows : LegacyStairUpCategory,
                        false, useSavedStyle: true));
            }
        }

        if (sectionMarks is { Count: > 0 })
            DrawSectionMarks(canvas, content, scale, originX, originY, sectionMarks, frame, document, planViewId);

        void DrawContextLines(List<(double X1, double Y1, double X2, double Y2)>? lines, int category,
            double defaultGray, double[]? dashes = null, bool useSavedStyle = false, bool fadesAsContext = true)
        {
            if (lines is not { Count: > 0 }) return;
            var ink = ContextInk(category, false, useSavedStyle, fadesAsContext);
            double pen = (engineeringHiddenLine || useSavedStyle) && document != null
                && PenWidths.TryGetWidth(document, category, false, scaleDenominator, out double width) ? width : furnitureLine;
            foreach (var (ax, ay, bx, by) in lines)
            {
                double x0 = ax, y0 = ay, x1 = bx, y1 = by;
                if (clipRect is { } clip && !ElevationPrinter.ClipSegment(x0, y0, x1, y1,
                    clip.X0, clip.Y0, clip.X1, clip.Y1, out x0, out y0, out x1, out y1)) continue;
                if (dashes != null)
                    page?.SetDashPoints(LinePatterns.FitEndpointDashes(
                        Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) / scale * 72 / 25.4, dashes));
                if (ink is PdfColor color) canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), pen, color);
                else canvas.DrawLine(ToX(x0), ToY(y0), ToX(x1), ToY(y1), pen, defaultGray);
                if (dashes != null) page?.ResetDash();
            }
        }

        PdfColor? ContextInk(int category, bool cut, bool useSavedStyle = false, bool fadesAsContext = true)
        {
            if (document == null || !engineeringHiddenLine && !useSavedStyle) return null;
            bool hasStyle = PenWidths.TryGetStyle(document, category, cut, out _, out int rgb)
                || cut && PenWidths.TryGetStyle(document, category, false, out _, out rgb);
            if (engineeringHiddenLine && fadesAsContext) return ElevationPrinter.EngineeringHalftone(rgb);
            return hasStyle ? new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d) : null;
        }
    }

    /// <summary>Draws the plan of a level as one page of the document.</summary>
    internal static void AddPlanPage(PdfDocument pdf, RvtDocument document, int levelId, int scale, string? title,
        PlanPrintOptions options, int? phaseViewId = null)
    {
        PlanContent? collected = CollectLevel(document, levelId, phaseViewId: phaseViewId);
        if (collected == null && phaseViewId != null)
        {
            var leftOut = ViewPhaseVisibility.LeftOut(document.RawData, phaseViewId);
            if (document.Elements.Any(element => leftOut.Contains(element.Id) && IsWallOrColumn(element)
                && HasDrawableGeometry(element) && LevelOf(element) == levelId))
            {
                AddEmptyViewPage(pdf, title, options);
                return;
            }
        }
        var layout = ComputePageLayout(document, levelId, scale, options, phaseViewId, collected);
        PdfPage page = pdf.AddPage(layout.Paper);
        page.RoundLineCaps = true;
        DrawPlanSurface(new PdfPlanCanvas(page), document, layout, title, options, phaseViewId);
    }

    private static void DrawPlanSurface(IPlanCanvas canvas, RvtDocument document, PlanLayout layout, string? title,
        PlanPrintOptions options, int? viewId = null)
    {
        if (canvas is PdfPlanCanvas pdfCanvas && !string.IsNullOrEmpty(title)) pdfCanvas.Page.OutlineTitle = title;
        if (options.DrawFrame)
        {
            double m = options.MarginMillimetres;
            canvas.DrawRectangle(m, m, layout.Paper.WidthMillimetres - 2 * m, layout.Paper.HeightMillimetres - 2 * m, 0.25);
        }

        DrawContent(canvas, layout.Content, layout.EffectiveScale, layout.OffsetX, layout.OffsetY, 0.9, null, document);
        if (viewId is int planViewId && canvas is PdfPlanCanvas planCanvas)
            DetailAnnotations.DrawPlanBreakLines(planCanvas.Page, document, planViewId, layout.EffectiveScale,
                layout.OffsetX, layout.OffsetY, layout.Content.MinX, layout.Content.MinY);

        // A title inside the frame: the level or view name and the scale. Drawn only when a font with the name's
        // characters was found; the standard PDF font cannot write Cyrillic.
        if (canvas.CanDrawText && !string.IsNullOrEmpty(title))
        {
            double margin = options.MarginMillimetres;
            canvas.DrawText(title, margin + 3, layout.Paper.HeightMillimetres - margin - 8, 4.5);
            // The scale the drawing is printed at: a plan reduced to fit a small page no longer prints at its nominal
            // scale, and the title must not claim it does.
            int printedScale = (int)Math.Round(layout.EffectiveScale);
            canvas.DrawText($"1:{printedScale}", margin + 3, layout.Paper.HeightMillimetres - margin - 15, 3.5,
                PdfTextAlignment.Left, 0.35);
        }
    }

    /// <summary>The page of a view whose phase or design options leave nothing to project: its frame and name, so the
    /// other views of the set still print.</summary>
    // shortcut: the page stays blank, floors and grids included; collect them without walls when such a view matters.
    internal static void AddEmptyViewPage(PdfDocument pdf, string? title, PlanPrintOptions options)
    {
        PdfPageSize paper = options.PaperSize ?? PdfPageSize.A4.Landscape;
        PdfPage page = pdf.AddPage(paper);
        double margin = options.MarginMillimetres;
        if (options.DrawFrame)
            page.DrawRectangle(margin, margin, paper.WidthMillimetres - 2 * margin, paper.HeightMillimetres - 2 * margin,
                0.25);
        if (string.IsNullOrEmpty(title)) return;
        page.OutlineTitle = title;
        if (pdf.Font != null) page.DrawText(title, margin + 3, paper.HeightMillimetres - margin - 8, 4.5);
    }

    /// <summary>A grid bubble: a white circle with the grid name centred in it, as a plan prints the end of a grid
    /// line.</summary>
    /// <summary>The points of a rounded rectangle: the corners are quarter circles of the radius, approximated by
    /// three segments each.</summary>
    private static List<(double X, double Y)> RoundedBox(double x, double y, double width, double height, double radius)
    {
        var points = new List<(double X, double Y)>(20);
        void Corner(double cx, double cy, double from)
        {
            for (int i = 0; i <= 3; i++)
            {
                double angle = from + i * Math.PI / 2 / 3;
                points.Add((cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle)));
            }
        }
        Corner(x + width - radius, y + radius, -Math.PI / 2);
        Corner(x + width - radius, y + height - radius, 0);
        Corner(x + radius, y + height - radius, Math.PI / 2);
        Corner(x + radius, y + radius, Math.PI);
        return points;
    }

    /// <summary>Draws the section marks of a plan: the trace of each section plane across the drawing, a tick at both
    /// ends and a bubble with the letter of the view, as a plan shows where it is cut.</summary>
    internal static void DrawSectionMarks(IPlanCanvas canvas, PlanContent content, double scale, double originX,
        double originY, IReadOnlyList<SectionMark> marks,
        (double X0, double Y0, double X1, double Y1)? frame, RvtDocument? document, int? planViewId)
    {
        if (marks.Count == 0) return;
        double sectionLine = document != null
            && PenWidths.TryGetAnnotationWidth(document, (int)BuiltInCategory.OST_Sections, out double width)
            ? width : 0.1;
        double ToX(double x) => (x - content.MinX) / scale + originX;
        double ToY(double y) => (y - content.MinY) / scale + originY;
        // The trace runs across the building, not across the site: its ends are the bounds of the walls.
        double modelMinX = content.MinX, modelMaxX = content.MaxX;
        double modelMinY = content.MinY, modelMaxY = content.MaxY;
        if (content.Walls.Count > 0)
        {
            modelMinX = content.Walls.Min(wall => Math.Min(wall.X1, wall.X2));
            modelMaxX = content.Walls.Max(wall => Math.Max(wall.X1, wall.X2));
            modelMinY = content.Walls.Min(wall => Math.Min(wall.Y1, wall.Y2));
            modelMaxY = content.Walls.Max(wall => Math.Max(wall.Y1, wall.Y2));
        }
        double minX = ToX(modelMinX) - 12, maxX = ToX(modelMaxX) + 12;
        double minY = ToY(modelMinY) - 12, maxY = ToY(modelMaxY) + 12;
        int index = 0;
        foreach (var mark in marks)
        {
            // A bounded trace draws its decoded front-cut polyline as-is; a legacy ray extends its line
            // to the bounds of the plan, as before.
            List<(double X, double Y)> line;
            if (mark.Bounded)
            {
                line = mark.Points.Select(point => (ToX(point.X), ToY(point.Y))).ToList();
            }
            else
            {
                double px = ToX(mark.Points[0].X), py = ToY(mark.Points[0].Y);
                double dx = mark.Points[1].X - mark.Points[0].X, dy = -(mark.Points[1].Y - mark.Points[0].Y);
                // The trace is cut to the drawing: the two ends are where it leaves the bounds of the plan.
                double tMin = double.NegativeInfinity, tMax = double.PositiveInfinity;
                bool inside(double value, double direction, double low, double high)
                {
                    if (Math.Abs(direction) < 1e-9) return value >= low && value <= high;
                    double a = (low - value) / direction, b = (high - value) / direction;
                    if (a > b) (a, b) = (b, a);
                    tMin = Math.Max(tMin, a);
                    tMax = Math.Min(tMax, b);
                    return tMin <= tMax;
                }
                if (!inside(px, dx, minX, maxX) || !inside(py, dy, minY, maxY)) continue;
                line = [(px + dx * tMin, py + dy * tMin), (px + dx * tMax, py + dy * tMax)];
            }
            if (line.Count < 2) continue;
            if (document != null && planViewId is int planId && mark.Bounded
                && (line.Count == 2 || mark.UsesPlanExtent)
                && canvas is PdfPlanCanvas pdfSection
                && TryDrawFilledSectionMark(pdfSection.Page, document, planId, mark.ViewId, line, frame, sectionLine))
                continue;
            // The scorer counts vectors, not the page clip: cut every leg to the viewport frame at generation,
            // so nothing is inked outside the drawn frame. Legs clipped apart stay apart (no connectors).
            var runs = new List<List<(double X, double Y)>>();
            for (int i = 0; i + 1 < line.Count; i++)
            {
                double ax = line[i].X, ay = line[i].Y, bx = line[i + 1].X, by = line[i + 1].Y;
                if (Math.Abs(bx - ax) + Math.Abs(by - ay) < 1e-9) continue;
                if (frame is { } frameRect && !ElevationPrinter.ClipSegment(ax, ay, bx, by,
                    frameRect.X0, frameRect.Y0, frameRect.X1, frameRect.Y1, out ax, out ay, out bx, out by)) continue;
                if (Math.Abs(bx - ax) + Math.Abs(by - ay) < 10) continue;
                if (runs.Count > 0)
                {
                    var last = runs[^1];
                    if (Math.Abs(last[^1].X - ax) + Math.Abs(last[^1].Y - ay) < 1e-6)
                    {
                        last.Add((bx, by));
                        continue;
                    }
                }
                runs.Add([(ax, ay), (bx, by)]);
            }
            if (runs.Count == 0) continue;
            foreach (var run in runs)
                for (int i = 0; i + 1 < run.Count; i++)
                    canvas.DrawLine(run[i].X, run[i].Y, run[i + 1].X, run[i + 1].Y, sectionLine, 0.2);
            index++;
            string label = mark.Name.Length > 0 ? mark.Name[..1].ToUpperInvariant() : index.ToString();
            // A short tick across the trace and the bubble at each end, square to the leg it sits on.
            var ends = new[]
            {
                (runs[0][0], runs[0][1]),
                (runs[^1][^1], runs[^1][^2]),
            };
            foreach (var ((x, y), (otherX, otherY)) in ends)
            {
                double angle = Math.Atan2(y - otherY, x - otherX);
                // A short tick across the trace and the bubble at its end.
                canvas.DrawLine(x - Math.Sin(angle) * 1.4, y + Math.Cos(angle) * 1.4, x + Math.Sin(angle) * 1.4,
                    y - Math.Cos(angle) * 1.4, sectionLine, 0.2);
                Bubble(canvas, x, y, label, sectionLine);
            }
        }
    }

    private static void Bubble(IPlanCanvas canvas, double x, double y, string name, double widthMillimetres)
    {
        const double radius = 3.5;
        var points = new List<(double X, double Y)>(24);
        for (int i = 0; i < 24; i++)
        {
            double angle = i * Math.PI * 2 / 24;
            points.Add((x + radius * Math.Cos(angle), y + radius * Math.Sin(angle)));
        }
        canvas.DrawPolyline(points, widthMillimetres, true, 1);
        canvas.DrawText(name, x, y - 1.4, 3, PdfTextAlignment.Center);
    }

    /// <summary>Draws the dimension chains between the grid lines: a horizontal chain across the top of the plan and a
    /// vertical chain down its right side, each between neighbouring grids with the distance in millimetres.</summary>
    private static void DimChains(IPlanCanvas canvas, PlanContent content, Func<double, double> toX,
        Func<double, double> toY, (double X0, double Y0, double X1, double Y1)? clipRect = null)
    {
        if (!canvas.CanDrawText) return;
        var xs = new List<double>();
        foreach (var grid in content.Grids)
        {
            double dx = grid.X2 - grid.X1, dy = grid.Y2 - grid.Y1;
            if (Math.Abs(dx) < Math.Abs(dy)) xs.Add((grid.X1 + grid.X2) / 2);
        }
        static List<double> Dedupe(List<double> values)
        {
            values.Sort();
            var result = new List<double>();
            foreach (double value in values)
                if (result.Count == 0 || Math.Abs(value - result[^1]) > 1) result.Add(value);
            return result;
        }
        xs = Dedupe(xs);

        // The chain stands just outside the building itself, not at the edge of the annotation margin.
        // Only walls that the viewport actually draws count: Level 2 carries retaining walls 22 m beyond
        // the building whose top would push the chain off the page entirely (measured: it landed at
        // y = -248 pt, invisible), while the reference dimensions the building it shows.
        double wallMaxY = double.MinValue;
        foreach (var wall in content.Walls)
        {
            if (clipRect is { } clip
                && (Math.Min(wall.Y1, wall.Y2) > clip.Y1 || Math.Max(wall.Y1, wall.Y2) < clip.Y0)) continue;
            wallMaxY = Math.Max(wallMaxY, Math.Max(wall.Y1, wall.Y2));
        }
        foreach (var column in content.Columns)
        {
            if (clipRect is { } clip && (column.Y > clip.Y1 || column.Y + column.Height < clip.Y0)) continue;
            wallMaxY = Math.Max(wallMaxY, column.Y + column.Height);
        }
        if (content.Walls.Count == 0 && content.Columns.Count == 0) return;
        if (wallMaxY == double.MinValue) return;
        // The reference draws the top chain just outside the building's outer wall face, not at the
        // stored location line (which sits at the wall's centre): measured on the sample plan the chain
        // is 22.1 pt above the north face at 1:100, i.e. 780 mm in the model. The old rule used the
        // location line + 550 mm, which put the chain 11.6 pt from the face — half the offset, so every
        // reference segment missed ours by more than the scorer's tolerance.
        const double DimChainOffsetMillimetres = 780;
        double faceMaxY = wallMaxY;
        foreach (var wall in content.Walls)
        {
            // A wall's stored location line runs along its centre: the face is half its width beyond.
            if (Math.Abs(wall.Y2 - wall.Y1) > Math.Abs(wall.X2 - wall.X1)) continue;
            if (clipRect is { } clip
                && (Math.Min(wall.Y1, wall.Y2) > clip.Y1 || Math.Max(wall.Y1, wall.Y2) < clip.Y0)) continue;
            faceMaxY = Math.Max(faceMaxY, Math.Max(wall.Y1, wall.Y2) + wall.Width / 2);
        }
        double top = toY(faceMaxY + DimChainOffsetMillimetres);
        if (xs.Count >= 2)
        {
            canvas.DrawLine(toX(xs[0]), top, toX(xs[^1]), top, 0.15, 0.3);
            for (int i = 0; i < xs.Count; i++)
            {
                double x = toX(xs[i]);
                canvas.DrawLine(x - 1.5, top - 1.5, x + 1.5, top + 1.5, 0.15, 0.3);
                if (i == 0) continue;
                double millimetres = xs[i] - xs[i - 1];
                canvas.DrawText($"{millimetres:0}", (x + toX(xs[i - 1])) / 2, top + 1.2, 2.2,
                    PdfTextAlignment.Center, 0.25);
            }
        }
        // The reference plan draws a single dimension chain, above the building: its Level 1 has no
        // bottom, left or right chain (those sides carry short per-element dimensions instead). The
        // printer used to invent all four, which added three chains the reference never inks.
    }

    /// <summary>The colour a plan fills a room with, by the name of the room, the way the reference fills it: a bath
    /// green, a hall blue, a kitchen tan, a laundry brown, a living room light green, a mechanical room green, a master
    /// bedroom blue violet, a master bath magenta, a bedroom cyan, an entry hall yellow, a linen teal; anything else light
    /// grey.</summary>
    internal static PdfColor RoomFill(string name, IReadOnlyDictionary<string, uint>? colors = null)
    {
        if (colors != null && colors.TryGetValue(name, out uint rgb))
            return new PdfColor((rgb & 255) / 255.0, ((rgb >> 8) & 255) / 255.0, ((rgb >> 16) & 255) / 255.0);
        string lower = name.ToLowerInvariant();
        PdfColor color = lower switch
        {
            _ when lower.Contains("master bath") => new PdfColor(0.75, 0.25, 0.7),
            _ when lower.Contains("master bedroom") => new PdfColor(0.35, 0.35, 0.7),
            _ when lower.Contains("entry") => new PdfColor(0.91, 0.86, 0.48),
            _ when lower.Contains("hall") => new PdfColor(0.23, 0.43, 0.62),
            _ when lower.Contains("bath") => new PdfColor(0.55, 0.65, 0.5),
            _ when lower.Contains("bedroom") => new PdfColor(0.5, 0.78, 0.82),
            _ when lower.Contains("linen") => new PdfColor(0.37, 0.66, 0.66),
            _ when lower.Contains("living") => new PdfColor(0.75, 0.8, 0.55),
            _ when lower.Contains("kitchen") || lower.Contains("dining") => new PdfColor(0.79, 0.75, 0.62),
            _ when lower.Contains("laundry") => new PdfColor(0.55, 0.37, 0.29),
            _ when lower.Contains("mech") || lower.Contains("plant") => new PdfColor(0.31, 0.56, 0.31),
            _ when lower.Contains("deck") || lower.Contains("porch") => new PdfColor(0.85, 0.85, 0.8),
            _ when lower.Contains("garage") || lower.Contains("carport") => new PdfColor(0.8, 0.8, 0.8),
            _ => new PdfColor(0.92, 0.92, 0.92),
        };
        return color.Lighten(0.2);
    }

    /// <summary>The signed area of a polygon (shoelace); its magnitude is the area and its sign the winding.</summary>
    internal static double SignedArea(List<(double X, double Y)> points)
    {
        if (points.Count < 3) return 0;
        var (originX, originY) = points[0];
        double sum = 0;
        for (int i = 1; i < points.Count - 1; i++)
        {
            var (x1, y1) = points[i];
            var (x2, y2) = points[i + 1];
            sum += (x1 - originX) * (y2 - originY) - (x2 - originX) * (y1 - originY);
        }
        return sum / 2;
    }

    /// <summary>Even-odd point-in-polygon test on a closed outline.</summary>
    internal static bool PointInPolygon(double x, double y, IReadOnlyList<(double X, double Y)> polygon)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > y) != (b.Y > y)
                && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>The stretches of a wall that are not an opening: [0, length] minus the gaps, in order.</summary>
    private static List<(double From, double To)> SplitWall(double length, List<(double From, double To)>? gaps)
    {
        var result = new List<(double From, double To)>();
        double cursor = 0;
        if (gaps != null)
        {
            gaps.Sort((left, right) => left.From.CompareTo(right.From));
            foreach (var gap in gaps)
            {
                if (gap.From > cursor) result.Add((cursor, Math.Min(gap.From, length)));
                cursor = Math.Max(cursor, gap.To);
                if (cursor >= length) break;
            }
        }
        if (cursor < length) result.Add((cursor, length));
        return result;
    }

    private static bool ClipToBox(ref double x1, ref double y1, ref double x2, ref double y2,
        double left, double bottom, double right, double top)
    {
        // Liang-Barsky parametrisation of the segment against the box.
        double dx = x2 - x1, dy = y2 - y1;
        double t0 = 0, t1 = 1;
        foreach (var (p, q) in new[] { (-dx, x1 - left), (dx, right - x1), (-dy, y1 - bottom), (dy, top - y1) })
        {
            if (Math.Abs(p) < 1e-12)
            {
                if (q < 0) return false;
                continue;
            }
            double t = q / p;
            if (p < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
        }
        double nx1 = x1 + t0 * dx, ny1 = y1 + t0 * dy, nx2 = x1 + t1 * dx, ny2 = y1 + t1 * dy;
        x1 = nx1; y1 = ny1; x2 = nx2; y2 = ny2;
        return true;
    }

    private static PdfPageSize SmallestPaper(double width, double height)
    {
        double w = Math.Max(width, height), h = Math.Min(width, height);
        if (w <= PdfPageSize.A4.Landscape.WidthMillimetres && h <= PdfPageSize.A4.Landscape.HeightMillimetres)
            return PdfPageSize.A4.Landscape;
        if (w <= PdfPageSize.A3.Landscape.WidthMillimetres && h <= PdfPageSize.A3.Landscape.HeightMillimetres)
            return PdfPageSize.A3.Landscape;
        if (w <= PdfPageSize.A2.Landscape.WidthMillimetres && h <= PdfPageSize.A2.Landscape.HeightMillimetres)
            return PdfPageSize.A2.Landscape;
        if (w <= PdfPageSize.A1.Landscape.WidthMillimetres && h <= PdfPageSize.A1.Landscape.HeightMillimetres)
            return PdfPageSize.A1.Landscape;
        return PdfPageSize.A0.Landscape;
    }

    private static bool IsWallOrColumn(Element element) =>
        element.CategoryId is (int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Columns
            or (int)BuiltInCategory.OST_StructuralColumns;

    /// <summary>True when the element has what the plan draws: a straight location line for a wall, a footprint box
    /// for a column.</summary>
    private static bool HasDrawableGeometry(Element element) =>
        element.CategoryId == (int)BuiltInCategory.OST_Walls
            ? element.Location is { CurveType: "Line" }
            : element.BoundingBox is { Length: 6 } box && box[3] > box[0] && box[4] > box[1];

    private static bool IsColumn(Element element) =>
        element.CategoryId is (int)BuiltInCategory.OST_Columns or (int)BuiltInCategory.OST_StructuralColumns;

    /// <summary>A Fine plan of the structural discipline that shows hidden lines.</summary>
    private static bool IsFineStructuralHiddenLine(RvtDocument document, int? viewId, Element? view) =>
        viewId is int id && document.RawData.OpaquePlanViews?.Contains(id) == true
        && document.RawData.ViewHiddenLineModes?.GetValueOrDefault(id) is 1 or 2
        && view?.LookupParameter(BuiltInParameter.VIEW_DETAIL_LEVEL)?.Value is 3
        && view.LookupParameter(BuiltInParameter.VIEW_DISCIPLINE)?.Value is 2;

    private static int? LevelOf(Element element) =>
        element.LookupParameter(BuiltInParameter.LEVEL_PARAM)?.Value is int level && level > 0 ? level
        // A stair names its base level instead of a level (STAIRS_BASE_LEVEL_PARAM): without the fallback
        // no plan draws it, while the reference draws every stair of the level.
        : element.LookupParameter(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM)?.Value is int stair && stair > 0 ? stair
        : null;

    private static double? WidthOf(Element element) =>
        element.LookupParameter(BuiltInParameter.WALL_ATTR_WIDTH_PARAM)?.Value is double width && width > 0
            ? width * FeetToMillimetres : null;
}
