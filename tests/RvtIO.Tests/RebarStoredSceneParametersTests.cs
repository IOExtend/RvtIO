using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values of what reinforcement bars and bar types store.</summary>
public class RebarStoredSceneParametersTests
{
    private const int Bar = 1, BarType = 2, Host = 3, Splitter = 4, Style = 5;

    [Fact]
    public void BarTypeListsItsStoredFields()
    {
        var values = Read(new Element { Id = BarType }, isType: true,
            [Number(BuiltInParameter.REBAR_BAR_DIAMETER, 10 / 304.8), Number(BuiltInParameter.REBAR_BAR_MAXIMUM_BEND_RADIUS, 1),
             Whole(BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE, StorageType.Integer, 0),
             Whole(BuiltInParameter.MATERIAL_ID_PARAM, StorageType.ElementId, -1),
             Whole(BuiltInParameter.REBAR_BAR_STYLE, StorageType.ElementId, Style)],
            new Element { Id = Style, Name = "d10", NativeRootClassName = "CategoryElem" });
        Assert.Equal("10 mm", values["Bar Diameter"]);
        Assert.Equal("304.8 mm", values["Maximum Bend Radius"]);
        Assert.Equal("Deformed", values["Deformation"]);
        Assert.Equal("<By Category>", values["Material"]);
        Assert.Equal("d10", values["Subcategory"]);
    }

    [Fact]
    public void UnknownNumbersAndReferencesAreLeftOut()
    {
        var values = Read(new Element { Id = BarType }, isType: true,
            [Whole(BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE, StorageType.Integer, 1),
             // not a category, an image or a material of the document
             Whole(BuiltInParameter.REBAR_BAR_STYLE, StorageType.ElementId, Host),
             Whole(BuiltInParameter.ALL_MODEL_IMAGE, StorageType.ElementId, Host),
             // a parameter of the file without a definition
             new StoredRebarValue(77, StorageType.String, "x")],
            new Element { Id = Host, Name = "Wall" });
        Assert.DoesNotContain(values.Keys, name => name is "Deformation" or "Subcategory" or "Image" or "77");
    }

    [Theory]
    // the bar names its host, or the splitter that names it
    [InlineData(Host, BuiltInCategory.OST_Floors, "Floor")]
    [InlineData(Splitter, BuiltInCategory.OST_Floors, "Floor")]
    // the singular of this category was not seen
    [InlineData(Host, BuiltInCategory.OST_Walls, null)]
    public void HostCategoryAndMarkFollowTheStoredHost(int named, BuiltInCategory category, string? shown)
    {
        var host = new Element
        {
            Id = Host, CategoryId = (int)category,
            Parameters = [new Parameter { Id = (int)BuiltInParameter.ALL_MODEL_MARK, Value = "D1", StorageType = StorageType.String }],
        };
        var splitter = new Element
        {
            Id = Splitter, NativeRootClassName = "RegenSplitterElem",
            Parameters = [new Parameter
            {
                Id = (int)BuiltInParameter.HOST_ID_PARAM, Value = Host, StorageType = StorageType.ElementId, FromNativeFields = true,
            }],
        };
        var values = Read(new Element { Id = Bar }, isType: false,
            [Whole(BuiltInParameter.HOST_ID_PARAM, StorageType.ElementId, named)], host, splitter);
        Assert.Equal(shown, values.GetValueOrDefault("Host Category"));
        Assert.Equal("D1", values.GetValueOrDefault("Host Mark"));
    }

    [Fact]
    public void AContainerListsTheCategoryOfItsHostAndNotItsMark()
    {
        var host = new Element
        {
            Id = Host, CategoryId = (int)BuiltInCategory.OST_Floors,
            Parameters = [new Parameter { Id = (int)BuiltInParameter.ALL_MODEL_MARK, Value = "D1", StorageType = StorageType.String }],
        };
        var values = Read(new Element { Id = Bar, NativeRootClassName = "RebarContainer" }, isType: false,
            [Whole(BuiltInParameter.HOST_ID_PARAM, StorageType.ElementId, Host)], host);
        Assert.Equal("Floor", values["Host Category"]);
        Assert.DoesNotContain("Host Mark", values.Keys);
    }

