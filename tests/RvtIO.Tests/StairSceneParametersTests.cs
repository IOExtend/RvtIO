using RvtIO.BuiltIns;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Scene values of stairs, their runs and landings, electrical equipment, assembly members and sweep types.</summary>
public class StairSceneParametersTests
{
    [Theory]
    [InlineData((int)TfBlockDeserializer.StairRunStyle.Straight, 0, "Actual Run Width=1219.2 mm;Actual Tread Depth=304.8 mm;Location Line=Run: Right;Begin with Riser=Yes;End with Riser=No;Actual Number of Risers=10;Actual Number of Treads=10;Actual Riser Height=152.4 mm;Run Height=1524 mm")]
    // a sketched run has no width or tread depth and counts one riser less
    [InlineData((int)TfBlockDeserializer.StairRunStyle.Sketched, 0, "Actual Run Width=0 mm;Actual Tread Depth=0 mm;Begin with Riser=Yes;End with Riser=No;Actual Number of Risers=9;Actual Number of Treads=9;Actual Riser Height=152.4 mm;Run Height=1371.6 mm")]
    // a sketched run that ends with a riser was not compared
    [InlineData((int)TfBlockDeserializer.StairRunStyle.Sketched, 1, "Actual Run Width=0 mm;Actual Tread Depth=0 mm;Begin with Riser=Yes;End with Riser=Yes")]
    public void RunListsWhatItsRecordGives(int style, int endsWithRiser, string expected)
    {
        var numbers = new TfBlockDeserializer.StairRunNumbers(BaseRiserIndex: 0, TopRiserIndex: 10, BeginWithRiser: 1,
            EndWithRiser: endsWithRiser, BottomElevation: 0, TopElevation: 5, ActualRunWidth: 4);
        var run = new Element { Id = 1, SerializedStairRunInput = new(1, 2, (TfBlockDeserializer.StairRunStyle)style, [], numbers, LocationJustification: 2) };
        var stair = new Element { Id = 2, SerializedActualTreadDepthFeet = 1 };
        Assert.Equal(expected, Read(run, stair));
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_ElectricalEquipment, 0d, 0d, "Circuit Numbering Option=Default;Total Connected=0 VA;Total Estimated Demand=0 VA;Total Connected Current=0 A;Total Estimated Demand Current=0 A")]
    // a loaded panel can store no current, which is not its current then
    [InlineData((int)BuiltInCategory.OST_ElectricalEquipment, 5d, 0d, "Circuit Numbering Option=Default")]
    [InlineData((int)BuiltInCategory.OST_ElectricalEquipment, 0d, 5d, "Circuit Numbering Option=Default")]
    // a lighting fixture keeps the same record and Revit lists none of it
    [InlineData((int)BuiltInCategory.OST_LightingFixtures, 0d, 0d, "")]
    public void PanelListsItsOwnNumbers(int category, double load, double current, string expected)
    {
        var panel = new Element { Id = 1, CategoryId = category, SerializedElectricalPanel = new(1, load, load, current, current) };
        Assert.Equal(expected, Read(panel));
    }

    [Theory]
    [InlineData(423, 3, "Assembly Name=Wall 29")]
    // a model group is not an assembly
    [InlineData(1322, 3, "")]
    // an assembly whose type is not read has another name
    [InlineData(423, 9, "")]
    public void AssemblyMemberListsTheNameOfItsAssembly(int recordClass, int typeId, string expected)
    {
        var member = new Element { Id = 1, SerializedGroupId = 2 };
        var assembly = new Element { Id = 2, Name = "Common", NativeRecordClass = recordClass, Parameters = [Stored(BuiltInParameter.ELEM_TYPE_PARAM, typeId)] };
        Assert.Equal(expected, Read(member, assembly, new Element { Id = 3, Name = "Wall 29", NativeRootClassName = "AssemblyType" }));
    }

    [Theory]
    [InlineData(7.5, ";Relative Height=1371.6 mm")]
    [InlineData(double.NaN, "")]
    [InlineData(double.PositiveInfinity, "")]
    [InlineData(1e30, "")]
    public void LandingListsPhasesAndTypeThicknessWithoutDependingOnItsElevation(double elevation, string height)
    {
        var (bytes, positions) = StairRunInputTests.Build(rootClass: 3686);
        BitConverter.GetBytes(elevation).CopyTo(bytes, positions["-1/m_baseElevation"]);
        BitConverter.GetBytes(11).CopyTo(bytes, positions["-1/m_createdPhaseId"]);
        BitConverter.GetBytes(-1).CopyTo(bytes, positions["-1/m_demolishedPhaseId"]);
        var landing = new Element { Id = 42, Parameters = [Stored(BuiltInParameter.ELEM_TYPE_PARAM, 3)],
            SerializedStairLandingInput = TfBlockDeserializer.ExtractStairLandingInput(bytes, 0, BitConverter.ToUInt32(bytes, 8), 3686) };
        var stair = new Element
        {
            Id = 43, Parameters = [Stored(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, 4), Stored(BuiltInParameter.STAIRS_BASE_OFFSET, 1d)],
        };
        var type = new Element { Id = 3, SerializedStairLandingType = new(Monolithic: true, Thickness: 0.5, Material: -1, SameAsRun: true) };
        var level = new Element { Id = 4, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 2d)] };
        var phase = new Element { Id = 11, Name = "Construction", CategoryId = (int)BuiltInCategory.OST_Phases };
        Assert.Equal($"Phase Created=Construction;Phase Demolished=None{height};Total Thickness=152.4 mm", Read(landing, stair, type, level, phase));
    }

    [Theory]
    [InlineData(null, "1219.2 mm|152.4 mm|1524 mm|0 mm|1524 mm|76.2 mm")]
    [InlineData("m_extendBelowBase", "1219.2 mm|152.4 mm|1524 mm|0 mm|1524 mm|-")]
    [InlineData("m_actualRunWidth", "-|152.4 mm|1524 mm|0 mm|1524 mm|76.2 mm")]
    // no riser or height follows from an unset elevation, although ten risers would bring it back into the range of a length
    [InlineData("m_topElevation", "1219.2 mm|-|-|0 mm|-|76.2 mm")]
    [InlineData("m_bottomElevation", "1219.2 mm|-|-|-|-|-")]
    public void UnsetDimensionOfARunRecordIsNotListed(string? unset, string expected)
    {
        var (bytes, positions) = StairRunInputTests.Build();
        void Number(string field, double value) => BitConverter.GetBytes(value).CopyTo(bytes, positions["-1/" + field]);
        Number("m_bottomElevation", 0);
        Number("m_topElevation", 5);
        Number("m_actualRunWidth", 4);
        Number("m_extendBelowBase", 0.25);
        if (unset != null) Number(unset, 1e30);
        BitConverter.GetBytes(10).CopyTo(bytes, positions["-1/m_topRiserIndex"]);
        BitConverter.GetBytes(0).CopyTo(bytes, positions["-1/m_baseRiserIndex"]);
        bytes[positions["-1/m_beginWithRiser"]] = 1;
        var run = new Element { Id = 42, SerializedStairRunInput = TfBlockDeserializer.ExtractStairRunInput(bytes, 0, BitConverter.ToUInt32(bytes, 8), 3708) };
        var stair = new Element
        {
            Id = 43, Parameters = [Stored(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, 4), Stored(BuiltInParameter.STAIRS_BASE_OFFSET, 0d)],
        };
        var level = new Element { Id = 4, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 0d)] };
        var values = Read(run, stair, level).Split(';').Select(property => property.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
        Assert.Equal(expected, string.Join("|", new[]
        {
            "Actual Run Width", "Actual Riser Height", "Run Height", "Relative Base Height", "Relative Top Height", "Extend Below Riser Base",
        }.Select(name => values.GetValueOrDefault(name, "-"))));
    }

    [Theory]
    [InlineData(4d, true)]
    [InlineData(double.NaN, false)]
    public void RunPhasesDoNotDependOnDecodingTheDimensions(double width, bool hasWidth)
    {
        var (bytes, positions) = StairRunInputTests.Build();
        BitConverter.GetBytes(width).CopyTo(bytes, positions["-1/m_actualRunWidth"]);
        BitConverter.GetBytes(11).CopyTo(bytes, positions["-1/m_createdPhaseId"]);
        BitConverter.GetBytes(-1).CopyTo(bytes, positions["-1/m_demolishedPhaseId"]);
        var input = TfBlockDeserializer.ExtractStairRunInput(bytes, 0, BitConverter.ToUInt32(bytes, 8), 3708);
        Assert.NotNull(input);
        Assert.Equal((11, -1), (input.CreatedPhaseId, input.DemolishedPhaseId));
        var run = new Element { Id = 42, SerializedStairRunInput = input };
        string values = Read(run, new Element { Id = 11, Name = "Construction", CategoryId = (int)BuiltInCategory.OST_Phases });
        Assert.Contains("Phase Created=Construction", values);
        Assert.Contains("Phase Demolished=None", values);
        Assert.Equal(hasWidth, values.Contains("Actual Run Width=1219.2 mm", StringComparison.Ordinal));
    }

    [Fact]
    public void UnsetDimensionOfAStairOrLandingIsNotListed()
    {
        var landing = new Element { Id = 1, Parameters = [Stored(BuiltInParameter.ELEM_TYPE_PARAM, 3)], SerializedStairLandingInput = new(1, 2, 1e30, null, -1) };
        var stair = new Element
        {
            Id = 2, Parameters = [Stored(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, 4), Stored(BuiltInParameter.STAIRS_BASE_OFFSET, 1d)],
        };
        var type = new Element { Id = 3, SerializedStairLandingType = new(Monolithic: true, Thickness: 1e30, Material: -1, SameAsRun: true) };
        var level = new Element { Id = 4, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 2d)] };
        Assert.Equal("Phase Demolished=None", Read(landing, stair, type, level));

        // an unset base offset gives the stair no base
        landing.SerializedStairLandingInput = new(1, 2, 6, null, -1);
        stair.Parameters = [Stored(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, 4), Stored(BuiltInParameter.STAIRS_BASE_OFFSET, 1e30)];
        Assert.Equal("Phase Demolished=None", Read(landing, stair, type, level));

        var runType = new Element { Id = 5, SerializedStairRunType = new(true, 1e30, -1, 9, 9, -1, -1, -1, -1, -1, 1e30, 1e30) };
        Assert.DoesNotContain("mm", Read(runType, isType: true));
        Assert.DoesNotContain("mm", Read(type, isType: true));

        var run = new Element { Id = 6, SerializedStairRunInput = new(6, 7, TfBlockDeserializer.StairRunStyle.Straight, [],
            new(BottomElevation: 0, TopElevation: 5, ActualRunWidth: 1e30, BaseRiserIndex: 0, TopRiserIndex: 10)) };
        Assert.Equal("", Read(run, new Element { Id = 7, SerializedActualTreadDepthFeet = 1e30 }));
    }

    [Theory]
    [InlineData(true, "Apply Nosing Profile=Front Only;Nosing Profile=Default;Tread Profile=Default;Riser Profile=Default;Tread Material=Oak;Tread Thickness=30.48 mm;Riser Thickness=0 mm;Underside Surface=Smooth;Monolithic Material=Oak;Structural Depth=152.4 mm")]
    // a record read in part gives none of it
    [InlineData(false, "")]
    public void RunTypeListsWhatItsRecordStores(bool complete, string expected)
    {
        var native = new TfBlockDeserializer.NativeParams();
        foreach (var (field, value) in new[] { ("hasMonolithicSupport", 1), ("runMaterialId", 7), ("undersideSurfaceType", 1), ("nosingPlacement", 0),
            ("nosingProfileTypeId", -1), ("treadProfileTypeId", -1), ("riserProfileTypeId", -1), ("treadMaterialId", 7), ("riserMaterialId", -1), ("hasTread", 1), ("hasRiser", 0) })
            native.Fields["3718:m_" + field] = value;
        native.DoubleFields["3718:m_structuralDepth"] = 0.5;
        native.DoubleFields["3718:m_treadThickness"] = 0.1;
        if (complete) native.DoubleFields["3718:m_riserThickness"] = 0.2;
        var type = new Element { Id = 1 };
        var state = new ParsingState();
        state.NativeParams[1] = native;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [type] }, state, sceneOnly: true);
        type.Parameters = [];
        Assert.Equal(expected, Read(type, isType: true, new Element { Id = 7, CategoryId = (int)BuiltInCategory.OST_Materials, SerializedMaterialName = "Oak" }));
    }

    [Theory]
    [InlineData(true, 10, "Desired Stair Height=1524 mm;Actual Number of Risers=10;Actual Riser Height=152.4 mm;Actual Tread Depth=304.8 mm;Tread/Riser Start Number=1")]
    // no count and no unset length is listed
    [InlineData(true, 0, "Desired Stair Height=1524 mm;Actual Tread Depth=304.8 mm;Tread/Riser Start Number=1")]
    // a record read in part gives none of it
    [InlineData(false, 10, "")]
    public void StairListsWhatItsRecordStores(bool complete, int risers, string expected)
    {
        var native = new TfBlockDeserializer.NativeParams();
        native.Fields["3681:m_actualNumberOfRisers"] = risers;
        native.DoubleFields["3681:m_stairsHeight"] = 5;
        native.DoubleFields["3681:m_actualRiserHeight"] = risers > 0 ? 0.5 : 1e30;
        native.DoubleFields["3681:m_actualTreadDepth"] = 1;
        if (complete) native.Fields["3681:m_triserNumberBaseIndex"] = 1;
        var stair = Apply(native);
        stair.CategoryId = (int)BuiltInCategory.OST_Stairs;
        // A stair has no "Level" of its own.
        var level = Stored(BuiltInParameter.FAMILY_LEVEL_PARAM, 4);
        level.StorageType = StorageType.ElementId;
        stair.Parameters = complete ? [level] : [];
        Assert.Equal(expected, Read(stair, new Element { Id = 4, Name = "L1", CategoryId = (int)BuiltInCategory.OST_Levels }));
    }

    [Theory]
    [InlineData(0, false, "Run Type=Run;Landing Type=Landing;Cut Mark Type=Zigzag;Left Support=None;Right Support=None;Middle Support=No")]
    [InlineData(1, true, "Run Type=Run;Landing Type=Landing;Cut Mark Type=Zigzag;Left Support=Stringer (Closed);Right Support=Stringer (Closed);Left Support Type=Stringer;Right Support Type=Outer stringer;Middle Support=Yes")]
    // a style that was not seen has no text; the side still has the support it names
    [InlineData(2, false, "Run Type=Run;Landing Type=Landing;Cut Mark Type=Zigzag;Left Support Type=Stringer;Right Support Type=Outer stringer;Middle Support=No")]
    public void StairTypeListsTheComponentsItNames(int style, bool middle, string expected)
    {
        var native = new TfBlockDeserializer.NativeParams();
        foreach (var (field, value) in new[] { ("runTypeId", 2), ("landingTypeId", 3), ("cutMarkTypeId", 4), ("leftSupportStyle", style),
            ("rightSupportStyle", style), ("leftSideSupportTypeId", 5), ("rightSideSupportTypeId", 6), ("hasIntermediateSupport", middle ? 1 : 0) })
            native.Fields["3742:m_" + field] = value;
        Assert.Equal(expected, Read(Apply(native), isType: true, new Element { Id = 2, Name = "Run" }, new Element { Id = 3, Name = "Landing" },
            new Element { Id = 4, Name = "Zigzag" }, new Element { Id = 5, Name = "Stringer" }, new Element { Id = 6, Name = "Outer stringer" }));
    }

    private static Element Apply(TfBlockDeserializer.NativeParams native)
    {
        var element = new Element { Id = 1 };
        var state = new ParsingState();
        state.NativeParams[1] = native;
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state, sceneOnly: true);
        element.Parameters = [];
        return element;
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_Gutter, 7, "Profile=Round : 150;Material=Zinc")]
    [InlineData((int)BuiltInCategory.OST_EdgeSlab, -1, "Profile=Round : 150")]
    // a wall sweep names its profile and material elsewhere
    [InlineData((int)BuiltInCategory.OST_Cornices, 7, "")]
    public void SweepTypeListsItsProfileAndMaterial(int category, int material, string expected)
    {
        var type = new Element { Id = 1, CategoryId = category, SerializedSweepType = (5, material) };
        Assert.Equal(expected, Read(type, isType: true, new Element { Id = 5, ValidatedIfcTypeObjectName = "Round:150", ValidatedIfcTypeOwnName = "150" },
            new Element { Id = 7, CategoryId = (int)BuiltInCategory.OST_Materials, SerializedMaterialName = "Zinc" }));
    }

    [Theory]
    [InlineData(true, "Run type")]
    // without a run type under the element record the type link stays
    [InlineData(false, "Other")]
    public void RunWhoseTypeLinkNamesAnotherElementHasItsOwnType(bool ownIsRunType, string expected)
    {
        var run = new Element
        {
            Id = 1, UniqueId = "r", TypeId = 3, Parameters = [Stored(BuiltInParameter.ELEM_TYPE_PARAM, 2)],
            SerializedStairRunInput = new(1, 9, TfBlockDeserializer.StairRunStyle.Straight, []),
        };
        var own = new Element { Id = 3, Name = "Run type" };
        if (ownIsRunType) own.SerializedStairRunType = new(false, 0, -1, 0, 0, -1, -1, -1, -1, -1, 0, 0);
        var info = new RevitFileInfo { Elements = [run, new Element { Id = 2, Name = "Other" }, own] };
        var meshes = new MeshSet
        {
            Elements = [new ElementMesh { ElementId = 1, Meshes = [new TriangleMesh
            {
                Positions = [0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f], Normals = [0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f], Indices = [0, 1, 2],
            }] }],
        };
        var scene = RvtSceneReader.Read(RvtDocument.FromInfo(info), meshes, new RvtSceneOptions { ModelKey = "m" }).Document;
        Assert.Equal(expected, Assert.Single(scene.Elements).TypeName);
    }

    private static Parameter Stored(BuiltInParameter id, object value) => new()
    {
        Id = (int)id, Value = value, FromNativeFields = true, StorageType = value is int ? StorageType.Integer : StorageType.Double,
        Definition = new Definition { Id = (int)id, BuiltInParameter = id.ToString(), Name = id.ToString() },
    };

    private static string Read(Element element, params Element[] others) => Read(element, isType: false, others);

    private static string Read(Element element, bool isType, params Element[] others) =>
        string.Join(";", new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [element, .. others] }))
            .Read(element, isType).Where(property => !property.Name.Contains("IFC", StringComparison.OrdinalIgnoreCase))
            .Select(property => property.Name + "=" + property.Value.Text));
}
