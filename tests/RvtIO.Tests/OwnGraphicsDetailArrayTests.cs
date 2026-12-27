using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnGraphicsLayouts;

namespace RvtIO.Tests;

/// <summary>The array of a repeating detail read from a file with its own class schema: the record starts with a GInfo of the file's
/// size, names its instance by the file's class tag, and may store an identifier of its own beside the forbidden target.</summary>
public class OwnGraphicsDetailArrayTests
{
    private const long HighHalf = 0x1_0000_0000L;

    // [GInfo][instance pointer 6][embedded pointer 4][forbidden target 4][two flags][step 96][count 4], with an identifier added
    // in front of or behind the forbidden target where the file has one (null: none).
    private static byte[] Record(int width, bool categoryFirst, int shift, string? tagAt)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, categoryFirst, shift);
        wire.Info(0, 0, 0, 0u);
        wire.Pointer(uint.MaxValue, 2238);
        writer.Write(0u); // embedded pointer
        if (tagAt == "before") wire.Id((width == 8 ? HighHalf : 0) | 77);
        writer.Write(0u); // forbidden target
        if (tagAt == "behind") wire.Id((width == 8 ? HighHalf : 0) | 77);
        writer.Write((byte)0);
        writer.Write((byte)0);
        foreach (double value in new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0.5, 0 }) writer.Write(value);
        writer.Write(4);
        return stream.ToArray();
    }

    private static GRepParserV2.Cur Frame(byte[] record)
    {
        var c = new GRepParserV2.Cur { D = record, Pos = record.Length, End = record.Length, RootClass = 2007 };
        int handle = 500;
        foreach (var (cls, parent) in new (ushort, int)[] { (2009, -1), (2009, 0), (1975, 1) })
        {
            c.Queue.Add((cls, handle));
            c.QueueLinks.Add((parent, "m_subNodes"));
            c.ObjectGInfo[handle++] = (0, 0, 0, 0);
        }
        return c;
    }

    [Theory]
    [InlineData(4, false, 0, null, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, 0, null, true)]
    [InlineData(8, false, 0, null, true)]
    [InlineData(8, true, 0, null, true)]
    [InlineData(8, false, 5000, null, true)] // the instance pointer names the file's class number
    [InlineData(8, false, 0, "before", true)]
    [InlineData(8, false, 0, "behind", true)]
    [InlineData(4, false, 0, "before", true)]
    public void TheCountAndTheStepAreReadFromARecordSizedAsTheFileStoresIt(int width, bool categoryFirst, int shift, string? tagAt, bool viewed)
    {
        byte[] record = Record(width, categoryFirst, shift, tagAt);
        var c = Frame(record);
        List<(int, Func<List<SchemaField>, List<SchemaField>>)> edits = [];
        if (categoryFirst) edits.Add(CategoryFirst);
        if (tagAt != null)
            edits.Add(Adds(1976, StoredField("m_tagId", 14, 0, 20), tagAt == "before" ? "m_forbiddenTarget" : "m_resolveSymInView"));
        using var scope = viewed ? TfBlockDeserializer.UseFile(Layout(width, shift, [.. edits]), null) : null;

        GRepParserV2.CaptureDetailArray(c, 2, 0);

        var array = Assert.Single(c.DetailArrays!);
        Assert.Equal(2, array.Key);
        Assert.Equal(4, array.Value.Count);
        Assert.Equal(new[] { 0d, 0.5, 0d }, array.Value.Step);
    }

    [Fact]
    public void ARecordOfThe2022SizeIsNotTakenWhereTheFileStoresAWiderGInfo()
    {
        // 132 bytes are the record of Revit 2022; a file whose GInfo is four bytes longer stores a longer one
        byte[] record = Record(4, false, 0, null);
        var c = Frame(record);
        using var scope = TfBlockDeserializer.UseFile(Layout(8), null);

        GRepParserV2.CaptureDetailArray(c, 2, 0);

        Assert.Null(c.DetailArrays);
    }
}
