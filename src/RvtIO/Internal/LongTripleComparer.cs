namespace RvtIO.Internal;

/// <summary>Equality of keys of three 64-bit numbers, for a dictionary that is looked up for every vertex.</summary>
/// <remarks>The default comparer of a tuple is made by the library at run time. A browser runtime that is compiled ahead of
/// time has no compiled code for it and runs every comparison and every hash in its interpreter.</remarks>
internal sealed class LongTripleComparer : IEqualityComparer<(long, long, long)>
{
    internal static readonly LongTripleComparer Instance = new();

    public bool Equals((long, long, long) a, (long, long, long) b) =>
        a.Item1 == b.Item1 && a.Item2 == b.Item2 && a.Item3 == b.Item3;

    public int GetHashCode((long, long, long) key)
    {
        unchecked
        {
            // every number is folded into the low half before the next one comes in: without the fold, keys that differ
            // a little in two of their numbers, as the cells of a grid do, get one hash
            const ulong Mix = 0x9E3779B97F4A7C15UL;
            ulong hash = (ulong)key.Item1 * Mix;
            hash ^= hash >> 32;
            hash = (hash ^ (ulong)key.Item2) * Mix;
            hash ^= hash >> 32;
            hash = (hash ^ (ulong)key.Item3) * Mix;
            return (int)(hash ^ (hash >> 32));
        }
    }
}
