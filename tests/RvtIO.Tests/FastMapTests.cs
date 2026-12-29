using System.Runtime.CompilerServices;
using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

public class FastMapTests
{
    [Fact]
    public void FastMap_DoesWhatADictionaryDoesForTheSameCalls()
    {
        var random = new Random(7);
        var map = new FastMap<uint, int>();
        var dictionary = new Dictionary<uint, int>();
        for (int step = 0; step < 200_000; step++)
        {
            // few keys, so that adds, overwrites and removes meet the same keys again; zero and the top of the range too
            uint key = random.Next(10) switch { 0 => 0, 1 => uint.MaxValue, _ => (uint)random.Next(3000) * 0x10001u };
            switch (random.Next(9))
            {
                case 0 or 1:
                    Assert.Equal(dictionary.TryAdd(key, step), map.TryAdd(key, step));
                    break;
                case 2:
                    dictionary[key] = step;
                    map[key] = step;
                    break;
                case 3:
                    Assert.Equal(dictionary.Remove(key, out int removed), map.Remove(key, out int removedToo));
                    Assert.Equal(removed, removedToo);
                    break;
                case 4:
                    ref int slot = ref map.GetValueRefOrAddDefault(key, out bool exists);
                    Assert.Equal(dictionary.ContainsKey(key), exists);
                    slot += 1;
                    dictionary[key] = dictionary.GetValueOrDefault(key) + 1;
                    break;
                case 5 when step % 997 == 0:
                    // the map always gives up the room of removed keys; a dictionary copied from another does too
                    dictionary = new Dictionary<uint, int>(dictionary);
                    map.TrimExcess();
                    break;
                case 6 when step % 20011 == 0:
                    dictionary.Clear();
                    map.Clear();
                    break;
                default:
                    Assert.Equal(dictionary.TryGetValue(key, out int value), map.TryGetValue(key, out int valueToo));
                    Assert.Equal(value, valueToo);
                    Assert.Equal(dictionary.ContainsKey(key), map.ContainsKey(key));
                    Assert.Equal(dictionary.GetValueOrDefault(key, -1), map.GetValueOrDefault(key, -1));
                    break;
            }

            Assert.Equal(dictionary.Count, map.Count);
            // the order of the entries is the dictionary's order, removed and reused entries included
            if (step % 4999 == 0) Assert.Equal(dictionary.ToList(), map.ToList());
        }

        Assert.Equal(dictionary.ToList(), map.ToList());
        Assert.Equal(dictionary.Keys.ToList(), map.Keys.ToList());
        Assert.Equal(dictionary.Values.ToList(), map.Values.ToList());
        var visited = new List<KeyValuePair<uint, int>>();
        foreach (var entry in map) visited.Add(entry);
        Assert.Equal(dictionary.ToList(), visited);
    }

    [Fact]
    public void FastMap_ThrowsAsADictionaryDoes()
    {
        var map = new FastMap<int, string> { { 1, "one" } };
        Assert.Throws<KeyNotFoundException>(() => map[2]);
        Assert.Throws<ArgumentException>(() => map.Add(1, "again"));
        Assert.Equal("one", map[1]);
        Assert.True(Unsafe.IsNullRef(ref map.GetValueRefOrNullRef(2)));
        Assert.Equal("one", map.GetValueRefOrNullRef(1));
    }

    [Fact]
    public void FastMap_CopiesAnotherMapInItsOrder()
    {
        var source = new Dictionary<ulong, string>();
        for (ulong i = 0; i < 1000; i++) source[i * 0x9E3779B97F4A7C15UL] = i.ToString();
        foreach (ulong i in Enumerable.Range(0, 1000).Where(i => i % 3 == 0).Select(i => (ulong)i)) source.Remove(i * 0x9E3779B97F4A7C15UL);
        source[5] = "five";
        var map = new FastMap<ulong, string>(source);
        Assert.Equal(source.ToList(), map.ToList());
        IReadOnlyDictionary<ulong, string> view = map;
        Assert.Equal(source.Count, view.Count);
        Assert.Equal(source.Keys.ToList(), view.Keys.ToList());
        Assert.Equal("five", view[5]);
    }
}
