using System.Runtime.InteropServices;
using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;
using static RvtIO.Parsing.TfBlockDeserializer;

namespace RvtIO;

public partial class RvtFileReader
{
    private static readonly bool ParameterStringTable = Environment.GetEnvironmentVariable("IOEXTEND_PROBE_PARAM_STRING_CONTROL") != "1";

    internal static Func<BrowserSourceGeometry.IQueue?>? BrowserParameterQueueFactory { get; set; }

    /// <summary>Dispatches local browser parameter work.</summary>
    public static Func<byte[], byte[], byte[], byte[], byte[]>? BrowserDecodeParameterBatches { get; set; }

    /// <summary>Starts decoding independent parameter shards in a bounded browser worker pool.</summary>
    public static Action<int, byte[], byte[], byte[], byte[]>? BrowserStartDeferredParams { get; set; }
    /// <summary>Receives all parameter shards for one in-progress channel.</summary>
    public static Func<int, byte[]>? BrowserCollectDecoder { get; set; }

    /// <summary>Decodes one independent browser parameter batch.</summary>
    public static byte[] DecodeBrowserParameterBatch(byte[] input) => DecodeBrowserParameterBatch(input, false);

    internal static byte[] DecodeQueuedBrowserParameters(byte[] input) => DecodeBrowserParameterBatch(input, true);

    // Non-negative packet indices fit in TfNativeBlocks.Capacity. Negative indices replay the owner.
    private const int DimensionRow = 1 << 30;

    private static byte[] DecodeBrowserParameterBatch(byte[] input, bool queued)
    {
        using var source = new MemoryStream(input, writable: false);
        using var reader = new BinaryReader(source);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var strings = ParameterStringTable ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
        while (source.Position < source.Length)
        {
            int group = reader.ReadInt32();
            bool hasNative = reader.ReadBoolean(), hasRoot = reader.ReadBoolean(), r22View = reader.ReadBoolean();
            int jobs = reader.ReadInt32();
            for (int j = 0; j < jobs; j++)
            {
                int index = reader.ReadInt32();
                uint size = reader.ReadUInt32();
                ushort cls = reader.ReadUInt16();
                bool root = reader.ReadBoolean();
                int start = checked((int)source.Position);
                source.Seek(checked((int)size + 16), SeekOrigin.Current);
                if (source.Position > source.Length) throw new InvalidDataException("Incomplete parameter block.");
                bool mergeDrive = hasNative && root && hasRoot && r22View && IsSubclassOf(cls, 1794);
                if (hasNative && (!root || hasRoot) && !mergeDrive) continue;
                var values = ExtractParams(input, start, size, cls);
                if (values == null || (!mergeDrive && values.Count == 0)) continue;
                if (!TryWriteBrowserParameterRow(writer, values, strings, index, root, mergeDrive, queued ? cls : (ushort)0))
                {
                    writer.Write(~group);
                    continue;
                }
                if (!mergeDrive)
                {
                    hasNative = true;
                    hasRoot |= root;
                }
            }
        }
        return output.ToArray();
    }

    // Only the source queue understands dimension rows. The public decoder keeps
    // the original packet format and asks the coordinator to replay these owners.
    internal static bool TryWriteBrowserParameterRow(BinaryWriter writer, NativeParams values,
        Dictionary<string, int>? strings, int index, bool root, bool mergeDrive, ushort dimensionClass)
    {
        bool dimension = values.DimensionReferences != null || values.DimensionValues != null
            || values.DimensionLine != null || values.DimensionAlternateFormat != null;
        if (NeedsLocalMetadata(values) || (dimension && !CanSendDimension(dimensionClass, values)))
            return false;

        writer.Write(dimension ? index | DimensionRow : index);
        writer.Write(root && !mergeDrive);
        writer.Write(mergeDrive);
        WriteBrowserParameters(writer, values, strings);
        if (dimension) WriteDimension(writer, values, strings);
        return true;
    }

    private static bool NeedsLocalMetadata(NativeParams p) =>
        p.ExtensibleStorage != null || p.DetailBreak != null || p.SitePropertyCurve != null
        || p.SitePropertyArcCenter != null || p.RoomColors != null || p.DimensionLabels != null
        || p.DimensionWitnessGaps != null || p.PlanNoteText != null
        || p.PlanNoteUnderlined || p.PlanNoteLeaders != null || p.ViewHiddenElements != null
        || p.ViewHiddenCategories != null || p.ViewFilters != null || p.ParameterFilter != null
        || p.ViewDesignOptions != null || p.PhaseStatusPresentation != null || p.ModelClipBox != null
        || p.ModelClipBoxEnabled != null || p.SunStudyOutline != null || p.SiteContours != null
        || p.SiteContourLabels != null || p.PlanViewRangeOffsets != null || p.PlanViewRangeLevelIds != null;

