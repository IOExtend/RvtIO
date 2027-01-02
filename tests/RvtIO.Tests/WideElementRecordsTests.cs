using RvtIO.Export;
using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Lookup;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Class schema of the file itself (<see cref="FileSchema"/>) and the 64-bit element table and element records
/// (<see cref="WideElementRecords"/>): hand-made streams, then Test_2025.rvt against the current profile.</summary>
public class WideElementRecordsTests
{

    private sealed class SchemaWriter
    {
        private readonly MemoryStream _s = new();
        public int Next { get; private set; } = 12;

        /// <summary>Appends a top-level class; fields are (name, type, mods, ref).</summary>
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

        public byte[] ToArray()
        {
            var bytes = _s.ToArray();
            return [.. bytes, 0, 0, 0, 0, 0, 0, 0, 0];
        }

        private void U16(ushort v) => _s.Write(BitConverter.GetBytes(v));
        private void U32(uint v) => _s.Write(BitConverter.GetBytes(v));
        private void Bytes(string s) => _s.Write(Encoding.ASCII.GetBytes(s));
    }

    private static (string, byte, byte, int) Ref(string name, int cls) => (name, 0x0E, 0, cls);
    private static (string, byte, byte, int) Scalar(string name, byte type) => (name, type, 0, 0);
    private static (string, byte, byte, int) Array(string name, int cls) => (name, 0x0E, 0x50, cls);
    private static (string, byte, byte, int) Pointer(string name) => (name, 0x0E, 0x01, 0);

    private sealed record Ids(int Identifier, int ElementId, int ElemRec, int ElemTable, int Header, int Element, int Wall, int Other, int Level);

    private static (byte[] Stream, Ids Ids) BuildSchema(
        string originalClassName = "OriginalElementId", bool model = false, bool routedRoots = false, bool stair = false,
        bool narrowStair = false, bool ceiling = false, bool slab = false, bool wallType = false, bool framingConnections = false)
    {
        var w = new SchemaWriter();
        int identifier = w.Add("Identifier", 0, narrowStair ? Scalar("m_id", 4) : Scalar("m_id64", 11));
        int elementId = w.Add("ElementId", 0, Ref("m_id", identifier));
        int original = w.Add(originalClassName, 0, Scalar("m_id64", 11));
        int episode = w.Add("EpisodeId", 0, Scalar("m_id", 4));
        int partition = w.Add("PartitionId", 0, Scalar("m_id", 4));
        int history = w.Add("ElementHistory", 0, Ref("m_originalElementId", original), Ref("m_creationDate", episode),
            Ref("m_lastModificationDate", episode), Ref("m_lastUserModificationDate", episode));
        int rec = w.Add("ElemRec", 0, Ref("m_history", history), Ref("m_id", elementId), Ref("m_OwningElementId", elementId),
            Ref("m_partitionId", partition));
        int table = w.Add("ElemTable", 0, Array("m_elemArr", rec));
        int info = w.Add("ElementRegenerationInfo", 0, Ref("m_otherElementId", elementId), Scalar("m_otherInt64", 11),
            Scalar("m_nAtomType", 3));
        int pair = w.Add("std::pair< ElementRegenerationInfo, EpisodeId >", 0, Ref("first", info), Ref("second", episode));
        int regen = w.Add("ElementRegenHistory", 0, Array("m_historyMap", pair));
        int header = w.Add("ElementHeader", 0, Ref("m_regenHistory", regen), Ref("m_categroryId", elementId));
        int docAccess = narrowStair ? w.Add("ControlledDocAccess", 0, Scalar("m_pDoc", 4)) : 0;
        int element = narrowStair ? w.Add("Element", 0, Ref("m_id", elementId), Ref("m_docAccess", docAccess))
            : slab ? w.Add("Element", 0, Ref("m_id", elementId), Pointer("m_geomSteps"))
            : model ? w.Add("Element", 0, Ref("m_id", elementId)) : w.Add("Element", 0);
        int wall = w.Add("Wall", element);
        int other = w.Add("Other", 0);
        int level = w.Add("Level", wall);
        if (model)
        {
            w.Add("FamilyInstance", element, Ref("m_masterSymbolId", elementId), Ref("m_hostId", elementId));
            w.Add("FamilySymbol", element);
            foreach (var marker in new[] { "ContentMarker", "ContentKey", "SegmentMarker", "SegmentCheckback", "SignatureMarker" })
                w.Add(marker, 0);
        }
        if (routedRoots)
        {
            w.Add("AllProjectPhases", element, Array("m_phaseIds", elementId));
            int member = w.Add("std::pair< int, ElementId >", 0, Scalar("first", 4), Ref("second", elementId));
            w.Add("GridChain", element, ("commonText", 8, 96, 0), Array("m_curveTagToGridsInChain", member));
        }
        if (framingConnections)
        {
            int member = w.Add("InputMemberId", 0, Ref("m_elementId", elementId), Scalar("m_subelementKey", 4));
            w.Add("StructuralConnectionHandler", element, Array("m_inputMemberIds", member));
            foreach (string name in new[] { "Rebar", "RebarSystem", "RebarInSystem", "RebarBarType", "ReinforcementSettings", "RebarShape", "JoistSystem", "JoistSystemAttr" })
                w.Add(name, element);
        }
        if (stair)
        {
            w.Add("StairsElement", element, Pointer("m_cellList"));
            w.Add("CellList", 0, ("m_cells", 0x0E, 0x51, 0));
            w.Add("StairsElementGroupHelper", 0, Array("m_runAndLandings", elementId), Array("m_supports", elementId));
            int plusIndex = w.Add("ElementIdPlusIndex", 0, Ref("m_elementId", elementId), Scalar("m_index", 4));
            int pairSet = w.Add("ElementIdIndexPairSet", 0, Array("m_data", plusIndex));
            w.Add("MultistoryStairsDataCell", 0, Ref("m_levelIdIndexPairSet", pairSet),
                Ref("m_instancesUpToLevelId", elementId), Scalar("m_nextIndex", 4));
            w.Add("StairsRun", element);
            w.Add("StairsSupport", element);
        }
        if (slab)
        {
            w.Add("GeomStepList", 0, ("m_bRepCutOutGList", 0x0E, 0x51, 0), ("m_bRepPostCutOutGList", 0x0E, 0x51, 0), ("m_bRepFormGList", 0x0E, 0x51, 0));
            int step = w.Add("GeomStep", 0, ("m_pElem", 0x0E, 0x03, 0));
            int cutout = w.Add("WallCutoutGStepBase", step, Ref("m_instId", elementId));
            w.Add("WallCutoutGStep", cutout);
            int pairStep = w.Add("PairBaseGStep", step, Ref("m_otherId", elementId));
            w.Add("CutPairGStep", pairStep);
            w.Add("CleanPairGStep", pairStep);
            w.Add("CutoutSketchGStep", step);
            int host = w.Add("HostObj", element);
            foreach (string name in new[] { "Floor", "Ceiling", "BuildingPad", "RoofSoffit" }) w.Add(name, host);
        }
        if (ceiling)
        {
            int layer = w.Add("CompoundStructureLayer", 0, Scalar("m_layerWidth", 7), Scalar("m_layerFunction", 4),
                Scalar("m_embeddingType", 4), Ref("m_materialId", elementId), Ref("m_profileId", elementId), Scalar("m_layerId", 4),
                Scalar("m_layerCapFlag", 1));
            w.Add("CompoundStructure", 0, Array("m_layers", layer), Pointer("m_oVertRegStructure"),
                Ref("m_coarseScaleFillPatternElemId", elementId), Scalar("m_coarseScaleFillColor", 4));
            w.Add("VerticalRegionsStructure", 0, Scalar("m_unused", 4));
            int host = w.Add("HostObjAttr", element, Pointer("m_pCompoundStructure"));
            w.Add("CompoundCeilingType", host, Scalar("m_isThick", 1));
        }
        if (wallType)
        {
            int layer = w.Add("CompoundStructureLayer", 0, Scalar("m_layerWidth", 7), Scalar("m_layerFunction", 4),
                Scalar("m_embeddingType", 4), Ref("m_materialId", elementId), Ref("m_profileId", elementId), Scalar("m_layerId", 4),
                Scalar("m_layerCapFlag", 1));
            int segment = w.Add("GridSegment", 0, Scalar("m_coordinate", 7), Scalar("m_orientation", 4));
            int grid = w.Add("RectangularGrid", 0, Array("m_segments", segment));
            w.Add("CompoundStructure", 0, Array("m_layers", layer), Pointer("m_oVertRegStructure"),
                Ref("m_coarseScaleFillPatternElemId", elementId), Scalar("m_coarseScaleFillColor", 4));
            w.Add("VerticalRegionsStructure", 0, Ref("m_grid", grid), Array("m_wallSweeps", elementId));
            int host = w.Add("HostObjAttr", element, Pointer("m_pCompoundStructure"));
            w.Add("BasicWallType", host);
        }
        return (w.ToArray(), new Ids(identifier, elementId, rec, table, header, element, wall, other, level));
    }

    // Grid boundaries at -1, 0 and 0.5 ft. With a wall sweep one of them can be the sweep's, so the type lists no Width in either
    // read. The thickness of a wall of the type from a source read is still the whole envelope.
    [Theory]
    [InlineData(false, false, "457.2 mm", 1.5)]
    [InlineData(false, true, null, null)]
    [InlineData(true, false, "457.2 mm", 1.5)]
    [InlineData(true, true, null, 1.5)]
    public void ABasicWallTypeWithASweptGridListsNoWidth(bool readSceneGeometry, bool swept, string? width, double? thickness)
    {
        var (stream, ids) = BuildSchema(model: true, wallType: true);
        var schema = FileSchema.Parse(stream)!;
        ushort Id(string name) => (ushort)schema.ByName(name)!.Id;
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write(Id("BasicWallType"));
        writer.Write(1L);                                       // m_id
        writer.Write(22u); writer.Write(Id("CompoundStructure"));
        writer.Write(1);                                        // m_layers
        writer.Write(0.5); writer.Write(1); writer.Write(0); writer.Write(-1L); writer.Write(-1L); writer.Write(0);
        writer.Write(false);
        writer.Write(23u); writer.Write(Id("VerticalRegionsStructure"));
        writer.Write(-1L); writer.Write(0);                     // the coarse scale fill
        writer.Write(3);                                        // m_segments of the grid
        foreach (double coordinate in new[] { -1.0, 0.0, 0.5 }) { writer.Write(coordinate); writer.Write(0); }
        writer.Write(swept ? 1 : 0);                            // m_wallSweeps
        if (swept) writer.Write(7L);
        var header = Record(ids, 1, [], -2000011);
        var block = Frame(1, 0, payload.ToArray());
        var part = new PartitionFraming.Framed([header, block],
            [new(101, 1, 0, header.Length), new(102, 1, header.Length, block.Length)], 8, 1);
        var state = new ParsingState { AllKnownIds = [1], KeepExportProvenance = true };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);

        RvtFileReader.ReadWideElementIndex(root, state, [part.Segments], [part], schema, null, readSceneGeometry,
            sceneOnly: true);

