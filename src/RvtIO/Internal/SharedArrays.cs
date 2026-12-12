using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace RvtIO.Internal;

/// <summary>Gives every array of one content the same instance. A large model holds hundreds of thousands of small arrays of which
/// a few thousand differ (the class tags of the cells of a record, the ids of its parameter stores, the schema fields the
/// parameter-list rules read). The arrays given here are only read, so equal arrays can be one.</summary>
internal sealed class SharedArrays
{
    private readonly ConcurrentDictionary<int[], int[]> ints = new(Content<int>.Instance);
    private readonly ConcurrentDictionary<long[], long[]> longs = new(Content<long>.Instance);

    /// <summary>The array of <paramref name="values"/>'s content that was given first, which may be <paramref name="values"/> itself.</summary>
    internal int[] Share(int[] values) => values.Length == 0 ? values : ints.GetOrAdd(values, values);

    /// <summary>The array of <paramref name="values"/>'s content that was given first, which may be <paramref name="values"/> itself.</summary>
    internal long[] Share(long[] values) => values.Length == 0 ? values : longs.GetOrAdd(values, values);

    private sealed class Content<T> : IEqualityComparer<T[]> where T : unmanaged, IEquatable<T>
    {
        internal static readonly Content<T> Instance = new();

        public bool Equals(T[]? left, T[]? right) =>
            ReferenceEquals(left, right) || left != null && right != null && left.AsSpan().SequenceEqual(right);

        public int GetHashCode(T[] values)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(values.AsSpan()));
            return hash.ToHashCode();
        }
    }
}
