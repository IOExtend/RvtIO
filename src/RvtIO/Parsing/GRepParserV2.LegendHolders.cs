using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    private const ushort FaceClass = 1589;

    /// <summary>The flat graphics a legend component keeps for its view: its lines, arcs and filled faces, seen from
    /// the front of the view. Null when the record shows a face without a fill, which is a body that has to be
    /// projected, or when it is not walked to its end.</summary>
    internal static DetailGraphics? ReadLegendHolderGraphics(byte[] bytes, int start, uint size)
    {
        var header = BlockHeader.Narrow;
        if (start < 0 || header.End(start, size) > bytes.Length || size < 4) return null;
        DetailGraphics? result = null;
        ParseCore(bytes, start, size, nativeWallBody: false, requireCompleteWalk: true,
            collectLegendHolder: graphics => result = graphics);
        return result;
    }

    internal static DetailGraphics? BuildLegendHolderGraphics(Cur c)
    {
        var shown = ShownItems(c);
        var fillings = (c.DetailFillCandidates ?? []).ToLookup(candidate => candidate.FaceIndex);
        Dictionary<uint, List<int>>? loopsByFace = null;
        FastMap<uint, EdgeRec?>? edges = null;
        var fills = new List<DetailSymbolFill>();
        for (int index = 0; index < c.Queue.Count; index++)
        {
            if (c.Queue[index].Cls != FaceClass || c.QueueLinks[index].Field != "m_pFaces" || !shown[index]) continue;
            var filling = fillings[index].ToList();
            uint face = (uint)c.Queue[index].V;
            var outline = new List<StyledModelLine>();
            if (filling is not [var (_, pattern, color, masking)] || color > DetailColorFromStyle
                || !c.DirectSurfaceByFace.TryGetValue(face, out var surface) || surface.Kind != SurfKind.Plane
                || Math.Abs(surface.X[2]) > 1e-8 || Math.Abs(surface.Y[2]) > 1e-8
                || !(loopsByFace ??= CompleteFaceLoops(c)).TryGetValue(face, out var loops)
                || TryOrderLoopRings(c, face, loops, edges ??= EdgesByHandle(c), ToPlane(surface), [], [], outline)
                    is not { Count: > 0 } rings
                || rings.Any(ring => ring.Any(point => !point.All(double.IsFinite))))
                return null;
            fills.Add(new(rings, pattern, c.ObjectGInfo[c.Queue[index].V].Category, color, masking, outline));
        }

        var lines = new List<DetailSymbolCurve>();
        foreach (var (index, style, curve) in c.PretaggedCurves ?? [])
        {
            if (!shown[index]) continue;
            if (SymbolPoints(curve, flat: false) is not { } points) return null;
            lines.Add(new(points, style));
        }
        return fills.Count == 0 && lines.Count == 0 ? null
            : new(fills.Count == 0 ? null : fills, null, lines.Count == 0 ? null : lines);
    }

    // For each item, whether every node above it is visible and no filter above it waits for a condition. A curve has
    // no node information of its own here; its flags were read with it. An item is queued after its parent.
    private static bool[] ShownItems(Cur c)
    {
        var shown = new bool[c.Queue.Count];
        var open = new bool[c.Queue.Count];
        for (int index = 0; index < c.Queue.Count; index++)
        {
            int parent = c.QueueLinks[index].ParentQueueIndex;
            shown[index] = parent < 0 || parent < index && open[parent];
            bool hidden = c.ObjectGInfo.TryGetValue(c.Queue[index].V, out var info) && (info.Flags & 0x20u) != 0;
            open[index] = shown[index] && !hidden && !(c.Queue[index].Cls == FilterClass
                && c.QueueChildren.GetValueOrDefault(index)?.Any(child => c.QueueLinks[child].Field == "m_oConditions") == true);
            if (hidden) shown[index] = false;
        }
        return shown;
    }
}
