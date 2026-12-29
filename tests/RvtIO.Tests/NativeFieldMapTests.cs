using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The named fields of a parsed record (<see cref="NativeFieldMap{TValue}"/>): a dictionary while the record is read,
/// a shared layout and an array of values once it is stored, and the same answers in either form.</summary>
public class NativeFieldMapTests
{
    [Fact]
    public void LayoutLookupOnlyKeepsTheUsedPrefixOfTheReusableKeyBuffer()
    {
        var layouts = new NativeFieldLayouts();
        var keys = Enumerable.Range(0, NativeFieldLayouts.MaxKeys).Select(index => "field" + index).ToArray();
        Assert.Same(NativeFieldLayout.Empty, layouts.LayoutOf(keys, 0));
        var full = layouts.LayoutOf(keys, keys.Length);
        var partial = layouts.LayoutOf(keys, 2);
        (keys[0], keys[1]) = (keys[1], keys[0]);
        var reversed = layouts.LayoutOf(keys, 2);
        Array.Clear(keys);
        Assert.Equal(["field0", "field1"], partial.Keys);
        Assert.Equal(["field1", "field0"], reversed.Keys);
        Assert.Equal(NativeFieldLayouts.MaxKeys, full.Keys.Length);
        Assert.Same(partial, layouts.LayoutOf(full.Keys, 2));
        Assert.Equal(3, layouts.Count);
    }
    /// <summary>Whatever is done to a map - keys set, added and removed, the map emptied, the map made compact at any moment -
    /// it answers as a dictionary that was given the same writes: the same keys in the same order with the same values. And it
    /// is compact exactly when it should be: from the moment it is made compact with no slot left free by a removal, until
    /// a key is added or removed or the map is emptied.</summary>
    [Theory]
    [InlineData(4, 60)]
    [InlineData(12, 200)]
    [InlineData(40, 400)]
    public void AMap_AnswersAsADictionaryGivenTheSameWrites_WheneverItIsMadeCompact(int vocabulary, int steps)
    {
        for (int seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            var layouts = new NativeFieldLayouts();
            var map = new NativeFieldMap<int>();
            var expected = new Dictionary<string, int>();
            // the slots of the dictionary that removals freed and no later key has taken, and whether the map is compact
            int free = 0;
            bool compact = false;
            for (int step = 0; step < steps; step++)
            {
                // a new string object for a key that was written before: keys are compared by their text
                string key = string.Concat("k", random.Next(vocabulary).ToString());
                int value = random.Next();
                bool has = expected.ContainsKey(key);
                switch (random.Next(12))
                {
                    case < 5:
                        map[key] = value;
                        expected[key] = value;
                        if (!has) (free, compact) = (Math.Max(0, free - 1), false);
                        break;
                    case < 7:
                        Assert.Equal(expected.Remove(key, out int removed), map.Remove(key, out int given));
                        Assert.Equal(removed, given);
                        if (has) (free, compact) = (free + 1, false);
                        break;
                    case 7:
                        if (has) Assert.Throws<ArgumentException>(() => map.Add(key, value));
                        else
                        {
                            map.Add(key, value);
                            expected.Add(key, value);
                            (free, compact) = (Math.Max(0, free - 1), false);
                        }
                        break;
                    case 8 when random.Next(10) == 0:
                        map.Clear();
                        expected.Clear();
                        (free, compact) = (0, false);
                        break;
                    default:
                        map.Compact(layouts);
                        compact |= free == 0;
                        break;
                }
                Assert.Equal(compact, map.IsCompact);
                Assert.Equal(expected.Count, map.Count);
                Assert.Equal(expected.ToArray(), map.ToArray());
                Assert.Equal(expected.Keys, map.Keys);
                Assert.Equal(expected.Values, map.Values);
                var read = new List<KeyValuePair<string, int>>();
                foreach (var pair in map) read.Add(pair);
                Assert.Equal(expected.ToArray(), read);
                for (int index = 0; index < vocabulary; index++)
                {
                    string asked = "k" + index;
                    bool held = expected.TryGetValue(asked, out int there);
                    Assert.Equal(held, map.TryGetValue(asked, out int answer));
                    Assert.Equal(there, answer);
                    Assert.Equal(held, map.ContainsKey(asked));
                    Assert.Equal(there, map.GetValueOrDefault(asked));
                    Assert.Equal(held ? there : -5, map.GetValueOrDefault(asked, -5));
                    if (held) Assert.Equal(there, map[asked]);
                    else Assert.Throws<KeyNotFoundException>(() => map[asked]);
                }
            }
        }
    }

