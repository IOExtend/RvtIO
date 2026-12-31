using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>In a file read by its own schema a name the record stores comes before one taken from its block, and a record whose
/// classes declare no name has none.</summary>
public class OwnSchemaElementNameTests
{
    private static ParsingState State(bool ownSchema) =>
        new() { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };

    [Fact]
    public void ResolveElementName_OfAnOwnSchemaFile_PrefersTheStoredNameToTheBlockName()
    {
        var wide = State(true);
        wide.WideNames[10] = "AW4";
        wide.NativeElementNames[10] = "LowE1";
        Assert.Equal("AW4", ElementBuilder.ResolveElementName(10, wide));

        // the layout of Revit 2022 keeps its order
        var layout2022 = State(false);
        layout2022.WideNames[10] = "AW4";
        layout2022.NativeElementNames[10] = "LowE1";
        Assert.Equal("LowE1", ElementBuilder.ResolveElementName(10, layout2022));
    }

    [Theory]
    [InlineData("CurveElem")]
    [InlineData("Hub")]
    [InlineData("ReferencePoint")]
    [InlineData("AreaTypeElem")]
    [InlineData("TextNote")]
    [InlineData("SketchPlane")]
    [InlineData("WallSweep")]
    [InlineData("CurtainGridLine")]
    [InlineData("PostedWarningElem")]
    [InlineData("ConnectorElem")]
    [InlineData("LegendComponent")]
    [InlineData("Alignment")]
    [InlineData("SweepElem")]
    [InlineData("AreaLoad")]
    public void ResolveElementName_OfARecordWithoutANameField_IgnoresTheStringsNearIt(string rootClass)
    {
        var wide = State(true);
        wide.NativeRootClassNames[11] = rootClass;
        wide.ElemStrings[11] = ["Basic Wall"];
        wide.ElemScanStrings[11] = ["Basic Wall"];
        Assert.Null(ElementBuilder.ResolveElementName(11, wide));

        var layout2022 = State(false);
        layout2022.NativeRootClassNames[11] = rootClass;
        layout2022.ElemStrings[11] = ["Basic Wall"];
        Assert.Equal("Basic Wall", ElementBuilder.ResolveElementName(11, layout2022));
    }

    /// <summary>Its class declares no name, so an entry of the name table for it is a neighbour's as well.</summary>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "Overhead Lines")]
    public void ResolveElementName_OfARegenSplitter_IsEmptyInAnOwnSchemaFile(bool ownSchema, string? expected)
    {
        var state = State(ownSchema);
        state.NativeRootClassNames[12] = "RegenSplitterElem";
        state.ElementNameTable[12] = "Overhead Lines";
        state.NativeElementNames[12] = state.WideNames[12] = "Overhead Lines";
        state.ElemStrings[12] = state.ElemScanStrings[12] = ["Overhead Lines"];
        Assert.Equal(expected, ElementBuilder.ResolveElementName(12, state));
    }

    [Theory]
    [InlineData("RefPlane", null)]
    [InlineData("SysPanelFamSym", null)]
    [InlineData("HVACLoadBuildingTypeElem", "Basic Wall")] // its name is only in the strings of its own block
    [InlineData("Level", "Basic Wall")]
    public void ResolveElementName_OfAnElementWithoutAStoredName_TakesABlockStringOnlyWhereTheReaderDropsTheName(string rootClass, string? expected)
    {
        var wide = State(true);
        wide.NativeRootClassNames[14] = rootClass;
        wide.ElemStrings[14] = ["Basic Wall"];
        Assert.Equal(expected, ElementBuilder.ResolveElementName(14, wide));
    }

    /// <summary>A fill pattern has its name in its own block; a string that is only found near its id is another element's.</summary>
    [Theory]
    [InlineData(true, "FillPatternElem", "ANS", "ANS")]
    [InlineData(true, "FillPatternElem", null, null)]
    [InlineData(true, "Level", null, "ANS")]
    [InlineData(false, "FillPatternElem", null, "ANS")]
    public void ResolveElementName_OfAFillPattern_TakesOnlyAStringOfItsBlock(bool ownSchema, string rootClass, string? block, string? expected)
    {
        var state = State(ownSchema);
        state.NativeRootClassNames[17] = rootClass;
        if (block != null) state.ElemStrings[17] = [block];
        state.ElemScanStrings[17] = ["ANS"];
        Assert.Equal(expected, ElementBuilder.ResolveElementName(17, state));
    }

