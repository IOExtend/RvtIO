using System.Buffers.Binary;
using System.Text.Json;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using Cls = RvtIO.Tests.SchemaStreamEditorTests.Cls;
using NoRef = RvtIO.Tests.SchemaStreamEditorTests.NoRef;

namespace RvtIO.Tests;

/// <summary>The partition framing of schemas without a SignatureMarker class (Revit releases before 2018, measured on the
/// templates Autodesk installs for 2014 to 2016): the stream starts with 7 instead of 9, no block carries a signature, and a chain's declared size is its record sizes plus
/// 4 bytes per record. The streams are built here byte by byte; no Revit file is needed.</summary>
public class UnsignedPartitionFramingTests
{
    /// <summary>A class table whose ContentMarker has the class id of release 2016 (744), or an unlisted id one number later.
    /// <paramref name="signature"/> adds the SignatureMarker class, <paramref name="elementTable"/> the classes of Global/ElemTable with 4-byte ids.</summary>
    internal static FormatsSchema Schema(bool signature = false, bool elementTable = false, int markerShift = 0)
        => new(TfSchemaReader.Parse(SchemaBytes(signature, elementTable, markerShift)));

    private static byte[] SchemaBytes(bool signature = false, bool elementTable = false, int markerShift = 0)
    {
        var writer = new SchemaStreamEditorTests.Writer();
        for (int id = 12; id < 743 + markerShift; id++) writer.Top(new Cls("Filler" + id, new NoRef(), 1, [], []));
        foreach (string name in new[] { "ContentKey", "ContentMarker", "SegmentMarker", "SegmentCheckback" })
            writer.Top(new Cls(name, new NoRef(), 1, [], []));
        if (signature) writer.Top(new Cls("SignatureMarker", new NoRef(), 1, [], []));
        if (elementTable) RvtWriterTests.AddElemTableClasses(writer, wideIds: false);
        return writer.Build();
    }

    private static PartitionFraming.Tags UnsignedTags() => PartitionFraming.TagsOf(Schema(), allowUnsigned: true)!.Value;

    private sealed record Record(uint Owner, byte[] Body);

    /// <summary><paramref name="Anchored"/>, when set, replaces the channel-101 records of the block.</summary>
    private sealed record Block(bool Keyed, Record[] Records, bool Split = false, Record[]? Anchored = null);

    /// <summary>A partition stream. <paramref name="plusFour"/> declares each chain's size as its record sizes plus 4 per record;
    /// <paramref name="signed"/> writes the signature after every block's empty segment. A split block writes each chain as two
    /// segments, the second continuing the first. <paramref name="continuationCount"/> fills the upper bits of the segment flags.</summary>
    private static byte[] Stream(PartitionFraming.Tags tags, bool plusFour, bool signed, uint continuationCount, params Block[] blocks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(tags.Unsigned ? 7u : 9u);
        writer.Write(0u);
        for (int index = 0; index < blocks.Length; index++)
        {
            var block = blocks[index];
            writer.Write(tags.ContentMarker);
            writer.Write(block.Keyed ? uint.MaxValue : 0u);
            if (block.Keyed) writer.Write(tags.ContentKey);
            writer.Write((uint)block.Records.Length);
            if (block.Keyed) writer.Write([(byte)(index + 1), .. new byte[15]]);
            for (uint channel = 101; channel <= 103; channel++)
            {
                var records = channel == 101 ? block.Anchored ?? block.Records : block.Records;
                using var items = new MemoryStream();
                using (var item = new BinaryWriter(items, System.Text.Encoding.UTF8, leaveOpen: true))
                    foreach (var record in records)
                    {
                        item.Write(record.Owner);
                        if (channel != 101) item.Write(0x55u);
                        item.Write((uint)record.Body.Length);
                        item.Write(record.Body);
                        item.Write((uint)record.Body.Length);
                    }
                byte[] chain = items.ToArray();
                uint count = (uint)records.Length;
                uint size = (uint)records.Sum(r => r.Body.Length) + (plusFour ? 4 * count : 0);
                if (block.Split)
                {
                    int half = chain.Length / 2;
                    Segment(2, chain[..half], count, size);   // continues into the next
                    Segment(1, chain[half..], 0, 0);           // continues the previous
                }
                else Segment(0, chain, count, size);

                void Segment(uint mode, byte[] data, uint records, uint declared)
                {
                    byte[] member = GzipMember.Write(data);
                    uint stored = (uint)member.Length + 8;
                    writer.Write(tags.SegmentMarker);
                    writer.Write(continuationCount << 2 | mode);
                    writer.Write(records);
                    writer.Write(stored);
                    writer.Write(declared);
                    writer.Write(channel);
                    writer.Write(19u);
                    writer.Write(member);
                    writer.Write(tags.SegmentCheckback);
                    writer.Write(stored);
                }
            }
            writer.Write(tags.SegmentMarker);
            writer.Write(new byte[16]);
            if (signed)
            {
                writer.Write(tags.SignatureMarker);
                writer.Write(0u);
                writer.Write(0u);
            }
        }
        writer.Write(tags.ContentMarker);
        writer.Write(0u);
        writer.Write(uint.MaxValue);
        return stream.ToArray();
    }