    /// <summary>Records with the same keys in the same order share one layout and hold values of their own; the same keys in
    /// another order are another layout, since a map enumerates as its dictionary did.</summary>
    [Fact]
    public void MapsOfTheSameKeysInTheSameOrder_ShareALayout_AndHoldValuesOfTheirOwn()
    {
        var layouts = new NativeFieldLayouts();
        var first = new NativeFieldMap<int> { ["a"] = 1, ["b"] = 2 };
        var second = new NativeFieldMap<int> { [new string('a', 1)] = 10, [new string('b', 1)] = 20 };
        var turned = new NativeFieldMap<int> { ["b"] = 5, ["a"] = 6 };

        first.Compact(layouts);
        second.Compact(layouts);
        Assert.Equal(1, layouts.Count);
        turned.Compact(layouts);

        Assert.Equal(2, layouts.Count);
        Assert.True(first.IsCompact && second.IsCompact && turned.IsCompact);
        Assert.Equal([new("a", 1), new("b", 2)], first.ToArray());
        Assert.Equal([new("a", 10), new("b", 20)], second.ToArray());
        Assert.Equal([new("b", 5), new("a", 6)], turned.ToArray());

        // a value written into a compact map stays there and in that map alone
        second["a"] = 11;
        Assert.True(second.IsCompact);
        Assert.Equal((1, 11), (first["a"], second["a"]));
        // a key it does not have turns that map, and no other, back into a dictionary
        second["c"] = 30;
        Assert.False(second.IsCompact);
        Assert.True(first.IsCompact);
        Assert.Equal([new("a", 11), new("b", 20), new("c", 30)], second.ToArray());
        Assert.False(first.ContainsKey("c"));
    }

