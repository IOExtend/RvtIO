using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>In a file with 64-bit element ids read without the Revit 2022 layout no name table or string scan reaches the
/// element, so a duct or piping system type is named by the name its own record stores.</summary>
public class WideSystemTypeNameTests
{
    private const ushort HvacSystemType = 3189, PipingSystemType = 3229, FamilySymbol = 1829;

    [Theory]
    [InlineData(HvacSystemType)]
    [InlineData(PipingSystemType)]
    public void CreateElemTableElement_NamesASystemTypeByItsStoredName(ushort systemType)
    {
        var state = WideState();
        AddRecord(state, 1100, systemType, "Supply air");

        var element = ElementBuilder.CreateElemTableElement(1100, 0, state, []);

        Assert.Equal("Supply air", element.Name);
    }

    [Fact]
    public void CreateElemTableElement_KeepsASystemTypeWithoutAStoredNameUnnamed()
    {
        var state = WideState();
        AddRecord(state, 1100, PipingSystemType, " ");
        state.ElemStrings[1100] = ["A string near its id"];

        var element = ElementBuilder.CreateElemTableElement(1100, 0, state, []);

        Assert.Null(element.Name);
    }

    [Fact]
    public void CreateElemTableElement_NamesOnlyASystemTypeOfAWideIdFile()
    {
        var state = WideState();
        AddRecord(state, 1100, FamilySymbol, "Family type");

        var element = ElementBuilder.CreateElemTableElement(1100, 0, state, []);

        Assert.Null(element.Name);
    }

    private static ParsingState WideState() => new() { WideSchema = new FileSchema(new SchemaDocument()) };

    private static void AddRecord(ParsingState state, uint id, ushort recordClass, string storedName)
    {
        state.ElemClassIdx[id] = recordClass;
        state.NativeParams[id] = new();
        state.NativeParams[id].StringFields["3905:m_name"] = storedName;
    }
}
