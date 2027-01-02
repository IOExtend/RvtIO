using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values of roofs, of the slope of sketched floors and of the areas of toposurfaces.</summary>
public class RoofSceneParametersTests
{
    private const int Roof = 1, RoofType = 2, Level = 3, Plane = 4, Datum = 5;

    [Fact]
    public void SlopeIsTheOneAngleOfTheDefiningLines()
    {
        RebarReader.SketchSlope side = new(true, 0.2, false), free = new(false, 0, false);
        Assert.Equal(0.2, RebarReader.SlopeOf([side, free, side]));
        Assert.Null(RebarReader.SlopeOf([side, side with { Angle = 0.3 }]));
        Assert.Null(RebarReader.SlopeOf([side, new(false, 0, true)]));
        Assert.Null(RebarReader.SlopeOf([free]));
        Assert.Null(RebarReader.SlopeOf([side, null]));
        Assert.Null(RebarReader.SlopeOf([side with { Angle = 0 }]));
        Assert.Null(RebarReader.SlopeOf([side with { Angle = double.NaN }]));
        Assert.Null(RebarReader.SlopeOf([side with { Angle = 1e30 }]));
    }

    [Fact]
    public void SketchLineKeepsItsSlopeFields()
    {
        Assert.Equal(new(true, 0.2, false, true), RebarReader.SketchSlopeOf(
            [Whole("SlopeOffsetCurveData.m_definingCurve", 1), Real("SlopeOffsetCurveData.m_angle", 0.2)]));
        Assert.Equal(new(false, 0.2, false, true), RebarReader.SketchSlopeOf(
            [Whole("SlopeOffsetCurveData.m_definingCurve", 0), Real("SlopeOffsetCurveData.m_angle", 0.2)]));
        Assert.Equal(new(false, 0, true), RebarReader.SketchSlopeOf([Whole("SlopeCurveData.m_useAngle", 1)]));
    }

    [Fact]
    public void FootprintRoofKeepsItsRoofValuesAndCutOffLevel()
    {
        var fascia = Stored(BuiltInParameter.FASCIA_DEPTH_PARAM, 1.0);
        var values = RebarReader.FootprintRoofValues([fascia, Stored(BuiltInParameter.ROOF_RAFTER_OR_TRUSS_PARAM, 0)],
            [Whole("ProfileRoof.m_upToLevelId", -1)]);
        Assert.Equal([fascia, new((int)BuiltInParameter.ROOF_UPTO_LEVEL_PARAM, StorageType.ElementId, -1)], values);
        Assert.Empty(RebarReader.FootprintRoofValues([], null));
    }

    [Fact]
    public void RoofFieldsAreReadWhereTheyAreSet()
    {
        var extrusion = RebarReader.RoofFieldValues([Real("Roof.m_extrusionDepth@0", 0), Real("Roof.m_extrusionDepth@1", 10),
            Whole("Roof.m_baseLevelId", Level), Real("Roof.m_baseOffset", 1e30)]);
        Assert.Equal(
            [new((int)BuiltInParameter.EXTRUSION_START_PARAM, StorageType.Double, 0.0), new((int)BuiltInParameter.EXTRUSION_END_PARAM, StorageType.Double, 10.0),
             new((int)BuiltInParameter.ROOF_CONSTRAINT_LEVEL_PARAM, StorageType.ElementId, Level)], extrusion);
        var face = RebarReader.RoofFieldValues([Whole("FaceRoof.m_facesOnTop", 1), Whole("Element.m_assocLevelId", -1)]);
        Assert.Equal([new StoredRebarValue((int)BuiltInParameter.ROOF_FACES_LOCATION, StorageType.Integer, 1)], face);
        Assert.Empty(RebarReader.RoofFieldValues([Real("Roof.m_extrusionDepth@0", 1)]));
        Assert.Empty(RebarReader.RoofFieldValues(null));
    }

