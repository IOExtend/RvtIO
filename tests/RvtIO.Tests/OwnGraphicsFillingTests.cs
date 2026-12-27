using System.Reflection;
using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnGraphicsLayouts;

namespace RvtIO.Tests;

/// <summary>The record of a face's filling read from a file with its own class schema: it is brought to the Revit 2022 layout first,
/// so its GInfo, its pattern identifier and its class tag are the file's, and a placer without the scale of the pattern invents none.</summary>
public class OwnGraphicsFillingTests
{
    private const long HighHalf = 0x1_0000_0000L;
    private const int Face = 555;

    // [GInfo][face][placer][data pointer][pattern id][color][flags]
    private static byte[] Record(int width, bool categoryFirst, int shift, bool uvScale, bool dataPointer, int flags, uint color)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, categoryFirst, shift);
        long high = width == 8 ? HighHalf : 0;
        wire.Info(5, 0, high | 9, 0x88004u);
        writer.Write(Face);
        writer.Write(1d); // scale
        writer.Write(0.25d); // origin
        writer.Write(0.5d);
        writer.Write(0.6d); // direction
        writer.Write(0.8d);
        if (uvScale)
        {
            writer.Write(1d);
            writer.Write(1d);
        }
        writer.Write((byte)0); // mirrored
        writer.Write((byte)0); // placed draft
        if (dataPointer) wire.Pointer(uint.MaxValue, 1850);
        else writer.Write(0u);
        wire.Id(high | 17);
        writer.Write(color);
        writer.Write(flags);
        return stream.ToArray();
    }

    // The walk of a block calls it for every filling it meets; it is not reachable without a whole face.
    private static void CaptureFacePattern(GRepParserV2.Cur c) =>
        typeof(GRepParserV2).GetMethod("CaptureFacePattern", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [c, 1, 0]);

    private static GRepParserV2.Cur Frame(byte[] record)
    {
        var c = new GRepParserV2.Cur { D = record, Pos = record.Length, End = record.Length, RootClass = 2007 };
        c.Queue.Add((1589, Face));
        c.QueueLinks.Add((-1, "m_subNodes"));
        c.Queue.Add((2014, Face + 1));
        c.QueueLinks.Add((0, "m_pGFilling"));
        return c;
    }

    private static FileLayout LayoutOf(int width, bool categoryFirst, int shift, bool uvScale)
    {
        List<(int, Func<List<SchemaField>, List<SchemaField>>)> edits = [];
        if (categoryFirst) edits.Add(CategoryFirst);
        if (!uvScale) edits.Add(Drops(1855, "m_uvScale"));
        return Layout(width, shift, [.. edits]);
    }

    [Theory]
    [InlineData(4, false, 0, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, 0, true)]
    [InlineData(8, false, 0, true)]
    [InlineData(8, true, 0, true)]
    [InlineData(8, false, 5000, true)] // the class tag of the data pointer is the file's number
    public void APlacedPatternIsTakenFromTheRecordWhereverTheFileStoresItsParts(int width, bool categoryFirst, int shift, bool viewed)
    {
        byte[] record = Record(width, categoryFirst, shift, uvScale: true, dataPointer: true, flags: 9, color: 0x112233);
        var c = Frame(record);
        using var scope = viewed ? TfBlockDeserializer.UseFile(LayoutOf(width, categoryFirst, shift, true), null) : null;

        CaptureFacePattern(c);

        var placer = Assert.Single(c.FacePatternPlacers!);
        Assert.Equal((uint)Face, placer.Key);
        Assert.Equal((17, 0.25, 0.5, 0.6, 0.8, 0x112233), placer.Value);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void APlacerWithoutTheScaleOfThePatternGivesNoPlacedPattern(int width, bool categoryFirst)
    {
        byte[] record = Record(width, categoryFirst, 0, uvScale: false, dataPointer: true, flags: 9, color: 0x112233);
        var c = Frame(record);
        using var scope = TfBlockDeserializer.UseFile(LayoutOf(width, categoryFirst, 0, false), null);

        CaptureFacePattern(c);

        // no scale is invented: a placer that stores none would otherwise pass for one of unit scale
        Assert.Null(c.FacePatternPlacers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADetailFillIsReadFromARecordWhetherOrNotItStoresTheScaleOfThePattern(bool uvScale)
    {
        byte[] record = Record(8, false, 0, uvScale, dataPointer: true, flags: 8, color: 5);
        var c = Frame(record);
        using var scope = TfBlockDeserializer.UseFile(LayoutOf(8, false, 0, uvScale), null);

        CaptureFacePattern(c);

        var fill = Assert.Single(c.DetailFillCandidates!);
        Assert.Equal((0, 17, 5u, true), (fill.FaceIndex, fill.PatternId, fill.Color, fill.Masking));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASymbolFillWithoutADataPointerIsReadFromTheShorterRecord(bool categoryFirst)
    {
        byte[] record = Record(8, categoryFirst, 0, uvScale: true, dataPointer: false, flags: 4, color: 7);
        var c = Frame(record);
        using var scope = TfBlockDeserializer.UseFile(LayoutOf(8, categoryFirst, 0, true), null);

        CaptureFacePattern(c);

        var fill = Assert.Single(c.DetailFillCandidates!);
        Assert.Equal((0, 17, 7u, false), (fill.FaceIndex, fill.PatternId, fill.Color, fill.Masking));
    }

    [Fact]
    public void ARecordOfAnotherSizeIsNotReadAsAFilling()
    {
        byte[] record = Record(8, false, 0, uvScale: true, dataPointer: true, flags: 9, color: 0x112233);
        var c = Frame([.. record, 1, 2, 3, 4]);
        using var scope = TfBlockDeserializer.UseFile(LayoutOf(8, false, 0, true), null);

        CaptureFacePattern(c);

        Assert.Null(c.FacePatternPlacers);
        Assert.Null(c.DetailFillCandidates);
    }
}
