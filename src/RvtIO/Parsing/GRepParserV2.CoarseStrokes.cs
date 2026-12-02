using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static List<StyledModelLine>? ReadCoarseStrokes(Cur c)
    {
        List<StyledModelLine>? strokes = null;
        foreach (var group in (c.PlanCurveCandidates ?? []).GroupBy(candidate => candidate.Filter))
        {
            var children = c.QueueChildren[group.Key];
            if (c.Queue[group.Key].Cls != 2015 || c.QueueLinks[group.Key] != (-1, "m_subNodes")
                || children.Where(index => c.QueueLinks[index].Field == "m_oConditions").ToArray() is not [int condition]
                || c.Queue[condition].Cls != 1999
                || c.QueueInts.GetValueOrDefault(condition) is not { } values
                || values.GetValueOrDefault("m_param") != 3 || values.GetValueOrDefault("m_value") != 1
                || values.GetValueOrDefault("m_comp") is not (-1 or 3)
                || children.Count != group.Count() + 1
                || !c.ObjectGInfo.TryGetValue(c.Queue[group.Key].V, out var info) || (info.Flags & 0x20u) != 0)
                continue;

            var branch = new List<StyledModelLine>();
            foreach (var item in group)
            {
                if ((item.Flags & 0x20u) != 0) continue;
                if (item.Filled || item.StyleId <= 0 || !c.Curves.TryGetValue(item.Handle, out var curve)
                    || !double.IsFinite(curve.T0) || !double.IsFinite(curve.T1)
                    || curve.R != 0 && Math.Abs(curve.T1 - curve.T0) > 2 * Math.PI + 1e-8)
                    return null;
                var parameters = curve.R == 0 ? [curve.T0, curve.T1]
                    : RefineAngularSamples([curve.T0, curve.T1], Math.Max(curve.R, curve.RY));
                double[] start = curve.Eval(parameters[0]);
                if (!start.All(double.IsFinite)) return null;
                foreach (double parameter in parameters.Skip(1))
                {
                    var end = curve.Eval(parameter);
                    if (!end.All(double.IsFinite)) return null;
                    if (!start.SequenceEqual(end)) branch.Add(new(start, end, item.StyleId));
                    start = end;
                }
            }
            if (branch.Count > 0) (strokes ??= []).AddRange(branch);
        }
        return strokes;
    }
}
