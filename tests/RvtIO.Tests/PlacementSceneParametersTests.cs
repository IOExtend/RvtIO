using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Lookup;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values of the placement of a family instance: its host, its plane and its level.</summary>
public class PlacementSceneParametersTests
{
    private const int Instance = 1, Symbol = 2, Family = 3, Level = 5, Host = 7, Higher = 8;

    [Theory]
    // on the plane of a level the origin is stored from that level
    [InlineData(Level, "304.8 mm", null)]
    // a plane on no datum is associated with nothing
    [InlineData(-1, null, "<not associated>")]
    // a plane on a face gives neither
    [InlineData(Higher, null, null)]
    public void InstanceOnASketchPlaneDependsOnTheDatumOfThePlane(int datum, string? elevation, string? workPlane)
    {
        var plane = new Element { Id = Host, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = datum };
        var values = Read(Placed(new(null, -1, -1, Host, true)), plane, new Element { Id = Higher });
        Assert.Equal(elevation, values.GetValueOrDefault("Elevation from Level"));
        Assert.Equal(workPlane, values.GetValueOrDefault("Work Plane"));
    }

    [Theory]
    // not placed on its work plane
    [InlineData(BuiltInCategory.OST_Furniture, false, "SketchPlane")]
    // framing says so by its own sketch plane
    [InlineData(BuiltInCategory.OST_StructuralFraming, true, "SketchPlane")]
    // a host that is not a sketch plane
    [InlineData(BuiltInCategory.OST_Furniture, true, "Floor")]
    public void OnlyAnInstanceOnAFreeSketchPlaneListsNoAssociatedWorkPlane(BuiltInCategory category, bool onWorkPlane, string hostClass)
    {
        var host = new Element { Id = Host, NativeRootClassName = hostClass, SketchPlaneDatumId = -1 };
        Assert.Null(Read(Placed(new(null, -1, -1, Host, onWorkPlane), category), host).GetValueOrDefault("Work Plane"));
    }

    [Theory]
    // not on its work plane, the plane of the level does not say where the origin is stored from
    [InlineData(false, -1, null)]
    // a schedule level that was not read leaves the origin unexplained
    [InlineData(true, null, null)]
    // with a schedule level the height is measured above it
    [InlineData(true, Level, "609.6 mm")]
    public void OriginIsStoredFromThePlaneOfALevelOnlyOnAWorkPlaneWithoutAScheduleLevel(bool onWorkPlane, int? scheduleLevel,
        string? elevation)
    {
        var instance = Placed(new(null, -1, scheduleLevel, Host, onWorkPlane));
        instance.PlacementOriginZ = 12;
        var plane = new Element { Id = Host, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = Level };
        Assert.Equal(elevation, Read(instance, plane).GetValueOrDefault("Elevation from Level"));
    }

    [Theory]
    [InlineData("SiteSurface", "609.6 mm")]
    // planting on anything else was not compared
    [InlineData("Floor", null)]
    // nor was another category on a toposurface
    [InlineData("SiteSurface", null, BuiltInCategory.OST_Furniture)]
    public void PlantingOnAToposurfaceIsMeasuredFromItsOwnOrigin(string hostClass, string? elevation,
        BuiltInCategory category = BuiltInCategory.OST_Planting)
    {
        var planting = Placed(new(3, Level, -1, Host, false), category);
        planting.PlacementOriginZ = 12;
        var values = Read(planting, new Element { Id = Host, NativeRootClassName = hostClass });
        Assert.Equal(elevation, values.GetValueOrDefault("Elevation from Level"));
    }

    [Fact]
    public void WorkPlaneInstanceWithoutATransformTakesTheOriginOfItsGraphics()
    {
        var instance = Placed(new(null, -1, Level, -1, true));
        instance.PlacementOriginZ = 11;
        Assert.Equal("304.8 mm", Read(instance).GetValueOrDefault("Elevation from Level"));
    }

