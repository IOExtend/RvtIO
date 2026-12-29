namespace RvtIO.Internal;

/// <summary>A key of three 64-bit numbers, such as a cell of a grid or the bits of a point, for a map that is looked up for every
/// vertex.</summary>
/// <remarks>A tuple compares and hashes its numbers through the library's default comparers, which the browser runtime calls
/// indirectly; this key compares and hashes them itself.</remarks>
internal readonly struct LongTriple(long x, long y, long z) : IEquatable<LongTriple>
{
    public readonly long X = x, Y = y, Z = z;

    public bool Equals(LongTriple other) => X == other.X && Y == other.Y && Z == other.Z;

    public override bool Equals(object? obj) => obj is LongTriple other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            // every number is folded into the low half before the next one comes in: without the fold, keys that differ
            // a little in two of their numbers, as the cells of a grid do, get one hash
            const ulong Mix = 0x9E3779B97F4A7C15UL;
            ulong hash = (ulong)X * Mix;
            hash ^= hash >> 32;
            hash = (hash ^ (ulong)Y) * Mix;
            hash ^= hash >> 32;
            hash = (hash ^ (ulong)Z) * Mix;
            return (int)(hash ^ (hash >> 32));
        }
    }

    public override string ToString() => $"({X}, {Y}, {Z})";
}
