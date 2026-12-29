using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

public class SpareDictionaryTests
{
    private sealed class Comparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => string.Equals(x, y, StringComparison.Ordinal);
        public int GetHashCode(string obj) => obj.Length;
    }

    [Fact]
    public void ALargeDictionaryGivenBackIsLentAgainEmpty_AndNotToTwoCallersAtOnce()
    {
        var comparer = new Comparer();
        int large = SpareDictionary<string, int>.SmallCapacity * 4;
        var first = SpareDictionary<string, int>.Take(large, comparer);
        first["a"] = 1;
        // While it is out, another caller gets a dictionary of its own.
        var second = SpareDictionary<string, int>.Take(large, comparer);
        Assert.NotSame(first, second);
        SpareDictionary<string, int>.Give(first);

        var again = SpareDictionary<string, int>.Take(large / 2, comparer);
        Assert.Same(first, again);
        Assert.Empty(again);
        Assert.Same(comparer, again.Comparer);
        Assert.True(again.EnsureCapacity(0) >= large);
        SpareDictionary<string, int>.Give(again);
    }

    [Fact]
    public void SmallAndOversizedDictionaries_AreNotKept_AndAnotherComparerGetsANewOne()
    {
        var comparer = new Comparer();
        var small = SpareDictionary<string, int>.Take(4, comparer);
        SpareDictionary<string, int>.Give(small);
        Assert.NotSame(small, SpareDictionary<string, int>.Take(SpareDictionary<string, int>.SmallCapacity, comparer));

        var oversized = new Dictionary<string, int>(SpareDictionary<string, int>.LargestKept + 1, comparer);
        SpareDictionary<string, int>.Give(oversized);
        Assert.NotSame(oversized, SpareDictionary<string, int>.Take(SpareDictionary<string, int>.SmallCapacity, comparer));

        var kept = SpareDictionary<string, int>.Take(SpareDictionary<string, int>.SmallCapacity, comparer);
        SpareDictionary<string, int>.Give(kept);
        Assert.NotSame(kept, SpareDictionary<string, int>.Take(SpareDictionary<string, int>.SmallCapacity, new Comparer()));
    }
}
