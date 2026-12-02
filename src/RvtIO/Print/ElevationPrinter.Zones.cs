using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal sealed record ZoneSectionLines(List<(double X0, double X1, double Y)> Lines, double Pen, PdfColor Color);

    private static ZoneSectionLines? CollectZoneSectionLines(RvtDocument document, Element view,
        double[] origin, double[] direction, double[] horizontal, double[] vertical,
        (double X0, double Y0, double X1, double Y1) crop, int scale,
        IReadOnlySet<int>? hiddenElements, IReadOnlySet<int>? hiddenCategories)
    {
        const int zoneCategory = (int)BuiltInCategory.OST_HVAC_Zones;
        const int boundaryCategory = (int)BuiltInCategory.OST_HVAC_Zones_Boundary;
        const double tolerance = 0.1;
        if (hiddenCategories?.Contains(zoneCategory) == true || hiddenCategories?.Contains(boundaryCategory) == true
            || Math.Abs(vertical[2] - 1) > 1e-9
            || view.LookupParameter(BuiltInParameter.VIEW_PHASE)?.Value is not int phase
            || document.RawData.PenWidthTable is not { } pens
            || !PenWidths.TryGetStyle(document, boundaryCategory, false, out int pen, out int rgb)
            || !PenWidths.TryPenWidth(pens, pen, scale, out double width)) return null;

        var spaces = document.Elements.Where(element => element.CategoryId == (int)BuiltInCategory.OST_MEPSpaces
            && element.SerializedSpaceZoneId is > 0).ToLookup(element => element.SerializedSpaceZoneId!.Value);
        if (spaces.Count == 0) return null;
        var floors = document.Elements.Where(element => element.CategoryId == (int)BuiltInCategory.OST_Floors
            && element.BoundingBox is { Length: 6 } && element.Geometry is { Faces.Count: > 0 }
            && element.LookupParameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING)?.Value is 1).ToArray();
        var floorSections = new Dictionary<int, List<List<(double X, double Y)>>>();
        var lines = new List<(double X0, double X1, double Y)>();
        foreach (var zone in document.Elements)
        {
            if (zone.CategoryId != zoneCategory || zone.SerializedZoneIsDefault != false
                || hiddenElements?.Contains(zone.Id) == true
                || zone.LookupParameter(BuiltInParameter.ZONE_PHASE_ID)?.Value is not int zonePhase
                || zonePhase != phase || spaces[zone.Id].Take(2).ToArray() is not [var space]
                || space.SerializedSpaceBoundaryCurrent is not { Faces.Count: > 0 } geometry) continue;

            // The visible horizontal perimeter can be reconstructed when the rectangle's sides fall
            // beyond the crop. The lateral boundary offsets still need the adjacent wall geometry.
            var sections = Sections(geometry);
            if (sections is not [var ring] || !SpansCrop(ring, excludeSides: true)) continue;
            AddBoundary(ring.Min(point => point.Y), lower: true, space);
            AddBoundary(ring.Max(point => point.Y), lower: false, space);
        }
        return lines.Count == 0 ? null : new(lines, width,
            new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d));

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
                var levelKey = lower ? BuiltInParameter.ROOM_LEVEL_ID : BuiltInParameter.ROOM_UPPER_LEVEL;
                var offsetKey = lower ? BuiltInParameter.ROOM_LOWER_OFFSET : BuiltInParameter.ROOM_UPPER_OFFSET;
                if (space.LookupParameter(levelKey)?.Value is not int levelId
                    || document.GetElement(levelId)?.LookupParameter(BuiltInParameter.LEVEL_ELEV)?.Value is not double level
                    || space.LookupParameter(offsetKey)?.Value is not double offset
                    || !double.IsFinite(level + offset)
                    || Math.Abs((level + offset) * FeetToMillimetres - elevation) > tolerance) return;
                center = elevation;
            }

            if (center.Value >= crop.Y0 && center.Value <= crop.Y1)
                lines.Add((crop.X0, crop.X1, center.Value));
        }
    }
}
