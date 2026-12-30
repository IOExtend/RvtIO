using RvtIO.BuiltIns;

namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    /// <param name="Down">The down label and its offset; its arrow and run measures are not read.</param>
    internal sealed record LegacyStairRoot(int BaseLevelId, int TopLevelId, int SymbolId, double RiserHeight,
        LegacyStairAnnotation? Up = null, int SketchId = -1, LegacyStairLabelText? Down = null);
    /// <summary>A label of a sketched stair: its text and how far it was dragged from its place, in model feet.</summary>
    internal sealed record LegacyStairLabelText(string Text, double OffsetX, double OffsetY);
    internal sealed record LegacyStairAnnotation(bool Arrow, string? Text, double RunPitch, double RunLength, int RunRisers,
        int RunId = -1, double TextOffsetX = 0, double TextOffsetY = 0);
    internal sealed record LegacyStairSymbol(int StairId, StairPlanLine[] Risers, StairPlanLine[] Boundaries,
        double? FirstRiserElevation);

    internal static LegacyStairRoot? ReadLegacyStairRoot(byte[] data, int start, uint size)
    {
        const ushort cls = 3111;
        if (!TryExtractOwnElementClass(data, start, size, cls, out _)) return null;
        var cursor = new Cursor { D = data, Pos = start + 14, End = (int)(start + 12L + size), RootClassId = cls };
        var queue = new List<(ushort, uint)>();
        int bottom = -1, top = -1, symbol = -1, sketch = -1;
        double riserHeight = 0;
        // How far each label was dragged from its place at an end of the stair, in model feet.
        (double X, double Y)? upOffset = null, downOffset = null;
        try
        {
            var fields = SerializationFields(cls) ?? throw Fail;
            for (int i = 0; i < fields.Count; i++)
            {
                var field = fields[i];
                int offset = cursor.Pos;
                ReadField(cursor, field, queue, 0, null);
                if (queue.Count > 100_000) return null;
                if (field is { Declaring: cls, Type: 14, Mods: 0, Ref: 20 } && cursor.Pos - offset == IdBytes)
                {
                    int id = ReadIdAt(data, offset);
                    if (field.Name == "m_bottomId") bottom = id;
                    else if (field.Name == "m_topId") top = id;
                    else if (field.Name == "m_stairsSymbolId") symbol = id;
                    else if (field.Name == "m_sketchId") sketch = id;
                }
                if (field is { Declaring: cls, Name: "m_riserHeight", Type: 7, Mods: 0 } && cursor.Pos - offset == 8)
                    riserHeight = BitConverter.ToDouble(data, offset);
                if (field is { Declaring: cls, Name: "m_upOffset" or "m_downOffset", Type: 7, Mods: 16, Cnt: 3 }
                    && cursor.Pos - offset == 24)
                {
                    double x = BitConverter.ToDouble(data, offset), y = BitConverter.ToDouble(data, offset + 8);
                    if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
                    if (field.Name == "m_upOffset") upOffset = (x, y);
                    else downOffset = (x, y);
                }
                if (field is { Declaring: cls, Name: "m_stairsIncomplete", Type: 1, Mods: 0 } && cursor.Pos - offset == 1)
                {
                    if (data[offset] != 0 || bottom <= 0 || top <= 0 || bottom == top || symbol <= 0) return null;
                    var (up, down) = ReadLegacyStairAnnotations(cursor, queue, fields.Skip(i + 1), upOffset, downOffset);
                    return new(bottom, top, symbol, riserHeight, up, sketch, down);
                }
            }
        }
        catch (DecodeFail) { return null; }
        return null;
    }

    private static (LegacyStairAnnotation? Up, LegacyStairLabelText? Down) ReadLegacyStairAnnotations(
        Cursor cursor, List<(ushort Cls, uint Id)> queue, IEnumerable<TfField> fields,
        (double X, double Y)? upOffset, (double X, double Y)? downOffset)
    {
        double pitch = 0, length = 0;
        int risers = 0, runId = -1;
        int? arrow = null, label = null, downLabel = null;
        string? text = null, downText = null;
        try
        {
            foreach (var field in fields)
            {
                if (queue.Count > 100_000) return default;
                if (field is not { Declaring: 3111, Name: "m_runBdryMap", Type: 14, Mods: 80, Ref: null })
                {
                    ReadField(cursor, field, queue, 0, null);
                    continue;
                }
                uint count = ReadU32(cursor);
                if (count > 100_000) return default;
                for (uint i = 0; i < count; i++)
                {
                    double runPitch = ReadF64(cursor), runLength = ReadF64(cursor);
                    int axisId = ReadElementId(cursor);
                    ReadElementId(cursor);
                    ReadElementId(cursor);
                    int runRisers = SkipRows(IdBytes);
                    SkipRows(IdBytes);
                    SkipRows(IdBytes); // center lines, none stored by the runs read here
                    if (i == 0) (pitch, length, risers, runId) = (runPitch, runLength, runRisers, axisId);
                }
            }

            // The element's own parameter stores precede its geometry in the deferred queue.
            foreach (var (cls, _) in queue)
            {
                if (!ParamSetTags.TryGetValue(cls, out var store)) break;
                uint count = ReadU32(cursor);
                if (count > 100_000) return default;
                if (store.Kind is not ('A' or 'I'))
                {
                    SkipParameterStoreRows(cursor, store.Kind, count);
                    continue;
                }
                for (uint i = 0; i < count; i++)
                {
                    int id = ReadElementId(cursor);
                    if (store.Kind == 'A')
                    {
                        string value = ReadString(cursor);
                        if (id == (int)BuiltInParameter.STAIRS_INST_UP_LABEL_TEXT)
                        {
                            if (text != null) return default;
                            text = value;
                        }
                        else if (id == (int)BuiltInParameter.STAIRS_INST_DOWN_LABEL_TEXT)
                        {
                            if (downText != null) return default;
                            downText = value;
                        }
                    }
                    else
                    {
                        int value = ReadI32(cursor);
                        if (id == (int)BuiltInParameter.STAIRS_INST_UP_ARROW_ON)
                        {
                            if (arrow != null) return default;
                            arrow = value;
                        }
                        else if (id == (int)BuiltInParameter.STAIRS_INST_UP_LABEL_ON)
                        {
                            if (label != null) return default;
                            label = value;
                        }
                        else if (id == (int)BuiltInParameter.STAIRS_INST_DOWN_LABEL_ON)
                        {
                            if (downLabel != null) return default;
                            downLabel = value;
                        }
                    }
                }
            }
            text = Shown(label, upOffset, text);
            var moved = text == null ? default : upOffset!.Value;
            var up = arrow == 1 || text != null
                ? new LegacyStairAnnotation(arrow == 1, text, pitch, length, risers, runId, moved.X, moved.Y) : null;
            var down = Shown(downLabel, downOffset, downText) is { } shown
                ? new LegacyStairLabelText(shown, downOffset!.Value.X, downOffset.Value.Y) : null;
            return (up, down);
        }
        catch (DecodeFail) { return default; }

        static string? Shown(int? on, (double X, double Y)? offset, string? value) =>
            on == 1 && offset != null && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) ? value : null;

        int SkipRows(int width)
        {
            uint count = ReadU32(cursor);
            if (count > 100_000 || (long)width * count > cursor.End - cursor.Pos) throw Fail;
            cursor.Pos += width * (int)count;
            return (int)count;
        }
    }

    internal static LegacyStairSymbol? ReadLegacyStairSymbol(byte[] data, int start, uint size)
    {
        const ushort cls = 3122, lineClass = 1736;
        if (!TryExtractOwnElementClass(data, start, size, cls, out int owner)) return null;
        var cursor = new Cursor { D = data, Pos = start + 14, End = (int)(start + 12L + size), RootClassId = cls };
        var queue = new List<(ushort Cls, uint Id)>();
        var lineIndices = new HashSet<int>();
        int stair = -1, sources = 0, riserCount = 0;
        double[]? leftHeights = null, rightHeights = null;
        try
        {
            foreach (var field in SerializationFields(cls) ?? throw Fail)
            {
                int offset = cursor.Pos, first = queue.Count;
                ReadField(cursor, field, queue, 0, null);
                if (queue.Count > 100_000) return null;
                if (field.Declaring != cls) continue;
                if (field is { Name: "m_stairsId", Type: 14, Mods: 0, Ref: 20 } && cursor.Pos - offset == IdBytes)
                    stair = ReadIdAt(data, offset);
                // The owning stair is checked for completeness before pairing. A saved symbol may
                // still carry its incomplete flag even when its riser and boundary sources are valid.
                if (field is { Name: "m_stairsBadRiserTread", Type: 1, Mods: 0 }
                    && (cursor.Pos - offset != 1 || data[offset] != 0)) return null;
                if (field is { Name: "m_leftBoundaryGRepHeights" or "m_rightBoundaryGRepHeights", Type: 7, Mods: 80 }
                    && cursor.Pos - offset >= 4)
                {
                    int count = (cursor.Pos - offset - 4) / 8;
                    if (count <= 100_000 && BitConverter.ToUInt32(data, offset) == count
                        && cursor.Pos - offset == 4 + 8 * count)
                    {
                        var heights = new double[count];
                        for (int i = 0; i < count; i++) heights[i] = BitConverter.ToDouble(data, offset + 4 + i * 8);
                        if (field.Name == "m_leftBoundaryGRepHeights") leftHeights = heights;
                        else rightHeights = heights;
                    }
                }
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
                if (field.Name == "m_orderedRisers") riserCount = queue.Count - first;
                sources++;
            }

            if (sources != 3 || riserCount == 0 || stair <= 0 || stair == owner) return null;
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
                if (ReadSavedFlatLine(data, bounds, origin, direction) is not { } line) return null;
                lines.Add(line);
            }
            StairPlanLine[] risers = lines.Take(riserCount).ToArray(), boundaries = lines.Skip(riserCount).ToArray();
            double? firstRiser = leftHeights != null && rightHeights != null
                ? LegacyFirstRiserElevation(risers[0], boundaries, leftHeights.Concat(rightHeights).ToArray()) : null;
            return new(stair, risers, boundaries, firstRiser);
        }
        catch (DecodeFail) { return null; }
    }

    private static StairPlanLine? ReadSavedFlatLine(byte[] data, int bounds, int origin, int direction)
    {
        if (bounds < 0 || origin < 0 || direction < 0 || BitConverter.ToDouble(data, direction + 16) != 0)
            return null;
        double first = BitConverter.ToDouble(data, bounds), last = BitConverter.ToDouble(data, bounds + 8);
        double x = BitConverter.ToDouble(data, origin), y = BitConverter.ToDouble(data, origin + 8);
        double z = BitConverter.ToDouble(data, origin + 16);
        double dx = BitConverter.ToDouble(data, direction), dy = BitConverter.ToDouble(data, direction + 8);
        var line = new StairPlanLine(x + first * dx, y + first * dy, x + last * dx, y + last * dy, z);
        return first < last && double.IsFinite(line.X1) && double.IsFinite(line.Y1)
            && double.IsFinite(line.X2) && double.IsFinite(line.Y2) && double.IsFinite(z)
            && (line.X1 != line.X2 || line.Y1 != line.Y2) ? line : null;
    }

    private static double? LegacyFirstRiserElevation(StairPlanLine first, StairPlanLine[] boundaries, double[] heights)
    {
        if (heights.Length != boundaries.Length * 2) return null;
        double? start = null, end = null;
        for (int i = 0; i < boundaries.Length; i++)
        {
            var line = boundaries[i];
            if (!Match(line.X1, line.Y1, heights[i * 2]) || !Match(line.X2, line.Y2, heights[i * 2 + 1]))
                return null;
        }
        return start is double a && end is double b && Math.Abs(a - b) <= 1e-7 ? a : null;

        bool Match(double x, double y, double z)
        {
            if (Math.Abs(x - first.X1) <= 1e-7 && Math.Abs(y - first.Y1) <= 1e-7)
                return SetElevation(ref start, z);
            if (Math.Abs(x - first.X2) <= 1e-7 && Math.Abs(y - first.Y2) <= 1e-7)
                return SetElevation(ref end, z);
            return true;
        }

        static bool SetElevation(ref double? slot, double value)
        {
            if (!double.IsFinite(value) || slot is double old && Math.Abs(value - old) > 1e-7) return false;
            slot = value;
            return true;
        }
    }
}
