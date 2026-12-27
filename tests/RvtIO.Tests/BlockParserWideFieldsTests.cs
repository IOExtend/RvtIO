using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The base fields of an element in a block of a file of 64-bit identifiers:
/// the same layout as the Revit 2022 one with identifiers of eight bytes.</summary>
public class BlockParserWideFieldsTests
{
    private static SchemaField Field(string name, byte type) => new(name, type, 0, 0, null, null, null, null);

    private static FileLayout WideLayout()
    {
        var own = new SchemaDocument { Classes = [new(1, "Identifier", 0, 2, [Field("m_id64", 11)], [])] };
        var canonical = new SchemaDocument { Classes = [new(1, "Identifier", 0, 1, [Field("m_id", 4)], [])] };
        return new FileLayout(own, canonical, 8);
    }

    private static byte[] Wide(params long[] words)
    {
        var bytes = new byte[words.Length * 8];
        for (int i = 0; i < words.Length; i++) BitConverter.GetBytes(words[i]).CopyTo(bytes, i * 8);
        return bytes;
    }

    [Fact]
    public void BaseFieldsAreReadFromIdentifiersOfEightBytes()
    {
        // [id][level][family][unplaced owner][owner view][created][demolished][design option]
        var block = Wide(0, 4711, -1, -1, -1, -1, 12, -1, -4, 7);
        var fields = new Dictionary<uint, BaseElementFields>();
        using (TfBlockDeserializer.UseFile(WideLayout(), null))
            BlockParser.ExtractBaseFieldsFromBlock(block, 0, block.Length, 4711, fields);
        var found = Assert.Single(fields).Value;
        Assert.Equal(-1, found.AssocLevelId);
        Assert.Equal(-1, found.FamId);
        Assert.Equal(12, found.CreatedPhaseId);
        Assert.Equal(-1, found.DemolishedPhaseId);
        Assert.Equal(-4, found.BaseDesignOptionId);
    }

    [Fact]
    public void WideBaseFieldsNeedTheValidityRuleOfTheNarrowScan()
    {
        // an owner that is set is no element base: the same refusal as for identifiers of four bytes
        var block = Wide(4711, -1, -1, 34, -1, -1, -1, -1);
        var fields = new Dictionary<uint, BaseElementFields>();
        using (TfBlockDeserializer.UseFile(WideLayout(), null))
            BlockParser.ExtractBaseFieldsFromBlock(block, 0, block.Length, 4711, fields);
        Assert.Empty(fields);
    }

    [Fact]
    public void BaseFieldsOfFourByteIdentifiersAreStillRead()
    {
        var block = new byte[32];
        int[] words = [4711, -1, -1, -1, -1, 12, -1, -4];
        for (int i = 0; i < words.Length; i++) BitConverter.GetBytes(words[i]).CopyTo(block, i * 4);
        var fields = new Dictionary<uint, BaseElementFields>();
        BlockParser.ExtractBaseFieldsFromBlock(block, 0, block.Length, 4711, fields);
        Assert.Equal(-4, Assert.Single(fields).Value.BaseDesignOptionId);
    }
}