    private static bool CanSendDimension(ushort cls, NativeParams p) => cls switch
    {
        2335 => p.DimensionLine is { Origin.Length: 3, Direction.Length: 3 }
            && p.DimensionReferences is { } points && points.TrueForAll(static x => x.Length == 3)
            && p.DimensionValues != null && p.DimensionAlternateFormat == null,
        174 => p.DimensionAlternateFormat != null && p.DimensionLine == null
            && p.DimensionReferences == null && p.DimensionValues == null,
        _ => false,
    };

    private static void WriteDimension(BinaryWriter writer, NativeParams p, Dictionary<string, int>? strings)
    {
        if (p.DimensionAlternateFormat is { } fmt)
        {
            WriteBrowserString(writer, fmt.Spec, strings);
            WriteBrowserString(writer, fmt.Symbol, strings);
            WriteBrowserString(writer, fmt.Unit, strings);
            writer.Write(fmt.Accuracy);
            writer.Write(fmt.RoundingMethod);
            writer.Write(fmt.SuppressLeadingZeros);
            writer.Write(fmt.SuppressSpaces);
            writer.Write(fmt.SuppressTrailingZeros);
            writer.Write(fmt.UseDefault);
            writer.Write(fmt.UseGrouping);
            writer.Write(fmt.UsePlusPrefix);
            return;
        }

        var line = p.DimensionLine!.Value;
        foreach (double x in line.Origin) writer.Write(x);
        foreach (double x in line.Direction) writer.Write(x);
        writer.Write(p.DimensionReferences!.Count);
        foreach (var point in p.DimensionReferences)
            foreach (double x in point) writer.Write(x);
        writer.Write(p.DimensionValues!.Count);
        foreach (double x in p.DimensionValues) writer.Write(x);
    }

