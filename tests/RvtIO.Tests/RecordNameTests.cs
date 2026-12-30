using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A record that stores its name keeps it: a string found near its id is often another record's.</summary>
public class RecordNameTests
{
    private const ushort Font = 1926, TextNoteType = 3972, Dimension = 2335, SketchPlane = 3607, Sketch = 4065;

    [Fact]
    public void ResolveElementName_TakesTheStoredNameBeforeAStringNearTheId()
    {
        var state = new ParsingState();
        Record(state, 30, TextNoteType, ("3905:m_name", "Own type name"), ("1923:m_name", "Arial"));
        Record(state, 31, Font, ("1923:m_name", "Arial"));

        Assert.Equal("Own type name", ElementBuilder.ResolveElementName(30, state));
        Assert.Equal("Arial", ElementBuilder.ResolveElementName(31, state));
    }

    [Fact]
    public void ResolveElementName_PrefersTheNameTableToTheStoredName_AndTheStoredNameToBlockStrings()
    {
        var state = new ParsingState();
        foreach (uint id in new uint[] { 30, 31, 32, 33 }) Record(state, id, TextNoteType, ("3905:m_name", "Stored"));
        state.ElementNameTable[30] = "Table name";
        state.NativeElementNames[31] = "First string of the block, e.g. a Type Comments text";
        state.WideNames[32] = "Name from the schema walk";
        state.ElemStrings[33] = ["In its block"];

        Assert.Equal("Table name", ElementBuilder.ResolveElementName(30, state));
        foreach (uint id in new uint[] { 31, 32, 33 })
            Assert.Equal("Stored", ElementBuilder.ResolveElementName(id, state));
    }

    [Fact]
    public void ResolveElementName_GivesNoNameToAnInternalStyle()
    {
        var state = new ParsingState();
        Record(state, 30, TextNoteType, ("3905:m_name", "SecretInternalStyle"));
        state.NativeElementNames[30] = "First string of the block";

        Assert.Null(ElementBuilder.ResolveElementName(30, state));
    }

    [Fact]
    public void ResolveElementName_WithoutAStoredName_KeepsTheStringNearTheId()
    {
        var state = new ParsingState();
        Record(state, 30, TextNoteType, ("1923:m_name", "Arial")); // the face of the font that the type holds
        Record(state, 31, TextNoteType, ("3905:m_name", ""));
        Record(state, 32, Dimension, ("3905:m_name", "Arial"));   // a symbol info that a dimension holds
        state.ElemScanStrings[33] = ["Nearby"];                   // no decoded record

        foreach (uint id in new uint[] { 30, 31, 32, 33 })
            Assert.Equal("Nearby", ElementBuilder.ResolveElementName(id, state));
    }

    [Fact]
    public void ResolveElementName_OfASketchRecordOutsideTheElementTable_IsNone()
    {
        var state = new ParsingState();
        Record(state, 30, SketchPlane);
        Record(state, 31, Sketch);
        Record(state, 32, SketchPlane);
        Record(state, 33, Sketch);
        state.ElemTable[32] = 0;
        state.ElemTable[33] = 0;

        Assert.Null(ElementBuilder.ResolveElementName(30, state));
        Assert.Null(ElementBuilder.ResolveElementName(31, state));
        // an element of the table keeps what the reader found for it
        Assert.Equal("Nearby", ElementBuilder.ResolveElementName(32, state));
        Assert.Equal("Nearby", ElementBuilder.ResolveElementName(33, state));
    }

    [Fact]
    public void ResolveElementName_OfAScratchRead_KeepsTheOrderOfTheReadThatKeepsTheStrings()
    {
        var state = new ParsingState();
        Record(state, 30, TextNoteType, ("3905:m_name", "Own type name"));
        Record(state, 31, TextNoteType, ("3905:m_name", "Stored"));
        state.ElemStrings[31] = ["In its block"];
        Record(state, 32, SketchPlane);
        Record(state, 33, TextNoteType, ("3905:m_name", ""));
        state.ElemScanStrings[34] = ["Nearby"];
        ElementBuilder.CompactSceneNameCandidates(state);

        // the stored name comes before the block's strings and those found near the id
        Assert.Equal("Own type name", ElementBuilder.ResolveElementName(30, state));
        Assert.Equal("Stored", ElementBuilder.ResolveElementName(31, state));
        Assert.Null(ElementBuilder.ResolveElementName(32, state));
        Assert.Equal("Nearby", ElementBuilder.ResolveElementName(33, state));
        Assert.Equal("Nearby", ElementBuilder.ResolveElementName(34, state));
    }

    [Fact]
    public void ARecordThatStoresItsName_TakesNoneOverItsTypeLink()
    {
        var type = new Element { Id = 11, TypeId = -1, Name = "Type name" };
        var linkedByTypeId = new Element { Id = 30, TypeId = 11, Name = "Stored" };
        var linkedByTypeParameter = new Element { Id = 31, TypeId = -1, Name = "Stored", Parameters = [TypeParameter(11)] };
        var instance = new Element { Id = 40, TypeId = 11, Name = "Nearby" };
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, linkedByTypeId, linkedByTypeParameter, instance]);
        var state = new ParsingState();
        Record(state, 30, TextNoteType, ("3905:m_name", "Stored"));
        Record(state, 31, TextNoteType, ("3905:m_name", "Stored"));
        state.ElementNameTable[11] = "Type name";

        ElementBuilder.PostProcess(info, state);
        // the reader's pass and the document's each copy type names
        Assert.Equal("Stored", linkedByTypeId.Name);
        Assert.Equal("Stored", linkedByTypeParameter.Name);
        Assert.Equal("Type name", instance.Name);
        var copies = RvtDocument.FromInfo(info).Elements.ToDictionary(element => element.Id);

        Assert.Equal("Stored", copies[30].Name);
        Assert.Equal("Stored", copies[31].Name);
        Assert.Equal("Type name", copies[40].Name);
    }

    private static Parameter TypeParameter(int typeId) =>
        new() { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, StorageType = StorageType.ElementId, Value = typeId };

    private static void Record(ParsingState state, uint id, ushort classIndex, params (string Field, string Value)[] strings)
    {
        state.ElemClassIdx[id] = classIndex;
        state.NativeParams[id] = new();
        foreach (var (field, value) in strings) state.NativeParams[id].StringFields[field] = value;
        state.ElemScanStrings[id] = ["Nearby"];
    }
}