    private static readonly Block[] Blocks =
    [
        new(false, [new(10, [1, 2, 3]), new(11, []), new(12, [4, 5, 6, 7, 8, 9, 10])], Split: true),
        new(true, [new(1, [11, 12])]),
    ];

    private static byte[] Unsigned(uint continuationCount = 100) => Stream(UnsignedTags(), plusFour: true, signed: false, continuationCount, Blocks);

    private static (bool Ok, string? Failure, List<PartitionFraming.Record> Records) Walk(byte[] raw, PartitionFraming.Tags tags)
    {
        var records = new List<PartitionFraming.Record>();
        bool ok = PartitionFraming.Walk(raw, tags, 4, r => records.Add(r with { Body = r.Body.ToArray(), Item = r.Item.ToArray() }), out var failure, out _);
        return (ok, failure, records);
    }

    [Theory]
    [InlineData(744, 123, 2016)]
    [InlineData(758, 123, 2017)]
    [InlineData(771, 123, 2018)]
    [InlineData(772, 123, 2019)]
    [InlineData(772, 4098, 2019)]    // marker and class count agree
    [InlineData(771, 4098, null)]    // marker of 2018, class count of 2019: unknown
    public void TheMarkersOf2016To2019NameTheirRelease(int marker, int classCount, int? expected)
        => Assert.Equal(expected, SchemaRelease.FromEvidence(marker, classCount));

    [Fact]
    public void ASchemaWithoutSignatureMarker_HasTheUnsignedFramingOnlyWhereItIsAskedFor()
    {
        var schema = Schema();
        Assert.Equal(2016, SchemaRelease.FromSchema(schema));
        Assert.Null(PartitionFraming.TagsOf(schema));
        var tags = PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value;
        Assert.True(tags.Unsigned);
        Assert.Equal(0, tags.SignatureMarker);
        Assert.Equal((744, 743), (tags.ContentMarker, tags.ContentKey));

        var signed = PartitionFraming.TagsOf(Schema(signature: true), allowUnsigned: true)!.Value;
        Assert.False(signed.Unsigned);
        Assert.Equal(signed, PartitionFraming.TagsOf(Schema(signature: true)));
        Assert.NotEqual(signed, tags with { SignatureMarker = signed.SignatureMarker });
    }

    [Theory]
    [InlineData(100u)]
    [InlineData(1u)]
    public void AnUnsignedStream_FramesEveryRecordOfEveryBlock(uint continuationCount)
    {
        var (ok, failure, records) = Walk(Unsigned(continuationCount), UnsignedTags());

        Assert.True(ok, failure);
        Assert.Equal(3 * 4, records.Count);
        Assert.Equal([10u, 11u, 12u], records.Where(r => r.Block == 0 && r.Channel == 102).Select(r => (uint)r.Owner));
        Assert.Equal(new byte[] { 4, 5, 6, 7, 8, 9, 10 }, records.Single(r => r.Owner == 12 && r.Channel == 103).Body.ToArray());
        Assert.Equal(new byte[] { 11, 12 }, records.Single(r => r.Block == 1 && r.Channel == 101).Body.ToArray());
        // the items lie end to end in the inflated stream
        long next = 0;
        foreach (var record in records)
        {
            Assert.Equal(next, record.Offset);
            next += record.Item.Length;
        }
    }

    [Fact]
    public void TheStreamedWalk_ReadsTheSameRecords()
    {
        byte[] raw = Unsigned();
        var expected = Walk(raw, UnsignedTags()).Records.Select(r => (r.Block, r.Channel, r.Owner, Body: Convert.ToHexString(r.Body.Span), r.Offset));
        var streamed = new List<(int, int, ulong, string, long)>();
        using var input = new MemoryStream(raw);
        Assert.True(PartitionFraming.WalkStream(input, UnsignedTags(), 4, r => streamed.Add((r.Block, r.Channel, r.Owner, Convert.ToHexString(r.Body.Span), r.Offset)),
            out var failure, out int blocks, streamRecords: true), failure);
        Assert.Equal(2, blocks);
        Assert.Equal(expected, streamed);
    }