    /// <summary>The key of the color fill data of a room is no name, and the strings after it are of the same data. A scene keeps the
    /// same names.</summary>
    [Theory]
    [InlineData(true, "ColorFillSecondaryData|Color Fills", null)]
    [InlineData(true, "Kitchen|ColorFillSecondaryData", "Kitchen")]
    [InlineData(false, "ColorFillSecondaryData|Color Fills", "ColorFillSecondaryData")]
    public void ResolveElementName_OfARoom_IsNotTheKeyOfItsColorFillData(bool ownSchema, string found, string? expected)
    {
        var state = new ParsingState
        {
            WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true, KeepExportProvenance = false,
        };
        state.NativeRootClassNames[18] = "RoomElem";
        state.ElemStrings[18] = ["101"];
        state.ElemScanStrings[18] = [.. found.Split('|')];
        Assert.Equal(expected, ElementBuilder.ResolveElementName(18, state));
        ElementBuilder.CompactSceneNameCandidates(state);
        Assert.NotNull(state.SceneFallbackNames);
        Assert.Equal(expected, ElementBuilder.ResolveElementName(18, state));
    }

    /// <summary>A 3D viewer has the stored name of the view it belongs to; without one it keeps the string of its block.</summary>
    [Theory]
    [InlineData(true, "View 1", "View 1")]
    [InlineData(true, null, "SunAndSky")]
    [InlineData(false, "View 1", "SunAndSky")]
    public void ResolveElementName_OfA3DViewer_TakesTheNameOfItsView(bool ownSchema, string? viewName, string? expected)
    {
        var state = State(ownSchema);
        var viewer = new TfBlockDeserializer.NativeParams();
        viewer.Fields[WideNativeParams.ViewerViewKey] = 31;
        state.NativeParams[30] = viewer;
        state.NativeRootClassNames[30] = "Viewer3d";
        state.ElemStrings[30] = ["SunAndSky"];
        if (viewName != null) state.WideNames[31] = viewName;
        Assert.Equal(expected, ElementBuilder.ResolveElementName(30, state));
    }

    [Fact]
    public void ResolveElementName_OfASketch_IgnoresTheStringsNearIt()
    {
        var wide = State(true);
        wide.ElemClassIdx[12] = 4065; // VarSketch
        wide.ElemStrings[12] = ["Basic Wall"];
        Assert.Null(ElementBuilder.ResolveElementName(12, wide));
    }

    [Fact]
    public void ResolveElementName_OfASketchWithBlockBytesAsANativeName_HasNoneInAnOwnSchemaFile()
    {
        // the bytes the native name is cut from are not a string of a sketch
        var wide = State(true);
        wide.ElemClassIdx[13] = 4065;
        wide.NativeElementNames[13] = ",W|M5q";
        Assert.Null(ElementBuilder.ResolveElementName(13, wide));

        var layout2022 = State(false);
        layout2022.ElemClassIdx[13] = 4065;
        layout2022.NativeElementNames[13] = ",W|M5q";
        Assert.Equal(",W|M5q", ElementBuilder.ResolveElementName(13, layout2022));
    }

    [Fact]
    public void ResolveElementName_OfAPart_TakesTheOriginalTypeItStoresBeforeAStringNearIt()
    {
        var part = new TfBlockDeserializer.NativeParams();
        part.StringFields["1024:m_dPartOriginalTypeName"] = "(F)--1";
        var wide = State(true);
        wide.NativeParams[14] = part;
        wide.ElemScanStrings[14] = ["2.0mm"];
        Assert.Equal("(F)--1", ElementBuilder.ResolveElementName(14, wide));

        var layout2022 = State(false);
        layout2022.NativeParams[14] = part;
        layout2022.ElemScanStrings[14] = ["2.0mm"];
        Assert.Equal("2.0mm", ElementBuilder.ResolveElementName(14, layout2022));
    }

    /// <summary>A symbol names itself in its SymbolInfo, a tile pattern type by the pattern it holds; the string near the id is that of a
    /// neighbour. The Revit 2022 reading takes the SymbolInfo name as it is stored and does not know the pattern.</summary>
    [Theory]
    [InlineData("3905:m_name", "FamilySymbol", 1829, "Type A ", "Type A")]
    [InlineData("3905:m_name", "FamilySymbol", 1829, " 1", " 1")]
    [InlineData("tile:m_name", "TilePatternType", 0, "1/3 Step", "1/3 Step")]
    public void ResolveElementName_OfASymbol_TakesTheNameItStoresBeforeAStringNearIt(string field, string rootClass, int elementClass, string stored, string expected)
    {
        ParsingState With(bool ownSchema)
        {
            var state = State(ownSchema);
            var record = new TfBlockDeserializer.NativeParams();
            record.StringFields[field] = stored;
            state.NativeParams[15] = record;
            state.NativeRootClassNames[15] = rootClass;
            if (elementClass != 0) state.ElemClassIdx[15] = (ushort)elementClass;
            state.ElemStrings[15] = ["Neighbour"];
            return state;
        }

        Assert.Equal(expected, ElementBuilder.ResolveElementName(15, With(true)));
        Assert.Equal(rootClass == "TilePatternType" ? "Neighbour" : stored, ElementBuilder.ResolveElementName(15, With(false)));
    }

