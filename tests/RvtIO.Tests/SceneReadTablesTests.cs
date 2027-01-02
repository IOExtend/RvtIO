using System.Buffers.Binary;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>What a read for a scene leaves out of its tables, or releases before the elements are built.</summary>
public class SceneReadTablesTests
{
    [Fact]
    public void RowsWithoutALaterReader_GoBeforeTheElementsAreBuilt()
    {
        var state = new ParsingState { AllKnownIds = [1, 2, 3] };
        ushort[] read = [361, 1772, 1794, 1829, 3524];
        for (uint i = 0; i < read.Length; i++) state.ComputedSymbolTargetClasses[i] = (1, read[i]);
        state.ComputedSymbolTargetClasses[10] = (1, 838);
        state.ComputedSymbolTargetClasses[11] = (1, null);
        state.ComputedSymbolTargetClasses[12] = (2, 1829);
        state.CorniceTypeNames[20] = (1, "Cornice");
        state.CorniceTypeNames[21] = (1, null);
        state.CorniceTypeNames[22] = (1, " ");
        state.CorniceTypeNames[23] = (2, "Cornice");

        state.ReleaseUnusedWalkRows();

        Assert.Equal([0u, 1u, 2u, 3u, 4u], state.ComputedSymbolTargetClasses.Keys.Order());
        Assert.Equal([20u], state.CorniceTypeNames.Keys);
        Assert.Empty(state.AllKnownIds);
    }

    [Fact]
    public void EqualPlacementsOfTheTwoRecordsOfAnInstance_AreOneArray()
    {
        double[] own = [1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 3, 4], other = [.. own];
        var state = new ParsingState();
        foreach (uint id in new uint[] { 1, 2, 3, 4 }) state.FamilyInstanceTransforms[id] = new() { SymbolId = 9, Trf = [.. own] };
        state.ComputedFamilySymbols[1] = (1, new(9, 0, 0, 0) { Transform = own });
        other[11] = 5;
        state.ComputedFamilySymbols[2] = (1, new(9, 0, 0, 0) { Transform = other });
        state.ComputedFamilySymbols[3] = (2, null);
        // The block of the first instance repeats the placement once more.
        state.GrepBlocks = new(new GeometryReplayArchive(new PartitionChunks.Backing(new MemoryStream())));
        state.GrepBlocks.Set(1, new GRepData { Instances = [new() { SymbolElemId = 9, Transform = [.. own] }], InstanceTransform = [.. own] },
            new PartitionChunks.Block([], 0, 0, null));

        state.ReleaseUnusedWalkRows();

        Assert.Same(own, state.FamilyInstanceTransforms[1].Trf);
        Assert.Same(own, state.GrepBlocks.PlacementOf(1)!.Value.InstanceTransform);
        Assert.Same(own, state.GrepBlocks.Instances(1)[0].Transform);
        Assert.Equal(own, state.FamilyInstanceTransforms[2].Trf);
        Assert.Equal(own, state.FamilyInstanceTransforms[3].Trf);
        Assert.Equal(own, state.FamilyInstanceTransforms[4].Trf);
    }

    [Fact]
    public void EstimatedDimensionsOfElements_AreOneArrayUntilOneChanges()
    {
        var state = new ParsingState();
        Element Estimated()
        {
            var element = new Element { Id = 1, Category = "Generic Models", BoundingBox = [0, 0, 0, 3, 2, 1] };
            ElementBuilder.AddBboxDimensionsIfMissing(element, state);
            return element;
        }
        Element first = Estimated(), second = Estimated();
        Assert.Same(first.BoundingBoxDimensionParamIds, second.BoundingBoxDimensionParamIds);

        first.RemoveBoundingBoxDimension(-1001300);
        first.RemoveBoundingBoxDimension(-1);

        Assert.Equal([-1001301, -1001302], first.BoundingBoxDimensionParamIds!);
        Assert.Equal([-1001301, -1001300, -1001302], second.BoundingBoxDimensionParamIds!);
    }

    [Fact]
    public void ArchivedPlacementsWithTheSameTopology_HoldOneObjectForIt()
    {
        static Element Placed(double volume, int[] second) => new()
        {
            Geometry = new GeometryData
            {
                RootBoundingBox = [0, 0, 0, 1, 1, 1],
                BrepSolids =
                [
                    new() { FaceIndices = FaceIndexList.Run(0, 6), IsClosed = true },
                    new() { FaceIndices = new(second), IsClosed = false },
                ],
                NodeMeasures = [new MeshNodeMeasure(1, 6, volume)],
                MeshNodes = [new(1, 0, [new() { Marker = 7, Loops = [], SurfaceKind = RvtIO.Geometry.Meshing.SurfaceKind.Plane }], 0) { SourceMeasures = (6, volume) }],
            },
        };
        using var scratch = new MemoryStream();
        var store = new GeometryFaceStore(new PartitionChunks.Backing(scratch));
        var elements = new[] { Placed(0.0, [6, 8]), Placed(0.0, [6, 8]), Placed(-0.0, [6, 9]) };
        foreach (var element in elements) store.Archive(element);
        var (first, equal, other) = (elements[0].Geometry!, elements[1].Geometry!, elements[2].Geometry!);

        Assert.Same(first.BrepSolids, equal.BrepSolids);
        Assert.Same(first.NodeMeasures, equal.NodeMeasures);
        Assert.Null(first.RootBoundingBox);
        Assert.Equal([6, 9], other.BrepSolids![1].FaceIndices);
        Assert.NotSame(first.NodeMeasures, other.NodeMeasures);
        Assert.True(double.IsNegative(other.NodeMeasures![0].Volume));
        foreach (var body in new[] { first, equal, other })
        {
            Assert.Equal(1, body.MeshNodeCount);
            Assert.True(body.TryGetMeshNodeMeasures(1, [7u], out var measures));
            Assert.Equal(double.IsNegative(body.NodeMeasures![0].Volume), double.IsNegative(measures.Volume));
            Assert.False(body.TryGetMeshNodeMeasures(1, [8u], out _));
        }
    }

