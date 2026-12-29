using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RvtIO.Parsing;

/// <summary>The named fields of one parsed record. While the record is read it is a dictionary. Once the record is stored
/// (<see cref="Compact"/>) it holds an array of values and a layout - the keys, in the order the dictionary enumerated them -
/// that every record with the same sequence of keys shares: on a large model a dictionary of its own for each record is the
/// largest single consumer of the heap from the parse of the records to the end of the build of the elements. In either form
/// it answers as the dictionary would, its order of enumeration included: a key added or removed after it was made compact
/// turns it back into that dictionary first. Like a dictionary, it may be read from many threads while none writes.
/// <see cref="Keys"/> and <see cref="Values"/> are for reading: of a compact map they are the arrays themselves.</summary>
internal sealed class NativeFieldMap<TValue> : IReadOnlyDictionary<string, TValue>
{
    private Dictionary<string, TValue>? _dictionary = new();
    private NativeFieldLayout? _layout;
    private TValue[]? _values;
    // The slots that removals freed and no later key has taken. A dictionary gives such a slot to the next key it is given,
    // which a list of keys that only grows would put last: while there is one, the map stays a dictionary.
    private int _freed;

    public int Count => _dictionary?.Count ?? _layout!.Keys.Length;

    /// <summary>Whether the map holds a shared layout and an array of values instead of a dictionary.</summary>
    internal bool IsCompact => _dictionary == null;

    // Scratch holds the values of a compact map in layout order. The layout itself is shared.
    internal NativeFieldLayout? Layout => _layout;
    internal ReadOnlySpan<TValue> CompactValues => _values;

    internal void Restore(NativeFieldLayout layout, ReadOnlySpan<TValue> values)
    {
        if (values.Length != layout.Keys.Length)
            throw new InvalidDataException("The archived field count does not match the layout.");
        _values = values.ToArray();
        _layout = layout;
        _dictionary = null;
        _freed = 0;
    }

