using System.Reflection;
using RvtIO.Geometry.Meshing;
using RvtIO.Parsing;
using RvtIO.Internal;
using Xunit;

namespace RvtIO.Tests;

public class GRepParserV2Tests
{
    [Fact]
    public void AFaceOfABlock_MakesItsDefaultsWhenFirstRead_AndKeepsThem()
    {
        var face = new GRepFace();
        var made = typeof(GRepFace).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(field => field.Name is "_origin" or "_xVector" or "_rare").ToList();
        Assert.Equal(3, made.Count);
        Assert.All(made, field => Assert.Null(field.GetValue(face)));

        Assert.Equal(new double[3], face.Origin);
        Assert.Equal(new double[3], face.XVector);
        Assert.Equal(new double[3], face.YVector);
        Assert.Empty(face.InnerLoops);
        Assert.Same(face.Origin, face.Origin);
        Assert.Same(face.XVector, face.XVector);
        Assert.Same(face.YVector, face.YVector);
        face.InnerLoops.Add([0, 0, 1, 1]);
        Assert.Single(face.InnerLoops);

        double[] origin = [1, 2, 3], normal = [0, 0, 1], y = [0, 1, 0];
        List<double[]> loops = [[0, 0, 1, 1]];
        var set = new GRepFace { Origin = origin, XVector = normal, YVector = y, InnerLoops = loops };
        Assert.Same(origin, set.Origin);
        Assert.Same(normal, set.XVector);
        Assert.Same(y, set.YVector);
        Assert.Same(loops, set.InnerLoops);
    }

    /// <summary>The elements built in parallel read the faces of one symbol: whoever reads a default first, all get that one.</summary>
    [Fact]
    public void AFaceOfABlock_GivesEveryReaderTheSameDefaults()
    {
        const int Readers = 4, Rounds = 5000;
        var faces = Enumerable.Range(0, Rounds).Select(_ => new GRepFace()).ToArray();
        var seen = Enumerable.Range(0, Readers).Select(_ => new object[Rounds][]).ToArray();
        using var barrier = new Barrier(Readers);
        var threads = Enumerable.Range(0, Readers).Select(reader => new Thread(() =>
        {
            for (int round = 0; round < Rounds; round++)
            {
                barrier.SignalAndWait();
                var face = faces[round];
                seen[reader][round] = [face.Origin, face.XVector, face.YVector, face.InnerLoops];
            }
        })).ToList();
        threads.ForEach(thread => thread.Start());
        threads.ForEach(thread => thread.Join());

        for (int round = 0; round < Rounds; round++)
            for (int reader = 1; reader < Readers; reader++)
                for (int member = 0; member < 4; member++)
                    Assert.Same(seen[0][round][member], seen[reader][round][member]);
    }

