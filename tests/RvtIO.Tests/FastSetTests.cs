using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

public class FastSetTests
{
    [Fact]
    public void FastSet_DoesWhatAHashSetDoesForTheSameCalls()
    {
        var random = new Random(11);
        var set = new FastSet<ulong>();
        var hashSet = new HashSet<ulong>();
        for (int step = 0; step < 200_000; step++)
        {
            // few keys, so that adds and removes meet the same keys again; zero and the top of the range too
            ulong key = random.Next(10) switch { 0 => 0, 1 => ulong.MaxValue, _ => (ulong)random.Next(3000) * 0x100000001UL };
            switch (random.Next(7))
            {
                case 0 or 1 or 2:
                    Assert.Equal(hashSet.Add(key), set.Add(key));
                    break;
                case 3:
                    Assert.Equal(hashSet.Remove(key), set.Remove(key));
                    break;
                case 4 when step % 20011 == 0:
                    hashSet.Clear();
                    set.Clear();
                    break;
                default:
                    Assert.Equal(hashSet.Contains(key), set.Contains(key));
                    break;
            }

            Assert.Equal(hashSet.Count, set.Count);
            // the order of the keys is the hash set's order, removed and reused keys included
            if (step % 4999 == 0) Assert.Equal(hashSet.ToList(), set.ToList());
        }

        Assert.Equal(hashSet.ToList(), set.ToList());
        var visited = new List<ulong>();
        foreach (ulong key in set) visited.Add(key);
        Assert.Equal(hashSet.ToList(), visited);
    }

    [Fact]
    public void FastSet_SetEqualsIgnoresOrder()
    {
        var first = new FastSet<uint>();
        var second = new FastSet<uint>();
        for (uint i = 0; i < 100; i++) first.Add(i * 7919);
        for (uint i = 100; i-- > 0;) second.Add(i * 7919);
        Assert.True(first.SetEquals(second));
        second.Remove(0);
        Assert.False(first.SetEquals(second));
        second.Add(1);
        Assert.False(first.SetEquals(second));
    }
}
