using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using RvtIO.Model;
using RvtIO.Parsing;
using NativeParams = RvtIO.Parsing.TfBlockDeserializer.NativeParams;
using NamedParam = RvtIO.Parsing.TfBlockDeserializer.NamedParamRecord;

namespace RvtIO.Internal;

/// <summary>Stores decoded parameter records individually in the partition scratch stream when available.</summary>
internal sealed class NativeParameterStore : IReadOnlyDictionary<uint, NativeParams>
{
    private const int FieldNameLimit = 4096;
    private const int FieldNameLengthLimit = 512;
    internal const string DefiningGroupInstanceField = "1333:m_definingGroupInstId";
    private readonly Dictionary<uint, Entry> entries = [];
    private readonly Dictionary<string, int> fieldNameIds = new(StringComparer.Ordinal);
    private readonly List<string> fieldNames = [];
    private Dictionary<uint, int>? definingGroups;
    private readonly PartitionChunks.Backing? backing;
    private readonly MemoryStream? writeBuffer;
    private readonly BinaryWriter? bufferWriter;

    internal NativeParameterStore(PartitionChunks.Backing? backing)
    {
        this.backing = backing;
        if (backing == null) return;
        writeBuffer = new MemoryStream(1024);
        bufferWriter = new BinaryWriter(writeBuffer, Encoding.UTF8, leaveOpen: true);
    }

    private readonly record struct Entry(NativeParams? Resident, PartitionChunks.Chunk? Stored,
        IReadOnlyList<ExtensibleStorageEntity>? Entities);

    public NativeParams this[uint id]
    {
        get => Read(entries[id]);
        set
        {
            entries[id] = Store(value);
            if (backing == null) return;
            if (value.Fields.TryGetValue(DefiningGroupInstanceField, out int defining) && defining > 0)
                (definingGroups ??= [])[id] = defining;
            else
                definingGroups?.Remove(id);
        }
    }

    public int Count => entries.Count;
    public IEnumerable<uint> Keys => entries.Keys;
    public IEnumerable<NativeParams> Values => entries.Values.Select(Read);
    public bool ContainsKey(uint id) => entries.ContainsKey(id);
    internal void Remove(uint id)
    {
        entries.Remove(id);
        definingGroups?.Remove(id);
    }

    internal void TrimExcess() => entries.TrimExcess();

    internal void Clear()
    {
        entries.Clear();
        fieldNameIds.Clear();
        fieldNames.Clear();
        definingGroups?.Clear();
    }

    internal IEnumerable<int> DefiningGroupInstances()
    {
        if (backing != null)
        {
            if (definingGroups != null)
                foreach (int defining in definingGroups.Values)
                    yield return defining;
            yield break;
        }
        foreach (var value in Values)
            if (value.Fields.TryGetValue(DefiningGroupInstanceField, out int defining) && defining > 0)
                yield return defining;
    }

    public bool TryGetValue(uint id, [NotNullWhen(true)] out NativeParams? value)
    {
        value = entries.TryGetValue(id, out var entry) ? Read(entry) : null;
        return value != null;
    }

    internal void VisitProjectReferences(uint owner, Action<long> visit)
    {
        if (!entries.TryGetValue(owner, out var entry)) return;
        if (entry.Resident is { } native)
        {
            foreach (var (_, id) in native.ElementIds) visit(id);
            foreach (var (_, value) in native.Ints) visit(value);
            foreach (int value in native.Fields.Values) visit(value);
            return;
        }

        // The scratch record starts with the references, integer parameters and named integer fields.
        ReadOnlySpan<byte> bytes = backing!.Read(entry.Stored!);
        VisitIntPairs(ref bytes);
        VisitIntPairs(ref bytes);
        int count = ReadInt32(ref bytes);
        for (int i = 0; i < count; i++)
        {
            bool literalName = bytes[0] == 0;
            while ((bytes[0] & 0x80) != 0) bytes = bytes[1..];
            bytes = bytes[1..];
            if (literalName)
            {
                int length = ReadInt32(ref bytes);
                bytes = bytes[checked(length * sizeof(char))..];
            }
            visit(ReadInt32(ref bytes));
        }

        void VisitIntPairs(ref ReadOnlySpan<byte> data)
        {
            int count = ReadInt32(ref data);
            for (int i = 0; i < count; i++)
            {
                data = data[sizeof(int)..]; // parameter ID
                visit(ReadInt32(ref data));
            }
        }

        static int ReadInt32(ref ReadOnlySpan<byte> bytes)
        {
            int value = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            bytes = bytes[sizeof(int)..];
            return value;
        }
    }

    public IEnumerator<KeyValuePair<uint, NativeParams>> GetEnumerator()
    {
        foreach (var (id, entry) in entries) yield return new(id, Read(entry));
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private Entry Store(NativeParams value)
    {
        if (backing == null) return new(value, null, null);
        var bytes = writeBuffer!;
        lock (bytes)
        {
            bytes.SetLength(0);
            WriteRecord(bufferWriter!, value);
            var chunk = backing.Add(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));
            if (bytes.Capacity > 128 * 1024)
            {
                bytes.SetLength(0);
                bytes.Capacity = 64 * 1024;
            }
            return new(null, chunk, value.ExtensibleStorage);
        }
    }

