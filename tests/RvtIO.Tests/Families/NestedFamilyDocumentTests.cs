using System.Text;
using OpenMcdf;
using RvtIO.Families;
using RvtIO.Meshes;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;

namespace RvtIO.Tests.Families;

/// <summary>A family loaded into a family file keeps its whole document in a block of the partitions other than 0, and the
/// records of the host are block 0: the reader can be asked for the document of the loaded family.</summary>
public class NestedFamilyDocumentTests
{
    // The cast-iron bend ADSK_ДетальЧугуннаяБезраструбная_Отвод loads the clamp families Norma Rapid and Kombi Grip. Kombi Grip
    // Kralle is the loaded family whose document is block 2 (its Family record 8459142 is the owner of the document), with
    // one extrusion, 8459688.
    private const long KombiGripFamily = 8459142;
    private const int KombiGripBlock = 2, KombiGripExtrusion = 8459688;

    private sealed class SchemaWriter
    {
        private readonly MemoryStream _s = new();
        public int Next { get; private set; } = 12;

        public int Add(string name, int baseId, params (string Name, byte Type, byte Mods, int Ref)[] fields)
        {
            int id = Next++;
            U16(0); U16((ushort)name.Length); Bytes(name);
            U16((ushort)baseId); U32(1); U32((uint)fields.Length);
            foreach (var f in fields)
            {
                U32((uint)f.Name.Length); Bytes(f.Name);
                _s.WriteByte(f.Type); _s.WriteByte(f.Mods); U16(0);
                if (f.Type == 0x0E && (f.Mods & 0x0F) == 0) U16((ushort)f.Ref);
            }
            U32(0);
            return id;
        }

        public byte[] ToArray() => [.. _s.ToArray(), 0, 0, 0, 0, 0, 0, 0, 0];
        private void U16(ushort v) => _s.Write(BitConverter.GetBytes(v));
        private void U32(uint v) => _s.Write(BitConverter.GetBytes(v));
        private void Bytes(string s) => _s.Write(Encoding.ASCII.GetBytes(s));
    }

    private static (string, byte, byte, int) Ref(string name, int cls) => (name, 0x0E, 0, cls);
    private static (string, byte, byte, int) Scalar(string name, byte type) => (name, type, 0, 0);
    private static (string, byte, byte, int) Array(string name, int cls) => (name, 0x0E, 0x50, cls);

    private static byte[] BuildWideSchema()
    {
        var w = new SchemaWriter();
        int identifier = w.Add("Identifier", 0, Scalar("m_id64", 11));
        int elementId = w.Add("ElementId", 0, Ref("m_id", identifier));
        int original = w.Add("OriginalElementId", 0, Scalar("m_id64", 11));
        int episode = w.Add("EpisodeId", 0, Scalar("m_id", 4));
        int partition = w.Add("PartitionId", 0, Scalar("m_id", 4));
        int history = w.Add("ElementHistory", 0, Ref("m_originalElementId", original), Ref("m_creationDate", episode),
            Ref("m_lastModificationDate", episode), Ref("m_lastUserModificationDate", episode));
        int rec = w.Add("ElemRec", 0, Ref("m_history", history), Ref("m_id", elementId), Ref("m_OwningElementId", elementId),
            Ref("m_partitionId", partition));
        w.Add("ElemTable", 0, Array("m_elemArr", rec));
        int info = w.Add("ElementRegenerationInfo", 0, Ref("m_otherElementId", elementId), Scalar("m_otherInt64", 11),
            Scalar("m_nAtomType", 3));
        int pair = w.Add("std::pair< ElementRegenerationInfo, EpisodeId >", 0, Ref("first", info), Ref("second", episode));
        int regen = w.Add("ElementRegenHistory", 0, Array("m_historyMap", pair));
        w.Add("ElementHeader", 0, Ref("m_regenHistory", regen), Ref("m_categroryId", elementId));
        int element = w.Add("Element", 0, Ref("m_id", elementId));
        w.Add("Wall", element);
        w.Add("ADocument", 0, Ref("m_ownerFamilyId", elementId), Ref("m_ownerFamilyContainingGroupId", elementId));
        foreach (string marker in new[] { "ContentMarker", "ContentKey", "SegmentMarker", "SegmentCheckback", "SignatureMarker" })
            w.Add(marker, 0);
        return w.ToArray();
    }

