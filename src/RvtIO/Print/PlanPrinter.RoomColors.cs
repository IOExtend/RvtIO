using RvtIO.BuiltIns;
using RvtIO.Model;
using Point = (double X, double Y);
using PlanRoom = (System.Collections.Generic.List<(double X, double Y)> Polygon, string Name, string Number, double AreaSquareFeet);
using PlanWall = (int Id, double X1, double Y1, double X2, double Y2, double Width);

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    // Use the same model millimetre resolution as the closed wall sections.
    private const double RoomFinishTolerance = 0.1;

    private readonly record struct RoomDoorThreshold(Point Origin, Point Axis, double HalfWidth, double From, double To)
    {
        public double Along(Point point) => (point.X - Origin.X) * Axis.X + (point.Y - Origin.Y) * Axis.Y;
        public double Across(Point point) => (point.Y - Origin.Y) * Axis.X - (point.X - Origin.X) * Axis.Y;
        public Point Centre(double along) => (Origin.X + Axis.X * along, Origin.Y + Axis.Y * along);
    }

    private static Dictionary<int, List<Point>>? ExtendRoomColorsAtDoors(RvtDocument document,
        IReadOnlyList<PlanRoom> rooms, IReadOnlyDictionary<string, uint> colors,
        IReadOnlyDictionary<int, PlanWall> walls, double cutHeight, IReadOnlySet<int> leftOut)
    {
        if (rooms.Count == 0) return null;
        var openings = new List<RoomDoorThreshold>();
        var sections = new Dictionary<int, List<(double From, double To)>>();
        double[] cutPlane = [0, 0, cutHeight * FeetToMillimetres];
        foreach (var insert in document.Elements)
        {
            if (insert.CategoryId != (int)BuiltInCategory.OST_Doors || leftOut.Contains(insert.Id)
                || (insert.OwnSingleFamilyCutout?.HostId ?? insert.SerializedHostId) is not int hostId
                || !walls.TryGetValue(hostId, out var wall)
                || !(wall.Width > RoomFinishTolerance && double.IsFinite(wall.Width))) continue;
            double dx = wall.X2 - wall.X1, dy = wall.Y2 - wall.Y1;
            double length = double.Hypot(dx, dy);
            if (!(length > RoomFinishTolerance && double.IsFinite(length))) continue;
            var threshold = new RoomDoorThreshold((wall.X1, wall.Y1), (dx / length, dy / length), wall.Width / 2, 0, length);
            if (DoorThresholdSpan(document, insert, hostId, threshold, cutPlane, sections) is not { } span
                || span.From < -RoomFinishTolerance || span.To > length + RoomFinishTolerance
                || span.To - span.From <= RoomFinishTolerance) continue;
            openings.Add(threshold with { From = span.From, To = span.To });
        }

        Dictionary<int, List<Point>>? fills = null;
        if (openings.Count == 0) return null;
        for (int index = 0; index < rooms.Count; index++)
        {
            var room = rooms[index];
            if (colors.ContainsKey(room.Name) && ExtendRoomOutline(room.Polygon, openings) is { } outline)
                (fills ??= []).Add(index, outline);
        }
        return fills;
    }

    private static (double From, double To)? DoorThresholdSpan(RvtDocument document, Element door, int hostId,
        RoomDoorThreshold wall, double[] cutPlane, Dictionary<int, List<(double From, double To)>> sections)
    {
        if (door.OwnSingleFamilyCutout is { Transform: { Length: 12 } matrix, Loop.Vertices: { Count: >= 3 } vertices }
            && matrix.All(double.IsFinite) && vertices.All(p => p.Length == 3 && p.All(double.IsFinite)))
        {
            var ring = vertices.Select(p => new[]
            {
                (matrix[0] * p[0] + matrix[1] * p[1] + matrix[2] * p[2] + matrix[9]) * FeetToMillimetres,
                (matrix[3] * p[0] + matrix[4] * p[1] + matrix[5] * p[2] + matrix[10]) * FeetToMillimetres,
                (matrix[6] * p[0] + matrix[7] * p[1] + matrix[8] * p[2] + matrix[11]) * FeetToMillimetres,
            }).ToList();
            if (ElevationPrinter.CutChords(ring, cutPlane, WallCutNormal) is not [var chord]) return null;
            Point a = (chord.A[0], chord.A[1]), b = (chord.B[0], chord.B[1]);
            if (Math.Abs(wall.Across(a) - wall.Across(b)) > RoomFinishTolerance
                || Math.Abs(wall.Across(a)) > wall.HalfWidth + RoomFinishTolerance) return null;
            double s = wall.Along(a), t = wall.Along(b);
            return (Math.Min(s, t), Math.Max(s, t));
        }

        // A pocket door can cut more than one family loop. Use the opening through the wall axis,
        // bounded by wall pieces on both ends, and require the wall's saved cutout to name this door.
        var host = document.GetElement(hostId);
        if (host?.OwnWallCutoutInstanceIds?.Contains(door.Id) != true
            || door.BoundingBox is not { Length: 6 } bounds || !bounds.All(double.IsFinite)
            || !(bounds[2] * FeetToMillimetres < cutPlane[2] && cutPlane[2] < bounds[5] * FeetToMillimetres))
            return null;
        if (!sections.TryGetValue(host.Id, out var gaps))
        {
            gaps = [];
            if (ReadWallCut(host, cutPlane) is { } cut)
            {
                // The recess of a pocket door is open at the wall axis even where its outer skins remain.
                // The wall fills painted above the room color still mask the solid parts at the finishes.
                double[] axisOrigin = [wall.Origin.X, wall.Origin.Y, 0];
                double[] across = [-wall.Axis.Y, wall.Axis.X, 0];
                var occupied = cut.Rings.SelectMany(ring => ElevationPrinter.CutChords(
                    ring.Select(point => new[] { point.X, point.Y, 0d }).ToList(), axisOrigin, across))
                    .Select(chord =>
                    {
                        double a = wall.Along((chord.A[0], chord.A[1])), b = wall.Along((chord.B[0], chord.B[1]));
                        return (From: Math.Min(a, b), To: Math.Max(a, b));
                    }).ToList();
                gaps = SplitWall(wall.To, occupied)
                    .Where(gap => gap.From > RoomFinishTolerance && gap.To < wall.To - RoomFinishTolerance).ToList();
            }
            sections.Add(host.Id, gaps);
        }
        double[] extents = [
            wall.Along((bounds[0] * FeetToMillimetres, bounds[1] * FeetToMillimetres)),
            wall.Along((bounds[0] * FeetToMillimetres, bounds[4] * FeetToMillimetres)),
            wall.Along((bounds[3] * FeetToMillimetres, bounds[1] * FeetToMillimetres)),
            wall.Along((bounds[3] * FeetToMillimetres, bounds[4] * FeetToMillimetres)),
        ];
        double from = extents.Min(), to = extents.Max();
        return gaps.Where(gap => gap.From >= from - RoomFinishTolerance && gap.To <= to + RoomFinishTolerance)
            .Take(2).ToArray() is [var match] ? match : null;
    }

    private static List<Point>? ExtendRoomOutline(List<Point> polygon, IReadOnlyList<RoomDoorThreshold> openings)
    {
        double area = SignedArea(polygon);
        if (area == 0 || !double.IsFinite(area)) return null;
        var extended = new List<Point>(polygon.Count);
        for (int i = 0; i < polygon.Count; i++)
        {
            Point a = polygon[i], b = polygon[(i + 1) % polygon.Count];
            extended.Add(a);
            var additions = new List<(double Start, double End, Point CentreStart, Point CentreEnd)>();
            foreach (var opening in openings)
            {
                double n = opening.Across(a), m = opening.Across(b);
                if (Math.Abs(n - m) > RoomFinishTolerance
                    || Math.Abs(Math.Abs(n) - opening.HalfWidth) > RoomFinishTolerance
                    || Math.Abs(Math.Abs(m) - opening.HalfWidth) > RoomFinishTolerance) continue;
                double along = opening.Along(a), span = opening.Along(b) - along;
                if (Math.Abs(span) <= RoomFinishTolerance || area * n * span <= 0) continue;

                // A wall pocket can cross the endpoint of a room finish. Extend only the portion shared
                // by this finish edge and the opening, in the direction of the room outline.
                double begin = span > 0 ? opening.From : opening.To, end = span > 0 ? opening.To : opening.From;
                double start = Math.Max(0, (begin - along) / span), finish = Math.Min(1, (end - along) / span);
                if ((finish - start) * Math.Abs(span) <= RoomFinishTolerance) continue;
                additions.Add((start, finish, opening.Centre(along + start * span), opening.Centre(along + finish * span)));
            }
            double through = 0;
            foreach (var addition in additions.OrderBy(value => value.Start))
            {
                if (addition.Start < through) continue;
                extended.Add((a.X + (b.X - a.X) * addition.Start, a.Y + (b.Y - a.Y) * addition.Start));
                extended.Add(addition.CentreStart);
                extended.Add(addition.CentreEnd);
                extended.Add((a.X + (b.X - a.X) * addition.End, a.Y + (b.Y - a.Y) * addition.End));
                through = addition.End;
            }
        }
        return extended.Count > polygon.Count ? extended : null;
    }
}
