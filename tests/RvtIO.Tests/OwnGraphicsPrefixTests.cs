using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnGraphicsLayouts;

namespace RvtIO.Tests;

/// <summary>The prefix of a GElement up to its first geometry, read from a file with its own class schema: both GInfo records lie
/// as the file stores them and the pointer classes are the file's numbers.</summary>
public class OwnGraphicsPrefixTests
{
    private const long HighHalf = 0x1_0000_0000L;

    private static byte[] Block(int width, bool categoryFirst, int shift = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, categoryFirst, shift);
        long high = width == 8 ? HighHalf : 0;
        Open(writer, 93, shift);
        wire.Info(-99, 4, high | 31, 0x88004u);
        writer.Write(1u);
        wire.Pointer(uint.MaxValue, 2092);
        wire.Doubles(12);
        writer.Write(6);
        writer.Write(0x77u);
        // the geometry the pointer names
        wire.Info(-77, 5, high | 32, 0x1088004u);
        writer.Write(0u); // faces
        writer.Write(-4); // m_flags
        writer.Write(11); // m_geometryTag
        writer.Write(2); // tessellation type
        writer.Write(3); // tessellation version
        writer.Write(0u); // edges
        writer.Write(0u); // shared surface info
        return Close(stream, writer);
    }

    private static TfBlockDeserializer.OwnGElementGeometryPrefix? Read(byte[] bytes, out string? failure) =>
        TfBlockDeserializer.ExtractOwnGElementGeometryPrefix(bytes, 0, BitConverter.ToUInt32(bytes, 8), 2007, out failure);

    [Theory]
    [InlineData(4, false, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, true)]
    [InlineData(8, false, true)]
    [InlineData(8, true, true)]
    public void BothGInfoRecordsAreReadWhereAndAsWideAsTheFileStoresThem(int width, bool categoryFirst, bool viewed)
    {
        byte[] bytes = Block(width, categoryFirst);
        var layout = categoryFirst ? Layout(width, 0, CategoryFirst) : Layout(width);
        using var scope = viewed ? TfBlockDeserializer.UseFile(layout, null) : null;

        var prefix = Read(bytes, out var failure)!;

        Assert.Null(failure);
        Assert.Equal((-99, 4, 31, 0x88004u), (prefix.GInfo.Tag, prefix.GInfo.Control, prefix.GInfo.RenderStyleId, prefix.GInfo.Flags));
        Assert.Equal(12 + width, prefix.GInfo.End - prefix.GInfo.Start);
        Assert.Equal(6, prefix.ElementType);
        Assert.Equal(0x77u, prefix.Flags);
        var geometry = prefix.Geometry!;
        Assert.Equal((-77, 5, 32, 0x1088004u),
            (geometry.GInfo.Tag, geometry.GInfo.Control, geometry.GInfo.RenderStyleId, geometry.GInfo.Flags));
        Assert.Equal((-4, 11, 2, 3), (geometry.Flags, geometry.GeometryTag, geometry.TessellationType, geometry.TessellationVersion));
        Assert.Equal(bytes.Length - 4, prefix.End);
    }

    [Fact]
    public void ThePointerOfAFileWithRenumberedClassesNamesTheGeometryClassOfRevit2022()
    {
        byte[] bytes = Block(8, false, shift: 5000);
        using var scope = TfBlockDeserializer.UseFile(Layout(8, 5000), null);

        var prefix = Read(bytes, out var failure)!;

        Assert.Null(failure);
        Assert.Equal((ushort)2092, prefix.SelectedPointer!.ClassId);
        Assert.Equal((ushort)2092, Assert.Single(prefix.SubNodes.Members).ClassId);
    }
}
