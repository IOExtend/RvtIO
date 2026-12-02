using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ImportedCadGraphicsTests
{
    [Fact]
    public void ACompleteCadSymbolKeepsGeometryAndTextInChildOrder()
    {
        byte[] bytes = BuildBlock();
        var state = new ParsingState();
        state.ElemClassIdx[40] = 2471; // MasterImportSymbol in the Revit 2022 table.
        BlockParser.ReadImportedCadSymbol(state, 40, bytes, 0, BitConverter.ToUInt32(bytes, 8));

        var items = state.ImportedCadGraphics[40];
        Assert.Collection(items,
            item =>
            {
                var line = Assert.IsType<ImportedCadGraphic.Path>(item);
                Assert.Equal(70, line.StyleId);
                Assert.Equal(new double[] { 1, 2, 0 }, line.Points[0]);
                Assert.Equal(new double[] { 3, 2, 0 }, line.Points[1]);
            },
            item =>
            {
                var text = Assert.IsType<ImportedCadGraphic.Text>(item);
                Assert.Equal("Ø detail", text.Value);
                Assert.Equal(126, text.Alignment);
                Assert.Equal(new double[] { 5, 6, 0 }, text.Point);
            },
            item =>
            {
                var triangle = Assert.IsType<ImportedCadGraphic.Path>(item);
                Assert.True(triangle.Filled);
                Assert.Equal(3, triangle.Points.Length);
            });
    }

    [Fact]
    public void ATruncatedCadSymbolContributesNoPartialGraphics()
    {
        byte[] bytes = BuildBlock();
        Assert.Null(GRepParserV2.ReadImportedCadGraphics(bytes[..^12], 0, BitConverter.ToUInt32(bytes, 8)));
    }

    private static byte[] BuildBlock()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(40u);
        writer.Write(0u);
        writer.Write(0u); // data size, written after the block
        writer.Write((ushort)2007); // GElement
        Info(-1);
        writer.Write(2);
        Pointer(2015, 1);
        Pointer(2037, 2);
        ZeroDoubles(12); // root and tight bounds
        writer.Write(0);
        writer.Write(0);

        Info(-1); // GFilter
        writer.Write(2);
        Pointer(1736, 3);
        Pointer(2056, 4);
        writer.Write(0); // conditions

        Info(71); // filled GPolyLine
        writer.Write(3);
        Point(0, 0);
        Point(1, 0);
        Point(0, 1);
        ZeroDoubles(6);
        writer.Write(true);

        Info(70); // GLine
        writer.Write(0d);
        writer.Write(2d);
        Point(1, 2);
        Point(1, 0);

        Info(72); // GText with one UniformTextFragment
        writer.Write(1);
        writer.Write(8);
        writer.Write(Encoding.Unicode.GetBytes("Ø detail"));
        writer.Write(0); // empty trimmed text
        writer.Write(0d);
        writer.Write(0);
        writer.Write(4);
        Point(1, 0);
        Point(0, 1);
        Point(5, 6);
        writer.Write(0.2d);
        ZeroDoubles(8);
        writer.Write(1d); // width scale
        writer.Write(126);
        writer.Write(75); // font ID
        writer.Write(1);
        writer.Write(1);
        writer.Write(0);
        writer.Write(false);
        writer.Write(false);
        writer.Write(false);
        writer.Write(0); // block footer
        uint size = checked((uint)output.Length - 16);
        output.Position = 8;
        writer.Write(size);
        return output.ToArray();

        void Info(int style)
        {
            writer.Write(0);
            writer.Write(0);
            writer.Write(style);
            writer.Write(0x00088004u);
        }

        void Pointer(ushort cls, int handle)
        {
            writer.Write(handle);
            writer.Write(cls);
        }

        void Point(double x, double y)
        {
            writer.Write(x);
            writer.Write(y);
            writer.Write(0d);
        }

        void ZeroDoubles(int count)
        {
            for (int i = 0; i < count; i++) writer.Write(0d);
        }
    }
}
