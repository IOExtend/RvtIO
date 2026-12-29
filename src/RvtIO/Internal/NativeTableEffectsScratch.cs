using System.Text;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Retains native field-table edits until categories are resolved and their domains can be checked.</summary>
internal sealed class NativeTableEffectsScratch(PartitionChunks.Backing backing)
{
    private const int PageSize = 64 * 1024;
    private readonly MemoryStream output = new(PageSize);
    private readonly Dictionary<Element, Slice> slices = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string[], int> domainIds = new(ReferenceEqualityComparer.Instance);
    private readonly List<string[]> domains = [];
    private Page current = new();

    private sealed class Page
    {
        internal PartitionChunks.Chunk? Chunk;
    }

    private readonly record struct Slice(Page Page, int Start);
    private enum ValueKind : byte { None, Integer, Double, Text, Boolean }

    internal void Archive(Element element)
    {
        if (element.NativeTableAddedParams is not { Length: > 0 } added
            || added.Any(row => row.Value is not (int or double or string or bool)
                || row.Original.Value is not (null or int or double or string or bool)))
            return;
        var slice = new Slice(current, checked((int)output.Position));
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(added.Length);
        foreach (var row in added)
        {
            if (!domainIds.TryGetValue(row.Domains, out int domainId))
            {
                domainId = domains.Count;
                domains.Add(row.Domains);
                domainIds.Add(row.Domains, domainId);
            }
            writer.Write(row.ParamId);
            writer.Write(domainId);
            writer.Write((int)row.Storage);
            WriteValue(writer, row.Value);
            writer.Write(row.HasNoRevitValue);
            var original = row.Original;
            writer.Write(original.Created);
            writer.Write(original.Storage.HasValue);
            if (original.Storage is { } storage) writer.Write((int)storage);
            WriteValue(writer, original.Value);
            writer.Write(original.HasNoRevitValue);
        }
        slices.Add(element, slice);
        element.NativeTableAddedParams = null;
        if (output.Length >= PageSize) Seal();
    }

    internal void Seal()
    {
        if (output.Length == 0) return;
        current.Chunk = backing.Add(output.GetBuffer().AsSpan(0, checked((int)output.Length)));
        current = new Page();
        output.SetLength(0);
        if (output.Capacity > 2 * PageSize) output.Capacity = PageSize;
    }

    internal void Restore(Element element)
    {
        if (!slices.Remove(element, out var slice)) return;
        byte[] bytes = backing.Read(slice.Page.Chunk!);
        using var reader = new BinaryReader(new MemoryStream(bytes, slice.Start, bytes.Length - slice.Start, writable: false));
        int count = reader.ReadInt32();
        // A row holds at least a field id, a domain and a storage type.
        if (count < 0 || count > (bytes.Length - slice.Start) / (3 * sizeof(int)))
            throw new InvalidDataException("Invalid native field edit count.");
        var added = new NativeTableRow[count];
        for (int index = 0; index < count; index++)
        {
            int id = reader.ReadInt32();
            var domain = domains[reader.ReadInt32()];
            var storage = (StorageType)reader.ReadInt32();
            object value = ReadValue(reader) ?? throw new InvalidDataException("A native field edit has no value.");
            bool missing = reader.ReadBoolean();
            bool created = reader.ReadBoolean();
            StorageType? originalStorage = reader.ReadBoolean() ? (StorageType)reader.ReadInt32() : null;
            var original = new NativeTableOriginal(created, originalStorage, ReadValue(reader), reader.ReadBoolean());
            added[index] = new(id, domain, storage, value, missing, original);
        }
        element.NativeTableAddedParams = added;
    }

    private static void WriteValue(BinaryWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.Write((byte)ValueKind.None); break;
            case int number: writer.Write((byte)ValueKind.Integer); writer.Write(number); break;
            case double number: writer.Write((byte)ValueKind.Double); writer.Write(number); break;
            case string text: writer.Write((byte)ValueKind.Text); NativeParameterStore.WriteString(writer, text); break;
            case bool flag: writer.Write((byte)ValueKind.Boolean); writer.Write(flag); break;
            default: throw new InvalidDataException("Unsupported native field edit value.");
        }
    }

    private static object? ReadValue(BinaryReader reader) => (ValueKind)reader.ReadByte() switch
    {
        ValueKind.None => null,
        ValueKind.Integer => reader.ReadInt32(),
        ValueKind.Double => reader.ReadDouble(),
        ValueKind.Text => NativeParameterStore.ReadString(reader),
        ValueKind.Boolean => reader.ReadBoolean(),
        _ => throw new InvalidDataException("Unknown native field edit value."),
    };
}
