using System.Collections;
using System.Numerics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RvtIO.Internal;

/// <summary>A hash map for keys that compare themselves, such as ids, for the lookups that run once per record or per vertex.</summary>
/// <remarks>
/// <para>The library's dictionary asks <c>EqualityComparer&lt;TKey&gt;.Default</c> for every hash and every comparison. A JIT
/// turns those into direct calls. The browser runtime, compiled ahead of time, shares one compiled dictionary between value
/// types and makes both an indirect call, so a lookup there costs about three times what it costs natively. This map calls
/// <see cref="IEquatable{T}.Equals(T)"/> and <see cref="object.GetHashCode"/> of the key itself, which that runtime compiles as
/// direct calls.</para>
/// <para>Entries are kept, removed and reused as the library's dictionary keeps them, so enumeration visits the same keys in the
/// same order as a <see cref="Dictionary{TKey, TValue}"/> given the same calls.</para>
/// </remarks>
internal sealed class FastMap<TKey, TValue> : IReadOnlyDictionary<TKey, TValue> where TKey : IEquatable<TKey>
{
    private const int StartOfFreeList = -3;

    private int[] _buckets;
    private Entry[] _entries;
    private int _shift;
    private int _count;
    private int _freeList = -1;
    private int _freeCount;

    private struct Entry
    {
        public TKey Key;
        public TValue Value;
        // the index of the next entry of the chain; on a removed entry, the encoded next free entry, below -1
        public int Next;
    }

    public FastMap() : this(0) { }

    public FastMap(int capacity)
    {
        int size = 4;
        while (size < capacity && size < (1 << 30)) size <<= 1;
        _buckets = new int[size];
        _entries = new Entry[size];
        _shift = 32 - BitOperations.Log2((uint)size);
    }

    /// <summary>A map of the entries of <paramref name="source"/>, in its order.</summary>
    public FastMap(IReadOnlyCollection<KeyValuePair<TKey, TValue>> source) : this(source.Count)
    {
        foreach (var (key, value) in source) Add(key, value);
    }

    /// <summary>A copy of <paramref name="source"/>, in its order; it walks the struct enumerator, since the interface one is an iterator
    /// that the browser build runs in its interpreter for value types.</summary>
    public FastMap(FastMap<TKey, TValue> source) : this(source.Count)
    {
        foreach (var (key, value) in source) Add(key, value);
    }

    public int Count => _count - _freeCount;

    public TValue this[TKey key]
    {
        get
        {
            int i = FindIndex(key);
            if (i < 0) throw new KeyNotFoundException($"The key '{key}' was not present in the map.");
            return _entries[i].Value;
        }
        set => GetValueRefOrAddDefault(key, out _) = value;
    }

    public KeyCollection Keys => new(this);

    public ValueCollection Values => new(this);

    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys => Keys;

    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values => Values;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Bucket(TKey key) => (int)(((uint)key.GetHashCode() * 0x9E3779B9u) >> _shift);

    private int FindIndex(TKey key)
    {
        Entry[] entries = _entries;
        int i = _buckets[Bucket(key)] - 1;
        while ((uint)i < (uint)entries.Length)
        {
            ref Entry entry = ref entries[i];
            if (entry.Key.Equals(key)) return i;
            i = entry.Next;
        }
        return -1;
    }

