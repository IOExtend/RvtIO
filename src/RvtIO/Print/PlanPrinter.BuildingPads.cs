using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private static List<ElevationPrinter.CollectedEdge>? CollectPlanPadEdges(RvtDocument document,
        double bottom, double cut, Func<Element, bool> isHidden)
    {
        const int category = (int)BuiltInCategory.OST_BuildingPad;
        const double heightTolerance = 1e-8;
        var pads = document.Elements.Where(pad => pad is { CategoryId: category, IsDiscovered: false,
            NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0, RootClassName: "BuildingPad",
            Geometry.UnresolvedSymbol: false } && !isHidden(pad)).ToList();
        if (pads.Count == 0) return null;

        var walls = document.Elements.Where(wall => wall is { CategoryId: (int)BuiltInCategory.OST_Walls,
            IsDiscovered: false, NativeIsSymbol: not true, SerializedUnplacedOwnerId: not > 0,
            Geometry.UnresolvedSymbol: false, BoundingBox.Length: 6 } && !isHidden(wall)).ToList();
        double[] cutPlane = [0, 0, cut * FeetToMillimetres];
        double[] upperPlane = [0, 0, cut], down = [0, 0, -1];
        var wallCuts = walls.Where(wall => wall.BoundingBox![2] < cut && wall.BoundingBox[5] > cut)
            .Select(wall => ReadWallCut(wall, cutPlane))
            .OfType<WallCut>().Where(section => !ElevationPrinter.HasNestedSectionRings(section.Rings))
            .SelectMany(section => section.Rings).ToList();
        var floors = CollectFramingFloorCovers(document, isHidden, bottom, cut);
        var result = new List<ElevationPrinter.CollectedEdge>();
        foreach (var pad in pads)
        {
            var tops = pad.Geometry!.Faces.Where(face => face is { PlaneSurface: true, ExcludedFromTopPlan: false,
                    Normal: [_, _, > 0.999999] } && UsableWallRing(face.OuterVertices))
                .Take(2).ToArray();
            if (tops is not [{ OuterVertices: { } ring } top]
                || (top.InnerLoops?.Count ?? 0) > (top.InnerVertices?.Count ?? 0)) continue;
            double height = ring[0][2];
            if (height < bottom || height >= cut || !Horizontal(ring, height)
                || top.InnerVertices?.Any(hole => !UsableWallRing(hole) || !Horizontal(hole, height)) == true) continue;

            double[] lowerPlane = [0, 0, height + heightTolerance];
            var covers = floors.Where(floor => floor.Height > height + heightTolerance).Select(floor => floor.Rings).ToList();
            covers.AddRange(wallCuts.Select(section => new List<List<(double X, double Y)>> { section }));
            foreach (var wall in walls)
            {
                if (wall.BoundingBox![2] >= cut || wall.BoundingBox[5] <= height + heightTolerance) continue;
                // A sloped wall can continue below the cut past the end of its section ring.
                foreach (var face in wall.Geometry!.Faces)
                {
                    if (face is not { PlaneSurface: true, ExcludedFromTopPlan: false, Normal: [_, _, > 0] }
                        || !UsableWallRing(face.OuterVertices)
                        || (face.InnerLoops?.Count ?? 0) > (face.InnerVertices?.Count ?? 0)
                        || face.InnerVertices?.Any(hole => !UsableWallRing(hole)) == true
                        || document.GetElement(face.RenderStyleId ?? face.NestedRenderStyleId ?? -1)
                            ?.SerializedMaterialTransparency is > 0) continue;
                    var projected = ProjectFace(face.OuterVertices!);
                    if (projected.Count < 3) continue;
                    var mask = new List<List<(double X, double Y)>> { projected };
                    mask.AddRange((face.InnerVertices ?? []).Select(ProjectFace).Where(hole => hole.Count >= 3));
                    covers.Add(mask);
                }
            }

            var openings = covers.Where(mask => mask.Count > 1)
                .ToDictionary(mask => mask[0], mask => mask.Skip(1).ToList());
            var perimeter = new[] { ring }.Concat(top.InnerVertices ?? [])
                .SelectMany(loop => ElevationPrinter.OutlineJoinedRings([loop.Select(InPlan).ToList()], category));
            var visible = ElevationPrinter.VisibleTerrainEdges(perimeter, covers.Select(mask => mask[0]), [], openings: openings);
            // A nearer wall edge can coincide with the pad boundary in projection.
            var coverEdges = covers.SelectMany(mask => mask).SelectMany(loop =>
                ElevationPrinter.OutlineJoinedRings([loop], category)).ToList();
            result.AddRange(visible.SelectMany(edge => ElevationPrinter.UncoveredCollinearSpans(edge, coverEdges, 0.1)));

            List<(double X, double Y)> ProjectFace(List<double[]> source)
            {
                var abovePad = ElevationPrinter.ClipBehind(source, lowerPlane, WallCutNormal);
                var belowCut = ElevationPrinter.ClipBehind(abovePad, upperPlane, down).Select(InPlan).ToList();
                return Math.Abs(SignedArea(belowCut)) > 1e-6 ? belowCut : [];
            }
        }
        return result;

        static bool Horizontal(List<double[]> ring, double height) =>
            ring.All(point => Math.Abs(point[2] - height) <= heightTolerance);
    }
}