    [Fact]
    public void StoredRoofValuesAreListed()
    {
        var values = Read("2022", "ProfileRoof",
            [Stored(BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM, 1.0), Stored(BuiltInParameter.ROOF_EAVE_CUT_PARAM, 33615),
             Stored(BuiltInParameter.ROOF_UPTO_LEVEL_PARAM, -1), Stored(BuiltInParameter.ROOF_SLOPE, Math.PI / 4),
             Stored(BuiltInParameter.ACTUAL_MAX_RIDGE_HEIGHT_PARAM, 1e30)]);
        Assert.Equal("304.8 mm", values["Base Offset From Level"]);
        Assert.Equal("Plumb Cut", values["Rafter Cut"]);
        Assert.Equal("None", values["Cutoff Level"]);
        Assert.Equal("45 °", values["Slope"]);
        Assert.DoesNotContain("Maximum Ridge Height", values.Keys);
    }

    [Theory]
    [InlineData("2022", -1, "<not associated>")]
    [InlineData("2022", Datum, "Reference Plane : East")]
    // the datum is not a reference plane
    [InlineData("2022", Level, null)]
    // compared in one release
    [InlineData("2027", -1, null)]
    public void ExtrusionRoofNamesItsWorkPlane(string release, int datum, string? shown)
    {
        var values = Read(release, "Roof", [Stored(BuiltInParameter.SKETCH_PLANE_PARAM, Plane, StorageType.ElementId)],
            new Element { Id = Plane, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = datum },
            new Element { Id = Datum, NativeRootClassName = "RefPlane", Name = "East" },
            new Element { Id = Level, NativeRootClassName = "Level", Name = "L1" });
        Assert.Equal(shown, values.GetValueOrDefault("Work Plane"));
    }

    [Theory]
    [InlineData("2022", null, "304.8 mm")]
    [InlineData("2027", -1, "304.8 mm")]
    // a variable layer takes the thickness of the shape
    [InlineData("2022", 0, null)]
    [InlineData("2024", null, null)]
    public void RoofTakesTheThicknessOfTheLayersOfItsType(string release, int? variable, string? shown)
    {
        var type = new Element
        {
            Id = RoofType, SerializedVariableLayerIndex = variable,
            SerializedHostTypeFields = new HostTypeFields(-1, 0, null, null, null) { Layers = [(0.25, -1), (0.75, -1)] },
        };
        Assert.Equal(shown, Read(release, "ProfileRoof", [], type).GetValueOrDefault("Thickness"));
    }

    [Fact]
    public void TerrainAreasAreThoseOfTheUpwardTriangles()
    {
        static GeoFace Triangle(params double[][] corners) => new() { OuterVertices = [.. corners] };
        double[] a = [0, 0, 0], b = [4, 0, 0], c = [0, 3, 4];
        var terrain = new GeometryData { Faces = [Triangle(a, b, c), Triangle(a, c, b)] };
        var areas = SceneParameters.TerrainAreas(terrain);
        Assert.Equal(6, areas!.Value.Projected, 9);
        Assert.Equal(10, areas.Value.Surface, 9);
        Assert.Null(SceneParameters.TerrainAreas(new GeometryData { Faces = [Triangle(a, b, c, a)] }));
        Assert.Null(SceneParameters.TerrainAreas(new GeometryData { Faces = [Triangle(a, c, b)] }));
        Assert.Null(SceneParameters.TerrainAreas(null));

        // a triangle of an untaken node is not drawn and not measured
        var taken = Triangle(a, b, c);
        var hidden = Triangle(a, b, c);
        (taken.GeometryNode, hidden.GeometryNode) = (1, -2);
        var drawn = SceneParameters.TerrainAreas(new GeometryData { Faces = [taken, hidden] });
        Assert.Equal(6, drawn!.Value.Projected, 9);
        Assert.Equal(10, drawn.Value.Surface, 9);
    }

    [Fact]
    public void PerimeterIsTheSumOfTheBoundaryLines()
    {
        RebarReader.SketchSlope side = new(false, 0, false, true, 2), direction = new(false, 0, false, false, 5);
        Assert.Equal(4, RebarReader.PerimeterOf([side, direction, side]));
        Assert.Null(RebarReader.PerimeterOf([side, null]));
        Assert.Null(RebarReader.PerimeterOf([side, side with { Length = null }]));
        Assert.Null(RebarReader.PerimeterOf([side with { Length = 0 }]));
        Assert.Null(RebarReader.PerimeterOf([direction]));
    }

