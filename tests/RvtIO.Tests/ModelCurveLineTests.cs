using System.Text;
using IOScene;
using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A scene read of a file with its own schema places a straight model or separation line by the GLine its own curve driver
/// queues; other reads keep no curve for it.</summary>
public class ModelCurveLineTests
{
    private const int RootId = 1, DriverId = 2, LineId = 3, CurveId = 4;

    private static SchemaField Field(string name, byte type, byte mods = 0, int? fixedCount = null) =>
        new(name, type, mods, 0, fixedCount, null, null, null);

    private static readonly SchemaDocument Schema = new()
    {
        Classes =
        [
            new(RootId, "CurveElem", 0, 1, [Field("m_pCurveDriver", 14, 2)], []),
            new(DriverId, "CurveDriver", 0, 1, [Field("m_pCrv", 14, 2)], []),
            new(CurveId, "GCurve", 0, 1, [Field("m_endParams", 7, 16, 2)], []),
            new(LineId, "GLine", CurveId, 1, [Field("m_origin", 7, 16, 3), Field("m_dirVec", 7, 16, 3)], []),
        ],
    };

    private static TfBlockDeserializer.NativeParams Build(bool scene, double start = 1, double end = 5)
    {
        var parameters = new WideNativeParams(Schema, captureSceneMetadata: scene);
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream, Encoding.Unicode);
        w.Write((ushort)RootId);
        w.Write(0xFFFFFFFFu); w.Write((ushort)DriverId);
        w.Write(0xFFFFFFFFu); w.Write((ushort)LineId);
        foreach (double value in (double[])[start, end, 10, 20, 30, 0, 1, 0]) w.Write(value);
        byte[] block = stream.ToArray();
        var walk = parameters.Walker.Run(block, 0, block.Length, RootId);
        Assert.True(walk.Exact, walk.Error);
        return parameters.Build(walk, RootId)!;
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_RoomSeparationLines, true)]
    [InlineData(BuiltInCategory.OST_Lines, true)]
    [InlineData(BuiltInCategory.OST_Walls, false)]
    public void ASceneReadPlacesAModelLine(BuiltInCategory category, bool placed)
    {
        var element = new Element { Id = 1, CategoryId = (int)category };

        ElementBuilder.ApplyModelCurveLine(Build(scene: true), element);

        if (!placed) { Assert.Null(element.Location); return; }
        Assert.Equal("Line", element.Location!.CurveType);
        Assert.Equal([10.0, 21.0, 30.0], element.Location.StartPoint!);
        Assert.Equal([10.0, 25.0, 30.0], element.Location.EndPoint!);
    }

    [Theory]
    [InlineData(1, 5, true)]
    [InlineData(1e30, 5, false)]
    [InlineData(1, 1e30, false)]
    [InlineData(1, -1e30, false)]
    public void SourceSceneOmitsLinesWithUnsetBounds(double start, double end, bool drawn)
    {
        const int modelLineId = 10;
        var element = new Element
        {
            Id = modelLineId,
            CategoryId = (int)BuiltInCategory.OST_Lines,
            NativeRootClassName = "CurveElem",
            NativeRootClassChain = ["CurveElem"],
            SerializedOwnerDbViewId = -1,
            Parameters = [new() { Id = (int)BuiltInParameter.CURVE_IS_DETAIL, StorageType = StorageType.Integer, Value = 0 }],
        };
        var info = new RevitFileInfo { Elements = [element] };
        var state = new ParsingState();
        state.NativeParams[modelLineId] = Build(scene: true, start, end);
        state.ElemClassIdx[modelLineId] = 838;
        ElementBuilder.ApplyNativeParams(info, state);

        var scene = RvtSceneReader.Read(RvtDocument.FromInfo(info), new()
        {
            ModelKey = "model",
            IncludeModelLinesAndReinforcement = true,
        }).Document;

        if (!drawn)
        {
            Assert.Empty(scene.Instances);
            Assert.Empty(scene.Geometries);
            return;
        }

        var placement = Assert.Single(scene.Instances);
        var geometry = Assert.Single(scene.Geometries, item => item.Id == placement.GeometryId);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal(21 * 0.3048, placement.Transform!.Value.Translation.Y, 12);
        Assert.Collection(geometry.Vertices, point => Assert.Equal(Vector3d.Zero, point),
            point => Assert.Equal(4 * 0.3048, point.Y, 12));
    }

    private static TfBlockDeserializer.NativeParams Line(double start, double end)
    {
        var native = new TfBlockDeserializer.NativeParams();
        for (int i = 0; i < 3; i++)
        {
            native.DoubleFields["87:m_pCrv.origin@" + i] = 0;
            native.DoubleFields["87:m_pCrv.dirVec@" + i] = i == 0 ? 1 : 0;
        }
        native.DoubleFields["87:m_pCrv.endParams@0"] = start;
        native.DoubleFields["87:m_pCrv.endParams@1"] = end;
        return native;
    }

    [Theory]
    [InlineData("87:m_pCrv.origin@1", 20.0, true)]
    [InlineData("87:m_pCrv.origin@1", 1e30, false)]
    [InlineData("87:m_pCrv.dirVec@1", 1e30, false)]
    public void AnUnsetOriginOrDirectionGivesNoLine(string key, double value, bool placed)
    {
        var native = Line(1, 5);
        native.DoubleFields[key] = value;
        var element = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Lines };

        ElementBuilder.ApplyModelCurveLine(native, element);

        Assert.Equal(placed, element.Location != null);
    }

    [Fact]
    public void CurveElementRecordPlacesItsLine()
    {
        var element = new Element { Id = 10, CategoryId = (int)BuiltInCategory.OST_MEPSpaceSeparationLines };
        var state = new ParsingState();
        state.NativeParams[10] = Line(1, 5);
        state.ElemClassIdx[10] = 838;

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal(4, element.Location?.Length);
    }

    [Fact]
    public void AKnownLocationStaysAndAPointIsNoLine()
    {
        var known = new LocationCurve { CurveType = "Arc" };
        var element = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Lines, Location = known };
        ElementBuilder.ApplyModelCurveLine(Line(1, 5), element);
        Assert.Same(known, element.Location);

        var point = new Element { Id = 2, CategoryId = (int)BuiltInCategory.OST_Lines };
        ElementBuilder.ApplyModelCurveLine(Line(1, 1), point);
        Assert.Null(point.Location);
    }

    [Fact]
    public void AnotherReadKeepsNoLine()
    {
        var element = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Lines };

        ElementBuilder.ApplyModelCurveLine(Build(scene: false), element);

        Assert.Null(element.Location);
    }
}
