using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The records of an element in a file read by its own schema: the class tag of the record header is the file's, the size is
/// repeated behind the record, and the parent lists and the entries of the header hold identifiers of the file's width.</summary>
public class OwnSchemaRecordHeaderTests
{
    private const ushort OwnHeaderTag = 0x0A40;

    private static byte[] Bytes(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    private static byte[] Filled(int length, byte value) => Enumerable.Repeat(value, length).ToArray();

    private static byte[] U16(ushort value) => BitConverter.GetBytes(value);

    private static byte[] U32(uint value) => BitConverter.GetBytes(value);

    private static byte[] I64(long value) => BitConverter.GetBytes(value);

    /// <summary>[id:4][size:4][tag:2][subclass:2][size - 4 bytes][size echo:4], 12 + size bytes in all.</summary>
    internal static byte[] Record(ushort tag, uint id, int size, bool echo)
    {
        var bytes = new byte[12 + size];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), id);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), (uint)size);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), tag);
        // a subclass that does not make the four bytes at the tag read as a small block size
        BitConverter.TryWriteBytes(bytes.AsSpan(10), (ushort)0x5555);
        if (echo) BitConverter.TryWriteBytes(bytes.AsSpan(8 + size), (uint)size);
        return bytes;
    }

    /// <summary>A record whose size is not repeated behind it is no record of a file read by its own layout; the Revit 2022 layout
    /// never had that check.</summary>
    [Theory]
    [InlineData(true, OwnHeaderTag, true, true)]
    [InlineData(true, OwnHeaderTag, false, false)]
    [InlineData(false, (ushort)0x053C, false, true)]
    [InlineData(false, OwnHeaderTag, true, false)]
    public void AnAnchoredRecordOfAnOwnLayoutNeedsItsSizeEcho(bool ownLayout, ushort tag, bool echo, bool expected)
    {
        byte[] chunk = Record(tag, 42, 24, echo);
        using var scope = ownLayout ? TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementHeader, OwnHeaderTag)), null) : null;
        Assert.Equal(expected, RecordParser.FindAnchoredR22Record(chunk, new HashSet<uint> { 42 }) >= 0);
    }

    /// <summary>Bytes that look like the header of a record of a tiny id fill a chunk: the walk of a file read by its own layout does
    /// not take them for an element, because nothing repeats their size.</summary>
    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    [InlineData(false, false, 1)]
    public void AChunkOfRecordLikeBytesGivesAnElementOnlyWithItsSizeEcho(bool ownLayout, bool echo, int records)
    {
        ushort tag = ownLayout ? OwnHeaderTag : (ushort)0x053C;
        var state = new ParsingState();
        using var scope = ownLayout ? TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementHeader, OwnHeaderTag)), null) : null;
        RecordParser.ParseChunk(Record(tag, 7, 24, echo), state);
        Assert.Equal(records, state.Records.Count);
        // the references of a record of the walk come from its parent lists
        Assert.Empty(state.ScannedReferenceIds);
    }

    /// <summary>A record of the R25 layout is marked as one whose references were scanned, not walked.</summary>
    [Fact]
    public void ARecordOfTheScannedLayoutIsMarkedAsScanned()
    {
        // [id:4][0:4][hash:4][size:4][body][size:4]
        byte[] body = Filled(16, 0);
        byte[] chunk = Bytes(U32(42), U32(0), U32(0), U32((uint)body.Length), body, U32((uint)body.Length));
        var state = new ParsingState();
        RecordParser.ParseChunkR25(chunk, state);
        Assert.True(state.Records.ContainsKey(42));
        Assert.Contains(42u, state.ScannedReferenceIds);
    }

    /// <summary>The lists of ElementParents hold identifiers of the file's width, found behind the class tag the file gives
    /// ElementParents; the third holds two-byte class tags, which are no references, and the lists behind it are read on.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheParentListsOfAWideFileHoldEightByteIdentifiersAroundTheClassTags(int wildcards)
    {
        const ushort parents = 0x0582, wildcard = 0x0A01;
        // [high half of the count][category, family, owner view, design option][tag][lists 1 to 8][flag][repeated size]
        byte[] body = Bytes(U16(0), Filled(32, 0xFF), U16(parents),
            U32(2), I64(0x7_0000_03EB), I64(0x7_0000_03EC),
            U32(1), I64(0x7_0000_07D5),
            U32((uint)wildcards), Bytes([.. Enumerable.Repeat(U16(wildcard), wildcards)]),
            U32(1), I64(4321), Filled(16, 0), Filled(1, 0), Filled(4, 0x22));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementParents, parents)), null))
            RecordParser.ExtractReferences(record);
        Assert.Equal([1003u, 1004u, 2005u, 4321u], record.References);
    }

    /// <summary>The Revit 2022 layout: the class tag is 0x0548, the lists hold 32-bit identifiers and the third is not touched.</summary>
    [Fact]
    public void TheParentListsOfARecordOfTheRevit2022LayoutAreUnchanged()
    {
        byte[] body = Bytes(U16(0), U16(0x0548),
            U32(2), U32(1003), U32(1004),
            U32(1), U32(2005),
            U32(2), U32(0x0346_07D7), U32(0));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        RecordParser.ExtractReferences(record);
        Assert.Equal([1003u, 1004u, 2005u, 0x0346_07D7u], record.References);
    }

    /// <summary>Six doubles stand ahead of the lists. Where the low half of the first reads as a count, the lists of a file of 64-bit
    /// identifiers are those that fill the record; lists that fill it from the class tag on are read from there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheParentListsStartWhereTheyFillTheRecord(bool doubles)
    {
        const ushort parents = 0x0582;
        byte[] outline = Bytes(U32(11), U32(0xC03A6000), Filled(40, 0x11));
        byte[] lists = Bytes(U32(2), I64(1003), I64(1004), U32(1), I64(2005), Filled(24, 0));
        // [high half of the count][category, family, owner view, design option][tag][six doubles][eight lists][flag][repeated size]
        byte[] body = Bytes(U16(0), Filled(32, 0xFF), U16(parents), doubles ? outline : [], lists, Filled(1, 0), Filled(4, 0x22));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementParents, parents)), null))
            RecordParser.ExtractReferences(record);
        Assert.Equal([1003u, 1004u, 2005u], record.References);
    }

    /// <summary>A first double of zero low bits reads as an empty list: the lists are found where they fill the record all the
    /// same. Files of both identifier widths hold two-byte class tags in the third list.</summary>
    [Theory]
    [InlineData(8, 6)]
    [InlineData(8, 0)]
    [InlineData(4, 6)]
    [InlineData(4, 0)]
    public void TheParentListsAreFoundBehindDoublesThatReadAsAnEmptyList(int width, int doubles)
    {
        const ushort parents = 0x0582;
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] outline = Bytes([.. Enumerable.Repeat(BitConverter.GetBytes(-26.5), doubles)]);
        byte[] lists = Bytes(U32(1), Id(1003), U32(0), U32(3), U16(0x0A01), U16(0x0A02), U16(0x0A03), U32(1), Id(2005),
            Filled(12, 0), U32(1), Id(4321));
        // [high half of the count][category, family, owner view, design option][tag][doubles][eight lists][flag][repeated size]
        byte[] body = Bytes(U16(0), Filled(4 * width, 0xFF), U16(parents), outline, lists, Filled(1, 1), Filled(4, 0));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(width, (OwnLayoutScaffold.ElementParents, parents)), null))
            RecordParser.ExtractReferences(record);
        Assert.Equal([1003u, 2005u, 4321u], record.References);
        Assert.Equal(doubles > 0, record.ReferencesBehindDoubles);
    }

    private const ushort Outline = 297;

    /// <summary>The bytes of a record behind its subclass: [high half of the count][six ids][view rules][flags][class][m_pBBox][m_parents]
    /// [outline][lists][flag][repeated size].</summary>
    private static byte[] WholeBody(int width, long unplacedOwner, byte[] outline, byte[] lists)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32(unchecked((uint)id));
        return Bytes(U16(0), Id(-2000011), Id(-1), Id(-1), Id(-1), Id(unplacedOwner), Id(-1), Filled(4, 0xFF), U32(0), U16(3524),
            outline.Length > 0 ? Bytes(U32(uint.MaxValue), U16(Outline)) : U32(0), U32(uint.MaxValue), U16(OwnLayoutScaffold.ElementParents),
            outline, lists, Filled(1, 0), Filled(4, 0x22));
    }

    /// <summary>Whether the lists lie behind an outline is the header's to say: the low half of the first coordinate, a count of zero for
    /// 0.125 and a negative one for 0.1, does not matter.</summary>
    [Theory]
    [InlineData(4, 0.125)]
    [InlineData(4, 0.1)]
    [InlineData(8, 0.125)]
    [InlineData(8, 0.1)]
    public void ACoordinateOfTheOutlineDoesNotDecideWhetherTheListsLieBehindIt(int width, double first)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] lists = Bytes(U32(1), Id(1003), Filled(28, 0));
        byte[] outline = Bytes([.. new[] { first, 0, 0, 1, 1, 1 }.Select(BitConverter.GetBytes)]);
        Assert.Equal((true, false), (Behind(outline), Behind([])));

        bool Behind(byte[] stored)
        {
            var record = new ElementRecord { ElemId = 9, Body = WholeBody(width, -1, stored, lists), Subclass = 0 };
            using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(width), null)) RecordParser.ExtractReferences(record);
            Assert.Equal([1003u], record.References);
            return record.ReferencesBehindDoubles;
        }
    }

    private static IReadOnlyList<uint> ReferencesOf(int width, byte[] body)
    {
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(width), null)) RecordParser.ExtractReferences(record);
        return record.References;
    }

    /// <summary>The pointer of the header says whether an outline stands ahead of the lists: its first double can read as a list that
    /// takes the outline and the references for its entries and leaves the record as filled as the lists do.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void AnOutlineThatReadsAsAListIsNoParentList(int width)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] lists = Bytes(U32(2), Id(4321), Id(4322), Filled(28, 0));
        // The count that ends at the seven empty lists: the outline and the first list behind it are its entries.
        double first = BitConverter.Int64BitsToDouble(0x3FF0_0000L << 32 | (uint)(48 / width + 2));
        byte[] outline = Bytes([.. new[] { first, 2, 3, 4, 5, 6 }.Select(BitConverter.GetBytes)]);
        Assert.Equal([4321u, 4322u], ReferencesOf(width, WholeBody(width, -1, outline, lists)));
    }

    /// <summary>A number of the header that equals the class tag of ElementParents does not start the lists.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void AHeaderIdentifierThatEqualsTheTagStartsNoLists(int width)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] lists = Bytes(U32(1), Id(4321), Filled(28, 0));
        Assert.Equal([4321u], ReferencesOf(width, WholeBody(width, OwnLayoutScaffold.ElementParents, [], lists)));
        byte[] outline = Bytes([.. new[] { 1.0, 2, 3, 4, 5, 6 }.Select(BitConverter.GetBytes)]);
        Assert.Equal([4321u], ReferencesOf(width, WholeBody(width, OwnLayoutScaffold.ElementParents, outline, lists)));
    }

    /// <summary>Bytes behind the lists change nothing where the header gives their start: the class tags stay two bytes wide.</summary>
    [Theory]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void BytesBehindTheListsDoNotChangeTheirFields(int width, bool outlined)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] outline = outlined ? Bytes([.. new[] { 1.0, 2, 3, 4, 5, 6 }.Select(BitConverter.GetBytes)]) : [];
        byte[] lists = Bytes(U32(0), U32(0), U32(1), U16(2007), U32(1), Id(4321), Filled(16, 0));
        Assert.Equal([4321u], ReferencesOf(width, Bytes(WholeBody(width, -1, outline, lists), Filled(4, 0x33))));
    }

    /// <summary>A list as long as the record allows is read where the lists fill the record.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ALongParentListIsRead(int width)
    {
        const int count = 10_001;
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] lists = Bytes(U32(count), Bytes([.. Enumerable.Range(1, count).Select(id => Id(id))]), Filled(28, 0));
        Assert.Equal(count, ReferencesOf(width, WholeBody(width, -1, [], lists)).Count);
    }

    /// <summary>A record that its lists do not fill is walked by the counts alone: doubles pass as lists there, and
    /// the references behind them are still found.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ARecordTheListsDoNotFillIsWalkedByItsCounts(int width)
    {
        const ushort parents = 0x0582;
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        // [high half of the count][category, family, owner view, design option][tag][six doubles][lists][more bytes than the class has]
        byte[] doubles = width == 8 ? Filled(48, 0) : Bytes(U32(0), U32(0), U32(3), U32(0xFFFFFFF1), U32(0xFFFFFFF2), U32(0xFFFFFFF3), Filled(24, 0));
        byte[] body = Bytes(U16(0), Filled(4 * width, 0xFF), U16(parents), doubles,
            U32(2), Id(7003), Id(7004), Filled(20, 0), U32(1), Id(8005), Filled(9, 0xFF));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(width, (OwnLayoutScaffold.ElementParents, parents)), null))
            RecordParser.ExtractReferences(record);
        Assert.Equal([7003u, 7004u, 8005u], record.References);
    }

    /// <summary>The fields of ElementParents are read in the order and the number the file stores: the class tags can come at another
    /// place, and a release can have one more list.</summary>
    [Theory]
    [InlineData(8, false, false)]
    [InlineData(8, true, false)]
    [InlineData(8, false, true)]
    [InlineData(4, false, false)]
    [InlineData(4, true, false)]
    [InlineData(4, false, true)]
    public void TheParentListsAreThoseOfTheSchemaOfTheFile(int width, bool tagsLater, bool oneMore)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        var layout = OwnGraphicsLayouts.Layout(width, 0, (OwnLayoutScaffold.ElementParents, fields =>
        {
            if (tagsLater) (fields[2], fields[3]) = (fields[3], fields[2]);
            if (oneMore) fields.Insert(8, fields[7] with { Name = "m_moreParents" });
            return fields;
        }));
        byte[] tags = Bytes(U32(1), U16(0x0A01)), ids = Bytes(U32(1), Id(4321));
        byte[] outline = Bytes([.. new[] { 1.0, 2, 3, 4, 5, 6 }.Select(BitConverter.GetBytes)]);
        // [high half of the count][category, family, owner view, design option][tag][outline][lists][flag]
        byte[] body = Bytes(U16(0), Filled(4 * width, 0xFF), U16(OwnLayoutScaffold.ElementParents), outline,
            U32(0), U32(0), tagsLater ? ids : tags, tagsLater ? tags : ids, Filled(oneMore ? 16 : 12, 0), U32(1), Id(77), Filled(1, 1));
        // [id][size][record tag][subclass][body][size]
        byte[] chunk = Bytes(U32(7), U32((uint)body.Length + 4), U16(OwnLayoutScaffold.ElementHeader), U16(0), body, U32((uint)body.Length + 4));
        var state = new ParsingState();
        using (TfBlockDeserializer.UseFile(layout, null)) RecordParser.ParseChunk(chunk, state);
        Assert.Equal([4321u, 77u], state.Records[7].References);
    }

    /// <summary>The size repeated behind a record is no identifier: a list that lost its last bytes ends without that reference, and those
    /// ahead of it stay, also behind the two-byte class tags of the third list. Bytes behind whole lists change nothing.</summary>
    [Theory]
    [InlineData(4, 0, false, new uint[] { 4321, 8765, 7654 })]
    [InlineData(4, 3, false, new uint[] { 4321, 8765, 7654 })]
    [InlineData(4, 0, true, new uint[] { 4321, 8765 })]
    [InlineData(8, 0, false, new uint[] { 4321, 8765, 7654 })]
    [InlineData(8, 3, false, new uint[] { 4321, 8765, 7654 })]
    [InlineData(8, 0, true, new uint[] { 4321, 8765 })]
    public void TheRepeatedSizeIsNoParentReference(int width, int behind, bool cut, uint[] expected)
    {
        byte[] Id(long id) => width == 8 ? I64(id) : U32((uint)id);
        byte[] lists = Bytes(U32(1), Id(4321), U32(0), U32(2), U16(0x0A01), U16(0x0A02), U32(1), Id(8765), Filled(12, 0), U32(1), Id(7654), Filled(1, 0));
        // Without the flag and the last two bytes of the identifier, two bytes of the size complete it.
        if (cut) lists = lists[..^3];
        byte[] whole = WholeBody(width, -1, [], []);
        byte[] body = Bytes(whole[..^5], lists, Filled(behind, 0x33));
        byte[] chunk = Bytes(U32(7), U32((uint)body.Length + 4), U16(OwnLayoutScaffold.ElementHeader), U16(0), body, U32((uint)body.Length + 4));
        var state = new ParsingState();
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Same(width), null)) RecordParser.ParseChunk(chunk, state);
        Assert.Equal(expected, state.Records[7].References);
    }

    /// <summary>A file that does not have the class ElementParents has no marker to find: the Revit 2022 number is not looked for in it.</summary>
    [Fact]
    public void AFileWithoutElementParentsHasNoParentLists()
    {
        // [high half of the count][category, family, owner view, design option] and then the tag of Revit 2022 and a list
        byte[] body = Bytes(U16(0), Filled(16, 0xFF), U16(0x0548), U32(1), U32(1003), Filled(48, 0));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(4, (OwnLayoutScaffold.ElementHeader, OwnHeaderTag)), null))
            RecordParser.ExtractReferences(record);
        Assert.DoesNotContain(1003u, record.References);
    }

    private static SchemaField Field(string name, byte type, int? reference = null) => new(name, type, 0, 0, null, reference, null, null);

    /// <summary>A layout whose header has the entries of a file of 64-bit identifiers: 22 bytes, the id first.</summary>
    private static FileLayout WideHeaderLayout()
    {
        var shipped = OwnLayoutScaffold.Shipped();
        var doc = new SchemaDocument
        {
            Classes =
            [
                new(20, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(21, "ElementRegenerationInfo", 0, 3, [Field("m_otherElementId", 14, 20), Field("m_otherInt64", 11), Field("m_nAtomType", 3)], []),
                new(22, "Pair", 0, 1, [Field("first", 14, 21), Field("second", 4)], []),
                new(23, "Map", 0, 1, [Field("m_pairs", 14, 22)], []),
                new(24, shipped.Classes.First(c => c.Id == OwnLayoutScaffold.ElementHeader).Name, 0, 1, [Field("m_regenHistory", 14, 23)], []),
            ],
        };
        return new FileLayout(doc, shipped, 8);
    }

    [Theory]
    [InlineData(2_147_483_648L)]
    [InlineData(3_000_000_000L)]
    [InlineData(4_294_967_295L)]
    [InlineData(0x1_0000_002AL)]
    public void AWideHistoryValueOutsideTheLegacySlotIsNotTruncated(long value)
    {
        byte[] body = Bytes(U16(0), I64(-1001006), I64(value), U16(3), U32(0x123),
            I64(-2000011), I64(-1), I64(-1), I64(-1));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 1 };
        using var log = new StringWriter();
        using (DiagnosticSink.Use(log))
        using (TfBlockDeserializer.UseFile(WideHeaderLayout(), null))
            RecordParser.ExtractBodyParams(record);

        var entry = Assert.Single(record.BipParams);
        Assert.Null(entry.Value);
        Assert.Empty(record.EntryValues);
        Assert.Equal(-2000011, record.CategoryId);
        Assert.Contains("regeneration history", log.ToString());
    }

    [Theory]
    [InlineData(2_147_483_648L, true)]
    [InlineData(4_294_967_295L, true)]
    [InlineData(0x1_0000_002AL, true)]
    [InlineData(0x1_0000_002AL, false)]
    public void AnElementIdInWideHistoryUsesOnlyAnExistingKey(long sourceId, bool known)
    {
        const int phaseCreated = -1012100;
        var ids = new ElementIdMap(known ? [new(sourceId, sourceId, 0, 0, -1, 0)] : []);
        byte[] body = Bytes(U16(0), I64(phaseCreated), I64(sourceId), U16(4), U32(0x123),
            I64(-2000011), I64(-1), I64(-1), I64(-1));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 1 };
        using var log = new StringWriter();
        using (DiagnosticSink.Use(log))
        using (TfBlockDeserializer.UseFile(WideHeaderLayout(), ids))
            RecordParser.ExtractBodyParams(record);

        Assert.Equal(known, ids.TryGetKey(sourceId, out int key));
        Assert.Equal(known ? key : (int?)null, Assert.Single(record.BipParams).Value);
        if (known)
        {
            Assert.Equal(key, Assert.Single(record.EntryValues));
            Assert.Empty(log.ToString());
        }
        else
        {
            Assert.Empty(record.EntryValues);
            Assert.Contains("regeneration history", log.ToString());
        }
    }

    /// <summary>The entries of the header of a file of 64-bit identifiers hold the id first and the value 64 bits wide; the category
    /// stands behind the counted entries.</summary>
    [Fact]
    public void AnEntryOfAWideHeaderIsReadByTheShapeTheFileStores()
    {
        // [high half of the count][key:8][value:8][atom type:2][episode:4][category][family][owner view][design option]
        byte[] body = Bytes(U16(0), I64(-1001000), I64(42L), U16(3), U32(0x123),
            I64(-2000011), I64(-1), I64(-1), I64(-1));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 1 };
        using (TfBlockDeserializer.UseFile(WideHeaderLayout(), null))
        {
            Assert.Equal(22, TfBlockDeserializer.FileRegenEntryLength());
            RecordParser.ExtractBodyParams(record);
        }
        var entry = Assert.Single(record.BipParams);
        Assert.Equal((-1001000, 3, 42), (entry.BipId, entry.FieldType, entry.Value));
        Assert.Equal(-2000011, record.CategoryId);
    }

    private static int? CategoryOfWideHeader(long category, long family, long ownerView)
    {
        // one counted entry, then [category][family][owner view][design option]
        byte[] body = Bytes(U16(0), I64(-1001000), I64(42), U16(3), U32(0x123), I64(category), I64(family), I64(ownerView), I64(-1));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 1 };
        using (TfBlockDeserializer.UseFile(WideHeaderLayout(), null))
            RecordParser.ExtractBodyParams(record);
        return record.CategoryId;
    }

    /// <summary>The category stands behind the entries only where the owner view behind it is unset; a record that has one has no
    /// category there.</summary>
    [Theory]
    [InlineData(-1L, -2000011)]
    [InlineData(77L, null)]
    public void TheCategoryOfAWideHeaderIsTakenOnlyWithAnUnsetOwnerView(long ownerView, int? expected) =>
        Assert.Equal(expected, CategoryOfWideHeader(-2000011, -1, ownerView));

    /// <summary>A value in the range of categories that lies at another place of the header is not the category.</summary>
    [Fact]
    public void AnIdentifierBehindAnInvalidCategoryOfAWideHeaderIsNotTakenForIt() =>
        Assert.Null(CategoryOfWideHeader(-5_000_000, -1_500_000, -1));

    /// <summary>The tag of the file's own ElementParents can equal two bytes of the identifiers ahead of it; the search starts behind them.</summary>
    [Fact]
    public void TheMarkerOfTheParentListsIsNotLookedForInTheHeaderIdentifiers()
    {
        const ushort parents = 0x0582;
        // the category identifier starts with the bytes of the marker
        byte[] body = Bytes(U16(0), I64(parents), I64(-1), I64(-1), I64(-1), U16(parents),
            U32(1), I64(0x7_0000_03EB), U32(0), U32(0), Filled(16, 0));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 0 };
        using var scope = TfBlockDeserializer.UseFile(OwnLayoutScaffold.Layout(8, (OwnLayoutScaffold.ElementParents, parents)), null);
        int start = RecordParser.ParentsSearchStart(record);
        RecordParser.ExtractReferences(record);
        Assert.Equal(34, start);
        Assert.Equal([1003u], record.References);
    }

    /// <summary>The Revit 2022 header: 14-byte entries, and the category in the entry that ends them.</summary>
    [Fact]
    public void AnEntryOfARecordOfTheRevit2022LayoutIsFourteenBytes()
    {
        // [high half][value:4][key:4][type:2][class:2][flags:2], then the terminator [category:4][-1:4][-1:2][-1:2][-1:2]
        byte[] body = Bytes(U16(0), U32(42), BitConverter.GetBytes(-1001000), U16(3), U16(0x123), U16(0),
            BitConverter.GetBytes(-2000011), Filled(10, 0xFF));
        var record = new ElementRecord { ElemId = 9, Body = body, Subclass = 1 };
        RecordParser.ExtractBodyParams(record);
        var entry = Assert.Single(record.BipParams);
        Assert.Equal((-1001000, 3, 42), (entry.BipId, entry.FieldType, entry.Value));
        Assert.Equal(-2000011, record.CategoryId);
    }
}
