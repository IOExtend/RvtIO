using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Pages the decoded fields that record consumers read after the initial parse.</summary>
internal sealed class ElementRecordFieldStore(PartitionChunks.Backing backing)
{
    private const int PageBytes = 64 * 1024;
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
            writer.Write(parameter.BipName != null);
            if (parameter.BipName != null) writer.Write(parameter.BipName);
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
            int references = reader.ReadInt32();
            if (references < 0 || (long)references * sizeof(uint) + 3 * sizeof(int) > reader.Remaining)
                throw new InvalidDataException("Invalid reference count in archived element fields.");
            for (int i = 0; i < references; i++) visit(unchecked((uint)reader.ReadInt32()));

            int parameters = reader.ReadInt32();
            const int header = 2 * sizeof(int) + 2 * sizeof(byte);
            if (parameters < 0 || (long)parameters * header + 2 * sizeof(int) > reader.Remaining)
                throw new InvalidDataException("Invalid parameter count in archived element fields.");
            for (int i = 0; i < parameters; i++)
            {
                reader.Take(sizeof(int));
                if (reader.ReadBoolean()) reader.Take(reader.Read7BitEncodedInt());
                reader.Take(sizeof(int));
                visit(reader.ReadBoolean() ? reader.ReadInt32() : 0);
            }
            // Validate the skipped writable IDs and entry values against this slice.
            reader.Take(checked(reader.ReadInt32() * sizeof(int)));
            reader.Take(checked(reader.ReadInt32() * sizeof(int)));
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

    private ElementRecord.ParsedFields ReadFields(byte[] bytes, int start, Slice slice)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes, start, slice.Length, writable: false));
        var fields = new ElementRecord.ParsedFields();
        int references = reader.ReadInt32();
        fields.References.EnsureCapacity(references);
        for (int i = 0; i < references; i++) fields.References.Add(reader.ReadUInt32());
        int parameters = reader.ReadInt32();
        fields.BipParams.EnsureCapacity(parameters);
        for (int i = 0; i < parameters; i++)
        {
            int id = reader.ReadInt32();
            string? name = reader.ReadBoolean() ? reader.ReadString() : null;
            int type = reader.ReadInt32();
            int? value = reader.ReadBoolean() ? reader.ReadInt32() : null;
            fields.BipParams.Add(new BipEntry(id, name, type, value));
        }
        int writable = reader.ReadInt32();
        fields.WritableParamIds.EnsureCapacity(writable);
        for (int i = 0; i < writable; i++) fields.WritableParamIds.Add(reader.ReadInt32());
        int entries = reader.ReadInt32();
        fields.EntryValues.EnsureCapacity(entries);
        for (int i = 0; i < entries; i++) fields.EntryValues.Add(reader.ReadInt32());
        last = slice;
        return lastFields = fields;
    }
}