    /// <summary>A face added to a block carries the handle, the flags and the tag of its serialized Face, and every entry of
    /// the list is a face of its own: the decoder completes the face it is given, it does not copy it.</summary>
    [Fact]
    public void FacesOfABlock_CarryTheHandleAndTheGInfoOfTheirSerializedFace_EachAFaceOfItsOwn()
    {
        var parsed = ParseCutCylinderBesideMappedInstance();

        Assert.NotEmpty(parsed.Faces);
        Assert.Equal(parsed.Faces.Count, parsed.Faces.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(parsed.Faces, face =>
        {
            Assert.InRange(face.SourceFace, 10u, 14u);
            Assert.Equal(face.SourceFace == 13 ? 0x00008204u : 0x00088204u, face.GInfoFlags);
            Assert.Equal(0, face.GInfoTag);
        });
    }

    [Fact]
    public void DirectContextRecoveryDependsOnAnInlineRootWithoutChildObjects()
    {
        // A pointer field could produce geometry before the tail scan.
        Assert.True(TfBlockDeserializer.SerializationFields(2006) is [
            { Name: "m_GInfo" },
            { Name: "m_applicationId", Type: 8, Mods: 96 },
            { Name: "m_outline", Type: 14, Mods: 0, Ref: 297 },
            { Name: "m_trf", Type: 14, Mods: 0, Ref: 78 },
            { Name: "m_handleId", Type: 14, Mods: 0, Ref: 20 }]);
        Assert.True(TfBlockDeserializer.SerializationFields(297) is [{ Type: 13, Mods: 16 }]);
        Assert.True(TfBlockDeserializer.SerializationFields(78) is [{ Type: 13, Mods: 16 }, { Type: 7, Mods: 16 }]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ResyncRestoresTrialStateBeforeReturningAnAnchor(bool truncate, bool invalidCategory)
    {
        // One Face with a surface pointer, followed by five GNodes with only GInfo.
        const int anchor = 1;
        bool completeTrial = !truncate && !invalidCategory;
        byte[] data = new byte[anchor + 50 + 5 * 16 - (truncate ? 8 : 0)];
        BitConverter.GetBytes(5).CopyTo(data, anchor);
        BitConverter.GetBytes(-1).CopyTo(data, anchor + 8);
        BitConverter.GetBytes(0x80004).CopyTo(data, anchor + 12);
        BitConverter.GetBytes(17).CopyTo(data, anchor + 44);
        BitConverter.GetBytes((ushort)522).CopyTo(data, anchor + 48);
        if (invalidCategory)
            BitConverter.GetBytes(-3_000_001).CopyTo(data, anchor + 50 + 4 * 16 + 8);

        var parser = typeof(GRepParserV2);
        var cursorType = parser.GetNestedType("Cur", BindingFlags.NonPublic)!;
        var cursor = Activator.CreateInstance(cursorType, nonPublic: true)!;
        void Set(string name, object value) => cursorType.GetField(name)!.SetValue(cursor, value);
        T Get<T>(string name) => (T)cursorType.GetField(name)!.GetValue(cursor)!;

        Set("D", data);
        Set("End", data.Length);
        Set("BlockEnd", data.Length);
        Set("Debug", true);
        List<(ushort Cls, int V)> queue = [(1589, 41), (1246, 42), (1246, 43), (1246, 44), (1246, 45), (1246, 46)];
        List<(int ParentQueueIndex, string Field)> links =
            [(-1, "root"), (0, "existing"), (-1, "root"), (-1, "root"), (-1, "root"), (-1, "root")];
        Set("Queue", queue);
        Set("QueueLinks", links);
        Get<FastMap<int, List<int>>>("QueueChildren").Add(0, [1]);
        Get<FastMap<ushort, int>>("ClassWalked").Add(1589, 3);
        Get<FastMap<ushort, int>>("TagBase").Add(1589, 99);
        Get<FastMap<uint, uint>>("SurfaceOwnerByHandle").Add(17, 99);
        Get<FastMap<uint, bool>>("FaceHasFirstLoop").Add(41, true);

        object?[] arguments = [cursor, 0];
        var resync = parser.GetMethod("TryResync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal(completeTrial, (bool)resync.Invoke(null, arguments)!);

        Assert.Equal(completeTrial ? anchor : 0, Get<int>("Pos"));
        Assert.Equal(completeTrial ? -1 : 0, (int)arguments[1]!);
        Assert.Equal(6, queue.Count);
        Assert.Equal(6, links.Count);
        Assert.Equal([1], Get<FastMap<int, List<int>>>("QueueChildren")[0]);
        Assert.Equal(new KeyValuePair<ushort, int>(1589, 3), Assert.Single(Get<FastMap<ushort, int>>("ClassWalked")));
        Assert.Equal(new KeyValuePair<ushort, int>(1589, 99), Assert.Single(Get<FastMap<ushort, int>>("TagBase")));
        Assert.Equal(new KeyValuePair<uint, uint>(17, 99), Assert.Single(Get<FastMap<uint, uint>>("SurfaceOwnerByHandle")));
        Assert.Empty(Get<FastMap<int, uint>>("SurfaceOwnerByQueueIndex"));
        Assert.True(Get<FastMap<uint, bool>>("FaceHasFirstLoop")[41]);
        Assert.Empty(Get<List<uint>>("FaceOrder"));
        Assert.Equal(5, Get<FastMap<int, (int Tag, int Control, int Category, uint Flags)>>("ObjectGInfo")[41].Tag);
    }

    // A trial under a root filter records its sub-node children too, not only its conditions. All of them go with the trial.
    [Fact]
    public void ResyncForgetsEveryChildLinkATrialRecorded()
    {
        var cursor = new GRepParserV2.Cur();
        cursor.Queue.AddRange([(2015, 1), (1736, 2), (1736, 3), (1996, 4)]);
        cursor.QueueLinks.AddRange([(-1, "m_subNodes"), (0, "m_subNodes"), (0, "m_subNodes"), (0, "m_oConditions")]);
        cursor.QueueChildren[0] = [1, 2, 3];

        GRepParserV2.ForgetQueueChildren(cursor, first: 2);

        Assert.Equal([1], cursor.QueueChildren[0]);
    }

    [Fact]
    public void ThinSamples_KeepsShortListsAndThinsLongOnesKeepingTheEndsAndKnots()
    {
        var short1 = new List<double> { 0, 1, 2 };
        Assert.Same(short1, GRepParserV2.ThinSamples(short1, [], 5));

        var many = Enumerable.Range(0, 1000).Select(i => (double)i).ToList();
        var thinned = GRepParserV2.ThinSamples(many, [250.0, 700.0, -5.0, 2000.0], 20);
        Assert.InRange(thinned.Count, 4, 20);
        Assert.Equal(0, thinned[0]);
        Assert.Equal(999, thinned[^1]);
        Assert.Contains(250.0, thinned);
        Assert.Contains(700.0, thinned);
        Assert.DoesNotContain(-5.0, thinned);
        Assert.Equal(thinned.OrderBy(x => x), thinned);
        Assert.Equal(thinned.Distinct().Count(), thinned.Count);
    }

    // A polygon mesh node names its graphics style in its GInfo. A view that hides the style's subcategory, such as the
    // Light Source of a lighting fixture, can only be honoured when the faces keep it.
    [Theory]
    [InlineData(293358)]
    [InlineData(-1)]
    public void AppendPolyMeshes_KeepsTheGraphicsStyleOfTheMeshNode(int style)
    {
        var cursor = new GRepParserV2.Cur();
        cursor.Queue.Add((2038, 7));
        cursor.QueueLinks.Add((-1, "m_subNodes"));
        cursor.ObjectGInfo[7] = (0, 0, style, 0x0008E004u);
        cursor.PolyMeshes.Add(new GRepParserV2.PolyMeshRec
        {
            OwnerQueueIndex = 0,
            Points = [[0, 0, 0], [1, 0, 0], [0, 1, 0]],
            Triangles = [(0, 1, 2)],
        });
        var geometry = new GRepData { Faces = new List<GRepFace>() };

        GRepParserV2.AppendPolyMeshes(geometry, cursor);

        Assert.Equal(style, Assert.Single(geometry.Faces).PolyMeshStyle);
    }

    [Fact]
    public void FamilyComplexCutter_AcceptsClosedBranchWithoutDummyHostPlane()
    {
        var cutter = new GRepData
        {
            IsFamilyComplexCut = true,
            Faces = [new GRepFace()],
            Solids = [new GRepSolid { IsClosed = true, FaceIndices = [0] }],
        };

        Assert.True(BlockParser.IsAuthoredFamilyComplexCutter(cutter));

        cutter.IsFamilyComplexCut = false;
        Assert.False(BlockParser.IsAuthoredFamilyComplexCutter(cutter));
    }

    [Fact]
    public void FamilyComplexCutter_RequiresClosurePlaneWhenBranchIsOpen()
    {
        var cutter = new GRepData
        {
            IsFamilyComplexCut = true,
            Faces = [new GRepFace()],
            Solids = [new GRepSolid { IsClosed = false, FaceIndices = [0] }],
        };

        Assert.False(BlockParser.IsAuthoredFamilyComplexCutter(cutter));

        cutter.FamilyClosurePlaneOrigin = [0, 0.5, 0];
        cutter.FamilyClosurePlaneNormal = [0, 1, 0];
        Assert.True(BlockParser.IsAuthoredFamilyComplexCutter(cutter));
    }

    [Fact]
    public void ExplicitMappedRepresentation_WinsWithoutMixingSeparateResolvedFaces()
    {
        var resolved = new GRepData();
        resolved.Faces.Add(new GRepFace());
        var mapped = new GRepData();
        mapped.Instances.Add(new GRepInstance
        {
            SymbolElemId = 42,
            Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 20, 30],
        });

        foreach (bool mappedFirst in new[] { false, true })
        {
            var state = new ParsingState();
            var job = new BlockParser.PendingGRep([], 7, 0, 0, IsFamilyCut: false);
            BlockParser.ApplyPendingGRep(state, job, mappedFirst ? mapped : resolved);
            BlockParser.ApplyPendingGRep(state, job, mappedFirst ? resolved : mapped);
            Assert.Same(mapped, state.GrepBlocks[7]);
            Assert.Empty(state.GrepBlocks[7].Faces);
        }
    }

    [Theory]
    [InlineData(0x0008C004u, true)]
    [InlineData(0x0008C0E4u, true)]
    [InlineData(0x00088004u, false)]
    [InlineData(0x4008C004u, false)]
    public void GeometryGInfo_RequiresModelControlAndUnsuppressedState(
        uint flags, bool expected)
    {
        Assert.Equal(expected, GRepParserV2.IsPhysicalBodyGeometry(flags));
    }

    [Fact]
    public void GraphicalGeometryState_IsExcludedFromViewDependentBranch()
    {
        var directionOnly = new GRepParserV2.SerializedModelCondition(
            1996, false, 0, null, null);
        var detailLevel = new GRepParserV2.SerializedModelCondition(
            1999, null, 3, 3, 3);

        Assert.False(GRepParserV2.IsPhysicalBodyGeometryState(
            true, false, [directionOnly]));
        Assert.True(GRepParserV2.IsPhysicalBodyGeometryState(
            false, false, [directionOnly]));
        Assert.False(GRepParserV2.IsPhysicalBodyGeometryState(
            false, true, [directionOnly]));
        Assert.False(GRepParserV2.IsPhysicalBodyGeometryState(
            true, false, [directionOnly, detailLevel]));
        Assert.True(GRepParserV2.IsPhysicalBodyGeometryState(
            false, false, [detailLevel]));
    }

    [Fact]
    public void GeometryNodes_OwnTheirFaces_AndANodeReferenceDoesNotTakeIsNegated()
    {
        // queue: 0 GFilter, 1 Geometry (style 36) with faces 2 and 3, 4 Geometry (style 38, visibility bits 0xE0)
        // with face 5, 6 Geometry whose only face 7 carries visibility bits, 8 Face under no Geometry
        (ushort Cls, int V)[] queue =
        [
            (2015, 3), (2092, 4), (1589, 10), (1589, 11), (2092, 5), (1589, 12), (2092, 6), (1589, 13), (1589, 14),
        ];
        (int, string)[] links =
        [
            (-1, "m_subNodes"), (0, "m_subNodes"), (1, "m_pFaces"), (1, "m_pFaces"), (0, "m_subNodes"), (4, "m_pFaces"),
            (0, "m_subNodes"), (6, "m_pFaces"), (0, "m_pFaces"),
        ];
        var gInfo = new Dictionary<int, (int Tag, int Control, int Category, uint Flags)>
        {
            [4] = (-1, 0, 36, 0x8C004), [5] = (-1, 0, 38, 0x8C0E4), [6] = (-1, 0, -1, 0x8C004),
            [10] = (0, 0, -1, 0x88204), [11] = (0, 0, -1, 0x8C204), [12] = (0, 0, -1, 0x88204),
            [13] = (0, 0, -1, 0x882E4), [14] = (0, 0, -1, 0x88204),
        };

        var nodes = GRepParserV2.ResolveGeometryNodes(queue, links, gInfo);

        Assert.Equal((2, 36), nodes[10]);      // both faces of the first node, in one node: queue index 1 + 1
        Assert.Equal((2, 36), nodes[11]);
        Assert.Equal((-5, 38), nodes[12]);     // the node itself has visibility bits
        Assert.Equal((-7, -1), nodes[13]);     // no face of the node is Visible
        Assert.False(nodes.ContainsKey(14));   // a face under no Geometry knows no node
    }

    [Fact]
    public void NodeOrders_WalkTheNodesDepthFirstInTheOrderOfTheChildren_NotInTheOrderOfTheQueue()
    {
        // The queue lists the nodes breadth first: 0 and 1 are the filters A and B, 2 a Geometry under B, 3 and 4
        // Geometry nodes under A, 5 a GInstance under B, 6 a Face (no node). The expected export walks A (3, 4), then B (2, 5).
        (ushort Cls, int V)[] queue = [(2015, 3), (2015, 4), (2092, 5), (2092, 6), (2092, 7), (1976, 8), (1589, 9)];
        (int, string)[] links =
        [
            (-1, "m_subNodes"), (-1, "m_subNodes"), (1, "m_subNodes"), (0, "m_subNodes"), (0, "m_subNodes"),
            (1, "m_subNodes"), (2, "m_pFaces"),
        ];

        var orders = GRepParserV2.ComputeNodeOrders(queue, links, [5]);

        Assert.Equal(4, orders.Count);   // the filter and the face are no slots
        Assert.True(orders[3] < orders[4] && orders[4] < orders[2] && orders[2] < orders[5]);
        Assert.Equal(1L << GRepParserV2.OrderTopShift, orders[3]);
        Assert.False(orders.ContainsKey(1));
    }

    [Fact]
    public void NodeOrders_AGInstanceOwnerIsASlotOnlyWhenItIsListed()
    {
        (ushort Cls, int V)[] queue = [(2015, 3), (1976, 4), (2092, 5)];
        (int, string)[] links = [(-1, "m_subNodes"), (0, "m_subNodes"), (0, "m_subNodes")];

        Assert.Equal([2], GRepParserV2.ComputeNodeOrders(queue, links, []).Keys);
        Assert.Equal([1, 2], GRepParserV2.ComputeNodeOrders(queue, links, [1]).Keys.Order());
    }

    [Fact]
    public void NestedOrderKey_SortsTheSymbolNodesAtTheGInstanceBetweenItsNeighbours()
    {
        long Key(long rank) => rank << GRepParserV2.OrderTopShift;
        long before = Key(3), instance = Key(4), after = Key(5);
        long first = GRepParserV2.NestOrderKey(instance, Key(1)), second = GRepParserV2.NestOrderKey(instance, Key(2));

        Assert.True(before < instance && instance < first && first < second && second < after);
        // a symbol nested twice (at the seventh node of the symbol) stays inside the same neighbours, after its siblings
        long deep = GRepParserV2.NestOrderKey(instance, GRepParserV2.NestOrderKey(Key(7), Key(1)));
        Assert.True(second < deep && deep < after);
    }

    [Fact]
    public void UncutModelBranch_RejectsPositiveOrUndecodedCutAlternative()
    {
        Assert.True(GRepParserV2.AllowsFineUncutModelBranch(
        [
            new(1995, true, null, null, null),
            new(1996, false, null, null, null),
        ]));
        Assert.False(GRepParserV2.AllowsFineUncutModelBranch(
            [new(1995, false, null, null, null)]));
        Assert.False(GRepParserV2.AllowsFineUncutModelBranch(
            [new(1995, null, null, null, null)]));
    }

    [Theory]
    [InlineData(3, 3, true)]
    [InlineData(3, 2, false)]
    [InlineData(0, 3, false)]
    [InlineData(0, 2, true)]
    public void FineModelBranch_EvaluatesSerializedDetailCondition(
        int comparison, int value, bool expected)
    {
        Assert.Equal(expected, GRepParserV2.AllowsFineUncutModelBranch(
            [new(1999, null, comparison, 3, value)]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceGeometrySharesEquivalentLevelsAndChecksFiltersFoundAtCoarse(bool nestedCoarseFilter)
    {
        double[] transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3];
        var instances = new List<NativeGRepReader.Instance> { new(100, transform, 0), new(200, transform, 3) };
        if (nestedCoarseFilter) instances.Add(new(300, transform, 8));

        var graph = new GRepParserV2.SourceGeometry(1, 2007, new(null, null, instances, [], []),
            nestedCoarseFilter ? 9 : 4);
        graph.AddNode(1976, 1, -1, "m_subNodes");
        graph.AddNode(2015, 2, -1, "m_subNodes");
        AddCondition(2, 3, 1, comparison: 3, expected: GRepParserV2.FineDetailLevel);
        graph.AddNode(1976, 4, 1, "m_subNodes");

        if (nestedCoarseFilter)
        {
            graph.AddNode(2015, 5, -1, "m_subNodes");
            AddCondition(5, 6, 4, comparison: 3, expected: GRepParserV2.CoarseDetailLevel);
            graph.AddNode(2015, 7, 4, "m_subNodes");
            AddCondition(7, 8, 6, comparison: 1, expected: GRepParserV2.FineDetailLevel);
            graph.AddNode(1976, 9, 6, "m_subNodes");
        }

        var fine = Assert.IsType<GRepData>(graph.Build(id => checked((int)id), includeDetailLevels: true));
        Assert.Equal([100, 200], fine.Instances.Select(instance => instance.SymbolElemId));
        var coarse = Assert.IsType<GRepData>(fine.Coarse);
        var medium = Assert.IsType<GRepData>(fine.Medium);
        Assert.NotSame(coarse, medium);
        Assert.Equal(nestedCoarseFilter ? [100, 300] : new[] { 100 }, coarse.Instances.Select(instance => instance.SymbolElemId));
        Assert.Equal([100], medium.Instances.Select(instance => instance.SymbolElemId));
        if (!nestedCoarseFilter) Assert.Same(coarse.Instances, medium.Instances);

        void AddCondition(int index, uint handle, int filter, int comparison, int expected)
        {
            graph.AddNode(1999, handle, filter, "m_oConditions");
            graph.AddConditionValue(index, "m_comp", comparison);
            graph.AddConditionValue(index, "m_param", 3);
            graph.AddConditionValue(index, "m_value", expected);
        }
    }

    [Theory]
    [InlineData(4, 2, false, false)]
    [InlineData(4, 2, true, false)]
    [InlineData(3, 3, false, true)]
    [InlineData(3, 3, true, true)]
    public void DetailFlagStaysOnlyWhereMediumCanDifferFromFine(int comparison, int level, bool includeDetailLevels, bool differs)
    {
        double[] transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3];
        var graph = new GRepParserV2.SourceGeometry(1, 2007, new(null, null, [new(100, transform, 0), new(200, transform, 3)], [], []), 4);
        graph.AddNode(1976, 1, -1, "m_subNodes");
        graph.AddNode(2015, 2, -1, "m_subNodes");
        graph.AddNode(1999, 3, 1, "m_oConditions");
        graph.AddConditionValue(2, "m_comp", comparison);
        graph.AddConditionValue(2, "m_param", 3);
        graph.AddConditionValue(2, "m_value", level);
        graph.AddNode(1976, 4, 1, "m_subNodes");

        var fine = Assert.IsType<GRepData>(graph.Build(id => checked((int)id), includeDetailLevels));

        Assert.Equal(differs, fine.HasDetailLevelAlternatives);
    }

    [Theory]
    // shown at every level: each level is built, and Medium equals Fine
    [InlineData(4, 1, false, false)]
    [InlineData(4, 1, true, false)]
    // shown at Fine only
    [InlineData(3, 3, false, true)]
    [InlineData(3, 3, true, true)]
    public void ADecodedBlockKeepsTheDetailFlagOnlyWhereMediumDiffersFromFine(
        int comparison, int level, bool requireCompleteWalk, bool differs)
    {
        byte[] bytes = DetailFilterBlock(comparison, level);

        var fine = Assert.IsType<GRepData>(GRepParserV2.Parse(bytes, 0, BitConverter.ToUInt32(bytes, 8),
            requireCompleteWalk: requireCompleteWalk));

        Assert.Equal(differs, fine.HasDetailLevelAlternatives);
    }

    // A GElement with a placed symbol at its root, and a filter with a detail condition over another one.
    private static byte[] DetailFilterBlock(int comparison, int level)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(40u);
        writer.Write(0u);
        writer.Write(0u); // size, filled once the records are written
        writer.Write((ushort)2007);
        Info();
        Pointers((2, 1976), (3, 2015));
        for (int coordinate = 0; coordinate < 12; coordinate++) writer.Write(0d);
        writer.Write(0);
        writer.Write(0);
        // the records follow in the order their pointers were read
        Instance(7); // at the root
        Info();
        Pointers((4, 1976)); // m_subNodes of the filter
        Pointers((5, 1999)); // m_oConditions
        Placement(100);
        Instance(6);
        writer.Write(comparison);
        writer.Write(3); // the detail level parameter
        writer.Write(level);
        Placement(200);

        uint size = (uint)stream.Position - 12;
        writer.Write(size);
        stream.Position = 8;
        writer.Write(size);
        return stream.ToArray();

        void Pointers(params (uint Handle, ushort Class)[] pointers)
        {
            writer.Write(pointers.Length);
            foreach (var (handle, kind) in pointers)
            {
                writer.Write(handle);
                writer.Write(kind);
            }
        }

        void Info()
        {
            writer.Write(-1);
            writer.Write(0);
            writer.Write(-1);
            writer.Write(0x00088004u);
        }

        // a GInstance with its InstanceInfo behind a pointer and no embedded representation
        void Instance(uint placement)
        {
            Info();
            writer.Write(placement);
            writer.Write((ushort)2238);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write((ushort)0);
        }

        void Placement(int symbol)
        {
            foreach (double value in new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3 }) writer.Write(value);
            writer.Write(symbol);
            writer.Write(0u);
        }
    }

    [Theory]
    [InlineData(-1, 3, true)]
    [InlineData(1, 4, true)]
    [InlineData(2, 3, true)]
    [InlineData(4, 3, true)]
    [InlineData(5, 2, true)]
    [InlineData(99, 2, true)]
    public void SerializedIntegerComparison_MatchesRuntimeContract(
        int comparison, int expected, bool result)
    {
        Assert.Equal(result,
            GRepParserV2.CompareSerializedInteger(3, comparison, expected));
    }

    [Fact]
    public void ExternalGInstance_RequiresSymbolExpansion()
    {
        Assert.True(GRepParserV2.ShouldAttachSymbolGeometry(1976));
    }

    [Fact]
    public void ComponentReference_IsNotParentGeometry()
    {
        Assert.False(GRepParserV2.ShouldAttachSymbolGeometry(1991));
    }

    [Theory]
    [InlineData(true, 1, -1, false)]
    [InlineData(false, 1, -1, true)]
    [InlineData(true, 2, -1, true)]
    [InlineData(true, 1, 0, true)]
    public void SoleRootMappedSource_IsNotExpandedBesideCompleteResolvedBody(
        bool hasCompleteResolvedBody, int rootMappedInstanceCount,
        int parentQueueIndex, bool expected)
    {
        Assert.Equal(expected, GRepParserV2.ShouldAttachMappedInstance(
            hasCompleteResolvedBody, rootMappedInstanceCount,
            parentQueueIndex));
    }

    [Fact]
    public void SerializedBounds_AcceptsUvReconstructionRoundoff()
    {
        double oneUlpPastMaximum = Math.BitIncrement(42.0);
        var face = new GRepFace
        {
            Vertices =
            [
                [0.0, 0.0, 0.0],
                [oneUlpPastMaximum, 0.0, 0.0],
                [0.0, 1.0, 0.0],
            ],
        };

        Assert.True(GRepParserV2.IsWithinSerializedBounds(
            face, [0.0, 0.0, 0.0, 42.0, 1.0, 1.0]));
    }

    [Fact]
    public void SerializedBounds_RejectsRealOutOfBoundsGeometry()
    {
        var face = new GRepFace
        {
            Vertices =
            [
                [0.0, 0.0, 0.0],
                [42.001, 0.0, 0.0],
                [0.0, 1.0, 0.0],
            ],
        };

        Assert.False(GRepParserV2.IsWithinSerializedBounds(
            face, [0.0, 0.0, 0.0, 42.0, 1.0, 1.0]));
    }

    [Fact]
    public void SerializedBounds_ClipsCrossingPolygon()
    {
        var face = new GRepFace
        {
            Vertices =
            [
                [0.0, 0.0, 0.0],
                [2.0, 0.0, 0.0],
                [2.0, 1.0, 0.0],
                [0.0, 1.0, 0.0],
            ],
        };

        var clipped = GRepParserV2.ClipToSerializedBounds(
            face, [0.0, 0.0, -1.0, 1.0, 1.0, 1.0]);

        Assert.NotNull(clipped);
        Assert.Equal(4, clipped.Vertices!.Count);
        Assert.All(clipped.Vertices, point => Assert.InRange(point[0], 0.0, 1.0));
        Assert.Contains(clipped.Vertices, point => point[0] == 1.0);
    }

    [Fact]
    public void SerializedBounds_DropsWhollyOutsidePolygon()
    {
        var face = new GRepFace
        {
            Vertices =
            [
                [2.0, 0.0, 0.0],
                [3.0, 0.0, 0.0],
                [3.0, 1.0, 0.0],
            ],
        };

        Assert.Null(GRepParserV2.ClipToSerializedBounds(
            face, [0.0, 0.0, -1.0, 1.0, 1.0, 1.0]));
    }

    [Fact]
    public void PeriodicSurfaceEdges_CloseAcrossEquivalentSeamParameters()
    {
        double negativeSeam = -Math.PI;
        double positiveSeam = Math.PI;
        var edges = new List<(double U1, double V1, double U2, double V2)>
        {
            (negativeSeam, 0, negativeSeam, 1),
            (positiveSeam, 1, 0, 1),
            (0, 1, 0, 0),
            (0, 0, positiveSeam, 0),
        };

        var normalized = GRepParserV2.NormalizePeriodicEdges(edges, 2 * Math.PI);
        var rings = GRepParserV2.OrderRingsW(normalized.Select(edge =>
            (new[] { edge.U1, edge.V1, 0d }, new[] { edge.U2, edge.V2, 0d })).ToList());

        var ring = Assert.Single(rings);
        Assert.Equal(4, ring.Count);
        Assert.Equal(Math.PI, ring.Max(point => point[0]) - ring.Min(point => point[0]), 12);
    }

    [Fact]
    public void PeriodicSurfaceEdges_KeepFirstPathAndSkipNonfiniteEdges()
    {
        List<(double U1, double V1, double U2, double V2)> edges =
        [
            (0, 0, 2, 1), (0, 0, -2, 2), (0, 0, 0, 0),
            (2, 1, 3, 3), (-2, 2, 3, 3), (double.NaN, 0, 1, 0), (10, 4, 11, 5),
        ];
        var normalized = GRepParserV2.NormalizePeriodicEdges(edges, 2 * Math.PI);
        // Reaching (3,3) through (-2,2) first would unwrap it to 3 - 2*pi.
        Assert.Equal(edges.Where(edge => double.IsFinite(edge.U1)).ToArray(), normalized.ToArray());
    }

    [Fact]
    public void RevolutionTrim_ClosesAtSerializedZeroRadiusPole()
    {
        var profile = new GRepParserV2.ArcRec
        {
            HermiteNodes =
            [
                new GRepParserV2.HermiteNode
                {
                    T = 0,
                    Point = [0, 0, 0],
                    Tangent = [1, 0, 1],
                },
                new GRepParserV2.HermiteNode
                {
                    T = 1,
                    Point = [1, 0, 1],
                    Tangent = [1, 0, 1],
                },
            ],
        };
        var open = new List<(double U1, double V1, double U2, double V2)>
        {
            (0, 0, 0, 1),
            (0, 1, Math.PI, 1),
            (Math.PI, 1, Math.PI, 0),
        };

        var closed = GRepParserV2.CloseRevolutionPoleEdges(open, profile);
        var rings = GRepParserV2.OrderRingsW(closed.Select(edge =>
            (new[] { edge.U1, edge.V1, 0d }, new[] { edge.U2, edge.V2, 0d })).ToList());

        Assert.Equal(4, closed.Count);
        Assert.Single(rings);
    }

    // Half a sphere bounded by its two meridians: at the poles the boundary has no edge with a length, so no edge gives
    // the angles between the meridians.
    [Fact]
    public void TessellateRevolution_of_a_face_closed_through_both_poles_follows_the_sphere()
    {
        var profile = new GRepParserV2.ArcRec { C = [0, 0, 0], X = [0, 0, -1], Y = [1, 0, 0], R = 1 };
        var surface = new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Rev, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1],
        };
        var meridians = new List<(double U1, double V1, double U2, double V2)>();
        for (int i = 0; i < 9; i++)
        {
            double low = Math.PI * i / 9, high = Math.PI * (i + 1) / 9;
            meridians.Add((0, low, 0, high));
            meridians.Add((Math.PI, high, Math.PI, low));
        }
        var trim = GRepParserV2.CloseRevolutionPoleEdges(meridians, profile);

        var polygons = GRepParserV2.TessellateRevolution(new GRepParserV2.RingGraph(), surface, profile, trim, trim,
            hasAuthoredTrim: true).ToList();

        var points = polygons.SelectMany(polygon => polygon).ToList();
        // The middle of the half reaches at least sin 80 degrees: the profile steps do not sample the equator itself.
        Assert.InRange(points.Max(p => p[1]), 0.98, 1.0 + 1e-9);
        Assert.InRange(points.Min(p => p[1]), -1e-9, 1e-9);
        foreach (var polygon in polygons)
        {
            // The chords of the 20-degree profile steps stay within 0.025 of the unit sphere; a flat face does not.
            double[] centre = [polygon.Average(p => p[0]), polygon.Average(p => p[1]), polygon.Average(p => p[2])];
            Assert.InRange(Math.Sqrt(centre.Sum(x => x * x)), 0.975, 1.0 + 1e-9);
        }
    }

