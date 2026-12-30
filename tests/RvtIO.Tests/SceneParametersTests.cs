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
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [instance] }, state, new() { [1] = instance });

        var stored = instance.ReadParameters.Single(parameter => parameter.Id == (int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
        Assert.Equal(sceneOnly ? 0.25 : 4.0, stored.Value);
        string? text = Read(instance).Where(property => property.Name == Caption((int)BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM))
            .Select(property => property.Text).SingleOrDefault();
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
        Assert.Equal(sceneOnly ? [("Top Constraint", "Unconnected")] : [], texts);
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
    [InlineData(true, true, "3048 mm", 10.0)]
    [InlineData(false, false, null, 12.0)]
    [InlineData(false, true, null, 12.0)]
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
        }
        var info = new RevitFileInfo { Elements = [wall, level, upper] };
        ElementBuilder.PostProcess(info, new ParsingState { SceneOnly = sceneOnly }, sceneOnly: sceneOnly);

        Assert.Equal(expected, wall.ParameterById((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM)?.Value);
        Assert.Equal(text, Read(wall).SingleOrDefault(property => property.Name == "Unconnected Height").Text);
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
}
