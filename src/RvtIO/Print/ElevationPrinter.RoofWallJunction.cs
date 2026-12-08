using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class ElevationPrinter
{
    private sealed record JoinedRoofWallCore(List<(double X, double Y)> RoofRing,
        List<(double X, double Y)> WallRing, CollectedEdge Seam);

    private static List<JoinedRoofWallCore> ContinueJoinedRoofWallCores(RvtDocument document,
        Dictionary<int, List<List<(double X, double Y)>>> rings, List<DetailAnnotations.LayerBoundary> layers,
        List<DetailAnnotations.LayerHatch> hatches, double[] right, double[] up, double[] viewOrigin, double depth,
        bool halftone)
    {
        const int wallCategory = (int)BuiltInCategory.OST_Walls;
        const int roofCategory = (int)BuiltInCategory.OST_Roofs;
        const double tolerance = 1e-5;
        var joins = new List<JoinedRoofWallCore>();
        foreach (var (id, wallRing) in rings.SelectMany(entry => entry.Value.Select(ring => (entry.Key, ring))))
        {
            if (document.GetElement(id) is not { CategoryId: wallCategory, CutOutSteps: { } steps } wall
                || document.GetElement(wall.TypeId) is not
                {
                    SerializedHostTypeLayers.Length: var wallCount,
                    SerializedHostTypeShellLayers: { Exterior: > 0 and var outside, Interior: > 0 and var inside },
                })
                continue;
            int wallCoreEnd = wallCount - inside - 1;

            // The cut-pair step names the roof that cuts this wall. An adjacent roof at another depth
            // may project onto the same detail and cannot continue the wall's material bands.
            var roofs = steps.Where(step => step is { ClassId: 977, Cutout: false } && rings.ContainsKey(step.ElementId)
                && document.GetElement(step.ElementId)?.CategoryId == roofCategory).ToArray();
            if (roofs is not [var pair] || document.GetElement(pair.ElementId) is not { } roof
                || rings[roof.Id] is not [var roofRing]
                || document.GetElement(roof.TypeId) is not
                {
                    SerializedHostTypeLayers.Length: var roofCount,
                    SerializedHostTypeShellLayers.Interior: > 0 and var roofInside,
                })
                continue;
            int roofCoreEnd = roofCount - roofInside - 1;

            bool splitWall = rings[id].Count > 1;
            var wallLayers = layers.Where(layer => layer.HostId == wall.Id
                && layer.LayerIndex >= outside - 1 && layer.LayerIndex <= wallCoreEnd
                && (!splitWall || DistToPolygon(layer.Start.X, layer.Start.Y, wallRing) <= tolerance
                    && DistToPolygon(layer.End.X, layer.End.Y, wallRing) <= tolerance)).ToArray();
            if (wallLayers.Length != wallCoreEnd - outside + 2
                || wallLayers.Any(layer => Math.Abs(layer.End.X - layer.Start.X) > tolerance)
                || wallLayers.Where(layer => layer.LayerIndex == outside - 1 || layer.LayerIndex == wallCoreEnd)
                    .OrderBy(layer => layer.Start.X).ToArray() is not [var first, var last]) continue;

            double lo = first.Start.X, hi = last.Start.X;
            if (!(hi - lo > tolerance)) continue;
            var roofEdges = RingEdges(roofRing).Where(edge => Covers(edge, lo, hi)).ToArray();
            var common = RingEdges(wallRing).Where(edge => Covers(edge, lo, hi)
                && roofEdges.Any(other => Direction(edge, other) < 0
                    && CollinearOverlap(edge, other, horizontal: true, tolerance) is { } overlap
                    && overlap.Lo <= lo + tolerance && overlap.Hi >= hi - tolerance)).ToArray();
            if (common is not [var seam]) continue;

            var roofLayers = layers.Where(layer => layer.HostId == roof.Id && layer.LayerIndex >= roofCoreEnd)
                .Select(layer => (Layer: layer, Edge: Edge(layer.Start, layer.End)))
                .Where(layer => Covers(layer.Edge, lo, hi) && Parallel(layer.Edge, seam))
                .ToList();
            if (roofLayers.Where(item => item.Layer.LayerIndex == roofCoreEnd).ToArray() is not [{ Edge: var top }]
                || YAt(top, lo) - YAt(seam, lo) <= tolerance
                || wallLayers.Any(layer => layer.Start.X < lo - tolerance || layer.Start.X > hi + tolerance
                    || Math.Abs(Math.Max(layer.Start.Y, layer.End.Y) - YAt(seam, layer.Start.X)) > tolerance))
                continue;

            var lowerLayers = roofLayers.Where(item => item.Layer.LayerIndex > roofCoreEnd).ToArray();
            if (lowerLayers.Length != roofInside - 1
                || lowerLayers.Any(item => YAt(item.Edge, lo) - YAt(seam, lo) <= tolerance
                    || YAt(top, lo) - YAt(item.Edge, lo) <= tolerance)) continue;

            var bottomLeft = (lo, YAt(seam, lo));
            var bottomRight = (hi, YAt(seam, hi));
            var topLeft = (lo, YAt(top, lo));
            var topRight = (hi, YAt(top, hi));
            joins.Add(new(roofRing, wallRing, Edge(bottomLeft, bottomRight)));
            foreach (var (layer, edge) in lowerLayers)
            {
                layers.Remove(layer);
                foreach (var span in UncoveredCollinearSpans(edge,
                    [Edge((lo, YAt(edge, lo)), (hi, YAt(edge, hi)))], tolerance))
                    layers.Add(layer with { Start = (span.X1, span.Y1), End = (span.X2, span.Y2) });
            }

            foreach (var layer in wallLayers)
            {
                var x = layer.Start.X;
                layers.Add(layer with { Start = (x, YAt(seam, x)), End = (x, YAt(top, x)) });
            }
            DetailAnnotations.AddLayerHatches(hatches, document, wall,
                RingEdges(wallRing).Select(edge => (edge.X1, edge.Y1, edge.X2, edge.Y2)),
                right, up, viewOrigin, cutSections: [[bottomLeft, bottomRight, topRight, topLeft]], halftone: halftone);
        }
        return joins;

        IEnumerable<CollectedEdge> RingEdges(List<(double X, double Y)> ring)
        {
            bool positive = PlanPrinter.SignedArea(ring) > 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                yield return positive ? Edge(a, b) : Edge(b, a);
            }
        }

        CollectedEdge Edge((double X, double Y) a, (double X, double Y) b) =>
            new(a.X, a.Y, b.X, b.Y, depth, depth, -1, -1, 0, 0, 0, 0, CategoryId: roofCategory);

        static bool Covers(CollectedEdge edge, double left, double right) =>
            Math.Min(edge.X1, edge.X2) <= left + tolerance && Math.Max(edge.X1, edge.X2) >= right - tolerance;

        static double YAt(CollectedEdge edge, double x) =>
            edge.Y1 + (x - edge.X1) * (edge.Y2 - edge.Y1) / (edge.X2 - edge.X1);

        static bool Parallel(CollectedEdge a, CollectedEdge b) =>
            Math.Abs((a.Y2 - a.Y1) / (a.X2 - a.X1) - (b.Y2 - b.Y1) / (b.X2 - b.X1)) <= tolerance;

        static double Direction(CollectedEdge a, CollectedEdge b) =>
            (a.X2 - a.X1) * (b.X2 - b.X1) + (a.Y2 - a.Y1) * (b.Y2 - b.Y1);
    }
}
