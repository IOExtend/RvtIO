using RvtIO.BuiltIns;
using RvtIO.Model;

namespace RvtIO.Print;

public static partial class PlanPrinter
{
    private static List<List<(double X, double Y)>> CollectPlanRebar(RvtDocument document, double bottom,
        double cut, bool coarse, Func<Element, bool> isHidden)
    {
        var paths = new List<List<(double X, double Y)>>();
        foreach (var element in document.Elements)
        {
            if (element.CategoryId != (int)BuiltInCategory.OST_Rebar
                || element.RebarBars is not { SystemId: > 0, ModelDiameter: > 0 } bars || isHidden(element)
                || document.GetElement(bars.SystemId) is not
                    { CategoryId: (int)BuiltInCategory.OST_AreaRein, SerializedHostId: int hostId } system
                || document.GetElement(hostId) is not { CategoryId: (int)BuiltInCategory.OST_Floors } floor
                || isHidden(system) || isHidden(floor)) continue;

            double radius = bars.ModelDiameter * FeetToMillimetres / 2;
            if (!double.IsFinite(radius)) continue;
            foreach (var path in bars.ModelPaths ?? bars.Bars)
            {
                // A straight horizontal bar is a centre line at Coarse detail and has flat ends at finer detail.
                if (path is not [{ IsArc: false } bar]) continue;
                double z1 = bar.Origin[2] + bar.Axis[2] * bar.Start;
                double z2 = bar.Origin[2] + bar.Axis[2] * bar.End;
                if (!double.IsFinite(z1) || !double.IsFinite(z2) || Math.Abs(z1 - z2) > 1e-8
                    || z1 < bottom || z1 > cut || z2 < bottom || z2 > cut) continue;
                double x1 = (bar.Origin[0] + bar.Axis[0] * bar.Start) * FeetToMillimetres;
                double y1 = (bar.Origin[1] + bar.Axis[1] * bar.Start) * FeetToMillimetres;
                double x2 = (bar.Origin[0] + bar.Axis[0] * bar.End) * FeetToMillimetres;
                double y2 = (bar.Origin[1] + bar.Axis[1] * bar.End) * FeetToMillimetres;
                double length = double.Hypot(x2 - x1, y2 - y1);
                if (!double.IsFinite(length) || length <= 0) continue;
                if (coarse)
                {
                    paths.Add([(x1, y1), (x2, y2)]);
                    continue;
                }
                double dx = -(y2 - y1) / length * radius;
                double dy = (x2 - x1) / length * radius;
                paths.Add([(x1 + dx, y1 + dy), (x2 + dx, y2 + dy), (x2 - dx, y2 - dy), (x1 - dx, y1 - dy)]);
            }
        }
        return paths;
    }
}
