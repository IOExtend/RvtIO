using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

internal static class FilledRegions
{
    private const double FeetToMillimetres = 304.8;
    private const double HatchPen = 0.18;

    internal static void Draw(PdfPage page, RvtDocument document, Element view, double scale,
        double originX, double originY, double minX, double minY,
        (double X0, double Y0, double X1, double Y1)? crop = null,
        IReadOnlyList<DetailAnnotations.BreakLine>? breaks = null)
    {
        if (view.ViewOrigin is not { Length: 3 } origin || view.ViewHorizontalDirection is not { Length: 3 } right
            || view.ViewVerticalDirection is not { Length: 3 } up || document.RawData.FillPatterns is not { } patterns)
            return;

        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        double anchorX = ToX(origin), anchorY = ToY(origin);
        int clips = 0;
        foreach (var element in document.Elements)
        {
            if (element.OwnerViewId != view.Id || element.FilledRegionSketch is not { } region
                || ViewPhaseVisibility.Hides(document.RawData, view.Id, element.Id)
                || element.CategoryId is int category && hiddenCategories?.Contains(category) == true
                || document.GetElement(element.TypeId)?.FilledRegionStyle is not { } style
                || !PenWidths.TryGetStyle(document, style.CategoryId, false, out _, out int foregroundColor)
                || !patterns.TryGetValue(style.ForegroundId, out var foreground)
                || !IsDrafting(foreground.Grids)) continue;

            var background = patterns.GetValueOrDefault(style.BackgroundId).Grids;
            if (style.BackgroundId > 0 && (background == null || !IsDrafting(background))) continue;
            var rings = ClosedRings(region.Edges.Select(edge =>
                ((ToX(edge.Start), ToY(edge.Start)), (ToX(edge.End), ToY(edge.End)))).ToArray());
            if (rings == null) continue;

            if (clips == 0)
            {
                if (crop is { } cropRect)
                {
                    page.BeginClip((cropRect.X0 - minX) / scale + originX, (cropRect.Y0 - minY) / scale + originY,
                        (cropRect.X1 - cropRect.X0) / scale, (cropRect.Y1 - cropRect.Y0) / scale);
                    clips++;
                }
                if (breaks != null)
                {
                    double w = page.Size.WidthMillimetres, h = page.Size.HeightMillimetres;
                    (double X, double Y)[] paper = [(0, 0), (w, 0), (w, h), (0, h)];
                    foreach (var detail in breaks)
                    {
                        page.BeginPolygonClip([paper, detail.Mask.Select(p =>
                            ((p.X - minX) / scale + originX, (p.Y - minY) / scale + originY)).ToArray()]);
                        clips++;
                    }
                }
            }

            if (style.Masking) page.FillPolygons(rings, new(1, 1, 1), evenOdd: true);
            if (background != null) DrawHatch(rings, background, Color(style.BackgroundColor));
            DrawHatch(rings, foreground.Grids, Color(foregroundColor));

            foreach (var edge in region.Edges)
            {
                if (edge.CategoryId is 0 or -1 or (int)BuiltInCategory.OST_InvisibleLines) continue;
                if (PenWidths.TryGetStyle(document, edge.CategoryId, false, out int pen, out int color)
                    && PenWidths.TryAnnotationWidth(document, pen, out double width))
                    page.DrawLine(ToX(edge.Start), ToY(edge.Start), ToX(edge.End), ToY(edge.End), width, Color(color));
            }
        }

        for (int i = 0; i < clips; i++) page.EndClip();

        double ToX(double[] point) => (Project(point, right) - minX) / scale + originX;
        double ToY(double[] point) => (Project(point, up) - minY) / scale + originY;

        void DrawHatch(List<IReadOnlyList<(double X, double Y)>> rings,
            IReadOnlyList<TfBlockDeserializer.PatternGrid> grids, PdfColor color)
        {
            if (grids.Count == 0)
            {
                page.FillPolygons(rings, color, evenOdd: true);
                return;
            }
            if (FillHatch.DraftingTiles(grids, anchorX, anchorY, HatchPen) is not { } tiles) return;
            foreach (var tile in tiles)
                page.FillWithLinePattern(rings, tile with { Color = color }, evenOdd: true);
            foreach (var grid in grids.Where(g => g.Segments.Length == 0))
            {
                var pattern = new PdfLinePattern(Math.Abs(grid.Offset) * FeetToMillimetres, grid.Angle,
                    anchorX + grid.OriginX * FeetToMillimetres, anchorY + grid.OriginY * FeetToMillimetres, HatchPen)
                    { Color = color };
                page.FillWithLinePattern(rings, pattern, evenOdd: true);
            }
        }
    }

    internal static List<IReadOnlyList<(double X, double Y)>>? ClosedRings(
        ((double X, double Y) Start, (double X, double Y) End)[] edges)
    {
        var rings = new List<IReadOnlyList<(double X, double Y)>>();
        for (int i = 0; i < edges.Length;)
        {
            var (first, last) = edges[i++];
            var ring = new List<(double X, double Y)> { first };
            while (!Same(first, last))
            {
                if (ring.Any(point => Same(point, last))) return null;
                ring.Add(last);
                int next = -1;
                for (int j = i; j < edges.Length; j++)
                {
                    if (!Same(last, edges[j].Start) && !Same(last, edges[j].End)) continue;
                    if (next != -1) return null;
                    next = j;
                }
                if (next == -1) return null;
                (edges[i], edges[next]) = (edges[next], edges[i]);
                var edge = edges[i++];
                last = Same(last, edge.Start) ? edge.End : edge.Start;
            }
            double area = PlanPrinter.SignedArea(ring);
            if (ring.Count < 3 || !double.IsFinite(area) || Math.Abs(area) <= 1e-9) return null;
            rings.Add(ring);
        }
        return rings.Count > 0 ? rings : null;

        static bool Same((double X, double Y) a, (double X, double Y) b) =>
            Math.Abs(a.X - b.X) <= 1e-6 && Math.Abs(a.Y - b.Y) <= 1e-6;
    }

    private static bool IsDrafting(IReadOnlyList<TfBlockDeserializer.PatternGrid> grids) => grids.All(grid =>
        grid.Target == 0 && double.IsFinite(grid.Angle) && double.IsFinite(grid.OriginX)
        && double.IsFinite(grid.OriginY) && double.IsFinite(grid.Shift)
        && double.IsFinite(grid.Offset) && Math.Abs(grid.Offset) * FeetToMillimetres > HatchPen
        && grid.Segments.All(length => double.IsFinite(length) && length >= 0)
        && (grid.Segments.Length == 0 || grid.Segments.Sum() is > 0 and < double.PositiveInfinity));

    private static PdfColor Color(int rgb) => new((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, ((rgb >> 16) & 255) / 255d);

    private static double Project(double[] point, double[] axis) =>
        (point[0] * axis[0] + point[1] * axis[1] + point[2] * axis[2]) * FeetToMillimetres;
}
