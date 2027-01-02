using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values that name a host, a plane, a level or a system, and what else follows from the stored facts beside them.</summary>
public class HostNameSceneParametersTests
{
    private const int Subject = 1, Symbol = 2, Family = 3, Level = 5, Plane = 7, Part = 8, CoverType = 10;

    [Theory]
    [InlineData("2022", true, 0, "Yes", "Bearing")]
    // another usage than the flag the reader puts there stays
    [InlineData("2022", true, 2, "Yes", null)]
    // without cover settings in use the stored flag stands
    [InlineData("2022", false, 0, "No", null)]
    [InlineData("2027", true, 0, "No", null)]
    public void AWallWithRebarCoverIsStructural(string release, bool covered, int usage, string structural, string? usageText)
    {
        var wall = new Element
        {
            Id = Subject, NativeRootClassName = "SWall", CategoryId = (int)BuiltInCategory.OST_Walls,
            RebarCovers = covered ? [((int)BuiltInParameter.CLEAR_COVER_EXTERIOR, CoverType)] : null,
            Parameters = [Stored(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, 0), Stored(BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, usage)],
        };
        var values = Read(release, wall);
        Assert.Equal(structural, values.GetValueOrDefault("Structural"));
        if (usageText != null) Assert.Equal(usageText, values.GetValueOrDefault("Structural Usage"));
        else Assert.NotEqual("Bearing", values.GetValueOrDefault("Structural Usage"));
    }

    [Theory]
    [InlineData(true, null, null, "Undefined")]
    [InlineData(false, -1, "", "Undefined")]
    // a fixture in two systems has no single type but names them
    [InlineData(false, -1, "A,B", null)]
    // connectors that were not read say nothing
    [InlineData(false, null, null, null)]
    public void APlumbingFixtureWithoutASystemHasAnUndefinedSystemType(bool noConnectors, int? type, string? name, string? expected)
    {
        var fixture = Instance(BuiltInCategory.OST_PlumbingFixtures);
        fixture.InstanceHasNoConnectors = noConnectors;
        if (type is int id) fixture.Parameters.Add(Stored(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM, id));
        if (name != null) fixture.Parameters.Add(Text(BuiltInParameter.RBS_SYSTEM_NAME_PARAM, name));
        Assert.Equal(expected, Read("2022", fixture).GetValueOrDefault("System Type"));
        var other = Instance(BuiltInCategory.OST_MechanicalEquipment);
        other.InstanceHasNoConnectors = true;
        Assert.Null(Read("2022", other).GetValueOrDefault("System Type"));
    }

    [Theory]
    // a face based one on the plane of a level, on that of a part
    [InlineData(Plane, Level, true, "Levels : L1")]
    [InlineData(Plane, Part, true, "Part")]
    // a work plane based one on the same planes names no host
    [InlineData(Plane, Level, false, null)]
    [InlineData(Plane, Part, false, null)]
    // a plane on no datum
    [InlineData(Plane, -1, true, null)]
    public void TheHostFollowsFromTheStoredHost(int host, int datum, bool faceBased, string? expected)
    {
        var instance = Instance(BuiltInCategory.OST_LightingFixtures);
        instance.SerializedHostId = host;
        var values = Read("2022", instance, faceBased, datum, Text(BuiltInParameter.SKETCH_PLANE_PARAM, "Level : L1"), instance);
        Assert.Equal(expected, values.GetValueOrDefault("Host"));
        // A face based instance on a level has its "Host" and no "Work Plane".
        Assert.Equal(expected == "Levels : L1" ? null : "Level : L1", values.GetValueOrDefault("Work Plane"));
    }

    [Theory]
    // only plumbing fixtures were compared on a level itself
    [InlineData(BuiltInCategory.OST_PlumbingFixtures, Level, 0, "Levels : L1")]
    [InlineData(BuiltInCategory.OST_Furniture, Level, 0, null)]
    // only lighting fixtures were compared on the plane of a level
    [InlineData(BuiltInCategory.OST_Furniture, Plane, Level, null)]
    [InlineData(BuiltInCategory.OST_Furniture, Plane, Part, "Part")]
    // the reader gives a column no host text
    [InlineData(BuiltInCategory.OST_StructuralColumns, Plane, Part, null)]
    public void TheHostDependsOnTheCategory(BuiltInCategory category, int host, int datum, string? expected)
    {
        var instance = Instance(category);
        instance.SerializedHostId = host;
        Assert.Equal(expected, Read("2022", instance, faceBased: true, datum).GetValueOrDefault("Host"));
    }

