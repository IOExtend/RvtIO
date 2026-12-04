namespace RvtIO.Print;

using RvtIO.BuiltIns;
using RvtIO.Model;

public static partial class ElevationPrinter
{
    private readonly record struct SectionJog(double X, double DeeperPlane);

    private static IEnumerable<CollectedEdge> CollectJogWallEdges(GeometryData geometry,
        double[] right, double[] up, double[] look, SectionJog jog, double near, double? farClip)
    {
        const double tolerance = 0.01; // Same cut-plane precision as the ordinary section profiles.
        double far = Math.Min(jog.DeeperPlane, farClip ?? double.PositiveInfinity);
        if (far - near <= tolerance || geometry is not
            { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false, PlacedSymbolClipped: false })
            yield break;

        double[] origin = [right[0] * jog.X, right[1] * jog.X, right[2] * jog.X];
        var geometryFaces = geometry.Faces;
        foreach (var solid in geometry.BrepSolids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Any(index => (uint)index >= (uint)geometryFaces.Count)) continue;
            var faces = solid.FaceIndices.Select(index => geometryFaces[index]).ToArray();
            if (faces.Any(face => !ValidRing(face.OuterVertices)
                || face.InnerVertices?.Any(ring => !ValidRing(ring)) == true)) continue;
            var vertices = faces.SelectMany(face => face.OuterVertices!);
            if (!vertices.Any(point => Project(point, right) < jog.X - tolerance)
                || !vertices.Any(point => Project(point, right) > jog.X + tolerance)
                || !vertices.Any(point => Project(point, look) > near + tolerance)
                || !vertices.Any(point => Project(point, look) < far - tolerance)) continue;
            if (ClosedSectionWithOpenings(faces, origin, right, look, up) is not { } rings) continue;

            foreach (var ring in rings)
            {
                var sides = ring.Select((a, i) => (A: a, B: ring[(i + 1) % ring.Count]))
                    .Where(side => Math.Abs(side.A.Y - side.B.Y) > 1e-9).ToArray();
                var heights = ring.Select(point => point.Y).ToList();
                foreach (var (a, b) in sides)
                    foreach (double boundary in (ReadOnlySpan<double>)[near, far])
                    {
                        if (boundary <= Math.Min(a.X, b.X) || boundary >= Math.Max(a.X, b.X)) continue;
                        heights.Add(a.Y + (b.Y - a.Y) * (boundary - a.X) / (b.X - a.X));
                    }
                var levels = heights.Distinct().Order().ToArray();
                for (int i = 1; i < levels.Length; i++)
                {
                    double bottom = levels[i - 1], top = levels[i], middle = (bottom + top) / 2;
                    if (top - bottom <= tolerance) continue;
                    // Find the front of the solid in the depth interval exclusive to this band.
                    // Between vertex heights and clip crossings the same pair of sides bounds each interval.
                    var crossings = sides.Where(side => middle > Math.Min(side.A.Y, side.B.Y)
                            && middle < Math.Max(side.A.Y, side.B.Y))
                        .OrderBy(side => DepthAt(side, middle)).ToArray();
                    for (int k = 0; k + 1 < crossings.Length; k += 2)
                    {
                        var front = crossings[k];
                        double middleDepth = DepthAt(front, middle);
                        double lastDepth = DepthAt(crossings[k + 1], middle);
                        if (lastDepth <= near + tolerance) continue;
                        // The ordinary cut already draws a solid that reaches the shallower plane.
                        if (middleDepth <= near + tolerance || Math.Min(lastDepth, far) - middleDepth <= tolerance)
                            break;
                        double start = DepthAt(front, bottom), end = DepthAt(front, top);
                        double slope = (end - start) / (top - bottom);
                        double closest = Math.Min(start, end);
                        yield return new CollectedEdge(jog.X, bottom, jog.X, top, middleDepth, middleDepth,
                            -1, -1, 0, 0, 0, 0, false, (int)BuiltInCategory.OST_Walls, closest)
                        {
                            EdgeDepth = new FaceDepth(0, slope, start - slope * bottom, closest, Math.Max(start, end)),
                        };
                        break;
                    }
                }
            }
        }

        static double DepthAt(((double X, double Y) A, (double X, double Y) B) side, double y) =>
            side.A.X + (side.B.X - side.A.X) * (y - side.A.Y) / (side.B.Y - side.A.Y);

        static bool ValidRing(List<double[]>? ring) => ring is { Count: >= 3 }
            && ring.All(point => point.Length == 3 && point.All(double.IsFinite));
    }
}
