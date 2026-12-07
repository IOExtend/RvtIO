using System.Globalization;
using System.Text.RegularExpressions;
using RvtIO.Ifc;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;
using Capture = RvtIO.Parsing.WideBlockWalker.Capture;
using Kind = RvtIO.Parsing.WideBlockWalker.CaptureKind;

namespace RvtIO.Tests;

/// <summary>The layout rule that stores no spacing (minimum clear spacing), the hook of a bar that the instance orients, the hook length setting
/// of a quarter turn hook, and a Rebar of several bars written as one IfcReinforcingBar per bar in a file of Revit 2021 or earlier.</summary>
public class RebarLayoutAndHookTests
{
    private const int GStep = 4;

    private static Capture Int(string key, long value) =>
        new(key, Kind.Integer, value, 0, null, false, GStep, key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);

    private static Capture Real(string key, double value) =>
        new(key, Kind.Real, 0, value, null, false, GStep, key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);

    private static void AddTrf(List<Capture> caps, double[] trf)
    {
        for (int i = 0; i < 9; i++) caps.Add(Real($"Trf.m_3x3@{i / 3}/{i % 3}", trf[i]));
        for (int i = 0; i < 3; i++) caps.Add(Real($"Trf.m_or@{i}", trf[9 + i]));
    }

