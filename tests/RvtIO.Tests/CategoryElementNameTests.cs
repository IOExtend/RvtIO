using RvtIO.Export;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The name of a category element is the one the file stores for it; a name found near its id is another element's.</summary>
public class CategoryElementNameTests
{
    [Fact]
    public void ResolveElementName_OfACategoryElement_IsItsStoredNameOrNone()
    {
        var state = new ParsingState();
        // every element has a string near its id and in its block, and a name the schema walk found
        foreach (uint id in new uint[] { 30, 31, 32, 33, 34, 35 })
        {
            state.ElemScanStrings[id] = ["Nearby"];
            state.ElemStrings[id] = ["In its block"];
            state.WideNames[id] = "From the schema walk";
        }
        state.CategoryNames[30] = (1, "");             // the file stores no name for it
        state.CategoryNames[31] = (1, "Layer A");      // the file stores its name
        state.CategoryNames[32] = (2, null);           // a repeated block says nothing
        state.CategoryNames[33] = (1, null);           // a block that did not decode says nothing
        state.CategoryNames[34] = (1, "");
        state.ElementNameTable[34] = "Table name";     // the name table of the file is another source of own names

        Assert.Null(ElementBuilder.ResolveElementName(30, state));
        Assert.Equal("Layer A", ElementBuilder.ResolveElementName(31, state));
        Assert.Equal("From the schema walk", ElementBuilder.ResolveElementName(32, state));
        Assert.Equal("From the schema walk", ElementBuilder.ResolveElementName(33, state));
        Assert.Equal("Table name", ElementBuilder.ResolveElementName(34, state));
        // an element that is no category element keeps the names of the other sources
        Assert.Equal("From the schema walk", ElementBuilder.ResolveElementName(35, state));
    }

    [Fact]
    public void ResolveElementName_OfACategoryElementWithoutAStoredName_IgnoresTheStringsNearItsId()
    {
        var state = new ParsingState();
        foreach (uint id in new uint[] { 30, 31, 32, 33, 34 })
        {
            state.ElemScanStrings[id] = ["Nearby"];
            state.ElemStrings[id] = ["In its block"];
        }
        foreach (uint id in new uint[] { 30, 31, 32, 33 }) state.ElemClassIdx[id] = CategoryElementClass;
        state.CategoryNames[30] = (2, null);           // a repeated block says nothing
        state.CategoryNames[31] = (1, null);           // a block that did not decode says nothing
        state.NativeElementNames[33] = "Own native name";
        // 32 has no entry at all; 34 is no category element

        Assert.Null(ElementBuilder.ResolveElementName(30, state));
        Assert.Null(ElementBuilder.ResolveElementName(31, state));
        Assert.Null(ElementBuilder.ResolveElementName(32, state));
        Assert.Equal("Own native name", ElementBuilder.ResolveElementName(33, state));
        Assert.NotNull(ElementBuilder.ResolveElementName(34, state));
    }

    private const ushort CategoryElementClass = 632;

    [Fact]
    public void ValidatedName_OfACategoryElement_IsNeverThatOfALinkedType()
    {
        var type = new Element { Id = 11, ValidatedIfcTypeOwnName = "Type name" };
        var category = new Element { Id = 30, TypeId = 11, Parameters = [TypeParameter(11)] };
        var instance = new Element { Id = 40, TypeId = 11, Parameters = [TypeParameter(11)] };
        var byId = new[] { type, category, instance }.ToDictionary(element => element.Id);
        var counts = byId.Keys.ToDictionary(id => id, _ => 1);
        var state = new ParsingState();
        state.ElemClassIdx[30] = CategoryElementClass;

        Assert.Null(ValidatedElementNames.Resolve(category, byId, counts, state));
        Assert.Equal("Type name", ValidatedElementNames.Resolve(instance, byId, counts, state)?.Name);
    }

    [Fact]
    public void PostProcess_GivesACategoryElementNoTypeNameAndNoFamilyName()
    {
        var type = new Element { Id = 11, TypeId = -1, Name = "Type name" };
        var unnamed = new Element { Id = 30, TypeId = 11 };
        var byTypeParameter = new Element { Id = 31, TypeId = -1, Parameters = [TypeParameter(11)] };
        var named = new Element { Id = 32, TypeId = 11, Name = "Layer A" };
        var instance = new Element { Id = 40, TypeId = 11 };
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, unnamed, byTypeParameter, named, instance]);
        var state = new ParsingState();
        foreach (uint id in new uint[] { 30, 31, 32 }) state.ElemClassIdx[id] = CategoryElementClass;
        state.ElementNameTable[11] = "Type name";
        // the name entry of the type leads to that of its family
        state.NameEntryParentHolder[11] = 1;
        state.NameHolderTarget[1] = 2;
        state.ElementNameTable[2] = "Family";

        ElementBuilder.PostProcess(info, state);

        Assert.Null(unnamed.Name);
        Assert.Null(byTypeParameter.Name);
        Assert.Equal("Layer A", named.Name);
        Assert.Equal("Type name", instance.Name);
        Assert.Null(unnamed.FamilyName);
        Assert.Null(byTypeParameter.FamilyName);
        Assert.Null(named.FamilyName);
        Assert.Equal("Family", instance.FamilyName);
    }

    [Fact]
    public void Document_GivesACategoryElementNoTypeNameAndNoFamilyName()
    {
        var type = new Element { Id = 11, TypeId = -1, Name = "Type name", FamilyName = "Family" };
        var unnamed = new Element { Id = 30, NativeRecordClass = CategoryElementClass, Parameters = [TypeParameter(11)] };
        var named = new Element { Id = 31, Name = "Layer A", NativeRecordClass = CategoryElementClass, Parameters = [TypeParameter(11)] };
        var instance = new Element { Id = 40, Parameters = [TypeParameter(11)] };
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, unnamed, named, instance]);

        // the document works on copies of the elements
        var copies = RvtDocument.FromInfo(info).Elements.ToDictionary(element => element.Id);

        Assert.Null(copies[30].Name);
        Assert.Null(copies[30].FamilyName);
        Assert.Equal("Layer A", copies[31].Name);
        Assert.Null(copies[31].FamilyName);
        Assert.Equal("Type name", copies[40].Name);
        Assert.Equal("Family", copies[40].FamilyName);
    }

    private static Parameter TypeParameter(int typeId) =>
        BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, typeId);
}