    private void WriteRecord(BinaryWriter writer, NativeParams value)
    {
        WritePairs(writer, value.ElementIds, static (w, v) => w.Write(v));
        WritePairs(writer, value.Ints, static (w, v) => w.Write(v));
        WriteFields(writer, value.Fields, static (w, v) => w.Write(v));
        writer.Write(value.RootParameterStoresComplete);
        writer.Write(value.TailWalkComplete);
        WriteNullableInts(writer, value.CellClasses);
        WriteNullableInts(writer, value.RoofExtrusionFaceTags);
        WritePairs(writer, value.Doubles, static (w, v) => w.Write(v));
        WritePairs(writer, value.Strings, WriteString);
        WriteFields(writer, value.DoubleFields, static (w, v) => w.Write(v));
        WriteFields(writer, value.StringFields, WriteString);
        writer.Write(value.NamedParams.Count);
        foreach (var entry in value.NamedParams)
        {
            writer.Write(entry.ParamId);
            writer.Write(entry.Str != null);
            if (entry.Str != null) WriteString(writer, entry.Str);
            writer.Write(entry.Value);
            writer.Write(entry.ElemId);
            writer.Write(entry.Int);
            writer.Write(entry.Instance);
            writer.Write(entry.Reporting);
        }
    }

    private NativeParams Read(Entry entry)
    {
        if (entry.Resident is { } resident) return resident;
        using var reader = new BinaryReader(new MemoryStream(backing!.Read(entry.Stored!), writable: false));
        var parameters = new NativeParams { ExtensibleStorage = entry.Entities };
        ReadPairs(reader, ref parameters.ElementIds, static r => r.ReadInt32());
        ReadPairs(reader, ref parameters.Ints, static r => r.ReadInt32());
        ReadFields(reader, parameters.Fields.Add, static r => r.ReadInt32());
        parameters.RootParameterStoresComplete = reader.ReadBoolean();
        parameters.TailWalkComplete = reader.ReadBoolean();
        parameters.CellClasses = ReadNullableInts(reader);
        if (ReadNullableInts(reader) is { } tags) parameters.RoofExtrusionFaceTags = tags.ToHashSet();
        ReadPairs(reader, ref parameters.Doubles, static r => r.ReadDouble());
        ReadPairs(reader, ref parameters.Strings, ReadString);
        ReadFields(reader, parameters.DoubleFields.Add, static r => r.ReadDouble());
        ReadFields(reader, parameters.StringFields.Add, ReadString);
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
            parameters.NamedParams.Add(new NamedParam(reader.ReadInt32(), reader.ReadBoolean() ? ReadString(reader) : null,
                reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean()));
        return parameters;
    }

    private static void WriteNullableInts(BinaryWriter writer, IReadOnlyCollection<int>? values)
    {
        writer.Write(values?.Count ?? -1);
        if (values == null) return;
        foreach (int value in values) writer.Write(value);
    }

    private static int[]? ReadNullableInts(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count == -1) return null;
        var values = new int[count];
        for (int i = 0; i < count; i++) values[i] = reader.ReadInt32();
        return values;
    }

    private static void WritePairs<T>(BinaryWriter writer, TfBlockDeserializer.NativeRows<(int ParamId, T Value)> values, Action<BinaryWriter, T> writeValue)
    {
        writer.Write(values.Count);
        foreach (var (id, value) in values)
        {
            writer.Write(id);
            writeValue(writer, value);
        }
    }

    private static void ReadPairs<T>(BinaryReader reader, ref TfBlockDeserializer.NativeRows<(int ParamId, T Value)> values, Func<BinaryReader, T> readValue)
    {
        int count = reader.ReadInt32();
        values.EnsureAdditionalCapacity(count);
        for (int i = 0; i < count; i++) values.Add((reader.ReadInt32(), readValue(reader)));
    }

    private void WriteFields<T>(BinaryWriter writer, IReadOnlyDictionary<string, T> fields, Action<BinaryWriter, T> writeValue)
    {
        writer.Write(fields.Count);
        foreach (var (name, value) in fields)
        {
            if (!fieldNameIds.TryGetValue(name, out int index)
                && fieldNames.Count < FieldNameLimit && name.Length <= FieldNameLengthLimit)
            {
                fieldNames.Add(name);
                index = fieldNames.Count;
                fieldNameIds.Add(name, index);
            }
            writer.Write7BitEncodedInt(index);
            if (index == 0) WriteString(writer, name);
            writeValue(writer, value);
        }
    }

    private void ReadFields<T>(BinaryReader reader, Action<string, T> add, Func<BinaryReader, T> readValue)
    {
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            int index = reader.Read7BitEncodedInt();
            string name = index == 0 ? ReadString(reader) : fieldNames[index - 1];
            add(name, readValue(reader));
        }
    }

    internal static void WriteString(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        // Preserve UTF-16 code units exactly, including unpaired surrogates.
        writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    internal static string ReadString(BinaryReader reader) => string.Create(reader.ReadInt32(), reader.BaseStream,
        static (chars, stream) => stream.ReadExactly(MemoryMarshal.AsBytes(chars)));
}
