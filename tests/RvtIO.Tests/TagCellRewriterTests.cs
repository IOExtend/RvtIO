using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests;

public sealed class TagCellRewriterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WritesTheLocalHostAndForeignSentinelIntoLegacyFabricTag(bool wide)
    {
        const int identifier = 20, elementId = 21, foreign = 22, link = 23;
        const int independent = 30, fabric = 31, reference = 32, key = 33;
        var source = Schema(wide,
            Class(independent, "IndependentTag", 0, Field("m_reference", 14)),
            Class(fabric, "FabricReinSpanSymbol", independent),
            wide
                ? Class(reference, "TagReferenceWithLeader", 0, Field("m_referenceIdKey", 14, key), Field("m_materialElemId", 14, link))
                : Class(reference, "TaggedElem", 0, Field("m_materialElemId", 14, link), Field("m_taggedId", 14, link)),
            Class(key, "ReferenceIdKey", 0, Field("m_subkey", 4), Field("m_hostOrLinkElemId", 14, link)));
        var target = Schema(false,
            Class(independent, "IndependentTag", 0, Field("m_taggedElementId", 14, link), Field("m_materialElemId", 14, link)),
            Class(fabric, "FabricReinSpanSymbol", independent));
        byte[] referenceFields = wide
            ? [.. BitConverter.GetBytes(0), .. BitConverter.GetBytes(75L), .. BitConverter.GetBytes(-1L),
                .. BitConverter.GetBytes(-1L), .. BitConverter.GetBytes(-1L)]
            : [.. BitConverter.GetBytes(-1), .. BitConverter.GetBytes(-1),
                .. BitConverter.GetBytes(75), .. BitConverter.GetBytes(-1)];
        byte[] payload = [.. BitConverter.GetBytes((ushort)fabric), .. BitConverter.GetBytes(uint.MaxValue),
            .. BitConverter.GetBytes((ushort)reference), .. referenceFields];
        byte[] legacy = [.. BitConverter.GetBytes((ushort)fabric), .. new byte[16]];

        var rewrite = TagCellRewriter.Create(source, target, entitySchemas: null, wide ? 8 : 4);
        Assert.NotNull(rewrite);
        var converted = Assert.IsType<byte[]>(rewrite(payload, legacy));
        Assert.Equal(new[] { 75, -1, -1, -1 },
            Enumerable.Range(0, 4).Select(i => BitConverter.ToInt32(converted, 2 + i * 4)));

        static SchemaDocument Schema(bool wide, params SchemaClass[] classes) => new()
        {
            Classes =
            [
                Class(identifier, "Identifier", 0, Field("m_id", wide ? (byte)11 : (byte)4)),
                Class(elementId, "ElementId", identifier),
                Class(foreign, "ForeignElemRef", 0, Field("m_id", wide ? (byte)11 : (byte)4)),
                Class(link, "RoomBoundingItem", 0, Field("m_linkInstOrHostId", 14, elementId), Field("m_linkRef", 14, foreign)),
                .. classes
            ]
        };
    }

    private static SchemaClass Class(int id, string name, int parent, params SchemaField[] fields)
        => new(id, name, parent, 0, [.. fields], []);

    private static SchemaField Field(string name, byte type, int? reference = null)
        => new(name, type, 0, 0, null, reference, null, null);
}