    private static byte[] Paged(byte[] bytes) => PageCodec.EncodePadded(GzipMember.Write(bytes));

    /// <summary>A family file of the wide layout whose table rows all fit 32 bits, with a keyed block of a loaded family
    /// whose record owner is <paramref name="keyedOwner"/> (and, when given, a listed table row without a project record).</summary>
    private static string BuildWideFamilyFixture(string path, long keyedOwner, long listedCollision = -1)
    {
        byte[] schemaBytes = BuildWideSchema();
        var schema = FileSchema.Parse(schemaBytes)!;
        ushort Tag(string name) => (ushort)schema.ByName(name)!.Id;
        int table = schema.ByName("ElemTable")!.Id;
        byte[] Id(long id) => BitConverter.GetBytes(id);
        byte[] HeaderBody(long category) => [.. BitConverter.GetBytes(Tag("ElementHeader")), .. BitConverter.GetBytes(0u), .. Id(category)];

        var tableBytes = new MemoryStream();
        tableBytes.Write(BitConverter.GetBytes((ushort)table));
        var rows = new List<long> { 70, 71 };
        if (listedCollision >= 0) rows.Add(listedCollision);
        tableBytes.Write(BitConverter.GetBytes((uint)rows.Count));
        foreach (long id in rows)
        {
            tableBytes.Write(Id(id)); tableBytes.Write(new byte[12]);
            tableBytes.Write(Id(id)); tableBytes.Write(Id(-1)); tableBytes.Write(new byte[4]);
        }
        tableBytes.Write(new byte[24]);

        var latest = new MemoryStream();
        latest.Write(BitConverter.GetBytes(Tag("ADocument")));
        latest.Write(Id(70)); latest.Write(Id(-1));

        var projectRecs = new[]
        {
            new ElementCensusTests.Rec(70, HeaderBody(-2000011)),
            new ElementCensusTests.Rec(71, HeaderBody(-2000011)),
        };
        var keyedRecs = new[] { new ElementCensusTests.Rec((ulong)keyedOwner, HeaderBody(-2000011)) };
        var blocks = new (bool Keyed, ElementCensusTests.Rec[][] Channels)[]
        {
            (false, [projectRecs, [], []]),
            (true, [keyedRecs, [], []]),
        };
        byte[] partition = ElementCensusTests.Partition(Tag, 8, blocks);

        CoverageCensusTests.WriteFile(path,
            ("BasicFileInfo", RvtWriterTests.BuildBasicFileInfoBytes(2024)),
            ("Formats/Latest", Paged(schemaBytes)),
            ("Global/Latest", PagedStreamCodec.Encode(new byte[8], latest.ToArray())),
            ("Global/ElemTable", PagedStreamCodec.Encode(new byte[8], tableBytes.ToArray())),
            ("PartAtom", []),
            ("Partitions/0", partition));
        return path;
    }

    // Source ids that fit 32 bits keep discovery enabled: the keyed record of the loaded family is built apart.
    [Theory]
    [InlineData(0x4B1L)] // 1201
    [InlineData(0x4B0L)] // 1200
    public void ALoadedFamilyBlockWithANarrowSourceIdIsBuiltApart(long sourceId)
    {
        string path = BuildWideFamilyFixture(TestFiles.Scratch($"narrow-family-id-{Guid.NewGuid():N}.rfa"), sourceId);

        var info = new RvtFileReader(new RvtReaderOptions { R22Layout = true }).Read(path);

        Assert.Equal(70, info.FamilyOwnerId);
        var loaded = Assert.Single(info.LoadedFamilyElements!);
        Assert.Equal((int)sourceId, loaded.Id);
        Assert.True(loaded.IsDiscovered);
        Assert.DoesNotContain(info.Elements, element => element.Id == (int)sourceId);
    }

