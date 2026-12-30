using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnGraphicsLayouts;

namespace RvtIO.Tests;

/// <summary>The graphics of an imported CAD symbol read from a file with its own class schema: the style of every node is the
/// category of its GInfo, the font of a text is an identifier of the file's width stored where the file stores it, and the fill flag
/// of an arc lies behind a GInfo of the file's size.</summary>
public class OwnGraphicsCadTests
{
    private const long HighHalf = 0x1_0000_0000L;

    private static (int Class, Func<List<SchemaField>, List<SchemaField>> Edit) FontBeforeAlignment =>
        (2056, fields =>
        {
            var font = fields.Single(f => f.Name == "m_fontId");
            fields.Remove(font);
            fields.Insert(fields.FindIndex(f => f.Name == "m_textAlign"), font);
            return fields;
        });

    private static byte[] Block(int width, bool categoryFirst, bool fontFirst)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, categoryFirst);
        long high = width == 8 ? HighHalf : 0;
        Open(writer, 40);
        wire.Info(-1, 0, -1L, 0x00088004u);
        writer.Write(2);
        wire.Pointer(1, 2015);
        wire.Pointer(2, 2037);
        wire.Doubles(12); // root and tight bounds
        writer.Write(0);
        writer.Write(0);

        wire.Info(-1, 0, -1L, 0x00088004u); // GFilter
        writer.Write(3);
        wire.Pointer(3, 1736);
        wire.Pointer(4, 2056);
        wire.Pointer(5, 1974);
        writer.Write(0); // conditions

        wire.Info(71, 0, high | 71, 0x00088004u); // filled GPolyLine
        writer.Write(3);
        Point(0, 0);
        Point(1, 0);
        Point(0, 1);
        wire.Doubles(6);
        writer.Write(true);

        wire.Info(70, 0, high | 70, 0x00088004u); // GLine
        writer.Write(0d);
        writer.Write(2d);
        Point(1, 2);
        Point(1, 0);

        wire.Info(72, 0, high | 72, 0x00088004u); // GText
        writer.Write(1);
        writer.Write("Ø detail".Length);
        writer.Write(Encoding.Unicode.GetBytes("Ø detail"));
        writer.Write(0); // trimmed text
        writer.Write(0d); // extent
        writer.Write(0); // tab stop
        writer.Write(4); // fragment flags
        Point(1, 0);
        Point(0, 1);
        Point(5, 6);
        writer.Write(0.2d);
        writer.Write(1.2d);
        writer.Write(0d);
        writer.Write(0.5d);
        wire.Doubles(5);
        writer.Write(1d); // width scale
        if (fontFirst) wire.Id(high | 75);
        writer.Write(126);
        if (!fontFirst) wire.Id(high | 75);
        writer.Write(1);
        writer.Write(1);
        writer.Write(0);
        writer.Write(false);
        writer.Write(false);
        writer.Write(false);

        wire.Info(73, 0, high | 73, 0x00088004u); // GArc: end parameters, x and y vectors, radius, centre, fill flag
        writer.Write(0d);
        writer.Write(Math.PI / 2);
        Point(1, 0);
        Point(0, 1);
        writer.Write(2d);
        Point(1, 1);
        writer.Write(true);
        return Close(stream, writer);

        void Point(double x, double y)
        {
            writer.Write(x);
            writer.Write(y);
            writer.Write(0d);
        }
    }

    [Theory]
    [InlineData(4, false, false, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, false, true)]
    [InlineData(8, false, false, true)]
    [InlineData(8, true, false, true)]
    [InlineData(8, true, true, true)]
    public void StylesFontsAndTheFillFlagAreReadWhereAndAsWideAsTheFileStoresThem(int width, bool categoryFirst, bool fontFirst, bool viewed)
    {
        byte[] bytes = Block(width, categoryFirst, fontFirst);
        List<(int, Func<List<SchemaField>, List<SchemaField>>)> edits = [];
        if (categoryFirst) edits.Add(CategoryFirst);
        if (fontFirst) edits.Add(FontBeforeAlignment);
        using var scope = viewed ? TfBlockDeserializer.UseFile(Layout(width, 0, [.. edits]), null) : null;

        var items = GRepParserV2.ReadImportedCadGraphics(bytes, 0, BitConverter.ToUInt32(bytes, 8))!;

        var line = Assert.Single(items.OfType<ImportedCadGraphic.Path>(), p => !p.Filled);
        Assert.Equal(70, line.StyleId);
        Assert.Equal(new double[] { 1, 2, 0 }, line.Points[0]);
        var triangle = Assert.Single(items.OfType<ImportedCadGraphic.Path>(), p => p.Filled);
        Assert.Equal(71, triangle.StyleId);
        var text = Assert.Single(items.OfType<ImportedCadGraphic.Text>());
        Assert.Equal(72, text.StyleId);
        Assert.Equal("Ø detail", text.Value);
        Assert.Equal(126, text.Alignment);
        Assert.Equal(75, text.FontId);
        var arc = Assert.Single(items.OfType<ImportedCadGraphic.Arc>());
        Assert.Equal(73, arc.StyleId);
        Assert.Equal(2, arc.Curve.ArcRadius);
        Assert.True(arc.Filled);
    }
}
