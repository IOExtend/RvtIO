using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private sealed record StairPatternCover(double FirstRise, (double X, double Y)[] Ring);

    /// <summary>A floor top that got its drafting pattern: its height in feet and its outline in millimetres.</summary>
    private sealed record DraftedFloorTop(double Height, IReadOnlyList<TfBlockDeserializer.PatternGrid> Grids,
        List<(double X, double Y)> Outline);

    private static bool ClipPatternAtStairs(PdfPage page, IReadOnlyList<(double X, double Y)> outline, double height,
        StairPatternCover[]? covers, bool clipOpen)
    {
        if (covers is not { Length: > 0 }) return false;
        double left = outline.Min(p => p.X), right = outline.Max(p => p.X);
        double bottom = outline.Min(p => p.Y), top = outline.Max(p => p.Y);
        bool clipped = false;
        foreach (var cover in covers)
        {
            if (cover.FirstRise <= height || cover.Ring.Min(p => p.X) >= right || cover.Ring.Max(p => p.X) <= left
                || cover.Ring.Min(p => p.Y) >= top || cover.Ring.Max(p => p.Y) <= bottom) continue;
            if (clipOpen || clipped) page.IntersectPolygonClip([outline, cover.Ring]);
            else page.BeginPolygonClip([outline, cover.Ring]);
            clipped = true;
        }
        return clipped;
    }

    /// <summary>Draws the surface patterns of the floor tops a plan sees and returns the tops it gave a drafting
    /// pattern.</summary>
    private static List<DraftedFloorTop> DrawPlanFloorPatterns(PdfPage page, RvtDocument document, int viewId, int levelId,
        double scale, Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip, bool underlay,
        StairPatternCover[]? stairCovers, bool hideModelPatterns = false, bool seeThrough = false)
    {
        const int floors = (int)BuiltInCategory.OST_Floors;
        const int surface = (int)BuiltInCategory.OST_FloorsSurfacePattern;
        var drafted = new List<DraftedFloorTop>();
        var categories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(viewId);
        if (categories?.Contains(floors) == true || categories?.Contains(surface) == true
            || GetPlanRange(document, levelId, viewId) is not { } range) return drafted;
        var hidden = ViewPhaseVisibility.HiddenInView(document.RawData, viewId);
        double fade = underlay ? (document.RawData.HalftoneUnderlay?.Brightness ?? 0) / 100d : 0;
        PenWidths.TryGetPenNumber(document, surface, false, out int projectionPen);
        int patternPen = underlay && document.RawData.HalftoneUnderlay?.PenNumber is > 0 and int overridePen
            ? overridePen : projectionPen;
        double pen = PenWidths.TryAnnotationWidth(document, patternPen, out double saved) ? saved : 0.1;
        (double X, double Y)[]? paper = underlay && clip is { } frame
            ? [(toX(frame.X0), toY(frame.Y0)), (toX(frame.X1), toY(frame.Y0)),
                (toX(frame.X1), toY(frame.Y1)), (toX(frame.X0), toY(frame.Y1))]
            : null;
        double factor = FeetToMillimetres / scale;
        (double X, double Y) Point(double[] point) => (toX(point[0] * FeetToMillimetres), toY(point[1] * FeetToMillimetres));
        (double X, double Y) Vector(double[] point) => (point[0] * factor, point[1] * factor);
        var upward = document.Elements
            .Where(element => element.CategoryId == floors && hidden?.Contains(element.Id) != true)
            .SelectMany(element => element.Geometry?.Faces ?? [])
            .Where(face => face is { PlaneSurface: true, ExcludedFromTopPlan: false, Normal: [_, _, > 1e-6],
                OuterVertices.Count: >= 3 })
            .ToList();
        foreach (var face in upward.Where(face => face.Normal[2] >= 0.99999999
            && face.OuterVertices![0][2] >= range.Bottom && face.OuterVertices[0][2] <= range.Cut))
        {
            var boundary = face.OuterVertices!;
            double height = boundary[0][2];
            var placement = face.ModelPattern;
            int patternId = placement?.PatternId ?? 0;
            int rgb = placement?.Color ?? 0;
            // A drafting pattern covers the whole top of its floor, whether or not a room stands on it.
            if (placement == null)
            {
                if (underlay || (face.RenderStyleId ?? face.NestedRenderStyleId) is not int material
                    || document.RawData.MaterialPatterns?.TryGetValue(material, out var surfaces) != true) continue;
                patternId = surfaces.SurfacePatternId;
                rgb = surfaces.SurfacePatternColor ?? 0;
            }
            if (document.RawData.FillPatterns?.TryGetValue(patternId, out var pattern) != true
                || pattern.Grids.Count == 0 || !pattern.Grids.All(grid => placement == null ? grid.Target == 0
                    : grid is { Target: 1, Orientation: 0 } && (!underlay || grid.Segments.Length == 0))) continue;

            var outer = boundary.Select(InPlan).ToList();
            if (clip is { } crop)
                outer = ElevationPrinter.ClipToWindow(outer, crop.X0, crop.X1, crop.Y0, crop.Y1);
            if (outer.Count < 3) continue;
            var outline = new List<IReadOnlyList<(double X, double Y)>>
                { outer.Select(p => (toX(p.X), toY(p.Y))).ToArray() };
            outline.AddRange((face.InnerVertices ?? []).Select(hole => hole.Select(Point).ToArray()));
            var color = new PdfColor(Channel(rgb & 255), Channel((rgb >> 8) & 255), Channel((rgb >> 16) & 255));
            page.BeginPolygonClip(outline);
            ClipPatternAtStairs(page, outline[0], height, stairCovers, clipOpen: true);
            if (!seeThrough && (placement == null || hideModelPatterns))
                // A higher floor, flat or sloped, hides the pattern of the floor under it, except in wireframe.
                foreach (var above in upward.Where(other => other.OuterVertices!.All(p => p[2] >= height - 1e-6)
                    && other.OuterVertices!.Any(p => p[2] > height + 1e-6)
                    && other.OuterVertices!.Any(p => p[2] <= range.Cut) && Overlaps(other.OuterVertices!, boundary)))
                {
                    var rings = new List<IReadOnlyList<(double X, double Y)>>
                        { outline[0], above.OuterVertices!.Select(Point).ToArray() };
                    rings.AddRange((above.InnerVertices ?? []).Select(hole => hole.Select(Point).ToArray()));
                    page.IntersectPolygonClip(rings);
                }
            if (placement == null)
            {
                // Solid lines closer than the pen would only pile up into a fill.
                var grids = pattern.Grids.Where(grid => grid.Segments.Length > 0
                    || Math.Abs(grid.Offset) * FeetToMillimetres > pen).ToList();
                foreach (var line in FillHatch.Strokes([outline[0]], grids, toX(0), toY(0), continuousLines: true))
                    page.DrawLine(line.X1, line.Y1, line.X2, line.Y2, pen, color);
                drafted.Add(new(height, pattern.Grids, boundary.Select(InPlan).ToList()));
            }
            else
            {
                var origin = Point(placement.Origin);
                var u = Vector(placement.U);
                var v = Vector(placement.V);
                foreach (var grid in pattern.Grids)
                {
                    if (FillHatch.ProjectGrid(grid, origin, u, v) is not { } projection) continue;
                    if (!underlay && (projection.Spacing <= pen || projection.Segments?.Sum() <= pen)) continue;
                    var paperGrid = new TfBlockDeserializer.PatternGrid(projection.Angle, 0, 0,
                        projection.Shift / FeetToMillimetres, projection.Spacing / FeetToMillimetres,
                        projection.Segments?.Select(length => length / FeetToMillimetres).ToArray() ?? []);
                    foreach (var line in FillHatch.Strokes([paper ?? outline[0]], [paperGrid],
                        projection.X, projection.Y, continuousLines: true))
                        page.DrawLine(line.X1, line.Y1, line.X2, line.Y2, pen, color);
                }
            }
            page.EndClip();
        }
        return drafted;

        static bool Overlaps(List<double[]> a, List<double[]> b) =>
            a.Min(p => p[0]) < b.Max(p => p[0]) && a.Max(p => p[0]) > b.Min(p => p[0])
            && a.Min(p => p[1]) < b.Max(p => p[1]) && a.Max(p => p[1]) > b.Min(p => p[1]);
        double Channel(int value) => fade + (1 - fade) * value / 255d;
    }
}
