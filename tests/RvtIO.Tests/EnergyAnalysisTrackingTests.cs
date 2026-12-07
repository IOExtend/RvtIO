using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class EnergyAnalysisTrackingTests
{
    [Fact]
    public void AddsMissingCategoriesAndMergesMembersWithoutChangingOtherCategories()
    {
        byte[] original = Integers(3, -20, 1, 11, -10, 2, 7, 9, -2, 1, 12);
        var additions = new Dictionary<int, HashSet<int>> { [-15] = [31, 22], [-10] = [9, 19] };
        byte[] expected = Integers(4, -20, 1, 11, -15, 2, 22, 31, -10, 3, 7, 9, 19, -2, 1, 12);

        byte[] registered = EnergyAnalysisTracking.Register(original, additions);
        Assert.Equal(expected, registered);
        Assert.Equal(registered, EnergyAnalysisTracking.Register(registered, additions));
    }

    [Fact]
    public void RejectsTruncatedCategoriesInsteadOfDiscardingTheExistingIndex()
    {
        Assert.Throws<InvalidDataException>(() =>
            EnergyAnalysisTracking.Register(Integers(1, -20, 2, 11), new Dictionary<int, HashSet<int>>()));
    }

    private static byte[] Integers(params int[] values)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (int value in values) writer.Write(value);
        return stream.ToArray();
    }
}
