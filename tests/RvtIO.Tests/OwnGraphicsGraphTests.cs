using RvtIO.Parsing;
using Xunit;
using static RvtIO.Tests.OwnGraphicsLayouts;

namespace RvtIO.Tests;

/// <summary>The graph of a GElement of a file read by its own class schema: the GInfo and the identifiers lie as the file stores them
/// (wider, the category first), fields only the file has are passed over, and class tags are the file's numbers.</summary>
public class OwnGraphicsGraphTests
{
    private const long HighHalf = 0x1_0000_0000L;

    // The root GElement and one InstanceInfo behind it. The category and the symbol id carry a high half where the file's
    // identifiers are eight bytes wide: reading four of them would put the other half into the next field.
    private static byte[] Block(int width, bool categoryFirst, int shift = 0, long? wideType = null, bool extraField = false,
        long? wideFlags = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var wire = new Wire(writer, width, categoryFirst, shift);
        long high = width == 8 ? HighHalf : 0;
        Open(writer, 93, shift);
        wire.Info(7, 3, high | 77, 0x88004u);
        writer.Write(1u);
        wire.Pointer(uint.MaxValue, 2238);
        wire.Doubles(12);
        if (wideType is long type) writer.Write(type); else writer.Write(5);
        if (wideFlags is long flags) writer.Write(flags); else writer.Write(0x55u);
        if (extraField) writer.Write(0x0123_4567_89AB_CDEFL);
        wire.Doubles(12);
        wire.Id(high | 123);
        writer.Write(0u); // the document pointer: none
        return Close(stream, writer);
    }

    private static TfBlockDeserializer.OwnGElementGeometryGraph? Read(byte[] bytes, out string? failure) =>
        TfBlockDeserializer.ExtractOwnGElementGeometryGraph(bytes, 0, BitConverter.ToUInt32(bytes, 8), 2007, out failure);

    private static TfBlockDeserializer.GElementGraphField Field(TfBlockDeserializer.GElementGraphNode node, string name) =>
        node.Fields.Single(f => f.Name == name);

    [Theory]
    [InlineData(4, false, false)] // no layout of the file: Revit 2022
    [InlineData(4, false, true)]
    [InlineData(8, false, true)]
    [InlineData(8, true, true)]
    public void TheGInfoAndTheSymbolIdAreReadWhereAndAsWideAsTheFileStoresThem(int width, bool categoryFirst, bool viewed)
    {
        byte[] bytes = Block(width, categoryFirst);
        var layout = categoryFirst ? Layout(width, 0, CategoryFirst) : Layout(width);
        using var scope = viewed ? TfBlockDeserializer.UseFile(layout, null) : null;

        var graph = Read(bytes, out var failure)!;

        Assert.Null(failure);
        Assert.Equal(2, graph.Nodes.Count);
        var info = Field(graph.Nodes[0], "m_GInfo").Items.Single();
        Assert.Equal(new long[] { 7, 3, 77, 0x88004 }, info.Values);
        Assert.Equal(12 + width, info.End - info.Start);
        var symbol = Field(graph.Nodes[1], "m_symbolId").Items.Single().Fields.Single().Items.Single();
        Assert.Equal(new long[] { 123 }, symbol.Values);
        Assert.Equal(width, symbol.End - symbol.Start);
        Assert.Equal(bytes.Length - 4, graph.End);
    }

    [Fact]
    public void ASavedFieldOnlyTheFileHasIsPassedOverAndTheFieldsBehindItStayInPlace()
    {
        byte[] bytes = Block(8, false, extraField: true);
        var layout = Layout(8, 0, Adds(2007, StoredField("m_ownerKey64", 11)));
        using var scope = TfBlockDeserializer.UseFile(layout, null);

        var graph = Read(bytes, out var failure)!;

        Assert.Null(failure);
        var extra = Field(graph.Nodes[0], "~m_ownerKey64");
        Assert.Empty(extra.Items);
        Assert.Equal(8, extra.End - extra.Start);
        Assert.Equal(new long[] { 123 }, Field(graph.Nodes[1], "m_symbolId").Items.Single().Fields.Single().Items.Single().Values);

        // The weak-reference walk of the graph does not look the passed-over field up among the fields of Revit 2022.
        var references = TfBlockDeserializer.SelectOwnGElementFreshArchiveReferences(graph, out var archiveFailure);
        Assert.Null(archiveFailure);
        Assert.NotNull(references);
        Assert.True(references.Complete);
    }

    [Theory]
    [InlineData(5L, true)]
    [InlineData(3_000_000_000L, false)]
    [InlineData(HighHalf | 5L, false)]
    public void AWidenedGraphicsTypeKeepsItsValueOnlyIfItFits(long value, bool fits)
    {
        byte[] bytes = Block(8, false, wideType: value);
        var layout = Layout(8, 0, Replaces(2008, "m_gElemType", StoredField("m_gElemType64", 11)));
        using var scope = TfBlockDeserializer.UseFile(layout, null);

        var graph = Read(bytes, out var failure)!;

        Assert.Null(failure);
        var type = Field(graph.Nodes[0], "m_gElemType").Items.Single();
        Assert.Equal(fits ? [value] : [], type.Values);
        Assert.Equal(8, type.End - type.Start);
        Assert.Equal(new long[] { 0x55 }, Field(graph.Nodes[0], "m_flags").Items.Single().Values);
    }

    [Theory]
    [InlineData(3_000_000_000L, true)]
    [InlineData((long)uint.MaxValue, true)]
    [InlineData(HighHalf, false)]
    public void WidenedUnsignedGraphicsFlagsKeepTheFullUInt32Range(long value, bool fits)
    {
        byte[] bytes = Block(8, false, wideFlags: value);
        var layout = Layout(8, 0, Replaces(2008, "m_flags", StoredField("m_flags64", 11)));
        using var scope = TfBlockDeserializer.UseFile(layout, null);

        var graph = Read(bytes, out var failure)!;

        Assert.Null(failure);
        var flags = Field(graph.Nodes[0], "m_flags").Items.Single();
        Assert.Equal(fits ? [value] : [], flags.Values);
        Assert.Equal(8, flags.End - flags.Start);
        Assert.Equal(new long[] { 123 }, Field(graph.Nodes[1], "m_symbolId").Items.Single().Fields.Single().Items.Single().Values);
    }

    [Fact]
    public void ThePointerOfAFileWithRenumberedClassesNamesTheClassOfRevit2022()
    {
        byte[] bytes = Block(4, false, shift: 5000);
        using var scope = TfBlockDeserializer.UseFile(Layout(4, 5000), null);

        var graph = Read(bytes, out var failure)!;

        Assert.Null(failure);
        Assert.Equal((ushort)2238, graph.Nodes[1].ClassId);
        Assert.Equal((ushort?)2238, Field(graph.Nodes[0], "m_subNodes").Items.Single().Pointer!.ClassId);
        // the class tag of the block itself is the file's number too
        Assert.Equal(2007 + 5000, BitConverter.ToUInt16(bytes, 12));
    }
}
