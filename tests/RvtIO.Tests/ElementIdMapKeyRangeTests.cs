using System.Reflection;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>An identifier up to a limit is its own key; the keys of the wider identifiers are handed out from the top of the 32-bit range
/// down to that limit and no further, so a local key never meets the identifier of an element.</summary>
public class ElementIdMapKeyRangeTests
{
    private const int OwnKeyLimit = int.MaxValue - (1 << 28);
    private const long Wide = 0x1_0000_0009L;

    /// <summary>The range of local keys ends at the limit: the next wide identifier after the last key there is refused, not given a
    /// key that an element identifier below the limit has. The range holds 2^28 keys, so the counter is set near its end.</summary>
    [Fact]
    public void WhenTheLocalKeysAreUsedUpTheNextWideIdentifierIsRefused()
    {
        var map = new ElementIdMap([new ElemTableLayout.Row(int.MaxValue, int.MaxValue, 0, 0, 0)]);
        // the keys stay clear of the identifiers: a wide one takes a key above the limit, an identifier up to the limit is its own key
        int first = map.Key(Wide);
        Assert.InRange(first, OwnKeyLimit + 1, int.MaxValue - 1);
        Assert.Equal(Wide, map.SourceId(first));
        Assert.Equal([-5, 0, 500, OwnKeyLimit], new[] { -5L, 0, 500, OwnKeyLimit }.Select(map.Key));
        Assert.False(map.TryGetKey(first, out _));

        typeof(ElementIdMap).GetField("_nextKey", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(map, OwnKeyLimit + 1);
        Assert.Equal(OwnKeyLimit + 1, map.Key(Wide + 1));
        var exception = Assert.Throws<InvalidOperationException>(() => map.Key(Wide + 2));
        Assert.Contains("exhausted", exception.Message);
        // an identifier of the own range still has its key, and the wide ones keep theirs
        Assert.Equal(500, map.Key(500));
        Assert.Equal(first, map.Key(Wide));
    }
}
