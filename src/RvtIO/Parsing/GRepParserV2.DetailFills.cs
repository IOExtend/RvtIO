using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal const uint DetailColorFromStyle = 0x01000000;

    internal static List<DetailSymbolFill>? ReadDetailSymbolFills(Cur c)
    {
        if (c.DetailFillCandidates == null) return null;

        Dictionary<uint, List<int>>? loopsByFace = null;
        Dictionary<uint, EdgeRec?>? edges = null;
        List<DetailSymbolFill>? result = null;
        foreach (var (index, pattern, color, masking) in c.DetailFillCandidates)
        {
            List<StyledModelLine>? outline = masking ? [] : null;
            // A model-scale detail places its filled display faces in an unconditional symbol group.
            if (color > DetailColorFromStyle
                || c.QueueLinks[index] is not (>= 0 and int geometry, "m_pFaces")
                || c.Queue[geometry].Cls != SolidClass
                || c.QueueLinks[geometry] is not (>= 0 and int filter, "m_subNodes")
                || c.Queue[filter].Cls != 2015
                || c.QueueChildren.GetValueOrDefault(filter)?.Any(child => c.QueueLinks[child].Field == "m_oConditions") == true
                || c.QueueLinks[filter] is not (>= 0 and int group, "m_subNodes")
                || c.Queue[group].Cls != 2009 || c.QueueLinks[group] != (-1, "m_subNodes")
                || !Visible(c, group) || !Visible(c, filter) || !Visible(c, geometry) || !Visible(c, index))
                continue;

            if (FlatRings(c, index, ref loopsByFace, ref edges, outline) is not { } rings) continue;
            (result ??= []).Add(new(rings, pattern, c.ObjectGInfo[c.Queue[index].V].Category, color, masking, outline));
        }
        return result;
    }

    /// <summary>The filled faces of an annotation symbol, in its own plane. Each lies in a geometry of a filter that stands
    /// at the root of the symbol and waits for no condition, as the lines of the symbol do.</summary>
    internal static List<DetailSymbolFill>? ReadAnnotationSymbolFills(Cur c)
    {
        if (c.DetailFillCandidates == null) return null;

        Dictionary<uint, List<int>>? loopsByFace = null;
        Dictionary<uint, EdgeRec?>? edges = null;
        List<DetailSymbolFill>? result = null;
        foreach (var (index, pattern, color, masking) in c.DetailFillCandidates)
        {
            if (masking || pattern <= 0 || color > DetailColorFromStyle
                || c.QueueLinks[index] is not (>= 0 and int geometry, "m_pFaces")
                || c.Queue[geometry].Cls != SolidClass
                || c.QueueLinks[geometry] is not (>= 0 and int filter, "m_subNodes")
                || c.Queue[filter].Cls != 2015 || c.QueueLinks[filter] != (-1, "m_subNodes")
                || c.QueueChildren.GetValueOrDefault(filter)?.Any(child => c.QueueLinks[child].Field == "m_oConditions") == true
                || !Visible(c, filter) || !Visible(c, geometry) || !Visible(c, index)
                || FlatRings(c, index, ref loopsByFace, ref edges, null) is not { } rings)
                continue;
            (result ??= []).Add(new(rings, pattern, c.ObjectGInfo[c.Queue[index].V].Category, color));
        }
        return result;
    }

    // The loops of a face on the symbol's own plane (z = 0), in the order of the file.
    private static List<List<double[]>>? FlatRings(Cur c, int index, ref Dictionary<uint, List<int>>? loopsByFace,
        ref Dictionary<uint, EdgeRec?>? edges, List<StyledModelLine>? outline)
    {
        uint face = (uint)c.Queue[index].V;
        return !c.DirectSurfaceByFace.TryGetValue(face, out var surface) || surface.Kind != SurfKind.Plane
            || Math.Abs(surface.O[2]) > 1e-8 || Math.Abs(surface.X[2]) > 1e-8 || Math.Abs(surface.Y[2]) > 1e-8
            || !(loopsByFace ??= CompleteFaceLoops(c)).TryGetValue(face, out var loops)
            || TryOrderLoopRings(c, face, loops, edges ??= EdgesByHandle(c), ToPlane(surface), [], [], outline)
                is not { Count: > 0 } rings
            || rings.Any(ring => ring.Any(point => !point.All(double.IsFinite)))
            ? null : rings;
    }

    // A detail family keeps its own lines beside its filled faces, each in a filter of the symbol group or of a group
    // inside it. An annotation symbol has no such group: its filters stand at the root, with its nested symbols in them.
    internal static void CaptureDetailLine(Cur c, int qi, ArcRec curve)
    {
        if (c.CollectPretagged)
        {
            CapturePretaggedCurve(c, qi, curve);
            return;
        }
        if (c.RootClass != 2007 || c.IncludeNonVisible
            || c.QueueLinks[qi] is not (>= 0 and int filter, "m_subNodes") || c.Queue[filter].Cls != 2015) return;
        int node = filter;
        while (c.QueueLinks[node] is (>= 0 and int parent, "m_subNodes"))
        {
            if (c.Queue[parent].Cls is not (2009 or 2015)) return;
            node = parent;
        }
        bool annotation = c.Queue[node].Cls == 2015;
        if (!annotation && (node == filter || c.Queue[node].Cls != 2009) || c.QueueLinks[node] != (-1, "m_subNodes")) return;
        int style = BitConverter.ToInt32(c.D, c.Pos + 8);
        uint flags = BitConverter.ToUInt32(c.D, c.Pos + 12);
        if (style <= 0 || (flags & 0x20u) != 0 || IsHiddenInstanceVariant(flags)) return;
        if (annotation) (c.SymbolLineCandidates ??= []).Add((qi, style, curve));
        else (c.DetailLineCandidates ??= []).Add((qi, style, curve));
    }

    /// <summary>The lines and arcs of a model-scale detail symbol, in its own plane. An arc is returned as chords of at
    /// most a ninety-sixth of a turn.</summary>
    internal static List<DetailSymbolCurve>? ReadDetailSymbolLines(Cur c) => ReadSymbolCurves(c, c.DetailLineCandidates);

    /// <summary>The lines and arcs of an annotation symbol, in its own plane, as the symbol's type shows them.</summary>
    internal static List<DetailSymbolCurve>? ReadAnnotationSymbolLines(Cur c) => ReadSymbolCurves(c, c.SymbolLineCandidates);

    private static List<DetailSymbolCurve>? ReadSymbolCurves(Cur c,
        List<(int Index, int StyleId, ArcRec Curve)>? candidates)
    {
        if (candidates == null) return null;
        List<DetailSymbolCurve>? result = null;
        foreach (var (index, style, curve) in candidates)
        {
            if (!Unconditional(index) || SymbolPoints(curve) is not { } points) continue;
            (result ??= []).Add(new(points, style));
        }
        return result;

        // Every filter and group above the curve is visible and none of the filters waits for a condition.
        bool Unconditional(int index)
        {
            for (int node = c.QueueLinks[index].ParentQueueIndex; node >= 0; node = c.QueueLinks[node].ParentQueueIndex)
                if (!Visible(c, node) || c.Queue[node].Cls == 2015
                    && c.QueueChildren.GetValueOrDefault(node)?.Any(child => c.QueueLinks[child].Field == "m_oConditions") == true)
                    return false;
            return true;
        }
    }

    // A line or an arc of a symbol's plane as points; an arc becomes chords of at most a ninety-sixth of a turn. A
    // curve that need not be flat is seen along the symbol's third axis.
    private static double[][]? SymbolPoints(ArcRec curve, bool flat = true)
    {
        if (!double.IsFinite(curve.T0) || !double.IsFinite(curve.T1) || !(curve.T1 > curve.T0)
            || curve.R != 0 && (!(curve.R > 0) || curve.T1 - curve.T0 > 2 * Math.PI + 1e-8)) return null;
        int pieces = curve.R == 0 ? 1 : (int)Math.Ceiling((curve.T1 - curve.T0) / (Math.PI / 48) - 1e-9);
        var points = Enumerable.Range(0, pieces + 1)
            .Select(i => curve.Eval(curve.T0 + (curve.T1 - curve.T0) * i / pieces)).ToArray();
        return points.Any(point => !point.All(double.IsFinite) || flat && Math.Abs(point[2]) > 1e-8) ? null : points;
    }

    private static bool Visible(Cur cursor, int index) =>
        cursor.ObjectGInfo.TryGetValue(cursor.Queue[index].V, out var info) && (info.Flags & 0x20u) == 0;
}