    // The rewrite consumes every record of the stream. A source id beyond 32 bits must not become its low word: 1201
    // would be built as a discovered loaded-family element, 1200 would be taken for the listed key.
    [Theory]
    [InlineData(0x1_0000_04B1L, -1L)]
    [InlineData(0x1_0000_04B0L, 1200L)]
    public void ALoadedFamilyBlockWithAWideSourceIdIsNotBuiltAsItsLowWord(long sourceId, long listed)
    {
        string path = BuildWideFamilyFixture(TestFiles.Scratch($"wide-family-id-{Guid.NewGuid():N}.rfa"), sourceId, listed);
        var reader = new RvtFileReader(new RvtReaderOptions { R22Layout = true });

        var info = reader.Read(path);

        bool lowListed = listed >= 0;
        uint low = (uint)sourceId;
        Assert.Equal(70, info.FamilyOwnerId);
        Assert.Null(info.LoadedFamilyElements);
        Assert.DoesNotContain(reader.LastParsingState!.Records.Keys, id => id == low);
        Assert.DoesNotContain(reader.LastParsingState.HeaderCategories.Keys, id => id == low);
        Assert.All(info.Elements.Where(element => element.Id is 70 or 71),
            element => Assert.Equal(-2000011, element.CategoryId));
        if (lowListed)
        {
            var listedElement = info.Elements.Single(element => element.Id == (int)low);
            Assert.Null(listedElement.CategoryId);
            Assert.NotEqual(-2000011, listedElement.CategoryId);
        }
        else
        {
            Assert.DoesNotContain(info.Elements, element => element.Id == (int)low);
        }
    }