    /// <summary>A map with nothing in it is compact with the layout of no keys; a map above the size that is worth a layout,
    /// and a map in which a removal has left a slot that the next key would take, keep their dictionaries.</summary>
    [Fact]
    public void AMapThatALayoutWouldNotServe_KeepsItsDictionary()
    {
        var layouts = new NativeFieldLayouts();
        var empty = new NativeFieldMap<int>();
        var large = new NativeFieldMap<int>();
        for (int index = 0; index <= NativeFieldLayouts.MaxKeys; index++) large["k" + index] = index;
        var atTheLimit = new NativeFieldMap<int>();
        for (int index = 0; index < NativeFieldLayouts.MaxKeys; index++) atTheLimit["k" + index] = index;
        var withAFreeSlot = new NativeFieldMap<int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        withAFreeSlot.Remove("a");
        var refilled = new NativeFieldMap<int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        refilled.Remove("a");
        refilled["d"] = 4;
        // two slots freed and one key written after the map was emptied: an emptied dictionary has no free slot
        var emptied = new NativeFieldMap<int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        emptied.Remove("a");
        emptied.Remove("b");
        emptied.Clear();
        emptied["e"] = 5;

        foreach (var map in new[] { empty, large, atTheLimit, withAFreeSlot, refilled, emptied }) map.Compact(layouts);

        Assert.True(empty.IsCompact);
        Assert.Empty(empty);
        Assert.False(large.IsCompact);
        Assert.True(atTheLimit.IsCompact);
        Assert.False(withAFreeSlot.IsCompact);
        // the key that took the freed slot stands where the removed one stood, as in a dictionary
        Assert.True(refilled.IsCompact);
        var dictionary = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };
        dictionary.Remove("a");
        dictionary["d"] = 4;
        Assert.Equal(dictionary.ToArray(), refilled.ToArray());
        Assert.True(emptied.IsCompact);
        Assert.Equal([new("e", 5)], emptied.ToArray());
        // three layouts: of the map at the limit, of the refilled one and of the emptied one; the empty map has the layout of no keys
        Assert.Equal(3, layouts.Count);
    }

    /// <summary>Records are parsed and stored side by side: maps made compact from many threads at once find or make one
    /// layout for each sequence of keys, and each keeps its own values.</summary>
    [Fact]
    public void MapsMadeCompactFromManyThreads_ShareOneLayoutForEachSequenceOfKeys()
    {
        var layouts = new NativeFieldLayouts();
        var maps = new NativeFieldMap<int>[4000];

        Parallel.For(0, maps.Length, new ParallelOptions { MaxDegreeOfParallelism = 16 }, index =>
        {
            var map = new NativeFieldMap<int>();
            // seven sequences of one to seven keys
            for (int key = 0; key <= index % 7; key++) map[$"field{index % 7}:{key}"] = index * 10 + key;
            map.Compact(layouts);
            maps[index] = map;
        });

        Assert.Equal(7, layouts.Count);
        for (int index = 0; index < maps.Length; index++)
        {
            Assert.True(maps[index].IsCompact);
            Assert.Equal(Enumerable.Range(0, index % 7 + 1).Select(key => new KeyValuePair<string, int>($"field{index % 7}:{key}", index * 10 + key)),
                maps[index].ToArray());
        }
    }

    /// <summary>A real read stores the records it parsed with compact fields, and they read as the dictionaries did: the
    /// parameters, the categories and the geometry of the elements come from them and are checked by every test of a real
    /// file; here, that the records are compact at all and share layouts.</summary>
    [SkippableFact]
    public void ARealRead_StoresItsRecordsWithCompactFields_ThatShareLayouts()
    {
        var reader = new RvtFileReader();
        reader.Read(TestFiles.Find("Test_2022.rvt"));
        var state = reader.LastParsingState!;

        var stored = state.NativeParams.Values.Where(native => native.Fields.Count > 0).ToList();
        Assert.True(stored.Count > 1000, $"{stored.Count} records with fields");
        // a record keeps its dictionary only above the size that is worth a layout
        Assert.All(stored.Where(native => !native.Fields.IsCompact), native => Assert.True(native.Fields.Count > NativeFieldLayouts.MaxKeys));
        Assert.InRange(state.NativeFieldLayouts.Count, 1, stored.Count / 4);
    }

    /// <summary>A record is made compact when it is stored, and reads the same before and after. A field written into a
    /// stored record is there: in place when the record has the key, through its dictionary when it has not, after which
    /// storing it again makes it compact with the layout of its new keys.</summary>
    [Fact]
    public void AStoredRecord_ReadsAsBefore_AndTakesAFieldWrittenIntoItLater()
    {
        var layouts = new NativeFieldLayouts();
        var record = new TfBlockDeserializer.NativeParams { Fields = { ["m_id"] = 7, ["1794:m_symbolId"] = 9 } };
        var other = new TfBlockDeserializer.NativeParams { Fields = { ["m_id"] = 8, ["1794:m_symbolId"] = 10 } };
        var expected = record.Fields.ToArray();
        Assert.False(record.Fields.IsCompact);

        Assert.Same(record, record.Stored(layouts));
        other.Stored(layouts);

        Assert.True(record.Fields.IsCompact);
        Assert.Equal(expected, record.Fields.ToArray());
        Assert.Equal(2, record.Count);
        Assert.Equal(1, layouts.Count);

        record.Fields["m_id"] = 70;
        Assert.True(record.Fields.IsCompact);
        record.Fields["1005:m_typeId"] = 3;
        Assert.False(record.Fields.IsCompact);
        record.Stored(layouts);

        Assert.True(record.Fields.IsCompact);
        Assert.Equal([new("m_id", 70), new("1794:m_symbolId", 9), new("1005:m_typeId", 3)], record.Fields.ToArray());
        Assert.Equal([new("m_id", 8), new("1794:m_symbolId", 10)], other.Fields.ToArray());
        Assert.Equal(2, layouts.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(NativeFieldLayouts.MaxKeys)]
    public void LayoutProbesThroughCollisionsAndKeepsTheOriginalSlots(int count)
    {
        // Every key has the same length, first eight characters and last four characters.
        var keys = Enumerable.Range(0, count).Select(i => $"prefix__{i:D3}tail").ToArray();
        var layout = new NativeFieldLayouts().LayoutOf(keys, keys.Length);

        for (int i = 0; i < keys.Length; i++)
        {
            Assert.True(layout.TryGetSlot(new string(keys[i].AsSpan()), out int slot));
            Assert.Equal(i, slot);
        }
        Assert.False(layout.TryGetSlot("prefix__---tail", out _));
    }

    [Fact]
    public void LayoutComparesShortAndOverlappingKeysOrdinally()
    {
        string[] keys = ["", "\0", "a", "A", "abcdefg", "abcdefgh", "abcdefghi", "abc\0efghi", "abcdefghijk"];
        var layout = new NativeFieldLayouts().LayoutOf(keys, keys.Length);
        for (int i = 0; i < keys.Length; i++)
        {
            Assert.True(layout.TryGetSlot(keys[i], out int slot));
            Assert.Equal(i, slot);
        }
        Assert.False(layout.TryGetSlot("ABC", out _));
    }

    [Fact]
    public void InvalidWorkerKeysDoNotPublishALayout()
    {
        var layouts = new NativeFieldLayouts();
        string[] keys = ["prefix__0tail", "prefix__1tail", new string("prefix__1tail".AsSpan())];
        Assert.Throws<ArgumentException>(() => layouts.LayoutOf(keys, keys.Length));
        keys[2] = null!;
        Assert.Throws<ArgumentNullException>("key", () => layouts.LayoutOf(keys, keys.Length));

        Assert.Equal(0, layouts.Count);
        Assert.Equal(keys.Take(2), layouts.LayoutOf(keys, 2).Keys);
    }

    [Fact]
    public void NullKeysFailWithoutExpandingTheCompactMap()
    {
        var map = new NativeFieldMap<int> { ["field"] = 5 };
        map.Compact(new NativeFieldLayouts());

        Assert.Throws<ArgumentNullException>("key", () => map[null!]);
        Assert.Throws<ArgumentNullException>("key", () => map[null!] = 1);
        Assert.Throws<ArgumentNullException>("key", () => map.TryGetValue(null!, out _));
        Assert.Throws<ArgumentNullException>("key", () => map.ContainsKey(null!));
        Assert.Throws<ArgumentNullException>("key", () => map.Add(null!, 1));
        Assert.Throws<ArgumentNullException>("key", () => map.Remove(null!));
        Assert.True(map.IsCompact);
        Assert.Equal(5, map["field"]);
    }

    /// <summary>A layout finds the slot of each of its keys and of none other, also when its keys differ only in the middle,
    /// where the table does not hash them, when one key is empty, and when it holds as many keys as a layout can.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(NativeFieldLayouts.MaxKeys)]
    public void ALayout_FindsTheSlotOfEachOfItsKeys_AndOfNoOtherKey(int count)
    {
        for (int seed = 0; seed < 20; seed++)
        {
            var random = new Random(seed);
            var keys = new List<string>();
            while (keys.Count < count)
            {
                string key = random.Next(4) switch
                {
                    0 => "",
                    // the same six characters at each end
                    1 => $"1794:m{random.Next(1000)}m_symbolId",
                    2 => $"{random.Next(5000)}:m_arrRefs@{random.Next(40)}:id",
                    _ => $"k{random.Next(400)}",
                };
                if (!keys.Contains(key)) keys.Add(key);
            }
            var fields = new Dictionary<string, int>();
            foreach (string key in keys) fields.Add(key, fields.Count);
            var (layout, values) = new NativeFieldLayouts().Of(fields);

            Assert.Equal(keys, layout.Keys);
            for (int index = 0; index < count; index++)
            {
                // a new string object with the text of the key
                Assert.True(layout.TryGetSlot(new string(keys[index].AsSpan()), out int slot));
                Assert.Equal(index, slot);
                Assert.Equal(index, values[slot]);
            }
            foreach (string absent in new[] { "1794:mXm_symbolId", "k-1", "k", " ", "2:m_arrRefs@0:i" })
                if (!keys.Contains(absent)) Assert.False(layout.TryGetSlot(absent, out _));
        }
    }
}
