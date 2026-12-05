namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    private static int ReadPrimaryDimensionValue(Cursor cursor, List<(ushort, uint)> queue, int depth)
    {
        int labelIndex = -1;
        foreach (var field in SerializationFields(163) ?? throw Fail)
        {
            int index = queue.Count;
            ReadField(cursor, field, queue, depth + 1, null);
            if (field is { Declaring: 163, Name: "m_oTextFields", Type: 14, Mods: 1 }
                && queue.Count == index + 1 && queue[index].Item1 == 1103)
                labelIndex = index;
        }
        return labelIndex;
    }

    private static void ReadDimensionBelowText(Cursor cursor, IReadOnlyList<TfField> fields,
        List<(ushort, uint)> queue, NativeParams capture, int segment)
    {
        string? below = null;
        bool supported = true;
        int queued = queue.Count;
        foreach (var field in fields)
        {
            if (field is { Declaring: 1103, Type: 8, Mods: 96 })
            {
                string text = ReadString(cursor);
                if (field.Name == "m_below") below = text;
                else if (text.Length != 0) supported = false;
            }
            else ReadField(cursor, field, queue, 1, null);
        }
        if (!supported || queued != queue.Count || below?.Any(char.IsControl) == true)
            capture.DimensionValues = null;
        else if (!string.IsNullOrEmpty(below) && capture.DimensionValues != null)
        {
            var labels = capture.DimensionLabels ??= [];
            labels[segment] = labels.GetValueOrDefault(segment) with { Below = below };
        }
    }

    private static void ReadDimensionWitnesses(Cursor cursor, List<(ushort, uint)> queue, int depth, NativeParams capture)
    {
        uint count = ReadU32(cursor);
        if (count > 100_000) throw Fail;
        var fields = SerializationFields(167) ?? throw Fail;
        for (int i = 0; i < count; i++)
        {
            bool modified = false, straight = true, absoluteLength = false;
            double gap = double.NaN;
            foreach (var field in fields)
            {
                if (field is { Name: "m_modified", Type: 1, Mods: 0 })
                {
                    if (!TryReadFlag(cursor, field, out modified)) throw Fail;
                }
                else if (field is { Name: "m_useDistToDimLn", Type: 1, Mods: 0 })
                {
                    if (!TryReadFlag(cursor, field, out absoluteLength)) throw Fail;
                }
                else if (field is { Name: "m_gapToElt", Type: 7, Mods: 0 })
                    gap = ReadF64(cursor);
                else if (field is { Name: "m_refToDimOffset" or "m_refBendOffset", Type: 7, Mods: 16, Cnt: 3 })
                {
                    // The unset vectors leave the witness aligned with its saved reference.
                    var point = ReadStoredPoint(cursor);
                    straight &= point is [1e30, 1e30, 1e30];
                }
                else ReadField(cursor, field, queue, depth + 1, null);
            }
            if (absoluteLength || modified && (!straight || !(gap is >= 0 and < 1)
                    || count != capture.DimensionReferences?.Count))
                capture.DimensionValues = null;
            else if (modified && capture.DimensionValues != null)
                (capture.DimensionWitnessGaps ??= [])[i] = gap;
        }
    }

    private static double[] ReadStoredPoint(Cursor cursor) => [ReadF64(cursor), ReadF64(cursor), ReadF64(cursor)];

    private static (double[] Origin, double[] Direction)? ReadDimensionLine(Cursor cursor,
        IReadOnlyList<TfField> fields, List<(ushort, uint)> queue)
    {
        double[]? origin = null, direction = null;
        foreach (var field in fields)
        {
            if (field is { Declaring: 1736, Name: "m_origin", Type: 7, Mods: 16, Cnt: 3 })
                origin = ReadStoredPoint(cursor);
            else if (field is { Declaring: 1736, Name: "m_dirVec", Type: 7, Mods: 16, Cnt: 3 })
                direction = ReadStoredPoint(cursor);
            else
                ReadField(cursor, field, queue, 1, null);
        }
        return origin != null && direction != null ? (origin, direction) : null;
    }
}
