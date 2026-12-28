using System.Text;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Files of a few kilobytes whose class table is made to exhaust the stack or to keep a reader busy without end. The table is
/// refused like a damaged one, and a walk over items without bytes stops at its step budget.</summary>
public sealed class CraftedFileTests
{
    private const int NestingLimit = 64;

    private sealed class Table
    {
        private readonly MemoryStream _bytes = new();
        public int Next { get; private set; } = 12;

        public void U16(int value) => _bytes.Write(BitConverter.GetBytes((ushort)value));
        public void U32(int value) => _bytes.Write(BitConverter.GetBytes(value));
        public void Raw(params byte[] value) => _bytes.Write(value);
        public void Name(string value) { U16(value.Length); Raw(Encoding.ASCII.GetBytes(value)); }

        public int Add(string name, int baseId, params (string Name, byte Type, byte Mods, int Ref, int Fixed)[] fields)
        {
            U16(0); Name(name); U16(baseId); U32(1); U32(fields.Length);
            foreach (var f in fields)
            {
                U32(f.Name.Length); Raw(Encoding.ASCII.GetBytes(f.Name)); Raw(f.Type, f.Mods, 0, 0);
                if (f.Mods >> 4 == 1) U32(f.Fixed);
                if (f.Type == 0x0E && (f.Mods & 0x0F) == 0) U16(f.Ref);
            }
            U32(0);
            return Next++;
        }

        public byte[] ToArray() => [.. _bytes.ToArray(), .. new byte[8]];
    }

    private static (string, byte, byte, int, int) Scalar(string name, byte type) => (name, type, 0, 0, 0);
    private static (string, byte, byte, int, int) Held(string name, int id) => (name, 0x0E, 0, id, 0);
    private static (string, byte, byte, int, int) Counted(string name, int id) => (name, 0x0E, 0x50, id, 0);
    private static (string, byte, byte, int, int) Fixed(string name, int id, int count) => (name, 0x0E, 0x10, id, count);

    /// <summary>One class whose only field is a template of a template and so on, <paramref name="levels"/> deep.</summary>
    private static byte[] NestedTemplates(int levels)
    {
        var table = new Table();
        table.U16(0); table.Name("A"); table.U16(0); table.U32(1); table.U32(1); table.U32(1); table.Raw((byte)'f');
        for (int i = 0; i < levels; i++) { table.Raw(0x0D, 0, 0, 0); table.U32(1); table.Raw(0x20); }
        table.Raw(4, 0, 0, 0); table.U32(0);
        return table.ToArray();
    }

    /// <summary>A class whose base is defined in place, as is the base of that one, <paramref name="levels"/> deep.</summary>
    private static byte[] NestedDefinitions(int levels)
    {
        var table = new Table();
        table.U16(0); table.Name("A");
        for (int i = 0; i < levels; i++) { table.U16(0x8000 | (13 + i)); table.U16(0); table.Name("B"); }
        table.U16(0);
        for (int i = 0; i <= levels; i++) { table.U32(1); table.U32(0); table.U32(0); }
        return table.ToArray();
    }

    /// <summary>A class that holds the class before it by value, and so on, <paramref name="levels"/> deep.</summary>
    private static byte[] NestedValues(int levels)
    {
        var table = new Table();
        int id = table.Add("V", 0, Scalar("m_x", 4));
        for (int i = 0; i < levels; i++) id = table.Add("V", 0, Held("m_v", id));
        return table.ToArray();
    }

    public static TheoryData<string> Kinds => new() { "templates", "definitions", "values" };

