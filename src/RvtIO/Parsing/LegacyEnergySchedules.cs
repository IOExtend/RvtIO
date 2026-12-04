using System.Buffers.Binary;

namespace RvtIO.Parsing;

internal static class LegacyEnergySchedules
{
    private const string DayPair = "std::pair< int, EnergyAnalysisDaySchedule >";

    internal static Dictionary<int, byte[]> Read(WideBlockWalker walker, byte[] data, int offset, int size, int tag)
    {
        var walk = walker.Run(data, offset, size, tag);
        if (!walk.Exact) return [];
        var days = new Dictionary<long, int>();
        var fields = walk.Captures;
        for (int i = 1; i < fields.Count; i++)
        {
            if (fields[i] is { DeclaringClass: DayPair, Field: "second", TargetQueueIndex: int targetSlot } &&
                fields[i - 1] is { DeclaringClass: DayPair, Field: "first" } key &&
                !days.TryAdd(key.Integer, targetSlot)) return [];
        }
        var slots = fields.Where(f => f.QueueIndex >= 0).ToLookup(f => f.QueueIndex);
        var result = new Dictionary<int, byte[]>();
        foreach (var field in fields)
        {
            if (field is not { DeclaringClass: "EnergyAnalysisSchedule", Field: "m_oYearScheduleInfos",
                    TargetQueueIndex: int yearSlot } || slots[field.QueueIndex].Any(other =>
                    other.Key == "all:EnergyAnalysisSchedule.m_oYearScheduleInfos#" && other.Integer != 1))
                continue;
            var year = slots[yearSlot].ToArray();
            long[] dates = year.Where(f => f.DeclaringClass == "ATime").Select(f => f.Integer).ToArray();
            if (dates.Length != 4) continue;
            long end = ((long)(uint)dates[0] << 32) | (uint)dates[1];
            long start = ((long)(uint)dates[2] << 32) | (uint)dates[3];
            if (!IsCalendarYear(start, end)) continue;

            long day = year.FirstOrDefault(f => f.Field == "m_dayScheduleIndex").Integer;
            var hours = day >= 0 && days.TryGetValue(day, out int daySlot) ? slots[daySlot] : year.AsEnumerable();
            var values = hours.Where(f => f.Field == "m_dayScheduleValues" &&
                f.Kind == WideBlockWalker.CaptureKind.Real).Select(f => f.Real).ToArray();
            if (values.Length != 24 || !values.All(double.IsFinite)) continue;

            byte[] bytes = new byte[sizeof(int) + values.Length * sizeof(double)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, values.Length);
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(sizeof(int) + i * sizeof(double)), values[i]);
            result[field.QueueIndex] = bytes;
        }
        return result;
    }

    internal static bool IsCalendarYear(long start, long end)
    {
        if (start < -62_135_596_800 || end > 253_402_300_799 || start > end) return false;
        var first = DateTimeOffset.FromUnixTimeSeconds(start);
        var last = DateTimeOffset.FromUnixTimeSeconds(end);
        return first.Year == last.Year && first is { Month: 1, Day: 1 } && last is { Month: 12, Day: 31 };
    }
}
