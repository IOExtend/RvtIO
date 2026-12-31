using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The components of a stair and the levels it is repeated on, read by the class schema of the file.</summary>
public class WideStairComponentTests
{
    private const ushort Stair = 51, Cells = 52, Helper = 53, Levels = 54, Other = 55;

    private static readonly SchemaDocument Schema = new()
    {
        Classes =
        [
            Class(20, "ElementId", Field("m_id", 14, reference: 21)),
            Class(21, "Identifier", Field("m_id64", 11)),
            Class(22, "ElementIdPlusIndex", Field("m_elementId", 14, reference: 20), Field("m_index", 4)),
            Class(23, "ElementIdIndexPairSet", Field("m_data", 14, 0x50, 22)),
            Class(Stair, "StairsElement", Field("m_cellList", 14, 1), Field("m_supports", 14, 0x50, 20)),
            Class(Cells, "CellList", Field("m_cells", 14, 0x51)),
            Class(Helper, "StairsElementGroupHelper", Field("m_nextIndex", 4), Field("m_runAndLandings", 14, 0x50, 20),
                Field("m_supports", 14, 0x50, 20)),
            Class(Levels, "MultistoryStairsDataCell", Field("m_levelIdIndexPairSet", 14, reference: 23),
                Field("m_instancesUpToLevelId", 14, reference: 20), Field("m_nextIndex", 4)),
            // another cell that holds pairs of the same class
            Class(Other, "OtherCell", Field("m_pairs", 14, reference: 23)),
        ],
    };

    private static TfBlockDeserializer.StairComponentIds? Read(int cutBytes, ushort root, params (ushort Class, long[] Ids)[] cells)
    {
        using var payload = new MemoryStream();
        using var writer = new BinaryWriter(payload);
        writer.Write(root);
        if (root == Stair)
        {
            writer.Write(22u); writer.Write(Cells);
            Ids([900]);        // the list of the older layout is not the one of the helper
        }
        writer.Write(cells.Length);
        foreach (var (cls, _) in cells) { writer.Write(23u); writer.Write(cls); }
        foreach (var (cls, ids) in cells)
            switch (cls)
            {
                case Helper: writer.Write(7); Ids(ids[..^1]); Ids(ids[^1..]); break;
                case Levels: Pairs(ids); writer.Write(-1L); writer.Write(9); break;
                case Other: Pairs(ids); break;
            }
        byte[] data = payload.ToArray();
        var reader = new WideNativeParams(Schema, captureSceneMetadata: true);
        var walk = reader.Walker.Run(data, 0, data.Length - cutBytes, root);
        Assert.Equal(cutBytes == 0, walk.Exact);
        return reader.ReadStairComponents(walk, root, 100);

        void Ids(long[] ids) { writer.Write(ids.Length); foreach (long id in ids) writer.Write(id); }
        void Pairs(long[] ids) { writer.Write(ids.Length); for (int i = 0; i < ids.Length; i++) { writer.Write(ids[i]); writer.Write(i + 1); } }
    }

    [Fact]
    public void AStairNamesItsComponentsAndTheLevelsItIsRepeatedOnInStoredOrder()
    {
        var stair = Read(0, Stair, (Other, [70]), (Helper, [200, 250, 300]), (Levels, [12, 11]))!;

        Assert.Equal(100, stair.OwnerId);
        Assert.Equal([200, 250], stair.RunsAndLandings);
        Assert.Equal([300], stair.Supports);
        Assert.Equal([12, 11], stair.MultistoryCopyLevelIds!);
        Assert.Null(Read(0, Stair, (Helper, [200, 300]))!.MultistoryCopyLevelIds);
    }

    [Theory]
    [InlineData(12, 12)]
    [InlineData(12, -1)]
    [InlineData(12, 1L << 40)]
    public void LevelsThatAreRepeatedOrNoElementsAreNotRead(long first, long second)
    {
        var stair = Read(0, Stair, (Helper, [200, 300]), (Levels, [first, second]))!;

        Assert.Equal([200], stair.RunsAndLandings);
        Assert.Null(stair.MultistoryCopyLevelIds);
    }

    [Fact]
    public void AnIncompleteOrAmbiguousRootNamesNoComponents()
    {
        Assert.Null(Read(1, Stair, (Helper, [200, 300]), (Levels, [12])));
        Assert.Null(Read(0, Stair, (Levels, [12])));
        Assert.Null(Read(0, Stair, (Helper, [200, 300]), (Helper, [201, 301])));
        Assert.Null(Read(0, Stair, (Helper, [-1, 300])));
        Assert.Null(Read(0, Cells, (Helper, [200, 300])));
    }

    private static SchemaClass Class(int id, string name, params SchemaField[] fields) => new(id, name, 0, 0, [.. fields], []);

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);
}