    [Fact]
    public void TrimTriangulation_PreservesExactInnerLoop()
    {
        var triangles = GRepParserV2.TriangulateTrimRings(
        [
            [[0, 0], [4, 0], [4, 4], [0, 4]],
            [[1, 1], [1, 3], [3, 3], [3, 1]],
        ]);

        Assert.NotNull(triangles);
        Assert.Equal(8, triangles.Count);
        double area = triangles.Sum(triangle => Math.Abs(
            triangle[0][0] * (triangle[1][1] - triangle[2][1])
            + triangle[1][0] * (triangle[2][1] - triangle[0][1])
            + triangle[2][0] * (triangle[0][1] - triangle[1][1])) / 2);
        Assert.Equal(12, area, 12);
        Assert.All(triangles, triangle =>
        {
            double x = triangle.Average(point => point[0]);
            double y = triangle.Average(point => point[1]);
            Assert.False(x > 1 && x < 3 && y > 1 && y < 3);
        });
    }

    [Fact]
    public void TrimTriangulation_PreservesDisconnectedRegionsOfOneFace()
    {
        var triangles = GRepParserV2.TriangulateTrimRegions(
        [
            [[0, 0], [1, 0], [1, 1], [0, 1]],
            [[3, 0], [4, 0], [4, 1], [3, 1]],
        ]);

        Assert.NotNull(triangles);
        Assert.Equal(4, triangles.Count);
        double area = triangles.Sum(triangle => Math.Abs(
            triangle[0][0] * (triangle[1][1] - triangle[2][1])
            + triangle[1][0] * (triangle[2][1] - triangle[0][1])
            + triangle[2][0] * (triangle[0][1] - triangle[1][1])) / 2);
        Assert.Equal(2, area, 12);
        Assert.All(triangles, triangle =>
            Assert.True(triangle.All(point => point[0] <= 1)
                || triangle.All(point => point[0] >= 3)));
    }

    [Fact]
    public void TrimTriangulation_AssignsHolesToTheirContainingRegion()
    {
        var triangles = GRepParserV2.TriangulateTrimRegions(
        [
            [[0, 0], [4, 0], [4, 4], [0, 4]],
            [[1, 1], [1, 3], [3, 3], [3, 1]],
            [[6, 0], [7, 0], [7, 1], [6, 1]],
        ]);

        Assert.NotNull(triangles);
        double area = triangles.Sum(triangle => Math.Abs(
            triangle[0][0] * (triangle[1][1] - triangle[2][1])
            + triangle[1][0] * (triangle[2][1] - triangle[0][1])
            + triangle[2][0] * (triangle[0][1] - triangle[1][1])) / 2);
        Assert.Equal(13, area, 12);
        Assert.Contains(triangles, triangle => triangle.All(point => point[0] >= 6));
    }

    [Fact]
    public void TrimTriangulation_PreservesCurvedSurfaceSamplesAfterUvCollinearCleanup()
    {
        var outer = Enumerable.Range(0, 13)
            .Select(index => new[] { index * Math.PI / 12, 1d }).Concat(
                Enumerable.Range(0, 13).Reverse()
                    .Select(index => new[] { index * Math.PI / 12, 0d }))
            .ToList();
        var hole = Enumerable.Range(0, 18).Select(index =>
        {
            double angle = 2 * Math.PI * index / 18;
            return new[] { Math.PI / 2 + Math.Cos(angle), 0.5 + 0.25 * Math.Sin(angle) };
        }).ToList();

        var triangles = GRepParserV2.TriangulateTrimRings([outer, hole]);

        Assert.NotNull(triangles);
        Assert.Equal(22, triangles.Count);
        var coordinates = new HashSet<double[]>(outer.Concat(hole), ReferenceEqualityComparer.Instance);
        Assert.All(triangles.SelectMany(polygon => polygon), point => Assert.True(coordinates.Add(point)));
        foreach (var point in outer.Concat(hole))
            Assert.Contains(triangles.SelectMany(polygon => polygon), candidate =>
                candidate[0] == point[0] && candidate[1] == point[1]);
    }

    // A straight side of a trim loop comes with the rounding noise of its points. Once everything else is cut off, only
    // slivers along it are left, and their centroid in double arithmetic can round to outside them.
    [Fact]
    public void ASideReadWithRoundingNoiseStillTriangulates()
    {
        const double top = 0.5342079604919, noise = 1e-15;
        List<double[]> ring = [[0, 0], [1, 0], [1, top], [0.9, top + 6 * noise], [0.8, top + 6 * noise], [0.7, top + 5 * noise], [0, top]];

        var triangles = GRepParserV2.TriangulateTrimRings([ring]);

        Assert.NotNull(triangles);
        Assert.Equal(top, triangles.Sum(triangle => Math.Abs(triangle.Select((point, index) =>
        {
            var next = triangle[(index + 1) % triangle.Count];
            return point[0] * next[1] - next[0] * point[1];
        }).Sum()) / 2), 9);
        // rounding only chooses the triangles: their corners are the points as read
        Assert.All(triangles.SelectMany(triangle => triangle),
            corner => Assert.Contains(ring, read => read[0] == corner[0] && read[1] == corner[1]));
    }

    [Fact]
    public void ALoopThinnerThanTheRoundingDoesNotFailTheOthers()
    {
        const double top = 0.5342079604919, noise = 1e-15;
        // the first loop does not cut as it is read, so both are rounded, and the second has no area left then
        var triangles = GRepParserV2.TriangulateTrimRegions(
        [
            [[0, 0], [1, 0], [1, top], [0.9, top], [0.8, top], [0.7, top + noise], [0, top]],
            [[2, 0], [3, 0], [2.5, 1e-12]],
        ]);

        Assert.NotNull(triangles);
    }

    // Two reads of one loop, a loaded family's and its instance's, differ by rounding noise: their triangles must not, or
    // the faces of the instance are not found among those of the family.
    [Fact]
    public void TwoReadsOfALoopThatDifferByRoundingNoiseAreCutAlike()
    {
        const double top = 0.5342079604919, noise = 1e-15;
        static string Cut(params double[] lifts)
        {
            List<double[]> ring = [[0, 0], [1, 0], [1, top], [0.9, top + lifts[0] * noise], [0.8, top + lifts[1] * noise],
                [0.7, top + lifts[2] * noise], [0, top]];
            return Written(GRepParserV2.TriangulateTrimRings([ring]));
        }

        // none of these cuts as it is read
        Assert.Equal(Cut(0, 0, 1), Cut(0, 1, 0));
        Assert.Equal(Cut(0, 0, 1), Cut(4, 0, 3));
    }

    // One loop of a face that does not cut as it is read sends the whole face onto the lattice: its other loops cut as they
    // are read, but into triangles that the rounding noise chooses.
    [Fact]
    public void TheOtherLoopsOfSuchAFaceAreCutAlikeToo()
    {
        const double top = 0.5342079604919, noise = 1e-15;
        static List<double[]> Loop(double x, params double[] lifts) => [[x, 0], [x + 1, 0], [x + 1, top],
            [x + 0.9, top + lifts[0] * noise], [x + 0.8, top + lifts[1] * noise], [x + 0.7, top + lifts[2] * noise], [x, top]];

        Assert.Equal(
            Written(GRepParserV2.TriangulateTrimRegions([Loop(2, 0, 0, 1), Loop(0, 0, 0, 0)])),
            Written(GRepParserV2.TriangulateTrimRegions([Loop(2, 0, 1, 0), Loop(0, -2, -2, -2)])));
    }

    private static string Written(List<List<double[]>>? triangles)
    {
        Assert.NotNull(triangles);
        return string.Join(" | ", triangles.Select(triangle => string.Join(" ", triangle.Select(point =>
            FormattableString.Invariant($"{point[0]:0.######},{point[1]:0.######}")))).Order(StringComparer.Ordinal));
    }

    // A square with a triangular hole whose points line up with its corners once the hole is joined to it. With the
    // first hole an ear gets a far vertex on its edge; with the second, what is left at the end lies on one line.
    [Theory]
    [InlineData(4, 35)]
    [InlineData(5, 34.5)]
    public void ALoopWithPointsOnOneLineStillTriangulates(double holeRight, double area)
    {
        List<double[]> outer = [[0, 0], [6, 0], [6, 6], [0, 6]];
        List<double[]> hole = [[2, 4], [2, 5], [holeRight, 4]];

        var triangles = GRepParserV2.TriangulateTrimRings([outer, hole]);

        Assert.NotNull(triangles);
        Assert.Equal(area, triangles.Sum(triangle => Math.Abs(triangle.Select((point, index) =>
        {
            var next = triangle[(index + 1) % triangle.Count];
            return point[0] * next[1] - next[0] * point[1];
        }).Sum()) / 2), 9);
    }

