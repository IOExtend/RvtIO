using RvtIO.BuiltIns;
using RvtIO.Geometry.Meshing;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    internal sealed record PlanRebarPath(List<(double X, double Y)> Points, bool Closed = false);

    private static List<PlanRebarPath> CollectPlanRebar(RvtDocument document, double bottom,
        double cut, bool coarse, Func<Element, bool> isHidden)
    {
        var paths = new List<PlanRebarPath>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Rebar
                || element.RebarBars is not { ModelDiameter: > 0 and < double.PositiveInfinity } bars
                || isHidden(element)) continue;

            double radiusMm = bars.ModelDiameter * FeetToMillimetres / 2;
            if (!double.IsFinite(radiusMm)) continue;
            if (bars is { SystemId: 0, ShapeId: > 0, IsFreeForm: false })
            {
                // Below the cut plane, the bar projects in full if its body reaches the bottom clip.
                if (element.BoundingBox is [_, _, var low, _, _, var high]
                    && double.IsFinite(low) && bottom <= high && low <= high && high <= cut)
                    foreach (var path in bars.ModelPaths ?? bars.Bars)
                        AddPlanBarProjection(paths, path, bars.ModelDiameter / 2, coarse);
                continue;
            }
            if (bars.SystemId <= 0 || document.GetElement(bars.SystemId) is not
                    { CategoryId: (int)BuiltInCategory.OST_AreaRein, SerializedHostId: int hostId } system
                || document.GetElement(hostId) is not
                    { CategoryId: (int)BuiltInCategory.OST_Floors or (int)BuiltInCategory.OST_Parts } host
                || isHidden(system)) continue;

            // A view of the original walls hides the Parts category, and the bars of those parts stay in it.
            bool inPart = host.CategoryId == (int)BuiltInCategory.OST_Parts;
            if (!inPart && isHidden(host)) continue;

            foreach (var path in bars.ModelPaths ?? bars.Bars)
            {
                if (path is not [{ IsArc: false } bar]) continue;
                double z1 = bar.Origin[2] + bar.Axis[2] * bar.Start;
                double z2 = bar.Origin[2] + bar.Axis[2] * bar.End;
                if (!double.IsFinite(z1) || !double.IsFinite(z2)) continue;
                // An upright bar of a wall part that the cut plane crosses shows its section.
                if (inPart && double.Hypot(bar.Axis[0], bar.Axis[1]) < 1e-8
                    && Math.Min(z1, z2) < cut && Math.Max(z1, z2) > cut)
                {
                    AddPlanBarProjection(paths, path, bars.ModelDiameter / 2, coarse);
                    continue;
                }
                // A straight horizontal bar is a centre line at Coarse detail and has flat ends at finer detail.
                if (Math.Abs(z1 - z2) > 1e-8 || z1 < bottom || z1 > cut || z2 < bottom || z2 > cut) continue;
                double x1 = (bar.Origin[0] + bar.Axis[0] * bar.Start) * FeetToMillimetres;
                double y1 = (bar.Origin[1] + bar.Axis[1] * bar.Start) * FeetToMillimetres;
                double x2 = (bar.Origin[0] + bar.Axis[0] * bar.End) * FeetToMillimetres;
                double y2 = (bar.Origin[1] + bar.Axis[1] * bar.End) * FeetToMillimetres;
                double length = double.Hypot(x2 - x1, y2 - y1);
                if (!double.IsFinite(length) || length <= 0) continue;
                if (coarse)
                {
                    paths.Add(new([(x1, y1), (x2, y2)]));
                    continue;
                }
                double dx = -(y2 - y1) / length * radiusMm;
                double dy = (x2 - x1) / length * radiusMm;
                paths.Add(new([(x1 + dx, y1 + dy), (x2 + dx, y2 + dy), (x2 - dx, y2 - dy), (x1 - dx, y1 - dy)],
                    Closed: true));
            }
        }
        return paths;
    }

    private static void AddPlanBarProjection(List<PlanRebarPath> paths, IReadOnlyList<RebarSegment> bar,
        double radius, bool coarse)
    {
        if (!bar.All(segment => segment.Origin.Length == 3 && segment.Origin.All(double.IsFinite)
            && segment.Axis.Length == 3 && segment.Axis.All(double.IsFinite)
            && double.IsFinite(segment.Start) && double.IsFinite(segment.End) && segment.Start != segment.End
            && (!segment.IsArc || segment is { Radius: > 0 and < double.PositiveInfinity, Axis2.Length: 3 }
                && segment.Axis2.All(double.IsFinite) && Math.Abs(segment.End - segment.Start) <= 2 * Math.PI))) return;

        for (int index = 0; index < bar.Count; index++)
        {
            var segment = bar[index];
            double ax = segment.Axis[0], ay = segment.Axis[1];
            if (!segment.IsArc && double.Hypot(ax, ay) < 1e-8)
            {
                if (!coarse)
                {
                    var (x, y) = InPlan(segment.Origin);
                    paths.Add(new(ElevationPrinter.DatumCircle(x, y, radius * FeetToMillimetres, 24), Closed: true));
                }
                continue;
            }

            double bx = segment.IsArc ? segment.Axis2[0] : 0, by = segment.IsArc ? segment.Axis2[1] : 0;
            bool verticalArc = segment.IsArc && Math.Abs(ax * by - ay * bx) < 1e-8;
            var (alongX, alongY) = double.Hypot(ax, ay) >= double.Hypot(bx, by) ? (ax, ay) : (bx, by);
            var upper = new List<(double X, double Y)>();
            var lower = new List<(double X, double Y)>();
            // Half the model tolerance bounds the sagitta used by the shared arc sampler.
            const double arcToleranceFeet = 0.001;
            int count = segment.IsArc
                ? ArcSampler.ArcCount(segment.Radius + radius, segment.End - segment.Start, arcToleranceFeet) : 1;
            for (int i = 0; i <= count; i++)
            {
                double t = segment.Start + (segment.End - segment.Start) * i / count;
                var (sin, cos) = segment.IsArc ? Math.SinCos(t) : (0, 0);
                double x = segment.Origin[0] + (segment.IsArc ? segment.Radius * (ax * cos + bx * sin) : ax * t);
                double y = segment.Origin[1] + (segment.IsArc ? segment.Radius * (ay * cos + by * sin) : ay * t);
                if (coarse)
                {
                    upper.Add((x * FeetToMillimetres, y * FeetToMillimetres));
                    continue;
                }

                // The silhouette of the circular section in plan lies to either side of the projected tangent.
                // In a vertical arc plane that direction is fixed, including when the tangent points up.
                var (tx, ty) = verticalArc ? (alongX, alongY)
                    : segment.IsArc ? (-ax * sin + bx * cos, -ay * sin + by * cos) : (ax, ay);
                double length = double.Hypot(tx, ty);
                if (length == 0) continue;
                double dx = -ty / length * radius, dy = tx / length * radius;
                upper.Add(((x + dx) * FeetToMillimetres, (y + dy) * FeetToMillimetres));
                lower.Add(((x - dx) * FeetToMillimetres, (y - dy) * FeetToMillimetres));
            }
            if (upper.Count < 2) continue;
            paths.Add(new(upper));
            if (coarse) continue;
            paths.Add(new(lower));
            if (index == 0) paths.Add(new([upper[0], lower[0]]));
            if (index == bar.Count - 1) paths.Add(new([upper[^1], lower[^1]]));
        }
    }
}
