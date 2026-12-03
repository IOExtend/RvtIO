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

            uint face = (uint)c.Queue[index].V;
            if (!c.DirectSurfaceByFace.TryGetValue(face, out var surface) || surface.Kind != SurfKind.Plane
                || Math.Abs(surface.O[2]) > 1e-8 || Math.Abs(surface.X[2]) > 1e-8 || Math.Abs(surface.Y[2]) > 1e-8
                || !(loopsByFace ??= CompleteFaceLoops(c)).TryGetValue(face, out var loops)
                || TryOrderLoopRings(c, face, loops, edges ??= EdgesByHandle(c), ToPlane(surface), [], [], outline) is not { Count: > 0 } rings
                || rings.Any(ring => ring.Any(point => !point.All(double.IsFinite))))
                continue;

            (result ??= []).Add(new(rings, pattern, c.ObjectGInfo[c.Queue[index].V].Category, color, masking, outline));
        }
        return result;

        static bool Visible(Cur cursor, int index) =>
            cursor.ObjectGInfo.TryGetValue(cursor.Queue[index].V, out var info) && (info.Flags & 0x20u) == 0;
    }
}
