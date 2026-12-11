using RvtIO.BuiltIns;
using RvtIO.Internal;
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
        IReadOnlyList<DetailAnnotations.BreakLine>? breaks = null, ViewCropFrame? plane = null,
        IReadOnlyList<Element>? only = null, Action<double, double>? drawn = null)
    {
        // A drafting view stores no directions of its own, so its crop frame gives the plane.
        double[]? planeOrigin = plane == null ? view.ViewOrigin : [plane.OriginX, plane.OriginY, plane.OriginZ];
        if (planeOrigin is not { Length: 3 } origin
            || (plane?.Right ?? view.ViewHorizontalDirection) is not { Length: 3 } right
            || (plane?.Up ?? view.ViewVerticalDirection) is not { Length: 3 } up
            || document.RawData.FillPatterns is not { } patterns)
            return;

        var hiddenCategories = document.RawData.ViewHiddenCategories?.GetValueOrDefault(view.Id);
        double anchorX = ToX(origin), anchorY = ToY(origin);
        int clips = 0;
        IEnumerable<Element> source = (IEnumerable<Element>?)only ?? document.Elements;
        foreach (var element in source)
            if (element.RepeatingDetail is { } detail && Visible(element))
                DrawRepeatingDetail(detail);

        foreach (var element in source)
        {
            if (element.FilledRegionSketch is not { } region || !Visible(element)
                || document.GetElement(element.TypeId)?.FilledRegionStyle is not { } style
                || !PenWidths.TryGetStyle(document, style.CategoryId, false, out _, out int foregroundColor)
                || !patterns.TryGetValue(style.ForegroundId, out var foreground)
                || !IsDrafting(foreground.Grids)) continue;

            var background = patterns.GetValueOrDefault(style.BackgroundId).Grids;
            if (style.BackgroundId > 0 && (background == null || !IsDrafting(background))) continue;
            var rings = ClosedRings(region.Edges.Select(edge =>
                ((ToX(edge.Start), ToY(edge.Start)), (ToX(edge.End), ToY(edge.End)))).ToArray());
            if (rings == null) continue;

            EnsureClips();
            Report(rings);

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

        foreach (var element in source)
        {
            if (element.DetailSymbolFills == null && element.DetailSymbolLines == null || !Visible(element)
                || breaks?.Any(detail => detail.ElementId == element.Id) == true
                || (element.DetailSymbolPlacement ?? element.Transform)
                    is not { Origin.Length: 3, BasisX.Length: 3, BasisY.Length: 3, BasisZ.Length: 3 } placement
                || Math.Abs(Project(placement.BasisZ, right)) > 1e-6 || Math.Abs(Project(placement.BasisZ, up)) > 1e-6)
                continue;

            double x = ToX(placement.Origin), y = ToY(placement.Origin);
            double xx = Project(placement.BasisX, right) / scale, xy = Project(placement.BasisX, up) / scale;
            double yx = Project(placement.BasisY, right) / scale, yy = Project(placement.BasisY, up) / scale;
            double determinant = xx * yy - xy * yx;
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(determinant) || determinant == 0) continue;
            (double X, double Y) Placed(double[] point) =>
                (x + xx * point[0] + yx * point[1], y + xy * point[0] + yy * point[1]);
            DrawDetailFills(element.DetailSymbolFills ?? [], Placed);
            foreach (var curve in element.DetailSymbolLines ?? []) DrawFamilyCurve(curve, Placed);
        }

        for (int i = 0; i < clips; i++) page.EndClip();

        bool Visible(Element element) => element.OwnerViewId == view.Id
            && !ViewPhaseVisibility.Hides(document.RawData, view.Id, element.Id)
            && (element.CategoryId is not int category || hiddenCategories?.Contains(category) != true);

        void EnsureClips()
        {
            if (clips != 0) return;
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

        double ToX(double[] point) => (Project(point, right) - minX) / scale + originX;
        double ToY(double[] point) => (Project(point, up) - minY) / scale + originY;

        void DrawRepeatingDetail(PlacedRepeatingDetail detail)
        {
            var placement = detail.Placement;
            var transform = placement.Transform;
            double[] start = [transform[9], transform[10], transform[11]];
            var next = ElementBuilder.TransformGeometryPoint(placement.Step, transform);
            double dx = ToX(next) - ToX(start), dy = ToY(next) - ToY(start);
            if (!double.IsFinite(dx) || !double.IsFinite(dy) || placement.Count > 1 && dx == 0 && dy == 0) return;

            (double X, double Y) ProjectToPaper(double[] point)
            {
                var world = ElementBuilder.TransformGeometryPoint(point, transform);
                return (ToX(world), ToY(world));
            }

            if (detail.Fills.Any(fill => !TryDetailStyle(fill, out _, out _))) return;
            DrawDetailFills(detail.Fills, ProjectToPaper, placement.Count, dx, dy);
        }

        bool TryDetailStyle(DetailSymbolFill fill, out IReadOnlyList<TfBlockDeserializer.PatternGrid>? grids, out PdfColor color)
        {
            grids = null;
            color = default;
            if (fill.PatternId <= 0) return true;
            if (!patterns.TryGetValue(fill.PatternId, out var pattern) || !IsDrafting(pattern.Grids)) return false;
            int rgb = (int)fill.Color;
            if (fill.Color == GRepParserV2.DetailColorFromStyle)
            {
                if (document.RawData.GraphicsStylePens?.TryGetValue(fill.StyleId, out var style) != true) return false;
                rgb = style.Color;
            }
            if (rgb is < 0 or > 0xffffff) return false;
            grids = pattern.Grids;
            color = Color(rgb);
            return true;
        }

        void DrawDetailFills(IReadOnlyList<DetailSymbolFill> fills, Func<double[], (double X, double Y)> project,
            int count = 1, double dx = 0, double dy = 0)
        {
            foreach (var fill in fills)
            {
                if (!TryDetailStyle(fill, out var grids, out var color)) continue;
                var rings = fill.Rings.Select(ring => ring.Select(project).ToArray()).ToArray();
                EnsureClips();
                for (int copy = 0; copy < count; copy++)
                {
                    var translated = rings.Select(ring => (IReadOnlyList<(double X, double Y)>)ring.Select(p =>
                        (p.X + copy * dx, p.Y + copy * dy)).ToArray()).ToList();
                    Report(translated);
                    if (fill.Masking) page.FillPolygons(translated, new(1, 1, 1), evenOdd: true);
                    if (grids != null) DrawHatch(translated, grids, color);
                }
            }
            foreach (var fill in fills)
            {
                if (!TryDetailStyle(fill, out _, out _)) continue;
                foreach (var stroke in fill.Outline ?? [])
                    DrawStroke(stroke);
            }
            void DrawStroke(StyledModelLine stroke)
            {
                if (document.RawData.GraphicsStylePens?.TryGetValue(stroke.StyleId, out var style) != true
                    || style.CategoryId == (int)BuiltInCategory.OST_InvisibleLines
                    || hiddenCategories?.Contains(style.CategoryId) == true
                    || style.LinePatternId != -3000010 || style.Color is < 0 or > 0xffffff
                    || document.RawData.PenWidthTable is not { } pens
                    || !PenWidths.TryPenWidth(pens, style.PenNumber, (int)Math.Round(scale), out double width))
                    return;

                var (x0, y0) = project(stroke.Start);
                var (x1, y1) = project(stroke.End);
                for (int copy = 0; copy < count; copy++)
                    page.DrawLine(x0 + copy * dx, y0 + copy * dy, x1 + copy * dx, y1 + copy * dy, width, Color(style.Color));
            }
        }

        // A line or arc of a detail family, in its own line style, with round ends and joints. A dash pattern runs along
        // the whole curve.
        void DrawFamilyCurve(DetailSymbolCurve curve, Func<double[], (double X, double Y)> project)
        {
            if (document.RawData.GraphicsStylePens?.TryGetValue(curve.StyleId, out var style) != true
                || style.CategoryId == (int)BuiltInCategory.OST_InvisibleLines
                || hiddenCategories?.Contains(style.CategoryId) == true || style.Color is < 0 or > 0xffffff
                || document.RawData.PenWidthTable is not { } pens
                || !PenWidths.TryPenWidth(pens, style.PenNumber, (int)Math.Round(scale), out double width))
                return;
            double[] dashes = [];
            if (style.LinePatternId != -3000010
                && !LinePatterns.TryGetPatternDashes(document, style.LinePatternId, out dashes))
                return;

            var points = curve.Points.Select(project).ToArray();
            double length = 0;
            for (int i = 1; i < points.Length; i++)
                length += Math.Sqrt(Math.Pow(points[i].X - points[i - 1].X, 2) + Math.Pow(points[i].Y - points[i - 1].Y, 2));
            EnsureClips();
            Report([points]);
            page.DrawRoundDashedPolyline(points, width,
                dashes.Length == 0 ? dashes : LinePatterns.FitEndpointDashes(length * 72 / 25.4, dashes), Color(style.Color));
        }

        void Report(IEnumerable<IReadOnlyList<(double X, double Y)>> outlines)
        {
            if (drawn == null) return;
            foreach (var outline in outlines)
                foreach (var (x, y) in outline)
                    drawn(x, y);
        }

        void DrawHatch(List<IReadOnlyList<(double X, double Y)>> rings,
            IReadOnlyList<TfBlockDeserializer.PatternGrid> grids, PdfColor color)
        {
            if (grids.Count == 0)
            {
                // A solid fill of any colour is opaque, also over the views below.
                page.CoverBelow(rings, evenOdd: true);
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
