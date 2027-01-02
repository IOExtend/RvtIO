using System.Globalization;
using System.Reflection;
using IOScene;
using RvtIO.BuiltIns;
using RvtIO.Compact;
using RvtIO.Meshes;
using RvtIO.Model;
using RvtIO.Parsing;
using RvtIO.Scene;
using Xunit;

namespace RvtIO.Tests;

/// <summary>The scene of <see cref="RvtSceneReader"/> on synthetic meshes and elements: instancing, mirrored placements, local
/// origins, feet to metres, element facts, IFC GlobalIds, property sets and their display text, materials, the diagnostics of
/// incomplete geometry and those of a damaged read.</summary>
public class RvtSceneReaderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SceneReaderUsesSourceGeometryOnlyWhenRequested(bool readSourceGeometry)
    {
        var options = new RvtSceneOptions();
        Assert.False(options.ReadSourceSceneGeometry);
        options.ReadSourceSceneGeometry = readSourceGeometry;

        var reader = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), options);
        Assert.Equal(readSourceGeometry, reader.ReadSourceSceneGeometry);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SceneNameCandidatesKeepElementAndParameterNamePriorities(bool keepExportProvenance)
    {
        var state = new RvtIO.Internal.ParsingState { KeepExportProvenance = keepExportProvenance };
        state.ElementNameTable[1] = "Table name";
        state.NativeElementNames[1] = "Native name";
        state.NativeElementNames[2] = "Native name";
        state.WideNames[2] = "Wide name";
        state.WideNames[3] = "Wide name";
        state.WideNames[4] = " ";
        state.ElemStrings[1] = ["Block name", "&Block caption"];
        state.ElemStrings[4] = ["1234", "First block name", "Later block name"];
        state.ElemStrings[5] = ["1234", "autodesk.parameter.key"];
        state.ElemStrings[6] = ["&First caption", "&Later caption"];
        state.ElemScanStrings[4] = ["Scan name"];
        state.ElemScanStrings[5] = ["1234", "First scan name", "Later scan name"];
        state.ElemScanStrings[7] = ["&Scan caption"];
        state.ForgeParamDefs[1] = ("autodesk.parameter.key", "Forge caption");
        state.ForgeParamDefs[6] = ("autodesk.parameter.other", null);

        ElementBuilder.CompactSceneNameCandidates(state);

        Assert.Equal("Table name", ElementBuilder.ResolveElementName(1, state));
        Assert.Equal("Native name", ElementBuilder.ResolveElementName(2, state));
        Assert.Equal("Wide name", ElementBuilder.ResolveElementName(3, state));
        Assert.Equal("First block name", ElementBuilder.ResolveElementName(4, state));
        Assert.Equal("First scan name", ElementBuilder.ResolveElementName(5, state));
        Assert.Null(ElementBuilder.ResolveElementName(8, state));
        var captions = ElementBuilder.CollectParameterDefinitionNames(state);
        Assert.Equal(2, captions.Count);
        Assert.Equal("Forge caption", captions[1]);
        Assert.Equal("First caption", captions[6]);
        Assert.Equal(keepExportProvenance ? 4 : 0, state.ElemStrings.Count);
        Assert.Equal(keepExportProvenance ? 3 : 0, state.ElemScanStrings.Count);
    }

    [Fact]
    public void EmptyPagedParametersRemainEditableWithoutWritingScratch()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var first = new Element();
        var second = new Element();

        scratch.ArchiveParameters(first);
        scratch.ArchiveParameters(second);

        Assert.Same(Array.Empty<Parameter>(), first.ReadParameters);
        Assert.Same(first.ReadParameters, second.ReadParameters);
        Assert.Equal(0L, stream.Length);

        first.Parameters.Add(new Parameter { Id = 5, Value = 12, StorageType = StorageType.Integer });
        Assert.Empty(second.ReadParameters);
        scratch.ArchiveParameters(first);
        Assert.Equal(12, Assert.Single(first.ReadParameters).Value);

        first.Parameters.Clear();
        scratch.ArchiveParameters(first);
        Assert.Same(second.ReadParameters, first.ReadParameters);
        Assert.NotSame(first.Parameters, second.Parameters);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeReferenceScanSkipsOnlyTheInstanceBeingResolved(bool paged)
    {
        var levelA = new Element { Id = 10, TypeId = 400, CategoryId = -2000240 };
        var levelB = new Element { Id = 11, TypeId = 400, CategoryId = -2000240 };
        levelA.Parameters.Add(new Parameter { Id = -1007102, Value = 4d, StorageType = StorageType.Double });
        var wall = new Element { Id = 12, TypeId = 400, CategoryId = -2000011, BoundingBox = [0, 0, 9, 1, 1, 12] };
        var nextWall = new Element { Id = 13, TypeId = 400, CategoryId = -2000011, BoundingBox = [0, 0, 10, 1, 1, 12] };
        var type = new Element { Id = 400 };
        type.SetReferences(Enumerable.Range(1000, 64).Prepend(levelB.Id).Prepend(levelA.Id), editable: !paged);
        var info = new RevitFileInfo { Elements = [levelA, levelB, wall, nextWall, type] };
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        if (paged)
        {
            scratch.ArchiveGeometry(type);
            scratch.ArchiveParameters(levelA);
        }
        var state = new RvtIO.Internal.ParsingState
        {
            KeepExportProvenance = !paged,
            ArchiveSceneParameters = paged ? scratch.ArchiveParameters : null,
        };

        ElementBuilder.EnrichTypeLevelBips(info, state, info.Elements.ToDictionary(element => element.Id));

        Assert.Equal(levelB.Id, FamilyLevel(levelA));
        Assert.Equal(levelA.Id, FamilyLevel(levelB));
        Assert.Equal(levelA.Id, FamilyLevel(wall));
        Assert.Equal(5d, Elevation(wall));
        Assert.Equal(6d, Elevation(nextWall));

        static int FamilyLevel(Element element) =>
            Assert.IsType<int>(Assert.Single(element.ReadParameters, parameter => parameter.Id == -1001352).Value);
        static double Elevation(Element element) =>
            Assert.IsType<double>(Assert.Single(element.ReadParameters, parameter => parameter.Id == -1001360).Value);
    }

    [Fact]
    public void CurveLengthsKeepStoredAndDerivedValuesOnParameterPages()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var derived = new Element { Id = 1, Location = new LocationCurve { Length = 3 } };
        var stored = new Element
        {
            Id = 2,
            Location = new LocationCurve { Length = 3 },
            Parameters =
            [
                new Parameter { Id = -1004005, StorageType = StorageType.Double, Value = 5d },
            ],
        };
        scratch.ArchiveParameters(derived);
        scratch.ArchiveParameters(stored);

        ElementBuilder.AddCurveLengths(new RevitFileInfo { Elements = [derived, stored] }, scratch.ArchiveParameters);

        static double Length(Element element)
        {
            Assert.IsNotType<List<Parameter>>(element.ReadParameters);
            return Assert.IsType<double>(Assert.Single(element.ReadParameters, parameter => parameter.Id == -1004005).Value);
        }
        Assert.Equal(3d, Length(derived));
        Assert.Equal(5d, Length(stored));
    }

    [Fact]
    public void RoomAndSheetPassesArchiveTheirEditsBeforeTheNextPass()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var room = new Element { Id = 1, CategoryId = -2000160, Name = "Office", SerializedRoomPhaseId = 0 };
        var sheet = new Element { Id = 2, CategoryId = -2003100, References = [3] };
        var view = new Element { Id = 3, CategoryId = -2000279 };
        var info = new RevitFileInfo { Elements = [room, sheet, view] };
        var index = info.Elements.ToDictionary(element => element.Id);
        var state = new RvtIO.Internal.ParsingState
        {
            ArchiveSceneParameters = scratch.ArchiveParameters,
            SheetInfo = { [2] = ("A-01", "2026-11-24") },
            ViewNames = { [3] = "Plan" },
        };

        ElementBuilder.ApplyRoomParams(info, index, scratch.ArchiveParameters);
        typeof(ElementBuilder).GetMethod("ApplySheetParams", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [info, state, index]);

        Assert.Equal("Office", Value(room, -1006900));
        Assert.Equal(0, Value(room, -1012112));
        Assert.Equal("A-01", Value(sheet, -1007401));
        Assert.Equal("A-01", Value(view, -1006601));
        Assert.Equal("Plan", Value(view, -1005112));

        static object? Value(Element element, int id)
        {
            Assert.IsNotType<List<Parameter>>(element.ReadParameters);
            return Assert.Single(element.ReadParameters, parameter => parameter.Id == id).Value;
        }
    }

    [Fact]
    public void DetailCurveFlagsAreUpdatedOnParameterPages()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var modelCurve = new Element { Id = 1, SerializedOwnerDbViewId = 0 };
        var detailCurve = new Element
        {
            Id = 2,
            SerializedOwnerDbViewId = 42,
            Parameters = [new Parameter { Id = -1004011, StorageType = StorageType.Integer, Value = 0 }],
        };
        var other = new Element { Id = 3, SerializedOwnerDbViewId = 42 };
        var data = new RevitFileInfo { Elements = [modelCurve, detailCurve, other] };
        scratch.ArchiveParameters(detailCurve);

        ElementBuilder.ApplyDetailCurveFlag(data, new Dictionary<uint, ushort> { [1] = 838, [2] = 838, [3] = 839 },
            scratch.ArchiveParameters);

        Assert.Equal(0, Flag(modelCurve));
        Assert.Equal(1, Flag(detailCurve));
        Assert.Empty(other.ReadParameters);

        static int Flag(Element element)
        {
            Assert.IsNotType<List<Parameter>>(element.ReadParameters);
            return Assert.IsType<int>(Assert.Single(element.ReadParameters, parameter => parameter.Id == -1004011).Value);
        }
    }

    [Fact]
    public void ArchivedTypeReferencesUseTheFirstValidParameterAndTrackEdits()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                TypeParameter("ELEM_TYPE_PARAM", -1),
                TypeParameter("ELEM_FAMILY_AND_TYPE_PARAM", 7),
                TypeParameter("ELEM_TYPE_PARAM", 10),
                TypeParameter("ELEM_TYPE_PARAM", 12),
            ],
        };

        scratch.ArchiveParameters(element);
        Assert.Equal(10, element.FamilyTypeId);
        Assert.Equal(7, element.GetTypeReferenceId(includeFamilyAndType: true));

        element.Parameters[1].Value = 0;
        element.Parameters[2].Definition!.Name = "Unrelated";
        Assert.Equal(12, element.FamilyTypeId);
        Assert.Equal(12, element.GetTypeReferenceId(includeFamilyAndType: true));

        scratch.ArchiveParameters(element);
        Assert.Equal(12, element.FamilyTypeId);
        Assert.Equal(12, element.GetTypeReferenceId(includeFamilyAndType: true));
        Assert.IsNotType<List<Parameter>>(element.ReadParameters);

        static Parameter TypeParameter(string name, int value) => new()
        {
            Definition = new Definition { Name = name },
            StorageType = StorageType.ElementId,
            Value = value,
        };
    }

    [Fact]
    public void ArchivedParameterSummaryPreservesDuplicateOrderAndEdits()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                Entry(BuiltInParameter.ELEM_TYPE_PARAM, null),
                Entry(BuiltInParameter.ELEM_TYPE_PARAM, 25),
                Entry(BuiltInParameter.LEVEL_PARAM, 12),
                Entry(BuiltInParameter.LEVEL_PARAM, -1),
                Entry(BuiltInParameter.GENERIC_HEIGHT, 3.0),
                Entry(BuiltInParameter.GENERIC_HEIGHT, 3),
                Entry(BuiltInParameter.CURTAIN_WALL_PANELS_WIDTH, 2.0),
                Entry(BuiltInParameter.GENERIC_WIDTH, null),
                Entry(BuiltInParameter.SYMBOL_ID_PARAM, "unset"),
                Entry(BuiltInParameter.SYMBOL_ID_PARAM, -1),
            ],
        };
        Assert.Null(element.FirstBuiltInTypeParameterValue);
        scratch.ArchiveParameters(element);
        Assert.Null(element.FirstBuiltInTypeParameterValue);
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.ScheduleLevel));
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.PanelDimensions));
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedSymbolId));

        var edits = element.Parameters;
        edits[0].Value = -7;
        edits[3].Value = 40;
        edits[5].Value = 3.0;
        edits.RemoveAt(7);
        edits.RemoveAt(7);
        Assert.Equal(-7, element.FirstBuiltInTypeParameterValue);
        scratch.ArchiveParameters(element);
        Assert.Equal(-7, element.FirstBuiltInTypeParameterValue);
        Assert.False(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.ScheduleLevel));
        Assert.False(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.PanelDimensions));
        Assert.False(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedSymbolId));

        element.Parameters.Add(Entry(BuiltInParameter.SCHEDULE_LEVEL_PARAM, null));
        element.Parameters.Add(Entry(BuiltInParameter.CURTAIN_WALL_PANELS_HEIGHT, null));
        element.Parameters.Add(Entry(BuiltInParameter.GENERIC_WIDTH, null));
        scratch.ArchiveParameters(element);
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.ScheduleLevel));
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.PanelDimensions));

        static Parameter Entry(BuiltInParameter id, object? value) => new() { Id = (int)id, Value = value };
    }

    [Fact]
    public void ArchivedPhaseVoteAndQuantityPlaceholderFollowParameterEdits()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = -1 },
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 0 },
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 12 },
                new Parameter { Id = -1012100, StorageType = StorageType.ElementId, Value = 13 },
                new Parameter { Id = -1012805, StorageType = StorageType.Double, Value = 0d },
                new Parameter { Id = -1012807, StorageType = StorageType.String, Value = "0" },
            ],
        };

        scratch.ArchiveParameters(element);
        var stored = element.ReadParameters;
        Assert.Equal(12, element.FirstPositiveCreatedPhase);
        Assert.True(element.HasHostQuantityPlaceholder);
        Assert.Same(stored, element.ReadParameters);

        element.Parameters[2].Value = -1;
        element.Parameters[4].Value = 1d;
        Assert.Equal(13, element.FirstPositiveCreatedPhase);
        Assert.False(element.HasHostQuantityPlaceholder);

        scratch.ArchiveParameters(element);
        Assert.Equal(13, element.FirstPositiveCreatedPhase);
        Assert.False(element.HasHostQuantityPlaceholder);
        Assert.IsNotType<List<Parameter>>(element.ReadParameters);
    }

    [Theory]
    [InlineData(StorageType.String, false, false)]
    [InlineData(StorageType.Integer, true, false)]
    [InlineData(StorageType.Double, false, true)]
    [InlineData(StorageType.ElementId, false, true)]
    public void ArchivedParameterFactsFollowEdits(StorageType storageType, bool hasHost, bool needsFinalization)
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var parameter = new Parameter
        {
            Id = hasHost ? (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM : 42,
            StorageType = storageType,
            Value = storageType == StorageType.Double ? (object)0d : 0,
        };
        var element = new Element { Parameters = [parameter] };

        scratch.ArchiveParameters(element);
        Assert.Equal(hasHost, element.HasFreeHostParameter);
        Assert.Equal(!needsFinalization, element.CanSkipArchivedValueFinalization);

        var restored = element.Parameters[0];
        restored.StorageType = StorageType.Integer;
        restored.Id = hasHost ? 42 : (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM;
        restored.HasResolvedZeroElementId = true;
        scratch.ArchiveParameters(element);
        Assert.Equal(!hasHost, element.HasFreeHostParameter);
        Assert.False(element.CanSkipArchivedValueFinalization);
    }

    [Fact]
    public void ArchivedZeroReferencesAreResolvedAndClearedAsTargetsChange()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                new Parameter { Id = (int)BuiltInParameter.PHASE_CREATED, StorageType = StorageType.ElementId, Value = 0 },
                new Parameter { Id = 99, StorageType = StorageType.ElementId, Value = 0, HasResolvedZeroElementId = true },
            ],
        };
        var info = new RevitFileInfo { Elements = [element], SerializedHasZeroProjectPhase = true };
        scratch.ArchiveParameters(element);

        Parameter.ResolveZeroElementIds(info, archiveParameters: scratch.ArchiveParameters);

        Assert.True(element.ReadParameters[0].HasResolvedZeroElementId);
        Assert.False(element.ReadParameters[1].HasResolvedZeroElementId);
        Assert.IsNotType<List<Parameter>>(element.ReadParameters);

        info.SerializedHasZeroProjectPhase = false;
        Parameter.ResolveZeroElementIds(info, archiveParameters: scratch.ArchiveParameters);

        Assert.All(element.ReadParameters, parameter => Assert.False(parameter.HasResolvedZeroElementId));
        Assert.Equal(Parameter.ZeroReferenceKinds.Phase, element.ArchivedZeroReferences);
        Assert.IsNotType<List<Parameter>>(element.ReadParameters);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeFieldFactsForDomainValidationRemainAvailableForSceneReads(bool keepExportProvenance)
    {
        const int parameterId = -1001105;
        var state = new RvtIO.Internal.ParsingState { KeepExportProvenance = keepExportProvenance };
        var native = new RvtIO.Parsing.TfBlockDeserializer.NativeParams { RootParameterStoresComplete = true };
        native.Doubles.Add((parameterId, 17.25));
        state.NativeParams[1] = native;
        var element = new Element { Id = 1 };
        var data = new RevitFileInfo { Elements = [element] };

        RvtIO.Parsing.ElementBuilder.ApplyNativeParams(data, state);

        var value = Assert.Single(element.Parameters, parameter => parameter.Id == parameterId);
        Assert.Equal(17.25, value.Value);
        Assert.Contains(parameterId, element.NativeStoredParameterIds!);
        Assert.Contains(parameterId, element.NativeParameterStoreIds!);
    }

    private const double Foot = 0.3048;
    private const int Wall = 100, Door = 101, Empty = 102, Broken = 103, Type = 200, Symbol = 300, Concrete = 500;

    private static Parameter Bip(BuiltInParameter bip, object value, StorageType? storage = null) => new()
    {
        Id = (int)bip, Value = value, StorageType = storage ?? StorageOf(value),
        Definition = new Definition { Id = (int)bip, BuiltInParameter = bip.ToString(), Name = bip.ToString() },
    };

    private static Parameter User(int id, string name, object value, StorageType? storage = null) => new()
    {
        Id = id, Value = value, StorageType = storage ?? StorageOf(value), Definition = new Definition { Id = id, Name = name },
    };

    private static StorageType StorageOf(object value) => value switch
    {
        double => StorageType.Double, string => StorageType.String, _ => StorageType.Integer,
    };

    /// <summary>A user length in feet, displayed in millimetres as the reader resolves a parameter with a length spec.</summary>
    private static Parameter Length(int id, string name, double feet)
    {
        var parameter = User(id, name, feet);
        parameter.SpecType = "autodesk.spec.aec:length-2.0.0";
        parameter.UnitSymbol = "mm";
        parameter.ConversionFactor = 304.8;
        return parameter;
    }

    /// <summary>A built-in double as the reader resolves it: no spec, the unit guessed from the name (mm for a name with WIDTH,
    /// HEIGHT, OFFSET, ...).</summary>
    private static Parameter GuessedLength(BuiltInParameter bip, double value)
    {
        var parameter = Bip(bip, value);
        parameter.UnitSymbol = "mm";
        parameter.ConversionFactor = 304.8;
        return parameter;
    }

    private static Element Instance(int id, int categoryId, string category, params Parameter[] parameters) => new()
    {
        Id = id, UniqueId = $"doc-{id:x8}", CategoryId = categoryId, Category = category,
        Parameters = [Bip(BuiltInParameter.ELEM_TYPE_PARAM, Type, StorageType.ElementId), .. parameters],
    };

    private static RvtDocument Document() => RvtDocument.FromInfo(new RevitFileInfo
    {
        Elements =
        [
            Instance(Wall, (int)BuiltInCategory.OST_Walls, "OST_Walls", Length(910, "Clear height", 10.5),
                User(900, "Fire rating", "EI 60"), Bip(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, "Outer leaf")),
            Instance(Door, (int)BuiltInCategory.OST_Doors, "OST_Doors"),
            Instance(Empty, (int)BuiltInCategory.OST_Walls, "OST_Walls"),
            Instance(Broken, (int)BuiltInCategory.OST_Walls, "OST_Walls"),
            new Element { Id = Type, Name = "Generic 200", Parameters = [User(901, "Count", 3)] },
            new Element
            {
                Id = Concrete, Name = "Concrete", CategoryId = (int)BuiltInCategory.OST_Materials, Category = "OST_Materials",
                Parameters = [Bip(BuiltInParameter.MATERIAL_PARAM_COLOR, 0x30_20_10), Bip(BuiltInParameter.MATERIAL_PARAM_TRANSPARENCY, 20)],
            },
        ],
    });

    /// <summary>One triangle at (x, y, z) + (0..1, 0..2, 0), normal +Z.</summary>
    private static TriangleMesh Triangle(double x, double y, double z, int material = 0) => new()
    {
        Positions = [x, y, z, x + 1, y, z, x, y + 2, z],
        Indices = [0, 1, 2],
        Normals = [0, 0, 1, 0, 0, 1, 0, 0, 1],
        MaterialId = material,
    };

    private static readonly MeshTransform Mirrored = new(new(10, 20, 0), new(-1, 0, 0), new(0, 1, 0), new(0, 0, 1));
    private static readonly MeshTransform Moved = new(new(0, 4, 0), new(0, 1, 0), new(-1, 0, 0), new(0, 0, 1));

    private static MeshSet Meshes() => new()
    {
        Symbols = new Dictionary<int, IReadOnlyList<TriangleMesh>> { [Symbol] = [Triangle(0, 0, 0, Concrete)] },
        Elements =
        [
            new ElementMesh { ElementId = Wall, Meshes = [Triangle(1000, 2000, 30), Triangle(1001, 2000, 31, Concrete)], Coverage = MeshCoverage.Complete },
            new ElementMesh { ElementId = Door, Placements = [new(Symbol, Mirrored), new(Symbol, Moved)], Coverage = MeshCoverage.Complete },
            new ElementMesh { ElementId = Empty, Coverage = MeshCoverage.NoGeometry },
            new ElementMesh { ElementId = Broken, Meshes = [Triangle(0, 0, 0)], Coverage = MeshCoverage.Partial, UntriangulatedFaces = 2 },
        ],
    };

    private static RvtSceneResult Map() => RvtSceneReader.Read(Document(), Meshes(), new RvtSceneOptions { ModelKey = "model.rvt" });

    [Fact]
    public void PagedReferencesPreserveOrderAndRestoreTheEditableList()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element();
        var source = Enumerable.Range(0, 17_000).Select(i => i % 1037).ToArray();
        element.SetReferences(source, editable: false);
        scratch.ArchiveGeometry(element);

        var stored = element.ReadReferences;
        Assert.NotNull(stored);
        Assert.IsNotType<int[]>(stored);
        Assert.Equal(source, stored);
        Assert.Equal(source[16_384], stored[16_384]);
        var editable = element.References;
        Assert.NotNull(editable);
        editable[16_384] = 42;
        editable.RemoveAt(0);
        Assert.Same(editable, element.References);
        Assert.Equal(16_999, element.ReadReferences!.Count);
        Assert.Equal(42, element.ReadReferences[16_383]);
        Assert.Equal(source[16_384], stored[16_384]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScratchScenePreservesGeometryPropertiesPlacementsAndDiagnostics(bool reuseSceneArrays)
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream, reuseSceneArrays);
        var meshes = Meshes();
        var stored = new MeshSet
        {
            Symbols = meshes.Symbols.ToDictionary(pair => pair.Key, pair => scratch.Store(pair.Value)),
            Elements = meshes.Elements.Select(element => new ElementMesh
            {
                ElementId = element.ElementId,
                Meshes = scratch.Store(element.Meshes),
                Placements = element.Placements,
                Coverage = element.Coverage,
                UntriangulatedFaces = element.UntriangulatedFaces,
            }).ToArray(),
        };

        foreach (var pair in meshes.Elements.Zip(stored.Elements))
            foreach (var (original, replay) in pair.First.Meshes.Zip(pair.Second.Meshes))
                Assert.Equal(original.Normals, replay.Normals);

        long before = stream.Length;
        var expected = Map();
        var actual = RvtSceneReader.Map(Document(), stored, "model.rvt", scratch: scratch);

        Assert.True(stream.Length > 0);
        Assert.Equal(SceneJson.Write(expected.Document), SceneJson.Write(actual.Document));
        Assert.Equal(expected.Diagnostics, actual.Diagnostics);
        var triangles = meshes.Elements.SelectMany(element => element.Meshes).Concat(meshes.Symbols.Values.SelectMany(group => group));
        long positionBytes = triangles.Sum(mesh => (long)mesh.Positions.Length * sizeof(double));
        long normalBytes = triangles.Sum(mesh => (long)mesh.Normals.Length * sizeof(double));
        Assert.Equal(reuseSceneArrays ? 0 : positionBytes + normalBytes, stream.Length - before);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 2)]
    public void PagedSceneVectorsPreserveValuesAcrossScratchPages(bool reuseSceneArrays, int trailingComponents)
    {
        const int count = 17_004;
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream, reuseSceneArrays);
        var mesh = new TriangleMesh
        {
            Positions = Enumerable.Range(0, count * 3).Select(i => (i % 67 - 33) * 0.125).ToArray(),
            Normals = Enumerable.Range(0, count * 3 + trailingComponents).Select(i => (i % 71) * 0.125).ToArray(),
            Indices = Enumerable.Range(0, count).ToArray(),
        };
        mesh.Normals[0] = -0.0;
        mesh.Normals[^1] = -1.0;
        var stored = scratch.Store(new[] { mesh });
        var replay = stored[0].Normals;
        Assert.Equal(mesh.Normals, replay);
        Assert.Equal(BitConverter.DoubleToInt64Bits(mesh.Normals[0]), BitConverter.DoubleToInt64Bits(replay[0]));
        long beforeMapping = stream.Length;
        var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = Wall, Meshes = stored }] };

        var mapped = RvtSceneReader.Map(Document(), meshes, "model.rvt", scratch: scratch);
        var geometry = Assert.Single(mapped.Document.Geometries);
        long addedNormals = reuseSceneArrays && trailingComponents == 0 ? 0 : count * 3;
        long addedPositions = reuseSceneArrays ? 0 : mesh.Positions.Length;
        Assert.Equal((addedPositions + addedNormals) * sizeof(double), stream.Length - beforeMapping);
        var resident = RvtSceneReader.Map(Document(),
            new MeshSet { Elements = [new ElementMesh { ElementId = Wall, Meshes = [mesh] }] }, "model.rvt");
        Assert.Equal(Assert.Single(resident.Document.Geometries).Vertices, geometry.Vertices);
        Assert.Equal(mesh.Indices, geometry.Indices);
        Assert.Equal(count, geometry.Normals!.Count);
        for (int index = 0; index < count; index++)
            Assert.Equal(new Vector3d(mesh.Normals[index * 3], mesh.Normals[index * 3 + 1], mesh.Normals[index * 3 + 2]),
                geometry.Normals[index]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 2)]
    [InlineData(2730, 1)]
    [InlineData(8193, 2)]
    public void PagedSceneVectorsShareFeetAcrossOriginsAndKeepTrailingComponentsForReplay(int count, int tail)
    {
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream, reuseSceneArrays: true);
        var positions = Enumerable.Range(0, count * 3 + tail).Select(i => (i - 37) * 0.17).ToArray();
        if (positions.Length > 0) positions[0] = -0.0;
        var mesh = new TriangleMesh { Positions = positions, Normals = [], Indices = [] };
        var stored = Assert.IsType<SceneMeshScratch.MeshList>(scratch.Store(new[] { mesh }));
        var raw = Assert.Single(stored.StoredMeshes).Positions;
        long length = stream.Length;
        var local = scratch.StoreSceneVectors(raw, stored.Origin);
        var symbol = scratch.StoreSceneVectors(raw, default(MeshVector));
        Assert.Equal(count, local.Count);
        Assert.Equal(length, stream.Length);
        Assert.Equal(0, stream.Reads);

        var buffer = new Vector3d[count + 2];
        var copy = Assert.IsAssignableFrom<ICollection<Vector3d>>(symbol);
        copy.CopyTo(buffer, 1);
        Assert.Equal((count + 2729) / 2730, stream.Reads);
        Assert.Equal(default, buffer[0]);
        Assert.Equal(default, buffer[^1]);
        using var iterator = local.GetEnumerator();
        for (int i = 0; i < count; i++)
        {
            Assert.True(iterator.MoveNext());
            Assert.Equal(RvtSceneReader.RelativeVertex(positions, i * 3, stored.Origin), iterator.Current);
            Assert.Equal(RvtSceneReader.RelativeVertex(positions, i * 3, default), buffer[i + 1]);
            Assert.Equal(buffer[i + 1], symbol[i]);
            if (i == 0) copy.CopyTo(buffer, 1);
        }
        Assert.False(iterator.MoveNext());
        if (count > 0)
            Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(buffer[1].X));
        Assert.Throws<ArgumentOutOfRangeException>(() => local[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => local[count]);
        Assert.Throws<ArgumentException>(() => copy.CopyTo(buffer, 3));
        Assert.Equal(positions.Select(BitConverter.DoubleToInt64Bits), stored[0].Positions.Select(BitConverter.DoubleToInt64Bits));
        Assert.Equal(length, stream.Length);
    }

    [Fact]
    public void ScratchSceneArrayReadsAcrossPageBoundariesAndWithInterleavedWrites()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var values = Enumerable.Range(0, 8000).Select(i => new Vector3d(i, -i, i * .5)).ToArray();
        var stored = scratch.Store(values);
        var later = scratch.Store(new[] { 5, 7 });

        Assert.Equal(values, stored);
        Assert.Equal(values, stored.ReadAll());
        Assert.Equal(values[2730], stored[2730]);
        Assert.Equal(7, later[1]);
        Assert.Equal(values[^1], stored[^1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => stored[values.Length]);
    }

    [Fact]
    public void ResolvedParameterPagesPreserveOrderFlagsAndPropertyValues()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var reference = new Parameter
        {
            Id = -1012100, Definition = new Definition { Id = -1012100, Name = "Phase", BuiltInParameter = "PHASE_CREATED" },
            Value = 0, StorageType = StorageType.ElementId, NativeElementId = 4294967311, HasResolvedZeroElementId = true,
            FromNativeFields = true, IsReadOnly = true,
        };
        var text = new Parameter
        {
            Id = 1200, Value = "\ud800", StorageType = StorageType.String, Guid = Guid.Empty,
            Definition = new Definition { Id = 1200, Name = "Exact text" },
        };
        var distance = new Parameter
        {
            Id = 1201, Value = 2.25, StorageType = StorageType.Double, ForgeId = "length",
            SpecType = "autodesk.spec.aec:length-2.0.0", UnitSymbol = "mm", ConversionFactor = 304.8,
            IsApproximate = true,
        };
        var missing = new Parameter { Id = 1202, Value = false, StorageType = StorageType.Integer, HasNoRevitValue = true };
        var first = new Element { Parameters = [reference, text, distance, missing], SerializedCreatedPhaseId = 0 };
        var second = new Element { Parameters = [new Parameter { Id = -1002050, Value = 7 }] };
        var original = first.Parameters;
        scratch.ArchiveParameters(first);
        scratch.ArchiveParameters(second);

        var archived = first.ReadParameters;
        Assert.NotSame(original, archived);
        Assert.Equal(original.Select(p => p.Id), archived.Select(p => p.Id));
        Assert.Equal(7, second.ReadParameters[0].Value);
        Assert.Equal(reference.SourceElementId, archived[0].SourceElementId);
        Assert.True(archived[0].HasRevitValue);
        Assert.True(archived[0].FromNativeFields);
        Assert.True(archived[0].IsReadOnly);
        Assert.Equal(reference.Definition.BuiltInParameter, archived[0].Definition.BuiltInParameter);
        Assert.Equal(text.Value, first.LookupParameter("Exact text")!.Value);
        Assert.Equal(Guid.Empty, archived[1].Guid);
        Assert.Equal(distance.AsValueString(), archived[2].AsValueString());
        Assert.Equal(distance.SpecType, archived[2].SpecType);
        Assert.True(archived[2].IsApproximate);
        Assert.False(archived[3].HasRevitValue);
        Assert.Equal(false, archived[3].Value);
        Assert.Contains(7, ProductRules.TypeElementIds([first, second]));
        Assert.True(ProductRules.HasProjectPhaseReference(first));
        Assert.Same(archived, first.ReadParameters);

        long persisted = stream.Length;
        Assert.Equal(4, first.Parameters.Count);
        scratch.ArchiveParameters(first);
        Assert.Equal(persisted, stream.Length);
        Assert.Same(archived, first.ReadParameters);

        first.Parameters.RemoveAt(3);
        Assert.Same(first.Parameters, first.ReadParameters);
        first.Parameters[1].Value = "Resolved later";
        scratch.ArchiveParameters(first);
        Assert.Equal(persisted, stream.Length);
        Assert.Equal(3, first.ReadParameters.Count);
        Assert.Equal("Resolved later", first.ReadParameters[1].Value);
        Assert.Equal(7, second.ReadParameters[0].Value);

        first.Parameters[1].Value = new string('a', 1024);
        scratch.ArchiveParameters(first);
        long grown = stream.Length;
        Assert.True(grown > persisted);
        string replacement = new('b', 1024);
        first.Parameters[1].Value = replacement;
        scratch.ArchiveParameters(first);
        Assert.Equal(grown, stream.Length);
        Assert.Equal(replacement, first.ReadParameters[1].Value);
        Assert.Equal(7, second.ReadParameters[0].Value);
    }

    [Fact]
    public void ParameterPagesRestoreIndependentDefinitions()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        string inlineName = new('x', 513);
        var first = new Element { Parameters = [WithName("Caption"), WithName(inlineName), new() { Definition = null! }] };
        var second = new Element { Parameters = [WithName("Caption")] };
        scratch.ArchiveParameters(first);
        scratch.ArchiveParameters(second);

        var definition = first.Parameters[0].Definition;
        definition.Name = "Edited";
        scratch.ArchiveParameters(first);
        Assert.Equal("Edited", first.ReadParameters[0].DefinitionName);
        Assert.Equal("Caption", second.ReadParameters[0].DefinitionName);
        Assert.Equal("BUILT_IN", second.ReadParameters[0].Definition.BuiltInParameter);
        Assert.Equal(inlineName, first.ReadParameters[1].DefinitionName);
        Assert.Null(first.ReadParameters[2].Definition);

        static Parameter WithName(string name) =>
            new() { Id = -7, Definition = new Definition { Id = -7, Name = name, BuiltInParameter = "BUILT_IN" } };
    }

    [Fact]
    public void ParameterPagesKeepDefinitionsExactWhenIdsShareACacheSlot()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        string caption = new("Caption".ToCharArray());
        string equalCaption = new("Caption".ToCharArray());
        var shared = new Parameter.DefinitionData(-17, caption, "BuiltIn");
        var element = new Element
        {
            Parameters =
            [
                new Parameter(shared),
                new Parameter(new Parameter.DefinitionData(4079, caption, "BuiltIn")),
                new Parameter(new Parameter.DefinitionData(-17, equalCaption, "BuiltIn")),
                new Parameter(new Parameter.DefinitionData(-17, caption, "Other")),
                new Parameter(shared),
            ],
        };

        scratch.ArchiveParameters(element);
        var restored = element.ReadParameters
            .Select(parameter => (parameter.DefinitionId, parameter.DefinitionName, parameter.DefinitionBuiltIn))
            .ToArray();
        Assert.Equal(new (int?, string?, string?)[]
        {
            (-17, "Caption", "BuiltIn"), (4079, "Caption", "BuiltIn"), (-17, "Caption", "BuiltIn"),
            (-17, "Caption", "Other"), (-17, "Caption", "BuiltIn"),
        }, restored);
    }

    [Fact]
    public void ArchivedTypeReferencesPreserveTheFirstParameterWithoutReadingItsPage()
    {
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                new() { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, StorageType = StorageType.String, Value = "unknown" },
                new() { Id = (int)BuiltInParameter.ELEM_TYPE_PARAM, StorageType = StorageType.ElementId, Value = 91 },
                new() { Id = (int)BuiltInParameter.SYMBOL_ID_PARAM, StorageType = StorageType.ElementId, Value = 92 },
            ],
        };
        var type = element.ReadTypeParameterReference(BuiltInParameter.ELEM_TYPE_PARAM);
        var symbol = element.ReadTypeParameterReference(BuiltInParameter.SYMBOL_ID_PARAM);
        Assert.True(type.IsPresent);
        Assert.Equal((0, 0), (type.Index, type.TargetId));
        Assert.Equal((2, 92), (symbol.Index, symbol.TargetId));
        scratch.ArchiveParameters(element);

        int reads = stream.Reads;
        Assert.Equal(type, element.ReadTypeParameterReference(BuiltInParameter.ELEM_TYPE_PARAM));
        Assert.Equal(symbol, element.ReadTypeParameterReference(BuiltInParameter.SYMBOL_ID_PARAM));
        Assert.False(element.ReadTypeParameterReference(BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM).IsPresent);
        Assert.Equal(reads, stream.Reads);

        element.Parameters.RemoveAt(0);
        Assert.True(stream.Reads > reads);
        scratch.ArchiveParameters(element);
        reads = stream.Reads;
        type = element.ReadTypeParameterReference(BuiltInParameter.ELEM_TYPE_PARAM);
        Assert.Equal((0, 91), (type.Index, type.TargetId));
        Assert.Equal(reads, stream.Reads);
    }

    [Fact]
    public void TypeResolutionKeepsReadOnlyParametersArchivedUntilAnEditIsNeeded()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var type = new Element { Id = 101, CategoryId = -2000011 };
        var lookup = new Element
        {
            Id = 102, CategoryId = type.CategoryId,
            Parameters = [new() { Id = -1002050, StorageType = StorageType.ElementId, Value = type.Id }],
        };
        var repair = new Element
        {
            Id = 103, TypeId = type.Id, CategoryId = type.CategoryId,
            Parameters = [new() { Id = -1002050, StorageType = StorageType.ElementId, Value = -1 }],
        };
        scratch.ArchiveParameters(lookup);
        scratch.ArchiveParameters(repair);
        var archived = lookup.ReadParameters;
        var checkedElements = new HashSet<int>();
        var state = new RvtIO.Internal.ParsingState
        {
            ArchiveSceneParameters = element =>
            {
                if (checkedElements.Add(element.Id))
                {
                    if (element == lookup) Assert.Same(archived, element.ReadParameters);
                    if (element == repair) Assert.Equal(type.Id, Assert.Single(element.ReadParameters).Value);
                }
                scratch.ArchiveParameters(element);
            },
        };

        ElementBuilder.PostProcess(new RevitFileInfo { Elements = [type, lookup, repair] }, state);

        Assert.Contains(lookup.Id, checkedElements);
        Assert.Contains(repair.Id, checkedElements);
        Assert.Equal(type.Id, lookup.TypeId);
    }

    [Fact]
    public void FirstModelResolutionPassKeepsTypesAndElevationsOnParameterPages()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var type = new Element { Id = 5001, Name = "Type", CategoryId = -2000011, Category = "OST_Walls" };
        var instance = new Element
        {
            Id = 5002, CategoryId = -2000011, Category = "OST_Walls", BoundingBox = [0, 0, 12, 1, 1, 13],
            Parameters =
            [
                new() { Id = -1002050, StorageType = StorageType.ElementId, Value = type.Id },
                new() { Id = -1007102, StorageType = StorageType.Double, Value = 10.0 },
            ],
        };
        scratch.ArchiveParameters(instance);
        var info = new RevitFileInfo { Elements = [type, instance] };
        int passes = 0;

        ElementBuilder.PostProcess(info, new RvtIO.Internal.ParsingState
        {
            ArchiveSceneParameters = scratch.ArchiveParameters,
        }, passCompleted: () =>
        {
            if (++passes != 1) return;
            Assert.Equal(type.Id, instance.TypeId);
            Assert.IsNotType<List<Parameter>>(instance.ReadParameters);
            Assert.Equal(2.0, instance.ReadParameters.First(p => p.Id == -1001360).Value);
        });

        Assert.True(passes > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialLevelElevationsKeepTheFirstParameterAndReferenceInModelOrder(bool archive)
    {
        const int levelElevation = -1007102, categoryParameter = -1012107, levelCategory = -2000240;
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var level = new Element { Id = 6011, Parameters = [Param(categoryParameter, levelCategory)] };
        var second = new Element { Id = 6012, Parameters = [Param(categoryParameter, levelCategory)] };
        var stored = new Element
        {
            Id = 6013, Parameters = [Param(categoryParameter, levelCategory), Param(levelElevation, null)],
        };
        var info = new RevitFileInfo
        {
            Elements =
            [
                Sample(6021, [level.Id], Param(levelElevation, null), Param(levelElevation, 99.0)),
                Sample(6022, [7777, level.Id, second.Id], Param(levelElevation, 10.0)),
                Sample(6023, [second.Id, level.Id], Param(levelElevation, 20.0)),
                Sample(6024, [level.Id], Param(levelElevation, 30.0)),
                Sample(6025, [stored.Id], Param(levelElevation, 40.0)),
                level, second, stored,
            ],
        };
        if (archive)
            foreach (var element in info.Elements)
                scratch.ArchiveParameters(element);

        bool inspected = false;
        var state = new RvtIO.Internal.ParsingState
        {
            ArchiveSceneParameters = archive ? scratch.ArchiveParameters : null,
        };
        ElementBuilder.PostProcess(info, state, passCompleted: () =>
        {
            if (inspected) return;
            inspected = true;
            Assert.Equal(10.0, level.ReadParameters.Single(p => p.Id == levelElevation).Value);
            Assert.Equal(20.0, second.ReadParameters.Single(p => p.Id == levelElevation).Value);
            Assert.Null(stored.ReadParameters.Single(p => p.Id == levelElevation).Value);
        });
        Assert.True(inspected);

        static Element Sample(int id, List<int> refs, params Parameter[] parameters) =>
            new() { Id = id, References = refs, Parameters = [.. parameters] };
        static Parameter Param(int id, object? value) => new() { Id = id, Value = value };
    }

    [Fact]
    public void ArchivedParameterNamesAndLevelEvidenceReadOnlyListsWithMissingNames()
    {
        const int category = -1012107, level = -2000240, elevation = -1007102;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var named = new Element
        {
            Parameters =
            [
                new() { Id = category, Value = 0 }, new() { Id = category, Value = level },
                new() { Id = elevation, Value = 8.5 }, new() { Id = elevation, Value = 9.0 },
                new() { Id = 123, Definition = new Definition { Name = "Existing" } },
            ],
        };
        var unnamed = new Element
        {
            Parameters = [new() { Id = elevation, Value = "Invalid first value" },
                new() { Id = elevation, Value = 2.5 }, new() { Id = 123, Value = 12 }],
        };
        scratch.ArchiveParameters(named);
        scratch.ArchiveParameters(unnamed);
        Dictionary<int, string> names = new() { [123] = "From definition" };

        var resolved = ElementBuilder.ResolveParameterNamesAndLevelFacts(named, names);
        Assert.Equal(0, stream.Reads);
        Assert.True(resolved.IsStoredLevel);
        Assert.True(resolved.HasElevationParameter);
        Assert.Equal(8.5, resolved.FirstElevation);

        var missing = ElementBuilder.ResolveParameterNamesAndLevelFacts(unnamed, new Dictionary<int, string>());
        Assert.Equal(0, stream.Reads);
        Assert.True(missing.HasUnnamedDefinition);
        Assert.Null(missing.FirstElevation);
        missing = ElementBuilder.ResolveParameterNamesAndLevelFacts(unnamed, names);
        Assert.Equal(1, stream.Reads);
        Assert.Null(missing.FirstElevation);
        Assert.Equal("From definition", unnamed.ReadParameters[2].DefinitionName);
        Assert.Equal("Existing", named.ReadParameters[4].DefinitionName);
        scratch.ArchiveParameters(unnamed);
        Assert.False(unnamed.ArchivedParameterNameFacts!.Value.HasUnnamedDefinition);
    }

    [Fact]
    public void ArchivedFamilyNameReferencesUseTheFirstValueAndTrackAppendedDefaults()
    {
        const int family = -1002051, type = -1002050;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var first = new Element { Parameters = [new() { Id = family, Value = "Invalid" }, new() { Id = family, Value = 78 }] };
        var second = new Element { Parameters = [new() { Id = family, Value = 81 }, new() { Id = family, Value = 82 }] };
        var appended = new Element { Parameters = [new() { Id = type, Value = 1101 }] };
        Assert.Equal(0, first.FamilyNameReferenceId);
        Assert.Equal(81, second.FamilyNameReferenceId);
        foreach (var element in new[] { first, second, appended }) scratch.ArchiveParameters(element);
        Assert.Equal(0, first.FamilyNameReferenceId);
        Assert.Equal(81, second.FamilyNameReferenceId);
        Assert.Equal(0, appended.FamilyNameReferenceId);
        Assert.Equal(0, stream.Reads);

        ElementBuilder.AddCategoryAndFamilyParams(new RevitFileInfo { Elements = [first, second, appended] }, scratch.ArchiveParameters);
        int readsBeforeLookup = stream.Reads;
        Assert.Equal(0, first.FamilyNameReferenceId);
        Assert.Equal(81, second.FamilyNameReferenceId);
        Assert.Equal(1101, appended.FamilyNameReferenceId);
        Assert.Equal(readsBeforeLookup, stream.Reads);
        appended.Parameters.Single(parameter => parameter.Id == family).Value = 1159;
        Assert.Equal(1159, appended.FamilyNameReferenceId);
        scratch.ArchiveParameters(appended);
        Assert.Equal(1159, appended.FamilyNameReferenceId);
    }

    [Fact]
    public void ArchivedProductTypeReferencesKeepFirstPositiveDefinitionsInParameterOrder()
    {
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                new() { Id = -1002050, Value = 11 },
                Reference("ELEM_TYPE_PARAM", -1), Reference("ELEM_FAMILY_AND_TYPE_PARAM", 42),
                Reference("ELEM_TYPE_PARAM", 43), Reference("ELEM_TYPE_PARAM", 44),
            ],
        };
        Assert.Equal(43, element.FamilyTypeId);
        Assert.Equal(42, element.GetTypeReferenceId(includeFamilyAndType: true));
        scratch.ArchiveParameters(element);
        Assert.Equal(43, element.FamilyTypeId);
        Assert.Equal(42, element.GetTypeReferenceId(includeFamilyAndType: true));
        Assert.Equal(0, stream.Reads);

        static Parameter Reference(string name, int value) =>
            new() { Id = 123, Value = value, Definition = new Definition { Name = name } };
    }

    [Fact]
    public void WorksharingOwnersUseTheEmittedCategoryWithoutRetainingParameterLists()
    {
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var info = new RevitFileInfo
        {
            Elements =
            [
                new() { CategoryId = -2000260, Parameters = [Category(-2000011)] },
                new() { Parameters = [Category(-2000260)] },
                new() { Parameters = [Category(7)] },
                new() { Parameters = [Category(-2000011), new() { Id = -1002067, Value = "Stored owner" }] },
                new() { CategoryId = -2000011, Parameters = [Category(7), Category(-2000011)] },
                new() { CategoryId = -2000011, Parameters = [new() { Id = -1140362, Value = "invalid" }, Category(-2000011)] },
                new() { CategoryId = -2000011, Parameters = [new() { Id = 1, Value = 7 }] },
            ],
        };
        foreach (var element in info.Elements) scratch.ArchiveParameters(element);

        var state = new RvtIO.Internal.ParsingState
        {
            LocalUsername = "Local owner",
            ArchiveSceneParameters = scratch.ArchiveParameters,
        };
        ElementBuilder.ApplyEditedByCategoryRules(info, state);
        ElementBuilder.ApplyEditedByCategoryRules(info, state);

        Assert.Equal(0, stream.Reads);
        Assert.Equal("Local owner", Owner(info.Elements[0]));
        Assert.Equal("", Owner(info.Elements[1]));
        Assert.Null(Owner(info.Elements[2]));
        Assert.Equal("Stored owner", Owner(info.Elements[3]));
        Assert.Null(Owner(info.Elements[4]));
        Assert.Null(Owner(info.Elements[5]));
        Assert.Null(Owner(info.Elements[6]));
        Assert.All(info.Elements, element => Assert.IsNotType<List<Parameter>>(element.ReadParameters));

        static Parameter Category(int value) => new() { Id = -1140362, Value = value };
        static object? Owner(Element element) => element.ReadParameters.SingleOrDefault(p => p.Id == -1002067)?.Value;
    }

    [Fact]
    public void ArchivedLocalParametersApplyIndependentRulesBeforeWritingTheElement()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var wall = new Element
        {
            Id = 1,
            CategoryId = -2000011,
            Parameters = [Integer(-1012100, -1), Integer(-1001952, 7), Integer(-1001596, 1), Integer(-1001119, 0)],
        };
        var other = new Element { Id = 2, Parameters = [Integer(-1012100, 8), Integer(-1002053, -1)] };
        var info = new RevitFileInfo { Elements = [wall, other] };
        var state = new RvtIO.Internal.ParsingState { ElemWorksets = { [1] = 4 } };
        foreach (var element in info.Elements) scratch.ArchiveParameters(element);

        var rearchived = new List<int>();
        ElementBuilder.FinalizeArchivedLocalParameters(info, state, element =>
        {
            scratch.ArchiveParameters(element);
            rearchived.Add(element.Id);
        });

        Assert.Equal([1, 2], rearchived);
        Assert.Equal(4, wall.WorksetId);
        Assert.Equal(4, ParameterValue(wall, -1002053));
        Assert.Equal(8, ParameterValue(wall, -1012100));
        Assert.Equal(1, ParameterValue(wall, -1001119));
        Assert.Equal(7, ParameterValue(wall, -1001107));
        Assert.DoesNotContain(other.ReadParameters, parameter => parameter.Id == -1002053);
        Assert.Equal(8, ParameterValue(other, -1012100));
        Assert.All(info.Elements, element => Assert.IsNotType<List<Parameter>>(element.ReadParameters));

        static Parameter Integer(int id, int value) => new() { Id = id, StorageType = StorageType.Integer, Value = value };
        static int ParameterValue(Element element, int id) =>
            Assert.IsType<int>(Assert.Single(element.ReadParameters, parameter => parameter.Id == id).Value);
    }

    [Fact]
    public void ArchivedLocalRuleFlagsFollowParameterEdits()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Parameters =
            [
                Integer(BuiltInParameter.PHASE_CREATED, 8),
                Integer(BuiltInParameter.PHASE_CREATED, -1),
                Integer(BuiltInParameter.ELEM_PARTITION_PARAM, -1),
                Integer(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, 1),
                Integer(BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM, 0),
            ],
        };

        scratch.ArchiveParameters(element);
        Assert.False(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedCreatedPhase));
        Assert.False(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.WallStructuralUsage));
        Assert.Equal(8, element.FirstPositiveCreatedPhase);

        element.Parameters.RemoveRange(1, 4);
        element.Parameters.Add(Integer(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT, 1));
        scratch.ArchiveParameters(element);
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedCreatedPhase));
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.WallStructuralUsage));
        Assert.Equal(8, element.FirstPositiveCreatedPhase);

        static Parameter Integer(BuiltInParameter id, int value) =>
            new() { Id = (int)id, StorageType = StorageType.Integer, Value = value };
    }

    [Fact]
    public void StoredPhasesAreUpdatedAndRearchivedOneElementAtATime()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var info = new RevitFileInfo
        {
            Elements =
            [
                new() { Id = 1, SerializedCreatedPhaseId = 7, Parameters = [ExistingPhase(-1)] },
                new() { Id = 2, SerializedCreatedPhaseId = 8, Parameters = [ExistingPhase(3)] },
                new() { Id = 3, SerializedCreatedPhaseId = 7, Parameters = [MissingPhase(7)] },
            ],
        };
        foreach (var element in info.Elements) scratch.ArchiveParameters(element);

        var edited = new List<int>();
        ElementBuilder.ApplyStoredPhases(info, new Dictionary<uint, ushort> { [7] = 3065 },
            archiveParameters: element =>
            {
                scratch.ArchiveParameters(element);
                edited.Add(element.Id);
            });

        Assert.Equal([1, 2, 3], edited);
        Assert.Equal(7, info.Elements[0].ReadParameters[0].Value);
        Assert.Equal(3, info.Elements[1].ReadParameters[0].Value);
        Assert.Equal(7, info.Elements[2].ReadParameters[0].Value);
        Assert.True(info.Elements[2].ReadParameters[0].HasRevitValue);
        Assert.All(info.Elements, element => Assert.IsNotType<List<Parameter>>(element.ReadParameters));

        static Parameter ExistingPhase(int value) =>
            new() { Id = -1012100, StorageType = StorageType.ElementId, Value = value };

        static Parameter MissingPhase(int value)
        {
            var phase = ExistingPhase(value);
            phase.HasNoRevitValue = true;
            return phase;
        }
    }

    [Fact]
    public void StoredPhaseEditsUpdateCachedAndReloadedParametersWithoutScratchTransfers()
    {
        const int created = -1012100, demolished = -1012101;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element
        {
            Id = 1,
            SerializedCreatedPhaseId = 7,
            SerializedDemolishedPhaseId = 8,
            Parameters = [Phase(created, -1), Phase(demolished, -1)],
        };
        var other = new Element { Id = 2, Parameters = [Phase(created, -1)] };
        var info = new RevitFileInfo { Elements = [element, other] };
        foreach (var entry in info.Elements) scratch.ArchiveParameters(entry);
        Assert.Equal(-1, element.ReadParameters[0].Value);
        int reads = stream.Reads;
        byte[] original = stream.ToArray();

        ElementBuilder.ApplyStoredPhases(info, new Dictionary<uint, ushort> { [7] = 3065, [8] = 3065 },
            archiveParameters: scratch.ArchiveParameters);
        ElementBuilder.FinalizeArchivedLocalParameters(info, null, scratch.ArchiveParameters);

        Assert.Equal(reads, stream.Reads);
        Assert.Equal(original, stream.ToArray());
        Assert.Equal(7, element.FirstPositiveCreatedPhase);
        Assert.Equal(7, other.FirstPositiveCreatedPhase);
        Assert.True(element.CanSkipArchivedLocalRule(Element.LocalParameterRules.UnresolvedCreatedPhase));
        Assert.Equal(7, element.FirstProductParameterInteger(Element.ProductParameter.PhaseCreated));
        Assert.Equal(7, element.ReadParameters[0].Value);
        Assert.Equal(7, other.ReadParameters[0].Value);
        Assert.Equal(8, element.ReadParameters[1].Value);
        Assert.True(element.ReadParameters[1].IsReadOnly);

        // Reverting to the original bytes through a full edit still has to replace the summaries.
        element.Parameters[0].Value = -1;
        element.Parameters[1].Value = -1;
        scratch.ArchiveParameters(element);
        Assert.Equal(-1, element.FirstPositiveCreatedPhase);
        Assert.Equal(-1, element.ReadParameters[0].Value);
        Assert.Equal(-1, element.ReadParameters[1].Value);

        static Parameter Phase(int id, int value) =>
            new() { Id = id, StorageType = StorageType.ElementId, Value = value, IsReadOnly = true };
    }

    [Fact]
    public void StoredPhaseEditsPreserveZeroReferencesAndDuplicateCreatedPhaseVotes()
    {
        const int created = -1012100;
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var element = new Element { Id = 1, SerializedCreatedPhaseId = 0, Parameters = [Phase(-1), Phase(8)] };
        scratch.ArchiveParameters(element);

        ElementBuilder.ApplyStoredPhases(new RevitFileInfo { Elements = [element] },
            new Dictionary<uint, ushort> { [0] = 3065 }, archiveParameters: scratch.ArchiveParameters);

        Assert.Equal(Parameter.ZeroReferenceKinds.Phase, element.ArchivedZeroReferences);
        Assert.Equal(8, element.FirstPositiveCreatedPhase);
        Assert.Equal(0, element.ReadParameters[0].Value);
        Assert.Equal(8, element.ReadParameters[1].Value);

        static Parameter Phase(int value) => new() { Id = created, StorageType = StorageType.ElementId, Value = value };
    }

    [Fact]
    public void SettingPhaseZeroFromAMissingValueRecordsItForFinalizationWithoutReadingScratch()
    {
        const int created = -1012100;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var missing = new Parameter { Id = created, StorageType = StorageType.Integer, Value = -1 };
        missing.HasNoRevitValue = true;
        var element = new Element { Id = 1, SerializedCreatedPhaseId = 0, Parameters = [missing] };
        var info = new RevitFileInfo { Elements = [element] };
        var phaseClasses = new Dictionary<uint, ushort> { [0] = 3065, [7] = 3065 };
        scratch.ArchiveParameters(element);

        ElementBuilder.ApplyStoredPhases(info, phaseClasses, archiveParameters: scratch.ArchiveParameters);

        Assert.Equal(0, stream.Reads);
        Assert.Equal(Parameter.ZeroReferenceKinds.Phase, element.ArchivedZeroReferences);
        Assert.False(element.CanSkipArchivedValueFinalization);
        Assert.Equal(StorageType.ElementId, element.ReadParameters[0].StorageType);
        Assert.Equal(0, element.ReadParameters[0].Value);
        Assert.False(element.ReadParameters[0].HasNoRevitValue);

        element.SerializedCreatedPhaseId = 7;
        ElementBuilder.ApplyStoredPhases(info, phaseClasses, archiveParameters: scratch.ArchiveParameters);
        Assert.Equal(Parameter.ZeroReferenceKinds.None, element.ArchivedZeroReferences);
        Assert.True(element.CanSkipArchivedValueFinalization);
        Assert.Equal(7, element.ReadParameters[0].Value);
    }

    [Fact]
    public void ArchiveReusesTheSlotOfAnExpandedParameterListWithoutStaleReads()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var first = MakeElement("first");
        scratch.ArchiveParameters(first);
        long smallCapacity = stream.Length;
        Assert.Equal("first", first.ReadParameters[0].Value);

        string expanded = new('x', 4500);
        first.Parameters[0].Value = expanded;
        scratch.ArchiveParameters(first);
        long lengthAfterExpansion = stream.Length;

        var second = MakeElement("second");
        scratch.ArchiveParameters(second);
        Assert.Equal(lengthAfterExpansion, stream.Length);
        Assert.Equal(smallCapacity, scratch.ReusedParameterCapacity);
        Assert.Equal("second", second.ReadParameters[0].Value);
        Assert.Equal(expanded, first.ReadParameters[0].Value);

        var third = MakeElement("third");
        scratch.ArchiveParameters(third);
        Assert.Equal(lengthAfterExpansion + smallCapacity, stream.Length);
        Assert.Equal("third", third.ReadParameters[0].Value);
        Assert.Equal("second", second.ReadParameters[0].Value);

        static Element MakeElement(string value) => new()
        {
            Parameters = [new() { Id = 1, StorageType = StorageType.String, Value = value }],
        };
    }

    [Fact]
    public void ArchivedTextSharesImmutableValuesAndPreservesExactUtf16()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        string value = "parameter " + '\ud800';
        var first = MakeElement(value);
        var second = MakeElement(new string(value.ToCharArray()));
        string longValue = new('x', 600);
        var longText = MakeElement(longValue);
        scratch.ArchiveParameters(first);
        scratch.ArchiveParameters(second);
        scratch.ArchiveParameters(longText);

        Assert.Same(first.ReadParameters[0].Value, second.ReadParameters[0].Value);
        Assert.Equal(value, second.ReadParameters[0].Value);
        Assert.Equal(longValue, longText.ReadParameters[0].Value);
        Assert.Equal(2 * (3L + 2 * value.Length), scratch.SavedParameterTextBytes);

        static Element MakeElement(string text) => new()
        {
            Parameters = [new() { Id = 1, StorageType = StorageType.String, Value = text }],
        };
    }

    [Fact]
    public void StoredPhasesSkipArchiveReadsForMatchingAndAbsentParameters()
    {
        const int created = -1012100, demolished = -1012101;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var matching = new Element
        {
            Id = 1,
            SerializedCreatedPhaseId = 7,
            SerializedDemolishedPhaseId = -1,
            BoundingBoxDimensionParamIds = [created, demolished],
            Parameters =
            [
                new() { Id = demolished, StorageType = StorageType.ElementId, Value = -1 },
                new() { Id = created, StorageType = StorageType.ElementId, Value = 7 },
                new() { Id = created, StorageType = StorageType.ElementId, Value = 9 },
            ],
        };
        var absent = new Element
        {
            Id = 2,
            SerializedCreatedPhaseId = 7,
            BoundingBoxDimensionParamIds = [created],
            Parameters = [new() { Id = demolished, StorageType = StorageType.ElementId, Value = 11 }],
        };
        var info = new RevitFileInfo { Elements = [matching, absent] };
        scratch.ArchiveParameters(matching);
        scratch.ArchiveParameters(absent);

        ElementBuilder.ApplyStoredPhases(info, new Dictionary<uint, ushort> { [7] = 3065 },
            archiveParameters: scratch.ArchiveParameters);

        Assert.Equal(0, stream.Reads);
        Assert.Empty(matching.BoundingBoxDimensionParamIds!);
        Assert.Equal([created], absent.BoundingBoxDimensionParamIds!);
        Assert.Equal(9, matching.ReadParameters[2].Value);
    }

    [Fact]
    public void WorksetsUseArchiveIndexForMatchingFallbackAndMissingValuesWithoutReadingBack()
    {
        const int workset = -1002053;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var matching = new Element
        {
            Id = 1,
            Parameters =
            [
                new() { Id = workset, StorageType = StorageType.Integer, Value = 4 },
                new() { Id = workset, StorageType = StorageType.Integer, Value = 10 },
            ],
        };
        var fallback = new Element
        {
            Id = 2,
            Parameters = [new() { Id = workset, StorageType = StorageType.ElementId, Value = 8 }],
        };
        var missing = new Element { Id = 3, Parameters = [new() { Id = 99, Value = "keep" }] };
        var info = new RevitFileInfo { Elements = [matching, fallback, missing] };
        var state = new RvtIO.Internal.ParsingState { ElemWorksets = { [1] = 4, [3] = 6 } };
        foreach (var element in info.Elements) scratch.ArchiveParameters(element);

        ElementBuilder.FinalizeArchivedLocalParameters(info, state, scratch.ArchiveParameters);
        ElementBuilder.FinalizeArchivedLocalParameters(info, state, scratch.ArchiveParameters);

        Assert.Equal(0, stream.Reads);
        Assert.Equal(4, matching.WorksetId);
        Assert.Equal(8, fallback.WorksetId);
        Assert.Equal(6, missing.WorksetId);
        Assert.Equal(10, matching.ReadParameters[1].Value);
        Assert.Equal(StorageType.ElementId, fallback.ReadParameters[0].StorageType);
        Assert.Equal("keep", missing.ReadParameters[0].Value);
        var added = Assert.Single(missing.ReadParameters, parameter => parameter.Id == workset);
        Assert.Equal(6, added.Value);
        Assert.Equal(StorageType.Integer, added.StorageType);
    }

    [Fact]
    public void ArchivedWallBasesSkipAlreadyValidConstraintsAndUseTheLastDuplicate()
    {
        const int level = -1001952, baseConstraint = -1001107;
        using var stream = new ReadCountingStream();
        var scratch = new SceneMeshScratch(stream);
        var valid = new Element { Id = 1, CategoryId = -2000011, Parameters = [Id(level, 7), Id(baseConstraint, 99)] };
        var invalid = new Element
        {
            Id = 2,
            CategoryId = -2000011,
            Parameters = [Id(level, 7), Id(baseConstraint, 99), Id(baseConstraint, -1)],
        };
        var info = new RevitFileInfo { Elements = [valid, invalid] };
        foreach (var element in info.Elements) scratch.ArchiveParameters(element);

        ElementBuilder.FinalizeArchivedLocalParameters(info, null, scratch.ArchiveParameters);

        Assert.Equal(1, stream.Reads);
        Assert.Equal(99, valid.ReadParameters[1].Value);
        Assert.Equal(99, invalid.ReadParameters[1].Value);
        Assert.Equal(7, invalid.ReadParameters[2].Value);

        static Parameter Id(int id, int value) => new() { Id = id, StorageType = StorageType.ElementId, Value = value };
    }

    private sealed class ReadCountingStream : MemoryStream
    {
        internal int Reads { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer);
        }
    }

    [Fact]
    public void ExpandedFacePagesPreserveFaceOrderAndRestoreMutableLists()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        var faces = Enumerable.Range(0, 1024).Select(i => new GeoFace
        {
            Origin = [i, 0, 0],
            XVector = [1, 0, 0],
            YVector = [0, 1, 0],
            OuterVertices = [[i, 0, 0], [i + 1, 0, 0], [i, 1, 0]],
            InnerVertices = i == 1 ? [[[1.1, .1, 0], [1.2, .1, 0], [1.1, .2, 0]]] : null,
            Normal = [0, 0, 1],
            GeometryNode = i % 2 == 0 ? 4 : -7,
            RenderStyleId = i,
            MeshArcs = i == 1 ? [new([1, 2, 3], [1, 0, 0], [0, 1, 0], .5, .25, .75, 6)] : null,
            GInfoFlags = i == 0 ? 0x200u : null,
            EdgeIndices = i == 0 ? [0, 2, 1] : null,
        }).ToList();
        var geometry = new GeometryData { Faces = faces };
        scratch.ArchiveGeometry(new Element { Geometry = geometry });

        Assert.True(stream.Length > 64 * 1024);
        Assert.NotSame(faces, geometry.ReadFaces);
        Assert.Equal(faces.Select(face => face.RenderStyleId), geometry.ReadFaces.Select(face => face.RenderStyleId));
        var restoredFrame = geometry.ReadFaces[1000];
        Assert.Equal(faces[1000].Origin, restoredFrame.Origin);
        Assert.Equal(faces[1000].XVector, restoredFrame.XVector);
        Assert.Equal(faces[1000].YVector, restoredFrame.YVector);
        Assert.Equal(faces[1000].Normal, restoredFrame.Normal);
        Assert.Equal(faces[1000].OuterVertices![2], geometry.ReadFaces[1000].OuterVertices![2]);
        Assert.Equal(faces[1].InnerVertices![0][1], geometry.ReadFaces[1].InnerVertices![0][1]);
        Assert.Equal(6u, Assert.Single(geometry.ReadFaces[1].MeshArcs!).Edge);
        Assert.Equal(0x200u, geometry.ReadFaces[0].GInfoFlags);
        Assert.Equal(faces[0].EdgeIndices, geometry.ReadFaces[0].EdgeIndices);

        var restored = geometry.Faces;
        restored[0].GeometryNode = 42;
        restored.RemoveAt(restored.Count - 1);
        Assert.Same(restored, geometry.Faces);
        Assert.Equal(1023, geometry.ReadFaces.Count);
        Assert.Equal(42, geometry.ReadFaces[0].GeometryNode);
    }

    [Fact]
    public void ExportFacePagesKeepSharedSourceLoopsAndStoreTheMeshNodes()
    {
        using var stream = new MemoryStream();
        var scratch = new SceneMeshScratch(stream);
        List<List<double[]>> loops = [[[0, 0, 0], [1, 0, 0], [1, 1, 0]]];
        var faces = Enumerable.Range(0, 1024).Select(_ => new GeoFace
        {
            OuterVertices = loops[0],
            SourceFace = 42,
            FirstSourceLoop = loops[0],
            SourceLoops = loops,
        }).ToList();
        var nodes = new List<GeometryNode> { new(1, 1, [], 1) };
        var geometry = new GeometryData { Faces = faces, MeshNodes = nodes };

        scratch.ArchiveExportGeometry(new Element { Geometry = geometry });

        Assert.True(stream.Length > 64 * 1024);
        Assert.NotSame(faces, geometry.ReadFaces);
        var restoredNodes = geometry.MeshNodes!;
        Assert.NotSame(nodes, restoredNodes);
        Assert.Equal((1, 1L, 1.0), Assert.Single(restoredNodes) is var node ? (node.Node, node.NodeOrder, node.Diagonal) : default);
        Assert.Same(geometry.ReadFaces[0].SourceLoops, geometry.ReadFaces[^1].SourceLoops);
        Assert.Same(geometry.ReadFaces[0].SourceLoops![0], geometry.ReadFaces[^1].FirstSourceLoop);
        Assert.Equal(faces[^1].OuterVertices![2], geometry.ReadFaces[^1].OuterVertices![2]);
    }

    [Fact]
    public void SceneReaderRequiresSeparateTriangleScratch()
    {
        using var stream = new MemoryStream();
        var options = new RvtSceneOptions { ModelKey = "model.rvt" };
        Assert.Throws<ArgumentException>(() => RvtSceneReader.ReadStream(stream, options, stream));
        using var nonempty = new MemoryStream([7]);
        Assert.Throws<ArgumentException>(() => RvtSceneReader.ReadStream(stream, options, nonempty));
        Assert.Empty(stream.ToArray());
    }

    [Theory]
    [InlineData(true, "Type name")]
    [InlineData(false, "")]
    public void AnElementWithoutAName_TakesItsTypesNameOnlyThroughAStoredTypeLink(bool stored, string expected)
    {
        var instance = new Element
        {
            Id = 40, UniqueId = "i", NativeMasterSymbolId = stored ? 11 : null,
            Parameters = [BipHelpers.MakeBipParam(-1002050, "ELEM_TYPE_PARAM", StorageType.ElementId, 11)],
        };
        var document = RvtDocument.FromInfo(new RevitFileInfo { Elements = [new Element { Id = 11 }, instance] });
        // named after the document copied type names to the instances, as a late reader pass does
        document.GetElement(11)!.Name = "Type name";

        var scene = RvtSceneReader.Read(document, new MeshSet { Elements = [new ElementMesh { ElementId = 40, Meshes = [Triangle(0, 0, 0)] }] },
            new RvtSceneOptions { ModelKey = "m" }).Document;

        Assert.Equal(expected, Assert.Single(scene.Elements).Name);
    }

    /// <summary>The scene of one drawable element.</summary>
    private static SceneDocument MapOne(Element element) => RvtSceneReader.Read(RvtDocument.FromInfo(new RevitFileInfo { Elements = [element] }),
        new MeshSet { Elements = [new ElementMesh { ElementId = element.Id, Meshes = [Triangle(0, 0, 0)] }] }, new RvtSceneOptions { ModelKey = "m" }).Document;

    /// <summary>The text of each property of the scene, by property name.</summary>
    private static Dictionary<string, string> Texts(SceneDocument document) =>
        document.PropertySets.SelectMany(set => set.Properties).ToDictionary(property => property.Name, property => property.Value.Text);

    private static void AssertClose(Vector3d expected, Vector3d actual)
    {
        Assert.Equal(expected.X, actual.X, 9);
        Assert.Equal(expected.Y, actual.Y, 9);
        Assert.Equal(expected.Z, actual.Z, 9);
    }

    [Fact]
    public void ScenePassesValidation()
    {
        var result = Map();
        Assert.Empty(result.Document.Grids);
        Assert.Empty(result.Document.Levels);
        Assert.All(result.Document.Elements, element => Assert.Null(element.LevelId));
        Assert.Empty(result.Document.Validate());
        Assert.Empty(SceneJson.Read(SceneJson.Write(result.Document)).Validate());
    }

    [Fact]
    public void ModelCarriesKeyFormatUnitAndProducer()
    {
        var model = Assert.Single(Map().Document.Models);
        Assert.Equal("model.rvt", model.Key);
        Assert.Equal("rvt", model.SourceFormat);
        Assert.Equal("ft", model.SourceLengthUnit);
        Assert.NotNull(model.Producer);
        Assert.StartsWith("RvtIO.Scene ", model.Producer);
        Assert.DoesNotContain('+', model.Producer);
    }

    [Fact]
    public void SceneExportsDecodedStraightGridAxesWithoutMeshes()
    {
        int category = (int)BuiltInCategory.OST_Grids;
        var b = Axis(22, "Б", [4, -2, 3], [4, 8, 3]);
        var a = Axis(11, "A", [-5, 1, 2], [5, 1, 2]);
        var arc = Axis(30, "Arc", [1, 0, 0], [0, 1, 0]);
        arc.Location!.CurveType = "Arc";
        var wall = Axis(40, "Wall", [0, 0, 0], [5, 0, 0]);
        wall.CategoryId = (int)BuiltInCategory.OST_Walls;
        var info = new RevitFileInfo
        {
            Elements =
            [
                b, a, arc, wall,
                new Element { Id = 50, CategoryId = category },
                Axis(60, "Invalid", [0, 0, 0], [double.NaN, 1, 2]),
                Axis(70, "Short point", [0, 0], [4, 0, 0]),
                Axis(80, "Collapsed", [2, 2, 2], [2, 2, 2]),
            ],
        };
        var result = RvtSceneReader.Read(RvtDocument.FromInfo(info), new MeshSet(), new RvtSceneOptions { ModelKey = "model.rvt" });
        var scene = SceneJson.Read(SceneJson.Write(result.Document));

        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Elements);
        var grid = Assert.Single(scene.Grids);
        Assert.Equal(Assert.Single(scene.Models).Id, grid.ModelId);
        Assert.Equal("Grids", grid.Name);
        Assert.Collection(grid.Lines,
            line => CheckAxis(line, "A", new(-5, 1, 2), new(5, 1, 2)),
            line => CheckAxis(line, "Б", new(4, -2, 3), new(4, 8, 3)));

        Element Axis(int id, string name, double[] start, double[] end) => new()
        {
            Id = id, Name = name, CategoryId = category,
            Location = new LocationCurve { StartPoint = start, EndPoint = end },
        };

        static void CheckAxis(SceneGridLine line, string name, Vector3d start, Vector3d end)
        {
            Assert.Equal(name, line.Name);
            AssertClose(start * Foot, line.Start);
            AssertClose(end * Foot, line.End);
            Assert.Equal(start.Z * Foot, line.Elevation, 9);
        }
    }

    [Fact]
    public void SceneExportsProjectStoreysAndAssignsElementsWithTheCurrentIfcRules()
    {
        var ground = Level(10, "Ground", 0);
        var upper = Level(20, "Upper", 12);
        var landing = Level(15, "Landing", 6, story: false);
        var below = Level(5, "Below the building", -3, story: false);
        var family = Level(30, "Family reference", 12);
        family.SerializedFamilyId = 900;

        var wall = Instance(Wall, (int)BuiltInCategory.OST_Walls, "OST_Walls",
            Bip(BuiltInParameter.WALL_BASE_CONSTRAINT, upper.Id, StorageType.ElementId),
            Bip(BuiltInParameter.LEVEL_PARAM, ground.Id, StorageType.ElementId));
        var onLanding = Instance(Door, (int)BuiltInCategory.OST_Doors, "OST_Doors",
            Bip(BuiltInParameter.LEVEL_PARAM, landing.Id, StorageType.ElementId));
        var withoutLevel = Instance(Empty, (int)BuiltInCategory.OST_Doors, "OST_Doors");
        withoutLevel.BoundingBox = [0, 0, 11.9, 2, 2, 18];
        var onBelow = Instance(Broken, (int)BuiltInCategory.OST_Doors, "OST_Doors",
            Bip(BuiltInParameter.LEVEL_PARAM, below.Id, StorageType.ElementId));

        var document = RvtDocument.FromInfo(new RevitFileInfo
        {
            Elements = [wall, onLanding, withoutLevel, onBelow, upper, family, below, ground, landing],
        });
        var catalog = document.GetBuildingStoreyCatalog();
        Assert.Equal(new[] { ground.Id, upper.Id }, catalog.Storeys.Select(level => level.Id));
        Assert.Null(catalog.GetStoreyId(999));

        var result = RvtSceneReader.Read(document, Meshes(), new RvtSceneOptions { ModelKey = "model.rvt" });
        var scene = SceneJson.Read(SceneJson.Write(result.Document));
        Assert.Empty(scene.Validate());
        int modelId = Assert.Single(scene.Models).Id;
        Assert.Collection(scene.Levels,
            level => CheckLevel(level, ground.Id, "Ground", 0, modelId),
            level => CheckLevel(level, upper.Id, "Upper", 12 * Foot, modelId));
        var elements = scene.Elements.ToDictionary(element => element.Id);
        Assert.Equal(upper.Id, elements[Wall].LevelId);
        Assert.Equal(ground.Id, elements[Door].LevelId);
        Assert.Equal(upper.Id, elements[Empty].LevelId);
        Assert.Null(elements[Broken].LevelId);

        static Element Level(int id, string name, double elevation, bool story = true) => new()
        {
            Id = id, Name = name, CategoryId = (int)BuiltInCategory.OST_Levels,
            IsNativeLevel = true, SerializedFamilyId = -1, SerializedUnplacedOwnerId = -1, SerializedOwnerDbViewId = -1,
            Parameters = [Bip(BuiltInParameter.LEVEL_ELEV, elevation), Bip(BuiltInParameter.LEVEL_IS_BUILDING_STORY, story ? 1 : 0)],
        };

        static void CheckLevel(SceneLevel level, int id, string name, double elevation, int modelId)
        {
            Assert.Equal(id, level.Id);
            Assert.Equal(modelId, level.ModelId);
            Assert.Equal(name, level.Name);
            Assert.Equal(elevation, level.Elevation!.Value, 9);
        }
    }

    [Fact]
    public void SymbolIsOneGeometryPlacedOncePerPlacement()
    {
        var result = Map();
        var door = result.Document.Instances.Where(instance => instance.ElementId == Door).ToList();
        Assert.Equal(2, door.Count);
        Assert.Single(door.Select(instance => instance.GeometryId).Distinct());
        Assert.Equal(2, result.PlacementCount);
        // the symbol (1) and the three own meshes (two of the wall, one of the broken element)
        Assert.Equal(4, result.GeometryCount);
        Assert.Equal(5, result.InstanceCount);
        Assert.All(door, instance => Assert.Equal(Concrete, instance.MaterialId));
    }

    [Fact]
    public void MirroredPlacementKeepsItsTransformAndTheWinding()
    {
        var document = Map().Document;
        var mirrored = document.Instances.First(instance => instance.ElementId == Door);
        Assert.Equal(new Transform3d(new(-1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(10 * Foot, 20 * Foot, 0)), mirrored.Transform);
        var symbol = document.Geometries.Single(geometry => geometry.Id == mirrored.GeometryId);
        Assert.Equal([0, 1, 2], symbol.Indices);
        Assert.Equal([new(0, 0, 0), new(Foot, 0, 0), new(0, 2 * Foot, 0)], symbol.Vertices);
        Assert.Equal([Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ], symbol.Normals!);
    }

    [Fact]
    public void PlacementTransformsSymbolPointsInMetres()
    {
        var document = Map().Document;
        var moved = document.Instances.Where(instance => instance.ElementId == Door).ElementAt(1);
        var symbol = document.Geometries.Single(geometry => geometry.Id == moved.GeometryId);
        // (1, 0, 0) ft of the family maps to the origin (0, 4, 0) + BasisX (0, 1, 0) = (0, 5, 0) ft
        AssertClose(new(0, 5 * Foot, 0), moved.Transform!.Value.Apply(symbol.Vertices[1]));
    }

    [Fact]
    public void OwnMeshesAreLocalToTheirLowestCornerInMetres()
    {
        var document = Map().Document;
        var wall = document.Instances.Where(instance => instance.ElementId == Wall).ToList();
        Assert.Equal(2, wall.Count);
        Assert.All(wall, instance => Assert.Equal(Transform3d.Translate(new(1000 * Foot, 2000 * Foot, 30 * Foot)), instance.Transform));
        var first = document.Geometries.Single(geometry => geometry.Id == wall[0].GeometryId);
        Assert.Equal([new(0, 0, 0), new(Foot, 0, 0), new(0, 2 * Foot, 0)], first.Vertices);
        var second = document.Geometries.Single(geometry => geometry.Id == wall[1].GeometryId);
        AssertClose(new(1002 * Foot, 2000 * Foot, 31 * Foot), wall[1].Transform!.Value.Apply(second.Vertices[1]));
        Assert.Null(wall[0].MaterialId);
        Assert.Equal(Concrete, wall[1].MaterialId);
    }

    [Fact]
    public void ElementsCarryIdentityNamesAndCategories()
    {
        var elements = Map().Document.Elements;
        Assert.Equal([Wall, Door, Empty, Broken], elements.Select(element => element.Id));
        var wall = elements[0];
        Assert.Equal("doc-00000064", wall.SourceId);
        Assert.Equal(1, wall.ModelId);
        Assert.Equal("Walls", wall.Category);
        Assert.Equal("Doors", elements[1].Category);
        Assert.Equal("Generic 200", wall.TypeName);
        Assert.Null(wall.LevelId);
        Assert.Null(wall.IfcGuid);
    }

    [Fact]
    public void ParametersAreTextPropertySetsWithRevitKeys()
    {
        var document = Map().Document;
        var wall = document.Elements[0];
        var door = document.Elements[1];
        Assert.Equal(2, wall.PropertySetIds.Count);
        var instance = document.PropertySets.Single(set => set.Id == wall.PropertySetIds[0]);
        Assert.Equal("revit:instance", instance.Key);
        var comments = instance.Properties.Single(property => property.Name == "Comments");
        Assert.Equal("revit:bip:-1010106", comments.Key);
        Assert.Equal(SceneValue.FromText("Outer leaf"), comments.Value);
        var height = instance.Properties.Single(property => property.Name == "Clear height");
        Assert.Null(height.Key);
        Assert.Equal(SceneValue.FromText("3200.4 mm"), height.Value);
        Assert.Equal("EI 60", instance.Properties.Single(property => property.Name == "Fire rating").Value.Text);
        // one type set, shared by every instance of the type; the door's only instance parameter is its type, an element id
        Assert.Equal(wall.PropertySetIds[1], Assert.Single(door.PropertySetIds));
        var type = document.PropertySets.Single(set => set.Id == wall.PropertySetIds[1]);
        Assert.Equal("revit:type", type.Key);
        Assert.Equal("3", type.Properties.Single(property => property.Name == "Count").Value.Text);
        Assert.Single(document.PropertySets, set => set.Key == "revit:type");
    }

    [Fact]
    public void ScratchAndInMemoryInstancePropertiesRemainIndependentlyEditable()
    {
        using var stream = new MemoryStream();
        Element Wall(int id, string rating, params Parameter[] own) => new()
        {
            Id = id, UniqueId = "w" + id, Parameters = [Length(910, "Clear height", 10.5), User(900, "Fire rating", rating), .. own],
        };
        SceneDocument Read(bool intoScratch)
        {
            var info = new RevitFileInfo
            {
                Elements = [Wall(1, "EI 60"), Wall(2, "EI 60", User(911, "Fire rating", "EI 60")), Wall(3, "EI 90")],
            };
            var meshes = new MeshSet
            {
                Elements = [.. info.Elements.Select(element => new ElementMesh { ElementId = element.Id, Meshes = [Triangle(0, 0, 0)] })],
            };
            return RvtSceneReader.Map(RvtDocument.FromInfo(info), meshes, "m",
                scratch: intoScratch ? new SceneMeshScratch(stream) : null).Document;
        }
        var stored = Read(intoScratch: true);
        var inMemory = Read(intoScratch: false);
        Assert.Equal(SceneJson.Write(inMemory), SceneJson.Write(stored));

        foreach (var scene in new[] { stored, inMemory })
        {
            var sets = scene.PropertySets.Select(set => set.Properties).ToArray();
            Assert.Equal("EI 60", sets[0][1].Value.Text);
            sets[0][1].Value = SceneValue.FromText("EI 90");
            Assert.Equal("EI 90", sets[0][1].Value.Text);
            Assert.Equal("EI 60", sets[1][1].Value.Text);
            Assert.NotSame(sets[1][1], sets[1][2]); // another parameter with the same name and text
        }
    }

    [Fact]
    public void ApproximateParametersAreLeftOut()
    {
        var estimate = Bip(BuiltInParameter.ANALYTICAL_THERMAL_MASS, 453330.0);
        estimate.IsApproximate = true;
        var info = new RevitFileInfo
        {
            Elements = [new Element { Id = Wall, UniqueId = "w", Parameters = [Length(910, "Clear height", 10.5), estimate] }],
        };
        var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = Wall, Meshes = [Triangle(0, 0, 0)] }] };
        var document = RvtSceneReader.Read(RvtDocument.FromInfo(info), meshes, new RvtSceneOptions { ModelKey = "m" }).Document;
        var set = Assert.Single(document.PropertySets);
        Assert.Equal("Clear height", Assert.Single(set.Properties).Name);
        Assert.Empty(document.Validate());
    }

    [Fact]
    public void LengthShowsTheDisplayStringOfThePublicApiWithItsUnit()
    {
        var height = Length(910, "Clear height", 10.5);
        // A double without a resolved unit is left out.
        var plain = User(902, "Factor", 0.5);
        var document = MapOne(new Element { Id = Wall, UniqueId = "w", Parameters = [height, plain] });

        var texts = Texts(document);
        Assert.Equal("3200.4 mm", Assert.Single(texts).Value);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Equal(height.AsValueString(), texts["Clear height"]);
            // The text does not follow the culture of the machine.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            Assert.Equal("3200.4 mm", Texts(MapOne(new Element { Id = Wall, UniqueId = "w", Parameters = [height] }))["Clear height"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        Assert.Empty(document.Validate());
    }

    [Fact]
    public void BuiltInDoubleWhoseUnitIsGuessedFromItsNameIsLeftOut()
    {
        // The reader gives every built-in double a unit by its name; for the text width factor 1.0 that is "304.8 mm".
        var widthFactor = GuessedLength(BuiltInParameter.TEXT_WIDTH_SCALE, 1.0);
        var baseOffset = GuessedLength(BuiltInParameter.WALL_BASE_OFFSET, 1.25);
        var document = MapOne(new Element
        {
            Id = Wall, UniqueId = "w", Parameters = [widthFactor, baseOffset, User(900, "Fire rating", "EI 60")],
        });
        Assert.Equal(["Fire rating"], Texts(document).Keys);
        Assert.Empty(document.Validate());
    }

    [Fact]
    public void UnitWhoseFactorIsNotRevitsConversionIsLeftOut()
    {
        var angle = User(907, "Slope angle", Math.PI / 4);
        angle.SpecType = "autodesk.spec.aec:angle-2.0.0";
        angle.UnitSymbol = "\u00B0";
        angle.ConversionFactor = 180 / Math.PI;
        // Revit stores power in kg ft^2/s^3, not in watts: a factor of 1 does not give the watts Revit shows.
        var power = User(908, "Load", 120.0);
        power.SpecType = "autodesk.spec.aec.electrical:power-1.0.0";
        power.UnitSymbol = "W";
        power.ConversionFactor = 1;
        var perLength = User(909, "Surface per length", 2.0);
        perLength.UnitSymbol = "m\u00B2";
        perLength.ConversionFactor = 0.09290304;
        perLength.SpecType = "autodesk.spec.aec:surfaceAreaPerUnitLength-1.0.0";
        // A length is listed only with Revit's conversion of one of the listed units.
        var unconverted = User(912, "Unconverted", 2.0);
        unconverted.SpecType = "autodesk.spec.aec:length-2.0.0";
        unconverted.UnitSymbol = "mm";
        unconverted.ConversionFactor = 1;
        var centimetres = User(913, "Centimetres", 2.0);
        centimetres.SpecType = "autodesk.spec.aec:length-2.0.0";
        centimetres.UnitSymbol = "cm";
        centimetres.ConversionFactor = 30.48;
        var document = MapOne(new Element
        {
            Id = Wall, UniqueId = "w", Parameters = [angle, power, perLength, unconverted, centimetres],
        });
        Assert.Equal("45 \u00B0", Assert.Single(Texts(document)).Value);
        Assert.Empty(document.Validate());
    }

    [Theory]
    [InlineData("aec:length", "304.8 mm")]
    [InlineData("aec:sheetLength", "304.8 mm")]
    [InlineData("aec:decimalSheetLength", "304.8 mm")]
    [InlineData("aec.electrical:cableTraySize", "304.8 mm")]
    [InlineData("aec.electrical:conduitSize", "304.8 mm")]
    [InlineData("aec.electrical:wireDiameter", "304.8 mm")]
    [InlineData("aec.hvac:ductSize", "304.8 mm")]
    [InlineData("aec.hvac:ductInsulationThickness", "304.8 mm")]
    [InlineData("aec.hvac:ductLiningThickness", "304.8 mm")]
    [InlineData("aec.piping:pipeSize", "304.8 mm")]
    [InlineData("aec.piping:pipeDimension", "304.8 mm")]
    [InlineData("aec.piping:pipeInsulationThickness", "304.8 mm")]
    [InlineData("aec.structural:barDiameter", "304.8 mm")]
    [InlineData("aec.structural:crackWidth", "304.8 mm")]
    [InlineData("aec.structural:reinforcementCover", "304.8 mm")]
    [InlineData("aec.structural:reinforcementLength", "304.8 mm")]
    [InlineData("aec.structural:reinforcementSpacing", "304.8 mm")]
    [InlineData("aec.structural:displacement", "304.8 mm")]
    [InlineData("aec.structural:sectionDimension", "304.8 mm")]
    [InlineData("aec:area", "0.092903 m\u00B2")]
    [InlineData("aec.hvac:crossSection", "0.092903 m\u00B2")]
    [InlineData("aec:volume", "0.0283168 m\u00B3")]
    [InlineData("aec.structural:reinforcementVolume", "0.0283168 m\u00B3")]
    [InlineData("aec:angle", "57.2958 \u00B0")]
    [InlineData("aec.electrical:current", "1 A")]
    public void ASpecWhoseUnitTheSceneShowsIsListedWithAndWithoutAVersion(string spec, string shown)
    {
        foreach (string id in new[] { $"autodesk.spec.{spec}-2.0.0", $"autodesk.spec.{spec}" })
            Assert.Equal(shown, Assert.Single(Texts(MapOne(WithUnitsOfSpec(id, 1.0, out _)))).Value);
    }

    [Theory]
    [InlineData("aec:distance")]
    [InlineData("aec.hvac:roughness")]
    [InlineData("aec.piping:roughness")]
    [InlineData("aec.structural:sectionProperty")]
    [InlineData("aec.structural:sectionArea")]
    [InlineData("aec.structural:reinforcementArea")]
    [InlineData("aec:siteAngle")]
    [InlineData("aec.structural:rotation")]
    public void ASpecWhoseLabelFollowsTheDocumentFormatIsLeftOut(string spec)
    {
        foreach (string id in new[] { $"autodesk.spec.{spec}-2.0.0", $"autodesk.spec.{spec}" })
        {
            var document = MapOne(WithUnitsOfSpec(id, 0.5, out var parameter));

            // The parameter API converts the value all the same.
            Assert.NotNull(parameter.ConversionFactor);
            Assert.Empty(Texts(document));
            Assert.Empty(document.Validate());
        }
    }

    [Theory]
    [InlineData("autodesk.spec.aec.infrastructure:stationing-1.0.0")]
    [InlineData("autodesk.spec.aec.infrastructure:stationing")]
    [InlineData("autodesk.spec.aec.infrastructure:stationingInterval-1.0.0")]
    [InlineData("autodesk.spec.aec.infrastructure:stationingInterval")]
    public void StationingIsLeftOutBecauseItsLabelFollowsTheDocumentFormat(string spec)
    {
        // 1024.555 m stored in feet: the reader converts it to millimetres as a length, but a document with the
        // stationingMeters format labels it 1+024.555.
        double stored = 1024.555 / Foot;
        var document = MapOne(WithUnitsOfSpec(spec, stored, out var stationing));

        Assert.Equal(("mm", 304.8), (stationing.UnitSymbol, stationing.ConversionFactor));
        Assert.Empty(Texts(document));
        Assert.Empty(document.Validate());

        var schema = new TfBlockDeserializer.DocumentSchemaMap(0, 0, []);
        var sdk = UnitSchemaEvaluator.EvaluateDisplay(schema, out _)!;
        var units = new TfBlockDeserializer.UnitsElemOptions(77, -1, 1, 10, 50, new TfBlockDeserializer.UnitOptions(
            [new TfBlockDeserializer.UnitFormatOption(spec, "", "autodesk.unit.unit:stationingMeters-1.0.0", 0.001, 0, 0, 0, 0, 0, 0, 0)],
            1, 0, 0, 2));
        var settings = CompactFormatSettings.Create(units, sdk, (schema, schema))!;
        Assert.Equal("1+024.555", RvtIO.Compact.CompactValueFormatter.Format(stored, spec, settings));
    }

    /// <summary>A wall with a user number that has the unit the reader takes from <paramref name="spec"/>.</summary>
    private static Element WithUnitsOfSpec(string spec, double stored, out Parameter parameter)
    {
        parameter = User(911, "Value", stored);
        parameter.SetDisplayUnits(RvtFileReader.DisplayUnits(spec, null)!);
        return new Element { Id = Wall, UniqueId = "w", Parameters = [parameter] };
    }

    [Fact]
    public void ReferenceToAnElementTheDocumentDoesNotHaveIsLeftOut()
    {
        var level = Bip(BuiltInParameter.WALL_BASE_CONSTRAINT, 311, StorageType.ElementId);
        var material = User(903, "Finish", Concrete, StorageType.ElementId);
        var document = MapOne(new Element { Id = Wall, UniqueId = "w", Parameters = [level, material, User(900, "Fire rating", "EI 60")] });
        Assert.Equal(["Fire rating"], Texts(document).Keys);
        Assert.Empty(document.Validate());
    }

    [Fact]
    public void IntegerOfAUserParameterWithoutADefinitionIsTheNumberTheApiShows()
    {
        // Without its definition an integer cannot be told from a Yes/No.
        var external = User(904, "Is external", 1);
        // Not a value the file stores.
        var roomBounding = Bip(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING, 1);
        var document = MapOne(new Element { Id = Wall, UniqueId = "w", Parameters = [external, roomBounding, User(905, "Count", -12)] });
        var texts = Texts(document);
        Assert.Equal(external.AsValueString(), texts["Is external"]);
        Assert.Equal("1", texts["Is external"]);
        Assert.Equal("-12", texts["Count"]);
        Assert.DoesNotContain("Room Bounding", texts.Keys);
        Assert.Empty(document.Validate());
    }

    [Theory]
    [InlineData(263584, "d45b1816-cbcc-4dc6-b0bb-007467f3c600-000405a0", "3KMnWMoynDnh2x07HdzyEW")]
    [InlineData(4295967297L, "95db5b0a-a7bf-4747-af03-b1f5fe59fca1-1000f4241", "2LsriAfxz7Hwy3iVJ_LhxW")]
    public void IfcGuidIsTheExportIdOfTheUniqueId(long id, string uniqueId, string expectedGuid)
    {
        var element = MapOne(new Element { Id = 1, NativeId = id, UniqueId = uniqueId }).Elements[0];
        Assert.Equal(uniqueId, element.SourceId);
        Assert.Equal(expectedGuid, element.IfcGuid);
    }

    [Fact]
    public void MissingOrMalformedUniqueIdHasNoIfcGuid()
    {
        Assert.Null(MapOne(new Element { Id = 1, UniqueId = "d45b1816-cbcc-4dc6-b0bb-007467f3c600-0405a0" }).Elements[0].IfcGuid);
        Assert.Null(MapOne(new Element { Id = 1 }).Elements[0].IfcGuid);
    }

    [Fact]
    public void ValidIfcGuidParameterOverridesTheExportId()
    {
        const string UniqueId = "d45b1816-cbcc-4dc6-b0bb-007467f3c600-000405a0";
        var builtIn = Bip(BuiltInParameter.IFC_GUID, "2abcdefghijklmnopqrs$_");
        // Only the built-in parameter overrides, as in RvtIO's IFC export; a user parameter of the same name does not.
        var shared = User(906, "IfcGUID", "0123456789ABCDEFGHIJKL");
        Assert.Equal("2abcdefghijklmnopqrs$_", MapOne(new Element { Id = 1, UniqueId = UniqueId, Parameters = [shared, builtIn] }).Elements[0].IfcGuid);
        Assert.Equal("3KMnWMoynDnh2x07HdzyEW", MapOne(new Element { Id = 1, UniqueId = UniqueId, Parameters = [shared] }).Elements[0].IfcGuid);
        // Not a GlobalId: empty, too short, a character outside the alphabet, a first character above 3.
        foreach (string invalid in new[] { "", "2abcdefghijklmnopqrs$", "2abcdefghijklmnopqrs-_", "4abcdefghijklmnopqrs$_" })
            Assert.Equal("3KMnWMoynDnh2x07HdzyEW",
                MapOne(new Element { Id = 1, UniqueId = UniqueId, Parameters = [Bip(BuiltInParameter.IFC_GUID, invalid)] }).Elements[0].IfcGuid);
    }

    [Fact]
    public void MaterialHasItsNameAndColour()
    {
        var material = Assert.Single(Map().Document.Materials);
        Assert.Equal(Concrete, material.Id);
        Assert.Equal("Concrete", material.Name);
        Assert.Equal(new RgbaColor(0x10, 0x20, 0x30, 204), material.Color);
    }

    [Fact]
    public void MaterialWithoutColourIsGrey()
    {
        var info = new RevitFileInfo { Elements = [new Element { Id = Wall, UniqueId = "w" }, new Element { Id = Concrete, Name = "Plain" }] };
        var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = Wall, Meshes = [Triangle(0, 0, 0, Concrete)] }] };
        var document = RvtSceneReader.Read(RvtDocument.FromInfo(info), meshes, new RvtSceneOptions { ModelKey = "m" }).Document;
        var material = Assert.Single(document.Materials);
        Assert.Equal(RgbaColor.Gray, material.Color);
        Assert.Equal("Plain", material.Name);
        Assert.Empty(document.Validate());
    }

    [Fact]
    public void IncompleteGeometryIsReported()
    {
        var result = Map();
        Assert.DoesNotContain(result.Document.Instances, instance => instance.ElementId == Empty);
        Assert.Contains(result.Document.Elements, element => element.Id == Empty);
        var empty = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == "no-geometry");
        Assert.Equal(SceneSeverity.Warning, empty.Severity);
        Assert.Equal("doc-00000066", empty.SourceId);
        Assert.Equal("doc-00000067", Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == "partial-geometry").SourceId);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(4, result.ElementCount);
        Assert.Equal(3, result.ElementsWithGeometry);
        Assert.Equal(new Dictionary<MeshCoverage, int> { [MeshCoverage.Complete] = 2, [MeshCoverage.NoGeometry] = 1, [MeshCoverage.Partial] = 1 }, result.Coverage);
    }

    [Fact]
    public void DocumentWithUntriangulatedInstanceFaceAndPlacedSymbol_ReportsPartialGeometry()
    {
        // An element that places a family symbol but whose own geometry record has an untriangulated face
        var symbol = new Element
        {
            Id = Symbol,
            Geometry = new GeometryData
            {
                Faces = [new GeoFace { OuterVertices = [[0, 0, 0], [1, 0, 0], [0, 1, 0]], Normal = [0, 0, 1], GeometryNode = 1 }],
            },
        };
        var instance = new Element
        {
            Id = Wall,
            UniqueId = "doc-00000064",
            CategoryId = -2000011,
            Category = "OST_Walls",
            Geometry = new GeometryData
            {
                ExactMappedInstances = [new GeoInstance { SymbolId = Symbol, Transform = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0] }],
                UntriangulatedFaces = 1,
            },
            Parameters = [new Parameter { Id = -1012100, Value = 1 }],
            SerializedCreatedPhaseId = 1,
        };
        var doc = RvtDocument.FromInfo(new RevitFileInfo { Elements = [symbol, instance] });
        var result = RvtSceneReader.Read(doc, new RvtSceneOptions { ModelKey = "model.rvt" });

        var diag = Assert.Single(result.Diagnostics, d => d.Code == "partial-geometry");
        Assert.Equal(SceneSeverity.Warning, diag.Severity);
        Assert.Equal("doc-00000064", diag.SourceId);
        Assert.Contains("1 faces not triangulated", diag.Message);
        Assert.Equal(1, result.Coverage[MeshCoverage.Partial]);
    }

    [Fact]
    public void UndecodedDocumentKeepsItsElementsAndReportsAnError()
    {
        var meshes = new MeshSet
        {
            GeometryUndecoded = true,
            Elements = [new ElementMesh { ElementId = Wall, Coverage = MeshCoverage.Undecoded }, new ElementMesh { ElementId = Door, Coverage = MeshCoverage.Undecoded }],
        };
        var result = RvtSceneReader.Read(Document(), meshes, new RvtSceneOptions { ModelKey = "old.rvt" });
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Severity == SceneSeverity.Error);
        Assert.Equal("geometry-undecoded", error.Code);
        Assert.Contains("not decoded", error.Message);
        Assert.Equal(2, result.Diagnostics.Count(diagnostic => diagnostic.Code == "undecoded"));
        Assert.Equal(2, result.Document.Elements.Count);
        Assert.Empty(result.Document.Instances);
        Assert.Empty(result.Document.Geometries);
        Assert.Equal(0, result.ElementsWithGeometry);
        Assert.Empty(result.Document.Validate());
    }

    [Fact]
    public void ElementWithoutUniqueIdIsReportedOnce()
    {
        var info = new RevitFileInfo { Elements = [new Element { Id = 1 }, new Element { Id = 2 }] };
        var meshes = new MeshSet { Elements = [new ElementMesh { ElementId = 1, Meshes = [Triangle(0, 0, 0)] }, new ElementMesh { ElementId = 2, Meshes = [Triangle(0, 0, 0)] }] };
        var result = RvtSceneReader.Read(RvtDocument.FromInfo(info), meshes, new RvtSceneOptions { ModelKey = "m" });
        Assert.All(result.Document.Elements, element => Assert.Null(element.SourceId));
        Assert.Contains("2 elements", Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == "no-source-id").Message);
        Assert.Empty(result.Document.Validate());
    }

    private static readonly string[] MemberCodes = ["failed-members", "recovered-members", "unverified-members"];

    /// <summary>The scene of a synthetic project file read from disk; <paramref name="extraPartition"/> is a second partition stream.</summary>
    private static RvtSceneResult ReadSyntheticFile(byte[]? extraPartition = null, RvtSceneOptions? options = null)
    {
        string path = Path.Combine(Path.GetTempPath(), "rvtio-scene-" + Guid.NewGuid().ToString("N") + ".rvt");
        try
        {
            CliExitCodeTests.WriteSyntheticRvt(path, extraPartition);
            return RvtSceneReader.Read(path, options);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PathReaderForwardsProgressAndCountsWithoutChangingScene()
    {
        byte[] extraPartition = [1, 2, 3];
        var progress = new ProgressLog<RvtReadProgress>();
        var baseline = ReadSyntheticFile(extraPartition, new RvtSceneOptions { ModelKey = "model" });
        var result = ReadSyntheticFile(extraPartition, new RvtSceneOptions { ModelKey = "model", ReadProgress = progress });

        Assert.Equal("metadata", progress.Updates[0].Phase);
        Assert.Equal(new RvtReadProgress("complete", 1, 1), progress.Updates[^1]);
        Assert.Equal([0L, 1L, 2L], progress.Updates.Where(update => update.Phase == "partitions").Select(update => update.Completed));
        Assert.All(progress.Updates.Where(update => update.Phase == "partitions"), update => Assert.Equal(2, update.Total));
        var blocks = progress.Updates.Where(update => update.Phase == "element-blocks" && update.GeometryBlocks == null).ToArray();
        Assert.Equal(Enumerable.Range(0, blocks.Length).Select(index => (long)index), blocks.Select(update => update.Completed));
        Assert.Equal(blocks[^1].Total, blocks[^1].Completed);
        ReadProgressTests.AssertWellFormed(progress.Updates, ReadProgressTests.ProjectPhases);
        Assert.Equal(baseline.Diagnostics, result.Diagnostics);
        // The synthetic file has no drawable element, so its scene is empty; ReadProgressTests compares the model and a real scene.
        Assert.Equal(SceneJson.Write(baseline.Document), SceneJson.Write(result.Document));
    }

    [Fact]
    public void StreamReadPreservesSceneDiagnosticsAndLeavesInputOpen()
    {
        string path = Path.Combine(Path.GetTempPath(), "rvtio-stream-" + Guid.NewGuid().ToString("N") + ".rvt");
        try
        {
            CliExitCodeTests.WriteSyntheticRvt(path, [1, 2, 3]);
            var options = new RvtSceneOptions { ModelKey = "model" };
            var fromPath = RvtSceneReader.Read(path, options);

            using var stream = File.OpenRead(path);
            stream.Position = stream.Length;
            var fromStream = RvtSceneReader.ReadStream(stream, options);

            Assert.Equal(SceneJson.Write(fromPath.Document), SceneJson.Write(fromStream.Document));
            Assert.Equal(fromPath.Diagnostics, fromStream.Diagnostics);
            stream.Position = 0;
            Assert.Equal(0xD0, stream.ReadByte());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void StreamReadForwardsProgressInTheOrderOfAPathRead()
    {
        string path = Path.Combine(Path.GetTempPath(), "rvtio-stream-progress-" + Guid.NewGuid().ToString("N") + ".rvt");
        try
        {
            CliExitCodeTests.WriteSyntheticRvt(path, [1, 2, 3]);
            var fromPath = new ProgressLog<RvtReadProgress>();
            RvtSceneReader.Read(path, new RvtSceneOptions { ModelKey = "model", ReadProgress = fromPath });

            var fromStream = new ProgressLog<RvtReadProgress>();
            using var stream = File.OpenRead(path);
            RvtSceneReader.ReadStream(stream, new RvtSceneOptions { ModelKey = "model", ReadProgress = fromStream });

            Assert.Equal(fromPath.Updates, fromStream.Updates);
            Assert.Equal("metadata", fromStream.Updates[0].Phase);
            ReadProgressTests.AssertWellFormed(fromStream.Updates, ReadProgressTests.ProjectPhases);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ScratchReadKeepsTheSceneAndRecoveryDiagnosticsAndClosesScratch()
    {
        var baseline = ReadSyntheticFile([1, 2, 3], new RvtSceneOptions { ModelKey = "model" });
        using var scratch = new MemoryStream();
        var result = ReadSyntheticFile([1, 2, 3], new RvtSceneOptions
        {
            ModelKey = "model",
            CreatePartitionScratch = () => scratch,
        });

        Assert.Equal(SceneJson.Write(baseline.Document), SceneJson.Write(result.Document));
        Assert.Equal(baseline.Diagnostics, result.Diagnostics);
        Assert.False(scratch.CanRead);
    }

    [SkippableFact]
    public void SceneOnlyReadMatchesProjectionOfAFullRevitRead()
    {
        string path = TestFiles.Find("Test_2022.rvt");
        var options = new RvtSceneOptions { ModelKey = "model" };
        var readerOptions = RvtSceneReader.ReaderOptions(new RvtReadDiagnostics(), options);
        readerOptions.SceneOnly = false;
        var full = RvtSceneReader.Read(RvtDocument.Open(path, readerOptions), options);
        var scene = RvtSceneReader.Read(path, options);

        Assert.Equal(SceneJson.Write(full.Document), SceneJson.Write(scene.Document));
        Assert.Equal(full.Coverage.OrderBy(pair => pair.Key), scene.Coverage.OrderBy(pair => pair.Key));
    }

    [SkippableTheory]
    [InlineData("Test_2022.rvt", true)]
    [InlineData("Test_2025.rvt", false)]
    [InlineData("Test_2025.rvt", true)]
    public void ScratchReadMatchesSceneAndDiagnosticsOfARealModel(string fileName, bool archiveScene)
    {
        string path = TestFiles.Find(fileName);
        var baseline = RvtSceneReader.Read(path);
        string temporary = Path.Combine(Path.GetTempPath(), "rvtio-scratch-" + Guid.NewGuid().ToString("N"));
        using var input = File.OpenRead(path);
        var meshProgress = new ProgressLog<(int Completed, int Total)>();
        var options = new RvtSceneOptions
        {
            ModelKey = Path.GetFileName(path),
            MeshProgress = meshProgress,
            CreatePartitionScratch = () => new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.DeleteOnClose),
        };
        using var sceneScratch = archiveScene
            ? new FileStream(temporary + ".scene", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.DeleteOnClose)
            : null;
        var result = sceneScratch == null
            ? RvtSceneReader.ReadStream(input, options)
            : RvtSceneReader.ReadStream(input, options, sceneScratch);

        Assert.NotEmpty(baseline.Document.Instances);
        Assert.Equal(baseline.Diagnostics, result.Diagnostics);
        Assert.Equal(SceneJson.Write(baseline.Document), SceneJson.Write(result.Document));
        int total = meshProgress.Updates[0].Total;
        Assert.True(total > 0);
        Assert.Equal((0, total), meshProgress.Updates[0]);
        Assert.Equal((total, total), meshProgress.Updates[^1]);
        Assert.All(meshProgress.Updates, update => Assert.Equal(total, update.Total));
        Assert.False(File.Exists(temporary));
        Assert.True(input.CanRead);
    }

    [Fact]
    public void InvalidCompoundStreamKeepsItsTypedErrorAndRemainsOpen()
    {
        using var stream = new MemoryStream([1, 2, 3]);
        var exception = Assert.Throws<RvtInputException>(() =>
            RvtSceneReader.ReadStream(stream, new RvtSceneOptions { ModelKey = "model" }));

        Assert.Equal("not-a-compound-file", exception.Kind);
        stream.Position = 0;
        Assert.Equal(1, stream.ReadByte());
    }

    [Fact]
    public void EmptySceneReportsZeroDrawableElements()
    {
        var meshProgress = new ProgressLog<(int Completed, int Total)>();
        RvtSceneReader.Read(RvtDocument.FromInfo(new RevitFileInfo()), new RvtSceneOptions
        {
            ModelKey = "empty",
            MeshProgress = meshProgress,
        });

        Assert.Equal((0, 0), Assert.Single(meshProgress.Updates));
    }

    private sealed class ProgressLog<T> : IProgress<T>
    {
        public List<T> Updates { get; } = [];
        public void Report(T value) => Updates.Add(value);
    }

    [Fact]
    public void MembersThatFailedToDecodeAreAnErrorOfTheirStream()
    {
        // A partition stream without a gzip header: one member, and it does not decode.
        byte[] damaged = new byte[512];
        new Random(11).NextBytes(damaged);
        damaged[0] = 0; damaged[1] = 1;
        var result = ReadSyntheticFile(damaged);
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Severity == SceneSeverity.Error);
        Assert.Equal("failed-members", error.Code);
        Assert.Equal("The stream Partitions/2: 1 of 1 member(s) failed to decode. Elements may be missing.", error.Message);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code is "recovered-members" or "unverified-members");
    }

    [Fact]
    public void IntactFileHasNoMemberDiagnostics() =>
        Assert.DoesNotContain(ReadSyntheticFile().Diagnostics, diagnostic => MemberCodes.Contains(diagnostic.Code));

    [Fact]
    public void ReadDiagnosticsFollowTheIssuesOfTheExportReport()
    {
        var read = new RvtReadDiagnostics();
        read.LimitHits.Add(new ReaderLimitHit("Partitions/7", "partition-bytes", 1000, true, "the stream is longer than the limit"));
        read.Streams.Add(new StreamRecord("Global/ElemTable", 100, 1, 1, 0, 0, 0));
        // A rebuilt member is also unverified: it is reported as rebuilt only.
        read.Streams.Add(new StreamRecord("Partitions/0", 1000, 4, 3, 1, 1, 1));
        read.Streams.Add(new StreamRecord("Partitions/1", 1000, 5, 5, 0, 1, 3));
        read.Streams.Add(new StreamRecord("Partitions/2", 1000, 5, 5, 0, 0, 0) { StoppedEarly = "the sections end at 7 of 9 decoded bytes" });

        var diagnostics = RvtSceneReader.ReadDiagnostics(read).ToList();

        Assert.Equal(
            [
                (SceneSeverity.Error, "read-cut"), (SceneSeverity.Error, "failed-members"), (SceneSeverity.Warning, "recovered-members"),
                (SceneSeverity.Warning, "recovered-members"), (SceneSeverity.Warning, "unverified-members"),
                (SceneSeverity.Warning, "stopped-early"),
            ],
            diagnostics.Select(diagnostic => (diagnostic.Severity, diagnostic.Code)));
        Assert.Equal("The stream Partitions/0: 1 of 4 member(s) failed to decode. Elements may be missing.", diagnostics[1].Message);
        Assert.Equal("The stream Partitions/0: 1 of 4 member(s) were rebuilt by structural recovery. Elements may be incomplete or wrong.", diagnostics[2].Message);
        Assert.Contains("Partitions/1: 1 of 5 member(s) were rebuilt", diagnostics[3].Message);
        Assert.Equal("The stream Partitions/1: 2 of 5 member(s) decoded without a matching checksum. Elements may be incomplete or wrong.", diagnostics[4].Message);
        Assert.Equal("The stream Partitions/2: the sections end at 7 of 9 decoded bytes. Elements may be missing.", diagnostics[5].Message);
    }

    [Fact]
    public void DocumentNeedsAModelKey()
    {
        var document = Document();
        Assert.Throws<ArgumentException>(() => RvtSceneReader.Read(document, null));
        Assert.Throws<ArgumentException>(() => RvtSceneReader.Read(document, new RvtSceneOptions { ModelKey = "" }));
        Assert.Throws<ArgumentNullException>(() => RvtSceneReader.Read((RvtDocument)null!, new RvtSceneOptions { ModelKey = "k" }));
        Assert.Throws<ArgumentException>(() => RvtSceneReader.Read("model.rvt", new RvtSceneOptions { ModelKey = "" }));
        Assert.Throws<ArgumentException>(() => RvtSceneReader.Read(document, Meshes(), null));
        Assert.Throws<ArgumentNullException>(() => RvtSceneReader.Read(document, null!, new RvtSceneOptions { ModelKey = "k" }));
        Assert.Throws<ArgumentNullException>(() => RvtSceneReader.Read(null!, Meshes(), new RvtSceneOptions { ModelKey = "k" }));
    }

    [Fact]
    public void DocumentIsReadWithTheGivenKey()
    {
        // None of these elements is drawable, so the scene has the model only.
        var result = RvtSceneReader.Read(Document(), new RvtSceneOptions { ModelKey = "site/A.rvt" });
        Assert.Equal("site/A.rvt", Assert.Single(result.Document.Models).Key);
        Assert.Empty(result.Document.Validate());
    }
}
