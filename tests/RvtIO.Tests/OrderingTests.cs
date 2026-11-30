using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The sort that stands in for that of the library gives what the library gives.</summary>
public class OrderingTests
{
    private readonly record struct Triple(long X, long Y, long Z) : IComparable<Triple>
    {
        public int CompareTo(Triple other) => (X, Y, Z).CompareTo((other.X, other.Y, other.Z));
    }

    [Fact]
    public void Ascending_GivesTheOrderOfTheLibrarySort_ForEveryLengthAroundItsLimit()
    {
        var random = new Random(5);
        for (int length = 0; length <= 80; length++)
            for (int round = 0; round < 40; round++)
            {
                var values = new int[length];
                // every other round has few distinct values, so that equal ones meet; the others span the whole range,
                // where a comparison by subtraction would overflow
                for (int i = 0; i < length; i++)
                    values[i] = round % 2 == 0 ? random.Next(-3, 4) : random.Next(int.MinValue, int.MaxValue);
                var expected = (int[])values.Clone();
                Array.Sort(expected);

                Ordering.Ascending<int>(values);

                Assert.Equal(expected, values);
            }
    }

    [Theory]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(1000)]
    public void Ascending_SortsValuesThatComeInOrderInReverseAndAllEqual(int length)
    {
        var ascending = Enumerable.Range(-7, length).ToArray();
        var values = (int[])ascending.Clone();
        Ordering.Ascending<int>(values);
        Assert.Equal(ascending, values);

        Array.Reverse(values);
        Ordering.Ascending<int>(values);
        Assert.Equal(ascending, values);

        var equal = Enumerable.Repeat(3, length).ToArray();
        Ordering.Ascending<int>(equal);
        Assert.All(equal, value => Assert.Equal(3, value));
    }

    [Fact]
    public void Ascending_GivesTheOrderOfTheLibrarySort_ForAStructOfThreeNumbers()
    {
        var random = new Random(9);
        foreach (int length in new[] { 0, 1, 2, 7, 24, 25, 26, 40, 300 })
            for (int round = 0; round < 50; round++)
            {
                var values = new Triple[length];
                for (int i = 0; i < length; i++) values[i] = new(Next(), Next(), Next());
                var expected = (Triple[])values.Clone();
                Array.Sort(expected);

                Ordering.Ascending<Triple>(values);

                Assert.Equal(expected, values);
            }

        long Next() => random.Next(5) switch { 0 => long.MinValue, 1 => long.MaxValue, _ => random.Next(-2, 3) };
    }
}