    [Fact]
    public void StringsOfTheBlocks_KeepOnlyThoseAReaderCanChoose()
    {
        static List<string> Copy(params string[] texts) => [.. texts.Select(text => new string(text))];
        ParsingState State(bool provenance) => new()
        {
            SceneOnly = true,
            KeepExportProvenance = provenance,
            ElemStrings = new()
            {
                [1] = Copy("x", "&", "ab1", "Basic wall", "&Width", "Another wall", "&Height"),
                [2] = Copy("Basic wall", "Another wall"),
                [3] = Copy("12", "x"),
                [4] = Copy("Kept", "x", "autodesk.parameter.aec.revit.family:1", "Kept too"),
            },
        };
        var state = State(provenance: false);
        ElementBuilder.CompactBlockStrings(state);

        // "ab1" is too short a name of an element and the first valid name of a parameter
        Assert.Equal(["ab1", "Basic wall", "&Width"], state.ElemStrings[1]);
        Assert.Equal(["Basic wall"], state.ElemStrings[2]);
        Assert.Same(state.ElemStrings[1][1], state.ElemStrings[2][0]);
        Assert.False(state.ElemStrings.ContainsKey(3));
        Assert.Equal(4, state.ElemStrings[4].Count);

        state = State(provenance: true);
        ElementBuilder.CompactBlockStrings(state);
        Assert.Equal(7, state.ElemStrings[1].Count);
    }

    [Fact]
    public void ScheduleReferencesOfSpaces_KeepOnlyKnownIds()
    {
        var state = new ParsingState { AllKnownIds = [5, 6] };
        state.HvacScheduleRefs[1] = (5, 7, 6);
        state.HvacScheduleRefs[2] = (-1, 0, 5);

        state.KeepKnownScheduleRefs();

        Assert.Equal((5, 0, 6), state.HvacScheduleRefs[1]);
        Assert.Equal((0, 0, 5), state.HvacScheduleRefs[2]);
    }

    [Fact]
    public void DimensionsOfAScene_ShareOneObjectPerPointCount()
    {
        byte[] three = Dimension(3), two = Dimension(2);
        var full = new Dictionary<uint, DimensionData>();
        BlockParser.ExtractDimensionData(three, 0, three.Length, 1, full);
        Assert.Equal([5.0, 5.0], full[1].Segments);

        var dimensions = new Dictionary<uint, DimensionData>();
        var shared = new DimensionData?[BlockParser.MaxDimensionPoints + 1];
        BlockParser.ExtractDimensionData(three, 0, three.Length, 1, dimensions, shared);
        BlockParser.ExtractDimensionData(three, 0, three.Length, 2, dimensions, shared);
        BlockParser.ExtractDimensionData(two, 0, two.Length, 3, dimensions, shared);

        Assert.Same(dimensions[1], dimensions[2]);
        Assert.Equal(full[1].Points.Count, dimensions[1].Points.Count);
        Assert.Equal(full[1].Segments.Count, dimensions[1].Segments.Count);
        Assert.Equal(2, dimensions[3].Points.Count);
    }

    // [32 bytes][self id][marker -4][...][point count, 7 bytes after the marker][points]
    private static byte[] Dimension(int points)
    {
        var block = new byte[0x24 + 11 + points * 24];
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(0x24), -4);
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(0x24 + 7), points);
        for (int i = 0; i < points; i++) BinaryPrimitives.WriteDoubleLittleEndian(block.AsSpan(0x24 + 11 + i * 24), 5.0 * i);
        return block;
    }

    [Fact]
    public void ALineHoldsNoArcFieldsAndReadsThemAsBefore()
    {
        var line = new LocationCurve { ArcCenter = null, ArcRadius = null, DriverOrigin = null };
        Assert.Null(typeof(LocationCurve).GetField("_rare", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(line));
        Assert.Equal(0, line.ArcEndParameter);
        Assert.Equal([0.0, 0, 0], line.StartPoint);
        line.StartPoint[1] = 4;
        Assert.Equal(4, line.StartPoint[1]);

        var arc = new LocationCurve { ArcRadius = 2, ArcCenter = [1, 2, 3], ArcEndParameter = 1.5 };
        Assert.Equal(2, arc.ArcRadius);
        Assert.Equal(1.5, arc.ArcEndParameter);
        Assert.Equal(0, arc.ArcStartParameter);
        arc.ArcRadius = null;
        Assert.Null(arc.ArcRadius);
        Assert.Equal([1.0, 2, 3], arc.ArcCenter);
    }
}
