using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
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
    // Few stored records carry extensible storage, and few distinct layouts are shared by all records, so both stay out of
    // the entry: an entry is kept for every record of the file.
    private Dictionary<uint, IReadOnlyList<ExtensibleStorageEntity>>? entities;
    private readonly List<NativeFieldLayout> layouts = [];
    private readonly Dictionary<NativeFieldLayout, int> layoutIndexes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> fieldNameIds = new(StringComparer.Ordinal);
    private readonly List<string> fieldNames = [];
    private Dictionary<uint, int>? definingGroups;
    private readonly PartitionChunks.Backing? backing;
    private readonly ParameterArchiveWriter? writeBuffer;

    internal NativeParameterStore(PartitionChunks.Backing? backing)
    {
        this.backing = backing;
        if (backing != null) writeBuffer = new ParameterArchiveWriter();
    }

    /// <summary>What a record holds that a pass looks for in every record of the file. A record kept in scratch has these
    /// facts noted when it is stored, so that a pass decodes only the records that can be what it looks for.</summary>
    [Flags]
    internal enum Features : uint
    {
        None = 0,
        PlanDimension = 1 << 0,
        ElevationMarker = 1 << 1,
        PlanNote = 1 << 2,
        StairPath = 1 << 3,
        RoomColorScheme = 1 << 4,
        SiteContourLabels = 1 << 5,
        SiteContours = 1 << 6,
        ViewDesignOptions = 1 << 7,
        ViewHiddenElements = 1 << 8,
        ViewHiddenCategories = 1 << 9,
        ViewFilters = 1 << 10,
        ParameterFilter = 1 << 11,
        DisplayStyle = 1 << 12,
        SectionViewType = 1 << 13,
        Halftone = 1 << 14,
        FamilyMember = 1 << 15,
        PlanTag = 1 << 16,
        MepSystem = 1 << 17,
        ConnectorGraph = 1 << 18,
        ProjectDefinition = 1 << 19,
        FamilyMep = 1 << 20,
        LoadedFamily = 1 << 21,
        ParamDefYesNo = 1 << 22,
        ParamDefMaterialBrowse = 1 << 23,
        MepHiddenLine = 1 << 24,
        ViewDrawOrder = 1 << 25,
        SpotCoordinate = 1 << 26,
        LegacyStairType = 1 << 27,
        FamilyCategory = 1 << 28,
        SymbolFamily = 1 << 29,
        ViewportDrawing = 1 << 30,
    }

    // One entry per record of the file: the record itself when it stays in memory, or where it is stored in scratch, with the
    // facts a pass tests before it decodes it. A layout is an index into the layouts of the store, plus one; zero is none.
    // A stored record with view data keeps that data in memory beside its place in scratch.
    private readonly struct Entry
    {
        private readonly object? value;
        private readonly int layout;
        internal readonly Features Features;
        internal readonly int FamilyId;

        internal Entry(NativeParams resident)
        {
            value = resident;
            Features = Features.None;
        }

        internal Entry(PartitionChunks.Chunk stored, NativeParams.ViewData? view, int layout, Features features, int familyId)
        {
            value = view == null ? stored : new StoredWithView(stored, view);
            this.layout = layout;
            Features = features;
            FamilyId = familyId;
        }

        internal NativeParams? Resident => value as NativeParams;
        internal PartitionChunks.Chunk? Stored => value as PartitionChunks.Chunk ?? (value as StoredWithView)?.Chunk;
        internal NativeParams.ViewData? View => (value as StoredWithView)?.View;
        internal int Layout => layout;
    }

    private sealed record StoredWithView(PartitionChunks.Chunk Chunk, NativeParams.ViewData View);

    private static Features FeaturesOf(NativeParams value, out int familyId)
    {
        familyId = 0;
        var fields = value.Fields;
        var features = Features.None;
        if (value is { DimensionLine: not null, DimensionReferences: not null, DimensionValues: not null }) features |= Features.PlanDimension;
        if (value.CapturedDoubleFields?.ContainsKey("2247:m_pos@0") == true) features |= Features.ElevationMarker;
        if (value.PlanNoteText != null) features |= Features.PlanNote;
        if (value.SiteContourLabels != null) features |= Features.SiteContourLabels;
        if (value.SiteContours != null) features |= Features.SiteContours;
        if (value.ViewDesignOptions is { Count: > 0 }) features |= Features.ViewDesignOptions;
        if (value.ViewHiddenElements != null) features |= Features.ViewHiddenElements;
        if (value.ViewHiddenCategories != null) features |= Features.ViewHiddenCategories;
        if (value.ViewFilters is { Count: > 0 }) features |= Features.ViewFilters;
        if (value.ViewDrawOrder is { Count: > 0 }) features |= Features.ViewDrawOrder;
        if (value.SpotPoint != null) features |= Features.SpotCoordinate;
        if (value.ParameterFilter != null) features |= Features.ParameterFilter;
        if (value.CapturedDoubleFields?.ContainsKey("3934:m_headLocation@0") == true) features |= Features.PlanTag;
        if (value.CapturedStringFields?.ContainsKey("3170:m_strName") == true)
            features |= Features.MepSystem | Features.FamilyMep;
        if (fields.Count == 0) return features;
        features |= DefinitionFeatures(value);
        if (fields.ContainsKey("3190:m_basicSystemType") || fields.ContainsKey("4215:m_bDefault")
            || fields.ContainsKey("3471:m_zoneElementId")) features |= Features.MepSystem | Features.FamilyMep;
        // Family instances can name a system even without a complete connector manager.
        bool connectors = fields.ContainsKey("771#0:m_nIndex");
        if (connectors || fields.ContainsKey("2381#0:m_idSystem") || fields.ContainsKey("2382#0:m_idSystem"))
            features |= Features.FamilyMep;
        if (connectors || fields.ContainsKey("1219:m_idSystemType")) features |= Features.ConnectorGraph;
        if (fields.ContainsKey("1990:m_attrId")) features |= Features.PlanTag;
        if (fields.ContainsKey("1990:m_dbDrawingId")) features |= Features.ViewportDrawing;
        if (fields.ContainsKey("2391:m_drawHiddenLine")) features |= Features.MepHiddenLine;
        if (fields.ContainsKey("3669:m_stairsAttrVersion")) features |= Features.LegacyStairType;
        if (fields.ContainsKey("3702:m_stairsLinkElementId")) features |= Features.StairPath;
        if (fields.ContainsKey("693:m_roomColorScheme")) features |= Features.RoomColorScheme;
        if (fields.ContainsKey("4108:m_surfaces")) features |= Features.DisplayStyle;
        if (fields.ContainsKey("1016:m_sectionViewType")) features |= Features.SectionViewType;
        if (fields.ContainsKey("2140:m_halftoneBrightness")) features |= Features.Halftone;
        if (fields.TryGetValue("m_famId", out familyId) && familyId > 0) features |= Features.FamilyMember;
        if (IsLoadedFamily(value)) features |= Features.LoadedFamily;
        if (fields.ContainsKey("1773:m_categoryId")) features |= Features.FamilyCategory;
        if (fields.ContainsKey("1829:m_familyId")) features |= Features.SymbolFamily;
        return features;
    }

    public NativeParams this[uint id]
    {
        get => Read(id, entries[id]);
        set
        {
            var entry = Store(value);
            entries[id] = entry;
            if (entry.Stored != null && value.ExtensibleStorage != null) (entities ??= [])[id] = value.ExtensibleStorage;
            else entities?.Remove(id);
            if (backing == null) return;
            if (value.Fields.TryGetValue(DefiningGroupInstanceField, out int defining) && defining > 0)
                (definingGroups ??= [])[id] = defining;
            else
                definingGroups?.Remove(id);
        }
    }

    internal bool UsesScratch => backing != null;
    public int Count => entries.Count;
    public IEnumerable<uint> Keys => entries.Keys;
    public IEnumerable<NativeParams> Values => entries.Select(pair => Read(pair.Key, pair.Value));

    /// <summary>The records that can have all of <paramref name="required"/>, in the order of the store. A record kept in scratch is
    /// decoded only if it has them; a record kept in memory, in a store without scratch, is always given, as the caller tests
    /// it anyway.</summary>
    internal IEnumerable<KeyValuePair<uint, NativeParams>> Having(Features required)
    {
        foreach (var (id, entry) in entries)
            if (entry.Resident != null || (entry.Features & required) == required) yield return new(id, Read(id, entry));
    }
    public bool ContainsKey(uint id) => entries.ContainsKey(id);
    internal void Remove(uint id)
    {
        entries.Remove(id);
        entities?.Remove(id);
        definingGroups?.Remove(id);
    }

    internal void EnsureCapacity(int count) => entries.EnsureCapacity(count);

    internal void TrimExcess()
    {
        entries.TrimExcess();
        entities?.TrimExcess();
    }

    internal void Clear()
    {
        entries.Clear();
        entities?.Clear();
        layouts.Clear();
        layoutIndexes.Clear();
        fieldNameIds.Clear();
        fieldNames.Clear();
        definingGroups?.Clear();
    }

    // Geometry recovery needs only the member's family id and the family's in-place flag.
    // Test the current owner even when its record was stored after the member.
    internal IEnumerable<(uint Id, int FamilyId)> FamilyMembers()
    {
        foreach (var (id, entry) in entries)
        {
            int familyId = entry.Resident is { } value ? value.Fields.GetValueOrDefault("m_famId") : entry.FamilyId;
            if (familyId > 0) yield return (id, familyId);
        }
    }

    private static bool IsLoadedFamily(NativeParams value) =>
        value.Fields.TryGetValue("1773:m_inPlace", out int inPlace) && inPlace == 0;

    internal bool IsLoadedFamily(uint id) => entries.TryGetValue(id, out var entry)
        && (entry.Resident is { } value ? IsLoadedFamily(value) : (entry.Features & Features.LoadedFamily) != 0);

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

    public bool TryGetValue(uint id, [NotNullWhen(true)] out NativeParams? value) =>
        TryGetValueHaving(id, Features.None, out value);

    // As with Having, resident records can still change and must be tested by the caller.
    internal bool TryGetValueHaving(uint id, Features required, [NotNullWhen(true)] out NativeParams? value)
    {
        value = entries.TryGetValue(id, out var entry) && (entry.Resident != null || (entry.Features & required) == required)
            ? Read(id, entry) : null;
        return value != null;
    }

    // Either field keeps this record alive, even with a zero or negative value.
    // Resident fields can still change after insertion.
    private static Features DefinitionFeatures(NativeParams value)
    {
        if (!value.Fields.TryGetValue("2870:m_pParamDef.class", out int definitionClass))
            return value.Fields.ContainsKey(DefiningGroupInstanceField) ? Features.ProjectDefinition : Features.None;
        return definitionClass switch
        {
            2866 => Features.ProjectDefinition | Features.ParamDefYesNo,
            2781 => Features.ProjectDefinition | Features.ParamDefMaterialBrowse,
            _ => Features.ProjectDefinition,
        };
    }

    private Features DefinitionFeatures(uint id)
    {
        if (!entries.TryGetValue(id, out var entry)) return Features.None;
        return entry.Resident is { } value ? DefinitionFeatures(value) : entry.Features;
    }

    internal bool IsProjectDefinition(uint id) => (DefinitionFeatures(id) & Features.ProjectDefinition) != 0;

    internal StorageType FamilyParameterStorage(uint pid) =>
        (DefinitionFeatures(pid) & (Features.ParamDefYesNo | Features.ParamDefMaterialBrowse)) switch
        {
            Features.ParamDefYesNo => StorageType.Integer,
            Features.ParamDefMaterialBrowse => StorageType.ElementId,
            _ => StorageType.None,
        };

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

        // A visitor can read another record, so keep a private buffer for this walk.
        var chunk = entry.Stored!;
        var buffer = ArrayPool<byte>.Shared.Rent(chunk.Length);
        try
        {
            var bytes = buffer.AsSpan(0, chunk.Length);
            backing!.ReadSlice(chunk, 0, bytes);
            var reader = new ParameterArchiveReader(bytes);
            VisitIntPairs(ref reader);
            VisitIntPairs(ref reader);
            if (LayoutOf(entry) is { } layout)
            {
                foreach (int value in ReadCompactFields(ref reader, layout)) visit(value);
                return;
            }
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                if (reader.Read7BitEncodedInt() == 0)
                    reader.Take(checked(reader.ReadInt32() * sizeof(char)));
                visit(reader.ReadInt32());
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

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
        foreach (var (id, entry) in entries) yield return new(id, Read(id, entry));
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private Entry Store(NativeParams value)
    {
        if (backing == null) return new(value);
        // WriteRecord does not name view data: a record keeps it in memory and the rest in scratch.
        var writer = writeBuffer!;
        lock (writer)
        {
            PartitionChunks.Chunk chunk;
            try
            {
                WriteRecord(writer, value);
                chunk = backing.Add(writer.Written);
            }
            finally { writer.Reset(); }
            var features = FeaturesOf(value, out int familyId);
            return new(chunk, NativeParams.ViewData.Of(value), LayoutIndex(value.Fields.Layout), features, familyId);
        }
    }

    private void WriteRecord(ParameterArchiveWriter writer, NativeParams value)
    {
        WritePairs(writer, value.ElementIds, static (w, v) => w.Write(v));
        WritePairs(writer, value.Ints, static (w, v) => w.Write(v));
        if (value.Fields.IsCompact)
            writer.Write(MemoryMarshal.AsBytes(value.Fields.CompactValues));
        else
            WriteFields(writer, value.Fields, static (w, v) => w.Write(v));
        writer.Write(value.RootParameterStoresComplete);
        writer.Write(value.TailWalkComplete);
        WriteNullableInts(writer, value.CellClasses);
        WriteNullableInts(writer, value.RoofExtrusionFaceTags);
        WritePairs(writer, value.Doubles, static (w, v) => w.Write(v));
        WritePairs(writer, value.Strings, WriteString);
        WriteFields(writer, value.CapturedDoubleFields, static (w, v) => w.Write(v));
        WriteFields(writer, value.CapturedStringFields, WriteString);
        WriteNamed(writer, value.NamedParams);
        WriteNamed(writer, value.InlineNamedParams);
        if (value.PhaseStatusPresentation is { } presentation) WriteNullableInts(writer, presentation);
    }

    private void WriteNamed(ParameterArchiveWriter writer, TfBlockDeserializer.NativeRows<NamedParam> rows)
    {
        writer.Write(rows.Count);
        foreach (var entry in rows)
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

    // Scratch is local to this read. Only the integer field values are stored for a shared layout.
    private static ReadOnlySpan<int> ReadCompactFields(ref ParameterArchiveReader reader, NativeFieldLayout layout) =>
        MemoryMarshal.Cast<byte, int>(reader.Take(checked(layout.Keys.Length * sizeof(int))));

    private int LayoutIndex(NativeFieldLayout? layout)
    {
        if (layout == null) return 0;
        if (!layoutIndexes.TryGetValue(layout, out int index))
        {
            layouts.Add(layout);
            index = layouts.Count;
            layoutIndexes.Add(layout, index);
        }
        return index;
    }

    private NativeFieldLayout? LayoutOf(Entry entry) => entry.Layout == 0 ? null : layouts[entry.Layout - 1];

    private NativeParams Read(uint id, Entry entry)
    {
        if (entry.Resident is { } resident) return resident;
        var reader = new ParameterArchiveReader(backing!.ReadTemporarily(entry.Stored!));
        var parameters = new NativeParams { ExtensibleStorage = entities?.GetValueOrDefault(id) };
        ReadPairs(ref reader, ref parameters.ElementIds, static (ref ParameterArchiveReader r) => r.ReadInt32());
        ReadPairs(ref reader, ref parameters.Ints, static (ref ParameterArchiveReader r) => r.ReadInt32());
        if (LayoutOf(entry) is { } layout)
            parameters.Fields.Restore(layout, ReadCompactFields(ref reader, layout));
        else
        {
            int integerFields = reader.ReadInt32();
            for (int i = 0; i < integerFields; i++) parameters.Fields.Add(ReadFieldName(ref reader), reader.ReadInt32());
        }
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
        ReadNamed(ref reader, ref parameters.NamedParams);
        ReadNamed(ref reader, ref parameters.InlineNamedParams);
        if (reader.HasRemaining) parameters.PhaseStatusPresentation = ReadNullableInts(ref reader);
        entry.View?.CopyTo(parameters);
        return parameters;
    }

    private static void ReadNamed(ref ParameterArchiveReader reader, ref TfBlockDeserializer.NativeRows<NamedParam> rows)
    {
        int count = reader.ReadInt32();
        rows.EnsureAdditionalCapacity(count);
        for (int i = 0; i < count; i++)
            rows.Add(new NamedParam(reader.ReadInt32(), reader.ReadBoolean() ? reader.ReadString() : null,
                reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean()));
    }

    private static void WriteNullableInts(ParameterArchiveWriter writer, IReadOnlyCollection<int>? values)
    {
        writer.Write(values?.Count ?? -1);
        if (values == null) return;
        foreach (int value in values) writer.Write(value);
    }

    private static int[]? ReadNullableInts(ref ParameterArchiveReader reader)
    {
        int count = reader.ReadCount(sizeof(int), optional: true);
        if (count == -1) return null;
        var values = new int[count];
        for (int i = 0; i < count; i++) values[i] = reader.ReadInt32();
        return values;
    }

    private static void WritePairs<T>(ParameterArchiveWriter writer, TfBlockDeserializer.NativeRows<(int ParamId, T Value)> values, Action<ParameterArchiveWriter, T> writeValue)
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
        // A pair is a parameter id and a value of at least four bytes.
        int count = reader.ReadCount(2 * sizeof(int));
        values.EnsureAdditionalCapacity(count);
        for (int i = 0; i < count; i++) values.Add((reader.ReadInt32(), readValue(ref reader)));
    }

    private void WriteFields<T>(ParameterArchiveWriter writer, IReadOnlyDictionary<string, T>? fields, Action<ParameterArchiveWriter, T> writeValue)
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

    private static void WriteString(ParameterArchiveWriter writer, string value)
    {
        writer.Write(value.Length);
        writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    internal static void WriteString(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        // Preserve UTF-16 code units exactly, including unpaired surrogates.
        writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    internal static string ReadString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        var stream = reader.BaseStream;
        if (length < 0 || (stream.CanSeek && length > (stream.Length - stream.Position) / sizeof(char)))
            throw new InvalidDataException("Invalid archive text length.");
        return string.Create(length, stream, static (chars, stream) => stream.ReadExactly(MemoryMarshal.AsBytes(chars)));
    }
}
