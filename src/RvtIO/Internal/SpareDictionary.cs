namespace RvtIO.Internal;

/// <summary>One dictionary per thread, kept for the next element that needs one of its kind. A dictionary of a few hundred entries
/// or more is a large object, and in the browser every new large object counts toward the next full collection of a heap of
/// gigabytes: the elements of a model take turns with one instead of each making its own. A dictionary is lent to one caller at a
/// time; a caller that asks while it is out gets a new one.</summary>
internal static class SpareDictionary<TKey, TValue> where TKey : notnull
{
    // Below this many entries a dictionary is not a large object even in the browser, so a new one costs no more than the spare.
    internal const int SmallCapacity = 256;
    // A spare larger than this is not kept: clearing it for the next, smaller element would cost more than a new dictionary.
    internal const int LargestKept = 1 << 16;

    [ThreadStatic] private static Dictionary<TKey, TValue>? spare;

    /// <summary>An empty dictionary with room for <paramref name="capacity"/> entries and the given comparer.</summary>
    internal static Dictionary<TKey, TValue> Take(int capacity, IEqualityComparer<TKey> comparer)
    {
        if (capacity < SmallCapacity || spare is not { } map || !ReferenceEquals(map.Comparer, comparer))
            return new Dictionary<TKey, TValue>(capacity, comparer);
        spare = null;
        map.EnsureCapacity(capacity);
        return map;
    }

    /// <summary>Keeps <paramref name="map"/>, emptied, for the next caller on this thread. The caller holds no reference to it after.</summary>
    internal static void Give(Dictionary<TKey, TValue>? map)
    {
        if (map == null) return;
        int capacity = map.EnsureCapacity(0);
        if (capacity < SmallCapacity || capacity > LargestKept) return;
        map.Clear();
        spare = map;
    }
}
