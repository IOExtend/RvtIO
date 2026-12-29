using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using RvtIO.Lookup;
using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Pages the decoded fields that record consumers read after the initial parse.</summary>
internal sealed class ElementRecordFieldStore(PartitionChunks.Backing backing)
{
    private const int PageBytes = 64 * 1024;
    private const int ParameterHeaderBytes = 2 * sizeof(int) + 2 * sizeof(byte);
    private const byte NoName = 0, LiteralName = 1, BuiltInName = 2;
    private readonly MemoryStream output = new(PageBytes);
    private BinaryWriter? pageWriter;
    private readonly object readLock = new();
    private Page current = new();
    private Slice last;
    private ElementRecord.ParsedFields? lastFields;
    private ElementRecord? lastR25Record;
    private List<uint> lastR25References = [];

    internal sealed class Page
    {
        internal PartitionChunks.Chunk? Chunk;
    }

    internal readonly record struct Slice(Page Page, int Start, int Length);

    // The record parser is the only writer. Records already parsed can be read before it seals the page.
    internal Slice Add(ElementRecord.ParsedFields fields)
    {
        int start = checked((int)output.Position);
        var writer = pageWriter ??= new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(fields.References.Count);
        foreach (uint reference in fields.References) writer.Write(reference);
        writer.Write(fields.BipParams.Count);
        foreach (var parameter in fields.BipParams)
        {
            writer.Write(parameter.BipId);
            // RecordParser gets these names from the same lookup. Keep aliases and custom names verbatim.
            if (parameter.BipName == null) writer.Write(NoName);
            else if (BipNames.Lookup.TryGetValue(parameter.BipId, out var name) && name == parameter.BipName)
                writer.Write(BuiltInName);
            else
            {
                writer.Write(LiteralName);
                writer.Write(parameter.BipName);
            }
            writer.Write(parameter.FieldType);
            writer.Write(parameter.Value.HasValue);
            if (parameter.Value is int value) writer.Write(value);
        }
        writer.Write(fields.WritableParamIds.Count);
        foreach (int id in fields.WritableParamIds) writer.Write(id);
        writer.Write(fields.EntryValues.Count);
        foreach (int value in fields.EntryValues) writer.Write(value);
        var slice = new Slice(current, start, checked((int)output.Position - start));
        if (output.Length >= PageBytes) Seal();
        return slice;
    }

    internal void Seal()
    {
        if (output.Length == 0) return;
        current.Chunk = backing.Add(output.GetBuffer().AsSpan(0, checked((int)output.Length)));
        current = new Page();
        output.SetLength(0);
        if (output.Capacity > 2 * PageBytes) output.Capacity = PageBytes;
    }

    // Keep just the last result for consecutive Count and enumeration on the same record.
    internal List<uint> ReadR25References(ElementRecord record, int elemBasePos)
    {
        lock (readLock)
        {
            if (ReferenceEquals(record, lastR25Record)) return lastR25References;
            lastR25References = RecordParser.ReadR25References(record.Body.Span, record.ElemId, elemBasePos) ?? [];
            lastR25Record = record;
            return lastR25References;
        }
    }

    // A pass over the record graph needs only the leading reference list. Read
    // neighbouring records from the same immutable page without restoring all
    // their parameter entries. A span keeps its array alive even after eviction.
    internal ReadOnlySpan<uint> ReadReferenceIds(Slice slice)
    {
        if (!BitConverter.IsLittleEndian || slice.Page.Chunk is not { } page
            || !PartitionChunks.Backing.IsCacheable(page.Length))
            return CollectionsMarshal.AsSpan(Read(slice).References);

        var bytes = backing.Read(page).AsSpan(slice.Start, slice.Length);
        int count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        // Reference, parameter, writable-ID and entry counts are always present.
        if (count < 0 || 4 * sizeof(int) + (long)count * sizeof(uint) > bytes.Length)
            throw new InvalidDataException("Invalid reference count in archived element fields.");
        return MemoryMarshal.Cast<byte, uint>(bytes.Slice(sizeof(int), count * sizeof(uint)));
    }

