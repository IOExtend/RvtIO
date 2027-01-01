using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>The emptiness of a family is found through the families loaded into it. A loaded document is read raw, without an
/// emptiness pass of its own, so a chain of loaded families is walked once with one cache and one depth.</summary>
public class FamilyRecordReaderEmptinessTests
{
    private const long Root = 900;
    private const int Instance = 60, Symbol = 61;
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    private static long Owner(long level) => Root + level;

    // The document at a level of the chain: one shown instance of a fixed symbol with no stored geometry, which is of the next
    // level. The last level is the leaf: a solid that is drawn, or nothing at all.
    private static FamilyData Level(long level, long last, bool leafDrawn)
    {
        if (level == last)
            return new() { ElementRecordsRead = true, Elements = leafDrawn ? [new(1, "ExtrusionElem", true, true, false, true, false)] : [] };
        var records = SyntheticFamily.Leaf() with
        {
            Instances = [new FamilyInstanceRecord(Instance, Symbol, Symbol, [0, 0, 0], Identity, -1, null, null, true)],
            Symbols = [new FamilySymbolRecord(Symbol, Owner(level + 1), [], new Dictionary<int, FamilyLocalPlane>())],
        };
        return new() { ElementRecordsRead = true, Elements = [new(Instance, "FamilyInstance", true, false, false, true, false)], Records = records };
    }

    // The loaded family of the next level, as the file links it: a document of its own in the block 1.
    private static IReadOnlyList<LoadedFamily> LinksOf(long last, long owner, int block) =>
        owner < Owner(last) ? [new LoadedFamily(owner + 1, 1, owner + 1, new Dictionary<long, long>())] : [];

    // Walks a chain of <paramref name="last"/> loaded families from the root and counts the documents read for it.
    private static (bool Empty, int Loads) Walk(long last, bool leafDrawn)
    {
        int loads = 0;
        var tree = FamilyRecordReader.Documents((owner, block) => LinksOf(last, owner, block), link =>
        {
            loads++;
            return Level(link.OwnerId - Root, last, leafDrawn);
        }, Level(0, last, leafDrawn), Root, 0, []);
        return (FamilyRecordReader.EmptyInstances(tree, loaded: false).Contains(Instance), loads);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AChainOfTwelveLoadedFamiliesIsReadOnceForEachDocument(bool leafDrawn, bool empty)
    {
        var (isEmpty, loads) = Walk(12, leafDrawn);

        Assert.Equal(empty, isEmpty);
        Assert.Equal(12, loads);
    }

    [Fact]
    public void AChainEndingEmptyBeyondTheDepthLimitDoesNotEmptyTheRoot()
    {
        var (isEmpty, loads) = Walk(40, leafDrawn: false);

        // The walk stops at the depth limit, which the root does not get past: it is not known to draw nothing.
        Assert.False(isEmpty);
        Assert.True(loads <= 32, $"{loads} documents read for a chain beyond the depth limit");
    }

    [Fact]
    public void AShallowChainEndingEmptyStillEmptiesTheRoot()
    {
        var (isEmpty, loads) = Walk(3, leafDrawn: false);

        Assert.True(isEmpty);
        Assert.Equal(3, loads);
    }
}
