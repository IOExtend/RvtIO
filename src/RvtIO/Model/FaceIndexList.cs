using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace RvtIO.Model;

/// <summary>The indices of the faces of a solid in <see cref="GeometryData.Faces"/>. It is read and changed as a list of numbers.
/// Nearly every solid holds a run of the faces of its own block (start, start + 1, and so on), and a run is kept as its first
/// number and its length instead of a list: a model has very many solids, and a list took an array of its own for each. A change
/// that a run cannot take (anything but adding the next number or removing the last one) makes the list the object holds.
/// Reading never changes the object, so a list that is no longer changed can be read by any number of threads.</summary>
public sealed class FaceIndexList : IList<int>, IReadOnlyList<int>
{
    // While _list is null the indices are _start, _start + 1, ... _start + _count - 1.
    private int _start;
    private int _count;
    private List<int>? _list;

    /// <summary>An empty list.</summary>
    public FaceIndexList()
    {
    }

    /// <summary>A list of <paramref name="indices"/>, in their order.</summary>
    public FaceIndexList(IEnumerable<int> indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        AddRange(indices);
    }

    /// <summary>The list that is <paramref name="list"/> itself: a change of either shows in the other, as the list of a solid did
    /// when it was a <see cref="List{T}"/>.</summary>
    public static FaceIndexList FromList(List<int> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new FaceIndexList { _list = list };
    }

    /// <summary>The list that is <paramref name="list"/> itself (see <see cref="FromList"/>); null is null, as it was for a
    /// <see cref="List{T}"/>.</summary>
    [return: NotNullIfNotNull(nameof(list))]
    public static implicit operator FaceIndexList?(List<int>? list) => list == null ? null : FromList(list);

    /// <summary>The run <paramref name="start"/>, <paramref name="start"/> + 1, ... of <paramref name="count"/> numbers.</summary>
    internal static FaceIndexList Run(int start, int count) => new() { _start = start, _count = count };

    /// <summary>The numbers of <paramref name="indices"/> as a run when they are one, otherwise as <paramref name="indices"/> itself with
    /// no spare room. The caller gives the list up.</summary>
    internal static FaceIndexList Compact(List<int> indices)
    {
        int count = indices.Count;
        if (count == 0) return new();
        int first = indices[0];
        for (int at = 1; at < count; at++)
        {
            if ((long)first + at == indices[at]) continue;
            indices.Capacity = count;
            return new FaceIndexList { _list = indices };
        }
        return Run(first, count);
    }

    /// <summary>Whether the numbers are held as a run, not as a list.</summary>
    internal bool IsRun => _list == null;

    /// <inheritdoc cref="List{T}.Count"/>
    public int Count => _list?.Count ?? _count;

    bool ICollection<int>.IsReadOnly => false;