    /// <summary>A held instance with the given layout rule, count and set length, the identity frame, one length parameter (id 100). Without
    /// <paramref name="storedZ"/> it stores no positions (the steps of the layout stand for them); with it, one stored position per entry
    /// (a translation along z) and, when <paramref name="includeFirst"/> is 0, the first position excluded.</summary>
    private static List<Capture> Instance(long layout, long count, double setLength, long hookId = -1, long hookOrientation = -1, long hookId1 = -1,
        long? hookOrientation1 = null, long includeFirst = 1, double[]? storedZ = null)
    {
        var caps = new List<Capture>
        {
            Int("HeldRebarInstanceKey.m_index", 0), Int("HeldRebarInstanceKey.m_layer", 0),
            Real("RebarInstBase.m_barLength", 2), Real("RebarInstBase.m_endPar", setLength), Real("RebarInstBase.m_orientationAngleAtEnd", 0),
            Real("RebarInstBase.m_orientationAngleAtStart", 0), Real("RebarInstBase.m_maxSpacing", 0.3), Int("RebarInstBase.m_barTypeId", 9),
            Int("RebarInstBase.m_couplerId@0", -1), Int("RebarInstBase.m_couplerId@1", -1),
            Int("RebarInstBase.m_endTreatmentTypeId0", -1), Int("RebarInstBase.m_endTreatmentTypeId1", -1),
            Int("RebarInstBase.m_hookOrient0", hookOrientation), Int("RebarInstBase.m_hookOrient1", hookOrientation1 ?? hookOrientation),
            Int("RebarInstBase.m_hookTypeId0", hookId), Int("RebarInstBase.m_hookTypeId1", hookId1),
            Int("RebarInstBase.m_layoutRule", layout), Int("RebarInstBase.m_numberOfBarPositions", count), Int("RebarInstBase.m_shapeId", 7),
            Int("RebarInstBase.m_includeFirstBar", includeFirst), Int("RebarInstBase.m_includeLastBar", 1),
            Int("std::pair< ElementId, ParamVectorIterator >.first", 100), Int("ParamVectorIterator.m_index", 0),
            Real(WideBlockWalker.AllItemsKeyPrefix + "ParamVectorValues.m_doubles@0", 2),
        };
        if (storedZ != null)
        {
            // the counted array of the bar positions, one Trf each, and the inclusion flags of the positions
            caps.Add(new Capture("RebarInstBase.m_barPositionsRelativeToFirstBarArr#", Kind.Integer, storedZ.Length, 0, null, false, GStep,
                "RebarInstBase", "m_barPositionsRelativeToFirstBarArr"));
            foreach (double z in storedZ) AddTrf(caps, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, z]);
            for (int i = 0; i < storedZ.Length; i++)
                caps.Add(new Capture($"{WideBlockWalker.AllItemsKeyPrefix}RebarInstBase.m_includedBars@{i}", Kind.Integer, i == 0 ? includeFirst : 1, 0, null, false,
                    GStep, "RebarInstBase", "m_includedBars"));
        }
        AddTrf(caps, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]);
        return caps;
    }

    private static readonly RebarReader.ShapeDefinition Straight = new([[1, 0, 0]], [100], [0, 0], 0, [1, 1]);
    private static readonly RebarReader.ShapeDefinition RightHooked = new([[1, 0, 0]], [100], [0, 0], 0, [3, 3]);
    private static readonly RebarReader.BarKind NoHookLengths = new(0.3, 0.3, 0.2, new Dictionary<int, (double, double, double)>());

    [Fact]
    public void ReadHeld_SpreadsTheBarsOfAMinimumClearSpacingSetEvenlyOverItsLength()
    {
        var bar = Assert.Single(RebarReader.ReadHeld(Instance(layout: 4, count: 5, setLength: 2))).Value;
        Assert.True(bar.Stepped);
        // 5 bars over 2 feet: a step of 0.5 foot along the normal of the frame (z)
        Assert.Equal([0.0, 0.5, 1.0, 1.5, 2.0], bar.Positions.Select(p => p[11]));
    }

    [Fact]
    public void ReadHeld_StillRefusesALayoutRuleItDoesNotKnow()
    {
        Assert.Empty(RebarReader.ReadHeld(Instance(layout: 5, count: 5, setLength: 2)));
        Assert.NotEmpty(RebarReader.ReadHeld(Instance(layout: 3, count: 5, setLength: 2)));
    }

    [Fact]
    public void ReadHeld_ReadsTheStoredPositionsOfAnInstanceAsNotStepped()
    {
        var bar = Assert.Single(RebarReader.ReadHeld(Instance(layout: 0, count: 3, setLength: 0, storedZ: [0, 1, 2]))).Value;
        Assert.False(bar.Stepped);
        Assert.Equal([0.0, 1.0, 2.0], bar.Positions.Select(p => p[11]));
    }

    [Fact]
    public void SolveShapeDriven_KeepsTheTwoMovesOfEveryNotHeldBarAndCarriesThePositionsAndTheSingleMove()
    {
        // the steps of a layout with no stored positions and the stored positions are placed alike in Bars (twice), as before; ModelPaths is the single move
        var steppedInstance = Assert.Single(RebarReader.ReadHeld(Instance(layout: 4, count: 3, setLength: 2))).Value with { Held = false };
        var stepped = RebarReader.SolveShapeDriven(steppedInstance, Straight, [], NoHookLengths, 0.1)!;
        Assert.Equal([0.0, 2.0, 4.0], stepped.Bars.Select(b => b[0].Origin[2]));
        Assert.Equal([0.0, 1.0, 2.0], stepped.ModelPaths!.Select(b => b[0].Origin[2]));
        Assert.True(stepped.Stepped);
        Assert.Equal([0, 1, 2], stepped.PositionIndexes);
        Assert.Equal(3, stepped.PositionCount);

        var storedInstance = Assert.Single(RebarReader.ReadHeld(Instance(layout: 0, count: 3, setLength: 0, storedZ: [0, 1, 2]))).Value with { Held = false };
        var stored = RebarReader.SolveShapeDriven(storedInstance, Straight, [], NoHookLengths, 0.1)!;
        Assert.Equal([0.0, 2.0, 4.0], stored.Bars.Select(b => b[0].Origin[2]));
        Assert.Equal([0.0, 1.0, 2.0], stored.ModelPaths!.Select(b => b[0].Origin[2]));
        Assert.False(stored.Stepped);

        // a held instance has its bars at the single move and no ModelPaths
        var held = RebarReader.SolveShapeDriven(storedInstance with { Held = true }, Straight, [], NoHookLengths, 0.1)!;
        Assert.Equal([0.0, 1.0, 2.0], held.Bars.Select(b => b[0].Origin[2]));
        Assert.Null(held.ModelPaths);
    }

    [Fact]
    public void SolveShapeDriven_KeepsThePositionOfEachBarWhenTheFirstPositionIsExcluded()
    {
        var instance = Assert.Single(RebarReader.ReadHeld(Instance(layout: 4, count: 3, setLength: 2, includeFirst: 0))).Value with { Held = false };
        var solved = RebarReader.SolveShapeDriven(instance, Straight, [], NoHookLengths, 0.1)!;
        Assert.Equal(2, solved.Bars.Count);
        Assert.Equal([1, 2], solved.PositionIndexes);
        Assert.Equal(3, solved.PositionCount);
        Assert.Equal([1.0, 2.0], solved.ModelPaths!.Select(b => b[0].Origin[2]));
    }

    // a quarter turn hook of a bar type that sets a hook length only: bend diameter 0.3 and bar diameter 0.1 give a bend radius of 0.2 on the centre line
    private static readonly Dictionary<int, RebarReader.HookKind> QuarterTurn = new() { [5] = new RebarReader.HookKind(Math.PI / 2, 6, 0) };

    private static RebarReader.BarKind HookLength(double hook, double offset, double tangent) =>
        new(0.3, 0.3, 0.2, new Dictionary<int, (double, double, double)> { [5] = (hook, offset, tangent) });

    private static RebarReader.PendingBar Hooked(long orientation) =>
        Assert.Single(RebarReader.ReadHeld(Instance(layout: 0, count: 1, setLength: 0, hookId: 5, hookOrientation: orientation))).Value;

    private static RebarReader.PendingBar EndHooked(long orientation) =>
        Assert.Single(RebarReader.ReadHeld(Instance(layout: 0, count: 1, setLength: 0, hookId1: 5, hookOrientation: -1, hookOrientation1: orientation))).Value;

    private static RebarReader.PendingBar BothHooked(long orientation0, long orientation1) =>
        Assert.Single(RebarReader.ReadHeld(Instance(layout: 0, count: 1, setLength: 0, hookId: 5, hookOrientation: orientation0, hookId1: 5, hookOrientation1: orientation1))).Value;

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void SolveShapeDriven_PlacesTheHookWhereTheShapeOrientsItForAnInstanceOrientationOfLeftOrTheDefault(long orientation)
    {
        var reference = RebarReader.SolveShapeDriven(Hooked(-1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1)!.Bars[0];
        var bar = RebarReader.SolveShapeDriven(Hooked(orientation), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1)!.Bars[0];
        Assert.Equal(reference.Count, bar.Count);
        for (int i = 0; i < bar.Count; i++)
            Assert.Equal(reference[i].Origin, bar[i].Origin);
        // the shape orients the hook of the start to the left: the arc centre lies on the left of the first edge (+y for an edge along +x)
        Assert.True(bar.First(piece => piece.IsArc).Origin[1] > 0);
    }

    [Fact]
    public void SolveShapeDriven_PlacesTheEndHookOfALeftOrientedShapeForAnInstanceOrientationOfLeft()
    {
        var reference = RebarReader.SolveShapeDriven(EndHooked(-1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1)!.Bars[0];
        var bar = RebarReader.SolveShapeDriven(EndHooked(1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1)!.Bars[0];
        Assert.Equal(reference.Count, bar.Count);
        for (int i = 0; i < bar.Count; i++)
            Assert.Equal(reference[i].Origin, bar[i].Origin);
        // seen along the bar the end hook that the shape orients to the left turns to the right: the arc centre lies on -y
        Assert.True(bar.Last(piece => piece.IsArc).Origin[1] < 0);
    }

    [Fact]
    public void SolveShapeDriven_RefusesAnInstanceOrientationOfLeftWhereTheShapeOrientsTheHookToTheRight()
    {
        Assert.NotNull(RebarReader.SolveShapeDriven(Hooked(-1), RightHooked, QuarterTurn, HookLength(1, -1, -1), 0.1));
        Assert.Null(RebarReader.SolveShapeDriven(Hooked(1), RightHooked, QuarterTurn, HookLength(1, -1, -1), 0.1));
        Assert.Null(RebarReader.SolveShapeDriven(EndHooked(1), RightHooked, QuarterTurn, HookLength(1, -1, -1), 0.1));
    }

    [Fact]
    public void SolveShapeDriven_RefusesTheTwoHooksOfOneBarWithMixedOrientations()
    {
        Assert.NotNull(RebarReader.SolveShapeDriven(BothHooked(1, 1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1));
        Assert.NotNull(RebarReader.SolveShapeDriven(BothHooked(-1, -1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1));
        Assert.Null(RebarReader.SolveShapeDriven(BothHooked(1, -1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1));
        Assert.Null(RebarReader.SolveShapeDriven(BothHooked(-1, 1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1));
    }

    [Fact]
    public void SolveShapeDriven_RefusesAnInstanceOrientationItDoesNotKnow()
    {
        Assert.Null(RebarReader.SolveShapeDriven(Hooked(2), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1));
    }

    private static double[] PointAt(RebarSegment piece, double parameter)
    {
        double x = piece.IsArc ? piece.Radius * Math.Cos(parameter) : parameter;
        double y = piece.IsArc ? piece.Radius * Math.Sin(parameter) : 0;
        return [piece.Origin[0] + piece.Axis[0] * x + piece.Axis2[0] * y, piece.Origin[1] + piece.Axis[1] * x + piece.Axis2[1] * y,
            piece.Origin[2] + piece.Axis[2] * x + piece.Axis2[2] * y];
    }

    private static double Distance(double[] a, double[] b) => Math.Sqrt(a.Zip(b, (p, q) => (p - q) * (p - q)).Sum());

    [Fact]
    public void SolveShapeDriven_MakesTheLegOfAQuarterTurnHookTheHookLengthLessTheOuterRadiusOfTheBendAndTangentToTheBendOnTheHookSide()
    {
        var bar = RebarReader.SolveShapeDriven(Hooked(1), Straight, QuarterTurn, HookLength(1, -1, -1), 0.1)!.Bars[0];
        var leg = bar[0];
        var arc = bar.First(piece => piece.IsArc);
        Assert.False(leg.IsArc);
        // radius 0.2 and half a bar diameter 0.05 from a hook length of 1: a leg of 0.75
        Assert.Equal(0.75, Math.Abs(leg.End - leg.Start), 12);
        Assert.Equal(0.2, arc.Radius, 12);
        // the leg leaves the arc where the arc ends (the leg and the arc share an end point), at a quarter turn from the edge: the leg is perpendicular to it
        double[] legStart = PointAt(leg, leg.Start), legEnd = PointAt(leg, leg.End), arcStart = PointAt(arc, arc.Start), arcEnd = PointAt(arc, arc.End);
        double joint = new[] { Distance(legStart, arcStart), Distance(legStart, arcEnd), Distance(legEnd, arcStart), Distance(legEnd, arcEnd) }.Min();
        Assert.True(joint < 1e-9);
        Assert.Equal(0, leg.Axis[0], 12);
        // the shape orients the start hook to the left: the leg stands on the left (+y) of the edge, 0.2 (the bend radius) plus 0.75 from it at the far end
        Assert.Equal(0.95, Math.Max(legStart[1], legEnd[1]), 12);
        // and the arc touches the edge line (y = 0) at its other end, tangentially
        Assert.Equal(0, new[] { arcStart[1], arcEnd[1] }.Min(), 12);
    }

    [Theory]
    [InlineData(1, 0.3, -1)]
    [InlineData(1, -1, 0.5)]
    [InlineData(0.9, -1, 1)]
    public void SolveShapeDriven_RefusesAHookLengthSettingItCannotPlace(double hook, double offset, double tangent)
    {
        Assert.Null(RebarReader.SolveShapeDriven(Hooked(1), Straight, QuarterTurn, HookLength(hook, offset, tangent), 0.1));
    }

    // ---- Rebar of several bars

    private static string Export(string? release, params Element[] elements) => Export(release, false, elements);

    /// <summary>The current-profile IFC of <paramref name="elements"/>; <paramref name="split"/> asks for the sets bar by bar (mappings.splitRebarSets).</summary>
    private static string Export(string? release, bool split, params Element[] elements)
    {
        var info = new RevitFileInfo();
        info.Metadata.RevitVersion = release;
        info.Elements.AddRange(elements);
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-rebar-set-{Guid.NewGuid():N}.ifc");
        try
        {
            var configuration = split ? new IfcExportConfiguration { Mappings = new IfcMappingConfiguration { SplitRebarSets = true } } : null;
            new IfcExporter { Profile = IfcProfile.Current, Configuration = configuration }.Export(info, path);
            return File.ReadAllText(path);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static string[] Lines(string ifc) => ifc.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

    private static double[] PointHeights(string[] lines) =>
        lines.Where(l => l.Contains("=IFCCARTESIANPOINT((")).Select(l => double.Parse(l[(l.LastIndexOf(',') + 1)..l.IndexOf("))", StringComparison.Ordinal)], CultureInfo.InvariantCulture)).ToArray();

    private static Element SetOf(int id, RebarBars solved, Guid? exportId = null) => new()
    {
        Id = id, CategoryId = -2009000, TypeId = 900, SerializedExportId = exportId,
        RebarBars = solved with { NominalDiameter = 8 / 304.8, ModelDiameter = 8 / 304.8, BarTypeName = "Rebar 8", LengthRoundingMillimetres = 10, ShapeName = null },
    };

    /// <summary>A Rebar of three positions 1 foot apart, the first excluded, read as a file would give it.</summary>
    private static RebarBars SetWithExcludedFirstPosition() =>
        RebarReader.SolveShapeDriven(
            Assert.Single(RebarReader.ReadHeld(Instance(layout: 4, count: 3, setLength: 2, includeFirst: 0))).Value with { Held = false },
            Straight, [], NoHookLengths, 8 / 304.8)!;

    [Theory]
    [InlineData("2021")]
    [InlineData("2024")]
    [InlineData(null)]
    public void Export_WritesARebarOfSeveralBarsAsOneBarEachWithAGroupThatCarriesTheGlobalIdOfTheRebarWhenTheSetsAreSplit(string? release)
    {
        var export = Guid.NewGuid();
        var rebar = RebarReaderTests.Bar(500, 0);
        rebar.SerializedExportId = export;
        // the option, not the release that saved the file, splits the set
        string[] lines = Lines(Export(release, split: true, rebar));
        var bars = lines.Where(l => l.Contains("IFCREINFORCINGBAR(")).ToArray();
        Assert.Equal(2, bars.Length);
        // name family:type:id: index counted from 1, ObjectType family:type, Tag the element id; the GlobalId of the sub-element index + 4 of the bar's number
        Assert.Contains("'Rebar Bar:Rebar 8:500: 1','','Rebar Bar:Rebar 8',", bars[0]);
        Assert.Contains("'Rebar Bar:Rebar 8:500: 2','','Rebar Bar:Rebar 8',", bars[1]);
        Assert.Contains("IFCREINFORCINGBAR('" + IfcGuid.ToIfcGuid(ElementExportIds.SubElementId(export, 5)) + "'", bars[0]);
        Assert.Contains("IFCREINFORCINGBAR('" + IfcGuid.ToIfcGuid(ElementExportIds.SubElementId(export, 6)) + "'", bars[1]);
        Assert.All(bars, bar => Assert.Contains(",'500','',8.,", bar));
        // each bar has one swept disk
        Assert.Equal(2, lines.Count(l => l.Contains("IFCSWEPTDISKSOLID(")));
        // a Pset_QuantityTakeOff of its own each, with distinct GlobalIds
        var sets = lines.Where(l => l.Contains("IFCPROPERTYSET(") && l.Contains("'Pset_QuantityTakeOff'")).ToArray();
        Assert.Equal(2, sets.Length);
        Assert.NotEqual(Regex.Match(sets[0], @"\('([^']*)'").Groups[1].Value, Regex.Match(sets[1], @"\('([^']*)'").Groups[1].Value);
        foreach (string bar in bars)
        {
            string barId = bar[..bar.IndexOf('=')];
            Assert.Single(lines, l => l.Contains("IFCRELDEFINESBYPROPERTIES(") && Regex.IsMatch(l, $@",\({barId}\),"));
        }
        // the group is named by the type and has the GlobalId of the Rebar; it relates both bars
        var group = Assert.Single(lines, l => l.Contains("IFCGROUP("));
        Assert.Contains("IFCGROUP('" + IfcGuid.ToIfcGuid(export) + "'", group);
        Assert.Contains("'Rebar Bar:Rebar 8','','Rebar Bar:Rebar 8');", group);
        var assignment = Assert.Single(lines, l => l.Contains("IFCRELASSIGNSTOGROUP("));
        Assert.Matches(@",\(#\d+,#\d+\),\$,#\d+\);", assignment);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2020")]
    [InlineData("2021")]
    [InlineData("2022")]
    [InlineData("2024")]
    [InlineData("2026")]
    public void Export_WritesARebarOfSeveralBarsAsOneProductWithTheGlobalIdOfTheRebarByDefault(string? release)
    {
        var export = Guid.NewGuid();
        var rebar = RebarReaderTests.Bar(500, 0);
        rebar.SerializedExportId = export;
        string[] lines = Lines(Export(release, rebar));
        var bar = Assert.Single(lines, l => l.Contains("IFCREINFORCINGBAR("));
        Assert.Contains("IFCREINFORCINGBAR('" + IfcGuid.ToIfcGuid(export) + "'", bar);
        Assert.Contains("'Rebar Bar:Rebar 8:500','','Rebar Bar:Rebar 8',", bar);
        Assert.Equal(2, lines.Count(l => l.Contains("IFCSWEPTDISKSOLID(")));
        Assert.DoesNotContain(lines, l => l.Contains("IFCGROUP("));
        Assert.DoesNotContain(lines, l => l.Contains("IFCRELASSIGNSTOGROUP("));
    }

    [Fact]
    public void Export_GivesTheBarsOfARebarWithoutAnExportIdDistinctGlobalIds()
    {
        string[] lines = Lines(Export("2021", split: true, RebarReaderTests.Bar(500, 0), RebarReaderTests.Bar(501, 0)));
        var ids = lines.Where(l => l.Contains("IFCREINFORCINGBAR(") || l.Contains("IFCGROUP(")).Select(l => Regex.Match(l, @"\('([^']*)'").Groups[1].Value).ToArray();
        // 2 Rebars: 2 bars and a group each
        Assert.Equal(6, ids.Length);
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void Export_WritesTheOneBarOfARebarWithoutAGroupAndWithTheNameOfTheRebar()
    {
        var rebar = RebarReaderTests.Bar(500, 0);
        rebar.RebarBars = rebar.RebarBars! with { Bars = [rebar.RebarBars.Bars[0]] };
        string[] lines = Lines(Export("2021", split: true, rebar));
        var bar = Assert.Single(lines, l => l.Contains("IFCREINFORCINGBAR("));
        Assert.Contains("'Rebar Bar:Rebar 8:500','','Rebar Bar:Rebar 8',", bar);
        Assert.DoesNotContain(lines, l => l.Contains("IFCGROUP("));
        Assert.DoesNotContain(lines, l => l.Contains("IFCRELASSIGNSTOGROUP("));
    }

    [Fact]
    public void Export_WritesNoGroupForTheBarsOfARebarThatIsAMemberOfAnAssembly()
    {
        string[] lines = Lines(Export("2021", split: true, RebarReaderTests.Bar(500, 0, inAssembly: true)));
        Assert.Equal(2, lines.Count(l => l.Contains("IFCREINFORCINGBAR(")));
        Assert.DoesNotContain(lines, l => l.Contains("IFCGROUP("));
        Assert.DoesNotContain(lines, l => l.Contains("IFCRELASSIGNSTOGROUP("));
    }

    [Fact]
    public void Export_NumbersTheBarsOfASetByPositionAndPlacesThemOnceInOneStoreyWhenTheFirstPositionIsExcluded()
    {
        var export = Guid.NewGuid();
        // positions 0, 1 and 2 lie 0, 1 and 2 feet up; the first is excluded. A level at 0 and one at 1.5 feet: the bar of position 2 alone would stand in the upper
        string[] lines = Lines(Export("2021", split: true, RebarReaderTests.Level(10, "Level A", 0), RebarReaderTests.Level(20, "Level B", 1.5),
            SetOf(500, SetWithExcludedFirstPosition(), export)));
        var bars = lines.Where(l => l.Contains("IFCREINFORCINGBAR(")).ToArray();
        Assert.Equal(2, bars.Length);
        // the names and GlobalIds follow the position (2 and 3), not the order among the bars written
        Assert.Contains("'Rebar Bar:Rebar 8:500: 2'", bars[0]);
        Assert.Contains("'Rebar Bar:Rebar 8:500: 3'", bars[1]);
        Assert.Contains("IFCREINFORCINGBAR('" + IfcGuid.ToIfcGuid(ElementExportIds.SubElementId(export, 6)) + "'", bars[0]);
        Assert.Contains("IFCREINFORCINGBAR('" + IfcGuid.ToIfcGuid(ElementExportIds.SubElementId(export, 7)) + "'", bars[1]);
        // the steps of a layout move each bar once: the bars lie at 1 and 2 feet, not at 2 and 4 (the two moves of stored positions)
        double[] heights = PointHeights(lines);
        Assert.Contains(heights, z => Math.Abs(z - 304.8) < 1e-6);
        Assert.Contains(heights, z => Math.Abs(z - 609.6) < 1e-6);
        Assert.DoesNotContain(heights, z => Math.Abs(z - 1219.2) < 1e-6);
        // one storey holds both bars: the one of the lowest point of the set
        string storeyId = Assert.Single(lines, l => l.Contains("=IFCBUILDINGSTOREY(") && l.Contains("'Level A'")).Split('=')[0];
        string[] barIds = bars.Select(bar => bar[..bar.IndexOf('=')]).ToArray();
        var containment = Assert.Single(lines, l => l.Contains("IFCRELCONTAINEDINSPATIALSTRUCTURE(") && barIds.All(id => Regex.IsMatch(l, $@"[(,]{id}[,)]")));
        Assert.EndsWith($",{storeyId});", containment);
        // the group has the GlobalId of the Rebar
        Assert.Contains("IFCGROUP('" + IfcGuid.ToIfcGuid(export) + "'", Assert.Single(lines, l => l.Contains("IFCGROUP(")));
    }

    [Fact]
    public void Export_PlacesTheBarsOfASetWithStoredPositionsAtTheTwoMovesAndAsOneProductByDefault()
    {
        // stepped positions, sets not split (even in a file of Revit 2021): one product, the bars at the two moves of Bars as before (2 and 4 feet
        // for positions 1 and 2)
        string[] lines = Lines(Export("2021", SetOf(500, SetWithExcludedFirstPosition())));
        Assert.Single(lines, l => l.Contains("IFCREINFORCINGBAR("));
        Assert.Equal(2, lines.Count(l => l.Contains("IFCSWEPTDISKSOLID(")));
        Assert.DoesNotContain(lines, l => l.Contains("IFCGROUP("));
        double[] heights = PointHeights(lines);
        Assert.Contains(heights, z => Math.Abs(z - 609.6) < 1e-6);
        Assert.Contains(heights, z => Math.Abs(z - 1219.2) < 1e-6);
        Assert.DoesNotContain(heights, z => Math.Abs(z - 304.8) < 1e-6);
    }

    [Fact]
    public void Export_PlacesTheBarsOfASetWithStoredPositionsAtTheTwoMovesEvenWhenTheSetIsSplit()
    {
        var instance = Assert.Single(RebarReader.ReadHeld(Instance(layout: 0, count: 3, setLength: 0, storedZ: [0, 1, 2]))).Value with { Held = false };
        var solved = RebarReader.SolveShapeDriven(instance, Straight, [], NoHookLengths, 8 / 304.8)!;
        string[] lines = Lines(Export("2021", split: true, SetOf(500, solved)));
        Assert.Equal(3, lines.Count(l => l.Contains("IFCREINFORCINGBAR(")));
        double[] heights = PointHeights(lines);
        Assert.Contains(heights, z => Math.Abs(z - 1219.2) < 1e-6);
        Assert.DoesNotContain(heights, z => Math.Abs(z - 304.8) < 1e-6);
    }

    // a bar of two lines and two arcs (one foot lines, half foot quarter circles)
    private static Element TwoLinesAndTwoArcs() => new()
    {
        Id = 500, CategoryId = -2009000, TypeId = 900,
        RebarBars = new RebarBars(900, 0, null,
        [[
            new(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 1),
            new(true, [1, 0.5, 0], [0, -1, 0], [1, 0, 0], 0.5, 0, Math.PI / 2),
            new(false, [1.5, 0.5, 0], [0, 1, 0], [0, 0, 0], 0, 0, 1),
            new(true, [1, 1.5, 0], [1, 0, 0], [0, 1, 0], 0.5, 0, Math.PI / 2),
        ]], 8 / 304.8, 8 / 304.8, "Rebar 8", 10),
    };

    [Fact]
    public void Export_EndsTheDirectrixAtThePolylineCountPlusTheArcDegrees_AndAnOpenBarWithADiscontinuousLastSegment()
    {
        string[] lines = Lines(Export(null, TwoLinesAndTwoArcs()));
        Assert.Equal(2, lines.Count(l => l.Contains("IFCPOLYLINE(")));
        Assert.Equal(2, lines.Count(l => l.Contains("IFCTRIMMEDCURVE(")));
        // 2 polylines + 2 arcs of 90 degrees
        Assert.Contains(lines, l => l.Contains("IFCSWEPTDISKSOLID(") && l.Contains(",4.,$,0.,182.)"));
        var segments = lines.Where(l => l.Contains("IFCCOMPOSITECURVESEGMENT(")).ToArray();
        Assert.Equal(4, segments.Length);
        // the bar runs from (0, 0, 0) to (1, 2, 0): every transition but the last is continuous, and the last one is not, so the curve is open
        Assert.All(segments[..^1], segment => Assert.Contains("IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.", segment));
        Assert.Contains("IFCCOMPOSITECURVESEGMENT(.DISCONTINUOUS.", segments[^1]);
    }

    [Fact]
    public void Export_EndsAStraightBarWithADiscontinuousSegment()
    {
        var straight = new Element
        {
            Id = 500, CategoryId = -2009000, TypeId = 900,
            RebarBars = new RebarBars(900, 0, null, [[new(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 27.4)]], 8 / 304.8, 8 / 304.8, "Rebar 8", 10),
        };
        string[] lines = Lines(Export(null, straight));
        var segment = Assert.Single(lines, l => l.Contains("IFCCOMPOSITECURVESEGMENT("));
        Assert.Contains("IFCCOMPOSITECURVESEGMENT(.DISCONTINUOUS.", segment);
        Assert.Contains(lines, l => l.Contains("IFCSWEPTDISKSOLID(") && l.Contains(",4.,$,0.,1.)"));
    }

    [Fact]
    public void Export_KeepsTheLastSegmentOfABarThatReturnsToItsStartContinuous()
    {
        // a closed tie: four one-foot lines round a square, back to (0, 0, 0)
        var tie = new Element
        {
            Id = 500, CategoryId = -2009000, TypeId = 900,
            RebarBars = new RebarBars(900, 0, null,
            [[
                new(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 1),
                new(false, [1, 0, 0], [0, 1, 0], [0, 0, 0], 0, 0, 1),
                new(false, [1, 1, 0], [-1, 0, 0], [0, 0, 0], 0, 0, 1),
                new(false, [0, 1, 0], [0, -1, 0], [0, 0, 0], 0, 0, 1),
            ]], 8 / 304.8, 8 / 304.8, "Rebar 8", 10),
        };
        string[] lines = Lines(Export(null, tie));
        var segments = lines.Where(l => l.Contains("IFCCOMPOSITECURVESEGMENT(")).ToArray();
        Assert.Equal(4, segments.Length);
        Assert.All(segments, segment => Assert.Contains("IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.", segment));
    }

    [Fact]
    public void DirectrixIsClosed_ComparesTheStartOfTheFirstPieceWithTheEndOfTheLast()
    {
        // a full circle of one arc ends where it starts
        Assert.True(IfcExporter.DirectrixIsClosed([new(true, [0, 0, 0], [1, 0, 0], [0, 1, 0], 0.5, 0, 2 * Math.PI)]));
        // a half circle does not
        Assert.False(IfcExporter.DirectrixIsClosed([new(true, [0, 0, 0], [1, 0, 0], [0, 1, 0], 0.5, 0, Math.PI)]));
        // a gap of two precision steps (2e-5 m) is open, one of half a step is closed
        double step = 1e-5 / 0.3048;
        Assert.False(IfcExporter.DirectrixIsClosed([new(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 1), new(false, [1, 0, 0], [-1, 0, 0], [0, 0, 0], 0, 0, 1 - 2 * step)]));
        Assert.True(IfcExporter.DirectrixIsClosed([new(false, [0, 0, 0], [1, 0, 0], [0, 0, 0], 0, 0, 1), new(false, [1, 0, 0], [-1, 0, 0], [0, 0, 0], 0, 0, 1 - step / 2)]));
        Assert.False(IfcExporter.DirectrixIsClosed([]));
    }
}
