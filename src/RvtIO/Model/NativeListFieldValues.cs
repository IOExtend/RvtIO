using System.Collections;
using System.Collections.Frozen;
using RvtIO.Parsing;

namespace RvtIO.Model;

/// <summary>The values of the schema fields the parameter-list rules read (<see cref="TfBlockDeserializer.ListFactFieldKeys"/>),
/// keyed Declaring:Name and listed in the order of those keys. An element holds them as one array of numbers, which the collector
/// does not look into, instead of a dictionary of its own: a large model has very many such elements.</summary>
internal readonly struct NativeListFieldValues : IReadOnlyDictionary<string, int>
{
    private static readonly FrozenDictionary<string, int> Ordinals = TfBlockDeserializer.ListFactFieldKeys
        .Select((key, index) => (key, index)).ToFrozenDictionary(pair => pair.key, pair => pair.index, StringComparer.Ordinal);

    // The ordinal of a key in the high half and its value in the low half, by ordinal, each ordinal once.
    private readonly long[]? pairs;

    private NativeListFieldValues(long[] pairs) => this.pairs = pairs;

    /// <summary>The values of <paramref name="fields"/>, each keyed by one of the list and given once; listed in the order of the
    /// list, not of <paramref name="fields"/>.</summary>
    internal NativeListFieldValues(IEnumerable<KeyValuePair<string, int>> fields)
    {
        var packed = new List<long>();
        foreach (var (key, value) in fields)
        {
            if (!Ordinals.TryGetValue(key, out int ordinal))
                throw new ArgumentException($"{key} is not a field that the parameter-list rules read.", nameof(fields));
            packed.Add(((long)ordinal << 32) | (uint)value);
        }
        packed.Sort();
        for (int index = 1; index < packed.Count; index++)
            if (packed[index] >> 32 == packed[index - 1] >> 32)
                throw new ArgumentException($"{KeyOf(packed[index])} is given twice.", nameof(fields));
        pairs = [.. packed];
    }

    /// <summary>The position of <paramref name="key"/> in <see cref="TfBlockDeserializer.ListFactFieldKeys"/>, when it is there.</summary>
    internal static bool TryGetOrdinal(string key, out int ordinal) => Ordinals.TryGetValue(key, out ordinal);

    /// <summary>The values an element holds as <see cref="Stored"/>.</summary>
    internal static NativeListFieldValues FromStored(long[] stored) => new(stored);

    /// <summary>The array an element holds for these values.</summary>
    internal long[] Stored => pairs ?? [];

    /// <summary>These values with those of <paramref name="fields"/> in place of the ones of the same keys.</summary>
    internal NativeListFieldValues With(IEnumerable<KeyValuePair<string, int>> fields)
    {
        var given = new NativeListFieldValues(fields);
        return new(this.Where(pair => !given.ContainsKey(pair.Key)).Concat(given));
    }

    public int Count => Stored.Length;

    public int this[string key] => TryGetValue(key, out int value) ? value : throw new KeyNotFoundException(key);

    public IEnumerable<string> Keys => Stored.Select(KeyOf);

    public IEnumerable<int> Values => Stored.Select(pair => (int)pair);

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    /// <summary>The value of <paramref name="key"/>, or 0 when these values do not hold it.</summary>
    public int GetValueOrDefault(string key) => TryGetValue(key, out int value) ? value : 0;

    public bool TryGetValue(string key, out int value)
    {
        long[] items = Stored;
        if (Ordinals.TryGetValue(key, out int ordinal))
            for (int low = 0, high = items.Length - 1; low <= high;)
            {
                int middle = low + (high - low) / 2;
                int at = (int)(items[middle] >> 32);
                if (at == ordinal)
                {
                    value = (int)items[middle];
                    return true;
                }
                if (at < ordinal) low = middle + 1;
                else high = middle - 1;
            }
        value = 0;
        return false;
    }

    public IEnumerator<KeyValuePair<string, int>> GetEnumerator()
    {
        foreach (long pair in Stored) yield return new(KeyOf(pair), (int)pair);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static string KeyOf(long pair) => TfBlockDeserializer.ListFactFieldKeys[(int)(pair >> 32)];
}
