using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Values of placed elements and of door and window types, and the column location marks they come with.</summary>
public class PlacedValueSceneParametersTests
{
    private static Parameter Stored(BuiltInParameter id, object value) => new()
    {
        Id = (int)id, Value = value, FromNativeFields = true,
        StorageType = value switch { double => StorageType.Double, string => StorageType.String, _ => StorageType.Integer },
        Definition = new Definition { Id = (int)id, BuiltInParameter = id.ToString(), Name = id.ToString() },
    };

    private static Dictionary<string, string> Read(Element element, bool isType, string release = "2022", params Element[] others)
    {
        var info = new RevitFileInfo { Elements = [element, .. others], Metadata = new() { RevitVersion = release } };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(element, isType)
            .Where(property => property.Key != null).ToDictionary(property => property.Key!, property => property.Value.Text);
    }

    private static string Key(BuiltInParameter id) => "revit:bip:" + (int)id;

    // A value the reader took through a reference: not marked as a field of the element itself.
    private static Parameter Referenced(BuiltInParameter id, int value, StorageType storage = StorageType.ElementId) => new()
    {
        Id = (int)id, Value = value, StorageType = storage, HasNoRevitValue = value == -1,
        Definition = new Definition { Id = (int)id, BuiltInParameter = id.ToString(), Name = id.ToString() },
    };

    [Theory]
    [InlineData("RbsPipeCurve", true)]
    [InlineData("RbsDuctCurve", false)]
    public void PipeListsItsSystemAndTheValuesOfItsSegment(string recordClass, bool listed)
    {
        var pipe = new Element
        {
            Id = 1, NativeRootClassName = recordClass,
            Parameters =
            [
                Referenced(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM, 2), Referenced(BuiltInParameter.RBS_PIPE_CLASS_PARAM, 3),
                Referenced(BuiltInParameter.RBS_PIPE_SEGMENT_PARAM, 4), Referenced(BuiltInParameter.RBS_SECTION, 1, StorageType.Integer),
                Referenced(BuiltInParameter.RBS_PIPE_MATERIAL_PARAM, -1),
            ],
        };
        pipe.Parameters[2].FromNativeFields = true;

        var values = Read(pipe, isType: false, others:
        [
            new Element { Id = 2, Name = "Supply", CategoryId = (int)BuiltInCategory.OST_PipingSystem },
            new Element { Id = 3, Name = "40", CategoryId = (int)BuiltInCategory.OST_PipeSchedules },
            new Element { Id = 4, Name = "Iron - 40", CategoryId = (int)BuiltInCategory.OST_PipeSegments },
        ]);

        Assert.Equal(listed ? "Supply" : null, values.GetValueOrDefault(Key(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)));
        Assert.Equal(listed ? "40" : null, values.GetValueOrDefault(Key(BuiltInParameter.RBS_PIPE_CLASS_PARAM)));
        Assert.Equal(listed ? "1" : null, values.GetValueOrDefault(Key(BuiltInParameter.RBS_SECTION)));
        Assert.Equal(listed ? "<By Category>" : null, values.GetValueOrDefault(Key(BuiltInParameter.RBS_PIPE_MATERIAL_PARAM)));
        Assert.Equal("Iron - 40", values[Key(BuiltInParameter.RBS_PIPE_SEGMENT_PARAM)]);
    }

    [Theory]
    [InlineData(2, "Waste")]
    // connectors on more than one system
    [InlineData(-1, null)]
    public void FittingListsTheTypeOfItsOneSystem(int system, string? expected)
    {
        var fitting = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_PipeFitting,
            Parameters = [Referenced(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM, system)],
        };

        var values = Read(fitting, isType: false, others: new Element { Id = 2, Name = "Waste", CategoryId = (int)BuiltInCategory.OST_PipingSystem });

