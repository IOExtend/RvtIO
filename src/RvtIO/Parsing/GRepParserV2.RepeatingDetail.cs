using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static void CaptureDetailArray(Cur c, int index, int start)
    {
        if (c.RootClass != 2007 || c.IncludeNonVisible || c.Pos - start != 132
            || c.QueueLinks[index] is not (>= 0 and int placedGroup, "m_subNodes")
            || c.Queue[placedGroup].Cls != 2009
            || c.QueueLinks[placedGroup] is not (>= 0 and int rootGroup, "m_subNodes")
            || c.Queue[rootGroup].Cls != 2009 || c.QueueLinks[rootGroup] != (-1, "m_subNodes")
            || !VisibleDetailNode(c, rootGroup) || !VisibleDetailNode(c, placedGroup) || !VisibleDetailNode(c, index))
            return;

        var data = c.D.AsSpan(start, 132);
        if (BitConverter.ToUInt32(data[16..]) != uint.MaxValue || BitConverter.ToUInt16(data[20..]) != 2238
            || BitConverter.ToUInt32(data[22..]) != 0 || BitConverter.ToUInt32(data[26..]) != 0
            || data[30] != 0 || data[31] != 0 || BitConverter.ToInt32(data[128..]) is not (>= 1 and <= 10000 and int count))
            return;

        // The array composes its step in symbol coordinates. This representation repeats by translation.
        for (int i = 0; i < 9; i++)
            if (BitConverter.ToDouble(data[(32 + 8 * i)..]) != (i % 4 == 0 ? 1 : 0)) return;
        double[] step = [BitConverter.ToDouble(data[104..]), BitConverter.ToDouble(data[112..]),
            BitConverter.ToDouble(data[120..])];
        if (!step.All(double.IsFinite) || count > 1 && step.All(x => x == 0)) return;
        (c.DetailArrays ??= []).Add(index, (count, step));
    }

    private static RepeatingDetailPlacement? ReadRepeatingDetail(Cur c)
    {
        if (c.DetailArrays is not { Count: 1 } || c.DetailArraySymbols is not [var instance]
            || !c.DetailArrays.TryGetValue(instance.OwnerQueueIndex, out var array))
            return null;
        return new(instance.SymbolElemId, array.Count, instance.Transform, array.Step);
    }

    private static bool VisibleDetailNode(Cur c, int index) =>
        c.ObjectGInfo.TryGetValue(c.Queue[index].V, out var info) && (info.Flags & 0x20u) == 0;
}
