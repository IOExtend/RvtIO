using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Pdf;

namespace RvtIO.Print;

/// <summary>Draws a decoded fill pattern inside a polygon: each line family's dashes, in page millimetres.</summary>
internal static class FillHatch
{
    private const double FeetToMillimetres = 304.8;

    internal static PdfColor? SolidMaterialPattern(RvtDocument document, int? materialId, bool cut)
    {
        if (materialId is not (> 0 and int id)
            || document.RawData.MaterialPatterns?.TryGetValue(id, out var pattern) != true) return null;
        int patternId = cut ? pattern.CutPatternId : pattern.SurfacePatternId;
        if (patternId <= 0 || document.RawData.FillPatterns?.TryGetValue(patternId, out var fill) != true
            || fill.Grids.Count != 0) return null;

        int? rgb = cut ? document.RawData.MaterialCutPatternColors?.GetValueOrDefault(id, -1) : pattern.SurfacePatternColor;
        return rgb is >= 0 and <= 0xffffff and int color
            ? new PdfColor((color & 255) / 255d, ((color >> 8) & 255) / 255d, (color >> 16) / 255d) : null;
    }

    /// <summary>The colour a solid fill pattern paints with; null when the pattern is missing or draws lines.</summary>
    internal static PdfColor? SolidFill(RvtDocument document, int patternId, int bgr)
        => patternId > 0 && document.RawData.FillPatterns?.TryGetValue(patternId, out var fill) == true
            && fill.Grids.Count == 0 && bgr is >= 0 and <= 0xffffff
            ? new PdfColor((bgr & 255) / 255d, ((bgr >> 8) & 255) / 255d, (bgr >> 16) / 255d) : null;

    /// <summary>The shading colour a Consistent Colors view paints a face of the material with; null for a material that
    /// is transparent or takes its colour from a render appearance, unless the file was read by its own schema and stores the same
    /// colour for that appearance.</summary>
    internal static PdfColor? ShadingColor(RvtDocument document, int? materialId)
    {
        if (materialId is not (> 0 and int id) || document.GetElement(id) is not { SerializedMaterialTransparency: not > 0 } material
            || material.LookupParameter(BuiltInParameter.MATERIAL_PARAM_COLOR)?.Value is not int rgb
            || rgb is < 0 or > 0xffffff
            || material.SerializedMaterialUsesRenderAppearance == true
                && !(material.ReadByOwnSchema && material.SerializedMaterialAssetColor == rgb)) return null;
        return new PdfColor((rgb & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb >> 16) / 255d);
    }

    internal sealed record ModelGrid(double X, double Y, double Angle, double Spacing,
        double Shift = 0, double[]? Segments = null);

    // shortcut: a single continuous model grid with an authored face placement.
    internal static ModelGrid? ProjectModelGrid(RvtDocument document, GeoFace face,
        Func<double[], (double X, double Y)> inView)
    {
        if (face.ModelPattern is not { } placement
            || document.RawData.FillPatterns?.TryGetValue(placement.PatternId, out var pattern) != true
            || pattern.Grids is not [{ Target: 1, Segments.Length: 0, Offset: > 0 } grid]) return null;
        return ProjectGrid(placement, grid, inView);
    }

    internal static IReadOnlyList<ModelGrid>? ProjectDashedModelGrids(RvtDocument document, GeoFace face,
        Func<double[], (double X, double Y)> inView)
    {
        if (face.ModelPattern is not { } placement
            || document.RawData.FillPatterns?.TryGetValue(placement.PatternId, out var pattern) != true
            || pattern.Grids.Count == 0
            || !pattern.Grids.All(grid => grid is { Target: 1, Orientation: 0, Segments.Length: > 0 })) return null;
        var grids = new List<ModelGrid>(pattern.Grids.Count);
        foreach (var grid in pattern.Grids)
        {
            if (ProjectGrid(placement, grid, inView) is not { } projected) return null;
            grids.Add(projected);
        }
        return grids;
    }

    private static ModelGrid? ProjectGrid(RvtIO.Internal.ModelFacePattern placement,
        TfBlockDeserializer.PatternGrid grid, Func<double[], (double X, double Y)> inView)
        => ProjectGrid(grid, inView(placement.Origin), inView(placement.U), inView(placement.V));

