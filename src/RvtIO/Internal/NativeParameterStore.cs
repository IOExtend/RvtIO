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
        var reader = new ParameterArchiveReader(backing!.Read(entry.Stored!));
        VisitIntPairs(ref reader);
        VisitIntPairs(ref reader);
        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            if (reader.Read7BitEncodedInt() == 0)
                reader.Take(checked(reader.ReadInt32() * sizeof(char)));
            visit(reader.ReadInt32());
        }

        void VisitIntPairs(ref ParameterArchiveReader data)
        {
            int count = data.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                data.Take(sizeof(int)); // parameter ID
                visit(data.ReadInt32());
            }
        }
    }

    public IEnumerator<KeyValuePair<uint, NativeParams>> GetEnumerator()
    {
        foreach (var (id, entry) in entries) yield return new(id, Read(entry));
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private Entry Store(NativeParams value)
    {
        // Few records have view data, which WriteRecord does not name: those stay in memory whole.
        if (backing == null || value.HasViewData) return new(value, null, null);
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
        WriteFields(writer, value.CapturedDoubleFields, static (w, v) => w.Write(v));
        WriteFields(writer, value.CapturedStringFields, WriteString);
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
        if (value.PhaseStatusPresentation is { } presentation) WriteNullableInts(writer, presentation);
    }

    private NativeParams Read(Entry entry)
    {
        if (entry.Resident is { } resident) return resident;
        var reader = new ParameterArchiveReader(backing!.Read(entry.Stored!));
        var parameters = new NativeParams { ExtensibleStorage = entry.Entities };
        ReadPairs(ref reader, ref parameters.ElementIds, static (ref ParameterArchiveReader r) => r.ReadInt32());
        ReadPairs(ref reader, ref parameters.Ints, static (ref ParameterArchiveReader r) => r.ReadInt32());
        int integerFields = reader.ReadInt32();
        for (int i = 0; i < integerFields; i++) parameters.Fields.Add(ReadFieldName(ref reader), reader.ReadInt32());
        parameters.RootParameterStoresComplete = reader.ReadBoolean();
        parameters.TailWalkComplete = reader.ReadBoolean();
        parameters.CellClasses = ReadNullableInts(ref reader);
        if (ReadNullableInts(ref reader) is { } tags) parameters.RoofExtrusionFaceTags = tags.ToHashSet();
        ReadPairs(ref reader, ref parameters.Doubles, static (ref ParameterArchiveReader r) => r.ReadDouble());
        ReadPairs(ref reader, ref parameters.Strings, static (ref ParameterArchiveReader r) => r.ReadString());
        int doubleFields = reader.ReadInt32();
        if (doubleFields > 0)
            ReadFields(ref reader, doubleFields, parameters.DoubleFields, static (ref ParameterArchiveReader r) => r.ReadDouble());
        int stringFields = reader.ReadInt32();
        if (stringFields > 0)
            ReadFields(ref reader, stringFields, parameters.StringFields, static (ref ParameterArchiveReader r) => r.ReadString());
        int count = reader.ReadInt32();
        parameters.NamedParams.EnsureAdditionalCapacity(count);
        for (int i = 0; i < count; i++)
            parameters.NamedParams.Add(new NamedParam(reader.ReadInt32(), reader.ReadBoolean() ? reader.ReadString() : null,
                reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean()));
        if (reader.HasRemaining) parameters.PhaseStatusPresentation = ReadNullableInts(ref reader);
        return parameters;
    }

    private static void WriteNullableInts(BinaryWriter writer, IReadOnlyCollection<int>? values)
    {
        writer.Write(values?.Count ?? -1);
        if (values == null) return;
        foreach (int value in values) writer.Write(value);
    }

    private static int[]? ReadNullableInts(ref ParameterArchiveReader reader)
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

    private delegate T ReadValue<T>(ref ParameterArchiveReader reader);

    private static void ReadPairs<T>(ref ParameterArchiveReader reader,
        ref TfBlockDeserializer.NativeRows<(int ParamId, T Value)> values, ReadValue<T> readValue)
    {
        int count = reader.ReadInt32();
        values.EnsureAdditionalCapacity(count);
        for (int i = 0; i < count; i++) values.Add((reader.ReadInt32(), readValue(ref reader)));
    }

    private void WriteFields<T>(BinaryWriter writer, IReadOnlyDictionary<string, T>? fields, Action<BinaryWriter, T> writeValue)
    {
        writer.Write(fields?.Count ?? 0);
        if (fields == null) return;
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

    private string ReadFieldName(ref ParameterArchiveReader reader)
    {
        int index = reader.Read7BitEncodedInt();
        return index == 0 ? reader.ReadString() : fieldNames[index - 1];
    }

    private void ReadFields<T>(ref ParameterArchiveReader reader, int count, Dictionary<string, T> fields, ReadValue<T> readValue)
    {
        fields.EnsureCapacity(count);
        for (int i = 0; i < count; i++)
            fields.Add(ReadFieldName(ref reader), readValue(ref reader));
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
