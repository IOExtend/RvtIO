using System.IO;
using System.Text;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class LegacySchemaCatalogsTests
{
    [Fact]
    public void UsesBuiltinDefinitionsFromProfileAndCustomDefinitionsFromSource()
    {
        var source = Catalog(("autodesk.parameter:group-2.0.0", "new"),
            ("custom.parameter:description-1.0.0", "project \u2605"));
        var profile = Catalog(("custom.parameter:other-1.0.0", "profile"),
            ("autodesk.parameter:group-1.0.0", "old"));

        Assert.Equal(Catalog(("autodesk.parameter:group-1.0.0", "old"),
            ("custom.parameter:description-1.0.0", "project \u2605")), LegacySchemaCatalogs.Merge(source, profile));
    }

    [Fact]
    public void RejectsDuplicateKeysAndTrailingBytes()
    {
        var duplicate = Catalog(("autodesk.unit:example", "first"), ("autodesk.unit:example", "second"));
        Assert.Throws<InvalidDataException>(() => LegacySchemaCatalogs.Merge(duplicate, Catalog()));
        Assert.Throws<InvalidDataException>(() => LegacySchemaCatalogs.Merge(Catalog(), [.. Catalog(), 0]));
    }

    private static byte[] Catalog(params (string Key, string Value)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write(entries.Length);
        foreach (var (key, value) in entries)
        {
            writer.Write(key.Length);
            writer.Write(Encoding.Unicode.GetBytes(key));
            writer.Write(value.Length);
            writer.Write(Encoding.Unicode.GetBytes(value));
        }
        return stream.ToArray();
    }
}
