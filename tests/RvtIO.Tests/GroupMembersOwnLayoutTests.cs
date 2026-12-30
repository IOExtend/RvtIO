using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The member list of a model group is an array of (element id, index) pairs whose size follows the identifier width.</summary>
public class GroupMembersOwnLayoutTests
{
    // [owner:4][checksum:4][size:4][class tag:2][prefix][count:4][pairs][size:4]
    private static byte[] GroupBlock(int idBytes, params (int Id, int Index)[] members)
    {
        var fields = new List<byte>();
        fields.AddRange([7, 7, 7]);
        fields.AddRange(BitConverter.GetBytes(members.Length));
        foreach (var (id, index) in members)
        {
            fields.AddRange(BitConverter.GetBytes(id));
            if (idBytes == 8) fields.AddRange(new byte[4]);
            fields.AddRange(BitConverter.GetBytes(index));
        }
        uint size = (uint)(2 + fields.Count);
        var block = new List<byte>();
        block.AddRange(BitConverter.GetBytes(1u));
        block.AddRange(new byte[4]);
        block.AddRange(BitConverter.GetBytes(size));
        block.AddRange(BitConverter.GetBytes((ushort)1322));
        block.AddRange(fields);
        block.AddRange(BitConverter.GetBytes(size));
        return [.. block];
    }

    private static int[]? Members(byte[] block) =>
        TfBlockDeserializer.ExtractGroupMembers(block, 0, BitConverter.ToUInt32(block, 8), 1322);

    [Fact]
    public void TheMembersOfARevit2022GroupAreEightByteEntries()
    {
        Assert.Equal([101, 102, 103], Members(GroupBlock(4, (101, 0), (102, 1), (103, 2))));
    }

    [Fact]
    public void TheMembersOfAGroupWithEightByteIdentifiersAreTwelveByteEntries()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        var shipped = TfSchemaReader.ReadShipped2022(stream);
        var layout = new FileLayout(new SchemaDocument { Classes = [.. shipped.Classes] }, shipped, 8);
        using (TfBlockDeserializer.UseFile(layout, null))
            Assert.Equal([101, 102, 103], Members(GroupBlock(8, (101, 0), (102, 1), (103, 2))));
    }
}
