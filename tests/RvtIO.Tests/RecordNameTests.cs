using RvtIO.Internal;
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
    public void ResolveElementName_PrefersTheNamesOfTheOtherSourcesToTheStoredOne()
    {
        var state = new ParsingState();
        foreach (uint id in new uint[] { 30, 31, 32, 33 }) Record(state, id, TextNoteType, ("3905:m_name", "Stored"));
        state.ElementNameTable[30] = "Table name";
        state.NativeElementNames[31] = "Native name";
        state.WideNames[32] = "Name from the schema walk";
        state.ElemStrings[33] = ["In its block"];

        Assert.Equal("Table name", ElementBuilder.ResolveElementName(30, state));
        Assert.Equal("Native name", ElementBuilder.ResolveElementName(31, state));
        Assert.Equal("Name from the schema walk", ElementBuilder.ResolveElementName(32, state));
        Assert.Equal("In its block", ElementBuilder.ResolveElementName(33, state));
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

    private static void Record(ParsingState state, uint id, ushort classIndex, params (string Field, string Value)[] strings)
    {
        state.ElemClassIdx[id] = classIndex;
        state.NativeParams[id] = new();
        foreach (var (field, value) in strings) state.NativeParams[id].StringFields[field] = value;
        state.ElemScanStrings[id] = ["Nearby"];
    }
}
