using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class WideIfcHostTests
{
    [Theory]
    [InlineData(1, true, false, true)]
    [InlineData(2, true, false, false)]
    [InlineData(1, false, false, false)]
    [InlineData(1, true, true, false)]
    public void OccurrenceNameRequiresAnOwnTypeLinkAndPreservesTheOwnName(
        int typeCopies, bool hasMaster, bool namedOccurrence, bool expected)
    {
        var state = new ParsingState();
        var instance = new Element
        {
            Id = 7, CategoryId = -2000023, TypeId = 8,
            NativeMasterSymbolId = hasMaster ? 8 : null,
            Name = namedOccurrence ? "Own name" : null,
        };
        var type = new Element { Id = 8, CategoryId = -2000023, NativeIsSymbol = true, Name = "Display name" };
        state.OwnedElementClassRoots[8] = new(typeCopies, 1829);
        state.OwnSourceIfcSymbolNames[8] = "Stored symbol name";
        if (namedOccurrence) state.ElementNameTable[7] = "Own name";
        Element[] elements = [instance, type];

        Assert.Equal(expected ? 1 : 0, ElementBuilder.ApplySourceIfcOccurrenceNames(
            elements, state, elements.ToDictionary(e => e.Id)));
        Assert.Equal(expected ? "Stored symbol name" : namedOccurrence ? "Own name" : null, instance.Name);
    }

    [Fact]
    public void SymbolNameComesFromTheOwnSymbolInfo()
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Symbol", 0, 1, [Field("m_other", 14, 2), Field("m_symbolInfo", 14, 2)], []),
                new(2, "NewCurtainWallType", 1, 1, [], []),
                new(3, "SymbolInfo", 0, 1, [Field("m_name", 8, 96)], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)2);
        for (int i = 0; i < 2; i++)
        {
            writer.Write(uint.MaxValue);
            writer.Write((ushort)3);
        }
        foreach (string name in new[] { "Another symbol", "Stored type name" })
        {
            writer.Write((uint)name.Length);
            writer.Write(System.Text.Encoding.Unicode.GetBytes(name));
        }
        var payload = buffer.ToArray();
        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var walk = fields.Walker.Run(payload, 0, payload.Length, 2);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal("Stored type name", fields.IfcOwnSymbolName(walk, 2));
    }

    [Theory]
    [InlineData(201L, 201)]
    [InlineData(-1L, null)]
    public void StairTypeComesFromTheNamedRootField(long stored, int? expected)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, reference: 1)], []),
                new(3, "StairsElement", 0, 1, [Field("m_typeId", 14, reference: 2)], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)3);
        writer.Write(stored);
        var payload = buffer.ToArray();
        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var walk = fields.Walker.Run(payload, 0, payload.Length, 3);
        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(expected, fields.IfcStairTypeId(walk, 3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostCutsUseOnlyOwnedCutPhasesAndDistinguishJoins(bool nullStep)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, reference: 1)], []),
                new(3, "Element", 0, 1, [Field("m_geomSteps", 14, 1)], []),
                new(4, "HostObj", 3, 1, [], []),
                new(5, "GeomStepList", 0, 1,
                    [Field("m_bRepCutOutGList", 14, 81), Field("m_bRepPostCutOutGList", 14, 81),
                     Field("m_bRepFormGList", 14, 81)], []),
                new(6, "GeomStep", 0, 1, [Field("m_pElem", 14, 3)], []),
                new(7, "WallCutoutGStepBase", 6, 1, [Field("m_instId", 14, reference: 2)], []),
                new(8, "WallCutoutGStep", 7, 1, [], []),
                new(9, "PairBaseGStep", 6, 1, [Field("m_otherId", 14, reference: 2)], []),
                new(10, "CleanPairGStep", 9, 1, [], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)4);
        WritePointer(5);
        writer.Write(2u);
        WritePointer(nullStep ? 0 : 8);
        WritePointer(10);
        writer.Write(1u);
        WritePointer(8);
        writer.Write(1u);
        WritePointer(8);
        if (!nullStep) WriteStep(31);
        WriteStep(77);
        WriteStep(31);
        WriteStep(83);

        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var payload = buffer.ToArray();
        var walk = fields.Walker.Run(payload, 0, payload.Length, 4, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        var cuts = fields.IfcHostCuts(walk, 4);

        if (nullStep)
        {
            Assert.Null(cuts);
            return;
        }

        Assert.NotNull(cuts);
        Assert.Equal(new uint[] { 31 }, cuts.Cutters);
        Assert.Equal(new[] { 31 }, cuts.OwnPrimaryCutters);
        Assert.Equal(new[] { (ElementId: 31, Cutout: true), (ElementId: 77, Cutout: false),
            (ElementId: 31, Cutout: true) }, cuts.Steps.Select(x => (x.ElementId, x.Cutout)));
        Assert.Equal((ushort)fields.R22Id(10), cuts.Steps[1].ClassId);

        void WritePointer(int type)
        {
            writer.Write(type == 0 ? 0u : uint.MaxValue);
            if (type != 0) writer.Write((ushort)type);
        }

        void WriteStep(long id)
        {
            writer.Write(2u);
            writer.Write(id);
        }
    }

    [Theory]
    [InlineData(1, true, true)]
    [InlineData(0, true, false)]
    [InlineData(1, false, null)]
    public void WallTopAttachmentRequiresAnOwnedJoinWithATarget(int end, bool hasTarget, bool? expected)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, reference: 1)], []),
                new(3, "Element", 0, 1, [Field("m_geomSteps", 14, 1)], []),
                new(4, "HostObj", 3, 1, [], []),
                new(5, "SWall", 4, 1, [], []),
                new(6, "GeomStepList", 0, 1,
                    [Field("m_nonBRepGList", 14, 81), Field("m_bRepFormGList", 14, 81),
                     Field("m_bRepAdjustGList", 14, 81), Field("m_bRepCutOutGList", 14, 81),
                     Field("m_bRepPostCutOutGList", 14, 81), Field("m_bRepTweakGList", 14, 81)], []),
                new(7, "GeomStep", 0, 1, [Field("m_pElem", 14, 3)], []),
                new(8, "JoinToRoofGStep", 7, 1, [Field("m_ids", 14, 80, 2), Field("m_baseOrTop", 4)], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)5);
        writer.Write(uint.MaxValue);
        writer.Write((ushort)6);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(1u);
        writer.Write(uint.MaxValue);
        writer.Write((ushort)8);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(2u);
        writer.Write(hasTarget ? 1u : 0u);
        if (hasTarget) writer.Write(12L);
        writer.Write(end);
        var payload = buffer.ToArray();
        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var walk = fields.Walker.Run(payload, 0, payload.Length, 5, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        var result = fields.IfcHostCuts(walk, 5);
        Assert.NotNull(result);
        Assert.Equal(expected, result.JoinedToTop);
        Assert.Equal(expected == null ? null : end == 0, result.JoinedToBase);
        if (expected == true) Assert.Equal(new[] { 12 }, result.TopAttachmentTargets);
        else Assert.Null(result.TopAttachmentTargets);
        // a scene reads the attachments of a wall from the same history
        var scene = new WideNativeParams(schema, captureSceneMetadata: true);
        var inScene = scene.IfcHostCuts(scene.Walker.Run(payload, 0, payload.Length, 5, trackQueueLinks: true), 5);
        Assert.Equal((result.JoinedToTop, result.JoinedToBase), (inScene!.JoinedToTop, inScene.JoinedToBase));
    }

    [Theory]
    [InlineData("BasicWallType", 2, 2)]
    [InlineData("NewCurtainWallType", 5, 5)]
    [InlineData("NewCurtainWallType", 6, null)]
    [InlineData("StackedWallType", 1, null)]
    public void WallTypeFunctionIsReadOnlyFromSupportedRootClasses(string type, int stored, int? expected)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "WallType", 0, 1, [Field("m_function", 4)], []),
                new(2, type, 1, 1, [], []),
            ],
        };
        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)2);
        writer.Write(stored);
        var payload = buffer.ToArray();
        var walk = fields.Walker.Run(payload, 0, payload.Length, 2);

        Assert.True(walk.Exact, walk.Error);
        Assert.Equal(expected, fields.IfcWallFunction(walk, 2));
    }

    [Theory]
    [InlineData(false, 0.75)]
    [InlineData(true, 1.5)]
    public void WallWidthUsesLayersOrTheVerticalGridEnvelope(bool vertical, double expected)
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, reference: 1)], []),
                new(3, "HostObjAttr", 0, 1, [Field("m_pCompoundStructure", 14, 1)], []),
                new(4, "BasicWallType", 3, 1, [], []),
                new(5, "CompoundStructure", 0, 1, [Field("m_oVertRegStructure", 14, 1),
                    Field("m_layers", 14, 80, 6)], []),
                new(6, "CompoundStructureLayer", 0, 1, [Field("m_layerWidth", 7),
                    Field("m_layerFunction", 4), Field("m_materialId", 14, reference: 2)], []),
                new(7, "VerticalRegionsStructure", 0, 1, [Field("m_grid", 14, reference: 8)], []),
                new(8, "RectangularGrid", 0, 1, [Field("m_segments", 14, 80, 9)], []),
                new(9, "GridSegment", 0, 1, [Field("m_coordinate", 7), Field("m_orientation", 4)], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)4);
        writer.Write(uint.MaxValue);
        writer.Write((ushort)5);
        writer.Write(vertical ? uint.MaxValue : 0u);
        if (vertical) writer.Write((ushort)7);
        writer.Write(2u);
        writer.Write(0.25); writer.Write(1); writer.Write(45L);
        writer.Write(0.5); writer.Write(4); writer.Write(57L);
        if (vertical)
        {
            writer.Write(3u);
            writer.Write(-0.5); writer.Write(0);
            writer.Write(1.0); writer.Write(0);
            writer.Write(25.0); writer.Write(1);
        }

        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var payload = buffer.ToArray();
        var walk = fields.Walker.Run(payload, 0, payload.Length, 4);
        Assert.True(walk.Exact, walk.Error);
        var layers = fields.HostTypeLayers(walk, 4);
        Assert.NotNull(layers);
        Assert.Equal(expected, fields.IfcBasicWallWidth(walk, 4, layers));
        // a scene reads the same width
        var scene = new WideNativeParams(schema, captureSceneMetadata: true);
        walk = scene.Walker.Run(payload, 0, payload.Length, 4);
        Assert.Equal(expected, scene.IfcBasicWallWidth(walk, 4, scene.HostTypeLayers(walk, 4)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FamilyCutKeepsTheOwnedClosedLoopAndItsHostIndex(bool open)
    {
        var directionField = Field("m_cutDirs", 13, 80) with
        {
            Args = [Field("", 7, 16) with { Fixed = 3 }],
        };
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "InsertableObj", 0, 1, [Field("m_pCutLoops", 14, 81), directionField,
                    Field("m_cutIndices", 4, 80)], []),
                new(2, "FamilySymbol", 1, 1, [], []),
                new(3, "CurveLoop", 0, 1, [Field("m_open", 1), Field("m_curves", 14, 81)], []),
                new(4, "GCurve", 0, 1, [Field("m_endParams", 7, 16) with { Fixed = 2 }], []),
                new(5, "GLine", 4, 1, [Field("m_origin", 7, 16) with { Fixed = 3 },
                    Field("m_dirVec", 7, 16) with { Fixed = 3 }], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)2);
        writer.Write(1u);
        WritePointer(3);
        writer.Write(1u);
        WriteVector([0, 1, 0]);
        writer.Write(1u);
        writer.Write(2);
        writer.Write((byte)(open ? 1 : 0));
        writer.Write(4u);
        for (int curve = 0; curve < 4; curve++) WritePointer(5);
        double[][] vertices = [[0, 0, 0], [2, 0, 0], [2, 0, 1], [0, 0, 1]];
        for (int curve = 0; curve < vertices.Length; curve++)
        {
            var start = vertices[curve];
            var end = vertices[(curve + 1) % vertices.Length];
            writer.Write(0d);
            writer.Write(1d);
            WriteVector(start);
            WriteVector([end[0] - start[0], end[1] - start[1], end[2] - start[2]]);
        }

        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var payload = buffer.ToArray();
        var walk = fields.Walker.Run(payload, 0, payload.Length, 2, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        var cuts = fields.IfcSymbolCuts(walk, 2);
        Assert.NotNull(cuts);
        Assert.Equal(1, cuts.Count);
        if (open)
        {
            Assert.Null(cuts.Loops);
            return;
        }

        var loop = Assert.Single(cuts.Loops!);
        Assert.Equal(2, loop.CutIndex);
        Assert.Equal(new double[] { 0, 1, 0 }, loop.Direction);
        Assert.Equal(4, loop.Vertices.Count);
        Assert.Contains(loop.Vertices, point => point.SequenceEqual(new double[] { 2, 0, 1 }));

        void WritePointer(ushort type)
        {
            writer.Write(uint.MaxValue);
            writer.Write(type);
        }

        void WriteVector(double[] vector)
        {
            foreach (double component in vector) writer.Write(component);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstancePlacementUsesOnlyTheOwnInstanceInfo(bool nonfinite)
    {
        var basis = Field("m_3x3", 13, 16) with
        {
            Fixed = 3,
            Args = [Field("", 7, 16) with { Fixed = 3 }],
        };
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, reference: 1)], []),
                new(3, "Trf", 0, 1, [basis, Field("m_or", 7, 16) with { Fixed = 3 }], []),
                new(4, "InstInfoBase", 0, 1, [Field("m_Trf", 14, reference: 3),
                    Field("m_symbolId", 14, reference: 2)], []),
                new(5, "InstanceInfo", 4, 1, [], []),
                new(6, "Instance", 0, 1, [Field("otherInfo", 14, 2),
                    Field("m_pInstanceInfo", 14, 2)], []),
                new(7, "FamilyInstance", 6, 1, [Field("m_insertOrientation", 4),
                    Field("m_subInstTable", 4, 80), Field("m_flippedY", 1)], []),
            ],
        };
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)7);
        for (int index = 0; index < 2; index++)
        {
            writer.Write(uint.MaxValue);
            writer.Write((ushort)5);
        }
        writer.Write(0);
        writer.Write(0u);
        writer.Write((byte)1);
        double[] matrix = [0, 1, 0, -1, 0, 0, 0, 0, 1, 20, 30, 40];
        foreach (double coordinate in matrix) writer.Write(coordinate + 50);
        writer.Write(21L);
        foreach (double coordinate in matrix) writer.Write(nonfinite ? double.NaN : coordinate);
        writer.Write(22L);

        var fields = new WideNativeParams(schema, captureIfcHostMetadata: true);
        var payload = buffer.ToArray();
        var walk = fields.Walker.Run(payload, 0, payload.Length, 7, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);
        var placement = fields.IfcInstancePlacement(walk, 7);
        if (nonfinite)
        {
            Assert.Null(placement);
            return;
        }
        Assert.NotNull(placement);
        Assert.Equal(22, placement.SymbolId);
        Assert.Equal(matrix, placement.Trf);
        var computed = fields.IfcComputedSymbol(walk, placement, 0);
        Assert.NotNull(computed);
        Assert.Equal(1, computed.QueueIndex);
        Assert.Equal(0u, computed.SubInstanceCount);
        Assert.Equal(0, computed.InsertOrientation);
        Assert.True(computed.FlippedY);
    }

    private static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
        new(name, type, mods, 0, null, reference, null, null);

    /// <summary>A read of the source geometry captures more of a record. It must not move a field away from the key that
    /// the parameter passes read, or a read with scratch storage, which skips some of the extra captures, differs from one
    /// without it.</summary>
    [Fact]
    public void ExtraCapturesKeepTheFieldsARecordHasWithoutThem()
    {
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "Identifier", 0, 1, [Field("m_id64", 11)], []),
                new(2, "ElementId", 0, 1, [Field("m_id", 14, reference: 1)], []),
                new(3, "StairsElement", 0, 1, [Field("m_typeId", 14, reference: 2)], []),
                new(4, "WallType", 0, 1, [Field("m_function", 4)], []),
                new(5, "VWall", 0, 1, [Field("m_wallCrossSection", 4)], []),
                new(6, "FamilyInstance", 0, 1, [Field("m_insertOrientation", 4)], []),
                new(7, "JoinToRoofGStep", 0, 1, [Field("m_baseOrTop", 4)], []),
                new(8, "Material", 0, 1, [Field("m_color", 4), Field("m_shininess", 4), Field("m_name", 8, 96)], []),
                new(9, "GStyleElem", 0, 1, [Field("m_categoryId", 14, reference: 2)], []),
            ],
        };
        var plain = new WideNativeParams(schema);
        var extra = new WideNativeParams(schema, captureSceneMetadata: true, captureIfcHostMetadata: true,
            captureCurveLengths: true);

        for (int classId = 3; classId <= 9; classId++)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write((ushort)classId);
            if (classId is 3 or 9) writer.Write(201L);
            else writer.Write(5);
            if (classId == 8)
            {
                writer.Write(7);
                writer.Write(4u);
                writer.Write(System.Text.Encoding.Unicode.GetBytes("Oak1"));
            }
            var payload = buffer.ToArray();

            Parsing.TfBlockDeserializer.NativeParams Read(WideNativeParams reader)
            {
                var walk = reader.Walker.Run(payload, 0, payload.Length, classId);
                Assert.True(walk.Exact, walk.Error);
                return reader.Build(walk, classId)!;
            }
            var expected = Read(plain);
            var actual = Read(extra);

            Assert.NotEmpty(expected.Fields);
            foreach (var (key, value) in expected.Fields)
            {
                Assert.True(actual.Fields.TryGetValue(key, out int kept), $"class {classId} lost {key}");
                Assert.Equal(value, kept);
            }
            foreach (var (key, value) in expected.StringFields)
            {
                Assert.True(actual.StringFields.TryGetValue(key, out string? kept), $"class {classId} lost {key}");
                Assert.Equal(value, kept);
            }
        }
    }
}
