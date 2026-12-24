using RvtIO.Families;
using Xunit;

namespace RvtIO.Tests.Families;

public class FamilyBlendPairsTests
{
    // A square into a circle of four corners: each side of the square goes to a corner of the circle, each corner of the square
    // to a quarter of the circle.
    private static readonly (int Bottom, int Top)[] Funnel =
        [(0, 1), (1, 1), (1, 2), (2, 2), (2, 3), (3, 3), (3, 0), (0, 0)];

    [Fact]
    public void ThePairsOfACircleBlendedIntoCornersAreTheFacesRoundTheSolid()
    {
        var steps = FamilyRelationReader.Staircase([.. Funnel], 4);

        Assert.Equal([new(false, 0, 0), new(true, 0, 1), new(false, 1, 1), new(true, 1, 2), new(false, 2, 2), new(true, 2, 3),
            new(false, 3, 3), new(true, 3, 0)], steps);
    }

    [Fact]
    public void ThePairsAreTheSameWhereverTheyAreListedFrom()
    {
        Assert.Equal(FamilyRelationReader.Staircase([.. Funnel], 4), FamilyRelationReader.Staircase([.. Enumerable.Reverse(Funnel)], 4));
    }

    // Not a walk once round both profiles, one corner on at a time.
    [Theory]
    [InlineData(new[] { 0, 0, 1, 1, 2, 2, 3, 3 })] // segment to segment: not one pair for each step of two profiles
    [InlineData(new[] { 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 0, 0, 0, 0, 0 })] // a pair twice
    [InlineData(new[] { 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 0, 0, 5 })] // a corner the profile has not
    [InlineData(new[] { 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 0, 0, 2 })] // a jump of two corners
    [InlineData(new[] { 0, 0, 1, 0, 2, 0, 3, 0, 0, 1, 1, 1, 2, 1, 3, 1 })] // two corners of one profile each to two of the other
    [InlineData(new[] { 0, 0, 1, 0, 2, 0, 3, 0, 0, 2, 1, 2, 2, 2, 3, 2 })] // two walks, each round one profile only
    public void PairsThatAreNoWalkOnceRoundBothProfilesAreNotRead(int[] flat)
    {
        var pairs = Enumerable.Range(0, flat.Length / 2).Select(i => (flat[2 * i], flat[2 * i + 1])).ToList();

        Assert.Null(FamilyRelationReader.Staircase(pairs, 4));
    }
}
