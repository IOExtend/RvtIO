namespace RvtIO.Parsing;

/// <summary>Document-local keys for the geometry readers whose records use signed 32-bit IDs.</summary>
internal sealed class ElementIdMap
{
    private readonly HashSet<int> _occupied = [];
    private readonly Dictionary<long, int> _keys = [];
    private readonly Dictionary<int, long> _sourceIds = [];
    private int _nextKey = int.MaxValue;

    // Local keys are handed out from int.MaxValue down to here; an identifier up to this one is always its own key. The decoders
    // of several threads ask for keys, and only an identifier above it needs the tables and the lock.
    private const int OwnKeyLimit = int.MaxValue - (1 << 28);

    internal ElementIdMap(IReadOnlyList<ElemTableLayout.Row> rows, IEnumerable<uint>? recoveredKeys = null)
    {
        if (recoveredKeys != null)
            foreach (uint key in recoveredKeys)
                if (key <= int.MaxValue) _occupied.Add((int)key);
        foreach (var row in rows)
            if (row.Id <= int.MaxValue) _occupied.Add((int)row.Id);
        foreach (var row in rows)
            if (row.OwningId is > 0 and <= int.MaxValue) _occupied.Add((int)row.OwningId);
        foreach (var row in rows)
            if (row.Id > int.MaxValue) Key(row.Id);
        foreach (var row in rows)
            if (row.OwningId is < int.MinValue or > int.MaxValue) Key(row.OwningId);
    }

    internal long SourceId(int key)
    {
        if (key <= OwnKeyLimit) return key;
        lock (_keys) return _sourceIds.TryGetValue(key, out long id) ? id : key;
    }

    /// <summary>Whether the element table names an element by <paramref name="key"/>, or the key was given to an identifier.</summary>
    internal bool Names(int key)
    {
        lock (_keys) return _occupied.Contains(key);
    }

    /// <summary>True when some source id was replaced by a document-local key (a 64-bit id beyond int32).</summary>
    internal bool HasMappings
    {
        get { lock (_keys) return _sourceIds.Count > 0; }
    }

    // Preview decoding can encounter references before the primary reader reaches them.
    internal ElementIdMap Copy()
    {
        var copy = new ElementIdMap([]) { _nextKey = _nextKey };
        copy._occupied.UnionWith(_occupied);
        foreach (var (id, key) in _keys) copy._keys.Add(id, key);
        foreach (var (key, id) in _sourceIds) copy._sourceIds.Add(key, id);
        return copy;
    }

    internal IReadOnlyDictionary<int, string>? SourceIdsAsText() => _sourceIds.Count == 0 ? null
        : _sourceIds.ToDictionary(pair => pair.Key, pair => pair.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal bool TryGetKey(long sourceId, out int key)
    {
        if (sourceId is >= int.MinValue and <= OwnKeyLimit)
        {
            key = (int)sourceId;
            return true;
        }
        lock (_keys)
        {
            if (_keys.TryGetValue(sourceId, out key)) return true;
            if (sourceId is < int.MinValue or > int.MaxValue) return false;
            key = (int)sourceId;
            return !_sourceIds.ContainsKey(key);
        }
    }

    internal int Key(long sourceId)
    {
        if (sourceId is >= int.MinValue and <= OwnKeyLimit) return (int)sourceId;
        lock (_keys) return AllocatedKey(sourceId);
    }

    private int AllocatedKey(long sourceId)
    {
        if (_keys.TryGetValue(sourceId, out int key)) return key;
        if (sourceId <= int.MaxValue && sourceId > 0 && !_sourceIds.ContainsKey((int)sourceId))
        {
            _occupied.Add((int)sourceId);
            return (int)sourceId;
        }
        while (_nextKey > OwnKeyLimit && !_occupied.Add(_nextKey)) _nextKey--;
        if (_nextKey <= OwnKeyLimit) throw new InvalidOperationException("The document has exhausted the local element key range.");
        key = _nextKey--;
        _keys.Add(sourceId, key);
        _sourceIds.Add(key, sourceId);
        return key;
    }
}
