using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace RvtIO.Internal;

/// <summary>A hash set for keys that compare themselves, such as ids, for the tests that run once per record or per offset.</summary>
/// <remarks>
/// <para>The set is to <see cref="HashSet{T}"/> what <see cref="FastMap{TKey, TValue}"/> is to the library's dictionary: it calls
/// <see cref="IEquatable{T}.Equals(T)"/> and <see cref="object.GetHashCode"/> of the key itself, which the browser runtime compiles
/// as direct calls, where the library's set goes through <c>EqualityComparer&lt;T&gt;.Default</c> for every one.</para>
/// <para>Keys are kept, removed and reused as the library's set keeps them, so enumeration visits the same keys in the same
/// order as a <see cref="HashSet{T}"/> given the same calls.</para>
/// </remarks>
internal sealed class FastSet<T> : IReadOnlyCollection<T> where T : IEquatable<T>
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
        public T Key;
        // the index of the next entry of the chain; on a removed entry, the encoded next free entry, below -1
        public int Next;
    }

    public FastSet() : this(0) { }

    public FastSet(int capacity)
    {
        int size = 4;
        while (size < capacity && size < (1 << 30)) size <<= 1;
        _buckets = new int[size];
        _entries = new Entry[size];
        _shift = 32 - BitOperations.Log2((uint)size);
    }

    public int Count => _count - _freeCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Bucket(T key) => (int)(((uint)key.GetHashCode() * 0x9E3779B9u) >> _shift);

    public bool Contains(T key)
    {
        Entry[] entries = _entries;
        int i = _buckets[Bucket(key)] - 1;
        while ((uint)i < (uint)entries.Length)
        {
            ref Entry entry = ref entries[i];
            if (entry.Key.Equals(key)) return true;
            i = entry.Next;
        }
        return false;
    }

    /// <summary>Adds <paramref name="key"/>; false when the set already holds it.</summary>
    public bool Add(T key)
    {
        int bucket = Bucket(key);
        Entry[] entries = _entries;
        int i = _buckets[bucket] - 1;
        while ((uint)i < (uint)entries.Length)
        {
            ref Entry entry = ref entries[i];
            if (entry.Key.Equals(key)) return false;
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
        added.Next = _buckets[bucket] - 1;
        _buckets[bucket] = index + 1;
        return true;
    }

    public bool Remove(T key)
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
                entry.Next = StartOfFreeList - _freeList;
                if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) entry.Key = default!;
                _freeList = i;
                _freeCount++;
                return true;
            }
            last = i;
            i = entry.Next;
        }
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

    /// <summary>Whether both sets hold the same keys, in any order.</summary>
    public bool SetEquals(FastSet<T> other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Count != other.Count) return false;
        Entry[] entries = _entries;
        for (int i = 0; i < _count; i++)
            if (entries[i].Next >= -1 && !other.Contains(entries[i].Key)) return false;
        return true;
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
        // a set that grows has no removed entries: a removed entry is reused before the set grows
        for (int i = 0; i < _count; i++)
        {
            int bucket = Bucket(entries[i].Key);
            entries[i].Next = _buckets[bucket] - 1;
            _buckets[bucket] = i + 1;
        }
    }

    /// <remarks>The enumerator is a plain struct, not <see cref="IDisposable"/>: a <c>foreach</c> over it then needs no
    /// <c>finally</c>, which would keep the browser runtime from inlining calls in the method that holds the loop.</remarks>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => Iterate().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => Iterate().GetEnumerator();

    private IEnumerable<T> Iterate()
    {
        var e = new Enumerator(this);
        while (e.MoveNext()) yield return e.Current;
    }

    /// <summary>Visits the keys in the order a hash set would; a key is skipped once removed.</summary>
    public struct Enumerator
    {
        private readonly FastSet<T> _set;
        private int _index;
        private T _current;

        internal Enumerator(FastSet<T> set)
        {
            _set = set;
            _index = 0;
            _current = default!;
        }

        public bool MoveNext()
        {
            Entry[] entries = _set._entries;
            while ((uint)_index < (uint)_set._count)
            {
                ref Entry entry = ref entries[_index++];
                if (entry.Next >= -1)
                {
                    _current = entry.Key;
                    return true;
                }
            }
            _current = default!;
            return false;
        }

        public readonly T Current => _current;
    }
}
