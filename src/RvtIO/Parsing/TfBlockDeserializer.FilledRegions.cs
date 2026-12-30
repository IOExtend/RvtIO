namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record RegionSketch(int OwnerId, IReadOnlyList<RegionEdge> Edges);
    internal readonly record struct RegionEdge(double[] Start, double[] End, int CategoryId);

    internal static RegionSketch? ReadFilledRegionSketch(byte[] data, int start, uint size)
    {
        const ushort varSketch = 4065;
        var header = BlockHeader.Narrow;
        if (size < 4 || (long)start + header.MinimumLength + size > data.Length
            || SerializationFields(varSketch) is not { } fields) return null;

        int end = start + header.MinimumLength + (int)size - 4;
        if (BitConverter.ToUInt32(data, end) != size) return null;
        var queue = new List<(ushort Cls, uint Id)>();
        var cur = new Cursor { D = data, Pos = start + header.FieldsOffset, End = end, RootClassId = varSketch,
            TailWalk = true, RootQueue = queue };
        int owner = 0, lines = -1, count = 0, curveData = -1, styles = -1;
        try
        {
            foreach (var field in fields)
            {
                int next = queue.Count, offset = cur.Pos;
                ReadField(cur, field, queue, 0, null);
                if (field is { Declaring: 1966, Name: "m_userId" } && cur.Pos == offset + IdBytes)
                {
                    owner = ReadIdAt(data, offset);
                    if (owner <= 0) return null;
                }
                if (field is { Declaring: 1964, Name: "m_absorbedCurves", Type: 14, Mods: 81 })
                {
                    count = queue.Count - next;
                    if (count < 3 || queue.GetRange(next, count).Any(entry => entry.Cls != 1736)) return null;
                    lines = next;
                }
                if (field is { Declaring: 1964, Name: "m_absorbedCurvesData", Type: 14, Mods: 81 })
                {
                    if (lines < 0 || queue.Count - next != count
                        || queue.GetRange(next, count).Any(entry => entry.Cls != 839)) return null;
                    curveData = next;
                }
            }
            if (owner <= 0 || curveData < 0) return null;

            var edges = new RegionEdge[count];
            for (int i = 0; i < queue.Count; i++)
            {
                var (classId, _) = queue[i];
                if (SerializationFields(classId) is not { } deferred) return null;
                cur.TailClassId = cur.CurrentDeferredClassId = classId;
                cur.CurrentDeferredQueueIndex = i;
                if (i >= lines && i < lines + count)
                {
                    if (!TryReadGLine(cur, queue, i, out var line)) return null;
                    double[] a = [line.Ox + line.T0 * line.Dx, line.Oy + line.T0 * line.Dy, line.Oz + line.T0 * line.Dz];
                    double[] b = [line.Ox + line.T1 * line.Dx, line.Oy + line.T1 * line.Dy, line.Oz + line.T1 * line.Dz];
                    if (!a.All(double.IsFinite) || !b.All(double.IsFinite)) return null;
                    edges[i - lines] = new(a, b, 0);
                    continue;
                }

                int next = queue.Count, category = 0;
                foreach (var field in deferred)
                {
                    int offset = cur.Pos;
                    ReadField(cur, field, queue, 1, null);
                    if (field is { Declaring: 1863, Name: "m_categoryId" } && cur.Pos == offset + IdBytes)
                        category = ReadIdAt(data, offset);
                }

                // Each CurveElemData owns one FilledRegionCurveData entry in the same order as the lines.
                if (i >= curveData && i < curveData + count)
                {
                    if (i == curveData) styles = next;
                    if (next != styles + i - curveData || queue.Count != next + 1 || queue[next].Cls != 1863)
                        return null;
                }
                if (styles >= 0 && i >= styles && i < styles + count)
                {
                    edges[i - styles] = edges[i - styles] with { CategoryId = category };
                    if (i == styles + count - 1) return new(owner, edges);
                }
            }
        }
        catch (DecodeFail)
        {
            return null;
        }
        return null;
    }
}
