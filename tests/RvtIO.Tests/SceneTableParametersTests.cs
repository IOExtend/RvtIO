using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The scene rows that come from a table of the file: assembly codes, fill patterns and key schedule rows.</summary>
public class SceneTableParametersTests
{
    private const int Definition = 20, Row = 21;

    private static WideBlockWalker.Walk Entries(params (string Key, string Description)[] entries)
    {
        var walk = new WideBlockWalker.Walk();
        foreach (var (key, description) in entries)
            walk.Records.Add((1, 0, new() { ["m_key"] = key, ["m_description"] = description }));
        return walk;
    }

    [Fact]
    public void AssemblyCodes_ThatDisagreeHaveNoDescription()
    {
        var codes = new Dictionary<string, string?>();
        RebarReader.AddAssemblyCodes(codes, Entries(("A10", "Foundations"), ("B10", "Superstructure")));
        RebarReader.AddAssemblyCodes(codes, Entries(("A10", "Foundations"), ("B10", "Changed")));
        Assert.Equal("Foundations", codes["A10"]);
        Assert.Null(codes["B10"]);
    }

    [Fact]
    public void FillPatterns_ThatDisagreeStayWithoutACaption()
    {
        var captions = new Dictionary<int, string?>();
        ReadPatternCaption(captions, PatternBlock("Old", 1));
        Assert.Equal("Old", captions[1]);
        ReadPatternCaption(captions, PatternBlock("New", 1));
        Assert.Null(captions[1]);
        ReadPatternCaption(captions, PatternBlock("Old", 1));
        Assert.Null(captions[1]);
    }

    private static List<(string Name, string Text)> Read(Parameter parameter, string definitionClass = "ParamElemRefTableEntry")
    {
        var element = new Element { Id = 10 };
        element.Parameters.Add(parameter);
        var info = new RevitFileInfo
        {
            Elements = [element, new Element { Id = Definition, Name = "Hardware Group", NativeRootClassName = definitionClass }],
            AssemblyDescriptions = new Dictionary<string, string?> { ["A10"] = "Foundations", ["B10"] = null },
            KeyNames = new Dictionary<int, string?> { [Row] = "3" },
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(element, false)
            .Select(property => (property.Name, property.Value.Text)).ToList();
    }

    private static Parameter Code(string code, bool stored = true, bool noValue = false) => new()
    {
        Id = (int)BuiltInParameter.UNIFORMAT_CODE, Value = code, FromNativeFields = stored, StorageType = StorageType.String,
        HasNoRevitValue = noValue,
    };

    [Theory]
    [InlineData("A10", true, "Foundations")]
    [InlineData("A10", false, null)]
    [InlineData("B10", true, null)]
    [InlineData("Z99", true, null)]
    [InlineData("", true, null)]
    [InlineData("A10", true, null, true)]
    public void AssemblyDescription_FollowsOnlyAStoredCodeOfTheTable(string code, bool stored, string? expected, bool noValue = false) =>
        Assert.Equal(expected, Read(Code(code, stored, noValue)).SingleOrDefault(row => row.Name == "Assembly Description").Text);

    [Fact]
    public void KeyScheduleParameter_OfATypeLeavesOutAnInstanceDefault()
    {
        const int DefaultOnly = 22;
        // The same row id: as the type's own value, and as the default the type only holds for its instances.
        static Parameter Key(int definition, bool instanceDefault) => new()
        {
            Id = definition, Value = Row, StorageType = StorageType.ElementId, FromNativeFields = true, HasNoRevitValue = instanceDefault,
        };
        var type = new Element { Id = 10, Parameters = [Key(Definition, false), Key(DefaultOnly, true)] };
        var info = new RevitFileInfo
        {
            Elements =
            [
                type,
                new Element { Id = Definition, Name = "Hardware Group", NativeRootClassName = "ParamElemRefTableEntry" },
                new Element { Id = DefaultOnly, Name = "Finish Group", NativeRootClassName = "ParamElemRefTableEntry" },
            ],
            KeyNames = new Dictionary<int, string?> { [Row] = "3" },
        };

        var rows = new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true);

        Assert.Equal([("Hardware Group", "3")], rows.Select(row => (row.Name, row.Value.Text)));
    }

