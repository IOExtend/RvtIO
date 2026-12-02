using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private const double ZoneSectionTolerance = 0.1;

    internal sealed record ZoneSectionLines(List<(double X0, double Y0, double X1, double Y1)> Lines,
        double Pen, PdfColor Color);

    private readonly record struct ZoneRectangle(double Left, double Bottom, double Right, double Top)
    {
        internal static ZoneRectangle Bounds(List<(double X, double Y)> ring) =>
            new(ring.Min(point => point.X), ring.Min(point => point.Y),
                ring.Max(point => point.X), ring.Max(point => point.Y));
    }

    private static ZoneSectionLines? CollectZoneSectionLines(RvtDocument document, Element view,
        double[] origin, double[] direction, double[] horizontal, double[] vertical,
        (double X0, double Y0, double X1, double Y1) crop, int scale,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories, bool drawPerimeters)
    {
        const int zoneCategory = (int)BuiltInCategory.OST_HVAC_Zones;
        const int boundaryCategory = (int)BuiltInCategory.OST_HVAC_Zones_Boundary;
        const double tolerance = ZoneSectionTolerance;
        if (hiddenCategories?.Contains(zoneCategory) == true || hiddenCategories?.Contains(boundaryCategory) == true
            || Math.Abs(vertical[2] - 1) > 1e-9
            || view.LookupParameter(BuiltInParameter.VIEW_PHASE)?.Value is not int phase
            || document.RawData.PenWidthTable is not { } pens
            || !PenWidths.TryGetStyle(document, boundaryCategory, false, out int pen, out int rgb)
            || !PenWidths.TryPenWidth(pens, pen, scale, out double width)) return null;

        var spaces = document.Elements.Where(element => element.CategoryId == (int)BuiltInCategory.OST_MEPSpaces
            && element.SerializedSpaceZoneId is > 0).ToLookup(element => element.SerializedSpaceZoneId!.Value);
        if (spaces.Count == 0) return null;
        var zones = document.Elements.Where(zone => zone.CategoryId == zoneCategory
            && zone.SerializedZoneIsDefault == false && hiddenElements?.Contains(zone.Id) != true
            && zone.LookupParameter(BuiltInParameter.ZONE_PHASE_ID)?.Value is int zonePhase && zonePhase == phase);
        var lines = new List<(double X0, double Y0, double X1, double Y1)>();
        if (drawPerimeters)
        {
            var leftOut = ViewPhaseVisibility.LeftOut(document.RawData, view.Id);
            var walls = new List<ZoneRectangle>();
            var horizontalBounders = new List<ZoneRectangle>();
            foreach (var element in document.Elements)
            {
                if (element.CategoryId is not ((int)BuiltInCategory.OST_Walls or (int)BuiltInCategory.OST_Floors
                        or (int)BuiltInCategory.OST_Ceilings)
                    || element.Geometry is not { Faces.Count: > 0 } geometry || leftOut.Contains(element.Id)
                    || element.LookupParameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING)?.Value is not 1)
                    continue;

                var sections = Sections(geometry);
                if (HasNestedSectionRings(sections)) continue;
                var rectangles = element.CategoryId == (int)BuiltInCategory.OST_Walls ? walls : horizontalBounders;
                rectangles.AddRange(sections.Where(IsProjectedRectangle).Select(ZoneRectangle.Bounds));
            }

            var inked = new HashSet<(long Ax, long Ay, long Bx, long By)>();
            foreach (var zone in zones)
            {
                var rooms = new List<List<(double X, double Y)>>();
                foreach (var space in spaces[zone.Id])
                {
                    if (leftOut.Contains(space.Id)) continue;
                    if (space.SerializedSpaceBoundaryCurrent is not { Faces.Count: > 0 } geometry)
                    {
                        rooms.Clear();
                        break;
                    }

                    var sections = Sections(geometry);
                    if (sections is [var section] && IsProjectedRectangle(section)
                        && ZonePerimeter(space, ZoneRectangle.Bounds(section)) is { } perimeter)
                    {
                        rooms.Add(perimeter);
                        continue;
                    }
                    if (sections.Any(ring => IntersectsCrop(ZoneRectangle.Bounds(ring))))
                    {
                        rooms.Clear();
                        break;
                    }
                }

                foreach (var edge in OutlineJoinedRings(rooms, boundaryCategory, coverOppositeEdges: true))
                    if (ClipSegment(edge.X1, edge.Y1, edge.X2, edge.Y2, crop.X0, crop.Y0, crop.X1, crop.Y1,
                            out double x0, out double y0, out double x1, out double y1)
                        && (x0 != x1 || y0 != y1) && inked.Add(ProjectedEdgeKey(x0, y0, x1, y1)))
                        lines.Add((x0, y0, x1, y1));
            }
            return LineStyle();

            List<(double X, double Y)>? ZonePerimeter(Element space, ZoneRectangle room)
            {
                double? left = ZoneBoundaryCenter(room, walls, upright: true, lower: true);
                double? right = ZoneBoundaryCenter(room, walls, upright: true, lower: false);
                // A wall beyond the crop extends farther away from the visible perimeter.
                if (room.Left < crop.X0 - tolerance) left ??= room.Left;
                if (room.Right > crop.X1 + tolerance) right ??= room.Right;
                double? bottom = AtAuthoredLimit(space, room.Bottom, lower: true) ? room.Bottom
                    : ZoneBoundaryCenter(room, horizontalBounders, upright: false, lower: true);
                double? top = AtAuthoredLimit(space, room.Top, lower: false) ? room.Top
                    : ZoneBoundaryCenter(room, horizontalBounders, upright: false, lower: false);
                return left is double x0 && right is double x1 && bottom is double y0 && top is double y1
                    && x0 < x1 && y0 < y1 ? [(x0, y0), (x1, y0), (x1, y1), (x0, y1)] : null;
            }
        }

        var floors = document.Elements.Where(element => element.CategoryId == (int)BuiltInCategory.OST_Floors
            && element.BoundingBox is { Length: 6 } && element.Geometry is { Faces.Count: > 0 }
            && element.LookupParameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING)?.Value is 1).ToArray();
        var floorSections = new Dictionary<int, List<List<(double X, double Y)>>>();
        foreach (var zone in zones)
        {
            if (spaces[zone.Id].Take(2).ToArray() is not [var space]
                || space.SerializedSpaceBoundaryCurrent is not { Faces.Count: > 0 } geometry) continue;

            // The visible horizontal perimeter can be reconstructed when the rectangle's sides fall
            // beyond the crop. The lateral boundary offsets still need the adjacent wall geometry.
            var sections = Sections(geometry);
            if (sections is not [var ring] || !SpansCrop(ring, excludeSides: true)) continue;
            AddBoundary(ring.Min(point => point.Y), lower: true, space);
            AddBoundary(ring.Max(point => point.Y), lower: false, space);
        }
        return LineStyle();

        ZoneSectionLines? LineStyle() => lines.Count == 0 ? null : new(lines, width,
            new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d));

        bool IntersectsCrop(ZoneRectangle rectangle) =>
            rectangle.Right >= crop.X0 - tolerance && rectangle.Left <= crop.X1 + tolerance
            && rectangle.Top >= crop.Y0 - tolerance && rectangle.Bottom <= crop.Y1 + tolerance;

        bool AtAuthoredLimit(Element space, double elevation, bool lower)
        {
            var levelKey = lower ? BuiltInParameter.ROOM_LEVEL_ID : BuiltInParameter.ROOM_UPPER_LEVEL;
            var offsetKey = lower ? BuiltInParameter.ROOM_LOWER_OFFSET : BuiltInParameter.ROOM_UPPER_OFFSET;
            return space.LookupParameter(levelKey)?.Value is int levelId
                && document.GetElement(levelId)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is double level
                && space.LookupParameter(offsetKey)?.Value is double offset
                && Math.Abs((level + offset) * FeetToMillimetres - elevation) <= tolerance;
        }

        List<List<(double X, double Y)>> Sections(GeometryData body) =>
            ClosedSectionRings(body.Faces, origin, direction, horizontal, vertical,
                requireClosed: true, includeFaceOpenings: true).ToList();

        bool SpansCrop(List<(double X, double Y)> ring, bool excludeSides) =>
            IsProjectedRectangle(ring) && (excludeSides
                ? ring.Min(point => point.X) < crop.X0 - tolerance && ring.Max(point => point.X) > crop.X1 + tolerance
                : ring.Min(point => point.X) <= crop.X0 + tolerance && ring.Max(point => point.X) >= crop.X1 - tolerance);

        void AddBoundary(double elevation, bool lower, Element space)
        {
            double? center = null;
            foreach (var floor in floors)
            {
                if (Math.Abs(floor.BoundingBox![lower ? 5 : 2] * FeetToMillimetres - elevation) > tolerance) continue;
                if (!floorSections.TryGetValue(floor.Id, out var sections))
                {
                    sections = Sections(floor.Geometry!);
                    if (HasNestedSectionRings(sections)) sections.Clear();
                    floorSections.Add(floor.Id, sections);
                }
                foreach (var ring in sections)
                {
                    if (!SpansCrop(ring, excludeSides: false)) continue;
                    double bottom = ring.Min(point => point.Y), top = ring.Max(point => point.Y);
                    if (Math.Abs((lower ? top : bottom) - elevation) > tolerance) continue;
                    double candidate = (bottom + top) / 2;
                    if (center is double known && Math.Abs(known - candidate) > tolerance) return;
                    center ??= candidate;
                }
            }

            if (center == null)
            {
                // In free space the authored limit itself bounds the zone.
                if (!AtAuthoredLimit(space, elevation, lower)) return;
                center = elevation;
            }

            if (center.Value >= crop.Y0 && center.Value <= crop.Y1)
                lines.Add((crop.X0, center.Value, crop.X1, center.Value));
        }
    }

    private static double? ZoneBoundaryCenter(ZoneRectangle room, List<ZoneRectangle> bounders, bool upright, bool lower)
    {
        double roomMin = upright ? room.Left : room.Bottom;
        double roomMax = upright ? room.Right : room.Top;
        double roomStart = upright ? room.Bottom : room.Left;
        double roomEnd = upright ? room.Top : room.Right;
        double boundary = lower ? roomMin : roomMax;
        double? center = null;
        foreach (var body in bounders)
        {
            double min = upright ? body.Left : body.Bottom;
            double max = upright ? body.Right : body.Top;
            double start = upright ? body.Bottom : body.Left;
            double end = upright ? body.Top : body.Right;
            if (Math.Abs((lower ? max : min) - boundary) > ZoneSectionTolerance
                || start > roomStart + ZoneSectionTolerance || end < roomEnd - ZoneSectionTolerance)
                continue;

            double candidate = (min + max) / 2;
            if (center is double known && Math.Abs(known - candidate) > ZoneSectionTolerance) return null;
            center ??= candidate;
        }
        return center;
    }
}
