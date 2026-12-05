using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private static List<ElevationPrinter.CollectedEdge>? CollectWindowPlanEdges(RvtDocument document, Element window,
        double cut, double? bottom, HashSet<int>? hiddenCategories)
    {
        if (window.IsDiscovered || window.NativeIsSymbol == true || window.SerializedUnplacedOwnerId is > 0
            || window.Geometry is not { BrepSolids.Count: > 0, UnresolvedSymbol: false, PlacedSymbolBox: false,
                PlacedSymbolClipped: false, UntriangulatedFaces: 0 } geometry
            || document.RawData.GraphicsStylePens is not { } styles) return null;

        var parts = new List<(int Category, List<List<(double X, double Y)>> Cuts,
            List<List<(double X, double Y)>> Projection)>();
        var coveredFaces = new HashSet<int>();
        bool hasCut = false;
        double lowerBound = bottom ?? double.NegativeInfinity;
        double[] cutOrigin = [0, 0, cut * FeetToMillimetres];
        double[] lower = [0, 0, lowerBound], upper = [0, 0, cut], down = [0, 0, -1];
        foreach (var solid in geometry.BrepSolids)
        {
            if (!solid.IsClosed || solid.FaceIndices.Count == 0
                || solid.FaceIndices.Any(index => (uint)index >= (uint)geometry.Faces.Count)) return null;
            coveredFaces.UnionWith(solid.FaceIndices);
            var faces = solid.FaceIndices.Select(index => geometry.Faces[index]).ToArray();
            if (faces.Any(face => !UsableWallRing(face.OuterVertices))) return null;
            if (faces.All(face => face.OuterVertices!.All(point => point[2] <= cut))
                || faces.All(face => face.OuterVertices!.All(point => point[2] >= cut)))
                continue;

            int style = faces[0].GeometryStyle;
            if (faces.Any(face => face.GeometryStyle != style) || !styles.TryGetValue(style, out var pen)) return null;
            hasCut = true;
            if (hiddenCategories?.Contains(pen.CategoryId) == true || faces.All(face => face.ExcludedFromTopPlan))
                continue;
            if (faces.Any(face => !face.PlaneSurface || face.ExcludedFromTopPlan)
                || ElevationPrinter.ClosedSectionWithOpenings(faces, cutOrigin, WallCutNormal, WallCutRight, WallCutUp)
                    is not { } cuts)
                return null;

            var projection = new List<List<(double X, double Y)>>();
            foreach (var face in faces)
            {
                var vertices = face.OuterVertices!;
                var clipped = vertices.Any(point => point[2] < lowerBound)
                    ? ElevationPrinter.ClipBehind(vertices, lower, WallCutNormal) : vertices;
                if (clipped.Any(point => point[2] > cut))
                    clipped = ElevationPrinter.ClipBehind(clipped, upper, down);
                if (clipped.Count < 3) continue;
                var ring = clipped.Select(InPlan).ToList();
                double area = SignedArea(ring);
                if (Math.Abs(area) < 1e-8) continue;
                if (face.InnerVertices is { Count: > 0 } || face.InnerLoops is { Count: > 0 }) return null;
                if (area < 0) ring.Reverse();
                projection.Add(ring);
            }
            foreach (var ring in cuts)
                if (SignedArea(ring) < 0) ring.Reverse();
            projection.AddRange(cuts);
            parts.Add((pen.CategoryId, cuts, projection));
        }
        if (!hasCut || coveredFaces.Count != geometry.Faces.Count) return null;

        // The sash and frame project below the cut. Cut profiles take precedence over coincident outlines.
        var masks = parts.SelectMany(part => part.Cuts).Select(ring => ring.AsEnumerable().Reverse().ToList()).ToList();
        var result = new List<ElevationPrinter.CollectedEdge>();
        foreach (var part in parts)
        {
            var outline = ElevationPrinter.OutlineJoinedRings(part.Projection, part.Category, coverOppositeEdges: true);
            result.AddRange(ElevationPrinter.VisibleTerrainEdges(outline, masks, [], coverOppositeEdges: true));
            result.AddRange(ElevationPrinter.OutlineJoinedRings(part.Cuts, part.Category, coverOppositeEdges: true)
                .Select(edge => edge with { IsCut = true }));
        }
        return result;
    }
}
