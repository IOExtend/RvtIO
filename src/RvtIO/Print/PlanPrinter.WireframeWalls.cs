using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Pdf;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record WireframeWall(int TypeId, bool IsCut, int? CutMaterialId, List<(double X, double Y)> Ring);

    private static List<WireframeWall> CollectWireframeWalls(RvtDocument document, int levelId, double bottom,
        double cut, Func<Element, bool> isHidden)
    {
        var walls = new List<WireframeWall>();
        double[] origin = [0, 0, cut * FeetToMillimetres];
        double[] up = [0, 0, 1], xAxis = [1, 0, 0], yAxis = [0, 1, 0];
        foreach (var wall in document.Elements)
        {
            // The level plan already includes its own walls and their hosted openings.
            if (wall is not { CategoryId: (int)BuiltInCategory.OST_Walls, TypeId: > 0, IsDiscovered: false,
                    SerializedUnplacedOwnerId: not > 0,
                    Geometry: { UnresolvedSymbol: false, BrepSolids: [{ IsClosed: true } solid] } geometry }
                || LevelOf(wall) is not int wallLevel || wallLevel == levelId || isHidden(wall)) continue;
            var faces = geometry.Faces;
            if (faces.Count == 0 || solid.FaceIndices.Count != faces.Count
                || faces.Any(face => !face.PlaneSurface || face.CurvedSurface || face.ExcludedFromTopPlan
                    || face.InnerLoops is { Count: > 0 } || face.InnerVertices is { Count: > 0 }
                    || !UsableWallRing(face.OuterVertices))) continue;

            var vertices = faces.SelectMany(face => face.OuterVertices!);
            double low = vertices.Min(p => p[2]), high = vertices.Max(p => p[2]);
            if (high < bottom || low >= cut) continue;

            bool isCut = high > cut;
            List<(double X, double Y)> ring;
            int? cutMaterialId = null;
            if (isCut)
            {
                var rings = ElevationPrinter.ClosedSectionRings(faces, origin, up, xAxis, yAxis, requireClosed: true).Take(2).ToArray();
                if (rings is not [var section]) continue;
                ring = section;
                cutMaterialId = document.GetElement(wall.TypeId)?.SerializedHostTypeLayers is [{ RawMaterialId: > 0 } layer]
                    ? layer.RawMaterialId : null;
            }
            else
            {
                var tops = faces.Where(face => face.Normal is [_, _, > 0]
                    && face.OuterVertices!.All(p => Math.Abs(p[2] - high) < 1e-7)).Take(2).ToArray();
                if (tops is not [{ OuterVertices: { } top }] || !HorizontalMaskCoversBody(top, geometry)) continue;
                ring = top.Select(InPlan).ToList();
            }

            if (SignedArea(ring) < 0) ring.Reverse();
            walls.Add(new(wall.TypeId, isCut, cutMaterialId, ring));
        }
        return walls;
    }

    private static void DrawWireframeWalls(IPlanCanvas canvas, RvtDocument? document, List<WireframeWall> walls,
        int scale, Func<double, double> toX, Func<double, double> toY,
        (double X0, double Y0, double X1, double Y1)? clip)
    {
        var cutMasks = walls.Where(wall => wall.IsCut).Select(wall => wall.Ring).ToList();
        if (canvas is PdfPlanCanvas pdf && document != null)
        {
            foreach (var group in walls.Where(wall => wall.CutMaterialId.HasValue).GroupBy(wall => wall.CutMaterialId!.Value))
            {
                if (document.RawData.MaterialPatterns?.GetValueOrDefault(group.Key) is not { } material) continue;
                int rgb = document.RawData.MaterialCutPatternColors?.GetValueOrDefault(group.Key) ?? 0;
                DrawPlanDraftingHatch(pdf.Page, document, material.CutPatternId, rgb,
                    group.Select(wall => wall.Ring), toX, toY, clip);
            }
        }

        foreach (var group in walls.GroupBy(wall => (wall.IsCut, wall.TypeId)))
        {
            const int category = (int)BuiltInCategory.OST_Walls;
            double width = document != null && PenWidths.TryGetWidth(document, category, group.Key.IsCut, scale, out double pen)
                ? pen : group.Key.IsCut ? 0.35 : 0.18;
            var edges = ElevationPrinter.OutlineJoinedRings(group.Select(wall => wall.Ring).ToList(), category,
                coverOppositeEdges: true);
            if (!group.Key.IsCut)
                edges = ElevationPrinter.VisibleTerrainEdges(edges, cutMasks, [], coverBoundary: false);
            foreach (var edge in edges)
            {
                var (x1, y1, x2, y2) = (edge.X1, edge.Y1, edge.X2, edge.Y2);
                if (clip is { } box && !ElevationPrinter.ClipSegment(x1, y1, x2, y2,
                        box.X0, box.Y0, box.X1, box.Y1, out x1, out y1, out x2, out y2)) continue;
                canvas.DrawLine(toX(x1), toY(y1), toX(x2), toY(y2), width);
            }
        }
    }
}