    internal static ModelGrid? ProjectGrid(TfBlockDeserializer.PatternGrid grid,
        (double X, double Y) origin, (double X, double Y) u, (double X, double Y) v)
    {
        var (ax, ay) = origin;
        var (ux, uy) = u;
        var (vx, vy) = v;
        double cos = Math.Cos(grid.Angle), sin = Math.Sin(grid.Angle);
        double dx = cos * ux + sin * vx, dy = cos * uy + sin * vy;
        double length = Math.Sqrt(dx * dx + dy * dy);
        double nx = -sin * ux + cos * vx, ny = -sin * uy + cos * vy;
        double signedSpacing = (dx * ny - dy * nx) / length * grid.Offset;
        double spacing = Math.Abs(signedSpacing);
        double x = ax + grid.OriginX * ux + grid.OriginY * vx;
        double y = ay + grid.OriginX * uy + grid.OriginY * vy;
        if (!double.IsFinite(spacing) || spacing <= 1e-6 || !double.IsFinite(x) || !double.IsFinite(y)) return null;
        double angle = Math.Atan2(dy, dx);
        if (grid.Segments.Length == 0) return new ModelGrid(x, y, angle, spacing);

        double shift = grid.Shift * length + grid.Offset * (dx * nx + dy * ny) / length;
        if (signedSpacing < 0) shift = -shift;
        var segments = grid.Segments.Select(segment => segment * length).ToArray();
        double period = segments.Sum();
        return double.IsFinite(shift) && double.IsFinite(period)
            && period > 0 && segments.All(segment => segment >= 0)
            ? new ModelGrid(x, y, angle, spacing, shift, segments) : null;
    }

    /// <summary>Draws the dashes of <paramref name="grids"/> clipped to <paramref name="polygon"/>. The polygon,
    /// the anchor and the pen width are in page millimetres; the pattern's own lengths are feet, read as drafting
    /// pattern paper lengths (they do not scale with the view).</summary>
    internal static void Draw(PdfPage page, IReadOnlyList<(double X, double Y)> polygon,
        IReadOnlyList<TfBlockDeserializer.PatternGrid> grids, double anchorX, double anchorY, double width)
    {
        foreach (var line in Strokes([polygon], grids, anchorX, anchorY))
            page.DrawLine(line.X1, line.Y1, line.X2, line.Y2, width);
    }

