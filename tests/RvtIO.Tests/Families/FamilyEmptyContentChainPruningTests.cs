using RvtIO.Families;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A chain dimension that names an instance no type shows must not be left out when it has more than two
/// witnesses: its segments between other elements would be lost with the instance.</summary>
public class FamilyEmptyContentChainPruningTests
{
    private const int Instance = 60, SymbolId = 61, Chain = 62;
    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
    private static readonly double[] Diagonal = [Math.Sqrt(0.5), Math.Sqrt(0.5), 0];

    private static FamilyInstanceRecord Placed() =>
        new(Instance, SymbolId, SymbolId, [0, 0, 0], Identity, -1, null, null, true);

    private static FamilyRecords Hidden(FamilyDimensionRecord chain)
    {
        var leaf = SyntheticFamily.Leaf();
        return leaf with
        {
            Instances = [Placed()],
            Symbols = [new FamilySymbolRecord(SymbolId, 999, [], new Dictionary<int, FamilyLocalPlane>
            {
                [1] = new([0, 0, 0], [1, 0, 0]),
            })],
            Dimensions = [.. leaf.Dimensions, chain],
        };
    }

    // A slanted chain whose first segment is locked between the visible lines 41 and 43 and whose next names the instance.
    private static FamilyDimensionRecord Chained((int, int, int)[] references, long[] segmentFlags, double[] values) =>
        SyntheticFamily.Linear(Chain, 0, 12, references, segmentFlags, [.. segmentFlags.Select(_ => -1L)], values)
            with { Axis = Diagonal };

    [Fact]
    public void AThreeWitnessSlantedChainThatNamesAHiddenInstanceLastIsNotPruned()
    {
        var records = Hidden(Chained([(41, 0, 0), (43, 0, 0), (Instance, 1, 0)],
            [FamilyRules.LockedSegmentFlag, FamilyRules.UnlockedSegmentFlag], [3, 1]));

        var (kept, hidden) = FamilyEmptyContent.HideInstances(records, [Instance]);

        Assert.Empty(hidden);
        Assert.Same(records, kept);
    }

    [Fact]
    public void ATwoWitnessSlantedChainThatNamesAHiddenInstanceIsStillPruned()
    {
        var records = Hidden(Chained([(41, 0, 0), (Instance, 1, 0)], [FamilyRules.UnlockedSegmentFlag], [3]));

        var (kept, hidden) = FamilyEmptyContent.HideInstances(records, [Instance]);

        Assert.Equal([Instance], hidden);
        Assert.DoesNotContain(kept.Dimensions, d => d.Id == Chain);
    }
}