    [SkippableFact]
    public void TheDocumentOfALoadedFamilyIsReadFromItsBlock()
    {
        string path = TestFiles.FindRelative("families/cast-iron-bend.rfa");
        var document = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true });
        using var root = RootStorage.OpenRead(path);

        var nested = FamilyRecordReader.Read(root, document.RawData, null, KombiGripFamily, null, KombiGripBlock);

        Assert.True(nested.Types is { Types.Count: > 0 }, nested.TypesError);
        // Only the elements of this document: the elements of the other loaded families and the symbols of the host are not.
        var fact = Assert.Single(nested.Elements);
        Assert.Equal(KombiGripExtrusion, fact.ElementId);
        Assert.Equal("ExtrusionElem", fact.ClassName);
        Assert.True(fact.IsForm);
        // Its own flags (0x603E) do not show it at the Fine detail level, so it is not a shape to recompute.
        Assert.False(fact.ShownInFine);
        var records = Assert.IsType<FamilyRecords>(nested.Records);
        Assert.NotEmpty(records.Lines);
        Assert.Empty(records.Extrusions);
        Assert.Empty(records.UnsupportedContent);
        // The host stays what it was: the block 0 read of its own owner.
        Assert.Empty(FamilyRecordReader.Read(root, document.RawData, null, document.FamilyOwnerId!.Value, null).Elements
            .Where(fact => fact.ElementId == KombiGripExtrusion));
    }

    // A family of Revit 2021 read in the 2022 layout computes the types that show the families loaded into it. The elements it
    // lists stay those of its table: the many elements of the loaded families would change what the rules over all the
    // elements make of the host's own ones.
    [SkippableFact]
    public void AFamilyOfAnotherReleaseComputesTheTypesOfItsLoadedFamilies()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/loaded-forms-2021.rfa"),
            new RvtReaderOptions { R22Layout = true });

        Assert.DoesNotContain(document.RawData.Elements, element => element.IsDiscovered);
        Assert.All(Enumerable.Range(0, document.RawData.Family!.Types!.Types.Count),
            index => Assert.Null(ElementMeshes.ComputeFamilyType(document, index).Refusal));
    }

    // A loaded assembly can place only parts without forms, which just schedules list. With the documents of the loaded
    // families read, an instance of it is known to draw nothing, so it is no gap in the shape.
    [SkippableFact]
    public void AnAssemblyOfAnotherReleaseThatDrawsNothingIsNoGap()
    {
        var document = RvtDocument.Open(TestFiles.FindRelative("families/empty-assembly-2021.rfa"),
            new RvtReaderOptions { R22Layout = true });

        Assert.Empty(ElementMeshes.Extract(document).FamilyGaps);
    }

    // So does a family of a release that stores 64-bit ids: its types have the faces those of the same family of 2023 have, and
    // the elements it lists stay those of its table.
    [SkippableFact]
    public void AFamilyWith64BitIdsComputesTheTypesOfItsLoadedFamiliesAsTheOlderCopyDoes()
    {
        RvtDocument Open(string file) => RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions { R22Layout = true });
        var (newer, older) = (Open("2025/rst_advanced_sample_family.rfa"), Open("2023/rst_advanced_sample_family.rfa"));
        static IEnumerable<double> Points(RvtFamilyTypeMeshes type) =>
            type.Elements!.SelectMany(element => element.Meshes).SelectMany(mesh => mesh.Positions).Select(value => Math.Round((double)value, 6));

        Assert.DoesNotContain(newer.RawData.Elements, element => element.IsDiscovered);
        Assert.NotEmpty(newer.RawData.LoadedFamilyElements!);
        Assert.All(Enumerable.Range(0, older.RawData.Family!.Types!.Types.Count), index =>
        {
            var (computed, expected) = (ElementMeshes.ComputeFamilyType(newer, index), ElementMeshes.ComputeFamilyType(older, index));
            Assert.Null(computed.Refusal);
            Assert.Null(expected.Refusal);
            Assert.NotEmpty(Points(computed));
            Assert.Equal(Points(expected), Points(computed));
        });
    }

    // Only a family is read so, and only in the 2022 layout: for a project and for a family read by its own schema nothing
    // outside the table is built.
    [SkippableTheory]
    [InlineData("2020/Test_2020.rvt", true)]
    [InlineData("2025/rac_advanced_sample_family.rfa", false)]
    [InlineData("families/stray-record-2021.rfa", false)]
    public void OtherFilesBuildTheElementsOfTheirTableOnly(string file, bool r22Layout)
    {
        var info = RvtDocument.Open(TestFiles.FindRelative(file), new RvtReaderOptions { R22Layout = r22Layout }).RawData;

        Assert.Null(info.LoadedFamilyElements);
        Assert.DoesNotContain(info.Elements, element => element.IsDiscovered);
    }

    // The documents of two loaded families can have the same block number, in different partitions. The fixture has such a
    // pair: one has a form that no element is listed for, the other draws only lines.
    [SkippableFact]
    public void DocumentsThatShareABlockNumberAreReadApart()
    {
        string path = TestFiles.FindRelative("families/shared-block-number.rfa");
        var document = RvtDocument.Open(path, new RvtReaderOptions { R22Layout = true });
        using var root = RootStorage.OpenRead(path);
        long owner = document.FamilyOwnerId!.Value;
        var pair = NestedFamilies.Read(root, null, owner).Families.GroupBy(family => family.Block)
            .Single(block => block.Count() == 2).ToArray();
        var tree = FamilyRecordReader.Documents(root, document.RawData, null, null, document.RawData.Family!, owner, 0, []);

        var documents = pair.Select(family => tree.Loaded(family.HostFamilyId)!).ToArray();

        Assert.NotSame(documents[0].Data, documents[1].Data);
        // The form of the one is not content of the other, and what has a form of its own is not taken to draw nothing.
        Assert.Single(documents, FamilyEmptyContent.DrawsNothing);
    }
}