    [Fact]
    public void TheTwoLayouts_AreNotTakenForEachOther()
    {
        var signedTags = PartitionFraming.TagsOf(Schema(signature: true))!.Value;
        byte[] signedStream = Stream(signedTags, plusFour: false, signed: true, 1, Blocks);
        Assert.True(Walk(signedStream, signedTags).Ok);

        // a stream of the older layout under a schema with SignatureMarker: the declared sizes do not match
        Assert.Equal("chain-counts", Walk(Stream(signedTags, plusFour: true, signed: false, 100, Blocks), signedTags).Failure);
        // a signed stream under the unsigned framing: the sizes do not match either
        Assert.Equal("chain-counts", Walk(Stream(UnsignedTags(), plusFour: false, signed: true, 1, Blocks), UnsignedTags()).Failure);
        // the sizes of the older layout with a signature behind the block: the signature is not a block
        var withSignature = Stream(UnsignedTags() with { SignatureMarker = signedTags.SignatureMarker }, plusFour: true, signed: true, 100, Blocks);
        Assert.Equal("content-marker", Walk(withSignature, UnsignedTags()).Failure);
        // the first number of the stream belongs to the layout
        byte[] wrongStart = Unsigned();
        wrongStart[0] = 9;
        Assert.Equal("format", Walk(wrongStart, UnsignedTags()).Failure);
        // sizes of the records alone and no signature
        Assert.Equal("chain-counts", Walk(Stream(UnsignedTags(), plusFour: false, signed: false, 100, Blocks), UnsignedTags()).Failure);
    }

    [Fact]
    public void TheReaderCutsAnUnsignedStreamByItsFraming_AndTheRoutingCensusWalksIt()
    {
        var schema = Schema(elementTable: true);
        var census = RecordRouting.Begin(schema, out var failure);
        Assert.Null(failure);
        Assert.True(census!.Tags.Unsigned);
        byte[] raw = Stream(census.Tags, plusFour: true, signed: false, 100, Blocks);

        Assert.True(RecordRouting.Collect(census, 0, raw, out failure), failure);
        Assert.Equal(3 * 3, census.Items.Count);
        Assert.Equal(1, census.KeyedRecords);

        var chunks = RvtFileReader.CutPartition(raw, (census.Tags, 4), new ChunkDecompressor(), out var stats, out failure, out var framed);
        Assert.Null(failure);
        Assert.Equal(9, framed!.Items.Count);
        Assert.Equal(stats.Members, chunks.Count);
        Assert.Equal(3 * 2 + 3, chunks.Count);   // the split block has two segments per chain
    }

