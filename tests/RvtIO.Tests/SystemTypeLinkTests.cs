using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A duct or piping system type is a type itself: no type is guessed for it, and it keeps its own name.</summary>
public class SystemTypeLinkTests
{
    private const ushort HvacSystemType = 3189, PipingSystemType = 3229, PipingSystem = 3228, FamilySymbol = 1829;
    private const int PipingSystemCategory = -2008043;

    [Theory]
    [InlineData(HvacSystemType)]
    [InlineData(PipingSystemType)]
    public void ResolveElementName_OfASystemType_TakesTheStoredNameBeforeTheStringsNearTheId(ushort systemType)
    {
        var state = new ParsingState();
        foreach (uint id in new uint[] { 1100, 1200, 1300, 1400 })
        {
            state.ElemClassIdx[id] = id == 1400 ? FamilySymbol : systemType;
            state.ElemStrings[id] = ["In its block"];
            state.NativeParams[id] = new();
            if (id != 1200) state.NativeParams[id].StringFields["3905:m_name"] = "Stored name";
        }
        state.ElementNameTable[1300] = "Table name";

        Assert.Equal("Stored name", ElementBuilder.ResolveElementName(1100, state));
        Assert.Equal("In its block", ElementBuilder.ResolveElementName(1200, state));
        Assert.Equal("Table name", ElementBuilder.ResolveElementName(1300, state));
        // the order of the sources is that of a system type only
        Assert.Equal("In its block", ElementBuilder.ResolveElementName(1400, state));
    }

    [Fact]
    public void PostProcess_GivesASystemTypeNoNameFromATypeLinkItAlreadyCarries()
    {
        var other = SystemTypeElement(1100, "Supply water", []);
        var unnamed = SystemTypeElement(1200, "", []);
        unnamed.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1100));
        var state = new ParsingState();
        state.ElemClassIdx[1100] = PipingSystemType;
        state.ElemClassIdx[1200] = PipingSystemType;
        state.ElementNameTable[1100] = "Supply water";
        state.NativeParams[1100] = new(); // the classes of the elements are applied with their records
        var info = new RevitFileInfo();
        info.Elements.AddRange([other, unnamed]);

        ElementBuilder.PostProcess(info, state);

        Assert.True(string.IsNullOrEmpty(unnamed.Name), unnamed.Name);
        var document = RvtDocument.FromInfo(info);
        Assert.True(string.IsNullOrEmpty(document.GetElement(1200)!.Name), document.GetElement(1200)!.Name);
    }

    [Fact]
    public void Document_CountsASystemTypeThatNothingUsesAsAType()
    {
        var state = new ParsingState();
        state.ElemClassIdx[1100] = PipingSystemType;
        state.NativeParams[1100] = new();
        var info = new RevitFileInfo();
        info.Elements.Add(SystemTypeElement(1100, "Supply water", []));
        ElementBuilder.PostProcess(info, state);

        var document = RvtDocument.FromInfo(info);

        Assert.Contains(1100, document.TypeElementIds);
    }

    [Fact]
    public void PostProcess_GivesASystemTypeNoTypeAndASystemItsStoredType()
    {
        // the second type was copied from the first and still refers to it
        var original = SystemTypeElement(1100, "Supply water", []);
        var copied = SystemTypeElement(1200, "Drain water", [1100]);
        var system = SystemTypeElement(1300, "System", [1100, 1200]);
        // another element of the first type, which makes it a known type to the guesses
        var typed = SystemTypeElement(1400, "Other system", []);
        typed.Parameters.Add(BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 1100));
        var state = new ParsingState();
        state.ElemClassIdx[1100] = PipingSystemType;
        state.ElemClassIdx[1200] = PipingSystemType;
        state.ElemClassIdx[1300] = PipingSystem;
        state.ElemClassIdx[1400] = PipingSystem;
        state.NativeParams[1300] = new();
        state.NativeParams[1300].Fields["3170:m_typeId"] = 1200;
        var info = new RevitFileInfo();
        info.Elements.AddRange([original, copied, system, typed]);

        ElementBuilder.PostProcess(info, state);

        AssertNoType(copied);
        Assert.Equal("Drain water", copied.Name);
        Assert.Equal(1200, system.TypeId);
        var document = RvtDocument.FromInfo(info);
        AssertNoType(document.GetElement(1200)!);
        Assert.Equal("Drain water", document.GetElement(1200)!.Name);
        Assert.Equal(1200, document.GetElement(1300)!.FamilyTypeId);
    }

    private static Element SystemTypeElement(int id, string name, int[] references) => new()
    {
        Id = id, TypeId = -1, Name = name, CategoryId = PipingSystemCategory, Category = "OST_PipingSystem",
        References = [.. references],
    };

    private static void AssertNoType(Element element)
    {
        Assert.True(element.TypeId <= 0, $"type id {element.TypeId}");
        foreach (int parameter in new[] { -1002050, -1002052, -1002000, -1002051 })
            Assert.False(element.ParameterById(parameter)?.Value is int value && value > 0, $"parameter {parameter}");
    }
}
