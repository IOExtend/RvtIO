using RvtIO.Internal;

namespace RvtIO.Parsing;

internal static partial class GRepParserV2
{
    internal static void CaptureDetailArray(Cur c, int index, int start)
    {
        if (c.RootClass != 2007 || c.IncludeNonVisible
            || c.QueueLinks[index] is not (>= 0 and int placedGroup, "m_subNodes")
            || c.Queue[placedGroup].Cls != 2009
            || c.QueueLinks[placedGroup] is not (>= 0 and int rootGroup, "m_subNodes")
            || c.Queue[rootGroup].Cls != 2009 || c.QueueLinks[rootGroup] != (-1, "m_subNodes")
            || !VisibleDetailNode(c, rootGroup) || !VisibleDetailNode(c, placedGroup) || !VisibleDetailNode(c, index))
            return;

        var data = c.D.AsSpan(start, c.Pos - start);
        if (!TryLocateDetailArray(data, out var at)
            || BitConverter.ToUInt32(data[at.Instance..]) != uint.MaxValue
            || TfBlockDeserializer.CanonicalTag(BitConverter.ToUInt16(data[(at.Instance + 4)..])) != 2238
            || BitConverter.ToInt32(data[at.Count..]) is not (>= 1 and <= 10000 and int count))
            return;

        // The array composes its step in symbol coordinates. This representation repeats by translation.
        for (int i = 0; i < 9; i++)
            if (BitConverter.ToDouble(data[(at.Basis + 8 * i)..]) != (i % 4 == 0 ? 1 : 0)) return;
        double[] step = [BitConverter.ToDouble(data[at.Origin..]), BitConverter.ToDouble(data[(at.Origin + 8)..]),
            BitConverter.ToDouble(data[(at.Origin + 16)..])];
        if (!step.All(double.IsFinite) || count > 1 && step.All(x => x == 0)) return;
        (c.DetailArrays ??= []).Add(index, (count, step));
    }

    /// <summary>Where a GArray (class 1975) holds its instance pointer, its count and the basis and the origin of its step, by the fields in
    /// the order the file stores them. False where the fields do not take up the record exactly, and for an array that embeds a symbol,
    /// has a forbidden target or sets a flag.</summary>
    private static bool TryLocateDetailArray(ReadOnlySpan<byte> data, out (int Instance, int Count, int Basis, int Origin) at)
    {
        at = (-1, -1, -1, -1);
        int pos = 0;
        foreach (var field in TfBlockDeserializer.SerializationFields(1975) ?? [])
        {
            string name = field.Name.TrimStart('~');
            int? size = name == "m_GInfo" ? TfBlockDeserializer.GInfoLayout.Size : TfBlockDeserializer.FixedFieldSize(field, 0);
            if (field is { Type: 14, Mods: 1 })
            {
                // A pointer that is set is followed by the class tag of its object.
                if (pos + 4 > data.Length) return false;
                size = BitConverter.ToUInt32(data[pos..]) == 0 ? 4 : 6;
            }
            // The schema of Revit 2022 does not name the class of the forbidden target, a handle of four bytes.
            else if (name == "m_forbiddenTarget") size ??= 4;
            if (size is not int bytes || bytes > data.Length - pos) return false;
            switch (name)
            {
                case "m_instanceInfo" when bytes == 6:
                    at.Instance = pos;
                    break;
                case "m_stepTrf" when bytes >= 96 && TryTransformShape(out int basis, out int origin):
                    (at.Basis, at.Origin) = (pos + basis, pos + origin);
                    break;
                case "m_numInstances" when bytes == 4:
                    at.Count = pos;
                    break;
                case "m_oEmbeddedSymbolGRep" or "m_forbiddenTarget" or "m_resolveSymInView" or "m_bHasScale":
                    if (data.Slice(pos, bytes).ContainsAnyExcept((byte)0)) return false;
                    break;
            }
            pos += bytes;
        }
        return pos == data.Length && at is { Instance: >= 0, Count: >= 0, Basis: >= 0 };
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
