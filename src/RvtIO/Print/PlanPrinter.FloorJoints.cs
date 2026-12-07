using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private static List<ElevationPrinter.CollectedEdge> CollectOtherLevelFloorJoints(RvtDocument document,
        int levelId, double bottom, double cut, Func<Element, bool> isHidden)
    {
        const int category = (int)BuiltInCategory.OST_Floors;
        const double heightTolerance = 1e-8;
        const double edgeTolerance = 0.1;
        var floors = CollectFramingFloorCovers(document, isHidden, bottom, cut);
        var candidates = floors.Where(floor => floor.Height < cut
                && document.GetElement(floor.FloorId) is { IsDiscovered: false, NativeIsSymbol: not true,
                    SerializedUnplacedOwnerId: not > 0, Geometry.UnresolvedSymbol: false } element
                && LevelOf(element) is int floorLevel && floorLevel != levelId)
            .Select(floor => (Floor: floor, Edges: Boundary(floor.Rings[0]))).ToArray();
        var result = new List<ElevationPrinter.CollectedEdge>();
        for (int i = 0; i < candidates.Length; i++)
        {
            var (floor, edges) = candidates[i];
            var joints = new List<ElevationPrinter.CollectedEdge>();
            foreach (var (other, otherEdges) in candidates.Skip(i + 1))
            {
                if (other.FloorId == floor.FloorId || Math.Abs(other.Height - floor.Height) > heightTolerance) continue;
                foreach (var a in edges)
                foreach (var b in otherEdges)
                {
                    // Opposing boundaries of two upward faces have their interiors on different sides.
                    if ((a.X2 - a.X1) * (b.X2 - b.X1) + (a.Y2 - a.Y1) * (b.Y2 - b.Y1) < 0
                        && ElevationPrinter.CommonCollinearSpan(a, b, edgeTolerance) is { } span)
                        joints.Add(span);
                }
            }
            if (joints.Count == 0) continue;

            var covers = floors.Where(cover => cover.Height > floor.Height + heightTolerance).Select(cover => cover.Rings).ToList();
            var openings = covers.Where(rings => rings.Count > 1).ToDictionary(rings => rings[0], rings => rings.Skip(1).ToList());
            foreach (var edge in ElevationPrinter.VisibleTerrainEdges(joints, covers.Select(rings => rings[0]), [], openings: openings))
                result.AddRange(ElevationPrinter.UncoveredCollinearSpans(edge, result, edgeTolerance).ToList());
        }
        return result;

        static List<ElevationPrinter.CollectedEdge> Boundary(List<(double X, double Y)> ring) =>
            ElevationPrinter.OutlineJoinedRings([SignedArea(ring) < 0 ? ring.AsEnumerable().Reverse().ToList() : ring],
                category).ToList();
    }
}