    [Fact]
    public void TrimTriangulation_KeepsTheTrianglesAndOrderOfTheExhaustiveSearch()
    {
        // Integer samples tie bridge distances and put collinear samples on every outer edge; the expected polygons are those
        // of the earlier triangulation, which tested every candidate and rescanned the ring for every ear.
        var outer = new List<double[]>();
        for (int x = 0; x < 4; x++) outer.Add([x, 0]);
        for (int y = 0; y < 4; y++) outer.Add([4, y]);
        for (int x = 4; x > 0; x--) outer.Add([x, 4]);
        for (int y = 4; y > 0; y--) outer.Add([0, y]);

        var polygons = GRepParserV2.TriangulateTrimRings(
        [
            outer,
            [[1, 1], [1, 2], [2, 2], [2, 1]],
            [[2.5, 2.5], [2.5, 3], [3, 3], [3, 2.5]],
        ]);

        Assert.NotNull(polygons);
        string[] expected =
        [
            "(4, 0) (4, 1) (4, 2) (4, 3) (4, 4) (3, 2.5)",
            "(4, 0) (3, 2.5) (2.5, 2.5)",
            "(4, 0) (2.5, 2.5) (2, 1)",
            "(0, 0) (1, 0) (2, 0) (3, 0) (4, 0) (2, 1)",
            "(0, 0) (2, 1) (1, 1)",
            "(0, 4) (0, 3) (0, 2) (0, 1) (0, 0) (1, 1)",
            "(0, 4) (1, 1) (1, 2)",
            "(0, 4) (1, 2) (2, 2)",
            "(2, 2) (2, 1) (2.5, 2.5)",
            "(0, 4) (2, 2) (2.5, 2.5)",
            "(0, 4) (2.5, 2.5) (2.5, 3)",
            "(0, 4) (2.5, 3) (3, 3)",
            "(3, 3) (3, 2.5) (4, 4)",
            "(3, 3) (4, 4) (3, 4) (2, 4) (1, 4) (0, 4)",
        ];
        Assert.Equal(expected, polygons.Select(polygon => string.Join(" ", polygon.Select(point =>
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({point[0]}, {point[1]})")))).ToArray());
    }

    // The pattern of a curved face of a private model whose triangulation ran for many minutes: a densely sampled curved
    // outer loop of 1,930 vertices around 20 circular holes of 210 to 258 vertices. The bridges to the holes tested every
    // polygon vertex against every edge, and ear clipping every vertex for every ear.
    private static List<List<double[]>> PerforatedTrimRings()
    {
        const int side = 965;
        var outer = new List<double[]>();
        for (int index = 0; index < side; index++)
            outer.Add([20.0 * index / side, 0.3 * Math.Sin(2.0 * index / side)]);
        for (int index = side; index > 0; index--)
            outer.Add([20.0 * index / side, 4 + 0.3 * Math.Cos(3.0 * index / side)]);
        var rings = new List<List<double[]>> { outer };
        for (int hole = 0; hole < 20; hole++)
        {
            int count = 210 + 2 * hole;
            rings.Add(Enumerable.Range(0, count).Select(index =>
            {
                double angle = -2 * Math.PI * index / count;
                return new[] { 0.5 + hole + 0.4 * Math.Cos(angle), 2 + 0.4 * Math.Sin(angle) };
            }).ToList());
        }
        return rings;
    }

    [Fact]
    public async Task TrimTriangulation_TriangulatesManyFinelySampledHolesInNearLinearWork()
    {
        var rings = PerforatedTrimRings();

        // A regression runs for minutes: fail instead of hanging the test run.
        var triangulation = Task.Run(() => GRepParserV2.TriangulateTrimRegions(rings));
        Assert.True(await Task.WhenAny(triangulation, Task.Delay(TimeSpan.FromSeconds(60))) == triangulation,
            "the trim triangulation did not finish in 60 s");
        var polygons = await triangulation;

        // Not null: the triangulation stayed within the default budget.
        Assert.NotNull(polygons);
        double expected = PolygonArea(rings[0]) - rings.Skip(1).Sum(PolygonArea);
        Assert.Equal(expected, polygons.Sum(PolygonArea), 9);
        var vertices = polygons.SelectMany(polygon => polygon).Select(point => (point[0], point[1])).ToHashSet();
        Assert.All(rings.SelectMany(ring => ring), point => Assert.Contains((point[0], point[1]), vertices));
    }

    [Fact]
    public void TrimTriangulation_ClipsARingWhoseVertexCountSquaredExceedsInt32()
    {
        // The parabola and its closing chord form a convex ring with no collinear vertices to simplify.
        const int count = 46_341;
        var ring = Enumerable.Range(0, count).Select(index => new[] { (double)index, (double)index * index }).ToList();

        var polygons = GRepParserV2.TriangulateTrimRegions([ring], out bool outOfBudget);

        Assert.False(outOfBudget);
        Assert.NotNull(polygons);
        Assert.Equal(count - 2, polygons.Count);
        Assert.Equal(PolygonArea(ring), polygons.Sum(PolygonArea));
    }

    [Fact]
    public void TrimTriangulation_TellsARunOutBudgetApartFromLoopsThatDoNotTriangulate()
    {
        var rings = PerforatedTrimRings();

        Assert.Null(GRepParserV2.TriangulateTrimRegions(rings, out bool outOfBudget, new GRepParserV2.TrimWorkBudget(100_000)));
        Assert.True(outOfBudget);
        Assert.NotNull(GRepParserV2.TriangulateTrimRegions(rings, out outOfBudget));
        Assert.False(outOfBudget);
        // A hole that crosses its outer loop does not triangulate, whatever the budget.
        Assert.Null(GRepParserV2.TriangulateTrimRegions(
        [
            [[0, 0], [4, 0], [4, 4], [0, 4]],
            [[3, 1], [5, 1], [5, 3], [3, 3]],
        ], out outOfBudget));
        Assert.False(outOfBudget);
    }

    [Fact]
    public async Task TrimTriangulation_KeepsTheBoundaryAndHolesOfADenseComb()
    {
        // A comb of 2,400 tall notches around one small hole, 9,608 vertices: every tooth crosses the winding test of every
        // ear, and the ears fan out from the base. Before the indexes the default budget ran out on it.
        const int teeth = 2400;
        List<double[]> outer = [[0, 0], [2 * teeth, 0], [2 * teeth, 10]];
        for (int tooth = teeth - 1; tooth >= 0; tooth--)
        {
            outer.Add([2 * tooth + 1.5, 10]);
            outer.Add([2 * tooth + 1.5, 2]);
            outer.Add([2 * tooth + 0.5, 2]);
            outer.Add([2 * tooth + 0.5, 10]);
        }
        outer.Add([0, 10]);
        List<List<double[]>> rings = [outer, [[0.1, 0.1], [0.2, 0.1], [0.2, 0.2], [0.1, 0.2]]];

        bool outOfBudget = false;
        var triangulation = Task.Run(() => GRepParserV2.TriangulateTrimRegions(rings, out outOfBudget));
        Assert.True(await Task.WhenAny(triangulation, Task.Delay(TimeSpan.FromSeconds(60))) == triangulation,
            "the trim triangulation did not finish in 60 s");
        var polygons = await triangulation;

        Assert.False(outOfBudget);
        Assert.NotNull(polygons);
        Assert.Equal(PolygonArea(outer) - PolygonArea(rings[1]), polygons.Sum(PolygonArea), 6);
        // The edges no two polygons share are the boundary: exactly the edges of the outer loop and of the hole.
        static ((double, double), (double, double)) Key(double[] first, double[] second) =>
            first[0] < second[0] || first[0] == second[0] && first[1] < second[1]
                ? ((first[0], first[1]), (second[0], second[1])) : ((second[0], second[1]), (first[0], first[1]));
        static IEnumerable<((double, double), (double, double))> Edges(List<double[]> ring) =>
            ring.Select((point, index) => Key(point, ring[(index + 1) % ring.Count]));
        var boundary = polygons.SelectMany(Edges).GroupBy(edge => edge).Where(group => group.Count() == 1)
            .Select(group => group.Key).ToHashSet();
        Assert.True(boundary.SetEquals(rings.SelectMany(Edges)), "the boundary differs from the outer loop and the hole");
    }

    [Fact]
    public void CoplanarRingClassification_SeparatesDisjointRegionsFromHoles()
    {
        var outer = new List<double[]>
        {
            new[] { 0d, 0, 0 }, new[] { 4d, 0, 0 },
            new[] { 4d, 4, 0 }, new[] { 0d, 4, 0 },
        };
        var hole = new List<double[]>
        {
            new[] { 1d, 1, 0 }, new[] { 1d, 2, 0 },
            new[] { 2d, 2, 0 }, new[] { 2d, 1, 0 },
        };
        var disjoint = new List<double[]>
        {
            new[] { 5d, 0, 0 }, new[] { 6d, 0, 0 },
            new[] { 6d, 1, 0 }, new[] { 5d, 1, 0 },
        };

        var regions = GRepParserV2.ClassifyCoplanarRings([hole, disjoint, outer]);

        Assert.Equal(2, regions.Count);
        var main = Assert.Single(regions, region => ReferenceEquals(region.Outer, outer));
        Assert.Same(hole, Assert.Single(main.Holes));
        Assert.Contains(regions, region => ReferenceEquals(region.Outer, disjoint)
            && region.Holes.Count == 0);
    }

    [Fact]
    public void ARingWalkedAsAHoleIsOneThroughRoundingNoiseAndKeepsItsOwnPoints()
    {
        List<double[]> outer = [[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0]];
        List<double[]> inner = [[1, 1, 1e-15], [1, 9, 1e-15], [10.01, 5, 1e-15]];

        var region = Assert.Single(GRepParserV2.ClassifyCoplanarRings([outer, inner],
            againstFileWalk: new HashSet<List<double[]>>(ReferenceEqualityComparer.Instance)));

        Assert.Contains(Assert.Single(region.Holes), point => point[0] == 10 && point[1] == 5);
        // the loop as read is also the face's source loop
        Assert.Contains(inner, point => point[0] == 10.01);
    }

    // One planar face in the plane z = 0 with two loops: a square walked as the file walks an outer boundary, and a triangle
    // whose corner (1.01, 0) lies outside the square, as a chord of a circle nearly touching it can leave a point of the other
    // circle. The first edge of the inner loop names the face on its second side, so it is stored against the walk.
    private static GRepData ParseFaceWithNearlyTouchingLoop(bool innerWalkedAsHole)
    {
        var parser = typeof(GRepParserV2);
        var curType = parser.GetNestedType("Cur", BindingFlags.NonPublic)!;
        var edgeType = parser.GetNestedType("EdgeRec", BindingFlags.NonPublic)!;
        var uvType = parser.GetNestedType("EdgeUV", BindingFlags.NonPublic)!;
        var surfType = parser.GetNestedType("SurfaceRec", BindingFlags.NonPublic)!;
        var surfKindType = parser.GetNestedType("SurfKind", BindingFlags.NonPublic)!;
        var loopType = parser.GetNestedType("SpaceEdgeLoopRec", BindingFlags.NonPublic)!;

        object cur = Activator.CreateInstance(curType, nonPublic: true)!;
        void Set(object target, string field, object? value) =>
            target.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);
        T Get<T>(string field) => (T)curType.GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cur)!;

        var surface = Activator.CreateInstance(surfType)!;
        Set(surface, "Kind", Enum.Parse(surfKindType, "Plane"));
        Set(surface, "O", new[] { 0.0, 0, 0 });
        Set(surface, "X", new[] { 1.0, 0, 0 });
        Set(surface, "Y", new[] { 0.0, 1, 0 });
        Set(surface, "Z", new[] { 0.0, 0, 1 });
        Set(surface, "Env", new[] { -1.0, -1.0, 1.0, 1.0 });

        var edges = (System.Collections.IList)curType.GetField("Edges")!.GetValue(cur)!;
        // An edge of face 10 takes its points in the order it stores them, on the side that names the face.
        void AddEdge(uint handle, bool secondSide, uint next, uint prev, params (double U, double V)[] points)
        {
            object Uv((double U, double V) point)
            {
                object uv = Activator.CreateInstance(uvType)!;
                Set(uv, secondSide ? "UB" : "UA", point.U);
                Set(uv, secondSide ? "VB" : "VA", point.V);
                return uv;
            }

            object edge = Activator.CreateInstance(edgeType)!;
            Set(edge, "Handle", handle);
            Set(edge, secondSide ? "FaceB" : "FaceA", 10u);
            Set(edge, secondSide ? "FaceA" : "FaceB", 20u);
            Set(edge, secondSide ? "NextB" : "NextA", next);
            Set(edge, secondSide ? "PrevB" : "PrevA", prev);
            Set(edge, "Flags", (byte)6);
            Set(edge, "HasEndpoints", true);
            Set(edge, "Start", Uv(points[0]));
            Set(edge, "EndP", Uv(points[^1]));
            var interior = (System.Collections.IList)edgeType.GetField("Interior")!.GetValue(edge)!;
            foreach (var point in points[1..^1]) interior.Add(Uv(point));
            edges.Add(edge);
        }

        AddEdge(201, false, 202, 101, (-1, -1), (1, -1), (1, 1));
        AddEdge(202, false, 101, 201, (1, 1), (-1, 1), (-1, -1));
        (double, double) right = (1.01, 0), low = (-0.9, -0.9), high = (-0.9, 0.9);
        if (innerWalkedAsHole)
        {
            AddEdge(203, true, 204, 102, low, right);
            AddEdge(204, false, 102, 203, low, high, right);
        }
        else
        {
            AddEdge(203, true, 204, 102, low, high, right);
            AddEdge(204, false, 102, 203, low, right);
        }

        Set(cur, "RootTightBoundingBox", new[] { -1.02, -1.02, 0.0, 1.02, 1.02, 0.0 });
        Get<List<(ushort Cls, int V)>>("Queue").AddRange([(1976, 3), (2092, 7), (1589, 10), (1254, 101), (1254, 102)]);
        Get<List<(int ParentQueueIndex, string Field)>>("QueueLinks").AddRange(
            [(-1, "m_subNodes"), (-1, "m_subNodes"), (1, "m_pFaces"), (2, "m_pFirstLoop"), (3, "m_nextLoop")]);
        var ginfo = Get<FastMap<int, (int, int, int, uint)>>("ObjectGInfo");
        ginfo[3] = (0, 0, -1, 0x00088004u);
        ginfo[7] = (0, 0, -1, 0x0008C004u);
        ginfo[10] = (0, 0, -1, 0x00088204u);
        Get<List<uint>>("FaceOrder").Add(10u);
        (new MapByReflection(curType.GetField("DirectSurfaceByFace")!.GetValue(cur)!)).Add(10u, surface);
        Get<FastMap<uint, bool>>("FaceHasFirstLoop")[10] = true;
        Get<HashSet<int>>("LastLoops").Add(4);
        var loops = new MapByReflection(curType.GetField("SpaceEdgeLoops")!.GetValue(cur)!);
        foreach (var (index, next, prev) in new (int, uint, uint)[] { (3, 201, 202), (4, 203, 204) })
        {
            object loop = Activator.CreateInstance(loopType, nonPublic: true)!;
            Set(loop, "Face", 10u);
            Set(loop, "Next", next);
            Set(loop, "Prev", prev);
            loops.Add(index, loop);
        }

        var build = parser.GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        return Assert.IsType<GRepData>(build.Invoke(null, [cur, false, false, false, false, Enum.ToObject(parser.GetNestedType("BodyMeasure", BindingFlags.NonPublic)!, 0)]));
    }

    [Fact]
    public void ALoopTheFileWalksAsAHoleIsOneEvenWithAPointOutsideTheOuterPolygon()
    {
        var face = Assert.Single(ParseFaceWithNearlyTouchingLoop(innerWalkedAsHole: true).Faces);

        Assert.Equal(4, face.Vertices!.Count);
        Assert.Equal(3, Assert.Single(face.InnerVertices!).Count);
    }

    // A hole that reaches over the boundary leaves the triangulation more area than the face has, and the face is refused.
    [Fact]
    public void AHoleWithAPointOutsideTheOuterPolygonIsKeptWithinItAndTheFaceIsDrawn()
    {
        var grep = ParseFaceWithNearlyTouchingLoop(innerWalkedAsHole: true);

        var face = Assert.Single(ElementBuilder.BuildGeometryData(grep)!.Faces);

        Assert.True(RvtIO.Meshes.ElementMeshes.AppendFace(face, new RvtIO.Meshes.ElementMeshes.MeshBuilder(0)));
    }

    [Fact]
    public void ALoopWalkedAsTheOuterOneWithAPointOutsideItStaysASeparateRegion() =>
        Assert.Equal(2, ParseFaceWithNearlyTouchingLoop(innerWalkedAsHole: false).Faces.Count);

    [Fact]
    public void ExactClosedShell_RequiresEveryPolygonEdgeTwice()
    {
        double[][] p =
        [
            [0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0],
            [0, 0, 1], [1, 0, 1], [1, 1, 1], [0, 1, 1],
        ];
        var faces = new List<GRepFace>
        {
            new() { Vertices = [p[0], p[3], p[2], p[1]] },
            new() { Vertices = [p[4], p[5], p[6], p[7]] },
            new() { Vertices = [p[0], p[1], p[5], p[4]] },
            new() { Vertices = [p[1], p[2], p[6], p[5]] },
            new() { Vertices = [p[2], p[3], p[7], p[6]] },
            new() { Vertices = [p[3], p[0], p[4], p[7]] },
        };

        Assert.True(GRepParserV2.IsExactClosedShell(faces, [0, 1, 2, 3, 4, 5]));
        Assert.False(GRepParserV2.IsExactClosedShell(faces, [0, 1, 2, 3, 4]));

        // an index that is no face makes the shell open, wherever it stands
        Assert.False(GRepParserV2.IsExactClosedShell(faces, [0, 1, 2, 3, 4, 5, 6]));
        Assert.False(GRepParserV2.IsExactClosedShell(faces, [-1, 0, 1, 2, 3, 4, 5]));
        // a face with no ring adds no edge
        faces.Add(new GRepFace());
        Assert.True(GRepParserV2.IsExactClosedShell(faces, [0, 1, 2, 3, 4, 5, 6]));
        // a ring of two points makes the shell open
        faces.Add(new GRepFace { Vertices = [p[0], p[1], p[2]], InnerVertices = [[p[4], p[5]]] });
        Assert.False(GRepParserV2.IsExactClosedShell(faces, [0, 1, 2, 3, 4, 5, 7]));
    }

    [Fact]
    public void ExactClosedShell_CountsTheEdgesOfTheHoles()
    {
        double[] a = [0, 0, 0], b = [4, 0, 0], c = [4, 4, 0], d = [0, 4, 0], e = [1, 1, 0], f = [2, 1, 0], g = [1, 2, 0];
        var faces = new List<GRepFace>
        {
            new() { Vertices = [a, b, c, d], InnerVertices = [[e, g, f]] },
            new() { Vertices = [d, c, b, a], InnerVertices = [[f, g, e]] },
            new() { Vertices = [d, c, b, a] },
        };

        Assert.True(GRepParserV2.IsExactClosedShell(faces, [0, 1]));
        Assert.False(GRepParserV2.IsExactClosedShell(faces, [0, 2]));
    }

    [Fact]
    public void SerializedFaceTopology_ClosesCurvedTessellationAcrossCoordinateRoundoff()
    {
        double next = Math.BitIncrement(1.0);
        var faces = new List<GRepFace>
        {
            new() { Vertices = [[0, 0, 0], [1, 0, 0], [1, 1, 0]] },
            new() { Vertices = [[0, 0, 0], [next, 1, 0], [0, 1, 0]] },
            new() { Vertices = [[0, 0, 0], [1, 0, 0], [0, 0, 1]] },
            new() { Vertices = [[0, 0, 0], [0, 1, 0], [0, 0, 1]] },
        };

        var solids = GRepParserV2.BuildTopologicalSolids(
            faces, [10, 10, 20, 30], [(10u, 20u), (20u, 30u), (30u, 10u)]);

        Assert.True(Assert.Single(solids).IsClosed);
    }

    [Fact]
    public void SerializedFaceTopology_PreservesIndependentSolids()
    {
        var faces = Enumerable.Range(0, 8)
            .Select(index => new GRepFace
            {
                Vertices = [[index, 0, 0], [index, 1, 0], [index, 0, 1]],
            })
            .ToList();

        var solids = GRepParserV2.BuildTopologicalSolids(faces,
            [1, 2, 3, 4, 11, 12, 13, 14],
            [(1u, 2u), (2u, 3u), (3u, 4u), (4u, 1u),
             (11u, 12u), (12u, 13u), (13u, 14u), (14u, 11u)]);

        Assert.Equal(2, solids.Count);
        Assert.All(solids, solid => Assert.True(solid.IsClosed));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(99u)]
    [InlineData(uint.MaxValue)]
    public void SerializedFaceTopology_AnEdgeToAMissingOrInvalidFaceOpensOnlyItsOwnSolid(uint missing)
    {
        var faces = Enumerable.Range(0, 8).Select(_ => new GRepFace()).ToList();
        var solids = GRepParserV2.BuildTopologicalSolids(faces,
            [1, 2, 3, 4, 11, 12, 13, 14],
            [(1u, 2u), (2u, 3u), (3u, 4u), (4u, 1u), (missing, 4u),
             (11u, 12u), (12u, 13u), (13u, 14u), (14u, 11u)]);

        Assert.Collection(solids,
            open => { Assert.Equal([0, 1, 2, 3], open.FaceIndices); Assert.False(open.IsClosed); },
            closed => { Assert.Equal([4, 5, 6, 7], closed.FaceIndices); Assert.True(closed.IsClosed); });
    }

    [Fact]
    public void SerializedFaceTopology_HandlesALongChainOfFaceUnions()
    {
        const int count = 8192;
        uint[] handles = Enumerable.Range(1, count).Select(i => (uint)i).ToArray();
        GRepFace[] faces = Enumerable.Range(0, count).Select(_ => new GRepFace()).ToArray();
        var edges = handles.Zip(handles.Skip(1), (first, second) => (second, first));

        var solid = Assert.Single(GRepParserV2.BuildTopologicalSolids(faces, handles, edges));

        Assert.True(solid.IsClosed);
        Assert.Equal(Enumerable.Range(0, count), solid.FaceIndices);
    }

    [Theory]
    [InlineData(0x00088204u, true)]
    [InlineData(0x00288204u, false)]
    [InlineData(0x04088004u, false)]
    [InlineData(0x40088204u, false)]
    public void PhysicalBodySurface_UsesSerializedGInfoState(uint flags, bool expected)
    {
        Assert.Equal(expected, GRepParserV2.IsPhysicalBodySurface(flags));
    }

    [Theory]
    [InlineData(2038, false, 0x40088E04u, 0x00088E04u)]
    [InlineData(1589, false, 0x40088204u, 0x40088204u)]
    [InlineData(1589, true, 0x40088204u, 0x00088204u)]
    [InlineData(2038, false, 0x04088E04u, 0x04088E04u)]
    public void NodeSurfaceFlags_ClearsTheModelBitOnlyWhereItIsNotEvidence(int nodeClass, bool spaceBoundary, uint flags, uint expected)
    {
        Assert.Equal(expected, GRepParserV2.NodeSurfaceFlags(nodeClass, spaceBoundary, flags));
    }

    [Fact]
    public void FacetedTopology0_EndsAfterFacetArray()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0); // normalsFlag
            writer.Write(0.0f); writer.Write(0.0f); writer.Write(1.0f); // common normal
            writer.Write(0u); // no per-point normals
            writer.Write(3u);
            writer.Write(0.0f); writer.Write(0.0f); writer.Write(0.0f);
            writer.Write(1.0f); writer.Write(0.0f); writer.Write(0.0f);
            writer.Write(0.0f); writer.Write(1.0f); writer.Write(0.0f);
            writer.Write(1u);
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)2);
        }
        byte[] data = stream.ToArray();

        Assert.True(GRepParserV2.TryDecodeFacetedTopology(data, 0, data.Length,
            hasEdgeVisibility: false, ownerQueueIndex: 7,
            out var mesh, out bool valid, out int consumed));
        Assert.True(valid);
        Assert.Equal(data.Length, consumed);
        Assert.Equal(7, mesh.OwnerQueueIndex);
        Assert.Equal(3, mesh.Points.Count);
        Assert.Equal((0, 1, 2), Assert.Single(mesh.Triangles));

        Assert.False(GRepParserV2.TryDecodeFacetedTopology(data, 0, data.Length,
            hasEdgeVisibility: true, ownerQueueIndex: 7,
            out _, out _, out _));
    }

    [Fact]
    public void NurbSplinePayload_ConsumesInlineHomogeneousControlPoints()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0.0); writer.Write(1.0); // end parameters
            writer.Write(3);                     // degree
            writer.Write((byte)0); writer.Write((byte)0); // closed, rational
            writer.Write(5u);
            for (int point = 0; point < 5; point++)
            {
                writer.Write(1.0); // homogeneous weight
                writer.Write((double)point);
                writer.Write((double)(point * point));
                writer.Write(0.0);
            }
            writer.Write(9u);
            foreach (double knot in new[] { 0d, 0d, 0d, 0d, 0.5, 1d, 1d, 1d, 1d })
                writer.Write(knot);
        }
        byte[] data = stream.ToArray();

        Assert.True(GRepParserV2.TryDecodeNurbSplinePayload(
            data, 0, data.Length, out var curve, out int consumed));
        Assert.Equal(data.Length, consumed);
        Assert.Equal([0, 0, 0], curve.Eval(0));
        Assert.Equal([4, 16, 0], curve.Eval(1));
    }

    [Fact]
    public void NurbSplineEvaluation_AppliesSerializedRationalWeights()
    {
        double middleWeight = Math.Sqrt(0.5);
        var controls = new List<GRepParserV2.NurbControlPoint>
        {
            new() { Weight = 1, Point = [1, 0, 0] },
            new() { Weight = middleWeight, Point = [1, 1, 0] },
            new() { Weight = 1, Point = [0, 1, 0] },
        };

        var point = GRepParserV2.EvaluateNurbSpline(
            0.5, 2, closed: false, rational: true,
            controls, [0, 0, 0, 1, 1, 1]);

        Assert.Equal(Math.Sqrt(0.5), point[0], 12);
        Assert.Equal(Math.Sqrt(0.5), point[1], 12);
        Assert.Equal(0, point[2]);
    }

    [Fact]
    public void RuledSurfaceSampling_RefinesDecodedNurbGuide()
    {
        double middleWeight = Math.Sqrt(0.5);
        var curve = new GRepParserV2.ArcRec
        {
            T0 = 0,
            T1 = 1,
            NurbDegree = 2,
            NurbRational = true,
            NurbControlPoints =
            [
                new() { Weight = 1, Point = [1, 0, 0] },
                new() { Weight = middleWeight, Point = [1, 1, 0] },
                new() { Weight = 1, Point = [0, 1, 0] },
            ],
            NurbKnots = [0, 0, 0, 1, 1, 1],
        };
        var surface = new GRepParserV2.SurfaceRec { ProfileHandle = 42 };

        var samples = GRepParserV2.RuledParameterSamples(
            surface, new Dictionary<uint, GRepParserV2.ArcRec> { [42] = curve },
            [(0, 0, 1, 0)], 0, 1);

        Assert.NotNull(samples);
        Assert.True(samples.Count > 2);
        Assert.Contains(0.5, samples);
    }

    [Fact]
    public void NurbSplinePayload_RejectsKnotCountThatViolatesDegreeContract()
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0.0); writer.Write(1.0);
            writer.Write(2);
            writer.Write((byte)0); writer.Write((byte)0);
            writer.Write(3u);
            for (int point = 0; point < 3; point++)
                for (int component = 0; component < 4; component++) writer.Write(1.0);
            writer.Write(5u); // degree 2 with 3 controls requires 6 knots
            for (int knot = 0; knot < 5; knot++) writer.Write((double)knot);
        }
        byte[] data = stream.ToArray();

        Assert.False(GRepParserV2.TryDecodeNurbSplinePayload(
            data, 0, data.Length, out _));
    }

    [Fact]
    public void FaceCycles_KeepExteriorAndBridgeConnectedOpening()
    {
        double[][] outer =
        [
            [0, 0, 0], [4, 0, 0], [4, 4, 0], [0, 4, 0],
        ];
        double[][] hole =
        [
            [1, 1, 0], [2, 1, 0], [2, 2, 0], [1, 2, 0],
        ];
        var edges = RingEdges(outer).Concat(RingEdges(hole)).ToList();
        edges.Add((outer[0], hole[0])); // serialized non-cyclic topology bridge

        var rings = GRepParserV2.OrderRingsW(edges, includeContainingCycles: true);

        Assert.Equal(2, rings.Count);
        Assert.Equal(16, PolygonArea(rings[0]));
        Assert.Equal(1, PolygonArea(rings[1]));
    }

    [Fact]
    public void SectionCycles_SelectCompositeExteriorOverSubdivisionChord()
    {
        double[][] outer =
        [
            [0, 0, 0], [4, 0, 0], [4, 4, 0], [0, 4, 0],
        ];
        var edges = RingEdges(outer).ToList();
        edges.Add((outer[0], outer[2]));

        var rings = GRepParserV2.OrderRingsW(edges,
            preferLargestCyclePerComponent: true);

        Assert.Single(rings);
        Assert.Equal(16, PolygonArea(rings[0]));
    }

    // A trim loop that touches itself, as that of a half cone which cuts the corners of a nut: it meets the cap at the middle
    // of each side.
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void UvRings_KeepEveryLobeOfALoopThatTouchesItself(double cap)
    {
        double tip = 1 - cap;
        (double, double)[][] lobes =
        [
            [(0, cap), (0.5, tip), (1, cap)],
            [(1, cap), (1.5, tip), (2, cap)],
            [(2, cap), (2.5, tip), (3, cap)],
        ];

        var rings = new GRepParserV2.RingGraph().OrderUvRings([.. lobes.SelectMany(UvEdges)]);

        Assert.Equal(3, rings.Count);
        Assert.All(rings, ring => Assert.Equal(0.5, Math.Abs(PolygonArea(ring)), 12));
    }

    [Fact]
    public void UvRings_KeepAHoleInsideOneOfTheLoopsThatTouch()
    {
        (double, double)[][] loops =
        [
            [(0, 1), (0.5, 0), (1, 1)],
            [(1, 1), (1.5, 0), (2, 1)],
            [(0.4, 0.7), (0.6, 0.7), (0.5, 0.5)],
        ];

        var rings = new GRepParserV2.RingGraph().OrderUvRings([.. loops.SelectMany(UvEdges)]);
        var triangles = GRepParserV2.TriangulateTrimRegions(rings);

        Assert.Equal(3, rings.Count);
        Assert.NotNull(triangles);
        Assert.Equal(1 - 0.02, triangles.Sum(triangle => Math.Abs(PolygonArea(triangle))), 9);
    }

    // The trim triangulation takes no hole that touches the loop around it: such loops are read as before.
    [Fact]
    public void UvRings_TakeOneLoopWhereAHoleTouchesTheLoopAroundIt()
    {
        (double, double)[] outer = [(0, 0), (4, 0), (4, 4), (0, 4)], hole = [(0, 0), (2, 1), (1, 2)];

        var rings = new GRepParserV2.RingGraph().OrderUvRings([.. UvEdges(outer), .. UvEdges(hole)]);

        Assert.Equal(1.5, Math.Abs(PolygonArea(Assert.Single(rings))), 12);
    }

    // Loops that share a side are not loops of one face that touch: the smallest one is kept, as before.
    [Fact]
    public void UvRings_TakeOneLoopOfLoopsThatShareASide()
    {
        (double, double)[] square = [(0, 0), (2, 0), (2, 2), (0, 2)];

        var rings = new GRepParserV2.RingGraph().OrderUvRings([.. UvEdges(square), (0, 0, 2, 2)]);

        Assert.Equal(2, Math.Abs(PolygonArea(Assert.Single(rings))), 12);
    }

    // Two loops that meet at two points enclose an opening between them. Only the loops the file stores tell the three apart, and
    // only when they account for every edge: else the smallest one is kept, as before.
    [Theory]
    [InlineData("1111122222", true)]
    [InlineData(null, false)]
    [InlineData("111112222", false)]
    [InlineData("1111111111", false)]
    [InlineData("1111222222", false)]
    public void UvRings_TakeTheStoredLoopsWhereTwoLoopsMeetTwice(string? storedLoops, bool told)
    {
        (double, double)[] upper = [(0, 0), (2, 1), (4, 0), (4, 3), (0, 3)], lower = [(0, 0), (2, -1), (4, 0), (4, -3), (0, -3)];

        var rings = new GRepParserV2.RingGraph().OrderUvRings([.. UvEdges(upper), .. UvEdges(lower)],
            storedLoops == null ? null : () => [.. storedLoops.Select(loop => loop - '0')]);

        Assert.Equal(told ? [10, 10] : [4], rings.Select(ring => Math.Round(Math.Abs(PolygonArea(ring)), 9)));
    }
    // The stored direction of the trim edges and the winding of the loops that triangulate a trim with a hole follow neither the
    // sense of the face nor each other: the patches must come out wound by the sense alone. Counter-clockwise in (u, v) puts the
    // normal on the side of the surface normal, clockwise on the other.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TessellateCylinder_WindsEveryPatchBySenseOfTheFace(bool clockwise, bool reverseStoredLoops)
    {
        var surface = new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Cylinder, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], R = 1,
        };
        double quarter = Math.PI / 2;
        // The square patch of a quarter of the cylinder, with a hole in it when asked for.
        (double, double)[] outer = [(0, 0), (quarter / 2, 0), (quarter, 0), (quarter, 2), (quarter / 2, 2), (0, 2)];
        (double, double)[] hole = [(0.5, 0.5), (1.0, 0.5), (1.0, 1.5), (0.5, 1.5)];

        foreach (bool withHole in new[] { false, true })
        {
            var loops = withHole ? new[] { outer, hole } : new[] { outer };
            var edges = loops.SelectMany(loop => UvEdges(reverseStoredLoops ? [.. Enumerable.Reverse(loop)] : loop)).ToList();

            var patches = GRepParserV2.TessellateCylinder(new GRepParserV2.RingGraph(), surface, edges, edges,
                hasAuthoredTrim: true, clockwise: clockwise).ToList();

            Assert.NotEmpty(patches);
            Assert.All(patches, patch => Assert.Equal(clockwise, RadialSide(patch) < 0));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TessellateRevolution_WindsEveryPatchBySenseOfTheFace(bool clockwise, bool reverseStoredLoops)
    {
        // The unit sphere: a point of it is its own outward normal.
        var profile = new GRepParserV2.ArcRec { C = [0, 0, 0], X = [0, 0, -1], Y = [1, 0, 0], R = 1 };
        var surface = new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Rev, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1],
        };
        (double, double)[] outer = [(0, 0.6), (0.4, 0.6), (0.8, 0.6), (0.8, 1.4), (0.4, 1.4), (0, 1.4)];
        (double, double)[] hole = [(0.2, 0.9), (0.6, 0.9), (0.6, 1.1), (0.2, 1.1)];

        foreach (bool withHole in new[] { false, true })
        {
            var loops = withHole ? new[] { outer, hole } : new[] { outer };
            var edges = loops.SelectMany(loop => UvEdges(reverseStoredLoops ? [.. Enumerable.Reverse(loop)] : loop)).ToList();

            var patches = GRepParserV2.TessellateRevolution(new GRepParserV2.RingGraph(), surface, profile, edges, edges,
                hasAuthoredTrim: true, clockwise: clockwise).ToList();

            Assert.NotEmpty(patches);
            Assert.All(patches, patch => Assert.Equal(clockwise, RadialSide(patch) < 0));
        }
    }

    // Without a sense the patches keep the winding of the trim, as before.
    [Fact]
    public void TessellateCylinder_KeepsTheWindingOfTheTrimWhenTheFaceHasNoSense()
    {
        var surface = new GRepParserV2.SurfaceRec
        {
            Kind = GRepParserV2.SurfKind.Cylinder, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1], R = 1,
        };
        (double, double)[] ring = [(0, 0), (0.5, 0), (0.5, 1), (0, 1)];

        double counterClockwise = RadialSide(GRepParserV2.TessellateCylinder(new GRepParserV2.RingGraph(), surface,
            [.. UvEdges(ring)], [.. UvEdges(ring)], hasAuthoredTrim: true).First());
        double clockwise = RadialSide(GRepParserV2.TessellateCylinder(new GRepParserV2.RingGraph(), surface,
            [.. UvEdges([.. Enumerable.Reverse(ring)])], [.. UvEdges([.. Enumerable.Reverse(ring)])], hasAuthoredTrim: true).First());

        Assert.True(counterClockwise * clockwise < 0);
    }

    /// <summary>Positive when the Newell normal of the polygon points away from the z axis at its middle, negative when towards it
    /// (for a unit sphere the same as away from the origin).</summary>
    private static double RadialSide(List<double[]> polygon)
    {
        double nx = 0, ny = 0, nz = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            nx += (a[1] - b[1]) * (a[2] + b[2]);
            ny += (a[2] - b[2]) * (a[0] + b[0]);
            nz += (a[0] - b[0]) * (a[1] + b[1]);
        }
        double cx = polygon.Average(p => p[0]), cy = polygon.Average(p => p[1]), cz = polygon.Average(p => p[2]);
        return nx * cx + ny * cy + nz * cz;
    }

    private static IEnumerable<(double U1, double V1, double U2, double V2)> UvEdges((double U, double V)[] ring) =>
        ring.Select((point, i) => (point.U, point.V, ring[(i + 1) % ring.Length].U, ring[(i + 1) % ring.Length].V));

    [Fact]
    public void OrderRings_PreservesBoundarySampleInDistinctIfcPrecisionBin()
    {
        const double sampleOffsetFeet = 4e-5;
        double[][] ring =
        [
            [0, 0, 0], [sampleOffsetFeet, 0, 0], [1, 0, 0],
            [1, 1, 0], [0, 1, 0],
        ];

        var rings = GRepParserV2.OrderRingsW(RingEdges(ring).ToList());

        var result = Assert.Single(rings);
        Assert.Equal(5, result.Count);
        Assert.Contains(result, point => point[0] == sampleOffsetFeet && point[1] == 0);
    }

    private static IEnumerable<(double[] A, double[] B)> RingEdges(IReadOnlyList<double[]> ring)
    {
        for (int i = 0; i < ring.Count; i++)
            yield return (ring[i], ring[(i + 1) % ring.Count]);
    }

    private static double PolygonArea(IReadOnlyList<double[]> ring)
    {
        double twiceArea = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            twiceArea += a[0] * b[1] - b[0] * a[1];
        }
        return Math.Abs(twiceArea) / 2;
    }

    [Fact]
    public void CurvedFaceWithCompleteLoops_IgnoresDetachedPreCutEdgesBesideMappedInstance()
    {
        var parsed = ParseCutCylinderBesideMappedInstance();

        Assert.Empty(parsed.Instances);
        Assert.NotNull(parsed.NodeMeasures);
        var measure = Assert.Single(parsed.NodeMeasures);
        Assert.Equal(2, measure.Node);
        Assert.InRange(measure.Volume, 6.2, 6.3);
        var meshNode = Assert.Single(parsed.MeshNodes!);
        Assert.NotNull(meshNode.SourceMeasures);
    }

    // The two caps wind opposite ways here, whatever the flags say; the flags alone decide which one faces down.
    [Theory]
    [InlineData(0u, 0u, 3, 7)]   // as the surfaces are laid: face 10 faces down, face 11 up
    [InlineData(2u, 2u, 7, 3)]   // both faces flipped against their surfaces
    public void HorizontalCapsFaceTheWayTheirFlagsSayWhateverTheirRingsWind(
        uint flags10, uint flags11, double bottom, double top)
    {
        var parsed = ParseCutCylinderBesideMappedInstance(new() { [10] = flags10, [11] = flags11 });
        // an area of its own marks each cap
        var marked = parsed with
        {
            Faces = parsed.Faces.Select(face => face.SourceFace == 10 ? face with { QuadratureArea = 3 }
                : face.SourceFace == 11 ? face with { QuadratureArea = 7 } : face).ToList(),
        };

        Assert.Equal(bottom, WideSolidQuantities.HorizontalArea(marked, bottom: true));
        Assert.Equal(top, WideSolidQuantities.HorizontalArea(marked, bottom: false));
    }

    private static GRepData ParseCutCylinderBesideMappedInstance(Dictionary<uint, uint>? faceFlags = null)
    {
        var parser = typeof(GRepParserV2);
        var curType = parser.GetNestedType("Cur", BindingFlags.NonPublic)!;
        var edgeType = parser.GetNestedType("EdgeRec", BindingFlags.NonPublic)!;
        var uvType = parser.GetNestedType("EdgeUV", BindingFlags.NonPublic)!;
        var surfType = parser.GetNestedType("SurfaceRec", BindingFlags.NonPublic)!;
        var surfKindType = parser.GetNestedType("SurfKind", BindingFlags.NonPublic)!;
        var instType = parser.GetNestedType("InstanceRec", BindingFlags.NonPublic)!;
        var loopType = parser.GetNestedType("SpaceEdgeLoopRec", BindingFlags.NonPublic)!;

        object cur = Activator.CreateInstance(curType, nonPublic: true)!;
        void Set(object target, string field, object? value) =>
            target.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);
        T Get<T>(string field) => (T)curType.GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cur)!;

        object MakeUv(double ua, double va, double ub, double vb)
        {
            object uv = Activator.CreateInstance(uvType)!;
            Set(uv, "UA", ua); Set(uv, "VA", va);
            Set(uv, "UB", ub); Set(uv, "VB", vb);
            return uv;
        }

        object MakeSurface(string kind, double z, double r, byte orient)
        {
            object s = Activator.CreateInstance(surfType)!;
            Set(s, "Kind", Enum.Parse(surfKindType, kind));
            Set(s, "O", new[] { 0.0, 0.0, z });
            Set(s, "X", new[] { 1.0, 0.0, 0.0 });
            Set(s, "Y", new[] { 0.0, 1.0, 0.0 });
            Set(s, "Z", new[] { 0.0, 0.0, 1.0 });
            Set(s, "R", r);
            Set(s, "Orient", orient);
            Set(s, "Env", kind == "Cylinder" ? new[] { 0.0, 0.0, 2 * Math.PI, 2.0 } : new[] { -1.0, -1.0, 1.0, 1.0 });
            return s;
        }

        object MakeEdge(uint handle, uint faceA, uint faceB, uint nextA, uint prevA, uint nextB, uint prevB,
            double uStart, double uEnd, double vConst)
        {
            object e = Activator.CreateInstance(edgeType)!;
            Set(e, "Handle", handle);
            Set(e, "FaceA", faceA); Set(e, "FaceB", faceB);
            Set(e, "NextA", nextA); Set(e, "PrevA", prevA);
            Set(e, "NextB", nextB); Set(e, "PrevB", prevB);
            Set(e, "Flags", (byte)6);
            Set(e, "HasEndpoints", true);
            const int segs = 4;
            // A cap edge (FaceB 10 or 11) runs on the unit circle of that plane; the detached edge keeps its cylinder UVs.
            var pts = Enumerable.Range(0, segs + 1).Select(i =>
            {
                double u = uStart + (uEnd - uStart) * i / segs;
                return faceB is 10 or 11 ? MakeUv(u, vConst, Math.Cos(u), Math.Sin(u)) : MakeUv(u, vConst, u, vConst);
            }).ToList();
            Set(e, "Start", pts[0]);
            Set(e, "EndP", pts[^1]);
            var interior = (System.Collections.IList)e.GetType().GetField("Interior")!.GetValue(e)!;
            for (int i = 1; i < pts.Count - 1; i++) interior.Add(pts[i]);
            return e;
        }

        void AddLoop(int qIdx, uint face, uint nextEdge, uint prevEdge)
        {
            object loop = Activator.CreateInstance(loopType, nonPublic: true)!;
            Set(loop, "Face", face);
            Set(loop, "Next", nextEdge);
            Set(loop, "Prev", prevEdge);
            Set(loop, "Open", (byte)0);
            var dict = new MapByReflection(curType.GetField("SpaceEdgeLoops")!.GetValue(cur)!);
            dict.Add(qIdx, loop);
        }

        // A cylinder cut from height 2.5 to 2: two half faces (12, 14) between the caps (10, 11). The edges of the saved loops end at 2;
        // the detached edges of the surface before the cut stay in the block, both whole sides among them.
        object MakeSide(uint handle, uint faceA, uint faceB, uint nextA, uint prevA, uint nextB, uint prevB,
            double uA, double uB, double vStart, double vEnd)
        {
            object e = MakeEdge(handle, faceA, faceB, nextA, prevA, nextB, prevB, uA, uA, vStart);
            Set(e, "Start", MakeUv(uA, vStart, uB, vStart));
            Set(e, "EndP", MakeUv(uA, vEnd, uB, vEnd));
            ((System.Collections.IList)e.GetType().GetField("Interior")!.GetValue(e)!).Clear();
            return e;
        }

        Set(cur, "RootTightBoundingBox", new[] { -1.0, -1.0, 0.0, 1.0, 1.0, 2.0 });
        var queue = Get<List<(ushort Cls, int V)>>("Queue");
        var links = Get<List<(int ParentQueueIndex, string Field)>>("QueueLinks");
        queue.AddRange([
            (1976, 3),   // 0: root GInstance
            (2092, 7),   // 1: Geometry node 7
            (1589, 10),  // 2: bottom plane
            (1589, 11),  // 3: top plane
            (1589, 12),  // 4: cylinder half 0..pi
            (1589, 14),  // 5: cylinder half pi..2pi
            (1589, 13),  // 6: dead cut-off face
            (1254, 101), // 7: loop bottom
            (1254, 102), // 8: loop top
            (1254, 103), // 9: loop of face 12
            (1254, 104), // 10: loop of face 14
        ]);
        links.AddRange([
            (-1, "m_subNodes"),
            (-1, "m_subNodes"),
            (1, "m_pFaces"),
            (1, "m_pFaces"),
            (1, "m_pFaces"),
            (1, "m_pFaces"),
            (1, "m_pFaces"),
            (2, "m_pFirstLoop"),
            (3, "m_pFirstLoop"),
            (4, "m_pFirstLoop"),
            (5, "m_pFirstLoop"),
        ]);

        var ginfo = Get<FastMap<int, (int, int, int, uint)>>("ObjectGInfo");
        ginfo[3] = (0, 0, -1, 0x00088004u);
        ginfo[7] = (0, 0, -1, 0x0008C004u);
        foreach (int f in new[] { 10, 11, 12, 14 }) ginfo[f] = (0, 0, -1, 0x00088204u);
        ginfo[13] = (0, 0, -1, 0x00008204u);

        Get<List<uint>>("FaceOrder").AddRange([10u, 11u, 12u, 14u, 13u]);
        var direct = new MapByReflection(curType.GetField("DirectSurfaceByFace")!.GetValue(cur)!);
        direct.Add(10u, MakeSurface("Plane", 0.0, 0.0, 0));
        direct.Add(11u, MakeSurface("Plane", 2.0, 0.0, 1));
        direct.Add(12u, MakeSurface("Cylinder", 0.0, 1.0, 1));
        direct.Add(14u, MakeSurface("Cylinder", 0.0, 1.0, 1));
        direct.Add(13u, MakeSurface("Plane", 10.0, 0.0, 1));

        var hasFirst = Get<FastMap<uint, bool>>("FaceHasFirstLoop");
        foreach (uint f in new uint[] { 10, 11, 12, 14 }) hasFirst[f] = true;
        hasFirst[13] = false;
        Get<HashSet<int>>("LastLoops").UnionWith([7, 8, 9, 10]);
        AddLoop(7, 10, 202, 201);
        AddLoop(8, 11, 204, 203);
        AddLoop(9, 12, 201, 206);
        AddLoop(10, 14, 202, 205);

        var edges = (System.Collections.IList)curType.GetField("Edges")!.GetValue(cur)!;
        edges.Add(MakeEdge(201, 12, 10, 205, 103, 101, 202, 0, Math.PI, 0.0));
        edges.Add(MakeEdge(202, 14, 10, 206, 104, 201, 101, Math.PI, 2 * Math.PI, 0.0));
        edges.Add(MakeEdge(203, 14, 11, 205, 206, 102, 204, 2 * Math.PI, Math.PI, 2.0));
        edges.Add(MakeEdge(204, 12, 11, 206, 205, 203, 102, Math.PI, 0.0, 2.0));
        edges.Add(MakeSide(205, 12, 14, 204, 201, 104, 203, Math.PI, Math.PI, 0.0, 2.0));
        edges.Add(MakeSide(206, 14, 12, 203, 202, 103, 204, 2 * Math.PI, 0.0, 0.0, 2.0));
        // Before the cut: two top circles per half, the whole sides and their cut-off ends. None is linked into a loop.
        foreach (uint handle in new uint[] { 301, 302 }) edges.Add(MakeEdge(handle, 12, 13, 0, 0, 0, 0, 0, Math.PI, 2.5));
        foreach (uint handle in new uint[] { 303, 304 }) edges.Add(MakeEdge(handle, 14, 13, 0, 0, 0, 0, Math.PI, 2 * Math.PI, 2.5));
        edges.Add(MakeSide(305, 12, 14, 0, 0, 0, 0, 0.0, 2 * Math.PI, 0.0, 2.5));
        edges.Add(MakeSide(306, 12, 14, 0, 0, 0, 0, Math.PI, Math.PI, 2.5, 0.0));
        edges.Add(MakeSide(307, 12, 14, 0, 0, 0, 0, 0.0, 2 * Math.PI, 2.0, 2.5));
        edges.Add(MakeSide(308, 12, 14, 0, 0, 0, 0, Math.PI, Math.PI, 2.5, 2.0));

        var instances = (System.Collections.IList)curType.GetField("Instances")!.GetValue(cur)!;
        instances.Add(Activator.CreateInstance(instType,
            999, new[] { 1.0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 }, 0)!);

        foreach (var (face, flags) in faceFlags ?? [])
            Get<FastMap<uint, uint>>("FaceFlagsV9")[face] = flags;

        var build = parser.GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        return Assert.IsType<GRepData>(build.Invoke(null, [cur, false, false, false, false, Enum.ToObject(parser.GetNestedType("BodyMeasure", BindingFlags.NonPublic)!, 0)]));
    }

    [Fact]
    public void RuledClosedSolid_MeasuresVolumeWithoutMeasureSourceNodesAndIgnoresDetachedEdges()
    {
        var parser = typeof(GRepParserV2);
        var curType = parser.GetNestedType("Cur", BindingFlags.NonPublic)!;
        var edgeType = parser.GetNestedType("EdgeRec", BindingFlags.NonPublic)!;
        var uvType = parser.GetNestedType("EdgeUV", BindingFlags.NonPublic)!;
        var surfType = parser.GetNestedType("SurfaceRec", BindingFlags.NonPublic)!;
        var surfKindType = parser.GetNestedType("SurfKind", BindingFlags.NonPublic)!;
        var arcType = parser.GetNestedType("ArcRec", BindingFlags.NonPublic)!;
        var loopType = parser.GetNestedType("SpaceEdgeLoopRec", BindingFlags.NonPublic)!;

        object cur = Activator.CreateInstance(curType, nonPublic: true)!;
        void Set(object target, string field, object? value) =>
            target.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);
        T Get<T>(string field) => (T)curType.GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cur)!;

        object MakeUv(double ua, double va, double ub, double vb)
        {
            object uv = Activator.CreateInstance(uvType)!;
            Set(uv, "UA", ua); Set(uv, "VA", va);
            Set(uv, "UB", ub); Set(uv, "VB", vb);
            return uv;
        }

        object MakePlane(double z, byte orient)
        {
            object s = Activator.CreateInstance(surfType)!;
            Set(s, "Kind", Enum.Parse(surfKindType, "Plane"));
            Set(s, "O", new[] { 0.0, 0.0, z });
            Set(s, "X", new[] { 1.0, 0.0, 0.0 });
            Set(s, "Y", new[] { 0.0, 1.0, 0.0 });
            Set(s, "Z", new[] { 0.0, 0.0, 1.0 });
            Set(s, "Orient", orient);
            Set(s, "Env", new[] { -1.0, -1.0, 1.0, 1.0 });
            return s;
        }

        object MakeRuled(uint p1, uint p2)
        {
            object s = Activator.CreateInstance(surfType)!;
            Set(s, "Kind", Enum.Parse(surfKindType, "Ruled"));
            Set(s, "O", new[] { 0.0, 0.0, 0.0 });
            Set(s, "X", new[] { 1.0, 0.0, 0.0 });
            Set(s, "Y", new[] { 0.0, 1.0, 0.0 });
            Set(s, "Z", new[] { 0.0, 0.0, 1.0 });
            Set(s, "Orient", (byte)1);
            Set(s, "ProfileHandle", p1);
            Set(s, "ProfileHandle2", p2);
            Set(s, "Env", new[] { 0.0, 0.0, 1.0, 1.0 });
            return s;
        }

        object MakeArc(double z, double t0, double t1)
        {
            object a = Activator.CreateInstance(arcType)!;
            Set(a, "C", new[] { 0.0, 0.0, z });
            Set(a, "X", new[] { 1.0, 0.0, 0.0 });
            Set(a, "Y", new[] { 0.0, 1.0, 0.0 });
            Set(a, "R", 1.0);
            Set(a, "RY", 1.0);
            Set(a, "T0", t0);
            Set(a, "T1", t1);
            return a;
        }

        object MakeArcEdge(uint handle, uint faceA, uint faceB, uint nextA, uint prevA, uint nextB, uint prevB,
            double uA0, double uA1, double vA, double theta0, double theta1)
        {
            object e = Activator.CreateInstance(edgeType)!;
            Set(e, "Handle", handle);
            Set(e, "FaceA", faceA); Set(e, "FaceB", faceB);
            Set(e, "NextA", nextA); Set(e, "PrevA", prevA);
            Set(e, "NextB", nextB); Set(e, "PrevB", prevB);
            Set(e, "Flags", (byte)6);
            Set(e, "HasEndpoints", true);
            const int segs = 16;
            var pts = Enumerable.Range(0, segs + 1).Select(i =>
            {
                double f = (double)i / segs;
                double t = theta0 + (theta1 - theta0) * f;
                return MakeUv(uA0 + (uA1 - uA0) * f, vA, Math.Cos(t), Math.Sin(t));
            }).ToList();
            Set(e, "Start", pts[0]);
            Set(e, "EndP", pts[^1]);
            var interior = (System.Collections.IList)e.GetType().GetField("Interior")!.GetValue(e)!;
            for (int i = 1; i < pts.Count - 1; i++) interior.Add(pts[i]);
            return e;
        }

        object MakeSeamEdge(uint handle, uint faceA, uint faceB, uint nextA, uint prevA, uint nextB, uint prevB,
            double uA, double vA0, double vA1, double uB, double vB0, double vB1)
        {
            object e = Activator.CreateInstance(edgeType)!;
            Set(e, "Handle", handle);
            Set(e, "FaceA", faceA); Set(e, "FaceB", faceB);
            Set(e, "NextA", nextA); Set(e, "PrevA", prevA);
            Set(e, "NextB", nextB); Set(e, "PrevB", prevB);
            Set(e, "Flags", (byte)6);
            Set(e, "HasEndpoints", true);
            Set(e, "Start", MakeUv(uA, vA0, uB, vB0));
            Set(e, "EndP", MakeUv(uA, vA1, uB, vB1));
            return e;
        }

        void AddLoop(int qIdx, uint face, uint nextEdge, uint prevEdge)
        {
            object loop = Activator.CreateInstance(loopType, nonPublic: true)!;
            Set(loop, "Face", face);
            Set(loop, "Next", nextEdge);
            Set(loop, "Prev", prevEdge);
            Set(loop, "Open", (byte)0);
            (new MapByReflection(curType.GetField("SpaceEdgeLoops")!.GetValue(cur)!)).Add(qIdx, loop);
        }

        Set(cur, "RootTightBoundingBox", new[] { -1.0, -1.0, 0.0, 1.0, 1.0, 2.0 });
        var queue = Get<List<(ushort Cls, int V)>>("Queue");
        var links = Get<List<(int ParentQueueIndex, string Field)>>("QueueLinks");
        queue.AddRange([
            (2092, 7),   // 0: the Geometry node of the faces
            (1589, 10),  // 1: bottom plane
            (1589, 11),  // 2: top plane
            (1589, 12),  // 3: ruled half 1
            (1589, 13),  // 4: ruled half 2
            (1254, 101), // 5: loop bottom
            (1254, 102), // 6: loop top
            (1254, 103), // 7: loop ruled 1
            (1254, 104), // 8: loop ruled 2
        ]);
        links.AddRange([
            (-1, "m_subNodes"),
            (0, "m_pFaces"),
            (0, "m_pFaces"),
            (0, "m_pFaces"),
            (0, "m_pFaces"),
            (1, "m_pFirstLoop"),
            (2, "m_pFirstLoop"),
            (3, "m_pFirstLoop"),
            (4, "m_pFirstLoop"),
        ]);

        var ginfo = Get<FastMap<int, (int, int, int, uint)>>("ObjectGInfo");
        ginfo[7] = (0, 0, -1, 0x0008C004u);
        foreach (int f in new[] { 10, 11, 12, 13 }) ginfo[f] = (0, 0, -1, 0x00088204u);

        Get<List<uint>>("FaceOrder").AddRange([10u, 11u, 12u, 13u]);
        var curves = new MapByReflection(curType.GetField("Curves")!.GetValue(cur)!);
        curves.Add(1001u, MakeArc(0.0, 0.0, Math.PI));
        curves.Add(1002u, MakeArc(2.0, 0.0, Math.PI));
        curves.Add(1003u, MakeArc(0.0, Math.PI, 2 * Math.PI));
        curves.Add(1004u, MakeArc(2.0, Math.PI, 2 * Math.PI));

        var direct = new MapByReflection(curType.GetField("DirectSurfaceByFace")!.GetValue(cur)!);
        direct.Add(10u, MakePlane(0.0, 0));
        direct.Add(11u, MakePlane(2.0, 1));
        direct.Add(12u, MakeRuled(1001u, 1002u));
        direct.Add(13u, MakeRuled(1003u, 1004u));

        var hasFirst = Get<FastMap<uint, bool>>("FaceHasFirstLoop");
        hasFirst[10] = true; hasFirst[11] = true; hasFirst[12] = true; hasFirst[13] = true;
        Get<HashSet<int>>("LastLoops").UnionWith([5, 6, 7, 8]);
        AddLoop(5, 10, 202, 201);
        AddLoop(6, 11, 204, 203);
        AddLoop(7, 12, 201, 206);
        AddLoop(8, 13, 202, 205);

        var edges = (System.Collections.IList)curType.GetField("Edges")!.GetValue(cur)!;
        edges.Add(MakeArcEdge(201, 12, 10, 205, 103, 101, 202, 0.0, 1.0, 0.0, 0.0, Math.PI));
        edges.Add(MakeArcEdge(202, 13, 10, 206, 104, 201, 101, 0.0, 1.0, 0.0, Math.PI, 2 * Math.PI));
        edges.Add(MakeArcEdge(203, 12, 11, 206, 205, 102, 204, 1.0, 0.0, 1.0, Math.PI, 0.0));
        edges.Add(MakeArcEdge(204, 13, 11, 205, 206, 203, 102, 1.0, 0.0, 1.0, 2 * Math.PI, Math.PI));
        edges.Add(MakeSeamEdge(205, 12, 13, 203, 201, 104, 204, 1.0, 0.0, 1.0, 0.0, 0.0, 1.0));
        edges.Add(MakeSeamEdge(206, 12, 13, 103, 203, 204, 202, 0.0, 1.0, 0.0, 1.0, 1.0, 0.0));
        // A detached pre-cut edge still names face 99, which the cut removed from the node; it must not open the solid.
        edges.Add(MakeSeamEdge(299, 12, 99, 0, 0, 0, 0, 0.5, 0.0, 1.0, 0.0, 0.0, 1.0));

        var build = parser.GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        var parsed = Assert.IsType<GRepData>(build.Invoke(null, [cur, false, false, false, false, Enum.ToObject(parser.GetNestedType("BodyMeasure", BindingFlags.NonPublic)!, 0)]));

        Assert.NotNull(parsed.NodeMeasures);
        var measure = Assert.Single(parsed.NodeMeasures);
        Assert.Equal(1, measure.Node);
        Assert.InRange(measure.Volume, 2 * Math.PI - 0.02, 2 * Math.PI + 0.02);
    }

    // Where points are welded, the first edge of a loop can have no length, so its ends tell no way. The edges after it still
    // follow each other as the loop lists them, so the ring stays as they lay it, whatever that edge says of the walk.
    [Fact]
    public void ALoopWhoseFirstEdgeHasNoLengthKeepsTheWayItsEdgesFollowEachOther()
    {
        const uint sentinel = 100, face = 10, other = 11;
        var parser = typeof(GRepParserV2);
        var c = new GRepParserV2.Cur();
        c.Queue.Add((1254, (int)sentinel));
        c.SpaceEdgeLoops[0] = new GRepParserV2.SpaceEdgeLoopRec { Face = face, Next = 201, Prev = 205 };
        // the collapsed edge, then the sides of a unit square counter-clockwise from the corner it stands on
        (double U, double V)[] points = [(0, 0), (0, 0), (1, 0), (1, 1), (0, 1), (0, 0)];
        for (int i = 0; i < 5; i++)
        {
            uint handle = 201 + (uint)i;
            c.Edges.Add(new GRepParserV2.EdgeRec
            {
                Handle = handle, FaceA = face, FaceB = other, Flags = 1, // the face walks its coedge backwards
                PrevA = i == 0 ? sentinel : handle - 1, NextA = i == 4 ? sentinel : handle + 1,
                Start = new() { UA = points[i].U, VA = points[i].V }, EndP = new() { UA = points[i + 1].U, VA = points[i + 1].V },
            });
        }
        var edges = parser.GetMethod("EdgesByHandle", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [c]);
        var plane = parser.GetMethod("ToPlane", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [new GRepParserV2.SurfaceRec { Kind = GRepParserV2.SurfKind.Plane, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0] }]);

        var rings = (List<List<double[]>>?)parser.GetMethod("TryOrderLoopRings", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null,
            [c, face, new List<int> { 0 }, edges, plane, new List<(double[] A, double[] B)>(), new HashSet<uint>(), null, null]);

        var ring = Assert.Single(rings!);
        Assert.Equal([(0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0)], ring.Select(point => (point[0], point[1])));
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(2, false, true)]
    [InlineData(2, true, true)]
    public void CollapsedCoedgeDoesNotSetTheDirectionOfAClosedEdge(int collapsedCount, bool collapsedReversed, bool circleReversed)
    {
        var collapsed = (collapsedReversed, new (double U, double V)[] { (1, 0), (1, 0) });
        (bool Reversed, (double U, double V)[] Points)[] loop =
            [.. Enumerable.Repeat(collapsed, collapsedCount),
             (circleReversed, [(1, 0), (0, 1), (-1, 0), (0, -1), (1, 0)])];
        var parsed = ParsePlanarCoedgeLoops(loop);

        var face = Assert.Single(ElementBuilder.BuildGeometryData(parsed)!.Faces);
        int sign = circleReversed ? -1 : 1;
        Assert.Equal(4, face.OuterVertices!.Count);
        Assert.Equal(sign, face.Normal[2]);
        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate([face], _ => 0);
        Assert.Equal(0, failed);
        var mesh = Assert.Single(meshes);
        Assert.Equal(6, mesh.Indices.Length);
        foreach (var triangle in mesh.Indices.Chunk(3))
        {
            int a = triangle[0] * 3, b = triangle[1] * 3, c = triangle[2] * 3;
            var p = mesh.Positions;
            Assert.True(sign * ((p[b] - p[a]) * (p[c + 1] - p[a + 1]) - (p[b + 1] - p[a + 1]) * (p[c] - p[a])) > 0);
        }
    }

    [Theory]
    [InlineData(false, 10, 2)]
    [InlineData(true, 10, 2)]
    [InlineData(false, 9, 2)]
    [InlineData(true, 9, 2)]
    [InlineData(false, 10, 0.008)]
    [InlineData(true, 10, 0.008)]
    [InlineData(true, 9, 0.008)]
    public void ReversingTwoCoedgesKeepsTheHoleOpenInTheMesh(bool reversed, double holeTop, double holeSize)
    {
        double bottom = holeTop - holeSize, right = 4 + holeSize;
        var parsed = ParsePlanarCoedgeLoops(
            [(reversed, [(0, 0), (10, 0), (10, 10)]), (reversed, [(10, 10), (0, 10), (0, 0)])],
            [(!reversed, [(4, bottom), (right, bottom), (right, holeTop)]), (!reversed, [(right, holeTop), (4, holeTop), (4, bottom)])]);
        var face = Assert.Single(ElementBuilder.BuildGeometryData(parsed)!.Faces);
        Assert.Single(face.InnerVertices!);
        int sign = reversed ? -1 : 1;
        Assert.Equal(sign, face.Normal[2]);

        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate([face], _ => 0);

        var mesh = Assert.Single(meshes);
        double area = 0;
        foreach (var triangle in mesh.Indices.Chunk(3))
        {
            int a = triangle[0] * 3, b = triangle[1] * 3, c = triangle[2] * 3;
            var p = mesh.Positions;
            double cross = (p[b] - p[a]) * (p[c + 1] - p[a + 1]) - (p[b + 1] - p[a + 1]) * (p[c] - p[a]);
            Assert.True(sign * cross > 0);
            area += Math.Abs(cross) / 2;
        }
        Assert.Equal(100 - holeSize * holeSize, area, 9);
        Assert.Equal(0, failed);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void TwoCoedgeWindingKeepsBothBoundaryCutoutsOpenInTheMesh(bool reversed, bool splitOutline)
    {
        (double X, double Y)[] diamond = [(7, 9.984), (7.008, 9.992), (7, 10), (6.992, 9.992)];
        (double X, double Y)[] notch = [(1, 10), (1.002, 9.998), (1.004, 10)];
        (double, double)[] top = splitOutline ? [(10, 10), (1.003, 10), (0, 10), (0, 0)] : [(10, 10), (0, 10), (0, 0)];
        var parsed = ParsePlanarCoedgeLoops(
            [(reversed, [(0, 0), (10, 0), (10, 10)]), (reversed, top)],
            [(!reversed, [diamond[0], diamond[1], diamond[2]]), (!reversed, [diamond[2], diamond[3], diamond[0]])],
            [(!reversed, [notch[0], notch[1]]), (!reversed, [notch[1], notch[2], notch[0]])]);
        var face = Assert.Single(ElementBuilder.BuildGeometryData(parsed)!.Faces);
        Assert.Equal(2, face.InnerVertices!.Count);
        int sign = reversed ? -1 : 1;
        Assert.Equal(sign, face.Normal[2]);

        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate([face], _ => 0);
        var mesh = Assert.Single(meshes);
        double area = 0;
        foreach (var indices in mesh.Indices.Chunk(3))
        {
            var triangle = indices.Select(i => (X: mesh.Positions[3 * i], Y: mesh.Positions[3 * i + 1])).ToArray();
            var (a, b, c) = (triangle[0], triangle[1], triangle[2]);
            double cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            Assert.True(sign * cross > 0);
            area += Math.Abs(cross) / 2;
            Assert.True(Separated(triangle, diamond) || Separated(diamond, triangle), "Mesh overlaps the diamond cutout.");
            Assert.True(Separated(triangle, notch) || Separated(notch, triangle), "Mesh overlaps the triangular cutout.");
        }
        Assert.Equal(99.999868, area, 9);
        Assert.Equal(0, failed);

        // Convex polygons have no interior overlap if an edge of either separates them; touching is allowed.
        static bool Separated((double X, double Y)[] polygon, (double X, double Y)[] other)
        {
            double side = Math.Sign(GeTess.SignedArea(polygon));
            for (int i = 0; i < polygon.Length; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Length];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double tolerance = 1e-10 * Math.Sqrt(dx * dx + dy * dy);
                if (other.All(p => side * (dx * (p.Y - a.Y) - dy * (p.X - a.X)) <= tolerance)) return true;
            }
            return false;
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void CutoutsAlongOneSideOfTheOutlineAreMeshedFromEveryStartOfTheRing(int start, bool largerCutoutFirst)
    {
        // The outer ring may start partway along the side the cutouts touch; the mesh covers the face once, with both cutouts open.
        (double X, double Y)[] ring = [(5, 10), (0, 10), (0, 0), (10, 0), (10, 10)];
        (double X, double Y)[] small = [(0.25, 8), (0.75, 8), (0.75, 10), (0.25, 10)];
        (double X, double Y)[] large = [(1, 8), (3, 8), (3, 10), (1, 10)];
        (double, double)[] Rotate((double X, double Y)[] points, int by) => [.. points.Skip(by), .. points.Take(by), points[by]];
        (bool, (double, double)[])[] TwoCoedges((double X, double Y)[] points, int by, bool reversed)
        {
            var closed = Rotate(points, by % points.Length);
            int middle = points.Length / 2;
            return [(reversed, closed[..(middle + 1)]), (reversed, closed[middle..])];
        }
        var cutouts = largerCutoutFirst ? new[] { large, small } : [small, large];
        var parsed = ParsePlanarCoedgeLoops([.. new[] { TwoCoedges(ring, start, false) }.Concat(cutouts.Select(c => TwoCoedges(c, 0, true)))]);
        var face = Assert.Single(ElementBuilder.BuildGeometryData(parsed)!.Faces);
        Assert.Equal(2, face.InnerVertices!.Count);

        var (meshes, failed) = RvtIO.Meshes.ElementMeshes.Triangulate([face], _ => 0);
        var mesh = Assert.Single(meshes);
        double area = 0;
        foreach (var indices in mesh.Indices.Chunk(3))
        {
            var (a, b, c) = (indices[0], indices[1], indices[2]);
            double ax = mesh.Positions[3 * a], ay = mesh.Positions[3 * a + 1];
            double cross = (mesh.Positions[3 * b] - ax) * (mesh.Positions[3 * c + 1] - ay)
                - (mesh.Positions[3 * b + 1] - ay) * (mesh.Positions[3 * c] - ax);
            area += Math.Abs(cross) / 2;
            double cx = (ax + mesh.Positions[3 * b] + mesh.Positions[3 * c]) / 3, cy = (ay + mesh.Positions[3 * b + 1] + mesh.Positions[3 * c + 1]) / 3;
            foreach (var cutout in new[] { small, large })
                Assert.False(cx > cutout[0].X && cx < cutout[1].X && cy > cutout[0].Y && cy < cutout[2].Y, "A triangle lies inside a cutout.");
        }
        Assert.Equal(95.0, area, 9);
        Assert.Equal(0, failed);
    }
    private static GRepData ParsePlanarCoedgeLoops(params (bool Reversed, (double U, double V)[] Points)[][] loops)
    {
        const uint face = 10;
        var c = new GRepParserV2.Cur { RootTightBoundingBox = [-1, -1, 0, 10, 10, 0] };
        c.Queue.AddRange([(1976, 3), (2092, 7), (1589, (int)face)]);
        c.QueueLinks.AddRange([(-1, "m_subNodes"), (-1, "m_subNodes"), (1, "m_pFaces")]);
        c.ObjectGInfo[3] = (0, 0, -1, 0x00088004u);
        c.ObjectGInfo[7] = (0, 0, -1, 0x0008C004u);
        c.ObjectGInfo[(int)face] = (0, 0, -1, 0x00088204u);
        c.FaceOrder.Add(face);
        c.FaceHasFirstLoop[face] = true;
        c.DirectSurfaceByFace[face] = new()
        {
            Kind = GRepParserV2.SurfKind.Plane, O = [0, 0, 0], X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1],
            Env = [-1, -1, 10, 10],
        };
        uint handle = 201;
        for (int index = 0; index < loops.Length; index++)
        {
            uint sentinel = 101 + (uint)index;
            int queueIndex = c.Queue.Count;
            c.Queue.Add((1254, (int)sentinel));
            c.QueueLinks.Add((queueIndex - 1, index == 0 ? "m_pFirstLoop" : "m_nextLoop"));
            var loop = loops[index];
            c.SpaceEdgeLoops[queueIndex] = new() { Face = face, Next = handle, Prev = handle + (uint)loop.Length - 1 };
            for (int i = 0; i < loop.Length; i++, handle++)
            {
                var (reversed, points) = loop[i];
                var edge = new GRepParserV2.EdgeRec
                {
                    Handle = handle, FaceA = face, FaceB = 20, Flags = reversed ? (byte)7 : (byte)6, HasEndpoints = true,
                    PrevA = i == 0 ? sentinel : handle - 1, NextA = i == loop.Length - 1 ? sentinel : handle + 1,
                    Start = new() { UA = points[0].U, VA = points[0].V },
                    EndP = new() { UA = points[^1].U, VA = points[^1].V },
                };
                foreach (var point in points.AsSpan(1, points.Length - 2)) edge.Interior.Add(new() { UA = point.U, VA = point.V });
                c.Edges.Add(edge);
            }
        }
        c.LastLoops.Add(c.Queue.Count - 1);
        var build = typeof(GRepParserV2).GetMethod("BuildGeometry", BindingFlags.Static | BindingFlags.NonPublic)!;
        return Assert.IsType<GRepData>(build.Invoke(null, [c, false, false, false, false, GRepParserV2.BodyMeasure.None]));
    }

    /// <summary>Adds to a map of the reader whose value type is private to it.</summary>
    private readonly record struct MapByReflection(object Map)
    {
        public void Add(object key, object? value) => Map.GetType().GetMethod("Add")!.Invoke(Map, [key, value]);
    }
}
