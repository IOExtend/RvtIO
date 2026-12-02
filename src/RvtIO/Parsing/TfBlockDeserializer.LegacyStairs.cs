namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    internal sealed record LegacyStairRoot(int TopLevelId, int SymbolId);
    internal sealed record LegacyStairSymbol(int StairId, StairPlanLine[] Lines);

    internal static LegacyStairRoot? ReadLegacyStairRoot(byte[] data, int start, uint size)
    {
        const ushort cls = 3111;
        if (!TryExtractOwnElementClass(data, start, size, cls, out _)) return null;
        var cursor = new Cursor { D = data, Pos = start + 14, End = (int)(start + 12L + size), RootClassId = cls };
        var queue = new List<(ushort, uint)>();
        int bottom = -1, top = -1, symbol = -1;
        try
        {
            foreach (var field in SerializationFields(cls) ?? throw Fail)
            {
                int offset = cursor.Pos;
                ReadField(cursor, field, queue, 0, null);
                if (queue.Count > 100_000) return null;
                if (field is { Declaring: cls, Type: 14, Mods: 0, Ref: 20 } && cursor.Pos - offset == 4)
                {
                    int id = BitConverter.ToInt32(data, offset);
                    if (field.Name == "m_bottomId") bottom = id;
                    else if (field.Name == "m_topId") top = id;
                    else if (field.Name == "m_stairsSymbolId") symbol = id;
                }
                if (field is { Declaring: cls, Name: "m_stairsIncomplete", Type: 1, Mods: 0 } && cursor.Pos - offset == 1)
                    return data[offset] == 0 && bottom > 0 && top > 0 && bottom != top && symbol > 0
                        ? new(top, symbol) : null;
            }
        }
        catch (DecodeFail) { return null; }
        return null;
    }

    internal static LegacyStairSymbol? ReadLegacyStairSymbol(byte[] data, int start, uint size)
    {
        const ushort cls = 3122, lineClass = 1736;
        if (!TryExtractOwnElementClass(data, start, size, cls, out int owner)) return null;
        var cursor = new Cursor { D = data, Pos = start + 14, End = (int)(start + 12L + size), RootClassId = cls };
        var queue = new List<(ushort Cls, uint Id)>();
        var lineIndices = new HashSet<int>();
        int stair = -1, sources = 0;
        try
        {
            foreach (var field in SerializationFields(cls) ?? throw Fail)
            {
                int offset = cursor.Pos, first = queue.Count;
                ReadField(cursor, field, queue, 0, null);
                if (queue.Count > 100_000) return null;
                if (field.Declaring != cls) continue;
                if (field is { Name: "m_stairsId", Type: 14, Mods: 0, Ref: 20 } && cursor.Pos - offset == 4)
                    stair = BitConverter.ToInt32(data, offset);
                if (field is { Name: "m_stairsIncomplete" or "m_stairsBadRiserTread", Type: 1, Mods: 0 }
                    && (cursor.Pos - offset != 1 || data[offset] != 0)) return null;
                if (field.Name is not ("m_orderedRisers" or "m_leftBoundaryGRepCurves" or "m_rightBoundaryGRepCurves"))
                    continue;
                if (field.Type != 14 || field.Mods != (field.Name == "m_orderedRisers" ? 80 : 81)
                    || cursor.Pos - offset < 4 || queue.Count == first
                    || BitConverter.ToUInt32(data, offset) != queue.Count - first) return null;
                for (int i = first; i < queue.Count; i++)
                {
                    if (queue[i].Cls != lineClass) return null;
                    lineIndices.Add(i);
                }
                sources++;
            }

            if (sources != 3 || stair <= 0 || stair == owner) return null;
            var lines = new List<StairPlanLine>(lineIndices.Count);
            cursor.RootQueue = queue;
            cursor.TailWalk = true;
            int lastLine = lineIndices.Max();
            for (int i = 0; i <= lastLine; i++)
            {
                ushort current = queue[i].Cls;
                cursor.TailClassId = cursor.CurrentDeferredClassId = current;
                cursor.CurrentDeferredQueueIndex = i;
                cursor.CurrentGeomStepQueueIndex = IsSubclassOf(current, 96) ? i : -1;
                bool selected = lineIndices.Contains(i);
                int bounds = -1, origin = -1, direction = -1;
                foreach (var field in SerializationFields(current) ?? throw Fail)
                {
                    int offset = cursor.Pos;
                    ReadField(cursor, field, queue, 1, null);
                    if (!selected) continue;
                    int length = cursor.Pos - offset;
                    if (field is { Declaring: 1737, Name: "m_endParams", Type: 7, Mods: 16, Cnt: 2 } && length == 16)
                        bounds = offset;
                    if (field is { Declaring: lineClass, Name: "m_origin", Type: 7, Mods: 16, Cnt: 3 } && length == 24)
                        origin = offset;
                    if (field is { Declaring: lineClass, Name: "m_dirVec", Type: 7, Mods: 16, Cnt: 3 } && length == 24)
                        direction = offset;
                }
                if (queue.Count > 100_000) return null;
                if (!selected) continue;
                if (bounds < 0 || origin < 0 || direction < 0 || BitConverter.ToDouble(data, direction + 16) != 0)
                    return null;
                double first = BitConverter.ToDouble(data, bounds), last = BitConverter.ToDouble(data, bounds + 8);
                double x = BitConverter.ToDouble(data, origin), y = BitConverter.ToDouble(data, origin + 8);
                double z = BitConverter.ToDouble(data, origin + 16);
                double dx = BitConverter.ToDouble(data, direction), dy = BitConverter.ToDouble(data, direction + 8);
                var line = new StairPlanLine(x + first * dx, y + first * dy, x + last * dx, y + last * dy, z);
                if (!(first < last) || !double.IsFinite(line.X1) || !double.IsFinite(line.Y1)
                    || !double.IsFinite(line.X2) || !double.IsFinite(line.Y2) || !double.IsFinite(z)
                    || (line.X1 == line.X2 && line.Y1 == line.Y2)) return null;
                lines.Add(line);
            }
            return new(stair, lines.ToArray());
        }
        catch (DecodeFail) { return null; }
    }
}
