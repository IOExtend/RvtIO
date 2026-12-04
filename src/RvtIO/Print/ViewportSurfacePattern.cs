using RvtIO.Model;

namespace RvtIO.Print;

internal sealed class ViewportSurfacePattern
{
    private readonly (FillHatch.ModelGrid Model, double Cos, double Sin, double Period)[] _grids;
    private readonly double _width;
    private readonly int? _unlitColor;
    internal int Color { get; }

    private ViewportSurfacePattern(IEnumerable<FillHatch.ModelGrid> grids, double width, int color, int? unlitColor = null)
    {
        _grids = grids.Select(grid => (grid, Math.Cos(grid.Angle), Math.Sin(grid.Angle), grid.Segments?.Sum() ?? 0)).ToArray();
        _width = width;
        _unlitColor = unlitColor;
        Color = color == 0xffffff ? 0xfefefe : color;
    }

    internal static ViewportSurfacePattern? Create(RvtDocument document, GeoFace face,
        Func<double[], (double X, double Y)> project, double offsetX, double offsetY, double width, int? unlitColor = null)
    {
        var solid = FillHatch.ProjectModelGrid(document, face, project);
        IReadOnlyList<FillHatch.ModelGrid>? grids = solid != null ? [solid] : FillHatch.ProjectDashedModelGrids(document, face, project);
        if (grids == null) return null;
        int color = 0;
        if ((face.RenderStyleId ?? face.NestedRenderStyleId) is int materialId
            && document.RawData.MaterialPatterns?.TryGetValue(materialId, out var material) == true
            && material.SurfacePatternId == face.ModelPattern?.PatternId
            && material.SurfacePatternColor is >= 0 and <= 0xffffff and int savedColor)
            color = savedColor;
        return new(grids.Select(grid => grid with { X = grid.X + offsetX, Y = grid.Y + offsetY }),
            width, color, solid != null ? unlitColor : null);
    }

    internal ViewportSurfacePattern ForRaster(double stepX, double stepY, double depthX, double depthY)
    {
        if (_unlitColor is not int unlit) return this;

        var (grid, cos, sin, _) = _grids[0];
        double depthAlongLine = depthX * cos + depthY * sin;
        double projectedLength = 1 / Math.Sqrt(1 + depthAlongLine * depthAlongLine);
        // The solar raster paints narrow model strokes with the unlit material as their background.
        // The projected half-pen attenuates the stroke color within a raster pixel.
        double pixelWidth = Math.Sqrt(stepX * stepY);
        double opacity = _width * projectedLength / (2 * pixelWidth);
        if (opacity >= 1) return this;
        int Blend(int shift)
        {
            int background = (unlit >> shift) & 255, foreground = (Color >> shift) & 255;
            return (int)Math.Round(background + (foreground - background) * opacity);
        }
        double sampleWidth = Math.Max(Math.Abs(sin) * stepX, Math.Abs(cos) * stepY);
        return new([grid], sampleWidth, Blend(0) | Blend(8) << 8 | Blend(16) << 16);
    }

    internal static ViewportSurfacePattern? CreateDraftingCut(RvtDocument document, int materialId,
        (double X, double Y) origin, (double X, double Y) u, (double X, double Y) v, double width)
    {
        if (document.RawData.MaterialPatterns?.TryGetValue(materialId, out var material) != true
            || document.RawData.FillPatterns?.TryGetValue(material.CutPatternId, out var pattern) != true
            || pattern.Grids.Count == 0
            || !pattern.Grids.All(grid => grid is { Target: 0, Orientation: 0 })) return null;
        var grids = new List<FillHatch.ModelGrid>(pattern.Grids.Count);
        foreach (var grid in pattern.Grids)
        {
            if (FillHatch.ProjectGrid(grid, origin, u, v) is not { } projected) return null;
            grids.Add(projected);
        }
        return new(grids, width, document.RawData.MaterialCutPatternColors?.GetValueOrDefault(materialId) ?? 0);
    }

    internal double Coverage(double x, double y, double stepX, double stepY)
    {
        double uncovered = 1;
        foreach (var (grid, cos, sin, period) in _grids)
        {
            double dx = x - grid.X, dy = y - grid.Y;
            double perpendicular = -dx * sin + dy * cos;
            double footprint = Math.Abs(sin) * stepX + Math.Abs(cos) * stepY;
            if (grid.Segments is not { } segments)
            {
                // Integrate the parallel bands over the pixel's projected width, including subpixel grids.
                double width = Math.Min(_width, grid.Spacing);
                double InkLength(double p)
                {
                    double bands = Math.Floor(p / grid.Spacing);
                    return bands * width + Math.Min(p - bands * grid.Spacing, width);
                }
                double edge = perpendicular + width / 2 - footprint / 2;
                uncovered *= 1 - Math.Clamp((InkLength(edge + footprint) - InkLength(edge)) / footprint, 0, 1);
                continue;
            }

            double row = Math.Round(perpendicular / grid.Spacing);
            double distance = perpendicular - row * grid.Spacing;
            double lo = Math.Max(distance - footprint / 2, -_width / 2);
            double hi = Math.Min(distance + footprint / 2, _width / 2);
            if (hi <= lo) continue;
            double phase = dx * cos + dy * sin - row * grid.Shift;
            phase -= Math.Floor(phase / period) * period;
            for (int i = 0; i < segments.Length; i++)
            {
                if (phase < segments[i])
                {
                    if (i % 2 == 0) uncovered *= 1 - (hi - lo) / footprint;
                    break;
                }
                phase -= segments[i];
            }
        }
        return 1 - uncovered;
    }
}
