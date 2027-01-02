using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;
using Capture = RvtIO.Parsing.WideBlockWalker.Capture;
using Kind = RvtIO.Parsing.WideBlockWalker.CaptureKind;

namespace RvtIO.Tests;

/// <summary>Scene values that follow from fields of whole element records: rebar cover, the electrical connector of a family,
/// the materials of a toposurface and a slab edge type, and the stored types of soffits and railings.</summary>
public class StoredLinkSceneParametersTests
{
    private const int Instance = 1, Type = 2, Family = 3, Cover = 4, Material = 5, Voltage = 100;
    private const int Poles = (int)BuiltInParameter.RBS_ELEC_NUMBER_OF_POLES, Volts = (int)BuiltInParameter.RBS_ELEC_VOLTAGE,
        Load = (int)BuiltInParameter.RBS_ELEC_APPARENT_LOAD_PHASE1;
    // one volt and one volt-ampere in internal units
    private const double Unit = 1 / (0.3048 * 0.3048);

    [Fact]
    public void CoversAreThoseThatAllFacesOfAnActiveCellAgreeOn()
    {
        List<Capture> Cell(long active) =>
        [
            Whole("HostFaceInfo.m_paramId", -1013437), Whole("HostFaceInfo.m_setting", 7),
            Whole("HostFaceInfo.m_paramId", -1013437), Whole("HostFaceInfo.m_setting", 7),
            Whole("HostFaceInfo.m_paramId", -1013435), Whole("HostFaceInfo.m_setting", 7),
            Whole("HostFaceInfo.m_paramId", -1013435), Whole("HostFaceInfo.m_setting", 8),
            Whole("HostFaceInfo.m_paramId", -1013436), Whole("HostFaceInfo.m_setting", -1),
            Whole("CoverSettingsCell.m_active", active),
        ];
        Assert.Equal([(-1013437, 7), (-1013436, -1), (-1013435, -1)], RebarReader.HostCovers(Cell(1)));
        Assert.Empty(RebarReader.HostCovers(Cell(0)));
        Assert.Empty(RebarReader.HostCovers([]));
    }

    [Fact]
    public void AConnectorGivesItsBindingsElseItsOwnValues()
    {
        List<Capture> captures =
        [
            Whole("ConnectorDataCell.m_domain", 2, 1),
            Whole("std::pair< ElementId, ElementId >.first", Volts, 1), Whole("std::pair< ElementId, ElementId >.second", Voltage, 1),
            // the list the cell queues, and one of the family with other values
            .. Named(Poles, 0, 1, queue: 2), .. Named(Volts, 5, 0, queue: 2), .. Named(Load, 64, 0, queue: 2), .. Named(Poles, 0, 3, queue: 3),
        ];
        Assert.Equal(
            [new(Poles, StorageType.Integer, 1), new(Volts, StorageType.ElementId, Voltage), new(Load, StorageType.Double, 64.0)],
            RebarReader.ElectricalConnector(captures, queue => queue == 2 ? 1 : 0));
        Assert.DoesNotContain(RebarReader.ElectricalConnector([captures[0], .. Named(Load, 1e30, 0, queue: 2)], queue => 1), value => value.ParameterId == Load);
        captures.Add(Whole("ConnectorDataCell.m_domain", 2, 4));
        Assert.Empty(RebarReader.ElectricalConnector(captures, queue => 1));
        Assert.Empty(RebarReader.ElectricalConnector([Whole("ConnectorDataCell.m_domain", 1, 1)], queue => 1));
    }

    [Theory]
    [InlineData("2022", 277, 1, 64, "277 V/1-64 VA")]
    [InlineData("2027", 230, 1, 0, "230 V/1-0 VA")]
    // releases, poles and fractions that were not compared; a connector without a voltage
    [InlineData("2024", 277, 1, 64, null)]
    [InlineData("2022", 277, 3, 64, null)]
    [InlineData("2022", 277.5, 1, 64, null)]
    [InlineData("2022", 277, 1, 64.5, null)]
    [InlineData("2022", 0, 1, 0, null)]
    public void ElectricalDataIsWrittenFromTheConnector(string release, double volts, int poles, double load, string? shown)
    {
        var type = new Element { Id = Type, SymbolFamilyId = Family, Parameters = [Held(Voltage, volts * Unit)] };
        var rows = Read(release, Fixture(), false,
            new() { [Family] = [new(Poles, StorageType.Integer, poles), new(Volts, StorageType.ElementId, Voltage), new(Load, StorageType.Double, load * Unit)] },
            type, new Element { Id = Family });
        Assert.Equal(shown, rows.GetValueOrDefault("Electrical Data"));
    }

    [Fact]
    public void ElectricalDataNeedsEveryValueAndALightingFixture()
    {
        var type = new Element { Id = Type, SymbolFamilyId = Family };
        StoredRebarValue[] unheld = [new(Poles, StorageType.Integer, 1), new(Volts, StorageType.ElementId, Voltage), new(Load, StorageType.Double, Unit)];
        Assert.Empty(Read("2022", Fixture(), false, new() { [Family] = unheld }, type, new Element { Id = Family }));
        var other = Fixture();
        other.CategoryId = (int)BuiltInCategory.OST_ElectricalEquipment;
        StoredRebarValue[] own = [new(Poles, StorageType.Integer, 1), new(Volts, StorageType.Double, Unit), new(Load, StorageType.Double, Unit)];
        Assert.Empty(Read("2022", other, false, new() { [Family] = own }, type, new Element { Id = Family }));
    }

