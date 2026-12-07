namespace RvtIO.Parsing;

internal static partial class RebarReader
{
    private static uint? ReadMatchlineSketch(WideBlockWalker.Walk walk)
    {
        if (!walk.Exact) return null;
        var fields = walk.Captures.Where(c => c.AtRoot).ToArray();
        // A matchline with saved vertical limits needs a view-range intersection before it can print.
        if (!fields.Any(c => c is { Key: "Matchline.m_bottomLevelId", Integer: -1 })
            || !fields.Any(c => c is { Key: "Matchline.m_topLevelId", Integer: -1 })
            || !fields.Any(c => c is { Key: "Matchline.m_bottomOffset", Real: 0 })
            || !fields.Any(c => c is { Key: "Matchline.m_topOffset", Real: 0 }))
            return null;
        return fields.FirstOrDefault(c => c.Key == "Matchline.m_sketchId").Integer is > 0 and <= uint.MaxValue and var id
            ? (uint)id : null;
    }

    private static IReadOnlyList<MatchlineSegment>? ReadMatchlineProfile(WideBlockWalker walker, WideBlockWalker.Walk walk,
        string curvesKey)
    {
        if (!walk.Exact) return null;
        long count = walk.Captures.FirstOrDefault(c => c.AtRoot && c.Key == curvesKey + "#").Integer;
        var owned = Enumerable.Range(0, walk.QueueCountAtStart.FirstOrDefault());
        var curves = owned.Where(i => walker.IsA(walk.Queue[i], "GCurve")).ToArray();
        if (count <= 0 || curves.Length != count) return null;

        var profile = new List<MatchlineSegment>(curves.Length);
        var byQueue = ByQueue(walk);
        for (int i = 0; i < curves.Length; i++)
        {
            int entry = curves[i];
            if (!walk.Captures.Any(c => c.AtRoot && c.Key == curvesKey + "@" + i
                && c.Kind == WideBlockWalker.CaptureKind.PointerClass && c.Integer == walk.Queue[entry])
                || Curve(walker, walk, byQueue, entry) is not { IsArc: false } line) return null;
            double x0 = line.Origin[0] + line.Axis[0] * line.Start, y0 = line.Origin[1] + line.Axis[1] * line.Start;
            double x1 = line.Origin[0] + line.Axis[0] * line.End, y1 = line.Origin[1] + line.Axis[1] * line.End;
            if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1)
                || x0 == x1 && y0 == y1)
                return null;
            profile.Add(new(x0, y0, x1, y1));
        }
        return profile;
    }
}