    [Fact]
    public void TheAssemblyIsNamedByTheGroupOfTheBarRecord()
    {
        const int assembly = 6, type = 7;
        var values = Read(new Element { Id = Bar }, isType: false, [Whole(BuiltInParameter.ASSEMBLY_NAME, StorageType.ElementId, assembly)],
            new Element
            {
                Id = assembly, NativeRecordClass = 423,
                Parameters = [new Parameter
                {
                    Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = type, StorageType = StorageType.Integer, FromNativeFields = true,
                    Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = nameof(BuiltInParameter.ELEM_TYPE_PARAM) },
                }],
            }, new Element { Id = type, Name = "S1", NativeRootClassName = "AssemblyType" });
        Assert.Equal("S1", values["Assembly Name"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AContainerDoesNotShowTheTypeOfABar(bool container)
    {
        var bar = new Element
        {
            Id = Bar, CategoryId = (int)BuiltInCategory.OST_Rebar, NativeRootClassName = container ? "RebarContainer" : "Rebar", TypeId = BarType,
            // the type parameter of a container can name the bar type of an item
            Parameters = [new Parameter
            {
                Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Value = BarType, StorageType = StorageType.Integer, FromNativeFields = true,
                Definition = new Definition { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, Name = nameof(BuiltInParameter.ELEM_TYPE_PARAM) },
            }],
            // a container whose items were not solved has no bars
            RebarBars = container ? null : new RebarBars(BarType, 0, null, []),
        };
        var info = new RevitFileInfo
        {
            Elements = [bar, new Element { Id = BarType, NativeRootClassName = "RebarBarType" }],
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>> { [BarType] = [Number(BuiltInParameter.REBAR_BAR_DIAMETER, 1)] },
        };
        var document = RvtDocument.FromInfo(info);
        var scene = RvtSceneReader.Read(document, RvtIO.Meshes.ElementMeshes.Extract(document, new() { IncludeReinforcementMeshes = true }),
            new RvtSceneOptions { ModelKey = "m" }).Document;
        Assert.Equal(!container, scene.PropertySets.SelectMany(set => set.Properties).Any(property => property.Name == "Bar Diameter"));
    }

    [Theory]
    [InlineData("Rebar", false)]
    // a container names its host in a field of its own class
    [InlineData("RebarContainer", false)]
    // cut inside the second row: the whole first one is not taken either
    [InlineData("Rebar", true)]
    public void BarValuesAreReadFromTheParameterStoresAndTheHostField(string owner, bool cut)
    {
        const int identifier = 1, elementId = 2, row = 3, set = 4, rebar = 5;
        static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
            new(name, type, mods, 0, null, reference, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(identifier, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(elementId, "ElementId", 0, 1, [Field("m_id", 14, 0, identifier)], []),
                new(row, "ParamValueDouble", 0, 1, [Field("m_value", 7), Field("m_paramId", 14, 0, elementId)], []),
                new(set, "ParamValueSetDouble", 0, 1, [Field("m_paramSet", 14, 0x50, row)], []),
                new(rebar, owner, 0, 1, [Field("m_pParamValueSetDouble", 14, 1), Field("m_hostId", 14, 0, elementId)], []),
            ],
        };
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((ushort)rebar);
        w.Write(1u);
        w.Write((ushort)set);
        w.Write((long)Host);
        w.Write(2u);
        w.Write(2.5);
        w.Write(900L);
        w.Write(3.5);
        w.Write(901L);
        byte[] block = stream.ToArray();
        var walker = new WideBlockWalker(schema, RebarReader.Key, WideNativeParams.StoreRowClasses);
        var walk = walker.Run(block, 0, cut ? block.Length - 4 : block.Length, rebar);

        var stored = RebarReader.StoredValuesOf(walker, walk, RebarReader.ByQueue(walk), isBarType: false);

        var host = Whole(BuiltInParameter.HOST_ID_PARAM, StorageType.ElementId, Host);
        Assert.Equal(cut ? [host] : [new StoredRebarValue(900, StorageType.Double, 2.5), new(901, StorageType.Double, 3.5), host], stored);
    }

    [Fact]
    public void AnUnsetFieldOfABarTypeKeepsTheStoredValueAndNoParameterIsListedTwice()
    {
        const int identifier = 1, elementId = 2, row = 3, set = 4, type = 5;
        static SchemaField Field(string name, byte type, byte mods = 0, int? reference = null) =>
            new(name, type, mods, 0, null, reference, null, null);
        var schema = new SchemaDocument
        {
            Classes =
            [
                new(identifier, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(elementId, "ElementId", 0, 1, [Field("m_id", 14, 0, identifier)], []),
                new(row, "ParamValueDouble", 0, 1, [Field("m_value", 7), Field("m_paramId", 14, 0, elementId)], []),
                new(set, "ParamValueSetDouble", 0, 1, [Field("m_paramSet", 14, 0x50, row)], []),
                new(type, "RebarBarType", 0, 1, [Field("m_pParamValueSetDouble", 14, 1)], []),
            ],
        };
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((ushort)type);
        w.Write(1u);
        w.Write((ushort)set);
        w.Write(2u);
        w.Write(2.5);
        w.Write((long)BuiltInParameter.REBAR_STANDARD_BEND_DIAMETER);
        w.Write(3.5);
        w.Write((long)BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE);
        byte[] block = stream.ToArray();
        var walker = new WideBlockWalker(schema, RebarReader.Key, WideNativeParams.StoreRowClasses);
        var walk = walker.Run(block, 0, block.Length, type);
        var byQueue = RebarReader.ByQueue(walk);
        byQueue[-1] =
        [
            new("RebarBarType.m_standardBendDiam", WideBlockWalker.CaptureKind.Real, 0, 1e30, null, true, -1, "RebarBarType", "m_standardBendDiam"),
            new("RebarBarType.m_deformationType", WideBlockWalker.CaptureKind.Integer, 0, 0, null, true, -1, "RebarBarType", "m_deformationType"),
        ];

        var stored = RebarReader.StoredValuesOf(walker, walk, byQueue, isBarType: true);

        Assert.Equal([Number(BuiltInParameter.REBAR_STANDARD_BEND_DIAMETER, 2.5),
            Whole(BuiltInParameter.REBAR_BAR_DEFORMATION_TYPE, StorageType.Integer, 0)], stored);
    }

    private static StoredRebarValue Number(BuiltInParameter id, double value) => new((int)id, StorageType.Double, value);

    private static StoredRebarValue Whole(BuiltInParameter id, StorageType type, int value) => new((int)id, type, value);

    private static Dictionary<string, string> Read(Element element, bool isType, StoredRebarValue[] stored, params Element[] others)
    {
        var info = new RevitFileInfo
        {
            Elements = [element, .. others],
            RebarStoredValues = new Dictionary<uint, IReadOnlyList<StoredRebarValue>> { [(uint)element.Id] = stored },
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(element, isType)
            .ToDictionary(property => property.Name, property => property.Value.Text);
    }
}
