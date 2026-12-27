using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static void CaptureDetailArray(Cur c, int index, int start)
    {
        // [GInfo][instance pointer 6][embedded pointer 4][forbidden target 4][two flags][step 96][count 4]. Other releases store a
        // tag identifier beside the forbidden target.
        int ginfo = TfBlockDeserializer.GInfoLayout.Size, target = ginfo + 10, length = ginfo + 116;
        var fields = TfBlockDeserializer.SerializationFields(1975);
        int tag = fields?.FindIndex(field => field.Name == "~m_tagId") ?? -1;
        if (tag >= 0)
        {
            length += TfBlockDeserializer.IdWidthOfFile;
            if (tag < fields!.FindIndex(field => field.Name == "m_forbiddenTarget")) target += TfBlockDeserializer.IdWidthOfFile;
        }
        if (c.RootClass != 2007 || c.IncludeNonVisible || c.Pos - start != length
            || c.QueueLinks[index] is not (>= 0 and int placedGroup, "m_subNodes")
            || c.Queue[placedGroup].Cls != 2009
            || c.QueueLinks[placedGroup] is not (>= 0 and int rootGroup, "m_subNodes")
            || c.Queue[rootGroup].Cls != 2009 || c.QueueLinks[rootGroup] != (-1, "m_subNodes")
            || !VisibleDetailNode(c, rootGroup) || !VisibleDetailNode(c, placedGroup) || !VisibleDetailNode(c, index))
            return;

        var data = c.D.AsSpan(start, length);
        if (BitConverter.ToUInt32(data[ginfo..]) != uint.MaxValue
            || TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(data[(ginfo + 4)..])) != 2238
            || BitConverter.ToUInt32(data[(ginfo + 6)..]) != 0 || BitConverter.ToUInt32(data[target..]) != 0
            || data[^102] != 0 || data[^101] != 0 || BitConverter.ToInt32(data[^4..]) is not (>= 1 and <= 10000 and int count))
            return;

        // The array composes its step in symbol coordinates. This representation repeats by translation.
        for (int i = 0; i < 9; i++)
            if (BitConverter.ToDouble(data[(length - 100 + 8 * i)..]) != (i % 4 == 0 ? 1 : 0)) return;
        double[] step = [BitConverter.ToDouble(data[^28..]), BitConverter.ToDouble(data[^20..]),
            BitConverter.ToDouble(data[^12..])];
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
