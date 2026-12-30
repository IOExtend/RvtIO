using System.Runtime.InteropServices;
using RvtIO.Parsing;

namespace RvtIO.Internal;

internal readonly record struct BipEntry(int BipId, string? BipName, int FieldType, int? Value);

internal record ElementRecord
{
    // One record is kept for every id of the file, families included, so a field here costs megabytes at the peak of the read.
    private const int NotDeferred = int.MinValue;
    private PartitionChunks.Block _body;
    // The parsed fields themselves, or the ElementRecordFieldStore that holds them.
    private object? _fieldSource;
    private ElementRecordFieldStore.Slice _storedFields;
    private int _deferredR25Base = NotDeferred;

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
    private ParsedFields? Fields => _deferredR25Base != NotDeferred ? null
        : _fieldSource is ElementRecordFieldStore store ? store.Read(_storedFields) : (ParsedFields?)_fieldSource;

    internal void DeferR25References(ElementRecordFieldStore store, int elemBasePos)
    {
        _fieldSource = store;
        _deferredR25Base = elemBasePos;
    }

    internal ParsedFields EditFields(ParsedFields? buffer = null) => (_fieldSource ??= buffer ?? new()) as ParsedFields
        ?? throw new InvalidOperationException("Archived record fields are read-only.");

    internal void ArchiveFields(ElementRecordFieldStore store)
    {
        if (_fieldSource is not ParsedFields fields) return;
        _storedFields = store.Add(fields);
        _fieldSource = store;
    }

    public uint ElemId { get; set; }
    public ReadOnlyMemory<byte> Body
    {
        get => _body.Data;
        set => _body = PartitionChunks.Block.Resident(value);
    }

    internal void RetainBodyInScratch(PartitionChunks.Block stored) => _body = stored;

    internal ReadOnlySpan<uint> ReferenceIds => _fieldSource is not ElementRecordFieldStore store
        ? CollectionsMarshal.AsSpan(((ParsedFields?)_fieldSource)?.References)
        : _deferredR25Base != NotDeferred ? CollectionsMarshal.AsSpan(store.ReadR25References(this, _deferredR25Base))
        : store.ReadReferenceIds(_storedFields);

    internal void VisitProjectReferences(Action<long> visit)
    {
        if (_deferredR25Base == NotDeferred && _fieldSource is ElementRecordFieldStore store && _storedFields.Page.Chunk != null)
        {
            store.VisitProjectReferences(_storedFields, visit);
            return;
        }

        foreach (uint reference in ReferenceIds) visit(reference);
        if (Fields is { } fields)
            foreach (var entry in fields.BipParams) visit(entry.Value ?? 0);
    }

    public IReadOnlyList<uint> References
    {
        get => _deferredR25Base != NotDeferred ? ((ElementRecordFieldStore)_fieldSource!).ReadR25References(this, _deferredR25Base)
            : Fields?.References ?? (IReadOnlyList<uint>)Array.Empty<uint>();
        init => EditFields().References = value.ToList();
    }
    public IReadOnlyList<BipEntry> BipParams
    {
        get => Fields?.BipParams ?? (IReadOnlyList<BipEntry>)Array.Empty<BipEntry>();
        init => EditFields().BipParams = value.ToList();
    }
    /// <summary>The references lie behind the six doubles of an outline.</summary>
    public bool ReferencesBehindDoubles { get; set; }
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
