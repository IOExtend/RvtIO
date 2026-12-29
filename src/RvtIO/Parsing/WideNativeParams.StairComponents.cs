namespace RvtIO.Parsing;

internal sealed partial class WideNativeParams
{
    private const string StairRuns = WideBlockWalker.AllItemsKeyPrefix + "stair:m_runAndLandings";
    private const string StairSupports = WideBlockWalker.AllItemsKeyPrefix + "stair:m_supports";
    private const string PairedElement = "stair:pairedElement";

    private static string? StairComponentKey(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("StairsElementGroupHelper", "m_runAndLandings") => StairRuns,
        ("StairsElementGroupHelper", "m_supports") => StairSupports,
        // the levels of MultistoryStairsDataCell.m_levelIdIndexPairSet
        ("ElementIdPlusIndex", "m_elementId") => PairedElement,
        _ => null,
    };

    /// <summary>The runs, landings and supports of a stair and the levels it is repeated on, from the cells of its own root: what
    /// <see cref="TfBlockDeserializer.ExtractStairComponentIds"/> reads from a Revit 2022 record. A scene uses neither the registered
    /// railings nor the top level of the older formats, so those are not read.</summary>
    internal TfBlockDeserializer.StairComponentIds? ReadStairComponents(WideBlockWalker.Walk walk, int rootClass, int owner)
    {
        if (!walk.Exact || _walker.Class(rootClass)?.Name != "StairsElement"
            || Named(0, walk.QueueCountAtStart.FirstOrDefault(), "CellList") is not [int cells]) return null;
        int first = walk.QueueCountAtStart[cells], end = walk.QueueEnd[cells];
        if (Named(first, end, "StairsElementGroupHelper") is not [int helper]
            || Ids(helper, StairRuns) is not { } runs || Ids(helper, StairSupports) is not { } supports) return null;
        int[]? levels = Named(first, end, "MultistoryStairsDataCell") is [int cell] ? Ids(cell, PairedElement) : null;
        return new(owner, runs, supports, [], 0, levels?.Distinct().Count() == levels?.Length ? levels : null);

        int[] Named(int from, int to, string name) =>
            Enumerable.Range(from, to - from).Where(i => _walker.Class(walk.Queue[i])?.Name == name).Take(2).ToArray();

        // Null when an id is no element of the document.
        int[]? Ids(int node, string key)
        {
            var items = walk.Captures.Where(c => c.QueueIndex == node && c.IsElementId
                && (c.Key == key || c.Key.StartsWith(key + "@", StringComparison.Ordinal))).ToArray();
            return items.All(c => c.Integer is > 0 and <= int.MaxValue) ? items.Select(c => (int)c.Integer).ToArray() : null;
        }
    }
}
