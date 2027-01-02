using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Internal;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The captions and texts of the parameters of a scene.</summary>
public class SceneParametersTests
{
    private const int Level = 311, Oak = 312, Phase = 313, Other = 314, Profile = 315, Higher = 330;

    private static Parameter Stored(BuiltInParameter id, object value) => new()
    {
        Id = (int)id, Value = value, FromNativeFields = true,
        StorageType = value switch { double => StorageType.Double, string => StorageType.String, _ => StorageType.Integer },
        Definition = new Definition { Id = (int)id, BuiltInParameter = id.ToString(), Name = id.ToString() },
    };

    private static Parameter Reference(BuiltInParameter id, int value)
    {
        var parameter = Stored(id, value);
        parameter.StorageType = StorageType.ElementId;
        parameter.HasNoRevitValue = value < 0;
        return parameter;
    }

    // Revit lists a sill height and an offset from the host only for the families that have them.
    private static void AddFamilyWithSillAndOffset(RevitFileInfo info, Element instance)
    {
        instance.Parameters.Add(Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3));
        info.Elements.Add(new Element { Id = 3, SymbolFamilyId = 4 });
        info.Elements.Add(new Element { Id = 4, FamilyInstancesHaveSill = true, FamilyInstancesHaveHostOffset = true });
    }

    private static List<(string Name, string Text)> Read(Element element, bool isType = false, UserParameterCatalog? definitions = null)
    {
        var info = new RevitFileInfo
        {
            Elements =
            [
                element,
                new Element { Id = Level, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels },
                new Element { Id = Oak, Name = "Wood appearance", SerializedMaterialName = "Oak", CategoryId = (int)BuiltInCategory.OST_Materials },
                new Element { Id = Phase, Name = "New Construction", CategoryId = (int)BuiltInCategory.OST_Phases },
                new Element { Id = Other, Name = "Some view" },
                new Element { Id = Profile, Name = "1:2 cap", ValidatedIfcTypeObjectName = "Cap Profile:1:2 cap", ValidatedIfcTypeOwnName = "1:2 cap" },
            ],
            UserParameters = definitions,
        };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(element, isType).Select(property => (property.Name, property.Value.Text)).ToList();
    }

    private static Element Material(int id, string name, params int[] assets) => new()
    {
        Id = id, SerializedMaterialName = name, CategoryId = (int)BuiltInCategory.OST_Materials, References = [.. assets],
    };

    private static Element ThermalAsset(int id) => new()
    {
        Id = id, CategoryId = -2000924,
        Parameters =
        [
            Stored(BuiltInParameter.THERMAL_MATERIAL_PARAM_EMISSIVITY, 0.9),
            Stored(BuiltInParameter.PHY_MATERIAL_PARAM_THERMAL_CONDUCTIVITY, 0.034 / 0.3048),
            Stored(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_DENSITY, 200 * 0.3048 * 0.3048 * 0.3048),
            Stored(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_SPECIFIC_HEAT, 710 / (0.3048 * 0.3048)),
        ],
    };

    private static List<(string Name, string Text)> ReadType(string recordClass, HostTypeFields fields, params Element[] others)
        => ReadTypeWithWidth(recordClass, fields, null, others);

    private static List<(string Name, string Text)> ReadTypeWithWidth(string recordClass, HostTypeFields fields, double? validatedWidth, params Element[] others)
    {
        var type = new Element
        {
            Id = 1, NativeRootClassName = recordClass, SerializedHostTypeFields = fields,
            ValidatedBasicWallTypeWidthFeet = recordClass == "BasicWallType" ? validatedWidth : null,
            SceneCeilingTypeThicknessFeet = recordClass == "CompoundCeilingType" ? validatedWidth : null,
            // the reader's estimate, which the stored structure replaces
            Parameters = [new Parameter { Id = (int)BuiltInParameter.ANALYTICAL_ROUGHNESS, Value = 3, IsApproximate = true, StorageType = StorageType.Integer }],
        };
        var info = new RevitFileInfo { Elements = [type, .. others], Metadata = new() { RevitVersion = "2022" }, MaterialAssetsComplete = true };
        info.FillPatterns = new Dictionary<int, (string, IReadOnlyList<TfBlockDeserializer.PatternGrid>)> { [12] = ("Solid", []) };
        return new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true).Select(property => (property.Name, property.Value.Text)).ToList();
    }

    [Fact]
    public void WallTypeShowsItsStructureAndTheThermalValuesOfItsLayers()
    {
        var fields = new HostTypeFields(12, 33023, 1, 3, 0) { Absorptance = 0.1, Roughness = 1, Layers = [(0.1 / 0.3048, 20)] };
        Assert.Equal(
        [
            ("Width", "100 mm"), ("Coarse Scale Fill Color", "33023"), ("Coarse Scale Fill Pattern", "<Solid fill>"),
            ("Wrapping at Ends", "Exterior"), ("Wrapping at Inserts", "Both"), ("Structural Material", "Wool"),
            ("Absorptance", "0.1"), ("Roughness", "1"), ("Thermal Resistance (R)", "2.94118 (m\u00B2\u00B7K)/W"),
            ("Heat Transfer Coefficient (U)", "0.34 W/(m\u00B2\u00B7K)"), ("Thermal Mass", "14.2 kJ/(m\u00B2\u00B7K)"),
        ], ReadTypeWithWidth("BasicWallType", fields, 0.1 / 0.3048, Material(20, "Wool", 30), ThermalAsset(30)));
    }

    [Fact]
    public void WallWidthIsTheValidatedWidthAndIsLeftOutWhenNotVerified()
    {
        // a vertically compound wall: its layers add up to twice the width its record decodes
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(0.375, 20), (0.375, 20)] };
        Assert.Equal([("Width", "114.3 mm")], ReadTypeWithWidth("BasicWallType", fields, 0.375, Material(20, "Wool")).Where(p => p.Name == "Width"));
        Assert.DoesNotContain("Width", ReadTypeWithWidth("BasicWallType", fields, null, Material(20, "Wool")).Select(p => p.Name));
    }

    [Fact]
    public void ThermalValuesAreZeroWithoutAssetsAndAbsentWhereTheyCannotBeTold()
    {
        // unseen wrapping numbers have no text, and a ceiling shows no structural material
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(0.5, 20)] };
        var none = ReadTypeWithWidth("CompoundCeilingType", fields, 0.5, Material(20, "Wool"));
        Assert.Equal(["Thickness", "Coarse Scale Fill Color", "Thermal Resistance (R)", "Heat Transfer Coefficient (U)", "Thermal Mass"], none.Select(p => p.Name));
        Assert.Equal("0 W/(m\u00B2\u00B7K)", none[3].Text);
        var two = ReadTypeWithWidth("CompoundCeilingType", fields, 0.5, Material(20, "Wool", 30, 31), ThermalAsset(30), ThermalAsset(31));
        Assert.Equal(["Thickness", "Coarse Scale Fill Color"], two.Select(p => p.Name));
    }

    [Theory]
    [InlineData("2027", false)]
    [InlineData("2022", false)] // the saving year does not say which layout was read
    [InlineData("2025", true)]  // a later release saved the Revit 2022 layout
    public void ThermalValuesFollowTheLayoutThatWasReadNotTheSavingYear(string savedRelease, bool assetsComplete)
    {
        // other layouts do not give the assets of their materials: a material without references proves no asset is absent
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(0.5, 20)] };
        var type = new Element
        {
            Id = 1, NativeRootClassName = "CompoundCeilingType", SerializedHostTypeFields = fields, SceneCeilingTypeThicknessFeet = 0.5,
        };
        var info = new RevitFileInfo
        {
            Elements = [type, Material(20, "Wool")], Metadata = new() { RevitVersion = savedRelease }, MaterialAssetsComplete = assetsComplete,
        };
        var names = new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true).Select(p => p.Name).ToList();
        Assert.Contains("Thickness", names);
        Assert.Equal(assetsComplete, names.Contains("Thermal Resistance (R)"));
        Assert.Equal(assetsComplete, names.Contains("Heat Transfer Coefficient (U)"));
        Assert.Equal(assetsComplete, names.Contains("Thermal Mass"));
    }

    [Fact]
    public void ThermalValuesAreAbsentWhenAnAssetIsNotReadOrHoldsTheUnsetSentinel()
    {
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(0.328, 20)] };
        // the thermal asset of the material is not in the read: nothing is known, so no zero is shown
        var unread = ReadType("BasicWallType", fields, Material(20, "Wool", 30, 31), ThermalAsset(30));
        Assert.DoesNotContain("Thermal Resistance (R)", unread.Select(p => p.Name));
        // an unset conductivity gives no resistance; an unset specific heat gives no mass, and the resistance stays
        var conductivity = ThermalAsset(30);
        conductivity.Parameters[1] = Stored(BuiltInParameter.PHY_MATERIAL_PARAM_THERMAL_CONDUCTIVITY, 1e30);
        Assert.DoesNotContain("Thermal Resistance (R)", ReadType("BasicWallType", fields, Material(20, "Wool", 30), conductivity).Select(p => p.Name));
        var heat = ThermalAsset(30);
        heat.Parameters[3] = Stored(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_SPECIFIC_HEAT, 1e30);
        var listed = ReadType("BasicWallType", fields, Material(20, "Wool", 30), heat).Select(p => p.Name);
        Assert.Contains("Thermal Resistance (R)", listed);
        Assert.DoesNotContain("Thermal Mass", listed);
    }

    // a property set without an emissivity is another kind of asset only where the file says it is structural
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)] // the thermal asset, its values unread
    [InlineData(null, false)]
    public void APropertySetWithoutItsValuesIsNotTakenForNoThermalAsset(int? kind, bool none)
    {
        var fields = new HostTypeFields(-1, 0, 2, 1, -1) { Layers = [(0.5, 20)] };
        var asset = ThermalAsset(30);
        asset.PropertySetType = kind;
        asset.Parameters.RemoveAt(0); // the emissivity row
        var names = ReadType("CompoundCeilingType", fields, Material(20, "Wool", 30), asset).Select(p => p.Name).ToList();
        Assert.Equal(none, names.Contains("Thermal Resistance (R)"));
        Assert.Equal(none, names.Contains("Heat Transfer Coefficient (U)"));
        Assert.Equal(none, names.Contains("Thermal Mass"));
        // a structural asset beside the thermal one leaves the values of the thermal one
        var structural = new Element { Id = 31, CategoryId = -2000924, PropertySetType = 1 };
        var both = ReadType("CompoundCeilingType", fields, Material(20, "Wool", 30, 31), ThermalAsset(30), structural);
        Assert.Contains(("Thermal Mass", "21.6408 kJ/(m\u00B2\u00B7K)"), both);
    }

    [Fact]
    public void TypeOfAFamilyShowsTheOmniClassCodeOfTheFamily()
    {
        var type = new Element { Id = 1, SymbolFamilyId = 2 };
        var info = new RevitFileInfo { Elements = [type, new Element { Id = 2, FamilyOmniClassCode = "23.30.10.00" }], Metadata = new() { RevitVersion = "2022" } };
        var property = Assert.Single(new SceneParameters(RvtDocument.FromInfo(info)).Read(type, isType: true));
        Assert.Equal(("OmniClass Number", "23.30.10.00"), (property.Name, property.Value.Text));
    }

    [Fact]
    public void AWallThatFillsAnOpeningListsNoAttachment()
    {
        var wall = new Element { Id = 1, Parameters = [Stored(BuiltInParameter.WALL_BOTTOM_IS_ATTACHED, 0), Stored(BuiltInParameter.WALL_TOP_IS_ATTACHED, 0)] };
        Assert.Equal(2, Read(wall).Count);
        wall.FillsRemovedOpening = true;
        Assert.Empty(Read(wall));
        wall.FillsRemovedOpening = false;
        // a wall in a cell of a curtain wall has the category of a panel in its header only
        wall.CategoryId = (int)BuiltInCategory.OST_Walls;
        wall.NativeHeaderCategoryId = (int)BuiltInCategory.OST_CurtainWallPanels;
        Assert.Empty(Read(wall));
        // a member of a stacked wall belongs to a wall too, but keeps its attachments
        wall.NativeHeaderCategoryId = (int)BuiltInCategory.OST_Walls;
        wall.SerializedCurtainHostId = 5;
        Assert.Equal(2, Read(wall).Count);
    }

    [Theory]
    [InlineData("2022", 1, true, "Yes")]
    [InlineData("2022", 1, false, "No")]
    [InlineData("2022", 0, true, "No")] // not structural, whatever its switch
    public void AFloorHasAnAnalyticalModelOnlyWhenStructuralAndSwitchedOn(string release, int structural, bool on, string text)
    {
        var floor = new Element
        {
            Id = 1, FloorAnalyticalModel = on, NativeRecordClass = 1913,
            Parameters = [Stored(BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, 0), Stored(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL, structural)],
        };
        var info = new RevitFileInfo { Elements = [floor], Metadata = new() { RevitVersion = release } };
        var properties = new SceneParameters(RvtDocument.FromInfo(info)).Read(floor, false);
        Assert.Equal(text, properties.Single(property => property.Name == "Enable Analytical Model").Value.Text);
    }

    [Fact]
    public void ARebarCoverIsTheNameAndTheDistanceOfItsType()
    {
        var floor = new Element { Id = 1, RebarCovers = [((int)BuiltInParameter.CLEAR_COVER_TOP, 7), ((int)BuiltInParameter.CLEAR_COVER_BOTTOM, 8)] };
        var cover = new Element { Id = 7, Name = "Cover 1", RebarCoverDistance = 25 / 304.8 };
        var info = new RevitFileInfo { Elements = [floor, cover] };
        var properties = new SceneParameters(RvtDocument.FromInfo(info)).Read(floor, false);
        // the second type is not in the file: no value
        Assert.Equal("Cover 1 <25 mm>", Assert.Single(properties).Value.Text);
    }

    [Fact]
    public void FacesThatNameDifferentCoverTypesLeaveNone()
    {
        var fields = new TfBlockDeserializer.NativeParams();
        TfBlockDeserializer.KeepRebarCover(fields, -1013437, 7);
        TfBlockDeserializer.KeepRebarCover(fields, -1013437, 7);
        TfBlockDeserializer.KeepRebarCover(fields, -1013435, 7);
        TfBlockDeserializer.KeepRebarCover(fields, -1013435, 8);
        Assert.Equal(7, fields.Fields[TfBlockDeserializer.RebarCoverKey + "-1013437"]);
        Assert.Equal(-1, fields.Fields[TfBlockDeserializer.RebarCoverKey + "-1013435"]);
    }

    [Fact]
    public void StoredBuiltInValuesHaveTheCaptionTheUnitAndTheChoiceRevitShows()
    {
        var element = new Element
        {
            Id = 1,
            Parameters =
            [
                Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.25),
                Stored(BuiltInParameter.HOST_AREA_COMPUTED, 100.0),
                Stored(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL, 1),
                // renamed after Revit 2022
                Stored(BuiltInParameter.INSTANCE_LENGTH_PARAM, 10.0),
                Stored(BuiltInParameter.WALL_KEY_REF_PARAM, 2),
                // a number of a choice whose text is not known
                Stored(BuiltInParameter.FUNCTION_PARAM, 77),
            ],
        };
        Assert.Equal([("Base Offset", "381 mm"), ("Area", "9.2903 m\u00B2"), ("Structural", "Yes"), ("System Length", "3048 mm"), ("Location Line", "Finish Face: Exterior")], Read(element));
    }

    [Fact]
    public void CategoryOfTheElementHeaderComesBeforeTheOneOfTheRecord()
    {
        var slab = new Element { CategoryId = (int)BuiltInCategory.OST_Floors, NativeHeaderCategoryId = (int)BuiltInCategory.OST_StructuralFoundation };
        Assert.Equal("Structural Foundations", RvtSceneReader.CategoryName(slab));
        // a header that names no built-in category leaves the one of the reader
        slab.NativeHeaderCategoryId = -1;
        Assert.Equal("Floors", RvtSceneReader.CategoryName(slab));
    }

    [Fact]
    public void BothGridsOfACurtainWallAreWrittenThoughTheyShareCaptionsAndValues()
    {
        var element = new Element
        {
            Id = 1,
            Parameters =
            [
                Stored(BuiltInParameter.SPACING_NUM_DIVISIONS_VERT, 4),
                Stored(BuiltInParameter.SPACING_NUM_DIVISIONS_HORIZ, 4),
                Stored(BuiltInParameter.SPACING_LAYOUT_VERT, 0),
                Stored(BuiltInParameter.SPACING_LAYOUT_HORIZ, 3),
                Stored(BuiltInParameter.SPACING_JUSTIFICATION_VERT, 4),
                Stored(BuiltInParameter.SPACING_JUSTIFICATION_HORIZ, 1),
            ],
        };
        Assert.Equal([("Number", "4"), ("Number", "4"), ("Layout", "None"), ("Layout", "Maximum Spacing"),
            ("Justification", "Beginning"), ("Justification", "Beginning")], Read(element));
    }

    [Fact]
    public void DefaultOfTheReaderIsLeftOut()
    {
        var offset = Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.25);
        offset.FromNativeFields = false;
        Assert.Empty(Read(new Element { Id = 1, Parameters = [offset] }));
    }

    [Fact]
    public void DefaultOfAWallTypeIsLeftOutThoughTheParameterIsOneTheFileCanStore()
    {
        // The reader adds a zero to every element of the category that has none.
        var extension = Stored(BuiltInParameter.WALL_TOP_EXTENSION_DIST_PARAM, 0.0);
        extension.FromNativeFields = false;
        Assert.Empty(Read(new Element { Id = 1, NativeRootClassName = "BasicWallType", Parameters = [extension] }, isType: true));
        Assert.Empty(Read(new Element { Id = 1, NativeRootClassName = "SWall", Parameters = [extension] }));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, true)]
    public void WallIsNotAttachedOnlyWhereTheRecordOfTheAttachmentWasRead(bool? joined, bool listed)
    {
        var attached = Stored(BuiltInParameter.WALL_TOP_IS_ATTACHED, 0);
        attached.FromNativeFields = false;
        var wall = new Element { Id = 1, NativeRootClassName = "SWall", SerializedWallJoinedToTop = joined, Parameters = [attached] };
        Assert.Equal(listed ? [("Top is Attached", "No")] : [], Read(wall));
        Assert.Empty(Read(wall, isType: true));
    }

    [Fact]
    public void DerivedVolumeOfAFamilyInstanceIsLeftOutAndALengthOfAWallIsNot()
    {
        static Parameter Derived(BuiltInParameter id, double value)
        {
            var parameter = Stored(id, value);
            parameter.FromNativeFields = false;
            return parameter;
        }
        Assert.DoesNotContain(Read(new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels,
            Parameters = [Derived(BuiltInParameter.HOST_AREA_COMPUTED, 10), Derived(BuiltInParameter.HOST_VOLUME_COMPUTED, 10)],
        }), property => property.Name is "Area" or "Volume");
        Assert.Equal([("Length", "3048 mm")], Read(new Element
        {
            Id = 1, NativeRootClassName = "SWall", Parameters = [Derived(BuiltInParameter.CURVE_ELEM_LENGTH, 10)],
        }));
        // two values of one parameter: which one Revit shows is not known
        Assert.Empty(Read(new Element
        {
            Id = 1, NativeRootClassName = "SWall", Parameters = [Derived(BuiltInParameter.CURVE_ELEM_LENGTH, 10), Derived(BuiltInParameter.CURVE_ELEM_LENGTH, 11)],
        }));
    }

    [Theory]
    [InlineData(-1.4210854715202004e-14, "0 mm")]
    [InlineData(-0.0, "0 mm")]
    [InlineData(3937.0078740157483, "1200000 mm")]
    [InlineData(0.5833333333333334, "177.8 mm")]
    [InlineData(-1.25, "-381 mm")]
    public void LengthHasNoResidueNoNegativeZeroAndNoExponent(double feet, string expected) =>
        Assert.Equal([("Base Offset", expected)], Read(new Element { Id = 1, Parameters = [Stored(BuiltInParameter.WALL_BASE_OFFSET, feet)] }));

    [Fact]
    public void ReferenceIsTheNameOfTheLevelMaterialOrPhase()
    {
        var element = new Element
        {
            Id = 1,
            Parameters =
            [
                Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, Level),
                Reference(BuiltInParameter.WALL_HEIGHT_TYPE, Level),
                // the name of the material, not of its appearance
                Reference(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, Oak),
                Reference(BuiltInParameter.PHASE_CREATED, Phase),
                Reference(BuiltInParameter.PHASE_DEMOLISHED, -1),
                // how Revit names it is not known
                Reference(BuiltInParameter.VIEW_TEMPLATE, Other),
            ],
        };
        Assert.Equal([("Base Constraint", "Level 1"), ("Top Constraint", "Up to level: Level 1"), ("Structural Material", "Oak"),
            ("Phase Created", "New Construction"), ("Phase Demolished", "None")], Read(element));
    }

    [Theory]
    [InlineData(-3, -3, "System Mullion Profile: Rectangular", "Perpendicular to Face")]
    [InlineData(Profile, -3, "Cap Profile : 1:2 cap", "Perpendicular to Face")]
    // no profile of its own, and a position whose text is not known
    [InlineData(-1, -2, "Default", null)]
    // a corner mullion has neither
    [InlineData(-1, null, null, null)]
    // an element without the names of a family type
    [InlineData(Other, -2, null, null)]
    public void MullionTypeHasTheProfileAndThePositionRevitShows(int profile, int? position, string? profileText, string? positionText)
    {
        var profileParameter = Reference(BuiltInParameter.MULLION_PROFILE, profile);
        profileParameter.HasNoRevitValue = profile == -1;
        var type = new Element { Id = 1, Parameters = [profileParameter, Reference(BuiltInParameter.MATERIAL_ID_PARAM, Oak)] };
        if (position is int value)
        {
            var positionParameter = Reference(BuiltInParameter.MULLION_POSITION, value);
            positionParameter.HasNoRevitValue = false;
            type.Parameters.Add(positionParameter);
        }
        var read = Read(type, isType: true);
        Assert.Equal(profileText, read.SingleOrDefault(p => p.Name == "Profile").Text);
        Assert.Equal(positionText, read.SingleOrDefault(p => p.Name == "Position").Text);
        Assert.Contains(("Material", "Oak"), read);
    }

    [Fact]
    public void WallWithoutATopLevelIsUnconnectedAndAnElementWithoutAPhaseIsNotDemolished()
    {
        var element = new Element { Id = 1, Parameters = [Reference(BuiltInParameter.WALL_HEIGHT_TYPE, -1), Reference(BuiltInParameter.PHASE_DEMOLISHED, -1)] };
        Assert.Equal([("Top Constraint", "Unconnected")], Read(element));
        Assert.Empty(Read(element, isType: true));
    }

    [Theory]
    [InlineData(-1, true, "None")]
    // the reader's own default is not a stored empty phase
    [InlineData(null, true, null)]
    [InlineData(-1, false, null)]
    public void EmptyPhaseOfDemolitionIsNoneWhereTheRecordStoresIt(int? stored, bool hasPhase, string? expected)
    {
        var demolished = Reference(BuiltInParameter.PHASE_DEMOLISHED, -1);
        demolished.FromNativeFields = false;
        var element = new Element { Id = 1, SerializedDemolishedPhaseId = stored, Parameters = [demolished] };
        if (hasPhase) element.Parameters.Add(Reference(BuiltInParameter.PHASE_CREATED, Phase));
        Assert.Equal(expected, Read(element).SingleOrDefault(p => p.Name == "Phase Demolished").Text);
    }

    [Fact]
    public void EmptyConnectionOfABeamIsNoneWhereTheRecordStoresIt()
    {
        var start = Reference(BuiltInParameter.STRUCT_CONNECTION_BEAM_START, -1);
        start.FromNativeFields = false;
        Assert.Empty(Read(new Element { Id = 1, Parameters = [start] }));
        Assert.Equal([("Start Connection", "None")], Read(new Element { Id = 1, StructuralConnectionTypes = (-1, -1), Parameters = [start] }));
    }

    [Fact]
    public void CurtainWallTypeHasItsPanelAndItsMullionsAndABasicWallTypeHasNot()
    {
        Element Type(string recordClass) => new()
        {
            Id = 1, NativeRootClassName = recordClass,
            Parameters = [Reference(BuiltInParameter.AUTO_MULLION_INTERIOR_VERT, -1), Reference(BuiltInParameter.AUTO_MULLION_BORDER1_VERT, Profile)],
        };
        Assert.Equal([("Interior Type", "None"), ("Border 1 Type", "Cap Profile : 1:2 cap")], Read(Type("NewCurtainWallType"), isType: true).Where(p => p.Name.EndsWith("Type", StringComparison.Ordinal)));
        Assert.DoesNotContain(Read(Type("BasicWallType"), isType: true), p => p.Text == "None");
    }

    [Theory]
    [InlineData("SWall", "2022", BuiltInCategory.OST_CurtainWallPanels, true)]
    // another release was not compared, and a wall that fills no cell has no such row
    [InlineData("SWall", "2027", BuiltInCategory.OST_CurtainWallPanels, false)]
    [InlineData("SWall", "2022", BuiltInCategory.OST_Walls, false)]
    [InlineData("FamilyInstance", "2022", BuiltInCategory.OST_CurtainWallPanels, false)]
    public void WallInACurtainWallCellIsCategorizedAsAPanel(string recordClass, string release, BuiltInCategory category, bool listed)
    {
        var wall = new Element { Id = 1, NativeRootClassName = recordClass, CategoryId = (int)BuiltInCategory.OST_Walls, NativeHeaderCategoryId = (int)category };
        var info = new RevitFileInfo { Elements = [wall], Metadata = new() { RevitVersion = release } };
        var values = new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false);
        Assert.Equal(listed ? "Panel" : null, values.SingleOrDefault(property => property.Key == "revit:bip:-1001124")?.Value.Text);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void CommonJustificationIsLeftOutWhereTheEndsHaveTheirOwn(int independent, bool listed)
    {
        var beam = new Element
        {
            Id = 1, Parameters = [Stored(BuiltInParameter.Y_JUSTIFICATION, 2), Stored(BuiltInParameter.Z_JUSTIFICATION, 0), Stored(BuiltInParameter.YZ_JUSTIFICATION, independent)],
        };
        Assert.Equal(listed ? [("y Justification", "Origin"), ("z Justification", "Top"), ("yz Justification", "Uniform")] : [("yz Justification", "Independent")], Read(beam));
    }

    [Theory]
    [InlineData("autodesk.spec.aec.structural:sectionProperty", 1.0, "30.48 cm")]
    [InlineData("autodesk.spec.aec.structural:momentOfInertia", 0.001, "863.097 cm\u2074")]
    [InlineData("autodesk.spec.aec.structural:weightPerUnitLength", 980.665, "100 kgf/m")]
    [InlineData("autodesk.spec.aec.energy:heatTransferCoefficient", 1.2, "1.2 W/(m\u00B2\u00B7K)")]
    [InlineData("autodesk.spec.aec.piping:slope", 0.02, "2 %")]
    [InlineData("autodesk.spec.aec.structural:moment", 10000.0, "0.92903 kN\u00B7m")]
    [InlineData("autodesk.spec.aec.structural:massPerUnitLength", 0.466344, "1.53 kg/m")]
    [InlineData("autodesk.spec.measurable:currency", 45.0, "45")]
    public void NumberHasTheUnitOfItsSpec(string spec, double stored, string expected)
    {
        var parameter = new Parameter { Id = 19, Value = stored, StorageType = StorageType.Double, Definition = new Definition { Id = 19, Name = "Value" } };
        Assert.Equal([("Value", expected)], Read(new Element { Id = 1, Parameters = [parameter] }, definitions: UserParameterCatalog.BuildDefinitions(Definitions(spec + "-1.0.0"))));
    }

    [Fact]
    public void StoredInsulationThicknessIsNotListed()
    {
        // an insulated pipe stores zero too: the thickness is that of the insulation element around it
        var parameter = new Parameter { Id = 19, Value = 0.0, StorageType = StorageType.Double, Definition = new Definition { Id = 19, Name = "Value" } };
        var definitions = UserParameterCatalog.BuildDefinitions(Definitions("autodesk.spec.aec.hvac:ductInsulationThickness-1.0.0"));
        Assert.Empty(Read(new Element { Id = 1, Parameters = [parameter] }, definitions: definitions));
    }

    [Fact]
    public void BuiltInParametersOfOneCaptionAndTextKeepTheirKeys()
    {
        var element = new Element
        {
            Id = 1,
            Parameters =
            [
                Reference(BuiltInParameter.LEVEL_PARAM, Level), Reference(BuiltInParameter.SCHEDULE_LEVEL_PARAM, Level),
                // a repeated entry of one of them
                Reference(BuiltInParameter.LEVEL_PARAM, Level),
            ],
        };
        var properties = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [element, new Element { Id = Level, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels }],
        })).Read(element, isType: false);
        Assert.Equal(
            [("revit:bip:-1001952", "Level", "Level 1"), ("revit:bip:-1002062", "Level", "Level 1")],
            properties.Select(property => (property.Key, property.Name, property.Value.Text)));
    }

    [Fact]
    public void StoredTextsAreAllWritten()
    {
        var own = new Parameter { Id = 20, Value = "Outer", StorageType = StorageType.String, Definition = new Definition { Id = 20, Name = "Comments" } };
        var element = new Element
        {
            Id = 1, Parameters = [own, Stored(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, "Outer"), Stored(BuiltInParameter.IFC_EXPORT_ELEMENT_AS, "")],
        };
        Assert.Equal([("Comments", "Outer"), ("Comments", "Outer"), ("Export to IFC As", "")], Read(element));
    }

    [Fact]
    public void IfcParametersAreListedUnlessTheFileStoresAChoice()
    {
        var element = new Element
        {
            Id = 1, SerializedOwnElementClassId = 1794, CategoryId = (int)BuiltInCategory.OST_Furniture,
            SerializedExportId = new Guid("d45b1816-cbcc-4dc6-b0bb-007467f7c3a0"),
        };
        Assert.Equal([("Export to IFC", "By Type"), ("IfcGUID", "3KMnWMoynDnh2x07HdzyEW")], Read(element).Order());
        element.Parameters.Add(Stored(BuiltInParameter.IFC_EXPORT_ELEMENT, 2));
        Assert.Equal(["IfcGUID"], Read(element).Select(property => property.Name));
    }

    [Fact]
    public void TypeHasTheIfcParametersOfATypeWithTheirDefault()
    {
        var type = new Element
        {
            Id = 1, NativeRootClassName = "FamilySymbol", NativeIsSymbol = true, CategoryId = (int)BuiltInCategory.OST_Furniture,
            SerializedExportId = new Guid("d45b1816-cbcc-4dc6-b0bb-007467f7c3a0"),
        };
        var texts = Read(type, isType: true);
        Assert.Contains(("Export Type to IFC", "Default"), texts);
        Assert.Contains(("Type IfcGUID", "3KMnWMoynDnh2x07HdzyEW"), texts);
    }

    [Theory]
    [InlineData((int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, true, false)]
    [InlineData((int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, true, true)]
    [InlineData((int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, false, false)]
    [InlineData((int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, false, true)]
    [InlineData((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, true, false)]
    [InlineData((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, true, true)]
    [InlineData((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, false, false)]
    [InlineData((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, false, true)]
    public void StoredNoThatARuleOfTheReaderReplacesIsNotListedAsYes(int id, bool sceneOnly, bool withArchive)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var flag = Stored((BuiltInParameter)id, 0);
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters = [flag, Stored(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, 1)],
        };
        var state = new ParsingState { SceneOnly = sceneOnly, ArchiveSceneParameters = withArchive ? archive.Archive : null };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [wall] }, state, new() { [1] = wall });

        // The exports keep the value of the rule; a scene read keeps the one of the file.
        var stored = wall.ReadParameters.Single(parameter => parameter.Id == id);
        Assert.Equal(sceneOnly ? 0 : 1, stored.Value);
        Assert.Equal(!sceneOnly, stored.ReplacesNativeFields);
        string? text = Read(wall).Where(property => property.Name == Caption(id)).Select(property => property.Text).SingleOrDefault();
        Assert.Equal(sceneOnly ? "No" : null, text);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void StoredSillOfAFreeInstanceSurvivesARuleOnlyInASceneRead(bool sceneOnly, bool withArchive)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var sill = Stored(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, 0.25);
        var instance = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Windows, NativeRootClassName = "FamilyInstance",
            Transform = new InstanceTransform { Origin = [0, 0, 4] }, Parameters = [sill],
        };
        var state = new ParsingState { SceneOnly = sceneOnly, ArchiveSceneParameters = withArchive ? archive.Archive : null };
        var info = new RevitFileInfo { Elements = [instance] };
        ElementBuilder.EnrichTypeLevelBips(info, state, new() { [1] = instance });

        var stored = instance.ReadParameters.Single(parameter => parameter.Id == (int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
        Assert.Equal(sceneOnly ? 0.25 : 4.0, stored.Value);
        AddFamilyWithSillAndOffset(info, instance);
        string? text = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false)
            .SingleOrDefault(property => property.Name == Caption((int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM))?.Value.Text;
        Assert.Equal(sceneOnly ? "76.2 mm" : null, text);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void StoredReferenceToNothingIsNotReplacedByAGuessInAScene(bool sceneOnly, bool withArchive)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall", References = [311, 315, Oak],
            Parameters = [Reference(BuiltInParameter.WALL_HEIGHT_TYPE, -1), Reference(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, -1)],
        };
        Element[] elements =
        [
            wall,
            new Element { Id = 311, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels },
            new Element { Id = 315, Name = "Level B", CategoryId = (int)BuiltInCategory.OST_Levels },
            new Element { Id = Oak, SerializedMaterialName = "Oak", CategoryId = (int)BuiltInCategory.OST_Materials },
        ];
        var state = new ParsingState { SceneOnly = sceneOnly, ArchiveSceneParameters = withArchive ? archive.Archive : null };
        state.ElemClassIdx[Oak] = 2486;
        var info = new RevitFileInfo { Elements = [.. elements] };
        ElementBuilder.EnrichTypeLevelBips(info, state, elements.ToDictionary(element => element.Id));

        // The exports take the level and the material of the rule.
        Assert.Equal(sceneOnly ? [-1, -1] : [315, Oak], new[] { BuiltInParameter.WALL_HEIGHT_TYPE, BuiltInParameter.STRUCTURAL_MATERIAL_PARAM }
            .Select(id => wall.ReadParameters.Single(parameter => parameter.Id == (int)id).Value));
        var texts = new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .Where(property => property.Name is "Top Constraint" or "Structural Material")
            .Select(property => (property.Name, property.Value.Text));
        Assert.Equal(sceneOnly ? [("Top Constraint", "Unconnected"), ("Structural Material", "<By Category>")]
            : [("Structural Material", "<By Category>")], texts);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void StoredElevationAndOffsetSurviveThePlacementRuleInASceneRead(bool sceneOnly, bool withArchive)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var baluster = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_StairsRailingBaluster, NativeRootClassName = "FamilyInstance",
            NativeMasterSymbolId = 2, InstanceOriginZ = 9, Transform = new InstanceTransform { Origin = [0, 0, 9] }, References = [Level],
            Parameters =
            [
                Stored(BuiltInParameter.INSTANCE_ELEVATION_PARAM, 0.25), Stored(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, 0.5),
                Reference(BuiltInParameter.HOST_ID_PARAM, -1), Reference(BuiltInParameter.FAMILY_LEVEL_PARAM, Level),
            ],
        };
        var level = new Element
        {
            Id = Level, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)],
        };
        var info = new RevitFileInfo { Elements = [baluster, level] };
        var byId = info.Elements.ToDictionary(element => element.Id);
        Action<Element>? archiveParameters = withArchive ? archive.Archive : null;
        var state = new ParsingState { SceneOnly = sceneOnly, ArchiveSceneParameters = archiveParameters };
        ElementBuilder.EnrichTypeLevelBips(info, state, byId);
        ElementBuilder.ApplyInstancePlacementParameters(info, null, byId, archiveParameters, sceneOnly);

        Assert.Equal(sceneOnly ? [0.25, 0.5] : [4.0, 9.0], new[] { BuiltInParameter.INSTANCE_ELEVATION_PARAM, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM }
            .Select(id => baluster.ReadParameters.Single(parameter => parameter.Id == (int)id).Value));
        AddFamilyWithSillAndOffset(info, baluster);
        var texts = new SceneParameters(RvtDocument.FromInfo(info)).Read(baluster, isType: false)
            .Where(property => property.Key is "revit:bip:-1001360" or "revit:bip:-1001364").Select(property => property.Value.Text);
        Assert.Equal(sceneOnly ? ["76.2 mm", "152.4 mm"] : [], texts);
    }

    [Theory]
    [InlineData(true, null, null)]
    [InlineData(false, null, null)]
    [InlineData(true, -1, "Unconnected")]
    [InlineData(true, Other, "Up to level: Upper")]
    public void WallTopConstraintIsNotInferredFromGeneralReferences(bool sceneOnly, int? storedTop, string? text)
    {
        var wall = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall", References = [Level, Other] };
        var info = new RevitFileInfo { Elements =
        [
            wall,
            new Element { Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels, Name = "Ground" },
            new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Name = "Upper" },
        ] };
        var state = new ParsingState { SceneOnly = sceneOnly };
        if (storedTop is int id)
            state.NativeParams[1] = new TfBlockDeserializer.NativeParams { Fields = { ["m_upToLevelId"] = id } };
        ElementBuilder.ApplyNativeParams(info, state, sceneOnly: sceneOnly);
        ElementBuilder.EnrichTypeLevelBips(info, state, info.Elements.ToDictionary(element => element.Id));

        Assert.Equal(text, new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .SingleOrDefault(property => property.Name == "Top Constraint")?.Value.Text);
        if (!sceneOnly)
            Assert.Equal(Other, wall.ParameterById((int)BuiltInParameter.WALL_HEIGHT_TYPE)?.Value);
    }

    [Fact]
    public void StoredUnconnectedTopReplacesTheDefaultOfTheReaderInAScene()
    {
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters = [new Parameter { Id = (int)BuiltInParameter.WALL_HEIGHT_TYPE, StorageType = StorageType.Integer, Value = -1 }],
        };
        var info = new RevitFileInfo { Elements = [wall] };
        var state = new ParsingState { SceneOnly = true };
        state.NativeParams[1] = new TfBlockDeserializer.NativeParams { Fields = { ["m_upToLevelId"] = -1 } };
        ElementBuilder.ApplyNativeParams(info, state, sceneOnly: true);

        Assert.Equal("Unconnected", new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .SingleOrDefault(property => property.Name == "Top Constraint")?.Value.Text);
    }

    [Theory]
    // no sill in the file: without the elevation of a level there is only the height of the origin
    [InlineData(null, null, false, null, null)]
    [InlineData(null, null, true, null, null)]
    [InlineData(null, 1.0, false, "914.4 mm", "1828.8 mm")]
    [InlineData(null, 1.0, true, "914.4 mm", "1828.8 mm")]
    // the stored sill needs no level
    [InlineData(0.25, null, false, "76.2 mm", "990.6 mm")]
    [InlineData(0.25, null, true, "76.2 mm", "990.6 mm")]
    public void SillAndHeadHeightAreListedOnlyFromAStoredSillOrAKnownLevel(double? stored, double? levelElevation, bool withArchive,
        string? sill, string? head)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var window = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Windows, NativeRootClassName = "FamilyInstance", NativeMasterSymbolId = 2,
            Transform = new InstanceTransform { Origin = [0, 0, 4] }, References = levelElevation == null ? [] : [Level],
            Parameters = stored is double value ? [Stored(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, value)] : [],
        };
        var type = new Element { Id = 2, Parameters = [Stored(BuiltInParameter.GENERIC_HEIGHT, 3.0)] };
        var level = new Element
        {
            Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels,
            Parameters = levelElevation is double elevation ? [Stored(BuiltInParameter.LEVEL_ELEV, elevation)] : [],
        };
        var info = new RevitFileInfo { Elements = [window, type, level] };
        var byId = info.Elements.ToDictionary(element => element.Id);
        Action<Element>? archiveParameters = withArchive ? archive.Archive : null;
        var state = new ParsingState { SceneOnly = true, ArchiveSceneParameters = archiveParameters };
        if (levelElevation != null)
            state.NativeParams[1] = new TfBlockDeserializer.NativeParams { Fields = { ["m_assocLevelId"] = Level } };
        ElementBuilder.ApplyNativeParams(info, state, sceneOnly: true);
        foreach (var element in info.Elements) archiveParameters?.Invoke(element);
        ElementBuilder.EnrichTypeLevelBips(info, state, byId);
        ElementBuilder.ApplyHeadHeight(info, byId, archiveParameters, sceneOnly: true);

        AddFamilyWithSillAndOffset(info, window);
        var texts = new SceneParameters(RvtDocument.FromInfo(info)).Read(window, isType: false)
            .ToDictionary(property => property.Key!, property => property.Value.Text);
        Assert.Equal(sill, texts.GetValueOrDefault("revit:bip:-1001361"));
        Assert.Equal(head, texts.GetValueOrDefault("revit:bip:-1001362"));
    }

    [Theory]
    [InlineData(true, true, false, true, "914.4 mm", "1828.8 mm")]
    [InlineData(true, true, true, true, "914.4 mm", "1828.8 mm")]
    [InlineData(true, false, true, true, null, null)]
    [InlineData(true, true, true, false, null, null)]
    [InlineData(false, true, true, true, null, null)]
    public void SillAndHeadHeightUseTheDecodedInstanceLevelNotTypeReferences(bool sceneOnly, bool hasAssociation, bool typeReferencesLevel,
        bool hasElevation, string? sill, string? head)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var window = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Windows, NativeRootClassName = "FamilyInstance", NativeMasterSymbolId = 2,
            TypeId = 2, Transform = new InstanceTransform { Origin = [0, 0, 4] }, References = [Level],
        };
        var type = new Element { Id = 2, References = typeReferencesLevel ? [Other] : [], Parameters = [Stored(BuiltInParameter.GENERIC_HEIGHT, 3.0)] };
        var level = new Element
        {
            Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels,
            Parameters = hasElevation ? [Stored(BuiltInParameter.LEVEL_ELEV, 1.0)] : [],
        };
        var unrelated = new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 3.0)] };
        var info = new RevitFileInfo { Elements = [window, type, level, unrelated] };
        var byId = info.Elements.ToDictionary(element => element.Id);
        var state = new ParsingState { SceneOnly = sceneOnly, ArchiveSceneParameters = archive.Archive };
        if (hasAssociation)
            state.NativeParams[1] = new TfBlockDeserializer.NativeParams { Fields = { ["m_assocLevelId"] = Level } };
        ElementBuilder.ApplyNativeParams(info, state, sceneOnly: sceneOnly);
        ElementBuilder.EnrichTypeLevelBips(info, state, byId);
        ElementBuilder.ApplyHeadHeight(info, byId, archive.Archive, sceneOnly: sceneOnly);

        if (!sceneOnly)
            Assert.Equal(1.0, window.ParameterById((int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.Value);
        AddFamilyWithSillAndOffset(info, window);
        var properties = new SceneParameters(RvtDocument.FromInfo(info)).Read(window, isType: false);
        Assert.Equal(sill, properties.SingleOrDefault(property => property.Key == "revit:bip:-1001361")?.Value.Text);
        Assert.Equal(head, properties.SingleOrDefault(property => property.Key == "revit:bip:-1001362")?.Value.Text);
    }

    [Theory]
    [InlineData(true, false, false, "990.6 mm")]
    [InlineData(true, true, false, null)]
    [InlineData(false, true, false, null)]
    [InlineData(true, false, true, null)]
    public void HeadHeightNeedsAUsableSillAndARealOccurrenceOrTypeHeight(bool sceneOnly, bool instanceDefault, bool unsetSill, string? text)
    {
        var sill = Stored(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, 0.25);
        sill.HasNoRevitValue = unsetSill;
        var window = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Windows, NativeRootClassName = "FamilyInstance", NativeMasterSymbolId = 2,
            Parameters = [sill],
        };
        var type = new Element { Id = 2 };
        var info = new RevitFileInfo { Elements = [window, type] };
        var state = new ParsingState { SceneOnly = sceneOnly };
        state.ElemClassIdx[2] = 1829;
        var native = state.NativeParams[2] = new TfBlockDeserializer.NativeParams();
        native.NamedParams.Add(new((int)BuiltInParameter.GENERIC_HEIGHT, null, 3.0, 0, 0, instanceDefault, false));
        ElementBuilder.ApplyNativeParams(info, state, sceneOnly: sceneOnly);
        Assert.Equal(!instanceDefault, type.ParameterById((int)BuiltInParameter.GENERIC_HEIGHT)?.HasRevitValue);

        ElementBuilder.ApplyHeadHeight(info, sceneOnly: sceneOnly);

        if (!sceneOnly)
            Assert.Equal(3.25, window.ParameterById((int)BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM)?.Value);
        Assert.Equal(text, Read(window).SingleOrDefault(property => property.Name == "Head Height").Text);
    }

    [Theory]
    [InlineData(true, "990.6 mm")]
    [InlineData(false, "685.8 mm")]
    public void HeadHeightUsesTheTypeOnlyWhenTheOccurrenceHeightIsUnset(bool unsetOccurrence, string text)
    {
        var occurrenceHeight = Stored(BuiltInParameter.GENERIC_HEIGHT, 2.0);
        occurrenceHeight.HasNoRevitValue = unsetOccurrence;
        var window = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Windows, NativeRootClassName = "FamilyInstance", NativeMasterSymbolId = 2,
            Parameters = [Stored(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, 0.25), occurrenceHeight],
        };
        var type = new Element { Id = 2, Parameters = [Stored(BuiltInParameter.GENERIC_HEIGHT, 3.0)] };

        ElementBuilder.ApplyHeadHeight(new RevitFileInfo { Elements = [window, type] }, sceneOnly: true);

        Assert.Equal(text, Read(window).Single(property => property.Name == "Head Height").Text);
    }

    [Theory]
    [InlineData(true, 7.0, "2133.6 mm")]
    [InlineData(false, 3.25, null)]
    public void StoredHeadHeightSurvivesItsRuleInASceneRead(bool sceneOnly, double expected, string? text)
    {
        var window = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Windows, NativeMasterSymbolId = 2,
            Parameters = [Stored(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, 0.25), Stored(BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM, 7.0)],
        };
        var type = new Element { Id = 2, Parameters = [Stored(BuiltInParameter.GENERIC_HEIGHT, 3.0)] };
        ElementBuilder.ApplyHeadHeight(new RevitFileInfo { Elements = [window, type] }, sceneOnly: sceneOnly);

        Assert.Equal(expected, window.ReadParameters.Single(parameter => parameter.Id == (int)BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM).Value);
        Assert.Equal(text, Read(window).SingleOrDefault(property => property.Name == "Head Height").Text);
    }

    [Theory]
    [InlineData(true, false, "3048 mm", 10.0)]
    // between two levels Revit shows their distance, not the height the wall had without them
    [InlineData(true, true, "3657.6 mm", 10.0)]
    [InlineData(false, false, null, 12.0)]
    [InlineData(false, true, "3657.6 mm", 12.0)]
    public void ComputedWallHeightDoesNotPassForTheStoredUnconnectedHeight(bool sceneOnly, bool constrained, string? text, double expected)
    {
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters = [Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 10.0), Stored((BuiltInParameter)(-1001101), 12.0)],
        };
        var level = new Element { Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 0.0)] };
        var upper = new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 12.0)] };
        if (constrained)
        {
            wall.Parameters.Add(Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, Level));
            wall.Parameters.Add(Reference(BuiltInParameter.WALL_HEIGHT_TYPE, Other));
            wall.Parameters.Add(Stored(BuiltInParameter.WALL_BASE_OFFSET, 0.0));
            wall.Parameters.Add(Stored(BuiltInParameter.WALL_TOP_OFFSET, 0.0));
        }
        var info = new RevitFileInfo { Elements = [wall, level, upper] };
        ElementBuilder.PostProcess(info, new ParsingState { SceneOnly = sceneOnly }, sceneOnly: sceneOnly);

        Assert.Equal(expected, wall.ParameterById((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM)?.Value);
        Assert.Equal(text, new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .SingleOrDefault(property => property.Name == "Unconnected Height")?.Value.Text);
    }

    [Theory]
    [InlineData(Level, Other, 1.0, 2.0, true, "3962.4 mm")]
    // up to its own base level: the offsets alone
    [InlineData(Level, Level, -1.0, 9.0, true, "3048 mm")]
    // the top is not above the base
    [InlineData(Other, Level, 0.0, 0.0, true, null)]
    // an elevation the reader inferred is not the one of the file
    [InlineData(Level, Other, 1.0, 2.0, false, null)]
    // unconnected: the stored height is the one Revit shows
    [InlineData(Level, -1, 1.0, 2.0, true, "3352.8 mm")]
    // an opening stores the height between its edges
    [InlineData(Level, Other, 1.0, 2.0, true, "3352.8 mm", "SWallRectOpening")]
    // an arc wall has the same constraints as a straight one
    [InlineData(Level, Other, 1.0, 2.0, true, "3962.4 mm", "ArcWall")]
    // a straight wall that fills a removed opening takes its height from the opening, so the stored height stays
    [InlineData(Level, Other, 1.0, 2.0, true, "3352.8 mm", "SWall", true)]
    public void HeightOfAWallUpToALevelFollowsTheLevels(int bottom, int top, double baseOffset, double topOffset, bool stored, string? expected,
        string recordClass = "SWall", bool fills = false)
    {
        var upper = Stored(BuiltInParameter.LEVEL_ELEV, 17.0);
        upper.FromNativeFields = stored;
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = recordClass, FillsRemovedOpening = fills,
            Parameters =
            [
                Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0),
                Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, bottom), Stored(BuiltInParameter.WALL_BASE_OFFSET, baseOffset),
                Reference(BuiltInParameter.WALL_HEIGHT_TYPE, top), Stored(BuiltInParameter.WALL_TOP_OFFSET, topOffset),
            ],
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                wall,
                new Element { Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)] },
                new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [upper] },
            ],
        };
        Assert.Equal(expected, new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .SingleOrDefault(property => property.Name == "Unconnected Height")?.Value.Text);
    }

    [Theory]
    [InlineData(true, true, "3962.4 mm")]
    [InlineData(true, false, null)]
    [InlineData(false, true, "3352.8 mm")]
    public void WallsSharingLevelsReadEachArchivedElevationOnlyOnce(bool constrained, bool stored, string? expected)
    {
        const int wallCount = 32;
        using var scratch = new LevelReadCountingStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var info = new RevitFileInfo { Elements = [NewLevel(Level, 5.0, true), NewLevel(Other, 17.0, stored)] };
        for (int i = 1; i <= wallCount; i++)
        {
            var wall = new Element
            {
                Id = i, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
                Parameters =
                [
                    Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0),
                    Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, Level), Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.0),
                    Reference(BuiltInParameter.WALL_HEIGHT_TYPE, constrained ? Other : -1), Stored(BuiltInParameter.WALL_TOP_OFFSET, 2.0),
                ],
            };
            info.Elements.Add(wall);
        }

        var document = RvtDocument.FromInfo(info);
        foreach (var level in document.RawData.Elements.Take(2)) archive.Archive(level);
        scratch.LevelBytes = scratch.Length;
        foreach (var wall in document.RawData.Elements.Skip(2)) archive.Archive(wall);
        var mapper = new SceneParameters(document);
        foreach (var wall in document.RawData.Elements.Skip(2))
            Assert.Equal(expected, mapper.Read(wall, isType: false)
                .SingleOrDefault(property => property.Key == $"revit:bip:{(int)BuiltInParameter.WALL_USER_HEIGHT_PARAM}")?.Value.Text);
        Assert.Equal(constrained ? 2 : 0, scratch.LevelReads);

        static Element NewLevel(int id, double feet, bool fromFile)
        {
            var elevation = Stored(BuiltInParameter.LEVEL_ELEV, feet);
            elevation.FromNativeFields = fromFile;
            var level = new Element { Id = id, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [elevation] };
            for (int i = 0; i < 50; i++)
                level.Parameters.Add(new Parameter { Id = 1000 + i, StorageType = StorageType.Double, Value = (double)i });
            return level;
        }
    }

    private sealed class LevelReadCountingStream : MemoryStream
    {
        public long LevelBytes { get; set; }
        public int LevelReads { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            if (Position < LevelBytes) LevelReads++;
            return base.Read(buffer);
        }
    }

    [Theory]
    [InlineData(false, true, "3962.4 mm")]
    [InlineData(true, true, "3962.4 mm")]
    [InlineData(false, false, null)]
    [InlineData(true, false, null)]
    public void StoredHeightOfAWallWithAReplacedTopIsHiddenInBothReadModes(bool export, bool topPresent, string? expected)
    {
        // The stored top names a level that is not in the file. The export rule replaces it with the second level, which has no
        // elevation, so the height is neither listed nor derived from that level. The authored top still hides the stored height.
        const int missingTop = 999;
        int top = topPresent ? Other : missingTop;
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters =
            [
                Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0),
                Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, Level), Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.0),
                Reference(BuiltInParameter.WALL_HEIGHT_TYPE, top), Stored(BuiltInParameter.WALL_TOP_OFFSET, 2.0),
            ],
            References = [Level, Other],
            SerializedUpToLevelId = top,
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                wall,
                new Element { Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)] },
                new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = topPresent ? [Stored(BuiltInParameter.LEVEL_ELEV, 17.0)] : [] },
            ],
        };
        if (export)
        {
            var byId = info.Elements.ToDictionary(element => element.Id);
            ElementBuilder.EnrichTypeLevelBips(info, new ParsingState(), byId);
        }

        Assert.Equal(expected, new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .SingleOrDefault(property => property.Name == "Unconnected Height")?.Value.Text);
    }

    [Theory]
    // the decoded top is the level at 17 ft; the stored parameter names one at 31 ft, which an export rule may have put there
    [InlineData(Other, Higher, "3962.4 mm", "Up to level: Upper")]
    // control: the stored parameter agrees with the decoded top
    [InlineData(Other, Other, "3962.4 mm", "Up to level: Upper")]
    // unconnected: the stored height is the one Revit shows, not the height of the level the parameter names
    [InlineData(-1, Higher, "3352.8 mm", "Unconnected")]
    // control: the stored parameter is unconnected too
    [InlineData(-1, -1, "3352.8 mm", "Unconnected")]
    // no decoded top: the stored parameter decides, as before
    [InlineData(null, Higher, "8229.6 mm", "Up to level: Roof")]
    public void HeightOfAWallFollowsTheTopItStoresOverAnExportedParameter(int? decodedTop, int storedTop, string expectedHeight, string expectedTop)
    {
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "ArcWall",
            Parameters =
            [
                Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0),
                Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, Level), Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.0),
                Reference(BuiltInParameter.WALL_HEIGHT_TYPE, storedTop), Stored(BuiltInParameter.WALL_TOP_OFFSET, 2.0),
            ],
            References = [Level, Other, Higher],
            SerializedUpToLevelId = decodedTop,
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                wall,
                new Element { Id = Level, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)] },
                new Element { Id = Other, Name = "Upper", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 17.0)] },
                new Element { Id = Higher, Name = "Roof", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 31.0)] },
            ],
        };
        var properties = new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false);

        Assert.Equal(expectedHeight, properties.SingleOrDefault(property => property.Name is "Unconnected Height" or "Height")?.Value.Text);
        Assert.Equal(expectedTop, properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)BuiltInParameter.WALL_HEIGHT_TYPE}")?.Value.Text);
    }

    [Theory]
    [InlineData("ArcWall", 361, false)]
    [InlineData("ArcWall", 361, true)]
    [InlineData("SWall", 3524, false)]
    [InlineData("SWall", 3524, true)]
    public void HeightOfACapturedWallUpToALevelFollowsTheLevelItIsAssociatedWith(string recordClass, int classId, bool sourceGeometry)
    {
        var wall = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = recordClass };
        var info = new RevitFileInfo
        {
            Elements =
            [
                wall,
                new Element { Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)] },
                new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 17.0)] },
            ],
        };
        var state = new ParsingState { SceneOnly = true, ReadSourceSceneGeometry = sourceGeometry };
        state.ElemClassIdx[1] = (ushort)classId;
        // the fields of the record only: the base is the level of the element, not a parameter of its own
        var native = state.NativeParams[1] = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["m_assocLevelId"] = Level, ["37:m_assocLevelId"] = Level, ["m_upToLevelId"] = Other, ["362:m_upToLevelId"] = Other },
        };
        native.Doubles.Add(((int)BuiltInParameter.WALL_BASE_OFFSET, 1.0));
        native.Doubles.Add(((int)BuiltInParameter.WALL_TOP_OFFSET, 2.0));
        native.Doubles.Add(((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0));
        ElementBuilder.PostProcess(info, state, sceneOnly: true);

        Assert.Equal("3962.4 mm", new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false)
            .SingleOrDefault(property => property.Name == "Unconnected Height")?.Value.Text);
    }

    [Theory]
    [InlineData("ArcWall", 361, false, Level, "3962.4 mm", "Level 1")]
    [InlineData("ArcWall", 361, true, Level, "3962.4 mm", "Level 1")]
    [InlineData("SWall", 3524, false, Level, "3962.4 mm", "Level 1")]
    [InlineData("SWall", 3524, true, Level, "3962.4 mm", "Level 1")]
    // the association was not read: the stored parameter decides
    [InlineData("ArcWall", 361, false, null, "3048 mm", "Other Base")]
    // the wall is associated with no level
    [InlineData("ArcWall", 361, false, -1, null, null)]
    public void BaseOfACapturedWallIsTheLevelItIsAssociatedWithOverAStoredParameter(string recordClass, int classId, bool sourceGeometry,
        int? associated, string? expectedHeight, string? expectedBase)
    {
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = recordClass,
            // another parameter store names a level at 8 ft as the base
            Parameters = [Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, Higher)],
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                wall,
                new Element { Id = Level, Name = "Level 1", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)] },
                new Element { Id = Other, Name = "Upper", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 17.0)] },
                new Element { Id = Higher, Name = "Other Base", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 8.0)] },
            ],
        };
        var state = new ParsingState { SceneOnly = true, ReadSourceSceneGeometry = sourceGeometry };
        state.ElemClassIdx[1] = (ushort)classId;
        var native = state.NativeParams[1] = new TfBlockDeserializer.NativeParams
        {
            Fields = { ["m_upToLevelId"] = Other, ["362:m_upToLevelId"] = Other },
        };
        if (associated is int level) native.Fields["m_assocLevelId"] = native.Fields["37:m_assocLevelId"] = level;
        native.Doubles.Add(((int)BuiltInParameter.WALL_BASE_OFFSET, 1.0));
        native.Doubles.Add(((int)BuiltInParameter.WALL_TOP_OFFSET, 2.0));
        native.Doubles.Add(((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0));
        ElementBuilder.PostProcess(info, state, sceneOnly: true);

        var properties = new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false);

        Assert.Equal(expectedHeight, properties.SingleOrDefault(property => property.Name == "Unconnected Height")?.Value.Text);
        Assert.Equal(expectedBase, properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)BuiltInParameter.WALL_BASE_CONSTRAINT}")?.Value.Text);
    }

    [Theory]
    // a level the file does not hold, under an id past 32 bits; the stored parameters name another level, which does not stand in
    [InlineData(4_294_967_341L, 4_294_967_367L, "4294967341")]
    // control: the stored parameters name the same missing level
    [InlineData(4_294_967_341L, 4_294_967_341L, "4294967341")]
    // a missing level whose id is its key has no text, and the id of the other level is not written for it
    [InlineData(999L, 4_294_967_367L, null)]
    public void ConstraintOfAWallWithoutATextIsNotNamedByAnotherId(long decoded, long stored, string? expected)
    {
        var ids = new ElementIdMap([]);
        int decodedKey = ids.Key(decoded), storedKey = ids.Key(stored);
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "ArcWall",
            Parameters = [Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, storedKey), Reference(BuiltInParameter.WALL_HEIGHT_TYPE, storedKey)],
            SerializedWallBaseLevelId = decodedKey, SerializedUpToLevelId = decodedKey,
        };
        var info = new RevitFileInfo
        {
            ElementIds = ids,
            Elements = [wall, new Element { Id = ids.Key(4_294_967_367L), Name = "Roof", CategoryId = (int)BuiltInCategory.OST_Levels }],
        };

        // the document holds copies; only theirs carry the source ids of their parameters
        var document = RvtDocument.FromInfo(info);
        var properties = new SceneParameters(document).Read(document.GetElement(1)!, isType: false);

        foreach (var id in new[] { BuiltInParameter.WALL_BASE_CONSTRAINT, BuiltInParameter.WALL_HEIGHT_TYPE })
            Assert.Equal(expected, properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)id}")?.Value.Text);
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_Levels, (int)BuiltInCategory.OST_Levels, "Lower", "Up to level: Upper", "3657.6 mm")]
    [InlineData((int)BuiltInCategory.OST_Phases, (int)BuiltInCategory.OST_Levels, null, "Up to level: Upper", null)]
    [InlineData((int)BuiltInCategory.OST_Levels, (int)BuiltInCategory.OST_Phases, "Lower", null, null)]
    // a target whose category was not read is shown by its id, without its name or its elevation
    [InlineData(null, (int)BuiltInCategory.OST_Levels, "4294967341", "Up to level: Upper", null)]
    [InlineData((int)BuiltInCategory.OST_Levels, null, "Lower", "4294967367", null)]
    // a target whose record says it has no category is no level
    [InlineData(-1, (int)BuiltInCategory.OST_Levels, null, "Up to level: Upper", null)]
    [InlineData((int)BuiltInCategory.OST_Levels, -1, "Lower", null, null)]
    public void SceneNamesOnlyLevelsAsWallConstraints(int? baseCategory, int? topCategory, string? expectedBase,
        string? expectedTop, string? expectedHeight)
    {
        var ids = new ElementIdMap([]);
        int baseKey = ids.Key(4_294_967_341L), topKey = ids.Key(4_294_967_367L);
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "ArcWall",
            SerializedWallBaseLevelId = baseKey, SerializedUpToLevelId = topKey,
            Parameters =
            [
                Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, baseKey), Stored(BuiltInParameter.WALL_BASE_OFFSET, 0.0),
                Reference(BuiltInParameter.WALL_HEIGHT_TYPE, topKey), Stored(BuiltInParameter.WALL_TOP_OFFSET, 0.0),
                Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0),
            ],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            ElementIds = ids, Elements = [wall, Target(baseKey, baseCategory, "Lower", 5.0), Target(topKey, topCategory, "Upper", 17.0)],
        });
        var triangle = new TriangleMesh { Positions = [0, 0, 0, 1, 0, 0, 0, 2, 0], Indices = [0, 1, 2], Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1] };
        var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = wall.Id, Meshes = [triangle] }] };
        var scene = RvtSceneReader.Read(document, meshes, new RvtSceneOptions { ModelKey = "wall.rvt" }).Document;
        var reopened = IOScene.SceneJson.Read(IOScene.SceneJson.Write(scene));
        var properties = Assert.Single(reopened.PropertySets, set => set.Key == "revit:instance").Properties;

        Assert.Equal(expectedBase, Text(BuiltInParameter.WALL_BASE_CONSTRAINT));
        Assert.Equal(expectedTop, Text(BuiltInParameter.WALL_HEIGHT_TYPE));
        Assert.Equal(expectedHeight, Text(BuiltInParameter.WALL_USER_HEIGHT_PARAM));

        string? Text(BuiltInParameter id) => properties.SingleOrDefault(property => property.Key == $"revit:bip:{(int)id}")?.Value.Text;
        static Element Target(int key, int? category, string name, double elevation) => new()
        {
            Id = key, Name = name, CategoryId = category == -1 ? null : category, NativeHeaderCategoryId = category,
            Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, elevation)],
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeightOfAWallIsNotTakenFromAConstraintThatIsNoLevel(bool wrongTop)
    {
        // a sketch plane stores an elevation under the same parameter as a level
        var plane = new Element { Id = Oak, NativeRootClassName = "SketchPlane", Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, wrongTop ? 17.0 : 5.0)] };
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "ArcWall",
            Parameters =
            [
                Stored(BuiltInParameter.WALL_USER_HEIGHT_PARAM, 11.0),
                Reference(BuiltInParameter.WALL_BASE_CONSTRAINT, wrongTop ? Level : Oak), Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.0),
                Reference(BuiltInParameter.WALL_HEIGHT_TYPE, wrongTop ? Oak : Other), Stored(BuiltInParameter.WALL_TOP_OFFSET, 2.0),
            ],
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                wall,
                plane,
                new Element { Id = Level, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 5.0)] },
                new Element { Id = Other, CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 17.0)] },
            ],
        };

        Assert.DoesNotContain(new SceneParameters(RvtDocument.FromInfo(info)).Read(wall, isType: false),
            property => property.Name == "Unconnected Height");
    }

    [Theory]
    [InlineData(false, -1, true)]
    [InlineData(true, -1, true)]
    // a stored id that names no material is not "<By Category>"
    [InlineData(false, 999, false)]
    public void StoredByCategoryMaterialIsNotTheReferencedOne(bool sceneOnly, int stored, bool listed)
    {
        var material = Reference(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM, stored);
        var element = new Element { Id = 1, CategoryId = (int)BuiltInCategory.OST_StructuralColumns, References = [Oak], Parameters = [material] };
        var oak = new Element { Id = Oak, CategoryId = (int)BuiltInCategory.OST_Materials };
        var state = new ParsingState { SceneOnly = sceneOnly };
        state.ElemClassIdx[Oak] = 2486;
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [element, oak] }, state, new() { [1] = element, [Oak] = oak });

        // the exports take the referenced material
        Assert.Equal(sceneOnly ? stored : Oak, material.Value);
        Assert.Equal(listed, Read(element).Contains(("Structural Material", "<By Category>")));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void MaterialOfATypeIsListedUnlessItIsAParameterOfTheInstances(bool ofInstances, bool listed)
    {
        var state = new ParsingState();
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        state.ElemClassIdx[102] = 1829;
        native.NamedParams.Add(new(-1005500, null, 0, -1, 0, ofInstances, false));
        var type = new Element { Id = 102 };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [type] }, state, sceneOnly: true);
        Assert.Equal(listed, Read(type, isType: true).Contains(("Structural Material", "<By Category>")));
    }

    [Theory]
    [InlineData(2, 0.0, Math.PI / 2)]
    [InlineData(2, Math.PI, -Math.PI / 2)]
    [InlineData(2, Math.PI / 2, Math.PI)]
    [InlineData(1, 0.0, 0.0)]
    public void CrossSectionRotationOfABraceIsAQuarterTurnFromTheStoredAngle(int structuralType, double stored, double expected)
    {
        var member = new Element { Id = 1, NativeStructuralType = structuralType, CurveDriverRotation = stored };
        ElementBuilder.ApplyCrossSectionRotation(new RevitFileInfo { Elements = [member] });
        Assert.Equal(expected, (double)member.Parameters.Single(parameter => parameter.Id == -1001586).Value!, 12);
    }

    [Theory]
    // on a work plane: the elevation is measured from the schedule level, which is the stored one
    [InlineData((int)BuiltInCategory.OST_Furniture, true, -1, 3, "304.8 mm", "L1")]
    // the elevation of electrical equipment follows another rule, which is not known
    [InlineData((int)BuiltInCategory.OST_ElectricalEquipment, true, -1, 3, null, "L1")]
    // without one stored the own level is the schedule level
    [InlineData((int)BuiltInCategory.OST_Furniture, true, 3, -1, "0 mm", "L1")]
    // one that was not read is not known to be none
    [InlineData((int)BuiltInCategory.OST_Furniture, true, 3, null, "0 mm", null)]
    // not on a work plane
    [InlineData((int)BuiltInCategory.OST_Furniture, false, -1, 3, null, null)]
    public void WorkPlaneInstanceListsItsScheduleLevel(int category, bool onWorkPlane, int level, int? scheduleLevel, string? elevation, string? name)
    {
        var instance = new Element
        {
            Id = 1, CategoryId = category, NativeHeaderCategoryId = category, InstanceOriginZ = 0,
            Transform = new InstanceTransform { Origin = [0, 0, 11] },
            Placement = new(null, level, scheduleLevel, -1, onWorkPlane) { CurveDriverIsNull = true },
            Parameters = [Reference(BuiltInParameter.ELEM_TYPE_PARAM, 2), Stored(BuiltInParameter.FAMILY_LEVEL_PARAM, level)],
        };
        var family = new Element { Id = 4, FamilyInstancesHaveHostOffset = true };
        var floor = new Element
        {
            Id = 3, Name = "L1", CategoryId = (int)BuiltInCategory.OST_Levels, Parameters = [Stored(BuiltInParameter.LEVEL_ELEV, 10.0)],
        };
        var info = new RevitFileInfo { Elements = [instance, new Element { Id = 2, SymbolFamilyId = 4 }, floor, family] };
        var values = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false)
            .ToDictionary(property => property.Name, property => property.Value.Text);
        Assert.Equal(elevation, values.GetValueOrDefault("Elevation from Level"));
        Assert.Equal(name, values.GetValueOrDefault("Schedule Level"));
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_Doors, "sill", true, false)]
    // a sill is that of a door or a window
    [InlineData((int)BuiltInCategory.OST_Furniture, "sill", false, false)]
    [InlineData((int)BuiltInCategory.OST_Doors, "", false, false)]
    [InlineData((int)BuiltInCategory.OST_Furniture, "offset", false, true)]
    [InlineData((int)BuiltInCategory.OST_StructuralFoundation, "offset", false, false)]
    [InlineData((int)BuiltInCategory.OST_Furniture, "offset driven", false, false)]
    [InlineData((int)BuiltInCategory.OST_GenericModel, "generic driven", false, true)]
    public void SillAndOffsetFromHostAreListedOnlyWhereRevitHasThem(int category, string facts, bool sill, bool offset)
    {
        var instance = new Element
        {
            Id = 1, CategoryId = category,
            FamilyCurveDriver = facts.Contains("generic", StringComparison.Ordinal) ? FamilyCurveDriverKind.Generic
                : facts.Contains("driven", StringComparison.Ordinal) ? FamilyCurveDriverKind.Other : FamilyCurveDriverKind.None,
            NativeHeaderCategoryId = category,
            Parameters =
            [
                Stored(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, 1.0), Stored(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, 2.0),
                Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3),
            ],
        };
        var family = new Element
        {
            Id = 4, FamilyInstancesHaveSill = facts.Contains("sill", StringComparison.Ordinal), FamilyInstancesHaveHostOffset = facts.Contains("offset", StringComparison.Ordinal),
        };
        var info = new RevitFileInfo { Elements = [instance, new Element { Id = 3, SymbolFamilyId = 4 }, family] };
        var names = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false).Select(property => property.Name).ToList();
        Assert.Equal(sill, names.Contains("Sill Height"));
        Assert.Equal(offset, names.Contains("Offset from Host"));
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(0, 1, false)]
    // a brace
    [InlineData(1, 2, false)]
    public void StickSymbolLocationIsListedOnlyWithASymbolicRepresentationOfTheFamily(int representation, int structuralType, bool listed)
    {
        var beam = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_StructuralFraming, NativeStructuralType = structuralType,
            Parameters = [Stored(BuiltInParameter.STRUCTURAL_STICK_SYMBOL_LOCATION, 0), Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3)],
        };
        var family = new Element { Id = 4, FamilySymbolicRepresentation = representation };
        var info = new RevitFileInfo { Elements = [beam, new Element { Id = 3, SymbolFamilyId = 4 }, family] };
        Assert.Equal(listed, new SceneParameters(RvtDocument.FromInfo(info)).Read(beam, isType: false)
            .Any(property => property.Name == "Stick Symbol Location"));
    }

    [Theory]
    [InlineData("", 0, true, false)]
    [InlineData("1772:m_elevationFixed", 1, false, false)]
    [InlineData("1773:m_inPlace", 1, false, false)]
    [InlineData("1773:m_is2d", 1, false, false)]
    [InlineData("1773:m_isModel", 0, false, false)]
    [InlineData("1773:m_isCurtainPanel", 1, false, false)]
    [InlineData("1772:m_bHasAnyDummyRefs", 1, false, false)]
    // a family hosted by a wall
    [InlineData("1772:m_refTypeIds@0", 1, false, true)]
    [InlineData("1772:m_refTypeIds@0", 7, true, false)]
    [InlineData("1772:m_refTypeIds@0 1772:m_elevationFixed", 1, false, false)]
    public void FamilySaysWhetherItsInstancesHaveAnOffsetOrASill(string fields, int value, bool offset, bool sill)
    {
        var state = new ParsingState();
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        foreach (string field in new[] { "1772:m_refTypeIds@0", "1772:m_elevationFixed", "1772:m_bHasAnyDummyRefs", "1773:m_inPlace", "1773:m_isCurtainPanel",
            "1773:m_isCrvDriven", "1773:m_is2d" }) native.Fields[field] = 0;
        native.Fields["1773:m_isModel"] = 1;
        native.Fields["1773:m_categoryId"] = (int)BuiltInCategory.OST_Furniture;
        foreach (string field in fields.Split(' ', StringSplitOptions.RemoveEmptyEntries)) native.Fields[field] = value;
        var family = new Element { Id = 102 };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [family] }, state, sceneOnly: true);
        Assert.Equal((offset, sill), (family.FamilyInstancesHaveHostOffset, family.FamilyInstancesHaveSill));
    }

    [Theory]
    [InlineData(0, 0, 0, "None")]
    [InlineData(920, 1, 0, "Generic")]
    [InlineData(920, 1, 1, "Other")]
    [InlineData(1709, 0, 0, "Other")]
    public void CurveDriverOfAnInstanceIsKept(int driver, int references, int useOffsetPosition, string expected)
    {
        var state = new ParsingState();
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        native.Fields["1794:m_pCurveDriver"] = driver;
        native.Fields["1794:m_refs#"] = references;
        native.Fields["1794:m_useOffsetPos"] = useOffsetPosition;
        var instance = new Element { Id = 102 };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [instance] }, state, sceneOnly: true);
        Assert.Equal(expected, instance.FamilyCurveDriver.ToString());
    }

    [Theory]
    [InlineData((int)BuiltInCategory.OST_StructuralColumns, false)]
    [InlineData((int)BuiltInCategory.OST_Furniture, true)]
    public void ColumnHasNoSecondLevelBesideItsOwn(int category, bool listed)
    {
        var element = new Element
        {
            Id = 1, CategoryId = category,
            Parameters = [Reference(BuiltInParameter.LEVEL_PARAM, Level), Reference(BuiltInParameter.FAMILY_LEVEL_PARAM, Phase)],
        };
        Assert.Equal(listed, Read(element).Contains(("Level", "New Construction")));
    }

    [Theory]
    [InlineData("resolved", "Level 1")]
    [InlineData("missing", "New Construction")]
    [InlineData("no value", "New Construction")]
    public void ColumnFamilyLevelIsKeptUnlessTheAssociationLevelIsListed(string association, string expected)
    {
        var level = Reference(BuiltInParameter.LEVEL_PARAM, association == "missing" ? 999 : Level);
        if (association == "no value") level.HasNoRevitValue = true;
        var element = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Columns,
            Parameters = [level, Reference(BuiltInParameter.FAMILY_LEVEL_PARAM, Phase)],
        };
        Assert.Equal([("Level", expected)], Read(element));
    }

    [Theory]
    // no references: the offset flag is not consulted
    [InlineData(0, 897, 1, true)]
    // an ordinary reference: both follow the stored flag
    [InlineData(1, 897, 0, true)]
    [InlineData(1, 897, 1, false)]
    // an adaptive component: FlexGeomInstFamRef as the first reference
    [InlineData(1, 1903, 0, false)]
    public void SillAndOffsetFromHostFollowTheReferencesAndTheOffsetFlagOfTheInstance(int references, int firstReference, int useOffsetPosition, bool listed)
    {
        foreach (var (category, parameter, caption, family) in new[]
        {
            (BuiltInCategory.OST_Doors, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, "Sill Height",
                new Element { Id = 4, FamilyInstancesHaveSill = true }),
            (BuiltInCategory.OST_Furniture, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, "Offset from Host",
                new Element { Id = 4, FamilyInstancesHaveHostOffset = true }),
        })
        {
            var state = new ParsingState();
            var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
            native.Fields["1794:m_pCurveDriver"] = 0;
            native.Fields["1794:m_refs#"] = references;
            native.Fields["1794:m_refs@0"] = firstReference;
            native.Fields["1794:m_useOffsetPos"] = useOffsetPosition;
            var instance = new Element { Id = 102, CategoryId = (int)category, NativeHeaderCategoryId = (int)category };
            ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [instance] }, state, sceneOnly: true);
            instance.Parameters.AddRange([Stored(parameter, 2.0), Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3)]);
            var info = new RevitFileInfo { Elements = [instance, new Element { Id = 3, SymbolFamilyId = 4 }, family] };
            var names = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false).Select(property => property.Name).ToList();
            Assert.Equal(listed, names.Contains(caption));
        }
    }

    // The stored offset is the one shown; the origin of the instance is only its fallback under the same key.
    [Theory]
    [InlineData(true, "152.4 mm")]
    [InlineData(false, "609.6 mm")]
    public void StoredOffsetFromHostWinsOverTheOriginOfTheInstance(bool stored, string expected)
    {
        var instance = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Furniture, NativeHeaderCategoryId = (int)BuiltInCategory.OST_Furniture,
            InstanceOriginZ = 2.0, Placement = new InstancePlacement(null, null, null, null, false) { CurveDriverIsNull = true },
            Parameters = [Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3)],
        };
        if (stored) instance.Parameters.Add(Stored(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, 0.5));
        var family = new Element { Id = 4, FamilyInstancesHaveHostOffset = true };
        var info = new RevitFileInfo { Elements = [instance, new Element { Id = 3, SymbolFamilyId = 4 }, family] };
        var texts = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false)
            .Where(property => property.Name == "Offset from Host").Select(property => property.Value.Text).ToList();
        Assert.Equal([expected], texts);
    }

    // The unset sentinel of a double is a finite number: it is no offset or elevation, in feet or in any other unit.
    [Theory]
    [InlineData(1e30, false)]
    [InlineData(-1e30, false)]
    [InlineData(double.NaN, false)]
    [InlineData(1.0, true)]
    public void AnUnsetPlacementLengthIsNotListedAsOffsetFromHost(double elevation, bool listed)
    {
        var instance = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Furniture, NativeHeaderCategoryId = (int)BuiltInCategory.OST_Furniture,
            FamilyCurveDriver = FamilyCurveDriverKind.Generic, Placement = new InstancePlacement(elevation, null, null, null, false),
            Parameters = [Reference(BuiltInParameter.ELEM_TYPE_PARAM, 3)],
        };
        var family = new Element { Id = 4, FamilyInstancesHaveHostOffset = true };
        var info = new RevitFileInfo { Elements = [instance, new Element { Id = 3, SymbolFamilyId = 4 }, family] };
        var names = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, isType: false).Select(property => property.Name).ToList();
        Assert.Equal(listed, names.Contains("Offset from Host"));
    }

    // Revit lists a base attachment of a curved wall as of a straight one, and not for a fill of an opening.
    [Theory]
    [InlineData("SWall")]
    [InlineData("ArcWall")]
    public void AWallWithAVerifiedBaseAttachmentListsItWhateverItsClass(string recordClass)
    {
        var attached = Stored(BuiltInParameter.WALL_BOTTOM_IS_ATTACHED, 1);
        attached.FromNativeFields = false;
        var wall = new Element { Id = 1, NativeRootClassName = recordClass, SerializedWallJoinedToBase = true, Parameters = [attached] };
        Assert.Contains(("Base is Attached", "Yes"), Read(wall));
        wall.FillsRemovedOpening = true;
        Assert.DoesNotContain(("Base is Attached", "Yes"), Read(wall));
    }

    [Fact]
    public void ACurvedWallWithoutAVerifiedBaseAttachmentListsNone()
    {
        var attached = Stored(BuiltInParameter.WALL_BOTTOM_IS_ATTACHED, 1);
        attached.FromNativeFields = false;
        var wall = new Element { Id = 1, NativeRootClassName = "ArcWall", SerializedWallJoinedToBase = null, Parameters = [attached] };
        Assert.DoesNotContain(("Base is Attached", "Yes"), Read(wall));
    }

    [Theory]
    [InlineData(0, "No")]
    [InlineData(1, "Yes")]
    public void WallThatIsNotStructuralHasNoAnalyticalModel(int structural, string expected)
    {
        var wall = new Element
        {
            Id = 1, NativeRootClassName = "SWall",
            Parameters = [Stored(BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, 1), Stored(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, structural)],
        };
        Assert.Contains((Caption((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL), expected), Read(wall));
    }

    [Fact]
    public void YesNoWithAnotherNumberIsLeftOut() =>
        Assert.Empty(Read(new Element { Id = 1, Parameters = [Stored(BuiltInParameter.WALL_TOP_IS_ATTACHED, -1)] }));

    private static string Caption(int id)
    {
        Assert.True(CompactLabels.TryGetParameterLabel(id, out string label));
        return label;
    }

    [Theory]
    [InlineData("SysPanelFamSym", true)]
    [InlineData("FamilySymbol", false)]
    public void AreaOfACurtainPanelIsTheOneOfTheReaderOnlyForASystemPanel(string typeClass, bool listed)
    {
        var area = Stored(BuiltInParameter.HOST_AREA_COMPUTED, 100.0);
        area.FromNativeFields = false;
        var panel = new Element
        {
            Id = 1, NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels,
            Parameters = [area, Reference(BuiltInParameter.ELEM_TYPE_PARAM, 2)],
        };
        var type = new Element { Id = 2, NativeRootClassName = typeClass, CategoryId = (int)BuiltInCategory.OST_CurtainWallPanels };
        var info = new RevitFileInfo { Elements = [panel, type], GeometryUndecoded = true };
        Assert.Equal(listed, new SceneParameters(RvtDocument.FromInfo(info)).Read(panel, isType: false).Any(property => property.Name == "Area"));
    }

    private static ParsingState Definitions(string? spec = null)
    {
        var state = new ParsingState();
        void Add(int id, int definitionClass, string caption, string? spec = null)
        {
            var np = new TfBlockDeserializer.NativeParams();
            np.Fields["2870:m_pParamDef.class"] = definitionClass;
            np.Fields["301:m_paramElemId"] = id;
            np.Fields["301:m_groupElemId"] = -1;
            np.StringFields["301:m_caption"] = caption;
            if (spec != null) np.StringFields["612:m_specTypeId"] = spec;
            state.ElemClassIdx[(uint)id] = 2874;
            state.NativeParams[(uint)id] = np;
        }
        Add(10, 606, "Note");
        Add(12, 2866, "Fire Rated");
        Add(14, 2781, "Finish");
        Add(15, 612, "Depth", "autodesk.spec.aec:length-1.0.0");
        Add(16, 612, "Load", "autodesk.spec.aec.electrical:power-1.0.0");
        Add(17, 612, "Pressure", "autodesk.spec.aec.piping:pressure-1.0.0");
        Add(18, 612, "Duct width", "autodesk.spec.aec.hvac:ductSize-1.0.0");
        if (spec != null) Add(19, 612, "Value", spec);
        return state;
    }

    [Fact]
    public void SceneReadKeepsTheNumbersAndTextsOfTheFamily()
    {
        var state = Definitions();
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        state.ElemClassIdx[102] = 1794;
        native.NamedParams.Add(new(10, "Left hung", 0, 0, 0, true, false));
        native.NamedParams.Add(new(12, null, 0, 0, 1, true, false));
        native.NamedParams.Add(new(14, null, 0, -1, 0, true, false));
        native.NamedParams.Add(new(15, null, 0.5, 0, 0, true, false));
        native.NamedParams.Add(new(16, null, 100 / 0.09290304, 0, 0, true, false));
        native.NamedParams.Add(new(17, null, 3, 0, 0, true, false));
        state.UserParameters = UserParameterCatalog.BuildDefinitions(state);

        var element = new Element { Id = 102 };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state, sceneOnly: true);
        // the unit of a pressure is not listed
        Assert.Equal([("Depth", "152.4 mm"), ("Finish", "<By Category>"), ("Fire Rated", "Yes"), ("Load", "100 W"), ("Note", "Left hung")],
            Read(element, definitions: state.UserParameters).Order());

        // Any other read is as before: only the kinds the store of the definitions tells.
        var exported = new Element { Id = 102 };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [exported] }, state);
        Assert.Equal([12, 14], exported.Parameters.Where(parameter => parameter.Id > 0).Select(parameter => parameter.Id).Order());
    }

    [Fact]
    public void DefinitionSaysWhichSlotOfARecordHoldsTheValue()
    {
        var state = Definitions();
        var native = state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        state.ElemClassIdx[102] = 1794;
        native.NamedParams.Add(new(15, null, 0.5, 0, 0, true, false));
        state.UserParameters = UserParameterCatalog.BuildDefinitions(state);

        // another decoder guessed an integer for a length
        var element = new Element { Id = 102, Parameters = [new() { Id = 15, StorageType = StorageType.Integer, Value = 0 }] };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal([("Depth", "152.4 mm")], Read(element, definitions: state.UserParameters));
    }

    [Fact]
    public void LengthOfAnotherSpecHasTheUnitTheReaderResolves()
    {
        var width = new Parameter
        {
            Id = 18, Value = 1.0, StorageType = StorageType.Double, SpecType = "autodesk.spec.aec.hvac:ductSize-1.0.0", UnitSymbol = "mm", ConversionFactor = 304.8,
            Definition = new Definition { Id = 18, Name = "Duct width" },
        };
        Assert.Equal([("Duct width", "304.8 mm")], Read(new Element { Id = 1, Parameters = [width] }, definitions: UserParameterCatalog.BuildDefinitions(Definitions())));
    }

    [Theory]
    [InlineData(1.25, true, false)]
    [InlineData(1.25, true, true)]
    [InlineData(1.5, false, false)]
    [InlineData(1.5, false, true)]
    public void ValueTheReaderHadBeforeIsListedWhenTheFileStoresTheSame(double stored, bool listed, bool withArchive)
    {
        using var stream = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(stream));
        var state = new ParsingState { SceneOnly = true, ArchiveSceneParameters = withArchive ? archive.Archive : null };
        state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[102].Doubles.Add(((int)BuiltInParameter.WALL_BASE_OFFSET, stored));
        var offset = Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.25);
        offset.FromNativeFields = false;
        var element = new Element { Id = 102, Parameters = [offset] };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state, sceneOnly: true);
        var value = element.ReadParameters.Single(parameter => parameter.Id == (int)BuiltInParameter.WALL_BASE_OFFSET);
        Assert.Equal(1.25, value.Value);
        Assert.False(value.FromNativeFields);
        Assert.Equal(listed, value.EqualsNativeFields);
        Assert.Equal(listed ? [("Base Offset", "381 mm")] : [], Read(element));
    }

    [Fact]
    public void DoorOperationIsWrittenOnceForAType()
    {
        const string operationKey = "revit:bip:-1001211";
        var type = new Element
        {
            Id = 1, NativeRootClassName = "FamilySymbol", NativeIsSymbol = true, CategoryId = (int)BuiltInCategory.OST_Doors,
            Parameters = [Stored(BuiltInParameter.DOOR_OPERATION_TYPE, "Single Swing Left")],
        };
        var properties = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [type] })).Read(type, isType: true);
        Assert.Equal(1, properties.Count(property => property.Key == operationKey));
        var operation = Assert.Single(properties, property => property.Key == operationKey);
        Assert.Equal("Operation", operation.Name);
        Assert.Equal("Single Swing Left", operation.Value.Text);
    }

    [Fact]
    public void ManyUserTextParametersAreAllListed()
    {
        var element = new Element
        {
            Id = 1,
            Parameters = Enumerable.Range(1, 2000).Select(id => new Parameter
            {
                Id = id, Value = "Text " + id, StorageType = StorageType.String,
                Definition = new Definition { Id = id, Name = "Note " + id },
            }).ToList(),
        };
        var properties = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [element] })).Read(element, isType: false);
        Assert.Equal(2000, properties.Count);
    }

    [Fact]
    public void ParameterWithoutAKnownNameIsLeftOut()
    {
        static Parameter User(string? name) => new() { Id = 20, Value = "Text", StorageType = StorageType.String, Definition = new Definition { Id = 20, Name = name! } };
        Assert.Empty(Read(new Element { Id = 1, Parameters = [User("revit.local.family:0123-1.0.0")] }));
        Assert.Empty(Read(new Element { Id = 1, Parameters = [User(null)] }));
        Assert.Equal([("Note", "Text")], Read(new Element { Id = 1, Parameters = [User("Note")] }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EqualPropertiesShareOnlyImmutableStringsWhenAsked(bool shareEqual)
    {
        static Element Wall(int id, double offset) => new()
        {
            Id = id,
            Parameters = [Stored(BuiltInParameter.WALL_BASE_OFFSET, offset), Stored(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL, 1)],
        };
        Element[] walls = [Wall(1, 1.25), Wall(2, 1.25), Wall(3, 2.5)];
        var parameters = new SceneParameters(RvtDocument.FromInfo(new RevitFileInfo { Elements = [.. walls] }), shareEqual);
        var read = walls.Select(wall => parameters.Read(wall, isType: false)).ToList();
        Assert.Equal(["381 mm", "381 mm", "762 mm"], read.Select(properties => properties[0].Value.Text));
        Assert.All(read, properties => Assert.Equal("revit:bip:" + (int)BuiltInParameter.WALL_BASE_OFFSET, properties[0].Key));
        Assert.NotSame(read[0][0], read[1][0]);
        Assert.NotSame(read[0][0], read[2][0]);
        Assert.NotSame(read[0][1], read[2][1]);
        Assert.Equal(shareEqual, ReferenceEquals(read[0][0].Value.Text, read[1][0].Value.Text));
        Assert.Equal(shareEqual, ReferenceEquals(read[0][0].Key, read[2][0].Key));
    }

    private const int Family = 320, Symbol = 321, Instance = 322, Roof = 323;

    private static List<(string Name, string Text)> ReadOfFamily(Element instance, Element family, bool readType = false)
    {
        var symbol = new Element { Id = Symbol, SymbolFamilyId = Family, CategoryId = family.CategoryId };
        instance.Parameters.Add(Reference(BuiltInParameter.ELEM_TYPE_PARAM, Symbol));
        family.Id = Family;
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [instance, symbol, family, new Element { Id = Roof, CategoryId = (int)BuiltInCategory.OST_Roofs }],
        });
        return new SceneParameters(document).Read(readType ? symbol : instance, readType)
            .Select(property => (property.Name, property.Value.Text)).ToList();
    }

    [Fact]
    public void InstanceOffsetsFollowFromTheStoredPlacement()
    {
        var instance = new Element
        {
            Id = Instance, TypeId = Symbol, CategoryId = (int)BuiltInCategory.OST_Furniture, NativeRootClassName = "FamilyInstance",
            Placement = new InstancePlacement(null, 0, -1, -1, false) { CurveDriverIsNull = true }, InstanceOriginZ = 1, InstanceIsUnanchored = true,
            Parameters = [Stored(BuiltInParameter.INSTANCE_OFFSET_POS_PARAM, 1)],
        };
        var family = new Element { FamilyElevationIsFixed = true, UnhostedFamilyIsInPlace = false };
        Assert.Equal([("Moves With Nearby Elements", "No"), ("Elevation from Level", "304.8 mm"), ("Export to IFC", "By Type")], ReadOfFamily(instance, family));

        // a driven or connected instance keeps the flag unlisted
        instance.InstanceIsUnanchored = null;
        instance.Parameters.RemoveAll(parameter => parameter.DefinitionName == "ELEM_TYPE_PARAM");
        Assert.Equal([("Elevation from Level", "304.8 mm"), ("Export to IFC", "By Type")], ReadOfFamily(instance, family));

        // a line is no family instance and keeps it
        var line = new Element { Id = 1, NativeRootClassName = "CurveElem", Parameters = [Stored(BuiltInParameter.INSTANCE_OFFSET_POS_PARAM, 0)] };
        Assert.Equal([("Moves With Nearby Elements", "No")], Read(line));
    }

    [Theory]
    // on a level: the height of the origin
    [InlineData("Level", (int)BuiltInCategory.OST_Levels, 0.0, 5, 1.0)]
    // on a floor of the same level only, above the top that the offset of the floor gives
    [InlineData("Floor", (int)BuiltInCategory.OST_Floors, 0.0, 5, 1.0)]
    [InlineData("Floor", (int)BuiltInCategory.OST_Floors, 0.5, 5, 1.5)]
    [InlineData("Floor", (int)BuiltInCategory.OST_Floors, 0.0, 6, null)]
    // in a wall: what the instance stores
    [InlineData("SWall", (int)BuiltInCategory.OST_Walls, 0.0, 5, 2.0)]
    [InlineData("RoofSoffit", (int)BuiltInCategory.OST_RoofSoffit, 0.0, 5, null)]
    public void ElevationOfAHostedInstanceDependsOnItsHost(string hostClass, int hostCategory, double floorOffset, int hostLevel, double? feet)
    {
        var host = new Element
        {
            Id = 7, NativeRootClassName = hostClass, CategoryId = hostCategory,
            Parameters = [Stored(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, floorOffset), Reference(BuiltInParameter.LEVEL_PARAM, hostLevel)],
        };
        Assert.Equal(feet, ElevationOf(HostedInstance(), host));
    }

    private static Element HostedInstance() => new()
    {
        Id = Instance, TypeId = Symbol, CategoryId = (int)BuiltInCategory.OST_Furniture,
        Placement = new InstancePlacement(2, 5, -1, 7, false) { CurveDriverIsNull = true }, InstanceOriginZ = 1,
        Parameters = [Reference(BuiltInParameter.ELEM_TYPE_PARAM, Symbol)],
    };

    private static double? ElevationOf(Element instance, Element host)
    {
        var info = new RevitFileInfo
        {
            Elements = [instance, host, new Element { Id = Symbol, SymbolFamilyId = Family }, new Element { Id = Family, FamilyInstancesHaveSill = true }],
        };
        string? text = new SceneParameters(RvtDocument.FromInfo(info)).Read(instance, false)
            .Where(property => property.Name == "Elevation from Level").Select(property => property.Value.Text).SingleOrDefault();
        return text == null ? null : double.Parse(text.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture) / 304.8;
    }

    [Fact]
    public void ElevationOnAnUnleveledHostIsNotTakenFromTheOrigin()
    {
        // a roof with no level of the instance: the host adds to the height, so nothing is derived
        var roof = new Element { Id = 7, NativeRootClassName = "RoofSoffit", CategoryId = (int)BuiltInCategory.OST_RoofSoffit };
        var instance = HostedInstance();
        instance.Placement = new InstancePlacement(2, -1, -1, 7, false) { CurveDriverIsNull = true };
        Assert.Null(ElevationOf(instance, roof));
        // a level is the host of the origin, which is the height without a level
        var level = new Element { Id = 7, CategoryId = (int)BuiltInCategory.OST_Levels };
        Assert.Equal(1.0, ElevationOf(instance, level));
    }

    [Fact]
    public void FloorOffsetIsTakenAsZeroOnlyWhenTheFileStoresIt()
    {
        // the offset of the floor is not stored: it is not known to be zero
        var floor = new Element
        {
            Id = 7, NativeRootClassName = "Floor", CategoryId = (int)BuiltInCategory.OST_Floors,
            Parameters = [new Parameter { Id = (int)BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, Value = 0.0, StorageType = StorageType.Double },
                Reference(BuiltInParameter.LEVEL_PARAM, 5)],
        };
        Assert.Null(ElevationOf(HostedInstance(), floor));
    }

    [Fact]
    public void ElevationIsNotDerivedForAnUnseenCategoryOrADrivenInstanceOrOverAStoredValue()
    {
        var level = new Element { Id = 7, CategoryId = (int)BuiltInCategory.OST_Levels };
        var other = HostedInstance();
        other.CategoryId = (int)BuiltInCategory.OST_DuctFitting;
        Assert.Null(ElevationOf(other, level));
        var driven = HostedInstance();
        driven.FamilyCurveDriver = FamilyCurveDriverKind.Generic;
        driven.Placement = driven.Placement! with { CurveDriverIsNull = false };
        Assert.Null(ElevationOf(driven, level));
        var stored = HostedInstance();
        stored.Parameters.Add(Stored(BuiltInParameter.INSTANCE_ELEVATION_PARAM, 3.0));
        Assert.Equal(3.0, ElevationOf(stored, level));
    }

    [Theory]
    [InlineData("2022", "Apparent Load")]
    [InlineData("2027", "Apparent Power")]
    public void ApparentLoadIsNamedAsTheReleaseNamesIt(string release, string name)
    {
        var load = Stored(BuiltInParameter.RBS_ELEC_APPARENT_LOAD, 10.0);
        var element = new Element { Id = 1, Parameters = [load] };
        var info = new RevitFileInfo { Elements = [element], Metadata = new() { RevitVersion = release } };
        Assert.Equal(name, Assert.Single(new SceneParameters(RvtDocument.FromInfo(info)).Read(element, false)).Name);
    }

    [Fact]
    public void ASoffitDoesNotListItsRoomBounding()
    {
        var soffit = new Element { Id = 1, NativeRootClassName = "Floor", Parameters = [Stored(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, 0)] };
        Assert.Equal([("Room Bounding", "No")], Read(soffit));
        soffit.NativeRootClassName = "RoofSoffit";
        Assert.Empty(Read(soffit));
    }

    [Fact]
    public void HostOfAnUnhostedFamilyOnAWorkPlaneIsItsWorkPlane()
    {
        var instance = new Element
        {
            Id = Instance, TypeId = Symbol, Placement = new InstancePlacement(null, -1, -1, Roof, true),
            Parameters = [Stored(BuiltInParameter.INSTANCE_FREE_HOST_PARAM, "Basic Roof : Metal")],
        };
        Assert.Equal([("Work Plane", "Basic Roof : Metal")], ReadOfFamily(instance, new Element { UnhostedFamilyIsInPlace = false }));
        // the label of the element's own work plane is the one listed, not a second one from the host
        instance.Parameters.RemoveAll(parameter => parameter.DefinitionName == "ELEM_TYPE_PARAM");
        instance.Parameters.Add(Stored(BuiltInParameter.SKETCH_PLANE_PARAM, "Level : Level 1"));
        Assert.Equal([("Work Plane", "Level : Level 1")], ReadOfFamily(instance, new Element { UnhostedFamilyIsInPlace = false }));
        // one that cannot be shown leaves the host's
        instance.Parameters.RemoveAll(parameter => parameter.DefinitionName is "ELEM_TYPE_PARAM" or "SKETCH_PLANE_PARAM");
        var unnamed = Reference(BuiltInParameter.SKETCH_PLANE_PARAM, 900);
        unnamed.FromNativeFields = false;
        instance.Parameters.Add(unnamed);
        Assert.Equal([("Work Plane", "Basic Roof : Metal")], ReadOfFamily(instance, new Element { UnhostedFamilyIsInPlace = false }));
        // a face based family names the host
        instance.Parameters.RemoveAll(parameter => parameter.DefinitionName is "ELEM_TYPE_PARAM" or "SKETCH_PLANE_PARAM");
        Assert.Equal([("Host", "Basic Roof : Metal")], ReadOfFamily(instance, new Element()));
    }

    [Fact]
    public void AFramingMemberWithAWorkPlaneHostListsThatPlaneOnly()
    {
        // its sketch plane is on no datum: without the host it would read "<not associated>"
        var beam = new Element
        {
            Id = Instance, TypeId = Symbol, Placement = new InstancePlacement(null, -1, -1, Roof, true),
            NativeRootClassName = "FamilyInstance", CategoryId = (int)BuiltInCategory.OST_StructuralFraming, AssocSketchPlaneId = 900,
            Parameters = [Stored(BuiltInParameter.INSTANCE_FREE_HOST_PARAM, "Basic Roof : Metal")],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements =
            [
                beam, new Element { Id = Symbol, SymbolFamilyId = Family }, new Element { Id = Family, UnhostedFamilyIsInPlace = false },
                new Element { Id = Roof, CategoryId = (int)BuiltInCategory.OST_Roofs },
                new Element { Id = 900, NativeRootClassName = "SketchPlane", SketchPlaneDatumId = -1 },
            ],
        });
        beam.Parameters.Add(Reference(BuiltInParameter.ELEM_TYPE_PARAM, Symbol));
        var rows = new SceneParameters(document).Read(beam, false).Where(property => property.Name == "Work Plane");
        Assert.Equal(["Basic Roof : Metal"], rows.Select(property => property.Value.Text));
    }

    [Fact]
    public void LightSourceOfAFamilyIsListedOnItsTypeForTheNumbersSeenOnly()
    {
        var instance = new Element { Id = Instance, TypeId = Symbol };
        List<(string, string)> TypeOf(int bits, BuiltInCategory category)
        {
            instance.Parameters.Clear();
            return ReadOfFamily(instance, new Element { FamilyLightSourceBits = bits, CategoryId = (int)category }, readType: true);
        }
        Assert.Equal([("Light Source Definition (family)", "Point+Spherical")], TypeOf(17, BuiltInCategory.OST_LightingFixtures));
        Assert.Empty(TypeOf(99, BuiltInCategory.OST_LightingFixtures));
        Assert.Empty(TypeOf(17, BuiltInCategory.OST_Furniture));
    }
}
