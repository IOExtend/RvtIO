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

    /// <summary>Decodes one independent browser parameter batch. The input starts with the number of its batch, and the answer
    /// repeats it, so that the reader can tell the answer of another batch. The answer ends with <see cref="EndOfBrowserAnswer"/> and
    /// the number of blocks the worker read, so that a shortened answer is not taken for a complete one. An empty input is answered
    /// by nothing.</summary>
    public static byte[] DecodeBrowserParameterBatch(byte[] input) => DecodeBrowserParameterBatch(input, false);

    // The number of the last batch handed to a host.
    private static int _lastBrowserBatch;

    // Ends an answer, before the number of blocks the worker read. No block index and no complement of one is this.
    private const int EndOfBrowserAnswer = int.MinValue;

    internal static byte[] DecodeQueuedBrowserParameters(byte[] input) => DecodeBrowserParameterBatch(input, true);

    // Non-negative packet indices fit in TfNativeBlocks.Capacity. Negative indices replay the owner.
    private const int DimensionRow = 1 << 30;
    private const int HostRow = 1 << 29;

    internal sealed record HostData(List<uint>? Cutters, List<(ushort ClassId, int ElementId, bool Cutout)>? Steps,
        bool? JoinedToTop, int[]? Targets, List<WallEndJoin>? Joins, string? JoinFailure,
        bool? JoinedToBase);

    private static byte[] DecodeBrowserParameterBatch(byte[] input, bool queued)
    {
        if (input.Length == 0) return [];
        using var source = new MemoryStream(input, writable: false);
        using var reader = new BinaryReader(source);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var strings = ParameterStringTable ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
        var layouts = queued ? new SentLayouts() : null;
        writer.Write(reader.ReadInt32()); // the number of the batch
        int read = 0;
        while (source.Position < source.Length)
        {
            int group = reader.ReadInt32();
            bool hasNative = reader.ReadBoolean(), hasRoot = reader.ReadBoolean(), r22View = reader.ReadBoolean();
            int jobs = reader.ReadInt32();
            read += jobs;
            for (int j = 0; j < jobs; j++)
            {
                int index = reader.ReadInt32();
                uint size = reader.ReadUInt32();
                ushort cls = reader.ReadUInt16();
                bool root = reader.ReadBoolean();
                int start = checked((int)source.Position);
                source.Seek(checked((int)size + 16), SeekOrigin.Current);
                if (source.Position > source.Length) throw new InvalidDataException("Incomplete parameter block.");
                // Host topology belongs to the block, even when parameter precedence
                // keeps a different root or the parameter list is empty.
                if (queued && IsSubclassOf(cls, 363))
                {
                    writer.Write(index | HostRow);
                    WriteHost(writer, input, start, size, cls, strings);
                }
                bool mergeDrive = hasNative && root && hasRoot && r22View && IsSubclassOf(cls, 1794);
                if (hasNative && (!root || hasRoot) && !mergeDrive) continue;
                var values = ExtractParams(input, start, size, cls);
                if (values == null || (!mergeDrive && values.Count == 0)) continue;
                if (!TryWriteBrowserParameterRow(writer, values, strings, index, root, mergeDrive, queued ? cls : (ushort)0, layouts))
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
        writer.Write(EndOfBrowserAnswer);
        writer.Write(read);
        writer.Flush();
        return output.ToArray();
    }

    // Keep the two cutter results separate. A valid ID list can survive a broken
    // trailing pair, and an empty list is authoritative for a host with no openings.
    private static void WriteHost(BinaryWriter writer, byte[] data, int start, uint size, ushort cls,
        Dictionary<string, int>? strings)
    {
        var ids = ExtractCuttingElementIdsAndSteps(data, start, size, cls, out var steps)
            ?? ExtractCuttingElementIds(data, start, size, cls);
        writer.Write(ids?.Count ?? -1);
        if (ids != null)
            foreach (uint id in ids) writer.Write(id);
        writer.Write(steps?.Count ?? -1);
        if (steps != null)
        {
            writer.Write(steps is not HostCutSteps { MayCutOutline: false });
            foreach (var step in steps)
            {
                writer.Write((int)step.ClassId);
                writer.Write(step.ElementId);
            }
        }
        if (cls is not (3524 or 361)) return;
        var top = ExtractWallJoinedToTop(data, start, size, cls, out _, out var targets, out var bottom);
        writer.Write((byte)(top == null ? 0 : top.Value ? 2 : 1));
        writer.Write((byte)(bottom == null ? 0 : bottom.Value ? 2 : 1));
        writer.Write(targets?.Length ?? -1);
        if (targets != null)
            foreach (int id in targets) writer.Write(id);
        var joins = ExtractWallEndJoins(data, start, size, cls, out var failure);
        writer.Write(joins?.Count ?? -1);
        if (joins == null) WriteBrowserString(writer, failure ?? "", strings);
        else
            foreach (var join in joins)
            {
                writer.Write(join.End);
                writer.Write(join.ElementId);
                writer.Write(join.JoinedEnd);
                writer.Write(join.JoinType);
            }
    }

    private static HostData ReadHost(ref ParameterArchiveReader reader, ushort cls, List<string>? strings)
    {
        int count = ReadCount(ref reader, 4, optional: true);
        List<uint>? ids = count < 0 ? null : new(count);
        for (int i = 0; i < count; i++)
        {
            int id = reader.ReadInt32();
            if (id <= 0) throw new InvalidDataException("Invalid host cutter.");
            ids!.Add((uint)id);
        }
        count = ReadCount(ref reader, 8, optional: true);
        if (count >= 0 && ids == null) throw new InvalidDataException("Missing host cutters.");
        HostCutSteps? steps = count < 0 ? null : new() { MayCutOutline = reader.ReadBoolean() };
        for (int i = 0; i < count; i++)
        {
            int kind = reader.ReadInt32();
            bool cutout = IsSubclassOf(kind, 1793);
            if ((uint)kind > ushort.MaxValue || (!cutout && !IsSubclassOf(kind, 678)))
                throw new InvalidDataException("Invalid host step.");
            steps!.Add(((ushort)kind, reader.ReadInt32(), cutout));
        }
        if (cls is not (3524 or 361)) return new(ids, steps, null, null, null, null, null);
        bool? top = reader.ReadByte() switch
        {
            0 => null, 1 => false, 2 => true,
            _ => throw new InvalidDataException("Invalid wall attachment."),
        };
        bool? bottom = reader.ReadByte() switch
        {
            0 => null, 1 => false, 2 => true,
            _ => throw new InvalidDataException("Invalid wall attachment."),
        };
        count = ReadCount(ref reader, 4, optional: true);
        if (count >= 0 && top != true) throw new InvalidDataException("Unexpected wall targets.");
        int[]? targets = count < 0 ? null : new int[count];
        for (int i = 0; i < count; i++)
        {
            int id = reader.ReadInt32();
            if (id <= 0) throw new InvalidDataException("Invalid wall target.");
            targets![i] = id;
        }
        count = ReadCount(ref reader, 16, optional: true);
        List<WallEndJoin>? joins = count < 0 ? null : new(count);
        for (int i = 0; i < count; i++)
            joins!.Add(new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()));
        string? failure = joins == null ? ReadBrowserString(ref reader, strings) : null;
        return new(ids, steps, top, targets, joins, failure is "" ? null : failure, bottom);
    }

    // Only the source queue understands dimension rows. The public decoder keeps
    // the original packet format and asks the coordinator to replay these owners.
    internal static bool TryWriteBrowserParameterRow(BinaryWriter writer, NativeParams values,
        Dictionary<string, int>? strings, int index, bool root, bool mergeDrive, ushort dimensionClass, SentLayouts? layouts = null)
    {
        bool dimension = values.DimensionReferences != null || values.DimensionValues != null
            || values.DimensionLine != null || values.DimensionAlternateFormat != null;
        if (NeedsLocalMetadata(values) || (dimension && !CanSendDimension(dimensionClass, values)))
            return false;

        writer.Write(dimension ? index | DimensionRow : index);
        writer.Write(root && !mergeDrive);
        writer.Write(mergeDrive);
        WriteBrowserParameters(writer, values, strings, mergeDrive ? null : layouts);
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
        || p.PartDividedElementIds != null || p.SpotPoint != null || p.SpotValues != null || p.ViewDrawOrder != null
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

    /// <summary>The field layouts one answer has named so far. A row whose keys an earlier row had gives the number of that
    /// layout instead of the keys, so the reader does not look every key of every record up again.</summary>
    internal sealed class SentLayouts
    {
        private readonly NativeFieldLayouts _known = new();
        private readonly Dictionary<NativeFieldLayout, int> _numbers = [];
        private readonly string[] _keys = new string[NativeFieldLayouts.MaxKeys];

        /// <summary>The number of the layout of the fields, or -1 when this row is the first with it and has to name its keys.</summary>
        internal int NumberOf(NativeFieldMap<int> fields)
        {
            int count = 0;
            foreach (var (key, _) in fields) _keys[count++] = key;
            var layout = _known.LayoutOf(_keys, count);
            if (_numbers.TryGetValue(layout, out int number)) return number;
            _numbers.Add(layout, _numbers.Count);
            return -1;
        }
    }

    private static void WriteBrowserParameters(BinaryWriter writer, NativeParams values, Dictionary<string, int>? strings,
        SentLayouts? layouts)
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
        int number = layouts != null && values.Fields.Count <= NativeFieldLayouts.MaxKeys ? layouts.NumberOf(values.Fields) : -1;
        writer.Write(number < 0 ? values.Fields.Count : ~number);
        foreach (var (key, value) in values.Fields)
        {
            if (number < 0) WriteBrowserString(writer, key, strings);
            writer.Write(value);
        }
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
        NativeFieldLayouts? layouts, List<NativeFieldLayout> sentLayouts, string[] fieldKeys, ushort? dimensionClass)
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
        NativeFieldLayout? sent = null;
        int fieldCount = reader.ReadInt32();
        if (fieldCount < 0)
        {
            // A layout an earlier row of this answer named, see SentLayouts.
            if (layouts == null || (uint)~fieldCount >= (uint)sentLayouts.Count)
                throw new InvalidDataException("Unknown parameter field layout.");
            sent = sentLayouts[~fieldCount];
            fieldCount = sent.Keys.Length;
        }
        if (fieldCount > reader.Remaining / (sent != null ? 4 : 8)) throw new InvalidDataException("Invalid parameter row count.");
        if (fieldCount > NativeFieldLayouts.MaxKeys) layouts = null;
        Span<int> fieldValues = layouts != null ? stackalloc int[fieldCount] : default;
        if (sent != null)
            for (int i = 0; i < fieldCount; i++) fieldValues[i] = reader.ReadInt32();
        else if (layouts != null)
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
        {
            if (sent == null) sentLayouts.Add(sent = layouts.LayoutOf(fieldKeys, fieldCount));
            values.Fields.Restore(sent, fieldValues);
        }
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