    [Theory]
    // the level of the drive curve comes first, then that of the plane, then the only one among the parents
    [InlineData(Level, -1, new[] { Higher }, 0, "L1", "609.6 mm")]
    [InlineData(-1, Level, new[] { Higher }, 0, "L1", "609.6 mm")]
    [InlineData(-1, -1, new[] { Level, Symbol }, 0, "L1", "609.6 mm")]
    [InlineData(-1, -1, new[] { Level, Higher }, 0, null, null)]
    // a brace lists no offsets
    [InlineData(Level, -1, null, 2, "L1", null)]
    // without a structural type a brace is not ruled out
    [InlineData(Level, -1, null, null, "L1", null)]
    // a drive curve level that names no level leaves the plane, then the parents
    [InlineData(Symbol, Level, null, 0, "L1", "609.6 mm")]
    [InlineData(Symbol, -1, new[] { Level }, 0, "L1", "609.6 mm")]
    // a release that was not compared
    [InlineData(Level, -1, null, 0, null, null, "2024")]
    public void FramingListsItsReferenceLevelAndTheHeightsAboveIt(int curveLevel, int datum, int[]? parents, int? structuralType,
        string? level, string? offset, string release = "2027")
    {
        var beam = new Element
        {
            Id = Instance, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            CurveDriverRefLevelId = curveLevel, AssocSketchPlaneId = Host, RegenOnlyParents = parents,
            NativeStructuralType = structuralType, CurveDriverLineZ = (12, 13),
        };
        var plane = new Element { Id = Host, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = datum };
        var higher = new Element { Id = Higher, Name = "L2", CategoryId = (int)BuiltInCategory.OST_Levels };
        var values = ReadIn(release, beam, plane, higher);
        Assert.Equal(level, values.GetValueOrDefault("Reference Level"));
        Assert.Equal(offset, values.GetValueOrDefault("Start Level Offset"));
        Assert.Equal(offset == null ? null : "914.4 mm", values.GetValueOrDefault("End Level Offset"));
    }

    [Theory]
    [InlineData(Level, "L1", "609.6 mm", "914.4 mm")]
    [InlineData(Higher, "L2", null, null)]
    public void FramingDerivedOffsetsRequireTheListedLevel(int storedLevel, string name, string? start, string? end)
    {
        var beam = new Element
        {
            Id = Instance, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            RegenOnlyParents = [Level], NativeStructuralType = 1, CurveDriverLineZ = (12, 13),
            Parameters = [new Parameter { Id = (int)BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
                Value = storedLevel, StorageType = StorageType.ElementId, FromNativeFields = true }],
        };
        var higher = new Element
        {
            Id = Higher, Name = "L2", CategoryId = (int)BuiltInCategory.OST_Levels,
            Parameters = [new Parameter { Id = (int)BuiltInParameter.LEVEL_ELEV, Value = 30.0, StorageType = StorageType.Double }],
        };
        var values = Read(beam, higher);
        Assert.Equal(name, values.GetValueOrDefault("Reference Level"));
        Assert.Equal(start, values.GetValueOrDefault("Start Level Offset"));
        Assert.Equal(end, values.GetValueOrDefault("End Level Offset"));
    }

    [Theory]
    [InlineData(1, 10, 1, 5, "182.88 mm", "914.4 mm")]
    // a brace lists no offsets, also not the ones the reader keeps as parameters
    [InlineData(2, 10, 1, 5, null, null)]
    [InlineData(2, 10, 1, 5, null, null, "2024")]
    // an unset end leaves the other one
    [InlineData(1, 10, 1, 1e30, "182.88 mm", null)]
    [InlineData(1, 10, 1e30, 5, null, "914.4 mm")]
    [InlineData(1, 10, 1, 1e30, "182.88 mm", null, "2024")]
    // an unset origin leaves neither
    [InlineData(1, 1e30, 1, 5, null, null)]
    [InlineData(1, 1e30, 1, 5, null, null, "2024")]
    public void FramingLevelOffsetsAfterTheLevelParameters(int structuralType, double originZ, double start, double end,
        string? startOffset, string? endOffset, string release = "2027")
    {
        var beam = new Element
        {
            Id = Instance, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            CurveDriverRefLevelId = Level, NativeStructuralType = structuralType,
            CurveDriverEndZ = ElementBuilder.CurveDriverEndZ(new()
            {
                ["87:m_pCrv.origin@2"] = originZ, ["87:m_pCrv.dirVec@2"] = 0.6,
                ["87:m_pCrv.endParams@0"] = start, ["87:m_pCrv.endParams@1"] = end,
            }),
        };
        var level = new Element
        {
            Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels,
            Parameters = [new Parameter { Id = (int)BuiltInParameter.LEVEL_ELEV, Value = 10.0, StorageType = StorageType.Double }],
        };
        ElementBuilder.ApplyCurveDriverLevelParams(new RevitFileInfo { Elements = [beam, level] });

        var values = ReadIn(release, beam);

        Assert.Equal(startOffset, values.GetValueOrDefault("Start Level Offset"));
        Assert.Equal(endOffset, values.GetValueOrDefault("End Level Offset"));
    }

