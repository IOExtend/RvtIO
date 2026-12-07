using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private const double SillHeightTolerance = 1e-8, SillEdgeTolerance = 0.1;

    /// <summary>The lower edge of a window cut. A bare sill has nothing of the window's model over it in plan.</summary>
    private sealed record WindowSill(int HostId, double Height, ElevationPrinter.CollectedEdge Edge, bool Bare = false);

    /// <summary>The level tops of a wall that a plan can see: height in feet, counter-clockwise outline in millimetres.</summary>
    private static IEnumerable<(double Height, List<(double X, double Y)> Ring)> WallTops(RvtDocument document, int wallId)
    {
        foreach (var face in document.GetElement(wallId)?.Geometry?.Faces ?? [])
        {
            if (face is not { PlaneSurface: true, ExcludedFromTopPlan: false, Normal: [_, _, > 0.999999],
                    OuterVertices: { Count: >= 3 } vertices }
                || face.InnerLoops is { Count: > 0 } || face.InnerVertices is { Count: > 0 }
                || !UsableWallRing(vertices)) continue;
            double height = vertices[0][2];
            if (vertices.Any(point => Math.Abs(point[2] - height) > SillHeightTolerance)) continue;
            var ring = vertices.Select(InPlan).ToList();
            if (SignedArea(ring) < 0) ring.Reverse();
            yield return (height, ring);
        }
    }

    /// <summary>The wall tops under bare sills: the plan looks straight down on them.</summary>
    private static List<List<(double X, double Y)>> CollectBareWindowSills(RvtDocument document, List<WindowSill> sills)
    {
        var result = new List<List<(double X, double Y)>>();
        foreach (var group in sills.Where(sill => sill.Bare).GroupBy(sill => sill.HostId))
            foreach (var (height, ring) in WallTops(document, group.Key))
            {
                var rim = ElevationPrinter.OutlineJoinedRings([ring], (int)BuiltInCategory.OST_Walls).ToList();
                if (group.Any(sill => Math.Abs(sill.Height - height) <= SillHeightTolerance && rim.Any(edge =>
                        ElevationPrinter.CommonCollinearSpan(edge, sill.Edge, SillEdgeTolerance) != null)))
                    result.Add(ring);
            }
        return result;
    }

    private static WindowSill? ReadWindowSill(int hostId, IReadOnlyList<double[]> vertices, double[] transform,
        double bottom, double cut)
    {
        const double tolerance = 1e-8;
        if (!UsableWallRing(vertices)) return null;
        var points = vertices.Select(p => (
            X: (transform[0] * p[0] + transform[1] * p[1] + transform[2] * p[2] + transform[9]) * FeetToMillimetres,
            Y: (transform[3] * p[0] + transform[4] * p[1] + transform[5] * p[2] + transform[10]) * FeetToMillimetres,
            Z: transform[6] * p[0] + transform[7] * p[1] + transform[8] * p[2] + transform[11])).ToList();
        double elevation = points.Min(p => p.Z);
        if (!(elevation >= bottom && elevation < cut && points.Max(p => p.Z) > cut)) return null;
        var ends = points.Where(p => Math.Abs(p.Z - elevation) <= tolerance).Select(p => (p.X, p.Y)).Distinct().ToArray();
        if (ends is not [var a, var b]) return null;
        return new(hostId, elevation, new(a.X, a.Y, b.X, b.Y, 0, 0, -1, -1, 0, 0, 0, 0));
    }

    private static List<ElevationPrinter.CollectedEdge> CollectWindowSillJoints(RvtDocument document,
        List<WindowSill> sills, List<FramingFloorCover> floors)
    {
        const double heightTolerance = SillHeightTolerance, edgeTolerance = SillEdgeTolerance;
        const int category = (int)BuiltInCategory.OST_Walls;
        var result = new List<ElevationPrinter.CollectedEdge>();
        foreach (var group in sills.GroupBy(sill => sill.HostId))
        {
            foreach (var (height, top) in WallTops(document, group.Key))
            {
                var guides = group.Where(sill => Math.Abs(sill.Height - height) <= heightTolerance)
                    .Select(sill => sill.Edge).ToList();
                if (guides.Count == 0) continue;

                var adjacent = floors.Where(floor => Math.Abs(floor.Height - height) <= heightTolerance)
                    .SelectMany(floor => floor.Rings.SelectMany((ring, index) => Boundary(ring, hole: index > 0)))
                    .ToList();
                var higher = floors.Where(floor => floor.Height > height + heightTolerance).Select(floor => floor.Rings).ToList();
                var holes = higher.Where(rings => rings.Count > 1).ToDictionary(rings => rings[0], rings => rings.Skip(1).ToList());
                var contacts = new List<ElevationPrinter.CollectedEdge>();
                foreach (var rim in Boundary(top))
                    foreach (var floor in adjacent)
                    {
                        // Opposite directions place the wall and the floor on either side of the joint.
                        if ((rim.X2 - rim.X1) * (floor.X2 - floor.X1) + (rim.Y2 - rim.Y1) * (floor.Y2 - floor.Y1) >= 0
                            || ElevationPrinter.CommonCollinearSpan(rim, floor, edgeTolerance) is not { } contact) continue;
                        var remainder = ElevationPrinter.UncoveredCollinearSpans(contact, guides, edgeTolerance).ToList();
                        contacts.AddRange(ElevationPrinter.UncoveredCollinearSpans(contact, remainder, edgeTolerance));
                    }
                result.AddRange(ElevationPrinter.VisibleTerrainEdges(contacts, higher.Select(rings => rings[0]), [], openings: holes));
            }
        }
        return ElevationPrinter.MergeOverlaps(result);

        static IEnumerable<ElevationPrinter.CollectedEdge> Boundary(List<(double X, double Y)> ring, bool hole = false) =>
            ElevationPrinter.OutlineJoinedRings([(SignedArea(ring) < 0) != hole
                ? ring.AsEnumerable().Reverse().ToList() : ring], category);
    }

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