    [Fact]
    public void SketchLineKeepsItsBoundaryMark()
    {
        Assert.True(RebarReader.SketchSlopeOf([Whole("SlopeOffsetCurveData.m_definingCurve", 0)]).Boundary);
        Assert.False(RebarReader.SketchSlopeOf([Real("GCurve.m_endParams@0", 0)]).Boundary);
    }

    // The class ids of a curve element, its driver and the curves the driver or the element may hold.
    private const int CurveElem = 1, CurveDriver = 2, Curve = 3, Line = 4, Arc = 5;

    [Theory]
    // the driver also holds another line of 8
    [InlineData(Line, -1d, 3d, 0d, 4d)]
    [InlineData(Line, -1d, 1e30, 0d, null)]
    [InlineData(Line, 1e30, 3d, 0d, null)]
    [InlineData(Arc, 0d, Math.PI, 2d, 2 * Math.PI)]
    // equal ends are the whole circle
    [InlineData(Arc, 0d, 0d, 2d, 4 * Math.PI)]
    [InlineData(Arc, 0d, 1d, 1e30, null)]
    // no curve behind m_pCrv: the other line is not the boundary
    [InlineData(0, 0d, 0d, 0d, null)]
    // no driver
    [InlineData(-1, 0d, 0d, 0d, null)]
    [InlineData(Line, -1d, 3d, 0d, null, 0d)]
    [InlineData(Line, -1d, 3d, 0d, null, double.NaN)]
    [InlineData(Line, -1d, 3d, 0d, null, 1d, double.PositiveInfinity)]
    [InlineData(Line, -1d, 3d, 0d, 8d, 2d)]
    public void SketchLineIsAsLongAsTheCurveOfItsDriver(int kind, double start, double end, double radius, double? length,
        double direction = 1, double origin = 0)
    {
        static SchemaField Field(string name, byte type, byte mods = 0, int? size = null) => new(name, type, mods, 0, size, null, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(CurveElem, "CurveElem", 0, 1, [Field("m_pCurveDriver", 14, 2)], []),
                new(CurveDriver, "CurveDriver", 0, 1, [Field("m_pCrv", 14, 2), Field("m_pOther", 14, 2)], []),
                new(Curve, "GCurve", 0, 1, [Field("m_endParams", 7, 0x10, 2)], []),
                new(Line, "GLine", Curve, 1, [Field("m_origin", 7, 0x10, 3), Field("m_dirVec", 7, 0x10, 3)], []),
                new(Arc, "GArc", Curve, 1, [Field("m_radius", 7)], []),
            ],
        };
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Pointer(int classId)
        {
            if (classId == 0) { w.Write(0u); return; }
            w.Write(uint.MaxValue);
            w.Write((ushort)classId);
        }
        void Reals(params double[] values) { foreach (double value in values) w.Write(value); }
        w.Write((ushort)CurveElem);
        Pointer(kind < 0 ? 0 : CurveDriver);
        if (kind >= 0)
        {
            Pointer(kind);
            Pointer(Line);
            if (kind == Line) Reals(start, end, origin, 0, 0, direction, 0, 0);
            if (kind == Arc) Reals(start, end, radius);
            Reals(0, 8, 0, 0, 0, 0, 1, 0);
        }
        byte[] block = stream.ToArray();
        var walker = new WideBlockWalker(schema, RebarReader.Key, [], captureRootPointers: true);
        var walk = walker.Run(block, 0, block.Length, CurveElem, trackQueueLinks: true);
        Assert.True(walk.Exact, walk.Error);

        double? read = RebarReader.DriverCurveLength(walker, walk);

