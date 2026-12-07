using static RvtIO.Parsing.WideBlockWalker;

namespace RvtIO.Parsing;

internal static class ViewCategoryFilterReader
{
    private const string Filters = AllItemsKeyPrefix + "DBView.m_oaDrawFilters";
    private const string Exclusions = "IckyExcludedCategoriesSetPtrWrapper";
    private const string Categories = AllItemsKeyPrefix + Exclusions + ".m_categoryIds";
    private const string AnalyticalModels = Exclusions + ".m_analyticalModelsExcluded";

    internal static string? Key(SchemaClass declaring, SchemaField field) => (declaring.Name, field.Name) switch
    {
        ("DBView", "m_oaDrawFilters") => Filters,
        (Exclusions, "m_categoryIds") => Categories,
        (Exclusions, "m_analyticalModelsExcluded") => AnalyticalModels,
        _ => null,
    };

    internal static HashSet<int>? Read(WideBlockWalker walker, Walk walk, out bool? analyticalModelsExcluded)
    {
        analyticalModelsExcluded = null;
        if (!walk.Exact) return null;

        var filters = walk.Captures.Where(c => c.AtRoot && c.Kind == CaptureKind.PointerClass
            && c.Key.StartsWith(Filters + "@", StringComparison.Ordinal)
            && c.QueuePosition >= 0 && c.QueuePosition < walk.Queue.Count
            && walker.Class(walk.Queue[c.QueuePosition])?.Name == Exclusions).ToArray();
        if (filters is not [var filter]) return null;

        var analytical = walk.Captures.Where(c => c.QueueIndex == filter.QueuePosition
            && c.Key == AnalyticalModels && c.Kind == CaptureKind.Integer).ToArray();
        if (analytical is [{ Integer: 0 or 1 } value]) analyticalModelsExcluded = value.Integer == 1;

        var count = walk.Captures.FirstOrDefault(c => c.QueueIndex == filter.QueuePosition
            && c.Key == Categories + "#" && c.Kind == CaptureKind.Integer);
        var entries = walk.Captures.Where(c => c.QueueIndex == filter.QueuePosition
            && c.Key.StartsWith(Categories + "@", StringComparison.Ordinal)).ToArray();
        if (count.Key == null || entries.Length != count.Integer
            || entries.Any(c => c.Kind != CaptureKind.Integer || c.Integer is < int.MinValue or > int.MaxValue))
            return null;
        return entries.Select(c => (int)c.Integer).ToHashSet();
    }
}