    [Theory]
    [InlineData(1, 5, "182.88 mm", "914.4 mm")]
    [InlineData(1, 1e30, "182.88 mm", null)]
    [InlineData(1, double.NaN, "182.88 mm", null)]
    [InlineData(double.PositiveInfinity, 5, null, "914.4 mm")]
    [InlineData(double.NaN, double.NaN, null, null)]
    public void WideFramingLineKeepsEachAvailableEnd(double start, double end, string? startOffset, string? endOffset)
    {
        static SchemaField Pointer(string name) => new(name, 14, 1, 0, null, null, null, null);
        static SchemaField Reals(string name, int count) => new(name, 7, 16, 0, count, null, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(1, "FamilyInstance", 0, 1, [Pointer("m_pCurveDriver")], []),
                new(2, "CurveDriver", 0, 1, [Pointer("m_pCrv")], []),
                new(3, "FamInstCurveDriver", 2, 1, [], []),
                new(4, "GLine", 5, 1, [Reals("m_origin", 3), Reals("m_dirVec", 3)], []),
                new(5, "GCurve", 0, 1, [Reals("m_endParams", 2)], []),
            ],
        };
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)1);
        writer.Write(1u); writer.Write((ushort)3);
        writer.Write(2u); writer.Write((ushort)4);
        foreach (double value in new[] { start, end, 0d, 0d, 10d, 0.8, 0d, 0.6 }) writer.Write(value);
        byte[] block = stream.ToArray();
        var reader = new WideNativeParams(schema, captureSceneMetadata: true);
        var walk = reader.Walker.Run(block, 0, block.Length, 1);
        Assert.True(walk.Exact, walk.Error);
        var state = new ParsingState();
        state.NativeParams[Instance] = reader.Build(walk, 1)!;
        state.ElemClassIdx[Instance] = 1;
        var beam = new Element
        {
            Id = Instance, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming,
            NativeStructuralType = 1, RegenOnlyParents = [Level],
        };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [beam] }, state);
        var values = Read(beam);
        Assert.Equal(startOffset, values.GetValueOrDefault("Start Level Offset"));
        Assert.Equal(endOffset, values.GetValueOrDefault("End Level Offset"));
        Assert.Equal(startOffset != null && endOffset != null, beam.CurveDriverLineZ.HasValue);
    }

    [Theory]
    [InlineData("Family", "Panel : 600 mm")]
    // the id names an element that is not a family
    [InlineData("Level", null)]
    public void HostLabelTakesTheStoredFamilyOfASymbolWithoutItsName(string ownerClass, string? label)
    {
        var names = RevitSystemFamilyNames.ForTests(new Dictionary<SystemFamilyKind, string>(), null,
            new Dictionary<RevitUiText, string>());
        var symbol = new Element { Id = Symbol, Name = "600 mm", SymbolFamilyId = Family };
        var family = new Element { Id = Family, Name = "Panel", NativeRootClassName = ownerClass };
        var host = new Element { Id = Host, TypeId = Symbol };
        var instance = new Element
        {
            Id = Instance, NativeMasterSymbolId = 9, SerializedHostId = Host,
            Parameters = [new Parameter { Id = -1002108, StorageType = StorageType.ElementId, Value = -1 }],
        };
        ElementBuilder.ApplyHostLabels(new RevitFileInfo { Elements = [symbol, family, host, instance] }, names,
            new FastMap<uint, ushort>());
        Assert.Equal(label, instance.Parameters.SingleOrDefault(p => p.Id == -1001363)?.Value);
    }

    private static Element Placed(InstancePlacement placement, BuiltInCategory category = BuiltInCategory.OST_Furniture) => new()
    {
        Id = Instance, TypeId = Symbol, CategoryId = (int)category, NativeHeaderCategoryId = (int)category, InstanceOriginZ = 1,
        Placement = placement with { CurveDriverIsNull = true },
        Parameters = [new Parameter
        {
            Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = Symbol, StorageType = StorageType.ElementId, FromNativeFields = true,
            Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = "ELEM_TYPE_PARAM", BuiltInParameter = "ELEM_TYPE_PARAM" },
        }],
    };

    private static Dictionary<string, string> Read(Element instance, params Element[] others) => ReadIn("2027", instance, others);

    private static Dictionary<string, string> ReadIn(string release, Element instance, params Element[] others)
    {
        var level = new Element
        {
            Id = Level, Name = "L1", NativeRootClassName = "Level", CategoryId = (int)BuiltInCategory.OST_Levels,
            Parameters = [new Parameter
            {
                Id = (int)BuiltInParameter.LEVEL_ELEV, Value = 10.0, StorageType = StorageType.Double, FromNativeFields = true,
            }],
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                instance, new Element { Id = Symbol, SymbolFamilyId = Family },
                new Element { Id = Family, FamilyInstancesHaveHostOffset = true }, level, .. others,
            ],
            Metadata = new() { RevitVersion = release },
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false)
            .ToDictionary(property => property.Name, property => property.Value.Text);
    }
}
