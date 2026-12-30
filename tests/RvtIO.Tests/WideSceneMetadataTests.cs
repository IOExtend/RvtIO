using System.Text;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class WideSceneMetadataTests
{
    [Fact]
    public void GraphicsStyleKeepsTheCategoryAndMaterialOfItsOwnedStyle()
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId"),
                Class(21, "Identifier", Field("m_id64", 11)),
                Class(51, "GStyleElem", Field("m_pGStyle", 14, 1), Field("m_categoryId", 14, reference: 20)),
                Class(52, "GStyle", Field("m_color", 5), Field("m_materialElemId", 14, reference: 20)),
            ],
        };
        var reader = new WideNativeParams(schema, captureSceneMetadata: true);
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((ushort)51);
        writer.Write(22u);
        writer.Write((ushort)52);
        writer.Write(-2000011L);
        writer.Write(0x110022);
        writer.Write(123L);
        byte[] data = payload.ToArray();
        var walk = reader.Walker.Run(data, 0, data.Length, 51);

        Assert.True(walk.Exact);
        Assert.Equal((123, -2000011), reader.ReadSceneMetadata(walk, 51).Style);
        var shortWalk = reader.Walker.Run(data, 0, data.Length - 1, 51);
        Assert.Null(reader.ReadSceneMetadata(shortWalk, 51).Style);
    }

    [Fact]
    public void MaterialUsesTheOwnedMaterialPointerWhenAnotherMaterialWasQueuedFirst()
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId"),
                Class(21, "Identifier", Field("m_id64", 11)),
                Class(71, "MaterialElem", Field("m_pThumbnail", 14, 1), Field("m_pMaterial", 14, 1)),
                Class(72, "Material", Field("m_name", 8, 96), Field("m_transparency", 6), Field("m_smoothness", 6),
                    Field("m_color", 5), Field("m_shininess", 4)),
            ],
        };
        var reader = new WideNativeParams(schema, captureSceneMetadata: true);
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((ushort)71);
        Pointer(22);
        Pointer(23);
        Material("Other object", 3, 0, 0, 3);
        Material("Test material", 0x991122, 0.25f, 0.75f, 40);
        byte[] data = payload.ToArray();
        var walk = reader.Walker.Run(data, 0, data.Length, 71);

        Assert.True(walk.Exact);
        var appearance = reader.ReadSceneMetadata(walk, 71).Material;
        Assert.NotNull(appearance);
        Assert.Equal("Test material", appearance.Name);
        Assert.Equal(0x991122, appearance.Color);
        Assert.Equal(25, appearance.Transparency);
        Assert.Equal(75, appearance.Smoothness);
        Assert.Equal(40, appearance.Shininess);

        void Pointer(uint handle)
        {
            writer.Write(handle);
            writer.Write((ushort)72);
        }

        void Material(string name, int color, float transparency, float smoothness, int shine)
        {
            writer.Write(name.Length);
            writer.Write(Encoding.Unicode.GetBytes(name));
            writer.Write(transparency);
            writer.Write(smoothness);
            writer.Write(color);
            writer.Write(shine);
        }
    }

    [Theory]
    [InlineData(true, -1, true)]
    [InlineData(true, 9, false)] // an end attached to another element
    [InlineData(false, -1, false)] // the exports do not ask for it
    public void ColumnKeepsItsBaseAndTopLevelInTheirOrder(bool scene, long attached, bool kept)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId"),
                Class(21, "Identifier", Field("m_id64", 11)),
                Class(61, "FamilyInstance", Field("m_base", 14, 1), Field("m_top", 14, 1)),
                Class(62, "FamilyLevelRef", Field("m_elemId", 14, reference: 20), Field("m_offset", 7), Field("m_attachedId", 14, reference: 20)),
            ],
        };
        var reader = new WideNativeParams(schema, captureSceneMetadata: scene);
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((ushort)61);
        for (uint i = 0; i < 2; i++) { writer.Write(22 + i); writer.Write((ushort)62); }
        writer.Write(40L); writer.Write(0.0); writer.Write(-1L);
        writer.Write(41L); writer.Write(0.5); writer.Write(attached);
        byte[] data = payload.ToArray();
        var walk = reader.Walker.Run(data, 0, data.Length, 61);

        Assert.True(walk.Exact, walk.Error);
        var native = reader.Build(walk, 61);
        (int, double)? End(int i) => native?.Fields.TryGetValue(WideNativeParams.ColumnLevelKey + i + ".level", out int level) == true
            ? (level, native.DoubleFields[WideNativeParams.ColumnLevelKey + i + ".offset"]) : null;
        Assert.Equal(kept ? (40, 0.0) : null, End(0));
        Assert.Equal(kept ? (41, 0.5) : null, End(1));
    }

    // an offset or an attachment the schema does not decode is not zero or unattached: no levels are kept
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ColumnLevelsAreKeptOnlyWhereTheirOffsetAndAttachmentAreDecoded(bool offsetDecoded, bool attachmentDecoded)
    {
        var refFields = new List<SchemaField> { Field("m_elemId", 14, reference: 20) };
        if (offsetDecoded) refFields.Add(Field("m_offset", 7));
        if (attachmentDecoded) refFields.Add(Field("m_attachedId", 14, reference: 20));
        var schema = new SchemaDocument
        {
            Classes =
            [
                Class(20, "ElementId"),
                Class(21, "Identifier", Field("m_id64", 11)),
                Class(61, "FamilyInstance", Field("m_base", 14, 1), Field("m_top", 14, 1)),
                Class(62, "FamilyLevelRef", refFields.ToArray()),
            ],
        };
        var reader = new WideNativeParams(schema, captureSceneMetadata: true);
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((ushort)61);
        for (uint i = 0; i < 2; i++) { writer.Write(22 + i); writer.Write((ushort)62); }
        for (int i = 0; i < 2; i++)
        {
            writer.Write(40L + i);
            if (offsetDecoded) writer.Write(0.5 * i);
            if (attachmentDecoded) writer.Write(-1L);
        }
        byte[] data = payload.ToArray();
        var walk = reader.Walker.Run(data, 0, data.Length, 61);

        Assert.True(walk.Exact, walk.Error);
        var native = reader.Build(walk, 61);
        Assert.False(native?.Fields.ContainsKey(WideNativeParams.ColumnLevelKey + "0.level") ?? false);
        Assert.False(native?.Fields.ContainsKey(WideNativeParams.ColumnLevelKey + "1.level") ?? false);
    }

    private static SchemaClass Class(int id, string name, params SchemaField[] fields) =>
        new(id, name, 0, 0, [.. fields], []);

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);
}
