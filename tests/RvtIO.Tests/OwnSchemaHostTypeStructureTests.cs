using System.Reflection;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The compound structure of a host type that the record walk of a file with its own schema read (RvtFileReader.RecordWideHostTypeStructure)
/// gives the same facts the narrow layout's block read gives, and that block read leaves them alone.</summary>
public class OwnSchemaHostTypeStructureTests
{
    private const uint Type = 500;
    private const ushort Wall = 512, Roof = 3452, Floor = 1915, Ceiling = 646;

    private static readonly MethodInfo Record = typeof(RvtFileReader)
        .GetMethod("RecordWideHostTypeStructure", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static RawCompoundStructureLayer Layer(double width) => new(BitConverter.DoubleToInt64Bits(width), 1, 0, 7, -1, 0, 0);

    private static WideNativeParams.HostStructure Structure(double[]? widths = null, int? variable = null,
        (int, int)? shell = null, bool? verticalNull = true, bool? thick = null,
        double? grid = null, double? gridWhole = null, bool sweeps = false) =>
        new((widths ?? [0.25, 0.125]).Select(Layer).ToArray(), variable, shell, verticalNull, thick, grid, gridWhole, sweeps);

    private static void Read(ParsingState state, ushort cls, WideNativeParams.HostStructure structure, string? name = "Type") =>
        Record.Invoke(null, [state, Type, cls, structure, name]);

    private static ParsingState Own() => new() { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };

    [Fact]
    public void TheStructureIsRecordedOnceWithItsLayersAndName()
    {
        var state = Own();

        Read(state, Wall, Structure());

        var (count, cls, layers, name) = state.HostTypeCompoundStructures[Type];
        Assert.Equal((1, Wall, "Type"), (count, cls, name));
        Assert.Equal(2, layers!.Length);
    }

    [Theory]
    [InlineData(Wall, true, 0.375)]
    [InlineData(Wall, false, null)]
    [InlineData(Wall, null, null)]
    public void AWallTypeThicknessIsTheLayerSumOfAStructureWithoutAVerticalGrid(ushort cls, bool? verticalNull, double? expected)
    {
        var state = Own();

        Read(state, cls, Structure(verticalNull: verticalNull));

        Assert.Equal(expected, state.BasicWallTypeThicknessFeet[Type]);
    }

    [Fact]
    public void AWallTypeWithAVerticalGridTakesTheExtentOfTheGridUnlessItHasSweeps()
    {
        var withGrid = Own();
        Read(withGrid, Wall, Structure(verticalNull: false, grid: 0.5, gridWhole: 0.75));
        var withSweeps = Own();
        Read(withSweeps, Wall, Structure(verticalNull: false, grid: 0.5, gridWhole: 0.75, sweeps: true));

        Assert.Equal(0.75, withGrid.BasicWallTypeThicknessFeet[Type]);
        Assert.Null(withSweeps.BasicWallTypeThicknessFeet[Type]);
        Assert.Empty(withGrid.WallTypeSweptGridWidthFeet);
        Assert.Equal(0.75, withSweeps.WallTypeSweptGridWidthFeet[Type]);
        Read(withSweeps, Wall, Structure());
        Assert.Empty(withSweeps.WallTypeSweptGridWidthFeet);
    }

    [Fact]
    public void ALayerSumThatIsNotFiniteIsNoThickness()
    {
        var state = Own();

        Read(state, Wall, Structure(widths: [double.NaN, 0.125], gridWhole: 0.75));

        Assert.Equal(0.75, state.BasicWallTypeThicknessFeet[Type]);
    }

    [Theory]
    [InlineData(0.5, 0.5, false)]  // the same extent as the thickness is no separate width
    [InlineData(0.5, 0.75, true)]  // the extent without the boundaries left of the origin differs from the thickness
    [InlineData(null, 0.75, false)]
    public void TheGridWidthOfAWallTypeIsKeptOnlyWhenItIsNotTheThickness(double? grid, double? whole, bool kept)
    {
        var state = Own();
        state.WallTypeLayerGridWidthFeet[Type] = 9;

        Read(state, Wall, Structure(verticalNull: false, grid: grid, gridWhole: whole));

        Assert.Equal(kept, state.WallTypeLayerGridWidthFeet.TryGetValue(Type, out double width));
        if (kept) Assert.Equal(grid, width);
    }

    [Fact]
    public void AGridAsWideAsTheLayerSumLeavesNoSeparateWidth()
    {
        var state = Own();
        state.WallTypeLayerGridWidthFeet[Type] = 9;

        Read(state, Wall, Structure(verticalNull: true, grid: 0.375));

        Assert.DoesNotContain(Type, state.WallTypeLayerGridWidthFeet.Keys);
    }

    [Theory]
    [InlineData(Wall, true)]
    [InlineData(Roof, true)]
    [InlineData(Floor, false)]
    [InlineData(Ceiling, false)]
    public void ShellLayersAreKeptForAWallAndARoofOnly(ushort cls, bool kept)
    {
        var state = Own();
        state.HostTypeShellLayers[Type] = (9, 9);

        Read(state, cls, Structure(shell: (1, 0)));

        Assert.Equal(kept ? ((int, int)?)(1, 0) : null, state.HostTypeShellLayers.TryGetValue(Type, out var shell) ? shell : ((int, int)?)null);
    }

    [Fact]
    public void AStructureWithoutShellLayersForgetsAnEarlierReading()
    {
        var state = Own();
        state.HostTypeShellLayers[Type] = (9, 9);

        Read(state, Wall, Structure());

        Assert.DoesNotContain(Type, state.HostTypeShellLayers.Keys);
    }

    // The record walk records the fields of the type apart from its structure (WideNativeParams.HostTypeFields).
    [Fact]
    public void TheFieldsOfTheTypeStayAsTheWalkReadThem()
    {
        var state = Own();
        var fields = state.HostTypeFields[Type] = new(9, 8, 1, 2, 0);

        Read(state, Wall, Structure());
        RvtFileReader.RecordHostTypeCompoundStructure(state, new byte[32], 0, 32, Wall, Type);

        Assert.Equal(fields, state.HostTypeFields[Type]);
    }

    [Theory]
    [InlineData(Roof, true)]
    [InlineData(Floor, true)]
    [InlineData(Wall, false)]
    [InlineData(Ceiling, false)]
    public void TheVariableLayerIsKeptForARoofAndAFloorOnly(ushort cls, bool kept)
    {
        var state = Own();
        state.HostTypeVariableLayerIndices[Type] = 9;

        Read(state, cls, Structure(variable: 1));

        Assert.Equal(kept ? (int?)1 : null, state.HostTypeVariableLayerIndices.TryGetValue(Type, out int index) ? index : (int?)null);
    }

    [Theory]
    [InlineData(true, 0.375)]
    [InlineData(false, null)]
    [InlineData(null, null)]
    public void ACeilingKeepsItsLayersAndTakesItsThicknessWhenItIsThick(bool? thick, double? expected)
    {
        var state = Own();

        Read(state, Ceiling, Structure(thick: thick));

        Assert.Equal(2, state.CeilingCompoundStructureLayerSource[Type].Layers!.Length);
        Assert.Equal(1, state.CeilingCompoundStructureLayerSource[Type].BlockCount);
        Assert.Equal(expected, state.CompoundCeilingTypeThicknessFeet[Type]);
    }

    [Theory]
    [InlineData(Floor)]
    [InlineData(Roof)]
    public void AnotherTypeOfHostLeavesTheCeilingAndWallTablesAlone(ushort cls)
    {
        var state = Own();

        Read(state, cls, Structure(thick: true));

        Assert.Empty(state.CeilingCompoundStructureLayerSource);
        Assert.Empty(state.CompoundCeilingTypeThicknessFeet);
        Assert.Empty(state.BasicWallTypeThicknessFeet);
    }

    [Fact]
    public void TheBlockReadLeavesAStructureTheRecordWalkReadAlone()
    {
        var state = Own();
        Read(state, Wall, Structure());
        byte[] block = HostTypeLayerSetNameTests.Block(Wall);

        RvtFileReader.RecordHostTypeCompoundStructure(state, block, 0, BitConverter.ToUInt32(block, 8), Wall, (uint)Type);

        Assert.Equal(1, state.HostTypeCompoundStructures[Type].BlockCount);
        Assert.Equal(0.375, state.BasicWallTypeThicknessFeet[Type]);
    }

    [Fact]
    public void TheBlockReadCountsAStructureOfTheRevit2022Reading()
    {
        var state = new ParsingState();
        byte[] block = HostTypeLayerSetNameTests.Block(Wall);
        foreach (var _ in new[] { 1, 2 })
            RvtFileReader.RecordHostTypeCompoundStructure(state, block, 0, BitConverter.ToUInt32(block, 8), Wall, (uint)Type);

        Assert.Equal(2, state.HostTypeCompoundStructures[Type].BlockCount);
    }

    [Fact]
    public void TheBlockReadAfterAWalkThatReadNoLayersStillCounts()
    {
        var state = Own();
        state.HostTypeCompoundStructures[Type] = (1, Wall, null, null);
        byte[] block = HostTypeLayerSetNameTests.Block(Wall);

        RvtFileReader.RecordHostTypeCompoundStructure(state, block, 0, BitConverter.ToUInt32(block, 8), Wall, (uint)Type);

        Assert.Equal(2, state.HostTypeCompoundStructures[Type].BlockCount);
    }

    [Fact]
    public void TheCeilingBlockReadLeavesALayerListTheRecordWalkReadAlone()
    {
        var (block, size) = CeilingCompoundStructureLayerParsingTests.CreateCompoundCeilingTypeBlock(
            Type, Type, 737, [Layer(0.125)]);
        var state = Own();
        Read(state, Ceiling, Structure());

        RvtFileReader.RecordCeilingCompoundStructureLayerSource(state, block, 0, size, Ceiling, Type);

        var source = state.CeilingCompoundStructureLayerSource[Type];
        Assert.Equal(1, source.BlockCount);
        Assert.Equal(2, source.Layers!.Length);
    }

    [Fact]
    public void TheCeilingBlockReadCountsALayerListOfTheRevit2022Reading()
    {
        var (block, size) = CeilingCompoundStructureLayerParsingTests.CreateCompoundCeilingTypeBlock(
            Type, Type, 737, [Layer(0.125)]);
        var state = new ParsingState();
        state.CeilingCompoundStructureLayerSource[Type] = (1, [Layer(0.5), Layer(0.25)]);

        RvtFileReader.RecordCeilingCompoundStructureLayerSource(state, block, 0, size, Ceiling, Type);

        var source = state.CeilingCompoundStructureLayerSource[Type];
        Assert.Equal(2, source.BlockCount);
        Assert.Null(source.Layers);
    }
}
