using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    /// <summary>The curves of the groups one detail condition shows: those of Coarse detail, or, with
    /// <paramref name="belowFine"/>, those a family shows below Fine detail. With <paramref name="fromAbove"/> a group may
    /// also turn down views along axes other than z.</summary>
    internal static List<StyledModelLine>? ReadCoarseStrokes(Cur c, bool belowFine = false, bool fromAbove = false)
    {
        List<StyledModelLine>? strokes = null;
        foreach (var group in (c.PlanCurveCandidates ?? []).GroupBy(candidate => candidate.Filter))
        {
            var children = c.QueueChildren[group.Key];
            var conditions = children.Where(index => c.QueueLinks[index].Field == "m_oConditions").ToArray();
            if (c.Queue[group.Key].Cls != 2015 || c.QueueLinks[group.Key] != (-1, "m_subNodes")
                || conditions.Where(index => !(fromAbove && HidesSideViewOnly(index))).ToArray() is not [int condition]
                || c.Queue[condition].Cls != 1999
                || c.QueueInts.GetValueOrDefault(condition) is not { } values
                || values.GetValueOrDefault("m_param") != 3 || values.GetValueOrDefault("m_value") != (belowFine ? 3 : 1)
                || !values.TryGetValue("m_comp", out int comp) || (belowFine ? comp != 0 : comp is not (-1 or 3))
                || children.Count != group.Count() + conditions.Length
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

        bool HidesSideViewOnly(int entry) => HiddenViewAxis(c, entry) is { } axis && Math.Abs(axis[2]) < 1e-9;
    }

    /// <summary>The direction of a condition that turns down a view along it, or null for any other condition.</summary>
    private static List<double>? HiddenViewAxis(Cur c, int entry) => c.Queue[entry].Cls == 1996
        && c.QueueInts.GetValueOrDefault(entry)?.GetValueOrDefault("m_comp") == 8
        && c.QueueBytes.GetValueOrDefault(entry)?.GetValueOrDefault("m_negateDirCondition") is [1]
        && c.QueueDoubles.GetValueOrDefault(entry)?.GetValueOrDefault("m_dir") is { Count: 3 } direction
            ? direction : null;

    /// <summary>True when the representation has faces and every one of them lies in a group shown at one of the given
    /// detail levels only, so that nothing of its body is left at the others.</summary>
    internal static bool HasBodyOnlyAt(Cur c, params int[] levels)
    {
        const int faceClass = 1589;
        bool any = false;
        for (int index = 0; index < c.Queue.Count; index++)
        {
            if (c.Queue[index].Cls != faceClass) continue;
            if (!InGroupOfThoseLevels(index)) return false;
            any = true;
        }
        return any;

        bool InGroupOfThoseLevels(int node)
        {
            for (int parent = c.QueueLinks[node].ParentQueueIndex; parent >= 0; parent = c.QueueLinks[parent].ParentQueueIndex)
                if (c.Queue[parent].Cls == 2015
                    // A nested group without a condition has no recorded children.
                    && c.QueueChildren.GetValueOrDefault(parent)?.Where(i => c.QueueLinks[i].Field == "m_oConditions").ToArray()
                        is [int condition]
                    && c.Queue[condition].Cls == 1999 && c.QueueInts.GetValueOrDefault(condition) is { } values
                    && values.GetValueOrDefault("m_param") == 3 && values.TryGetValue("m_comp", out int comparison)
                    && values.TryGetValue("m_value", out int value)
                    // The condition must turn down every other detail level.
                    && Enumerable.Range(1, 3).Except(levels).All(level => !CompareSerializedInteger(level, comparison, value)))
                    return true;
            return false;
        }
    }

    internal static CoarsePipeElbow? ReadCoarsePipeElbow(Cur c)
    {
        ArcRec? arc = null;
        int arcStyle = 0;
        List<StyledModelLine>? ticks = null;
        foreach (var group in (c.PlanCurveCandidates ?? []).GroupBy(candidate => candidate.Filter))
        {
            if (c.Queue[group.Key].Cls != 2015 || c.QueueLinks[group.Key] != (-1, "m_subNodes")
                || !c.ObjectGInfo.TryGetValue(c.Queue[group.Key].V, out var info) || (info.Flags & 0x20u) != 0)
                continue;
            var children = c.QueueChildren[group.Key];
            var conditions = children.Where(i => c.QueueLinks[i].Field == "m_oConditions").ToArray();
            if (conditions.Where(i => c.Queue[i].Cls == 1999).ToArray() is not [int detail]
                || c.QueueInts.GetValueOrDefault(detail) is not { } values
                || values.GetValueOrDefault("m_param") != 3 || values.GetValueOrDefault("m_value") != 3
                || !values.TryGetValue("m_comp", out int comp) || comp != 0 || children.Count != conditions.Length + group.Count())
                continue;

            var curves = new List<(ArcRec Curve, int Style)>();
            foreach (var item in group)
            {
                if (item.Filled || (item.Flags & 0x20u) != 0 || item.StyleId <= 0
                    || !c.Curves.TryGetValue(item.Handle, out var curve)) return null;
                curves.Add((curve, item.StyleId));
            }
            if (conditions.Length == 1 && curves is [(var bend, int style)]
                && bend.R > 0 && bend.RY == 0 && Math.Abs(Math.Abs(bend.T1 - bend.T0) - Math.PI / 2) <= 1e-8
                && IsPlanCutCurve(bend))
            {
                if (arc != null) return null;
                (arc, arcStyle) = (bend, style);
            }
            else if (conditions.Length == 3 && conditions.Any(i => Along(i, 0)) && conditions.Any(i => Along(i, 1))
                && curves.Count is 2 or 3 && curves.All(item => item.Curve.R == 0 && IsPlanCutCurve(item.Curve)))
            {
                var marks = curves.Select(item => new StyledModelLine(item.Curve.Eval(item.Curve.T0),
                    item.Curve.Eval(item.Curve.T1), item.Style)).ToList();
                if (marks.Count == 3) JoinHalves(marks);
                if (marks.Count != 2) continue;
                if (ticks != null) return null;
                ticks = marks;
            }
        }
        if (arc is not { } circle || ticks == null) return null;
        var start = circle.Eval(circle.T0);
        var end = circle.Eval(circle.T1);
        if (!(TickAt(ticks[0], start) && TickAt(ticks[1], end)
            || TickAt(ticks[1], start) && TickAt(ticks[0], end))) return null;
        var corner = Enumerable.Range(0, 3).Select(axis => start[axis] + end[axis] - circle.C[axis]).ToArray();
        var parameters = RefineAngularSamples([circle.T0, circle.T1], circle.R);
        var previous = start;
        foreach (double parameter in parameters.Skip(1))
        {
            var next = circle.Eval(parameter);
            ticks.Add(new(previous, next, arcStyle));
            previous = next;
        }
        return new(corner, circle.R, start, end, ticks);

        bool Along(int entry, int axis) => HiddenViewAxis(c, entry) is { } direction
            && direction[axis] == 1 && direction[(axis + 1) % 3] == 0 && direction[(axis + 2) % 3] == 0;

        static bool TickAt(StyledModelLine tick, double[] point) =>
            Enumerable.Range(0, 3).All(i => Math.Abs((tick.Start[i] + tick.End[i]) / 2 - point[i]) <= 1e-8);

        // A family may draw one mark as two halves that meet at its middle.
        static void JoinHalves(List<StyledModelLine> marks)
        {
            for (int i = 0; i < marks.Count; i++)
                for (int j = i + 1; j < marks.Count; j++)
                {
                    StyledModelLine first = marks[i], second = marks[j];
                    if (first.StyleId != second.StyleId) continue;
                    foreach (var (outer, inner) in new[] { (first.Start, first.End), (first.End, first.Start) })
                        foreach (var (far, near) in new[] { (second.Start, second.End), (second.End, second.Start) })
                        {
                            var whole = new StyledModelLine(outer, far, first.StyleId);
                            if (!TickAt(whole, inner) || !TickAt(whole, near)) continue;
                            marks[i] = whole;
                            marks.RemoveAt(j);
                            return;
                        }
                }
        }
    }
}