    [Fact]
    public void TheCoverOfTheWholeRecordIsListed()
    {
        var wall = new Element { Id = Instance, NativeRootClassName = "Floor", RebarCovers = [(-1013437, 99)] };
        var rows = Read("2022", wall, false, new() { [Instance] = [new(-1013437, StorageType.ElementId, Cover)] },
            new Element { Id = Cover, Name = "C1", RebarCoverDistance = 25 / 304.8 });
        Assert.Equal("C1 <25 mm>", Assert.Single(rows).Value);
        // faces that do not agree: the cover of the shorter walk is none either
        Assert.Empty(Read("2022", wall, false, new() { [Instance] = [new(-1013437, StorageType.ElementId, -1)] },
            new Element { Id = 99, Name = "C2", RebarCoverDistance = 25 / 304.8 }));
    }

    [Theory]
    [InlineData("2027", -1, true)]
    [InlineData("2022", -1, false)]
    [InlineData("2027", Material, false)]
    public void AToposurfaceSaysThatItsMaterialIsByCategory(string release, int material, bool listed)
    {
        var surface = new Element
        {
            Id = Instance, NativeRootClassName = "SiteSurface", CategoryId = (int)BuiltInCategory.OST_Topography,
            Parameters = [Held((int)BuiltInParameter.MATERIAL_ID_PARAM, material, StorageType.ElementId)],
        };
        Assert.Equal(listed, Read(release, surface, false, []).Values.Contains("<By Category>"));
    }

    [Theory]
    [InlineData("2027", 0, "Concrete")]
    [InlineData("2022", 0, null)]
    public void ASlabEdgeTypeTakesTheMaterialOfItsRecord(string release, int read, string? shown)
    {
        var type = new Element { Id = Type, CategoryId = (int)BuiltInCategory.OST_EdgeSlab, SerializedSweepType = (-1, read) };
        var rows = Read(release, type, true,
            new() { [Type] = [new((int)BuiltInParameter.SLAB_EDGE_MATERIAL_PARAM, StorageType.ElementId, Material)] },
            new Element { Id = Material, CategoryId = (int)BuiltInCategory.OST_Materials, SerializedMaterialName = "Concrete" });
        Assert.Equal(shown, rows.GetValueOrDefault("Material"));
    }

    [Fact]
    public void SoffitsAndRailingsTakeTheTypeTheyStore()
    {
        var soffit = new Element { Id = 10, NativeRootClassName = "RoofSoffit", TypeId = 11 };
        var railing = new Element { Id = 12, NativeRootClassName = "BaseRailing" };
        var info = new RevitFileInfo
        {
            Metadata = new() { RevitVersion = "2022" },
            Elements = [soffit, railing, new Element { Id = 11, NativeRootClassName = "RoofSoffitType" },
                new Element { Id = 13, NativeRootClassName = "StairsRailingAttr" }],
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>>
            {
                [12] = [new((int)BuiltInParameter.ELEM_TYPE_PARAM, StorageType.ElementId, 13)],
            },
        };
        var document = RvtDocument.FromInfo(info);
        Assert.Equal(11, RvtSceneReader.TypeOf(document, soffit)?.Id);
        Assert.Equal(13, RvtSceneReader.TypeOf(document, railing)?.Id);
        // a link to an element of another class is not a type
        soffit.TypeId = 13;
        Assert.Null(RvtSceneReader.TypeOf(document, soffit));
    }

    private static Element Fixture() => new()
    {
        Id = Instance, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_LightingFixtures,
        Parameters = [Held((int)BuiltInParameter.ELEM_TYPE_PARAM, Type, StorageType.Integer, nameof(BuiltInParameter.ELEM_TYPE_PARAM))],
    };

    private static Parameter Held(int id, object value, StorageType type = StorageType.Double, string name = "p") => new()
    {
        Id = id, Value = value, StorageType = type, FromNativeFields = true, Definition = new Definition { Id = id, Name = name },
    };

    private static Dictionary<string, string> Read(string release, Element element, bool isType,
        Dictionary<uint, IReadOnlyList<StoredRebarValue>> stored, params Element[] others)
    {
        var info = new RevitFileInfo
        {
            Elements = [element, .. others], Metadata = new() { RevitVersion = release }, RebarStoredValues = stored,
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(element, isType)
            .Where(row => row.Name is "Electrical Data" or "Material" or "Rebar Cover - Other Faces")
            .ToDictionary(row => row.Name, row => row.Value.Text);
    }

    private static Capture Whole(string key, long value, int queue = 0) => new(key, Kind.Integer, value, 0, null, false, queue, "", "");

    private static Capture[] Named(int id, double value, int integer, int queue) =>
    [
        new("NamedParam.m_value", Kind.Real, 0, value, null, false, queue, "", ""),
        Whole("NamedParam.m_paramId", id, queue), Whole("NamedParam.m_int", integer, queue),
    ];
}