        if (length is double expected) Assert.Equal(expected, read!.Value, 9);
        else Assert.Null(read);
    }

    [Theory]
    [InlineData("2022", "Floor", "609.6 mm")]
    [InlineData("2027", "Ceiling", "609.6 mm")]
    // not compared: the outline of the solid stays
    [InlineData("2024", "Floor", "304.8 mm")]
    public void SketchPerimeterStandsBeforeTheOneOfTheSolid(string release, string recordClass, string shown)
    {
        var values = Read(release, recordClass, [Stored(BuiltInParameter.HOST_PERIMETER_COMPUTED, 2.0)], new HostSolidSizes(null, Perimeter: 1));
        Assert.Equal(shown, values["Perimeter"]);
    }

    [Theory]
    [InlineData("2022", 0, null, true, true)]
    // a shape edited floor of constant thickness: its body is not what Revit measures, and it is not level
    [InlineData("2022", 1, null, false, false)]
    [InlineData("2022", 1, 0, true, false)]
    // its shape was not read
    [InlineData("2022", null, null, false, false)]
    [InlineData("2027", 0, null, false, false)]
    public void FloorBodyIsListedByItsShapeEditing(string release, int? edited, int? variable, bool volume, bool level)
    {
        var type = new Element { Id = RoofType, SerializedVariableLayerIndex = variable };
        var values = Read(release, "Floor",
            edited is int state ? [new((int)RebarReader.SlabShapeEdited, StorageType.Integer, state)] : [],
            new HostSolidSizes(null) { BodyVolume = 1, LevelSpan = (2, 1) }, type);
        Assert.Equal(volume, values.ContainsKey("Volume"));
        Assert.Equal(level ? "609.6 mm" : null, values.GetValueOrDefault("Elevation at Top"));
        Assert.Equal(level ? "304.8 mm" : null, values.GetValueOrDefault("Elevation at Bottom"));
    }

    [Theory]
    [InlineData("2022", null, 1, "304.8 mm")]
    [InlineData("2022", 0, 0, "304.8 mm")]
    [InlineData("2022", 0, 1, null)]
    // a variable layer was compared on a level floor of this release only
    [InlineData("2027", 0, 0, null)]
    // the variable layer can be known from the type's fields only
    [InlineData("2027", null, 0, null, 0)]
    [InlineData("2027", null, 0, "304.8 mm", -1)]
    public void FloorTakesTheThicknessOfItsLayers(string release, int? variable, int edited, string? shown, int? walked = null)
    {
        var type = new Element
        {
            Id = RoofType, SerializedVariableLayerIndex = variable,
            SerializedHostTypeFields = new HostTypeFields(-1, 0, null, null, null) { Layers = [(1, -1)], VariableLayer = walked },
        };
        var values = Read(release, "Floor", [new((int)RebarReader.SlabShapeEdited, StorageType.Integer, edited)], type);
        Assert.Equal(shown, values.GetValueOrDefault("Thickness"));
    }

    [Theory]
    [InlineData("2022", true)]
    // compared in Revit 2022 only
    [InlineData("2027", false)]
    public void PrismAreaOfACurvedFloorIsListedForTheComparedRelease(string release, bool listed) =>
        Assert.Equal(listed, Read(release, "Floor", [], new HostSolidSizes(null, Area: 1) { PrismArea = true }).ContainsKey("Area"));

    private static Dictionary<string, string> Read(string release, string recordClass, StoredRebarValue[] stored, params Element[] others) =>
        Read(release, recordClass, stored, null, others);

    private static Dictionary<string, string> Read(string release, string recordClass, StoredRebarValue[] stored, HostSolidSizes? sizes,
        params Element[] others)
    {
        var roof = new Element
        {
            Id = Roof, NativeRootClassName = recordClass, CategoryId = (int)BuiltInCategory.OST_Roofs, SolidSizes = sizes,
            Parameters = [new Parameter
            {
                Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = RoofType, StorageType = StorageType.Integer, FromNativeFields = true,
                Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = nameof(BuiltInParameter.ELEM_TYPE_PARAM) },
            }],
        };
        var info = new RevitFileInfo
        {
            Elements = [roof, .. others], Metadata = new() { RevitVersion = release },
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>> { [Roof] = stored },
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(roof, isType: false).ToDictionary(property => property.Name, property => property.Value.Text);
    }

    private static StoredRebarValue Stored(BuiltInParameter id, double value) => new((int)id, StorageType.Double, value);

    private static StoredRebarValue Stored(BuiltInParameter id, int value, StorageType type = StorageType.Integer) => new((int)id, type, value);

    private static WideBlockWalker.Capture Whole(string key, long value) =>
        new(key, WideBlockWalker.CaptureKind.Integer, value, 0, null, true, -1, "", "");

    private static WideBlockWalker.Capture Real(string key, double value) =>
        new(key, WideBlockWalker.CaptureKind.Real, 0, value, null, true, -1, "", "");
}