    // Dependency walks jump between pages in element order. Read just this record
    // without creating the four field collections or decoding parameter names.
    internal void VisitProjectReferences(Slice slice, Action<long> visit)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(slice.Length);
        try
        {
            var bytes = buffer.AsSpan(0, slice.Length);
            backing.ReadSlice(slice.Page.Chunk!, slice.Start, bytes);
            var reader = new ParameterArchiveReader(bytes);
            int references = ReadCount(ref reader, sizeof(uint), 3);
            for (int i = 0; i < references; i++) visit(unchecked((uint)reader.ReadInt32()));

            int parameters = ReadCount(ref reader, ParameterHeaderBytes, 2);
            for (int i = 0; i < parameters; i++)
            {
                int id = reader.ReadInt32();
                byte tag = reader.ReadByte();
                if (tag == LiteralName) reader.Take(reader.Read7BitEncodedInt());
                else ResolveStoredName(id, tag);
                reader.Take(sizeof(int));
                visit(reader.ReadBoolean() ? reader.ReadInt32() : 0);
            }
            // Validate the skipped writable IDs and entry values against this slice.
            int writable = ReadCount(ref reader, sizeof(int), 1);
            reader.Take(writable * sizeof(int));
            int entries = ReadCount(ref reader, sizeof(int), 0);
            reader.Take(entries * sizeof(int));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal ElementRecord.ParsedFields Read(Slice slice)
    {
        lock (readLock)
        {
            if (lastFields != null && last == slice) return lastFields;
            var stored = slice.Page.Chunk;
            if (stored == null) return ReadFields(output.GetBuffer(), slice.Start, slice);

            var bytes = ArrayPool<byte>.Shared.Rent(slice.Length);
            try
            {
                backing.ReadSlice(stored, slice.Start, bytes.AsSpan(0, slice.Length));
                return ReadFields(bytes, 0, slice);
            }
            finally { ArrayPool<byte>.Shared.Return(bytes); }
        }
    }

    // Bound list allocations to this record, leaving space for the remaining count fields.
    private static int ReadCount(ref ParameterArchiveReader reader, int minimumBytes, int followingCounts)
    {
        int count = reader.ReadInt32();
        if (count < 0 || (long)count * minimumBytes + followingCounts * sizeof(int) > reader.Remaining)
            throw new InvalidDataException("Invalid count in archived element fields.");
        return count;
    }

    private static string? ResolveStoredName(int id, byte tag) => tag switch
    {
        NoName => null,
        BuiltInName when BipNames.Lookup.TryGetValue(id, out var name) => name,
        _ => throw new InvalidDataException($"Invalid parameter name tag {tag} for archived id {id}."),
    };

    private ElementRecord.ParsedFields ReadFields(byte[] bytes, int start, Slice slice)
    {
        var reader = new ParameterArchiveReader(bytes.AsSpan(start, slice.Length));
        var fields = new ElementRecord.ParsedFields();
        int references = ReadCount(ref reader, sizeof(uint), 3);
        if (BitConverter.IsLittleEndian)
            fields.References.AddRange(MemoryMarshal.Cast<byte, uint>(reader.Take(references * sizeof(uint))));
        else
        {
            fields.References.EnsureCapacity(references);
            for (int i = 0; i < references; i++) fields.References.Add(unchecked((uint)reader.ReadInt32()));
        }
        int parameters = ReadCount(ref reader, ParameterHeaderBytes, 2);
        fields.BipParams.EnsureCapacity(parameters);
        for (int i = 0; i < parameters; i++)
        {
            int id = reader.ReadInt32();
            byte tag = reader.ReadByte();
            string? name = tag == LiteralName
                ? Encoding.UTF8.GetString(reader.Take(reader.Read7BitEncodedInt()))
                : ResolveStoredName(id, tag);
            int type = reader.ReadInt32();
            int? value = reader.ReadBoolean() ? reader.ReadInt32() : null;
            fields.BipParams.Add(new BipEntry(id, name, type, value));
        }
        int writable = ReadCount(ref reader, sizeof(int), 1);
        fields.WritableParamIds.EnsureCapacity(writable);
        for (int i = 0; i < writable; i++) fields.WritableParamIds.Add(reader.ReadInt32());
        int entries = ReadCount(ref reader, sizeof(int), 0);
        fields.EntryValues.EnsureCapacity(entries);
        for (int i = 0; i < entries; i++) fields.EntryValues.Add(reader.ReadInt32());
        last = slice;
        return lastFields = fields;
    }
}