    /// <summary>A filter of a view stores its name and has no type; a view that guessed the filter as its type does not take the name away
    /// from it in the document.</summary>
    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, null, false)]
    public void PostProcess_KeepsTheStoredNameOfAnElementWithoutAType(bool ownSchema, bool? typeIsSymbol, bool keeps)
    {
        var state = State(ownSchema);
        state.WideNames[20] = "Hidden sections";
        state.NativeRootClassNames[20] = "ParameterFilterElement";
        var filter = new Element { Id = 20, TypeId = typeIsSymbol == null ? -1 : 21, Name = "Hidden sections", ReadByOwnSchema = ownSchema };
        var type = new Element { Id = 21, TypeId = -1, Name = "Another", NativeIsSymbol = typeIsSymbol };
        var info = new RevitFileInfo();
        info.Elements.AddRange([filter, type]);

        ElementBuilder.PostProcess(info, state);

        Assert.Equal(keeps, filter.StoresOwnName);
    }

    /// <summary>A space of a file read by its own schema keeps the room name it stores; a name that is not the stored one gives way to
    /// the name of the type, as it does in a file of Revit 2022.</summary>
    [Theory]
    [InlineData(true, "Corridor", "Corridor")]
    [InlineData(true, "Another", "Space")]
    [InlineData(false, "Corridor", "Space")]
    public void FromInfo_KeepsTheStoredNameOfASpace(bool ownSchema, string name, string expected)
    {
        var space = new Element { Id = 20, TypeId = 21, Name = name, Category = "OST_MEPSpaces", CategoryId = -2003600, ReadByOwnSchema = ownSchema };
        space.Parameters.Add(BipHelpers.MakeBipParam(-1006900, "ROOM_NAME", StorageType.String, "Corridor"));
        space.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 21));
        var info = new RevitFileInfo();
        info.Elements.AddRange([space, new Element { Id = 21, Name = "Space", NativeIsSymbol = true }]);

        Assert.Equal(expected, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 20).Name);
    }

    /// <summary>In a file read by its own schema an element without a name stays without one when the element its type link holds is
    /// no type; a type names it, and so does any linked element in a file of Revit 2022.</summary>
    [Theory]
    [InlineData(true, null, false, null)]
    [InlineData(true, null, true, "Style")]
    [InlineData(true, "Own", false, "Style")]
    [InlineData(false, null, false, "Style")]
    public void FromInfo_TakesANameForANamelessElementOnlyFromAType(bool ownSchema, string? name, bool typeIsSymbol, string? expected)
    {
        var viewer = new Element { Id = 20, TypeId = 21, Name = name, NativeIsSymbol = false, ReadByOwnSchema = ownSchema };
        viewer.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 21));
        var info = new RevitFileInfo();
        info.Elements.AddRange([viewer, new Element { Id = 21, Name = "Style", NativeIsSymbol = typeIsSymbol, ReadByOwnSchema = ownSchema }]);

        Assert.Equal(expected, RvtDocument.FromInfo(info).Elements.Single(e => e.Id == 20).Name);
    }

    [Fact]
    public void IsStoredParameterKey_OfAnOwnSchemaFile_AcceptsOnlyTheIdOfAParameterElement()
    {
        var wide = State(true);
        // no element classes indexed: nothing to judge by, every key stays
        Assert.True(ElementBuilder.IsStoredParameterKey(1342, wide));
        wide.OwnedElementClassRoots[500] = new StairComponentSource.ElementClassRoot(1, 2866);
        Assert.False(ElementBuilder.IsStoredParameterKey(1342, wide));
        Assert.False(ElementBuilder.IsStoredParameterKey(500, wide)); // class 2866 is a ParamDef, not a ParamElem
        wide.OwnedElementClassRoots[501] = new StairComponentSource.ElementClassRoot(1, 2874);
        Assert.True(ElementBuilder.IsStoredParameterKey(501, wide));

        var layout2022 = State(false);
        Assert.True(ElementBuilder.IsStoredParameterKey(1342, layout2022));
    }

    [Fact]
    public void StoredLevelName_OfAnOwnSchemaFile_TakesTheNameTheClassStores()
    {
        var fields = new Dictionary<string, string> { ["m_text"] = "\u0423\u0440\u043e\u0432\u0435\u043d\u044c?", ["1052:m_text"] = "5FL" };
        Assert.Equal("5FL", JsonReadFacts.StoredLevelName(fields, true));
        Assert.Equal("\u0423\u0440\u043e\u0432\u0435\u043d\u044c?", JsonReadFacts.StoredLevelName(fields, false));
        Assert.Equal("L1", JsonReadFacts.StoredLevelName(new Dictionary<string, string> { ["m_text"] = "L1" }, true));
        Assert.Null(JsonReadFacts.StoredLevelName(new Dictionary<string, string>(), true));
    }
}