    public bool ContainsKey(TKey key) => FindIndex(key) >= 0;

    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        int i = FindIndex(key);
        if (i >= 0)
        {
            value = _entries[i].Value;
            return true;
        }
        value = default;
        return false;
    }

    public TValue? GetValueOrDefault(TKey key, TValue? defaultValue = default)
    {
        int i = FindIndex(key);
        return i >= 0 ? _entries[i].Value : defaultValue;
    }

    /// <summary>A reference to the value of <paramref name="key"/>, or <see cref="Unsafe.NullRef{T}"/> when the key is absent.</summary>
    public ref TValue GetValueRefOrNullRef(TKey key)
    {
        int i = FindIndex(key);
        if (i < 0) return ref Unsafe.NullRef<TValue>();
        return ref _entries[i].Value;
    }

    /// <summary>A reference to the value of <paramref name="key"/>, added with the default value when the key is absent.</summary>
    /// <remarks>The reference is good until the next key is added.</remarks>
    public ref TValue GetValueRefOrAddDefault(TKey key, out bool exists)
    {
        int bucket = Bucket(key);
        Entry[] entries = _entries;
        int i = _buckets[bucket] - 1;
        while ((uint)i < (uint)entries.Length)
        {
            ref Entry entry = ref entries[i];
            if (entry.Key.Equals(key))
            {
                exists = true;
                return ref entry.Value;
            }
            i = entry.Next;
        }

        int index;
        if (_freeCount > 0)
        {
            index = _freeList;
            _freeList = StartOfFreeList - entries[index].Next;
            _freeCount--;
        }
        else
        {
            if (_count == entries.Length)
            {
                Grow();
                entries = _entries;
                bucket = Bucket(key);
            }
            index = _count++;
        }

        ref Entry added = ref entries[index];
        added.Key = key;
        added.Value = default!;
        added.Next = _buckets[bucket] - 1;
        _buckets[bucket] = index + 1;
        exists = false;
        return ref added.Value;
    }

    public bool TryAdd(TKey key, TValue value)
    {
        ref TValue slot = ref GetValueRefOrAddDefault(key, out bool exists);
        if (exists) return false;
        slot = value;
        return true;
    }

    public void Add(TKey key, TValue value)
    {
        if (!TryAdd(key, value)) throw new ArgumentException($"An item with the same key has already been added. Key: {key}", nameof(key));
    }

    public bool Remove(TKey key) => Remove(key, out _);

    public bool Remove(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        int bucket = Bucket(key);
        Entry[] entries = _entries;
        int last = -1;
        int i = _buckets[bucket] - 1;
        while (i >= 0)
        {
            ref Entry entry = ref entries[i];
            if (entry.Key.Equals(key))
            {
                if (last < 0) _buckets[bucket] = entry.Next + 1;
                else entries[last].Next = entry.Next;
                value = entry.Value;
                entry.Next = StartOfFreeList - _freeList;
                if (RuntimeHelpers.IsReferenceOrContainsReferences<TKey>()) entry.Key = default!;
                if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>()) entry.Value = default!;
                _freeList = i;
                _freeCount++;
                return true;
            }
            last = i;
            i = entry.Next;
        }
        value = default;
        return false;
    }

    public void Clear()
    {
        if (_count == 0) return;
        Array.Clear(_buckets);
        Array.Clear(_entries, 0, _count);
        _count = 0;
        _freeList = -1;
        _freeCount = 0;
    }

    /// <summary>Drops the room of removed entries and keeps the others in their order: a key added later goes behind them.</summary>
    /// <remarks>The library's dictionary does this only when it would then be smaller; otherwise it keeps the room, and a key
    /// added later takes the place of a removed one. The maps of the read are trimmed once their last key is in.</remarks>
    public void TrimExcess()
    {
        int count = Count;
        int size = 4;
        while (size < count) size <<= 1;
        var entries = new Entry[size];
        int kept = 0;
        for (int i = 0; i < _count; i++)
            if (_entries[i].Next >= -1) entries[kept++] = _entries[i];
        _buckets = new int[size];
        _entries = entries;
        _shift = 32 - BitOperations.Log2((uint)size);
        _count = kept;
        _freeList = -1;
        _freeCount = 0;
        Rehash();
    }

    private void Grow()
    {
        int size = _entries.Length * 2;
        if (size < 0) throw new OutOfMemoryException();
        var entries = new Entry[size];
        Array.Copy(_entries, entries, _count);
        _buckets = new int[size];
        _entries = entries;
        _shift = 32 - BitOperations.Log2((uint)size);
        // a map that grows has no removed entries: a removed entry is reused before the map grows
        Rehash();
    }

    private void Rehash()
    {
        Entry[] entries = _entries;
        for (int i = 0; i < _count; i++)
        {
            int bucket = Bucket(entries[i].Key);
            entries[i].Next = _buckets[bucket] - 1;
            _buckets[bucket] = i + 1;
        }
    }

    /// <remarks>The enumerators are plain structs, not <see cref="IDisposable"/>: a <c>foreach</c> over one then needs no
    /// <c>finally</c>, which would keep the browser runtime from inlining calls in the method that holds the loop.</remarks>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() => Iterate().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => Iterate().GetEnumerator();

    private IEnumerable<KeyValuePair<TKey, TValue>> Iterate()
    {
        var e = new Enumerator(this);
        while (e.MoveNext()) yield return e.Current;
    }

    /// <summary>Visits the entries in the order a dictionary would; an entry is skipped once removed.</summary>
    public struct Enumerator
    {
        private readonly FastMap<TKey, TValue> _map;
        private int _index;
        private KeyValuePair<TKey, TValue> _current;

        internal Enumerator(FastMap<TKey, TValue> map)
        {
            _map = map;
            _index = 0;
            _current = default;
        }

        public bool MoveNext()
        {
            Entry[] entries = _map._entries;
            while ((uint)_index < (uint)_map._count)
            {
                ref Entry entry = ref entries[_index++];
                if (entry.Next >= -1)
                {
                    _current = new KeyValuePair<TKey, TValue>(entry.Key, entry.Value);
                    return true;
                }
            }
            _current = default;
            return false;
        }

        public readonly KeyValuePair<TKey, TValue> Current => _current;
    }

    public readonly struct KeyCollection : IReadOnlyCollection<TKey>
    {
        private readonly FastMap<TKey, TValue> _map;

        internal KeyCollection(FastMap<TKey, TValue> map) => _map = map;

        public int Count => _map.Count;

        public KeyEnumerator GetEnumerator() => new(_map);

        IEnumerator<TKey> IEnumerable<TKey>.GetEnumerator() => Iterate().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => Iterate().GetEnumerator();

        private IEnumerable<TKey> Iterate()
        {
            var e = new KeyEnumerator(_map);
            while (e.MoveNext()) yield return e.Current;
        }
    }

    public struct KeyEnumerator
    {
        private Enumerator _inner;

        internal KeyEnumerator(FastMap<TKey, TValue> map) => _inner = new Enumerator(map);

        public bool MoveNext() => _inner.MoveNext();

        public readonly TKey Current => _inner.Current.Key;
    }

    public readonly struct ValueCollection : IReadOnlyCollection<TValue>
    {
        private readonly FastMap<TKey, TValue> _map;

        internal ValueCollection(FastMap<TKey, TValue> map) => _map = map;

        public int Count => _map.Count;

        public ValueEnumerator GetEnumerator() => new(_map);

        IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => Iterate().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => Iterate().GetEnumerator();

        private IEnumerable<TValue> Iterate()
        {
            var e = new ValueEnumerator(_map);
            while (e.MoveNext()) yield return e.Current;
        }
    }

    public struct ValueEnumerator
    {
        private Enumerator _inner;

        internal ValueEnumerator(FastMap<TKey, TValue> map) => _inner = new Enumerator(map);

        public bool MoveNext() => _inner.MoveNext();

        public readonly TValue Current => _inner.Current.Value;
    }
}
