using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The captions and texts of the parameters of a scene.</summary>
public class SceneParametersTests
{
    private const int Level = 311, Oak = 312, Phase = 313, Other = 314, Profile = 315;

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
    // the profile of a corner mullion, and a position whose text is not known
    [InlineData(-1, -2, null, null)]
    // an element without the names of a family type
    [InlineData(Other, -2, null, null)]
    public void MullionTypeHasTheProfileAndThePositionRevitShows(int profile, int position, string? profileText, string? positionText)
    {
        var profileParameter = Reference(BuiltInParameter.MULLION_PROFILE, profile);
        profileParameter.HasNoRevitValue = profile == -1;
        var positionParameter = Reference(BuiltInParameter.MULLION_POSITION, position);
        positionParameter.HasNoRevitValue = false;
        var read = Read(new Element { Id = 1, Parameters = [profileParameter, positionParameter, Reference(BuiltInParameter.MATERIAL_ID_PARAM, Oak)] }, isType: true);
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

    [Fact]
    public void ParametersOfOneCaptionAndTextAreWrittenOnce()
    {
        var element = new Element
        {
            Id = 1, Parameters = [Reference(BuiltInParameter.LEVEL_PARAM, Level), Reference(BuiltInParameter.SCHEDULE_LEVEL_PARAM, Level)],
        };
        Assert.Equal([("Level", "Level 1")], Read(element));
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
    [InlineData((int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, false)]
    [InlineData((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, false)]
    [InlineData((int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, true)]
    [InlineData((int)BuiltInParameter.STRUCTURAL_ANALYTICAL_MODEL, true)]
    public void StoredNoThatARuleOfTheReaderReplacesIsNotListedAsYes(int id, bool sceneRead)
    {
        var flag = Stored((BuiltInParameter)id, 0);
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters = [flag, Stored(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, 1)],
        };
        var state = new ParsingState { ArchiveSceneParameters = sceneRead ? _ => { } : null };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [wall] }, state, new() { [1] = wall }, sceneOnly: sceneRead);

        // The exports keep the value of the rule; a scene read keeps the one of the file.
        Assert.Equal(sceneRead ? 0 : 1, flag.Value);
        string? text = Read(wall).Where(property => property.Name == Caption(id)).Select(property => property.Text).SingleOrDefault();
        Assert.Equal(sceneRead ? "No" : null, text);
    }

    // fromFields: the value is one the file's fields gave the reader, else one that was there already and they agree with.
    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 0)]
    [InlineData(false, true, 0)]
    public void AnArchivedStoredValueIsReplacedOnlyWhereTheExportReplacedIt(bool fromFields, bool sceneOnly, int expected)
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var flag = Stored(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, 0);
        flag.FromNativeFields = fromFields;
        flag.EqualsNativeFields = !fromFields;
        var wall = new Element
        {
            Id = 1, CategoryId = (int)BuiltInCategory.OST_Walls, NativeRootClassName = "SWall",
            Parameters = [flag, Stored(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, 1)],
        };
        archive.Archive(wall);

        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [wall] }, state, new() { [1] = wall }, sceneOnly: sceneOnly);

        Assert.Equal(expected, wall.Parameters.Single(parameter => parameter.Id == (int)BuiltInParameter.WALL_ATTR_ROOM_BOUNDING).Value);
    }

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

    private static ParsingState Definitions()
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
    [InlineData(1.25, true)]
    [InlineData(1.5, false)]
    public void ValueTheReaderHadBeforeIsListedWhenTheFileStoresTheSame(double stored, bool listed)
    {
        var state = new ParsingState();
        state.NativeParams[102] = new TfBlockDeserializer.NativeParams();
        state.NativeParams[102].Doubles.Add(((int)BuiltInParameter.WALL_BASE_OFFSET, stored));
        var offset = Stored(BuiltInParameter.WALL_BASE_OFFSET, 1.25);
        offset.FromNativeFields = false;
        var element = new Element { Id = 102, Parameters = [offset] };
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state);
        Assert.Equal(1.25, offset.Value);
        Assert.False(offset.FromNativeFields);
        Assert.Equal(listed ? [("Base Offset", "381 mm")] : [], Read(element));
    }

    [Fact]
    public void ParameterWithoutAKnownNameIsLeftOut()
    {
        static Parameter User(string? name) => new() { Id = 20, Value = "Text", StorageType = StorageType.String, Definition = new Definition { Id = 20, Name = name! } };
        Assert.Empty(Read(new Element { Id = 1, Parameters = [User("revit.local.family:0123-1.0.0")] }));
        Assert.Empty(Read(new Element { Id = 1, Parameters = [User(null)] }));
        Assert.Equal([("Note", "Text")], Read(new Element { Id = 1, Parameters = [User("Note")] }));
    }
}
