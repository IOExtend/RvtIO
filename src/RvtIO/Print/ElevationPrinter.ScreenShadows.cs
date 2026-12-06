using RvtIO.Pdf;
using Point = (double X, double Y);

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    internal sealed class ScreenSpaceShadows(
        (double X0, double Y0, double X1, double Y1) crop, int scale, double ambientFraction)
    {
        // Screen-space approximation calibrated on a native wall/pane pair at 1:20,
        // with depth offsets and scales 1:30 and 1:40 checked separately.
        internal const double PaperRadius = 125;
        private const double DepthPerScale = 600;
        private const double DisplayGain = 247;
        private const int SampleCount = 512;
        private const int MaxGridSide = 1024;
        private const float DepthTolerance = 0.1f;

        internal IReadOnlyDictionary<List<Point>, AmbientPatch>? Calculate(
            List<(List<Point> Points, double Depth, bool Outline)> faces,
            IReadOnlyList<int> owners,
            IReadOnlyDictionary<List<Point>, List<List<Point>>> openings,
            HashSet<int> casterOwners,
            Dictionary<List<Point>, double> receivers,
            IReadOnlyDictionary<List<Point>, AmbientPatch>? localTones, double defaultGray = 1,
            IReadOnlyDictionary<List<Point>, double?>? baseFills = null,
            IReadOnlyList<FaceDepth?>? faceDepths = null)
        {
            if (casterOwners.Count == 0 || receivers.Count == 0 || scale <= 0 || ambientFraction <= 0)
                return null;
            double spanX = crop.X1 - crop.X0, spanY = crop.Y1 - crop.Y0;
            if (!(spanX > 0 && spanY > 0) || !double.IsFinite(spanX) || !double.IsFinite(spanY))
                return null;
            double step = Math.Max(scale * 25.4 / 72, Math.Max(spanX, spanY) / MaxGridSide);
            // Keep the last pixel centres inside the same saved crop as the PDF.
            int width = Math.Clamp((int)Math.Floor(spanX / step + 0.5), 1, MaxGridSide);
            int height = Math.Clamp((int)Math.Floor(spanY / step + 0.5), 1, MaxGridSide);
            double X(int i) => crop.X0 + (i + 0.5) * step;
            double Y(int j) => crop.Y0 + (j + 0.5) * step;
            int FirstX(double value) => Math.Clamp((int)Math.Ceiling((value - crop.X0) / step - 0.5), 0, width);
            int FirstY(double value) => Math.Clamp((int)Math.Ceiling((value - crop.Y0) / step - 0.5), 0, height);

            var withCasters = new float[width * height];
            var withoutCasters = new float[withCasters.Length];
            Array.Fill(withCasters, float.PositiveInfinity);
            Array.Fill(withoutCasters, float.PositiveInfinity);
            var crossings = new List<double>();
            var receiverPlanes = new Dictionary<List<Point>, FaceDepth>();
            foreach (int index in Enumerable.Range(0, faces.Count).OrderByDescending(i => faces[i].Depth))
            {
                var (ring, depth, _) = faces[index];
                var plane = faceDepths?[index];
                if (plane != null && receivers.ContainsKey(ring))
                    receiverPlanes.TryAdd(ring, plane);
                var holes = openings.GetValueOrDefault(ring);
                bool castsShadow = casterOwners.Contains(owners[index]);
                int bottom = FirstY(ring.Min(p => p.Y)), top = FirstY(ring.Max(p => p.Y));
                for (int j = bottom; j < top; j++)
                {
                    double y = Y(j);
                    crossings.Clear();
                    AddCrossings(ring, y, crossings);
                    if (holes != null)
                        foreach (var hole in holes) AddCrossings(hole, y, crossings);
                    crossings.Sort();
                    for (int k = 0; k + 1 < crossings.Count; k += 2)
                    {
                        int left = FirstX(crossings[k]), right = FirstX(crossings[k + 1]);
                        if (left >= right) continue;
                        if (faceDepths == null)
                        {
                            withCasters.AsSpan(j * width + left, right - left).Fill((float)depth);
                            if (!castsShadow) withoutCasters.AsSpan(j * width + left, right - left).Fill((float)depth);
                            continue;
                        }
                        // An oblique surface can move behind another face between two sample positions.
                        for (int i = left; i < right; i++)
                        {
                            int pixel = j * width + i;
                            float z = (float)(plane?.At(X(i), y) ?? depth);
                            withCasters[pixel] = Math.Min(withCasters[pixel], z);
                            if (!castsShadow) withoutCasters[pixel] = Math.Min(withoutCasters[pixel], z);
                        }
                    }
                }
            }

            double pixelRadius = PaperRadius * scale / step;
            float depthRadius = (float)(DepthPerScale * scale);
            var samples = new (int X, int Y, float Height)[SampleCount];
            float totalHeight = 0;
            double goldenAngle = Math.PI * (3 - Math.Sqrt(5));
            for (int i = 0; i < samples.Length; i++)
            {
                double part = (i + 0.5) / samples.Length;
                double radius = pixelRadius * Math.Sqrt(part), angle = (i + 0.5) * goldenAngle;
                float sampleHeight = (float)Math.Sqrt(1 - part);
                samples[i] = ((int)Math.Round(radius * Math.Cos(angle)),
                    (int)Math.Round(radius * Math.Sin(angle)), sampleHeight);
                totalHeight += sampleHeight;
            }

            var result = new Dictionary<List<Point>, AmbientPatch>();
            foreach (var (wall, depth) in receivers)
            {
                int left = FirstX(wall.Min(p => p.X)), right = FirstX(wall.Max(p => p.X));
                int bottom = FirstY(wall.Min(p => p.Y)), top = FirstY(wall.Max(p => p.Y));
                int w = right - left, h = top - bottom;
                if (w <= 0 || h <= 0) continue;
                var pixels = new byte[w * h * 3];
                Array.Fill(pixels, (byte)255);
                bool changed = false;
                var local = localTones?.GetValueOrDefault(wall);
                double baseGray = baseFills?.GetValueOrDefault(wall) ?? defaultGray;
                var wallPlane = receiverPlanes.GetValueOrDefault(wall);
                for (int j = bottom; j < top; j++)
                for (int i = left; i < right; i++)
                {
                    int pixel = j * width + i;
                    float wallDepth = (float)(wallPlane?.At(X(i), Y(j)) ?? depth);
                    if (Math.Abs(withCasters[pixel] - wallDepth) > DepthTolerance
                        || Math.Abs(withoutCasters[pixel] - wallDepth) > DepthTolerance)
                        continue;
                    float added = 0;
                    foreach (var (dx, dy, heightAtSample) in samples)
                    {
                        int x = i + dx, y = j + dy;
                        if ((uint)x >= (uint)width || (uint)y >= (uint)height) continue;
                        int tap = y * width + x;
                        if (withCasters[tap] == withoutCasters[tap]) continue;
                        added += Occupancy((wallDepth - withCasters[tap]) / depthRadius, heightAtSample)
                            - Occupancy((wallDepth - withoutCasters[tap]) / depthRadius, heightAtSample);
                    }
                    if (added <= 0) continue;
                    double original = local == null ? baseGray : LocalGray(local, X(i), Y(j));
                    double originalLinear = ToLinear(original);
                    double available = Math.Max(0, ambientFraction - (1 - originalLinear));
                    if (local?.BeforeSectionOpening is { } beforeOpening)
                    {
                        // The section opening attenuates the shaded result after local geometry blocks ambient light.
                        double modelLinear = ToLinear(LocalGray(local, X(i), Y(j), beforeOpening));
                        if (modelLinear > 0)
                            available = Math.Max(0, modelLinear - ToLinear(baseGray) * (1 - ambientFraction))
                                * originalLinear / modelLinear;
                    }
                    double screenLoss = 1 - ToLinear(1 - Math.Min(DisplayGain / 255 * added / totalHeight, 1));
                    byte gray = AmbientOcclusion.ToTone(originalLinear - screenLoss * available / ambientFraction);
                    if (gray >= Math.Round(original * 255)) continue;
                    int destination = ((top - 1 - j) * w + i - left) * 3;
                    pixels[destination] = pixels[destination + 1] = pixels[destination + 2] = gray;
                    changed = true;
                }
                if (changed)
                    result.Add(wall, new(new PdfRasterImage(w, h, pixels) { TransparentWhite = true },
                        crop.X0 + left * step, crop.Y0 + bottom * step,
                        crop.X0 + right * step, crop.Y0 + top * step));
            }
            return result.Count > 0 ? result : null;
        }

        internal static IReadOnlyDictionary<byte, AmbientPatch>? PlantTerrainTones(
            (double X0, double Y0, double X1, double Y1) crop,
            List<(List<Point> Ring, List<List<Point>>? Holes)> terrain,
            IReadOnlyDictionary<byte, List<List<Point>>> plants)
        {
            // The 1:100 Revit terrain controls constrain the filter's support and tonal range.
            // Only coverage beyond the ambient tone already present in the diffuse panels adds shade.
            const double radius = 19500;
            const double featherRadius = 1800;
            const double backgroundCoverage = 0.17;
            const double gain = 158;
            const double referenceCoverage = 35 / gain;
            const double transitionGain = referenceCoverage / (referenceCoverage - backgroundCoverage);
            const double gradedStartCoverage = 0.115;
            double x0 = Math.Max(crop.X0, plants.Values.SelectMany(r => r).Min(r => r.Min(p => p.X)));
            double y0 = Math.Max(crop.Y0, plants.Values.SelectMany(r => r).Min(r => r.Min(p => p.Y)));
            double x1 = Math.Min(crop.X1, plants.Values.SelectMany(r => r).Max(r => r.Max(p => p.X)));
            double y1 = Math.Min(crop.Y1, plants.Values.SelectMany(r => r).Max(r => r.Max(p => p.Y)));
            if (!(x0 < x1 && y0 < y1)) return null;
            double step = Math.Max(180, Math.Max(x1 - x0, y1 - y0) / 512);
            int width = (int)Math.Ceiling((x1 - x0) / step), height = (int)Math.Ceiling((y1 - y0) / step);
            int padding = (int)Math.Ceiling(radius / step);
            int paddedWidth = width + 2 * padding, paddedHeight = height + 2 * padding;
            double terrainX = x0 - padding * step, terrainY = y0 - padding * step;
            var coverage = new byte[paddedWidth * paddedHeight];
            var crossings = new List<double>();
            foreach (var (ring, holes) in terrain)
            {
                int bottom = Index(ring.Min(p => p.Y), terrainY, paddedHeight);
                int top = Index(ring.Max(p => p.Y), terrainY, paddedHeight);
                for (int j = bottom; j < top; j++)
                {
                    double y = terrainY + (j + 0.5) * step;
                    crossings.Clear();
                    AddCrossings(ring, y, crossings);
                    if (holes != null)
                        foreach (var hole in holes) AddCrossings(hole, y, crossings);
                    crossings.Sort();
                    for (int k = 0; k + 1 < crossings.Count; k += 2)
                    {
                        int left = Index(crossings[k], terrainX, paddedWidth);
                        int right = Index(crossings[k + 1], terrainX, paddedWidth);
                        coverage.AsSpan(j * paddedWidth + left, right - left).Fill(1);
                    }
                }
            }

            int stride = paddedWidth + 1;
            var prefix = new int[stride * paddedHeight];
            for (int j = 0; j < paddedHeight; j++)
            for (int i = 0; i < paddedWidth; i++)
                prefix[j * stride + i + 1] = prefix[j * stride + i] + coverage[j * paddedWidth + i];
            int diskHeight = (int)Math.Floor(radius / step);
            var halfWidths = Enumerable.Range(-diskHeight, 2 * diskHeight + 1)
                .Select(j => (int)Math.Floor(Math.Sqrt(Math.Pow(radius / step, 2) - j * j))).ToArray();
            int diskArea = halfWidths.Sum(span => 2 * span + 1);
            var shade = new byte[width * height];
            var gradedShade = new byte[shade.Length];
            double peakCoverage = 0;
            for (int j = 0; j < height; j++)
            for (int i = 0; i < width; i++)
            {
                int covered = 0;
                for (int row = 0; row < halfWidths.Length; row++)
                {
                    int start = (j + padding + row - diskHeight) * stride + i + padding;
                    int span = halfWidths[row];
                    covered += prefix[start + span + 1] - prefix[start - span];
                }
                double fraction = (double)covered / diskArea;
                double exposed = Math.Max(0, fraction - backgroundCoverage);
                int index = j * width + i;
                shade[index] = (byte)Math.Round(gain * Math.Min(fraction, exposed * transitionGain));
                double transition = Math.Clamp((fraction - gradedStartCoverage)
                    / (referenceCoverage - gradedStartCoverage), 0, 1);
                gradedShade[index] = Math.Max(shade[index], (byte)Math.Round(gain * referenceCoverage * transition * transition));
                peakCoverage = Math.Max(peakCoverage, fraction);
            }
            // Blend in the soft shoulder as terrain approaches the coverage of the measured ground control.
            double gradedStrength = Math.Clamp((peakCoverage - backgroundCoverage)
                / (referenceCoverage - backgroundCoverage), 0, 1);
            if (gradedStrength > 0)
                for (int i = 0; i < shade.Length; i++)
                    shade[i] += (byte)Math.Round(gradedStrength * (gradedShade[i] - shade[i]));

            // Average the shade in a small window before clipping it to the visible panels.
            // Repeat the edge samples when the window reaches the sampling boundary.
            int feather = (int)Math.Round(featherRadius / step);
            int window = 2 * feather + 1;
            int area = window * window;
            int shadeStride = width + 2 * feather + 1;
            int shadeRows = height + 2 * feather + 1;
            var shadeSum = new int[shadeStride * shadeRows];
            for (int j = 1; j < shadeRows; j++)
            {
                int sourceRow = Math.Clamp(j - 1 - feather, 0, height - 1) * width;
                int rowSum = 0;
                for (int i = 1; i < shadeStride; i++)
                {
                    rowSum += shade[sourceRow + Math.Clamp(i - 1 - feather, 0, width - 1)];
                    shadeSum[j * shadeStride + i] = shadeSum[(j - 1) * shadeStride + i] + rowSum;
                }
            }

            var result = new Dictionary<byte, AmbientPatch>();
            foreach (var (gray, rings) in plants)
            {
                int left = Math.Clamp((int)Math.Floor((rings.Min(r => r.Min(p => p.X)) - x0) / step), 0, width);
                int right = Math.Clamp((int)Math.Ceiling((rings.Max(r => r.Max(p => p.X)) - x0) / step), 0, width);
                int bottom = Math.Clamp((int)Math.Floor((rings.Min(r => r.Min(p => p.Y)) - y0) / step), 0, height);
                int top = Math.Clamp((int)Math.Ceiling((rings.Max(r => r.Max(p => p.Y)) - y0) / step), 0, height);
                if (right <= left || top <= bottom) continue;
                int w = right - left, h = top - bottom;
                var pixels = new byte[3 * w * h];
                bool changed = false;
                for (int j = bottom; j < top; j++)
                for (int i = left; i < right; i++)
                {
                    int start = j * shadeStride + i, end = (j + window) * shadeStride + i;
                    int sum = shadeSum[end + window] - shadeSum[end]
                        - shadeSum[start + window] + shadeSum[start];
                    int loss = (sum + area / 2) / area;
                    int pixel = ((top - 1 - j) * w + i - left) * 3;
                    pixels[pixel] = pixels[pixel + 1] = pixels[pixel + 2] = (byte)Math.Max(0, gray - loss);
                    changed |= loss != 0;
                }
                if (changed)
                    result.Add(gray, new(new PdfRasterImage(w, h, pixels) { Interpolate = true },
                        x0 + left * step, y0 + bottom * step, x0 + right * step, y0 + top * step));
            }
            return result.Count == 0 ? null : result;

            int Index(double value, double origin, int limit) =>
                Math.Clamp((int)Math.Ceiling((value - origin) / step - 0.5), 0, limit);
        }

        internal static BillboardTone? BlendPlantPanels(
            (double X0, double Y0, double X1, double Y1) crop, int scale,
            IReadOnlyDictionary<byte, List<List<Point>>> panels,
            IReadOnlyDictionary<byte, AmbientPatch>? terrainTones)
        {
            if (panels.Count < 2) return null;
            var rings = panels.Values.SelectMany(polygons => polygons).ToList();
            double x0 = Math.Max(crop.X0, rings.Min(ring => ring.Min(p => p.X)));
            double y0 = Math.Max(crop.Y0, rings.Min(ring => ring.Min(p => p.Y)));
            double x1 = Math.Min(crop.X1, rings.Max(ring => ring.Max(p => p.X)));
            double y1 = Math.Min(crop.Y1, rings.Max(ring => ring.Max(p => p.Y)));
            if (!(x0 < x1 && y0 < y1)) return null;

            // Revit filters the tone at the internal joint of the two panels in paper space.
            // Keep the filter inside one depth-resolved tree and leave the vector silhouette in place.
            double step = Math.Max(0.18 * scale, Math.Max(x1 - x0, y1 - y0) / MaxGridSide);
            int radius = (int)Math.Round(0.64 * scale / step);
            if (radius == 0) return null;
            int width = (int)Math.Ceiling((x1 - x0) / step);
            int height = (int)Math.Ceiling((y1 - y0) / step);
            var tone = new ushort[width * height];
            var crossing = new List<double>();
            foreach (var (gray, polygons) in panels)
            foreach (var ring in polygons)
            {
                int bottom = Index(ring.Min(p => p.Y), y0, height);
                int top = Index(ring.Max(p => p.Y), y0, height);
                for (int row = bottom; row < top; row++)
                {
                    crossing.Clear();
                    AddCrossings(ring, y0 + (row + 0.5) * step, crossing);
                    crossing.Sort();
                    for (int k = 0; k + 1 < crossing.Count; k += 2)
                    {
                        int left = Index(crossing[k], x0, width);
                        int right = Index(crossing[k + 1], x0, width);
                        tone.AsSpan(row * width + left, right - left).Fill((ushort)(gray + 1));
                    }
                }
            }

            int stride = width + 1;
            var sums = new int[(height + 1) * stride];
            var counts = new int[sums.Length];
            for (int row = 0; row < height; row++)
            {
                int sum = 0, count = 0;
                for (int col = 0; col < width; col++)
                {
                    ushort value = tone[row * width + col];
                    sum += Math.Max(0, value - 1);
                    if (value != 0) count++;
                    int previous = row * stride + col + 1;
                    sums[previous + stride] = sums[previous] + sum;
                    counts[previous + stride] = counts[previous] + count;
                }
            }

            var pixels = new byte[3 * width * height];
            Array.Fill(pixels, (byte)255);
            bool changed = false;
            for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
            {
                int value = tone[row * width + col];
                if (value == 0) continue;
                byte gray = (byte)(value - 1);
                int left = Math.Max(0, col - radius), right = Math.Min(width, col + radius + 1);
                int bottom = Math.Max(0, row - radius) * stride, top = Math.Min(height, row + radius + 1) * stride;
                int count = counts[top + right] - counts[top + left] - counts[bottom + right] + counts[bottom + left];
                int sum = sums[top + right] - sums[top + left] - sums[bottom + right] + sums[bottom + left];
                int delta = (sum + count / 2) / count - gray;
                if (delta == 0) continue;
                double shaded = terrainTones?.GetValueOrDefault(gray) is { } patch
                    ? 255 * LocalGray(patch, x0 + (col + 0.5) * step, y0 + (row + 0.5) * step) : gray;
                int pixel = ((height - 1 - row) * width + col) * 3;
                pixels[pixel] = pixels[pixel + 1] = pixels[pixel + 2] = (byte)Math.Clamp((int)Math.Round(shaded) + delta, 0, 254);
                changed = true;
            }
            return changed
                ? new(rings, new(new PdfRasterImage(width, height, pixels) { TransparentWhite = true },
                    x0, y0, x0 + width * step, y0 + height * step))
                : null;

            int Index(double value, double origin, int limit)
                => Math.Clamp((int)Math.Ceiling((value - origin) / step - 0.5), 0, limit);
        }

        private static void AddCrossings(List<Point> ring, double y, List<double> crossings)
        {
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                var a = ring[j];
                var b = ring[i];
                if ((a.Y > y) != (b.Y > y))
                    crossings.Add(a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y));
            }
        }

        private static float Occupancy(float depth, float height)
            => depth is > 0 and < 1 ? Math.Min(depth, height) * (1 - depth * depth) : 0;

        private static double ToLinear(double gray)
            => gray <= 0.04045 ? gray / 12.92 : Math.Pow((gray + 0.055) / 1.055, 2.4);

        private static double LocalGray(AmbientPatch? tone, double x, double y, PdfRasterImage? image = null)
        {
            if (tone == null) return 1;
            image ??= tone.Image;
            double u = Math.Clamp((x - tone.X0) / (tone.X1 - tone.X0) * image.Width - 0.5, 0, image.Width - 1);
            double v = Math.Clamp((tone.Y1 - y) / (tone.Y1 - tone.Y0) * image.Height - 0.5, 0, image.Height - 1);
            int i = (int)u, j = (int)v;
            int nextX = Math.Min(i + 1, image.Width - 1), nextY = Math.Min(j + 1, image.Height - 1);
            double Pixel(int a, int b) => image.Rgb[(b * image.Width + a) * 3];
            double top = Pixel(i, j) + (Pixel(nextX, j) - Pixel(i, j)) * (u - i);
            double bottom = Pixel(i, nextY) + (Pixel(nextX, nextY) - Pixel(i, nextY)) * (u - i);
            return (top + (bottom - top) * (v - j)) / 255;
        }
    }
}
