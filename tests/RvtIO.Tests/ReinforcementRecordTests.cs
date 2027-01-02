using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;
using Capture = RvtIO.Parsing.WideBlockWalker.Capture;
using Kind = RvtIO.Parsing.WideBlockWalker.CaptureKind;

namespace RvtIO.Tests;

/// <summary>What the pass over a file collects for a scene from the records of systems, members, fabric and numbering.</summary>
public class ReinforcementRecordTests
{
    private const int Identifier = 1, ElementId = 2, ElemRec = 3, Header = 4, History = 5, HistoryEntry = 6, PartitionCell = 7, SystemBase = 8,
        System = 9, MemberKey = 10, Member = 11, Numbering = 12, Part = 13, PartNumber = 14, SchemaNumber = 15, HeldElement = 16, Area = 17,
        Sheet = 18, SheetType = 19, ElementBase = 20, Layer = 21, InstanceBase = 22, Instance = 23, Step = 24, Symbol = 25, BarType = 26,
        HookType = 27, Shape = 28, Rounding = 29, InputMember = 30, Connection = 31, First = 32, Container = 41, Floor = 42,
        SketchBase = 43, VarSketch = 44, LineRef = 45, CurveElem = 46, CurveDriver = 47, Curve = 48, Line = 49, Slope = 50,
        ContainerItem = 51, ContainerType = 52;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) => new(name, type, mods, 0, null, reference, null, null);

    private static SchemaField Fixed(string name, int count) => new(name, 7, 0x10, 0, count, null, null, null);

    private static SchemaField Id(string name) => Field(name, 14, 0, ElementId);

    private static FileSchema Schema(bool hasMemberList = true) => new(new SchemaDocument
    {
        Classes =
        [
            new(Identifier, "Identifier", 0, 1, [Field("m_id64", 11)], []),
            new(ElementId, "ElementId", 0, 1, [Field("m_id", 14, 0, Identifier)], []),
            new(ElemRec, "ElemRec", 0, 1, [Id("m_id")], []),
            new(Header, "ElementHeader", 0, 1, [Field("m_regenHistory", 14, 0, History), Id("m_categroryId")], []),
            new(History, "ElementRegenHistory", 0, 1, [Field("m_historyMap", 14, 0x50, HistoryEntry)], []),
            new(HistoryEntry, "RegenEntry", 0, 1, [Field("m_value", 4)], []),
            new(ElementBase, "Element", 0, 1, [Id("m_createdPhaseId"), Id("m_demolishedPhaseId")], []),
            new(PartitionCell, "NumberingPartitionDataCell", 0, 1, [Field("m_numberingPartition", 8, 0x60)], []),
            new(SystemBase, "RebarSystemBase", ElementBase, 1, [Field("m_cell", 14, 1), Id("m_hostId")], []),
            new(System, "RebarSystem", SystemBase, 1, [Field("m_step", 14, 1), Field("m_layer", 14, 0, Layer)], []),
            new(MemberKey, "HeldRebarInstanceKey", 0, 1, [Field("m_index", 4), Field("m_layer", 4)], []),
            new(Part, "SubelementId", 0, 1, [Id("m_elementId"), Field("m_subelementKeyValue", 4)], []),
            new(PartNumber, "std::pair< SubelementId, int >", 0, 0, [Field("first", 14, 0, Part), Field("second", 4)], []),
            new(SchemaNumber, "std::pair< ElementId, std::pair< SubelementId, int > >", 0, 0, [Id("first"), Field("second", 14, 0, PartNumber)], []),
            new(Member, "RebarInSystem", ElementBase, 1, [Field("m_key", 14, 0, MemberKey), Id("m_systemId"), Field("m_number", 14, 0, SchemaNumber)], []),
            new(Numbering, "NumberingSchema", ElementBase, 1, [Field("m_minimumNumberOfDigits", 4), Id("m_numberingParameterId")], []),
            new(HeldElement, "HeldElement", 0, 1, [Id("m_elemId"), Field("m_elemDeleted", 1)], []),
            new(Area, "FabricArea", ElementBase, 1, [Field("m_held", 14, 0x50, HeldElement), Id("m_hostId"), Id("m_fabricSheetTypeId"), Field("m_lapSplicePosition", 4),
                Field("m_majorLapSpliceLength", 7), Field("m_minorLapSpliceLength", 7), Field("m_coverOffset", 7)], []),
            new(Sheet, "FabricSheet", ElementBase, 1, [Id("m_sheetTypeId")], []),
            new(SheetType, "FabricSheetType", ElementBase, 1, [Field("m_overallLength", 7), Field("m_userEnteredSheetMass", 7), Field("m_isSheetMassCalculated", 1),
                Field("m_majorNumberOfWires", 4), Id("m_sheetMaterial")], []),
            new(Layer, "RebarSystemLayer", 0, 1, [Id("m_barType"), Field("m_uncutCurves", 14, 81), Field("m_uncutRebarInstances", 14, 81)], []),
            new(InstanceBase, "RebarInstBase", 0, 1, [Field("m_layoutRule", 4), Id("m_shapeId"), Id("m_hookTypeId0")], []),
            new(Instance, "RebarInstance", InstanceBase, 1, [], []),
            new(Step, "RebarSystemGStep", 0, 1, [Field("m_first", 14, 0, MemberKey), Field("m_second", 14, 0, MemberKey)], []),
            new(Symbol, "SymbolInfo", 0, 1, [Field("m_name", 8, 0x60)], []),
            new(BarType, "RebarBarType", ElementBase, 1, [Field("m_info", 14, 1), Field("m_rounding", 14, 1), Field("m_barNominalDiameter", 7),
                Field("m_barModelDiameter", 7)], []),
            new(HookType, "RebarHookType", ElementBase, 1, [Field("m_info", 14, 1)], []),
            new(Shape, "RebarShape", ElementBase, 1, [Field("m_info", 14, 1), Field("m_style", 4), Field("m_stirrupTieAttachment", 4)], []),
            new(Rounding, "RebarRoundingDataItem", 0, 1, [Field("m_totalLengthRounding", 7)], []),
            new(InputMember, "InputMemberId", 0, 1, [Id("m_elementId"), Field("m_subelementKey", 4)], []),
            new(Connection, "StructuralConnectionHandler", ElementBase, 1, hasMemberList ? [Field("m_inputMemberIds", 14, 0x50, InputMember)] : [], []),
            new(40, "FabricWireType", ElementBase, 1, [Field("m_wireDiameter", 7)], []),
            new(Container, "RebarContainer", ElementBase, 1, [Id("m_rebarContainerTypeId"), Id("m_hostId"), Field("m_item", 14, 2)], []),
            new(ContainerItem, "RebarContainerItem", 0, 1, [Field("m_value", 7)], []),
            new(ContainerType, "RebarContainerType", ElementBase, 1, [Field("m_info", 14, 1)], []),
            new(Floor, "Floor", ElementBase, 1, [], []),
            new(SketchBase, "SketchBase", ElementBase, 1, [Id("m_userId")], []),
            new(VarSketch, "VarSketch", SketchBase, 1, [Field("m_lines", 14, 0x50, LineRef)], []),
            new(LineRef, "ElementIdPlusIndex", 0, 1, [Id("m_elementId")], []),
            new(CurveElem, "CurveElem", ElementBase, 1, [Field("m_pCurveDriver", 14, 2), Field("m_slope", 14, 0, Slope)], []),
            new(CurveDriver, "CurveDriver", 0, 1, [Field("m_pCrv", 14, 2), Field("m_pOther", 14, 2)], []),
            new(Curve, "GCurve", 0, 1, [Fixed("m_endParams", 2)], []),
            new(Line, "GLine", Curve, 1, [Fixed("m_origin", 3), Fixed("m_dirVec", 3)], []),
            new(Slope, "SlopeOffsetCurveData", 0, 1, [Field("m_definingCurve", 1), Field("m_angle", 7)], []),
            .. new[] { "Rebar", "ReinforcementSettings", "JoistSystem", "JoistSystemAttr" }
                .Select((name, index) => new SchemaClass(First + index, name, 0, 1, [], [])),
        ],
    });

    private static byte[] Block(int classId, Action<BinaryWriter> body)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((ushort)classId);
        body(w);
        return stream.ToArray();
    }

    // A header record [id][size][payload][size] and a block [id][4][size][payload][size].
    private static ReinforcementData Read(bool scene, params byte[][] blocks) => Read(scene, false, blocks);

    private static ReinforcementData Read(bool scene, bool sceneBars, byte[][] blocks)
        => ReadPartition(Schema(), scene, sceneBars, blocks);

    private static ReinforcementData ReadPartition(FileSchema schema, bool scene, bool sceneBars, byte[][] blocks, int skipHeader = 0,
        bool connections = false, bool framed = true, bool useFrames = false)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        var items = new List<PartitionFraming.ProjectItem>();
        for (int i = 0; i < blocks.Length; i++)
        {
            if (i + 1 != skipHeader)
            {
                items.Add(new(101, (ulong)i + 1, stream.Position, 24));
                w.Write((long)i + 1); w.Write(8); w.Write((ushort)Header); w.Write(new byte[6]); w.Write(8);
            }
            items.Add(new(102, (ulong)i + 1, stream.Position, 20 + blocks[i].Length));
            w.Write((long)i + 1); w.Write(4); w.Write(blocks[i].Length); w.Write(blocks[i]); w.Write(blocks[i].Length);
        }
        byte[][] chunks = [stream.ToArray()];
        return RebarReader.Read([chunks], schema, Enumerable.Range(1, blocks.Length).Select(id => (uint)id).ToHashSet(),
            framed: (connections && framed || useFrames) ? [new(chunks, items, 8)] : null,
            readSceneTables: scene, readSceneBars: sceneBars, readConnections: connections);
    }

    private const int Host = 70, Phase = 71;

    private static byte[] Element(int classId, Action<BinaryWriter> body) => Block(classId, w => { w.Write((long)Phase); w.Write(-1L); body(w); });

    private static byte[][] SystemWithMember(int part) =>
    [
        Element(System, w =>
        {
            w.Write(1u); w.Write((ushort)PartitionCell); w.Write((long)Host); w.Write(0u); w.Write(-1L); w.Write(0u); w.Write(0u);
            w.Write(2); w.Write(Encoding.Unicode.GetBytes("W1"));
        }),
        Element(Member, w => { w.Write(0); w.Write(0); w.Write(1L); w.Write(3L); w.Write(2L); w.Write(part); w.Write(7); }),
        Element(Numbering, w => { w.Write(3); w.Write((long)(int)BuiltInParameter.REBAR_NUMBER); }),
    ];

    [Fact]
    public void AMemberHasItsNumberAndTheHostAndPartitionOfItsSystem()
    {
        var stored = Read(true, SystemWithMember(part: -1)).StoredValues;
        StoredRebarValue[] system =
        [
            new((int)BuiltInParameter.HOST_ID_PARAM, StorageType.ElementId, Host), new((int)BuiltInParameter.NUMBER_PARTITION_PARAM, StorageType.String, "W1"),
        ];
        Assert.Equal(system, stored[1]);
        Assert.Equal([new StoredRebarValue((int)BuiltInParameter.REBAR_NUMBER, StorageType.String, "007"), .. system], stored[2]);
    }

    [Fact]
    public void AStructuralConnectionNamesTheMembersItJoins()
    {
        var joined = Element(Connection, w => { w.Write(2); w.Write(8L); w.Write(-1); w.Write(9L); w.Write(-1); });

        Assert.Equal([8, 9], ReadPartition(Schema(), false, false, [joined], connections: true).ConnectedMembers!.Order());
        Assert.Null(Read(false, joined).ConnectedMembers);
        // a connection that cannot be read leaves the joined members unknown
        Assert.Null(ReadPartition(Schema(), true, false, [joined, Element(Connection, w => w.Write(2))], connections: true).ConnectedMembers);
    }

    [Fact]
    public void ConnectionCensusDistinguishesMissingEvidenceFromAnExplicitlyEmptyList()
    {
        var empty = Element(Connection, w => w.Write(0));
        var joined = Element(Connection, w => { w.Write(1); w.Write(8L); w.Write(-1); });
        Assert.Empty(ReadPartition(Schema(), true, false, [empty], connections: true).ConnectedMembers!);
        Assert.Null(ReadPartition(Schema(), true, false, [empty], connections: true, framed: false).ConnectedMembers);
        Assert.Null(ReadPartition(Schema(), true, false, [empty, joined], skipHeader: 2, connections: true).ConnectedMembers);
        Assert.Null(ReadPartition(Schema(hasMemberList: false), true, false, [Element(Connection, _ => { })], connections: true).ConnectedMembers);
    }

    [Fact]
    public void TheNumberOfAPartIsNotTheElements() =>
        Assert.DoesNotContain(Read(true, SystemWithMember(part: 0)).StoredValues[2], value => value.ParameterId == (int)BuiltInParameter.REBAR_NUMBER);

    private static void Name(BinaryWriter w, string name)
    {
        w.Write(name.Length);
        w.Write(Encoding.Unicode.GetBytes(name));
    }

    /// <summary>A system (1) whose layer has one instance and its step two held ones, a member (2), its bar type (3), shape (4) and hook type (5).</summary>
    private static byte[][] CutSystem(bool rounding = false) =>
    [
        Element(System, w =>
        {
            w.Write(0u); w.Write((long)Host); w.Write(1u); w.Write((ushort)Step);
            w.Write(3L); w.Write(0u); w.Write(1u); w.Write(1u); w.Write((ushort)Instance);
            foreach (int key in new[] { 0, 0, 1, 0 }) w.Write(key);
            w.Write(3); w.Write(4L); w.Write(5L);
        }),
        Element(Member, w => { w.Write(0); w.Write(0); w.Write(1L); w.Write(-1L); w.Write(-1L); w.Write(-1); w.Write(0); }),
        Element(BarType, w =>
        {
            w.Write(1u); w.Write((ushort)Symbol);
            if (rounding) { w.Write(1u); w.Write((ushort)Rounding); } else w.Write(0u);
            w.Write(0.03); w.Write(0.04); Name(w, "d10");
            if (rounding) w.Write(0.1);
        }),
        Element(Shape, w => { w.Write(1u); w.Write((ushort)Symbol); w.Write(1); w.Write(2); Name(w, "S1"); }),
        Element(HookType, w => { w.Write(1u); w.Write((ushort)Symbol); Name(w, "H90"); }),
    ];

    [Fact]
    public void TheBarsOfALayerItsHostCutGoToTheSceneAlone()
    {
        var without = Read(true, false, CutSystem());
        var data = Read(true, true, CutSystem());
        Assert.Null(without.Scene.GetValueOrDefault(2u)?.Bars);
        // the held instances hold no bars, so the scene has the member without them
        var scene = data.Scene[2].Bars!;
        Assert.Equal((3, 1, 0, "d10"), (scene.BarTypeId, scene.SystemId, scene.Bars.Count, scene.BarTypeName));
        Assert.Null(scene.SetValues);
        foreach (var exported in new[] { without.Bars, data.Bars })
        {
            Assert.Equal([2u], exported.Keys);
            Assert.Equal(3, exported[2].SetValues!.LayoutRule);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABarHasTheNamesOfItsShapeAndHookAndTheRoundingOfItsType(bool rounding)
    {
        var set = Read(true, CutSystem(rounding)).Bars[2].SetValues!;
        Assert.Equal(("S1", 1, 2), (set.ShapeName, set.ShapeStyle, set.StirrupAttachment));
        Assert.Equal(("H90", null), (set.HookName0, set.HookName1));
        Assert.Equal(rounding, set.OwnRounding);
    }

    // A container has no item here and its host no record: its stored type is read all the same.
    [Theory]
    [InlineData(true, 72L, 72)]
    [InlineData(true, -1L, null)]
    [InlineData(false, 72L, null)]
    public void AContainerKeepsItsStoredTypeWithoutAHostFrameOrItems(bool scene, long type, int? listed)
    {
        var data = Read(scene, Element(Container, w => { w.Write(type); w.Write((long)Host); w.Write(0u); }));
        Assert.Equal(listed, data.Scene.GetValueOrDefault(1u)?.ContainerTypeId);
        Assert.Empty(data.Bars);
    }

    [Theory]
    [InlineData(false, "Set")]
    [InlineData(true, "Set")]
    [InlineData(null, "")]
    public void AContainerRetainsItsTypeWhenOnlyItsQueuedItemIsUnread(bool? cutItem, string name)
    {
        var schema = Schema();
        var container = Element(Container, w =>
        {
            w.Write(2L);
            if (cutItem is not bool cut) return; // its root is incomplete
            w.Write((long)Host);
            w.Write(uint.MaxValue); w.Write((ushort)ContainerItem);
            if (!cut) w.Write(1.0);
        });
        var type = Element(ContainerType, w => { w.Write(1u); w.Write((ushort)Symbol); Name(w, "Set"); });
        var walk = new WideBlockWalker(schema.Document, RebarReader.Key, []).Run(container, 0, container.Length, Container);
        Assert.Equal(cutItem.HasValue, walk.RootRead);
        Assert.Equal(cutItem == false, walk.Exact);
        var data = ReadPartition(schema, true, true, [container, type], useFrames: true);
        Assert.Empty(data.Bars);
        var element = new Element { Id = 1, NativeRootClassName = "RebarContainer", CategoryId = (int)BuiltInCategory.OST_Rebar,
            SceneReinforcement = data.Scene.GetValueOrDefault(1u) };
        var symbol = new Element { Id = 2, NativeRootClassName = "RebarContainerType", NativeIsSymbol = true, Name = "Set" };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [element, symbol], RebarStoredValues = data.StoredValues });
        var options = new RvtSceneOptions { ModelKey = "m", IncludeReinforcementMeshes = true };
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(RvtSceneReader.Read(document, options).Document));
        Assert.Equal(name, Assert.Single(scene.Elements).TypeName);
        Assert.Empty(scene.Instances);
    }

    [Theory]
    [InlineData(6L, 1d, false, 20d, "6096 mm")]
    [InlineData(7L, 1d, true, null, "6096 mm")] // an unresolved positive reference
    [InlineData(-1L, 1d, true, null, "6096 mm")]
    [InlineData(0L, 1d, true, null, "6096 mm")]
    [InlineData(2147483648L, 1d, true, null, "6096 mm")]
    [InlineData(6L, 0d, false, null, null)]
    [InlineData(6L, double.NaN, false, null, null)]
    public void ASketchedFloorRequiresEveryListedLine(long last, double closingDirection, bool fallback, double? perimeter, string? displayed)
    {
        // a line of the boundary whose driver holds its curve and another line of 8
        byte[] Boundary(double length, double x, double y, double dx, double dy) => Element(CurveElem, w =>
        {
            w.Write(uint.MaxValue); w.Write((ushort)CurveDriver);
            w.Write(false); w.Write(0.0);
            w.Write(uint.MaxValue); w.Write((ushort)Line);
            w.Write(uint.MaxValue); w.Write((ushort)Line);
            foreach (double value in (double[])[0, length, x, y, 0, dx, dy, 0, 0, 8, 0, 0, 0, 0, 1, 0]) w.Write(value);
        });
        var data = ReadPartition(Schema(), true, false,
        [
            Element(Floor, _ => { }),
            Element(VarSketch, w => { w.Write(1L); w.Write(4); w.Write(3L); w.Write(4L); w.Write(5L); w.Write(last); }),
            Boundary(4, 0, 0, 1, 0), Boundary(6, 4, 0, 0, 1), Boundary(4, 4, 6, -1, 0), Boundary(6, 0, 6, 0, -closingDirection),
        ], useFrames: true);

        var stored = data.StoredValues.GetValueOrDefault(1u) ?? [];
        Assert.Equal(perimeter, (double?)stored.SingleOrDefault(value => value.ParameterId == (int)BuiltInParameter.HOST_PERIMETER_COMPUTED).Value);
        var floor = new Element { Id = 1, NativeRootClassName = "Floor", CategoryId = (int)BuiltInCategory.OST_Floors,
            SolidSizes = fallback ? new HostSolidSizes(null, Perimeter: 20) : null };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [floor], Metadata = new() { RevitVersion = "2022" },
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>> { [1] = stored } });
        var mesh = new TriangleMesh { Positions = [0, 0, 0, 4, 0, 0, 0, 6, 0, 4, 6, 0], Indices = [0, 1, 2, 2, 1, 3],
            Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1] };
        var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = floor.Id, Meshes = [mesh], Coverage = MeshCoverage.Complete }] };
        var scene = IOScene.SceneJson.Read(IOScene.SceneJson.Write(RvtSceneReader.Read(document, meshes, new() { ModelKey = "m" }).Document));
        var product = Assert.Single(scene.Elements);
        var instance = scene.PropertySets.SingleOrDefault(set => set.Key == "revit:instance" && product.PropertySetIds.Contains(set.Id));
        Assert.Equal(displayed, instance?.Properties.SingleOrDefault(property => property.Name == "Perimeter")?.Value.Text);
    }

    private static byte[] FabricArea(int host, double cover, params (long Sheet, bool Deleted)[] sheets) =>
        Element(Area, w =>
        {
            w.Write(sheets.Length);
            foreach (var (sheet, deleted) in sheets) { w.Write(sheet); w.Write(deleted); }
            w.Write((long)host); w.Write(3L);
            w.Write(1); w.Write(1.0); w.Write(2.0); w.Write(cover);
        });

    private static byte[][] FabricWithSheet(byte calculated = 0) =>
    [
        FabricArea(Host, 0.5, (2, false)),
        Element(Sheet, w => w.Write(3L)),
        Element(SheetType, w => { w.Write(20.0); w.Write(56.8); w.Write(calculated); w.Write(16); w.Write(-1L); }),
    ];

    [Fact]
    public void AFabricSheetHasItsTypeItsPhasesAndTheValuesAndHostOfItsArea()
    {
        var data = Read(true, FabricWithSheet());
        Assert.Equal(new SceneReinforcement(SheetTypeId: 3, FabricArea: new(3, 1, 1, 2, 0.5)), data.Scene[2]);
        Assert.Equal(
            [
                new((int)BuiltInParameter.PHASE_CREATED, StorageType.ElementId, Phase), new((int)BuiltInParameter.PHASE_DEMOLISHED, StorageType.ElementId, -1),
                new StoredRebarValue((int)BuiltInParameter.HOST_ID_PARAM, StorageType.ElementId, Host),
            ], data.StoredValues[2]);
        Assert.Equal(
            [
                new(RebarReader.OverallLength, StorageType.Double, 20.0), new(RebarReader.MajorWires, StorageType.Integer, 16),
                new((int)BuiltInParameter.MATERIAL_ID_PARAM, StorageType.ElementId, -1), new StoredRebarValue(RebarReader.SheetMass, StorageType.Double, 56.8),
            ], data.StoredValues[3]);
    }

    [Theory]
    [InlineData(0.02, true)]
    // the unset number of a double, and no diameter
    [InlineData(1e30, false)]
    [InlineData(0, false)]
    public void TheDiameterOfAWireTypeIsKeptForTheAreasOfItsSheetTypes(double diameter, bool kept)
    {
        var data = Read(true, Element(40, w => w.Write(diameter)));
        Assert.Equal(kept ? [new StoredRebarValue((int)BuiltInParameter.REBAR_BAR_DIAMETER, StorageType.Double, diameter)] : Array.Empty<StoredRebarValue>(),
            data.StoredValues.GetValueOrDefault(1u) ?? []);
    }

    [Fact]
    public void ACalculatedSheetMassIsNotTheEnteredOne() =>
        Assert.DoesNotContain(Read(true, FabricWithSheet(calculated: 1)).StoredValues[3], value => value.ParameterId == RebarReader.SheetMass);

    [Theory]
    [InlineData(-1, "RebarBarType", false)]
    [InlineData(-1, "FabricSheetType", false)]
    [InlineData(null, "RebarBarType", false)]
    [InlineData(null, "FabricSheetType", true)]
    [InlineData(99, "FabricSheetType", false)]
    [InlineData(3, "FabricSheetType", true)]
    [InlineData(3, "RebarBarType", false)]
    public void ASceneFabricSheetUsesOnlyItsStoredTypeOrAValidFallback(int? storedId, string targetClass, bool hasType)
    {
        var sheet = new Element { Id = 2, NativeRootClassName = "FabricSheet" };
        sheet.Parameters.Add(BipHelpers.MakeBipParam((int)BuiltInParameter.ELEM_TYPE_PARAM, "ELEM_TYPE_PARAM", StorageType.ElementId, 3));
        if (storedId is int id)
        {
            var data = Read(true, FabricWithSheet()[0], Element(Sheet, w => w.Write((long)id)), FabricWithSheet()[2]);
            sheet.SceneReinforcement = data.Scene.GetValueOrDefault(2u);
        }
        var type = new Element { Id = 3, NativeRootClassName = targetClass, Name = "Mesh type" };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [sheet, type], Metadata = new() { RevitVersion = "2022" },
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>>
            {
                [3] = [new((int)BuiltInParameter.ALL_MODEL_TYPE_COMMENTS, StorageType.String, "Stored comment")],
            },
        });
        var meshes = RvtIO.Meshes.ElementMeshes.Extract(document, new() { IncludeReinforcementMeshes = true });
        var scene = RvtIO.Scene.RvtSceneReader.Read(document, meshes, new() { ModelKey = "m" }).Document;
        var reopened = IOScene.SceneJson.Read(IOScene.SceneJson.Write(scene));
        var plottedSheet = Assert.Single(reopened.Elements, element => element.Id == sheet.Id);
        Assert.Equal(hasType ? type.Name : string.Empty, plottedSheet.TypeName);
        var typeSets = reopened.PropertySets.Where(set => set.Key == "revit:type" && plottedSheet.PropertySetIds.Contains(set.Id));
        if (hasType) Assert.Contains(Assert.Single(typeSets).Properties, property => property.Value.Text == "Stored comment");
        else Assert.Empty(typeSets);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, false, false)]
    public void ASheetInheritsOnlyFromItsUniqueLiveArea(bool firstDeleted, bool secondDeleted, bool reverse, bool inherits)
    {
        var first = FabricArea(Host, 0.5, (2, firstDeleted), (7, false));
        var second = FabricArea(Host + 1, 0.25, (7, true), (2, secondDeleted), (2, secondDeleted));
        var blocks = FabricWithSheet();
        var data = Read(true, reverse ? second : first, blocks[1], blocks[2], reverse ? first : second);

        Assert.Equal(3, data.Scene[2].SheetTypeId);
        Assert.Equal(inherits ? 0.25 : (double?)null, data.Scene[2].FabricArea?.CoverOffset);
        Assert.Equal(inherits ? [Host + 1] : Array.Empty<int>(), data.StoredValues[2]
            .Where(value => value.ParameterId == (int)BuiltInParameter.HOST_ID_PARAM).Select(value => (int)value.Value));
    }

    [Fact]
    public void NothingOfThisIsReadWithoutTheSceneTables()
    {
        foreach (var data in new[] { Read(false, SystemWithMember(-1)), Read(false, FabricWithSheet()) })
        {
            Assert.Empty(data.StoredValues);
            Assert.Empty(data.Scene);
        }
    }

    [Fact]
    public void OnlyAHeldInstanceTellsTheBarsOfAMemberOfACutLayer()
    {
        IReadOnlyList<IReadOnlyList<RebarSegment>> bar = [[new RebarSegment(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 1)]];
        var layer = new RebarReader.Layer(9, [bar], bar);
        var held = new RebarBars(9, 0, null, []);
        Assert.Null(RebarReader.CutMemberBars(layer, 1, held));
        Assert.Same(held, RebarReader.CutMemberBars(layer, 2, held));
        Assert.Empty(RebarReader.CutMemberBars(layer, 2, null)!.Bars);
        Assert.Null(RebarReader.CutMemberBars(layer with { Cuts = [] }, 2, held));
    }

    [Fact]
    public void TheInstanceOfALayerStandsForItsOnlyMember()
    {
        var set = new RebarSetValues(3, 2, 1, 2, true, 7, -1, -1, true, true, true, true, []);
        var layer = new RebarReader.Layer(9, [], []) { Values = set };
        Assert.True(RebarReader.MemberSetValues(layer, only: true)!.Whole);
        Assert.False(RebarReader.MemberSetValues(layer, only: false)!.Whole);
        Assert.False(RebarReader.MemberSetValues(layer with { Values = set with { Whole = false } }, only: true)!.Whole);
        Assert.Null(RebarReader.MemberSetValues(new(9, [], []), only: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACacheThatNoInstanceOwnsMeansTheHostCutTheLayer(bool cut)
    {
        const int layerClass = 3, system = 4, instanceBase = 5, instance = 6, cache = 7, step = 8;
        var walker = new WideBlockWalker(new SchemaDocument
        {
            Classes =
            [
                new(Identifier, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(ElementId, "ElementId", 0, 1, [Field("m_id", 14, 0, Identifier)], []),
                new(layerClass, "RebarSystemLayer", 0, 1, [Id("m_barType"), Field("m_uncutCurves", 14, 81), Field("m_uncutRebarInstances", 14, 81)], []),
                new(system, "RebarSystem", 0, 1, [Field("m_step", 14, 1), Field("m_layer", 14, 0, layerClass)], []),
                new(step, "RebarSystemGStep", 0, 1, [Field("m_cut", 14, 1)], []),
                new(instanceBase, "RebarInstBase", 0, 1, [Field("m_layoutRule", 4)], []),
                new(instance, "RebarInstance", instanceBase, 1, [], []),
                new(cache, "RebarInstCache", 0, 1, [Field("m_state", 4)], []),
            ],
        }, RebarReader.Key, []);
        var block = Block(system, w =>
        {
            w.Write(1u); w.Write((ushort)step);
            w.Write(9L); w.Write(0u); w.Write(1u); w.Write(1u); w.Write((ushort)instance);
            if (cut) { w.Write(1u); w.Write((ushort)cache); } else w.Write(0u);
            w.Write(2);
            if (cut) w.Write(0);
        });
        var walk = walker.Run(block, 0, block.Length, system);
        Assert.True(walk.Exact, walk.Error);
        var values = Assert.Single(RebarReader.ReadLayers(walker, walk, RebarReader.ByQueue(walk))!).Values!;
        Assert.Equal(2, values.LayoutRule);
        Assert.Equal(!cut, values.Whole);
    }

    [Theory]
    [InlineData("RebarRoundingDataItem", true)]
    [InlineData("CellList", false)]
    public void AnElementWithARoundingItemHasRoundingOfItsOwn(string queued, bool expected)
    {
        var walker = new WideBlockWalker(new SchemaDocument
        {
            Classes = [new(1, "Rebar", 0, 1, [Field("m_data", 14, 1)], []), new(2, queued, 0, 1, [Field("m_totalLengthRounding", 7)], [])],
        }, RebarReader.Key, []);
        var block = Block(1, w => { w.Write(1u); w.Write((ushort)2); w.Write(0.1); });
        Assert.Equal(expected, RebarReader.HoldsRounding(walker, walker.Run(block, 0, block.Length, 1)));
    }

    [Fact]
    public void ABarTypeStoresItsFieldsAndItsName()
    {
        static Capture Real(string field, double value) => new("RebarBarType." + field, Kind.Real, 0, value, null, true, -1, "RebarBarType", field);
        static Capture Whole(string field, long value) => new("RebarBarType." + field, Kind.Integer, value, 0, null, true, -1, "RebarBarType", field);
        var walker = new WideBlockWalker(new SchemaDocument { Classes = [new(1, "RebarBarType", 0, 1, [], [])] }, RebarReader.Key, []);
        var walk = walker.Run(Block(1, _ => { }), 0, 2, 1);
        List<StoredRebarValue> Stored(params Capture[] root) => RebarReader.StoredValuesOf(walker, walk, new()
        {
            [-1] = [.. root], [0] = [new("SymbolInfo.m_name", Kind.Text, 0, 0, "d10", false, 0, "SymbolInfo", "m_name")],
        }, isBarType: true);
        var name = new StoredRebarValue((int)BuiltInParameter.SYMBOL_NAME_PARAM, StorageType.String, "d10");

        // the two diameters and not the one of Revit 2020; a zero is not listed
        Assert.Equal(
            [
                new((int)BuiltInParameter.REBAR_BAR_DIAMETER, StorageType.Double, 0.03), new((int)BuiltInParameter.REBAR_MODEL_BAR_DIAMETER, StorageType.Double, 0.04),
                new((int)BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE, StorageType.Integer, 0), name,
            ],
            Stored(Real("m_barDiameter", 0.02), Real("m_barNominalDiameter", 0.03), Real("m_barModelDiameter", 0.04), Real("m_standardBendDiam", 0),
                Whole("m_deformationType", 0)));
        Assert.Equal([new((int)BuiltInParameter.REBAR_BAR_DIAMETER, StorageType.Double, 0.02), name], Stored(Real("m_barDiameter", 0.02)));
    }
}
