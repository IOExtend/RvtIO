using System.Reflection;
using System.Text;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The thickness of a wall type of a file with its own layout whose structure has a vertical region grid: the extent of the
/// grid is the thickness, unless the grid holds wall sweeps (its boundaries can then be those of the sweeps and not of the layers).</summary>
public class OwnSchemaWallTypeGridTests
{
    private const int IdentifierId = 1, ElementIdId = 2, HostAttrId = 3, WallTypeId = 4, StructureId = 5, LayerId = 6, GridId = 7, SegmentId = 8;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);

    private static readonly WideNativeParams Params = new(new SchemaDocument
    {
        Classes =
        [
            new(IdentifierId, "Identifier", 0, 2, [Field("m_id64", 11)], []),
            new(ElementIdId, "ElementId", 0, 1, [Field("m_id", 14, 0, IdentifierId)], []),
            new(HostAttrId, "HostObjAttr", 0, 1, [Field("m_pCompoundStructure", 14, 1)], []),
            new(WallTypeId, "WallTypeRoot", HostAttrId, 1, [], []),
            new(StructureId, "CompoundStructure", 0, 1,
                [Field("m_layers", 14, 80, LayerId), Field("m_oVertRegStructure", 14, 1)], []),
            new(LayerId, "CompoundStructureLayer", 0, 1,
            [
                Field("m_layerWidth", 7), Field("m_layerFunction", 4), Field("m_embeddingType", 4), Field("m_materialId", 14, 0, ElementIdId),
                Field("m_profileId", 14, 0, ElementIdId), Field("m_layerId", 4), Field("m_layerCapFlag", 1),
            ], []),
            new(GridId, "VerticalRegionsStructure", 0, 1, [Field("m_segments", 14, 80, SegmentId), Field("m_wallSweeps", 14, 80)], []),
            new(SegmentId, "GridSegment", 0, 1, [Field("m_orientation", 4), Field("m_coordinate", 7)], []),
        ],
    });

    /// <summary>A wall type with one 0.5 ft layer. With a grid: segments across the wall at -1, 0 and 0.5 ft, and the given number of
    /// wall sweeps (each one a null pointer).</summary>
    private static WideNativeParams.HostStructure Structure(bool grid, int sweeps)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream, Encoding.Unicode);
        w.Write((ushort)WallTypeId);
        w.Write(1u); w.Write((ushort)StructureId);
        w.Write(1u);
        w.Write(0.5); w.Write(1); w.Write(0); w.Write(100L); w.Write(-1L); w.Write(0); w.Write((byte)0);
        if (grid) { w.Write(2u); w.Write((ushort)GridId); } else w.Write(0u);
        if (grid)
        {
            w.Write(3u);
            foreach (double coordinate in new[] { -1.0, 0.0, 0.5 }) { w.Write(0); w.Write(coordinate); }
            w.Write((uint)sweeps);
            for (int i = 0; i < sweeps; i++) w.Write(0u);
        }
        var block = stream.ToArray();
        var walk = Params.Walker.Run(block, 0, block.Length, WallTypeId);
        Assert.True(walk.Exact, walk.Error);
        return Params.HostTypeStructure(walk, WallTypeId) ?? throw new Xunit.Sdk.XunitException("no structure");
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]
    public void HostTypeStructure_KnowsWhetherItsGridHoldsWallSweeps(int sweeps, bool expected)
    {
        var structure = Structure(grid: true, sweeps);

        Assert.Equal(expected, structure.VerticalGridHasSweeps);
        Assert.Equal(1.5, structure.VerticalGridWidthWholeFeet);
        Assert.Equal(0.5, structure.VerticalGridWidthFeet);
        Assert.False(structure.VerticalRegionsAreNull);
    }

    [Fact]
    public void HostTypeStructure_WithoutAGrid_HasNoSweeps()
    {
        var structure = Structure(grid: false, sweeps: 0);

        Assert.False(structure.VerticalGridHasSweeps);
        Assert.Null(structure.VerticalGridWidthWholeFeet);
        Assert.True(structure.VerticalRegionsAreNull);
    }

    private static ParsingState Recorded(WideNativeParams.HostStructure structure)
    {
        var state = new ParsingState();
        typeof(RvtFileReader).GetMethod("RecordWideHostTypeStructure", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [state, 77u, (ushort)512, structure, null]);
        return state;
    }

    [Theory]
    // a grid with sweeps gives no thickness, as the Revit 2022 read: the width of the layers is then taken from the grid without the sweeps
    [InlineData(true, 2, null, 0.5)]
    [InlineData(true, 0, 1.5, 0.5)]
    // a structure that is a plain sum of its layers
    [InlineData(false, 0, 0.5, null)]
    public void WallTypeThickness_IsTheLayerSumOrTheExtentOfAGridWithoutSweeps(bool grid, int sweeps, double? thickness, double? layerGridWidth)
    {
        var state = Recorded(Structure(grid, sweeps));

        Assert.Equal(thickness, state.BasicWallTypeThicknessFeet[77]);
        Assert.Equal(layerGridWidth, state.WallTypeLayerGridWidthFeet.TryGetValue(77, out double width) ? width : null);
    }
}
