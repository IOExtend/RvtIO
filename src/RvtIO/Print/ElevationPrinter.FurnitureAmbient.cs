using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private sealed record FurnitureAmbientFill(List<List<Point>> Rings, AmbientPatch Shade);

    private static Dictionary<List<Point>, FurnitureAmbientFill?>? BatchFurnitureAmbient(
        ElevationContent content, double scale, (double X0, double Y0, double X1, double Y1)? crop)
    {
        if (content.FurnitureAmbientSurfaces is not { Count: > 0 } surfaces || content.AmbientTones == null)
            return null;

        var faces = content.Faces;
        var groups = Enumerable.Range(0, faces.Count)
            .Select(index => (Index: index, Ring: VisibleRing(faces[index].Points)))
            .Where(item => item.Ring != null)
            .GroupBy(item => surfaces[faces[item.Index].Points]);
        var result = new Dictionary<List<Point>, FurnitureAmbientFill?>();
        foreach (var group in groups)
        {
            var candidates = group.ToArray();
            if (candidates.Length < 2) continue;
            var rings = candidates.Select(item => item.Ring!).ToList();
            var bounds = Bounds(rings.SelectMany(ring => ring));
            var members = candidates.Select(item => item.Index).ToHashSet();
            // Paint the batch at its nearest member only when intervening fills cannot cover its silhouette.
            bool blocked = false;
            for (int index = candidates[0].Index + 1; index < candidates[^1].Index; index++)
            {
                if (members.Contains(index)) continue;
                var other = Bounds(faces[index].Points);
                if (other.X1 <= bounds.X0 || other.X0 >= bounds.X1
                    || other.Y1 <= bounds.Y0 || other.Y0 >= bounds.Y1) continue;
                blocked = true;
                break;
            }
            if (blocked) continue;
            var shades = candidates.Select(item => content.AmbientTones[faces[item.Index].Points]).ToArray();
            var fill = Combine(rings, shades, bounds, scale);
            if (fill == null) continue;
            for (int i = 0; i < rings.Count; i++)
                result.Add(faces[candidates[i].Index].Points, i == rings.Count - 1 ? fill : null);
        }
        return result.Count > 0 ? result : null;

        List<Point>? VisibleRing(List<Point> ring)
        {
            if (!surfaces.ContainsKey(ring) || content.AmbientTones.GetValueOrDefault(ring) is not { ThroughGlass: null } shade
                || content.FaceOpenings?.ContainsKey(ring) == true || content.ModelHatches?.ContainsKey(ring) == true
                || content.Hatch?.Faces.ContainsKey(ring) == true || content.Hatch?.Regions?.ContainsKey(ring) == true
                || content.Hatch?.DashedFaces.ContainsKey(ring) == true || content.DetailGlass?.ContainsKey(ring) == true
                || content.Glazing?.IsPane(ring) == true || content.CastShadows?.ContainsKey(ring) == true
                || content.ScreenTones?.ContainsKey(ring) == true || content.FaceFills?.ContainsKey(ring) == true
                || content.SolidSurfaces?.ContainsKey(ring) == true || content.TerrainClippedFaces?.ContainsKey(ring) == true
                || content.WallClippedFaces?.ContainsKey(ring) == true) return null;
            if (crop is { } rect)
                ring = ClipToWindow(ring, rect.X0, rect.X1, rect.Y0, rect.Y1);
            if (ring.Count < 3) return null;
            var bounds = Bounds(ring);
            return bounds.X0 >= shade.X0 && bounds.X1 <= shade.X1 && bounds.Y0 >= shade.Y0 && bounds.Y1 <= shade.Y1
                ? ring : null;
        }
    }

    private static FurnitureAmbientFill? Combine(List<List<Point>> rings, AmbientPatch[] shades,
        (double X0, double Y0, double X1, double Y1) bounds, double scale)
    {
        const double pixelsPerMillimetre = 288 / 25.4;
        const int rasterLimit = 2048;
        var (left, bottom, right, top) = bounds;
        double width = right - left, height = top - bottom;
        if (!(width > 0 && height > 0)) return null;
        int columns = (int)Math.Clamp(Math.Ceiling(width / scale * pixelsPerMillimetre), 1, rasterLimit);
        int rows = (int)Math.Clamp(Math.Ceiling(height / scale * pixelsPerMillimetre), 1, rasterLimit);
        // Keep the point-in-polygon work within the shaded viewport's pixel budget.
        if ((long)columns * rows * rings.Count > (long)rasterLimit * rasterLimit) return null;
        var rgb = new byte[columns * rows * 3];
        for (int row = 0; row < rows; row++)
        {
            double y = top - (row + 0.5) * height / rows;
            for (int column = 0; column < columns; column++)
            {
                double x = left + (column + 0.5) * width / columns;
                int facet = -1;
                double nearest = double.PositiveInfinity;
                for (int i = rings.Count - 1; i >= 0; i--)
                {
                    if (PointInPolygon(x, y, rings[i]))
                    {
                        facet = i;
                        break;
                    }
                    // Extend the edge tone outside the vector clip for image interpolation at its boundary.
                    double distance = ClosestPolygonPoint(x, y, rings[i]).DistanceSquared;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    facet = i;
                }
                int pixel = 3 * (row * columns + column);
                Sample(shades[facet], x, y, rgb.AsSpan(pixel, 3));
            }
        }
        var image = new PdfRasterImage(columns, rows, rgb) { Interpolate = true };
        var union = rings.Select(ring => PlanPrinter.SignedArea(ring) < 0 ? ring.AsEnumerable().Reverse().ToList() : ring).ToList();
        return new(union, new(image, left, bottom, right, top));
    }

    private static (double X0, double Y0, double X1, double Y1) Bounds(IEnumerable<Point> points)
    {
        var ring = points as List<Point> ?? points.ToList();
        return (ring.Min(point => point.X), ring.Min(point => point.Y),
            ring.Max(point => point.X), ring.Max(point => point.Y));
    }

    private static void Sample(AmbientPatch patch, double x, double y, Span<byte> rgb)
    {
        var image = patch.Image;
        double column = Math.Clamp((x - patch.X0) * image.Width / (patch.X1 - patch.X0) - 0.5, 0, image.Width - 1);
        double row = Math.Clamp((patch.Y1 - y) * image.Height / (patch.Y1 - patch.Y0) - 0.5, 0, image.Height - 1);
        int x0 = (int)column, y0 = (int)row;
        int x1 = Math.Min(x0 + 1, image.Width - 1), y1 = Math.Min(y0 + 1, image.Height - 1);
        double fx = column - x0, fy = row - y0;
        for (int channel = 0; channel < rgb.Length; channel++)
        {
            double top = Mix(Pixel(x0, y0), Pixel(x1, y0), fx);
            double bottom = Mix(Pixel(x0, y1), Pixel(x1, y1), fx);
            rgb[channel] = (byte)Math.Round(Mix(top, bottom, fy));
            byte Pixel(int i, int j) => image.Rgb[3 * (j * image.Width + i) + channel];
        }

        static double Mix(double a, double b, double t) => a + (b - a) * t;
    }
}
