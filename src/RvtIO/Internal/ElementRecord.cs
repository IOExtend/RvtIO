using System.Runtime.InteropServices;
using RvtIO.Parsing;

namespace RvtIO.Internal;

internal readonly record struct BipEntry(int BipId, string? BipName, int FieldType, int? Value);

internal record ElementRecord
{
    private ReadOnlyMemory<byte> _body;
    private PartitionChunks.Block? _storedBody;
    private ParsedFields? _fields;
    private ElementRecordFieldStore? _fieldStore;
    private ElementRecordFieldStore.Slice _storedFields;
    private int? _deferredR25Base;

    internal sealed class ParsedFields
    {
        internal List<uint> References = new();
        internal List<BipEntry> BipParams = new();
        internal HashSet<int> WritableParamIds = new();
        internal List<int> EntryValues = new();

        internal void Clear()
        {
            References.Clear();
            BipParams.Clear();
            WritableParamIds.Clear();
            EntryValues.Clear();
        }
    }

    // R25 bodies supply references only. Inspecting other fields must not fetch the body.
    private ParsedFields? Fields => _deferredR25Base.HasValue ? null : _fieldStore?.Read(_storedFields) ?? _fields;

    internal void DeferR25References(ElementRecordFieldStore store, int elemBasePos)
    {
        _fieldStore = store;
        _deferredR25Base = elemBasePos;
    }

    internal ParsedFields EditFields(ParsedFields? buffer = null) => _fieldStore == null
        ? _fields ??= buffer ?? new()
        : throw new InvalidOperationException("Archived record fields are read-only.");

    internal void ArchiveFields(ElementRecordFieldStore store)
    {
        if (_fields == null) return;
        _storedFields = store.Add(_fields);
        _fieldStore = store;
        _fields = null;
    }

    public uint ElemId { get; set; }
    public ReadOnlyMemory<byte> Body
    {
        get => _storedBody is { } stored ? stored.Read().Data : _body;
        set { _body = value; _storedBody = null; }
    }

    internal void RetainBodyInScratch(PartitionChunks.Block stored)
    {
        _storedBody = stored;
        _body = default;
    }
    // Element construction also needs the parameters. Decode the slice once, without
    // fetching its entire page again for the graph-only reference scan below.
    internal ReadOnlySpan<uint> FieldReferenceIds => _deferredR25Base.HasValue
        ? ReferenceIds : CollectionsMarshal.AsSpan(Fields?.References);

    internal ReadOnlySpan<uint> ReferenceIds => _deferredR25Base is int pos
        ? CollectionsMarshal.AsSpan(_fieldStore!.ReadR25References(this, pos))
        : _fieldStore != null ? _fieldStore.ReadReferenceIds(_storedFields)
        : CollectionsMarshal.AsSpan(_fields?.References);

    internal void VisitProjectReferences(Action<long> visit)
    {
        if (_deferredR25Base == null && _fieldStore != null && _storedFields.Page.Chunk != null)
        {
            _fieldStore.VisitProjectReferences(_storedFields, visit);
            return;
        }

        foreach (uint reference in ReferenceIds) visit(reference);
        if (Fields is { } fields)
            foreach (var entry in fields.BipParams) visit(entry.Value ?? 0);
    }

    public IReadOnlyList<uint> References
    {
        get => _deferredR25Base is int pos ? _fieldStore!.ReadR25References(this, pos)
            : Fields?.References ?? (IReadOnlyList<uint>)Array.Empty<uint>();
        init => EditFields().References = value.ToList();
    }
    public IReadOnlyList<BipEntry> BipParams
    {
        get => Fields?.BipParams ?? (IReadOnlyList<BipEntry>)Array.Empty<BipEntry>();
        init => EditFields().BipParams = value.ToList();
    }
    public double[]? Geometry { get; set; }
    public int? CategoryId { get; set; }
    public ushort Subclass { get; set; }
    internal bool IsWritable(int parameterId) => Fields?.WritableParamIds.Contains(parameterId) == true;

    /// <summary>All schema entry values (int32) in order. Index = field position in class hierarchy.</summary>
    public IReadOnlyList<int> EntryValues => Fields?.EntryValues ?? (IReadOnlyList<int>)Array.Empty<int>();
}

internal record BaseElementFields
{
    public int AssocLevelId { get; set; } = -1;
    public int FamId { get; set; } = -1;
    public int CreatedPhaseId { get; set; } = -1;
    public int DemolishedPhaseId { get; set; } = -1;
    public int BaseDesignOptionId { get; set; } = -1;
}
