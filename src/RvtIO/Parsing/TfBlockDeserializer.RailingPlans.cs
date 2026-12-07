namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record SavedRailingPlanLoop(StairPlanLine[] Lines, double[] Heights);

    private static SavedRailingPlanLoop[]? ReadRailingPlanLoops(Cursor cursor, List<(ushort Cls, uint Id)> queue,
        int start, int count)
    {
        const ushort railingLoop = 3103, curveLoop = 938, lineClass = 1736;
        if (count > 100_000 || queue.Skip(start).Take(count).Any(p => p.Cls != railingLoop)) return null;
        var curvesByLoop = new Dictionary<int, double[]>();
        var lineRanges = new Dictionary<int, (int Start, int Count)>();
        var lines = new Dictionary<int, StairPlanLine>();
        var lineIndices = new HashSet<int>();
        int last = start + count - 1;
        cursor.RootQueue = queue;
        cursor.TailWalk = true;
        try
        {
            for (int i = 0; i <= last; i++)
            {
                ushort cls = queue[i].Cls;
                cursor.TailClassId = cursor.CurrentDeferredClassId = cls;
                cursor.CurrentDeferredQueueIndex = i;
                cursor.CurrentGeomStepQueueIndex = IsSubclassOf(cls, 96) ? i : -1;
                bool isRootLoop = i >= start && i < start + count;
                bool isCurveLoop = curvesByLoop.ContainsKey(i);
                bool isLine = lineIndices.Contains(i);
                int curveIndex = -1, param = -1, origin = -1, direction = -1;
                double[]? heights = null;
                foreach (var field in SerializationFields(cls) ?? throw Fail)
                {
                    int offset = cursor.Pos, first = queue.Count;
                    ReadField(cursor, field, queue, 1, null);
                    if (queue.Count > 100_000) return null;
                    int length = cursor.Pos - offset;
                    if (isRootLoop && field is { Declaring: railingLoop, Name: "m_loop", Type: 14, Mods: 1 })
                    {
                        if (queue.Count != first + 1 || queue[first].Cls != curveLoop) return null;
                        curveIndex = first;
                    }
                    if (isRootLoop && field is { Declaring: railingLoop, Name: "m_heights", Type: 7, Mods: 80 })
                    {
                        if (length < 4) return null;
                        uint heightsCount = BitConverter.ToUInt32(cursor.D, offset);
                        if (heightsCount > 100_000 || length != 4 + 8L * heightsCount) return null;
                        heights = new double[heightsCount];
                        for (int n = 0; n < heights.Length; n++)
                            heights[n] = BitConverter.ToDouble(cursor.D, offset + 4 + 8 * n);
                        if (!heights.All(double.IsFinite)) return null;
                    }
                    if (isCurveLoop && field is { Declaring: curveLoop, Name: "m_curves", Type: 14, Mods: 81 })
                    {
                        int added = queue.Count - first;
                        if (added == 0 || length < 4 || BitConverter.ToUInt32(cursor.D, offset) != added
                            || queue.Skip(first).Take(added).Any(p => p.Cls != lineClass)) return null;
                        lineRanges.Add(i, (first, added));
                        for (int index = first; index < queue.Count; index++) lineIndices.Add(index);
                        last = Math.Max(last, queue.Count - 1);
                    }
                    if (!isLine) continue;
                    if (field is { Declaring: 1737, Name: "m_endParams", Type: 7, Mods: 16, Cnt: 2 } && length == 16)
                        param = offset;
                    if (field is { Declaring: lineClass, Name: "m_origin", Type: 7, Mods: 16, Cnt: 3 } && length == 24)
                        origin = offset;
                    if (field is { Declaring: lineClass, Name: "m_dirVec", Type: 7, Mods: 16, Cnt: 3 } && length == 24)
                        direction = offset;
                }
                if (isRootLoop)
                {
                    if (curveIndex < 0 || heights == null) return null;
                    curvesByLoop.Add(curveIndex, heights);
                    last = Math.Max(last, curveIndex);
                }
                if (isCurveLoop && !lineRanges.ContainsKey(i)) return null;
                if (!isLine) continue;
                if (ReadSavedFlatLine(cursor.D, param, origin, direction) is not { } line) return null;
                lines.Add(i, line);
            }
            var loops = new List<SavedRailingPlanLoop>(count);
            foreach (var (index, heights) in curvesByLoop)
            {
                var range = lineRanges[index];
                if (heights.Length != 2 * range.Count) return null;
                loops.Add(new(Enumerable.Range(range.Start, range.Count).Select(i => lines[i]).ToArray(), heights));
            }
            return loops.ToArray();
        }
        catch (DecodeFail) { return null; }
    }
}