    private static byte[] Nested(string kind, int levels) => kind switch
    {
        "templates" => NestedTemplates(levels),
        "definitions" => NestedDefinitions(levels),
        _ => NestedValues(levels),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void NestingIsReadUpToTheLimit(string kind)
    {
        Assert.NotNull(TfSchemaReader.TryParse(Nested(kind, NestingLimit)));
        var refused = Assert.Throws<FormatException>(() => TfSchemaReader.Parse(Nested(kind, NestingLimit + 1)));
        Assert.Contains("deeper than 64", refused.Message);
    }

    [Fact]
    public void NonStoredFieldsAreNotCountedAsHeldValues()
    {
        var table = new Table();
        int held = table.Add("V", 0, Scalar("m_x", 4));
        for (int i = 0; i < NestingLimit; i++) held = table.Add("V", 0, Held("m_v", held));
        table.U16(0); table.Name("Outer"); table.U16(0); table.U32(1); table.U32(1);
        table.U32(1); table.Raw((byte)'f'); table.Raw(0x0E, 0, 2, 0); table.U16(held); table.U32(0);

        var document = TfSchemaReader.Parse(table.ToArray());

        Assert.Contains(document.Classes, c => c.Name == "Outer");
    }

    /// <summary>The structured walk over a counted array of zero-byte items ends at its step budget: the crafted count is refused, while
    /// a count within the budget rewrites to the same bytes.</summary>
    [Fact]
    public void TheTranscoderStopsAZeroByteArrayAtItsStepBudget()
    {
        var schema = TfSchemaReader.Parse(ProjectTable("empty items"));
        int wall = schema.Classes.Single(c => c.Name == "Wall").Id;
        const long wallId = 9;
        byte[] Body(uint count) => [.. BitConverter.GetBytes((ushort)wall), .. BitConverter.GetBytes(wallId), .. BitConverter.GetBytes(count)];
        var transcoder = new R22Transcoder(schema, schema, 8);

        byte[] within = Body(0);
        Assert.Equal(within, transcoder.Payload(within, 0, within.Length, out var withinFailure));
        Assert.Null(withinFailure);

        byte[] crafted = Body(5_000_000);
        Assert.Null(transcoder.Payload(crafted, 0, crafted.Length, out var failure));
        Assert.Contains("step budget", failure);
    }

    /// <summary>Behind a blob that stops the walk, the next object is looked for at every position: a count of zero and the value the caller
    /// knows. When the items take no bytes, every wrong start reads millions of them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheScanBehindABlobEndsWhenItsStepsRunOut(bool endless)
    {
        var table = new Table();
        int empty = table.Add("Empty", 0), item = table.Add("Item", 0, endless ? Fixed("m_many", empty, 100_000) : Scalar("m_x", 4));
        int blob = table.Add("Blob", 0, Counted("m_blob", item)), tail = table.Add("Tail", 0, Counted("m_items", item), Scalar("m_value", 4));
        int shape = table.Add("Shape", 0, ("m_first", 0x0E, 1, 0, 0), ("m_second", 0x0E, 1, 0, 0));
        static byte[] Pointer(int tag) => [0xFF, 0xFF, 0xFF, 0xFF, .. BitConverter.GetBytes((ushort)tag)];
        byte[] between = endless ? [.. Enumerable.Range(0, 1000).SelectMany(_ => BitConverter.GetBytes(4_000_000))] : [.. Enumerable.Repeat((byte)0xFE, 40)];
        byte[] payload = [.. BitConverter.GetBytes((ushort)shape), .. Pointer(blob), .. Pointer(tail),
            .. BitConverter.GetBytes(int.MaxValue), .. between, .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(77)];
        var walker = new WideBlockWalker(TfSchemaReader.Parse(table.ToArray()), (declaring, field) => declaring.Name + "." + field.Name, []);

        var walk = Task.Run(() => walker.Run(payload, 0, payload.Length, shape, (w, _) => w.Captures.Any(c => c is { Key: "Tail.m_value", Integer: 77 })));

        Assert.True(await Task.WhenAny(walk, Task.Delay(TimeSpan.FromSeconds(60))) == walk, "still reading after a minute");
        Assert.Equal(endless, (await walk).Error is not null);
        Assert.Equal(endless ? 0 : 1, (await walk).Captures.Count(c => c.Key == "Tail.m_value"));
    }

    /// <summary>The table of a small project of wide element ids; <paramref name="kind"/> says how it is crafted.</summary>
    private static byte[] ProjectTable(string kind)
    {
        var table = new Table();
        int identifier = table.Add("Identifier", 0, Scalar("m_id64", 11));
        int elementId = table.Add("ElementId", 0, Held("m_id", identifier));
        int original = table.Add("OriginalElementId", 0, Scalar("m_id64", 11));
        int episode = table.Add("EpisodeId", 0, Scalar("m_id", 4));
        int partition = table.Add("PartitionId", 0, Scalar("m_id", 4));
        int empty = table.Add("Empty", 0), layer = empty;
        if (kind == "layers")
            for (int i = 0; i < 6; i++)
            {
                int inner = layer;
                layer = table.Add("Layer", 0, [.. Enumerable.Repeat(Held("m_l", inner), 400)]);
            }
        int history = table.Add("ElementHistory", 0,
            Held("m_originalElementId", kind switch { "holds itself" => table.Next, "layers" => layer, _ => original }),
            Held("m_creationDate", episode), Held("m_lastModificationDate", episode), Held("m_lastUserModificationDate", episode));
        int record = table.Add("ElemRec", 0, Held("m_history", history), Held("m_id", elementId), Held("m_OwningElementId", elementId),
            Held("m_partitionId", partition));
        table.Add("ElemTable", 0, Counted("m_elemArr", record));
        int info = table.Add("ElementRegenerationInfo", 0, Held("m_otherElementId", elementId), Scalar("m_otherInt64", 11), Scalar("m_nAtomType", 3));
        int pair = table.Add("std::pair< ElementRegenerationInfo, EpisodeId >", 0, Held("first", info), Held("second", episode));
        int regeneration = table.Add("ElementRegenHistory", 0, Counted("m_historyMap", pair));
        table.Add("ElementHeader", 0, Held("m_regenHistory", regeneration), Held("m_categroryId", elementId));
        int many = table.Add("Many", 0, Fixed("m_many", empty, 100_000));
        int element = table.Add("Element", 0, kind == "empty items" ? [Held("m_id", elementId), Counted("m_items", many)] : [Held("m_id", elementId)]);
        table.Add("Wall", element);
        table.Add("FamilyInstance", element, Held("m_masterSymbolId", elementId), Held("m_hostId", elementId));
        table.Add("FamilySymbol", element);
        foreach (string marker in new[] { "ContentMarker", "ContentKey", "SegmentMarker", "SegmentCheckback", "SignatureMarker" }) table.Add(marker, 0);
        return table.ToArray();
    }

    [Theory]
    [InlineData("holds itself")]
    [InlineData("layers")]
    public void ClassesThatHoldEachOtherWithoutEndAreRefused(string kind)
    {
        var refused = Assert.Throws<FormatException>(() => TfSchemaReader.Parse(ProjectTable(kind)));
        Assert.Contains("holds classes by value", refused.Message);
    }

    [Theory]
    [InlineData("templates", false)]
    [InlineData("definitions", false)]
    [InlineData("holds itself", false)]
    [InlineData("layers", false)]
    [InlineData("empty items", false)]
    [InlineData("empty items", true)]
    public async Task ASmallCraftedFileIsReadInBoundedTime(string kind, bool r22Layout)
    {
        byte[] intact = ProjectTable(kind == "empty items" ? kind : ""), crafted = kind switch
        {
            "templates" => NestedTemplates(200_000),
            "definitions" => NestedDefinitions(30_000),
            _ => ProjectTable(kind),
        };
        var classes = TfSchemaReader.Parse(intact).Classes;
        ushort Tag(string name) => (ushort)classes.Single(c => c.Name == name).Id;
        const long wall = 9;
        byte[] header = [.. BitConverter.GetBytes(Tag("ElementHeader")), .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(-2000011L)];
        byte[] body = [.. BitConverter.GetBytes(Tag("Wall")), .. BitConverter.GetBytes(wall), .. kind == "empty items" ? BitConverter.GetBytes(5_000_000) : []];
        byte[] elemTable = [.. BitConverter.GetBytes(Tag("ElemTable")), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(wall), .. new byte[12],
            .. BitConverter.GetBytes(wall), .. BitConverter.GetBytes(-1L), .. new byte[4]];
        static byte[] Paged(byte[] bytes) => RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(bytes));
        string path = Path.Combine(Path.GetTempPath(), "rvtio-crafted-" + Guid.NewGuid().ToString("N") + ".rvt");
        try
        {
            CoverageCensusTests.WriteFile(path,
                ("BasicFileInfo", RvtWriterTests.BuildBasicFileInfoBytes(2027)),
                ("Formats/Latest", Paged(crafted)),
                ("Global/ElemTable", Paged(elemTable)),
                ("Partitions/0", ElementCensusTests.Partition(Tag, 8, (false, [[new(wall, header)], [new(wall, body)], []]))));

            var read = Task.Run(() => RvtDocument.Open(path, new RvtReaderOptions { R22Layout = r22Layout }));

            Assert.True(await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(60))) == read, "still reading after a minute");
            Assert.Contains((await read).RawData.Elements, element => element.Id == wall);
        }
        finally { File.Delete(path); }
    }
}