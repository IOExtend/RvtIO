using System.Text;
using RvtIO.Export;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Names and string built-in parameters an element must not take from bytes that are not its own.</summary>
public class GraphicStyleForeignDataTests
{
    private const int Bip = -1002500;
    private const ushort GraphicStyleClass = 2050;

    [Fact]
    public void CollectBipStrings_TakesNothingFromARunThatNoCopyOfItsSizeCloses()
    {
        // Two byte runs that read as block headers stand in front of the record of element 123: one names an element
        // without a record of its own, one names element 123, whose first value of a parameter is the one that stays.
        byte[] chunk =
        [
            .. Run(456, KeyedString(Bip, "Foreign")),
            .. Run(123, KeyedString(Bip, "Foreign")),
            .. Item(123, KeyedString(Bip, "Own")),
        ];
        var state = new ParsingState();

        BlockParser.CollectBipStrings(chunk, state);

        Assert.False(state.BipKeyedStrings.ContainsKey(456));
        Assert.Equal("Own", state.BipKeyedStrings[123][Bip]);
    }

    [Fact]
    public void ResolveElementName_OfAGraphicStyle_TakesNoNameFromItsStringsOrFromNearbyOnes()
    {
        var state = new ParsingState();
        foreach (uint id in new uint[] { 30, 31 })
        {
            state.ElemStrings[id] = ["In its block"];
            state.ElemScanStrings[id] = ["Nearby"];
        }
        state.ElemScanStrings[32] = ["Nearby"];
        state.ElemScanStrings[33] = ["Nearby"];
        state.ElemClassIdx[30] = GraphicStyleClass;
        state.ElemClassIdx[32] = GraphicStyleClass;
        state.ElemClassIdx[33] = GraphicStyleClass;
        state.ElementNameTable[33] = "Stored";
        // despite its name the map holds what a look through a block's bytes took for a name
        state.ElemClassIdx[34] = GraphicStyleClass;
        state.NativeElementNames[34] = "From bytes";
        state.NativeElementNames[35] = "From bytes too";

        Assert.Null(ElementBuilder.ResolveElementName(30, state));
        Assert.Equal("In its block", ElementBuilder.ResolveElementName(31, state));
        Assert.Null(ElementBuilder.ResolveElementName(32, state));
        Assert.Equal("Stored", ElementBuilder.ResolveElementName(33, state));
        Assert.Null(ElementBuilder.ResolveElementName(34, state));
        Assert.Equal("From bytes too", ElementBuilder.ResolveElementName(35, state));
    }

    [Fact]
    public void ValidatedName_OfAGraphicStyle_IsNeverThatOfALinkedType()
    {
        var type = new Element { Id = 11, ValidatedIfcTypeOwnName = "Type name" };
        var style = new Element { Id = 30, TypeId = 11, Parameters = [TypeParameter(11)] };
        var instance = new Element { Id = 40, TypeId = 11, Parameters = [TypeParameter(11)] };
        var byId = new[] { type, style, instance }.ToDictionary(element => element.Id);
        var counts = byId.Keys.ToDictionary(id => id, _ => 1);
        var state = new ParsingState();
        state.ElemClassIdx[30] = GraphicStyleClass;

        Assert.Null(ValidatedElementNames.Resolve(style, byId, counts, state));
        Assert.Equal("Type name", ValidatedElementNames.Resolve(instance, byId, counts, state)?.Name);
    }

    [Fact]
    public void PostProcess_GivesAGraphicStyleNoTypeNameAndNoFamilyName()
    {
        var type = new Element { Id = 11, TypeId = -1, Name = "Type name" };
        var byTypeId = new Element { Id = 30, TypeId = 11 };
        var byTypeParameter = new Element { Id = 31, TypeId = -1, Parameters = [TypeParameter(11)] };
        var instance = new Element { Id = 40, TypeId = 11 };
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, byTypeId, byTypeParameter, instance]);
        var state = new ParsingState();
        state.ElemClassIdx[30] = GraphicStyleClass;
        state.ElemClassIdx[31] = GraphicStyleClass;
        state.ElementNameTable[11] = "Type name";
        // the name entry of the type leads to that of its family
        state.NameEntryParentHolder[11] = 1;
        state.NameHolderTarget[1] = 2;
        state.ElementNameTable[2] = "Family";

        ElementBuilder.PostProcess(info, state);

        Assert.Null(byTypeId.Name);
        Assert.Null(byTypeParameter.Name);
        Assert.Equal("Type name", instance.Name);
        Assert.Null(byTypeId.FamilyName);
        Assert.Null(byTypeParameter.FamilyName);
        Assert.Equal("Family", instance.FamilyName);
    }

    [Fact]
    public void Document_GivesAGraphicStyleNoTypeNameAndNoFamilyName()
    {
        var type = new Element { Id = 11, TypeId = -1, Name = "Type name", FamilyName = "Family" };
        var style = new Element { Id = 30, NativeRecordClass = GraphicStyleClass, Parameters = [TypeParameter(11)] };
        var instance = new Element { Id = 40, Parameters = [TypeParameter(11)] };
        var info = new RevitFileInfo();
        info.Elements.AddRange([type, style, instance]);

        // the document works on copies of the elements
        var copies = RvtDocument.FromInfo(info).Elements.ToDictionary(element => element.Id);

        Assert.Null(copies[30].Name);
        Assert.Null(copies[30].FamilyName);
        Assert.Equal("Type name", copies[40].Name);
        Assert.Equal("Family", copies[40].FamilyName);
    }

    private static Parameter TypeParameter(int typeId) =>
        BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, typeId);

    // [built-in parameter id][length in characters][UTF-16]
    private static byte[] KeyedString(int bip, string text) =>
        [.. BitConverter.GetBytes(bip), .. BitConverter.GetBytes(text.Length), .. Encoding.Unicode.GetBytes(text)];

    // [owner][checksum][size][class, two bytes of padding, data][size]
    private static byte[] Item(uint owner, byte[] data)
    {
        byte[] body = [.. BitConverter.GetBytes((ushort)3708), 0, 0, .. data];
        return [.. BitConverter.GetBytes(owner), 0, 0, 0, 0, .. BitConverter.GetBytes(body.Length), .. body,
            .. BitConverter.GetBytes(body.Length)];
    }

    // looks like a header to a walk by sizes: the size leads to the next byte after the run, but no copy of it closes it
    private static byte[] Run(uint owner, byte[] data)
    {
        int size = 4 + data.Length + 4;
        return [.. BitConverter.GetBytes(owner), 0, 0, 0, 0, .. BitConverter.GetBytes(size), 0, 0, 0, 0, .. data,
            .. new byte[size - data.Length]];
    }
}
