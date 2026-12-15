using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The sort and the map key that stand in for those of the library give what the library gives.</summary>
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

    [Fact]
    public void LongTriple_FindsTheKeysATupleFinds()
    {
        var random = new Random(3);
        var byTriple = new FastMap<LongTriple, int>();
        var byTuple = new Dictionary<(long, long, long), int>();
        var keys = new List<(long, long, long)>();
        for (int i = 0; i < 20_000; i++)
        {
            var key = (Next(), Next(), Next());
            keys.Add(key);
            Assert.Equal(byTuple.TryAdd(key, i), byTriple.TryAdd(new LongTriple(key.Item1, key.Item2, key.Item3), i));
        }

        Assert.Equal(byTuple.Count, byTriple.Count);
        foreach (var key in keys) Assert.Equal(byTuple[key], byTriple[new LongTriple(key.Item1, key.Item2, key.Item3)]);
        for (int i = 0; i < 20_000; i++)
        {
            var key = (Next(), Next(), Next());
            Assert.Equal(byTuple.ContainsKey(key), byTriple.ContainsKey(new LongTriple(key.Item1, key.Item2, key.Item3)));
        }

        // few distinct numbers, so that keys repeat, and the ends of the range
        long Next() => random.Next(8) switch { 0 => long.MinValue, 1 => long.MaxValue, 2 => random.NextInt64(), _ => random.Next(-4, 5) };
    }

    [Fact]
    public void LongTriple_TellsKeysApartByEachOfTheirNumbers()
    {
        var key = new LongTriple(1, -2, 3);
        Assert.True(key.Equals(new LongTriple(1, -2, 3)));
        Assert.Equal(key.GetHashCode(), new LongTriple(1, -2, 3).GetHashCode());
        Assert.False(key.Equals(new LongTriple(0, -2, 3)));
        Assert.False(key.Equals(new LongTriple(1, 2, 3)));
        Assert.False(key.Equals(new LongTriple(1, -2, 4)));
        // the cells of a grid differ by one in one number: their hashes are not all the same
        var hashes = new HashSet<int>();
        for (long x = -8; x <= 8; x++)
            for (long y = -8; y <= 8; y++)
                for (long z = -8; z <= 8; z++)
                    hashes.Add(new LongTriple(x, y, z).GetHashCode());
        Assert.True(hashes.Count > 17 * 17 * 17 * 9 / 10);
    }
}
