namespace RvtIO.Parsing;

internal static partial class TfBlockDeserializer
{
    private static HashSet<int> ReadViewIdSet(Cursor cursor) => [.. ReadViewIdList(cursor)];

    /// <summary>A counted list of bare element ids, in the stored order.</summary>
    private static List<int> ReadViewIdList(Cursor cursor)
    {
        int count = ReadI32(cursor);
        if (count is < -1 or > 1_000_000 || count * 4L > cursor.End - cursor.Pos) throw Fail;
        var ids = new List<int>(Math.Max(count, 0));
        for (int i = 0; i < count; i++) ids.Add(ReadElementId(cursor));
        return ids;
    }

    /// <summary>A counted std::map of ElementId to ElementId: each entry is two bare ids.</summary>
    private static List<(int, int)> ReadViewIdPairs(Cursor cursor)
    {
        int count = ReadI32(cursor);
        if (count is < -1 or > 10_000 || count * 8L > cursor.End - cursor.Pos) throw Fail;
        var pairs = new List<(int, int)>();
        for (int i = 0; i < count; i++) pairs.Add((ReadElementId(cursor), ReadElementId(cursor)));
        return pairs;
    }
}
