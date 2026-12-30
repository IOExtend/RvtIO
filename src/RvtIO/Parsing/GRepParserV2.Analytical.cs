using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static IReadOnlyList<StyledModelLine>? ReadAnalyticalMemberGraphics(byte[] bytes, int start, uint size)
    {
        var header = BlockHeader.Narrow;
        if (start < 0 || header.End(start, size) > bytes.Length || size < 4
            || header.ClassTag(bytes, start) != 2007
            || BitConverter.ToUInt32(bytes, start + header.ClassOffset + (int)size) != size) return null;

        IReadOnlyList<StyledModelLine>? result = null;
        ParseCore(bytes, start, size, nativeWallBody: false, requireCompleteWalk: true,
            collectAnalyticalGraphics: lines => result = lines);
        return result;
    }

    private static void CaptureAnalyticalLine(Cur c, int index, int start, List<StyledModelLine> lines)
    {
        // The display segments have their own graphics styles. The overlapping analytical axis
        // has flags 0x01088224 and is used for the model curve, not for print.
        const uint displaySegment = 0x01088004;
        if (c.Queue[index] is not (1736, var handle) || c.QueueLinks[index] != (0, "m_subNodes")
            || GInfoStyle(c.D, start) is not (> 0 and int style, displaySegment)
            || !c.Curves.TryGetValue((uint)handle, out var curve)) return;

        var from = new double[3];
        var to = new double[3];
        for (int axis = 0; axis < 3; axis++)
        {
            from[axis] = curve.C[axis] + curve.T0 * curve.X[axis];
            to[axis] = curve.C[axis] + curve.T1 * curve.X[axis];
        }
        if (from.All(double.IsFinite) && to.All(double.IsFinite) && !from.SequenceEqual(to))
            lines.Add(new(from, to, style));
    }
}