    internal static void DrawOnCylinder(PdfPage page, IReadOnlyList<(double X, double Y)> polygon,
        IReadOnlyList<TfBlockDeserializer.PatternGrid> grids, double axisX, double radius,
        double anchorX, double anchorY, double width, PdfColor? color = null)
    {
        if (!grids.All(grid => double.IsFinite(grid.Angle) && double.IsFinite(grid.OriginX)
            && double.IsFinite(grid.OriginY) && double.IsFinite(grid.Shift)
            && Math.Abs(grid.Offset) * FeetToMillimetres is > 0.1 and < double.PositiveInfinity
            && grid.Segments.All(length => length >= 0)
            && grid.Segments.Sum() * FeetToMillimetres is > 0 and < double.PositiveInfinity))
            return;

        double half = width / 2;
        double Unroll(double x) => axisX + radius * Math.Asin(Math.Clamp((x - axisX) / radius, -1, 1));
        double left = Unroll(polygon.Min(p => p.X)) - half, right = Unroll(polygon.Max(p => p.X)) + half;
        double bottom = polygon.Min(p => p.Y) - half, top = polygon.Max(p => p.Y) + half;
        (double X, double Y)[] envelope = [(left, bottom), (right, bottom), (right, top), (left, top)];
        page.BeginPolygonClip([polygon]);
        var projected = Strokes([envelope], grids, anchorX, anchorY).Select(ProjectStroke);
        if (color is { } ink) page.FillPolygons(projected, ink);
        else page.FillPolygonUnion(projected, 0);
        page.EndClip();

        // Project the entire round-ended stroke so both its length and pen footprint compress at the tangents.
        IReadOnlyList<(double X, double Y)> ProjectStroke((double X1, double Y1, double X2, double Y2) stroke)
        {
            double angle = Math.Atan2(stroke.Y2 - stroke.Y1, stroke.X2 - stroke.X1);
            double nx = -Math.Sin(angle) * half, ny = Math.Cos(angle) * half;
            // Bound the error of a chord approximating the projected sides to 0.005 mm on paper.
            int divisions = Math.Max(1, (int)Math.Ceiling(Math.Abs(stroke.X2 - stroke.X1) / Math.Sqrt(0.04 * radius)));
            var rim = new List<(double X, double Y)>(18 + 2 * (divisions - 1));
            Cap(stroke.X2, stroke.Y2, angle - Math.PI / 2);
            Side(stroke.X2 + nx, stroke.Y2 + ny, stroke.X1 + nx, stroke.Y1 + ny);
            Cap(stroke.X1, stroke.Y1, angle + Math.PI / 2);
            Side(stroke.X1 - nx, stroke.Y1 - ny, stroke.X2 - nx, stroke.Y2 - ny);
            return rim;

            void Cap(double x, double y, double start)
            {
                for (int i = 0; i <= 8; i++)
                {
                    double a = start + i * Math.PI / 8;
                    Add(x + half * Math.Cos(a), y + half * Math.Sin(a));
                }
            }

            void Side(double x0, double y0, double x1, double y1)
            {
                for (int i = 1; i < divisions; i++)
                {
                    double t = (double)i / divisions;
                    Add(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
                }
            }

            void Add(double x, double y) => rim.Add((axisX + radius *
                Math.Sin(Math.Clamp((x - axisX) / radius, -Math.PI / 2, Math.PI / 2)), y));
        }
    }

    internal static List<PdfLinePattern>? DraftingTiles(IReadOnlyList<TfBlockDeserializer.PatternGrid> grids,
        double anchorX, double anchorY, double width, bool continuousLines = false)
    {
        var tiles = new List<PdfLinePattern>();
        foreach (var grid in grids)
        {
            bool continuous = grid.Segments.Length == 0;
            if (continuous && !continuousLines) continue;
            double spacing = Math.Abs(grid.Offset) * FeetToMillimetres;
            double x = anchorX + grid.OriginX * FeetToMillimetres, y = anchorY + grid.OriginY * FeetToMillimetres;
            if (!double.IsFinite(spacing) || spacing <= width || !double.IsFinite(x)
                || !double.IsFinite(y) || !double.IsFinite(grid.Angle)) return null;
            if (continuous)
            {
                tiles.Add(new(spacing, grid.Angle, x, y, width));
                continue;
            }
            double shift = (grid.Offset < 0 ? -grid.Shift : grid.Shift) * FeetToMillimetres;
            var segments = grid.Segments.Select(segment => segment * FeetToMillimetres).ToArray();
            double period = segments.Sum();
            if (!double.IsFinite(shift) || !double.IsFinite(period) || period <= 0
                || segments.Any(segment => segment < 0)) return null;
            tiles.Add(new(spacing, grid.Angle, x, y, width, shift, segments));
        }
        return tiles;
    }

    internal static bool ClipToCircle(double centerX, double centerY, double radius,
        ref double x1, ref double y1, ref double x2, ref double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0)) return false;
        double ux = dx / length, uy = dy / length;
        double cx = centerX - x1, cy = centerY - y1;
        double distance = cx * uy - cy * ux;
        double spanSquared = radius * radius - distance * distance;
        if (!(spanSquared > 0)) return false;
        double halfSpan = Math.Sqrt(spanSquared);
        double along = cx * ux + cy * uy;
        double from = Math.Max(0, along - halfSpan), to = Math.Min(length, along + halfSpan);
        if (from >= to) return false;
        x2 = x1 + to * ux;
        y2 = y1 + to * uy;
        x1 += from * ux;
        y1 += from * uy;
        return true;
    }

    internal static IEnumerable<(double X1, double Y1, double X2, double Y2)> Strokes(
        IEnumerable<IReadOnlyList<(double X, double Y)>> polygons,
        IReadOnlyList<TfBlockDeserializer.PatternGrid> grids, double anchorX, double anchorY,
        bool continuousLines = false)
    {
        foreach (var grid in grids)
        {
            bool continuous = grid.Segments.Length == 0;
            if (continuous && !continuousLines) continue;
            double dx = Math.Cos(grid.Angle), dy = Math.Sin(grid.Angle);
            double nx = -dy, ny = dx;
            double offset = grid.Offset * FeetToMillimetres;
            double shift = grid.Shift * FeetToMillimetres;
            double period = 0;
            foreach (double segment in grid.Segments) period += segment * FeetToMillimetres;
            if (Math.Abs(offset) < 1e-9 || !continuous && period <= 0) continue;
            var segments = new double[grid.Segments.Length];
            for (int i = 0; i < segments.Length; i++) segments[i] = grid.Segments[i] * FeetToMillimetres;
            double ox = anchorX + grid.OriginX * FeetToMillimetres;
            double oy = anchorY + grid.OriginY * FeetToMillimetres;

            var rows = new SortedDictionary<int, List<(double From, double To)>>();
            foreach (var polygon in polygons)
            {
                if (polygon.Count < 3) continue;
                double minK = double.MaxValue, maxK = double.MinValue;
                foreach (var point in polygon)
                {
                    double k = ((point.X - ox) * nx + (point.Y - oy) * ny) / offset;
                    if (k < minK) minK = k;
                    if (k > maxK) maxK = k;
                }

                for (int k = (int)Math.Floor(minK); k <= (int)Math.Ceiling(maxK); k++)
                {
                    double bx = ox + k * (shift * dx + offset * nx);
                    double by = oy + k * (shift * dy + offset * ny);
                    var crossings = new List<double>(8);
                    for (int i = 0; i < polygon.Count; i++)
                    {
                        var a = polygon[i];
                        var b = polygon[(i + 1) % polygon.Count];
                        double ex = b.X - a.X, ey = b.Y - a.Y;
                        double den = dx * ey - dy * ex;
                        if (Math.Abs(den) < 1e-12) continue;
                        double t = ((a.X - bx) * ey - (a.Y - by) * ex) / den;
                        double u = ((bx - a.X) * dy - (by - a.Y) * dx) / -den;
                        if (u >= -1e-9 && u <= 1 + 1e-9) crossings.Add(t);
                    }
                    crossings.Sort();
                    for (int i = 0; i + 1 < crossings.Count; i += 2)
                    {
                        if (crossings[i + 1] - crossings[i] < 1e-9) continue;
                        if (!rows.TryGetValue(k, out var intervals)) rows[k] = intervals = [];
                        intervals.Add((crossings[i], crossings[i + 1]));
                    }
                }
            }

            foreach (var (k, intervals) in rows)
            {
                double bx = ox + k * (shift * dx + offset * nx);
                double by = oy + k * (shift * dy + offset * ny);
                foreach (var (ta, tb) in UnionIntervals(intervals))
                {
                    if (continuous)
                    {
                        yield return (bx + ta * dx, by + ta * dy, bx + tb * dx, by + tb * dy);
                        continue;
                    }
                    for (double start = Math.Floor(ta / period) * period; start < tb; start += period)
                    {
                        double cursor = start;
                        for (int segmentIndex = 0; segmentIndex < segments.Length; segmentIndex++)
                        {
                            double segment = segments[segmentIndex];
                            // The dash list alternates dash, gap, dash, ...: only even entries ink.
                            if (segmentIndex % 2 == 0 && segment > 0)
                            {
                                double from = Math.Max(cursor, ta), to = Math.Min(cursor + segment, tb);
                                if (to > from + 1e-9)
                                    yield return (bx + from * dx, by + from * dy, bx + to * dx, by + to * dy);
                            }
                            cursor += segment;
                        }
                    }
                }
            }
        }
    }

    // Terrain triangles may overlap or share a boundary. Ink each grid's covered intervals once.
    private static IEnumerable<(double From, double To)> UnionIntervals(List<(double From, double To)> intervals)
    {
        intervals.Sort((a, b) => a.From.CompareTo(b.From));
        var (from, to) = intervals[0];
        for (int i = 1; i < intervals.Count; i++)
        {
            var (nextFrom, nextTo) = intervals[i];
            if (nextFrom > to + 1e-9)
            {
                yield return (from, to);
                from = nextFrom;
            }
            to = Math.Max(to, nextTo);
        }
        yield return (from, to);
    }
}
