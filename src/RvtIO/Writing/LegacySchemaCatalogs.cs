using System.Text;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>Uses the target release's built-in Forge catalogs and carries the project's custom definitions forward.</summary>
internal static class LegacySchemaCatalogs
{
    internal static byte[] Rewrite(byte[] source, byte[] profile, SchemaDocument doc)
    {
        foreach (string field in new[] { "m_storedParameterSchemas", "m_storedForgeSchemas" })
        {
            if (LegacyElectricalStyle.QueuedField(source, doc, "ESSchemaStorage", field, readEntities: true) is not { } from)
                continue;
            var to = LegacyElectricalStyle.QueuedField(profile, doc, "ESSchemaStorage", field, readEntities: true)
                ?? throw new InvalidDataException($"The target profile has no {field} catalog.");
            var combined = Merge(source.AsSpan(from.Start, from.End - from.Start),
                profile.AsSpan(to.Start, to.End - to.Start));
            source = [.. source.AsSpan(0, from.Start), .. combined, .. source.AsSpan(from.End)];
        }
        return source;
    }

    internal static byte[] Merge(ReadOnlySpan<byte> source, ReadOnlySpan<byte> profile)
    {
        var targetEntries = Read(profile);
        var entries = Read(source).Where(entry => !IsBuiltIn(entry.Key))
            .Concat(targetEntries.Where(entry => IsBuiltIn(entry.Key)))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.Unicode, leaveOpen: true);
        writer.Write(entries.Length);
        foreach (var (key, value) in entries)
        {
            WriteString(key);
            WriteString(value);
        }
        return output.ToArray();

        void WriteString(string value)
        {
            writer.Write(value.Length);
            writer.Write(Encoding.Unicode.GetBytes(value));
        }
    }

    private static bool IsBuiltIn(string key) => key.StartsWith("autodesk.", StringComparison.Ordinal);

    private static Dictionary<string, string> Read(ReadOnlySpan<byte> data)
    {
        using var input = new MemoryStream(data.ToArray(), writable: false);
        using var reader = new BinaryReader(input, Encoding.Unicode);
        int count = reader.ReadInt32();
        if (count < 0 || count > (input.Length - input.Position) / (2 * sizeof(int)))
            throw new InvalidDataException("Invalid Forge schema catalog count.");
        var entries = new Dictionary<string, string>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
            if (!entries.TryAdd(ReadString(), ReadString()))
                throw new InvalidDataException("Duplicate Forge schema identifier.");
        if (input.Position != input.Length)
            throw new InvalidDataException("Unexpected trailing bytes in the Forge schema catalog.");
        return entries;

        string ReadString()
        {
            int chars = reader.ReadInt32();
            if (chars < 0 || chars > (input.Length - input.Position) / sizeof(char))
                throw new InvalidDataException("Invalid Forge schema catalog string.");
            return Encoding.Unicode.GetString(reader.ReadBytes(chars * sizeof(char)));
        }
    }
}