    private static void ReadDimension(ushort cls, NativeParams p, ref ParameterArchiveReader reader, List<string>? strings)
    {
        if (cls == 174)
        {
            p.DimensionAlternateFormat = new(ReadBrowserString(ref reader, strings), ReadBrowserString(ref reader, strings),
                ReadBrowserString(ref reader, strings), reader.ReadDouble(), reader.ReadInt32(),
                reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
            return;
        }
        if (cls != 2335) throw new InvalidDataException("Invalid dimension row.");
        static double[] Point(ref ParameterArchiveReader source) => [source.ReadDouble(), source.ReadDouble(), source.ReadDouble()];

        p.DimensionLine = (Point(ref reader), Point(ref reader));
        int count = ReadCount(ref reader, 3 * sizeof(double));
        p.DimensionReferences = new(count);
        for (int i = 0; i < count; i++) p.DimensionReferences.Add(Point(ref reader));
        count = ReadCount(ref reader, sizeof(double));
        p.DimensionValues = new(count);
        for (int i = 0; i < count; i++) p.DimensionValues.Add(reader.ReadDouble());
    }

    private static void WriteBrowserString(BinaryWriter writer, string value,
        Dictionary<string, int>? table = null)
    {
        if (table != null)
        {
            int index = table.Count;
            ref int entry = ref CollectionsMarshal.GetValueRefOrAddDefault(table, value, out bool existing);
            if (existing)
            {
                writer.Write(~entry);
                return;
            }
            entry = index;
        }
        writer.Write(value.Length);
        writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    private static string ReadBrowserString(ref ParameterArchiveReader reader, List<string>? table = null)
    {
        int token = reader.ReadInt32();
        if (token < 0)
        {
            int index = ~token;
            if (table == null || (uint)index >= (uint)table.Count)
                throw new InvalidDataException("Unknown parameter string reference.");
            return table[index];
        }
        if (token > reader.Remaining / sizeof(char))
            throw new InvalidDataException("Incomplete parameter string.");
        string value = new(MemoryMarshal.Cast<byte, char>(reader.Take(token * sizeof(char))));
        table?.Add(value);
        return value;
    }

    private static void WriteBrowserParameters(BinaryWriter writer, NativeParams values, Dictionary<string, int>? strings)
    {
        writer.Write(values.RootParameterStoresComplete);
        writer.Write(values.TailWalkComplete);
        writer.Write(values.CellClasses?.Length ?? -1);
        if (values.CellClasses != null)
            foreach (int item in values.CellClasses) writer.Write(item);
        writer.Write(values.RoofExtrusionFaceTags?.Count ?? -1);
        if (values.RoofExtrusionFaceTags != null)
            foreach (int item in values.RoofExtrusionFaceTags) writer.Write(item);
        writer.Write(values.Doubles.Count);
        foreach (var (id, value) in values.Doubles) { writer.Write(id); writer.Write(value); }
        writer.Write(values.Ints.Count);
        foreach (var (id, value) in values.Ints) { writer.Write(id); writer.Write(value); }
        writer.Write(values.Strings.Count);
        foreach (var (id, value) in values.Strings) { writer.Write(id); WriteBrowserString(writer, value, strings); }
        writer.Write(values.ElementIds.Count);
        foreach (var (id, value) in values.ElementIds) { writer.Write(id); writer.Write(value); }
        writer.Write(values.NamedParams.Count);
        foreach (var value in values.NamedParams)
        {
            writer.Write(value.ParamId);
            writer.Write(value.Str != null);
            if (value.Str != null) WriteBrowserString(writer, value.Str, strings);
            writer.Write(value.Value);
            writer.Write(value.ElemId);
            writer.Write(value.Int);
            writer.Write(value.Instance);
            writer.Write(value.Reporting);
        }
        writer.Write(values.Fields.Count);
        foreach (var (key, value) in values.Fields) { WriteBrowserString(writer, key, strings); writer.Write(value); }
        var doubles = values.CapturedDoubleFields;
        writer.Write(doubles?.Count ?? 0);
        if (doubles != null)
            foreach (var (key, value) in doubles) { WriteBrowserString(writer, key, strings); writer.Write(value); }
        var stringsByField = values.CapturedStringFields;
        writer.Write(stringsByField?.Count ?? 0);
        if (stringsByField != null)
            foreach (var (key, value) in stringsByField) { WriteBrowserString(writer, key, strings); WriteBrowserString(writer, value, strings); }
    }

    private static NativeParams ReadBrowserParameters(ref ParameterArchiveReader reader, List<string>? strings,
        NativeFieldLayouts? layouts, string[] fieldKeys, ushort? dimensionClass)
    {
        var values = new NativeParams
        {
            RootParameterStoresComplete = reader.ReadBoolean(),
            TailWalkComplete = reader.ReadBoolean(),
        };
        int length = ReadCount(ref reader, 4, optional: true);
        if (length >= 0)
        {
            values.CellClasses = new int[length];
            for (int i = 0; i < length; i++) values.CellClasses[i] = reader.ReadInt32();
        }
        length = ReadCount(ref reader, 4, optional: true);
        if (length >= 0)
        {
            values.RoofExtrusionFaceTags = new(length);
            for (int i = 0; i < length; i++) values.RoofExtrusionFaceTags.Add(reader.ReadInt32());
        }
        length = ReadCount(ref reader, 12);
        values.Doubles.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.Doubles.Add((reader.ReadInt32(), reader.ReadDouble()));
        length = ReadCount(ref reader, 8);
        values.Ints.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.Ints.Add((reader.ReadInt32(), reader.ReadInt32()));
        length = ReadCount(ref reader, 8);
        values.Strings.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.Strings.Add((reader.ReadInt32(), ReadBrowserString(ref reader, strings)));
        length = ReadCount(ref reader, 8);
        values.ElementIds.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.ElementIds.Add((reader.ReadInt32(), reader.ReadInt32()));
        length = ReadCount(ref reader, 23);
        values.NamedParams.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++)
            values.NamedParams.Add(new(reader.ReadInt32(), reader.ReadBoolean() ? ReadBrowserString(ref reader, strings) : null,
                reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean()));
        int fieldCount = ReadCount(ref reader, 8);
        if (fieldCount > NativeFieldLayouts.MaxKeys) layouts = null;
        Span<int> fieldValues = layouts != null ? stackalloc int[fieldCount] : default;
        if (layouts != null)
        {
            for (int i = 0; i < fieldCount; i++)
            {
                fieldKeys[i] = ReadBrowserString(ref reader, strings);
                fieldValues[i] = reader.ReadInt32();
            }
        }
        else
            for (int i = 0; i < fieldCount; i++) values.Fields.Add(ReadBrowserString(ref reader, strings), reader.ReadInt32());
        length = ReadCount(ref reader, 12);
        for (int i = 0; i < length; i++) values.DoubleFields.Add(ReadBrowserString(ref reader, strings), reader.ReadDouble());
        length = ReadCount(ref reader, 8);
        for (int i = 0; i < length; i++) values.StringFields.Add(ReadBrowserString(ref reader, strings), ReadBrowserString(ref reader, strings));
        if (dimensionClass is { } cls) ReadDimension(cls, values, ref reader, strings);
        // Only intern a complete row. Worker keys arrive in enumeration order.
        if (layouts != null)
            values.Fields.Restore(layouts.LayoutOf(fieldKeys, fieldCount), fieldValues);
        return values;
    }

    // Bound allocations by the remaining reply bytes even for a damaged count.
    private static int ReadCount(ref ParameterArchiveReader reader, int minimumBytes, bool optional = false)
    {
        int count = reader.ReadInt32();
        if (count < (optional ? -1 : 0) || count > reader.Remaining / minimumBytes)
            throw new InvalidDataException("Invalid parameter row count.");
        return count;
    }
}