    public TValue this[string key]
    {
        get
        {
            if (_dictionary is { } dictionary) return dictionary[key];
            return _layout!.TryGetSlot(key, out int slot) ? _values![slot]
                : throw new KeyNotFoundException($"The given key '{key}' was not present in the dictionary.");
        }
        set
        {
            if (_dictionary == null)
            {
                if (_layout!.TryGetSlot(key, out int slot))
                {
                    _values![slot] = value;
                    return;
                }
                Expand();
            }
            int before = _dictionary!.Count;
            _dictionary[key] = value;
            if (_freed > 0 && _dictionary.Count != before) _freed--;
        }
    }

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_dictionary is { } dictionary) return dictionary.TryGetValue(key, out value);
        if (_layout!.TryGetSlot(key, out int slot))
        {
            value = _values![slot];
            return true;
        }
        value = default;
        return false;
    }

    public TValue? GetValueOrDefault(string key) => TryGetValue(key, out var value) ? value : default;

    public TValue GetValueOrDefault(string key, TValue defaultValue) => TryGetValue(key, out var value) ? value : defaultValue;

    public bool ContainsKey(string key) => _dictionary?.ContainsKey(key) ?? _layout!.TryGetSlot(key, out _);

    public void Add(string key, TValue value)
    {
        if (_dictionary == null)
        {
            if (_layout!.TryGetSlot(key, out _)) throw new ArgumentException($"An item with the same key has already been added. Key: {key}");
            Expand();
        }
        _dictionary!.Add(key, value);
        if (_freed > 0) _freed--;
    }

    public bool Remove(string key) => Remove(key, out _);

    public bool Remove(string key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_dictionary == null)
        {
            if (!_layout!.TryGetSlot(key, out _))
            {
                value = default;
                return false;
            }
            Expand();
        }
        if (!_dictionary!.Remove(key, out value)) return false;
        _freed++;
        return true;
    }

    public void Clear()
    {
        if (_dictionary == null) Expand();
        // An emptied dictionary fills its slots from the first again.
        _dictionary!.Clear();
        _freed = 0;
    }

    public void EnsureCapacity(int capacity) => _dictionary?.EnsureCapacity(capacity);

    public IEnumerable<string> Keys => _dictionary != null ? _dictionary.Keys : _layout!.Keys;

    public IEnumerable<TValue> Values => _dictionary != null ? _dictionary.Values : _values!;

    /// <summary>The record is stored: the map gives up its dictionary for a layout shared with the records of the same keys.
    /// Not while a removal has left a slot free (see <see cref="_freed"/>), and not above <see cref="NativeFieldLayouts.MaxKeys"/>.</summary>
    internal void Compact(NativeFieldLayouts layouts)
    {
        if (_dictionary is not { } dictionary || _freed > 0 || dictionary.Count > NativeFieldLayouts.MaxKeys) return;
        var (layout, values) = layouts.Of(dictionary);
        _values = values;
        _layout = layout;
        _dictionary = null;
    }

    // A dictionary filled in the order of the layout has no free slot: it enumerates in that order and puts the next key last,
    // as the dictionary that was made compact did.
    private void Expand()
    {
        var keys = _layout!.Keys;
        var dictionary = new Dictionary<string, TValue>(keys.Length + 1);
        for (int index = 0; index < keys.Length; index++) dictionary.Add(keys[index], _values![index]);
        _dictionary = dictionary;
        _layout = null;
        _values = null;
    }

    public Enumerator GetEnumerator() => new(this);
    IEnumerator<KeyValuePair<string, TValue>> IEnumerable<KeyValuePair<string, TValue>>.GetEnumerator() => GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<KeyValuePair<string, TValue>>
    {
        private Dictionary<string, TValue>.Enumerator _dictionary;
        private readonly string[]? _keys;
        private readonly TValue[]? _values;
        private int _index;

        internal Enumerator(NativeFieldMap<TValue> map)
        {
            if (map._dictionary is { } dictionary) _dictionary = dictionary.GetEnumerator();
            else
            {
                _keys = map._layout!.Keys;
                _values = map._values;
            }
            _index = -1;
        }

        public bool MoveNext() => _keys == null ? _dictionary.MoveNext() : ++_index < _keys.Length;
        public KeyValuePair<string, TValue> Current => _keys == null ? _dictionary.Current : new(_keys[_index], _values![_index]);
        object IEnumerator.Current => Current;
        public void Reset() => throw new NotSupportedException();
        public readonly void Dispose() { }
    }
}

/// <summary>The keys of the records that share them, in the order the dictionary of each enumerated them, and the slot of
/// each key in the array of values of a record. Filled when it is made and only read afterwards.</summary>
/// <remarks>The slot of a key is found in a table of its own instead of a <see cref="Dictionary{TKey, TValue}"/> of strings:
/// the elements are built from these lookups, and in the browser runtime the shared code of a dictionary of strings calls
/// its comparer indirectly for every lookup and hashes the whole key. The table hashes the length of a key, its first eight
/// characters and its last four, read eight bytes at a time: the keys of a record differ there, by the number of a class in
/// front and by the name of a member at the back. On the keys of the test models a key is found at its own place or the next
/// in nearly every case.</remarks>
internal sealed class NativeFieldLayout
{
    internal static readonly NativeFieldLayout Empty = new([]);

    internal readonly string[] Keys;

    // Each occupied cell holds the field slot plus one. Leave at least three quarters
    // of the cells empty so that probing for absent fields usually stops early.
    private readonly int[] _table;
    private readonly int _shift;