        var type = new Element { Id = 1, CategoryId = -2000011, NativeRootClassName = "BasicWallType" };
        var occurrence = new Element { Id = 2, CategoryId = -2000011, SerializedSystemTypeId = 1 };
        ElementBuilder.ApplyHostTypeCompoundStructures([type, occurrence], state);
        ElementBuilder.ApplyBasicWallTypeThickness([type, occurrence], state);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [type, occurrence] });
        var listed = new SceneParameters(document).Read(type, isType: true).SingleOrDefault(p => p.Name == "Width");
        Assert.Equal(width, listed?.Value.Text);
        Assert.Equal(thickness, occurrence.ValidatedWallTypeThicknessFeet);
    }

    [Fact]
    public void FileSchema_ReadsNamesBasesAndFixedSizes()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream);
        Assert.NotNull(schema);
        Assert.Equal("Wall", schema.Get(ids.Wall)!.Name);
        Assert.Equal(ids.Element, schema.Get(ids.Wall)!.Base);
        Assert.Equal(ids.Header, schema.ByName("ElementHeader")!.Id);
        Assert.True(schema.IsSubclassOf(ids.Level, ids.Element));
        Assert.False(schema.IsSubclassOf(ids.Other, ids.Element));
        Assert.Equal(8, schema.FixedSize(ids.ElementId));
        Assert.Equal(40, schema.FixedSize(ids.ElemRec));
        Assert.Null(schema.FixedSize(ids.ElemTable));   // a container has no fixed size
        Assert.Equal(20, schema.OffsetOf(ids.ElemRec, "m_id"));
    }

    [Fact]
    public void FileSchema_RejectsAnInlineIdThatIsNotTheCounter()
    {
        var (stream, _) = BuildSchema();
        // the base reference of the first class is the 16-bit 0; make it an inline definition with a wrong id
        var broken = (byte[])stream.Clone();
        int baseAt = 2 + 2 + "Identifier".Length;
        broken[baseAt] = 0x20; broken[baseAt + 1] = 0x80;   // inline id 0x20, the counter is 13
        Assert.Null(FileSchema.Parse(broken));
        Assert.Null(FileSchema.Parse([]));
        Assert.Null(FileSchema.Parse(stream[..(stream.Length / 2)]));
    }


    private static byte[] ElemTable(Ids ids, params (ulong Original, int Creation, ulong Id, long Owner)[] rows)
    {
        var s = new MemoryStream();
        s.Write(BitConverter.GetBytes((ushort)ids.ElemTable));
        s.Write(BitConverter.GetBytes((uint)rows.Length));
        foreach (var r in rows)
        {
            s.Write(BitConverter.GetBytes(r.Original));
            s.Write(BitConverter.GetBytes(r.Creation));
            s.Write(BitConverter.GetBytes(0)); s.Write(BitConverter.GetBytes(0));
            s.Write(BitConverter.GetBytes(r.Id));
            s.Write(BitConverter.GetBytes(r.Owner));
            s.Write(BitConverter.GetBytes(0));
        }
        s.Write(new byte[24]);   // fields behind m_elemArr
        return s.ToArray();
    }

    [Fact]
    public void ParseElemTable_ReadsOriginalIdCreationEpisodeAndOwnerOfEveryRow()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var table = WideElementRecords.ParseElemTable(
            ElemTable(ids, (5, 7, 5, -1), (20, 3, 21, 5), (30, 0, 31, 0x1_0000_0000)), schema);
        Assert.NotNull(table);
        Assert.Equal(new ElemTableLayout.Row(5, 5, 7, 0, -1, 0), table[0]);
        Assert.Equal(new ElemTableLayout.Row(21, 20, 3, 0, 5, 0), table[1]);
        Assert.Equal(new ElemTableLayout.Row(31, 30, 0, 0, 0x1_0000_0000, 0), table[2]);
    }

    [Fact]
    public void ParseElemTable_ReadsTheFourByteIdLayoutOfRevit2023()
    {
        // m_id first, 4-byte ids, 28-byte rows: Identifier.m_id (type 4) instead of m_id64 (type 11)
        var w = new SchemaWriter();
        int identifier = w.Add("Identifier", 0, Scalar("m_id", 4));
        int elementId = w.Add("ElementId", 0, Ref("m_id", identifier));
        int original = w.Add("OriginalElementId", 0, Scalar("m_id", 4));
        int episode = w.Add("EpisodeId", 0, Scalar("m_id", 4));
        int partition = w.Add("PartitionId", 0, Scalar("m_id", 4));
        int history = w.Add("ElementHistory", 0, Ref("m_originalElementId", original), Ref("m_creationDate", episode),
            Ref("m_lastModificationDate", episode), Ref("m_lastUserModificationDate", episode));
        int rec = w.Add("ElemRec", 0, Ref("m_id", elementId), Ref("m_history", history), Ref("m_partitionId", partition),
            Ref("m_OwningElementId", elementId));
        int table = w.Add("ElemTable", 0, Array("m_elemArr", rec));
        var schema = FileSchema.Parse(w.ToArray())!;
        Assert.Equal(4, WideElementRecords.IdWidth(schema));
        Assert.Equal(28, schema.FixedSize(rec));

        var s = new MemoryStream();
        s.Write(BitConverter.GetBytes((ushort)table));
        s.Write(BitConverter.GetBytes(2u));
        foreach (var (id, orig, creation, owner) in new[] { (5, 5, 7, -1), (21, 20, 3, 5) })
            foreach (int v in new[] { id, orig, creation, 0, 0, 9, owner }) s.Write(BitConverter.GetBytes(v));
        s.Write(new byte[24]);
        var wide = WideElementRecords.ParseElemTable(s.ToArray(), schema);
        Assert.NotNull(wide);
        Assert.Equal(new ElemTableLayout.Row(5, 5, 7, 9, -1, 0), wide[0]);
        Assert.Equal(new ElemTableLayout.Row(21, 20, 3, 9, 5, 0), wide[1]);
    }

    [Fact]
    public void ParseElemTable_PreservesWideIdsWithTheSameLowBitsAndRejectsBrokenTables()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        const long first = 0x1_0000_0009L, second = 0x20_0001_0000_0009L;
        var wide = WideElementRecords.ParseElemTable(
            ElemTable(ids, (0, 0, 0, -1), (second, 3, 9, first), (first, 4, first, second), (5, 6, second, 0)), schema)!;
        Assert.Equal([0L, 9L, first, second], wide.Select(row => row.Id));
        Assert.Equal(new ElemTableLayout.Row(9, second, 3, 0, first, 0), wide[1]);
        Assert.Equal(new ElemTableLayout.Row(first, first, 4, 0, second, 0), wide[2]);
        Assert.Equal(new ElemTableLayout.Row(second, 5, 6, 0, 0, 0), wide[3]);
        var good = ElemTable(ids, (5, 0, 5, -1), (6, 0, 6, -1));
        Assert.Null(WideElementRecords.ParseElemTable(ElemTable(ids, (6, 0, 6, -1), (5, 0, 5, -1)), schema));   // not increasing
        Assert.Null(WideElementRecords.ParseElemTable(good[..^30], schema));                                        // truncated
        var wrongClass = (byte[])good.Clone(); wrongClass[0] ^= 1;
        Assert.Null(WideElementRecords.ParseElemTable(wrongClass, schema));
        Assert.Null(WideElementRecords.ParseElemTable(good, FileSchema.Parse(OnlyOther())!));   // schema without the table classes
    }

    [Fact]
    public void ElementTableFallbackRejectsAnIdOutsideInt32()
    {
        // Only the fallback accepts a schema without an OriginalElementId class by that name.
        var (stream, ids) = BuildSchema("StoredOriginalId");
        byte[] table = ElemTable(ids, (0, 0, 0, -1), (9, 0, 0x1_0000_0009UL, -1));
        var formats = FormatsSchema.TryParse(stream)!;
        Assert.Null(ElemTableLayout.TryParse(table, formats));
        string path = TestFiles.Scratch($"wide-id-range-{Guid.NewGuid():N}.rvt");
        try
        {
            CoverageCensusTests.WriteFile(path,
                ("Formats/Latest", RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(stream))),
                ("Global/ElemTable", RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(table))));
            var exception = Assert.Throws<RvtLimitException>(() => new RvtFileReader().Read(path));
            Assert.Equal("element-id-range", exception.Hit.Limit);
            Assert.Contains("4294967305", exception.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ElementTableFallbackKeepsTheRowWhenOnlyTheOriginalIdIsWide()
    {
        var (stream, ids) = BuildSchema("StoredOriginalId");
        byte[] table = ElemTable(ids, (0, 0, 0, -1), (0x20_0001_0000_0009UL, 4, 9, -1));
        string path = TestFiles.Scratch($"wide-original-id-{Guid.NewGuid():N}.rvt");
        try
        {
            CoverageCensusTests.WriteFile(path,
                ("Formats/Latest", RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(stream))),
                ("Global/ElemTable", RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(table))));
            using var root = OpenMcdf.RootStorage.OpenRead(path);
            var membership = ElemTableReader.Read(root, out _, out var dates, out bool exact);
            Assert.True(exact);
            Assert.Equal([0u, 9u], membership.Keys.Order());
            Assert.Equal(4, dates[9]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0x1_0000_04B1L)]
    [InlineData(0x04B1L)]
    public void StandaloneFamilyKeepsTheOwnerOfANarrowRecord(long sourceOwner)
    {
        // A wide owner of a narrow record must reach the element through a local key; a narrow owner needs no remapping.
        var (schemaBytes, ids) = BuildSchema(model: true);
        var schema = FileSchema.Parse(schemaBytes)!;
        ushort Tag(string name) => (ushort)schema.ByName(name)!.Id;
        ElementCensusTests.Rec Header(long id, long category) => new((ulong)id,
            [.. BitConverter.GetBytes(Tag("ElementHeader")), .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes(category)]);
        ElementCensusTests.Rec Body(long owner, string name) => new((ulong)owner,
            [.. BitConverter.GetBytes(Tag(name)), .. BitConverter.GetBytes(owner)]);
        var part = ElementCensusTests.Partition(Tag, 8, (false, [[Header(9, -2000011)], [Body(9, "Wall")], []]));
        static byte[] Paged(byte[] bytes) => RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(bytes));
        string path = TestFiles.Scratch($"wide-owner-family-{Guid.NewGuid():N}.rvt");
        try
        {
            CoverageCensusTests.WriteFile(path,
                ("BasicFileInfo", RvtWriterTests.BuildBasicFileInfoBytes(2027)),
                ("PartAtom", "<entry/>"u8.ToArray()),
                ("Formats/Latest", Paged(schemaBytes)),
                ("Global/ElemTable", Paged(ElemTable(ids, (9, 0, 9, sourceOwner)))),
                ("Partitions/0", part));
            var reader = new RvtFileReader(new RvtReaderOptions());
            reader.Read(path);
            var state = reader.LastParsingState!;
            Assert.NotNull(state.ElemRecOwningElementIds);
            Assert.True(state.ElemRecOwningElementIds.TryGetValue(9, out int owner), "the owner of record 9 was dropped");
            Assert.Equal(sourceOwner, state.ElementIds?.SourceId(owner) ?? owner);
            if (sourceOwner > int.MaxValue)
            {
                Assert.NotNull(state.ElementIds);
                Assert.True(state.ElementIds.TryGetKey(sourceOwner, out int ownerKey));
                Assert.Equal(ownerKey, owner);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void WideProjectRetainsExactElementTypeAndHostIds()
    {
        const long instanceId = 2147483648L, hostId = 0x1_0000_0009L, typeId = 0x20_0000_0000_0009L;
        var (schemaBytes, ids) = BuildSchema(model: true);
        var schema = FileSchema.Parse(schemaBytes)!;
        ushort Tag(string name) => (ushort)schema.ByName(name)!.Id;
        var idsAndCategories = new (long Id, long Category)[] { (9, -2000011), (int.MaxValue, -2000011),
            (instanceId, -2000151), (hostId, -2000011), (typeId, -2000151) };
        var headers = idsAndCategories.Select(row => new ElementCensusTests.Rec((ulong)row.Id,
            [.. BitConverter.GetBytes(Tag("ElementHeader")), .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes(row.Category)])).ToArray();
        var part = ElementCensusTests.Partition(Tag, 8, (false, [headers, [
            Body(9, "Wall"), Body(int.MaxValue, "Wall"), Body(instanceId, "FamilyInstance", typeId, hostId),
            Body(hostId, "Wall"), Body(typeId, "FamilySymbol")], []]));
        string path = TestFiles.Scratch($"wide-references-{Guid.NewGuid():N}.rvt");
        try
        {
            CoverageCensusTests.WriteFile(path,
                ("BasicFileInfo", RvtWriterTests.BuildBasicFileInfoBytes(2027)),
                ("Formats/Latest", Paged(schemaBytes)),
                ("Global/ElemTable", Paged(ElemTable(ids, (9, 0, 9, -1), (int.MaxValue, 0, int.MaxValue, -1),
                    (instanceId, 0, instanceId, hostId), (hostId, 0, hostId, -1), (typeId, 0, typeId, -1)))),
                ("Partitions/0", part));
            var doc = RvtDocument.Open(path, new RvtReaderOptions());
            var instance = Assert.IsType<RvtIO.Model.Element>(doc.GetElement(instanceId));
            Assert.Equal(instanceId, instance.ElementId);
            Assert.Equal(typeId, instance.TypeElementId);
            Assert.Equal(hostId, instance.HostElementId);
            Assert.Equal(typeId, doc.GetTypeElement(instance)!.ElementId);
            Assert.Equal(hostId, doc.GetElement(instance.HostElementId!.Value)!.ElementId);
            Assert.Equal("Wall", doc.GetElement(9L)!.RootClassName);
            Assert.Equal("FamilySymbol", doc.GetElement(typeId)!.RootClassName);
            Assert.Equal(typeId, doc.GetElement(typeId)!.OriginalElementId);
            Assert.Null(doc.GetElement(typeId)!.UniqueId);
            Assert.Equal(int.MaxValue, doc.GetElement((long)int.MaxValue)!.Id);
            var hostParameter = Assert.Single(instance.Parameters, parameter => parameter.Id == -1002108);
            Assert.Equal(hostId, hostParameter.AsElementId64());
            Assert.Equal(hostId.ToString(System.Globalization.CultureInfo.InvariantCulture), hostParameter.AsValueString());

            using var full = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(doc.RawData,
                new System.Text.Json.JsonSerializerOptions { Converters = { new RvtIO.Model.ParameterListConverter() } }));
            Assert.Equal("9007199254741001", full.RootElement.GetProperty("SourceElementIds")
                .GetProperty(instance.TypeId.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetString());
            var jsonInstance = Assert.Single(full.RootElement.GetProperty("Elements").EnumerateArray(),
                row => row.TryGetProperty("SourceElementId", out var id) && id.GetString() == "2147483648");
            Assert.Equal("9007199254741001", jsonInstance.GetProperty("SourceTypeId").GetString());
            Assert.Equal("4294967305", jsonInstance.GetProperty("SourceHostId").GetString());
            Assert.Equal("4294967305", jsonInstance.GetProperty("Parameters").GetProperty("-1002108").GetString());
            using var compact = new MemoryStream();
            RvtIO.Compact.CompactJsonExporter.Export(doc.RawData, compact);
            using var compactJson = System.Text.Json.JsonDocument.Parse(compact.ToArray());
            var compactRows = compactJson.RootElement.GetProperty("data").GetProperty("collection").EnumerateArray().ToList();
            Assert.Contains(compactRows, row => row.TryGetProperty("object", out var id) && id.GetString() == "9007199254741001");
            var compactInstance = Assert.Single(compactRows, row => row.TryGetProperty("object", out var id) && id.GetString() == "2147483648");
            Assert.Contains("4294967305", compactInstance.GetRawText());
            Assert.Contains("9007199254741001", compactInstance.GetRawText());

            // These records carry links rather than a BRep. Supply a test body to exercise the geometry exporters.
            instance.Geometry = IfcExporterSkipReasonTests.Box(0, 10, 0, 10, 0, 10);
            instance.BoundingBox = instance.Geometry.BoundingBox;
            instance.SerializedCreatedPhaseId = 9;
            instance.Parameters.RemoveAll(parameter => parameter.Id == -1012100);
            instance.Parameters.Add(new RvtIO.Model.Parameter { Id = -1012100, Value = 9, StorageType = RvtIO.Model.StorageType.ElementId });
            var scene = RvtIO.Scene.RvtSceneReader.Read(doc, new RvtIO.Scene.RvtSceneOptions { ModelKey = "wide.rvt" }).Document;
            scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(scene));
            var sceneElement = Assert.Single(scene.Elements, element => element.Id == instance.Id);
            Assert.Contains(scene.Instances, placement => placement.ElementId == sceneElement.Id);
            Assert.Contains(scene.PropertySets.SelectMany(set => set.Properties), property =>
                property.Name == "Revit Type ID" && property.Value.Text == "9007199254741001");

            using var ifc = new StringWriter();
            new RvtIO.Ifc.IfcExporter().Export(doc.RawData, ifc);
            string fallbackGuid = RvtIO.Ifc.IfcGuid.FromElementId(instanceId);
            Assert.Contains(ifc.ToString().Split('\n'), line => line.StartsWith('#')
                && line.Contains($"IFCBUILDINGELEMENTPROXY('{fallbackGuid}'", StringComparison.Ordinal)
                && line.Contains("'2147483648'", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }

        ElementCensusTests.Rec Body(long owner, string name, params long[] references) => new((ulong)owner,
            [.. BitConverter.GetBytes(Tag(name)), .. BitConverter.GetBytes(owner), .. references.SelectMany(BitConverter.GetBytes)]);
        static byte[] Paged(byte[] bytes) => RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(bytes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StrictExportAcceptsFramedWideChainsWithTerminators(bool emptyGeometry)
    {
        string path = TestFiles.Scratch($"terminated-wide-{Guid.NewGuid():N}.rvt");
        string output = Path.ChangeExtension(path, ".json");
        WriteWideProject(path, terminated: true, emptyGeometry: emptyGeometry);

        var diagnostics = new RvtReadDiagnostics();
        var model = new RvtFileReader(new RvtReaderOptions { Diagnostics = diagnostics }).Read(path);
        Assert.Equal(3, model.Elements.Count);
        Assert.All(diagnostics.Streams, s => Assert.Null(s.StoppedEarly));
        Assert.Equal(0, global::Program.Main([path, output, "--strict"]));
        Assert.True(File.Exists(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SceneReportsUnreadTailOfUnframedWideStream(bool sourceGeometry)
    {
        string path = TestFiles.Scratch($"unframed-wide-tail-{Guid.NewGuid():N}.rvt");
        WriteWideProject(path, terminated: true, unreadTail: true);

        var scene = RvtIO.Scene.RvtSceneReader.Read(path, new RvtIO.Scene.RvtSceneOptions
        {
            ModelKey = "wide", ReadSourceSceneGeometry = sourceGeometry,
        });
        Assert.Contains(scene.Diagnostics, d => d.Code == "stopped-early" && d.Message.Contains("Partitions/0"));
    }

    [Theory]
    [InlineData("none", "2438.4 mm")]
    [InlineData("empty", "2438.4 mm")]
    [InlineData("joined", null)]
    [InlineData("missing-header", null)]
    [InlineData("missing-body", null)]
    [InlineData("missing-owner", null)]
    [InlineData("empty-body", null)]
    [InlineData("duplicate-empty", "2438.4 mm")]
    [InlineData("duplicate-joined", null)]
    [InlineData("duplicate-unknown-tag", null)]
    [InlineData("duplicate-empty-body", null)]
    public void PreopenedDocumentKeepsCutLengthOnlyWithCompleteConnectionEvidence(string connection, string? expected)
    {
        const long beamId = 8, connectionId = 9;
        var (schemaBytes, ids) = BuildSchema(model: true, framingConnections: true);
        var schema = FileSchema.Parse(schemaBytes)!;
        ushort Tag(string name) => (ushort)schema.ByName(name)!.Id;
        ElementCensusTests.Rec Header(long id, BuiltInCategory category) => new((ulong)id,
            [.. BitConverter.GetBytes(Tag("ElementHeader")), .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes((long)category)]);
        ElementCensusTests.Rec Body(long id, string name, byte[] tail, bool unknownTag = false)
        {
            byte[] bytes = [.. BitConverter.GetBytes(unknownTag ? ushort.MaxValue : Tag(name)), .. BitConverter.GetBytes(id), .. tail];
            var checksum = new ICSharpCode.SharpZipLib.Checksum.Adler32();
            checksum.Update(bytes);
            return new((ulong)id, bytes, (uint)checksum.Value);
        }
        var headers = new List<ElementCensusTests.Rec> { Header(beamId, BuiltInCategory.OST_StructuralFraming) };
        var bodies = new List<ElementCensusTests.Rec> { Body(beamId, "FamilyInstance", [.. BitConverter.GetBytes(-1L), .. BitConverter.GetBytes(-1L)]) };
        var rows = new List<(ulong, int, ulong, long)> { (beamId, 0, beamId, -1) };
        bool duplicate = connection.StartsWith("duplicate-", StringComparison.Ordinal);
        byte[] members = [.. BitConverter.GetBytes(1), .. BitConverter.GetBytes(beamId), .. BitConverter.GetBytes(-1)];
        if (connection != "none")
        {
            rows.Add((connectionId, 0, connectionId, -1));
            if (connection is not ("missing-header" or "missing-owner")) headers.Add(Header(connectionId, BuiltInCategory.OST_StructConnections));
            if (connection == "empty-body") bodies.Add(new((ulong)connectionId, [], 1));
            else if (connection is not ("missing-body" or "missing-owner"))
                bodies.Add(Body(connectionId, "StructuralConnectionHandler", connection == "empty" || duplicate ? new byte[4] : members));
            if (duplicate)
                bodies.Add(connection == "duplicate-empty-body" ? new((ulong)connectionId, [], 1)
                    : Body(connectionId, "StructuralConnectionHandler", connection == "duplicate-empty" ? new byte[4] : members,
                        unknownTag: connection == "duplicate-unknown-tag"));
        }
        var geometry = headers.Select(header => new ElementCensusTests.Rec(header.Owner, [], 1)).Append(new(ulong.MaxValue, [], 3)).ToArray();
        headers.Add(new(ulong.MaxValue, [], 0));
        bodies.Add(new(ulong.MaxValue, [], 3));
        byte[] partition = ElementCensusTests.Partition(Tag, 8, (false, [headers.ToArray(), bodies.ToArray(), geometry]));
        if (connection is not ("missing-header" or "missing-body"))
        {
            using var stored = new MemoryStream(partition);
            Assert.True(PartitionFraming.VerifyStreamRecords(stored, PartitionFraming.TagsOf(FormatsSchema.TryParse(schemaBytes)!)!.Value, 8, out var failure), failure);
        }
        static byte[] Paged(byte[] bytes) => RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(bytes));
        string path = Path.Combine(Path.GetTempPath(), $"framing-{Guid.NewGuid():N}.rvt");
        try
        {
            CoverageCensusTests.WriteFile(path, ("BasicFileInfo", RvtWriterTests.BuildBasicFileInfoBytes(2027)), ("Formats/Latest", Paged(schemaBytes)),
                ("Global/ElemTable", Paged(ElemTable(ids, rows.ToArray()))), ("Global/History", Paged(new byte[64])), ("Partitions/0", partition));
            var document = RvtDocument.Open(path);
            if (connection is "joined" or "duplicate-joined") Assert.Equal((int)beamId, Assert.Single(document.RawData.ConnectedMembers!));
            else if (expected != null) Assert.Empty(document.RawData.ConnectedMembers!);
            else Assert.Null(document.RawData.ConnectedMembers);
            var beam = Assert.IsType<Element>(document.GetElement((int)beamId));
            Assert.Equal("FamilyInstance", beam.NativeRootClassName);
            Assert.Equal((int)BuiltInCategory.OST_StructuralFraming, beam.CategoryId);
            // Supply the same proven solid and straight driver in every case; only the connection evidence comes from the partition.
            beam.CurveDriverLineDirection = (1, 0, 0);
            beam.FramingCopingDistance = -1;
            beam.Geometry = new GeometryData { Faces = [new GeoFace([0, 0, 0], [0, 0, 1]) { OuterVertices = [[1, 0, 0], [9, 0, 0], [9, 1, 0]] }] };
            var triangle = new TriangleMesh { Positions = [1, 0, 0, 9, 0, 0, 9, 1, 0], Indices = [0, 1, 2], Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1] };
            var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = beam.Id, Meshes = [triangle] }] };
            var scene = RvtSceneReader.Read(document, meshes, new RvtSceneOptions { ModelKey = "framing" }).Document;
            var reopened = IOScene.SceneJson.Read(IOScene.SceneJson.Write(scene));
            var properties = Assert.Single(reopened.PropertySets, set => set.Key == "revit:instance").Properties;
            Assert.Equal(expected, properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)BuiltInParameter.STRUCTURAL_FRAME_CUT_LENGTH}")?.Value.Text);
        }
        finally { File.Delete(path); }
    }

    /// <summary>A wide-layout project of a wall, a family symbol and an instance of it: the reader reads it by its own layout. The file holds no geometry, but its model is not empty.</summary>
    internal static void WriteWideProject(string path) => WriteWideProject(path, terminated: false);

    private static void WriteWideProject(string path, bool terminated, bool unreadTail = false, bool emptyGeometry = false)
    {
        const long instanceId = 2147483648L, typeId = 0x20_0000_0000_0009L;
        var (schemaBytes, ids) = BuildSchema(model: true);
        var schema = FileSchema.Parse(schemaBytes)!;
        ushort Tag(string name) => (ushort)schema.ByName(name)!.Id;
        ElementCensusTests.Rec Header(long id, long category) => new((ulong)id,
            [.. BitConverter.GetBytes(Tag("ElementHeader")), .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes(category)]);
        ElementCensusTests.Rec Body(long owner, string name, params long[] references) => new((ulong)owner,
            [.. BitConverter.GetBytes(Tag(name)), .. BitConverter.GetBytes(owner), .. references.SelectMany(BitConverter.GetBytes)]);
        ElementCensusTests.Rec[] headers = [Header(9, -2000011), Header(instanceId, -2000151), Header(typeId, -2000151)];
        ElementCensusTests.Rec[] bodies = [Body(9, "Wall"), Body(instanceId, "FamilyInstance", typeId, 9), Body(typeId, "FamilySymbol")];
        ElementCensusTests.Rec[] geometry = [];
        if (terminated)
        {
            var endHeaders = new ElementCensusTests.Rec(ulong.MaxValue, [], 0);
            var endBlocks = new ElementCensusTests.Rec(ulong.MaxValue, [], 3);
            // An empty body is an item that exact framing accounts for and the search for sections stops at.
            geometry = [.. headers.Select((r, i) => WithChecksum(new ElementCensusTests.Rec(r.Owner, emptyGeometry && i == 0 ? [] : [0, 0]))), endBlocks];
            headers = [.. headers, endHeaders];
            bodies = [.. bodies.Select(WithChecksum), endBlocks];
        }
        static ElementCensusTests.Rec WithChecksum(ElementCensusTests.Rec record)
        {
            var checksum = new ICSharpCode.SharpZipLib.Checksum.Adler32();
            checksum.Update(record.Body);
            return record with { Extra = (uint)checksum.Value };
        }
        byte[] part;
        if (unreadTail)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            foreach (var (records, blocks) in new[] { (headers, false), (bodies, true), (geometry, true) })
                foreach (var record in records)
                {
                    writer.Write(record.Owner);
                    if (blocks) writer.Write(record.Extra);
                    writer.Write(record.Body.Length);
                    writer.Write(record.Body);
                    writer.Write(record.Body.Length);
                }
            writer.Write("Unread synthetic tail"u8);
            part = RvtIO.Writing.GzipMember.Write(stream.ToArray());
        }
        else
        {
            part = ElementCensusTests.Partition(Tag, 8, (false, [headers, bodies, geometry]));
            if (terminated)
            {
                using var stored = new MemoryStream(part);
                var tags = PartitionFraming.TagsOf(FormatsSchema.TryParse(schemaBytes)!)!.Value;
                Assert.True(PartitionFraming.VerifyStreamRecords(stored, tags, 8, out var failure), failure);
            }
        }
        static byte[] Paged(byte[] bytes) => RvtIO.Writing.PageCodec.EncodePadded(RvtIO.Writing.GzipMember.Write(bytes));
        var streams = new List<(string, byte[])>
        {
            ("BasicFileInfo", RvtWriterTests.BuildBasicFileInfoBytes(2027)),
            ("Formats/Latest", Paged(schemaBytes)),
            ("Global/ElemTable", Paged(ElemTable(ids, (9, 0, 9, -1), (instanceId, 0, instanceId, 9), (typeId, 0, typeId, -1)))),
            ("Partitions/0", part),
        };
        if (terminated) streams.Add(("Global/History", Paged(new byte[64])));
        CoverageCensusTests.WriteFile(path, streams.ToArray());
    }

    [Theory]
    [InlineData("Rebar", "RebarBarType", 7)]
    [InlineData("RebarInSystem", "RebarBarType", 7)]
    [InlineData("Rebar", "Level", -1)]
    public void WideElementUsesTheDecodedBarTypeWhenItsTargetIsARebarBarType(string root, string target, int expected)
    {
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()) };
        state.NativeRootClassNames[8] = root;
        state.NativeRootClassNames[7] = target;
        state.RebarBars[8] = new RebarBars(7, 0, null, []);
        var info = new RevitFileInfo();

        ElementBuilder.BuildElemTableElement(8, 0, state, info);

        Assert.Equal(expected, Assert.Single(info.Elements).TypeId);
    }

    private static byte[] OnlyOther()
    {
        var w = new SchemaWriter();
        w.Add("Other", 0);
        return w.ToArray();
    }


    private static byte[] Record(Ids ids, ulong id, int[] regenEpisodes, long category, int tail = 8)
    {
        var p = new MemoryStream();
        p.Write(BitConverter.GetBytes((ushort)ids.Header));
        p.Write(BitConverter.GetBytes((uint)regenEpisodes.Length));
        foreach (int episode in regenEpisodes)
        {
            p.Write(BitConverter.GetBytes(-1L)); p.Write(BitConverter.GetBytes(1L)); p.Write(BitConverter.GetBytes((ushort)3));
            p.Write(BitConverter.GetBytes(episode));
        }
        p.Write(BitConverter.GetBytes(category));
        p.Write(new byte[tail]);
        return Frame(id, null, p.ToArray());
    }

    private static byte[] Block(ulong id, int classId, int payloadLength = 40)
    {
        var p = new byte[payloadLength];
        BitConverter.GetBytes((ushort)classId).CopyTo(p, 0);
        return Frame(id, 0xDEADBEEFu, p);
    }

    /// <summary>A record has no word between the id and the size; a block has one.</summary>
    private static byte[] Frame(ulong id, uint? word, byte[] payload)
    {
        var s = new MemoryStream();
        s.Write(BitConverter.GetBytes(id));
        if (word is uint w) s.Write(BitConverter.GetBytes(w));
        s.Write(BitConverter.GetBytes((uint)payload.Length));
        s.Write(payload);
        s.Write(BitConverter.GetBytes((uint)payload.Length));
        return s.ToArray();
    }

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void BuildIndex_ReadsHeaderCategoryAndTheElementDerivedBlockClass()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var junk = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
        var data = Join(
            Record(ids, 10, [], -2000011),
            Block(10, ids.Level),
            junk,
            Record(ids, 11, [4, 9], -1),                 // two regeneration entries before the category
            Block(11, ids.Other),                        // not an Element class: no root class
            Block(11, ids.Wall),
            Record(ids, 99, [], 5),                      // id not wanted
            Record(ids, 12, [], 0x1_0000_0000));         // a category beyond 32 bits is unknown
        var index = WideElementRecords.BuildIndex([[data[..30], data[30..]]], schema, new HashSet<uint> { 10, 11, 12, 13 })!;
        Assert.Equal(-2000011, index.HeaderCategories[10]);
        Assert.Equal(-1, index.HeaderCategories[11]);
        Assert.Null(index.HeaderCategories[12]);
        Assert.False(index.HeaderCategories.ContainsKey(99));
        Assert.False(index.HeaderCategories.ContainsKey(13));
        Assert.Equal(ids.Level, index.RootClasses[10]);
        Assert.Equal(ids.Wall, index.RootClasses[11]);
        Assert.False(index.RootClasses.ContainsKey(12));
        Assert.Equal(4, index.Records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildIndex_KeepsDistinctWideOwnersAndTheirRootBlocks(bool framed)
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        const long wideId = 9007199254741001L;
        byte[] narrowHeader = Record(ids, 9, [], -2000011);
        byte[] narrowBlock = Block(9, ids.Wall);
        byte[] wideHeader = Record(ids, wideId, [], -2000240);
        byte[] wideBlock = Block(wideId, ids.Level);
        byte[] data = Join(narrowHeader, narrowBlock, wideHeader, wideBlock);
        int wideAt = narrowHeader.Length + narrowBlock.Length;
        var frame = new PartitionFraming.Framed([data],
            [new(101, 9, 0, narrowHeader.Length), new(102, 9, narrowHeader.Length, narrowBlock.Length),
             new(101, wideId, wideAt, wideHeader.Length), new(102, wideId, wideAt + wideHeader.Length, wideBlock.Length)], 8);
        var roots = new List<long>();
        WideElementRecords.Index? preview = null;
        var index = WideElementRecords.BuildIndexWithPartitions([[data]], schema, id => id is 9 or wideId,
            (id, _, _, _, _, _) => roots.Add(id), framed ? [frame] : null, beforeFramedRoots: prepared =>
            {
                Assert.Empty(roots);
                preview = prepared;
            })!;
        if (framed) Assert.Same(preview, index);
        else Assert.Null(preview);
        Assert.Equal([9L, wideId], roots);
        Assert.Equal(ids.Wall, index.RootClasses[9]);
        Assert.Equal(ids.Level, index.RootClasses[wideId]);
        Assert.Equal(-2000011, index.HeaderCategories[9]);
        Assert.Equal(-2000240, index.HeaderCategories[wideId]);
    }

    [Fact]
    public void FramedPreviewReusesHeadersAndKeepsConflictingRootsInPartitionOrder()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        using var scratch = new CountingReadStream();
        var store = new PartitionChunks.Backing(scratch);
        var level = Block(10, ids.Level);
        var wall = Block(10, ids.Wall);
        var firstHeader = Record(ids, 10, [], -5);
        var secondHeader = Record(ids, 10, [], -6);
        var otherHeader = Record(ids, 11, [], -7);
        var first = FrameOf(7, (102, 11, ids.Wall, Block(11, ids.Wall)), (102, 10, ids.Level, level),
            (101, 10, ids.Header, firstHeader));
        var second = FrameOf(2, (101, 11, ids.Header, otherHeader), (101, 10, ids.Header, secondHeader),
            (102, 10, ids.Wall, wall));
        var roots = new List<(long Owner, int Class, int? Partition)>();
        long headerBytes = firstHeader.Length + secondHeader.Length + otherHeader.Length;
        WideElementRecords.Index? preview = null;
        var index = WideElementRecords.BuildIndexWithPartitions([first.Segments, second.Segments], schema,
            _ => { Assert.Null(preview); return true; },
            (id, data, start, size, cls, partition) =>
            {
                Assert.NotNull(preview);
                roots.Add((id, cls, partition));
                Assert.Equal((cls == ids.Level ? level : wall)[16..^4], data.AsSpan(start, size).ToArray());
            }, [first, second], beforeFramedRoots: prepared =>
            {
                Assert.Equal(headerBytes, scratch.BytesRead);
                Assert.Null(prepared.HeaderCategories[10]);
                Assert.Equal(-7, prepared.HeaderCategories[11]);
                Assert.Empty(prepared.RootClasses);
                preview = prepared;
            });

        Assert.NotNull(index);
        Assert.Same(preview, index);
        Assert.Equal((3, 3), (index.Records, index.Blocks));
        Assert.Equal([(10L, ids.Level, (int?)7), (10L, ids.Wall, (int?)2)], roots);
        Assert.Equal(headerBytes + level.Length + wall.Length, scratch.BytesRead);

        PartitionFraming.Framed FrameOf(int partition, params (int Channel, ulong Owner, int Class, byte[] Data)[] rows)
        {
            var chunks = new PartitionChunks(store);
            var items = new List<PartitionFraming.ProjectItem>();
            long offset = 0;
            foreach (var (channel, owner, cls, data) in rows)
            {
                chunks.Add(data);
                items.Add(new(channel, owner, offset, data.Length, (ushort)cls));
                offset += data.Length;
            }
            return new(chunks, items, 8, partition);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void FramedRootsBorrowSegmentsOnlyDuringSynchronousWalks(bool borrow, bool preview)
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        using var scratch = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var items = new List<PartitionFraming.ProjectItem>();
        var headers = new List<byte[]>();
        var blocks = new List<byte[]>();
        long at = 0;
        for (ulong id = 1; id <= 3; id++)
        {
            var header = Record(ids, id, [], -5);
            items.Add(new(101, id, at, header.Length, (ushort)ids.Header));
            at += header.Length;
            headers.Add(header);
        }
        for (ulong id = 1; id <= 3; id++)
        {
            var block = Block(id, ids.Level);
            block[^5] = (byte)id;
            items.Add(new(102, id, at, block.Length, (ushort)ids.Level));
            at += block.Length;
            blocks.Add(block);
        }
        segments.Add(Join(headers.ToArray()));
        segments.Add(blocks[0]);
        segments.Add(blocks[1][..27]);
        segments.Add(Join(blocks[1][27..], blocks[2]));
        var frame = new PartitionFraming.Framed(segments, items, 8);
        var buffers = new List<byte[]>();
        bool shown = false;
        var index = WideElementRecords.BuildIndexWithPartitions([segments], schema, _ => true,
            (id, data, start, size, _, _) =>
            {
                Assert.Equal(preview, shown);
                Assert.Equal(blocks[(int)id - 1][16..^4], data.AsSpan(start, size).ToArray());
                buffers.Add(data);
            }, [frame], beforeFramedRoots: preview ? _ => shown = true : null, borrowRootBuffer: borrow);

        Assert.Equal(3, index!.RootClasses.Count);
        Assert.Equal(3, buffers.Count);
        Assert.Equal(borrow, ReferenceEquals(buffers[0], buffers[2]));
        if (!borrow) Assert.Equal(blocks[0], buffers[0]);
        Assert.Equal(at, scratch.BytesRead);
    }

    [Theory]
    [InlineData(1, 2, false, 7)]
    [InlineData(2, 1, false, 11)]
    [InlineData(1, 1, false, 0)]
    [InlineData(1, 2, true, 0)]
    public void DuplicateRootsRequireOneRoutedPhaseOrderAndAnAgreedClass(
        int firstPartition, int secondPartition, bool conflictingClass, int expectedPhase)
    {
        var (stream, ids) = BuildSchema(model: true, routedRoots: true);
        var schema = FileSchema.Parse(stream)!;
        ushort phases = (ushort)schema.ByName("AllProjectPhases")!.Id;
        var first = Part(firstPartition, phases, 7);
        var second = Part(secondPartition, conflictingClass ? (ushort)ids.Wall : phases, 11);
        var state = new ParsingState
        {
            AllKnownIds = [1],
            IncrementRoutedPartitions = new Dictionary<ulong, int> { [1] = 1 },
        };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);
        RvtFileReader.ReadWideElementIndex(root, state, [first.Segments, second.Segments], [first, second], schema, null);

        Assert.Equal(!conflictingClass, state.NativeRootClassNames.ContainsKey(1));
        Assert.False(state.NativeParams.ContainsKey(1));
        Assert.Equal(expectedPhase == 0 ? 0 : 1, state.ProjectPhaseOrderSource.BlockCount);
        if (expectedPhase == 0) Assert.Null(state.ProjectPhaseOrderSource.PhaseIds);
        else Assert.Equal([expectedPhase, 0], state.ProjectPhaseOrderSource.PhaseIds!);

        PartitionFraming.Framed Part(int partition, ushort cls, long phase)
        {
            var header = Record(ids, 1, [], -5);
            var block = Frame(1, 0, [.. BitConverter.GetBytes(cls), .. BitConverter.GetBytes(1L),
                .. BitConverter.GetBytes(2), .. BitConverter.GetBytes(phase), .. BitConverter.GetBytes(0L)]);
            return new([header, block], [new(101, 1, 0, header.Length), new(102, 1, header.Length, block.Length)], 8, partition);
        }
    }

    [Theory]
    [InlineData(null, "Horizontal")]
    [InlineData("GLine", "Horizontal")]
    [InlineData("GArc", null)]
    [InlineData("FutureDriveCurve", null)]
    public void FramingOrientationUsesTheCurveClassFromTheSourceSchema(string? curve, string? expected)
    {
        var w = new SchemaWriter();
        int driver = w.Add("CurveDriver", 0, Pointer("m_pCrv"));
        string familyDriverName = TfClassNames.NameOf(1708)!;
        int familyDriver = w.Add(familyDriverName, driver, Scalar("m_orientation", 4));
        int instance = w.Add("FamilyInstance", 0, Pointer("m_pCurveDriver"));
        int curveClass = curve == null ? 0 : w.Add(curve, 0);
        var fields = new WideNativeParams(FileSchema.Parse(w.ToArray())!.Document, captureSceneMetadata: true);
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write((ushort)instance);
        writer.Write(21u); writer.Write((ushort)familyDriver);
        writer.Write(curveClass == 0 ? 0u : 22u);
        if (curveClass != 0) writer.Write((ushort)curveClass);
        writer.Write(1);
        byte[] bytes = payload.ToArray();
        var walk = fields.Walker.Run(bytes, 0, bytes.Length, instance);
        Assert.True(walk.Exact, walk.Error);
        var native = fields.Build(walk, instance)!;
        Assert.Equal(1, native.Fields["1708:m_orientation"]);
        var beam = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            AssocSketchPlaneId = 2,
            Parameters = [new Parameter { Id = (int)BuiltInParameter.STRUCTURAL_BEAM_ORIENTATION,
                Value = native.Fields["1708:m_orientation"], StorageType = StorageType.Integer, FromNativeFields = true }],
        };
        ElementBuilder.ApplyFamilyPlacement(native, beam);
        var plane = new Element { Id = 2, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = 7 };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [beam, plane] });
        var orientation = new SceneParameters(document).Read(beam, isType: false).SingleOrDefault(p => p.Name == "Orientation");
        Assert.Equal(expected, orientation?.Value.Text);
    }

    // CEILING_THICKNESS of a ceiling type needs a thick one without a vertical region grid; a source geometry read says so too.
    [Theory]
    [InlineData(false, true, false, 2, 0.25, "114.3 mm")]
    [InlineData(true, true, false, 2, 0.25, "114.3 mm")]
    [InlineData(false, false, false, 2, 0.25, null)]
    [InlineData(true, false, false, 2, 0.25, null)]
    [InlineData(false, true, true, 2, 0.25, null)]
    [InlineData(true, true, true, 2, 0.25, null)]
    [InlineData(true, true, false, null, 0, "0 mm")]
    [InlineData(true, true, false, -1, 0, "0 mm")]
    [InlineData(true, true, false, 2, 1e30, null)]
    public void ACeilingTypeKeepsItsThicknessOnlyWhenThickAndWithoutAGrid(
        bool readSceneGeometry, bool thick, bool grid, int? count, double firstWidth, string? expected)
    {
        CheckCeilingTypeThickness(readSceneGeometry, thick, grid, count, firstWidth, expected, keepExportProvenance: true);
        CheckCeilingTypeThickness(readSceneGeometry, thick, grid, count, firstWidth, expected, keepExportProvenance: false);
    }

    private static void CheckCeilingTypeThickness(bool readSceneGeometry, bool thick, bool grid, int? count,
        double firstWidth, string? expected, bool keepExportProvenance)
    {
        var (stream, ids) = BuildSchema(model: true, ceiling: true);
        var schema = FileSchema.Parse(stream)!;
        ushort Id(string name) => (ushort)schema.ByName(name)!.Id;
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write(Id("CompoundCeilingType"));
        writer.Write(1L);                                       // m_id
        writer.Write(count.HasValue ? 22u : 0u);
        if (count.HasValue) writer.Write(Id("CompoundStructure"));
        writer.Write(thick);
        if (count.HasValue)
        {
            writer.Write(count.Value);                          // m_layers
            if (count > 0)
                foreach (double width in new[] { firstWidth, 0.125 })
                {
                    writer.Write(width); writer.Write(1); writer.Write(0); writer.Write(-1L); writer.Write(-1L); writer.Write(0);
                    writer.Write(false);
                }
            if (grid) { writer.Write(23u); writer.Write(Id("VerticalRegionsStructure")); }
            else writer.Write(0u);
            writer.Write(-1L); writer.Write(0);                 // the coarse scale fill
            if (grid) writer.Write(0);
        }
        var header = Record(ids, 1, [], -2000038);
        var block = Frame(1, 0, payload.ToArray());
        var part = new PartitionFraming.Framed([header, block],
            [new(101, 1, 0, header.Length), new(102, 1, header.Length, block.Length)], 8, 1);
        var state = new ParsingState { AllKnownIds = [1], KeepExportProvenance = keepExportProvenance };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);

        RvtFileReader.ReadWideElementIndex(root, state, [part.Segments], [part], schema, null, readSceneGeometry,
            sceneOnly: true);

        Assert.Equal(count > 0, state.HostTypeFields.ContainsKey(1));
        if (count > 0) Assert.Equal(count, state.HostTypeFields[1].Layers!.Length);
        var type = new Element { Id = 1, CategoryId = -2000038, NativeRootClassName = "CompoundCeilingType" };
        ElementBuilder.ApplyHostTypeCompoundStructures([type], state);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [type] });
        var thickness = new SceneParameters(document).Read(type, isType: true).SingleOrDefault(p => p.Name == "Thickness");
        Assert.Equal(expected, thickness?.Value.Text);
    }

    // A scene takes the perimeter of a slab only where the history says that nothing cuts it.
    [Theory]
    [InlineData("Floor", true)]
    [InlineData("Ceiling", true)]
    [InlineData("BuildingPad", true)]
    [InlineData("RoofSoffit", true)]
    [InlineData("HostObj", false)]
    public void ASceneReadKeepsTheCutHistoryOfASlab(string recordClass, bool kept)
    {
        var (state, _) = ReadSlab(recordClass, "WallCutoutGStep");

        Assert.Equal(kept, state.HostCutOutSteps.ContainsKey(1));
        if (!kept) return;
        var step = Assert.Single(state.HostCutOutSteps[1]);
        Assert.Equal((31, true), (step.ElementId, step.Cutout));
        Assert.Same(state.HostCutOutSteps[1], ElementBuilder.CreateElemTableElement(1, 0, state, []).CutOutSteps);
    }

    // Every step of the cut-out phases counts, also one that names no other element and so is not listed.
    [Theory]
    [InlineData("WallCutoutGStep", 1, true)]
    [InlineData("CutPairGStep", 1, true)]
    [InlineData("CutoutSketchGStep", 0, true)]
    [InlineData("CleanPairGStep", 1, false)]
    public void ASceneReadTellsWhetherAStepCanCutASlab(string stepClass, int listed, bool mayCut)
    {
        var (state, _) = ReadSlab("Floor", stepClass);

        var steps = Assert.IsType<HostCutSteps>(state.HostCutOutSteps[1]);
        Assert.Equal((listed, mayCut), (steps.Count, steps.MayCutOutline));
    }

    [Theory]
    [InlineData("Floor", "CleanPairGStep", "8534.4 mm")]
    [InlineData("RoofSoffit", "CleanPairGStep", "8534.4 mm")]
    [InlineData("RoofSoffit", "CutPairGStep", null)]
    public void SourceSlabPerimeterUsesTheCutHistoryReadFromTheRecord(string recordClass, string stepClass, string? expected)
    {
        var (state, _) = ReadSlab(recordClass, stepClass);
        var slab = ElementBuilder.CreateElemTableElement(1, 0, state, []);
        slab.Geometry = HostSolidTests.Box(10, 4, 1, 40);
        ElementBuilder.MeasureHostSolids(slab, state);
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [slab] });
        var properties = new SceneParameters(document).Read(slab, isType: false);
        Assert.Contains(properties, p => p.Name == "Area");
        Assert.Equal(expected, properties.SingleOrDefault(p => p.Name == "Perimeter")?.Value.Text);
    }

    // One floor whose cut-out phase holds one step of the class, read as a scene reads source geometry.
    private static (ParsingState State, Ids Ids) ReadSlab(string recordClass, string stepClass)
    {
        var (stream, ids) = BuildSchema(model: true, slab: true);
        var schema = FileSchema.Parse(stream)!;
        byte[] Id(string name) => BitConverter.GetBytes((ushort)schema.ByName(name)!.Id);
        var header = Record(ids, 1, [], -2000032);
        // the back reference of the step, then the element it names where its class has one
        byte[] named = stepClass == "CutoutSketchGStep" ? [] : BitConverter.GetBytes(31L);
        var block = Frame(1, 0, [.. Id(recordClass), .. BitConverter.GetBytes(1L),
            .. BitConverter.GetBytes(uint.MaxValue), .. Id("GeomStepList"),
            .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(uint.MaxValue), .. Id(stepClass),
            .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(2), .. named]);
        var part = new PartitionFraming.Framed([header, block],
            [new(101, 1, 0, header.Length), new(102, 1, header.Length, block.Length)], 8, 1);
        var state = new ParsingState { AllKnownIds = [1], ReadSourceSceneGeometry = true, KeepExportProvenance = false };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);

        RvtFileReader.ReadWideElementIndex(root, state, [part.Segments], [part], schema, null, readSceneGeometry: true, sceneOnly: true);
        return (state, ids);
    }

    // The IFC export of this layout takes the parts of a stair from sources of its own.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlyASceneReadsThePartsOfAStair(bool readSceneGeometry, bool sceneOnly)
    {
        var (stream, ids) = BuildSchema(model: true, stair: true);
        var schema = FileSchema.Parse(stream)!;
        ushort Id(string name) => (ushort)schema.ByName(name)!.Id;
        var header = Record(ids, 1, [], -2000120);
        var block = Frame(1, 0, [.. BitConverter.GetBytes(Id("StairsElement")), .. BitConverter.GetBytes(1L),
            .. BitConverter.GetBytes(22), .. BitConverter.GetBytes(Id("CellList")),
            .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(23), .. BitConverter.GetBytes(Id("StairsElementGroupHelper")),
            .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(200L), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(300L)]);
        var part = new PartitionFraming.Framed([header, block],
            [new(101, 1, 0, header.Length), new(102, 1, header.Length, block.Length)], 8, 1);
        var state = new ParsingState { AllKnownIds = [1] };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);

        RvtFileReader.ReadWideElementIndex(root, state, [part.Segments], [part], schema, null, readSceneGeometry, sceneOnly);

        if (readSceneGeometry && sceneOnly)
        {
            var stair = Assert.Single(state.StairMembershipRoots).Value.Value!;
            Assert.Equal([200], stair.RunsAndLandings);
            Assert.Equal([300], stair.Supports);
        }
        else Assert.Empty(state.StairMembershipRoots);
    }

    // The source schema already counted the stair root; the framed walk of the shipped layout must keep its proof and count it once.
    // Another frame of the same stair, here one in a partition without its header, is a second root for both. It stays one when
    // the root the source schema read is in a stream without framing.
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, true, true)]
    public void ASourceSchemaStairCountsOnlyItsOwnFrameOnceInTheFramedWalk(
        bool otherRoot, bool otherFirst, bool classAndOwnPayloadsOnly, bool sourceUnframed)
    {
        var (stream, ids) = BuildSchema(model: true, stair: true);
        var schema = FileSchema.Parse(stream)!;
        ushort Id(string name) => (ushort)schema.ByName(name)!.Id;
        byte[] ParentBlock()
        {
            using var payload = new MemoryStream();
            using var writer = new BinaryWriter(payload);
            writer.Write(Id("StairsElement"));
            writer.Write(1L);
            writer.Write(22u); writer.Write(Id("CellList"));
            writer.Write(2); writer.Write(23u); writer.Write(Id("StairsElementGroupHelper"));
            writer.Write(24u); writer.Write(Id("MultistoryStairsDataCell"));
            writer.Write(1); writer.Write(200L);        // m_runAndLandings
            writer.Write(1); writer.Write(300L);        // m_supports
            writer.Write(2); writer.Write(11L); writer.Write(0); writer.Write(12L); writer.Write(1); // the copy levels
            writer.Write(-1L); writer.Write(9);        // m_instancesUpToLevelId, m_nextIndex
            return Frame(1, 0, payload.ToArray());
        }
        byte[] ChildBlock(ulong id, string className) =>
            Frame(id, 0, [.. BitConverter.GetBytes(Id(className)), .. BitConverter.GetBytes((long)id)]);
        var sourceItems = new List<PartitionFraming.ProjectItem>();
        using var sourceStream = new MemoryStream();
        void Add(ushort channel, ulong owner, byte[] record)
        {
            sourceItems.Add(new(channel, owner, sourceStream.Length, record.Length));
            sourceStream.Write(record);
        }
        foreach (ulong id in new ulong[] { 1, 200, 300 }) Add(101, id, Record(ids, id, [], id == 1 ? -2000120 : -2000919));
        Add(102, 1, ParentBlock());
        Add(102, 200, ChildBlock(200, "StairsRun"));
        Add(102, 300, ChildBlock(300, "StairsSupport"));
        var source = new PartitionFraming.Framed([sourceStream.ToArray()], sourceItems, 8, 1);
        byte[] otherBlock = ParentBlock();
        var other = new PartitionFraming.Framed([otherBlock], [new(102, 1, 0, otherBlock.Length)], 8, 2);
        PartitionFraming.Framed[] sources = !otherRoot ? [source] : otherFirst ? [other, source] : [source, other];
        var state = new ParsingState
        {
            AllKnownIds = [1, 200, 300], ElemRecOwningElementIds = new() { [1] = -1, [200] = 1, [300] = 1 },
        };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);
        RvtFileReader.ReadWideElementIndex(root, state, [.. sources.Select(frame => frame.Segments)],
            [.. sources.Select(frame => sourceUnframed && frame == source ? null : frame)], schema, null,
            readSceneGeometry: true, sceneOnly: true);
        var stair = Assert.Single(state.StairMembershipRoots).Value.Value!;
        Assert.Equal([11, 12], stair.MultistoryCopyLevelIds);

        // The written frames of the shipped layout hold the same roots.
        byte[] legacy;
        using (var bytes = new MemoryStream())
        using (var writer = new BinaryWriter(bytes))
        {
            byte[] payload = [0x61, 0x0E, 1, 0, 2, 0, 3, 0];
            writer.Write(1u); writer.Write(0u); writer.Write((uint)payload.Length); writer.Write(payload); writer.Write((uint)payload.Length);
            legacy = bytes.ToArray();
        }
        state.FramedPartitions =
        [
            .. sources.Select(frame => sourceUnframed && frame == source ? null
                : new PartitionFraming.Framed([legacy], [new(102, 1, 0, legacy.Length)], 4, frame.Partition)),
        ];

        RvtFileReader.RecordFramedRoots(state, classAndOwnPayloadsOnly: classAndOwnPayloadsOnly);
        var counted = new StairComponentSource.ElementClassRoot(otherRoot ? 2 : 1, otherRoot ? null : (ushort)3681);
        // A partly framed file records only the class of a framed root that is not the current one.
        bool otherMembership = otherRoot && !sourceUnframed;
        Assert.Equal(new StairComponentSource.MembershipRoot(otherMembership ? 2 : 1, otherMembership ? null : stair),
            state.StairMembershipRoots[1]);
        Assert.Equal(counted, state.OwnedElementClassRoots[1]);
        // The framed count holds no frame of a stream without framing.
        Assert.Equal(sourceUnframed ? new StairComponentSource.ElementClassRoot(1, null) : counted, state.WalkedElementClassRoots[1]);

        var parent = new Element { Id = 1, CategoryId = -2000120 };
        StairComponentSource.Apply([parent, new Element { Id = 200 }, new Element { Id = 300 }], state);
        if (otherRoot)
        {
            Assert.Null(parent.SerializedStairCopyLevelIds);
            Assert.Null(parent.SerializedStairCore);
            return;
        }
        Assert.Equal([11, 12], parent.SerializedStairCopyLevelIds);
        Assert.Equal([new StairComponentSource.CoreComponent(200, 3708), new StairComponentSource.CoreComponent(300, 3727)],
            parent.SerializedStairCore!);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public void AForeignStairRunCannotProveStairMembership(int document, bool rewritten)
    {
        var state = ReadNarrowStair(document);
        Assert.Equal(document, state.NativeParams[200].Fields["m_docAccess"]);
        if (rewritten)
        {
            // The rewritten payload need not match the shipped field layout. It uses the source seed.
            state.R22View = true;
            state.FramedPartitions = [NarrowStairPartition(1,
                (102, 1, RootIdentityBlock(1, 3681, 1)), (102, 200, RootIdentityBlock(200, 3708, document)))];
        }

        RvtFileReader.RunTfStreamWalk(state);
        if (rewritten)
            Assert.Equal(document == 1 ? (ushort?)3708 : null, state.WalkedElementClassRoots[200].ClassId);
        var stair = ApplyNarrowStair(state);
        if (document == 1) Assert.Equal(new[] { 300 }, stair.SerializedStairCopyLevelIds);
        else Assert.Null(stair.SerializedStairCopyLevelIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnframedPartitionWithholdsSceneCopiesButKeepsIfcCopies(bool rewritten)
    {
        string path = TestFiles.Scratch($"stair-copies-{Guid.NewGuid():N}.ifc");
        try
        {
            string framed = Export(unframed: false);
            Assert.Equal(framed, Export(unframed: true));
        }
        finally { File.Delete(path); }

        string Export(bool unframed)
        {
            var state = ReadNarrowStair(1);
            state.R22View = rewritten;
            var own = rewritten
                ? NarrowStairPartition(1, (102, 1, RootIdentityBlock(1, 3681, 1)), (102, 200, RootIdentityBlock(200, 3708, 1)))
                : state.FramedPartitions![0]!;
            state.FramedPartitions = unframed ? [own, null] : [own];
            RvtFileReader.RunTfStreamWalk(state);
            Assert.Equal(unframed, state.StairRootCountIncomplete);

            var stair = IfcExporterSlabCommonPropertySetTests.Slab(1, 101, "stair", -2000120, "OST_Stairs", null);
            var run = IfcExporterSlabCommonPropertySetTests.Slab(200, 201, "run", -2000919, "OST_StairsRuns", null);
            var info = new RevitFileInfo { Elements = [stair, run, Level(10, "base", 0), Level(300, "copy", 12.5)] };
            StairComponentSource.Apply(info.Elements, state);
            Assert.Single(stair.SerializedStairCore!);
            stair.SerializedStairBaseLevelId = 10;
            const int baseLevelParam = (int)BuiltInParameter.STAIRS_BASE_LEVEL_PARAM;
            stair.Parameters.Add(new Parameter { Id = baseLevelParam, Definition = new Definition { Id = baseLevelParam }, StorageType = StorageType.ElementId, Value = 10 });

            var meshes = RvtIO.Meshes.ElementMeshes.Extract(RvtDocument.FromInfo(info));
            var drawn = Assert.Single(meshes.Elements, element => element.ElementId == 200);
            Assert.Equal(unframed ? [3.7] : new[] { 3.7, 16.2 }, drawn.Meshes
                .Select(mesh => Math.Round(mesh.Positions.Where((_, index) => index % 3 == 2).Min(), 9)).Distinct().Order());

            new Ifc.IfcExporter { Profile = Ifc.IfcProfile.Current, Timestamp = DateTimeOffset.UnixEpoch }.Export(info, path);
            string step = File.ReadAllText(path);
            Assert.Equal(2, step.Split("=IFCSTAIR(", StringSplitOptions.None).Length - 1);
            Assert.Equal(2, step.Split("=IFCSTAIRFLIGHT(", StringSplitOptions.None).Length - 1);
            return step;
        }

        static Element Level(int id, string name, double feet) => new()
        {
            Id = id, Name = name, CategoryId = -2000240, Category = "OST_Levels", IsNativeLevel = true,
            SerializedFamilyId = -1, SerializedUnplacedOwnerId = -1, SerializedOwnerDbViewId = -1,
            Parameters =
            [
                new Parameter { Id = -1007102, Definition = new Definition { Id = -1007102, Name = "LEVEL_ELEV" }, StorageType = StorageType.Double, Value = feet },
                new Parameter { Id = -1007111, StorageType = StorageType.Integer, Value = 1 },
            ],
        };
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void SourceLayoutStairRejectsASecondProjectRoot(bool duplicate, bool secondHeader, bool duplicateFirst)
    {
        var state = ReadNarrowStair(1, duplicate, secondHeader, duplicateFirst);
        Assert.False(state.R22View);

        RvtFileReader.RunTfStreamWalk(state);
        var stair = ApplyNarrowStair(state);

        if (duplicate)
        {
            Assert.Null(stair.SerializedStairCopyLevelIds);
            Assert.Null(stair.SerializedStairCore);
            if (!secondHeader) Assert.Equal(2, state.StairMembershipRoots[1].BlockCount);
        }
        else Assert.Equal(new[] { 300 }, stair.SerializedStairCopyLevelIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceLayoutStairOnlyCountsSemanticRootsForAnOwnedRun(bool semantic)
    {
        var state = ReadNarrowStair(1, duplicate: true, repeatRunAs: semantic ? "StairsRun" : "Other");

        RvtFileReader.RunTfStreamWalk(state);
        var stair = ApplyNarrowStair(state);

        Assert.Equal(1, state.StairMembershipRoots[1].BlockCount);
        if (semantic) Assert.Null(stair.SerializedStairCopyLevelIds);
        else Assert.Equal(new[] { 300 }, stair.SerializedStairCopyLevelIds);
    }

    // A second root whose class tag is unknown is not counted, but it may compete with the root of the stair or of its run: the
    // verified parts stay and the scene copies are withheld.
    [Theory]
    [InlineData(1u, R22Transcoder.UnknownTag)]
    [InlineData(200u, R22Transcoder.UnknownTag)]
    [InlineData(200u, ushort.MaxValue)]
    [InlineData(200u, (ushort)0x7FF0)]
    public void ARewrittenStairKeepsNoCopiesBesideARootOfAnUnknownClass(uint owner, ushort tag)
    {
        var state = ReadNarrowStair(1);
        state.R22View = true;
        state.FramedPartitions =
        [
            NarrowStairPartition(1, (102, 1, RootIdentityBlock(1, 3681, 1)), (102, 200, RootIdentityBlock(200, 3708, 1))),
            NarrowStairPartition(2, (102, owner, RootIdentityBlock(owner, tag, 1))),
        ];

        RvtFileReader.RunTfStreamWalk(state);
        var stair = ApplyNarrowStair(state);

        Assert.Single(stair.SerializedStairCore!);
        Assert.True(stair.StairSceneCopiesUnverified);
        Assert.Equal(new[] { 300 }, stair.SerializedStairCopyLevelIds);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(200u)]
    public void SourceLayoutStairKeepsNoCopiesBesideARootOfAnUnknownClass(uint owner)
    {
        var state = ReadNarrowStair(1, duplicate: true, extraRoot: (owner, 0x7FF0));

        RvtFileReader.RunTfStreamWalk(state);
        var stair = ApplyNarrowStair(state);

        Assert.Single(stair.SerializedStairCore!);
        Assert.True(stair.StairSceneCopiesUnverified);
        Assert.Equal(new[] { 300 }, stair.SerializedStairCopyLevelIds);
    }

    private static Element ApplyNarrowStair(ParsingState state)
    {
        var stair = new Element { Id = 1, CategoryId = -2000120 };
        StairComponentSource.Apply([stair, new Element { Id = 200 }], state);
        return stair;
    }

    private static ParsingState ReadNarrowStair(int document, bool duplicate = false, bool secondHeader = false,
        bool duplicateFirst = false, string? repeatRunAs = null, (uint Owner, ushort Tag)? extraRoot = null)
    {
        var (stream, ids) = BuildSchema(model: true, stair: true, narrowStair: true);
        var schema = FileSchema.Parse(stream)!;
        ushort Id(string name) => (ushort)schema.ByName(name)!.Id;
        byte[] Header(uint owner, int category) => NarrowFrame(owner, (ushort)ids.Header, false, writer =>
        {
            writer.Write(0); writer.Write(category); writer.Write(0L);
        });
        byte[] Stair(int level) => NarrowFrame(1, Id("StairsElement"), true, writer =>
        {
            writer.Write(1); writer.Write(1); // m_id, m_docAccess
            writer.Write(22u); writer.Write(Id("CellList"));
            writer.Write(2); writer.Write(23u); writer.Write(Id("StairsElementGroupHelper"));
            writer.Write(24u); writer.Write(Id("MultistoryStairsDataCell"));
            writer.Write(1); writer.Write(200); writer.Write(0); // runs, supports
            writer.Write(1); writer.Write(level); writer.Write(0); // one copy level
            writer.Write(-1); writer.Write(9);
        });
        var source = NarrowStairPartition(1, (101, 1, Header(1, -2000120)), (101, 200, Header(200, -2000919)),
            (102, 1, Stair(300)), (102, 200, RootIdentityBlock(200, Id("StairsRun"), document)));
        var other = extraRoot is var (extraOwner, tag)
            ? NarrowStairPartition(2, (102, extraOwner, RootIdentityBlock(extraOwner, tag, document)))
            : repeatRunAs != null
            ? NarrowStairPartition(2, (102, 200, RootIdentityBlock(200, Id(repeatRunAs), document)))
            : secondHeader
            ? NarrowStairPartition(2, (101, 1, Header(1, -2000120)), (102, 1, Stair(301)))
            : NarrowStairPartition(2, (102, 1, Stair(301)));
        PartitionFraming.Framed[] frames = !duplicate ? [source] : duplicateFirst ? [other, source] : [source, other];
        var state = new ParsingState
        {
            AllKnownIds = [1, 200], ElemRecOwningElementIds = new() { [1] = -1, [200] = 1 }, FramedPartitions = frames,
        };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);
        RvtFileReader.ReadWideElementIndex(root, state, [.. frames.Select(frame => frame.Segments)], frames, schema, null,
            readSceneGeometry: true, sceneOnly: true);
        return state;
    }

    private static byte[] RootIdentityBlock(uint owner, ushort cls, int document) => NarrowFrame(owner, cls, true, writer =>
    {
        writer.Write(owner); writer.Write(document);
    });

    private static byte[] NarrowFrame(uint owner, ushort cls, bool block, Action<BinaryWriter> fields)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(owner);
        if (block) writer.Write(0u);
        long sizeAt = bytes.Position;
        writer.Write(0);
        writer.Write(cls);
        fields(writer);
        int size = (int)(bytes.Position - sizeAt - sizeof(int));
        writer.Write(size);
        bytes.Position = sizeAt;
        writer.Write(size);
        return bytes.ToArray();
    }

    private static PartitionFraming.Framed NarrowStairPartition(int partition, params (ushort Channel, uint Owner, byte[] Bytes)[] records)
    {
        using var stream = new MemoryStream();
        var items = new List<PartitionFraming.ProjectItem>();
        foreach (var (channel, owner, bytes) in records)
        {
            items.Add(new(channel, owner, stream.Length, bytes.Length));
            stream.Write(bytes);
        }
        return new([stream.ToArray()], items, 4, partition);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHeaderOfALoadedFamilyLeavesTheOwnHeaderOfAFileReadByItsOwnSchemaAlone(bool framed)
    {
        var (stream, ids) = BuildSchema(model: true, routedRoots: true);
        var schema = FileSchema.Parse(stream)!;
        byte[] own = Record(ids, 1, [], -2000011);
        var source = new PartitionFraming.Framed([own], [new(101, 1, 0, own.Length)], 8);
        // The family header repeats the id of the element in the stream; the frame does not list it.
        var family = new byte[40];
        BitConverter.GetBytes(1u).CopyTo(family, 0);
        BitConverter.GetBytes(28u).CopyTo(family, 4);
        BitConverter.GetBytes((ushort)0x053C).CopyTo(family, 8);
        BitConverter.GetBytes(-2000035).CopyTo(family, 14);
        BitConverter.GetBytes(28u).CopyTo(family, 36);
        var state = new ParsingState
        {
            AllKnownIds = [1], R22View = true, Chunks = [family],
            FramedPartitions = [framed ? new PartitionFraming.Framed([family], [], 4) : null],
        };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);

        RvtFileReader.ReadWideElementIndex(root, state, [source.Segments], [source], schema, null);
        Assert.Equal(-2000011, state.HeaderCategories[1]);
        RvtFileReader.RunTfStreamWalk(state);

        Assert.Equal(-2000011, state.HeaderCategories[1]);
        Assert.Empty(state.FramedHeaderOwners);
    }

    [Fact]
    public void DeferredGridChainKeepsItsOwnBytesWhenTheScanBufferAdvances()
    {
        var (stream, ids) = BuildSchema(model: true, routedRoots: true);
        var schema = FileSchema.Parse(stream)!;
        using var scratch = new CountingReadStream();
        var segments = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var items = new List<PartitionFraming.ProjectItem>();
        ushort chain = (ushort)schema.ByName("GridChain")!.Id;
        long at = 0;
        Add(101, 1, (ushort)ids.Header, Record(ids, 1, [], -5));
        Add(101, 2, (ushort)ids.Header, Record(ids, 2, [], -6));
        Add(102, 1, chain, Frame(1, 0, [.. BitConverter.GetBytes(chain), .. BitConverter.GetBytes(1L),
            .. BitConverter.GetBytes(1), .. Encoding.Unicode.GetBytes("A"), .. BitConverter.GetBytes(2),
            .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(42L), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(43L)]));
        Add(102, 2, (ushort)ids.Wall, Frame(2, 0, [.. BitConverter.GetBytes((ushort)ids.Wall), .. BitConverter.GetBytes(2L)]));
        var frame = new PartitionFraming.Framed(segments, items, 8);
        var state = new ParsingState { AllKnownIds = [1, 2] };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);
        RvtFileReader.ReadWideElementIndex(root, state, [segments], [frame], schema, null);

        Assert.True(state.GridAxes.HasValue);
        Assert.Equal([42, 43], state.GridAxes.Value.Members.Order());
        Assert.True(state.NativeParamsFromRootClass.SetEquals([1, 2]));
        Assert.Equal(at, scratch.BytesRead);

        void Add(int channel, ulong id, ushort cls, byte[] data)
        {
            segments.Add(data);
            items.Add(new(channel, id, at, data.Length, cls));
            at += data.Length;
        }
    }

    [Fact]
    public void BuildIndex_ReadsTheRecordAndBlockOfIdZeroAndIgnoresAZeroRun()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var data = Join(
            Record(ids, 0, [], -2000112),
            Block(0, ids.Level),
            new byte[24],                                // a run of zeros is no item (size 0)
            Record(ids, 1, [], -1));
        var index = WideElementRecords.BuildIndex([[data]], schema, new HashSet<uint> { 0, 1 })!;
        Assert.Equal(-2000112, index.HeaderCategories[0]);
        Assert.Equal(ids.Level, index.RootClasses[0]);
        Assert.Equal(-1, index.HeaderCategories[1]);
        Assert.Equal(2, index.Records);
        Assert.DoesNotContain(2L, index.HeaderCategories.Keys);
        var without = WideElementRecords.BuildIndex([[data]], schema, new HashSet<uint> { 1 })!;
        Assert.False(without.HeaderCategories.ContainsKey(0));   // only wanted ids are collected
    }

    [Fact]
    public void BuildIndex_DropsAValueTheCopiesOfAnIdDisagreeOn()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var copyA = Join(Record(ids, 10, [], -2000011), Block(10, ids.Level), Record(ids, 11, [], -5), Block(11, ids.Wall));
        var copyB = Join(Record(ids, 10, [], -2000011), Block(10, ids.Level), Record(ids, 11, [], -6), Block(11, ids.Level));
        var index = WideElementRecords.BuildIndex([[copyA], [copyB]], schema, new HashSet<uint> { 10, 11 })!;
        Assert.Equal(-2000011, index.HeaderCategories[10]);   // two copies that agree stay known
        Assert.Equal(ids.Level, index.RootClasses[10]);
        Assert.Null(index.HeaderCategories[11]);
        Assert.False(index.RootClasses.ContainsKey(11));
    }

    [Fact]
    public void BuildIndex_IgnoresAnElementBlockInAStreamWithoutTheHeaderRecordOfTheId()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var project = Join(Record(ids, 10, [], -2000011), Block(10, ids.Level));
        var foreign = Join(Record(ids, 11, [], -1), Block(10, ids.Wall), Block(11, ids.Wall));
        var index = WideElementRecords.BuildIndex([[project], [foreign]], schema, new HashSet<uint> { 10, 11 })!;
        Assert.Equal(ids.Level, index.RootClasses[10]);   // the Wall block of the second stream is not the root of 10
        Assert.Equal(ids.Wall, index.RootClasses[11]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildIndex_ReadsAFramedStreamByTheRecordsOfTheProjectBlockOnly(bool splitRoot)
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        byte[] header = Record(ids, 10, [], -2000011), root = Block(10, ids.Level);
        root[^5] = 0xA7; // last byte of the root payload, before the size echo
        // the same id in the document of a loaded family, a keyed block the framing does not list
        var data = Join(header, root, Record(ids, 10, [], -5), Block(10, ids.Wall));
        int split = header.Length + 17; // between the two bytes of the root class tag
        byte[][] chunks = splitRoot ? [data[..20], data[20..split], [], data[split..]] : [data[..20], data[20..]];
        var framed = new PartitionFraming.Framed(chunks,
            [new(101, 10, 0, header.Length), new(102, 10, header.Length, root.Length)], 8);
        var roots = new List<(uint Id, int Class, byte[] Payload)>();

        var index = WideElementRecords.BuildIndex([chunks], schema, new HashSet<uint> { 10 },
            (id, buffer, offset, size, cls) => roots.Add((id, cls, buffer.AsSpan(offset, size).ToArray())), [framed])!;

        Assert.Equal(-2000011, index.HeaderCategories[10]);
        Assert.Equal(ids.Level, index.RootClasses[10]);
        Assert.Equal((1, 1), (index.Records, index.Blocks));
        var found = Assert.Single(roots);
        Assert.Equal((10u, ids.Level), (found.Id, found.Class));
        Assert.Equal(root[16..^4], found.Payload);
        // the scan takes the family's records for a second copy of the element, and the copies disagree
        var scanned = WideElementRecords.BuildIndex([[data]], schema, new HashSet<uint> { 10 })!;
        Assert.Null(scanned.HeaderCategories[10]);
        Assert.False(scanned.RootClasses.ContainsKey(10));
        // a framing read with another id width is not used: the stream is scanned
        var otherWidth = WideElementRecords.BuildIndex([[data]], schema, new HashSet<uint> { 10 }, null, [framed with { IdWidth = 4 }])!;
        Assert.Null(otherWidth.HeaderCategories[10]);
    }

    [Fact]
    public void FramedIndex_ReadsRootsBeyondTheSigned32BitPartitionBoundary()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        byte[] header = Record(ids, 10, [], -2000011), root = Block(10, ids.Level);
        var chunks = new PartitionChunks();
        var padding = new byte[1 << 20];
        for (int segment = 0; segment < 2049; segment++) chunks.Add(padding);
        long offset = (long)chunks.Count * padding.Length;
        chunks.Add(root);
        chunks.Add(header);
        var frame = new PartitionFraming.Framed(chunks,
            [new(102, 10, offset, root.Length), new(101, 10, offset + root.Length, header.Length)], 8);
        var payloads = new List<byte[]>();

        var index = WideElementRecords.BuildIndex([chunks], schema, new HashSet<uint> { 10 },
            (_, buffer, start, size, _) => payloads.Add(buffer.AsSpan(start, size).ToArray()), [frame]);

        Assert.NotNull(index);
        Assert.Equal((1, 1), (index.Records, index.Blocks));
        Assert.Equal(ids.Level, index.RootClasses[10]);
        Assert.Equal(-2000011, index.HeaderCategories[10]);
        Assert.Equal(root[16..^4], Assert.Single(payloads));
    }

    [Fact]
    public void FramedIndex_AllocationDoesNotScaleWithUnindexedFamilyData()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        byte[] header = Record(ids, 10, [], -2000011), root = Block(10, ids.Level);
        byte[][] chunks = [header, root, new byte[4 << 20]];
        var frame = new PartitionFraming.Framed(chunks,
            [new(101, 10, 0, header.Length), new(102, 10, header.Length, root.Length)], 8);
        var wanted = new HashSet<uint> { 10 };
        long before = GC.GetAllocatedBytesForCurrentThread();
        var index = WideElementRecords.BuildIndex([chunks], schema, wanted, framed: [frame])!;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(ids.Level, index.RootClasses[10]);
        Assert.True(allocated < chunks[2].Length, $"Indexing two project records allocated {allocated} bytes.");
    }

    [Fact]
    public void FramedRootVisitorReadsOnlySelectedBodiesWithAValidHeader()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        using var scratch = new CountingReadStream();
        var chunks = new PartitionChunks(new PartitionChunks.Backing(scratch));
        var items = new List<PartitionFraming.ProjectItem>();
        long offset = 0;
        var unselected = Block(11, ids.Wall, 1 << 20);
        var orphan = Block(12, ids.Level);
        var selected = Block(10, ids.Level);
        selected[^5] = 0xA7;
        Add(102, 11, ids.Wall, unselected);
        Add(102, 12, ids.Level, orphan);
        Add(102, 10, ids.Level, selected);
        Add(101, 11, ids.Header, Record(ids, 11, [], -6));
        Add(101, 10, ids.Header, Record(ids, 10, [], -5));
        var frame = new PartitionFraming.Framed(chunks, items, 8);
        var roots = new List<(uint Id, byte[] Payload)>();

        WideElementRecords.VisitRoots([chunks], schema, new HashSet<uint> { 10, 11, 12 }, cls => cls == ids.Level,
            (id, data, start, size, _) => roots.Add((id, data.AsSpan(start, size).ToArray())), [frame], ids: null);

        var root = Assert.Single(roots);
        Assert.Equal(10u, root.Id);
        Assert.Equal(selected[16..^4], root.Payload);
        Assert.Equal(selected.Length, scratch.BytesRead);

        void Add(int channel, ulong owner, int cls, byte[] data)
        {
            chunks.Add(data);
            items.Add(new(channel, owner, offset, data.Length, (ushort)cls));
            offset += data.Length;
        }
    }

    private sealed class CountingReadStream : MemoryStream
    {
        internal long BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            int count = base.Read(buffer);
            BytesRead += count;
            return count;
        }
    }

    private sealed record OutlineIds(int Header, int Outline, int Parents, int Level);

    /// <summary>A schema whose ElementHeader has the layout of the files: ids, m_viewRules, m_abFlags4Bytes, m_classDef and the pointers
    /// m_pBBox and m_parents. The class numbers are those of this file, not those of the Revit 2022 table.</summary>
    private static (byte[] Stream, OutlineIds Ids) BuildOutlineSchema(bool withParents = true)
    {
        var w = new SchemaWriter();
        int identifier = w.Add("Identifier", 0, Scalar("m_id64", 11));
        int elementId = w.Add("ElementId", 0, Ref("m_id", identifier));
        int episode = w.Add("EpisodeId", 0, Scalar("m_id", 4));
        int info = w.Add("ElementRegenerationInfo", 0, Ref("m_otherElementId", elementId), Scalar("m_otherInt64", 11), Scalar("m_nAtomType", 3));
        int pair = w.Add("std::pair< ElementRegenerationInfo, EpisodeId >", 0, Ref("first", info), Ref("second", episode));
        int regen = w.Add("ElementRegenHistory", 0, Array("m_historyMap", pair));
        w.Add("ElemRec", 0, Ref("m_id", elementId));
        int viewRules = w.Add("ViewRules", 0, Scalar("m_bits", 4));
        int classDef = w.Add("ClassDefinitionRef", 0, Scalar("m_ref", 3));
        int outline = w.Add("Outline", 0, Scalar("m_min", 11));
        int parents = w.Add("ElementParents", 0, Scalar("m_count", 4));
        int header = w.Add("ElementHeader", 0, Ref("m_regenHistory", regen), Ref("m_categroryId", elementId), Ref("m_familyId", elementId),
            Ref("m_ownerViewId", elementId), Ref("m_designOptionId", elementId), Ref("m_unplacedOwnerId", elementId), Ref("m_miscId", elementId),
            Ref("m_viewRules", viewRules), Scalar("m_abFlags4Bytes", 4), Ref("m_classDef", classDef),
            Pointer("m_pBBox"), Pointer(withParents ? "m_parents" : "m_other"));
        int element = w.Add("Element", 0);
        int level = w.Add("Level", element);
        return (w.ToArray(), new OutlineIds(header, outline, parents, level));
    }

    /// <summary>A header record of the 64-bit layout whose outline is <paramref name="box"/> (none when null), tagged with the classes
    /// of the schema it is written for.</summary>
    private static byte[] OutlineRecord(OutlineIds ids, ulong id, double[]? box, int regenEntries = 0, int? outlineTag = null,
        long designOption = -1, long category = -2000011, long[]? regenOnly = null)
    {
        var p = new MemoryStream();
        p.Write(BitConverter.GetBytes((ushort)ids.Header));
        p.Write(BitConverter.GetBytes((uint)regenEntries));
        for (int i = 0; i < regenEntries; i++)
        {
            // an entry whose bytes look like an absent outline in front of m_parents
            p.Write(new byte[] { 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, (byte)ids.Parents, (byte)(ids.Parents >> 8) });
            p.Write(new byte[22 - 8]);
        }
        p.Write(BitConverter.GetBytes(category));             // m_categroryId
        p.Write(BitConverter.GetBytes(-1L));                 // m_familyId
        p.Write(BitConverter.GetBytes(-1L));                 // m_ownerViewId
        p.Write(BitConverter.GetBytes(designOption));
        p.Write(BitConverter.GetBytes(-1L));                 // m_unplacedOwnerId
        p.Write(BitConverter.GetBytes(-1L));                 // m_miscId
        p.Write(BitConverter.GetBytes(0xFFFF8000u));          // m_viewRules
        p.Write(BitConverter.GetBytes(0x000109B8u));          // m_abFlags4Bytes
        p.Write(BitConverter.GetBytes((ushort)0x0725));       // m_classDef
        if (box == null) p.Write(BitConverter.GetBytes(0u));
        else
        {
            p.Write(BitConverter.GetBytes(0xFFFFFFFFu));
            p.Write(BitConverter.GetBytes((ushort)(outlineTag ?? ids.Outline)));
        }
        p.Write(BitConverter.GetBytes(0xFFFFFFFFu));
        p.Write(BitConverter.GetBytes((ushort)ids.Parents));
        foreach (double value in box ?? []) p.Write(BitConverter.GetBytes(value));
        if (regenOnly != null)
        {
            p.Write(BitConverter.GetBytes(0u));                   // m_deletion
            p.Write(BitConverter.GetBytes((uint)regenOnly.Length));
            foreach (long parent in regenOnly) p.Write(BitConverter.GetBytes(parent));
        }
        return Frame(id, null, p.ToArray());
    }

    [Theory]
    [InlineData(ElementHeaderCategory.FramingCategory, true)]
    [InlineData(-2000011, false)]
    public void BuildIndex_TakesTheRegenOnlyParentsOfAFramingRecordAlone(int category, bool framing)
    {
        var (stream, ids) = BuildOutlineSchema();
        byte[] record = OutlineRecord(ids, 10, [0, 0, 0, 1, 1, 1], category: category, regenOnly: [5, 6]);
        var index = WideElementRecords.BuildIndex([[record]], FileSchema.Parse(stream)!, new HashSet<uint> { 10 })!;
        Assert.Equal(framing ? [5L, 6L] : null, index.HeaderBoundingBoxes[10]!.RegenOnly);
    }

    [Fact]
    public void ReadWideElementIndex_GivesARegenOnlyParentBeyond32BitsItsDocumentKey()
    {
        var (stream, ids) = BuildOutlineSchema();
        const long wide = 0x20_0000_0000_0009L;
        byte[] record = OutlineRecord(ids, 10, [0, 0, 0, 1, 1, 1], category: ElementHeaderCategory.FramingCategory, regenOnly: [5, wide]);
        var state = new ParsingState { AllKnownIds = [10], ElementIds = new ElementIdMap([]) };
        using var container = new MemoryStream();
        using var root = OpenMcdf.RootStorage.Create(container, OpenMcdf.Version.V3);

        RvtFileReader.ReadWideElementIndex(root, state, [[record]], [null], FileSchema.Parse(stream)!, null);

        long key = state.ElementIds.Key(wide);
        Assert.NotEqual(wide, key);
        Assert.Equal([5L, key], state.HeaderBoundingBoxes[10]!.RegenOnly!);
    }

    [Fact]
    public void BuildIndex_ReadsTheOutlineOfTheHeaderWithTheClassNumbersOfTheFile()
    {
        var (stream, ids) = BuildOutlineSchema();
        var schema = FileSchema.Parse(stream)!;
        Assert.NotEqual(297, ids.Outline);
        double[] box = [-1.5, -2.25, 0.0, 3.75, 4.5, 12.0];
        var data = Join(
            OutlineRecord(ids, 10, box),
            OutlineRecord(ids, 11, null),
            OutlineRecord(ids, 12, box, regenEntries: 2),            // the entries hold the bytes of an absent outline
            OutlineRecord(ids, 13, box, outlineTag: ids.Outline + 1), // another class behind m_pBBox: not the structure
            OutlineRecord(ids, 14, [3, 3, 3, 0, 0, 0]),              // not a box: a counter must not be taken for one
            OutlineRecord(ids, 99, box));                             // not wanted
        var index = WideElementRecords.BuildIndex([[data]], schema, new HashSet<uint> { 10, 11, 12, 13, 14, 15 })!;

        var present = Assert.IsType<ElementHeaderBox>(index.HeaderBoundingBoxes[10]);
        Assert.True(present.Present);
        Assert.Equal(box, present.Box);
        Assert.False(Assert.IsType<ElementHeaderBox>(index.HeaderBoundingBoxes[11]).Present);
        Assert.Equal(box, index.HeaderBoundingBoxes[12]!.Box);
        Assert.Null(index.HeaderBoundingBoxes[13]);
        Assert.Null(index.HeaderBoundingBoxes[14]);
        Assert.False(index.HeaderBoundingBoxes.ContainsKey(15));
        Assert.False(index.HeaderBoundingBoxes.ContainsKey(99));
        Assert.Equal(-2000011, index.HeaderCategories[10]);   // the category and the outline are read from the same record
    }

    [Fact]
    public void BuildIndex_DropsAnOutlineTheCopiesOfAnIdDisagreeOn()
    {
        var (stream, ids) = BuildOutlineSchema();
        var schema = FileSchema.Parse(stream)!;
        double[] box = [0, 0, 0, 1, 1, 1];
        var copyA = Join(OutlineRecord(ids, 10, box), OutlineRecord(ids, 11, box), OutlineRecord(ids, 12, null));
        var copyB = Join(OutlineRecord(ids, 10, box), OutlineRecord(ids, 11, null), OutlineRecord(ids, 12, null));
        var index = WideElementRecords.BuildIndex([[copyA], [copyB]], schema, new HashSet<uint> { 10, 11, 12 })!;
        Assert.Equal(box, index.HeaderBoundingBoxes[10]!.Box);   // two copies that agree stay known
        Assert.Null(index.HeaderBoundingBoxes[11]);              // a box and none: unknown
        Assert.False(index.HeaderBoundingBoxes[12]!.Present);
    }

    [Fact]
    public void BuildIndex_KeepsTheDesignOptionIdAtItsSerializedWidth()
    {
        var (stream, ids) = BuildOutlineSchema();
        var schema = FileSchema.Parse(stream)!;
        const long optionId = 0x20_0000_0000_0009L;
        byte[] record = OutlineRecord(ids, 10, box: null, designOption: optionId);
        var index = WideElementRecords.BuildIndex([[record]], schema, new HashSet<uint> { 10 })!;
        Assert.Equal(optionId, index.HeaderDesignOptions[10]);
        Assert.Equal(-2000011, index.HeaderCategories[10]);
    }

    [Fact]
    public void BuildIndex_ReadsNoOutlineWhereTheSchemaDoesNotHaveTheHeaderLayout()
    {
        // a header of only the history and the category (the schema of the other tests), and one whose last field is not m_parents
        var (stream, ids) = BuildSchema();
        var data = Join(Record(ids, 10, [], -2000011));
        var shortHeader = WideElementRecords.BuildIndex([[data]], FileSchema.Parse(stream)!, new HashSet<uint> { 10 })!;
        Assert.Equal(-2000011, shortHeader.HeaderCategories[10]);
        Assert.Empty(shortHeader.HeaderBoundingBoxes);

        var (other, outlineIds) = BuildOutlineSchema(withParents: false);
        var index = WideElementRecords.BuildIndex([[OutlineRecord(outlineIds, 10, [0, 0, 0, 1, 1, 1])]], FileSchema.Parse(other)!, new HashSet<uint> { 10 })!;
        Assert.Equal(-2000011, index.HeaderCategories[10]);
        Assert.Empty(index.HeaderBoundingBoxes);
    }

    [Fact]
    public void BuildIndex_RejectsASizeWhoseFooterDoesNotEchoIt()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var record = Record(ids, 10, [], -7);
        record[^1] ^= 1;
        var index = WideElementRecords.BuildIndex([[record]], schema, new HashSet<uint> { 10 })!;
        Assert.Empty(index.HeaderCategories);
        Assert.Equal(0, index.Records);
    }


    /// <summary>One element per (class, header category) pair of Test_2025.rvt: id, class, unique id, header category.
    /// The whole table agrees: 8,342 of 8,342 elements for each of the three values.</summary>
    private static readonly (int Id, string Class, string UniqueId, int Category)[] MeshVectors =
    [
        (1, "AllProjectPhases", "e3e052f9-0156-11d5-9301-0000863f27ad-00000001", -1),
        (2, "PenWidthTableElem", "e3e052f9-0156-11d5-9301-0000863f27ad-00000002", -1),
        (3, "FillPatternElem", "e3e052f9-0156-11d5-9301-0000863f27ad-00000003", -1),
        (10, "LinePatternElem", "e3e052f9-0156-11d5-9301-0000863f27ad-0000000a", -1),
        (23, "MaterialElem", "e3e052f9-0156-11d5-9301-0000863f27ad-00000017", -2000700),
        (30, "GStyleElem", "e3e052f9-0156-11d5-9301-0000863f27ad-0000001e", -1),
        (230, "DBViewProject", "e3e052f9-0156-11d5-9301-0000863f27ad-000000e6", -1),
        (231, "Viewer", "e3e052f9-0156-11d5-9301-0000863f27ad-000000e7", -1),
        (232, "Viewport", "c3f5348f-6947-4ddf-aa1e-749882f86acc-000000e8", -2000510),
        (233, "DBDrawing", "e3e052f9-0156-11d5-9301-0000863f27ad-000000e9", -1),
        (234, "LeaderStyle", "e3e052f9-0156-11d5-9301-0000863f27ad-000000ea", -1),
        (235, "CategoryElem", "e3e052f9-0156-11d5-9301-0000863f27ad-000000eb", -1),
        (277, "DimensionStyle", "e3e052f9-0156-11d5-9301-0000863f27ad-00000115", -1),
        (280, "FontElem", "e3e052f9-0156-11d5-9301-0000863f27ad-00000118", -1),
        (299, "ColorFillSymbol", "e3e052f9-0156-11d5-9301-0000863f27ad-0000012b", -2000550),
        (305, "LevelAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000131", -2000240),
        (311, "Level", "e3e052f9-0156-11d5-9301-0000863f27ad-00000137", -2000240),
        (312, "DBViewPlan", "c3f5348f-6947-4ddf-aa1e-749882f86acc-00000138", -2000279),
        (324, "ViewportAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000144", -1),
        (338, "CurtainRoofAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000152", -2000035),
        (339, "FloorAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000153", -2000032),
        (341, "GridAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000155", -2000220),
        (350, "RampAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-0000015e", -2000180),
        (357, "InteriorElevAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000165", -1),
        (361, "TextNoteAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-00000169", -1),
        (365, "TagNoteAttributes", "e3e052f9-0156-11d5-9301-0000863f27ad-0000016d", -1),
        (371, "PhaseFilterElem", "e3e052f9-0156-11d5-9301-0000863f27ad-00000173", -1),
        (397, "BasicWallType", "e3e052f9-0156-11d5-9301-0000863f27ad-0000018d", -2000011),
        (757, "CompoundCeilingType", "458c0f0a-01bb-11d5-9302-0000863f27ad-000002f5", -2000038),
        (1049, "FamilySymbol", "458c1092-01bb-11d5-9302-0000863f27ad-00000419", -2000400),
        (1141, "FamilySymbol", "458c1092-01bb-11d5-9302-0000863f27ad-00000475", -2000538),
        (3325, "SketchPlane", "54cd0060-067b-11d5-9309-0000863f27ad-00000cfd", -1),
        (4169, "FamilySymbol", "fca46435-22e5-11d5-932d-0000863f27ad-00001049", -2000515),
        (7843, "RevealAttr", "2d99307a-66cd-4439-b173-5c88d252416e-00001ea3", -2000182),
        (7844, "CorniceAttr", "2d99307a-66cd-4439-b173-5c88d252416e-00001ea4", -2000181),
        (7848, "Text3dAttrSymbol", "2d99307a-66cd-4439-b173-5c88d252416e-00001ea8", -2000151),
        (7850, "TrueNorth", "2d99307a-66cd-4439-b173-5c88d252416e-00001eaa", -1),
        (8142, "InteriorElev", "f9c62406-7c50-11d5-93b8-0000863f27ad-00001fce", -2000535),
        (8152, "InteriorElevArrow", "f9c62406-7c50-11d5-93b8-0000863f27ad-00001fd8", -2000278),
        (8157, "DBViewSection", "f9c62406-7c50-11d5-93b8-0000863f27ad-00001fdd", -2000279),
        (8482, "Family", "2d99307a-66cd-4439-b173-5c88d252416e-00002122", -1),
        (8484, "FamilySurrogate", "2d99307a-66cd-4439-b173-5c88d252416e-00002124", -1),
        (8953, "ContourSpacingElem", "2d99307a-66cd-4439-b173-5c88d252416e-000022f9", -2001342),
        (9481, "ExtentElem", "2d99307a-66cd-4439-b173-5c88d252416e-00002509", -1),
        (9490, "AreaMeasureElem", "2d99307a-66cd-4439-b173-5c88d252416e-00002512", -2003201),
        (9492, "AreaTypeElem", "2d99307a-66cd-4439-b173-5c88d252416e-00002514", -1),
        (9744, "AreaSchemePlanTopologies", "2d99307a-66cd-4439-b173-5c88d252416e-00002610", -1),
        (12344, "FamilySymbol", "6c4c5a1e-a051-47b9-b462-2ab655b01df8-00003038", -2000127),
        (12589, "ProjectPhase", "7175a733-90ff-4e0d-a3e8-3878474a97e7-0000312d", -2000112),
        (12799, "DaylightSourceIdSet", "2d99307a-66cd-4439-b173-5c88d252416e-000031ff", -1),
        (16209, "ParamElemFamily", "8ea7ba6d-b5c0-4453-9a12-cbe742c08a48-00003f51", -1),
        (16216, "FamilySymbol", "8ea7ba6d-b5c0-4453-9a12-cbe742c08a48-00003f58", -2003000),
        (19236, "UnitsElem", "2d99307a-66cd-4439-b173-5c88d252416e-00004b24", -1),
        (19878, "RoofSoffitType", "e8e255a3-8f4e-49b9-8324-0178422c4a87-00004da6", -2001393),
        (19885, "FasciaAttr", "e8e255a3-8f4e-49b9-8324-0178422c4a87-00004dad", -2001390),
        (19886, "GutterAttr", "e8e255a3-8f4e-49b9-8324-0178422c4a87-00004dae", -2001391),
        (19887, "EdgeSlabAttr", "e8e255a3-8f4e-49b9-8324-0178422c4a87-00004daf", -2001392),
        (19895, "PrintSettings", "61fcdeab-598f-4238-9495-16451e4c8e3b-00004db7", -1),
        (19902, "ContourLabelingAttributes", "61fcdeab-598f-4238-9495-16451e4c8e3b-00004dbe", -1),
        (21308, "ParamElemExternal", "0eddca8c-7a33-4302-8e36-2334fb464e07-0000533c", -1),
        (21437, "SpotElevationStyle", "787d060b-613e-4fae-8a3b-375c41223f73-000053bd", -1),
        (21747, "GeoSite", "925046e6-d8f7-4064-bf7b-35b3257e1d76-000054f3", -2000111),
        (21748, "GeoLocation", "925046e6-d8f7-4064-bf7b-35b3257e1d76-000054f4", -2000110),
        (23738, "FamilySymbol", "c881ef12-8bcc-40e0-b9a7-66b44a62b6b0-00005cba", -2005100),
        (23741, "ViewReferencing", "c3f5348f-6947-4ddf-aa1e-749882f86acc-00005cbd", -1),
        (23742, "PropertyAttr", "c3f5348f-6947-4ddf-aa1e-749882f86acc-00005cbe", -2001265),
        (24584, "FamilySymbol", "78f7f91b-ffb7-49fd-8414-2bd250ee70c9-00006008", -2006040),
        (24867, "FamilySymbol", "78f7f91b-ffb7-49fd-8414-2bd250ee70c9-00006123", -2006020),
        (24927, "SketchGrid", "c3f5348f-6947-4ddf-aa1e-749882f86acc-0000615f", -2000055),
        (24945, "BrowserOrganization", "c3f5348f-6947-4ddf-aa1e-749882f86acc-00006171", -1),
        (26009, "AllPlanTopologies", "c3f5348f-6947-4ddf-aa1e-749882f86acc-00006599", -1),
        (26010, "ParamElemProject", "0146e0f4-e0cd-4b0c-891f-04555e61e4ac-0000659a", -1),
        (26011, "ParamBinding", "0146e0f4-e0cd-4b0c-891f-04555e61e4ac-0000659b", -1),
        (26029, "SectionAttributes", "c3f5348f-6947-4ddf-aa1e-749882f86acc-000065ad", -1),
        (28598, "StairsAttributes", "c9b18df7-1ca6-432a-95d4-4f51a23b84f0-00006fb6", -2000120),
        (29109, "RepeatingDetailAttributes", "009de6df-1eda-42c3-b66f-c5cf297bce54-000071b5", -2002000),
        (29292, "FamilySymbol", "009de6df-1eda-42c3-b66f-c5cf297bce54-0000726c", -2002000),
        (46017, "ExternalParamLock", "b21880ac-7066-44bf-b40f-f58cc6988ce6-0000b3c1", -1),
        (49026, "JoistSystemAttr", "281263d6-c0be-4b93-a3e6-255e17a505c0-0000bf82", -2001327),
        (49029, "RevisionCloudAttr", "281263d6-c0be-4b93-a3e6-255e17a505c0-0000bf85", -2006060),
        (49030, "ProjectRevision", "281263d6-c0be-4b93-a3e6-255e17a505c0-0000bf86", -2006070),
        (49031, "AllProjectRevisions", "281263d6-c0be-4b93-a3e6-255e17a505c0-0000bf87", -1),
        (49034, "CurtaSystemAttr", "281263d6-c0be-4b93-a3e6-255e17a505c0-0000bf8a", -2000340),
        (49504, "ProjectInfo", "8764c510-57b7-44c3-bddf-266d86c26380-0000c160", -2003101),
        (49508, "CalloutTag", "8764c510-57b7-44c3-bddf-266d86c26380-0000c164", -1),
        (49552, "DBViewType", "8764c510-57b7-44c3-bddf-266d86c26380-0000c190", -1),
        (51438, "LoadNatureElem", "d8c55e1e-6a1d-4cfd-b137-7536d455a562-0000c8ee", -1),
        (51439, "LoadCaseElem", "d8c55e1e-6a1d-4cfd-b137-7536d455a562-0000c8ef", -2005210),
        (54520, "SunAndShadowSettings", "b8feb22d-9c38-47b2-9356-5f4b0ef0758a-0000d4f8", -2009609),
        (54523, "ModelGraphicsStyle", "b8feb22d-9c38-47b2-9356-5f4b0ef0758a-0000d4fb", -1),
        (54537, "StackedWallType", "4d24d0d6-38f1-47b8-a376-b40c6432dad5-0000d509", -2003500),
        (54539, "SysPanelFamSym", "4d24d0d6-38f1-47b8-a376-b40c6432dad5-0000d50b", -2000170),
        (54663, "StructSettingsElem", "ecb49c0e-fa94-4650-8e27-46fd03cd7b57-0000d587", -1),
        (55171, "RbsWireType", "eb0726c0-8df6-4f21-bf23-9b9f8b698fae-0000d783", -2008039),
        (55359, "RbsVoltageType", "d6ee40b0-dec2-46d0-ac9d-a538418bbdd3-0000d83f", -2008040),
        (55360, "RbsDistributionSysType", "d6ee40b0-dec2-46d0-ac9d-a538418bbdd3-0000d840", -2008041),
        (69707, "AreaReportSettingsElem", "d184bba2-3f08-48f0-b66f-ed4b94e431c0-0001104b", -1),
        (69851, "RbsDbViewSystemNavigator", "ae2fa8e5-0195-4f7a-b1fa-be87416d34f4-000110db", -1),
        (85092, "AreaSettingsElem", "cb2b876f-82de-42da-83a5-73301335db15-00014c64", -1),
        (85104, "ReactionsUpToDateElem", "cb2b876f-82de-42da-83a5-73301335db15-00014c70", -1),
        (85113, "ContFootingType", "c0cc0b67-41ac-46d7-bc80-e9943b96122f-00014c79", -2001300),
        (86143, "FilledRegionAttributes", "fea3c4bf-e801-4aeb-a788-a17fbcee79a5-0001507f", -2002000),
        (86204, "CoordinateSystemDisplayElem", "7f70fb92-8b7f-42e5-9898-4667e717d385-000150bc", -2000977),
        (86291, "KeynoteTable", "7f70fb92-8b7f-42e5-9898-4667e717d385-00015113", -1),
        (86313, "FloorAttributes", "5adccf95-7ef8-4f40-aa7c-dd3dcfd6d307-00015129", -2001300),
        (86315, "KeynotingSystem", "5adccf95-7ef8-4f40-aa7c-dd3dcfd6d307-0001512b", -1),
        (99859, "ColorFillSchema", "d227b3d4-3a43-463c-bd6e-c15a03ddc915-00018613", -2000552),
        (99880, "CoverType", "d227b3d4-3a43-463c-bd6e-c15a03ddc915-00018628", -2009014),
        (99910, "ReferenceViewerAttributes", "d227b3d4-3a43-463c-bd6e-c15a03ddc915-00018646", -1),
        (99928, "ConstructionSetProject", "d227b3d4-3a43-463c-bd6e-c15a03ddc915-00018658", -1),
        (100162, "FamilySymbol", "5beb3c18-5531-4220-bce0-15a136c3cf67-00018742", -2000197),
        (102105, "WallJoinDefaultSetting", "3eac4dbf-eafd-4417-af61-3e64b2f4fe60-00018ed9", -1),
        (102126, "RbsDuctSizesElem", "3eac4dbf-eafd-4417-af61-3e64b2f4fe60-00018eee", -1),
        (102127, "RbsDuctSettingsElem", "3eac4dbf-eafd-4417-af61-3e64b2f4fe60-00018eef", -1),
        (102128, "RbsPipeSettingsElem", "3eac4dbf-eafd-4417-af61-3e64b2f4fe60-00018ef0", -1),
        (102129, "RbsWireSettingsElem", "3eac4dbf-eafd-4417-af61-3e64b2f4fe60-00018ef1", -1),
        (102356, "RbsPipeMaterialType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00018fd4", -2008104),
        (102357, "RbsPipeConnectionType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00018fd5", -2008103),
        (102360, "RbsPipeScheduleType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00018fd8", -2008105),
        (102379, "RbsPipeSizesElem", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00018feb", -1),
        (102380, "RbsFluidType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00018fec", -2008106),
        (102410, "RbsWireSizesElem", "de0d18ae-d6da-4e8e-8196-33bb609646bc-0001900a", -1),
        (102411, "RbsWireMaterialType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-0001900b", -2008111),
        (102415, "RbsWireInsulationType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-0001900f", -2008112),
        (102441, "RbsWireTemperatureRatingType", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00019029", -2008113),
        (102444, "Dwg2dExportUserSettingsData", "de0d18ae-d6da-4e8e-8196-33bb609646bc-0001902c", -1),
        (102461, "ZoneScheme", "de0d18ae-d6da-4e8e-8196-33bb609646bc-0001903d", -1),
        (102462, "ZoneElement", "de0d18ae-d6da-4e8e-8196-33bb609646bc-0001903e", -2008107),
        (102467, "AutoJoinTracker", "de0d18ae-d6da-4e8e-8196-33bb609646bc-00019043", -1),
        (102842, "AutoCamSettingsElem", "178ce0fa-d977-4edf-83db-636178e623fb-000191ba", -1),
        (103632, "GCSTracker", "1d0aa0f6-39f7-481f-afaa-d7c0b72c18ad-000194d0", -1),
        (105532, "HVACLoadScheduleElem", "307239b9-bc24-4011-89fc-8995bb8a8eaf-00019c3c", -2008121),
        (105557, "HVACLoadBuildingTypeElem", "307239b9-bc24-4011-89fc-8995bb8a8eaf-00019c55", -2008120),
        (105590, "HVACLoadSpaceTypeElem", "307239b9-bc24-4011-89fc-8995bb8a8eaf-00019c76", -2008119),
        (105779, "HalftoneUnderlaySettings", "ff5057b3-20f2-4623-9feb-99c9a41823e7-00019d33", -1),
        (111426, "BasePoint", "99c3185a-14ad-4fd5-8a9f-b55682632dcb-0001b342", -2001272),
        (111429, "BasePoint", "99c3185a-14ad-4fd5-8a9f-b55682632dcb-0001b345", -2001271),
        (112390, "TilePatternType", "e22a2abf-9b9e-4cbb-a56c-cb2c81f03b55-0001b706", -2003331),
        (113109, "ActiveGeoLocationTrackingElement", "4548e219-5383-431f-8813-bdd530cb5fce-0001b9d5", -1),
        (113122, "StructConnectionType", "f0b6bddb-eb31-4b4b-b037-478fa3ad24da-0001b9e2", -1),
        (113134, "WorksetVisibilitySettingsElem", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001b9ee", -1),
        (113159, "ElectricalDemandFactorDefinition", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba07", -2008142),
        (113160, "ElectricalLoadClassification", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba08", -2008143),
        (113164, "ConduitStandardType", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba0c", -2008144),
        (113168, "ConduitSizesElem", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba10", -1),
        (113169, "CableTraySizesElem", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba11", -1),
        (113173, "CableTraySettingsElem", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba15", -1),
        (113174, "ConduitSettingsElem", "acdcb57d-9db0-47d7-9343-f8bbd09211f8-0001ba16", -1),
        (115987, "ProjectCopySettingsElem", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c513", -1),
        (115988, "EnergyDataSettings", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c514", -1),
        (116082, "PanelScheduleTemplate", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c572", -2008145),
        (116083, "PanelScheduleTemplate", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c573", -2008147),
        (116084, "PanelScheduleTemplate", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c574", -2008146),
        (116099, "ParameterFilterElement", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c583", -1),
        (116120, "ReconcileBrowserSettingsElem", "3fd56013-b5d2-4097-9cfb-42ee8d6381e5-0001c598", -1),
        (121706, "ElectricalSetting", "c0291ff6-b69d-41be-b564-9256657cb216-0001db6a", -1),
        (121707, "SunAnnotationElem", "c0291ff6-b69d-41be-b564-9256657cb216-0001db6b", -2009609),
        (121716, "ConceptualConstructionType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db74", -2003421),
        (121725, "ConceptualConstructionType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db7d", -2003414),
        (121732, "ConceptualConstructionType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db84", -2003422),
        (121739, "ConceptualConstructionType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db8b", -2003418),
        (121740, "ConceptualConstructionType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db8c", -2003423),
        (121751, "ConceptualConstructionType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db97", -2003417),
        (121752, "ConceptualSurfaceType", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001db98", -1),
        (121762, "ListConceptualSurfaceTypes", "584be8a3-b212-45c9-9779-0cdbc232fa66-0001dba2", -1),
        (125028, "FamilySymbol", "7a60b0e9-ccff-4a92-bcce-eafa6d93788e-0001e864", -2006045),
        (127547, "ParamElemElectricalLoadClassification", "31ad5b18-19aa-4bc3-aa07-362dc06e3c81-0001f23b", -2008148),
        (130510, "MEPSystemTracker", "d3af8c34-2c46-4e7f-acc7-f08b4d2d26c3-0001fdce", -1),
        (130813, "WorksharingViewModeSettings", "44173bbd-2445-46cc-b0a3-8d5b4cfda33c-0001fefd", -1),
        (132328, "AssemblyTracker", "2e2218ce-7ae8-4c53-826a-5bf15e536708-000204e8", -1),
        (132466, "HubsTracker", "2e2218ce-7ae8-4c53-826a-5bf15e536708-00020572", -1),
        (132467, "RbsHvacSystemType", "2e2218ce-7ae8-4c53-826a-5bf15e536708-00020573", -2008015),
        (132471, "RbsPipingSystemType", "2e2218ce-7ae8-4c53-826a-5bf15e536708-00020577", -2008043),
        (132481, "RvtLinkInstanceAppearanceParentElem", "2e2218ce-7ae8-4c53-826a-5bf15e536708-00020581", -1),
        (132484, "SketchGridAppearanceParentElem", "2e2218ce-7ae8-4c53-826a-5bf15e536708-00020584", -1),
        (133303, "InitialViewSettings", "4f286005-d8cb-4997-a507-a9a76a50f372-000208b7", -1),
        (133589, "PropertySetLibrary", "e4b33063-2728-4a99-a745-d322bb875315-000209d5", -1),
        (137223, "ComponentRepeaterSlotSpecialType", "a2c1dc4a-7dc4-4a1a-8894-f6ea4b0bba55-00021807", -1),
        (137322, "AnalyticalLinkType", "c7dfb014-08c7-426e-b3e5-26576aa11b01-0002186a", -2009657),
        (137323, "PipeSegment", "c7dfb014-08c7-426e-b3e5-26576aa11b01-0002186b", -2008163),
        (137426, "ReinforcementSettings", "ab3cce22-757c-4e06-b0cd-b32cd22cc403-000218d2", -1),
        (139202, "HandRailType", "9020f828-ce55-4f5d-9922-27877ae62719-00021fc2", -2000947),
        (141548, "TopRailType", "9020f828-ce55-4f5d-9922-27877ae62719-000228ec", -2000946),
        (141723, "CutMarkType", "9020f828-ce55-4f5d-9922-27877ae62719-0002299b", -2000930),
        (141728, "StairsPathType", "9020f828-ce55-4f5d-9922-27877ae62719-000229a0", -2000938),
        (141730, "StairsRunType", "9020f828-ce55-4f5d-9922-27877ae62719-000229a2", -2000919),
        (141731, "StairsLandingType", "9020f828-ce55-4f5d-9922-27877ae62719-000229a3", -2000920),
        (141732, "StairsSupportType", "9020f828-ce55-4f5d-9922-27877ae62719-000229a4", -2000123),
        (141734, "StairsType", "9020f828-ce55-4f5d-9922-27877ae62719-000229a6", -2000120),
        (144211, "AppearanceAssetElem", "1d113b1b-0ab8-42fd-ba1b-155d8cb40783-00023353", -1),
        (147064, "FamilySymbol", "9c7bf9db-3143-4fa2-9339-88d4d04d233d-00023e78", -2000948),
        (147514, "FamSymSurrogate", "23afd781-9f1e-4b22-8309-8c5afbe244cf-0002403a", -1),
        (148346, "FilledRegionAttributes", "23afd781-9f1e-4b22-8309-8c5afbe244cf-0002437a", -1),
        (174475, "PropertySetElement", "88566e0d-6daf-48ce-b050-ac0348546712-0002a98b", -2000924),
        (176803, "VarSketch", "203cff26-4c9d-4eb4-93e5-28d28a01f256-0002b2a3", -1),
        (176804, "Floor", "203cff26-4c9d-4eb4-93e5-28d28a01f256-0002b2a4", -2000032),
        (195169, "Grid", "ef57b02a-5e81-49e7-93bb-ae5f002d921c-0002fa61", -2000220),
        (198366, "FamilySymbol", "ef57b02a-5e81-49e7-93bb-ae5f002d921c-000306de", -2000014),
        (198694, "SWall", "ef57b02a-5e81-49e7-93bb-ae5f002d921c-00030826", -2000011),
        (211807, "FamilySymbol", "88b03b05-80d3-484f-8022-471f61604c8d-00033b5f", -2001160),
        (211850, "FamilyInstance", "88b03b05-80d3-484f-8022-471f61604c8d-00033b8a", -2001160),
        (232770, "SysMullionFamSym", "88b03b05-80d3-484f-8022-471f61604c8d-00038d42", -2000171),
        (232780, "FamilySymbol", "88b03b05-80d3-484f-8022-471f61604c8d-00038d4c", -2000023),
        (243253, "Section", "a6aa132d-ccd7-408f-b2f9-ed67350c8c3a-0003b635", -2000278),
        (243274, "Roof", "a6aa132d-ccd7-408f-b2f9-ed67350c8c3a-0003b64a", -2000035),
        (243275, "RefPlane", "a6aa132d-ccd7-408f-b2f9-ed67350c8c3a-0003b64b", -2000530),
        (286091, "ImageHolder", "32c6aad3-999a-4b41-9ecd-2451f2cb35d0-00045d8b", -1),
        (286092, "ImageSymbol", "32c6aad3-999a-4b41-9ecd-2451f2cb35d0-00045d8c", -2000560),
        (287141, "FamilySymbol", "32c6aad3-999a-4b41-9ecd-2451f2cb35d0-000461a5", -2000151),
        (382615, "FamilySymbol", "6d3acd40-53b7-41b4-9d96-72e9eaf4bc89-0005d697", -2000280),
        (382617, "DBViewDrafting", "6d3acd40-53b7-41b4-9d96-72e9eaf4bc89-0005d699", -2003100),
        (382621, "FamilyInstance", "6d3acd40-53b7-41b4-9d96-72e9eaf4bc89-0005d69d", -2000280),
        (397393, "FamilySymbol", "73f93e8c-79ed-4339-b869-a6f220073e64-00061051", -2001260),
        (411452, "SiteSurface", "ef4ad1cb-015c-4bb6-9030-e7bb82f1dd34-0006473c", -2001340),
        (414482, "FamilyInstance", "ef4ad1cb-015c-4bb6-9030-e7bb82f1dd34-00065312", -2001330),
        (414737, "BuildingPadType", "ef4ad1cb-015c-4bb6-9030-e7bb82f1dd34-00065411", -2001263),
        (415653, "CurveElem", "ef4ad1cb-015c-4bb6-9030-e7bb82f1dd34-000657a5", -2000045),
        (418977, "FamilyInstance", "d85573c2-f8d5-46ae-966a-ac82fa18f500-000664a1", -2001260),
        (420952, "FamilySymbol", "81595c38-a4c2-4a22-9ddf-5884d5e7382c-00066c58", -2001330),
        (422466, "FamilyInstance", "59371552-5800-43eb-9ba3-609565158fc5-00067242", -2000023),
        (423100, "FamilyInstance", "59371552-5800-43eb-9ba3-609565158fc5-000674bc", -2000170),
        (423106, "CurtainGridLine", "59371552-5800-43eb-9ba3-609565158fc5-000674c2", -2000321),
        (423134, "FamilyInstance", "59371552-5800-43eb-9ba3-609565158fc5-000674de", -2000171),
        (423812, "CurtaSystemFaceManager", "59371552-5800-43eb-9ba3-609565158fc5-00067784", -1),
        (429028, "Alignment", "c85e5be0-d8d5-4148-836f-b55e711ef373-00068be4", -2000262),
        (457479, "FamilyInstance", "6cbabf1d-e8d0-47f0-ac4d-9a7923128d37-0006fb07", -2000014),
        (458927, "NewCurtainWallType", "6cbabf1d-e8d0-47f0-ac4d-9a7923128d37-000700af", -2000011),
        (490129, "StairsRailingAttr", "4269d745-d78a-4cca-860f-a55b170715ad-00077a91", -2000126),
        (490319, "BuildingPad", "d9a4583b-3667-47f2-9136-29137bbc6cf9-00077b4f", -2001263),
        (495354, "RegenSplitterElem", "17836a3c-e764-47fa-a2e0-08216444f621-00078efa", -1),
        (499496, "FamilyInstance", "1ac40ecd-9b56-404a-8189-99248e0832e3-00079f28", -2000151),
        (503760, "ViewSheetSet", "96cdd175-e436-4cac-a08f-bf0fabb86ac5-0007afd0", -1),
        (504396, "SWallRectOpening", "96834e54-f091-4317-9b1a-bbe8b647201d-0007b24c", -2000997),
        (506161, "ExtrusionElem", "96834e54-f091-4317-9b1a-bbe8b647201d-0007b931", -1),
        (506166, "FamilySymbol", "96834e54-f091-4317-9b1a-bbe8b647201d-0007b936", -2001100),
        (506168, "FamilyInstance", "96834e54-f091-4317-9b1a-bbe8b647201d-0007b938", -2001100),
        (507024, "RoofAttributes", "96834e54-f091-4317-9b1a-bbe8b647201d-0007bc90", -2000035),
        (509468, "FamilySymbol", "656284ae-d84a-4c5c-ae16-d638fa151c7e-0007c61c", -2001300),
        (512277, "FamilyInstance", "656284ae-d84a-4c5c-ae16-d638fa151c7e-0007d115", -2001300),
        (513254, "StairsElement", "079d150e-b61b-46bb-a991-2bbcfc2d317a-0007d4e6", -2000120),
        (513309, "StairsRun", "079d150e-b61b-46bb-a991-2bbcfc2d317a-0007d51d", -2000919),
        (513310, "StairsTriserSymbol", "079d150e-b61b-46bb-a991-2bbcfc2d317a-0007d51e", -2000921),
        (513460, "StairsPathElement", "079d150e-b61b-46bb-a991-2bbcfc2d317a-0007d5b4", -2000938),
        (549060, "LinearDimString", "5e8712a2-e372-44b6-9e73-0aaa430558ee-000860c4", -2000261),
        (566588, "BaseRailing", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a53c", -2000126),
        (566589, "BaseRailingSym", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a53d", -1),
        (566599, "FamilyInstance", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a547", -2000127),
        (566600, "TopRail", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a548", -2000946),
        (566601, "ContinuousRailSymbol", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a549", -1),
        (566602, "Path3d", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a54a", -1),
        (566609, "CurveElem", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a551", -2000954),
        (566610, "ProfileRefPlane", "79010029-8aa9-4c91-b2c8-b7f94cb6df11-0008a552", -2000530),
        (626581, "ContourLabelingElem", "5b7ac240-e9a7-43b2-b6bf-246956549a40-00098f95", -2000350),
        (628357, "FamilySymbol", "5b7ac240-e9a7-43b2-b6bf-246956549a40-00099685", -2003400),
        (628359, "FamilyInstance", "5b7ac240-e9a7-43b2-b6bf-246956549a40-00099687", -2003400),
        (628366, "FormElem", "5b7ac240-e9a7-43b2-b6bf-246956549a40-0009968e", -2003404),
        (628367, "ReferencePoint", "5b7ac240-e9a7-43b2-b6bf-246956549a40-0009968f", -2000710),
        (628369, "NonPlanarSketch", "5b7ac240-e9a7-43b2-b6bf-246956549a40-00099691", -1),
        (668628, "CurveElem", "a3bcf3f5-e669-4d93-9730-faa0d5bf737d-000a33d4", -2000067),
        (668634, "CurveElem", "a3bcf3f5-e669-4d93-9730-faa0d5bf737d-000a33da", -2000068),
        (668651, "CurveElem", "a3bcf3f5-e669-4d93-9730-faa0d5bf737d-000a33eb", -2000945),
        (669213, "LinearDimString", "a3bcf3f5-e669-4d93-9730-faa0d5bf737d-000a361d", -2000260),
        (677680, "FamilySymbol", "89b7d9e7-00a9-45d9-8498-e33a7de65df7-000a5730", -2001350),
        (677695, "FamilyInstance", "89b7d9e7-00a9-45d9-8498-e33a7de65df7-000a573f", -2001350),
        (690047, "FamilySymbol", "89b7d9e7-00a9-45d9-8498-e33a7de65df7-000a877f", -2001000),
        (690080, "FamilyInstance", "89b7d9e7-00a9-45d9-8498-e33a7de65df7-000a87a0", -2001000),
        (693257, "RbsElectricalSystem", "f9b0887c-fa64-4a05-bfea-7b28c0d4a171-000a9409", -2008037),
        (697449, "SweepElem", "f9b0887c-fa64-4a05-bfea-7b28c0d4a171-000aa469", -1),
        (697612, "Ceiling", "f714ef06-3fa3-4b95-b3e7-bbbd1e6eda49-000aa50c", -2000038),
        (699849, "Viewer3d", "632394c2-b156-41ec-bb3d-3c4e91306cb2-000aadc9", -2000500),
        (699850, "ModelClipBox", "632394c2-b156-41ec-bb3d-3c4e91306cb2-000aadca", -2000301),
        (699851, "DBView3d", "632394c2-b156-41ec-bb3d-3c4e91306cb2-000aadcb", -2000279),
        (699855, "LightSchemeElement", "632394c2-b156-41ec-bb3d-3c4e91306cb2-000aadcf", -1),
        (724430, "ProfileRoof", "1551350c-45e5-41b8-bdf1-bcfa6794dc6a-000b0dce", -2000035),
        (725396, "StairsLanding", "57f8477a-60e4-4504-911c-957c1b7fc5d4-000b1194", -2000920),
        (735724, "FamilySymbol", "57f8477a-60e4-4504-911c-957c1b7fc5d4-000b39ec", -2000080),
        (735739, "FamilyInstance", "57f8477a-60e4-4504-911c-957c1b7fc5d4-000b39fb", -2000080),
        (754016, "FamilySymbol", "e74fbea1-1e07-45a5-b4f5-538a6110ed43-000b8160", -2001120),
        (757198, "FamilyInstance", "df146ad3-a574-4183-b3dd-a6f6589001b3-000b8dce", -2001120),
        (766598, "Floor", "c82e0dd9-31e8-407e-a294-c30431c2fda3-000bb286", -2001300),
        (776839, "FamilySymbol", "05305b4b-b8cf-4c6b-ab67-2f5e121c1c6f-000bda87", -2001040),
        (778316, "FamilyInstance", "05305b4b-b8cf-4c6b-ab67-2f5e121c1c6f-000be04c", -2001040),
        (800213, "ElementGroup", "d5881ba7-c6fb-4696-aebc-8d7ab6f02f63-000c35d5", -2000095),
        (800214, "ElementGroupType", "d5881ba7-c6fb-4696-aebc-8d7ab6f02f63-000c35d6", -2000095),
        (800282, "Pattern", "d5881ba7-c6fb-4696-aebc-8d7ab6f02f63-000c361a", -2000091),
        (800283, "LinearDimString", "d5881ba7-c6fb-4696-aebc-8d7ab6f02f63-000c361b", -2000262),
        (857184, "FamilySymbol", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1460", -2000480),
        (857191, "RoomElem", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1467", -2000160),
        (857192, "RoomTag", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1468", -2000480),
        (857222, "DBViewTypeAreaPlan", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1486", -1),
        (857234, "CurveElem", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1492", -2000079),
        (857330, "LevelRoomPlan", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d14f2", -1),
        (857393, "CurveElem", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1531", -2000066),
        (859086, "FamilySymbol", "e6ac360b-aaed-4c3b-a130-36b4c2ac9d13-000d1bce", -2000450),
        (862910, "FamilySymbol", "b9aeca9b-45cb-4d6c-9f11-c9a50b11f25e-000d2abe", -2000460),
        (929139, "FamilyInstance", "dda0c528-df04-4b54-b52b-7838a5b0f937-000e2d73", -2002000),
        (940773, "TextNote", "78e9eb69-8d35-4a8d-b6a4-a44b58d40be2-000e5ae5", -2000300),
        (940871, "IndependentTag", "78e9eb69-8d35-4a8d-b6a4-a44b58d40be2-000e5b47", -2000450),
        (940956, "IndependentTag", "78e9eb69-8d35-4a8d-b6a4-a44b58d40be2-000e5b9c", -2000460),
        (941324, "ColorFillLegend", "0712468e-1b41-4ca5-b1a4-550147bf5c41-000e5d0c", -2000550),
        (941493, "CurveElem", "0712468e-1b41-4ca5-b1a4-550147bf5c41-000e5db5", -2000051),
        (941864, "FamilySymbol", "0712468e-1b41-4ca5-b1a4-550147bf5c41-000e5f28", -2000150),
        (941866, "FamilyInstance", "0712468e-1b41-4ca5-b1a4-550147bf5c41-000e5f2a", -2000150),
        (945990, "FamilySymbol", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e6f46", -2001360),
        (946164, "FamilyInstance", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e6ff4", -2001360),
        (947498, "Property", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e752a", -2001265),
        (948077, "PropertyLineSegment", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e776d", -2001268),
        (948584, "FamilySymbol", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e7968", -2001269),
        (948595, "IndependentTag", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e7973", -2001269),
        (950216, "FamilySymbol", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e7fc8", -2001370),
        (950367, "FamilyInstance", "ae8b4e75-e47d-473a-8255-a4634e701f79-000e805f", -2001370),
        (957747, "PostedWarningElem", "049a22ea-f756-4e88-869b-98c96a808f26-000e9d33", -1),
        (957750, "FaceSplitter", "049a22ea-f756-4e88-869b-98c96a808f26-000e9d36", -2000192),
        (959386, "FamilySymbol", "666da4f5-76ba-443a-9fe6-0bcd8a1bcfe9-000ea39a", -2005021),
        (959432, "IndependentTag", "666da4f5-76ba-443a-9fe6-0bcd8a1bcfe9-000ea3c8", -2005021),
        (959491, "DBViewSchedule", "666da4f5-76ba-443a-9fe6-0bcd8a1bcfe9-000ea403", -2000573),
        (959497, "ScheduleInstance", "666da4f5-76ba-443a-9fe6-0bcd8a1bcfe9-000ea409", -2000570),
        (960064, "DBViewRendering", "1ee397e5-f3e7-4a90-8412-3f9d5b6c781a-000ea640", -2000279),
        (960072, "ImageInstance", "1ee397e5-f3e7-4a90-8412-3f9d5b6c781a-000ea648", -2000560),
        (970620, "CurveElem", "fd0e9d64-8956-40b8-9b79-1aeb51d0650c-000ecf7c", -2000077),
        (974663, "DefaultDivideSettings", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000edf47", -1),
        (974907, "DivisionRule", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee03b", -2008190),
        (974924, "MEPComponentTracker", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee04c", -1),
        (974927, "AbsDuctType", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee04f", -2008000),
        (974930, "AbsFlexDuctType", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee052", -2008020),
        (974932, "RbsPipeType", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee054", -2008044),
        (974933, "RbsFlexPipeType", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee055", -2008050),
        (974934, "RbsCableTrayType", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee056", -2008130),
        (974938, "RbsConduitType", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee05a", -2008132),
        (974956, "KeynoteTagsOnSheetsTracker", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee06c", -1),
        (974959, "LegendComponent", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee06f", -2000576),
        (975044, "RevisionCloudsOnSheetsTracker", "5de47e85-f1ce-4dd7-9a1a-e25cc251c808-000ee0c4", -1),
        (1002131, "LayoutNodesTracker", "0bfbc3fc-18df-451c-9be1-0d3b955eb870-000f4a93", -1),
        (1002459, "AssemblyCodeTable", "0bfbc3fc-18df-451c-9be1-0d3b955eb870-000f4bdb", -1),
        (1002460, "FabricationSettings", "0bfbc3fc-18df-451c-9be1-0d3b955eb870-000f4bdc", -1),
        (1002462, "NumberingSchema", "0bfbc3fc-18df-451c-9be1-0d3b955eb870-000f4bde", -1),
        (1077107, "FabricationSettingsElement", "e969d72a-2583-4a90-8911-c1950fa4d24b-00106f73", -1),
        (1085200, "StructuralConnectionSettings", "3f2a4315-01e5-475e-96a8-363d22f66ea9-00108f10", -1),
        (1086641, "MEPAnalyticalConnectionElementType", "333c7fcc-339f-4a24-b2c3-32c4268bf903-001094b1", -2000983),
        (1086642, "MEPNetworkTracker", "333c7fcc-339f-4a24-b2c3-32c4268bf903-001094b2", -1),
        (1092955, "MechanicalEquipmentSetType", "db42cf78-ee89-473e-939f-b170ea38a8b5-0010ad5b", -2000985),
        (1094660, "MEPSystemZoneType", "961a3fb2-7a5e-4e1d-a1da-32e938a2dc11-0010b404", -2001001),
        (1094665, "RouteAnalysisSettings", "961a3fb2-7a5e-4e1d-a1da-32e938a2dc11-0010b409", -1),
        (1101888, "ArcWall", "01ce1928-1585-4006-b766-c433c9c35299-0010d040", -2000011),
        (1102565, "CircuitNamingTypeSetting", "db45d36d-7001-406a-ad65-377c2aacfb9d-0010d2e5", -1),
        (1102639, "MEPHiddenLineSettingsElem", "db45d36d-7001-406a-ad65-377c2aacfb9d-0010d32f", -1),
        (1102645, "MultipleValuesIndicationSettings", "db45d36d-7001-406a-ad65-377c2aacfb9d-0010d335", -1),
        (1102649, "RevisionNumberingSequence", "db45d36d-7001-406a-ad65-377c2aacfb9d-0010d339", -2006071),
        (1102861, "GraphicsCache", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d40d", -1),
        (1102919, "AnalyticalToPhysicalRelationManager", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d447", -1),
        (1102920, "AnalyticalMember", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d448", -2009662),
        (1102921, "AnalyticalPanel", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d449", -2009664),
        (1102937, "AnalyticalCurvedPanel", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d459", -2009664),
        (1103022, "MEPNetworkDataElem", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4ae", -1),
        (1103026, "FabricationServiceSettings", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4b2", -1),
        (1103029, "ToposolidType", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4b5", -2001079),
        (1103031, "ScheduleInstanceBaseOnSheetsTracker", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4b7", -1),
        (1103033, "RebarBendingDetailType", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4b9", -2001104),
        (1103042, "SSEPointVisibilitySettings", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4c2", -1),
        (1103052, "STEPExportSettings", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d4cc", -1),
        (1103216, "BuildingOperatingYearSchedule", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d570", -2008121),
        (1103243, "IFCCategoryTemplate", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d58b", -1),
        (1103245, "SheetsInSheetCollectionTracker", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d58d", -1),
        (1103418, "Hub", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d63a", -2009645),
        (1103419, "ReferencePoint", "1f01220e-0b15-402f-8a4f-d8565cc41524-0010d63b", -2009645),
    ];

    private sealed class TestFile2025
    {
        public RevitFileInfo Info { get; } = new RvtFileReader().Read(TestFileFixture.FindTestFile("Test_2025.rvt"));
    }

    private static readonly Lazy<TestFile2025> File2025 = new(() => new TestFile2025());

    [SkippableFact]
    public void Test2025_RootClassUniqueIdAndHeaderCategoryAgreeWithReference()
    {
        var byId = File2025.Value.Info.Elements.Where(e => !e.IsBlockOnly).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var v in MeshVectors)
        {
            Assert.True(byId.TryGetValue(v.Id, out var element), $"element {v.Id} missing");
            Assert.Equal(v.Class, element!.NativeRootClassName);
            Assert.Equal(v.UniqueId, element!.UniqueId);
            Assert.Equal(v.Category, element.NativeHeaderCategoryId);
        }
    }

    [SkippableFact]
    public void Test2025_EveryElementTableRowHasAClassAndAHeaderCategory()
    {
        var elements = File2025.Value.Info.Elements.Where(e => !e.IsBlockOnly && e.UniqueId != null && e.NativeRootClassName != null).ToList();
        Assert.True(elements.Count >= 8342, $"{elements.Count} elements with a root class");
        Assert.All(elements, e => Assert.NotNull(e.NativeHeaderCategoryId));
        // the Revit 2022 class number of the class of the same NAME (the rules are written against those numbers); none for a class 2022 lacks
        Assert.All(elements, e => Assert.True(e.SerializedOwnElementClassId is not ushort tag
            ? !TfBlockDeserializer.Schemas.Values.Any(c => c.Name == e.NativeRootClassName)
            : TfBlockDeserializer.Schemas[tag].Name == e.NativeRootClassName));
    }

    [Theory]
    [InlineData(false, -2000112)]
    [InlineData(false, -1)]
    [InlineData(true, -2000112)]
    [InlineData(true, -1)]
    public void BuildElemTableElement_ResolvesZeroIdProjectPhaseInBothModesAndWithMinusOneHeader(bool r22View, int headerCategory)
    {
        var state = new ParsingState
        {
            WideSchema = new FileSchema(new SchemaDocument()),
            R22View = r22View,
            ElemTable = new FastMap<uint, uint> { [0] = uint.MaxValue },
            ElemRecOwningElementIds = new Dictionary<uint, int> { [0] = -1 },
        };
        state.HeaderCategories[0] = headerCategory;
        state.NativeRootClassNames[0] = "ProjectPhase";
        state.WideNames[0] = "Existing";
        state.OwnedElementClassRoots[0] = new(1, 0x0BF9);
        state.WalkedElementClassRoots[0] = new(1, 0x0BF9);
        state.ElemClassIdx[0] = 0x0BF9;
        state.ProjectPhaseOrderSource = (1, [0]);

        var info = new RevitFileInfo();
        ElementBuilder.BuildElemTableElement(0, uint.MaxValue, state, info);
        ElementBuilder.PostProcess(info, state);
        ElementBuilder.ApplySerializedSpatialPhases(info, state);
        StairComponentSource.Apply(info.Elements, state);

        var phase = Assert.Single(info.Elements);
        Assert.Equal(0, phase.Id);
        Assert.Equal("ProjectPhase", phase.RootClassName);
        Assert.Equal(-2000112, phase.CategoryId);
        Assert.Equal(BuiltInCategoryNames.Lookup[-2000112], phase.Category);
        Assert.Equal("Existing", phase.Name);
        Assert.Equal(-2000112, phase.Parameters.FirstOrDefault(p => p.Id == -1140362)?.Value);
        Assert.Equal(-2000112, phase.Parameters.FirstOrDefault(p => p.Id == -1140363)?.Value);
        Assert.Equal((ushort)0x0BF9, phase.SerializedOwnElementClassId);
        Assert.True(phase.OwnClassRootSeededOnce);
        Assert.Equal(0, ProductRules.LastProjectPhase(info));
        Assert.Single(new FilteredElementCollector(info.Elements).OfCategory(BuiltInCategory.OST_Phases));

        int named = ValidatedElementNames.Apply(info, state);
        Assert.Equal(1, named);
        Assert.Equal("Existing", phase.Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(40)]
    public void BuildIndex_ScansAStreamLongerThanItsWindow(int shift)
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        // Bytes the framing does not take, then the records of two elements: the first lie across the end of the first window.
        const int window = WideElementRecords.MaxScanItem + (1 << 20);
        var first = Join(Record(ids, 10, [], -2000011), Block(10, ids.Level));
        var second = Join(Record(ids, 11, [], -2000032), Block(11, ids.Level));
        byte[][] chunks = [new byte[window - shift], first, new byte[window], new byte[window], second];
        var roots = new List<(long, int, ushort)>();

        var index = WideElementRecords.BuildIndexWithPartitions([chunks], schema, id => id is 10 or 11,
            (id, data, at, _, cls, _) => roots.Add((id, cls, BitConverter.ToUInt16(data, at))), scanWindow: window)!;
        var whole = WideElementRecords.BuildIndexWithPartitions([chunks], schema, id => id is 10 or 11, null)!;

        Assert.Equal(whole.HeaderCategories, index.HeaderCategories);
        Assert.Equal((-2000011, -2000032), (index.HeaderCategories[10], index.HeaderCategories[11]));
        Assert.Equal((whole.Records, whole.Blocks), (index.Records, index.Blocks));
        Assert.Equal([10L, 11L], roots.Select(root => root.Item1));
        Assert.All(roots, root => Assert.Equal(ids.Level, root.Item2));
    }

    [Fact]
    public void BuildIndex_ReadsTheElementsBehindTwoGibibytesOfAStreamWithoutFraming()
    {
        var (stream, ids) = BuildSchema();
        var schema = FileSchema.Parse(stream)!;
        var data = Join(Record(ids, 10, [], -2000011), Block(10, ids.Level));
        // the same chunk many times, which takes no memory of its own
        var chunks = Enumerable.Repeat(new byte[1 << 20], 2048).Append(data).ToArray();

        long before = GC.GetAllocatedBytesForCurrentThread();
        var index = WideElementRecords.BuildIndex([chunks], schema, new HashSet<uint> { 10 })!;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 64L << 20);
        Assert.Equal(-2000011, index.HeaderCategories[10]);
        Assert.Equal(ids.Level, index.RootClasses[10]);
    }
}
