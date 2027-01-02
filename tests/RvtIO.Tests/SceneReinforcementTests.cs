using RvtIO.BuiltIns;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;
using Capture = RvtIO.Parsing.WideBlockWalker.Capture;
using Kind = RvtIO.Parsing.WideBlockWalker.CaptureKind;

namespace RvtIO.Tests;

/// <summary>What only a scene reads of reinforcement: held instances with an empty array of positions, sets of varying bars,
/// the stored layers of an area reinforcement and the elements listed without bars.</summary>
public class SceneReinforcementTests
{
    private static Capture Int(string key, long value, int queue = 0) =>
        new(key, Kind.Integer, value, 0, null, false, queue, key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..].TrimEnd('#'));

    private static Capture Real(string key, double value, int queue = 0) =>
        new(key, Kind.Real, 0, value, null, false, queue, key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);

    private static IEnumerable<Capture> Trf(double z = 0)
    {
        double[] values = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, z];
        for (int i = 0; i < 9; i++) yield return Real($"Trf.m_3x3@{i / 3}/{i % 3}", values[i]);
        for (int i = 0; i < 3; i++) yield return Real($"Trf.m_or@{i}", values[9 + i]);
    }

    /// <summary>A held instance of Revit 2022: an empty array of positions, a flag per position and one Trf per bar.</summary>
    private static List<Capture> Held(double movedBar = 0) =>
    [
        Int("HeldRebarInstanceKey.m_index", 1), Int("HeldRebarInstanceKey.m_layer", 0),
        Int("RebarInstBase.m_barPositionsRelativeToFirstBarArr#", 0),
        Int(WideBlockWalker.AllItemsKeyPrefix + "RebarInstBase.m_includedBars@0", 1),
        Int(WideBlockWalker.AllItemsKeyPrefix + "RebarInstBase.m_includedBars@1", 0),
        Int(WideBlockWalker.AllItemsKeyPrefix + "RebarInstBase.m_includedBars@2", 1),
        Int("RebarInstBase.m_individualBarsTrf#", 3), .. Trf(), .. Trf(movedBar), .. Trf(),
        Int("std::pair< ElementId, ParamVectorIterator >.first", 100), Int("ParamVectorIterator.m_index", 0),
        Real(WideBlockWalker.AllItemsKeyPrefix + "ParamVectorValues.m_doubles@0", 2),
        Real("RebarInstBase.m_barLength", 2), Real("RebarInstBase.m_endPar", 2), Real("RebarInstBase.m_maxSpacing", 1),
        Int("RebarInstBase.m_barTypeId", 9), Int("RebarInstBase.m_couplerId@0", -1), Int("RebarInstBase.m_couplerId@1", -1),
        Int("RebarInstBase.m_hookOrient0", -1), Int("RebarInstBase.m_hookOrient1", -1),
        Int("RebarInstBase.m_hookTypeId0", -1), Int("RebarInstBase.m_hookTypeId1", -1),
        Int("RebarInstBase.m_layoutRule", 2), Int("RebarInstBase.m_numberOfBarPositions", 3), Int("RebarInstBase.m_shapeId", 7),
        .. Trf(),
        Int("HeldRebarInstance.m_rebarInSystemId", 55),
        // a Trf of the step that holds the instances, not of this one
        .. Trf(),
    ];

    private static readonly RebarReader.ShapeDefinition Straight = new([[1, 0, 0]], [100], [0, 0], 0, [-1, -1]);
    private static readonly RebarReader.BarKind Kind0 = new(0.3, 0.3, 0.2, new Dictionary<int, (double, double, double)>());

    [Fact]
    public void HeldInstanceWithoutPositionsStandsAtTheStepsOfItsIncludedBars()
    {
        var held = RebarReader.ReadHeld(Held(), stepsWhenEmpty: true);
        var bar = RebarReader.SolveShapeDriven(held[(0, 1)], Straight, [], Kind0, 0.1)!;
        Assert.Equal([0.0, 2.0], bar.Bars.Select(b => b[0].Origin[2]));
    }

    [Theory]
    [InlineData(2, 1e30, 1, 3, null)]
    [InlineData(3, 2, 1e30, 3, null)]
    [InlineData(3, -1e30, 1, 3, null)]
    [InlineData(2, 2, 1e30, 3, 2.0)]
    [InlineData(3, -2, 0.5, 3, -1.0)]
    [InlineData(0, 1e30, 1e30, 1, 0.0)]
    public void ASceneSynthesizesStepsOnlyFromTheValuesTheLayoutNeeds(int layout, double length, double spacing, int count, double? lastZ)
    {
        var caps = Held();
        caps[caps.FindIndex(c => c.Key == "RebarInstBase.m_endPar")] = Real("RebarInstBase.m_endPar", length);
        caps[caps.FindIndex(c => c.Key == "RebarInstBase.m_maxSpacing")] = Real("RebarInstBase.m_maxSpacing", spacing);
        caps[caps.FindIndex(c => c.Key == "RebarInstBase.m_layoutRule")] = Int("RebarInstBase.m_layoutRule", layout);
        caps[caps.FindIndex(c => c.Key == "RebarInstBase.m_numberOfBarPositions")] = Int("RebarInstBase.m_numberOfBarPositions", count);
        if (count == 1) caps.RemoveAll(c => c.Key.EndsWith("m_includedBars@1", StringComparison.Ordinal) || c.Key.EndsWith("m_includedBars@2", StringComparison.Ordinal));

        var pending = RebarReader.ReadHeld(caps, stepsWhenEmpty: true)[(0, 1)];
        Assert.Equal(layout, pending.Values!.LayoutRule);
        Assert.Equal(2, pending.BarLength);
        var bars = RebarReader.SolveShapeDriven(pending, Straight, [], Kind0, 0.1);
        if (lastZ.HasValue) Assert.Equal(lastZ.Value, bars!.Bars[^1][0].Origin[2]);
        else Assert.Null(bars);
    }

    [Fact]
    public void HeldInstanceIsLeftOutWhenABarWasMovedOrTheStepsWereNotAskedFor()
    {
        Assert.Empty(RebarReader.ReadHeld(Held(movedBar: 0.5), stepsWhenEmpty: true));
        Assert.Empty(RebarReader.ReadHeld(Held()));
    }

    [Fact]
    public void VaryingBarsTakeTheirOwnDimensions()
    {
        var pending = new RebarReader.PendingBar(9, 7, -1, -1, 0, 0, 2, new Dictionary<long, int>(), [],
            [[1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1]], [], [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], false,
            PerBar: [(new Dictionary<long, int> { [100] = 0 }, [2.0]), (new Dictionary<long, int> { [100] = 0 }, [3.0])]);
        var bars = RebarReader.SolveShapeDriven(pending, Straight, [], Kind0, 0.1)!;
        Assert.Null(bars.BarLength);
        Assert.Equal([2.0, 3.0], bars.ModelPaths!.Select(path => path[0].End - path[0].Start));
        // a bar without its dimension leaves the whole set out
        var missing = pending with { PerBar = [pending.PerBar![0], (new Dictionary<long, int>(), [])] };
        Assert.Null(RebarReader.SolveShapeDriven(missing, Straight, [], Kind0, 0.1));
    }

    /// <summary>Three held bars of 2, 3 and 4 feet: behind the values of the set two parameter vectors a bar, a Trf a bar and the frame.</summary>
    private static List<Capture> Varying(long otherParameter = -5, int vectors = 6)
    {
        var caps = Held();
        // the frame of an even set, the end of the instance and the Trf behind it
        caps = caps.GetRange(0, caps.Count - 25);
        caps.Add(Int("RebarVarDistribData.m_arrVarianceData#", 3));
        for (int vector = 0; vector < vectors; vector++)
            caps.AddRange([
                Int("ParamVectorIdMap.m_map#", 1),
                Int("std::pair< ElementId, ParamVectorIterator >.first", vector % 2 == 0 ? otherParameter : 100), Int("ParamVectorIterator.m_index", 0),
                Real(WideBlockWalker.AllItemsKeyPrefix + "ParamVectorValues.m_doubles@0", vector % 2 == 0 ? 90 : 2 + vector / 2),
            ]);
        return [.. caps, .. Trf(1), .. Trf(2), .. Trf(3), .. Trf(10)];
    }

    [Fact]
    public void AVaryingSetKeepsTheStoredLengthOfItsIncludedBars()
    {
        var lengths = RebarReader.ReadHeld(Varying((long)BuiltInParameter.REBAR_ELEM_LENGTH), stepsWhenEmpty: true)[(0, 1)].Values!.IncludedLengths;
        // the second of the three positions is left out
        Assert.Equal([90.0, 90.0], lengths);
        // bars that store no length give none
        Assert.Null(RebarReader.ReadHeld(Varying(), stepsWhenEmpty: true)[(0, 1)].Values!.IncludedLengths);
    }

    [Fact]
    public void AVaryingSetWhoseStepsIgnoreItsBarTransformsIsKeptButNotDrawn()
    {
        var bar = RebarReader.ReadHeld(Varying(), stepsWhenEmpty: true)[(0, 1)];
        Assert.True(bar.Unplaced);
        Assert.Null(RebarReader.SolveShapeDriven(bar, Straight, [], Kind0, 0.1));
        Assert.Equal([2.0, 3.0, 4.0], bar.PerBar!.Select(values => values.Doubles[values.Index[100]]));
    }

    [Fact]
    public void AVaryingSetGivesEachBarItsOwnValuesAndTheLastFrame()
    {
        var bar = RebarReader.ReadHeld(Varying(), stepsWhenEmpty: true)[(0, 1)];
        Assert.Equal([2.0, 3.0, 4.0], bar.PerBar!.Select(values => values.Doubles[values.Index[100]]));
        Assert.Equal(10, bar.Frame[11]);
        // a parameter of the model among the others, or a missing vector, is not understood
        Assert.Empty(RebarReader.ReadHeld(Varying(otherParameter: 101), stepsWhenEmpty: true));
        Assert.Empty(RebarReader.ReadHeld(Varying(vectors: 5), stepsWhenEmpty: true));
    }

    [Fact]
    public void AVaryingSetOfRevit2020IsNotGivenToTheExports()
    {
        static List<Capture> Of2020(List<Capture> caps) =>
        [
            .. caps.Where(c => !c.Key.StartsWith("RebarInstBase.m_barPositionsRelative", StringComparison.Ordinal)),
            Int("RebarInstBase.m_includeFirstBar", 1), Int("RebarInstBase.m_includeLastBar", 1),
        ];
        var even = Of2020(Held());
        even.RemoveAll(c => c.Key == "HeldRebarInstance.m_rebarInSystemId");
        even.RemoveRange(even.Count - 14, 12);
        even.RemoveAll(c => c.Key.Contains("m_includedBars"));
        Assert.Single(RebarReader.ReadHeld(even));
        var varying = Of2020(Varying());
        varying.RemoveAll(c => c.Key.Contains("m_includedBars"));
        Assert.Empty(RebarReader.ReadHeld(varying));
    }

    [Fact]
    public void AVaryingSetWhoseBarsAllHoldTheValuesOfTheSetIsOneLength()
    {
        static List<Capture> Typed(List<Capture> caps)
        {
            for (int i = caps.Count - 1; i >= 0; i--)
                if (caps[i].Key == "ParamVectorIterator.m_index") caps.Insert(i, Int("ParamVectorIterator.m_ste", 2));
            return caps;
        }
        var same = Varying();
        for (int i = 0; i < same.Count; i++)
            if (same[i].Key.EndsWith("m_doubles@0", StringComparison.Ordinal) && same[i].Real != 90)
                same[i] = Real(same[i].Key, 2);
        var values = RebarReader.ReadHeld(Typed(same), stepsWhenEmpty: true)[(0, 1)].Values!;
        Assert.True(values.BarsAlike);
        Assert.Equal([(100, 2.0)], values.Dimensions);
        // bars of 2, 3 and 4 feet are not one length
        var differ = Typed(Varying());
        differ.Add(Int("RebarInstBase.m_distributionType", 1));
        Assert.False(RebarReader.ReadHeld(differ, stepsWhenEmpty: true)[(0, 1)].Values!.BarsAlike);
    }

    [Fact]
    public void AnArcReachesTheExtremePointsOfItsCircleThatItPasses()
    {
        // a half circle above the x axis from (3, 0) to (-1, 0)
        var arc = new RebarSegment(true, [1, 0, 0], [1, 0, 0], [0, 1, 0], 2, 0, Math.PI);
        Assert.Equal((-1.0, 3.0), Round(arc.Range(0)));
        Assert.Equal((0.0, 2.0), Round(arc.Range(1)));
        var line = new RebarSegment(false, [1, 0, 0], [-1, 0, 0], [0, 0, 0], 0, 0, 4);
        Assert.Equal((-3.0, 1.0), line.Range(0));
        static (double, double) Round((double Min, double Max) range) => (Math.Round(range.Min, 9) + 0.0, Math.Round(range.Max, 9));
    }

    [Theory]
    [InlineData(0, 1, true)]
    // a bent sheet
    [InlineData(1, 1, false)]
    // a loop of the outline is missing
    [InlineData(0, 2, false)]
    public void TheCutSizeOfASheetIsTheBoxAroundItsOutline(int bent, int loops, bool read)
    {
        const int identifier = 1, elementId = 2, sheet = 3, loop = 4, curve = 5, line = 6, arc = 7, bend = 8;
        static SchemaField Field(string name, byte type, byte mods = 0, int? size = null, int? reference = null) =>
            new(name, type, mods, 0, size, reference, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(identifier, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(elementId, "ElementId", 0, 1, [Field("m_id", 14, reference: identifier)], []),
                new(sheet, "FabricSheet", 0, 1, [Field("m_oBendingPolyLine", 14, 1), Field("m_sheetBoundaryCacheInSheetSpace", 14, 0x51)], []),
                new(loop, "CurveLoop", 0, 1, [Field("m_curves", 14, 0x51)], []),
                new(curve, "GCurve", 0, 1, [Field("m_endParams", 7, 0x10, 2)], []),
                new(line, "GLine", curve, 1, [Field("m_origin", 7, 0x10, 3), Field("m_dirVec", 7, 0x10, 3)], []),
                new(arc, "GArc", curve, 1,
                    [Field("m_xVec", 7, 0x10, 3), Field("m_yVec", 7, 0x10, 3), Field("m_radius", 7), Field("m_center", 7, 0x10, 3)], []),
                new(bend, "GPolyLine", 0, 1, [], []),
            ],
        };
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Reals(params double[] values) { foreach (double value in values) w.Write(value); }
        w.Write((ushort)sheet);
        if (bent == 0) w.Write(0u);
        else { w.Write(1u); w.Write((ushort)bend); }
        w.Write(loops);
        w.Write(1u); w.Write((ushort)loop);
        for (int missing = 1; missing < loops; missing++) w.Write(0u);
        // the loop: a line of 6 along x and a half circle of radius 1 above (3, 1)
        w.Write(2);
        w.Write(1u); w.Write((ushort)line);
        w.Write(1u); w.Write((ushort)arc);
        Reals(0, 6, 0, 0, 0, 1, 0, 0);
        Reals(0, Math.PI, 1, 0, 0, 0, 1, 0, 1, 3, 1, 0);
        byte[] block = stream.ToArray();
        var walker = new WideBlockWalker(schema, RebarReader.Key, [], captureRootPointers: true);
        var walk = walker.Run(block, 0, block.Length, sheet);
        Assert.True(walk.Exact, walk.Error);

        var size = RebarReader.CutSize(walker, walk, RebarReader.ByQueue(walk));

        if (read) Assert.Equal((6.0, 2.0), (Math.Round(size!.Value.Length, 9), Math.Round(size.Value.Width, 9)));
        else Assert.Null(size);
    }

    [Theory]
    [InlineData("2022", "Floors", 1, "Bottom")]
    [InlineData("2022", "Floors", 0, "Top")]
    // the sides of a wall have other names
    [InlineData("2022", "Walls", 1, null)]
    [InlineData("2022", "Floors", 2, null)]
    [InlineData("2022", "Floors", null, null)]
    [InlineData("2024", "Floors", 1, null)]
    public void ASheetInAFloorListsItsSide(string release, string host, int? location, string? side)
    {
        var sheet = Reinforcement(1, "FabricSheet");
        sheet.SceneReinforcement = new(SheetTypeId: 2, FabricArea: new(2, 1, 1, 1, 0.5, location));
        var area = Reinforcement(4, "FabricArea");
        area.SceneReinforcement = new(FabricArea: new(2, 1, 1, 1, 0.5, location));
        var hosted = new StoredRebarValue[] { new((int)BuiltInParameter.HOST_ID_PARAM, StorageType.ElementId, 3) };
        foreach (var element in new[] { sheet, area })
        {
            var values = Read(new RevitFileInfo
            {
                Elements = [element, new Element
                {
                    Id = 3, CategoryId = (int)(host == "Floors" ? BuiltInCategory.OST_Floors : BuiltInCategory.OST_Walls),
                }],
                Metadata = new() { RevitVersion = release },
                RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>> { [(uint)element.Id] = hosted },
            });
            Assert.Equal(side, values.GetValueOrDefault("revit:bip:-1017702"));
        }
    }

    [Theory]
    [InlineData("2022", true, 0)]
    // neither a cut outline nor a layout that was seen
    [InlineData("2022", false, 1)]
    [InlineData("2024", true, 0)]
    public void ASheetListsItsCutSizesAndTheAreasOfItsType(string release, bool cut, int layout)
    {
        var sheet = Reinforcement(1, "FabricSheet");
        sheet.SceneReinforcement = new(SheetTypeId: 2, CutSize: cut ? (10, 5) : null);
        var type = new Element { Id = 2, Name = "Q257", NativeRootClassName = "FabricSheetType" };
        var wire = new Element { Id = 3, Name = "D7", NativeRootClassName = "FabricWireType" };
        static StoredRebarValue Real(int id, double value) => new(id, StorageType.Double, value);
        static StoredRebarValue Whole(int id, int value) => new(id, StorageType.Integer, value);
        var values = Read(new RevitFileInfo
        {
            Elements = [sheet, type, wire], Metadata = new() { RevitVersion = release },
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>>
            {
                [2] =
                [
                    Real(RebarReader.OverallLength, 20), Real(RebarReader.OverallWidth, 10), Real(RebarReader.SheetMass, 50),
                    Real(-1017613, 0.5), Real(-1017620, 0.25), Whole(RebarReader.MajorLayoutPattern, layout), Whole(RebarReader.MinorLayoutPattern, layout),
                    Whole(RebarReader.MajorWireType, 3), Whole(RebarReader.MinorWireType, 3), Whole((int)BuiltInParameter.MATERIAL_ID_PARAM, -1),
                ],
                [3] = [Real((int)BuiltInParameter.REBAR_BAR_DIAMETER, 0.02)],
            },
        });
        bool measured = release == "2022" && cut;
        Assert.Equal(measured ? "3048 mm" : null, values.GetValueOrDefault("revit:bip:-1017709"));
        Assert.Equal(measured ? "1524 mm" : null, values.GetValueOrDefault("revit:bip:-1017710"));
        Assert.Equal(measured ? "12.5 kg" : null, values.GetValueOrDefault("revit:bip:-1017712"));
        bool areas = release == "2022" && layout == 0;
        Assert.Equal(areas ? "1.91511 cm²/m" : null, values.GetValueOrDefault("revit:bip:-1017622"));
        Assert.Equal(areas ? "3.83023 cm²/m" : null, values.GetValueOrDefault("revit:bip:-1017623"));
        Assert.Equal(release == "2022" ? "Unassigned" : null, values.GetValueOrDefault("revit:bip:-1017602"));
    }

    [Fact]
    public void AFabricAreaNamesOnlyASheetTypeAsItsSheet()
    {
        var area = Reinforcement(1, "FabricArea");
        area.SceneReinforcement = new(FabricArea: new(2, 1, 1, 2, 0.5));
        var values = Read(new RevitFileInfo
        {
            Elements = [area, new Element { Id = 2, Name = "Wall 1", NativeRootClassName = "Wall" }], Metadata = new() { RevitVersion = "2022" },
        });
        Assert.False(values.ContainsKey("revit:bip:-1017701"));
    }

    [Fact]
    public void ARebarContainerListsTheNameOfItsContainerTypeAlone()
    {
        var container = Reinforcement(1, "RebarContainer");
        container.SceneReinforcement = new(ContainerTypeId: 2);
        var containerType = Reinforcement(2, "RebarContainerType");
        containerType.NativeIsSymbol = true;
        var info = new RevitFileInfo
        {
            Elements = [container, containerType],
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>>
            {
                [2] = [new((int)BuiltInParameter.SYMBOL_NAME_PARAM, StorageType.String, "Set")],
            },
        };
        var scene = Scene(info);
        var listed = Assert.Single(scene.Elements);
        var type = Assert.Single(scene.PropertySets, set => set.Key == "revit:type" && listed.PropertySetIds.Contains(set.Id));
        Assert.Contains(type.Properties, property => property.Value.Text == "Set");
        Assert.DoesNotContain(type.Properties, property => property.Name is "Export Type to IFC" or "Type IfcGUID");
    }

    private static List<Capture> Layer(int face, int direction, bool whole = true)
    {
        List<Capture> caps =
        [
            Real("RebarSystemLayer.m_spacing", 1, -1), Int("RebarSystemLayer.m_barType", 9, -1), Int("RebarSystemLayer.m_hookType", -1, -1),
            Int("RebarSystemLayer.m_face", face, -1), Int("RebarSystemLayer.m_direction", direction, -1),
            Int("RebarSystemLayer.m_hookOrientation", 2, -1), Int("RebarSystemLayer.m_numberOfLines", 4, -1),
            Int("RebarSystemLayer.m_active", 1, -1),
        ];
        if (whole) caps.Add(Int("RebarSystemLayer.m_bUseFloorParameters", 0, -1));
        return caps;
    }

    [Fact]
    public void AreaValuesAreReadByLayerAndOnlyWhole()
    {
        var read = RebarReader.ReadAreaValues(new() { [-1] = [.. Layer(0, 0), .. Layer(1, 1), Int("RebarSystem.m_ruleType", 3, -1)] })!;
        Assert.Equal([(0, 0), (1, 1)], read.Layers.Select(layer => (layer.Face, layer.Direction)));
        Assert.Equal(3, read.LayoutRule);
        Assert.Null(read.TopOffset);
        Assert.Null(RebarReader.ReadAreaValues(new() { [-1] = Layer(0, 0, whole: false) }));
        Assert.Null(RebarReader.ReadAreaValues([]));
        Assert.Null(RebarReader.ReadFabricArea([Int("FabricArea.m_fabricSheetTypeId", 4, -1)]));
        List<Capture> fabric =
        [
            Int("FabricArea.m_fabricSheetTypeId", 4, -1), Int("FabricArea.m_lapSplicePosition", 1, -1),
            Real("FabricArea.m_majorLapSpliceLength", 1), Real("FabricArea.m_minorLapSpliceLength", 1), Real("FabricArea.m_coverOffset", 0.5),
        ];
        Assert.Null(RebarReader.ReadFabricArea(fabric)!.Location);
        Assert.Equal(1, RebarReader.ReadFabricArea([.. fabric, Int("FabricArea.m_fabricLocation", 1, -1)])!.Location);
    }

    private static Element Reinforcement(int id, string rootClass) => new()
    {
        Id = id, NativeRootClassName = rootClass, CategoryId = (int)BuiltInCategory.OST_Rebar,
    };

    [Theory]
    [InlineData("RebarSystem")]
    [InlineData("FabricSheet")]
    [InlineData("FabricArea")]
    [InlineData("Rebar")]
    public void ReinforcementWithoutBarsIsListedOnlyWhenReinforcementIsAskedFor(string rootClass)
    {
        var info = new RevitFileInfo { Elements = [Reinforcement(1, rootClass)] };
        Assert.Empty(ElementMeshes.DrawableElements(info));
        Assert.Single(ElementMeshes.DrawableElements(info, includeReinforcement: true));
    }

    [Fact]
    public void WallLayersListTheirStoredValues()
    {
        var area = Reinforcement(1, "RebarSystem");
        area.SceneReinforcement = new(Area: new(
            [new(1, 1, true, false, 1, 12, 9, "D12", -1, null, 0)], 3, 0, null));
        var values = Read(area);
        Assert.Equal("D12", values["revit:bip:-1018209"]);
        Assert.Equal("None", values["revit:bip:-1018217"]);
        Assert.Equal("12", values["revit:bip:-1018221"]);
        Assert.Equal("1", values["revit:bip:-1018205"]);
        Assert.Equal("Maximum Spacing", values["revit:bip:-1018001"]);
        Assert.False(values.ContainsKey("revit:bip:-1018027"));

        // the ids were not compared in another release
        Assert.False(Read(area, "2024").ContainsKey("revit:bip:-1018209"));

        // the ids of a floor were not compared
        area.SceneReinforcement = new(Area: new(
            [new(0, 0, true, true, 1, 12, 9, "D12", -1, null, 0)], null, 0, 0));
        Assert.DoesNotContain("D12", Read(area).Values);
        area.SceneReinforcement = new(Area: new([new(0, 0, true, true, 1, 12, 9, "D12", -1, null, 0)], 3, 0, 0));
        Assert.DoesNotContain("Maximum Spacing", Read(area).Values);
    }

    [Fact]
    public void AFabricAreaListsItsSheetAndLapSplices()
    {
        var area = Reinforcement(1, "FabricArea");
        area.SceneReinforcement = new(FabricArea: new(2, 1, 1, 2, 0.5));
        var values = Read(new RevitFileInfo
        {
            Elements = [area, new Element { Id = 2, Name = "Q257", NativeRootClassName = "FabricSheetType" }], Metadata = new() { RevitVersion = "2022" },
        });
        Assert.Equal(["Q257", "Major Half-way Stagger", "304.8 mm", "609.6 mm", "152.4 mm"],
            new[] { -1017701, -1017704, -1017706, -1017707, -1017708 }.Select(id => values["revit:bip:" + id]));
    }

    [Theory]
    [InlineData("FabricArea", false, MeshCoverage.Complete)]
    [InlineData("FabricArea", true, MeshCoverage.Complete)]
    [InlineData("RebarSystem", false, MeshCoverage.Complete)]
    // with the model lines its outline is missing
    [InlineData("RebarSystem", true, MeshCoverage.NoGeometry)]
    [InlineData("FabricSheet", false, MeshCoverage.NoGeometry)]
    public void AnAreaWithoutAShapeOfItsOwnIsNotReportedAsMissing(string rootClass, bool modelLines, MeshCoverage expected)
    {
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [Reinforcement(1, rootClass)] });
        var meshes = ElementMeshes.Extract(document, new() { IncludeReinforcementMeshes = true, IncludeModelLinesAndReinforcement = modelLines });
        Assert.Equal(expected, Assert.Single(meshes.Elements).Coverage);
    }

    [Theory]
    [InlineData(1, true)]
    // whether the sheet takes the length of its area or of its type was not seen
    [InlineData(2, false)]
    public void AFabricSheetListsItsTypeAndTheValuesOfItsArea(double lapOfType, bool listed)
    {
        var sheet = Reinforcement(1, "FabricSheet");
        sheet.SceneReinforcement = new(SheetTypeId: 2, FabricArea: new(2, 1, 1, 1, 0.5));
        var type = new Element { Id = 2, Name = "Q257", NativeRootClassName = "FabricSheetType" };
        var wire = new Element { Id = 3, Name = "D7", NativeRootClassName = "FabricWireType" };
        static StoredRebarValue Real(int id, double value) => new(id, StorageType.Double, value);
        static StoredRebarValue Whole(int id, int value) => new(id, StorageType.Integer, value);
        var info = new RevitFileInfo
        {
            Elements = [sheet, type, wire], Metadata = new() { RevitVersion = "2022" },
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>>
            {
                [1] = [new((int)BuiltInParameter.FABRIC_NUMBER, StorageType.String, "21")],
                [2] =
                [
                    Real(RebarReader.MajorLapSplice, lapOfType), Real(RebarReader.OverallLength, 20), Real(RebarReader.MajorStart, 1), Real(RebarReader.MajorEnd, 2),
                    Real(RebarReader.OverallWidth, 10), Real(RebarReader.SheetMass, 50), Whole(RebarReader.MajorWires, 16),
                    Whole(RebarReader.MajorLayoutPattern, 0), Whole(RebarReader.MinorLayoutPattern, 1), Whole(RebarReader.MajorWireType, 3),
                    Whole(RebarReader.MinorWireType, 2),
                ],
            },
        };
        var values = Read(info);
        Assert.Equal("21", values["revit:bip:-1154617"]);
        Assert.Equal("152.4 mm", values["revit:bip:-1017708"]);
        Assert.Equal(listed, values.ContainsKey("revit:bip:-1017706"));
        Assert.Equal("6096 mm", values["revit:bip:-1017607"]);
        Assert.Equal("5181.6 mm", values["revit:bip:-1017608"]);
        Assert.Equal("50 kg", values["revit:bip:-1017621"]);
        Assert.Equal("2.69098 kg/m²", values["revit:bip:-1017624"]);
        Assert.Equal("16", values["revit:bip:-1017612"]);
        Assert.Equal("Actual Spacing", values["revit:bip:-1017611"]);
        Assert.Equal("D7", values["revit:bip:-1017603"]);
        // no overhang is stored, the layout was not seen and the reference is not a wire type
        Assert.All(["-1017615", "-1017618", "-1017604"], id => Assert.False(values.ContainsKey("revit:bip:" + id)));
        Assert.Equal("Q257", Scene(info).Elements.Single(element => element.Name.Length > 0 || element.TypeName.Length > 0).TypeName);
    }

    // the uncut bars of the layer are not those of the member, whatever its own body gives
    [Theory]
    [InlineData("no body")]
    [InlineData("bounds only")]
    [InlineData("outline only")]
    [InlineData("face of no area")]
    public void AMemberWithoutReadBarsIsListedWithoutThoseOfItsLayer(string body)
    {
        var bar = Reinforcement(1, "RebarInSystem");
        IReadOnlyList<RebarSegment> uncut = [new(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 1)];
        bar.RebarBars = new(9, 5, null, [uncut], 0.03, 0.03);
        bar.SceneReinforcement = new(Bars: new(9, 5, null, [], 0.03, 0.03));
        static GeometryData Face(uint flags, double[] third) => new()
        {
            Faces = [new() { OuterVertices = [[0, 0, 0], [1, 0, 0], third], Normal = [0, 0, 1], GeometryNode = 1, GInfoFlags = flags }],
        };
        bar.Geometry = body switch
        {
            "bounds only" => new(),
            "outline only" => Face(ProductRules.FaceActiveFlag, [1, 1, 0]),
            "face of no area" => Face(ProductRules.FaceActiveFlag | ProductRules.FaceFillFlag, [2, 0, 0]),
            _ => null,
        };
        var meshes = ElementMeshes.Extract(RvtDocument.FromInfo(new RevitFileInfo { Elements = [bar] }), new ElementMeshOptions { IncludeReinforcementMeshes = true });
        var listed = Assert.Single(meshes.Elements);
        Assert.Equal(1, listed.ElementId);
        // a bar is a tube of many triangles
        Assert.True(listed.Meshes.Sum(mesh => mesh.Indices.Length) <= 3);
    }

    private static Dictionary<string, string> Read(Element element, string release = "2022") =>
        Read(new RevitFileInfo { Elements = [element], Metadata = new() { RevitVersion = release } });

    private static Dictionary<string, string> Read(RevitFileInfo info) =>
        Scene(info).PropertySets.SelectMany(set => set.Properties)
            .Where(property => property.Key != null)
            .ToDictionary(property => property.Key!, property => property.Value.Text);

    private static IOScene.SceneDocument Scene(RevitFileInfo info)
    {
        var document = RvtDocument.FromInfo(info);
        var meshes = ElementMeshes.Extract(document, new ElementMeshOptions { IncludeReinforcementMeshes = true });
        return RvtSceneReader.Read(document, meshes, new RvtSceneOptions { ModelKey = "m" }).Document;
    }
}