    internal NativeFieldLayout(string[] keys)
    {
        Keys = keys;
        int capacity = checked((int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, keys.Length) * 4));
        _table = new int[capacity];
        _shift = 64 - BitOperations.Log2((uint)capacity);
        int mask = _table.Length - 1;
        for (int index = 0; index < keys.Length; index++)
        {
            int place = Place(keys[index]);
            while (_table[place] != 0)
            {
                // Worker replies supply keys directly, without first building a dictionary.
                if (string.Equals(keys[_table[place] - 1], keys[index]))
                    throw new ArgumentException($"An item with the same key has already been added. Key: {keys[index]}");
                place = (place + 1) & mask;
            }
            _table[place] = index + 1;
        }
    }

    internal bool TryGetSlot(string key, out int slot)
    {
        var table = _table;
        int mask = table.Length - 1;
        for (int place = Place(key); ; place = (place + 1) & mask)
        {
            int taken = table[place];
            if (taken == 0)
            {
                slot = -1;
                return false;
            }
            if (string.Equals(Keys[taken - 1], key))
            {
                slot = taken - 1;
                return true;
            }
        }
    }

    // The class prefix and field suffix narrow the search. Only a full ordinal
    // comparison decides equality, including for keys that differ in the middle.
    private int Place(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        const ulong Mix = 0x9E3779B97F4A7C15;
        int length = key.Length;
        ulong hash = (ulong)length * Mix;
        ref char first = ref MemoryMarshal.GetReference(key.AsSpan());
        if (length >= 8)
        {
            hash = (hash ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<char, byte>(ref first))) * Mix;
            hash = (hash ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref first, 4)))) * Mix;
            hash = (hash ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref first, length - 4)))) * Mix;
        }
        else
        {
            for (int index = 0; index < length; index++) hash = (hash ^ Unsafe.Add(ref first, index)) * Mix;
        }
        return (int)(hash >> _shift);
    }
}

/// <summary>The layouts of the records of one read: one for each sequence of keys. The records are parsed side by side, so
/// a layout is looked up and added from many threads.</summary>
internal sealed class NativeFieldLayouts
{
    /// <summary>A record of more keys keeps its dictionary. Such a record holds a list of items, each under keys that carry
    /// the number of the item: its sequence of keys is rarely that of another record, and a layout of its own takes more
    /// than the dictionary it would replace.</summary>
    internal const int MaxKeys = 256;

    private readonly ConcurrentDictionary<KeySequence, NativeFieldLayout> _layouts = new();
    [ThreadStatic] private static string[]? t_keys;

    /// <summary>The number of layouts made so far.</summary>
    internal int Count => _layouts.Count;

    /// <summary>The layout of the keys of <paramref name="fields"/> in its order of enumeration, and its values in that order.</summary>
    internal (NativeFieldLayout Layout, TValue[] Values) Of<TValue>(Dictionary<string, TValue> fields)
    {
        int count = fields.Count;
        if (count == 0) return (NativeFieldLayout.Empty, []);
        // The keys are compared in a buffer of the thread: an array of their own is made only for a sequence that is new.
        var keys = t_keys ??= new string[MaxKeys];
        if (keys.Length < count) keys = new string[count];
        var values = new TValue[count];
        int index = 0;
        foreach (var (key, value) in fields)
        {
            keys[index] = key;
            values[index++] = value;
        }
        return (LayoutOf(keys, count), values);
    }

    internal NativeFieldLayout LayoutOf(string[] keys, int count)
    {
        if (count == 0) return NativeFieldLayout.Empty;
        if (!_layouts.TryGetValue(new KeySequence(keys, count), out var layout))
        {
            var own = keys.AsSpan(0, count).ToArray();
            layout = _layouts.GetOrAdd(new KeySequence(own, count), static (_, own) => new NativeFieldLayout(own), own);
        }
        return layout;
    }

    private readonly struct KeySequence : IEquatable<KeySequence>
    {
        private readonly string[] _keys;
        private readonly int _count;
        private readonly int _hash;

        internal KeySequence(string[] keys, int count)
        {
            _keys = keys;
            _count = count;
            var hash = new HashCode();
            for (int index = 0; index < count; index++) hash.Add(keys[index]);
            _hash = hash.ToHashCode();
        }

        public bool Equals(KeySequence other)
        {
            if (_count != other._count || _hash != other._hash) return false;
            for (int index = 0; index < _count; index++)
                if (!string.Equals(_keys[index], other._keys[index])) return false;
            return true;
        }

        public override bool Equals(object? other) => other is KeySequence sequence && Equals(sequence);
        public override int GetHashCode() => _hash;
    }
}