    /// <inheritdoc cref="List{T}.this[int]"/>
    public int this[int index]
    {
        get
        {
            if (_list != null) return _list[index];
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _start + index;
        }
        set
        {
            if (_list == null && (uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            Own()[index] = value;
        }
    }

    /// <inheritdoc cref="List{T}.Add"/>
    public void Add(int item)
    {
        if (_list != null) _list.Add(item);
        else if (_count == 0)
        {
            _start = item;
            _count = 1;
        }
        else if ((long)_start + _count == item) _count++;
        else Own().Add(item);
    }

    /// <inheritdoc cref="List{T}.AddRange"/>
    public void AddRange(IEnumerable<int> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        // The numbers of this list (or of the list it holds) are taken before the first one is added, as a List<int> does.
        if (ReferenceEquals(collection, this) || (_list != null && ReferenceEquals(collection, _list))) collection = [.. collection];
        foreach (int item in collection) Add(item);
    }

    /// <summary>Adds <paramref name="delta"/> to every number. A run stays a run.</summary>
    internal void Offset(int delta)
    {
        if (_list == null)
        {
            if (_count > 0) _start += delta;
            return;
        }
        for (int at = 0; at < _list.Count; at++) _list[at] += delta;
    }

    /// <inheritdoc cref="List{T}.Clear"/>
    public void Clear()
    {
        if (_list != null) _list.Clear();
        else _count = 0;
    }

    /// <inheritdoc cref="List{T}.Contains"/>
    public bool Contains(int item) => IndexOf(item) >= 0;

    /// <inheritdoc cref="List{T}.IndexOf(T)"/>
    public int IndexOf(int item)
    {
        if (_list != null) return _list.IndexOf(item);
        long at = (long)item - _start;
        return at >= 0 && at < _count ? (int)at : -1;
    }

    /// <inheritdoc cref="List{T}.Insert"/>
    public void Insert(int index, int item)
    {
        if (_list == null && (uint)index > (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        if (_list == null && index == _count) Add(item);
        else Own().Insert(index, item);
    }

    /// <inheritdoc cref="List{T}.Remove"/>
    public bool Remove(int item)
    {
        if (_list != null) return _list.Remove(item);
        int at = IndexOf(item);
        if (at < 0) return false;
        RemoveAt(at);
        return true;
    }

    /// <inheritdoc cref="List{T}.RemoveAt"/>
    public void RemoveAt(int index)
    {
        if (_list == null)
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            if (index == _count - 1)
            {
                _count--;
                return;
            }
        }
        Own().RemoveAt(index);
    }

    /// <summary>Reverses the order of the numbers in place, as <see cref="List{T}.Reverse()"/> does; the LINQ <c>Reverse</c> of a list
    /// that is not one of ours would give a new sequence and leave this one as it is.</summary>
    public void Reverse()
    {
        if (_list != null) _list.Reverse();
        else if (_count > 1) Own().Reverse();
    }

    /// <inheritdoc cref="List{T}.CopyTo(T[], int)"/>
    public void CopyTo(int[] array, int arrayIndex)
    {
        if (_list != null)
        {
            _list.CopyTo(array, arrayIndex);
            return;
        }
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < _count) throw new ArgumentException("The array is too small for the indices.", nameof(array));
        for (int at = 0; at < _count; at++) array[arrayIndex + at] = _start + at;
    }

    /// <summary>The list this object holds: the run is made a list first.</summary>
    private List<int> Own()
    {
        if (_list != null) return _list;
        var list = new List<int>(_count);
        for (int at = 0; at < _count; at++) list.Add(_start + at);
        _list = list;
        _start = 0;
        _count = 0;
        return list;
    }

    /// <summary>Enumerates the numbers; a change of a list that this object holds while it is enumerated is an error, as it is for a
    /// <see cref="List{T}"/>.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<int> IEnumerable<int>.GetEnumerator() => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    /// <summary>Enumerator of a <see cref="FaceIndexList"/>.</summary>
    public struct Enumerator : IEnumerator<int>
    {
        private List<int>.Enumerator _inner;
        private readonly bool _isList;
        private int _next;
        private int _remaining;
        private int _current;

        internal Enumerator(FaceIndexList owner)
        {
            if (owner._list is { } list)
            {
                _isList = true;
                _inner = list.GetEnumerator();
                _next = _remaining = _current = 0;
            }
            else
            {
                _isList = false;
                _inner = default;
                _next = owner._start;
                _remaining = owner._count;
                _current = 0;
            }
        }

        /// <inheritdoc/>
        public readonly int Current => _isList ? _inner.Current : _current;

        readonly object IEnumerator.Current => Current;

        /// <inheritdoc/>
        public bool MoveNext()
        {
            if (_isList) return _inner.MoveNext();
            if (_remaining == 0) return false;
            _current = _next++;
            _remaining--;
            return true;
        }

        void IEnumerator.Reset() => throw new NotSupportedException();

        /// <inheritdoc/>
        public void Dispose()
        {
        }
    }
}
