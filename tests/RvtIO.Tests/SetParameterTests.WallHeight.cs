using System.Buffers.Binary;
using System.Security.Cryptography;
using OpenMcdf;
using RvtIO.BuiltIns;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using Back = RvtIO.Tests.SchemaStreamEditorTests.Back;
using Cls = RvtIO.Tests.SchemaStreamEditorTests.Cls;
using Fld = RvtIO.Tests.SchemaStreamEditorTests.Fld;
using NoRef = RvtIO.Tests.SchemaStreamEditorTests.NoRef;

namespace RvtIO.Tests;

// End-to-end wall dimension edits on a synthetic straight basic wall: the wall, its header, its cached solid (a box with four
// auxiliary reference rectangles) and the face topology tables that must agree with that solid. Each refusal fixture differs from
// an accepted fixture in one property, so the refusal comes from the guard that property feeds.
public sealed partial class SetParameterTests
{
    private const int WallId = 201, WallLevelId = 202, WallTypeId = 203, OtherWallId = 204, WallRoomId = 205, WallDependentId = 206,
        WallOpeningId = 207, WallOpeningWarningId = 208, WallUnresolvedId = 200, WallTopologiesId = 209;
    private const double WallLength = 20, WallHalfWidth = 0.25;

    private enum WallDependent { None, Unlinked, Linked }