    [Fact]
    public void AReadOfAFileWithTheOlderSchema_CutsItsPartitionByTheFraming()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
                using (var project = root.CreateStream("ProjectInformation")) project.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes()));
                using var partition = root.CreateStorage("Partitions").CreateStream("0");
                partition.Write(Unsigned());
            }
            var diagnostics = new StringWriter();
            new RvtFileReader(new RvtReaderOptions { DiagnosticOutput = diagnostics }).Read(path);
            Assert.Contains("Chunks: 9 segments of the exact framing", diagnostics.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] BlockBody(ushort cls)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(cls);
        writer.Write((ushort)0);
        return stream.ToArray();
    }

    private static void WriteElemTable(RootStorage root, FormatsSchema schema, params int[] ids)
    {
        var rec = schema.Get("ElemRec")!;
        int rowLength = ElemTableLayout.RowLength(schema)!.Value;
        using var table = new MemoryStream();
        using (var writer = new BinaryWriter(table))
        {
            writer.Write((ushort)schema.Get("ElemTable")!.Id);
            writer.Write((uint)ids.Length);
            foreach (int id in ids)
            {
                byte[] row = new byte[rowLength];
                void Put(string[] path, int value) => BinaryPrimitives.WriteInt32LittleEndian(
                    row.AsSpan(ElemTableLayout.Offset(schema, rec, path)!.Value), value);
                Put(["m_id"], id);
                Put(["m_history", "m_originalElementId"], id);
                Put(["m_history", "m_creationDate"], 0);
                Put(["m_history", "m_lastModificationDate"], 0);
                Put(["m_history", "m_lastUserModificationDate"], 0);
                Put(["m_partitionId"], 0);
                Put(["m_OwningElementId"], -1);
                writer.Write(row);
            }
            writer.Write((byte)0);
        }
        using var stream = root.CreateStorage("Global").CreateStream("ElemTable");
        stream.Write(PagedStreamCodec.Encode(new byte[8], table.ToArray()));
    }

    [Fact]
    public void AReadOfAnUnsignedFile_ExportsOnlyTheElementsOfItsProjectBlock()
    {
        const int project = 1001, familySymbol = 9001;
        var schema = Schema(elementTable: true);
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
                using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true)));
                WriteElemTable(root, schema, project);
                using var partition = root.CreateStorage("Partitions").CreateStream("0");
                byte[] body = BlockBody(0x0725);
                partition.Write(Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100,
                    new Block(false, [new((uint)project, body)]),
                    new Block(true, [new((uint)familySymbol, body)])));
            }
            var diagnostics = new StringWriter();
            var read = new RvtFileReader(new RvtReaderOptions { DiagnosticOutput = diagnostics }).Read(path);

            Assert.Contains("segments of the exact framing", diagnostics.ToString());
            Assert.Equal([project], read.Elements.Select(e => e.Id).Order());
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A record body holding the name-table entry of another element (see NameTableScanner).
    private static byte[] NameHolder(uint holder, uint target, string name)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(BlockBody(0x0725));
        writer.Write(new byte[40]); // the scan starts 40 bytes into a chunk
        writer.Write(1u);
        writer.Write(holder);
        writer.Write(Enumerable.Repeat((byte)0xFF, 28).ToArray());
        writer.Write(1u);
        writer.Write(target);
        writer.Write((uint)name.Length);
        writer.Write(System.Text.Encoding.Unicode.GetBytes(name));
        writer.Write(-2000011); // BuiltInCategory
        writer.Write(0u);
        writer.Write(new byte[16]);
        return stream.ToArray();
    }

    // The same name holder with the class tag of an ElementHeader (0x053C): the record is an anchor of the record scan.
    private static byte[] AnchoredNameHolder(uint holder, uint target, string name)
    {
        byte[] body = NameHolder(holder, target, name);
        body[0] = 0x3C;
        body[1] = 0x05;
        return body;
    }

    private static void WriteCollidingFile(string path, byte[] projectBody, byte[] familyBody, bool splitProject = false)
        => WriteProjectFile(path, 1001, exact: true,
            new Block(false, [new(1001, projectBody)], Split: splitProject),
            new Block(true, [new(1001, familyBody)]));

    private static void WriteProjectFile(string path, uint project, bool exact, params Block[] blocks)
    {
        var schema = Schema(elementTable: true);
        using var root = RootStorage.Create(path, OpenMcdf.Version.V3);
        using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
        using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
        using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true)));
        WriteElemTable(root, schema, (int)project);
        // Supply a history stream so strict exports check the partition read rather than a missing stream.
        byte[] history = new byte[127];
        history[0] = 0xA2;
        history[1] = 0x04;
        history[2] = 1;
        Guid.Parse("11111111-2222-3333-4444-555555555555").TryWriteBytes(history.AsSpan(38));
        history[106] = 1;
        Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee").TryWriteBytes(history.AsSpan(110));
        history[126] = 1;
        using (var historyStream = root.OpenStorage("Global").CreateStream("History"))
            historyStream.Write(PagedStreamCodec.Encode(new byte[8], history));
        using var partition = root.CreateStorage("Partitions").CreateStream("0");
        byte[] raw = Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100, blocks);
        if (!exact) BinaryPrimitives.WriteUInt32LittleEndian(raw, 9);
        partition.Write(raw);
    }

    // The element with the same id in the keyed block of a family is another element, and so is its name. The name scan runs
    // over the chunks in memory, over the chunks in scratch, or, for a scene, inside the record pass.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void AReadOfAnUnsignedFile_NamesItsElementsFromItsProjectBlockOnly(bool r22Layout, bool scratch, bool sceneOnly)
    {
        const uint project = 1001, holder = 5000;
        string? Name(byte[] projectBody, byte[] familyBody)
        {
            string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
            try
            {
                WriteCollidingFile(path, projectBody, familyBody);
                string? name = null;
                new RvtFileReader(new RvtReaderOptions
                {
                    R22Layout = r22Layout,
                    SceneOnly = sceneOnly,
                    CreatePartitionScratch = scratch ? () => new MemoryStream() : null,
                })
                { CaptureScratchExportFacts = state => name = state.ElementNameTable.GetValueOrDefault(project) }.Read(path);
                return name;
            }
            finally
            {
                File.Delete(path);
            }
        }

        byte[] plain = BlockBody(0x0725);
        Assert.Null(Name(plain, NameHolder(holder, project, "Family Name")));
        Assert.Equal("Project Name", Name(NameHolder(holder, project, "Project Name"), plain));
        Assert.Equal("Project Name", Name(NameHolder(holder, project, "Project Name"), NameHolder(holder, project, "Family Name")));
    }

    [Theory]
    [InlineData("--no-r22-layout", false)]
    [InlineData("--r22-layout", false)]
    [InlineData("--no-r22-layout", true)]
    [InlineData("--r22-layout", true)]
    public void AFullJsonExportOfAnUnsignedFile_NamesItsElementsFromItsProjectBlockOnly(string layout, bool splitProject)
    {
        const uint project = 1001, holder = 5000;
        string? Name(byte[] projectBody, byte[] familyBody)
        {
            string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
            string json = path + ".json";
            try
            {
                WriteCollidingFile(path, projectBody, familyBody, splitProject);
                Assert.Equal(0, global::Program.Main([path, "--json", json, "--json-full", layout, "--strict"]));
                using var document = JsonDocument.Parse(File.ReadAllBytes(json));
                var element = Assert.Single(document.RootElement.GetProperty("Elements").EnumerateArray(),
                    e => e.GetProperty("Id").GetUInt32() == project);
                return element.TryGetProperty("Name", out var name) ? name.GetString() : null;
            }
            finally
            {
                File.Delete(path);
                File.Delete(json);
            }
        }

        byte[] plain = BlockBody(0x0725);
        Assert.Null(Name(plain, NameHolder(holder, project, "Family Name")));
        Assert.Equal("Project Name", Name(NameHolder(holder, project, "Project Name"), plain));
    }

    // The ordinary channel-102 block and the channel-101 record name the same project element. An anchored record (see
    // RecordScan) gives its name only where the block gives none; a record without an anchor keeps its saved priority.
    [Theory]
    [InlineData(false, true, true, "Block Name")]
    [InlineData(true, true, true, "Block Name")]
    [InlineData(false, true, false, "Old Record Name")]
    [InlineData(false, false, true, "Record Name")]
    [InlineData(true, false, true, "Record Name")]
    [InlineData(false, false, false, "Record Name")]
    public void AReadOfAnUnsignedFile_NamesTheProjectElementByItsAnchoredAndOrdinaryRecords(bool r22Layout, bool anchored,
        bool block, string expected)
    {
        const uint project = 1001, holder = 5000;
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            var schema = Schema(elementTable: true);
            string recordName = anchored ? "Old Record Name" : "Record Name";
            byte[] record = anchored ? AnchoredNameHolder(holder, project, recordName) : NameHolder(holder, project, recordName);
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
                using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true)));
                WriteElemTable(root, schema, (int)project);
                using var partition = root.CreateStorage("Partitions").CreateStream("0");
                partition.Write(Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100,
                    new Block(false, block ? [new(project, NameHolder(holder, project, "Block Name"))] : [],
                        Anchored: [new(project, record)])));
            }
            var (_, state) = new RvtFileReader(new RvtReaderOptions { R22Layout = r22Layout }).ReadWithState(path);
            Assert.Equal(expected, state.ElementNameTable[project]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheReadThatKeepsItsState_NamesFromTheProjectBlockOnlyToo()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            WriteCollidingFile(path, BlockBody(0x0725), NameHolder(5000, 1001, "Family Name"));
            var (_, state) = new RvtFileReader(new RvtReaderOptions()).ReadWithState(path);
            Assert.False(state.ElementNameTable.ContainsKey(1001));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void AReadOfAnUnsignedFile_OnlyUsesProjectMarks(bool r22Layout, bool scratch, bool sceneOnly)
    {
        const int project = 1001;
        string? Mark(string? projectMark, string? familyMark)
        {
            string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
            try
            {
                WriteCollidingFile(path, MarkBody(projectMark), MarkBody(familyMark));
                var read = new RvtFileReader(new RvtReaderOptions
                {
                    R22Layout = r22Layout,
                    SceneOnly = sceneOnly,
                    CreatePartitionScratch = scratch ? () => new MemoryStream() : null,
                }).Read(path);
                var element = Assert.Single(read.Elements);
                Assert.Equal(project, element.Id);
                var mark = element.Parameters.SingleOrDefault(p => p.Id == (int)BuiltInParameter.ALL_MODEL_MARK);
                return mark?.Value as string;
            }
            finally
            {
                File.Delete(path);
            }
        }

        Assert.Null(Mark(null, null));
        Assert.Equal("Project Mark", Mark("Project Mark", null));
        Assert.Null(Mark(null, "Family Mark"));
        Assert.Equal("Project Mark", Mark("Project Mark", "Family Mark"));

        static byte[] MarkBody(string? mark)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(BlockBody(0x0725));
            if (mark != null)
            {
                writer.Write((int)BuiltInParameter.ALL_MODEL_MARK);
                writer.Write(mark.Length);
                writer.Write(System.Text.Encoding.Unicode.GetBytes(mark));
            }
            return stream.ToArray();
        }
    }

    // A partition that the unsigned framing does not verify is read by its chunks. An unrelated framed partition with no name must
    // not change the name the chunks give (the chunk holding the anchored record is demoted in both files alike).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadOfAMixedFile_KeepsTheNameOfAFallbackPartitionWhateverTheFramedPartition(bool framedPartition)
    {
        const uint project = 1001, holder = 5000, other = 2002;
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            var schema = Schema(elementTable: true);
            var signed = PartitionFraming.TagsOf(Schema(signature: true))!.Value;
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
                using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true)));
                WriteElemTable(root, schema, (int)project);
                var partitions = root.CreateStorage("Partitions");
                if (framedPartition)
                    using (var framed = partitions.CreateStream("0"))
                        framed.Write(Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100,
                            new Block(false, [new(other, BlockBody(0x0725))])));
                using var fallback = partitions.CreateStream("1");
                fallback.Write(Stream(signed, plusFour: false, signed: true, 100,
                    new Block(false, [new(project, NameHolder(holder, project, "Plain Name"))],
                        Anchored: [new(project, AnchoredNameHolder(holder, project, "Anchored Name"))])));
            }
            var (_, state) = new RvtFileReader(new RvtReaderOptions()).ReadWithState(path);
            Assert.Equal("Plain Name", state.ElementNameTable.GetValueOrDefault(project));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The anchor status is that of the segment, as for a partition read by its chunks: a name holder that shares its channel-101
    // segment with an anchored record gives its name only where the channel-102 block gives none.
    [Theory]
    [InlineData(false, false, "Record Name")]
    [InlineData(true, false, "Block Name")]
    [InlineData(true, true, "Block Name")]
    public void AReadOfAnUnsignedFile_ClassifiesARecordByTheAnchorStatusOfItsSegment(bool anchoredNeighbour, bool scratch,
        string expected)
    {
        const uint project = 1001, holder = 5000, other = 2002;
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            var schema = Schema(elementTable: true);
            byte[] neighbour = BlockBody(anchoredNeighbour ? (ushort)0x053C : (ushort)0x0725);
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
                using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true)));
                WriteElemTable(root, schema, (int)project, (int)other);
                using var partition = root.CreateStorage("Partitions").CreateStream("0");
                partition.Write(Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100,
                    new Block(false, [new(other, BlockBody(0x0725)), new(project, NameHolder(holder, project, "Block Name"))],
                        Anchored: [new(other, neighbour), new(project, NameHolder(holder, project, "Record Name"))])));
            }
            var diagnostics = new StringWriter();
            var read = new RvtFileReader(new RvtReaderOptions
            {
                DiagnosticOutput = diagnostics,
                CreatePartitionScratch = scratch ? () => new MemoryStream() : null,
            }).Read(path);

            Assert.Contains("segments of the exact framing", diagnostics.ToString());
            Assert.Equal(expected, Assert.Single(read.Elements, e => e.Id == project).Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The Global streams follow the partition chunks within each group: what has no record anchor gives names and BIP strings
    // first, whatever an unrelated framed partition does.
    [Theory]
    [InlineData(false, false, "Fallback")]
    [InlineData(true, false, "Fallback")]
    [InlineData(false, true, "Global")]
    [InlineData(true, true, "Global")]
    public void AReadOfAMixedFile_ReadsAnOrdinaryGlobalChunkBeforeAnAnchoredFallbackChunk(bool framedPartition,
        bool anchoredFallback, string expected)
    {
        const uint project = 1001, holder = 5000, other = 2002;
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            var schema = Schema(elementTable: true);
            var signed = PartitionFraming.TagsOf(Schema(signature: true))!.Value;
            byte[] name = NameHolder(holder, project, "Fallback Name");
            if (anchoredFallback) name = AnchoredNameHolder(holder, project, "Fallback Name");
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2016));
                using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true)));
                WriteElemTable(root, schema, (int)project);
                // Global streams under 100 bytes are not read, so the holder follows bytes that do not compress.
                byte[] filler = new byte[200];
                new Random(1).NextBytes(filler);
                using (var global = root.OpenStorage("Global").CreateStream("Latest"))
                    global.Write(PagedStreamCodec.Encode([],
                        [.. MarkStringBlock(project, "Global Mark"), .. filler, .. NameHolder(holder, project, "Global Name")]));
                var partitions = root.CreateStorage("Partitions");
                if (framedPartition)
                    using (var framed = partitions.CreateStream("0"))
                        framed.Write(Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100,
                            new Block(false, [new(other, BlockBody(0x0725))])));
                using var fallback = partitions.CreateStream("1");
                // The record header and this body make a string block for the BIP string collector, which reads it as the first one.
                byte[] strings = MarkStringBlock(project, "Fallback Mark")[8..];
                fallback.Write(Stream(signed, plusFour: false, signed: true, 100,
                    new Block(false, [new(project, BlockBody(0x0725))], Anchored: [new(project, strings), new(project, name)])));
            }
            // Only the public read appends the Global streams to the chunks.
            string? givenName = null, mark = null;
            new RvtFileReader(new RvtReaderOptions())
            {
                CaptureScratchExportFacts = state =>
                {
                    givenName = state.ElementNameTable.GetValueOrDefault(project);
                    mark = state.BipKeyedStrings.GetValueOrDefault(project)?.GetValueOrDefault((int)BuiltInParameter.ALL_MODEL_MARK);
                },
            }.Read(path);
            Assert.Equal(expected + " Name", givenName);
            Assert.Equal(expected + " Mark", mark);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true, "Project Mark", false)]
    [InlineData(false, "Project Mark", false)]
    [InlineData(true, "Short", false)]
    [InlineData(true, null, true)]
    [InlineData(true, "Project Mark", true)]
    public void AFullJsonExport_ReadsChannel101MarksFromProjectItems(bool exact, string? expected, bool keyed)
    {
        const uint project = 1001;
        const int bip = (int)BuiltInParameter.ALL_MODEL_MARK;
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        string json = path + ".json";
        try
        {
            byte[] plain = BlockBody(0x0725);
            // The framing's owner and length supply the first two words of the string block.
            Block ProjectBlock(bool family, string? mark) => new(family, [new(project, plain)],
                Anchored: [new(project, mark is null ? plain : MarkStringBlock(project, mark)[8..])]);
            var block = ProjectBlock(false, expected);
            WriteProjectFile(path, project, exact, keyed ? [block, ProjectBlock(true, "Family Mark")] : [block]);

            Assert.Equal(0, global::Program.Main([path, "--json", json, "--json-full", "--strict"]));
            using var document = JsonDocument.Parse(File.ReadAllBytes(json));
            var output = Assert.Single(document.RootElement.GetProperty("Elements").EnumerateArray(),
                e => e.GetProperty("Id").GetUInt32() == project);
            string? mark = output.TryGetProperty("Parameters", out var parameters)
                && parameters.TryGetProperty(bip.ToString(System.Globalization.CultureInfo.InvariantCulture), out var value)
                ? value.GetString() : null;
            Assert.Equal(expected, mark);

            foreach (bool scratch in new[] { false, true })
            {
                var diagnostics = new StringWriter();
                var read = new RvtFileReader(new RvtReaderOptions
                {
                    DiagnosticOutput = diagnostics,
                    CreatePartitionScratch = scratch ? () => new MemoryStream() : null,
                }).Read(path);
                Assert.Equal(exact, diagnostics.ToString().Contains("segments of the exact framing", StringComparison.Ordinal));
                var element = Assert.Single(read.Elements, e => e.Id == project);
                Assert.Equal(expected, element.Parameters.SingleOrDefault(p => p.Id == bip)?.Value as string);
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(json);
        }
    }

    // [element][0][size][0][BIP][length][text][size]
    private static byte[] MarkStringBlock(uint project, string value)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        uint size = (uint)(value.Length * 2 + 12);
        writer.Write(project);
        writer.Write(0u);
        writer.Write(size);
        writer.Write(0u);
        writer.Write((int)BuiltInParameter.ALL_MODEL_MARK);
        writer.Write(value.Length);
        writer.Write(System.Text.Encoding.Unicode.GetBytes(value));
        writer.Write(size);
        return stream.ToArray();
    }

    // A name that only the keyed block of a family gives, on an element id the project reuses, is no name of the project element:
    // Element.Name stays empty in memory and in partition scratch, and the project block's name wins when there is one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadOfAnUnsignedFile_NamesTheReturnedElementOnlyFromItsProjectBlock(bool scratch)
    {
        const uint project = 1001, holder = 5000;
        string? Name(byte[] projectBody, byte[] familyBody)
        {
            string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
            try
            {
                WriteCollidingFile(path, projectBody, familyBody);
                var read = new RvtFileReader(new RvtReaderOptions
                {
                    CreatePartitionScratch = scratch ? () => new MemoryStream() : null,
                }).Read(path);
                return Assert.Single(read.Elements, e => e.Id == project).Name;
            }
            finally
            {
                File.Delete(path);
            }
        }

        byte[] plain = BlockBody(0x0725);
        Assert.Null(Name(plain, NameHolder(holder, project, "Family Name")));
        Assert.Equal("Project Name", Name(NameHolder(holder, project, "Project Name"), NameHolder(holder, project, "Family Name")));
        Assert.Equal("Project Name", Name(NameHolder(holder, project, "Project Name"), plain));
    }

    // A file of several increments loses the copies that are not current before it is read.
    [Fact]
    public void AFramingPrunedOfStaleCopies_IsStillTheUnsignedOne()
    {
        var frame = new PartitionFraming.Framed([[1, 2, 3, 4]], [], 4) { Unsigned = true };
        Assert.True(RecordRouting.OnPruned(frame, [], [(0, 4)]).Unsigned);
    }

    [Fact]
    public void AnUnlistedMarkerWithoutASavingYear_StillCutsTheUnsignedStreamByTheDeclaredIdWidth()
    {
        var schema = Schema(elementTable: true, markerShift: 1);
        Assert.Null(SchemaRelease.FromSchema(schema));
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-unsigned-{Guid.NewGuid():N}.rvt");
        try
        {
            using (var root = RootStorage.Create(path, OpenMcdf.Version.V3))
            {
                using (var info = root.CreateStream("BasicFileInfo")) info.Write(RvtWriterTests.BuildBasicFileInfoBytes(null));
                using (var projectInfo = root.CreateStream("ProjectInformation")) projectInfo.Write([1, 2, 3, 4]);
                using (var latest = root.CreateStorage("Formats").CreateStream("Latest")) latest.Write(PagedStreamCodec.Encode([], SchemaBytes(elementTable: true, markerShift: 1)));
                WriteElemTable(root, schema, 1001);
                using var partition = root.CreateStorage("Partitions").CreateStream("0");
                byte[] body = BlockBody(0x0725);
                partition.Write(Stream(PartitionFraming.TagsOf(schema, allowUnsigned: true)!.Value, plusFour: true, signed: false, 100,
                    new Block(false, [new(1001, body)])));
            }
            var diagnostics = new StringWriter();
            var read = new RvtFileReader(new RvtReaderOptions { DiagnosticOutput = diagnostics }).Read(path);

            Assert.Contains("Chunks: 3 segments of the exact framing", diagnostics.ToString());
            Assert.Equal([1001], read.Elements.Select(e => e.Id).Order());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MutatedAndTruncatedUnsignedStreams_AreRejectedWithAReason()
    {
        byte[] clean = Unsigned();
        var tags = UnsignedTags();
        var random = new Random(2016);
        int rejected = 0;
        for (int round = 0; round < 2000; round++)
        {
            byte[] raw = (byte[])clean.Clone();
            for (int flips = random.Next(1, 4); flips > 0; flips--) raw[random.Next(raw.Length)] = (byte)random.Next(256);
            bool ok = PartitionFraming.Walk(raw, tags, 4, _ => { }, out var failure, out _);
            Assert.True(ok || failure != null);
            if (!ok) rejected++;
        }
        Assert.True(rejected > 1000, $"{rejected} of 2000 rejected");
        for (int length = 0; length < clean.Length; length++)
        {
            bool ok = PartitionFraming.Walk(clean[..length], tags, 4, _ => { }, out var failure, out _);
            Assert.False(ok, $"cut at {length}");
            Assert.NotNull(failure);
        }
    }
}
