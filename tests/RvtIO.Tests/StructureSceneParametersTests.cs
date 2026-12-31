using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values of mullions, curtain panels, framing members and columns.</summary>
public class StructureSceneParametersTests
{
    [Theory]
    [InlineData(0, 0, true)]
    // a trimmed end makes Revit's Length differ from the axis
    [InlineData(920, 0, false)]
    [InlineData(0, 920, false)]
    public void UntrimmedMullionHasTheLengthOfItsAxis(int start, int end, bool known)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["2520:m_trimEnd0"] = start;
        native.Fields["2520:m_trimEnd1"] = end;
        native.DoubleFields["2520:m_pCurve.endParams@0"] = 2;
        native.DoubleFields["2520:m_pCurve.endParams@1"] = 12;
        for (int axis = 0; axis < 3; axis++) native.DoubleFields["2520:m_pCurve.dirVec@" + axis] = axis == 2 ? 1 : 0;
        var mullion = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_CurtainWallMullions, InstanceSymbolId = 2 };
        ElementBuilder.ApplyMullionSymbolLength([mullion], new FastMap<uint, TfBlockDeserializer.NativeParams> { [2] = native });
        Assert.Equal(known ? 10d : null, mullion.MullionAxisLength);
        if (known) Assert.Contains(("Length", "3048 mm"), Read(mullion));
    }

    [Theory]
    [InlineData("SysRectMullionProfile", false)]
    [InlineData("SysLMullionProfile", true)]
    [InlineData("SysQuadMullionProfile", true)]
    [InlineData("FamilySymbol", null)]
    public void ProfileClassTellsACornerMullion(string profile, bool? corner)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["3910:m_sysProfile"] = TfClassNames.IdOf(profile);
        Assert.Equal(corner, ElementBuilder.IsCornerMullion(native));
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_CurtainWallPanels, 1, "Width Height Area")]
    // a door that fills a cell has no Area
    [InlineData((int)BuiltInCategory.OST_Doors, 1, "Width Height")]
    [InlineData((int)BuiltInCategory.OST_CurtainWallPanels, 0, "")]
    public void RectangularCellGivesTheSizeOfItsPanel(int category, int rectangular, string names)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["898:m_isRect"] = rectangular;
        native.DoubleFields["898:m_width"] = 4;
        native.DoubleFields["898:m_height"] = 5;
        var panel = new Element { Id = 1, CategoryId = category, InstanceSymbolId = 2 };
        ElementBuilder.ApplyCurtainPanelCells([panel], new FastMap<uint, TfBlockDeserializer.NativeParams> { [2] = native });
        Assert.Equal(names, string.Join(" ", Read(panel).Select(property => property.Name)));
    }

    // the unset sentinel of a double is a finite number, and no side of a cell
    [Theory]
    [InlineData("898:m_width")]
    [InlineData("898:m_height")]
    public void ACellWithAnUnsetSideGivesNoSize(string unset)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["898:m_isRect"] = 1;
        native.DoubleFields["898:m_width"] = 4;
        native.DoubleFields["898:m_height"] = 5;
        native.DoubleFields[unset] = 1e30;
        var panel = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels, InstanceSymbolId = 2 };
        ElementBuilder.ApplyCurtainPanelCells([panel], new FastMap<uint, TfBlockDeserializer.NativeParams> { [2] = native });
        Assert.Null(panel.CurtainCellSize);
    }

    [Theory]
    [InlineData(3607, -1, 1, "Work Plane=<not associated>;Orientation=Horizontal")]
    [InlineData(3607, 7, 0, "Orientation=Normal")]
    // a plane whose datum was not read
    [InlineData(3607, null, 0, "Orientation=Normal")]
    // no sketch plane
    [InlineData(0, -1, 0, "")]
    public void FramingOnASketchPlaneListsItsOrientation(int planeClass, int? datum, int orientation, string expected)
    {
        var beam = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming, AssocSketchPlaneId = 2,
            Parameters = [Stored(BuiltInParameter.STRUCTURAL_BEAM_ORIENTATION, orientation)],
        };
        var plane = new Element { Id = 2, NativeRootClassName = planeClass == 0 ? "DatumPlane" : "SketchPlane", SketchPlaneDatumId = datum };
        Assert.Equal(expected, string.Join(";", Read(beam, plane).Where(property => property.Name != "Export to IFC").Select(property => property.Name + "=" + property.Text)));
    }

    // the drive curve of the beam decides: an arc lists no Orientation
    [Theory]
    [InlineData("GLine", "Orientation=Normal")]
    [InlineData(null, "Orientation=Normal")]
    [InlineData("GArc", "")]
    [InlineData("GHermiteSpline", "")]
    public void FramingOnAnArcDriveCurveListsNoOrientation(string? curve, string expected)
    {
        var beam = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming, AssocSketchPlaneId = 2,
            FamilyDriverCurveClass = curve, Parameters = [Stored(BuiltInParameter.STRUCTURAL_BEAM_ORIENTATION, 0)],
        };
        var plane = new Element { Id = 2, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = 7 };
        Assert.Equal(expected, string.Join(";", Read(beam, plane).Where(property => property.Name != "Export to IFC").Select(property => property.Name + "=" + property.Text)));
    }

    [Theory]
    [InlineData(true, true)]
    // an arc wall queues no line
    [InlineData(false, false)]
    public void StraightWallHasTheLengthOfItsDriveLine(bool line, bool known)
    {
        var native = new TfBlockDeserializer.NativeParams();
        if (line) Line(native, "87:m_pCrv", 2, 12);
        var wall = new Element { Id = 1, NativeRootClassName = "SWall" };
        ElementBuilder.ApplySceneCurveFacts([wall], new FastMap<uint, TfBlockDeserializer.NativeParams> { [1] = native });
        Assert.Equal(known ? 10d : null, wall.LocationLength);
        if (known) Assert.Contains(("Length", "3048 mm"), Read(wall));
    }

    [Theory]
    // the unset value of a slot does not stand in the way of the drive line
    [InlineData(1e30, false, "3048 mm")]
    [InlineData(8d, false, "2438.4 mm")]
    // neither does an estimate
    [InlineData(8d, true, "3048 mm")]
    public void OnlyAnExactStoredLengthTakesPrecedenceOverTheDriveLine(double stored, bool approximate, string expected)
    {
        var native = new TfBlockDeserializer.NativeParams();
        Line(native, "87:m_pCrv", 2, 12);
        var length = Stored(BuiltInParameter.CURVE_ELEM_LENGTH, stored);
        length.IsApproximate = approximate;
        var wall = new Element { Id = 1, NativeRootClassName = "SWall", Parameters = [length] };
        ElementBuilder.ApplySceneCurveFacts([wall], new FastMap<uint, TfBlockDeserializer.NativeParams> { [1] = native });
        Assert.Equal(expected, Assert.Single(Read(wall), property => property.Name == "Length").Text);
    }

    [Theory]
    [InlineData(5, 10, 10d)]
    // the symbol of another railing, and a length that needs the path
    [InlineData(6, 10, null)]
    [InlineData(5, -10, null)]
    public void RailingHasTheLengthItsSymbolKeeps(int railing, double length, double? expected)
    {
        var own = new TfBlockDeserializer.NativeParams();
        own.Fields["m_baseRailingSymbolId"] = 6;
        var symbol = new TfBlockDeserializer.NativeParams();
        symbol.Fields["m_baseRailingId"] = railing;
        symbol.DoubleFields["m_approxLength"] = length;
        var element = new Element { Id = 5 };
        ElementBuilder.ApplySceneCurveFacts([element], new FastMap<uint, TfBlockDeserializer.NativeParams> { [5] = own, [6] = symbol });
        Assert.Equal(expected, element.LocationLength);
    }

    [Theory]
    [InlineData(6, -1, "Use Top Rail=No;Height=1219.2 mm;Height=0 mm;Lateral Offset=0 mm;Position=None;Height=0 mm;Lateral Offset=0 mm;Position=None")]
    // a rail that names a type keeps its own height, offset and position, which are not told here
    [InlineData(6, 9, "Height=1219.2 mm")]
    // an older type lists no rails
    [InlineData(4, -1, "")]
    public void RailingTypeListsItsRails(int version, int railType, string expected)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["m_baseRailingAttrVersion"] = version;
        foreach (string field in new[] { "m_topRailTypeId", "m_primaryHandRailTypeId", "m_secondaryHandRailTypeId" })
            native.Fields[field] = railType;
        native.DoubleFields["m_topRailHeight"] = 4;
        var type = new Element { Id = 1 };
        ElementBuilder.ApplySceneCurveFacts([type], new FastMap<uint, TfBlockDeserializer.NativeParams> { [1] = native });
        var properties = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [type] })).Read(type, isType: true);
        Assert.Equal(expected, string.Join(";", properties.Where(property => !property.Name.Contains("IFC", StringComparison.OrdinalIgnoreCase)
            && !property.Name.Contains("Ifc")).Select(property => property.Name + "=" + property.Value.Text)));
    }

    private static void Line(TfBlockDeserializer.NativeParams native, string prefix, double start, double end)
    {
        native.DoubleFields[prefix + ".endParams@0"] = start;
        native.DoubleFields[prefix + ".endParams@1"] = end;
        for (int axis = 0; axis < 3; axis++) native.DoubleFields[prefix + ".dirVec@" + axis] = axis == 0 ? 1 : 0;
    }

    [Fact]
    public void VerticalColumnListsItsStyleBaseOffsetAndLength()
    {
        var column = new Element { Id = 1, InstanceIsVertical = true, ColumnLevels = (2, 1, 3, -0.5) };
        var levels = new[] { 0d, 12.5 }.Select((elevation, i) => new Element { Id = 2 + i, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, elevation)] });
        List<(string, string)> ReadFor(string release) => new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [column, .. levels], Metadata = new() { RevitVersion = release },
        })).Read(column, isType: false).Select(property => (property.Name, property.Value.Text)).ToList();
        Assert.Equal([("Column Style", "Vertical"), ("Base Offset", "304.8 mm"), ("System Length", "3352.8 mm")], ReadFor("2027"));
        // an older release names the length otherwise and lists it for some columns only
        Assert.Equal([("Column Style", "Vertical"), ("Base Offset", "304.8 mm")], ReadFor("2022"));
        // an unset elevation or offset is a finite number too: no length follows from it
        levels = new[] { 0d, 1e30 }.Select((elevation, i) => new Element { Id = 2 + i, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, elevation)] });
        Assert.Equal([("Column Style", "Vertical"), ("Base Offset", "304.8 mm")], ReadFor("2027"));
        levels = new[] { 1e30, 12.5 }.Select((elevation, i) => new Element { Id = 2 + i, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, elevation)] });
        Assert.Equal([("Column Style", "Vertical"), ("Base Offset", "304.8 mm")], ReadFor("2027"));
        levels = new[] { 0d, 12.5 }.Select((elevation, i) => new Element { Id = 2 + i, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, elevation)] });
        column.ColumnLevels = (2, 1, 3, 1e30);
        Assert.Equal([("Column Style", "Vertical"), ("Base Offset", "304.8 mm")], ReadFor("2027"));
        column.ColumnLevels = (2, 1e30, 3, 0);
        Assert.Equal([("Column Style", "Vertical")], ReadFor("2027"));
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_StructuralFraming, 0, "Not Defined")]
    [InlineData((int)BuiltInCategory.OST_StructuralColumns, 31, "Rectangle")]
    [InlineData((int)BuiltInCategory.OST_StructuralColumns, 14, "Rectangular HSS")]
    // a shape whose text is not known, and a category that does not list it
    [InlineData((int)BuiltInCategory.OST_StructuralColumns, 7, null)]
    [InlineData((int)BuiltInCategory.OST_Furniture, 31, null)]
    public void SectionShapeComesFromTheFamily(int category, int shape, string? expected)
    {
        var member = new Element { Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = category, Parameters = [Stored(BuiltInParameter.ELEM_TYPE_PARAM, 2)] };
        var type = new Element { Id = 2, NativeRootClassName = "FamilySymbol", SymbolFamilyId = 3 };
        var family = new Element { Id = 3, NativeRootClassName = "Family", Parameters = [Stored(BuiltInParameter.STRUCTURAL_SECTION_SHAPE, shape)] };
        Assert.Equal(expected, Read(member, type, family).SingleOrDefault(property => property.Name == "Section Shape").Text);
    }

    [Theory]
    [InlineData("2022", false, "Length")]
    [InlineData("2027", true, "System Length")]
    // a release whose caption was not seen
    [InlineData("2025", false, null)]
    public void FramingHasTheLengthOfItsDriveCurve(string release, bool wide, string? caption)
    {
        var beam = new Element { Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming };
        if (wide) beam.WideDriveLength = 10;
        else beam.CurveDriverLineLength = 10;
        var values = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [beam], Metadata = new() { RevitVersion = release } }))
            .Read(beam, isType: false).Where(property => property.Value.Text == "3048 mm").Select(property => property.Name);
        Assert.Equal(caption == null ? [] : [caption], values);
    }

    private static Parameter Stored(BuiltInParameter id, object value) => new()
    {
        Id = (int)id, Value = value, FromNativeFields = true, StorageType = value is int ? StorageType.Integer : StorageType.Double,
        Definition = new Definition { Id = (int)id, BuiltInParameter = id.ToString(), Name = id.ToString() },
    };

    private static List<(string Name, string Text)> Read(Element element, params Element[] others) =>
        new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [element, .. others] })).Read(element, isType: false)
            .Select(property => (property.Name, property.Value.Text)).ToList();
}