        Assert.Equal(expected, values.GetValueOrDefault(Key(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)));
    }

    [Theory]
    [InlineData("Basic Wall", "Basic Wall : Infill 100")]
    [InlineData(null, null)]
    public void CurtainWallTypeNamesAWallTypeAsItsPanel(string? family, string? expected)
    {
        var type = new Element { Id = 1, NativeRootClassName = "NewCurtainWallType", Parameters = [Stored(BuiltInParameter.AUTO_PANEL_WALL, 2)] };
        type.Parameters[0].StorageType = StorageType.ElementId;
        var panel = new Element { Id = 2, Name = "Infill 100", ValidatedSystemFamilyName = family };

        var values = Read(type, isType: true, others: panel);

        Assert.Equal(expected, values.GetValueOrDefault(Key(BuiltInParameter.AUTO_PANEL_WALL)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DoorTypeShowsItsThermalValuesOnlyWithAStoredDefinition(bool defined)
    {
        var door = new Element
        {
            Id = 1, NativeRootClassName = "FamilySymbol", CategoryId = (int)BuiltInCategory.OST_Doors,
            Parameters = [Stored(BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT, 2.0)],
        };
        if (defined) door.Parameters.Add(Stored(BuiltInParameter.ANALYTICAL_DEFINE_THERMAL_PROPERTIES_BY, 1));

        var values = Read(door, isType: true);

        Assert.Equal(defined, values.ContainsKey(Key(BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT)));
        Assert.Equal(defined ? "0.5 (m²·K)/W" : null, values.GetValueOrDefault(Key(BuiltInParameter.ANALYTICAL_THERMAL_RESISTANCE)));
    }

    [Theory]
    [InlineData("2022", "<By Category>")]
    [InlineData("2027", null)]
    public void CurtainWallHasItsMaterialByCategory(string release, string? expected)
    {
        var wall = new Element { Id = 1, NativeRootClassName = "SWall", CategoryId = (int)BuiltInCategory.OST_Walls };
        wall.Parameters.Add(Stored(BuiltInParameter.ELEM_TYPE_PARAM, 2));
        var type = new Element { Id = 2, NativeRootClassName = "NewCurtainWallType" };

        var values = Read(wall, isType: false, release, type);

        Assert.Equal(expected, values.GetValueOrDefault(Key(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_GenericModel, "GLine", "-20 mm")]
    [InlineData(BuiltInCategory.OST_GenericModel, "GArc", null)]
    [InlineData(BuiltInCategory.OST_GenericModel, null, null)]
    [InlineData(BuiltInCategory.OST_StructuralFraming, "GLine", null)]
    public void GenericModelOnADrivingLineKeepsItsOffset(BuiltInCategory category, string? curve, string? expected)
    {
        var instance = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)category,
        };
        var native = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["1794:m_pCurveDriver"] = 1794, ["1794:m_masterSymbolId"] = 2 },
            DoubleFields = { ["1795:m_elevation"] = -20 / 304.8 },
        };
        if (curve != null) native.Fields["87:m_pCrv"] = TfClassNames.IdOf(curve);
        ElementBuilder.ApplyFamilyPlacement(native, instance);

        var values = Read(instance, isType: false);

        Assert.Equal(expected, values.GetValueOrDefault(Key(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)));
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Windows, BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT, false)]
    [InlineData(BuiltInCategory.OST_Doors, BuiltInParameter.ANALYTICAL_SOLAR_HEAT_GAIN_COEFFICIENT, false)]
    [InlineData(BuiltInCategory.OST_Doors, BuiltInParameter.ANALYTICAL_VISUAL_LIGHT_TRANSMITTANCE, false)]
    [InlineData(BuiltInCategory.OST_CurtainWallPanels, BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT, true)]
    public void ThermalValueWithoutADefinitionIsHiddenOnOpeningTypesOnly(BuiltInCategory category, BuiltInParameter id, bool listed)
    {
        var type = new Element { Id = 1, NativeRootClassName = "FamilySymbol", CategoryId = (int)category, Parameters = [Stored(id, 0.5)] };
        Assert.Equal(listed, Read(type, isType: true).ContainsKey(Key(id)));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e-310)]
    public void TransmittanceWithNoFiniteReciprocalHasNoResistance(double coefficient)
    {
        var type = new Element
        {
            Id = 1, NativeRootClassName = "FamilySymbol", CategoryId = (int)BuiltInCategory.OST_Windows,
            Parameters = [Stored(BuiltInParameter.ANALYTICAL_DEFINE_THERMAL_PROPERTIES_BY, 1), Stored(BuiltInParameter.ANALYTICAL_HEAT_TRANSFER_COEFFICIENT, coefficient)],
        };
        Assert.False(Read(type, isType: true).ContainsKey(Key(BuiltInParameter.ANALYTICAL_THERMAL_RESISTANCE)));
    }

    [Theory]
    [InlineData("WallAttributes", false, null)]
    [InlineData("NewCurtainWallType", true, "Steel")]
    public void OnlyACurtainWallWithoutAMaterialIsByCategory(string typeClass, bool stored, string? expected)
    {
        var wall = new Element { Id = 1, NativeRootClassName = "SWall", CategoryId = (int)BuiltInCategory.OST_Walls };
        wall.Parameters.Add(Stored(BuiltInParameter.ELEM_TYPE_PARAM, 2));
        if (stored) wall.Parameters.Add(Stored(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, "Steel"));
        var values = Read(wall, isType: false, others: new Element { Id = 2, NativeRootClassName = typeClass });
        Assert.Equal(expected, values.GetValueOrDefault(Key(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)));
    }

    [Theory]
    [InlineData(false, -20 / 304.8)]
    // the value of an offset that is not set
    [InlineData(true, 1e30)]
    public void GenericModelWithoutALineOrASetOffsetListsNone(bool onLine, double feet)
    {
        var instance = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_GenericModel,
            FamilyCurveDriver = onLine ? FamilyCurveDriverKind.Other : default, FamilyDriverCurveClass = onLine ? "GLine" : null,
            Placement = new InstancePlacement(feet, -1, -1, -1, false),
        };
        Assert.False(Read(instance, isType: false).ContainsKey(Key(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)));
    }

    [Theory]
    // the stored offset of the file is the one Revit shows, and it conflicts with the placement
    [InlineData(0.5, "152.4 mm")]
    // an offset that is not set, or none stored, leaves the placement
    [InlineData(1e30, "609.6 mm")]
    [InlineData(null, "609.6 mm")]
    public void StoredOffsetOfAStraightGenericModelWinsOverItsPlacement(double? stored, string expected)
    {
        var instance = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_GenericModel,
            FamilyCurveDriver = FamilyCurveDriverKind.Other, FamilyDriverCurveClass = "GLine",
            Placement = new InstancePlacement(2, -1, -1, -1, false),
            Parameters = stored is double value ? [Stored(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, value)] : [],
        };

        Assert.Equal(expected, Read(instance, isType: false).GetValueOrDefault(Key(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)));
    }

    [Theory]
    [InlineData(true, StorageType.ElementId)]
    [InlineData(false, StorageType.Integer)]
    public void OnlyASceneReadReplacesTheDefaultTopConstraint(bool scene, StorageType expected)
    {
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters = [new Parameter { Id = (int)BuiltInParameter.WALL_HEIGHT_TYPE, StorageType = StorageType.Integer, Value = -1 }],
        };
        var state = new ParsingState { SceneOnly = scene };
        state.NativeParams[1] = new TfBlockDeserializer.NativeParams { Fields = { ["m_upToLevelId"] = -1 } };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [wall] }, state, sceneOnly: scene);
        Assert.Equal(expected, wall.ParameterById((int)BuiltInParameter.WALL_HEIGHT_TYPE)!.StorageType);
    }

    [Theory]
    [InlineData(BuiltInCategory.OST_Walls, true)]
    [InlineData(BuiltInCategory.OST_CurtainWallPanels, false)]
    public void WallFillingAnOpeningListsNoTopConstraint(BuiltInCategory category, bool listed)
    {
        var wall = new Element
        {
            Id = 1, CategoryId = (int)category, NativeRootClassName = "SWall",
            Parameters = [new Parameter { Id = (int)BuiltInParameter.WALL_HEIGHT_TYPE, StorageType = StorageType.ElementId, Value = -1, FromNativeFields = true }],
        };
        Assert.Equal(listed, Read(wall, isType: false).ContainsKey(Key(BuiltInParameter.WALL_HEIGHT_TYPE)));
    }

    private static TfBlockDeserializer.UnitOptions Metres(byte decimalSymbol, double accuracy = 1) =>
        new([new("autodesk.spec.aec:length-1.0.0", "", "autodesk.unit.unit:meters-1.0.1", accuracy, 0, 0, 0, 0, 0, 0, 0)], 0, decimalSymbol, 1, 1);

    private static Element Grid(int id, string name, double x1, double y1, double x2, double y2) => new()
    {
        Id = id, CategoryId = -2000220, Name = name,
        Location = new LocationCurve { CurveType = "Line", StartPoint = [x1, y1, 0], EndPoint = [x2, y2, 0] },
    };

    private static Element Column(double x, double y) => new()
    {
        Id = 100, CategoryId = -2001330, NativeMasterSymbolId = 5, StructuralConnectionTypes = (-1, -1),
        InstanceOriginXY = (x, y), BoundingBox = [x - 0.1, y - 0.1, 0, x + 0.1, y + 0.1, 10],
    };

    private static object? Mark(Element column) => column.Parameters.FirstOrDefault(p => p.Id == -1002563)?.Value;

    [Fact]
    public void SegmentOfAGridIsNotExtendedPastItsEnds()
    {
        // "A" bends: its first segment, extended, would cross grid 2 right at the column.
        var grids = new[]
        {
            Grid(1, "A", 0, 0, 10, 0), Grid(2, "A", 10, 0, 30, 20),
            Grid(3, "1", 0, -50, 0, 50), Grid(4, "2", 20, -50, 20, 50),
        };
        var column = Column(20, 1);

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, column] }, Metres(0), new());

        Assert.Equal("A(2)-2", Mark(column));
    }

    [Fact]
    public void SegmentListedAfterTheCrossingGridIsNotExtended()
    {
        var column = Column(20, 1);
        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo
        {
            Elements = [Grid(3, "1", 0, -50, 0, 50), Grid(4, "2", 20, -50, 20, 50), Grid(5, "A", 0, 0, 10, 0), Grid(6, "A", 10, 0, 30, 20), column],
        }, Metres(0), new());
        Assert.Equal("A(2)-2", Mark(column));
    }

    [Fact]
    public void SegmentsOfOneGridAreNoPair()
    {
        // the bend is nearer to the column than any crossing with another grid
        var column = Column(10.5, 0);
        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo
        {
            Elements = [Grid(1, "A", 0, 0, 10, 0), Grid(2, "A", 10, 0, 30, 20), Grid(3, "1", 0, -50, 0, 50), column],
        }, Metres(0), new());
        Assert.NotNull(Mark(column));
        Assert.DoesNotContain("A-A", (string)Mark(column)!);
    }

    // Grid 1 crosses the line of the 1000 ft segment of "A" at, or just past, its end; grid 2 crosses it 10 ft before.
    [Theory]
    [InlineData(5e-7, false, false, "A-1")]
    [InlineData(0.0005, false, false, "A-2(3.048)")]
    [InlineData(0.0005, true, false, "A-2(3.048)")]
    [InlineData(0.0005, false, true, "A-2(3.048)")]
    [InlineData(0.0005, true, true, "A-2(3.048)")]
    public void EndOfALongSegmentIsMeasuredInFeet(double past, bool reversed, bool segmentLast, string expected)
    {
        var column = Column(1000, 0);
        var segment = reversed ? Grid(5, "A", 1000, 0, 0, 0) : Grid(5, "A", 0, 0, 1000, 0);
        if (segmentLast) segment.Id = 7;
        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo
        {
            Elements =
            [
                segment, Grid(8, "A", 1000, 0, 980, 20),
                Grid(6, "1", 1000 + past, -50, 1000 + past, 50), Grid(9, "2", 990, -50, 990, 50), column,
            ],
        }, Metres(0, 0.001), new());

        Assert.Equal(expected, Mark(column));
    }

    // How Revit writes a fraction in a project with a decimal comma was not compared.
    [Theory]
    [InlineData(0, 20, 0.001, "A(6.096)-1")]
    [InlineData(1, 20, 0.001, null)]
    [InlineData(1, 0, 0.001, "A-1")]
    [InlineData(1, 20, 1, "A(6)-1")]
    public void CommaProjectListsOnlyMarksWithoutAFraction(byte decimalSymbol, double feetNorth, double accuracy, string? expected)
    {
        var grids = new[] { Grid(1, "A", -50, 0, 50, 0), Grid(2, "1", 0, -50, 0, 50) };
        var column = Column(0, feetNorth);

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, column] }, Metres(decimalSymbol, accuracy), new());

        Assert.Equal(expected, Mark(column));
    }

    [Fact]
    public void GridReadWithoutADatumUsesItsSourceLine()
    {
        var grids = new[] { new Element { Id = 1, CategoryId = -2000220 }, new Element { Id = 2, CategoryId = -2000220 } };
        var lines = new Dictionary<int, (string Name, double[] Start, double[] End)>
        {
            [1] = ("A", [-50, 0, 0], [50, 0, 0]), [2] = ("1", [0, -50, 0], [0, 50, 0]),
        };
        var column = Column(0, 0);

        ElementBuilder.ApplyColumnLocationMarks(new RevitFileInfo { Elements = [.. grids, column] }, Metres(0),
            new() { [1] = 2108, [2] = 2108 }, lines);

        Assert.Equal("A-1", Mark(column));
    }
}
