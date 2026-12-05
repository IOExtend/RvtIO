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

    private static SchemaClass Class(int id, string name, params SchemaField[] fields) =>
        new(id, name, 0, 0, [.. fields], []);

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);
}
