using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static IReadOnlyList<StyledModelLine>? ReadAnalyticalMemberGraphics(byte[] bytes, int start, uint size)
    {
        if (start < 0 || (long)start + 16 + size > bytes.Length || size < 4
            || BitConverter.ToUInt16(bytes, start + 12) != 2007
            || BitConverter.ToUInt32(bytes, start + 12 + (int)size) != size) return null;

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
            || BitConverter.ToUInt32(c.D, start + 12) != displaySegment
            || BitConverter.ToInt32(c.D, start + 8) is not (> 0 and int style)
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
