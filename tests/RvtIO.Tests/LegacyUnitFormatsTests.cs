using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class LegacyUnitFormatsTests
{
    [Fact]
    public void RestoresTheFormatArrayWithoutReplacingOtherUnitData()
    {
        var schema = Schema();
        byte[] current = Units(1, 9, 18, 23, []);
        byte[] profile = Units(1, 0, null, 75, [31, 45]);

        Assert.Equal(Units(1, 9, 18, 23, [31, 45]), LegacyUnitFormats.Fill(schema, current, profile));
    }

    [Fact]
    public void LeavesExistingFormatsAndDifferentUnitSystemsAlone()
    {
        var schema = Schema();
        byte[] profile = Units(1, 2, null, null, [31, 45]);

        Assert.Null(LegacyUnitFormats.Fill(schema, Units(1, 2, null, null, [7]), profile));
        Assert.Null(LegacyUnitFormats.Fill(schema, Units(0, 2, null, null, []), profile));
        Assert.Null(LegacyUnitFormats.Fill(schema, Units(1, 2, null, null, []), profile[..^1]));
    }

    private static SchemaDocument Schema()
    {
        static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
            new(name, type, mods, 0, null, reference, null, null);
        return new()
        {
            Classes =
            [
                new(20, "UnitsElem", 0, 1, [Field("before", 14, 1), Field("m_units", 14, 0, 21), Field("after", 14, 1)], []),
                new(21, "AUnits", 0, 1, [Field("m_formatOptionsArr", 14, 81), Field("m_universalUnitSystem", 4),
                    Field("m_decimalSymbol", 4)], []),
                new(22, "FormatOptions", 0, 1, [Field("m_displayUnits", 4)], []),
                new(23, "OtherCell", 0, 1, [Field("value", 4)], []),
            ],
        };
    }

    private static byte[] Units(int system, int decimalSymbol, int? before, int? after, int[] formats)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Pointer(bool exists, ushort type)
        {
            writer.Write(exists ? uint.MaxValue : 0);
            if (exists) writer.Write(type);
        }
        writer.Write((ushort)20);
        Pointer(before.HasValue, 23);
        writer.Write(formats.Length);
        foreach (int _ in formats) Pointer(true, 22);
        writer.Write(system);
        writer.Write(decimalSymbol);
        Pointer(after.HasValue, 23);
        if (before is int left) writer.Write(left);
        foreach (int option in formats) writer.Write(option);
        if (after is int right) writer.Write(right);
        return stream.ToArray();
    }
}
