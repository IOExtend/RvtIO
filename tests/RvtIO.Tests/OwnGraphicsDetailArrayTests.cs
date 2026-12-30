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

    /// <summary>A file can store the count ahead of the step and the origin of the step ahead of its basis.</summary>
    [Theory]
    [InlineData(4, true, false)]
    [InlineData(4, false, true)]
    [InlineData(8, true, true)]
    public void TheCountAndTheStepAreReadWhereTheFileStoresThem(int width, bool countFirst, bool originFirst)
    {
        var array = Assert.Single(Capture(width, countFirst, originFirst, [1, 0, 0, 0, 1, 0, 0, 0, 1], [0, 0.5, 0])!);
        Assert.Equal(4, array.Value.Count);
        Assert.Equal(new[] { 0d, 0.5, 0d }, array.Value.Step);
    }

    /// <summary>The origin (1, 0, 0) and the rows Y, Z, X read basis first as no rotation and a step along X; the step rotates.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepThatRotatesIsNoTranslationWhateverTheOrderOfTheFile(bool originFirst) =>
        Assert.Null(Capture(8, false, originFirst, [0, 1, 0, 0, 0, 1, 1, 0, 0], [1, 0, 0]));

    private static Dictionary<int, (int Count, double[] Step)>? Capture(int width, bool countFirst, bool originFirst, double[] basis, double[] origin)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, false);
        wire.Info(0, 0, 0, 0u);
        wire.Pointer(uint.MaxValue, 2238);
        writer.Write(0u); // embedded pointer
        writer.Write(0u); // forbidden target
        writer.Write((ushort)0); // two flags
        if (countFirst) writer.Write(4);
        foreach (double value in originFirst ? [.. origin, .. basis] : basis.Concat(origin)) writer.Write(value);
        if (!countFirst) writer.Write(4);
        var c = Frame(stream.ToArray());
        List<(int, Func<List<SchemaField>, List<SchemaField>>)> edits = [];
        if (countFirst) edits.Add((1975, fields => [fields[1], fields[0]]));
        if (originFirst) edits.Add((78, fields => [fields[1], fields[0]]));
        using var scope = TfBlockDeserializer.UseFile(Layout(width, 0, [.. edits]), null);
        GRepParserV2.CaptureDetailArray(c, 2, 0);
        return c.DetailArrays;
    }

    private static GRepParserV2.Cur WalkInstanceInfo(int width, long symbol, bool extraDouble, FileLayout? layout, ElementIdMap? ids,
        double[]? stored = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, false);
        if (extraDouble) writer.Write(77.0);
        foreach (double value in stored ?? Placement) writer.Write(value);
        wire.Id(symbol);
        writer.Write(0u); // the document pointer: none
        byte[] info = stream.ToArray();
        var c = new GRepParserV2.Cur { D = info, Pos = 0, End = info.Length, RootClass = 2007 };
        c.Queue.AddRange([(1976, 500), (2238, 501)]);
        c.QueueLinks.AddRange([(-1, "m_subNodes"), (0, "m_instanceInfo")]);
        using var scope = layout == null ? null : TfBlockDeserializer.UseFile(layout, ids);
        GRepParserV2.WalkQueueItem(c, 1);
        Assert.Equal(info.Length, c.Pos);
        return c;
    }

    private static readonly double[] Placement = [1, 0, 0, 0, 1, 0, 0, 0, 1, 4, 5, 6];

    /// <summary>The symbol of a nested instance can have an identifier above 32 bits: it is known by its local key, which lies near the
    /// top of the integers. The same number stored as it is, or an identifier the file does not name, is a misread.</summary>
    [Theory]
    [InlineData(123L, 123)]
    [InlineData(4_294_967_419L, int.MaxValue)]
    [InlineData(4_294_967_420L, null)]
    [InlineData(2_000_000_000L, null)]
    [InlineData(2_000_000_001L, 2_000_000_001)] // a high number the element table holds
    public void ANestedInstanceNamesASymbolOfAnyIdentifierOfTheFile(long stored, int? key)
    {
        var ids = new ElementIdMap([new(4_294_967_419L, 4_294_967_419L, 0, 0, -1, 0), new(2_000_000_001L, 2_000_000_001L, 0, 0, -1, 0)]);

        var c = WalkInstanceInfo(8, stored, false, Layout(8), ids);

        Assert.Equal(key is int symbol ? [symbol] : [], c.Instances.Select(instance => instance.SymbolElemId));
        Assert.False(ids.TryGetKey(4_294_967_420L, out _)); // the walk gives no key to what it reads
    }

    /// <summary>A field the file stores ahead of the transform moves the transform as well as the symbol.</summary>
    [Theory]
    [InlineData(4, false, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, true)]
    [InlineData(4, true, true)]
    [InlineData(8, true, true)]
    public void ThePlacementOfANestedInstanceIsReadWhereTheFileStoresIt(int width, bool extraDouble, bool viewed)
    {
        var layout = !viewed ? null : extraDouble ? Layout(width, 0, Adds(2237, StoredField("m_scale", 7), "m_Trf")) : Layout(width);

        var instance = Assert.Single(WalkInstanceInfo(width, 123, extraDouble, layout, null).Instances);

        Assert.Equal(123, instance.SymbolElemId);
        Assert.Equal(Placement, instance.Transform);
    }

    /// <summary>A file can store the origin of a transform ahead of its basis: the placement still comes basis first.</summary>
    [Fact]
    public void ThePlacementOfANestedInstanceComesBasisFirstWhateverTheOrderOfTheFile()
    {
        double[] basis = [1, 0, 0, 0, 1, 0, 0, 0, 1], origin = [0, 0, 1];

        var c = WalkInstanceInfo(8, 123, false, Layout(8, 0, (78, fields => [fields[1], fields[0]])), null, [.. origin, .. basis]);

        Assert.Equal([.. basis, .. origin], Assert.Single(c.Instances).Transform);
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