    [Theory]
    [InlineData(Row, "ParamElemRefTableEntry", "3")]
    [InlineData(-1, "ParamElemRefTableEntry", null)]
    [InlineData(99, "ParamElemRefTableEntry", null)]
    [InlineData(Row, "ParamElemFamily", null)]
    public void KeyScheduleParameter_ShowsTheNameOfItsRow(int row, string definitionClass, string? expected)
    {
        var parameter = new Parameter { Id = Definition, Value = row, StorageType = StorageType.ElementId, FromNativeFields = true };
        Assert.Equal(expected, Read(parameter, definitionClass).SingleOrDefault(p => p.Name == "Hardware Group").Text);
    }

    // The least schema the three tables and the reader need: the classes it looks up by name before it reads anything,
    // the element header, and one class chain for each table.
    private const int Identifier = 1, ElementId = 2, ElemRec = 3, Header = 4, History = 5, HistoryEntry = 6, ElementBase = 7,
        CodeTable = 8, KeyEntry = 9, CodeEntry = 10, PatternElement = 11, Pattern = 12, Grid = 13, KeyRow = 14;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);

    private static SchemaDocument Schema(string? gridField = "m_grids") => new()
    {
        Classes =
        [
            new(Identifier, "Identifier", 0, 1, [Field("m_id64", 11)], []),
            new(ElementId, "ElementId", 0, 1, [Field("m_id", 14, 0, Identifier)], []),
            new(ElemRec, "ElemRec", 0, 1, [Field("m_id", 14, 0, ElementId)], []),
            new(Header, "ElementHeader", 0, 1, [Field("m_regenHistory", 14, 0, History), Field("m_categroryId", 14, 0, ElementId)], []),
            new(History, "ElementRegenHistory", 0, 1, [Field("m_historyMap", 14, 0x50, HistoryEntry)], []),
            new(HistoryEntry, "RegenEntry", 0, 1, [Field("m_value", 4)], []),
            new(ElementBase, "Element", 0, 1, [], []),
            new(CodeTable, "AssemblyCodeTable", ElementBase, 1, [Field("m_entries", 14, 0x51)], []),
            new(KeyEntry, "KeyBasedTreeEntry", 0, 1, [Field("m_key", 8, 0x60)], []),
            new(CodeEntry, "ClassificationEntry", KeyEntry, 1, [Field("m_description", 8, 0x60)], []),
            new(PatternElement, "FillPatternElem", ElementBase, 1, [Field("m_pPattern", 14, 1)], []),
            new(Pattern, "FillPattern", 0, 1, gridField != null ? [Field("m_name", 8, 0x60), Field(gridField, 14, 0x51)] : [Field("m_name", 8, 0x60)], []),
            new(Grid, "FillGrid", 0, 1, [Field("m_angle", 7)], []),
            new(KeyRow, "RefTableElem", ElementBase, 1, [Field("m_name", 8, 0x60)], []),
            .. new[] { "Rebar", "RebarSystem", "RebarInSystem", "RebarBarType", "ReinforcementSettings", "RebarShape",
                "JoistSystem", "JoistSystemAttr" }.Select((name, index) => new SchemaClass(KeyRow + 1 + index, name, 0, 1, [], [])),
        ],
    };

    private static byte[] Block(int classId, Action<BinaryWriter> body)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write((ushort)classId);
        body(w);
        return stream.ToArray();
    }

    private static void Text(BinaryWriter w, string text) { w.Write(text.Length); w.Write(Encoding.Unicode.GetBytes(text)); }

    private static void Pointer(BinaryWriter w, int classId) { w.Write(1u); w.Write((ushort)classId); }

    private static byte[] CodeBlock(string code, string description) => Block(CodeTable, w =>
    {
        w.Write(1); Pointer(w, CodeEntry);
        Text(w, code); Text(w, description);
    });

    private static byte[] PatternBlock(string name, int? grids, int missing = 0) => Block(PatternElement, w =>
    {
        Pointer(w, Pattern);
        Text(w, name);
        if (grids is not int count) return;
        w.Write(count);
        for (int i = 0; i < missing; i++) w.Write(0u);
        for (int i = missing; i < count; i++) Pointer(w, Grid);
        for (int i = missing; i < count; i++) w.Write(0d);
    });

    private static byte[] RowBlock(string name) => Block(KeyRow, w => Text(w, name));

    private static WideBlockWalker.Walk Walked(byte[] block, WideBlockWalker? walker = null)
    {
        walker ??= RebarReader.CreateWalker(Schema());
        var walk = walker.Run(block, 0, block.Length, BitConverter.ToUInt16(block), trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        return walk;
    }

    private static void ReadPatternCaption(Dictionary<int, string?> captions, byte[] block, string? gridField = "m_grids")
    {
        var walker = RebarReader.CreateWalker(Schema(gridField));
        RebarReader.AddFillPatternCaption(captions, 1, walker, Walked(block, walker));
    }

    [Fact]
    public void WalkedAssemblyCodeTable_GivesTheDescriptionOfItsCode()
    {
        var codes = new Dictionary<string, string?>();
        RebarReader.AddAssemblyCodes(codes, Walked(CodeBlock("A10", "Foundations")));
        Assert.Equal("Foundations", Assert.Single(codes, code => code.Key == "A10").Value);
    }

    [Theory]
    [InlineData(2, 0, "Crosshatch")]
    [InlineData(0, 0, "<Solid fill>")]
    [InlineData(1, 1, null)]
    [InlineData(2, 1, null)]
    [InlineData(null, 0, null)]
    [InlineData(0, 0, "<Solid fill>", "m_gridsArr")]
    [InlineData(1, 0, "Crosshatch", "m_gridsArr")]
    public void WalkedFillPattern_IsNamedByItsLineGrids(int? grids, int missing, string? expected, string gridField = "m_grids")
    {
        var captions = new Dictionary<int, string?>();
        ReadPatternCaption(captions, PatternBlock("Crosshatch", grids, missing), grids.HasValue ? gridField : null);
        Assert.Equal(expected, captions.GetValueOrDefault(1));
    }

    [Fact]
    public void WalkedKeyRows_ThatDisagreeStayWithoutAName()
    {
        var names = new Dictionary<int, string?>();
        RebarReader.AddKeyName(names, Row, Walked(RowBlock("3")));
        Assert.Equal("3", names.GetValueOrDefault(Row));
        RebarReader.AddKeyName(names, Row, Walked(RowBlock("4")));
        Assert.Null(names[Row]);
        RebarReader.AddKeyName(names, Row, Walked(RowBlock("3")));
        Assert.Null(names[Row]);
    }

    // A partition stream without framing: a header record [id][size][payload][size] and a block [id][4][size][payload][size].
    private static byte[] Records(params byte[][] blocks)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        for (int i = 0; i < blocks.Length; i++)
        {
            w.Write((long)i + 1); w.Write(8); w.Write((ushort)Header); w.Write(new byte[6]); w.Write(8);
            w.Write((long)i + 1); w.Write(4); w.Write(blocks[i].Length); w.Write(blocks[i]); w.Write(blocks[i].Length);
        }
        return stream.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SceneTables_AreReadOnlyOnRequestAndFromExactWalks(bool readSceneTables)
    {
        // every second block has a byte that no field takes, so its walk is not exact
        var partition = Records(
            CodeBlock("A10", "Foundations"), [.. CodeBlock("B10", "Superstructure"), 0],
            PatternBlock("Crosshatch", 1), [.. PatternBlock("Sand", 1), 0],
            RowBlock("3"), [.. RowBlock("4"), 0]);
        var data = RebarReader.Read([[partition]], new FileSchema(Schema()), new HashSet<uint> { 1, 2, 3, 4, 5, 6 },
            readSceneTables: readSceneTables);

        Assert.Equal(readSceneTables ? ["A10"] : [], data.AssemblyDescriptions.Keys);
        Assert.Equal(readSceneTables ? [3] : [], data.FillPatternCaptions.Keys);
        Assert.Equal(readSceneTables ? [5] : [], data.KeyNames.Keys);
    }

    [Theory]
    [InlineData(false, "Sand")]
    [InlineData(true, "<Solid fill>")]
    public void CoarsePattern_TakesTheCaptionOnlyWithoutAReadPattern(bool readPattern, string expected)
    {
        var type = new Element
        {
            Id = 10, NativeRootClassName = "BasicWallType", SerializedHostTypeFields = new HostTypeFields(Row, 0, 1, 3, 0) { Layers = [] },
        };
        var info = new RevitFileInfo { Elements = [type], FillPatternCaptions = new Dictionary<int, string?> { [Row] = "Sand" } };
        if (readPattern)
            info.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [Row] = ("Solid", []) };

        var rows = new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true);

        Assert.Equal([expected], rows.Where(row => row.Name == "Coarse Scale Fill Pattern").Select(row => row.Value.Text));
    }
}