    private sealed record WallFixture(double Base = 0, double Height = 10, bool JoinsEnabled = false, bool OtherWall = false,
        int RoomBounding = 0, bool Room = false, WallDependent Dependent = WallDependent.None, bool Opening = false,
        bool OpeningWarning = false, bool Structural = false, int DesignOption = -1, bool EarlierRecord = false,
        bool Grouped = false, bool LevelTop = false, bool OpeningCut = true, bool Unresolved = false,
        // Leaves the room, the other wall and the dependent out of Global/ElemTable; their project records are still written.
        bool Unlisted = false,
        // A later save in Partitions/1 holds a second copy of the dependent. Plan topology counts are one per saved copy;
        // -1 stands for an unrecognized element body, not a stored count.
        WallDependent Resaved = WallDependent.None, int[]? PlanTopologies = null);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void WritesAnUnconnectedWallHeightThroughTheWallAndItsCachedSolid(bool joinsEnabled, bool otherWall)
    {
        var fixture = new WallFixture(JoinsEnabled: joinsEnabled, OtherWall: otherWall);
        string source = CreateWallSource(fixture);

        var result = RvtWriter.SetParameter(source, Output, WallId, BuiltInParameter.WALL_USER_HEIGHT_PARAM, "12 ft");

        Assert.Equal(3, result.RewrittenRecordCount);
        AssertWallRecords(fixture with { Height = 12 });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void WritesAWallBaseOffsetAndMovesTheWholeWall(int roomBounding, bool room)
    {
        var fixture = new WallFixture(RoomBounding: roomBounding, Room: room, Dependent: WallDependent.Unlinked);
        string source = CreateWallSource(fixture);

        var result = RvtWriter.SetParameter(source, Output, WallId, BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft");

        Assert.Equal(3, result.RewrittenRecordCount);
        AssertWallRecords(fixture with { Base = 1.5 });
    }

    [Fact]
    public void RefusesAHeightChangeWhenTheWallCanJoinAnotherWall() =>
        AssertWallRefused(new WallFixture(JoinsEnabled: true, OtherWall: true),
            new(WallId, (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, "12 ft"), "Both end joins must be disabled.");

    [Fact]
    public void RefusesAHeightChangeOfARoomBoundingWallInAProjectWithRooms() =>
        AssertWallRefused(new WallFixture(RoomBounding: 1, Room: true),
            new(WallId, (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, "12 ft"),
            "dependencies that have not been verified for height changes: it is Room Bounding and the project has rooms");

    [Fact]
    public void RefusesAHeightChangeWhenAnotherElementDependsOnTheWall() =>
        AssertWallRefused(new WallFixture(Dependent: WallDependent.Linked),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            $"dependencies that have not been verified for height changes: element {WallDependentId} depends on it");

    [Fact]
    public void NamesADependentOpeningWithoutAStoredCutAsTheReasonForARefusal() =>
        AssertWallRefused(new WallFixture(Opening: true, OpeningCut: false),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            $"element {WallOpeningId} depends on it and has no matching rectangular opening cut in the wall record.");

    [Theory]
    [InlineData(false, "the project has a record that may hold rooms, spaces, areas or spatial topology.")]
    [InlineData(true, "the project has rooms, spaces, areas or saved spatial topology.")]
    public void NamesRoomsOnlyWhenTheProjectIsKnownToHaveThem(bool room, string reason) =>
        AssertWallRefused(new WallFixture(RoomBounding: 1, Room: room, Unresolved: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"), "it is Room Bounding and " + reason);

    [Theory]
    [InlineData(false, "the project has a record that may be another wall.")]
    [InlineData(true, "the project has other walls.")]
    public void NamesOtherWallsOnlyWhenTheProjectIsKnownToHaveThem(bool otherWall, string reason) =>
        AssertWallRefused(new WallFixture(JoinsEnabled: true, OtherWall: otherWall, Unresolved: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            "The wall allows a join at one of its ends and " + reason + " Both end joins must be disabled.");

    [Fact]
    public void NamesAGroupAsTheReasonForARefusal() =>
        AssertWallRefused(new WallFixture(Grouped: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            "dependencies that have not been verified for height changes: it belongs to a group.");

    [Theory]
    [InlineData(true, BuiltInParameter.WALL_USER_HEIGHT_PARAM, "A level constrains the top of the wall.")]
    [InlineData(false, BuiltInParameter.WALL_TOP_OFFSET, "The top of the wall has no level constraint.")]
    public void RefusesAReadOnlyParameterOfAGroupedWallAsReadOnly(bool levelTop, BuiltInParameter parameter, string message) =>
        AssertWallRefused(new WallFixture(Grouped: true, LevelTop: levelTop), new(WallId, (int)parameter, "12 ft"), message,
            "read-only-parameter");

    [Fact]
    public void NamesAStructuralWallAsTheReasonForARefusal() =>
        AssertWallRefused(new WallFixture(Structural: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"), "it is a structural wall.");

    [Fact]
    public void NamesTheDesignOptionAsTheReasonForARefusal() =>
        AssertWallRefused(new WallFixture(DesignOption: 900),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            "outside the verified basic wall context: it stores design option 900, not -1.");

    [Fact]
    public void NamesASecondProjectRecordAsTheReasonForARefusal() =>
        AssertWallRefused(new WallFixture(EarlierRecord: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"), "The element has more than one project record.");

    [Fact]
    public void RefusesAnOpeningOffsetWhenAWarningSaysTheCuttingOpeningDoesNotCut() =>
        AssertWallRefused(new WallFixture(Opening: true, OpeningWarning: true),
            new(WallOpeningId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1 ft"),
            "The rectangular wall opening has unverified dependent elements or warnings.");

    [Fact]
    public void RefusesAHeightWhoseTopWouldEndInsideTheOpeningHeadTolerance() =>
        // The opening spans 2 to 5 ft. A top between the notch gap and the head tolerance below 5 ft has no verified cut.
        AssertWallRefused(new WallFixture(Opening: true),
            new(WallId, (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, "4.99945 ft"),
            "The opening may change topology at the requested height.");

    [Fact]
    public void NamesAnUnlistedRoomAsAPossibleRoomWhenItsRecordIsNotInTheElementTable() =>
        AssertWallRefused(new WallFixture(RoomBounding: 1, Room: true, Unlisted: true),
            new(WallId, (int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, "12 ft"),
            "it is Room Bounding and the project has a record that may hold rooms, spaces, areas or spatial topology.");

    [Fact]
    public void NamesAnUnlistedWallAsAPossibleWallWhenItsRecordIsNotInTheElementTable() =>
        AssertWallRefused(new WallFixture(JoinsEnabled: true, OtherWall: true, Unlisted: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            "The wall allows a join at one of its ends and the project has a record that may be another wall. Both end joins must be disabled.");

    [Fact]
    public void NamesAnUnlistedDependentAsAPossibleDependentWhenItsRecordIsNotInTheElementTable() =>
        AssertWallRefused(new WallFixture(Dependent: WallDependent.Linked, Unlisted: true),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            $"a project record that may belong to element {WallDependentId} depends on it and has no matching rectangular opening cut in the wall record.");

    [Fact]
    public void NamesTheHostWallWhenOnlyTheHostFailsTheBasicWallCheckOfAnOpeningEdit() =>
        AssertWallRefused(new WallFixture(Opening: true, DesignOption: 900),
            new(WallOpeningId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1 ft"),
            $"The wall {WallId} is outside the verified basic wall context: it stores design option 900, not -1.");

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void ClaimsADependentElementOnlyWhenEveryStoredHeaderNamesTheWall(bool earlierNamesIt, bool laterNamesIt, bool confirmed)
    {
        static WallDependent Link(bool namesWall) => namesWall ? WallDependent.Linked : WallDependent.Unlinked;
        string dependent = confirmed
            ? $"element {WallDependentId}"
            : $"a stored header of element {WallDependentId}, possibly a superseded one,";

        AssertWallRefused(new WallFixture(Dependent: Link(earlierNamesIt), Resaved: Link(laterNamesIt)),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            $"for height changes: {dependent} depends on it and has no matching rectangular opening cut in the wall record.");
    }

    [Theory]
    [InlineData(new[] { 1 }, true)]
    [InlineData(new[] { 1, 1 }, true)]
    [InlineData(new[] { 1, 0 }, false)]
    [InlineData(new[] { 0, 1 }, false)]
    [InlineData(new[] { 1, 2 }, true)]
    [InlineData(new[] { 1, -1 }, false)]
    [InlineData(new[] { -1, 1 }, false)]
    public void ClaimsSavedTopologiesOnlyWhenEveryStoredCopyHoldsOne(int[] counts, bool confirmed)
    {
        string source = CreateWallSource(new WallFixture(RoomBounding: 1, PlanTopologies: counts));
        if (counts is [var earlier, var later] && earlier != later)
        {
            using var root = RootStorage.OpenRead(source);
            var reader = new RvtFileReader(new RvtReaderOptions { ResolveCurrentCopies = true });
            reader.DecompressPartitions(root, null, out _, out _, out _, out bool stale, out var routing);
            Assert.True(stale);
            Assert.Equal(1, routing.Current![(ulong)WallTopologiesId]);
        }

        AssertWallRefused(source,
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            confirmed
                ? "it is Room Bounding and the project has rooms, spaces, areas or saved spatial topology."
                : "it is Room Bounding and the project has a record that may hold rooms, spaces, areas or spatial topology.");
    }

    [Fact]
    public void ClaimsSavedTopologyDespiteAnUnrecognizedBodyOfAnotherElement() =>
        AssertWallRefused(new WallFixture(RoomBounding: 1, Unresolved: true, PlanTopologies: [1]),
            new(WallId, (int)BuiltInParameter.WALL_BASE_OFFSET, "1.5 ft"),
            "it is Room Bounding and the project has rooms, spaces, areas or saved spatial topology.");

    private void AssertWallRefused(WallFixture fixture, RvtParameterEdit edit, string message,
        string kind = "unverified-parameter-storage") => AssertWallRefused(CreateWallSource(fixture), edit, message, kind);

    private void AssertWallRefused(string source, RvtParameterEdit edit, string message,
        string kind = "unverified-parameter-storage")
    {
        byte[] original = SHA256.HashData(File.ReadAllBytes(source));

        var error = Assert.Throws<RvtWriteRefusedException>(() => RvtWriter.SetParameters(source, Output, [edit]));

        Assert.Equal(kind, error.Kind);
        Assert.Contains(message, error.Message);
        Assert.False(File.Exists(Output));
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(source)));
    }

    private void AssertWallRecords(WallFixture expected)
    {
        using var output = RootStorage.OpenRead(Output);
        var records = ReadAllRecords(output);
        Assert.Equal(WallHeaderBody(expected), records[((ulong)WallId, 101)]);
        Assert.Equal(WallBody(WallId, expected), records[((ulong)WallId, 102)]);
        Assert.Equal(WallGeometryBody(expected), records[((ulong)WallId, 103)]);
        Assert.Equal(LevelBody(), records[((ulong)WallLevelId, 102)]);

        // The written values themselves, read through the walker rather than compared as bytes.
        var walker = new WideBlockWalker(WallSchema.Document, (c, f) => WideBlockWalker.AllItemsKeyPrefix + c.Name + "." + f.Name, []);
        byte[] wall = records[((ulong)WallId, 102)];
        var walk = walker.Run(wall, 0, wall.Length, BinaryPrimitives.ReadUInt16LittleEndian(wall));
        Assert.True(walk.Exact);
        var rows = walk.Captures.Where(c => c.DeclaringClass == "ParamValueDouble").Chunk(2)
            .ToDictionary(row => row[0].Integer, row => row[1].Real);
        Assert.Equal(expected.Height, rows[(int)BuiltInParameter.WALL_USER_HEIGHT_PARAM]);
        Assert.Equal(expected.Height, rows[-1001101]);
        Assert.Equal(expected.Base, rows[(int)BuiltInParameter.WALL_BASE_OFFSET]);
        Assert.Equal(expected.Base, rows[-1001111]);
    }

    private static Dictionary<(ulong Owner, int Channel), byte[]> ReadAllRecords(RootStorage root)
    {
        using var stream = root.OpenStorage("Partitions").OpenStream("0");
        byte[] raw = new byte[stream.Length];
        stream.ReadExactly(raw);
        var records = new Dictionary<(ulong, int), byte[]>();
        Assert.True(PartitionFraming.Walk(raw, Tags(2022), 4, record =>
        {
            if (record.Block == 0 && record.Owner != uint.MaxValue)
                records.Add((record.Owner, record.Channel), record.Body.ToArray());
        }, out var failure, out _), failure);
        return records;
    }

    private string CreateWallSource(WallFixture fixture)
    {
        var tags = Tags(2022);
        var schema = WallSchema;
        ushort dummy = schema.Tag["SerializedDummy"];
        byte[] Dummy() => Pack(w => w.Write(dummy));

        var elements = new List<(long Id, byte[] Header, byte[] Element, byte[] Geometry)>
        {
            (WallId, WallHeaderBody(fixture), WallBody(WallId, fixture), WallGeometryBody(fixture)),
            (WallLevelId, HeaderBody(BuiltInCategory.OST_Levels, "Level", []), LevelBody(), Dummy()),
            (WallTypeId, HeaderBody(BuiltInCategory.OST_Walls, "BasicWallType", []), PlainElementBody("BasicWallType", WallTypeId), Dummy()),
        };
        // The class of this element is not in the schema, so nothing says that it is not a wall or a room. It comes first,
        // because element IDs ascend.
        if (fixture.Unresolved)
            elements.Insert(0, (WallUnresolvedId, HeaderBody(BuiltInCategory.OST_GenericModel, "DependentElem", []),
                Pack(w => w.Write((ushort)0x7000)), Dummy()));
        if (fixture.OtherWall)
            elements.Add((OtherWallId, HeaderBody(BuiltInCategory.OST_Walls, "SWall", [WallLevelId]),
                WallBody(OtherWallId, new WallFixture()), Dummy()));
        if (fixture.Room)
            elements.Add((WallRoomId, HeaderBody(BuiltInCategory.OST_Rooms, "RoomElem", [WallLevelId]),
                PlainElementBody("RoomElem", WallRoomId), Dummy()));
        (long Id, byte[] Header, byte[] Element, byte[] Geometry) Dependent(WallDependent link) =>
            (WallDependentId, HeaderBody(BuiltInCategory.OST_GenericModel, "DependentElem",
                link == WallDependent.Linked ? [WallId] : []), PlainElementBody("DependentElem", WallDependentId), Dummy());
        (long Id, byte[] Header, byte[] Element, byte[] Geometry) Topologies(int count) =>
            (WallTopologiesId, HeaderBody(BuiltInCategory.OST_GenericModel, "AreaPlanTopologiesInterface", []),
                count == -1 ? Pack(w => w.Write((ushort)0x7000)) : PlanTopologiesBody(count), Dummy());

        if (fixture.Dependent != WallDependent.None)
            elements.Add(Dependent(fixture.Dependent));
        if (fixture.Opening)
            elements.Add((WallOpeningId, HeaderBody(BuiltInCategory.OST_SWallRectOpening, "SWallRectOpening", [WallId, WallLevelId]),
                OpeningBody(), Dummy()));
        if (fixture.OpeningWarning)
            elements.Add((WallOpeningWarningId, HeaderBody((BuiltInCategory)(-1), "PostedWarningElem", [WallOpeningId, WallOpeningWarningId]),
                WarningBody(), Dummy()));
        if (fixture.PlanTopologies is [var saved, ..])
            elements.Add(Topologies(saved));

        string file = Path.Combine(_folder, "wall.rvt");
        using var root = RootStorage.Create(file, OpenMcdf.Version.V4);
        using (var info = root.CreateStream("BasicFileInfo"))
            info.Write(RvtWriterTests.BuildBasicFileInfoBytes(2022));
        using (var formats = root.CreateStorage("Formats").CreateStream("Latest"))
            formats.Write(PagedStreamCodec.Encode([], schema.Bytes));
        var listed = elements.Where(e => !fixture.Unlisted || e.Id is not (WallRoomId or OtherWallId or WallDependentId)).ToList();
        byte[] table = new byte[6 + 28 * listed.Count];
        table[0] = (byte)schema.Tag["ElemTable"];
        table[2] = (byte)listed.Count;
        bool resavedTopologies = fixture.PlanTopologies is [_, _];
        for (int i = 0; i < listed.Count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(6 + 28 * i), (int)listed[i].Id);
            if (resavedTopologies && listed[i].Id == WallTopologiesId)
                BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(6 + 28 * i + 12), 15); // last modification episode
        }
        var global = root.CreateStorage("Global");
        using (var elemTable = global.CreateStream("ElemTable"))
            elemTable.Write(PagedStreamCodec.Encode(new byte[8], table));

        var partitions = root.CreateStorage("Partitions");
        void WritePartition(string name, IReadOnlyList<(long Id, byte[] Header, byte[] Element, byte[] Geometry)> stored)
        {
            var block = PartitionStreamEditorTests.MakeStandardBlock(4, keyed: false,
                stored.Select(e => ((ulong)e.Id, BinaryPrimitives.ReadUInt16LittleEndian(e.Element), e.Element[2..])).ToArray());
            for (int i = 0; i < stored.Count; i++)
            {
                block.Chains[0].Records[i] = new((ulong)stored[i].Id, stored[i].Header);
                block.Chains[2].Records[i] = new((ulong)stored[i].Id, stored[i].Geometry);
            }
            using var partition = partitions.CreateStream(name);
            partition.Write(PartitionStreamEditorTests.BuildPartitionStream(4, tags, block));
        }

        WritePartition("0", elements);
        var resaved = new List<(long Id, byte[] Header, byte[] Element, byte[] Geometry)>();
        if (fixture.Resaved != WallDependent.None)
            resaved.Add(Dependent(fixture.Resaved));
        if (fixture.PlanTopologies is [_, var later])
            resaved.Add(Topologies(later));
        if (resaved.Count > 0)
            WritePartition("1", resaved);
        if (resavedTopologies)
        {
            byte[] increments = RecordRoutingTests.Table(
                [(10, elements.Count, [(-1, elements.Count)]), (20, resaved.Count, [(-1, resaved.Count)])]);
            BinaryPrimitives.WriteUInt16LittleEndian(increments, schema.Tag["DocumentIncrementTable"]);
            using var stream = global.CreateStream("DocumentIncrementTable");
            stream.Write(PagedStreamCodec.Encode(new byte[8], increments));
        }
        if (fixture.EarlierRecord)
        {
            byte[] wall = elements[0].Element;
            var earlier = PartitionStreamEditorTests.MakeStandardBlock(4, keyed: false,
                [((ulong)WallId, BinaryPrimitives.ReadUInt16LittleEndian(wall), wall[2..])]);
            using var second = partitions.CreateStream("1");
            second.Write(PartitionStreamEditorTests.BuildPartitionStream(4, tags, earlier));
        }
        return file;
    }

    private sealed record WallSchemaData(byte[] Bytes, SchemaDocument Document, IReadOnlyDictionary<string, ushort> Tag);

    private static readonly WallSchemaData WallSchema = BuildWallSchema();

    private static WallSchemaData BuildWallSchema()
    {
        var writer = new SchemaStreamEditorTests.Writer();
        var tag = new Dictionary<string, ushort>();
        void Add(string name, string? baseName, params Fld[] fields)
        {
            writer.Top(new Cls(name, baseName is null ? new NoRef() : new Back(tag[baseName]), 1, fields, []));
            tag.Add(name, (ushort)(12 + tag.Count));
        }
        Fld Id(string name) => new(name, 14, 0, Target: new Back(tag["ElementId"]));
        Fld Ids(string name) => new(name, 14, 0x50, Target: new Back(tag["ElementId"]));
        Fld Inline(string name, string type, byte mods = 0, uint? count = null) => new(name, 14, mods, Fixed: count, Target: new Back(tag[type]));
        static Fld Int(string name) => new(name, 4);
        static Fld Ints(string name) => new(name, 4, 0x50);
        static Fld Own(string name) => new(name, 14, 1);
        static Fld OwnList(string name) => new(name, 14, 0x51);
        static Fld BackRef(string name, uint? count = null) => new(name, 14, (byte)(count is null ? 3 : 0x13), Fixed: count);
        static Fld Vector(string name) => new(name, 7, 0x10, Fixed: 3);
        static Fld Grid(string name, uint rows, uint columns) => new(name, 13, 0x10, Fixed: rows, Args: [new("", 7, 0x10, Fixed: columns)]);

        Add("Identifier", null, Int("m_id"));
        Add("OriginalElementId", null, Inline("m_id", "Identifier"));
        Add("ElementId", null, Inline("m_id", "Identifier"));
        Add("ElemHistory", null, Inline("m_originalElementId", "OriginalElementId"), Int("m_creationDate"), Int("m_lastModificationDate"),
            Int("m_lastUserModificationDate"));
        Add("ElemRec", null, Id("m_id"), Inline("m_history", "ElemHistory"), Int("m_partitionId"), Id("m_OwningElementId"));
        Add("ElemTable", null, new Fld("m_elemArr", 14, 0x50, Target: new Back(tag["ElemRec"])));
        Add("ParamValueDouble", null, Id("m_paramId"), new Fld("m_value", 7));
        Add("ParamValueSetDouble", null, Inline("m_paramSet", "ParamValueDouble", 0x50));
        Add("Element", null, Id("m_id"), Id("m_designOptionId"), Id("m_assocLevelId"), Ints("m_constrInfo"), Int("m_dummy"),
            Int("m_moribund"), Own("m_geomSteps"), Own("m_pParamValueSetDouble"));
        Add("ElementParents", null, Ids("m_deletion"), Int("m_hasNonDetermRegenChildren"), Ids("m_nonDetermRegenChildren"));
        Add("ClassDefinitionRef", null, new Fld("m_ref", 10));
        Add("Outline", null, Grid("m_minmax", 2, 3));
        Add("ElementHeader", null, Id("m_categroryId"), Id("m_designOptionId"), Inline("m_classDef", "ClassDefinitionRef"),
            Own("m_pBBox"), Own("m_parents"));
        Add("Envelope", null, Grid("m_corners", 2, 2));
        Add("Plane", "Envelope", Vector("m_origin"), Vector("m_xVec"), Vector("m_yVec"));
        Add("GInfo", null, Int("m_tag"), Int("m_flags"), Int("m_controlCommand"));
        Add("GFace", "GInfo", Own("m_pFirstLoop"), Int("m_oBackgroundFilling"), Own("m_pGFilling"));
        Add("Face", "GFace", Own("m_pSurf"));
        Add("EdgePnt", null, Grid("uv", 2, 2));
        Add("GEdge", "GInfo", BackRef("m_pFace", 2), BackRef("m_prev", 2), BackRef("m_next", 2), Inline("m_pnts", "EdgePnt", 0x10, 2),
            new Fld("m_interiorEdgePnts", 7, 0x50));
        Add("Edge", "GEdge");
        Add("GEdgeLoop", "Envelope", BackRef("m_pFace"), Int("m_open"), BackRef("m_next"), BackRef("m_prev"), Own("m_nextLoop"));
        Add("EdgeLoop", "GEdgeLoop");
        Add("GBRep", "GInfo", OwnList("m_pFaces"));
        Add("Geometry", "GBRep", OwnList("m_pEdges"), Ints("m_sharedSurfInfo"));
        Add("GGroup", "GInfo", OwnList("m_subNodes"));
        Add("GRep", "GGroup", Grid("m_bBox", 2, 3), Grid("m_tightbBox", 2, 3));
        Add("GElement", "GRep");
        Add("FaceTopo", null, Int("m_tag"), Ints("m_data"));
        Add("FaceBackupMgr", null, Ints("m_faceBackup"));
        Add("EdgeBackupMgr", null, Ints("m_edgeBackup"));
        Add("GeometryTopology", "Geometry", Int("m_complete"), Inline("m_faces", "FaceTopo", 0x50), Inline("m_faceBackupMgr", "FaceBackupMgr"),
            Inline("m_edgeBackupMgr", "EdgeBackupMgr"));
        Add("GLine", null, Vector("m_origin"), Vector("m_dirVec"));
        Add("CurveDriver", null, Own("m_pCrv"), Ints("m_sideJoins"), Ints("m_controlJoinsSet"), Ints("m_sideAlignments"));
        Add("VWallDriver", "CurveDriver", new Fld("m_noJoinAtEnd", 4, 0x10, Fixed: 2), Ints("m_noJoinAtMidEnds"));
        Add("GeomGenerator", null, Int("m_id"));
        Add("GeomStepList", null, OwnList("m_bRepFormGList"), OwnList("m_bRepAdjustGList"), OwnList("m_bRepCutOutGList"),
            OwnList("m_bRepPostCutOutGList"), OwnList("m_nonBRepGList"), OwnList("m_bRepTweakGList"));
        Add("BaseWallGStep", "GeomGenerator");
        Add("VerticalExtensionOfLayersGStep", "GeomGenerator");
        Add("WallRefPlanesGStep", "GeomGenerator");
        Add("WallJoinTweakGStep", "GeomGenerator", Ints("m_affectedEdgesTags"), Ints("m_idGeomJoined"), Ints("m_healingParents"));
        Add("VCWSplitFaceGStep", "GeomGenerator");
        Add("WallCutoutGStepBase", "GeomGenerator", Id("m_instId"), Int("m_bIsTrueBoolean"), Int("m_bUseUnattachedVoids"),
            Int("m_removedWholeGeometry"), Id("m_infillIdBefore"), Id("m_infillIdAfter"), Int("m_bCutSomething"));
        Add("WallRectOpeningGStep", "WallCutoutGStepBase", new Fld("m_midEndsIds", 14, 0x10, Fixed: 2, Target: new Back(tag["ElementId"])),
            Int("m_OpeningStepId"), new Fld("m_OpeningFacesIds", 4, 0x10, Fixed: 4));
        Add("SWallRectOpeningGStep", "GeomGenerator");
        Add("HostObj", "Element", Int("m_roomBounding"), Int("m_oGeomToElemMap"));
        Add("VWall", "HostObj", Id("m_WallAttributesId"), Id("m_upToLevelId"), Ints("m_embeddedTo"), Int("m_isStructuralSignificant"),
            OwnList("m_pRefFaces"), Int("m_oDefiningFaceRefs"), Own("m_pCurveDriver"), OwnList("m_topologies"));
        Add("GroupMembership", null, Int("m_index"));
        Add("SWall", "VWall", Own("m_groupMembership"));
        Add("WallType", "Element");
        Add("BasicWallType", "WallType");
        Add("DatumPlane", "Element", Own("m_pFace"), Own("m_pSurface"));
        Add("Level", "DatumPlane", Id("m_attrId"));
        Add("RectOpeningData", null, Vector("m_lowerLeftCorner"), Vector("m_upperRightCorner"), Grid("m_aPoint", 2, 3), Int("m_nUvFaceId"));
        Add("OpeningBase", "Element", Id("m_hostId"), Int("m_version"), Own("m_oRectOpeningData"));
        Add("SWallRectOpening", "OpeningBase");
        Add("RoomElem", "Element");
        Add("DependentElem", "Element");
        Add("PlanTopologies", null, Ints("m_set"));
        Add("AreaPlanTopologiesInterface", "Element", Own("m_pSet"));
        Add("WallRectOpeningWarning", null, Ids("m_elemIds"));
        Add("PostedWarningElem", "Element", Own("m_failure"));
        Add("SerializedDummy", null);
        Add("EpisodeId", null, Int("m_id"));
        Add("DocumentIncrementVersion", null, Int("m_causedByIncrementNumber"), Int("m_totalElements"));
        Add("DocumentIncrement", null, Inline("m_incrementVersions", "DocumentIncrementVersion", 0x50),
            new Fld("m_userName", 8, 0x60), Inline("m_greatest", "EpisodeId"), Int("m_totalEpisodes"), Int("m_totalElements"),
            new Fld("m_overwrite", 1));
        const string permutationPair = "std::pair< EpisodeId, int >";
        Add(permutationPair, null, Inline("first", "EpisodeId"), Int("second"));
        Add("DocumentIncrementTable", null, Inline("m_increments", "DocumentIncrement", 0x50),
            Inline("m_localIncrements", "DocumentIncrement", 0x50), Inline("m_permutation", permutationPair, 0x50));
        var tags = Tags(2022);
        for (int id = 12 + tag.Count; id < tags.ContentKey; id++)
            Add("Filler" + id, null);
        foreach (string name in new[] { "ContentKey", "ContentMarker", "SegmentMarker", "SegmentCheckback", "SignatureMarker" })
            Add(name, null);
        byte[] bytes = writer.Build();
        return new(bytes, TfSchemaReader.Parse(bytes), tag);
    }

    // An object archive written as the walker reads it: the root's fields, then every owned object in the order it was first
    // owned. An owned object's handle is 3 plus its position in that order, as in a saved geometry archive.
    private sealed class ArchiveNode(string className)
    {
        internal string ClassName => className;
        internal Action<ArchiveWriter> Fields { get; set; } = _ => { };
    }

    private sealed class ArchiveWriter
    {
        private readonly MemoryStream _stream = new();
        private readonly List<ArchiveNode> _queue = [];
        private readonly Dictionary<ArchiveNode, uint> _handles = new(ReferenceEqualityComparer.Instance);

        private ArchiveWriter() => W = new BinaryWriter(_stream);

        internal BinaryWriter W { get; }

        internal static byte[] Write(ArchiveNode root)
        {
            var archive = new ArchiveWriter();
            archive.W.Write(WallSchema.Tag[root.ClassName]);
            root.Fields(archive);
            for (int i = 0; i < archive._queue.Count; i++)
                archive._queue[i].Fields(archive);
            archive.W.Flush();
            return archive._stream.ToArray();
        }

        internal void Own(ArchiveNode? node)
        {
            if (node is null)
            {
                W.Write(0u);
                return;
            }
            uint handle = 3 + (uint)_queue.Count;
            _handles.Add(node, handle);
            _queue.Add(node);
            W.Write(handle);
            W.Write(WallSchema.Tag[node.ClassName]);
        }

        internal void OwnAll(IReadOnlyList<ArchiveNode> nodes)
        {
            W.Write(nodes.Count);
            foreach (var node in nodes)
                Own(node);
        }

        // A back reference names an object that is already owned.
        internal void Back(ArchiveNode? node) => W.Write(node is null ? 0u : _handles[node]);

        internal void Ids(IReadOnlyList<long> ids)
        {
            W.Write(ids.Count);
            foreach (long id in ids)
                W.Write((int)id);
        }

        internal void Reals(params double[] values)
        {
            foreach (double value in values)
                W.Write(value);
        }

        internal void Ints(params int[] values)
        {
            W.Write(values.Length);
            foreach (int value in values)
                W.Write(value);
        }

        internal void Element(long id, long level = -1, ArchiveNode? steps = null, ArchiveNode? parameters = null,
            int designOption = -1)
        {
            W.Write((int)id);
            W.Write(designOption);
            W.Write((int)level);
            W.Write(0);
            W.Write(0);
            W.Write(0);
            Own(steps);
            Own(parameters);
        }

        internal void GInfo(int tag = 0, int flags = 0, int command = 0)
        {
            W.Write(tag);
            W.Write(flags);
            W.Write(command);
        }
    }

    private readonly record struct Point(double X, double Y, double Z)
    {
        internal double Dot(Point origin, Point axis)
        {
            // Only the axis' own components contribute, so that no negative zero enters a stored coordinate.
            double sum = 0;
            if (axis.X != 0) sum += (X - origin.X) * axis.X;
            if (axis.Y != 0) sum += (Y - origin.Y) * axis.Y;
            if (axis.Z != 0) sum += (Z - origin.Z) * axis.Z;
            return sum;
        }
    }

    private static readonly Point Up = new(0, 0, 1), East = new(1, 0, 0);

    private sealed class PlanarFace(int tag, Point origin, Point xVec, Point yVec, Point[] corners)
    {
        internal int Tag => tag;
        internal Point Origin => origin;
        internal Point XVec => xVec;
        internal Point YVec => yVec;
        internal ArchiveNode Node { get; } = new("Face");
        internal ArchiveNode Plane { get; } = new("Plane");
        internal ArchiveNode Loop { get; } = new("EdgeLoop");
        internal List<SolidEdge> Cycle { get; } = [];
        internal (double U, double V) Uv(Point point) => (point.Dot(origin, xVec), point.Dot(origin, yVec));
        internal double[] Envelope()
        {
            var uv = corners.Select(Uv).ToArray();
            return [uv.Min(p => p.U), uv.Min(p => p.V), uv.Max(p => p.U), uv.Max(p => p.V)];
        }
    }

    private sealed class SolidEdge(int tag, Point start, Point end, PlanarFace first, PlanarFace? second)
    {
        internal int Tag => tag;
        internal ArchiveNode Node { get; } = new("Edge");
        internal PlanarFace?[] Faces { get; } = [first, second];
        internal ArchiveNode?[] Previous { get; } = new ArchiveNode?[2];
        internal ArchiveNode?[] Next { get; } = new ArchiveNode?[2];
        internal Point Start => start;
        internal Point End => end;
    }

    private static void Link(PlanarFace face, params SolidEdge[] cycle)
    {
        face.Cycle.AddRange(cycle);
        for (int i = 0; i < cycle.Length; i++)
        {
            int side = cycle[i].Faces[0] == face ? 0 : 1;
            cycle[i].Previous[side] = i == 0 ? face.Loop : cycle[i - 1].Node;
            cycle[i].Next[side] = i == cycle.Length - 1 ? face.Loop : cycle[i + 1].Node;
        }
    }

    // A vertical face that runs the wall length (along x) or the wall width (along y) from its base corner.
    private static PlanarFace VerticalFace(int tag, Point origin, Point direction, double height)
    {
        double run = direction.X != 0 ? WallLength : 2 * WallHalfWidth;
        var end = origin with { X = origin.X + direction.X * run, Y = origin.Y + direction.Y * run };
        return new(tag, origin, direction, Up, [origin, end, end with { Z = origin.Z + height }, origin with { Z = origin.Z + height }]);
    }

    private sealed record WallSolid(PlanarFace[] Faces, SolidEdge[] Edges, PlanarFace[] Auxiliary, SolidEdge[][] AuxiliaryEdges);

    private static WallSolid BuildWallSolid(WallFixture fixture)
    {
        double b = fixture.Base, t = fixture.Base + fixture.Height, h = fixture.Height;
        const double l = WallLength, w = WallHalfWidth;
        Point[] bottom = [new(0, -w, b), new(l, -w, b), new(l, w, b), new(0, w, b)];
        Point[] top = bottom.Select(p => p with { Z = t }).ToArray();
        var faces = new PlanarFace[]
        {
            new(10, bottom[0], East, new(0, 1, 0), bottom),
            new(11, top[0], East, new(0, 1, 0), top),
            VerticalFace(12, bottom[0], East, h),
            VerticalFace(13, bottom[2], new(-1, 0, 0), h),
            VerticalFace(14, bottom[3], new(0, -1, 0), h),
            VerticalFace(15, bottom[1], new(0, 1, 0), h),
        };
        var (lower, upper, front, back, left, right) = (faces[0], faces[1], faces[2], faces[3], faces[4], faces[5]);
        var edges = new SolidEdge[]
        {
            new(20, bottom[0], bottom[1], lower, front), new(21, bottom[1], bottom[2], lower, right),
            new(22, bottom[2], bottom[3], lower, back), new(23, bottom[3], bottom[0], lower, left),
            new(24, top[0], top[1], upper, front), new(25, top[1], top[2], upper, right),
            new(26, top[2], top[3], upper, back), new(27, top[3], top[0], upper, left),
            new(28, bottom[1], top[1], front, right), new(29, bottom[2], top[2], right, back),
            new(30, bottom[3], top[3], back, left), new(31, bottom[0], top[0], left, front),
        };
        Link(lower, edges[0], edges[1], edges[2], edges[3]);
        Link(upper, edges[4], edges[5], edges[6], edges[7]);
        Link(front, edges[0], edges[8], edges[4], edges[11]);
        Link(right, edges[1], edges[9], edges[5], edges[8]);
        Link(back, edges[2], edges[10], edges[6], edges[9]);
        Link(left, edges[3], edges[11], edges[7], edges[10]);

        var auxiliary = new PlanarFace[4];
        var auxiliaryEdges = new SolidEdge[4][];
        double[] offsets = [-w, w, 0, w / 2];
        for (int i = 0; i < 4; i++)
        {
            Point[] corners = [new(0, offsets[i], b), new(l, offsets[i], b), new(l, offsets[i], t), new(0, offsets[i], t)];
            var face = auxiliary[i] = VerticalFace(40 + i, corners[0], East, h);
            var ring = auxiliaryEdges[i] = Enumerable.Range(0, 4)
                .Select(k => new SolidEdge(50 + 4 * i + k, corners[k], corners[(k + 1) % 4], face, null)).ToArray();
            Link(face, ring);
        }
        return new(faces, edges, auxiliary, auxiliaryEdges);
    }

    private static byte[] FaceTopology(WallSolid solid) => Pack(w =>
    {
        w.Write(solid.Faces.Length);
        foreach (var face in solid.Faces.OrderBy(f => f.Tag))
        {
            w.Write(face.Tag);
            w.Write(1 + face.Cycle.Count);
            w.Write(face.Cycle.Count);
            foreach (var edge in face.Cycle)
                w.Write(edge.Faces[0] == face ? edge.Tag + 1 : -(edge.Tag + 1));
        }
    });

    private static byte[] WallGeometryBody(WallFixture fixture)
    {
        var solid = BuildWallSolid(fixture);
        double b = fixture.Base, t = fixture.Base + fixture.Height;
        const double l = WallLength, w = WallHalfWidth;
        var root = new ArchiveNode("GElement");
        var physical = new ArchiveNode("Geometry");
        var groups = Enumerable.Range(0, 4).Select(_ => new ArchiveNode("GGroup")).ToArray();
        var auxiliarySolids = Enumerable.Range(0, 4).Select(_ => new ArchiveNode("Geometry")).ToArray();

        root.Fields = a =>
        {
            a.GInfo(WallId);
            a.OwnAll([.. groups, physical]);
            a.Reals(0, -w, b, l, w, t);
            a.Reals(0, -w, b, l, w, t);
        };
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            groups[i].Fields = a =>
            {
                a.GInfo();
                a.OwnAll([auxiliarySolids[index]]);
            };
            var face = solid.Auxiliary[i];
            auxiliarySolids[i].Fields = a => WriteSolid(a, [face], solid.AuxiliaryEdges[index],
                (face.Origin.X, face.Origin.X + l), (face.Origin.Y, face.Origin.Y), (b, t));
        }
        physical.Fields = a => WriteSolid(a, solid.Faces, solid.Edges, (0, l), (-w, w), (b, t));
        foreach (var face in solid.Faces.Concat(solid.Auxiliary))
        {
            face.Node.Fields = a =>
            {
                a.GInfo(face.Tag);
                a.Own(face.Loop);
                a.W.Write(0);
                a.Own(null);
                a.Own(face.Plane);
            };
            face.Plane.Fields = a =>
            {
                a.Reals(face.Envelope());
                a.Reals(face.Origin.X, face.Origin.Y, face.Origin.Z, face.XVec.X, face.XVec.Y, face.XVec.Z,
                    face.YVec.X, face.YVec.Y, face.YVec.Z);
            };
            face.Loop.Fields = a =>
            {
                a.Reals(face.Envelope());
                a.Back(face.Node);
                a.W.Write(0);
                a.Back(face.Cycle[0].Node);
                a.Back(face.Cycle[^1].Node);
                a.Own(null);
            };
        }
        foreach (var edge in solid.Edges.Concat(solid.AuxiliaryEdges.SelectMany(ring => ring)))
            edge.Node.Fields = a =>
            {
                a.GInfo(edge.Tag);
                a.Back(edge.Faces[0]!.Node);
                a.Back(edge.Faces[1]?.Node);
                a.Back(edge.Previous[0]);
                a.Back(edge.Previous[1]);
                a.Back(edge.Next[0]);
                a.Back(edge.Next[1]);
                foreach (var point in new[] { edge.Start, edge.End })
                    foreach (var face in edge.Faces)
                    {
                        var (u, v) = face?.Uv(point) ?? (0d, 0d);
                        a.Reals(u, v);
                    }
                a.W.Write(0);
            };
        return ArchiveWriter.Write(root);

        static void WriteSolid(ArchiveWriter a, PlanarFace[] faces, SolidEdge[] edges,
            (double, double) x, (double, double) y, (double, double) z)
        {
            uint? command = WallHeightWriter.EncodeGeometryControl(x, y, z);
            a.GInfo(0, command.HasValue ? 0x4000 : 0, unchecked((int)command.GetValueOrDefault()));
            a.OwnAll(faces.Select(f => f.Node).ToArray());
            a.OwnAll(edges.Select(e => e.Node).ToArray());
            a.W.Write(0);
        }
    }

    private static byte[] WallBody(long id, WallFixture fixture)
    {
        double b = fixture.Base, h = fixture.Height;
        const double l = WallLength, w = WallHalfWidth;
        byte[] topology = FaceTopology(BuildWallSolid(fixture));
        var root = new ArchiveNode("SWall");
        var steps = new ArchiveNode("GeomStepList");
        var parameters = new ArchiveNode("ParamValueSetDouble");
        var driver = new ArchiveNode("VWallDriver");
        var line = new ArchiveNode("GLine");
        var referenceFaces = new[] { -w, w, 0, w / 2 }.Select(offset => (Face: new ArchiveNode("Face"), Plane: new ArchiveNode("Plane"),
            Offset: offset)).ToArray();
        var topologies = new[] { new ArchiveNode("GeometryTopology"), new ArchiveNode("GeometryTopology") };
        var baseStep = new ArchiveNode("BaseWallGStep");
        var openingStep = fixture.Opening && fixture.OpeningCut ? new ArchiveNode("WallRectOpeningGStep") : null;
        var extension = new ArchiveNode("VerticalExtensionOfLayersGStep");
        var referencePlanes = new ArchiveNode("WallRefPlanesGStep");
        var join = new ArchiveNode("WallJoinTweakGStep");
        var split = new ArchiveNode("VCWSplitFaceGStep");

        root.Fields = a =>
        {
            a.Element(id, WallLevelId, steps, parameters, fixture.DesignOption);
            a.W.Write(fixture.RoomBounding);
            a.W.Write(0);
            a.W.Write(WallTypeId);
            a.W.Write(fixture.LevelTop ? WallLevelId : -1);
            a.Ints();
            a.W.Write(fixture.Structural ? 1 : 0);
            a.OwnAll(referenceFaces.Select(r => r.Face).ToArray());
            a.W.Write(0);
            a.Own(driver);
            a.OwnAll(topologies);
            a.Own(fixture.Grouped ? new ArchiveNode("GroupMembership") { Fields = g => g.W.Write(0) } : null);
        };
        steps.Fields = a =>
        {
            a.OwnAll(openingStep is null ? new[] { baseStep } : new[] { baseStep, openingStep });
            a.OwnAll([extension]);
            a.OwnAll([]);
            a.OwnAll([]);
            a.OwnAll([referencePlanes]);
            a.OwnAll([join, split]);
        };
        parameters.Fields = a =>
        {
            (int Id, double Value)[] rows =
            [
                ((int)BuiltInParameter.WALL_BASE_OFFSET, b), ((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, h),
                (-1001101, h), (-1001111, b),
            ];
            a.W.Write(rows.Length);
            foreach (var (parameter, value) in rows)
            {
                a.W.Write(parameter);
                a.W.Write(value);
            }
        };
        foreach (var (face, plane, offset) in referenceFaces)
        {
            face.Fields = a =>
            {
                a.GInfo();
                a.Own(null);
                a.W.Write(0);
                a.Own(null);
                a.Own(plane);
            };
            plane.Fields = a => a.Reals(0, 0, l, h, 0, offset, b, 1, 0, 0, 0, 0, 1);
        }
        driver.Fields = a =>
        {
            a.Own(line);
            a.Ints();
            a.Ints();
            a.Ints();
            int disabled = fixture.JoinsEnabled ? 0 : 1;
            a.W.Write(disabled);
            a.W.Write(disabled);
            a.Ints();
        };
        line.Fields = a => a.Reals(0, 0, 0, 1, 0, 0);
        foreach (var node in topologies)
            node.Fields = a =>
            {
                a.GInfo();
                a.W.Write(0);
                a.W.Write(0);
                a.W.Write(0);
                a.W.Write(1);
                a.W.Write(topology);
                a.W.Write(0);
                a.W.Write(0);
            };
        foreach (var (node, generator) in new[] { (baseStep, 1), (extension, 2), (referencePlanes, 3), (split, 5) })
            node.Fields = a => a.W.Write(generator);
        join.Fields = a =>
        {
            a.W.Write(4);
            a.Ints();
            a.Ints();
            a.Ints();
        };
        if (openingStep is not null)
            openingStep.Fields = a =>
            {
                a.W.Write(6);
                a.W.Write(WallOpeningId);
                a.W.Write(0);
                a.W.Write(0);
                a.W.Write(0);
                a.W.Write(-1);
                a.W.Write(-1);
                a.W.Write(1);
                a.W.Write(-1);
                a.W.Write(-1);
                a.W.Write(OpeningGeneratorId);
                foreach (int face in new[] { 90, 91, 92, 93 })
                    a.W.Write(face);
            };
        return ArchiveWriter.Write(root);
    }

    private const int OpeningGeneratorId = 77;

    private static byte[] WallHeaderBody(WallFixture fixture) =>
        HeaderBody(BuiltInCategory.OST_Walls, "SWall", [WallLevelId],
            [0, -WallHalfWidth, fixture.Base, WallLength, WallHalfWidth, fixture.Base + fixture.Height]);

    private static byte[] HeaderBody(BuiltInCategory category, string elementClass, long[] parents, double[]? outline = null)
    {
        var root = new ArchiveNode("ElementHeader");
        var box = outline is null ? null : new ArchiveNode("Outline");
        var links = new ArchiveNode("ElementParents");
        root.Fields = a =>
        {
            a.W.Write((int)category);
            a.W.Write(-1);
            a.W.Write(WallSchema.Tag[elementClass]);
            a.Own(box);
            a.Own(links);
        };
        if (box is not null)
            box.Fields = a => a.Reals(outline!);
        links.Fields = a =>
        {
            a.Ids(parents);
            a.W.Write(0);
            a.Ids([]);
        };
        return ArchiveWriter.Write(root);
    }

    private static byte[] PlainElementBody(string elementClass, long id)
    {
        var root = new ArchiveNode(elementClass) { Fields = a => a.Element(id) };
        return ArchiveWriter.Write(root);
    }

    private static byte[] PlanTopologiesBody(int count)
    {
        var set = new ArchiveNode("PlanTopologies") { Fields = a => a.Ints(new int[count]) };
        var root = new ArchiveNode("AreaPlanTopologiesInterface")
        {
            Fields = a =>
            {
                a.Element(WallTopologiesId);
                a.Own(set);
            },
        };
        return ArchiveWriter.Write(root);
    }

    private static byte[] LevelBody()
    {
        var root = new ArchiveNode("Level");
        var face = new ArchiveNode("Face");
        var facePlane = new ArchiveNode("Plane");
        var surface = new ArchiveNode("Plane");
        root.Fields = a =>
        {
            a.Element(WallLevelId);
            a.Own(face);
            a.Own(surface);
            a.W.Write(-1);
        };
        face.Fields = a =>
        {
            a.GInfo();
            a.Own(null);
            a.W.Write(0);
            a.Own(null);
            a.Own(facePlane);
        };
        facePlane.Fields = surface.Fields = a => a.Reals(0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0);
        return ArchiveWriter.Write(root);
    }

    // A rectangular opening from 6 to 9 ft along the wall and from 2 to 5 ft above its base level.
    private static byte[] OpeningBody()
    {
        var root = new ArchiveNode("SWallRectOpening");
        var steps = new ArchiveNode("GeomStepList");
        var step = new ArchiveNode("SWallRectOpeningGStep");
        var rectangle = new ArchiveNode("RectOpeningData");
        root.Fields = a =>
        {
            a.Element(WallOpeningId, WallLevelId, steps);
            a.W.Write(WallId);
            a.W.Write(1);
            a.Own(rectangle);
        };
        steps.Fields = a =>
        {
            a.OwnAll([step]);
            for (int i = 0; i < 5; i++)
                a.OwnAll([]);
        };
        step.Fields = a => a.W.Write(OpeningGeneratorId);
        rectangle.Fields = a =>
        {
            a.Reals(6, 2, 0, 9, 5, 0);
            a.Reals(6, -WallHalfWidth, 2, 9, -WallHalfWidth, 5);
            a.W.Write(0);
        };
        return ArchiveWriter.Write(root);
    }

    private static byte[] WarningBody()
    {
        var root = new ArchiveNode("PostedWarningElem");
        var failure = new ArchiveNode("WallRectOpeningWarning");
        root.Fields = a =>
        {
            a.Element(WallOpeningWarningId);
            a.Own(failure);
        };
        failure.Fields = a => a.Ids([WallOpeningId]);
        return ArchiveWriter.Write(root);
    }
}
