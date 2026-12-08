using System.Runtime.InteropServices;
using System.Text;
using RvtIO.Parsing;
using static RvtIO.Parsing.TfBlockDeserializer;

namespace RvtIO;

public partial class RvtFileReader
{

    /// <summary>Decodes four batches of element parameters outside the reading thread, for a host that runs the library in a
    /// browser. Each answer is what <see cref="DecodeBrowserParameterBatch"/> returns for the batch; the result is the four
    /// answers in order, each preceded by its length as a little-endian 32-bit integer, or a negative length to have the
    /// reader decode the batches itself. Null, the default, decodes on the reading threads. The batches and the answers
    /// are an internal format: both sides must run the same build of the library.</summary>
    public static Func<byte[], byte[], byte[], byte[], byte[]>? BrowserDecodeParameterBatches { get; set; }

    /// <summary>In a browser, starts the work of <see cref="BrowserDecodeParameterBatches"/> without waiting for it. The
    /// first argument is a channel number, which <see cref="BrowserCollectDecoder"/> is later given. Used only together
    /// with <see cref="BrowserDecodeParameterBatches"/> and <see cref="BrowserCollectDecoder"/>.</summary>
    public static Action<int, byte[], byte[], byte[], byte[]>? BrowserStartDeferredParams { get; set; }

    /// <summary>Waits for the work <see cref="BrowserStartDeferredParams"/> started on the given channel and returns the
    /// result in the form of <see cref="BrowserDecodeParameterBatches"/>.</summary>
    public static Func<int, byte[]>? BrowserCollectDecoder { get; set; }

    /// <summary>Decodes one batch handed to <see cref="BrowserDecodeParameterBatches"/>, in a worker of the same build.</summary>
    public static byte[] DecodeBrowserParameterBatch(byte[] input)
    {
        using var source = new MemoryStream(input, writable: false);
        using var reader = new BinaryReader(source);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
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
                // The answer has no place for a plan view's range: the reader decodes such an owner itself.
                if (TfNativeBlocks.IsPlanViewBlock(cls))
                {
                    writer.Write(~group);
                    continue;
                }
                bool mergeDrive = hasNative && root && hasRoot && r22View && IsSubclassOf(cls, 1794);
                if (hasNative && (!root || hasRoot) && !mergeDrive) continue;
                var values = ExtractParams(input, start, size, cls);
                if (values == null || (!mergeDrive && values.Count == 0)) continue;
                // Nor for complex entities, view data and phase graphics.
                if (values.ExtensibleStorage != null || values.HasViewData || values.PhaseStatusPresentation != null)
                {
                    writer.Write(~group);
                    continue;
                }
                if (!mergeDrive)
                {
                    hasNative = true;
                    hasRoot |= root;
                }
                writer.Write(index);
                writer.Write(root && !mergeDrive);
                writer.Write(mergeDrive);
                WriteBrowserParameters(writer, values, strings);
            }
        }
        return output.ToArray();
    }

    // A string met before in the batch is written as the complement of its place in the table.
    private static void WriteBrowserString(BinaryWriter writer, string value, Dictionary<string, int> table)
    {
        int index = table.Count;
        ref int entry = ref CollectionsMarshal.GetValueRefOrAddDefault(table, value, out bool existing);
        if (existing)
        {
            writer.Write(~entry);
            return;
        }
        entry = index;
        writer.Write(value.Length);
        writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    private static string ReadBrowserString(BinaryReader reader, List<string> table)
    {
        int token = reader.ReadInt32();
        if (token < 0)
        {
            int index = ~token;
            if ((uint)index >= (uint)table.Count)
                throw new InvalidDataException("Unknown parameter string reference.");
            return table[index];
        }
        string value = string.Create(token, reader.BaseStream,
            static (chars, stream) => stream.ReadExactly(MemoryMarshal.AsBytes(chars)));
        table.Add(value);
        return value;
    }

    private static void WriteBrowserParameters(BinaryWriter writer, NativeParams values, Dictionary<string, int> strings)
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

    private static NativeParams ReadBrowserParameters(BinaryReader reader, List<string> strings)
    {
        var values = new NativeParams
        {
            RootParameterStoresComplete = reader.ReadBoolean(),
            TailWalkComplete = reader.ReadBoolean(),
        };
        int length = reader.ReadInt32();
        if (length >= 0)
        {
            values.CellClasses = new int[length];
            for (int i = 0; i < length; i++) values.CellClasses[i] = reader.ReadInt32();
        }
        length = reader.ReadInt32();
        if (length >= 0)
        {
            values.RoofExtrusionFaceTags = new(length);
            for (int i = 0; i < length; i++) values.RoofExtrusionFaceTags.Add(reader.ReadInt32());
        }
        length = reader.ReadInt32();
        values.Doubles.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.Doubles.Add((reader.ReadInt32(), reader.ReadDouble()));
        length = reader.ReadInt32();
        values.Ints.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.Ints.Add((reader.ReadInt32(), reader.ReadInt32()));
        length = reader.ReadInt32();
        values.Strings.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.Strings.Add((reader.ReadInt32(), ReadBrowserString(reader, strings)));
        length = reader.ReadInt32();
        values.ElementIds.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++) values.ElementIds.Add((reader.ReadInt32(), reader.ReadInt32()));
        length = reader.ReadInt32();
        values.NamedParams.EnsureAdditionalCapacity(length);
        for (int i = 0; i < length; i++)
            values.NamedParams.Add(new(reader.ReadInt32(), reader.ReadBoolean() ? ReadBrowserString(reader, strings) : null,
                reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean()));
        length = reader.ReadInt32();
        for (int i = 0; i < length; i++) values.Fields.Add(ReadBrowserString(reader, strings), reader.ReadInt32());
        length = reader.ReadInt32();
        for (int i = 0; i < length; i++) values.DoubleFields.Add(ReadBrowserString(reader, strings), reader.ReadDouble());
        length = reader.ReadInt32();
        for (int i = 0; i < length; i++) values.StringFields.Add(ReadBrowserString(reader, strings), ReadBrowserString(reader, strings));
        return values;
    }
}