    [Theory]
    [InlineData("FamilyInstance", true, null, "Part")]
    // a family that stands alone or is in place, one without a host template, and another class of element
    [InlineData("FamilyInstance", true, false, null)]
    [InlineData("FamilyInstance", false, null, null)]
    [InlineData("FamilyInstance", null, null, null)]
    [InlineData("AreaReinforcement", true, null, null)]
    public void OnlyAFaceBasedInstanceNamesThePartOfItsPlane(string recordClass, bool? allowsHost, bool? inPlace, string? expected)
    {
        var instance = Instance(BuiltInCategory.OST_GenericModel);
        instance.NativeRootClassName = recordClass;
        instance.SerializedHostId = Plane;
        var info = new RevitFileInfo
        {
            Elements =
            [
                instance, new Element { Id = Symbol, SymbolFamilyId = Family },
                new Element { Id = Family, FamilyAllowsRawHost = allowsHost, UnhostedFamilyIsInPlace = inPlace },
                new Element { Id = Plane, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = Part },
                new Element { Id = Part, CategoryId = (int)BuiltInCategory.OST_Parts },
            ],
            Metadata = new() { RevitVersion = "2022" },
        };
        var values = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false);
        Assert.Equal(expected, values.SingleOrDefault(property => property.Name == "Host")?.Value.Text);
    }

    [Theory]
    [InlineData("2022", Part, "Part")]
    [InlineData("2022", Level, null)]
    [InlineData("2027", Part, null)]
    public void TheWorkPlaneOfAPlaneOnAPartIsThePart(string release, int datum, string? expected)
    {
        var instance = Instance(BuiltInCategory.OST_GenericModel);
        instance.AssocSketchPlaneId = Plane;
        Assert.Equal(expected, Read(release, instance, datum: datum).GetValueOrDefault("Work Plane"));
    }

    [Theory]
    [InlineData("2022", true, "609.6 mm")]
    [InlineData("2022", false, "304.8 mm")]
    [InlineData("2027", true, "304.8 mm")]
    public void TheMiddleElevationIsThatOfTheReferencedEnd(string release, bool atEnd, string expected)
    {
        var pipe = new Element
        {
            Id = Subject, NativeRootClassName = "RbsPipeCurve", MiddleElevationAtEnd = atEnd,
            Parameters = [Stored(BuiltInParameter.RBS_OFFSET_PARAM, 1.0, StorageType.Double),
                Stored(BuiltInParameter.RBS_END_OFFSET_PARAM, 2.0, StorageType.Double)],
        };
        Assert.Equal(expected, Read(release, pipe).GetValueOrDefault("Middle Elevation"));
    }

    [Theory]
    [InlineData("2022", "EN 10210-2", "EN 10210-2")]
    [InlineData("2022", null, null)]
    [InlineData("2027", "EN 10210-2", null)]
    public void ATypeListsTheStructuralCodeNameOfItsFamily(string release, string? code, string? expected)
    {
        var type = new Element { Id = Symbol, SymbolFamilyId = Family };
        var info = new RevitFileInfo
        {
            Elements = [type, new Element { Id = Family, FamilyStructuralCodeName = code }], Metadata = new() { RevitVersion = release },
        };
        var values = new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true);
        Assert.Equal(expected, values.SingleOrDefault(property => property.Name == "Code Name")?.Value.Text);
    }

    [Theory]
    [InlineData(0, 1, true, true)]
    [InlineData(5, 0, false, false)]
    [InlineData(null, null, false, false)]
    public void TheReadKeepsAnAbsentConnectorManagerAndTheReferencedEnd(int? manager, int? end, bool noConnectors, bool atEnd)
    {
        var native = new TfBlockDeserializer.NativeParams();
        if (manager is int pointer) native.Fields["1794:m_pConnectorManager"] = pointer;
        if (end is int reference) native.Fields["602:m_iEndReference"] = reference;
        var element = new Element();
        ElementBuilder.ApplyFamilyPlacement(native, element);
        Assert.Equal(noConnectors, element.InstanceHasNoConnectors);
        Assert.Equal(atEnd, element.MiddleElevationAtEnd);
    }

    private static Parameter Stored(BuiltInParameter id, object value, StorageType storage = StorageType.Integer) => new()
    {
        Id = (int)id, Value = value, StorageType = storage, FromNativeFields = true,
    };

    private static Parameter Text(BuiltInParameter id, string value) => Stored(id, value, StorageType.String);

    private static Element Instance(BuiltInCategory category) => new()
    {
        Id = Subject, TypeId = Symbol, CategoryId = (int)category, NativeHeaderCategoryId = (int)category, NativeRootClassName = "FamilyInstance",
        Parameters = [new Parameter
        {
            Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = Symbol, StorageType = StorageType.ElementId, FromNativeFields = true,
            Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = "ELEM_TYPE_PARAM", BuiltInParameter = "ELEM_TYPE_PARAM" },
        }],
    };

    private static Dictionary<string, string> Read(string release, Element subject, bool faceBased = false, int datum = -1,
        Parameter? plane = null, Element? onPlane = null)
    {
        if (onPlane != null && plane != null) onPlane.Parameters.Add(plane);
        var info = new RevitFileInfo
        {
            Elements =
            [
                subject, new Element { Id = Symbol, SymbolFamilyId = Family },
                new Element { Id = Family, FamilyAllowsRawHost = faceBased, UnhostedFamilyIsInPlace = faceBased ? null : false },
                new Element
                {
                    Id = Level, Name = "L1", NativeRootClassName = "Level", CategoryId = (int)BuiltInCategory.OST_Levels,
                    SerializedUiFamilyLabel = "Levels",
                },
                new Element { Id = Plane, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = datum },
                new Element { Id = Part, CategoryId = (int)BuiltInCategory.OST_Parts },
            ],
            Metadata = new() { RevitVersion = release },
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(subject, isType: false)
            .GroupBy(property => property.Name).ToDictionary(group => group.Key, group => group.First().Value.Text);
    }
}
