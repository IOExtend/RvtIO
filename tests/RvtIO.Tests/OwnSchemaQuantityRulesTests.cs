using System.Globalization;
using RvtIO.Geometry;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The BaseQuantities rules that depend on how a file was read: a wall of a file with its own layout that embeds another wall,
/// a host quantity the parser measured itself on the stored solids, and a nested family's parameter that shares a name with a size.</summary>
public class OwnSchemaQuantityRulesTests
{
    private const double CubicFeet = 0.3048 * 0.3048 * 0.3048;
    private const double SquareFeet = 0.3048 * 0.3048;
    private const int HostArea = -1012805, HostVolume = -1012806;

    private static GeoFace Face(params double[][] ring)
    {
        double nx = 0, ny = 0, nz = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            nx += (a[1] - b[1]) * (a[2] + b[2]);
            ny += (a[2] - b[2]) * (a[0] + b[0]);
            nz += (a[0] - b[0]) * (a[1] + b[1]);
        }
        double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return new GeoFace { OuterVertices = ring.ToList(), Origin = ring[0], Normal = [nx / length, ny / length, nz / length] };
    }

    /// <summary>A closed box (0..a, 0..b, 0..c) in feet, every face wound counterclockwise seen from outside.</summary>
    private static GeometryData Box(double a, double b, double c) => new()
    {
        Faces =
        [
            Face([0, 0, 0], [0, b, 0], [a, b, 0], [a, 0, 0]),
            Face([0, 0, c], [a, 0, c], [a, b, c], [0, b, c]),
            Face([0, 0, 0], [a, 0, 0], [a, 0, c], [0, 0, c]),
            Face([0, b, 0], [0, b, c], [a, b, c], [a, b, 0]),
            Face([0, 0, 0], [0, 0, c], [0, b, c], [0, b, 0]),
            Face([a, 0, 0], [a, b, 0], [a, b, c], [a, 0, c]),
        ],
        BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
    };

    private static (StepWriter W, int Owner, int Placement) NewWriter()
    {
        var w = new StepWriter();
        int owner = w.Add("IFCOWNERHISTORY", "$,$,$,.NOCHANGE.,$,$,$,0");
        int origin = w.Add("IFCCARTESIANPOINT", "(0.,0.,0.)");
        int axis = w.Add("IFCAXIS2PLACEMENT3D", $"#{origin},$,$");
        int placement = w.Add("IFCLOCALPLACEMENT", $"$,#{axis}");
        return (w, owner, placement);
    }

    private static int AddProduct(StepWriter w, string type, string guid, int owner, int placement) =>
        w.Add(type, $"'{guid}',#{owner},'P',$,$,#{placement},$,'1'");

    private static int Apply(StepWriter w, int owner, Dictionary<int, Element> elements, Dictionary<int, int> elementByEntity) =>
        new IfcExporter().ApplyCurrentBaseQuantities(w, elements, elementByEntity,
            new Dictionary<int, (int entityId, int placementId, string ifcType)>(), owner, null);

    private static List<(string Name, double Value)> Quantities(StepWriter w, string type) =>
        Enumerable.Range(0, w.EntityCount).Select(w.EntityAt).Where(e => e.Type == type).Select(e =>
        {
            var parts = IfcExporter.SplitStepArguments(e.Args);
            return (parts[0].Trim('\''), double.Parse(parts[3], CultureInfo.InvariantCulture));
        }).ToList();

    private static Parameter Double(int id, double value, string? name = null) =>
        new() { Id = id, Value = value, StorageType = StorageType.Double, Definition = new Definition { Id = id, Name = name ?? "P" + id } };

    // A wall with a closed 6 x 1 x 2 ft body whose stored volume is 12 ft3, cut through by element 30 (a door).
    private static Element CutWall(bool ownSchema, bool embedsWall)
    {
        var geometry = Box(6, 1, 2);
        foreach (var face in geometry.Faces) face.GeometryNode = 1;
        geometry.NodeMeasures = [new(1, 40, 12)];
        var steps = new List<(ushort ClassId, int ElementId, bool Cutout)> { (4137, 30, true) };
        if (embedsWall) steps.Add((4138, 31, false));
        return new Element
        {
            Id = 10, CategoryId = -2000011, SerializedOwnElementClassId = 3524, SerializedSystemTypeId = 20,
            NativeRootClassName = ownSchema ? "SWall" : null, ReadByOwnSchema = ownSchema,
            ValidatedWallTypeThicknessFeet = 1, Geometry = geometry, CuttingElementIds = [30], CutOutSteps = steps,
        };
    }

    [Theory]
    // A cut-out step of class 4138 embeds another wall: no through-cut, the volume is measured on the closed body and no side area is written.
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    // A file of the Revit 2022 layout keeps the cut rule whatever its steps hold.
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public void WallThatEmbedsAnotherWall_OfAnOwnSchemaFile_IsMeasuredOnItsClosedBody(bool ownSchema, bool embedsWall, bool writesArea)
    {
        var (w, owner, placement) = NewWriter();
        int wall = AddProduct(w, "IFCWALL", "1ZGD7y6S5209$mGLi_sPlj", owner, placement);
        var elements = new Dictionary<int, Element>
        {
            [10] = CutWall(ownSchema, embedsWall),
            [20] = new Element { Id = 20, CategoryId = -2000011, SerializedSystemTypeClassId = 512 },
        };

        Assert.Equal(1, Apply(w, owner, elements, new() { [wall] = 10 }));

        var volume = Assert.Single(Quantities(w, "IFCQUANTITYVOLUME"));
        Assert.Equal("NetVolume", volume.Name);
        Assert.Equal(12 * CubicFeet, volume.Value, 9);
        if (writesArea) Assert.Equal(12 * SquareFeet, Assert.Single(Quantities(w, "IFCQUANTITYAREA")).Value, 9);
        else Assert.Empty(Quantities(w, "IFCQUANTITYAREA"));
    }

    [Theory]
    // Element 32 cuts the wall but no step names it: the through-cut rule cannot vouch for the volume of a file of the 2022 layout,
    // while the embedded wall of an own-schema file explains the extra cutter and the closed body gives the volume.
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void WallWithACutterNoStepNames_IsMeasuredOnItsBodyOnlyWhenItEmbedsAnotherWall(bool ownSchema, bool hasVolume)
    {
        var (w, owner, placement) = NewWriter();
        int wall = AddProduct(w, "IFCWALL", "2ZGD7y6S5209$mGLi_sPlj", owner, placement);
        var element = CutWall(ownSchema, embedsWall: true);
        element.CuttingElementIds = [30, 32];
        var elements = new Dictionary<int, Element>
        {
            [10] = element,
            [20] = new Element { Id = 20, CategoryId = -2000011, SerializedSystemTypeClassId = 512 },
        };

        Apply(w, owner, elements, new() { [wall] = 10 });

        var volumes = Quantities(w, "IFCQUANTITYVOLUME");
        if (hasVolume) Assert.Equal(12 * CubicFeet, Assert.Single(volumes).Value, 9);
        else Assert.Empty(volumes);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void CoveringArea_AParserMeasuredHostAreaIsNoStoredValue(bool measuredOnSolids, int sets)
    {
        var (w, owner, placement) = NewWriter();
        int covering = AddProduct(w, "IFCCOVERING", "AZGD7y6S5209$mGLi_sPlj", owner, placement);
        var area = Double(HostArea, 898.9096589, "HOST_AREA_COMPUTED");
        area.IsMeasuredOnSolids = measuredOnSolids;

        Assert.Equal(sets, Apply(w, owner, new() { [6] = new Element { Id = 6, Parameters = [area] } }, new() { [covering] = 6 }));

        if (sets == 1) Assert.Equal(898.9096589 * SquareFeet, Assert.Single(Quantities(w, "IFCQUANTITYAREA")).Value, 9);
        else Assert.Empty(Quantities(w, "IFCQUANTITYAREA"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void BeamQuantities_LeaveOutEachHostQuantityTheParserMeasuredOnTheSolids(bool measuredArea, bool measuredVolume)
    {
        var (w, owner, placement) = NewWriter();
        int beam = AddProduct(w, "IFCBEAM", "BZGD7y6S5209$mGLi_sPlj", owner, placement);
        var area = Double(HostArea, 3.5, "HOST_AREA_COMPUTED");
        var volume = Double(HostVolume, 40, "HOST_VOLUME_COMPUTED");
        area.IsMeasuredOnSolids = measuredArea;
        volume.IsMeasuredOnSolids = measuredVolume;

        Apply(w, owner, new() { [7] = new Element { Id = 7, Parameters = [area, volume] } }, new() { [beam] = 7 });

        var areas = Quantities(w, "IFCQUANTITYAREA");
        var volumes = Quantities(w, "IFCQUANTITYVOLUME");
        if (measuredArea) Assert.Empty(areas);
        else Assert.Equal(3.5 * SquareFeet, Assert.Single(areas, q => q.Name == "CrossSectionArea").Value, 9);
        if (measuredVolume) Assert.Empty(volumes);
        else Assert.Equal(40 * CubicFeet, Assert.Single(volumes, q => q.Name == "NetVolume").Value, 9);
    }

    [Fact]
    public void CanonicalShaftOwnerPreventsUsingItsSketchForTheFloorArea()
    {
        const ushort sketchBase = 1966;
        using var bytes = new MemoryStream();
        using var writer = OwnLayoutTestSupport.BeginElementBlock(bytes, 4, 10);
        writer.Write(11);
        byte[] block = OwnLayoutTestSupport.EndElementBlock(bytes, writer, 10, sketchBase);
        var native = RvtIO.Parsing.TfBlockDeserializer.ExtractParams(block, 0, BitConverter.ToUInt32(block, 8), sketchBase);
        Assert.NotNull(native);
        var state = new RvtIO.Internal.ParsingState();
        state.NativeParams[10] = native;
        var info = ShaftFloor(out var floor, ownSchema: false);

        RvtIO.Parsing.ElementBuilder.ComputeSketchQuantities(info, state, info.Elements.ToDictionary(e => e.Id));

        Assert.DoesNotContain(floor.Parameters, p => p.Id == HostArea);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MeasuredShaftFloorFillsEmptyQuantitySlotsWithoutOverwritingStoredValues(bool empty)
    {
        const int perimeterId = -1001953;
        var info = ShaftFloor(out var floor, ownSchema: true);
        floor.Geometry = Box(4, 3, 1);
        foreach (var face in floor.Geometry.Faces) face.GeometryNode = 1;
        floor.Geometry.NodeMeasures = [new(1, 38, 12)];
        var area = Double(HostArea, empty ? -1 : 11, "HOST_AREA_COMPUTED");
        var perimeter = Double(perimeterId, empty ? -1 : 13, "HOST_PERIMETER_COMPUTED");
        area.HasNoRevitValue = perimeter.HasNoRevitValue = empty;
        floor.Parameters = [area, perimeter];
        var state = new RvtIO.Internal.ParsingState();
        var sketch = new RvtIO.Parsing.TfBlockDeserializer.NativeParams();
        sketch.Fields[RvtIO.Parsing.Revit2027ApiValues.SketchUser] = 11;
        state.NativeParams[10] = sketch;

        RvtIO.Parsing.ElementBuilder.ComputeSketchQuantities(info, state, info.Elements.ToDictionary(e => e.Id));

        Assert.Equal(2, floor.Parameters.Count);
        Assert.True(area.HasRevitValue);
        Assert.True(perimeter.HasRevitValue);
        Assert.Equal(empty ? 12d : 11d, area.Value);
        Assert.Equal(empty ? 14d : 13d, perimeter.Value);
    }

    private static RevitFileInfo ShaftFloor(out Element floor, bool ownSchema)
    {
        floor = new Element { Id = 20, CategoryId = -2000032, References = [10, 21] };
        return new RevitFileInfo { Elements =
        [
            new() { Id = 10, SketchLoops = [[[0, 0], [4, 0], [4, 2], [0, 2]]] },
            new() { Id = 11, SerializedOwnElementClassId = 3568, NativeRootClassName = ownSchema ? "ShaftOpening" : null },
            floor,
            new() { Id = 21, SketchLoops = [[[0, 0], [4, 0], [4, 3], [0, 3]]] },
        ] };
    }

    [Theory]
    [InlineData(false, 2.0)]
    [InlineData(true, 3.0)]
    public void DoorWidth_ASizeNamedLikeTheOneOfANestedFamilyIsNotTheSizeOfTheInstance(bool nested, double expectedFeet)
    {
        var (w, owner, placement) = NewWriter();
        int door = AddProduct(w, "IFCDOOR", "CZGD7y6S5209$mGLi_sPlj", owner, placement);
        // A parameter named "Width" that belongs to a family nested in the symbol, beside the width of the door itself.
        var instance = new Element { Id = 90, Parameters = [Double(700, 2.0, "Width"), Double(-1001301, 3.0)] };
        if (nested) instance.NestedComponentParamIds = [700];

        Apply(w, owner, new() { [90] = instance }, new() { [door] = 90 });

        double width = Assert.Single(Quantities(w, "IFCQUANTITYLENGTH"), q => q.Name == "Width").Value;
        Assert.Equal(expectedFeet * 0.3048, width, 9);
    }
}
